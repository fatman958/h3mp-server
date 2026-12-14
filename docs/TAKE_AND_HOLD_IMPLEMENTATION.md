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
| Requirements and protocol inventory | In progress |
| TNH session state model | Pending |
| Client message handlers | Pending |
| Compatible server responses | Pending |
| Invalid-state and duplicate handling | Pending |
| Protocol tests | Pending |
| Complete flow verification | Pending |

## Source verification

- Session and settings payloads: `src/H3MPV2/src/networking/ClientSend.cs`
- Upstream host handlers: `src/H3MPV2/src/networking/ServerHandle.cs`
- Upstream host responses: `src/H3MPV2/src/networking/ServerSend.cs`
- Mod receive side: `src/H3MPV2/src/networking/ClientHandle.cs`
- Dedicated server dispatch: `src/H3MP.DedicatedServer/Handlers/ClientHandlers.cs`
- Dedicated server packet builders: `src/H3MP.DedicatedServer/Handlers/ServerSend.cs`

## Remaining limitations

- Real H3VR/VR gameplay behavior is not available in this repository.
- Spectator-host packets have no authoritative host slot in the dedicated server.
- The dedicated server must relay and validate TNH semantics, but does not execute Unity TNH logic.
- Tracked-object and object payload synchronization remains separate from TNH session state.
