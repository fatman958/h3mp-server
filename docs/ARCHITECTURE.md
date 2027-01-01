# Architecture

## System boundary

There are two implementations:

1. **Upstream in-game host mode**, in `src/H3MPV2/src/networking/` and Unity patches in
   `src/H3MPV2/src/patches/TNHPatches.cs`. A player process hosts the TCP/UDP endpoints. It is also
   client ID `0`, has a Unity scene, applies object effects locally, and runs TNH controller logic.
2. **Standalone dedicated server**, in `src/H3MP.DedicatedServer/`. It is a .NET 8 process with no
   Unity or H3VR dependency. It owns sockets and connection state but does not own a game player.

The original H3VR and upstream H3MP source is unavailable in this repository. The mod package
is represented by reflection targets and binary symbols in `src/H3MPV2/src/patches/TNHPatches.cs`
and by packet layouts generated from `src/H3MPV2/src/networking/Packet.cs`. Details inferred only
from reflection names or binary symbols are unverified.

```mermaid
flowchart LR
  A[H3VR + H3MPV2 client] -->|TCP/UDP| B[In-game listen host]
  A -->|TCP/UDP| C[Dedicated server]
  B --> D[Unity/FistVR objects]
  C --> E[Room/registry/relay state]
```

## In-game host architecture

`src/H3MPV2/src/Mod.cs` creates a DontDestroyOnLoad manager object and starts either host or client
thread managers. `src/H3MPV2/src/networking/ThreadManager.cs` and `Server.cs` drive the Unity host;
`Client.cs` and `ServerClient.cs` handle sockets and dispatch.

- Slots are 1..N; the host is ID `0`.
- `Server.packetHandlers[]` in `src/H3MPV2/src/networking/Server.cs` dispatches `ClientPackets`.
- `ServerHandle.cs` interprets peer packets and either changes local game state or calls
  `ServerSend.cs` to relay/restamp server packets.
- `ClientHandle.cs` receives `ServerPackets` and updates/modifies local Unity state.
- `src/H3MPV2/src/networking/TNHInstance.cs` stores instance membership, settings, phase, hold,
  token, death, controller, and initialization state.
- `src/H3MPV2/src/GameManager.cs` routes rooms, objects, instances, spectator hosts, and control
  redistribution.

```mermaid
sequenceDiagram
  participant C as Client
  participant H as In-game host
  participant U as Unity TNH
  C->>H: TCP ClientPackets
  H->>H: ServerHandle
  alt Local host effect
    H->>U: apply FistVR effect
  end
  H-->>C: TCP/UDP ServerPackets
  C->>C: ClientHandle
```

## Dedicated-server architecture

`src/H3MP.DedicatedServer/Net/GameServer.cs` owns the loop, TCP/UDP listeners, rooms, object registry,
and tick. Socket tasks post `LoopWork`; `src/H3MP.DedicatedServer/Net/ClientConnection.cs` sends TCP
safely and queues UDP. State is loop-thread only.

- `src/H3MP.DedicatedServer/Handlers/ClientHandlers.cs` is positional dispatch for implemented packets.
- `src/H3MP.DedicatedServer/Handlers/ServerSend.cs` builds wire-compatible server packets.
- `src/H3MP.DedicatedServer/Net/Rooms.cs` maps scene/instance to player IDs.
- `src/H3MP.DedicatedServer/Net/ObjectRegistry.cs` caches opaque tracked-object blobs and controllers.
- `src/H3MP.DedicatedServer/Protocol/PacketIds.generated.cs` contains enum names and IDs generated
  from the upstream mod layout.

The dedicated server has no player 0. Its slots start at 1 and it does not execute Unity TNH methods.
It maintains ephemeral TNH session state and explicit TNH protocol handlers, but does not run the
Unity TNH state machine, AI, objectives, or physics. Ordinary H3VR instances and TNH sessions share
one collision-free ID allocator because the mod stores both in its `activeInstances` map. Generic
passthrough is not a substitute for the explicit TNH handlers.

```mermaid
flowchart TD
  TCPUDP[TCP/UDP socket tasks] --> POST[bounded loop channel]
  POST --> LOOP[GameServer loop]
  LOOP --> H[ClientHandlers]
  H --> P[parsed player/object handlers]
  H --> R[room/controller relay]
  H --> U[unhandled/passthrough counters]
  LOOP --> SEND[ServerSend]
```

## Ownership and rooms

Every tracked object has a `trackedID`, `controller`, `scene`, and `instance` in the mod's protocol
and dedicated-server registry. The controller simulates/owns effects. `GameServer.ReleaseObjectsForClient`
and `HandleGiveObjectControl` transfer ownership to the lowest available peer in the room or destroy
objects if no peer remains. This behavior is implemented but not in-game verified.

`src/H3MP.DedicatedServer/Net/GameServer.cs` sends a join-sync flow: existing player spawns, tracked
objects in the room are replayed, existing controllers are asked for updated objects, and
`connectSync`/`connectionComplete` finish the join.
