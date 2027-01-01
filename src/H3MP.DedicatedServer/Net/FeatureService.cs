using System.Text.Json;
using H3MP.DedicatedServer.Protocol;

namespace H3MP.DedicatedServer.Net;

public sealed class FeatureService
{
    public sealed class Profile
    {
        public long Kills { get; set; }
        public long Deaths { get; set; }
        public long Holds { get; set; }
        public long Tokens { get; set; }
        public long CompletedRuns { get; set; }
        public long FailedRuns { get; set; }
        public long BestScore { get; set; }
    }

    public sealed class RunSummary
    {
        public string RunId { get; set; } = "";
        public int PlayerId { get; set; }
        public int Instance { get; set; }
        public int Kills { get; set; }
        public int Deaths { get; set; }
        public int Holds { get; set; }
        public int Tokens { get; set; }
        public long DurationMs { get; set; }
        public bool Completed { get; set; }
        public long SubmittedAtUnixMs { get; set; }
    }

    public sealed class Party
    {
        public int Id { get; set; }
        public int Leader { get; set; }
        public List<int> Members { get; set; } = new();
        public string Name { get; set; } = "";
    }

    public sealed class Vote
    {
        public int Instance { get; set; }
        public int Kind { get; set; }
        public int Target { get; set; }
        public Dictionary<int, bool> Responses { get; set; } = new();
        public long EndsAtUnixMs { get; set; }
    }

    public sealed class ReconnectRecord
    {
        public string Token { get; set; } = "";
        public int PlayerId { get; set; }
        public int Instance { get; set; }
        public string Scene { get; set; } = "";
        public string FeatureIdentity { get; set; } = "";
        public long ExpiresAtUnixMs { get; set; }
    }

    private sealed class Data
    {
        public Dictionary<string, Profile> Profiles { get; set; } = new();
        public Dictionary<string, Dictionary<string, string>> Loadouts { get; set; } = new();
        public List<RunSummary> Runs { get; set; } = new();
    }

    private readonly GameServer _server;
    private readonly Data _data;
    private readonly Dictionary<int, Party> _parties = new();
    private readonly Dictionary<int, Vote> _votes = new();
    private readonly Dictionary<string, ReconnectRecord> _reconnects = new();
    private readonly Dictionary<Guid, string> _featureIdentityByConnection = new();
    private readonly Dictionary<int, DynamicSettings> _dynamicSettings = new();
    private readonly HashSet<int> _pausedInstances = new();
    private readonly HashSet<string> _submittedRunIds = new(StringComparer.Ordinal);
    private int _nextPartyId = 1;

    public sealed record DynamicSettings(int Difficulty, int EnemyDensity, int AmmoEconomy, int BossFrequency);

    public FeatureService(GameServer server)
    {
        _server = server;
        _data = Load();
        foreach (var run in _data.Runs)
            _submittedRunIds.Add(run.RunId);
    }

    private Data Load()
    {
        string? path = _server.Config.FeatureDataFile;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return new Data();
        try
        {
            return JsonSerializer.Deserialize<Data>(File.ReadAllText(path),
                       new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new Data();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _server.Log.Warn($"Could not load feature data \"{Logger.Clean(path)}\": {ex.Message}");
            return new Data();
        }
    }

    private void Save()
    {
        string? path = _server.Config.FeatureDataFile;
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_data,
                new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _server.Log.Warn($"Could not save feature data \"{Logger.Clean(path)}\": {ex.Message}");
        }
    }

    public bool TryHandle(ClientConnection connection, string handlerID, Packet packet)
    {
        switch (handlerID)
        {
            case "h3mp.feature.protocol":
                return HandleProtocol(connection, packet);
            case "h3mp.feature.reconnect":
                return HandleReconnect(connection, packet);
            case "h3mp.feature.party.invite":
                return HandlePartyInvite(connection, packet);
            case "h3mp.feature.party.accept":
                return HandlePartyAccept(connection, packet);
            case "h3mp.feature.chat":
                return HandleChat(connection, packet);
            case "h3mp.feature.vote":
                return HandleVote(connection, packet);
            case "h3mp.feature.run.submit":
                return HandleRunSubmit(connection, packet);
            case "h3mp.feature.profile.request":
                return HandleProfileRequest(connection, packet);
            case "h3mp.feature.leaderboard.request":
                return HandleLeaderboardRequest(connection, packet);
            case "h3mp.feature.loadout.save":
                return HandleLoadoutSave(connection, packet);
            case "h3mp.feature.loadout.request":
                return HandleLoadoutRequest(connection, packet);
            case "h3mp.feature.session.pause":
                return HandleSessionPause(connection, packet);
            case "h3mp.feature.session.reset":
                return HandleSessionReset(connection, packet);
            case "h3mp.feature.overlay.request":
                return HandleOverlayRequest(connection, packet);
            case "h3mp.feature.dynamic.settings":
                return HandleDynamicSettings(connection, packet);
            case "h3mp.feature.admin.kick":
                return HandleAdminKick(connection, packet);
            case "h3mp.feature.admin.ban":
                return HandleAdminBan(connection, packet);
            default:
                return false;
        }
    }

