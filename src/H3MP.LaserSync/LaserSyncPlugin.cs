using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using BepInEx;
using FistVR;
using HarmonyLib;
using BepInEx.Configuration;
using H3MP;
using H3MP.Networking;
using H3MP.Tracking;
using H3MP.DedicatedServer.Net;
using UnityEngine;

namespace H3MP.LaserSync
{
    [BepInPlugin("fatman958.h3mp.lasersync", "H3MP Laser Sync", "0.4.3")]
    [BepInDependency("VIP.TommySoucy.H3MP", BepInDependency.DependencyFlags.HardDependency)]
    public sealed class LaserSyncPlugin : BaseUnityPlugin
    {
        internal static LaserSyncPlugin Instance;
        private ConfigEntry<string> joinPassword;
        private ConfigEntry<bool> requireGameTls;
        private ConfigEntry<string> gameTlsName;
        private ConfigEntry<string> gameCertificateSha256;
        private ConfigEntry<bool> requireIndexTls;
        private ConfigEntry<string> indexTlsName;
        private static string joinChallenge = "";
        private static volatile UdpSessionCrypto udpCrypto;
        private static volatile UdpSessionCrypto tcpCrypto;
        private static volatile SslStream gameTlsStream;
        private static volatile SslStream indexTlsStream;
        private static volatile TlsWriteQueue gameTlsWrites;
        private static volatile TlsWriteQueue indexTlsWrites;
        private static string indexTlsTargetHost = "";
        private static bool secureGameHandshake;
        private static bool sendingJoinProof;
        private static int welcomeFrameSeen;
        private static readonly object tcpSendGate = new object();
        private static readonly object indexSendGate = new object();
        private const int CertificatePromptTimeoutMilliseconds = 60000;
        private static readonly MethodInfo gameHandleData =
            AccessTools.Method(typeof(Client.TCP), "HandleData", new[] { typeof(byte[]) });
        private static readonly MethodInfo indexHandleData =
            AccessTools.Method(typeof(ISClient), "HandleData", new[] { typeof(byte[]) });
        private const int UdpMtu = 1300;
        private static readonly Dictionary<TrackedItem, AttachmentSync> attachments =
            new Dictionary<TrackedItem, AttachmentSync>();
        private readonly object certificatePromptGate = new object();
        private ManualResetEvent certificateDecisionEvent;
        private CertificatePrompt certificatePrompt;
        private bool certificateDecision;
        private Harmony harmony;

        private sealed class CertificatePrompt
        {
            public readonly string Subject;
            public readonly string Fingerprint;
            public readonly SslPolicyErrors Errors;

            public CertificatePrompt(string subject, string fingerprint, SslPolicyErrors errors)
            {
                Subject = subject;
                Fingerprint = fingerprint;
                Errors = errors;
            }
        }

        private sealed class TlsWriteQueue
        {
            private const long MaxQueuedBytes = 16L * 1024 * 1024;
            private readonly object gate = new object();
            private readonly Queue<byte[]> pending = new Queue<byte[]>();
            private readonly SslStream stream;
            private readonly Action<Exception> onError;
            private long queuedBytes;
            private bool writerRunning;

            public TlsWriteQueue(SslStream stream, Action<Exception> onError)
            {
                this.stream = stream;
                this.onError = onError;
            }

            public void Enqueue(byte[] data)
            {
                lock (gate)
                {
                    if (queuedBytes + data.Length > MaxQueuedBytes)
                        throw new InvalidDataException("The pending TLS write queue exceeded its size limit.");
                    pending.Enqueue(data);
                    queuedBytes += data.Length;
                    if (writerRunning) return;

                    writerRunning = true;
                    if (!System.Threading.ThreadPool.QueueUserWorkItem(_ => Drain()))
                    {
                        writerRunning = false;
                        pending.Clear();
                        queuedBytes = 0;
                        throw new InvalidOperationException("Could not schedule the TLS writer.");
                    }
                }
            }

            private void Drain()
            {
                while (true)
                {
                    byte[] data;
                    lock (gate)
                    {
                        if (pending.Count == 0)
                        {
                            writerRunning = false;
                            return;
                        }
                        data = pending.Dequeue();
                        queuedBytes -= data.Length;
                    }

                    try
                    {
                        stream.Write(data, 0, data.Length);
                    }
                    catch (Exception ex)
                    {
                        lock (gate)
                        {
                            pending.Clear();
                            queuedBytes = 0;
                            writerRunning = false;
                        }
                        onError(ex);
                        return;
                    }
                }
            }
        }

