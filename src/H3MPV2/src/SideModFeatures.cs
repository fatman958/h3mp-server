using H3MP.Networking;
using System;
using System.Collections.Generic;

namespace H3MP
{
    public static class SideModFeatures
    {
        public const string ProtocolVersion = "2.3";
        public const string ModVersion = "2.3.0";

        public static readonly string[] HandlerIDs =
        {
            "h3mp.feature.protocol",
            "h3mp.feature.reconnect",
            "h3mp.feature.reconnect.token",
            "h3mp.feature.party.invite",
            "h3mp.feature.party.accept",
            "h3mp.feature.party",
            "h3mp.feature.chat",
            "h3mp.feature.vote",
            "h3mp.feature.run.submit",
            "h3mp.feature.profile.request",
            "h3mp.feature.profile",
            "h3mp.feature.leaderboard.request",
            "h3mp.feature.leaderboard",
            "h3mp.feature.loadout.save",
            "h3mp.feature.loadout.request",
            "h3mp.feature.loadout",
            "h3mp.feature.session.pause",
            "h3mp.feature.session.reset",
            "h3mp.feature.overlay.request",
            "h3mp.feature.overlay",
            "h3mp.feature.dynamic.settings",
            "h3mp.feature.admin.kick",
            "h3mp.feature.admin.ban"
        };

        public sealed class OverlayState
        {
            public int Instance;
            public bool Paused;
            public short Phase;
            public int HoldState;
            public int Controller;
            public int Tokens;
            public int Players;
        }

        public static bool ProtocolCompatible { get; private set; }
        public static string ReconnectToken { get; private set; } = "";
        public static OverlayState Overlay { get; private set; } = new OverlayState();
        public static readonly List<string> ChatLines = new List<string>();
        public static readonly Dictionary<int, string> PartyMembers = new Dictionary<int, string>();
        public static int PartyId { get; private set; } = -1;
        public static int PartyLeader { get; private set; } = -1;

        public static void Initialize()
        {
            foreach (string handlerID in HandlerIDs)
                ClientSend.RegisterCustomPacketType(handlerID);
            Mod.CustomPacketHandlerReceived -= OnHandlerReceived;
            Mod.CustomPacketHandlerReceived += OnHandlerReceived;
            Mod.GenericCustomPacketReceived -= OnGenericPacketReceived;
            Mod.GenericCustomPacketReceived += OnGenericPacketReceived;
        }

        private static void OnHandlerReceived(string handlerID, int index)
        {
            if (Mod.customPacketHandlers.Length <= index)
                Array.Resize(ref Mod.customPacketHandlers, index + 10);
            Mod.customPacketHandlers[index] = (clientID, packet) => HandleResponse(handlerID, packet);
        }

        private static void OnGenericPacketReceived(int clientID, string handlerID, Packet packet)
        {
            HandleResponse(handlerID, packet);
        }

        private static bool TryGetIndex(string handlerID, out int index)
        {
            return Mod.registeredCustomPacketIDs.TryGetValue(handlerID, out index);
        }

        private static void Send(string handlerID, Action<Packet> write)
        {
            if (!TryGetIndex(handlerID, out int index))
                return;
            using (Packet packet = new Packet(index))
            {
                write(packet);
                ClientSend.SendTCPData(packet, true);
            }
        }

        public static void NegotiateProtocol()
        {
            Send("h3mp.feature.protocol", packet =>
            {
                packet.Write(ModVersion);
                packet.Write(ProtocolVersion);
            });
        }

        public static void RequestReconnect(string token, int instance)
        {
            Send("h3mp.feature.reconnect", packet =>
            {
                packet.Write(token);
                packet.Write(instance);
            });
        }

        public static void InviteToParty(int targetPlayerId, string partyName)
        {
            Send("h3mp.feature.party.invite", packet =>
            {
                packet.Write(targetPlayerId);
                packet.Write(partyName);
            });
        }

