# H3MP Laser Sync

Experimental BepInEx client plugin for H3MP 1.14.1. It synchronizes the mode, color and zero
setting of vanilla `LaserLightAttachment` objects using H3MP's existing tracked-item updates.
H3VR renders the beam locally from the tracked attachment; no separate beam is spawned.
H3MP itself already handles `LaserPointer` and `LAM` attachments.

The plugin also patches H3MP's challenge handshake and game transports. Set `Security.JoinPassword`
to the same high-entropy secret (at least 16 UTF-8 bytes) as the server's `JoinPassword` or
`JOIN_PASSWORD` environment variable. The extension advertises secure TCP and UDP, derives
transport-specific directional keys, encrypts/authenticates gameplay frames and datagrams, applies
replay protection, and reduces batch sizes for the encrypted UDP MTU. When no password is
configured, TLS is still required by default. To use a deliberately insecure legacy server, leave
the join password empty and set `Transport.RequireGameTls = false` on each client; the server must
also explicitly allow plaintext TCP and UDP as applicable.

TLS protects the complete game TCP connection from its first byte, including Welcome and challenge
proof. After successful negotiation, gameplay TCP and UDP packets also use authenticated encryption
and replay protection. The server reuses a configured PKCS#12 certificate or creates a persistent
self-signed certificate on first startup. Use the
`Transport.ServerCertificateSha256` setting only with a fingerprint verified out-of-band when the
server uses a self-signed certificate. `Transport.RequireIndexTls` protects index-server traffic;
disable it only for an explicitly trusted legacy endpoint.

If game-server certificate validation fails and no fingerprint pin is configured, the client shows a
confirmation dialog with the certificate subject, validation errors, and SHA-256 fingerprint.
**Connect anyway** accepts that certificate for this connection only; **Cancel** or no choice within
60 seconds rejects the connection. A configured fingerprint mismatch is always rejected without an
override prompt. Prefer a verified fingerprint pin or a certificate trusted by the operating system,
especially for public servers.

All players who use these attachments must install the plugin in their r2modman profile. Players
without it cannot see the additional state. This plugin does not add support for every other laser
type or arbitrary mod-specific state. It has not yet been tested with real H3VR clients.

On this dedicated server, tracked-object updates are currently part of the experimental opaque
relay. Set `"PassthroughRelay": true` in `Config.json` and restart the server. This also relays
other unvalidated gameplay messages: enable it only for trusted clients; see the project's
[`docs/PASSTHROUGH.md`](https://github.com/fatman958/h3mp-server/blob/custom/docs/PASSTHROUGH.md).

## Build and install

Use the game's actual managed assemblies, the H3MP 1.14.1 plugin DLL, and BepInEx's core folder.
They remain local and must not be included in the output or committed.

```sh
dotnet restore src/H3MP.LaserSync --source https://api.nuget.org/v3/index.json
dotnet build src/H3MP.LaserSync -c Release --no-restore \
  -p:H3vrManagedDir="/path/to/H3VR/h3vr_Data/Managed" \
  -p:H3mpAssemblyPath="/path/to/profile/BepInEx/plugins/H3MP/H3MP.dll" \
  -p:BepInExCoreDir="/path/to/profile/BepInEx/core"
```

Run `python3 src/H3MP.LaserSync/package.py` to create a local-import ZIP under `artifacts/`.
In r2modman, select the profile and use **Settings > Import local mod** to import that ZIP.
Alternatively, copy `src/H3MP.LaserSync/bin/Release/net35/H3MP.LaserSync.dll` into a folder under
the profile's `BepInEx/plugins` directory. Enable H3MP and launch through that profile.

## Validation

`dotnet run --project tests/H3MP.LaserSyncTest -c Release` exercises the plugin's state
handlers using isolated game/H3MP stubs. `dotnet run --project tests/H3MP.SelfTest -c Release`
also checks the tracked-item UDP and TCP relay. Neither replaces testing with two real H3VR
clients, including late join and ownership changes.
