# Implementation Progress

This checklist combines the roadmap, investigation documents, handler analysis, and actual source.
Statuses describe verified implementation, not feature ideas.

## Baseline

- Dedicated server .NET 8 build and 194/194 self-tests pass.
- Laser sync tests pass 29/29.
- H3MP 1.14.1 client enum names and IDs match.
- Real H3VR/VR gameplay remains a manual verification requirement.

## Foundation and transport

| Feature | Status | Requirements / implementation plan | Tests |
|---|---|---|---|
| TCP and UDP transport | COMPLETED | Framing, sockets, batching, bounds | Existing self-tests |
| Game TLS | COMPLETED | PKCS#12 server identity and TLS 1.2/1.3 | Existing TLS tests |
| Join challenge and password | COMPLETED | HMAC challenge, secure capability negotiation | Existing join tests |
| UDP replay/session crypto | COMPLETED | Directional authenticated records and replay protection | Existing crypto tests |
| Object registry | COMPLETED | Tracked IDs, opaque cache, ownership, handoff | Existing registry tests |
| Player room/session state | COMPLETED | Scene, instance, IFF, player state | Existing join tests |
| Index-server listing | COMPLETED | Registration, player count, browser password | Existing index tests |
| Metrics and operations | COMPLETED | Health, Prometheus metrics, logs, bans | Existing metrics tests |

## Take & Hold

| Feature | Status | Requirements / implementation plan | Tests |
|---|---|---|---|
| TNH session creation | COMPLETED | Create allocated instances and broadcast snapshot | Added |
| TNH membership | COMPLETED | Active/played/dead player sets and leave cleanup | Added |
| TNH settings | COMPLETED | Progression, equipment, health, target, AI, radar, spawner, backpack, multiplier, reload, seed, level ID | Added |
| TNH level/phase/hold | COMPLETED | Level, Take/Hold/complete/fail, hold analysis/barriers/encryption | Added |
| TNH death/token/reset/revive | COMPLETED | State updates and compatible relays | Added |
| TNH late-join snapshots | COMPLETED | Full `ReadTNHInstance(true)` compatible snapshot | Added |
| TNH initializer election | COMPLETED | First request wins; duplicate and wrong initializer rejected | Self-test pending |
| TNH crate health/token/loot | NOT STARTED | Track crate state and relay tracked-ID packet fields | Test first |
| TNH Sosig kill/system-node/challenge | PARTIAL | System node/challenge and Sosig kill handlers exist; crate integration and real H3VR remain | Emulator/socket tests |
| TNH score/statistics persistence | BLOCKED | Mod sends no persistent run-result protocol or database contract | Protocol addition requires mod decision |
| Real H3VR TNH gameplay | BLOCKED | Requires actual H3VR client, Unity, and VR testing | Manual |

## Spectator and instance support

| Feature | Status | Requirements / implementation plan | Tests |
|---|---|---|---|
| Add standalone instance | COMPLETED | Commit `a577616`; allocate/relay an instance ID and replay existing instances to late joiners | 196/196 self-tests |
| Spectator host registration | NOT STARTED | Each dedicated client may claim the mod's spectator-host role | Test first |
| Spectator host assignment | NOT STARTED | Assign available spectator host to requesting controller | Test first |
| Spectator host order/start/ready | NOT STARTED | Relay TNH lobby setup and start packets | Test first |
| Spectator host reassignment | NOT STARTED | Remove unavailable host and reassign/debounce | Test first |

## Mod compatibility and configuration

| Feature | Status | Requirements / implementation plan | Tests |
|---|---|---|---|
| Max-health per scene/instance | NOT STARTED | Store and send welcome/maxHealth server packets | Test first |
| Mod-list enforcement | BLOCKED | No client/server mod-list payload contract exists | Requires mod protocol change |
| Client/server protocol version | NOT STARTED | Mod must send or prove compatibility; no packet currently provides this | Test/protocol decision |
| Custom packet negotiation | NOT STARTED | H3MP mod API advertises custom IDs; dedicated server has no registry contract | Protocol implementation |
| UPnP | BLOCKED | Dedicated-server hosting should use host/firewall configuration instead; no existing UPnP dependency for net8 | Deployment decision |

## Object and gameplay relay

| Feature | Status | Requirements / implementation plan | Tests |
|---|---|---|---|
| 12 object registry packets | COMPLETED | Tested join/cache/controller handoff | Existing self-tests |
| 16 known damage/controller packets | COMPLETED | Explicit object-controller routing | Existing self-tests |
| Generic matching-name relay | IMPLEMENTED EXPERIMENTAL | Raw room relay, not semantic gameplay support | Existing passthrough test |
| 120 routed object packets | NOT STARTED/EXTERNAL BLOCKER | Needs per-packet field layouts and real-game tests; existing passthrough is unsafe to call complete | Per-handler tests |
| TNH crate packets | NOT STARTED | Implement tracked-ID crate state/loot/damage/destroy handling | Test first |
| Shot/fire/weapon synchronization | NOT STARTED | Per-object tracked IDs and exact payload semantics | External H3VR verification |
| Sosig synchronization | NOT STARTED | Per-Sosig tracked IDs and exact state payload semantics | External H3VR verification |
| Construct/TNH-specific systems | NOT STARTED | Per-object tracked payload semantics | External H3VR verification |

## Remaining deployment/documentation

| Feature | Status | Requirements / implementation plan | Tests |
|---|---|---|---|
| Pterodactyl source pin | PARTIAL | Operator-supplied compatible TLS source and checksum | Installer/egg manual |
| Docker/systemd deployment | COMPLETED | Existing deployment files | Manual/live unavailable |
| Real Pterodactyl install | BLOCKED | Requires Pterodactyl host and compatible source archive | Manual |
| Real H3VR build/runtime | BLOCKED | H3VR assemblies exist locally but original source and headset test environment are not automation-verified | Manual |