        public static void AcceptParty(int partyId)
        {
            Send("h3mp.feature.party.accept", packet => packet.Write(partyId));
        }

        public static void SendChat(string text)
        {
            Send("h3mp.feature.chat", packet => packet.Write(text));
        }

        public static void SubmitRun(string runId, int instance, int kills, int deaths, int holds,
            int tokens, long durationMs, bool completed)
        {
            Send("h3mp.feature.run.submit", packet =>
            {
                packet.Write(runId);
                packet.Write(instance);
                packet.Write(kills);
                packet.Write(deaths);
                packet.Write(holds);
                packet.Write(tokens);
                packet.Write(durationMs);
                packet.Write(completed);
            });
        }

        public static void RequestProfile()
        {
            Send("h3mp.feature.profile.request", _ => { });
        }

        public static void RequestLeaderboard(int limit)
        {
            Send("h3mp.feature.leaderboard.request", packet => packet.Write(limit));
        }

        public static void SaveLoadout(string name, byte[] data)
        {
            Send("h3mp.feature.loadout.save", packet =>
            {
                packet.Write(name);
                packet.Write(Convert.ToBase64String(data));
            });
        }

        public static void RequestLoadouts()
        {
            Send("h3mp.feature.loadout.request", _ => { });
        }

        public static void SetSessionPause(int instance, bool paused)
        {
            Send("h3mp.feature.session.pause", packet =>
            {
                packet.Write(instance);
                packet.Write(paused);
            });
        }

        public static void ResetSession(int instance)
        {
            Send("h3mp.feature.session.reset", packet => packet.Write(instance));
        }

        public static void RequestOverlay(int instance)
        {
            Send("h3mp.feature.overlay.request", packet => packet.Write(instance));
        }

        public static void SetDynamicSettings(int instance, int difficulty, int enemyDensity,
            int ammoEconomy, int bossFrequency)
        {
            Send("h3mp.feature.dynamic.settings", packet =>
            {
                packet.Write(instance);
                packet.Write(difficulty);
                packet.Write(enemyDensity);
                packet.Write(ammoEconomy);
                packet.Write(bossFrequency);
            });
        }

        public static void KickPlayer(int targetPlayerId, string reason)
        {
            Send("h3mp.feature.admin.kick", packet =>
            {
                packet.Write(targetPlayerId);
                packet.Write(reason);
            });
        }

        public static void BanPlayer(int targetPlayerId, string reason)
        {
            Send("h3mp.feature.admin.ban", packet =>
            {
                packet.Write(targetPlayerId);
                packet.Write(reason);
            });
        }

        private static void HandleResponse(string handlerID, Packet packet)
        {
            switch (handlerID)
            {
                case "h3mp.feature.protocol":
                    ProtocolCompatible = packet.ReadBool();
                    packet.ReadString();
                    packet.ReadString();
                    break;
                case "h3mp.feature.reconnect.token":
                    ReconnectToken = packet.ReadString();
                    break;
                case "h3mp.feature.chat":
                    int sender = packet.ReadInt();
                    string text = packet.ReadString();
                    ChatLines.Add(sender + ": " + text);
                    if (ChatLines.Count > 100) ChatLines.RemoveRange(0, ChatLines.Count - 100);
                    break;
                case "h3mp.feature.overlay":
                    Overlay.Instance = packet.ReadInt();
                    Overlay.Paused = packet.ReadBool();
                    packet.ReadShort();
                    Overlay.HoldState = packet.ReadInt();
                    Overlay.Controller = packet.ReadInt();
                    Overlay.Tokens = packet.ReadInt();
                    Overlay.Players = packet.ReadInt();
                    break;
                case "h3mp.feature.party":
                    PartyId = packet.ReadInt();
                    PartyLeader = packet.ReadInt();
                    int count = packet.ReadInt();
                    PartyMembers.Clear();
                    for (int i = 0; i < count; i++)
                    {
                        int id = packet.ReadInt();
                        PartyMembers[id] = id.ToString();
                    }
                    break;
            }
        }
    }
}
