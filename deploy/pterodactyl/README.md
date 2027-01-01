# Pterodactyl egg

Import [`egg-h3mp-dedicated.json`](./egg-h3mp-dedicated.json) in the Pterodactyl panel under
**Nests → Import Egg**. Create a server using the imported egg and its default Pterodactyl Debian
image. Set **Server source ZIP URL** to a pinned commit or tag archive. The installer refuses mutable branch URLs
and requires the exact archive SHA-256. The ZIP must contain
`src/H3MP.DedicatedServer/H3MP.DedicatedServer.csproj`; the installer builds a self-contained Linux
binary with the .NET 8 SDK. The install node needs outbound access to NuGet.org for runtime packs.
To pin the server to a release rather than always using the latest `master` commit, edit the source
URL to `https://github.com/fatman958/h3mp-server/archive/refs/tags/TAG.zip`, replacing `TAG` with
the desired Git tag. The local archive [`h3mp-dedicated-source.zip`](./h3mp-dedicated-source.zip)
is not used by default.

The egg also supports optional **H3MPV2 package ZIP URL** and **H3MPV2 package SHA-256** variables.
When supplied, the installer verifies H3MPV2-2.3.0.zip and copies it to
`client-package/H3MPV2-2.3.0.zip` so the operator can transfer it to the H3VR game installation.

The install script targets `linux-x64` or `linux-arm64` based on the install container architecture.
At runtime it uses the Pterodactyl Debian yolk, so the game container does not need the .NET runtime.

Allocate one port for the server and make that same port available over **both TCP and UDP** in
Pterodactyl/Wings and in the host firewall. H3MP clients use both transports on the same port.
The default server port is `7863`; the egg uses the allocated `SERVER_PORT`.

The server reads `Config.json` from its server directory when present. Logs and `bans.txt` are
written under the server directory (`logs/h3mp-server-<date-and-time>.log` by default), so separate
server starts retain separate logs in the Pterodactyl files. The egg defaults to `Trace` logging
and packet metadata; packet-body hex remains disabled unless `LogPacketPayloads` is enabled in
`Config.json`. Configure settings in the Panel's file manager or upload a `Config.json`.
The egg disables the stdin admin console; use the panel to stop/restart the server and edit
`bans.txt` for persistent bans.

The installer requires both `SOURCE_URL` and `SOURCE_SHA256` and rejects mutable branch URLs. Set
`SOURCE_URL` to a commit archive that includes the server-side game TLS support required by secure
TCP, then provide that exact archive's SHA-256 checksum. The egg intentionally has no source URL
default so it cannot silently build a known TLS-incompatible server revision.

Secure TCP and UDP are required by default. Set **Join password** to a unique, high-entropy secret
of at least 16 UTF-8 bytes and configure the same value in every H3MPV2 client. If the configured
certificate path (default `game-server.pfx`) does not exist, the server generates a persistent
self-signed PKCS#12 certificate at first startup; on Unix, the generated private-key file is
restricted to its owner. You can instead upload your own PKCS#12 certificate containing the private
key and set its optional **Game TLS certificate password**. Use a certificate valid for the
hostname or IP clients use, or verify the generated certificate's SHA-256 fingerprint from the
startup log through a separate trusted channel and configure it in each client's
`[Transport] ServerCertificateSha256` setting. Keep both **Require secure TCP** and
**Require secure UDP** enabled. Disabling either permits insecure legacy traffic on that transport;
disabling both restores plaintext TCP and raw UDP, including its endpoint-claim race.

The client uses TLS for the complete game TCP session, including Welcome and password challenge
messages. Keep `Transport.RequireGameTls` enabled. The index-server TLS option is separate; only set
**Allow legacy plaintext index connection** for a known index server that does not support TLS.
Index-server connections use TLS by default; only set **Allow legacy plaintext index connection**
to `true` for an explicitly known legacy server.

The optional metrics HTTP endpoint has no authentication. It is disabled by default and binds to
loopback by default; keep it private or restrict remote access with a firewall or authenticated proxy.

The startup server-name variable accepts letters, numbers, underscores, periods, and hyphens (no
spaces), because Pterodactyl's startup command is shell-split.

To list the server in H3MP's public browser, set **List on H3MP server browser** to `true`. Then set
the optional **Server browser password** in the egg's startup variables; leave it blank for no
browser password. It is enforced only for joins made through that browser. Direct-IP connections
use the separate secure transport secret. The server makes an outbound TCP connection
to the configured index server; the allocated game port must still accept inbound TCP and UDP.

The server does not select or load an H3VR world. Players should choose the same scene and instance
in H3VR when joining the server.
