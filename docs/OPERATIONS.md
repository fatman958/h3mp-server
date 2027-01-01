# Operations

## Config keys (all optional; Config.json from the mod still works)
| Key | Default | Meaning |
|---|---|---|
| `ListenAddress` | `0.0.0.0` | `::` = dual-stack IPv6 + IPv4 on one port (needs IPv6 enabled on the host) |
| `TickRate` | 60 | server update/UDP pose-relay frequency in Hz; higher rates increase network traffic |
| `LogFile` | `logs/h3mp-server.log` | base path; each process start creates a unique date-and-time-stamped file beside it, with a `.1` backup after 10 MB; set `null` to disable |
| `MinimumLogLevel` | `Trace` | `Trace`, `Debug`, `Info`, `Warn`, or `Error`; `Trace` captures all diagnostic levels and packet metadata |
| `LogPacketPayloads` | `false` | at `Trace`, include up to 48 bytes of packet-body hex (can expose gameplay data) |
| `LogRetentionDays` | `30` | delete timestamped logs older than this age; `0` disables age cleanup |
| `LogMaxFiles` | `100` | retain at most this many timestamped log files; `0` disables count cleanup |
| `LaserRelayEnabled` | `true` | observe H3MPV2 laser attachment updates and expose laser metrics |
| `UdpEncryptionRequired` | `true` | require authenticated encrypted UDP; set `false` only to allow insecure legacy clients |
| `TcpEncryptionRequired` | `true` | require authenticated encrypted game TCP; set `false` only to allow insecure legacy clients |
| `GameTlsCertificatePath` | `game-server.pfx` | PKCS#12 (`.pfx`/`.p12`) certificate path; a persistent self-signed certificate is generated if the file is absent |
| `GameTlsCertificatePassword` | empty | optional password for the supplied or generated game TLS PKCS#12 file |
| `UdpReplayWindowSeconds` | `0` | extra exact-payload replay suppression for legacy plaintext UDP; secure UDP has sequence-window replay protection |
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
| `ModlistEnforcement` | 2 | H3MP browser policy: `0` exact mod-list match, `1` require listed mods, `2` disabled |
| `RequiredMods` | `[]` | plugin IDs advertised to browser clients when enforcement is enabled (maximum 512 IDs, 256 printable ASCII characters each) |
| `JoinPassword` | empty | shared secret for secure game transport; required with at least 16 UTF-8 bytes when either encryption-required option is true |
| `JoinChallengeEnabled` | `true` | per-connection password challenge; required whenever `JoinPassword` is set (plaintext password authentication is unsupported) |
| `IndexServerTlsEnabled` | `true` | use TLS 1.2/1.3 with certificate validation for index-server connections |
| `IndexServerTlsName` | empty | optional TLS certificate hostname override |
| `IndexServerAllowPlaintext` | `false` | explicit legacy-only escape hatch for non-TLS index servers |
| `PassthroughRelay` | `false` | enable experimental raw relays for unimplemented gameplay packets; see [PASSTHROUGH.md](PASSTHROUGH.md) |
| `MetricsPort` | 0 | optional HTTP port for `/metrics` and `/healthz`; 0 = disabled |

The metrics HTTP endpoint has no authentication. It is disabled by default and binds to loopback
by default; keep it private or restrict remote access with a firewall or authenticated proxy.

CLI: `--listen`, `--log-file`, `--log-level`, `--metrics-port`, `--no-console`, plus the existing options.
The Pterodactyl egg exposes index-server options, `SERVER_PASSWORD`, `JOIN_PASSWORD`,
`TCP_ENCRYPTION_REQUIRED`, `UDP_ENCRYPTION_REQUIRED`, and the game TLS certificate path/password.
Secure TCP and UDP are enabled by default, so configure a high-entropy `JOIN_PASSWORD` (at least
16 UTF-8 bytes) before starting. The server creates a persistent self-signed PKCS#12 identity if
the configured certificate file is absent. Set an encryption-required option to `false` only when
intentionally allowing legacy plaintext clients on that transport.
For manual installs, use the equivalent `Config.json` keys. The optional browser password is SHA-256 hashed for H3MP's index protocol. TLS protects the hash in
transit when index TLS is enabled; use a unique browser password and do not enable the explicit
plaintext compatibility option on untrusted networks.
Game TCP uses certificate-validated TLS from the first byte, including the Welcome and challenge
proof. After successful challenge negotiation, TCP and UDP also use authenticated encryption with
per-connection, transport-specific directional keys and sequence-based replay protection.
Players behind one NAT share an IP: raise `MaxConnectionsPerIp` if a household needs more than 4 slots.
The internal dispatch queue is bounded (256 work items / 64 MiB of queued network payload): TCP
readers backpressure when full, while excess UDP datagrams are dropped and counted in metrics.
Each TCP client's outbound queue is bounded to 65,536 messages and 16 MiB; a client exceeding
either limit is disconnected as too slow. The standalone client emulator also applies bounded
backpressure while processing incoming TCP packets.

## Diagnostics

Logs are written to the console and to a unique file such as
`logs/h3mp-server-2026-12-06_00-07-39-499.log` by default. Every process start creates a new file;
if a start collides within the same millisecond, a numeric suffix is added. The active file rotates
to its own `.1` backup after 10 MB. Set `MinimumLogLevel` to a higher level to reduce logging.
Packet metadata is included at `Trace`; truncated packet-body hex remains opt-in with
`LogPacketPayloads: true`. Packet payloads may contain gameplay state; only enable payload logging
for troubleshooting and share logs intentionally.

The logs include connection attempts/rejections, assigned player slots, room transitions, TCP and UDP
packet direction/ID/name/size, sync requests and completions, malformed UDP counters, and disconnect
reasons. Empty UDP batch keepalives are omitted to avoid flooding logs. `MetricsPort` also exposes
rejected UDP datagram counters and pending object-sync waiters. Send the log covering the failed attempt along with the exact server
startup arguments/config (remove public IPs if desired).

For a client stuck while loading indexes, look for incoming `trackedObject` packets followed by
outgoing `trackedObject` packets and `Registered tracked object` debug lines. When joining a populated
room, `Object sync complete` should appear for each existing player before cached objects are replayed.

For the VIP H3MP 1.14.1 package, enable `IndexServerEnabled` to list this server in the public browser.
`IndexServerPassword` and the configured mod-list policy apply only to joins initiated through that
browser. Direct-IP joins do not exchange mod lists and therefore do not enforce `RequiredMods`.
The server needs outbound TCP access to the configured index-server address; clients still need
inbound TCP and UDP access to the game port.

## Admin console (stdin)
`status`, `packets`, `kick <id>`, `ban <id|ip>`, `unban <ip>`, `bans`, `stop`, `help`.
Use `packets` to inspect counts for unhandled packets and experimental relays.
Under systemd/Docker there is no stdin: edit `bans.txt` and restart, or run interactively when you need it.

## Deploy
* Docker: see `Dockerfile` header (publish TCP **and** UDP).
* systemd: `deploy/h3mp-server.service`.

## Still not done
Direct-IP mod-list enforcement, UPnP, and benchmarks. Browser mod-list enforcement uses the existing
H3MP index-server contract. Direct-IP joins use `JoinPassword` challenge
authentication in the secure default configuration; the explicit legacy mode has no transport
authentication. Index-server passwords only gate browser joins. Bans are by IP only.
