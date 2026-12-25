# WattMeter

[![Version](https://img.shields.io/badge/version-v0.13.3-blue.svg)](https://github.com/Kwiebe-Kwibus/WattMeter/releases/tag/v0.13.3)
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

- Two-line or single-value tray icon showing live wattage, temperature, battery %, or any pinned sensor, with optional narrow tray digits and single-value status bar, colored by thermal and charging state.
- Hover tooltip with a quick breakdown of CPU, GPU, battery, and wall draw.
- Three-tab Win11 Acrylic-styled flyout (`Power`, `Sensors`, and `Settings`) with VSync-paced animations:
  - `Power` promotes Wall / System Power to a top hero card with rounded power-share bar, followed by CPU package (`W`, `°C`/`°F`), iGPU, dGPU (when present), and Battery (`-W`/`+W`, `%`, voltage, ETA), with tabular digits, live-dot sparklines, hover scrubbing, and session `Min / Avg / Max`.
  - `Sensors` tracks any pinned hardware sensor with quick `+ Add` and hover `×` unpin actions, 60s scrubbable sparklines, and remembers your active tab across restarts.
  - `Settings` includes a live magnified dark/light tray preview, grouped sections, inline tray/telemetry/power controls, and hold-to-repeat scroll steppers.
- In-flyout System Sensors picker (`Settings -> System sensors -> Manage` or `Sensors -> + Add`) scans hardware asynchronously off the UI thread, provides category filter chips (`All`, `Power`, `Temp`, `Load`, `Fan`, `Clock`), and only polls modules that own pinned sensors.
- Auto-detects Intel Core Ultra / Arc, AMD Ryzen / Radeon, and NVIDIA GPUs; stores pinned sensors per machine.
- Single-file `WattMeter.exe` bundles `.NET 8`, `LibreHardwareMonitorLib 0.9.6`, and `PawnIO 2.2.0`, with silent no-UAC startup via Windows Task Scheduler.
