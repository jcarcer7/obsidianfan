# ObsidianFan — Real Thermal Protection & Fan Control (Windows & macOS)

**Official Website (9 Languages):** https://d26ed5ynb4ksn3.cloudfront.net  
**Demo Video:** https://www.youtube.com/watch?v=p8CZKHPy9R4

ObsidianFan is an independent, clean-room thermal monitoring and fan control application built for **Apple Intel Macs (macOS 14+ & Windows Boot Camp)** and **Windows 10/11 PCs**.

- **100% Real Hardware Telemetry:** zero simulated or fake sensor values.
- **Failsafe Thermal Watchdog:** automatic ramp at 88 °C and 100% Full Blast at 94 °C with safe automatic restore to hardware Auto on exit, sleep, or shutdown.
- **Windows 11 HVCI Compatible:** uses the official digitally signed [PawnIO](https://pawnio.eu/) driver (Apple T2 MMIO) and [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0) for standard PCs.
- **9 Global Languages:** English, Español, Português, Deutsch, Italiano, Français, 日本語, 中文, हिन्दी.

## Editions (Dual Licensing)
- **ObsidianFan Community (Open Source — GNU GPL-3.0):** Free forever. Includes all real hardware sensors, fan control, Watchdog failsafe (88/94 °C), 9 languages, and 100/115/130% Accessibility Zoom. Download directly from [GitHub Releases](https://github.com/jcarcer7/obsidianfan/releases).
- **ObsidianFan Pro (Commercial One-Time License — $5 USD, no subscriptions):** Adds Deep Obsidian OLED & Midnight Pro dark themes, Live 90s Thermal Trend Chart, 24s Physical Thermal Health Audit (Paste & Dust) with exportable reports, and unlimited custom presets.
  - Windows Pro: https://jcarcer.gumroad.com/l/cfkfeo
  - macOS Pro (Intel Native Swift/SwiftUI): https://jcarcer.gumroad.com/l/qxjgb

## Build from Source (Windows .NET 9)
```powershell
dotnet build ObsidianFan.csproj -c Release -p:Edition=Community
```

## License
Community Edition source code is licensed under **GNU GPL-3.0** (see `LICENSE` and `THIRD_PARTY_NOTICES.txt`).
