using H3MP.DedicatedServer.Net;
using H3MP.DedicatedServer.Protocol;

namespace H3MP.DedicatedServer.Handlers;

internal delegate void PacketHandler(GameServer server, ClientConnection from, Packet packet, int depth);

/// <summary>
/// Client -> server packet dispatch, indexed by ClientPackets ID (upstream: Server.packetHandlers).
/// Phase 1 implements the player/session packets. Everything else is reported as "unhandled" —
/// see docs/ROADMAP.md for the order to add the rest in.
/// </summary>
internal sealed class ClientHandlers
{
    private readonly PacketHandler?[] _table;

    public ClientHandlers()
    {
        int max = Enum.GetValues<ClientPackets>().Max(v => (int)v);
        _table = new PacketHandler?[max + 1];

        Register(ClientPackets.welcomeReceived, WelcomeReceived);
        Register(ClientPackets.ping, Ping);
        Register(ClientPackets.playerState, PlayerState);
        Register(ClientPackets.playerScene, PlayerScene);
        Register(ClientPackets.playerInstance, PlayerInstance);
        Register(ClientPackets.playerIFF, PlayerIFF);
        Register(ClientPackets.playerColor, PlayerColor);
        Register(ClientPackets.playerDamage, PlayerDamage);
        Register(ClientPackets.breakableGlassDamage, BreakableGlassDamage);
        Register(ClientPackets.roundSplode, RoundSplode);
        Register(ClientPackets.LAPD2019LoadBattery, LAPD2019LoadBattery);
        Register(ClientPackets.LAPD2019ExtractBattery, LAPD2019ExtractBattery);
        Register(ClientPackets.sosigVaporize, SosigVaporize);
        Register(ClientPackets.sosigSetIFF, (s, c, p) => SosigByteState(s, c, p, ClientPackets.sosigSetIFF));
        Register(ClientPackets.sosigSetOriginalIFF, (s, c, p) => SosigByteState(s, c, p, ClientPackets.sosigSetOriginalIFF));
        Register(ClientPackets.sosigSetBodyState, (s, c, p) => SosigByteState(s, c, p, ClientPackets.sosigSetBodyState));
        Register(ClientPackets.sosigSpeakState, (s, c, p) => SosigByteState(s, c, p, ClientPackets.sosigSpeakState));
        Register(ClientPackets.autoMeaterSetState, AutoMeaterSetState);
        Register(ClientPackets.autoMeaterSetBladesActive, AutoMeaterSetBladesActive);
        Register(ClientPackets.weaponFire, WeaponFire);
        Register(ClientPackets.remoteGunChamber, RemoteGunChamber);
        Register(
            ClientPackets.chamberRound,
            (s, c, p) => TrackedChamberLoad(s, c, p, ClientPackets.chamberRound));
        Register(
            ClientPackets.speedloaderChamberLoad,
            (s, c, p) => TrackedChamberLoad(s, c, p, ClientPackets.speedloaderChamberLoad));
        Register(
            ClientPackets.magazineAddRound,
            (s, c, p) => TrackedRoundAddition(s, c, p, ClientPackets.magazineAddRound));
        Register(
            ClientPackets.clipAddRound,
            (s, c, p) => TrackedRoundAddition(s, c, p, ClientPackets.clipAddRound));
        Register(ClientPackets.attachableFirearmFire, AttachableFirearmFire);
        Register(ClientPackets.sosigWeaponFire, SosigWeaponFire);
        Register(ClientPackets.carlGustafLatchSate, CarlGustafLatchState);
        Register(ClientPackets.carlGustafShellSlideSate, CarlGustafShellSlideState);
        Register(ClientPackets.sightFlipperState, SightFlipperState);
        Register(ClientPackets.sightRaiserState, SightRaiserState);
        Register(ClientPackets.LAPD2019Fire, LAPD2019Fire);
        Register(ClientPackets.gatlingGunFire, GatlingGunFire);
        Register(ClientPackets.flintlockWeaponBurnOffOuter, FlintlockWeaponBurnOffOuter);
        Register(ClientPackets.flintlockWeaponFire, FlintlockWeaponFire);
        Register(ClientPackets.nodeFire, NodeFire);
        Register(ClientPackets.integratedFirearmFire, IntegratedFirearmFire);
        Register(ClientPackets.breakActionWeaponFire, BreakActionWeaponFire);
        Register(ClientPackets.derringerFire, DerringerFire);
        Register(ClientPackets.revolverFire, (s, c, p) => RotaryWeaponFire(s, c, p, ClientPackets.revolverFire));
        Register(ClientPackets.revolvingShotgunFire, (s, c, p) => RotaryWeaponFire(s, c, p, ClientPackets.revolvingShotgunFire));
        Register(ClientPackets.singleActionRevolverFire, (s, c, p) => RotaryWeaponFire(s, c, p, ClientPackets.singleActionRevolverFire));
        Register(ClientPackets.leverActionFirearmFire, LeverActionFirearmFire);
        Register(ClientPackets.grappleGunFire, (s, c, p) => RotaryWeaponFire(s, c, p, ClientPackets.grappleGunFire));
        Register(ClientPackets.stingerLauncherFire, StingerLauncherFire);
        foreach (var packet in new[]
        {
            ClientPackets.sosigLinkDamage,
            ClientPackets.autoMeaterDamage,
            ClientPackets.autoMeaterHitZoneDamage,
            ClientPackets.encryptionDamage,
            ClientPackets.sosigWearableDamage,
            ClientPackets.encryptionSubDamage,
            ClientPackets.sosigWeaponDamage,
            ClientPackets.remoteMissileDamage,
            ClientPackets.stingerMissileDamage,
            ClientPackets.molotovDamage,
            ClientPackets.roundDamage,
            ClientPackets.gasCuboidDamage,
            ClientPackets.gasCuboidHandleDamage,
            ClientPackets.floaterDamage,
            ClientPackets.floaterCoreDamage,
            ClientPackets.hazeDamage,
        })
            Register(packet, (s, c, p) => s.RelayObjectControllerPacket(c, packet, p));
        Register(ClientPackets.batchedPacket, BatchedPackets);
        Register(ClientPackets.clientDisconnect, ClientDisconnect);
        Register(ClientPackets.trackedObject, (s, c, p) => s.HandleRegistryPacket(c, ClientPackets.trackedObject, p));
        Register(ClientPackets.trackedObjects, (s, c, p) => s.HandleRegistryPacket(c, ClientPackets.trackedObjects, p));
        Register(ClientPackets.objectUpdate, (s, c, p) => s.HandleRegistryPacket(c, ClientPackets.objectUpdate, p));
        Register(ClientPackets.giveObjectControl, (s, c, p) => s.HandleRegistryPacket(c, ClientPackets.giveObjectControl, p));
        Register(ClientPackets.destroyObject, (s, c, p) => s.HandleRegistryPacket(c, ClientPackets.destroyObject, p));
        Register(ClientPackets.objectParent, (s, c, p) => s.HandleRegistryPacket(c, ClientPackets.objectParent, p));
        Register(ClientPackets.objectScene, (s, c, p) => s.HandleRegistryPacket(c, ClientPackets.objectScene, p));
        Register(ClientPackets.objectInstance, (s, c, p) => s.HandleRegistryPacket(c, ClientPackets.objectInstance, p));
        Register(ClientPackets.IDConfirm, (s, c, p) => s.HandleRegistryPacket(c, ClientPackets.IDConfirm, p));
        Register(ClientPackets.updateObjectRequest, (s, c, p) => s.HandleRegistryPacket(c, ClientPackets.updateObjectRequest, p));
        Register(ClientPackets.DoneSendingUpdaToDateObjects, (s, c, p) => s.HandleRegistryPacket(c, ClientPackets.DoneSendingUpdaToDateObjects, p));
        Register(ClientPackets.DoneLoadingScene, (s, c, p) => s.HandleRegistryPacket(c, ClientPackets.DoneLoadingScene, p));
        Register(ClientPackets.addTNHInstance, AddTNHInstance);
        Register(ClientPackets.addInstance, AddInstance);
        Register(ClientPackets.addTNHCurrentlyPlaying, AddTNHCurrentlyPlaying);
        Register(ClientPackets.removeTNHCurrentlyPlaying, RemoveTNHCurrentlyPlaying);
        Register(ClientPackets.setTNHProgression, SetTNHProgression);
        Register(ClientPackets.setTNHEquipment, SetTNHEquipment);
        Register(ClientPackets.setTNHHealthMode, SetTNHHealthMode);
        Register(ClientPackets.setTNHTargetMode, SetTNHTargetMode);
        Register(ClientPackets.setTNHAIDifficulty, SetTNHAIDifficulty);
        Register(ClientPackets.setTNHRadarMode, SetTNHRadarMode);
        Register(ClientPackets.setTNHItemSpawnerMode, SetTNHItemSpawnerMode);
        Register(ClientPackets.setTNHBackpackMode, SetTNHBackpackMode);
        Register(ClientPackets.setTNHHealthMult, SetTNHHealthMult);
        Register(ClientPackets.setTNHSosigGunReload, SetTNHSosigGunReload);
        Register(ClientPackets.setTNHSeed, SetTNHSeed);
        Register(ClientPackets.setTNHLevelID, SetTNHLevelId);
        Register(ClientPackets.setTNHController, SetTNHController);
        Register(ClientPackets.TNHPlayerDied, TNHPlayerDied);
        Register(ClientPackets.TNHAddTokens, TNHAddTokens);
        Register(ClientPackets.TNHSosigKill, TNHSosigKill);
        Register(ClientPackets.TNHHoldPointSystemNode, TNHHoldPointSystemNode);
        Register(ClientPackets.TNHHoldBeginChallenge, TNHHoldBeginChallenge);
        Register(ClientPackets.TNHSetLevel, TNHSetLevel);
        Register(ClientPackets.TNHSetPhaseTake, TNHSetPhaseTake);
        Register(ClientPackets.TNHHoldCompletePhase, TNHHoldCompletePhase);
        Register(ClientPackets.TNHHoldPointFailOut, TNHHoldPointFailOut);
        Register(ClientPackets.TNHSetPhaseComplete, TNHSetPhaseComplete);
        Register(ClientPackets.TNHSetPhase, TNHSetPhase);
        Register(ClientPackets.TNHHoldPointBeginAnalyzing, TNHHoldPointBeginAnalyzing);
        Register(ClientPackets.TNHHoldPointRaiseBarriers, TNHHoldPointRaiseBarriers);
        Register(ClientPackets.TNHHoldIdentifyEncryption, TNHHoldIdentifyEncryption);
        Register(ClientPackets.TNHHoldPointBeginPhase, TNHHoldPointBeginPhase);
        Register(ClientPackets.TNHHoldPointCompleteHold, TNHHoldPointCompleteHold);
        Register(ClientPackets.TNHSetPhaseHold, TNHSetPhaseHold);
        Register(ClientPackets.resetTNH, ResetTNH);
        Register(ClientPackets.reviveTNHPlayer, ReviveTNHPlayer);
        Register(ClientPackets.requestTNHInit, RequestTNHInitialization);
        Register(ClientPackets.TNHInit, TNHInitializer);
        Register(ClientPackets.TNHHostStartHold, TNHHostStartHold);
        Register(ClientPackets.spectatorHost, SpectatorHost);
        Register(ClientPackets.requestSpectatorHost, RequestSpectatorHost);
        Register(ClientPackets.unassignSpectatorHost, UnassignSpectatorHost);
        Register(ClientPackets.spectatorHostOrderTNHHost, SpectatorHostOrderTNHHost);
        Register(ClientPackets.TNHSpectatorHostReady, TNHSpectatorHostReady);
        Register(ClientPackets.spectatorHostStartTNH, SpectatorHostStartTNH);
        Register(ClientPackets.reassignSpectatorHost, ReassignSpectatorHost);
        Register(ClientPackets.shatterableCrateSetHoldingHealth, ShatterableCrateSetHoldingHealth);
        Register(ClientPackets.shatterableCrateSetHoldingToken, ShatterableCrateSetHoldingToken);
        Register(ClientPackets.shatterableCrateSetUsesLoot, ShatterableCrateSetUsesLoot);
        Register(ClientPackets.shatterableCrateDamage, ShatterableCrateDamage);
        Register(ClientPackets.shatterableCrateDestroy, ShatterableCrateDestroy);
        Register(ClientPackets.registerCustomPacketType, RegisterCustomPacketType);
    }

