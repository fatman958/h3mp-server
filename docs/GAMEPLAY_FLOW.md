# Gameplay flow

## Lobby to run

```mermaid
flowchart TD
  L[Enter TNH lobby] --> O[Configure/advertise instance]
  O --> J[Players join instance]
  J --> P[Add currently-playing]
  P --> C[Controller election]
  C --> I[Initializer selected]
  I --> M[TNH manager initialized]
  M --> T[Take phase]
  T --> H[Hold phase]
  H --> W[Hold phases/objectives]
  W --> C2[Complete hold or fail]
  C2 -->|next hold| T
  C2 -->|run complete| R[Reset/completed]
```

## Session setup

`TNHInstance` is created by `GameManager.AddNewTNHInstance` on an in-game host or received from a
peer. It stores settings and the first host in `playerIDs`. UI prefixes in
`src/H3MPV2/src/patches/TNHPatches.cs::TNH_UIManagerPatch` prevent settings from changing after
play begins.

The host/controller is then responsible for starting or advancing the original H3VR manager.
All peers receive data packets and apply them locally.

## Take, hold, and supply

Controller-only logic may:

- select a level and hold point;
- configure supply points;
- spawn patrols, defenses, boxes, and take-challenge entities;
- decide supply-panel types and active supply indices;
- raise barriers and begin hold phases.

Non-controller patches skip entity spawning and configure supply/hold points from replicated indices.
The exact enemy composition and objective behavior come from original H3VR; reflection targets prove
the mod hooks but do not prove every result.

## Objective/hold sequence

A hold begins through `TNHHoldBeginChallenge`. The controller sends or processes:

1. `TNHHoldPointSystemNode`;
2. barrier/cover data;
3. begin/analyze state;
4. encryption/target identification;
5. phase begin/complete/fail;
6. complete hold or fail out.

The dedicated server validates and relays the session/hold state packets in this sequence and sends
late-join snapshots. It does not generate objectives, enemies, barriers, or other Unity gameplay;
those actions remain the responsibility of the elected client-side controller.

## Death, revival, and spectator behavior

`TNH_ManagerPatch.PlayerDiedPostfix`:

- subtracts the player's TNH tokens;
- adds the player to `TNHInstance.dead`;
- sends `TNHPlayerDied`;
- uses on-death spectate or leave policy;
- prevents the vanilla last-player reset if other players are alive.

When all active players are dead, `ServerHandle.TNHPlayerDied` makes dead players visible and
calls `TNHInstance.Reset`. `TNHInstance.RevivePlayer` clears the dead entry, restores IFF and hands,
and optionally reinitializes position.

The upstream host can assign a controller to virtual host 0, order TNH setup, reassign on disconnect,
and unassign. The dedicated server implements connected-client registration, assignment, TNH
setup/start/ready, and reassignment messages, but does not emulate host player 0 or its Unity lifecycle.

## Reconnection/disconnect

An in-game host removes active membership, dead state, and possibly redistributes the TNH
controller to the instance host or lowest active player. If no active player remains,
`TNHInstance.Reset` clears run state.

The dedicated server removes the room member and releases tracked objects. It does not restore a
previous player ID or TNH run state on reconnect.
