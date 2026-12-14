using H3MP.DedicatedServer.Net;
using H3MP.DedicatedServer.Protocol;

namespace H3MP.DedicatedServer.Handlers;

/// <summary>
/// Builders for server -> client packets. Field order mirrors upstream networking/ServerSend.cs;
/// change nothing here without checking the matching ClientHandle method in the mod.
/// </summary>
internal static class ServerSend
{
    // ---- helpers -------------------------------------------------------------------------

    private static void To(ClientConnection c, Packet p) => c.SendTcp(p.ToFramed());

    /// <summary>All joined players except <paramref name="exceptId"/> (use -1 for everyone).</summary>
    private static void ToAll(GameServer s, Packet p, int exceptId = -1)
    {
        byte[] framed = p.ToFramed();
        foreach (var c in s.Registered())
            if (c.Id != exceptId) c.SendTcp(framed);
    }

    // ---- connection / handshake ----------------------------------------------------------

    public static void Welcome(GameServer s, ClientConnection to)
    {
        var p = Packet.Create(ServerPackets.welcome)
            .Write($"Welcome to {Logger.Clean(s.Config.ServerName)}")
            .Write(to.Id)
            .Write((byte)s.Config.TickRate)
            .Write(s.Config.ColorByIFF)
            .Write(s.Config.NameplateMode)
            .Write(s.Config.RadarMode)
            .Write(s.Config.RadarColor);
        var maxHealthScenes = s.Config.MaxHealthByInstanceByScene
            .Select(scene => new
            {
                Scene = scene.Key,
                Instances = scene.Value
                    .Where(instance => instance.Value != null && float.IsFinite(instance.Value.Original))
                    .ToArray()
            })
            .Where(scene => scene.Instances.Length > 0)
            .ToArray();
        p.Write(maxHealthScenes.Length);
        foreach (var scene in maxHealthScenes)
        {
            p.Write(scene.Scene).Write(scene.Instances.Length);
            foreach (var instance in scene.Instances)
                p.Write(instance.Key).Write(instance.Value!.Original).Write(instance.Value.Index);
        }
        var customTypes = s.RegisteredCustomPacketTypes;
        p.Write(customTypes.Count);
        foreach (var kvp in customTypes)
            p.Write(kvp.Key).Write(kvp.Value);
        p.Write(s.SpectatorHosts.Count);
        foreach (int host in s.SpectatorHosts)
            p.Write(host);
        if (!string.IsNullOrEmpty(s.Config.JoinPassword) && s.Config.JoinChallengeEnabled)
        {
            if (to.JoinChallenge == null)
                to.JoinChallenge = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            p.Write(to.JoinChallenge);
        }
        To(to, p);
    }

    public static void SpawnPlayer(ClientConnection to, PlayerInfo player, bool join)
    {
        var p = Packet.Create(ServerPackets.spawnPlayer)
            .Write(player.Id)
            .Write(player.Username)
            .Write(player.Scene)
            .Write(player.Instance)
            .Write(player.IFF)
            .Write(player.ColorIndex)
            .Write(join);
        To(to, p);
    }

    public static void ConnectSync(ClientConnection to, bool inControl)
        => To(to, Packet.Create(ServerPackets.connectSync).Write(inControl));

    public static void ConnectionComplete(ClientConnection to)
        => To(to, Packet.Create(ServerPackets.connectionComplete));

    public static void Ping(ClientConnection to, long clientTime)
        => To(to, Packet.Create(ServerPackets.ping).Write(clientTime));

    public static void TrackedObject(GameServer server, int sourceId, string scene, int instance, byte[] body)
    {
        byte[] framed = Packet.Create(ServerPackets.trackedObject).WriteRaw(body).ToFramed();
        var recipients = new HashSet<int>(server.Rooms.In(scene, instance)) { sourceId };
        foreach (int id in recipients)
            server.GetConnection(id)?.SendTcp(framed);
    }

    public static void ClientDisconnect(GameServer s, int clientId)
        => ToAll(s, Packet.Create(ServerPackets.clientDisconnect).Write(clientId));

