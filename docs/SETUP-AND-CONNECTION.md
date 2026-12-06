# H3MP Dedicated Server: Setup and Connection

This guide covers running the headless dedicated server and joining it from H3VR. The server
targets H3MP 1.14.1 and does not need Unity, H3VR, or a VR headset. Real H3VR client behavior
still needs to be validated in-game; the emulator checks the network protocol but does not render
players or serialize game objects.

## Requirements

- Server host: .NET 8 runtime, or publish a self-contained build as shown below.
- Game clients: H3VR with a compatible H3MP client mod, plus network access to the server.
- Internet-facing deployments: access to the host firewall/router so the game port can be allowed
  and, when needed, forwarded.

The server and H3VR clients can run on different operating systems. The server does not select or
load the game scene; all players must choose the same scene and instance in H3VR.

## Build and start the server

From the repository root, build and run the server:

```sh
dotnet build H3MPV2.sln -c Release
dotnet run --project src/H3MP.DedicatedServer -c Release -- \
  --listen 0.0.0.0 --port 7863 --max-clients 8 --name "My H3MP Server"
```

For a published deployment:

```sh
dotnet publish src/H3MP.DedicatedServer -c Release -o publish
cd publish
dotnet H3MP.DedicatedServer.dll --listen 0.0.0.0 --port 7863 --name "My H3MP Server"
```

To create a configuration file, copy [`Config.example.json`](../Config.example.json) to
`Config.json` in the server's working directory. Edit values such as `Port`, `ServerName`,
`MaxClientCount`, and `ListenAddress` before starting. The server loads `Config.json` automatically
from its current directory; alternatively, use `--config /path/to/Config.json`.

The default listen address is `0.0.0.0` (all IPv4 interfaces), port is `7863`, and browser listing
is disabled. Keep packet-body logging disabled unless actively troubleshooting; packet payloads
may include gameplay state. See [OPERATIONS.md](OPERATIONS.md) for all settings, logs, admin
commands, systemd/Docker, and Pterodactyl notes.

### Secure client transport and join password

Secure TCP and UDP are required by default. Configure a unique, high-entropy `JoinPassword` with at
least 16 UTF-8 bytes in `Config.json` or set `JOIN_PASSWORD` in the server environment. The server
will refuse to start in secure mode without that secret and `JoinChallengeEnabled: true`. Restrict
access to the config file and do not put the password in command-line arguments or logs.

Every player must install the H3MPV2 package and set the same password in
`BepInEx/config/fatman958.h3mp.lasersync.cfg` (`Security.JoinPassword`). The client and server
prove the challenge, derive separate directional keys for each transport, and authenticate/encrypt
game TCP frames and UDP datagrams. Both transports reject replayed sequence numbers. The initial
Welcome and challenge proof precede transport encryption; gameplay packets are protected after
successful negotiation. Keep `JoinChallengeEnabled` enabled whenever `JoinPassword` is configured;
the server rejects password-protected configurations that would send credentials without a
challenge. Stock H3MP clients cannot negotiate secure transport and will be rejected.

To intentionally allow legacy clients, set both `TcpEncryptionRequired` and
`UdpEncryptionRequired` to `false`. This explicitly insecure compatibility mode leaves TCP
unencrypted and restores raw UDP, including its same-IP endpoint-claim race. Do not use it on an
untrusted public server.

## Allow network traffic

Allow **both TCP and UDP on the same game port** (7863 by default) in the host firewall. For
players outside the server's local network, forward that same TCP and UDP port from the router to
the server host's private IP. Make sure the hosting provider or Pterodactyl allocation also
permits both protocols.

Give local-network players the server's private IP address. Give remote players the public address
or DNS name that routes to the server. Do not expose the optional metrics endpoint publicly; it
binds to loopback by default.

## Install the H3MPV2 client

The local package `artifacts/H3MPV2-2.2.1.zip` can be imported in r2modman using **Settings →
Import local mod**. It contains the original H3MP DLL and the separately built laser/password
extension. Install the H3VR BepInEx pack in the profile and do not install another H3MP package
alongside it. See [the package README](../src/H3MPV2/PACKAGE-README.md) for package provenance and
the exact password config location.

The full H3MP source in this repository has not been ported to the current H3VR API; compiling it
against the installed game currently fails with many missing-member errors. This package therefore
uses an existing original H3MP 1.14.1 assembly. The laser/password extension was compiled against
the local game's managed assemblies, but actual Windows H3VR plugin loading and rendering have not
been tested in this Linux environment.

In the original H3MP `Config.json`, set `IP` to the server address, `Port` to the server port, and
`Username` as desired. If the server requires a direct-join password, configure the same
`JoinPassword` in `BepInEx/config/fatman958.h3mp.lasersync.cfg` on every client.

## Join from H3VR

1. Start H3VR on each player's machine with the compatible H3MP client enabled.
2. Select the same scene and instance on every client.
3. Open the H3MP section of the in-game wrist menu and choose **Join**. The client uses its
   configured `IP` and `Port`.
4. Confirm that each player appears in the shared scene. If a password is configured, verify that
   every client uses the same `JoinPassword`.

The optional H3MP public browser is separate from direct-IP joining. To list a server, set
`IndexServerEnabled` to `true`; `IndexServerPassword` applies only to joins initiated through that
browser. The server needs outbound TCP access to the configured index server. Direct-IP clients
still need inbound TCP and UDP access to the game port.

## Test with the client emulator

The emulator provides a local network-level check without H3VR. Run the server in one terminal:

```sh
JOIN_PASSWORD='replace-with-the-same-random-secret-used-by-clients' \
dotnet run --project src/H3MP.DedicatedServer -c Release -- \
  --listen 127.0.0.1 --port 47863 --name "Emulator Test"
```

Set `JOIN_PASSWORD` in the server environment to a high-entropy secret before starting it.
Use the same value as `H3MP_JOIN_PASSWORD` for emulator processes.

In another terminal, launch three clients and let the run exit after a short observation period:

```sh
H3MP_JOIN_PASSWORD='replace-with-the-same-random-secret-used-by-server' \
dotnet run --project tools/H3MP.ClientEmulator -c Release -- \
  --host 127.0.0.1 --port 47863 --clients 3 --duration-seconds 2
```

The emulator reports success after every client has seen the other players, received their poses,
and completed the expected object-sync handshake. It sends empty object snapshots; it does not
emulate game-object serialization.

The emulator deliberately reads the secret from `H3MP_JOIN_PASSWORD`, not from a command-line
option. A missing or incorrect password should fail the connection. For a local test, set both
environment variables to the same random secret of at least 16 UTF-8 bytes.
For example, after setting the environment variables through your shell or service manager:

```sh
dotnet run --project tools/H3MP.ClientEmulator -c Release -- \
  --host 127.0.0.1 --port 47863 --clients 3 --duration-seconds 2
```

## Troubleshooting

- **Connection refused or timeout:** confirm the server is running, the address/port are correct,
  and TCP and UDP are both allowed through firewalls and forwarding rules.
- **Join closes after the welcome:** check that server and client password values match and that
  the client supports H3MPV2's challenge handshake.
- **Players connect but do not see each other:** choose the same scene and instance on every
  client.
- **No in-game validation from emulator:** this is expected. Use actual H3VR clients to verify
  rendering, physics, and gameplay object synchronization.
- **Need more detail:** inspect the timestamped server log. Leave `LogPacketPayloads` disabled
  unless necessary, as packet-body logging can reveal gameplay data.
