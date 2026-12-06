# H3MPV2

H3MPV2 is distributed as one local r2modman package containing the original H3MP 1.14.1
`H3MP.dll` and the H3MP laser/password extension. The extension adds vanilla laser/light attachment
synchronization and optional challenge-based direct-IP join-password support.

## Install

1. Select the H3VR profile in r2modman.
2. Ensure the profile has the H3VR BepInEx pack installed.
3. Use **Settings → Import local mod** and select `H3MPV2-2.2.1.zip`.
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
TCP and UDP are required by default; the package proves the challenge, negotiates transport-specific
authenticated encryption, and applies replay protection. The initial Welcome and challenge proof
precede encryption; gameplay packets are protected after successful negotiation.

For laser synchronization through the dedicated server, enable its experimental
`PassthroughRelay` option and only connect trusted clients.

## Build provenance and compatibility

The original H3MP source included in this repository has not been ported to the current H3VR API.
Compiling it against the installed game's managed assemblies reports extensive missing-member
errors. This local package uses an existing original H3MP 1.14.1 assembly and a separately built
laser/password extension. Both are installed by one r2modman package, but remain separate DLLs.

The extension was compiled against the installed H3VR managed assemblies. This Linux environment
cannot launch the Windows game, so plugin loading and in-game behavior have not been verified here.
