# Take & Hold Server Implementation

This document tracks implementation of the H3MPV2 Take & Hold protocol in the dedicated server.
It is updated after each logical implementation step.

## Protocol baseline

The mod is the source of truth for packet names and field layouts. The dedicated server must
preserve the existing `ClientPackets`/`ServerPackets` enum IDs and fields from
`src/H3MPV2/src/networking/Packet.cs` and
`src/H3MP.DedicatedServer/Protocol/PacketIds.generated.cs`.

The server should maintain ephemeral TNH instance state for the duration of the process:

- instance membership and active players;
- controller and initializer;
- settings;
- level, hold index, and active supply points;
- phase and hold state;
- death/revival state;
- token count;
- barrier and analysis state;
- reset and disconnection cleanup.

There is no database or existing result-submission protocol in the repository. This implementation
does not invent leaderboard, player-account, or persistent-run APIs. Persistence remains a future
mod/server protocol decision.

## Implementation status

| Step | Status |
|---|---|
| Requirements and protocol inventory | Complete |
| TNH session state model | Complete |
| Client message handlers | Complete for the implemented session/phase/hold packet family |
| Compatible server responses | Complete for the implemented packet family |
| Invalid-state and duplicate handling | Complete |
| Protocol tests | Complete |
| Complete flow verification | Socket-level complete; real H3VR still pending |

## Latest implementation step

Commit `b52a378` (`feat: add Take and Hold server session support`) added:

- `src/H3MP.DedicatedServer/Net/TNHSession.cs`
- ephemeral TNH instance allocation, membership, settings, controller, initializer, phase,
  hold, death, token, barrier, and warp-in state;
- dedicated-server handlers and compatible server packet builders for the implemented TNH family;
- late-join `initTNHInstances` snapshots;
- disconnect cleanup and TNH controller reassignment;
- payload validation and duplicate/unknown-session rejection;
- end-to-end socket tests for session creation, membership, settings, hold state, death,
  tokens, completion/reset, late join, and invalid instances.

Validation for this commit:

- `dotnet build H3MPV2.sln -c Release --no-restore`: passed with 0 warnings and 0 errors.
- `H3MP.SelfTest`: 194/194 checks passed.
- `H3MP.LaserSyncTest`: 29/29 checks passed.
- `git diff --check`: passed.

## Emulator verification step

Commit `0d85365` (`test: add Take and Hold emulator smoke check`) added opt-in
`--test-tnh` support to `tools/H3MP.ClientEmulator`.

- The emulator now declares the TNH client/server packet IDs and observes TNH snapshots and events.
- After peer/object synchronization, client 1 creates a TNH instance and sends session,
  membership, setting, level, Take-phase, hold-analysis, barrier, death, token, completion,
  and reset packets.
- Other emulator clients observe and validate the matching relay responses.
- A real local-server smoke test with two emulator clients passed:
  session creation, controller election, active membership, hold analysis, token updates,
  reset, peer relay, pose relay, and graceful disconnect.

The smoke test is protocol/socket-level only; it does not execute Unity/H3VR TNH gameplay,
AI, physics, VR UI, or original-game hold objectives.

## Late-join snapshot fix

Commit `4d570eb` (`fix: send full Take and Hold join snapshots`) changed
`ServerSend.InitTNHInstances` to serialize every TNH instance with `full: true`.
The mod's `ClientHandle.InitTNHInstances` reads `ReadTNHInstance(true)`, so late joiners now
receive active/played/dead membership, token count, hold state, phase, supply indices, and barrier
state instead of a base-only snapshot.

Validation:

- `dotnet build H3MPV2.sln -c Release --no-restore`: passed with 0 warnings and 0 errors.
- `H3MP.SelfTest`: 194/194 checks passed, including parsing the complete late-join snapshot.

## Source verification

- Session and settings payloads: `src/H3MPV2/src/networking/ClientSend.cs`
- Upstream host handlers: `src/H3MPV2/src/networking/ServerHandle.cs`
- Upstream host responses: `src/H3MPV2/src/networking/ServerSend.cs`
- Mod receive side: `src/H3MPV2/src/networking/ClientHandle.cs`
- Dedicated server dispatch: `src/H3MP.DedicatedServer/Handlers/ClientHandlers.cs`
- Dedicated server packet builders: `src/H3MP.DedicatedServer/Handlers/ServerSend.cs`

## Remaining limitations

- Real H3VR/VR gameplay behavior is not available in this repository.
- Spectator-host registration, assignment, TNH setup/start/ready, and reassignment are handled for
  connected clients; the dedicated server does not emulate the upstream virtual host slot 0.
- The dedicated server must relay and validate TNH semantics, but does not execute Unity TNH logic.
- Tracked-object and object payload synchronization remains separate from TNH session state.
