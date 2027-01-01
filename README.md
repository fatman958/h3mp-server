# H3MP Dedicated Server

A standalone .NET 8 server for H3MP 1.14.1 multiplayer in *Hot Dogs, Horseshoes & Hand Grenades*
(H3VR). The server runs without H3VR or Unity. Each player installs the client mod in their own
H3VR profile.

## Install with Pterodactyl

1. Import [`deploy/pterodactyl/egg-h3mp-dedicated.json`](deploy/pterodactyl/egg-h3mp-dedicated.json)
   in **Nests → Import Egg**, then create a server with the egg's Debian image.
2. Set the required installation variables:

   **`SOURCE_URL`**
   ```text
   https://raw.githubusercontent.com/fatman958/h3mp-server/3b59858c8d290d96c45f549920a17765c8275f2b/deploy/pterodactyl/h3mp-dedicated-source.zip
   ```
   **`SOURCE_SHA256`**
   ```text
   0dbf82c061374d2430b93740dc4e96c538fea8daf7f8ac0b80319eed0182f07e
   ```

3. Optionally set these variables to have the installer put the client package in the server's
   `client-package` folder:

   **`H3MPV2_PACKAGE_URL`**
   ```text
   https://raw.githubusercontent.com/fatman958/h3mp-server/3b59858c8d290d96c45f549920a17765c8275f2b/artifacts/H3MPV2-2.3.0.zip
   ```
   **`H3MPV2_PACKAGE_SHA256`**
   ```text
   af371a4d7de0e690ae32e39b990c3f202845d9a84d41bd81aed353a4e684ab87
   ```

   The package is also available at [`artifacts/H3MPV2-2.3.0.zip`](artifacts/H3MPV2-2.3.0.zip).
4. Set a strong `JOIN_PASSWORD` (at least 16 UTF-8 bytes). Allocate the server's game port for
   **both TCP and UDP** in Pterodactyl and the host firewall.
5. Start the server. It creates a persistent self-signed TLS certificate if none exists. The
   startup log prints its SHA-256 fingerprint; configure that fingerprint in each client as
   described below. You may instead upload your own PKCS#12 certificate.

For more Pterodactyl settings, see [`deploy/pterodactyl/README.md`](deploy/pterodactyl/README.md).

## Install the client mod

1. In r2modman, select your H3VR profile and install the H3VR BepInEx pack.
2. Choose **Settings → Import local mod** and select
   [`H3MPV2-2.3.0.zip`](artifacts/H3MPV2-2.3.0.zip). Do not install another H3MP package in that
   profile.
3. Set the same password as the server in
   `BepInEx/config/fatman958.h3mp.lasersync.cfg`:

   ```ini
   [Security]
   JoinPassword = <same password as the server>

   [Transport]
   ServerCertificateSha256 = <server fingerprint>
   ```

   Pin the fingerprint for the server's generated self-signed certificate. Without a pin, the
   client warns and asks you to trust that certificate for the current connection. You can omit
   the pin when using a certificate trusted for your server's hostname.
4. Configure H3MP with the server address and port, then join. All players must choose the same
   H3VR scene and instance.

The package contains the original H3MP 1.14.1 client and the SideMod and LaserSync extensions. See
[`src/H3MPV2/PACKAGE-README.md`](src/H3MPV2/PACKAGE-README.md) for package details.

## How it works

H3VR continues to run on each player's computer. H3MP clients connect to this dedicated server,
which manages the multiplayer connection and relays player state between clients in the same scene
and instance. Secure TCP and UDP are enabled by default; the server does not load or choose the
game world.

## Status and testing

The server targets H3MP 1.14.1. Automated tests cover the server's network behavior and client
extension hooks, but real Windows H3VR gameplay has not been verified here. Advanced object,
weapon, sosig, effects, and Take & Hold relays remain experimental.

Run the server self-tests with:

```sh
dotnet run --project tests/H3MP.SelfTest --configuration Release
```

See [`docs/SETUP-AND-CONNECTION.md`](docs/SETUP-AND-CONNECTION.md) for security and connection
details, and [`docs/OPERATIONS.md`](docs/OPERATIONS.md) for configuration and server management.
