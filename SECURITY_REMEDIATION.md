# Security Remediation

- Added per-connection identities to dedicated-server TNH sessions and retired host authority on host disconnect.
- Added dedicated and peer-host host/controller/initializer checks for TNH state changes.
- Added peer-host active-controller validation and closed-session join enforcement.
- Added targeted peer-host hold and start-hold routing in the dedicated server.
- Restricted revive messages to the player, host, or controller.
- Added shatterable-crate object-existence, ownership, scene, and instance checks.
- Updated `IMPLEMENTATION_PROGRESS.md` with the security implementation status.
- Removed party leadership from server moderation authorization.
- Added explicit `AdminPlayerIds` configuration for kick/ban operations.
- Added per-connection feature identities and reconnect identity preservation.
- Added run-summary field limits and saturating profile totals.
- Bounded loadouts, run history dedupe, and custom packet registration.
- Added Pterodactyl `true/false` and `1/0` index-server parsing compatibility.
- Aligned side-mod manifest, assembly, package, and README versions to 2.3.0.
- Added privacy and data-retention documentation.
