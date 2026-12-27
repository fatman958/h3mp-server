# Privacy and Data Retention

The dedicated server stores operational connection and gameplay data on the operator.

## Collected data

- Connection IP addresses and assigned player slots
- Player names, room, scene, and instance values
- TNH membership and gameplay relay state
- Ban-file entries
- Optional logs
- Optional feature profiles, run summaries, loadouts, and reconnect records

## Retention

- Timestamped logs are retained according to `LogRetentionDays` and `LogMaxFiles`.
- Packet-body logging is disabled by default.
- Run summaries are capped at 10,000 records.
- Reconnect records expire after `ReconnectGraceSeconds`.
- Feature data should be stored on a host-managed persistent volume and included in backup policy.

## Operator responsibilities

Operators must document the purpose of collection, provide an applicable privacy notice,
set retention periods appropriate to their jurisdiction, and provide export/deletion workflows
if required. Numeric player slots are transport identities, not persistent user accounts.
Administrators should restrict configuration and feature data files to trusted operators.
