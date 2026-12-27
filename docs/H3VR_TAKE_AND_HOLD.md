# H3VR Take & Hold

## Evidence boundary

Original H3VR source is unavailable. This section separates:

- **Original H3VR behavior**: only where the mod reflects or patches `Assembly-CSharp` methods/types.
  Reflection proves names and that a target is present, but not full binary behavior.
- **Custom mod behavior**: controller election, synchronization, state replication, and packets in
  `src/H3MPV2/src/patches/TNHPatches.cs` and `src/H3MPV2/src/networking/`.
- **Dedicated-server behavior**: packet relay/registration only. No TNH simulation exists.

## Session initialization

`src/H3MPV2/src/patches/TNHPatches.cs::SetTNHManagerPatch.Postfix` sees `GM.TNH_Manager` change.
When joining an instance it:

1. attaches `GM.TNH_Manager` to `TNHInstance.manager`;
2. calls `TNHInstance.AddCurrentlyPlaying`;
3. marks `Mod.currentlyPlayingTNH`;
4. waits for the selected initializer to finish `TNH_Manager.DelayedInit`.

`TNH_ManagerPatch.DelayedInitPrefix` grants initialization to:

- the host/controller in a fresh in-game session; or
- the client selected through `RequestTNHInitialization` and `TNHInitializer`.

The initializer calls vanilla initialization once, then `TNH_ManagerPatch.DelayedInitPostfix` sends
`TNHInitializer` to other peers. Non-controller clients call `TNH_ManagerPatch.InitJoinTNH` and apply
state from `TNHInstance`.

Packet evidence:

- `src/H3MPV2/src/networking/ClientSend.cs::RequestTNHInitialization`
- `src/H3MPV2/src/networking/ClientSend.cs::TNHInitializer`
- `src/H3MPV2/src/networking/ServerHandle.cs::RequestTNHInitialization`
- `src/H3MPV2/src/networking/ServerHandle.cs::TNHInitializer`

The dedicated server implements explicit handlers for the TNH initialization request and completion
signals and relays the resulting session/phase state. It does not run the Unity initialization code;
the selected client-side initializer remains responsible for creating gameplay objects.

```mermaid
sequenceDiagram
  participant C as TNH client
  participant H as In-game host
  participant I as Controller/initializer
  C->>H: requestTNHInit
  H->>I: TNHInitializer(instance, initializer)
  I->>I: TNH_Manager.DelayedInit
  I->>H: TNHInit(instance, data)
  H-->>C: TNHInitializer/TNH phase state
```

## State model

`src/H3MPV2/src/networking/TNHInstance.cs::TNHInstance` is the mod's replicated state:

- membership: `playerIDs`, `currentlyPlaying`, `played`, `dead`;
- controller and selected initializer;
- settings: progression, health, equipment, target, AI/radar, spawner, backpack, health multiplier,
  sosiggun reload, seed, level ID;
- run state: token count, level, `TNH_Phase`, hold index, hold state, active supply indices,
  raised barriers, warp-in data, timers.

The exact semantics of `TNH_Progression`, `TNH_Phase`, and each enum remain H3VR binary behavior.
The mod uses integer/enum values and sends them unchanged. This is unverified beyond the reflected
method names and enum values used by the mod.

## Phases

Harmony targets include `TNH_Manager.SetPhase`, `SetPhase_Take`/replacement,
`SetPhase_Hold`, `SetPhase_Completed`, and `TNH_Manager.SetLevel`.
The mod sends the following replicated transitions:

| Packet | Custom meaning |
|---|---|
| `TNHSetLevel` | selected level index |
| `TNHSetPhaseTake` | hold/supply indices and Take phase |
| `TNHSetPhaseHold` | Hold phase |
| `TNHHoldCompletePhase` | hold point transitions to a transition state |
| `TNHHoldPointFailOut` | hold fails out |
| `TNHHoldPointBeginPhase` | next hold phase begins |
| `TNHHoldPointCompleteHold` | hold completes |
| `TNHSetPhaseComplete` | run completed/reset |
| `TNHSetPhase` | direct replicated `TNH_Phase` value |

Handlers are in `src/H3MPV2/src/networking/ServerHandle.cs` and
`src/H3MPV2/src/networking/ClientHandle.cs`.

Exact controller-side `SetPhase_Take`, hold-wave, and completion sequencing is original H3VR behavior;
the mod intercepts it to prevent non-controllers or duplicate initialization from spawning entities.

## Hold points, waves, and objectives

Reflection targets include:

- `TNH_HoldPoint.Update`, `BeginHoldChallenge`, `BeginAnalyzing`, `RaiseRandomBarriers`,
  `CompletePhase`, `FailOut`, `BeginPhase`, `SpawnTargetGroup`, `SpawnWarpInMarkers`,
  `IdentifyEncryption`, `CompleteHold`, `ShutDownHoldPoint`;
- `TNH_Manager.GeneratePatrol`, `GenerateSentryPatrol`, `SpawnEnemySosig`;
- `TNH_SupplyPoint.SpawnTakeEnemyGroup/SpawnDefenses/SpawnBoxes`;
- `TNH_WeaponCrate.SpawnObjectsRaw`.

The controller determines randomized hold/barrier, enemy, target, and objective data. The mod
replicates:

- hold-point system-node selection;
- barrier indices and barrier prefab indices;
- warp-in target positions/rotations and countdown;
- hold begin/analyze/failure/transition/phase completion;
- identified encryptions;
- enemy/target kills and crate loot state.

Non-controllers manually apply state or skip controller-only entity spawning. Enemy AI and patrol
generation are controller-owned. Objective internal behavior (target health, phase counts,
blitz/system-node details) is unverified original H3VR behavior.

## Progression, scoring, tokens, and equipment

The mod mirrors UI selections and instance settings in `TNH_UIManagerPatch`:

- progression, equipment, health mode, target mode;
- AI difficulty, radar mode, item spawner, backpack;
- health multiplier, sosiggun shake/reloading, seed, level.

`TNH_ManagerPatch.AddTokensPrefix` distinguishes:

- network-awarded scored tokens, which call `TNHAddTokens` and update `TNHInstance.tokenCount`;
- tokens collected locally from ground, which are intentionally not sent;
- tokens awarded during hold completion, controlled by `completeTokenSkip`.

`TNH_TokenPatch.CollectPrefix/Postfix` suppresses the normal AddTokens network path while a token
is collected from the floor. Whether the game awards identical visual/scoring values to each player
is implementation-dependent and not fully documented by source; the TODO in
`TNH_ManagerPatch.SetPhaseTakePrefix` explicitly notes scoring details are incomplete.

The mod reflects TNHTweaker methods for patrol/custom equipment and may patch replacements when
TNHTweaker is detected. Equipment-group exact behavior is unverified.

## UI and player state

`src/H3MPV2/src/Mod.cs` supplies the TNH lobby/menu and calls `TNH_UIManager` setters. Instance
creation/join is represented by an instance list and host/join-confirm UI. Dead players become
hidden or spectate according to `TNHOnDeathSpectate`; `TNHInstance.RevivePlayer` restores a player
IFF/hands and creates the starting-equipment button.

Scoring UI, score breakdown, and per-phase statistics are original H3VR behavior. The mod relays
game state and dispatches some local score/reticle updates but TODO comments indicate partial support.