    public static void PlayerDamage(ClientConnection to, ReadOnlySpan<byte> body)
        => To(to, Packet.Create(ServerPackets.playerDamage).WriteRaw(body));

    public static void BreakableGlassDamage(ClientConnection to, int trackedId, ReadOnlySpan<byte> body)
        => To(to, Packet.Create(ServerPackets.breakableGlassDamage).Write(trackedId).WriteRaw(body));

    public static void ObjectControllerPacket(ClientConnection to, int serverPacketId, int trackedId, ReadOnlySpan<byte> body)
        => To(to, Packet.Create(serverPacketId).Write(trackedId).WriteRaw(body));

    public static void GiveObjectControl(GameServer s, int trackedId, int controller, IEnumerable<int> debounce)
    {
        var packet = Packet.Create(ServerPackets.giveObjectControl)
            .Write(trackedId)
            .Write(controller);
        int[] ids = debounce.ToArray();
        packet.Write(ids.Length);
        foreach (int id in ids) packet.Write(id);
        ToAll(s, packet);
    }

    public static void DestroyObject(GameServer s, int trackedId, bool removeFromList, int exceptClientId = -1)
        => ToAll(s, Packet.Create(ServerPackets.destroyObject).Write(trackedId).Write(removeFromList), exceptClientId);

    public static void ServerClosed(GameServer s)
        => ToAll(s, Packet.Create(ServerPackets.serverClosed));

    // ---- player state relays -------------------------------------------------------------

    public static void PlayerScene(GameServer s, int clientId, string scene)
        => ToAll(s, Packet.Create(ServerPackets.playerScene).Write(clientId).Write(scene), exceptId: clientId);

    public static void PlayerInstance(GameServer s, int clientId, int instance)
        => ToAll(s, Packet.Create(ServerPackets.playerInstance).Write(clientId).Write(instance), exceptId: clientId);

    public static void PlayerIFF(GameServer s, int clientId, int iff)
        => ToAll(s, Packet.Create(ServerPackets.playerIFF).Write(clientId).Write(iff), exceptId: clientId);

    public static void PlayerColor(GameServer s, int clientId, int colorIndex)
        => ToAll(s, Packet.Create(ServerPackets.playerColor).Write(clientId).Write(colorIndex), exceptId: clientId);

    // ---- Take & Hold ---------------------------------------------------------------

    private static void TNHToAll(GameServer s, Packet packet)
        => ToAll(s, packet);

    public static void RegisterCustomPacketType(GameServer s, string handlerID, int index)
        => ToAll(s, Packet.Create(ServerPackets.registerCustomPacketType).Write(handlerID).Write(index));

    public static void SpectatorHost(GameServer s, int clientId, bool enabled)
        => TNHToAll(s, Packet.Create(ServerPackets.spectatorHost).Write(clientId).Write(enabled));

    public static void SpectatorHostAssignment(GameServer s, int host, int controller, bool reassignment)
    {
        var packet = Packet.Create(ServerPackets.spectatorHostAssignment)
            .Write(host).Write(controller).Write(reassignment);
        if (host >= 0) s.GetConnection(host)?.SendTcp(packet.ToFramed());
        s.GetConnection(controller)?.SendTcp(packet.ToFramed());
    }

    public static void SpectatorHostOrderTNHHost(GameServer s, int host, bool onDeathSpectate)
        => s.GetConnection(host)?.SendTcp(Packet.Create(ServerPackets.spectatorHostOrderTNHHost)
            .Write(onDeathSpectate).ToFramed());

    public static void TNHSpectatorHostReady(GameServer s, int controller, int instance)
        => s.GetConnection(controller)?.SendTcp(Packet.Create(ServerPackets.TNHSpectatorHostReady)
            .Write(instance).ToFramed());

    public static void SpectatorHostStartTNH(GameServer s, int host)
        => s.GetConnection(host)?.SendTcp(Packet.Create(ServerPackets.spectatorHostStartTNH).ToFramed());

    public static void UnassignSpectatorHost(GameServer s, int host)
        => s.GetConnection(host)?.SendTcp(Packet.Create(ServerPackets.unassignSpectatorHost).ToFramed());

