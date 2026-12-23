# Implementation Progress

This checklist combines the roadmap, investigation documents, handler analysis, and actual source.
Statuses describe verified implementation, not feature ideas.

## Baseline

- Dedicated server .NET 8 Release build passes with 0 warnings and 0 errors.
- H3MP.SelfTest passes 358/358 and H3MP.LaserSyncTest passes 29/29.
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
| TNH authority | COMPLETED | Host-only settings/controller assignment; controller/initializer-only run state; revive allowed only by the player, host, or controller; member requests routed only to the controller; closed sessions reject new members after the host starts | 331/331 self-tests |
| TNH level/phase/hold | COMPLETED | Level, Take/Hold/complete/fail, hold analysis/barriers/encryption | Added |
| TNH death/token/reset/revive | COMPLETED | State updates and compatible relays | Added |
| TNH late-join snapshots | COMPLETED | Full `ReadTNHInstance(true)` compatible snapshot | Added |
| TNH initializer election | COMPLETED | First request wins; duplicate and wrong initializer rejected | 199/199 self-tests |
| TNH crate health/token/loot | COMPLETED | Relay tracked-ID crate health, token, loot, damage, and destroy packets without passthrough | 210/210 self-tests |
| TNH Sosig kill/system-node/challenge | PARTIAL | System node/challenge and Sosig kill handlers exist; crate integration and real H3VR remain | Emulator/socket tests |
| Side-mod reconnect and lobby features | COMPLETED | Reconnect tokens, parties, room chat, votes, run summaries, profiles, leaderboards, loadouts, overlays, dynamic settings, pause/reset, and moderator hooks | 358/358 self-tests |
| TNH score/statistics persistence | BLOCKED | Mod sends no persistent run-result protocol or database contract | Protocol addition requires mod decision |
| Real H3VR TNH gameplay | BLOCKED | Requires actual H3VR client, Unity, and VR testing | Manual |

## Spectator and instance support

| Feature | Status | Requirements / implementation plan | Tests |
|---|---|---|---|
| Add standalone instance | COMPLETED | Commits `a577616`, `2e811ef`; allocate/relay an instance ID and replay existing instances to late joiners | Socket self-tests |
| Shared TNH/standalone instance IDs | COMPLETED | One allocator excludes active rooms, standalone instances, and TNH sessions; prevents collisions in the mod's shared `activeInstances` map | Regression fails before fix; 213/213 self-tests pass |
| Spectator host registration | COMPLETED | Dedicated client claims and unregisters spectator-host capability | Commit `be28f0c` |
| Spectator host assignment | COMPLETED | Assign available spectator host to requesting controller | Commit `be28f0c` |
| Spectator host order/start/ready | COMPLETED | Relay TNH lobby setup and start packets | Commit `be28f0c` |
| Spectator host reassignment | COMPLETED | Remove unavailable host and reassign/debounce | Commit `be28f0c` |

## Mod compatibility and configuration

| Feature | Status | Requirements / implementation plan | Tests |
|---|---|---|---|
| Max-health per scene/instance | COMPLETED | Static per-scene/per-instance configuration serialized in welcome packet | Commit `5c1622a` |
| Mod-list enforcement | PARTIAL | Configured plugin IDs and modes 0/1/2 are advertised through the existing H3MP index-listing contract; direct-IP joins have no mod-list exchange | Fake-index socket tests cover required and disabled modes; client browser UI remains source-verified/manual |
| Client/server protocol version | NOT STARTED | Mod must send or prove compatibility; no packet currently provides this | Test/protocol decision |
| Custom packet negotiation | COMPLETED | Register, deduplicate, advertise, and relay negative custom packet IDs | Commit `f90ec90` |
| UPnP | BLOCKED | Dedicated-server hosting should use host/firewall configuration instead; no existing UPnP dependency for net8 | Deployment decision |

## Object and gameplay relay

