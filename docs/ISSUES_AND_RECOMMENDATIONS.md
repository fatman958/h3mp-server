# Issues and recommendations

## Critical verification gaps

1. **No real H3VR source or game validation.**
   Reflection and enum names do not establish complete behavior. Hold, scoring, patrol, objective,
   equipment, and TNHTweaker behavior remain unverified.
2. **Dedicated TNH support is state/relay support, not Unity gameplay simulation.**
   It has no real H3VR TNH objective, AI, patrol, or scoring implementation.
   `PassthroughRelay` is not a substitute for validated TNH handlers.
3. **Dedicated spectator-host behavior is not equivalent to upstream host slot 0.**
   Registration, assignment, setup/start/ready, and reassignment packets are implemented for
   connected clients, but the server does not emulate a virtual host player or its Unity lifecycle.
4. **Object payload layouts are opaque.**
   The dedicated registry rewrites IDs/controller fields in limited cases but does not decode most
   tracked data or verify it against the Unity implementation.

## Gameplay risks

- Controller transfer rules are custom and can disagree with object-specific Unity state.
- TNH randomization must remain deterministic across clients for equivalent seed/barrier/objective
  state. The mod copies indices and data, but game-level seed behavior was not verified.
- Scoring/TNH statistics are explicitly incomplete in `TNH_ManagerPatch.SetPhaseTakePrefix`.
- Dead/spectating players, revival, and leave-on-death behavior depend on patched vanilla methods.
- Reconnection and late join to an active TNH run need a complete snapshot test.

## Networking risks

- Generic passthrough may use wrong transport direction, omit sender/target fields, or route to the
  wrong peer.
- Packet sizes, UDP replay, malformed data, and slow-client limits are implemented defensively, but
  payload semantics are not.
- Direct-IP join bypasses index-server browser passwords; `JoinPassword` remains the separate
  gameplay-auth barrier.
- Mod-list checks currently apply only to browser joins through the H3MP index listing; direct-IP
  joins do not send a plugin list.
- H3MP clients do not report their version in `welcomeReceived`, so dedicated server compatibility
  cannot be confirmed from the handshake.

## Recommendations

1. Test with two real H3MP 1.14.1 clients before enabling TNH passthrough in production.
2. Record scene, instance, game build, H3MP build, and server build for each test.
3. Replace generic passthrough with verified per-packet handlers for remaining object and gameplay
   packets; TNH session/hold packet handlers are already explicit.
4. Validate the existing dedicated TNH controller and snapshot semantics with real clients before
   treating the server as an authoritative gameplay host.
5. Add real-client tests for:
   - join/initializer election;
   - Take -> Hold -> completed/failed hold;
   - death/revive/spectator;
   - controller disconnect;
   - late join;
   - barriers/warp-ins/encryptions;
   - seed and supply randomization.
6. Add a protocol version field or trusted compatibility identifier to the welcome handshake.
7. Keep passthrough disabled by default. Do not enable it for untrusted clients.
8. Decode or independently validate tracked object payload layouts before claiming object parity.

## Validation currently available

- Wire-level self-tests and emulator run over real sockets.
- Packet enum names/IDs match the attached H3MP 1.14.1 package.
- Socket hardening, join parsing, object registry, and room relay are covered by tests.
- H3VR, VR, Unity physics, TNH AI, and real mod interactions are not covered.
