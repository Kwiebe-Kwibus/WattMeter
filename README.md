# WattMeter

A lightweight Windows system tray utility for monitoring **CPU**, **iGPU**, **dGPU** (auto-detected when present), **Battery** drain/gain, and **Wall (AC)** power consumption.

## Features

- **Dynamic 2-Line Tray Icon**: Displays real-time wattage (top) and temperature (bottom), color-coded by thermal and charging state. Customize top and bottom tray metrics independently from **Settings** or switch presets via right-click menu.
- **Settings Window**: Click **Settings** in the flyout (or right-click the tray icon) to toggle silent Windows autostart, pick custom top/bottom tray icon metrics, adjust polling/smoothing/°C-°F, and tune wall power efficiency or base watts.
- **Expanded Dark Flyout Card** (left-click tray icon):
  - **CPU**: Package power (`W`) and temperature (`°C`/`°F`), 60s sparkline, and session Min / Avg / Max.
  - **iGPU & dGPU**: Automatic detection for Intel Core Ultra / Arc, AMD Ryzen / Radeon iGPUs, and NVIDIA / AMD / Intel discrete GPUs (ignoring virtual display adapters); dGPU row appears automatically when present.
  - **Battery**: Shown automatically on laptops/UPS systems: live signed drain (`-W`) or charge gain (`+W`), charge `%`, voltage, and remaining time ETA.
  - **Wall Power**: Reads hardware ACPI/EMI `Win32_PowerMeter` when exposed and non-zero; otherwise estimates AC wall draw without double-counting iGPU power inside Intel/AMD CPU Package:
    `~Wall W = (CPU Package W + dGPU W + RestOfSystemW + Battery Charge W) / AdapterEfficiency`
    (`RestOfSystemWatts` defaults to `null` = auto `8W` on laptops / `25W` on desktops).
- **Self-Contained & Bundled Sensors**: Single-file `WattMeter.exe` bundles `.NET 8`, `LibreHardwareMonitorLib 0.9.6`, and the SHA-256-verified `PawnIO 2.2.0` kernel driver installer (installed silently on first elevated launch if not already present), plus direct Intel MSR (`PawnIO`) and Intel IGCL (`ControlLib.dll`) readers for newer Intel Core Ultra & Arc iGPU hardware.
- **Elevation & Autostart**: Prompts UAC on launch for full hardware sensors (`LibreHardwareMonitorLib`), falls back cleanly to WMI-only mode if UAC is declined (`--no-elevate`), and supports silent no-UAC startup via Windows Task Scheduler.

## Configuration

Settings are stored at `%AppData%\WattMeter\settings.json` (and can be opened directly from the tray menu or flyout):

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

## Build & Test

Requires [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows:

```powershell
dotnet test
dotnet publish src/WattMeter/WattMeter.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ./publish
```

## Releases

Each GitHub Release (`v*`) attaches:
- `WattMeter.exe` — compressed self-contained single-file executable (zero runtime prerequisites)
- `WattMeter-slim.exe` — lightweight framework-dependent executable (~8–10 MB, requires .NET 8 Desktop Runtime)
- `WattMeter-win-x64.zip` — zipped standalone release

Push a `v*` tag (or trigger the `Release` GitHub Actions workflow manually) to build and publish.
