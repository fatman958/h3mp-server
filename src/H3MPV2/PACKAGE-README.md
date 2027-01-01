# H3MPV2

H3MPV2 is distributed as one local r2modman package containing the original H3MP 1.14.1
`H3MP.dll`, the `H3MP.SideMod.dll` feature-protocol bridge, and the `H3MP.LaserSync.dll`
laser/password extension. The extension adds vanilla laser/light attachment synchronization and
optional challenge-based direct-IP join-password support.

## Install

1. Select the H3VR profile in r2modman.
2. Ensure the profile has the H3VR BepInEx pack installed.
3. Use **Settings → Import local mod** and select `H3MPV2-2.3.0.zip`.
4. Do not install a second H3MP package in this profile; it would duplicate H3MP's plugin ID.
5. Launch H3VR through r2modman.

## Join-password setting

Set the extension's BepInEx config file at
`BepInEx/config/fatman958.h3mp.lasersync.cfg`:

```ini
[Security]
JoinPassword = your-server-password
```

Use the same high-entropy value as the server's `JoinPassword` (at least 16 UTF-8 bytes). Secure
TCP and UDP are required by default. Certificate-validated TLS protects the full game TCP connection,
including the Welcome and challenge proof; the package then negotiates transport-specific
authenticated encryption and replay protection. For self-signed certificates, set the verified
SHA-256 fingerprint in `[Transport] ServerCertificateSha256`. Do not disable `RequireGameTls` on
public networks.

The server reuses a configured PKCS#12 certificate or generates a persistent self-signed
certificate on first startup. With a normal CA-issued certificate, clients validate its chain and
server name. A self-signed certificate should be pinned out-of-band.
If validation fails without a configured pin, the client displays the certificate subject, validation
errors, and fingerprint. **Connect anyway** accepts it for that connection only; **Cancel** or a
60-second timeout rejects it. A configured fingerprint mismatch cannot be overridden.
Index-server TLS is enabled by default; disabling it exposes the browser password hash to network
observers.

For laser synchronization through the dedicated server, enable its experimental
`PassthroughRelay` option and only connect trusted clients.

## Build provenance and compatibility

The original H3MP source included in this repository has not been ported to the current H3VR API.
Compiling it against the installed game's managed assemblies reports extensive missing-member
errors. This local package uses an existing original H3MP 1.14.1 assembly and separately built
side-mod and laser/password plugins. They are installed by one r2modman package, but remain
separate DLLs. The side-mod feature hooks do not imply that every gameplay or social feature has
complete in-game UI or has been verified with live H3VR clients.

The plugins were compiled against the available H3VR managed assemblies. This Linux environment
cannot launch the Windows game, so plugin loading and in-game behavior have not been verified here.
# H3MP 2.3.0 side-mod features

This package includes reconnect tokens, party membership, room chat, player votes,
server-authoritative run summaries, profiles, leaderboards, loadouts, TNH overlays,
dynamic settings, session pause/reset, and administrative kick/ban hooks.
