# Project: Home Assistant Desktop App (HADA)

Native Windows background integration for Home Assistant (.NET 10).
Target Architectures: win-x64, win-arm64.

## Architecture Guidelines

- **Multi-Process Model**: 
  - `WinHA.Service`: Windows Background Service (runs as SYSTEM for power control, persistent connection).
  - `WinHA.Tray`: WPF/WinUI 3 app (runs in user session for active window, audio endpoints, UI).
  - `WinHA.Core`: Shared models, event bus, abstractions.
- **IPC**: Named Pipes using System.IO.Pipes or gRPC over Named Pipes.
- **Communication Engines**:
  - `Engine A`: MQTT (MQTTnet) with HA Discovery and LWT.
  - `Engine B`: Direct HA WebSocket API + REST/Webhooks.
  - `Engine C`: Matter, without HA. The engine (`HADA.Engine.Matter`) runs a Node.js bridge (`src/HADA.Matter`, matter.js) as a process of its own; only the bridge listens on the network. New entity kinds get a place in `MatterDevices` (which app shows what).
- **Decoupling**: All sensors/actions must communicate via an internal `IEventBus`. Neither sensors nor actions directly reference MQTT or WebSocket implementations.
- **Portability** (macOS and Linux versions are being built): only `HADA.Tray` targets `net10.0-windows`; every other project, the tests included, targets plain `net10.0`. Windows API calls live in `HADA.Platform.Windows` or in members marked `[SupportedOSPlatform("windows")]`, reached through an interface (`IPipeAccess`, `ISessionDirectory`, `ISecretProtector`, `IDeviceDirectory`) or an `OperatingSystem.IsWindows()` check; CA1416 fails the build otherwise. Entity ids are shared across systems in `BuiltInEntityIds`. Background services derive from `EagerBackgroundService`, not `BackgroundService`. Signals between processes go through `AppSignal` (not named events), folders through `AppFolders`, commands of custom sensors through `CommandRunner`, update package names through `HadaReleases.PackageNames`.
- **Window**: view models, strings (`Strings.resx`, `Strings.pl.resx`) and user preferences live in `HADA.Presentation` (plain `net10.0`, no UI toolkit). What they need from the system or the toolkit goes through `IDesktop`, icons through `Glyph`, message severities through `Severity`; the WPF app maps those in `HADA.Tray`.
- **Tests** run on Windows, Ubuntu and macOS in CI. A test of something only Windows has is `[WindowsFact]`/`[WindowsTheory]`, plus `[SupportedOSPlatform("windows")]` where it calls Windows APIs.

## Build & Test Commands

- Build solution: `dotnet build`
- Build x64: `dotnet publish -r win-x64 -c Release --self-contained`
- Build ARM64: `dotnet publish -r win-arm64 -c Release --self-contained`
- Run tests: `dotnet test`
- Matter bridge, in `src/HADA.Matter`: `npm ci`, `npm run build`, `npm test`
