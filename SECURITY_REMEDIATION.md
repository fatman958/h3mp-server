# Security Remediation

- Added per-connection identities to dedicated-server TNH sessions and retired host authority on host disconnect.
- Added dedicated and peer-host host/controller/initializer checks for TNH state changes.
- Added peer-host active-controller validation and closed-session join enforcement.
- Added targeted peer-host hold and start-hold routing in the dedicated server.
- Restricted revive messages to the player, host, or controller.
- Added shatterable-crate object-existence, ownership, scene, and instance checks.
- Updated `IMPLEMENTATION_PROGRESS.md` with the security implementation status.
