# Security Audit Inventory

| Component | Audit Status | Notes |
|---|---|---|
| Dedicated server entrypoint/configuration | AUDITED | TLS, legacy transport, join passwords, logging, bans, and startup validation reviewed |
| TCP/UDP transport and framing | AUDITED | Replay protection, bounded framing, records, and malformed packet handling reviewed |
| Authentication and connection identity | AUDITED | Identity now includes per-connection generations for TNH host authority |
| Player rooms and instance routing | AUDITED | Scene/instance membership, late join, and disconnect cleanup reviewed |
| Object registry and handoff | AUDITED | Registration, controller ownership, cache limits, and disconnect cleanup reviewed |
| Shatterable crate relay | FIXED | Requires registered, controlled, same-room crate ownership |
| TNH session and host state | FIXED | Host connection identity, closed joins, and disconnect retirement reviewed |
| TNH peer-host handlers | FIXED | Host/controller checks added to settings, controller, token, and join flows |
| Dedicated TNH handlers | FIXED | Host/controller/initializer and revive authorization enforced |
| Spectator-host subsystem | AUDITED | Host/controller assignment and TNH start routing reviewed |
| Join password/index-server listing | AUDITED | Challenge, TLS, password, listing payload, and plaintext rejection reviewed |
| Metrics/admin/logging | AUDITED | Secrets and packet payload logging policy reviewed |
| Pterodactyl/Docker/deployment | AUDITED | Ports, secrets, config mounts, and container behavior reviewed |
| H3MPV2 peer-host networking | FIXED | TNH authority and host identity checks reviewed |
| H3MPV2 client networking | AUDITED | Handshake, serialization, transport, and response handling reviewed |
| H3MPV2 TNH Unity patches | NEEDS MANUAL VERIFICATION | Unity/H3VR assemblies unavailable for runtime verification |
| H3MPV2 crate receive handlers | NEEDS MANUAL VERIFICATION | Unity runtime effects unavailable for in-game verification |
| LaserSync client plugin | AUDITED | Attachment state and ownership behavior covered by 29 tests |
| Self-test suite | AUDITED | 332 security, protocol, and integration checks |
| Dependency manifests and lock data | AUDITED | NuGet and project dependencies reviewed |
