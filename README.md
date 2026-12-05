# WattMeter

[![Version](https://img.shields.io/badge/version-v0.9.3-blue.svg)](https://github.com/Kwiebe-Kwibus/WattMeter/releases/tag/v0.9.3)
[![Author](https://img.shields.io/badge/author-Kwiebe--Kwibus-e6202d.svg)](https://github.com/Kwiebe-Kwibus)
[![Windows](https://img.shields.io/badge/Windows-x64-0078D6.svg)](https://github.com/Kwiebe-Kwibus/WattMeter/releases)
[![.NET 8](https://img.shields.io/badge/.NET-8-512BD4.svg)](https://dotnet.microsoft.com/download/dotnet/8.0)

Windows system tray utility for monitoring CPU, iGPU, dGPU (auto-detected when present), battery drain/gain, and wall (AC) power draw.

## Features

- Two-line tray icon showing live wattage on top and temperature on the bottom, color-coded by thermal and charging state. Top and bottom metrics can be customized independently in Settings or switched with right-click presets.
- Settings window (opened from the flyout or tray right-click menu) for silent Windows autostart, custom top/bottom tray metrics, polling interval, smoothing, °C/°F toggle, wall power efficiency, and base watts.
- Expanded dark flyout card (left-click the tray icon):
  - CPU: package power (`W`), temperature (`°C`/`°F`), 60s sparkline, and session Min / Avg / Max.
  - iGPU and dGPU: auto-detects Intel Core Ultra / Arc, AMD Ryzen / Radeon iGPUs, and NVIDIA / AMD / Intel discrete GPUs (ignoring virtual display adapters). The dGPU row only appears when a discrete GPU is present.
  - Battery: shown on laptops and UPS systems with live signed drain (`-W`) or charge gain (`+W`), charge `%`, voltage, and remaining time ETA.
  - Wall power: reads hardware ACPI/EMI `Win32_PowerMeter` when exposed and non-zero. Otherwise it estimates AC wall draw without double-counting iGPU power inside the Intel/AMD CPU package:
    `~Wall W = (CPU Package W + dGPU W + RestOfSystemW + Battery Charge W) / AdapterEfficiency`
    (`RestOfSystemWatts` defaults to `null`, which uses `8W` on laptops and `25W` on desktops).
- Single-file `WattMeter.exe` bundles `.NET 8`, `LibreHardwareMonitorLib 0.9.6`, and the SHA-256-verified `PawnIO 2.2.0` kernel driver installer (installed silently on first elevated launch if missing), plus direct Intel MSR (`PawnIO`) and Intel IGCL (`ControlLib.dll`) readers for newer Intel Core Ultra and Arc iGPU hardware.
- Prompts UAC on launch for full hardware sensors (`LibreHardwareMonitorLib`), falls back to WMI-only mode if UAC is declined (`--no-elevate`), and supports silent no-UAC startup through Windows Task Scheduler.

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
