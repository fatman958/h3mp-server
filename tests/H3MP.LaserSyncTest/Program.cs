using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using FistVR;
using HarmonyLib;
using H3MP.DedicatedServer.Net;
using H3MP.Networking;
using H3MP.LaserSync;
using H3MP.Tracking;
using UnityEngine;

int checks = 0;
void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new Exception("FAIL: " + message);
    Console.WriteLine("ok: " + message);
}

void Patch(string nestedType, string method, TrackedItem item)
{
    typeof(LaserSyncPlugin).GetNestedType(nestedType, BindingFlags.NonPublic)!
        .GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!
        .Invoke(null, new object[] { item });
}

var plugin = new LaserSyncPlugin();
LaserSyncPlugin.Instance = plugin;
var joinPatch = typeof(LaserSyncPlugin).GetNestedType("JoinPasswordPatch", BindingFlags.NonPublic)!;
typeof(LaserSyncPlugin).GetField("joinChallenge", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, "");
typeof(LaserSyncPlugin).GetField("joinPassword", BindingFlags.NonPublic | BindingFlags.Instance)!
    .SetValue(plugin, new BepInEx.Configuration.ConfigEntry<string>("test-password-that-is-long-enough"));
var welcomePrefix = joinPatch.GetMethod("Prefix", BindingFlags.NonPublic | BindingFlags.Static)!;
int disconnectsBeforeMissingChallenge = Client.singleton.DisconnectCount;
int sendsBeforeMissingChallenge = ClientSend.SendTcpCallCount;
welcomePrefix.Invoke(null, null);
Check(Client.singleton.DisconnectCount == disconnectsBeforeMissingChallenge + 1 &&
      ClientSend.SendTcpCallCount == sendsBeforeMissingChallenge &&
      plugin.Logger.Warnings.Count == 1 &&
      plugin.Logger.Warnings[0].Contains("refusing to send the join password"),
      "client refuses to send its join password when the server omits the challenge");
plugin.Logger.Warnings.Clear();

var receivePatch = joinPatch.GetNestedType("SecureTcpReceivePatch", BindingFlags.NonPublic)!;
var transpiler = receivePatch.GetMethod("Transpiler", BindingFlags.NonPublic | BindingFlags.Static)!;
var readBytes = typeof(Packet).GetMethod(nameof(Packet.ReadBytes), new[] { typeof(int), typeof(bool) })!;
var transpiled = ((IEnumerable<CodeInstruction>)transpiler.Invoke(null, new object[]
{
    new[] { new CodeInstruction(OpCodes.Callvirt, readBytes) }
})!).ToList();
var decryptTcp = joinPatch.GetMethod("DecryptTcpPacket", BindingFlags.NonPublic | BindingFlags.Static)!;
Check(transpiled.Count == 2 && transpiled[1].opcode == OpCodes.Call &&
      Equals(transpiled[1].operand, decryptTcp),
      "TCP receive transpiler inserts authenticated record decoding after H3MP extracts a frame");

var secureHandshakeField = typeof(LaserSyncPlugin).GetField(
    "secureGameHandshake", BindingFlags.NonPublic | BindingFlags.Static)!;
var welcomeSeenField = typeof(LaserSyncPlugin).GetField(
    "welcomeFrameSeen", BindingFlags.NonPublic | BindingFlags.Static)!;
secureHandshakeField.SetValue(null, true);
welcomeSeenField.SetValue(null, 0);
var decodeTcp = joinPatch.GetMethod("DecryptTcpPacket", BindingFlags.NonPublic | BindingFlags.Static)!;
byte[] clearWelcome = BitConverter.GetBytes((int)ServerPackets.welcome);
Check(((byte[])decodeTcp.Invoke(null, new object[] { clearWelcome })!).SequenceEqual(clearWelcome),
      "secure TCP permits its initial clear Welcome frame");
bool clearFrameRejected = false;
try { decodeTcp.Invoke(null, new object[] { BitConverter.GetBytes(1) }); }
catch (TargetInvocationException ex) when (ex.InnerException is InvalidDataException)
{
    clearFrameRejected = true;
}
Check(clearFrameRejected, "secure TCP rejects subsequent clear frames before key negotiation");
secureHandshakeField.SetValue(null, false);

var sendPatch = joinPatch.GetNestedType("SecureTcpSendPatch", BindingFlags.NonPublic)!;
var protectTcpFrame = sendPatch.GetMethod("ProtectTcpFrame", BindingFlags.NonPublic | BindingFlags.Static)!;
var tcpCryptoField = typeof(LaserSyncPlugin).GetField(
    "tcpCrypto", BindingFlags.NonPublic | BindingFlags.Static)!;