    private string FeatureIdentity(ClientConnection connection)
    {
        if (_featureIdentityByConnection.TryGetValue(connection.ConnectionIdentity, out string? identity))
            return identity;
        identity = Guid.NewGuid().ToString("N");
        _featureIdentityByConnection[connection.ConnectionIdentity] = identity;
        return identity;
    }

    private void SendTo(ClientConnection connection, string handlerID, Packet packet)
    {
        if (_server.RegisteredCustomPacketTypes.TryGetValue(handlerID, out int index))
            connection.SendTcp(Packet.Create(index * -1 - 2).WriteRaw(packet.ToArray()).ToFramed());
    }

    private Packet CreateResponse(string handlerID) =>
        Packet.Create(_server.RegisteredCustomPacketTypes.TryGetValue(handlerID, out int index)
            ? index * -1 - 2
            : -1);

    private bool HandleProtocol(ClientConnection c, Packet p)
    {
        string modVersion = ReadString(p, "side mod version", 32);
        string protocolVersion = ReadString(p, "feature protocol version", 32);
        if (p.UnreadLength != 0) return Reject(c, "h3mp.feature.protocol", "malformed protocol packet");
        bool compatible = CompareVersion(modVersion, _server.Config.MinimumSideModVersion) >= 0 &&
                          protocolVersion == _server.Config.FeatureProtocolVersion;
        Packet response = CreateResponse("h3mp.feature.protocol");
        response.Write(compatible).Write(_server.Config.FeatureProtocolVersion).Write(modVersion);
        c.SendTcp(response.ToFramed());
        return true;
    }

    private bool HandleReconnect(ClientConnection c, Packet p)
    {
        string token = ReadString(p, "reconnect token", 128);
        int instance = p.ReadInt();
        if (p.UnreadLength != 0) return Reject(c, "h3mp.feature.reconnect", "malformed reconnect packet");
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (_reconnects.TryGetValue(token, out var record) &&
            record.PlayerId == c.Id && record.Instance == instance &&
            record.ExpiresAtUnixMs >= now)
        {
            _featureIdentityByConnection[c.ConnectionIdentity] = record.FeatureIdentity;
            Packet response = CreateResponse("h3mp.feature.reconnect");
            response.Write(true).Write(instance).Write(record.Scene);
            c.SendTcp(response.ToFramed());
        }
        else
        {
            Packet response = CreateResponse("h3mp.feature.reconnect");
            response.Write(false).Write(-1).Write("");
            c.SendTcp(response.ToFramed());
        }
        return true;
    }

    public void RecordReconnect(ClientConnection connection)
    {
        if (connection.Player is null) return;
        string token = Guid.NewGuid().ToString("N");
        _reconnects[token] = new ReconnectRecord
        {
            Token = token,
            PlayerId = connection.Id,
            Instance = connection.Player.Instance,
            Scene = connection.Player.Scene,
            FeatureIdentity = FeatureIdentity(connection),
            ExpiresAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() +
                              _server.Config.ReconnectGraceSeconds * 1000L
        };
        if (_server.RegisteredCustomPacketTypes.TryGetValue("h3mp.feature.reconnect.token", out int index))
        {
            Packet packet = Packet.Create(index * -1 - 2);
            packet.Write(token).Write(connection.Player.Instance).Write(connection.Player.Scene);
            connection.SendTcp(packet.ToFramed());
        }
    }

    public void RemovePlayer(int playerId)
    {
        foreach (var party in _parties.Values.ToArray())
        {
            party.Members.Remove(playerId);
            if (party.Members.Count == 0)
            {
                _parties.Remove(party.Id);
            }
            else if (party.Leader == playerId)
            {
                party.Leader = party.Members[0];
                BroadcastParty(party);
            }
        }
        foreach (var vote in _votes.Values)
            vote.Responses.Remove(playerId);
    }

