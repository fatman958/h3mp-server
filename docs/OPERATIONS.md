# Operations

## Config keys (all optional; Config.json from the mod still works)
| Key | Default | Meaning |
|---|---|---|
| `ListenAddress` | `0.0.0.0` | `::` = dual-stack IPv6 + IPv4 on one port (needs IPv6 enabled on the host) |
| `TickRate` | 60 | server update/UDP pose-relay frequency in Hz; higher rates increase network traffic |
| `LogFile` | `logs/h3mp-server.log` | also log to this file (dated lines, rotates to `FILE.1` at 10 MB); set `null` to disable |
| `MinimumLogLevel` | `Info` | `Trace`, `Debug`, `Info`, `Warn`, or `Error` |
| `LogPacketPayloads` | `false` | at `Trace`, include up to 48 bytes of packet-body hex (can expose gameplay data) |
| `BanFile` | `bans.txt` | one IP per line, `#` comments; rewritten by `ban`/`unban` (comments are lost on rewrite) |
| `MaxConnectionsPerIp` | 4 | simultaneous connections per source IP, 0 = off |
| `MaxConnectsPerIpPerMinute` | 30 | new connections per source IP per minute, 0 = off |
| `MaxPacketsPerSecond` | 10000 | per client, counts batch items and unimplemented packets, 0 = off |
| `MaxTrackedObjects` | 10000 | maximum number of tracked objects cached by the server |
| `MaxObjectCacheBytes` | 134217728 | maximum total bytes retained by the tracked-object cache |
| `IndexServerEnabled` | `false` | register this server in the H3MP public browser |
| `IndexServerAddress` | `h3mp.tommysoucy.vip` | H3MP index-server hostname or IP |
| `IndexServerPort` | 7862 | H3MP index-server TCP port |
| `IndexServerPassword` | empty | optional password for browser joins |
| `PassthroughRelay` | `false` | enable experimental raw relays for unimplemented gameplay packets; see [PASSTHROUGH.md](PASSTHROUGH.md) |
| `MetricsPort` | 0 | optional HTTP port for `/metrics` and `/healthz`; 0 = disabled |

CLI: `--listen`, `--log-file`, `--log-level`, `--metrics-port`, `--no-console`, plus the existing options.
The Pterodactyl egg exposes `INDEX_SERVER_ENABLED`, `INDEX_SERVER_ADDRESS`, `INDEX_SERVER_PORT`, and
`SERVER_PASSWORD`. For manual installs, use the equivalent `Config.json` keys. The optional password
is SHA-256 hashed for H3MP's index protocol; choose a unique password because that protocol does not
encrypt the hash in transit.
Players behind one NAT share an IP: raise `MaxConnectionsPerIp` if a household needs more than 4 slots.
The internal dispatch queue is bounded (256 work items / 64 MiB of queued network payload): TCP
readers backpressure when full, while excess UDP datagrams are dropped and counted in metrics.
Each TCP client's outbound queue is bounded to 65,536 messages and 16 MiB; a client exceeding
either limit is disconnected as too slow. The standalone client emulator also applies bounded
backpressure while processing incoming TCP packets.

## Diagnostics

Logs are written to the console and `logs/h3mp-server.log` by default. To capture detailed connection
and packet metadata, start with `--log-level Debug` (or `-v`). For truncated packet hex and trace-level
events, set `MinimumLogLevel` to `Trace` and `LogPacketPayloads` to `true`. Packet payloads may contain
gameplay state; only enable payload logging for troubleshooting and share logs intentionally.

The logs include connection attempts/rejections, assigned player slots, room transitions, TCP and UDP
packet direction/ID/name/size, sync requests and completions, malformed UDP counters, and disconnect
reasons. Empty UDP batch keepalives are omitted to avoid flooding Debug logs. `MetricsPort` also exposes
rejected UDP datagram counters and pending object-sync waiters. Send the log covering the failed attempt along with the exact server
startup arguments/config (remove public IPs if desired).

For a client stuck while loading indexes, look for incoming `trackedObject` packets followed by
outgoing `trackedObject` packets and `Registered tracked object` debug lines. When joining a populated
room, `Object sync complete` should appear for each existing player before cached objects are replayed.

For the VIP H3MP 1.14.1 package, enable `IndexServerEnabled` to list this server in the public browser.
`IndexServerPassword` gates joins requested through that browser. Direct-IP joins bypass the index
server and are not password-protected by the game-server protocol. The server needs outbound TCP
access to the configured index-server address; clients still need inbound TCP and UDP access to the
game port.

## Admin console (stdin)
`status`, `packets`, `kick <id>`, `ban <id|ip>`, `unban <ip>`, `bans`, `stop`, `help`.
Use `packets` to inspect counts for unhandled packets and experimental relays.
Under systemd/Docker there is no stdin: edit `bans.txt` and restart, or run interactively when you need it.

## Deploy
* Docker: see `Dockerfile` header (publish TCP **and** UDP).
* systemd: `deploy/h3mp-server.service`.

## Still not done
Game-protocol authentication/encryption, mod-list enforcement, UPnP, benchmarks. Index-server
passwords only gate browser joins; direct-IP access is not authenticated. Bans are by IP only.
