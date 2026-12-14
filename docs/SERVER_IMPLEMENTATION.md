# Dedicated-server implementation

## Process model

`src/H3MP.DedicatedServer/Net/GameServer.cs` is the server core. It binds one TCP listener and one
UDP socket to the configured port, creates 1..N player slots, and runs a single loop task. Socket
tasks only post bounded loop work. All rooms, player, object, and TNH counters are loop-thread state.

No Unity assembly is referenced. `H3MP.DedicatedServer.csproj` targets `net8.0`.

## Startup

`src/H3MP.DedicatedServer/Program.cs` loads `Config.json`, applies CLI overrides, opens logs,
loads TLS configuration, and starts `GameServer`.

Important settings are defined in
`src/H3MP.DedicatedServer/ServerConfig.cs`: listen/TCP-UDP port, max clients, tick rate, join
password/challenge, TLS certificates, index-server registration, passthrough, metrics, limits,
bans, and packet/object cache limits.

## Join flow

```mermaid
sequenceDiagram
  participant C as Client
  participant S as Dedicated server
  C->>S: TCP welcome
  S-->>C: welcome/challenge
  C->>S: welcomeReceived + proof/capabilities
  S-->>C: existing spawnPlayer packets
  S-->>C: connectSync
  S-->>C: connectionComplete
  S->>C: requestUpToDateObjects
  C-->>S: tracked objects/sync completion
```

`WelcomeReceived` validates the join password and secure-transport capability. It registers the
player, puts it in `Rooms`, replays matching object cache entries, asks peers for object updates,
and sends `connectSync` and `connectionComplete`.

## Implemented handlers

`src/H3MP.DedicatedServer/Handlers/ClientHandlers.cs` implements:

- welcome/ping, player state/scene/instance/IFF/color/damage;
- batched UDP;
- clean disconnect;
- tracked object and object registry packets;
- 16 known object-damage packets routed to tracked-object controllers;
- breakable-glass damage routed to its controller.

The registry accepts only controller-owned updates and transfer requests. It allocates server
tracked IDs and caches opaque bodies.

## TNH status

The dedicated server now maintains an ephemeral `TNHSession` per allocated TNH instance. It
implements creation/membership, settings, controller/initializer assignment, level/phase/hold
state, death/revival, scored-token updates, barriers/analysis/encryption state, reset, host-start,
and late-join snapshots. Packet handlers are in
`src/H3MP.DedicatedServer/Handlers/ClientHandlers.cs`, with wire-compatible builders in
`src/H3MP.DedicatedServer/Handlers/ServerSend.cs`.

The dedicated server still does not execute Unity TNH gameplay: enemy AI, patrol generation,
hold objective logic, scoring UI, and physics run on H3MPV2 clients. Spectator-host packets
remain an upstream-host feature and are not implemented as dedicated session authority.
The generic `PassthroughRelay` remains experimental and does not replace the validated TNH handlers.

## Relay and object routing

Object-damage packets are delivered to the registered controller. Player damage is delivered only
to the target player in the same room. Generic passthrough forwards opaque packets in the sender's
scene/instance. It does not know TNH semantics.

When a controller leaves a room, `GameServer.ReleaseObjectsForClient` transfers owned objects to the
lowest peer ID or destroys them if no peer remains. This is socket-level behavior and is not
game-verified.

## Disconnect and reconnection

The dedicated server has no persistent player identity: a TCP connection receives a reusable slot.
Disconnect removes the room member, releases/broadcasts object ownership, and sends
`clientDisconnect`. UDP endpoint and TCP peer IP constraints protect endpoint binding. Late/stale
disconnect packets are ignored by the upstream mod handler based on timestamps.

The dedicated implementation reuses slot IDs after close and recreates state only at welcome;
session reconnection to the previous TNH instance is not implemented.
