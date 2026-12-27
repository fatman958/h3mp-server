# Mod implementation

## Components

`src/H3MPV2/src/Mod.cs` initializes the H3MP manager, TNH lobby UI, instance maps, and Harmony
patches. `src/H3MPV2/src/GameManager.cs` tracks players, rooms, objects, instances, spectators,
control, and scene transitions. `src/H3MPV2/src/networking/` sends and handles packets.

Harmony patch installation is orchestrated by `src/H3MPV2/src/patches/PatchController.cs`;
TNH targets are registered in `src/H3MPV2/src/patches/TNHPatches.cs::TNHPatches.DoPatching`.

## Session lifecycle

```mermaid
sequenceDiagram
  participant P as Player
  participant M as Mod
  participant S as Host/dedicated
  P->>M: enter lobby
  M->>S: add TNH instance/add join
  S-->>M: instance/state snapshot
  P->>M: enter TNH instance
  M->>S: addTNHCurrentlyPlaying
  S-->>M: controller/election updates
  M->>M: GM.TNH_Manager and TNH_Instance init
```

The mod distinguishes lobby membership (`playerIDs`) from active play
(`currentlyPlaying`) and players who previously played (`played`). `TNHInstance.Reset` clears
run/death state when no active player remains.

## Harmony hooks

Key reflected original-H3VR targets in `TNHPatches.cs`:

- manager: `GM.set_TNH_Manager`, `TNH_Manager.DelayedInit`, `SetLevel`, `SetPhase*`, `Update`,
  `PlayerDied`, `AddTokens`, `OnSosigKill`;
- UI: `TNH_UIManager.SetOBS_*`, `SelectLevelRelative`;
- hold: `TNH_HoldPoint.*`;
- supply: `TNH_SupplyPoint.*`;
- enemy/group: `TNH_Manager.Generate*`, supply spawn methods;
- loot: `TNH_WeaponCrate.SpawnObjectsRaw`, shatterable crates;
- reticle/contact: `TAH_ReticleContact`.

Prefix/postfix/skip counters prevent network-generated calls from echoing themselves.
The TNHTweaker optional assembly is detected and used for replacement patrol/phase/spawn methods
when present.

## Controller election

`TNHInstance.AddCurrentlyPlaying(..., fromServer:true)` implements host preference:

- the first active instance host is controller;
- if no first host is playing, the lowest active player ID becomes controller;
- if a first host becomes active, control is redistributed to it.

Objects of types `TrackedSosigData`, `TrackedAutoMeaterData`, and `TrackedEncryptionData` are moved
with `GameManager.DistributeAllControl`.

```mermaid
flowchart TD
  ADD[Player added] --> FIRST{First active?}
  FIRST -->|yes| HOST{Player is instance host?}
  HOST -->|yes| H[Controller=host]
  HOST -->|no| H2[Controller=lowest if only player]
  FIRST -->|no| K[Keep current controller]
  REMOVE[Player removed] --> REM{Host active?}
  REM -->|yes| RH[Controller=host]
  REM -->|no| RL[Controller=lowest active ID]
```

This is custom synchronization policy, not evidence of H3VR behavior.

## Spectator hosts

`GameManager.spectatorHosts` and server maps track virtual spectator-host IDs. The upstream host
can allocate host 0 to a controller. `RequestSpectatorHost`/`UnassignSpectatorHost` and
`SpectatorHostOrderTNHHost` coordinate:

- assignment to a spectator host;
- host TNH lobby setup/start;
- on-death spectating;
- reassignment when the controlling player disconnects.

The dedicated server has IDs `1..N` and no host-player 0. It implements connected-client
spectator-host registration, assignment, TNH order/start/ready, and reassignment messages, but does
not emulate the upstream virtual player-0 host or its Unity lifecycle.

## UI and settings

The lobby displays host, join, instance, request-host, and waiting pages. Prefixes in
`TNH_UIManagerPatch` block option changes once a player is active and send setting packets instead.
The settings are replicated before scene creation and reapplied by `Mod.SetTNHInstance`.

## State packets

Packet senders are `ClientSend.cs` and `ServerSend.cs`; dispatch is in `Client.cs`,
`Server.cs`, `ClientHandle.cs`, and `ServerHandle.cs`. The full TNH packet family is the 47
entries listed in `docs/HANDLER_ANALYSIS.md`.

Server handlers also apply local host state for a few packets. The dedicated server does not share
this Unity code and is not a behavior-compatible TNH host.
