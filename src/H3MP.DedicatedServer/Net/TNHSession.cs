namespace H3MP.DedicatedServer.Net;

public sealed class TNHSession
{
    public int Instance { get; }
    public int HostId { get; internal set; }
    public Guid? HostConnectionIdentity { get; internal set; }
    public bool LetPeopleJoin { get; internal set; }
    public int ProgressionSetting { get; internal set; }
    public int HealthModeSetting { get; internal set; }
    public int EquipmentModeSetting { get; internal set; }
    public int TargetModeSetting { get; internal set; }
    public int AiDifficultySetting { get; internal set; } = 1;
    public int RadarModeSetting { get; internal set; } = 1;
    public int ItemSpawnerMode { get; internal set; }
    public int BackpackMode { get; internal set; }
    public int HealthMultiplier { get; internal set; }
    public int SosiggunReloadSetting { get; internal set; }
    public int Seed { get; internal set; }
    public string LevelId { get; internal set; } = "";
    public int Controller { get; internal set; } = -1;
    public int Initializer { get; internal set; } = -1;
    public bool InitializationRequested { get; internal set; }
    public int Level { get; internal set; }
    public int HoldIndex { get; internal set; } = -1;
    public short Phase { get; internal set; }
    public int HoldState { get; internal set; }
    public bool HoldOngoing { get; internal set; }
    public int TokenCount { get; internal set; }
    public float TickDownToIdentification { get; internal set; }
    public float TickDownToFailure { get; internal set; } = 120f;
    public List<Vector3State> WarpInData { get; } = new();
    public List<int> ActiveSupplyPointIndices { get; } = new();
    public List<int> RaisedBarriers { get; } = new();
    public List<int> RaisedBarrierPrefabIndices { get; } = new();
    public HashSet<int> PlayerIds { get; } = new();
    public HashSet<int> CurrentlyPlaying { get; } = new();
    public HashSet<int> Played { get; } = new();
    public HashSet<int> Dead { get; } = new();

    public TNHSession(int instance)
    {
        Instance = instance;
    }

    public void ResetRun()
    {
        Dead.Clear();
        Played.Clear();
        Controller = -1;
        Initializer = -1;
        InitializationRequested = false;
        Level = 0;
        HoldIndex = -1;
        Phase = 0;
        HoldState = 0;
        HoldOngoing = false;
        TokenCount = 0;
        TickDownToIdentification = 0;
        TickDownToFailure = 120f;
        WarpInData.Clear();
        ActiveSupplyPointIndices.Clear();
        RaisedBarriers.Clear();
        RaisedBarrierPrefabIndices.Clear();
    }
}

public readonly record struct Vector3State(float X, float Y, float Z);
