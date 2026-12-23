<div align="center">

<img src="icon/cpu.svg" alt="ThermalGuard" width="76" height="76" />

# ThermalGuard

**The ultra-lightweight, zero-bloat thermal throttling shield & fan bearing saver for Windows laptops.**

Stop thermal throttling the second it starts. Keep noisy or failing fan bearings quiet safely. Replace heavy OEM bloatware with a single **~268 KB** native executable.

[![Release](https://img.shields.io/github/v/release/tahsinttalha/ThermalGuard?color=4579FF&style=flat-square)](https://github.com/tahsinttalha/ThermalGuard/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-85F296?style=flat-square&labelColor=222&color=85F296)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-83C2FC?style=flat-square&labelColor=222&color=83C2FC)](#download--quick-start)
[![Binary Size](https://img.shields.io/badge/Size-~268%20KB-F7A8D4?style=flat-square&labelColor=222&color=F7A8D4)](#why-thermalguard)
[![Zero Deps](https://img.shields.io/badge/Dependencies-Zero-F2B485?style=flat-square&labelColor=222&color=F2B485)](#build-from-source)

[Download Latest Release](https://github.com/tahsinttalha/ThermalGuard/releases/latest) · [Submit Your Laptop Board](https://github.com/tahsinttalha/ThermalGuard/issues/new?template=hardware_profile.md) · [Report a Bug](https://github.com/tahsinttalha/ThermalGuard/issues/new?template=bug_report.md)

</div>

---

## Why ThermalGuard?

OEM control apps are bloated, read-only monitors don't protect your hardware, and power-user tuning tools require a manual. **ThermalGuard** combines real-time thermal protection, culprit app control, and bearing-safe fan management in one clean, instant desktop app.

| Feature | ThermalGuard | OEM Hubs (Omen / Armoury / Vantage) | HWiNFO | ThrottleStop |
| :--- | :---: | :---: | :---: | :---: |
| **Tiny (~268 KB) & zero bloat** | Yes | No (500 MB–2 GB) | Medium | Yes |
| **Live CPU/GPU throttling alerts** | Yes | No | Read-only | Limited |
| **Names the exact culprit app** | Yes | No | No | No |
| **1-click E-Core Soft-Throttle** | Yes | No | No | No |
| **Turbo / CPU / GPU heat caps** | Yes | Partial | No | CPU only |
| **Bearing-saver & Quiet Pause** | Yes | No | No | No |
| **Open-source (MIT)** | Yes | No | No | No |

---

## Laptop Compatibility

ThermalGuard works on **any Windows 10/11 PC** (Intel, AMD, NVIDIA, or integrated graphics) via universal ACPI, `powrprof.dll`, NVML, and Windows process controls. Native BIOS fan writes are strictly limited to **verified boards** so your hardware is always safe.

| Brand | Heat Caps & Throttling Shield | Culprit App Attribution & Soft-Throttle | Direct BIOS Fan Control | WMI Probe Support |
| :--- | :---: | :---: | :---: | :---: |
| **HP (Victus / OMEN)** | Full | Full | **Verified (`8DCD`)** | Native |
| **ASUS (ROG / TUF / Zenbook / VivoBook)** | Full | Full | Safe Read-Only* | `AsusAtkWmi_WMNB`, `ASUSHW` |
| **Lenovo (Legion / LOQ / ThinkPad / IdeaPad)** | Full | Full | Safe Read-Only* | `LENOVO_GAMEZONE_DATA`, `LENOVO_WMI_METHOD` |
| **Dell (Alienware / XPS / Inspiron / Latitude)** | Full | Full | Safe Read-Only* | `DCIM_BIOSService`, `AWCCWmiMethodFunction` |
| **Acer (Predator / Nitro / Swift / Aspire)** | Full | Full | Safe Read-Only* | `WMID_Acer`, `AcerGamingWMI` |
| **MSI & Generic Windows PCs** | Full | Full | Safe Read-Only* | `MSI_ACPI` / ACPI Zones |

> *Running an **Acer, ASUS, Lenovo, Dell, or MSI** laptop? Open **Settings → Copy HW Probe** and click **Submit Board** to help unlock verified fan control for your model!

---

## Core Features

- **Real-Time CPU & GPU Throttling Shield**
  - 0.1°C ACPI thermal zones, kernel throttle reasons, clock/load telemetry, and thermal spike velocity (°C/min).
  - Direct **NVIDIA NVML** P/Invoke (`nvml.dll`) for zero-overhead GPU temperature, power draw, core clock, and slowdown flags.
- **Instant Culprit Attribution & 1-Click Actions**
  - Pinpoints the exact apps causing heat using per-process CPU delta %, NVML GPU attribution, and GPU engine counters.
  - **Soft-Throttle:** Drops priority to `Idle` and pins runaway apps to 2 efficiency cores *without losing unsaved work*.
  - **Safe Kill:** Closes runaway apps while protecting critical Windows system processes.
- **Bearing Saver & Quiet Pause (HP Verified)**
  - Passive dual-fan RPM health tracking (detects unsteady drag and confirmed stalls without spinning fans up).
  - **Quiet Pause:** Turn Fan 1, Fan 2, or Both off for `1–5m`, **Custom (`1–1440m`)**, or **Indefinite** — with **always-armed thermal auto-resume** (`72°C / 66°C` default).
- **One-Click Power & Heat Caps (All Windows PCs)**
  - Disable Intel/AMD Turbo Boost, cap CPU Maximum State, lock NVIDIA GPU clocks, and enable optional Emergency Sleep Guard (`96°C+` sustained).
  - One-click **Restore Stock** cleanly reverts power settings and releases manual fan overrides on exit.
- **Clean Modern UI & Native Desktop Polish**
  - Borderless pill design with custom `ModernDropdown` (smart top/bottom placement), `ModernNumeric` spinners, and bundled `Inter Tight` fonts.
  - Theme-aware **CPU tray icon** (white on dark taskbar, dark on light taskbar) that shifts color live: **Blue** (cold) → **Green** (optimal) → **Yellow** (moderate) → **Red** (throttling).
  - Always-Admin launch with elevated **Task Scheduler logon task (`/RL HIGHEST`)**, instant startup, single-surface tray lifecycle, and built-in **Check Updates** + **Send Feedback**.

---

## Download & Quick Start

1. Download **`ThermalGuard-v1.0.0-win-x64.zip`** (or `ThermalGuard.exe`) from **[GitHub Releases](https://github.com/tahsinttalha/ThermalGuard/releases/latest)**.
2. Extract anywhere portable (no installer required) and run **`ThermalGuard.exe`**.
3. Accept the Windows UAC prompt so ThermalGuard can access hardware telemetry, power caps, and process controls.
4. Click **`Bearing Saver`** to immediately cut heat generation while keeping automatic thermal failsafes active.
5. Click **`X`** to monitor quietly from the system tray (single-click the tray icon anytime to reopen).

> Verify integrity against `SHA256SUMS.txt` included in every release.

### CLI Flags
| Flag | Purpose |
| :--- | :--- |
| `--tray` | Start minimized directly to the system tray (used by Windows login task) |
| `--verify` | Run the built-in 38-check automated hardware & safety verification suite |
| `--probe-fan` | Print vendor, model, board ID, and detected read-only WMI interfaces |
| `--no-elevate` | Run without UAC elevation (standard monitoring mode) |

---

## Build from Source

Requires Windows with built-in 64-bit .NET Framework `csc.exe` (no Visual Studio or NuGet needed):

```powershell
# Clone
git clone https://github.com/tahsinttalha/ThermalGuard.git
cd ThermalGuard

# Build ThermalGuard.exe
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1

# Run 38 automated checks
.\ThermalGuard.exe --verify
```

---

## Contributing & Community

ThermalGuard is open-source under the **[MIT License](LICENSE)** — PRs, bug reports, and hardware probes are warmly welcome!

- Read **[CONTRIBUTING.md](CONTRIBUTING.md)** to submit an Acer/ASUS/Lenovo/Dell/MSI hardware probe or add a new `IFanBackend`.
- Read **[SECURITY.md](SECURITY.md)** for privilege scope, safety guarantees, and private vulnerability reporting.
- Check **[CHANGELOG.md](CHANGELOG.md)** for release history.

## Roadmap
- [x] `v1.0.0` — Cross-vendor safe architecture (`IFanBackend`), Acer/ASUS/Lenovo/Dell/MSI WMI probing, in-app update checker, GitHub Releases CI, MIT open-source launch
- [ ] Community-verified fan write backends for **ASUS (`atkacpi`)**, **Lenovo (Legion/LOQ)**, **Acer (Nitro/Predator)**, and **Dell**
- [ ] JSON/YAML community hardware-profile loader (zero-recompile board additions)
- [ ] Linux edition (`thermalguardd` using `hwmon`, `intel_pstate`/`amd_pstate`, NVML, and cgroups v2)

---

<div align="center">
If ThermalGuard saved your laptop's fan bearing or stopped throttling, consider giving it a ⭐ on GitHub!
</div>