    private bool HandlePartyInvite(ClientConnection c, Packet p)
    {
        int target = p.ReadInt();
        string name = ReadString(p, "party name", 64);
        if (p.UnreadLength != 0) return Reject(c, "h3mp.feature.party.invite", "malformed party invite");
        var party = _parties.Values.FirstOrDefault(x => x.Members.Contains(c.Id));
        if (party is null)
        {
            party = new Party { Id = _nextPartyId++, Leader = c.Id, Name = name };
            party.Members.Add(c.Id);
            _parties[party.Id] = party;
        }
        if (party.Leader != c.Id) return Reject(c, "h3mp.feature.party.invite", "only the party leader can invite");
        var targetConnection = _server.GetConnection(target);
        if (targetConnection?.Player is null) return Reject(c, "h3mp.feature.party.invite", "target is offline");
        Packet invite = CreateResponse("h3mp.feature.party.invite");
        invite.Write(party.Id).Write(c.Id).Write(party.Name);
        targetConnection.SendTcp(invite.ToFramed());
        return true;
    }

    private bool HandlePartyAccept(ClientConnection c, Packet p)
    {
        int partyId = p.ReadInt();
        if (p.UnreadLength != 0) return Reject(c, "h3mp.feature.party.accept", "malformed party accept");
        if (!_parties.TryGetValue(partyId, out var party)) return Reject(c, "h3mp.feature.party.accept", "unknown party");
        if (!party.Members.Contains(c.Id)) party.Members.Add(c.Id);
        BroadcastParty(party);
        return true;
    }

    private void BroadcastParty(Party party)
    {
        foreach (int member in party.Members.ToArray())
        {
            var connection = _server.GetConnection(member);
            if (connection is null) continue;
            Packet packet = CreateResponse("h3mp.feature.party");
            packet.Write(party.Id).Write(party.Leader).Write(party.Members.Count);
            foreach (int id in party.Members) packet.Write(id);
            connection.SendTcp(packet.ToFramed());
        }
    }

    private bool HandleChat(ClientConnection c, Packet p)
    {
        string text = ReadString(p, "chat text", 1024);
        if (p.UnreadLength != 0) return Reject(c, "h3mp.feature.chat", "malformed chat packet");
        foreach (var other in _server.Registered())
        {
            if (other.Id == c.Id) continue;
            if (other.Player is null || c.Player is null ||
                other.Player.Scene != c.Player.Scene || other.Player.Instance != c.Player.Instance)
                continue;
            Packet packet = CreateResponse("h3mp.feature.chat");
            packet.Write(c.Id).Write(text);
            other.SendTcp(packet.ToFramed());
        }
        return true;
    }

