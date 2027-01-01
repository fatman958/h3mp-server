# Network flow

## Transport

Both implementations use TCP for session/object frames and UDP for frequent pose/batch traffic.
The dedicated server binds TCP and UDP on the same port.

Derived upstream wire format:

- TCP: `[int32 little-endian frame length][payload]`;
- payload: `[int32 packet ID][fields]`;
- strings, where used, are length-prefixed byte strings;
- Vector3/Quaternion and numeric fields follow the mod packet writers.

Enums are in `src/H3MPV2/src/networking/Packet.cs`; dedicated IDs are generated in
`src/H3MP.DedicatedServer/Protocol/PacketIds.generated.cs`. Client and server IDs are separate
namespaces.

## Packet dispatch

```mermaid
flowchart LR
  RX[TCP/UDP payload] --> PID[packet ID]
  PID --> UP{In-game host?}
  UP -->|client->host| SH[Server.packetHandlers]
  SH --> HH[ServerHandle]
  HH --> LS[local Unity effect]
  HH --> SR[ServerSend]
  SR --> CL[ClientHandle]
  UP -->|dedicated| DH[ClientHandlers table]
  DH --> OK[parsed relay/registry]
  DH --> UH[unhandled/passthrough]
  OK --> DS[ServerSend]
```

## Upstream in-game host

`src/H3MPV2/src/networking/Server.cs` has a positional `ClientPackets` handler table.
`ServerHandle.cs` checks or mutates in-game state and calls `ServerSend.cs`.
Relayed packets must use `ServerPackets` IDs and may insert sender/target fields.

## Side-mod feature protocol

Side-mod features use negotiated negative custom packet IDs. The dedicated server accepts
semantic feature handler IDs and rejects malformed or unauthorized payloads:

- `h3mp.feature.protocol`: mod/protocol version negotiation
- `h3mp.feature.reconnect` and `h3mp.feature.reconnect.token`: disconnect/reconnect recovery
- `h3mp.feature.party.*`: party invitation and membership
- `h3mp.feature.chat`: room-scoped text chat
- `h3mp.feature.vote`: active-player voting
- `h3mp.feature.run.submit`: duplicate-checked run summaries
- `h3mp.feature.profile.*` and `h3mp.feature.leaderboard.*`: persistent statistics
- `h3mp.feature.loadout.*`: per-player loadout data
- `h3mp.feature.overlay.*`: TNH overlay state
- `h3mp.feature.dynamic.settings`: host-authorized balance settings
- `h3mp.feature.session.*`: host-authorized pause/reset
- `h3mp.feature.admin.*`: party-leader moderation

Examples:

- `playerState`: dedicated UDP batch; host reinserts sender ID.
- `playerScene`/`playerInstance`: room change and object-sync request.
- `giveObjectControl` and `destroyObject`: object ownership.
- `TNHSetLevel`, `TNHSetPhase*`, `TNHHold*`: TNH controller state.

## Dedicated server

`ClientHandlers.cs` uses a packet-ID table. Implemented handlers parse fields and rebuild server
packets. Unimplemented packets are logged/counted, not simulated.

Packet payload size and malformed reads are bounds-checked. Protocol exceptions drop the packet;
20 malformed packets disconnect a client. TCP is TLS-protected when configured; UDP and inner TCP
records use session keys for encrypted modes.

## UDP batching

The upstream and dedicated implementations batch multiple frames under a `batchedPacket` packet,
with a roughly 1300-byte datagram budget. Dedicated server batching is tick-driven and coalesces
pose packets latest-wins per sender.

Nested batching is rejected. The dedicated server binds UDP only to the TCP peer IP.

## Join/object sync

The dedicated join sequence mirrors the upstream join shape:

1. spawn existing players;
2. add the newcomer to room state;
3. announce join to existing peers;
4. replay cached tracked objects;
5. request fresh objects from existing controllers;
6. complete synchronization.

Exact object serialization layouts remain opaque and are not decoded by the dedicated server.