        private void Awake()
        {
            Instance = this;
            joinPassword = Config.Bind("Security", "JoinPassword", "",
                "Password required by servers that configure JoinPassword/JOIN_PASSWORD.");
            requireGameTls = Config.Bind("Transport", "RequireGameTls", true,
                "Require certificate-validated TLS for game TCP. Keep enabled on public networks.");
            gameTlsName = Config.Bind("Transport", "GameTlsName", "",
                "Optional certificate hostname override for the game server.");
            gameCertificateSha256 = Config.Bind("Transport", "ServerCertificateSha256", "",
                "Optional out-of-band verified SHA-256 certificate fingerprint for self-signed game servers.");
            requireIndexTls = Config.Bind("Transport", "RequireIndexTls", true,
                "Require certificate-validated TLS for H3MP index-server connections.");
            indexTlsName = Config.Bind("Transport", "IndexTlsName", "",
                "Optional certificate hostname override for H3MP index servers.");
            harmony = new Harmony("fatman958.h3mp.lasersync");
            harmony.PatchAll(typeof(LaserSyncPlugin).Assembly);
        }

        private void OnDestroy()
        {
            CompleteCertificateDecision(false);
            foreach (AttachmentSync sync in attachments.Values) sync.Detach();
            attachments.Clear();
            if (harmony != null) harmony.UnpatchSelf();
            if (gameTlsStream != null) gameTlsStream.Dispose();
            if (indexTlsStream != null) indexTlsStream.Dispose();
            gameTlsStream = null;
            indexTlsStream = null;
            gameTlsWrites = null;
            indexTlsWrites = null;
            Instance = null;
        }

        private void OnGUI()
        {
            CertificatePrompt prompt;
            lock (certificatePromptGate)
                prompt = certificatePrompt;
            if (prompt == null) return;

            const float width = 620f;
            const float height = 330f;
            var window = new Rect(
                (Screen.width - width) / 2f,
                (Screen.height - height) / 2f,
                width,
                height);
            GUI.Window(104729, window, DrawCertificatePrompt, "Server certificate warning");
        }

        private static string GetCertificateFingerprint(X509Certificate certificate)
        {
            byte[] actual;
            using (var sha = SHA256.Create()) actual = sha.ComputeHash(certificate.GetRawCertData());
            return BitConverter.ToString(actual).Replace("-", "");
        }