    public static void GiveUpSpectatorHost(GameServer s, int controller)
        => s.GetConnection(controller)?.SendTcp(Packet.Create(ServerPackets.giveUpSpectatorHost).ToFramed());

    public static void AddInstance(GameServer s, int instance)
        => TNHToAll(s, Packet.Create(ServerPackets.addInstance).Write(instance));

    public static void AddInstance(ClientConnection to, int instance)
        => To(to, Packet.Create(ServerPackets.addInstance).Write(instance));

    public static void InitTNHInstances(GameServer s, ClientConnection to)
    {
        var p = Packet.Create(ServerPackets.initTNHInstances);
        p.Write(s.TNHSessions.Count);
        foreach (var session in s.TNHSessions.Values)
            WriteTNHSession(p, session, full: true);
        To(to, p);
    }

    private static void WriteTNHSession(Packet p, TNHSession session, bool full)
    {
        p.Write(session.Instance)
         .Write(session.LetPeopleJoin)
         .Write(session.ProgressionSetting)
         .Write(session.HealthModeSetting)
         .Write(session.EquipmentModeSetting)
         .Write(session.TargetModeSetting)
         .Write(session.AiDifficultySetting)
         .Write(session.RadarModeSetting)
         .Write(session.ItemSpawnerMode)
         .Write(session.BackpackMode)
         .Write(session.HealthMultiplier)
         .Write(session.SosiggunReloadSetting)
         .Write(session.Seed)
         .Write(session.LevelId);

        var playerIds = session.PlayerIds.OrderBy(id => id).ToArray();
        p.Write(playerIds.Length);
        foreach (int id in playerIds) p.Write(id);
        p.Write(session.Initializer).Write(session.Controller);

        if (!full) return;
        p.Write(session.CurrentlyPlaying.Count);
        foreach (int id in session.CurrentlyPlaying.OrderBy(id => id)) p.Write(id);
        p.Write(session.Played.Count);
        foreach (int id in session.Played.OrderBy(id => id)) p.Write(id);
        p.Write(session.Dead.Count);
        foreach (int id in session.Dead.OrderBy(id => id)) p.Write(id);
        p.Write(session.TokenCount).Write(session.HoldOngoing).Write(session.HoldIndex)
         .Write(session.Level).Write(session.Phase);
        p.Write(session.ActiveSupplyPointIndices.Count);
        foreach (int id in session.ActiveSupplyPointIndices) p.Write(id);
        p.Write(session.RaisedBarriers.Count);
        foreach (int id in session.RaisedBarriers) p.Write(id);
        p.Write(session.RaisedBarrierPrefabIndices.Count);
        foreach (int id in session.RaisedBarrierPrefabIndices) p.Write(id);
    }

    public static void AddTNHInstance(GameServer s, TNHSession session)
    {
        var p = Packet.Create(ServerPackets.addTNHInstance);
        WriteTNHSession(p, session, full: false);
        TNHToAll(s, p);
    }

    public static void AddTNHCurrentlyPlaying(GameServer s, int instance, int playerId)
        => TNHToAll(s, Packet.Create(ServerPackets.addTNHCurrentlyPlaying).Write(playerId).Write(instance));

    public static void RemoveTNHCurrentlyPlaying(GameServer s, int instance, int playerId)
        => TNHToAll(s, Packet.Create(ServerPackets.removeTNHCurrentlyPlaying).Write(playerId).Write(instance));

    public static void SetTNHProgression(GameServer s, int instance, int value)
        => TNHToAll(s, Packet.Create(ServerPackets.setTNHProgression).Write(value).Write(instance));

    public static void SetTNHEquipment(GameServer s, int instance, int value)
        => TNHToAll(s, Packet.Create(ServerPackets.setTNHEquipment).Write(value).Write(instance));

    public static void SetTNHHealthMode(GameServer s, int instance, int value)
        => TNHToAll(s, Packet.Create(ServerPackets.setTNHHealthMode).Write(value).Write(instance));

    public static void SetTNHTargetMode(GameServer s, int instance, int value)
        => TNHToAll(s, Packet.Create(ServerPackets.setTNHTargetMode).Write(value).Write(instance));

