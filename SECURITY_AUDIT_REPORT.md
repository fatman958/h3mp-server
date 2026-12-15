# Security Audit Report

## H3MPV2-SEC-001 — Peer-host TNH broken access control

**Severity:** HIGH
**Confidence:** 9/10
**Affected:** `src/H3MPV2/src/networking/ServerHandle.cs`, `TNHInstance.cs`

Peer-hosted TNH handlers applied client-supplied settings, controller IDs, and tokens without checking the session host or controller. The host now rejects spoofed host/controller operations, validates active controller assignment, and refuses closed-session joins.

## H3MPV2-SEC-002 — Dedicated TNH host identity reuse

**Severity:** HIGH
**Confidence:** 9/10
**Affected:** `src/H3MP.DedicatedServer/Net/ClientConnection.cs`, `TNHSession.cs`, `GameServer.cs`, `ClientHandlers.cs`

Dedicated host authority used a reusable numeric slot ID. Host state now also stores a per-connection identity, and host disconnects retire host authority. Closed sessions reject joins while no active host exists.

## H3MPV2-SEC-003 — Shatterable crate relay lacked object ownership validation

**Severity:** MEDIUM
**Confidence:** 8/10
**Affected:** `src/H3MP.DedicatedServer/Handlers/ClientHandlers.cs`

Shatterable crate packets were relayed using only a nonnegative tracked ID. The relay now requires a registered object controlled by the sender in the sender's scene and instance.