| Feature | Status | Requirements / implementation plan | Tests |
|---|---|---|---|
| 12 object registry packets | COMPLETED | Tested join/cache/controller handoff | Existing self-tests |
| 16 known damage/controller packets | COMPLETED | Explicit object-controller routing | Existing self-tests |
| Generic matching-name relay | IMPLEMENTED EXPERIMENTAL | Raw room relay, not semantic gameplay support | Existing passthrough test |
| 120 routed object packets | NOT STARTED/EXTERNAL BLOCKER | Needs per-packet field layouts and real-game tests; existing passthrough is unsafe to call complete | Per-handler tests |
| TNH crate packets | COMPLETED | Explicit tracked-ID crate health/token/loot/damage/destroy handlers | Commit `d852d24` |
| Tracked firearm action relays | COMPLETED | Parses 17 verified firearm packets, including `flintlockWeaponFire`, `flintlockWeaponBurnOffOuter`, `LAPD2019Fire`, `attachableFirearmFire`, `chamberRound`, `gatlingGunFire`, `grappleGunFire`, and `stingerLauncherFire`; rejects malformed/non-finite data, checks object ownership and room, relays to peers over TCP without echoing to sender; separate route diagnostics | Ownership, payload, invalid-input, and metrics self-tests |
| Carl Gustaf state relays | COMPLETED | Validates tracked-object ownership and exact payloads for latch type/state and shell-slide state updates; relays unchanged fields to room peers without owner echo | Socket payload, spoof, and malformed-input tests |
| Sight adjustment state relays | COMPLETED | Validates tracked-object ownership, exact payloads, and non-negative component indices for sight-flipper and sight-raiser updates; relays unchanged state to room peers without owner echo | Socket payload, spoof, malformed-input, and invalid-index tests |
| Round explosion relay | COMPLETED | Validates tracked-object ownership, finite velocity multiplier, and exact payload before relaying round explosion parameters to room peers | Socket payload, spoof, non-finite, and malformed-input tests |
| LAPD 2019 battery extraction relay | COMPLETED | Validates tracked-object ownership and exact payload before notifying room peers of battery extraction | Socket payload, spoof, and malformed-input tests |
| LAPD 2019 battery load relay | COMPLETED | Validates ownership and room membership of both the LAPD device and battery before relaying the load event | Socket tests cover both object owners, unknown IDs, payload fidelity, and malformed input |
| Sosig vaporization relay | COMPLETED | Validates tracked-object ownership and exact IFF payload before relaying the vaporization event | Socket payload, spoof, and malformed-input tests |
| AutoMeater state relays | COMPLETED | Validates tracked-object ownership and exact payloads for operating-state and blade-activation changes before room relay | Socket payload and spoof tests; malformed operating-state payload rejection |
| Sosig byte-state relays | COMPLETED | Validates tracked-object ownership and exact payloads for current/original IFF, body-state, and speech-state changes before room relay | Socket payload and spoof tests |
| Remaining shot/fire/weapon synchronization | PARTIAL | 17 verified firearm packets are explicit; other weapon/fire packet layouts and real H3VR behavior remain unverified | Per-handler tests and manual H3VR verification |
| Ammo round insertion | PARTIAL | `magazineAddRound`, `clipAddRound`, and `speedloaderChamberLoad` validate tracked IDs, round class, chamber index, payload size, and ownership; magazine/clip loading and other ammo-state packets remain | Socket payload, spoof, and malformed-input tests |
| Sosig synchronization | PARTIAL | `sosigWeaponFire` validates recoil/projectile data and routes only from the tracked-object owner; per-Sosig tracking, other state packets, and actual H3VR behavior remain unverified | Socket tests; manual H3VR verification |
| Construct/TNH-specific systems | PARTIAL | `nodeFire` validates velocity and direction and routes only from the tracked-object owner; other construct/TNH system payloads and in-game behavior remain unverified | Socket tests; manual H3VR verification |

## Remaining deployment/documentation

| Feature | Status | Requirements / implementation plan | Tests |
|---|---|---|---|
| Pterodactyl source pin | PARTIAL | Operator-supplied compatible TLS source and checksum | Installer/egg manual |
| Docker/systemd deployment | COMPLETED | Existing deployment files | Manual/live unavailable |
| Real Pterodactyl install | BLOCKED | Requires Pterodactyl host and compatible source archive | Manual |
| Real H3VR build/runtime | BLOCKED | H3VR assemblies exist locally but original source and headset test environment are not automation-verified | Manual |