    public static void SetTNHAIDifficulty(GameServer s, int instance, int value)
        => TNHToAll(s, Packet.Create(ServerPackets.setTNHAIDifficulty).Write(value).Write(instance));

    public static void SetTNHRadarMode(GameServer s, int instance, int value)
        => TNHToAll(s, Packet.Create(ServerPackets.setTNHRadarMode).Write(value).Write(instance));

    public static void SetTNHItemSpawnerMode(GameServer s, int instance, int value)
        => TNHToAll(s, Packet.Create(ServerPackets.setTNHItemSpawnerMode).Write(value).Write(instance));

    public static void SetTNHBackpackMode(GameServer s, int instance, int value)
        => TNHToAll(s, Packet.Create(ServerPackets.setTNHBackpackMode).Write(value).Write(instance));

    public static void SetTNHHealthMult(GameServer s, int instance, int value)
        => TNHToAll(s, Packet.Create(ServerPackets.setTNHHealthMult).Write(value).Write(instance));

    public static void SetTNHSosigGunReload(GameServer s, int instance, int value)
        => TNHToAll(s, Packet.Create(ServerPackets.setTNHSosigGunReload).Write(value).Write(instance));

    public static void SetTNHSeed(GameServer s, int instance, int value)
        => TNHToAll(s, Packet.Create(ServerPackets.setTNHSeed).Write(value).Write(instance));

    public static void SetTNHLevelId(GameServer s, int instance, string levelId)
        => TNHToAll(s, Packet.Create(ServerPackets.setTNHLevelID).Write(levelId).Write(instance));

    public static void SetTNHController(GameServer s, int instance, int controller)
        => TNHToAll(s, Packet.Create(ServerPackets.setTNHController).Write(instance).Write(controller));

    public static void TNHPlayerDied(GameServer s, int instance, int playerId)
        => TNHToAll(s, Packet.Create(ServerPackets.TNHPlayerDied).Write(instance).Write(playerId));

    public static void TNHAddTokens(GameServer s, int instance, int amount)
        => TNHToAll(s, Packet.Create(ServerPackets.TNHAddTokens).Write(instance).Write(amount));

    public static void TNHSosigKill(GameServer s, int instance, int trackedId)
        => TNHToAll(s, Packet.Create(ServerPackets.TNHSosigKill).Write(instance).Write(trackedId));

    public static void TNHHoldPointSystemNode(GameServer s, int instance, int level, int holdIndex)
        => TNHToAll(s, Packet.Create(ServerPackets.TNHHoldPointSystemNode).Write(instance).Write(level).Write(holdIndex));

    public static void TNHHoldBeginChallenge(GameServer s, int instance, bool fromController)
        => TNHToAll(s, Packet.Create(ServerPackets.TNHHoldBeginChallenge).Write(instance).Write(fromController));

    public static bool TNHHoldBeginChallengeRequest(GameServer s, int controller, int instance)
    {
        var connection = s.GetConnection(controller);
        if (connection is null) return false;
        To(connection, Packet.Create(ServerPackets.TNHHoldBeginChallenge).Write(instance).Write(false));
        return true;
    }

    public static void TNHSetLevel(GameServer s, int instance, int level)
        => TNHToAll(s, Packet.Create(ServerPackets.TNHSetLevel).Write(instance).Write(level));

    public static void TNHSetPhaseTake(GameServer s, int instance, int holdIndex, IEnumerable<int> supplyIndices, bool init)
    {
        int[] indices = supplyIndices.ToArray();
        var p = Packet.Create(ServerPackets.TNHSetPhaseTake).Write(instance).Write(holdIndex).Write(indices.Length);
        foreach (int index in indices) p.Write(index);
        p.Write(init);
        TNHToAll(s, p);
    }

    public static void TNHSetPhaseHold(GameServer s, int instance)
        => TNHToAll(s, Packet.Create(ServerPackets.TNHSetPhaseHold).Write(instance));

    public static void TNHHoldCompletePhase(GameServer s, int instance)
        => TNHToAll(s, Packet.Create(ServerPackets.TNHHoldCompletePhase).Write(instance));

