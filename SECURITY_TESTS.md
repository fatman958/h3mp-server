# Security Tests

## Automated verification

- H3MP.SelfTest: 332/332 checks passed.
- H3MP.SelfTest: 361/361 checks passed after full audit remediation.
- H3MP.LaserSyncTest: 29/29 checks passed.
- H3MPV2 Release solution build: succeeded with 0 warnings and 0 errors.

The dedicated server suite covers:

- Host and controller TNH authorization.
- Closed TNH session joins.
- Revive authority.
- Hold request routing.
- Shatterable crate spoofing and ownership.
- Malformed packets, transport replay, TLS, object ownership, and packet bounds.

## Manual verification remaining

- In-game peer-host TNH settings/controller behavior.
- Actual Unity TNH scene initialization and hold transitions.
- H3VR crate destruction and loot effects.
- Live Pterodactyl/Docker deployment and index-server listing.
