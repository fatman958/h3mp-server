using System;
using System.Collections.Generic;
using BepInEx;
using FistVR;
using HarmonyLib;
using BepInEx.Configuration;
using H3MP;
using H3MP.Networking;
using H3MP.Tracking;
using H3MP.DedicatedServer.Net;

namespace H3MP.LaserSync
{
    [BepInPlugin("fatman958.h3mp.lasersync", "H3MP Laser Sync", "0.3.0")]
    [BepInDependency("VIP.TommySoucy.H3MP", BepInDependency.DependencyFlags.HardDependency)]
    public sealed class LaserSyncPlugin : BaseUnityPlugin
    {
        internal static LaserSyncPlugin Instance;
        private ConfigEntry<string> joinPassword;
        private static string joinChallenge = "";
        private static UdpSessionCrypto udpCrypto;
        private const int UdpMtu = 1300;
        private static readonly Dictionary<TrackedItem, AttachmentSync> attachments =
            new Dictionary<TrackedItem, AttachmentSync>();
        private Harmony harmony;

        private void Awake()
        {
            Instance = this;
            joinPassword = Config.Bind("Security", "JoinPassword", "",
                "Password required by servers that configure JoinPassword/JOIN_PASSWORD.");
            harmony = new Harmony("fatman958.h3mp.lasersync");
            harmony.PatchAll(typeof(LaserSyncPlugin).Assembly);
        }

        private void OnDestroy()
        {
            foreach (AttachmentSync sync in attachments.Values) sync.Detach();
            attachments.Clear();
            if (harmony != null) harmony.UnpatchSelf();
            Instance = null;
        }

        [HarmonyPatch(typeof(ClientHandle), "Welcome")]
        private static class WelcomeChallengePatch
        {
            private static void Prefix(Packet packet)
            {
                joinChallenge = "";
                udpCrypto = null;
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

                try
                {
                    using (var packet = new Packet((int)ClientPackets.welcomeReceived))
                    {
                        packet.Write(Client.singleton.ID);
                        packet.Write(Mod.config["Username"].ToString());
                        packet.Write(GameManager.scene);
                        packet.Write(GameManager.instance);
                        packet.Write(GM.CurrentPlayerBody.GetPlayerIFF());
                        packet.Write(GameManager.colorIndex);
                        if (!string.IsNullOrEmpty(joinChallenge))
                        {
                            using (var hmac = new System.Security.Cryptography.HMACSHA256(
                                System.Text.Encoding.UTF8.GetBytes(password)))
                            {
                                packet.Write(Convert.ToBase64String(hmac.ComputeHash(
                                    System.Text.Encoding.UTF8.GetBytes(joinChallenge))));
                            }
                            udpCrypto = UdpSessionCrypto.Derive(password, joinChallenge);
                            packet.Write(UdpSessionCrypto.Capability);
                        }
                        else
                        {
                            packet.Write(password);
                        }
                        ClientSend.SendTCPData(packet);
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
