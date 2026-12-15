# Security Architecture

## Trust boundaries

- TCP and UDP peers are untrusted; the server authenticates and bounds every packet it dispatches.
- Client numeric player IDs are routing identities, not sufficient proof of host authority.
- The dedicated server stores per-connection identities for host authorization and retains numeric player IDs for protocol compatibility.
- Host-only operations require the TNH host connection.
- Controller-only operations require active TNH membership and the current controller role.
- Initializer operations require the active initialization request and initializer assignment.
- Tracked objects require registry ownership and matching room state before state relay.
- Peer-hosted games must enforce the same host/controller boundaries on the client hosting process.

## Protected state

TNH settings, controller assignment, phase/hold state, token updates, initialization, revive actions, session membership, and tracked-object state are protected by server-side role checks.