var sendingProofField = typeof(LaserSyncPlugin).GetField(
    "sendingJoinProof", BindingFlags.NonPublic | BindingFlags.Static)!;
const string tcpTestPassword = "laser-test-password-at-least-16-bytes";
const string tcpTestChallenge = "laser-test-challenge";
tcpCryptoField.SetValue(null, UdpSessionCrypto.Derive(tcpTestPassword, tcpTestChallenge, "TCP"));
Client.singleton.ID = 4;
byte[] joinProofFrame = BitConverter.GetBytes(4).Concat(BitConverter.GetBytes(1)).ToArray();
sendingProofField.SetValue(null, true);
Check(((byte[])protectTcpFrame.Invoke(null, new object[] { joinProofFrame })!).SequenceEqual(joinProofFrame),
      "the password proof stays plaintext inside TLS while receive keys are installed before sending");
sendingProofField.SetValue(null, false);
byte[] encryptedFrame = (byte[])protectTcpFrame.Invoke(null, new object[] { joinProofFrame })!;
var peerTcpCrypto = UdpSessionCrypto.Derive(tcpTestPassword, tcpTestChallenge, "TCP");
Check(BitConverter.ToInt32(encryptedFrame, 0) == encryptedFrame.Length - sizeof(int) &&
      peerTcpCrypto.TryDecryptClientRecord(Client.singleton.ID, encryptedFrame[sizeof(int)..],
          out byte[] decryptedTcpPayload) == UdpDecryptStatus.Success &&
      decryptedTcpPayload.SequenceEqual(joinProofFrame[sizeof(int)..]),
      "subsequent TCP frames use the already-installed authenticated record keys");
tcpCryptoField.SetValue(null, null);

var validateCertificate = joinPatch.GetMethod(
    "ValidateGameCertificate", BindingFlags.NonPublic | BindingFlags.Static)!;
var pinField = typeof(LaserSyncPlugin).GetField(
    "gameCertificateSha256", BindingFlags.NonPublic | BindingFlags.Instance)!;
var promptField = typeof(LaserSyncPlugin).GetField(
    "certificatePrompt", BindingFlags.NonPublic | BindingFlags.Instance)!;
var onGui = typeof(LaserSyncPlugin).GetMethod(
    "OnGUI", BindingFlags.NonPublic | BindingFlags.Instance)!;