    private void Register(ClientPackets id, Action<GameServer, ClientConnection, Packet> h)
        => _table[(int)id] = (s, c, p, _) => h(s, c, p);

    private void Register(ClientPackets id, PacketHandler h) => _table[(int)id] = h;

    public bool TryGet(int id, out PacketHandler handler)
    {
        handler = null!;
        if (id < 0 || id >= _table.Length || _table[id] == null) return false;
        handler = _table[id]!;
        return true;
    }

    // Sanity limits on untrusted strings (they end up in logs and are rebroadcast to other players).
    private const int MaxName = 64, MaxScene = 256;

    private static string ReadBounded(Packet p, int max, string what)
    {
        string s = p.ReadString();
        if (s.Length > max) throw new ProtocolException($"{what} too long ({s.Length} > {max}).");
        if (s.Any(char.IsControl)) throw new ProtocolException($"{what} contains control characters.");
        return s;
    }

    private static void RequireFinite(Vec3 value, string what)
    {
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z))
            throw new ProtocolException($"{what} contains a non-finite value.");
    }

    private static void RequireFinite(Quat value, string what)
    {
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) ||
            !float.IsFinite(value.Z) || !float.IsFinite(value.W))
            throw new ProtocolException($"{what} contains a non-finite value.");
    }

    private static TNHSession RequireTNH(GameServer s, int instance)
    {
        if (!s.TryGetTNHSession(instance, out var session))
            throw new ProtocolException($"unknown TNH instance {instance}.");
        return session;
    }

    private static void RequireMember(TNHSession session, int playerId)
    {
        if (!session.PlayerIds.Contains(playerId))
            throw new ProtocolException($"player {playerId} is not in TNH instance {session.Instance}.");
    }

    private static void RequireHost(TNHSession session, int playerId)
    {
        RequireMember(session, playerId);
        if (session.HostId != playerId)
            throw new ProtocolException($"player {playerId} is not host of TNH instance {session.Instance}.");
    }

    private static void RequireHost(TNHSession session, ClientConnection connection)
    {
        RequireHost(session, connection.Id);
        if (session.HostConnectionIdentity != connection.ConnectionIdentity)
            throw new ProtocolException($"connection is not the active host of TNH instance {session.Instance}.");
    }

    private static void RequireController(TNHSession session, int playerId)
    {
        RequireMember(session, playerId);
        if (session.Controller != playerId || !session.CurrentlyPlaying.Contains(playerId))
            throw new ProtocolException($"player {playerId} is not controller of TNH instance {session.Instance}.");
    }

    private static void RequireInitializer(TNHSession session, int playerId)
    {
        RequireMember(session, playerId);
        if (session.Initializer != playerId || !session.InitializationRequested)
            throw new ProtocolException($"player {playerId} is not the active initializer of TNH instance {session.Instance}.");
    }

    private static void RequireControllerOrInitializer(TNHSession session, int playerId)
    {
        if (session.Controller == playerId)
        {
            RequireController(session, playerId);
            return;
        }

        RequireInitializer(session, playerId);
    }

    private static int ReadBoundedSetting(Packet p, string name, int min = -1, int max = 1_000_000)
    {
        int value = p.ReadInt();
        if (value < min || value > max)
            throw new ProtocolException($"{name} out of range: {value}.");
        return value;
    }

    // ------------------------------------------------------------------------------------

    /// <summary>[int id][string username][string scene][int instance][int IFF][int colorIndex]</summary>
    private static void WelcomeReceived(GameServer s, ClientConnection c, Packet p)
    {
        if (c.Player != null) { s.Log.Warn($"Client {c.Id} sent welcomeReceived twice; ignoring."); return; }

        int claimedId = p.ReadInt();
        string username = ReadBounded(p, MaxName, "username");
        string scene = ReadBounded(p, MaxScene, "scene");
        int instance = p.ReadInt();
        int iff = p.ReadInt();
        int color = p.ReadInt();

        string? joinPassword = s.Config.JoinPassword;
        bool passwordVerified = string.IsNullOrEmpty(joinPassword);
        if (!string.IsNullOrEmpty(joinPassword))
        {
            if (p.UnreadLength < sizeof(int))
            {
                s.Log.Warn($"Client {c.Id} omitted the required join-password proof.");
                s.Disconnect(c, "missing join password");
                return;
            }
            string presented;
            try { presented = ReadBounded(p, 1024, "joinPassword"); }
            catch (ProtocolException)
            {
                s.Log.Warn($"Client {c.Id} sent a malformed join-password proof.");
                s.Disconnect(c, "invalid join password");
                return;
            }
            bool valid = false;
            if (s.Config.JoinChallengeEnabled && c.JoinChallenge != null)
            {
                using var hmac = new System.Security.Cryptography.HMACSHA256(System.Text.Encoding.UTF8.GetBytes(joinPassword));
                byte[] expected = hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes(c.JoinChallenge));
                byte[] actual;
                try { actual = Convert.FromBase64String(presented); }
                catch (FormatException) { actual = Array.Empty<byte>(); }
                valid = actual.Length == expected.Length &&
                    System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(expected, actual);
            }
            if (!valid)
            {
                s.Log.Warn($"Client {c.Id} supplied an invalid join password.");
                s.Disconnect(c, "invalid join password");
                return;
            }
            passwordVerified = true;
        }

        bool secureUdp = false;
        bool secureTcp = false;
        if (p.UnreadLength > 0)
        {
            string capability = ReadBounded(p, 64, "transport capability");
            if (capability == UdpSessionCrypto.SecureCapability)
            {
                secureUdp = true;
                secureTcp = true;
            }
            else if (capability == UdpSessionCrypto.Capability)
                secureUdp = true;
            else
                throw new ProtocolException($"unsupported transport capability \"{capability}\".");
        }
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in welcomeReceived.");

        if (s.Config.UdpEncryptionRequired && !secureUdp)
        {
            s.Log.Warn($"Client {c.Id} does not support required authenticated UDP.");
            s.Disconnect(c, "secure UDP is required; update the H3MP client extension");
            return;
        }
        if (s.Config.TcpEncryptionRequired && !secureTcp)
        {
            s.Log.Warn($"Client {c.Id} does not support required authenticated TCP.");
            s.Disconnect(c, "secure TCP is required; update the H3MP client extension");
            return;
        }
        if (secureUdp || secureTcp)
        {
            if (!passwordVerified || string.IsNullOrEmpty(joinPassword) ||
                !s.Config.JoinChallengeEnabled || c.JoinChallenge == null)
            {
                s.Log.Warn($"Client {c.Id} advertised secure transport without a verified challenge proof.");
                s.Disconnect(c, "secure transport negotiation failed");
                return;
            }
            if (System.Text.Encoding.UTF8.GetByteCount(joinPassword) < 16)
            {
                s.Log.Warn($"Client {c.Id} attempted secure transport with a join password shorter than 16 UTF-8 bytes.");
                s.Disconnect(c, "secure transport requires a stronger join password");
                return;
            }
            if (secureUdp)
                c.UdpCrypto = UdpSessionCrypto.Derive(joinPassword, c.JoinChallenge, "UDP");
            if (secureTcp)
                c.TcpCrypto = UdpSessionCrypto.Derive(joinPassword, c.JoinChallenge, "TCP");
        }

        if (claimedId != c.Id)
            s.Log.Warn($"Client in slot {c.Id} claims ID {claimedId}; using {c.Id}.");

        s.RegisterPlayer(c, username, scene, instance, iff, color);
    }

    /// <summary>[long clientTimeMs] — echoed back so the client can compute round-trip time.</summary>
    private static void Ping(GameServer s, ClientConnection c, Packet p)
    {
        long timestamp = p.ReadLong();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in ping.");
        ServerSend.Ping(c, timestamp);
    }

    /// <summary>
    /// 10 x (Vector3|Quaternion) pose, float health, int maxHealth, short extraLen, extra bytes.
    /// Parsed fully (so malformed packets are dropped, not relayed), then the original body is relayed.
    /// </summary>
    private static void PlayerState(GameServer s, ClientConnection c, Packet p)
    {
        var player = c.Player!;
        byte[] body = p.PeekRemaining().ToArray();

        var pos = p.ReadVector3(); var rot = p.ReadQuaternion();
        var headPos = p.ReadVector3(); var headRot = p.ReadQuaternion();
        var torsoPos = p.ReadVector3(); var torsoRot = p.ReadQuaternion();
        var lPos = p.ReadVector3(); var lRot = p.ReadQuaternion();
        var rPos = p.ReadVector3(); var rRot = p.ReadQuaternion();
        float health = p.ReadFloat();
        int maxHealth = p.ReadInt();
        short extraLen = p.ReadShort();
        if (!float.IsFinite(health)) throw new ProtocolException("health is not finite.");
        if (extraLen < 0 || extraLen != p.UnreadLength) throw new ProtocolException($"bad additional-data length {extraLen}.");
        p.ReadBytes(extraLen);

        RequireFinite(pos, "position");
        RequireFinite(rot, "rotation");
        RequireFinite(headPos, "head position");
        RequireFinite(headRot, "head rotation");
        RequireFinite(torsoPos, "torso position");
        RequireFinite(torsoRot, "torso rotation");
        RequireFinite(lPos, "left-hand position");
        RequireFinite(lRot, "left-hand rotation");
        RequireFinite(rPos, "right-hand position");
        RequireFinite(rRot, "right-hand rotation");

        player.Position = pos; player.Rotation = rot;
        player.HeadPos = headPos; player.HeadRot = headRot;
        player.TorsoPos = torsoPos; player.TorsoRot = torsoRot;
        player.LeftHandPos = lPos; player.LeftHandRot = lRot;
        player.RightHandPos = rPos; player.RightHandRot = rRot;
        player.Health = health; player.MaxHealth = maxHealth;

        ServerSend.RelayPlayerState(s, player, body);
    }

    /// <summary>[string scene]</summary>
    private static void PlayerScene(GameServer s, ClientConnection c, Packet p)
    {
        var player = c.Player!;
        string scene = ReadBounded(p, MaxScene, "scene");
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in playerScene.");
        s.MovePlayer(player, scene, player.Instance);
        ServerSend.PlayerScene(s, player.Id, scene);
        s.RequestObjectSync(c);
    }

    /// <summary>[int instance][bool wasLoading]</summary>
    private static void PlayerInstance(GameServer s, ClientConnection c, Packet p)
    {
        var player = c.Player!;
        int instance = p.ReadInt();
        bool wasLoading = p.ReadBool();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in playerInstance.");
        s.MovePlayer(player, player.Scene, instance);
        ServerSend.PlayerInstance(s, player.Id, instance);
        if (!wasLoading)
            s.RequestObjectSync(c);
    }

    /// <summary>[int IFF]</summary>
    private static void PlayerIFF(GameServer s, ClientConnection c, Packet p)
    {
        int iff = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in playerIFF.");
        c.Player!.IFF = iff;
        ServerSend.PlayerIFF(s, c.Id, iff);
    }

    /// <summary>[int playerId][int colorIndex]</summary>
    private static void PlayerColor(GameServer s, ClientConnection c, Packet p)
    {
        int id = p.ReadInt();
        int index = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in playerColor.");
        // Upstream lets the host recolor anyone; with no host here, a client may only set its own.
        if (id != c.Id) { s.Log.Debug($"Client {c.Id} tried to set color of player {id}; ignored."); return; }
        c.Player!.ColorIndex = index;
        ServerSend.PlayerColor(s, c.Id, index);
    }

    /// <summary>[int targetPlayerId][opaque upstream Damage fields]</summary>
    private static void PlayerDamage(GameServer s, ClientConnection c, Packet p)
        => s.RelayPlayerDamage(c, p.ReadInt(), p.PeekRemaining());

    /// <summary>[int trackedId][opaque upstream Damage fields], delivered to the object's controller.</summary>
    private static void BreakableGlassDamage(GameServer s, ClientConnection c, Packet p)
        => s.RelayBreakableGlassDamage(c, p.ReadInt(), p.PeekRemaining());

    private static void RoundSplode(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = ReadFiniteFloat(p, ClientPackets.roundSplode);
        _ = p.ReadBool();
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in roundSplode.");

        s.RelayTrackedRoomPacket(c, ClientPackets.roundSplode, trackedId, fields);
    }

    private static void LAPD2019ExtractBattery(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in LAPD2019ExtractBattery.");

        s.RelayTrackedRoomPacket(c, ClientPackets.LAPD2019ExtractBattery, trackedId, fields);
    }

    private static void LAPD2019LoadBattery(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        int batteryTrackedId = p.ReadInt();
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in LAPD2019LoadBattery.");

        s.RelayTrackedRoomPacketForObjects(
            c, ClientPackets.LAPD2019LoadBattery, trackedId, batteryTrackedId, fields);
    }

    private static void SosigVaporize(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = p.ReadByte();
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in sosigVaporize.");

        s.RelayTrackedRoomPacket(c, ClientPackets.sosigVaporize, trackedId, fields);
    }

    private static void SosigByteState(GameServer s, ClientConnection c, Packet p, ClientPackets packet)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = p.ReadByte();
        if (p.UnreadLength != 0)
            throw new ProtocolException($"trailing bytes in {packet}.");

        s.RelayTrackedRoomPacket(c, packet, trackedId, fields);
    }

    private static void AutoMeaterSetState(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = p.ReadByte();
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in autoMeaterSetState.");

        s.RelayTrackedRoomPacket(c, ClientPackets.autoMeaterSetState, trackedId, fields);
    }

    private static void AutoMeaterSetBladesActive(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = p.ReadBool();
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in autoMeaterSetBladesActive.");

        s.RelayTrackedRoomPacket(c, ClientPackets.autoMeaterSetBladesActive, trackedId, fields);
    }

    private static void WeaponFire(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = p.ReadShort();
        _ = p.ReadShort();
        int positions = p.ReadByte();
        for (int i = 0; i < positions; i++)
        {
            ReadFiniteVector3(p, ClientPackets.weaponFire);
            ReadFiniteVector3(p, ClientPackets.weaponFire);
        }
        _ = p.ReadInt();
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in weaponFire.");

        s.RelayTrackedRoomPacket(c, ClientPackets.weaponFire, trackedId, fields);
    }

    private static void ReadFiniteVector3(Packet p, ClientPackets packet)
    {
        float x = p.ReadFloat();
        float y = p.ReadFloat();
        float z = p.ReadFloat();
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
            throw new ProtocolException($"non-finite vector in {packet}.");
    }

    private static float ReadFiniteFloat(Packet p, ClientPackets packet)
    {
        float value = p.ReadFloat();
        if (!float.IsFinite(value))
            throw new ProtocolException($"non-finite float in {packet}.");
        return value;
    }

    private static void RemoteGunChamber(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = p.ReadShort();
        _ = p.ReadShort();
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in remoteGunChamber.");

        s.RelayTrackedRoomPacket(c, ClientPackets.remoteGunChamber, trackedId, fields);
    }

    private static void TrackedChamberLoad(GameServer s, ClientConnection c, Packet p, ClientPackets packet)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = p.ReadShort();
        _ = p.ReadByte();
        if (p.UnreadLength != 0)
            throw new ProtocolException($"trailing bytes in {packet}.");

        s.RelayTrackedRoomPacket(c, packet, trackedId, fields);
    }

    private static void TrackedRoundAddition(GameServer s, ClientConnection c, Packet p, ClientPackets packet)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = p.ReadShort();
        if (p.UnreadLength != 0)
            throw new ProtocolException($"trailing bytes in {packet}.");

        s.RelayTrackedRoomPacket(c, packet, trackedId, fields);
    }

    private static void CarlGustafLatchState(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = p.ReadByte();
        _ = p.ReadByte();
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in carlGustafLatchSate.");

        s.RelayTrackedRoomPacket(c, ClientPackets.carlGustafLatchSate, trackedId, fields);
    }

    private static void CarlGustafShellSlideState(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = p.ReadByte();
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in carlGustafShellSlideSate.");

        s.RelayTrackedRoomPacket(c, ClientPackets.carlGustafShellSlideSate, trackedId, fields);
    }

    private static void SightFlipperState(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        int index = p.ReadInt();
        _ = p.ReadBool();
        if (index < 0)
            throw new ProtocolException("negative index in sightFlipperState.");
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in sightFlipperState.");

        s.RelayTrackedRoomPacket(c, ClientPackets.sightFlipperState, trackedId, fields);
    }

    private static void SightRaiserState(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        int index = p.ReadInt();
        _ = p.ReadByte();
        if (index < 0)
            throw new ProtocolException("negative index in sightRaiserState.");
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in sightRaiserState.");

        s.RelayTrackedRoomPacket(c, ClientPackets.sightRaiserState, trackedId, fields);
    }

    private static void AttachableFirearmFire(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = p.ReadShort();
        _ = p.ReadShort();
        _ = p.ReadBool();
        int positions = p.ReadByte();
        for (int i = 0; i < positions; i++)
        {
            ReadFiniteVector3(p, ClientPackets.attachableFirearmFire);
            ReadFiniteVector3(p, ClientPackets.attachableFirearmFire);
        }
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in attachableFirearmFire.");

        s.RelayTrackedRoomPacket(c, ClientPackets.attachableFirearmFire, trackedId, fields);
    }

    private static void SosigWeaponFire(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        float recoilMultiplier = ReadFiniteFloat(p, ClientPackets.sosigWeaponFire);
        int positions = p.ReadByte();
        for (int i = 0; i < positions; i++)
        {
            ReadFiniteVector3(p, ClientPackets.sosigWeaponFire);
            ReadFiniteVector3(p, ClientPackets.sosigWeaponFire);
        }
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in sosigWeaponFire.");

        s.RelayTrackedRoomPacket(c, ClientPackets.sosigWeaponFire, trackedId, fields);
    }

    private static void LAPD2019Fire(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = p.ReadInt();
        _ = p.ReadShort();
        _ = p.ReadShort();
        int positions = p.ReadByte();
        for (int i = 0; i < positions; i++)
        {
            ReadFiniteVector3(p, ClientPackets.LAPD2019Fire);
            ReadFiniteVector3(p, ClientPackets.LAPD2019Fire);
        }
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in LAPD2019Fire.");

        s.RelayTrackedRoomPacket(c, ClientPackets.LAPD2019Fire, trackedId, fields);
    }

    private static void FlintlockWeaponFire(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        int loadedElementCount = p.ReadByte();
        for (int i = 0; i < loadedElementCount; i++)
        {
            _ = p.ReadByte();
            _ = ReadFiniteFloat(p, ClientPackets.flintlockWeaponFire);
            _ = p.ReadInt();
        }
        _ = p.ReadBool();
        _ = ReadFiniteFloat(p, ClientPackets.flintlockWeaponFire);
        int positions = p.ReadByte();
        for (int i = 0; i < positions; i++)
        {
            ReadFiniteVector3(p, ClientPackets.flintlockWeaponFire);
            ReadFiniteVector3(p, ClientPackets.flintlockWeaponFire);
        }
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in flintlockWeaponFire.");

        s.RelayTrackedRoomPacket(c, ClientPackets.flintlockWeaponFire, trackedId, fields);
    }

    private static void FlintlockWeaponBurnOffOuter(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        int loadedElementCount = p.ReadByte();
        for (int i = 0; i < loadedElementCount; i++)
        {
            _ = p.ReadByte();
            _ = ReadFiniteFloat(p, ClientPackets.flintlockWeaponBurnOffOuter);
        }
        _ = p.ReadInt();
        _ = p.ReadBool();
        _ = ReadFiniteFloat(p, ClientPackets.flintlockWeaponBurnOffOuter);
        int positions = p.ReadByte();
        for (int i = 0; i < positions; i++)
        {
            ReadFiniteVector3(p, ClientPackets.flintlockWeaponBurnOffOuter);
            ReadFiniteVector3(p, ClientPackets.flintlockWeaponBurnOffOuter);
        }
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in flintlockWeaponBurnOffOuter.");

        s.RelayTrackedRoomPacket(c, ClientPackets.flintlockWeaponBurnOffOuter, trackedId, fields);
    }

    private static void NodeFire(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = ReadFiniteFloat(p, ClientPackets.nodeFire);
        ReadFiniteVector3(p, ClientPackets.nodeFire);
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in nodeFire.");

        s.RelayTrackedRoomPacket(c, ClientPackets.nodeFire, trackedId, fields);
    }

    private static void IntegratedFirearmFire(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = p.ReadShort();
        _ = p.ReadShort();
        int positions = p.ReadByte();
        for (int i = 0; i < positions; i++)
        {
            ReadFiniteVector3(p, ClientPackets.integratedFirearmFire);
            ReadFiniteVector3(p, ClientPackets.integratedFirearmFire);
        }
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in integratedFirearmFire.");

        s.RelayTrackedRoomPacket(c, ClientPackets.integratedFirearmFire, trackedId, fields);
    }

    private static void BreakActionWeaponFire(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = p.ReadShort();
        _ = p.ReadShort();
        _ = p.ReadByte();
        int positions = p.ReadByte();
        for (int i = 0; i < positions; i++)
        {
            ReadFiniteVector3(p, ClientPackets.breakActionWeaponFire);
            ReadFiniteVector3(p, ClientPackets.breakActionWeaponFire);
        }
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in breakActionWeaponFire.");

        s.RelayTrackedRoomPacket(c, ClientPackets.breakActionWeaponFire, trackedId, fields);
    }

    private static void DerringerFire(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = p.ReadShort();
        _ = p.ReadShort();
        _ = p.ReadByte();
        int positions = p.ReadByte();
        for (int i = 0; i < positions; i++)
        {
            ReadFiniteVector3(p, ClientPackets.derringerFire);
            ReadFiniteVector3(p, ClientPackets.derringerFire);
        }
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in derringerFire.");

        s.RelayTrackedRoomPacket(c, ClientPackets.derringerFire, trackedId, fields);
    }

    private static void RotaryWeaponFire(GameServer s, ClientConnection c, Packet p, ClientPackets packet)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = p.ReadShort();
        _ = p.ReadShort();
        _ = p.ReadByte();
        int positions = p.ReadByte();
        for (int i = 0; i < positions; i++)
        {
            ReadFiniteVector3(p, packet);
            ReadFiniteVector3(p, packet);
        }
        if (p.UnreadLength != 0)
            throw new ProtocolException($"trailing bytes in {packet}.");

        s.RelayTrackedRoomPacket(c, packet, trackedId, fields);
    }

    private static void LeverActionFirearmFire(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        _ = p.ReadShort();
        _ = p.ReadShort();
        _ = p.ReadBool();
        int positions = p.ReadByte();
        for (int i = 0; i < positions; i++)
        {
            ReadFiniteVector3(p, ClientPackets.leverActionFirearmFire);
            ReadFiniteVector3(p, ClientPackets.leverActionFirearmFire);
        }
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in leverActionFirearmFire.");

        s.RelayTrackedRoomPacket(c, ClientPackets.leverActionFirearmFire, trackedId, fields);
    }

    private static void StingerLauncherFire(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        ReadFiniteVector3(p, ClientPackets.stingerLauncherFire);
        ReadFiniteVector3(p, ClientPackets.stingerLauncherFire);
        ReadFiniteQuaternion(p, ClientPackets.stingerLauncherFire);
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in stingerLauncherFire.");

        s.RelayTrackedRoomPacket(c, ClientPackets.stingerLauncherFire, trackedId, fields);
    }

    private static void GatlingGunFire(GameServer s, ClientConnection c, Packet p)
    {
        byte[] fields = p.PeekRemaining().ToArray();
        int trackedId = p.ReadInt();
        ReadFiniteVector3(p, ClientPackets.gatlingGunFire);
        ReadFiniteQuaternion(p, ClientPackets.gatlingGunFire);
        ReadFiniteVector3(p, ClientPackets.gatlingGunFire);
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in gatlingGunFire.");

        s.RelayTrackedRoomPacket(c, ClientPackets.gatlingGunFire, trackedId, fields);
    }

    private static void ReadFiniteQuaternion(Packet p, ClientPackets packet)
    {
        float x = p.ReadFloat();
        float y = p.ReadFloat();
        float z = p.ReadFloat();
        float w = p.ReadFloat();
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z) || !float.IsFinite(w))
            throw new ProtocolException($"non-finite quaternion in {packet}.");
    }

    private static void AddInstance(GameServer s, ClientConnection c, Packet p)
    {
        if (p.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in addInstance.");
        int instance = s.AllocateStandaloneInstance();
        ServerSend.AddInstance(s, instance);
    }

    private static void AddTNHInstance(GameServer s, ClientConnection c, Packet p)
    {
        int hostId = p.ReadInt();
        bool letPeopleJoin = p.ReadBool();
        int progression = p.ReadInt();
        int healthMode = p.ReadInt();
        int equipment = p.ReadInt();
        int target = p.ReadInt();
        int aiDifficulty = p.ReadInt();
        int radar = p.ReadInt();
        int itemSpawner = p.ReadInt();
        int backpack = p.ReadInt();
        int healthMultiplier = p.ReadInt();
        int sosiggunReload = p.ReadInt();
        int seed = p.ReadInt();
        string levelId = ReadBounded(p, 256, "TNH level ID");
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in addTNHInstance.");
        if (hostId != c.Id) throw new ProtocolException($"TNH host ID {hostId} does not match client {c.Id}.");

        var session = s.AllocateTNHSession(hostId, c.ConnectionIdentity);
        session.LetPeopleJoin = letPeopleJoin;
        session.ProgressionSetting = progression;
        session.HealthModeSetting = healthMode;
        session.EquipmentModeSetting = equipment;
        session.TargetModeSetting = target;
        session.AiDifficultySetting = aiDifficulty;
        session.RadarModeSetting = radar;
        session.ItemSpawnerMode = itemSpawner;
        session.BackpackMode = backpack;
        session.HealthMultiplier = healthMultiplier;
        session.SosiggunReloadSetting = sosiggunReload;
        session.Seed = seed;
        session.LevelId = levelId;
        ServerSend.AddTNHInstance(s, session);
    }

    private static void AddTNHCurrentlyPlaying(GameServer s, ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in addTNHCurrentlyPlaying.");
        if (!s.TryGetTNHSession(instance, out var session))
            throw new ProtocolException($"unknown TNH instance {instance}.");
        if (session.CurrentlyPlaying.Contains(c.Id))
            return;
        if (!session.LetPeopleJoin && session.HostId < 0)
            throw new ProtocolException($"TNH instance {instance} has no active host.");
        if (!session.LetPeopleJoin && session.CurrentlyPlaying.Count > 0 && c.Id != session.HostId)
            throw new ProtocolException($"TNH instance {instance} is closed to new players.");
        if (!s.AddTNHPlayer(instance, c.Id)) throw new ProtocolException($"unknown TNH instance {instance}.");
        ServerSend.AddTNHCurrentlyPlaying(s, instance, c.Id);
    }

    private static void RemoveTNHCurrentlyPlaying(GameServer s, ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in removeTNHCurrentlyPlaying.");
        if (!s.RemoveTNHPlayer(instance, c.Id)) throw new ProtocolException($"unknown TNH instance {instance}.");
        ServerSend.RemoveTNHCurrentlyPlaying(s, instance, c.Id);
    }

    private static void SetTNHProgression(GameServer s, ClientConnection c, Packet p)
        => SetTNHSetting(s, c, p, (session, value) => session.ProgressionSetting = value,
            ServerSend.SetTNHProgression, "setTNHProgression");

    private static void SetTNHEquipment(GameServer s, ClientConnection c, Packet p)
        => SetTNHSetting(s, c, p, (session, value) => session.EquipmentModeSetting = value,
            ServerSend.SetTNHEquipment, "setTNHEquipment");

    private static void SetTNHHealthMode(GameServer s, ClientConnection c, Packet p)
        => SetTNHSetting(s, c, p, (session, value) => session.HealthModeSetting = value,
            ServerSend.SetTNHHealthMode, "setTNHHealthMode");

    private static void SetTNHTargetMode(GameServer s, ClientConnection c, Packet p)
        => SetTNHSetting(s, c, p, (session, value) => session.TargetModeSetting = value,
            ServerSend.SetTNHTargetMode, "setTNHTargetMode");

    private static void SetTNHAIDifficulty(GameServer s, ClientConnection c, Packet p)
        => SetTNHSetting(s, c, p, (session, value) => session.AiDifficultySetting = value,
            ServerSend.SetTNHAIDifficulty, "setTNHAIDifficulty");

    private static void SetTNHRadarMode(GameServer s, ClientConnection c, Packet p)
        => SetTNHSetting(s, c, p, (session, value) => session.RadarModeSetting = value,
            ServerSend.SetTNHRadarMode, "setTNHRadarMode");

    private static void SetTNHItemSpawnerMode(GameServer s, ClientConnection c, Packet p)
        => SetTNHSetting(s, c, p, (session, value) => session.ItemSpawnerMode = value,
            ServerSend.SetTNHItemSpawnerMode, "setTNHItemSpawnerMode");

    private static void SetTNHBackpackMode(GameServer s, ClientConnection c, Packet p)
        => SetTNHSetting(s, c, p, (session, value) => session.BackpackMode = value,
            ServerSend.SetTNHBackpackMode, "setTNHBackpackMode");

    private static void SetTNHHealthMult(GameServer s, ClientConnection c, Packet p)
        => SetTNHSetting(s, c, p, (session, value) => session.HealthMultiplier = value,
            ServerSend.SetTNHHealthMult, "setTNHHealthMult");

    private static void SetTNHSosigGunReload(GameServer s, ClientConnection c, Packet p)
        => SetTNHSetting(s, c, p, (session, value) => session.SosiggunReloadSetting = value,
            ServerSend.SetTNHSosigGunReload, "setTNHSosigGunReload");

    private static void SetTNHSeed(GameServer s, ClientConnection c, Packet p)
        => SetTNHSetting(s, c, p, (session, value) => session.Seed = value,
            ServerSend.SetTNHSeed, "setTNHSeed");

    private static void SetTNHSetting(GameServer s, ClientConnection c, Packet p,
        Action<TNHSession, int> apply,
        Action<GameServer, int, int> relay,
        string packetName)
    {
        int value = ReadBoundedSetting(p, packetName);
        int instance = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException($"trailing bytes in {packetName}.");
        var session = RequireTNH(s, instance);
        RequireHost(session, c);
        apply(session, value);
        relay(s, instance, value);
    }

    private static void SetTNHLevelId(GameServer s, ClientConnection c, Packet p)
    {
        string levelId = ReadBounded(p, 256, "TNH level ID");
        int instance = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in setTNHLevelID.");
        var session = RequireTNH(s, instance);
        RequireHost(session, c);
        session.LevelId = levelId;
        ServerSend.SetTNHLevelId(s, instance, levelId);
    }

    private static void SetTNHController(GameServer s, ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        int controller = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in setTNHController.");
        var session = RequireTNH(s, instance);
        RequireHost(session, c);
        if (!session.CurrentlyPlaying.Contains(controller))
            throw new ProtocolException($"player {controller} is not active in TNH instance {instance}.");
        session.Controller = controller;
        ServerSend.SetTNHController(s, instance, controller);
    }

    private static void TNHPlayerDied(GameServer s, ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        int playerId = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in TNHPlayerDied.");
        var session = RequireTNH(s, instance);
        RequireMember(session, c.Id);
        if (playerId != c.Id) throw new ProtocolException($"TNH player death ID {playerId} differs from client {c.Id}.");
        session.Dead.Add(playerId);
        ServerSend.TNHPlayerDied(s, instance, playerId);
    }

    private static void TNHAddTokens(GameServer s, ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        int amount = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in TNHAddTokens.");
        if (amount < -1_000_000 || amount > 1_000_000)
            throw new ProtocolException($"invalid TNH token amount {amount}.");
        var session = RequireTNH(s, instance);
        RequireController(session, c.Id);
        session.TokenCount = Math.Max(0, session.TokenCount + amount);
        ServerSend.TNHAddTokens(s, instance, amount);
    }

    private static void TNHSosigKill(GameServer s, ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        int trackedId = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in TNHSosigKill.");
        if (trackedId < 0) throw new ProtocolException("negative tracked-ID in TNHSosigKill.");
        var session = RequireTNH(s, instance);
        RequireController(session, c.Id);
        ServerSend.TNHSosigKill(s, instance, trackedId);
    }

    private static void TNHHoldPointSystemNode(GameServer s, ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        int level = p.ReadInt();
        int holdIndex = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in TNHHoldPointSystemNode.");
        var session = RequireTNH(s, instance);
        RequireControllerOrInitializer(session, c.Id);
        session.Level = level;
        session.HoldIndex = holdIndex;
        ServerSend.TNHHoldPointSystemNode(s, instance, level, holdIndex);
    }

    private static void TNHHoldBeginChallenge(GameServer s, ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        bool fromController = p.ReadBool();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in TNHHoldBeginChallenge.");
        var session = RequireTNH(s, instance);
        RequireMember(session, c.Id);
        if (!fromController)
        {
            if (session.Controller == c.Id)
                throw new ProtocolException($"TNH controller {c.Id} cannot submit a controller-request packet.");
            RequireController(session, session.Controller);
            if (!ServerSend.TNHHoldBeginChallengeRequest(s, session.Controller, instance))
                throw new ProtocolException($"TNH controller {session.Controller} is not connected.");
            return;
        }

        RequireController(session, c.Id);
        session.HoldOngoing = true;
        session.HoldState = 0;
        ServerSend.TNHHoldBeginChallenge(s, instance, fromController);
    }

    private static void TNHSetLevel(GameServer s, ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        int level = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in TNHSetLevel.");
        var session = RequireTNH(s, instance);
        RequireController(session, c.Id);
        if (level < -1 || level > 1000) throw new ProtocolException($"invalid TNH level {level}.");
        session.Level = level;
        ServerSend.TNHSetLevel(s, instance, level);
    }

    private static void TNHSetPhaseTake(GameServer s, ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        int holdIndex = p.ReadInt();
        int count = p.ReadInt();
        if (count < 0 || count > 1024) throw new ProtocolException($"invalid TNH supply count {count}.");
        var indices = new int[count];
        for (int i = 0; i < count; i++)
        {
            indices[i] = p.ReadInt();
            if (indices[i] < -1 || indices[i] > 1000)
                throw new ProtocolException($"invalid TNH supply index {indices[i]}.");
        }
        bool init = p.ReadBool();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in TNHSetPhaseTake.");
        var session = RequireTNH(s, instance);
        if (init) RequireInitializer(session, c.Id);
        else RequireController(session, c.Id);
        session.HoldIndex = holdIndex;
        session.Phase = 1;
        session.ActiveSupplyPointIndices.Clear();
        session.ActiveSupplyPointIndices.AddRange(indices);
        ServerSend.TNHSetPhaseTake(s, instance, holdIndex, indices, init);
    }

    private static void TNHSetPhaseHold(GameServer s, ClientConnection c, Packet p)
        => SetTNHSimplePhase(s, c, p, 2, ServerSend.TNHSetPhaseHold, "TNHSetPhaseHold");

    private static void TNHHoldCompletePhase(GameServer s, ClientConnection c, Packet p)
    {
        int instance = ReadTNHInstancePacket(p, "TNHHoldCompletePhase");
        var session = RequireTNH(s, instance);
        RequireController(session, c.Id);
        session.HoldState = 3;
        session.RaisedBarriers.Clear();
        session.RaisedBarrierPrefabIndices.Clear();
        ServerSend.TNHHoldCompletePhase(s, instance);
    }

    private static void TNHHoldPointFailOut(GameServer s, ClientConnection c, Packet p)
    {
        int instance = ReadTNHInstancePacket(p, "TNHHoldPointFailOut");
        var session = RequireTNH(s, instance);
        RequireController(session, c.Id);
        session.HoldOngoing = false;
        session.HoldState = 0;
        ServerSend.TNHHoldPointFailOut(s, instance);
    }

    private static void TNHHoldPointBeginPhase(GameServer s, ClientConnection c, Packet p)
    {
        int instance = ReadTNHInstancePacket(p, "TNHHoldPointBeginPhase");
        var session = RequireTNH(s, instance);
        RequireController(session, c.Id);
        session.HoldOngoing = true;
        session.HoldState = 0;
        ServerSend.TNHHoldPointBeginPhase(s, instance);
    }

    private static void TNHHoldPointCompleteHold(GameServer s, ClientConnection c, Packet p)
    {
        int instance = ReadTNHInstancePacket(p, "TNHHoldPointCompleteHold");
        var session = RequireTNH(s, instance);
        RequireController(session, c.Id);
        session.HoldOngoing = false;
        session.HoldState = 0;
        ServerSend.TNHHoldPointCompleteHold(s, instance);
    }

    private static void TNHSetPhaseComplete(GameServer s, ClientConnection c, Packet p)
    {
        int instance = ReadTNHInstancePacket(p, "TNHSetPhaseComplete");
        var session = RequireTNH(s, instance);
        RequireController(session, c.Id);
        session.ResetRun();
        ServerSend.TNHSetPhaseComplete(s, instance);
    }

    private static void TNHSetPhase(GameServer s, ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        short phase = p.ReadShort();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in TNHSetPhase.");
        if (phase < 0 || phase > 100) throw new ProtocolException($"invalid TNH phase {phase}.");
        var session = RequireTNH(s, instance);
        RequireControllerOrInitializer(session, c.Id);
        session.Phase = phase;
        ServerSend.TNHSetPhase(s, instance, phase);
    }

    private static void SetTNHSimplePhase(GameServer s, ClientConnection c, Packet p, short phase,
        Action<GameServer, int> relay, string packetName)
    {
        int instance = ReadTNHInstancePacket(p, packetName);
        var session = RequireTNH(s, instance);
        RequireController(session, c.Id);
        session.Phase = phase;
        relay(s, instance);
    }

    private static int ReadTNHInstancePacket(Packet p, string packetName)
    {
        int instance = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException($"trailing bytes in {packetName}.");
        return instance;
    }

    private static void TNHHoldPointBeginAnalyzing(GameServer s, ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        float countdown = p.ReadFloat();
        if (!float.IsFinite(countdown) || countdown < 0 || countdown > 3600)
            throw new ProtocolException($"invalid TNH analysis countdown {countdown}.");
        int count = p.ReadByte();
        if ((count & 1) != 0) throw new ProtocolException($"TNH warp-in data count must be even: {count}.");
        if (count > 254) throw new ProtocolException($"invalid TNH warp-in data count {count}.");
        var warpIn = new List<Vector3State>(count);
        for (int i = 0; i < count; i++)
        {
            var value = p.ReadVector3();
            RequireFinite(value, "TNH warp-in position");
            warpIn.Add(new Vector3State(value.X, value.Y, value.Z));
        }
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in TNHHoldPointBeginAnalyzing.");
        var session = RequireTNH(s, instance);
        RequireController(session, c.Id);
        session.HoldState = 1;
        session.TickDownToIdentification = countdown;
        session.WarpInData.Clear();
        session.WarpInData.AddRange(warpIn);
        ServerSend.TNHHoldPointBeginAnalyzing(s, instance, countdown, warpIn);
    }

    private static void TNHHoldPointRaiseBarriers(GameServer s, ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        int count = p.ReadInt();
        if (count < 0 || count > 1024) throw new ProtocolException($"invalid TNH barrier count {count}.");
        var barriers = new int[count];
        var prefabs = new int[count];
        for (int i = 0; i < count; i++) barriers[i] = p.ReadInt();
        for (int i = 0; i < count; i++) prefabs[i] = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in TNHHoldPointRaiseBarriers.");
        var session = RequireTNH(s, instance);
        RequireController(session, c.Id);
        session.RaisedBarriers.Clear();
        session.RaisedBarriers.AddRange(barriers);
        session.RaisedBarrierPrefabIndices.Clear();
        session.RaisedBarrierPrefabIndices.AddRange(prefabs);
        ServerSend.TNHHoldPointRaiseBarriers(s, instance, barriers, prefabs);
    }

    private static void TNHHoldIdentifyEncryption(GameServer s, ClientConnection c, Packet p)
    {
        int instance = ReadTNHInstancePacket(p, "TNHHoldIdentifyEncryption");
        var session = RequireTNH(s, instance);
        RequireController(session, c.Id);
        session.HoldState = 2;
        session.TickDownToFailure = 120f;
        ServerSend.TNHHoldIdentifyEncryption(s, instance);
    }

    private static void ResetTNH(GameServer s, ClientConnection c, Packet p)
    {
        int instance = ReadTNHInstancePacket(p, "resetTNH");
        var session = RequireTNH(s, instance);
        RequireMember(session, c.Id);
        if (c.Id != session.HostId)
            RequireController(session, c.Id);
        session.ResetRun();
        ServerSend.ResetTNH(s, instance);
    }

    private static void ReviveTNHPlayer(GameServer s, ClientConnection c, Packet p)
    {
        int playerId = p.ReadInt();
        int instance = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in reviveTNHPlayer.");
        var session = RequireTNH(s, instance);
        RequireMember(session, c.Id);
        if (playerId != c.Id && c.Id != session.Controller && c.Id != session.HostId)
            throw new ProtocolException($"client {c.Id} cannot revive player {playerId} in TNH instance {instance}.");
        if (!session.Dead.Contains(playerId))
            throw new ProtocolException($"TNH player {playerId} is not dead in instance {instance}.");
        session.Dead.Remove(playerId);
        ServerSend.ReviveTNHPlayer(s, instance, playerId);
    }

    private static void RequestTNHInitialization(GameServer s, ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in requestTNHInit.");
        var session = RequireTNH(s, instance);
        RequireController(session, c.Id);
        if (session.Initializer == -1)
        {
            session.Initializer = c.Id;
            session.InitializationRequested = true;
            ServerSend.TNHInitializer(s, instance, c.Id);
        }
    }

    private static void TNHInitializer(GameServer s, ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in TNHInit.");
        var session = RequireTNH(s, instance);
        RequireInitializer(session, c.Id);
        session.InitializationRequested = false;
        ServerSend.TNHInitializer(s, instance, c.Id);
    }

    private static void TNHHostStartHold(GameServer s, ClientConnection c, Packet p)
    {
        int instance = ReadTNHInstancePacket(p, "TNHHostStartHold");
        var session = RequireTNH(s, instance);
        RequireMember(session, c.Id);
        if (session.Controller != c.Id)
        {
            RequireController(session, session.Controller);
            if (!ServerSend.TNHHostStartHoldRequest(s, session.Controller, instance))
                throw new ProtocolException($"TNH controller {session.Controller} is not connected.");
            return;
        }

        RequireController(session, c.Id);
        if (session.HoldOngoing) return;
        session.HoldOngoing = true;
        session.HoldState = 0;
        ServerSend.TNHHostStartHold(s, instance);
    }

    private static void SpectatorHost(GameServer s, ClientConnection c, Packet p)
    {
        bool enabled = p.ReadBool();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in spectatorHost.");
        s.SetSpectatorHost(c.Id, enabled);
        ServerSend.SpectatorHost(s, c.Id, enabled);
    }

    private static void RequestSpectatorHost(GameServer s, ClientConnection c, Packet p)
    {
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in requestSpectatorHost.");
        int host = s.RequestSpectatorHost(c.Id);
        ServerSend.SpectatorHostAssignment(s, host, c.Id, reassignment: false);
    }

    private static void UnassignSpectatorHost(GameServer s, ClientConnection c, Packet p)
    {
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in unassignSpectatorHost.");
        s.UnassignSpectatorHost(c.Id);
    }

    private static void SpectatorHostOrderTNHHost(GameServer s, ClientConnection c, Packet p)
    {
        bool onDeathSpectate = p.ReadBool();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in spectatorHostOrderTNHHost.");
        if (!s.TryGetSpectatorControllerHost(c.Id, out int host))
        {
            ServerSend.GiveUpSpectatorHost(s, c.Id);
            return;
        }
        ServerSend.SpectatorHostOrderTNHHost(s, host, onDeathSpectate);
    }

    private static void TNHSpectatorHostReady(GameServer s, ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in TNHSpectatorHostReady.");
        if (!s.TryGetSpectatorHostController(c.Id, out int controller))
            throw new ProtocolException($"client {c.Id} is not an assigned spectator host.");
        ServerSend.TNHSpectatorHostReady(s, controller, instance);
    }

    private static void SpectatorHostStartTNH(GameServer s, ClientConnection c, Packet p)
    {
        int host = p.ReadInt();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in spectatorHostStartTNH.");
        if (!s.TryGetSpectatorHostController(host, out int controller) || controller != c.Id)
            throw new ProtocolException($"client {c.Id} is not controller for spectator host {host}.");
        ServerSend.SpectatorHostStartTNH(s, host);
    }

    private static void ShatterableCrateSetHoldingHealth(GameServer s, ClientConnection c, Packet p)
        => RelayShatterableCrate(s, c, p, ServerPackets.shatterableCrateSetHoldingHealth);

    private static void ShatterableCrateSetHoldingToken(GameServer s, ClientConnection c, Packet p)
        => RelayShatterableCrate(s, c, p, ServerPackets.shatterableCrateSetHoldingToken);

    private static void ShatterableCrateSetUsesLoot(GameServer s, ClientConnection c, Packet p)
        => RelayShatterableCrate(s, c, p, ServerPackets.shatterableCrateSetUsesLoot);

    private static void ShatterableCrateDamage(GameServer s, ClientConnection c, Packet p)
        => RelayShatterableCrate(s, c, p, ServerPackets.shatterableCrateDamage);

    private static void ShatterableCrateDestroy(GameServer s, ClientConnection c, Packet p)
        => RelayShatterableCrate(s, c, p, ServerPackets.shatterableCrateDestroy);

    private static void RelayShatterableCrate(GameServer s, ClientConnection c, Packet p, ServerPackets packet)
    {
        int trackedId = p.ReadInt();
        if (trackedId < 0) throw new ProtocolException($"invalid shatterable crate tracked ID {trackedId}.");
        var entry = s.Objects.Get(trackedId);
        if (entry is null)
            throw new ProtocolException($"unknown shatterable crate tracked ID {trackedId}.");
        if (entry.Controller != c.Id)
            throw new ProtocolException($"client {c.Id} does not control shatterable crate {trackedId}.");
        if (c.Player is null || entry.Scene != c.Player.Scene || entry.Instance != c.Player.Instance)
            throw new ProtocolException($"shatterable crate {trackedId} is outside client {c.Id}'s room.");
        s.RelayRoomPacket(c, (int)packet, p.PeekRemaining(), trackedId);
    }

    /// <summary>[string handlerID] — requests a custom (mod-API) packet type be negotiated.</summary>
    private static void RegisterCustomPacketType(GameServer s, ClientConnection c, Packet p)
    {
        string handlerID = ReadBounded(p, 256, "custom packet handler ID");
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in registerCustomPacketType.");
        if (!s.RegisterCustomPacketType(handlerID, out int index, out bool newlyRegistered)) return;
        if (newlyRegistered)
        {
            s.Log.Info($"Client {c.Id} registered custom packet type \"{Logger.Clean(handlerID)}\" at wire index {index}.");
            ServerSend.RegisterCustomPacketType(s, handlerID, index);
        }
    }

    private static void ReassignSpectatorHost(GameServer s, ClientConnection c, Packet p)
    {
        int count = p.ReadInt();
        if (count < 0 || count > s.Config.MaxClientCount)
            throw new ProtocolException($"invalid spectator reassignment debounce count {count}.");
        var debounce = new HashSet<int>();
        for (int i = 0; i < count; i++)
        {
            int id = p.ReadInt();
            if (id < 0) throw new ProtocolException($"invalid spectator debounce ID {id}.");
            debounce.Add(id);
        }
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in reassignSpectatorHost.");
        int host = s.ReassignSpectatorHost(c.Id, debounce);
        if (host < 0)
            ServerSend.GiveUpSpectatorHost(s, c.Id);
        else
            ServerSend.SpectatorHostAssignment(s, host, c.Id, reassignment: true);
    }

    /// <summary>
    /// Clients upload most UDP traffic (player state included) as batches:
    /// [int len][int id][payload] repeated until the packet ends. Each item is dispatched as if it had
    /// arrived on its own. Nesting is refused so a hostile client can't build a recursion bomb.
    /// </summary>
    private static void BatchedPackets(GameServer s, ClientConnection c, Packet p, int depth)
    {
        if (depth > 0) throw new ProtocolException("nested batchedPacket.");
        while (p.UnreadLength > 0)
        {
            int length = p.ReadInt();
            if (length <= 0 || length > p.UnreadLength) throw new ProtocolException($"bad batch item length {length}.");
            byte[] item = p.ReadBytes(length);
            s.HandlePacket(c, item, udp: true, depth: depth + 1);
            if (c.Closed) return;
        }
    }

    /// <summary>
    /// [long unixMs] — the client's goodbye. Ignored if it predates this TCP connection, so a late
    /// disconnect from a previous session can't kick whoever reconnected into the same slot.
    /// </summary>
    private static void ClientDisconnect(GameServer s, ClientConnection c, Packet p)
    {
        long sentAt = p.ReadLong();
        if (p.UnreadLength != 0) throw new ProtocolException("trailing bytes in clientDisconnect.");
        if (c.OpenedAtUnixMs < sentAt) s.Disconnect(c, "client requested disconnect");
        else s.Log.Debug($"Ignoring stale clientDisconnect from client {c.Id}");
    }

}
