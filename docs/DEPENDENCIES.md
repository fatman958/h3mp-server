# Dependencies

## In-game mod

`src/H3MPV2/H3MP.csproj` targets `.NET Framework 3.5` and builds a Unity/BepInEx plugin.

Key references:

- H3VR managed assemblies: `Assembly-CSharp.dll`, `Assembly-CSharp-firstpass.dll`;
- Unity: `UnityEngine.dll`, `UnityEngine.UI.dll`;
- BepInEx 5.4.21;
- HarmonyX/0Harmony 2.10.2;
- Mono.Cecil and MonoMod.RuntimeDetour/Utils;
- Open.NAT 2.1.0.0;
- Valve Newtonsoft.Json;
- .NET threading compatibility package referenced through Open.NAT.

The project can compile against packages/H3VR.GameLibs.0.118.1 or an externally supplied
`H3VRManagedDir`.

Original H3VR source is not included. Binary symbol/reflection failures are handled by
`PatchController.Verify`.

## Dedicated server

`src/H3MP.DedicatedServer/H3MP.DedicatedServer.csproj` targets `net8.0`, C# 12, nullable reference
types, and treats warnings as errors. It has no NuGet package dependencies in the project file.

Runtime dependency is the .NET 8 runtime. For secure game TLS, the server reuses a configured
PKCS#12 certificate or generates and persists a self-signed certificate when none exists.

## Test and tools

- `tests/H3MP.SelfTest/H3MP.SelfTest.csproj`: net8.0 socket-level end-to-end tests, references the
  dedicated server and links laser state code.
- `tools/H3MP.ClientEmulator/H3MP.ClientEmulator.csproj`: standalone wire-level emulator.
- `tools/gen-protocol.py`: regenerates `PacketIds.generated.cs` from upstream `Packet.cs`.
- `tools/analyze-handlers.py`: classifies upstream packet handlers.
- `tools/requirements.txt`: no third-party Python package is required.

Tests do not load H3VR or Unity and therefore do not prove real TNH behavior.

## Optional integrations

- Public H3MP index server;
- PKCS#12 server TLS;
- Prometheus-style metrics HTTP listener;
- ban and log files;
- Docker/Pterodactyl deployment files;
- TNHTweaker/H3VR mod assembly, detected through reflection in `TNHPatches.cs`;
- H3MP Laser Sync plugin, which is separate and requires passthrough for explicit relay support.
