# Security Remaining Risks

## Manual verification required

- Unity/H3VR assembly APIs and Harmony patches could not be executed in this environment.
- Peer-host runtime behavior requires a live H3VR host and client.
- Real VR gameplay, crate destruction, hold transitions, and controller handoff require manual testing.

## Design limitations

- Peer-host authority relies on the hosting mod process and cannot provide stronger guarantees if the host process itself is compromised.
- No persistent score or leaderboard system is implemented; no server-side economy or reward system exists to audit.
- Live network exposure, firewall, reverse proxy, and Pterodactyl deployment require host-environment validation.
- Dependency and secret scanners require credentials or third-party access and were not executed against production systems.