using (RSA rsa = RSA.Create(2048))
{
    var request = new CertificateRequest(
        "CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    using var certificate = request.CreateSelfSigned(
        DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
    string pin = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
    pinField.SetValue(plugin, new BepInEx.Configuration.ConfigEntry<string>(pin));
    Check((bool)validateCertificate.Invoke(null, new object[]
          { null, certificate, null, System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors })!,
          "a matching SHA-256 certificate pin authenticates a self-signed game server");
    pinField.SetValue(plugin, new BepInEx.Configuration.ConfigEntry<string>(new string('0', 64)));
    Check(!(bool)validateCertificate.Invoke(null, new object[]
          { null, certificate, null, System.Net.Security.SslPolicyErrors.None })!,
          "a mismatched game-server certificate pin is rejected without an override prompt");
    pinField.SetValue(plugin, new BepInEx.Configuration.ConfigEntry<string>(""));
    Check((bool)validateCertificate.Invoke(null, new object[]
          { null, certificate, null, System.Net.Security.SslPolicyErrors.None })! &&
          promptField.GetValue(plugin) == null,
          "a normally trusted game-server certificate is accepted without prompting");

    Task<bool> acceptedCertificate = Task.Run(() => (bool)validateCertificate.Invoke(null, new object[]
    {
        null, certificate, null, System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors
    })!);
    Check(SpinWait.SpinUntil(() => promptField.GetValue(plugin) != null, TimeSpan.FromSeconds(2)),
          "an untrusted game-server certificate opens an explicit confirmation prompt");
    Check(!acceptedCertificate.Wait(50),
          "TLS validation remains pending until the user chooses an option");
    GUILayout.Labels.Clear();
    GUILayout.ClickButtonText = "Connect anyway";
    onGui.Invoke(plugin, null);
    GUILayout.ClickButtonText = null;
    Check(GUILayout.Labels.Any(label => label.Contains("CN=localhost")) &&
          GUILayout.Labels.Any(label => label.Contains(pin)),
          "the confirmation dialog displays the certificate subject and SHA-256 fingerprint");
    Check(acceptedCertificate.Wait(2000) && acceptedCertificate.Result,
          "the explicit Connect anyway button accepts only the current TLS connection");
    Check(promptField.GetValue(plugin) == null,
          "the certificate prompt is removed after the decision");

    Task<bool> cancelledCertificate = Task.Run(() => (bool)validateCertificate.Invoke(null, new object[]
    {
        null, certificate, null, System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch
    })!);
    Check(SpinWait.SpinUntil(() => promptField.GetValue(plugin) != null, TimeSpan.FromSeconds(2)),
          "certificate-name validation errors use the same explicit confirmation prompt");
    GUILayout.ClickButtonText = "Cancel";
    onGui.Invoke(plugin, null);
    GUILayout.ClickButtonText = null;
    Check(cancelledCertificate.Wait(2000) && !cancelledCertificate.Result,
          "the Cancel button rejects the TLS connection");
}
plugin.Logger.Warnings.Clear();

var ownerLaser = new LaserLightAttachment { SettingsIndex = 2, ColorSettingsIndex = 1, ZeroDistanceIndex = 2 };
var owner = new TrackedItem(new FVRFireArmAttachment { AttachmentInterface = ownerLaser });
Patch("TrackedItemPatch", "Postfix", owner);
Check(owner.updateFunc() && LaserState.TryRead(owner.itemData.data, out var mode, out var color, out var zero) &&
      mode == 2 && color == 1 && zero == 2, "owner emits a tracked-item snapshot");
Check(!owner.updateFunc(), "unchanged laser state does not request another update");

var remoteLaser = new LaserLightAttachment { UsesInteractionHeldToggle = true };
var remote = new TrackedItem(new FVRFireArmAttachment { AttachmentInterface = remoteLaser });
Patch("TrackedItemPatch", "Postfix", remote);
Check(remote.updateGivenFunc((byte[])owner.itemData.data.Clone()) && remoteLaser.SettingsIndex == 2 &&
      remoteLaser.ColorSettingsIndex == 1 && remoteLaser.ZeroDistanceIndex == 2 &&
      remoteLaser.UpdateCount == 1 && !remoteLaser.UsesInteractionHeldToggle,
      "remote snapshot applies vanilla settings and suppresses conflicting automatic changes");
Check(!remote.updateGivenFunc((byte[])owner.itemData.data.Clone()) && remoteLaser.UpdateCount == 1,
      "duplicate updates do not reapply the effect");

ownerLaser.SettingsIndex = 0;
ownerLaser.ColorSettingsIndex = 0;
ownerLaser.ZeroDistanceIndex = 0;
Check(owner.updateFunc(), "owner sends deactivation and settings changes");
Check(remote.updateGivenFunc((byte[])owner.itemData.data.Clone()) && remoteLaser.UpdateCount == 2,
      "remote applies deactivation");

var newcomerLaser = new LaserLightAttachment();
var newcomer = new TrackedItem(new FVRFireArmAttachment { AttachmentInterface = newcomerLaser });
Patch("TrackedItemPatch", "Postfix", newcomer);
newcomer.updateGivenFunc((byte[])owner.itemData.data.Clone());
Check(newcomerLaser.UpdateCount == 1, "initial default-valued state still initializes vanilla visuals");
newcomer.updateGivenFunc(new byte[17]);
Check(newcomerLaser.UpdateCount == 1, "legacy attachment snapshots do not change laser state");

var invalid = (byte[])owner.itemData.data.Clone();
LaserState.Write(invalid, 99, 0, 0);
remote.updateGivenFunc(invalid);
Check(remoteLaser.SettingsIndex == 0 && remoteLaser.UpdateCount == 2 && plugin.Logger.Warnings.Count == 1,
      "invalid remote indices are rejected and logged");

remote.updateGivenFunc(new byte[17]);
remote.updateFunc();
Check(remoteLaser.UsesInteractionHeldToggle && remote.itemData.data.Length >= LaserState.Offset + LaserState.Size,
      "ownership transfer restores automatic behavior and upgrades legacy state");
remote.updateGivenFunc((byte[])owner.itemData.data.Clone());
Check(remoteLaser.UpdateCount == 3 && !remoteLaser.UsesInteractionHeldToggle,
      "relinquishing control reapplies even an unchanged remote state");
Patch("TrackedItemDestroyPatch", "Prefix", remote);
Check(remoteLaser.UsesInteractionHeldToggle, "destroying tracking restores vanilla automatic behavior");

var incompatibleLaser = new LaserLightAttachment();
var incompatible = new TrackedItem(new FVRFireArmAttachment { AttachmentInterface = incompatibleLaser });
incompatible.attachmentInterfaceDataSize = 1;
Patch("TrackedItemPatch", "Postfix", incompatible);
Check(incompatible.attachmentInterfaceUpdateFunc == null && incompatible.attachmentInterfaceDataSize == 1 &&
      plugin.Logger.Warnings.Count == 2, "an existing attachment handler is left untouched and logged");

Console.WriteLine($"{checks} client-hook checks passed");