    private bool HandleVote(ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        int kind = p.ReadInt();
        int target = p.ReadInt();
        bool yes = p.ReadBool();
        if (p.UnreadLength != 0) return Reject(c, "h3mp.feature.vote", "malformed vote packet");
        if (!TryGetTNHPlayerCount(instance, c.Id, out var active)) return Reject(c, "h3mp.feature.vote", "invalid TNH session");
        if (kind < 1 || kind > 5) return Reject(c, "h3mp.feature.vote", "invalid vote kind");
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!_votes.TryGetValue(instance, out var vote) || vote.EndsAtUnixMs < now)
        {
            vote = new Vote { Instance = instance, Kind = kind, Target = target,
                EndsAtUnixMs = now + 30_000 };
            _votes[instance] = vote;
        }
        vote.Responses[c.Id] = yes;
        int yesCount = vote.Responses.Count(x => x.Value);
        int noCount = vote.Responses.Count(x => !x.Value);
        foreach (int playerId in active)
        {
            var connection = _server.GetConnection(playerId);
            if (connection is null) continue;
            Packet packet = CreateResponse("h3mp.feature.vote");
            packet.Write(instance).Write(vote.Kind).Write(vote.Target).Write(yesCount).Write(noCount);
            connection.SendTcp(packet.ToFramed());
        }
        return true;
    }

    private bool TryGetTNHPlayerCount(int instance, int requester, out HashSet<int> active)
    {
        active = new HashSet<int>();
        if (!_server.TryGetTNHSession(instance, out var session) ||
            !session.CurrentlyPlaying.Contains(requester))
            return false;
        active.UnionWith(session.CurrentlyPlaying);
        return true;
    }

    private bool HandleRunSubmit(ClientConnection c, Packet p)
    {
        string runId = ReadString(p, "run ID", 128);
        int instance = p.ReadInt();
        int kills = p.ReadInt();
        int deaths = p.ReadInt();
        int holds = p.ReadInt();
        int tokens = p.ReadInt();
        long durationMs = p.ReadLong();
        bool completed = p.ReadBool();
        if (p.UnreadLength != 0) return Reject(c, "h3mp.feature.run.submit", "malformed run summary");
        if (kills is < 0 or > 10_000 || deaths is < 0 or > 10_000 ||
            holds is < 0 or > 100 || tokens is < 0 or > 1_000_000 ||
            durationMs is < 0 or > 604_800_000)
            return Reject(c, "h3mp.feature.run.submit", "invalid run summary");
        if (_submittedRunIds.Contains(runId)) return Reject(c, "h3mp.feature.run.submit", "duplicate run summary");
        if (!_server.TryGetTNHSession(instance, out var session) ||
            !session.CurrentlyPlaying.Contains(c.Id))
            return Reject(c, "h3mp.feature.run.submit", "sender is not active in TNH instance");

        _submittedRunIds.Add(runId);
        var summary = new RunSummary
        {
            RunId = runId,
            PlayerId = c.Id,
            Instance = instance,
            Kills = kills,
            Deaths = deaths,
            Holds = holds,
            Tokens = tokens,
            DurationMs = durationMs,
            Completed = completed,
            SubmittedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        _data.Runs.Add(summary);
        if (_data.Runs.Count > 10000)
        {
            var removed = _data.Runs.Take(_data.Runs.Count - 10000).Select(run => run.RunId).ToArray();
            _data.Runs.RemoveRange(0, _data.Runs.Count - 10000);
            foreach (string removedId in removed) _submittedRunIds.Remove(removedId);
        }
        string identity = FeatureIdentity(c);
        var profile = _data.Profiles.GetValueOrDefault(identity) ?? new Profile();
        profile.Kills = AddSaturate(profile.Kills, kills);
        profile.Deaths = AddSaturate(profile.Deaths, deaths);
        profile.Holds = AddSaturate(profile.Holds, holds);
        profile.Tokens = AddSaturate(profile.Tokens, tokens);
        if (completed) profile.CompletedRuns = AddSaturate(profile.CompletedRuns, 1);
        else profile.FailedRuns = AddSaturate(profile.FailedRuns, 1);
        long score = (long)kills * 10 + (long)holds * 100 + (long)tokens * 5;
        profile.BestScore = Math.Max(profile.BestScore, score);
        _data.Profiles[identity] = profile;
        Save();

        Packet response = CreateResponse("h3mp.feature.run.submit");
        response.Write(true).Write(runId);
        c.SendTcp(response.ToFramed());
        return true;
    }

    private bool HandleProfileRequest(ClientConnection c, Packet p)
    {
        if (p.UnreadLength != 0) return Reject(c, "h3mp.feature.profile.request", "malformed profile request");
        var profile = _data.Profiles.GetValueOrDefault(FeatureIdentity(c)) ?? new Profile();
        Packet response = CreateResponse("h3mp.feature.profile");
        response.Write(profile.Kills).Write(profile.Deaths).Write(profile.Holds).Write(profile.Tokens)
            .Write(profile.CompletedRuns).Write(profile.FailedRuns).Write(profile.BestScore);
        c.SendTcp(response.ToFramed());
        return true;
    }

    private bool HandleLeaderboardRequest(ClientConnection c, Packet p)
    {
        int limit = p.ReadInt();
        if (p.UnreadLength != 0) return Reject(c, "h3mp.feature.leaderboard.request", "malformed leaderboard request");
        limit = Math.Clamp(limit, 1, 100);
        var rows = _data.Profiles.OrderByDescending(x =>
            x.Value.BestScore).ThenByDescending(x => x.Value.CompletedRuns).Take(limit).ToArray();
        Packet response = CreateResponse("h3mp.feature.leaderboard");
        response.Write(rows.Length);
        foreach (var row in rows)
        {
            int leaderboardId = StableIdentityHash(row.Key);
            response.Write(leaderboardId).Write(row.Value.BestScore).Write(row.Value.CompletedRuns);
        }
        c.SendTcp(response.ToFramed());
        return true;
    }

    private bool HandleLoadoutSave(ClientConnection c, Packet p)
    {
        string name = ReadString(p, "loadout name", 64);
        string encoded = ReadString(p, "loadout data", 16384);
        if (p.UnreadLength != 0) return Reject(c, "h3mp.feature.loadout.save", "malformed loadout");
        if (!TryConvertBase64(encoded, 16384)) return Reject(c, "h3mp.feature.loadout.save", "loadout data must be base64");
        string identity = FeatureIdentity(c);
        var loadouts = _data.Loadouts.GetValueOrDefault(identity) ?? new Dictionary<string, string>();
        if (!loadouts.ContainsKey(name) && loadouts.Count >= 20)
            return Reject(c, "h3mp.feature.loadout.save", "loadout limit reached");
        long total = loadouts.Values.Sum(value => (long)value.Length) + encoded.Length;
        if (total > 262144)
            return Reject(c, "h3mp.feature.loadout.save", "loadout storage limit reached");
        loadouts[name] = encoded;
        _data.Loadouts[identity] = loadouts;
        Save();
        Packet response = CreateResponse("h3mp.feature.loadout.save");
        response.Write(true).Write(name);
        c.SendTcp(response.ToFramed());
        return true;
    }

    private bool HandleLoadoutRequest(ClientConnection c, Packet p)
    {
        if (p.UnreadLength != 0) return Reject(c, "h3mp.feature.loadout.request", "malformed loadout request");
        var loadouts = _data.Loadouts.GetValueOrDefault(FeatureIdentity(c)) ?? new Dictionary<string, string>();
        Packet response = CreateResponse("h3mp.feature.loadout");
        response.Write(loadouts.Count);
        foreach (var loadout in loadouts)
            response.Write(loadout.Key).Write(loadout.Value);
        c.SendTcp(response.ToFramed());
        return true;
    }

    private bool HandleSessionPause(ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        bool pause = p.ReadBool();
        if (p.UnreadLength != 0) return Reject(c, "h3mp.feature.session.pause", "malformed pause packet");
        if (!IsTNHHost(c.Id, instance)) return Reject(c, "h3mp.feature.session.pause", "only the TNH host can pause");
        if (pause) _pausedInstances.Add(instance); else _pausedInstances.Remove(instance);
        BroadcastOverlay(instance);
        return true;
    }

    private bool HandleSessionReset(ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        if (p.UnreadLength != 0) return Reject(c, "h3mp.feature.session.reset", "malformed reset packet");
        if (!IsTNHHost(c.Id, instance)) return Reject(c, "h3mp.feature.session.reset", "only the TNH host can reset");
        _pausedInstances.Remove(instance);
        Packet packet = CreateResponse("h3mp.feature.session.reset");
        packet.Write(instance).Write(true);
        foreach (int playerId in _server.GetTNHPlayers(instance))
            _server.GetConnection(playerId)?.SendTcp(packet.ToFramed());
        return true;
    }

    private bool HandleOverlayRequest(ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        if (p.UnreadLength != 0) return Reject(c, "h3mp.feature.overlay.request", "malformed overlay request");
        BroadcastOverlay(instance, c);
        return true;
    }

    private bool BroadcastOverlay(int instance, ClientConnection? only = null)
    {
        if (!_server.TryGetTNHSession(instance, out var session)) return false;
        Packet packet = CreateResponse("h3mp.feature.overlay");
        packet.Write(instance).Write(_pausedInstances.Contains(instance)).Write(session.Phase)
            .Write(session.HoldState).Write(session.Controller).Write(session.TokenCount)
            .Write(session.CurrentlyPlaying.Count);
        if (only is not null) only.SendTcp(packet.ToFramed());
        else foreach (int playerId in session.CurrentlyPlaying)
            _server.GetConnection(playerId)?.SendTcp(packet.ToFramed());
        return true;
    }

    private bool HandleDynamicSettings(ClientConnection c, Packet p)
    {
        int instance = p.ReadInt();
        int difficulty = p.ReadInt();
        int enemyDensity = p.ReadInt();
        int ammoEconomy = p.ReadInt();
        int bossFrequency = p.ReadInt();
        if (p.UnreadLength != 0) return Reject(c, "h3mp.feature.dynamic.settings", "malformed dynamic settings");
        if (!IsTNHHost(c.Id, instance)) return Reject(c, "h3mp.feature.dynamic.settings", "only the TNH host can change settings");
        if (difficulty is < 0 or > 4 || enemyDensity is < 0 or > 4 ||
            ammoEconomy is < 0 or > 4 || bossFrequency is < 0 or > 4)
            return Reject(c, "h3mp.feature.dynamic.settings", "dynamic setting out of range");
        _dynamicSettings[instance] = new DynamicSettings(difficulty, enemyDensity, ammoEconomy, bossFrequency);
        Packet packet = CreateResponse("h3mp.feature.dynamic.settings");
        packet.Write(instance).Write(difficulty).Write(enemyDensity).Write(ammoEconomy).Write(bossFrequency);
        foreach (int playerId in _server.GetTNHPlayers(instance))
            _server.GetConnection(playerId)?.SendTcp(packet.ToFramed());
        return true;
    }

    private bool HandleAdminKick(ClientConnection c, Packet p)
    {
        int target = p.ReadInt();
        string reason = ReadString(p, "kick reason", 256);
        if (p.UnreadLength != 0) return Reject(c, "h3mp.feature.admin.kick", "malformed kick packet");
        if (!IsServerAdmin(c)) return Reject(c, "h3mp.feature.admin.kick", "administrator role required");
        var targetConnection = _server.GetConnection(target);
        if (targetConnection is null) return Reject(c, "h3mp.feature.admin.kick", "target is offline");
        _server.Disconnect(targetConnection, $"kicked: {reason}");
        return true;
    }

    private bool HandleAdminBan(ClientConnection c, Packet p)
    {
        int target = p.ReadInt();
        string reason = ReadString(p, "ban reason", 256);
        if (p.UnreadLength != 0) return Reject(c, "h3mp.feature.admin.ban", "malformed ban packet");
        if (!IsServerAdmin(c)) return Reject(c, "h3mp.feature.admin.ban", "administrator role required");
        var targetConnection = _server.GetConnection(target);
        if (targetConnection is null) return Reject(c, "h3mp.feature.admin.ban", "target is offline");
        try
        {
            _server.Bans.Add(targetConnection.RemoteAddress);
            _server.Disconnect(targetConnection, $"banned: {reason}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Reject(c, "h3mp.feature.admin.ban", "could not persist ban");
        }
        return true;
    }

    private bool IsServerAdmin(ClientConnection c)
    {
        return _server.Config.AdminPlayerIds.Contains(c.Id);
    }

    private bool IsTNHHost(int playerId, int instance)
    {
        return _server.TryGetTNHSession(instance, out var session) &&
               session.HostId == playerId;
    }

    private bool Reject(ClientConnection c, string handlerID, string reason)
    {
        Packet packet = CreateResponse(handlerID);
        packet.Write(false).Write(reason);
        c.SendTcp(packet.ToFramed());
        return true;
    }

    private static string ReadString(Packet packet, string name, int max)
    {
        string value = packet.ReadString();
        if (value.Length > max) throw new ProtocolException($"{name} too long");
        if (value.Any(char.IsControl)) throw new ProtocolException($"{name} contains control characters");
        return value;
    }

    private static bool TryConvertBase64(string value, int maxBytes)
    {
        if (value.Length > maxBytes * 2) return false;
        try
        {
            byte[] data = Convert.FromBase64String(value);
            return data.Length <= maxBytes;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static long AddSaturate(long value, long increment)
    {
        const long limit = 9_000_000_000_000_000_000L;
        if (value >= limit - increment) return limit;
        return value + increment;
    }

    private static int StableIdentityHash(string value)
    {
        unchecked
        {
            uint hash = 2166136261;
            foreach (char character in value)
                hash = (hash ^ character) * 16777619;
            return (int)(hash & 0x7fffffff);
        }
    }

    private static int CompareVersion(string a, string b)
    {
        static (int Major, int Minor, int Patch) Parse(string value)
        {
            string[] parts = value.Split('.', 3);
            int major = parts.Length > 0 && int.TryParse(parts[0], out int m) ? m : 0;
            int minor = parts.Length > 1 && int.TryParse(parts[1], out int n) ? n : 0;
            int patch = parts.Length > 2 && int.TryParse(parts[2], out int p) ? p : 0;
            return (major, minor, patch);
        }
        var left = Parse(a);
        var right = Parse(b);
        int major = left.Major.CompareTo(right.Major);
        if (major != 0) return major;
        int minor = left.Minor.CompareTo(right.Minor);
        return minor != 0 ? minor : left.Patch.CompareTo(right.Patch);
    }
}
