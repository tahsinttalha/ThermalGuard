# Changelog

All notable changes to **ThermalGuard** are documented here.

## [1.0.0] - 2026-12-23
### Added
- **Cross-Vendor Architecture (`IFanBackend`):** Automatic manufacturer & board detection (`HP`, `ASUS`, `Lenovo`, `Dell`, `Acer`, `MSI`, and `Generic PC`) with safe read-only vendor WMI probing on non-HP laptops (`AsusAtkWmi_WMNB`, `LENOVO_GAMEZONE_DATA`, `DCIM_BIOSService`, `WMID_Acer`, `AcerGamingWMI`, `MSI_ACPI`, etc.).
- **One-Click Hardware Probe Export:** `Copy HW Probe` & `Submit Board` buttons in Settings to crowdsource verified fan profiles safely.
- **In-App Update Checker:** Explicit `Check Updates` button querying GitHub Releases API (`tahsinttalha/ThermalGuard`) over TLS 1.2 with zero background telemetry.
- **Open-Source Launch:** MIT `LICENSE`, `CONTRIBUTING.md`, `SECURITY.md`, GitHub issue templates, and automated GitHub Actions release pipeline (`.github/workflows/release.yml`) with `SHA256SUMS.txt`.
- **Quiet Pause (Custom & Indefinite):** Preset (`1–5 min`), Custom (`1–1440 min`), and Indefinite fan-off options with always-armed thermal auto-resume safety guard.
- **In-App Feedback Dialog:** Free email delivery (`formsubmit.co`) with `mailto:` and GitHub Issues fallbacks.
- **Custom Theme-Aware & Thermal-Colored CPU Icon:** Multi-size `ThermalGuard.ico` + embedded `cpu.svg` vector tray icon (Blue cold, Green optimal, Yellow moderate, Red throttling; White/Dark neutral for dark/light taskbar).
- **Elevated Startup & Single-Surface Tray:** Always-Admin launch, automatic Task Scheduler (`/RL HIGHEST`) logon task migration, instant startup (deferred background tasks), dashboard-first open, and single-click tray restore.
- **Modern Pill UI:** Fully rounded borderless pills, custom `ModernDropdown` with smart top/bottom positioning and soft centered shadow, `ModernNumeric` spinners, and bundled `Inter Tight` typography.
- **38 Automated Verification Checks** (`--verify`) covering telemetry, NVML, HP fan control, cross-vendor classification, read-only safety guards, semver update checking, throttling hysteresis, and live process throttling.
