using BepInEx;
using H3MP.Networking;
using System;
using System.Collections.Generic;

namespace H3MP.SideMod
{
    [BepInPlugin("fatman958.h3mp.sidefeatures", "H3MP Side Features", "2.3.0")]
    [BepInDependency("VIP.TommySoucy.H3MP", BepInDependency.DependencyFlags.HardDependency)]
    public sealed class SideModPlugin : BaseUnityPlugin
    {
        public const string ProtocolVersion = "2.3";
        public const string ModVersion = "2.3.0";

        private readonly Dictionary<string, int> _handlers = new Dictionary<string, int>();

        private static readonly string[] HandlerIDs =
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

        private void Awake()
        {
            H3MP.Mod.CustomPacketHandlerReceived += OnHandler;
            H3MP.Mod.GenericCustomPacketReceived += OnGenericHandler;
            foreach (string handlerID in HandlerIDs)
                ClientSend.RegisterCustomPacketType(handlerID);

            Logger.LogInfo("H3MP side features 2.3.0 loaded");
        }

        private void OnDestroy()
        {
            H3MP.Mod.CustomPacketHandlerReceived -= OnHandler;
            H3MP.Mod.GenericCustomPacketReceived -= OnGenericHandler;
        }

        private void OnHandler(string handlerID, int index)
        {
            _handlers[handlerID] = index;
        }

        private void OnGenericHandler(int clientID, string handlerID, Packet packet)
        {
        }

        private bool TryGetIndex(string handlerID, out int index)
        {
            if (_handlers.TryGetValue(handlerID, out index))
                return true;
            return H3MP.Mod.registeredCustomPacketIDs.TryGetValue(handlerID, out index);
        }

        public void NegotiateProtocol()
        {
            Send("h3mp.feature.protocol", packet =>
            {
                packet.Write(ModVersion);
                packet.Write(ProtocolVersion);
            });
        }

        public void SendChat(string text)
        {
            Send("h3mp.feature.chat", packet => packet.Write(text));
        }

        public void SubmitRun(string runId, int instance, int kills, int deaths,
            int holds, int tokens, long durationMs, bool completed)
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

        public void RequestProfile()
        {
            Send("h3mp.feature.profile.request", packet => { });
        }

        public void RequestLeaderboard(int limit)
        {
            Send("h3mp.feature.leaderboard.request", packet => packet.Write(limit));
        }

        public void SaveLoadout(string name, byte[] data)
        {
            Send("h3mp.feature.loadout.save", packet =>
            {
                packet.Write(name);
                packet.Write(Convert.ToBase64String(data));
            });
        }

        public void RequestLoadouts()
        {
            Send("h3mp.feature.loadout.request", packet => { });
        }

        public void SetSessionPause(int instance, bool paused)
        {
            Send("h3mp.feature.session.pause", packet =>
            {
                packet.Write(instance);
                packet.Write(paused);
            });
        }

        public void SetDynamicSettings(int instance, int difficulty, int enemyDensity,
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

        public void RequestOverlay(int instance)
        {
            Send("h3mp.feature.overlay.request", packet => packet.Write(instance));
        }

        private void Send(string handlerID, Action<Packet> write)
        {
            int index;
            if (!TryGetIndex(handlerID, out index))
                return;

            Packet packet = new Packet(index);
            write(packet);
            ClientSend.SendTCPData(packet, true);
        }
    }
}
