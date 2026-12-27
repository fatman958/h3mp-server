# H3MP compatibility

## H3MP 1.14.1

The attached package identifies itself as version `1.14.1` (author `VIP`). Its managed assembly's
`ClientPackets` (200 entries) and `ServerPackets` (209 entries) enums were compared with
`PacketIds.generated.cs`: names and numeric IDs match with no differences. The included `Config.json`
uses the keys supported by this server; H3MP-only settings such as `IP`, `Username`, `ISList`,
`Public`, and `UPnP` are intentionally ignored by the dedicated server. The dedicated server
supports the index-listing `ModlistEnforcement` modes and configured `RequiredMods` IDs.

The server can register with the H3MP public index server when `IndexServerEnabled` is true. It
supports public listing, browser-password checks, and mod-list enforcement through the H3MP
index-server listing contract. Direct-IP joins bypass both browser-only checks; they still use the
separate `JoinPassword` challenge in the secure default configuration.

The dedicated server has not been validated with the actual game client. Initial tracked-object ID
allocation and registration now follow the mod's wire format, but object hand-off and opaque packet
relays remain experimental. The server now transfers object control when a controller leaves a room,
routes player damage to its target and known object-damage packets to their controllers, and preserves
the UDP transport for `trackedObjects`. These protocol paths have socket-level tests, not in-game
verification. The package README also explicitly warns that this mod build and its Take & Hold patches
may be untested.

The server reports H3MP 1.14.1 as its protocol target at startup. H3MP does not send its client version
in the join handshake, so the server cannot detect or reject a client with a different version.

### Real-client validation checklist

The emulator and self-tests do not load H3VR or other mods. Before calling a build game-compatible,
test with two unmodified H3MP clients and record the game, H3MP, and server versions:

1. Join the same scene and instance; verify both players' avatars and movement.
2. Join after objects already exist; verify the late-join object snapshot.
3. Use a weapon and breakable glass; verify firing, damage, and synchronized state.
4. Change scene/instance and disconnect the object controller; verify control transfer or cleanup.
5. Test Take & Hold and each networked mod separately; do not infer support from the matching packet IDs.

For a failed attempt, use the default `Trace` level, which records packet metadata. For packet hex
diagnostics, set `LogPacketPayloads: true`. Each server start writes a separate timestamped file
under `logs/` by default; see [OPERATIONS.md](OPERATIONS.md).
