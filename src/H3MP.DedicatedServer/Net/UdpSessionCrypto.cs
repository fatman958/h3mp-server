using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace H3MP.DedicatedServer.Net;

public enum UdpDecryptStatus
{
    Success,
    Malformed,
    AuthenticationFailed,
    Replay,
}

/// <summary>Versioned encrypt-then-MAC transport records compatible with .NET Framework 3.5.</summary>
public sealed class UdpSessionCrypto
{
    private static readonly byte[] Magic = { (byte)'H', (byte)'3', (byte)'U', (byte)'1' };
    public const string Capability = "H3MP-UDP-1";
    public const string SecureCapability = "H3MP-SECURE-1";
    public const int MaxOverhead = 76;

    private readonly byte[] _clientEncryptionKey;
    private readonly byte[] _clientAuthenticationKey;
    private readonly byte[] _serverEncryptionKey;
    private readonly byte[] _serverAuthenticationKey;
    private readonly ReplayWindow _clientReplay = new();
    private readonly ReplayWindow _serverReplay = new();
    private long _clientSequence;
    private long _serverSequence;

    private UdpSessionCrypto(byte[] clientEncryptionKey, byte[] clientAuthenticationKey,
                             byte[] serverEncryptionKey, byte[] serverAuthenticationKey)
    {
        _clientEncryptionKey = clientEncryptionKey;
        _clientAuthenticationKey = clientAuthenticationKey;
        _serverEncryptionKey = serverEncryptionKey;
        _serverAuthenticationKey = serverAuthenticationKey;
    }

    public static UdpSessionCrypto Derive(string password, string challenge)
        => Derive(password, challenge, "UDP");

    public static UdpSessionCrypto Derive(string password, string challenge, string transport)
    {
        if (string.IsNullOrEmpty(password) || Encoding.UTF8.GetByteCount(password) < 16)
            throw new ArgumentException("Secure transport requires a join password of at least 16 UTF-8 bytes.", nameof(password));
        if (string.IsNullOrEmpty(challenge))
            throw new ArgumentException("Secure transport requires a server challenge.", nameof(challenge));
        if (transport != "UDP" && transport != "TCP")
            throw new ArgumentException("Secure transport must be UDP or TCP.", nameof(transport));

        byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
        byte[] challengeBytes = Encoding.UTF8.GetBytes(challenge);
        byte[] context = Combine(Encoding.ASCII.GetBytes("H3MP " + transport + " session v1\0"), challengeBytes);
        byte[] master = Hmac(passwordBytes, context);

        return new UdpSessionCrypto(
            DeriveKey(master, transport, "client-to-server encryption"),
            DeriveKey(master, transport, "client-to-server authentication"),
            DeriveKey(master, transport, "server-to-client encryption"),
            DeriveKey(master, transport, "server-to-client authentication"));
    }

    /// <summary>Creates [clientId][authenticated encrypted record] for client-to-server UDP.</summary>
    public byte[] EncryptClientDatagram(int clientId, byte[] payload)
    {
        byte[] id = Int32Bytes(clientId);
        byte[] record = EncryptClientRecord(clientId, payload);
        return Combine(id, record);
    }

    /// <summary>Creates an authenticated encrypted client-to-server transport record.</summary>
    public byte[] EncryptClientRecord(int clientId, byte[] payload)
        => Encrypt(payload, Interlocked.Increment(ref _clientSequence),
                   _clientEncryptionKey, _clientAuthenticationKey, Int32Bytes(clientId));

    /// <summary>Creates an authenticated encrypted record for server-to-client UDP.</summary>
    public byte[] EncryptServerDatagram(int clientId, byte[] payload)
        => EncryptServerRecord(clientId, payload);

    /// <summary>Creates an authenticated encrypted server-to-client transport record.</summary>
    public byte[] EncryptServerRecord(int clientId, byte[] payload)
        => Encrypt(payload, Interlocked.Increment(ref _serverSequence),
                   _serverEncryptionKey, _serverAuthenticationKey, Int32Bytes(clientId));

    public UdpDecryptStatus TryDecryptClientDatagram(int clientId, byte[] record, out byte[] payload)
        => TryDecryptClientRecord(clientId, record, out payload);

    public UdpDecryptStatus TryDecryptClientRecord(int clientId, byte[] record, out byte[] payload)
        => TryDecrypt(record, _clientEncryptionKey, _clientAuthenticationKey, Int32Bytes(clientId),
                      _clientReplay, out payload);

    public UdpDecryptStatus TryDecryptServerDatagram(int clientId, byte[] record, out byte[] payload)
        => TryDecryptServerRecord(clientId, record, out payload);

    public UdpDecryptStatus TryDecryptServerRecord(int clientId, byte[] record, out byte[] payload)
        => TryDecrypt(record, _serverEncryptionKey, _serverAuthenticationKey, Int32Bytes(clientId),
                      _serverReplay, out payload);

