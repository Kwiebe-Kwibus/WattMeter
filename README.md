# WattMeter

[![Version](https://img.shields.io/badge/version-v0.10.8-blue.svg)](https://github.com/Kwiebe-Kwibus/WattMeter/releases/tag/v0.10.8)
[![Author](https://img.shields.io/badge/author-Kwiebe--Kwibus-e6202d.svg)](https://github.com/Kwiebe-Kwibus)
[![Windows](https://img.shields.io/badge/Windows-x64-0078D6.svg)](https://github.com/Kwiebe-Kwibus/WattMeter/releases)
[![.NET 8](https://img.shields.io/badge/.NET-8-512BD4.svg)](https://dotnet.microsoft.com/download/dotnet/8.0)

Windows system tray utility for monitoring CPU, iGPU, dGPU (auto-detected when present), battery drain/gain, wall (AC) power draw, and any pinned system sensor.

## Screenshots

| Power Tab | Sensors Tab |
| :---: | :---: |
| ![Power Tab](docs/screenshots/flyout-power.png) | ![Sensors Tab](docs/screenshots/flyout-sensors.png) |

| System Sensors Picker | Settings |
| :---: | :---: |
| ![System Sensors Picker](docs/screenshots/sensor-picker.png) | ![Settings](docs/screenshots/settings.png) |

## Features

- **Customizable tray icon:** two-line or full-size single-metric tray icon showing live wattage, temperature, battery %, or any pinned custom sensor, color-coded by thermal and charging state. Supports transparent or boxed backgrounds and optional unit hiding.
- **Two-tab dark flyout (`Power` | `Sensors`):**
  - **Power tab:** CPU package (`W`, `°C`/`°F`), iGPU, dGPU (auto-detected when present), Battery (signed `-W`/`+W`, `%`, voltage, ETA), and Wall Power (`Win32_PowerMeter` or AC estimate without double-counting iGPU inside CPU package), with dynamic-width 60s sparklines and session `Min / Avg / Max`.
  - **Sensors tab:** scrollable list of pinned custom sensors (`Memory`, `Storage`, `Network`, `Fans`, `Clocks`, `Voltages`, `CPU/GPU` extras) with 60s sparklines and unit-aware stats.
- **Zero-overhead custom sensor picker:** `Settings -> Manage System Sensors...` scans all LibreHardwareMonitor modules (`CPU`, `GPU`, `Memory`, `Storage`, `Network`, `Motherboard`, `Controller`, `PSU`, `Battery`) lazily on demand, groups them by hardware with live search and collapsible headers, and only polls modules that own pinned sensors.
- **Multi-machine & portable:** `PinnedSensorsByMachine` in `settings.json` stores pinned sensors per `Environment.MachineName`; auto-detects Intel Core Ultra / Arc, AMD Ryzen / Radeon, and NVIDIA GPUs.
- **Self-contained & silent autostart:** single-file `WattMeter.exe` bundles `.NET 8`, `LibreHardwareMonitorLib 0.9.6`, and SHA-256-verified `PawnIO 2.2.0`, plus direct Intel MSR (`PawnIO`) and Intel IGCL (`ControlLib.dll`) readers, with silent no-UAC startup via Windows Task Scheduler.

## Configuration

Settings live at `%AppData%\WattMeter\settings.json` (also accessible from the tray menu or flyout):

```json
{
  "PollIntervalMs": 2000,
  "SmoothingEnabled": true,
  "UseFahrenheit": false,
  "AdapterEfficiency": 0.88,
  "RestOfSystemWatts": null,
  "TrayMode": "SystemAndCpuTemp"
}
```

## Build and test

Requires [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows:

```powershell
dotnet test
dotnet publish src/WattMeter/WattMeter.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ./publish
```

## Releases

Each GitHub Release (`v*`) attaches:
- `WattMeter.exe`: compressed self-contained single-file executable (no runtime prerequisites)
- `WattMeter-slim.exe`: framework-dependent executable (~8-10 MB, requires .NET 8 Desktop Runtime)
- `WattMeter-win-x64.zip`: zipped standalone release

Push a `v*` tag (or trigger the `Release` GitHub Actions workflow manually) to build and publish.
