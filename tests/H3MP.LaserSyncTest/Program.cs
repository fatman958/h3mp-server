using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using FistVR;
using HarmonyLib;
using H3MP.Networking;
using H3MP.LaserSync;
using H3MP.Tracking;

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