    public static void TNHHoldPointFailOut(GameServer s, int instance)
        => TNHToAll(s, Packet.Create(ServerPackets.TNHHoldPointFailOut).Write(instance));

    public static void TNHHoldPointBeginPhase(GameServer s, int instance)
        => TNHToAll(s, Packet.Create(ServerPackets.TNHHoldPointBeginPhase).Write(instance));

    public static void TNHHoldPointCompleteHold(GameServer s, int instance)
        => TNHToAll(s, Packet.Create(ServerPackets.TNHHoldPointCompleteHold).Write(instance));

    public static void TNHSetPhaseComplete(GameServer s, int instance)
        => TNHToAll(s, Packet.Create(ServerPackets.TNHSetPhaseComplete).Write(instance));

    public static void TNHSetPhase(GameServer s, int instance, short phase)
        => TNHToAll(s, Packet.Create(ServerPackets.TNHSetPhase).Write(instance).Write(phase));

    public static void TNHHoldPointBeginAnalyzing(GameServer s, int instance, float countdown, IEnumerable<Vector3State> warpInData)
    {
        var values = warpInData.ToArray();
        var p = Packet.Create(ServerPackets.TNHHoldPointBeginAnalyzing).Write(instance).Write(countdown);
        p.Write((byte)Math.Min(values.Length, 255));
        foreach (var value in values.Take(255)) p.Write(new Vec3(value.X, value.Y, value.Z));
        TNHToAll(s, p);
    }

    public static void TNHHoldPointRaiseBarriers(GameServer s, int instance, IEnumerable<int> barriers, IEnumerable<int> prefabs)
    {
        int[] barrierIds = barriers.ToArray();
        int[] prefabIds = prefabs.ToArray();
        var p = Packet.Create(ServerPackets.TNHHoldPointRaiseBarriers).Write(instance).Write(barrierIds.Length);
        foreach (int id in barrierIds) p.Write(id);
        foreach (int id in prefabIds) p.Write(id);
        TNHToAll(s, p);
    }

    public static void TNHHoldIdentifyEncryption(GameServer s, int instance)
        => TNHToAll(s, Packet.Create(ServerPackets.TNHHoldIdentifyEncryption).Write(instance));

    public static void ResetTNH(GameServer s, int instance)
        => TNHToAll(s, Packet.Create(ServerPackets.resetTNH).Write(instance));

    public static void ReviveTNHPlayer(GameServer s, int instance, int playerId)
        => TNHToAll(s, Packet.Create(ServerPackets.reviveTNHPlayer).Write(playerId).Write(instance));

    public static void TNHInitializer(GameServer s, int instance, int initializer)
        => TNHToAll(s, Packet.Create(ServerPackets.TNHInitializer).Write(instance).Write(initializer));

    public static void TNHHostStartHold(GameServer s, int instance)
        => TNHToAll(s, Packet.Create(ServerPackets.TNHHostStartHold).Write(instance));

    public static bool TNHHostStartHoldRequest(GameServer s, int controller, int instance)
    {
        var connection = s.GetConnection(controller);
        if (connection is null) return false;
        To(connection, Packet.Create(ServerPackets.TNHHostStartHold).Write(instance));
        return true;
    }

    /// <summary>
    /// Relay a client's pose to everyone in its scene+instance over UDP. Upstream re-stamps the packet
    /// with the ServerPackets ID and inserts the sender's ID right after it; we rebuild the same bytes.
    /// </summary>
    public static void RelayPlayerState(GameServer s, PlayerInfo from, ReadOnlySpan<byte> body)
    {
        var room = s.Rooms.In(from.Scene, from.Instance);
        if (room.Count == 0 || (room.Count == 1 && room[0] == from.Id)) return;

        byte[] framed = Packet.Create(ServerPackets.playerState).Write(from.Id).WriteRaw(body).ToFramed();
        foreach (int id in room)
        {
            if (id == from.Id) continue;
            var target = s.GetConnection(id);
            if (target != null) s.QueueUdp(target, framed, from.StateKey);
        }
    }
}