        private void DrawCertificatePrompt(int windowId)
        {
            CertificatePrompt prompt;
            lock (certificatePromptGate)
                prompt = certificatePrompt;
            if (prompt == null) return;

            GUILayout.BeginVertical();
            GUILayout.Label("The server certificate could not be verified automatically.");
            GUILayout.Label("Continuing bypasses certificate and hostname validation. Only continue if you verified this fingerprint through a separate trusted channel.");
            GUILayout.Space(8f);
            GUILayout.Label("Certificate subject: " + prompt.Subject);
            GUILayout.Label("Validation errors: " + prompt.Errors);
            GUILayout.Label("SHA-256 fingerprint:\n" + prompt.Fingerprint);
            GUILayout.Space(8f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Cancel"))
            {
                CompleteCertificateDecision(false);
                GUILayout.EndHorizontal();
                GUILayout.EndVertical();
                return;
            }
            if (GUILayout.Button("Connect anyway"))
                CompleteCertificateDecision(true);
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            GUI.DragWindow();
        }

        private bool RequestOneTimeCertificateTrust(X509Certificate certificate, SslPolicyErrors errors)
        {
            var decisionEvent = new ManualResetEvent(false);
            var prompt = new CertificatePrompt(
                certificate.Subject,
                GetCertificateFingerprint(certificate),
                errors);

            lock (certificatePromptGate)
            {
                if (certificateDecisionEvent != null)
                {
                    decisionEvent.Close();
                    return false;
                }
                certificateDecisionEvent = decisionEvent;
                certificatePrompt = prompt;
                certificateDecision = false;
            }

            Logger.LogWarning("Waiting for an explicit decision about an untrusted game-server certificate.");
            bool accepted = false;
            try
            {
                bool decided = decisionEvent.WaitOne(CertificatePromptTimeoutMilliseconds);
                lock (certificatePromptGate)
                {
                    accepted = decided && ReferenceEquals(certificateDecisionEvent, decisionEvent) &&
                        certificateDecision;
                    if (ReferenceEquals(certificateDecisionEvent, decisionEvent))
                    {
                        certificateDecisionEvent = null;
                        certificatePrompt = null;
                        certificateDecision = false;
                    }
                }
            }
            finally
            {
                decisionEvent.Close();
            }

            if (!accepted)
                Logger.LogWarning("Untrusted game-server certificate was not accepted; the TLS connection will be rejected.");
            return accepted;
        }

        private void CompleteCertificateDecision(bool accepted)
        {
            lock (certificatePromptGate)
            {
                if (certificateDecisionEvent == null) return;
                certificateDecision = accepted;
                certificateDecisionEvent.Set();
            }
        }

        [HarmonyPatch(typeof(ClientHandle), "Welcome")]
        private static class WelcomeChallengePatch
        {
            private static void Prefix(Packet packet)
            {
                joinChallenge = "";
                udpCrypto = null;
                tcpCrypto = null;
                sendingJoinProof = false;
                int originalReadPos = packet.readPos;
                try
                {
                    packet.ReadString();
                    packet.ReadInt();
                    packet.ReadByte();
                    packet.ReadBool();
                    packet.ReadInt();
                    packet.ReadInt();
                    packet.ReadBool();
                    int healthCount = packet.ReadInt();
                    for (int i = 0; i < healthCount; i++)
                    {
                        packet.ReadString();
                        int instanceCount = packet.ReadInt();
                        for (int j = 0; j < instanceCount; j++)
                        {
                            packet.ReadInt();
                            packet.ReadFloat();
                            packet.ReadInt();
                        }
                    }
                    int customCount = packet.ReadInt();
                    for (int i = 0; i < customCount; i++)
                    {
                        packet.ReadString();
                        packet.ReadInt();
                    }
                    int spectatorCount = packet.ReadInt();
                    for (int i = 0; i < spectatorCount; i++) packet.ReadInt();
                    if (packet.UnreadLength() > 0)
                        joinChallenge = packet.ReadString();
                }
                finally { packet.readPos = originalReadPos; }
            }
        }

        [HarmonyPatch(typeof(ClientSend), "WelcomeReceived")]
        private static class JoinPasswordPatch
        {
            private static bool Prefix()
            {
                string password = Instance != null && Instance.joinPassword != null
                    ? Instance.joinPassword.Value
                    : "";
                if (string.IsNullOrEmpty(password)) return true;
                if (string.IsNullOrEmpty(joinChallenge))
                {
                    Instance.Logger.LogWarning("Server did not provide a challenge; refusing to send the join password.");
                    Client.singleton.Disconnect(false, 2);
                    return false;
                }

                try
                {
                    UdpSessionCrypto negotiatedTcpCrypto = null;
                    using (var packet = new Packet((int)ClientPackets.welcomeReceived))
                    {
                        packet.Write(Client.singleton.ID);
                        packet.Write(Mod.config["Username"].ToString());
                        packet.Write(GameManager.scene);
                        packet.Write(GameManager.instance);
                        packet.Write(GM.CurrentPlayerBody.GetPlayerIFF());
                        packet.Write(GameManager.colorIndex);
                        using (var hmac = new System.Security.Cryptography.HMACSHA256(
                            System.Text.Encoding.UTF8.GetBytes(password)))
                        {
                            packet.Write(Convert.ToBase64String(hmac.ComputeHash(
                                System.Text.Encoding.UTF8.GetBytes(joinChallenge))));
                        }
                        udpCrypto = UdpSessionCrypto.Derive(password, joinChallenge, "UDP");
                        negotiatedTcpCrypto = UdpSessionCrypto.Derive(password, joinChallenge, "TCP");
                        packet.Write(UdpSessionCrypto.SecureCapability);
                        lock (tcpSendGate)
                        {
                            tcpCrypto = negotiatedTcpCrypto;
                            sendingJoinProof = true;
                            try { ClientSend.SendTCPData(packet); }
                            finally { sendingJoinProof = false; }
                        }
                    }
                    Instance.Logger.LogInfo("Sent join password to the H3MP server.");
                    return false;
                }
                catch (Exception ex)
                {
                    Instance.Logger.LogWarning("Could not send the password-aware welcome: " + ex.Message);
                    return false;
                }
            }

            [HarmonyPatch(typeof(Client.TCP), "ConnectCallback")]
            private static class SecureTcpConnectPatch
            {
                private static bool Prefix(Client.TCP __instance, IAsyncResult result)
                {
                    secureGameHandshake = !string.IsNullOrEmpty(Instance?.joinPassword?.Value);
                    bool tlsRequired = Instance?.requireGameTls?.Value == true || secureGameHandshake;
                    if (!tlsRequired) return true;

                    try
                    {
                        __instance.socket.EndConnect(result);
                        var tls = new SslStream(__instance.socket.GetStream(), false, ValidateGameCertificate);
                        __instance.receivedData = new Packet();
                        string targetHost = string.IsNullOrEmpty(Instance?.gameTlsName?.Value)
                            ? Client.singleton.IP
                            : Instance.gameTlsName.Value;
                        tls.AuthenticateAsClient(
                            targetHost, new X509CertificateCollection(), (SslProtocols)3072, true);
                        gameTlsStream = tls;
                        gameTlsWrites = new TlsWriteQueue(tls, ex =>
                        {
                            gameTlsStream = null;
                            if (Instance != null)
                                Instance.Logger.LogError("Authenticated game TCP write failed: " + ex.Message);
                            if (Client.singleton != null) Client.singleton.Disconnect(false, 2);
                        });
                        welcomeFrameSeen = 0;
                        if (gameHandleData == null)
                            throw new InvalidOperationException("Could not locate H3MP's TCP frame handler.");
                        BeginGameTlsRead(__instance, tls);
                        Instance.Logger.LogInfo("Game TCP connected using certificate-validated TLS.");
                    }
                    catch (Exception ex)
                    {
                        gameTlsStream = null;
                        Instance.Logger.LogError("Game TCP TLS authentication failed: " + ex.Message);
                        Client.singleton.Disconnect(false, 2);
                    }
                    return false;
                }
            }

            [HarmonyPatch(typeof(Client.TCP), "SendData")]
            private static class SecureTcpSendPatch
            {
                private static bool Prefix(Packet packet, Client.TCP __instance, out bool __state)
                {
                    System.Threading.Monitor.Enter(tcpSendGate);
                    __state = true;
                    try
                    {
                        byte[] framed = ProtectTcpFrame(packet.ToArray());
                        if (gameTlsStream != null)
                        {
                            TlsWriteQueue writes = gameTlsWrites;
                            if (writes == null)
                                throw new InvalidOperationException("The authenticated game TCP writer is unavailable.");
                            writes.Enqueue(framed);
                            System.Threading.Monitor.Exit(tcpSendGate);
                            __state = false;
                            return false;
                        }
                        if (Instance?.requireGameTls?.Value == true || secureGameHandshake)
                            throw new InvalidOperationException("Game TLS is required but the authenticated stream is unavailable.");
                        System.Threading.Monitor.Exit(tcpSendGate);
                        __state = false;
                        return true;
                    }
                    catch (Exception ex)
                    {
                        System.Threading.Monitor.Exit(tcpSendGate);
                        __state = false;
                        Instance.Logger.LogError("Could not send authenticated TCP data: " + ex.Message);
                        Client.singleton.Disconnect(false, 2);
                        return false;
                    }
                }

                private static byte[] ProtectTcpFrame(byte[] framed)
                {
                    if (framed.Length < sizeof(int) * 2 ||
                        BitConverter.ToInt32(framed, 0) != framed.Length - sizeof(int))
                        throw new InvalidDataException("H3MP attempted to send a malformed TCP frame.");
                    if (tcpCrypto == null || sendingJoinProof) return framed;

                    byte[] plaintext = new byte[framed.Length - sizeof(int)];
                    Buffer.BlockCopy(framed, sizeof(int), plaintext, 0, plaintext.Length);
                    byte[] record = tcpCrypto.EncryptClientRecord(Client.singleton.ID, plaintext);
                    byte[] encrypted = new byte[sizeof(int) + record.Length];
                    Buffer.BlockCopy(BitConverter.GetBytes(record.Length), 0, encrypted, 0, sizeof(int));
                    Buffer.BlockCopy(record, 0, encrypted, sizeof(int), record.Length);
                    return encrypted;
                }

                private static Exception Finalizer(Exception __exception, bool __state)
                {
                    if (__state) System.Threading.Monitor.Exit(tcpSendGate);
                    return __exception;
                }
            }

            [HarmonyPatch(typeof(Client.TCP), "HandleData")]
            private static class SecureTcpReceivePatch
            {
                private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
                {
                    var readBytes = AccessTools.Method(
                        typeof(Packet), nameof(Packet.ReadBytes), new[] { typeof(int), typeof(bool) }) ??
                        AccessTools.Method(typeof(Packet), nameof(Packet.ReadBytes), new[] { typeof(int) });
                    var decrypt = AccessTools.Method(typeof(JoinPasswordPatch), nameof(DecryptTcpPacket));
                    var code = new List<CodeInstruction>(instructions);
                    if (readBytes == null || decrypt == null)
                        throw new InvalidOperationException("Could not locate H3MP's packet reader or secure TCP decoder.");
                    int index = code.FindIndex(instruction =>
                        (instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt) &&
                        Equals(instruction.operand, readBytes));
                    if (index < 0)
                        throw new InvalidOperationException("Could not locate H3MP's TCP frame extraction for secure transport.");
                    code.Insert(index + 1, new CodeInstruction(OpCodes.Call, decrypt));
                    return code;
                }
            }

            [HarmonyPatch(typeof(ISClient), "Connect")]
            private static class IndexConnectTargetPatch
            {
                private static void Prefix(string IP)
                {
                    indexTlsTargetHost = IP;
                    indexTlsStream = null;
                }
            }

            [HarmonyPatch(typeof(ISClient), "ConnectCallback")]
            private static class SecureIndexConnectPatch
            {
                private static bool Prefix(IAsyncResult result)
                {
                    if (Instance?.requireIndexTls?.Value != true) return true;
                    try
                    {
                        ISClient.socket.EndConnect(result);
                        var tls = new SslStream(ISClient.socket.GetStream(), false,
                            (sender, certificate, chain, errors) => certificate != null &&
                                errors == SslPolicyErrors.None);
                        string targetHost = string.IsNullOrEmpty(Instance?.indexTlsName?.Value)
                            ? indexTlsTargetHost
                            : Instance.indexTlsName.Value;
                        tls.AuthenticateAsClient(
                            targetHost, new X509CertificateCollection(), (SslProtocols)3072, true);
                        indexTlsStream = tls;
                        indexTlsWrites = new TlsWriteQueue(tls, ex =>
                        {
                            indexTlsStream = null;
                            if (Instance != null)
                                Instance.Logger.LogWarning("Authenticated index TCP write failed: " + ex.Message);
                            ISClient.Disconnect(false, 2);
                        });
                        ISClient.receivedData = new Packet();
                        if (indexHandleData == null)
                            throw new InvalidOperationException("Could not locate H3MP's index packet handler.");
                        BeginIndexTlsRead(tls);
                        Instance.Logger.LogInfo("H3MP index connection established using certificate-validated TLS.");
                    }
                    catch (Exception ex)
                    {
                        indexTlsStream = null;
                        Instance.Logger.LogWarning("H3MP index TLS authentication failed: " + ex.Message);
                        ISClient.Disconnect(false, 2);
                    }
                    return false;
                }
            }

            [HarmonyPatch(typeof(ISClient), "SendData")]
            private static class SecureIndexSendPatch
            {
                private static bool Prefix(Packet packet, bool overrideWelcome = false)
                {
                    SslStream tls = indexTlsStream;
                    if (tls == null)
                    {
                        if (Instance?.requireIndexTls?.Value == true) return false;
                        return true;
                    }
                    if (!ISClient.gotWelcome && !overrideWelcome) return false;
                    try
                    {
                        byte[] data = packet.ToArray();
                        TlsWriteQueue writes = indexTlsWrites;
                        if (writes == null)
                            throw new InvalidOperationException("The authenticated index writer is unavailable.");
                        lock (indexSendGate)
                        {
                            if (data.Length != packet.Length())
                                throw new InvalidDataException("H3MP attempted to send a malformed index frame.");
                            writes.Enqueue(data);
                        }
                    }
                    catch (Exception ex)
                    {
                        Instance.Logger.LogWarning("Could not send authenticated index data: " + ex.Message);
                        ISClient.Disconnect(false, 2);
                    }
                    return false;
                }
            }

            [HarmonyPatch(typeof(Client.UDP), "SendData")]
            private static class SecureUdpSendPatch
            {
                private static bool Prefix(Packet packet, Client.UDP __instance)
                {
                    if (udpCrypto == null) return true;
                    try
                    {
                        if (__instance.socket == null) return false;
                        byte[] datagram = udpCrypto.EncryptClientDatagram(
                            Client.singleton.ID, packet.ToArray());
                        if (datagram.Length > UdpMtu)
                        {
                            Instance.Logger.LogWarning("Dropped a UDP packet that exceeds the encrypted MTU.");
                            return false;
                        }
                        __instance.socket.BeginSend(datagram, datagram.Length, null, null);
                    }
                    catch (Exception ex)
                    {
                        Instance.Logger.LogWarning("Could not send authenticated UDP data: " + ex.Message);
                    }
                    return false;
                }
            }

            private static byte[] DecryptTcpPacket(byte[] record)
            {
                if (tcpCrypto == null)
                {
                    if (!secureGameHandshake) return record;
                    if (record.Length >= sizeof(int) &&
                        BitConverter.ToInt32(record, 0) == (int)ServerPackets.welcome &&
                        System.Threading.Interlocked.CompareExchange(ref welcomeFrameSeen, 1, 0) == 0)
                        return record;
                    throw new InvalidDataException("Received a server TCP frame before secure negotiation completed.");
                }
                if (tcpCrypto.TryDecryptServerRecord(Client.singleton.ID, record, out byte[] plaintext) ==
                    UdpDecryptStatus.Success)
                    return plaintext;

                if (Instance != null)
                    Instance.Logger.LogWarning("Dropped unauthenticated or replayed server TCP data.");
                throw new InvalidDataException("Received an unauthenticated or replayed server TCP record.");
            }

            private static bool ValidateGameCertificate(
                object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors errors)
            {
                if (certificate == null) return false;
                string pin = Instance?.gameCertificateSha256?.Value;
                if (!string.IsNullOrEmpty(pin) && !string.IsNullOrEmpty(pin.Trim()))
                    return FingerprintMatches(certificate, pin);
                if (errors == SslPolicyErrors.None) return true;
                return Instance != null && Instance.RequestOneTimeCertificateTrust(certificate, errors);
            }

            private static bool FingerprintMatches(X509Certificate certificate, string configured)
            {
                string expected = configured.Replace(":", "").Replace(" ", "").Trim();
                if (expected.Length != 64) return false;
                string actualHex = GetCertificateFingerprint(certificate);
                int difference = 0;
                for (int i = 0; i < expected.Length; i++)
                {
                    char c = expected[i];
                    if (!Uri.IsHexDigit(c)) return false;
                    difference |= char.ToUpperInvariant(c) ^ actualHex[i];
                }
                return difference == 0;
            }

            private static void BeginGameTlsRead(Client.TCP client, SslStream tls)
                => tls.BeginRead(client.receiveBuffer, 0, Client.dataBufferSize, GameTlsReadCallback,
                    new GameTlsReadState(client, tls));

            private static void GameTlsReadCallback(IAsyncResult result)
            {
                var state = (GameTlsReadState)result.AsyncState;
                try
                {
                    int count = state.Stream.EndRead(result);
                    if (count == 0)
                    {
                        Client.singleton.Disconnect(true, 1);
                        return;
                    }
                    byte[] data = new byte[count];
                    Buffer.BlockCopy(state.Client.receiveBuffer, 0, data, 0, count);
                    int handleCode = (int)gameHandleData.Invoke(state.Client, new object[] { data });
                    if (handleCode > 0) state.Client.receivedData.Reset(handleCode == 2);
                    BeginGameTlsRead(state.Client, state.Stream);
                }
                catch (Exception ex)
                {
                    Instance.Logger.LogError("Authenticated game TCP receive failed: " + ex.Message);
                    gameTlsStream = null;
                    Client.singleton.Disconnect(false, 2);
                }
            }

            private static void BeginIndexTlsRead(SslStream tls)
                => tls.BeginRead(ISClient.receiveBuffer, 0, ISClient.dataBufferSize, IndexTlsReadCallback, tls);

            private static void IndexTlsReadCallback(IAsyncResult result)
            {
                var tls = (SslStream)result.AsyncState;
                try
                {
                    int count = tls.EndRead(result);
                    if (count == 0)
                    {
                        ISClient.Disconnect(true, 1);
                        return;
                    }
                    byte[] data = new byte[count];
                    Buffer.BlockCopy(ISClient.receiveBuffer, 0, data, 0, count);
                    int handleCode = (int)indexHandleData.Invoke(null, new object[] { data });
                    if (handleCode > 0) ISClient.receivedData.Reset(handleCode == 2);
                    BeginIndexTlsRead(tls);
                }
                catch (Exception ex)
                {
                    Instance.Logger.LogWarning("Authenticated index receive failed: " + ex.Message);
                    indexTlsStream = null;
                    ISClient.Disconnect(false, 2);
                }
            }

            private sealed class GameTlsReadState
            {
                public Client.TCP Client { get; }
                public SslStream Stream { get; }
                public GameTlsReadState(Client.TCP client, SslStream stream)
                {
                    Client = client;
                    Stream = stream;
                }
            }

            [HarmonyPatch(typeof(ClientSend), "SendBatchedPackets")]
            private static class SecureUdpBatchPatch
            {
                private static bool Prefix()
                {
                    if (udpCrypto == null) return true;

                    var packets = new List<byte[]>();
                    lock (ClientSend.queuedPackets)
                    {
                        packets.AddRange(ClientSend.queuedPackets.Values);
                        ClientSend.queuedPackets.Clear();
                    }

                    const int maxBatchContent = UdpMtu - sizeof(int) - UdpSessionCrypto.MaxOverhead - sizeof(int);
                    Packet batch = new Packet((int)ClientPackets.batchedPacket);
                    foreach (byte[] packet in packets)
                    {
                        if (batch.Length() + packet.Length > maxBatchContent)
                        {
                            if (batch.Length() > sizeof(int))
                            {
                                batch.WriteLength();
                                Client.singleton.udp.SendData(batch);
                                batch.Dispose();
                                batch = new Packet((int)ClientPackets.batchedPacket);
                            }
                            if (batch.Length() + packet.Length > maxBatchContent)
                            {
                                Instance.Logger.LogWarning("Dropped a batched UDP packet that exceeds the encrypted MTU.");
                                continue;
                            }
                        }
                        batch.Write(packet);
                    }

                    if (batch.Length() > sizeof(int))
                    {
                        batch.WriteLength();
                        Client.singleton.udp.SendData(batch);
                    }
                    batch.Dispose();
                    return false;
                }
            }

            [HarmonyPatch(typeof(Client.UDP), "HandleData")]
            private static class SecureUdpReceivePatch
            {
                private static bool Prefix(ref byte[] data)
                {
                    if (udpCrypto == null) return true;
                    byte[] plaintext;
                    if (udpCrypto.TryDecryptServerDatagram(Client.singleton.ID, data, out plaintext) !=
                        UdpDecryptStatus.Success)
                    {
                        if (Instance != null)
                            Instance.Logger.LogWarning("Dropped unauthenticated or replayed server UDP data.");
                        return false;
                    }
                    data = plaintext;
                    return true;
                }
            }
        }

        [HarmonyPatch(typeof(TrackedItem), "InitItemType")]
        private static class TrackedItemPatch
        {
            private static void Postfix(TrackedItem __instance)
            {
                FVRFireArmAttachment attachment = __instance.dataObject as FVRFireArmAttachment;
                LaserLightAttachment laser = attachment != null
                    ? attachment.AttachmentInterface as LaserLightAttachment : null;
                if (laser == null || __instance.updateFunc == null) return;
                if (__instance.updateGivenFunc == null ||
                    __instance.updateFunc.Method.Name != "UpdateAttachment" ||
                    __instance.updateGivenFunc.Method.Name != "UpdateGivenAttachment")
                {
                    Instance.Logger.LogWarning("Laser attachment uses an unsupported H3MP item layout; leaving it unchanged.");
                    return;
                }
                if (__instance.attachmentInterfaceUpdateFunc != null ||
                    __instance.attachmentInterfaceUpdateGivenFunc != null ||
                    __instance.attachmentInterfaceDataSize != 0)
                {
                    Instance.Logger.LogWarning("Laser attachment already has an H3MP state handler; leaving it unchanged.");
                    return;
                }

                var sync = new AttachmentSync(__instance, laser, __instance.updateFunc);
                attachments.Add(__instance, sync);
                __instance.attachmentInterfaceDataSize = LaserState.Size;
                __instance.attachmentInterfaceUpdateFunc = sync.Write;
                __instance.attachmentInterfaceUpdateGivenFunc = sync.Apply;
                __instance.updateFunc = sync.Update;
            }
        }

        [HarmonyPatch(typeof(TrackedItem), "OnDestroy")]
        private static class TrackedItemDestroyPatch
        {
            private static void Prefix(TrackedItem __instance)
            {
                AttachmentSync sync;
                if (attachments.TryGetValue(__instance, out sync))
                {
                    sync.RestoreAutoToggle();
                    attachments.Remove(__instance);
                }
            }
        }

        private sealed class AttachmentSync
        {
            private readonly TrackedItem item;
            private readonly LaserLightAttachment laser;
            private readonly TrackedItem.UpdateData originalUpdate;
            private bool autoToggleDisabled;
            private bool previousAutoToggle;
            private bool receivedState;

            internal AttachmentSync(TrackedItem item, LaserLightAttachment laser, TrackedItem.UpdateData originalUpdate)
            {
                this.item = item;
                this.laser = laser;
                this.originalUpdate = originalUpdate;
            }

            internal bool Update()
            {
                RestoreAutoToggle();
                bool resized = false;
                byte[] data = item.itemData.data;
                if (data != null && data.Length < LaserState.Offset + LaserState.Size)
                {
                    Array.Resize(ref data, LaserState.Offset + LaserState.Size);
                    item.itemData.data = data;
                    resized = true;
                }
                return originalUpdate() | resized;
            }

            internal void Detach()
            {
                RestoreAutoToggle();
                if (item == null) return;
                if (item.updateFunc == Update) item.updateFunc = originalUpdate;
                if (item.attachmentInterfaceUpdateFunc == Write &&
                    item.attachmentInterfaceUpdateGivenFunc == Apply)
                {
                    item.attachmentInterfaceUpdateFunc = null;
                    item.attachmentInterfaceUpdateGivenFunc = null;
                    item.attachmentInterfaceDataSize = 0;
                }
            }

            internal void RestoreAutoToggle()
            {
                if (!autoToggleDisabled) return;
                if (laser != null) laser.UsesInteractionHeldToggle = previousAutoToggle;
                autoToggleDisabled = false;
                receivedState = false;
            }

            internal void Write(FVRFireArmAttachment attachment, ref bool modified)
            {
                modified |= LaserState.Write(item.itemData.data, laser.SettingsIndex,
                    laser.ColorSettingsIndex, laser.ZeroDistanceIndex);
            }

            internal void Apply(FVRFireArmAttachment attachment, byte[] data, ref bool modified)
            {
                int setting, color, zero;
                if (!LaserState.TryRead(data, out setting, out color, out zero)) return;
                if (laser.Settings == null || laser.ColorSettings == null || laser.ZeroDistanceValues == null ||
                    !LaserState.ValidIndex(setting, laser.Settings.Count) ||
                    !LaserState.ValidIndex(color, laser.ColorSettings.Count) ||
                    !LaserState.ValidIndex(zero, laser.ZeroDistanceValues.Length))
                {
                    Instance.Logger.LogWarning("Ignoring invalid laser attachment state.");
                    return;
                }
                if (!autoToggleDisabled)
                {
                    previousAutoToggle = laser.UsesInteractionHeldToggle;
                    laser.UsesInteractionHeldToggle = false;
                    autoToggleDisabled = true;
                }
                bool changed = laser.SettingsIndex != setting || laser.ColorSettingsIndex != color ||
                    laser.ZeroDistanceIndex != zero;
                if (!changed && receivedState) return;
                laser.SettingsIndex = setting;
                laser.ColorSettingsIndex = color;
                laser.ZeroDistanceIndex = zero;
                laser.UpdateParams();
                receivedState = true;
                modified |= changed;
            }
        }
    }
}
