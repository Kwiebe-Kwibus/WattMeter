# WattMeter

[![Version](https://img.shields.io/badge/version-v0.12.0-blue.svg)](https://github.com/Kwiebe-Kwibus/WattMeter/releases/tag/v0.12.0)
[![Author](https://img.shields.io/badge/author-Kwiebe--Kwibus-e6202d.svg)](https://github.com/Kwiebe-Kwibus)
[![Windows](https://img.shields.io/badge/Windows-x64-0078D6.svg)](https://github.com/Kwiebe-Kwibus/WattMeter/releases)

Windows system tray utility that shows live CPU, GPU, battery, wall power draw, and any system sensor you pin.

[Download the latest release](https://github.com/Kwiebe-Kwibus/WattMeter/releases/latest)

## Screenshots

| Tray Icon | Hover Overlay |
| :---: | :---: |
| ![Tray Icon](docs/screenshots/tray-icon.png) | ![Hover Overlay](docs/screenshots/tray-hover.png) |

| Power Tab | Sensors Tab |
| :---: | :---: |
| ![Power Tab](docs/screenshots/flyout-power.png) | ![Sensors Tab](docs/screenshots/flyout-sensors.png) |

| System Sensors Picker | Settings |
| :---: | :---: |
| ![System Sensors Picker](docs/screenshots/sensor-picker.png) | ![Settings](docs/screenshots/settings.png) |

## Features

- Two-line or single-value tray icon showing live wattage, temperature, battery %, or any pinned sensor, colored by thermal and charging state.
- Hover tooltip with a quick breakdown of CPU, GPU, battery, and wall draw.
- Three-tab flyout (`Power`, `Sensors`, and `Settings`):
  - `Power` shows CPU package (`W`, `°C`/`°F`), iGPU, dGPU (when present), Battery (`-W`/`+W`, `%`, voltage, ETA), and Wall Power (`Win32_PowerMeter` or AC estimate without double-counting iGPU inside CPU package), with 60s sparklines and session `Min / Avg / Max`.
  - `Sensors` tracks any pinned hardware sensor (`Memory`, `Storage`, `Network`, `Fans`, `Clocks`, `Voltages`, `CPU/GPU` extras) with 60s sparklines and remembers your active tab across restarts.
  - `Settings` configures tray icon metrics, polling interval, temperature unit, smoothing, autostart, adapter efficiency, and base power inline inside the flyout.
- In-flyout System Sensors picker (`Settings -> System sensors -> Manage`) scans hardware asynchronously off the UI thread, groups sensors by device, and only polls modules that own pinned sensors.
- Auto-detects Intel Core Ultra / Arc, AMD Ryzen / Radeon, and NVIDIA GPUs; stores pinned sensors per machine.
- Single-file `WattMeter.exe` bundles `.NET 8`, `LibreHardwareMonitorLib 0.9.6`, and `PawnIO 2.2.0`, with silent no-UAC startup via Windows Task Scheduler.