    private static byte[] Encrypt(byte[] payload, long sequence, byte[] encryptionKey,
                                  byte[] authenticationKey, byte[] associatedData)
    {
        using Aes aes = Aes.Create();
        aes.KeySize = 256;
        aes.BlockSize = 128;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.Key = encryptionKey;
        aes.GenerateIV();

        byte[] ciphertext;
        using (ICryptoTransform encryptor = aes.CreateEncryptor())
            ciphertext = encryptor.TransformFinalBlock(payload, 0, payload.Length);

        var authenticated = new byte[Magic.Length + sizeof(long) + aes.IV.Length + ciphertext.Length];
        Buffer.BlockCopy(Magic, 0, authenticated, 0, Magic.Length);
        WriteInt64(authenticated, Magic.Length, sequence);
        Buffer.BlockCopy(aes.IV, 0, authenticated, Magic.Length + sizeof(long), aes.IV.Length);
        Buffer.BlockCopy(ciphertext, 0, authenticated,
                         Magic.Length + sizeof(long) + aes.IV.Length, ciphertext.Length);

        byte[] tag = Hmac(authenticationKey, Combine(associatedData, authenticated));
        return Combine(authenticated, tag);
    }

    private static UdpDecryptStatus TryDecrypt(byte[] record, byte[] encryptionKey,
                                              byte[] authenticationKey, byte[] associatedData,
                                              ReplayWindow replayWindow, out byte[] payload)
    {
        payload = new byte[0];
        const int headerLength = 4 + sizeof(long) + 16;
        const int tagLength = 32;
        if (record == null || record.Length < headerLength + 16 + tagLength ||
            !HasMagic(record) || (record.Length - headerLength - tagLength) % 16 != 0)
            return UdpDecryptStatus.Malformed;

        int authenticatedLength = record.Length - tagLength;
        byte[] expectedTag = Hmac(authenticationKey,
            Combine(associatedData, Slice(record, 0, authenticatedLength)));
        byte[] actualTag = Slice(record, authenticatedLength, tagLength);
        if (!FixedTimeEquals(expectedTag, actualTag))
            return UdpDecryptStatus.AuthenticationFailed;

        long sequence = ReadInt64(record, Magic.Length);
        if (sequence <= 0)
            return UdpDecryptStatus.Malformed;

        byte[] iv = Slice(record, Magic.Length + sizeof(long), 16);
        byte[] ciphertext = Slice(record, headerLength, authenticatedLength - headerLength);
        try
        {
            using Aes aes = Aes.Create();
            aes.KeySize = 256;
            aes.BlockSize = 128;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = encryptionKey;
            aes.IV = iv;
            using ICryptoTransform decryptor = aes.CreateDecryptor();
            payload = decryptor.TransformFinalBlock(ciphertext, 0, ciphertext.Length);
        }
        catch (CryptographicException)
        {
            return UdpDecryptStatus.AuthenticationFailed;
        }

        if (!replayWindow.TryAccept(sequence))
        {
            payload = new byte[0];
            return UdpDecryptStatus.Replay;
        }
        return UdpDecryptStatus.Success;
    }

    private static bool HasMagic(byte[] record)
        => record.Length >= Magic.Length &&
           record[0] == Magic[0] && record[1] == Magic[1] &&
           record[2] == Magic[2] && record[3] == Magic[3];

    private static byte[] DeriveKey(byte[] master, string transport, string label)
        => Hmac(master, Encoding.ASCII.GetBytes("H3MP " + transport + " v1 " + label));

    private static byte[] Hmac(byte[] key, byte[] data)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(data);
    }

    private static byte[] Int32Bytes(int value)
    {
        var bytes = new byte[sizeof(int)];
        bytes[0] = (byte)value;
        bytes[1] = (byte)(value >> 8);
        bytes[2] = (byte)(value >> 16);
        bytes[3] = (byte)(value >> 24);
        return bytes;
    }

    private static void WriteInt64(byte[] bytes, int offset, long value)
    {
        for (int i = 0; i < sizeof(long); i++)
            bytes[offset + i] = (byte)(value >> (i * 8));
    }

    private static long ReadInt64(byte[] bytes, int offset)
    {
        long value = 0;
        for (int i = 0; i < sizeof(long); i++)
            value |= (long)bytes[offset + i] << (i * 8);
        return value;
    }

    private static byte[] Slice(byte[] source, int offset, int count)
    {
        var result = new byte[count];
        Buffer.BlockCopy(source, offset, result, 0, count);
        return result;
    }

    private static byte[] Combine(byte[] first, byte[] second)
    {
        var result = new byte[first.Length + second.Length];
        Buffer.BlockCopy(first, 0, result, 0, first.Length);
        Buffer.BlockCopy(second, 0, result, first.Length, second.Length);
        return result;
    }

    private static bool FixedTimeEquals(byte[] left, byte[] right)
    {
        if (left.Length != right.Length) return false;
        int difference = 0;
        for (int i = 0; i < left.Length; i++)
            difference |= left[i] ^ right[i];
        return difference == 0;
    }

    private sealed class ReplayWindow
    {
        private readonly object _gate = new();
        private long _highest;
        private ulong _seen;
        private bool _initialized;

        public bool TryAccept(long sequence)
        {
            lock (_gate)
            {
                if (!_initialized)
                {
                    _initialized = true;
                    _highest = sequence;
                    _seen = 1;
                    return true;
                }

                if (sequence > _highest)
                {
                    long distance = sequence - _highest;
                    _seen = distance >= 64 ? 1UL : (_seen << (int)distance) | 1UL;
                    _highest = sequence;
                    return true;
                }

                long behind = _highest - sequence;
                if (behind >= 64) return false;
                ulong bit = 1UL << (int)behind;
                if ((_seen & bit) != 0) return false;
                _seen |= bit;
                return true;
            }
        }
    }
}
