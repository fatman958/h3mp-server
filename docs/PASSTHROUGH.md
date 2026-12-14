# Passthrough relay (experimental stopgap)

`PassthroughRelay` defaults to `false`. Set it to `true` in `Config.json` to enable this experimental
relay. Enabling it allows clients to forward opaque, unvalidated gameplay messages to other players;
only enable it for clients you trust.

For any unhandled client packet whose name has a matching `ServerPackets` entry, the server forwards
the raw body to the other players in the sender's scene and instance. Most packets use TCP;
`trackedObjects` keeps H3MP's UDP transport. Session packets and custom packets remain excluded.
Object-registry and TNH packets are included as unverified opaque relays.

Several protocol cases have explicit handling instead: player damage is sent only to its target,
breakable-glass and known object-damage packets are sent to the tracked object's controller, and
`roundSplode`, `LAPD2019LoadBattery`, `LAPD2019ExtractBattery`, `sosigVaporize`,
`autoMeaterSetState`, `autoMeaterSetBladesActive`,
`sosigSetIFF`, `sosigSetOriginalIFF`,
`sosigSetBodyState`, `sosigSpeakState`,
`weaponFire`, `remoteGunChamber`, `chamberRound`, `speedloaderChamberLoad`,
`magazineAddRound`, `clipAddRound`,
`attachableFirearmFire`, `sosigWeaponFire`, `carlGustafLatchSate`,
`carlGustafShellSlideSate`, `sightFlipperState`, `sightRaiserState`,
`integratedFirearmFire`, `LAPD2019Fire`, `gatlingGunFire`, `nodeFire`,
`flintlockWeaponFire`, `flintlockWeaponBurnOffOuter`, `breakActionWeaponFire`, `derringerFire`,
`revolverFire`, `revolvingShotgunFire`, `singleActionRevolverFire`, `leverActionFirearmFire`,
`grappleGunFire`, and `stingerLauncherFire` are relayed to room peers only after verifying
tracked-object ownership and room membership.
Object destruction and controller changes are broadcast with their protocol fields, and tracked-object
ownership is transferred or cleaned up when a controller leaves its room. These explicit handlers
work with passthrough disabled. The `packets` admin command and metrics endpoint report controller
and validated tracked-room routing separately from experimental passthrough.

This relay is not verified against upstream:

- Upstream may insert fields such as the sender ID or route packets to a controller or one player.
- The object registry is opaque: tracked payload layouts and controller hand-off rules are not decoded.
- Other packets sent over UDP upstream may still be forwarded over TCP.

Test with two real clients using `-v`, and replace relay entries with verified handlers incrementally.
