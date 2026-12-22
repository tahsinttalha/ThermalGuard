# ThermalGuard

An ultra-lightweight (~238 KB), zero-dependency native Windows utility for real-time CPU/GPU throttling protection and dual-fan bearing preservation — built and verified on **HP Victus 15-fa2xxx (Board `8DCD`)**, Intel Core i5-13420H + NVIDIA GeForce RTX 3050 6GB Laptop GPU.

Compiled directly with Windows' built-in 64-bit .NET Framework `csc.exe` (no installers, no background runtimes, no external packages).

---

## Features

### Real-Time Thermal & Fan Telemetry
- **CPU:** 0.1°C ACPI Thermal Zone (`\_TZ.TZ01`), kernel throttle reason flags, clock/utilization/`PerformanceLimitFlags`, and thermal spike velocity (°C/min).
- **NVIDIA GPU (Direct NVML):** Native `nvml.dll` P/Invoke (zero subprocess spawning) reading RTX temperature, power draw, core clock, utilization, and hardware/software thermal slowdown flags.
- **Dual-Fan RPM & Bearing Health Tracker:** Passive read-only monitoring of Fan 1 (CPU) and Fan 2 (GPU) with stall detection (2 distinct consecutive reads required), unsteady-RPM bearing drag detection, and flagged-fan early warnings.
- **Battery & Storage Health:** Monitors charge/hot-charging thermal risk and disk health via `MSFT_PhysicalDisk`.

### HP BIOS Fan Control & Quiet Pause
Direct **HP OMEN / Victus BIOS WMI (`root\wmi` → `hpqBIntM`)** control with:
- **BIOS Auto (Stock Curve)** — releases manual overrides back to HP's embedded controller.
- **HP Quiet / Eco Profile** — lower thermal curve via BIOS opcode `0x1A`.
- **Minimum Fan (Bearing Saver)** — holds the lowest safe RPM floor on both fans with automatic 60-second keep-alive.
- **Custom Individual Fan Speeds** — independent Fan 1 (CPU) and Fan 2 (GPU) sliders (`1200–4500 RPM`).
- **Quiet Pause (Fan Off):** Turn **Fan 1 Off**, **Fan 2 Off**, or **Both Off** for preset durations (`1m`, `2m`, `3m`, `5m`), a **Custom** duration (`1–1440 min`), or **Indefinite** (no timer expiry).
  - Uses `0x01` spin-down payload (never `0x00`, which releases back to BIOS Auto on Victus `8DCD`).
  - **Thermal auto-resume is always armed**, even in Indefinite mode — fans automatically restore to BIOS Auto if CPU/GPU temperatures hit the safety threshold (default `72°C / 66°C`).
  - Quiet Pause is never persisted across restarts for safety.

### Throttling Alerts & Process Attribution
- Non-focus-stealing bottom-right alert popup, Windows tray notification, and optional chime on confirmed thermal throttling (2-tick debounce + configurable cooldown + hysteresis).
- Identifies culprit apps using per-process CPU delta %, NVML GPU attribution, and Windows GPU Engine counters.
- **1-Click Actions:**
  - **Soft-Throttle:** Drops the process to `Idle` priority and pins it to 2 efficiency cores without closing unsaved work.
  - **Kill:** Terminates runaway processes while protecting critical Windows system processes (`System`, `csrss`, `dwm`, `explorer`, etc.).

### Power & Heat Caps
- **One-Click Bearing Saver Mode:** Disables Intel Turbo Boost, caps CPU Max State to 85%, locks RTX 3050 clock to 1050 MHz, sets Minimum Fan mode, and arms Thermal Failsafe.
- **Restore Stock Defaults:** Snapshots original Windows power settings at startup and restores cleanly (and releases manual fan holds on exit).
- **Optional Emergency Sleep Guard:** Cancelable 10-second countdown to Sleep on sustained critical heat (`96°C+` for 10s).

### Desktop Integration & UI
- **Always Admin Mode:** Every interactive launch requests Administrator UAC for full BIOS WMI, NVML clock cap, and process control. Windows startup uses an elevated **Task Scheduler logon task (`/RL HIGHEST`)** — automatically migrating legacy `HKCU\...\Run` entries.
- **Single-Surface Tray Lifecycle:** Opens directly to the dashboard on manual launch (without duplicating a tray icon), hides to the quick-access tray when closed (`X`), and restores immediately on single left-click of the tray icon. Launches with `--tray` (Windows startup) start minimized to the tray.
- **Adaptive Thermal CPU Icon:** Multi-size executable icon and vector tray icon generated from `icon/cpu.svg` — automatically switches between **white** (dark taskbar) and **dark** (light taskbar) neutral colors, and tints dynamically by heat:
  - **Blue:** Cold / low heat (`< 46°C`)
  - **Green:** Optimal (`46–64°C` CPU / `46–59°C` GPU)
  - **Yellow / Amber:** Moderate heat / Elevated (`65°C+` CPU / `60°C+` GPU)
  - **Red:** High usage / Throttling / Critical (`82°C+` CPU / `76°C+` GPU)
- **Modern Pill Interface:** Borderless rounded pills, custom `ModernDropdown` with smart top/bottom positioning and centered soft shadow, `ModernNumeric` pill spinners, and bundled `Inter Tight` fonts (`fonts/`).

---

## Quick Start

1. Double-click **`ThermalGuard.exe`** (or **`Start-ThermalGuard.bat`**).
2. Accept the Windows UAC prompt for full hardware control.
3. Click **`Bearing Saver`** to cut heat output and protect a worn fan bearing while keeping automatic thermal failsafes armed.
4. Click **`X`** to keep monitoring quietly in the system tray; single-click the tray icon to reopen the dashboard, or right-click → **Exit ThermalGuard** to quit cleanly.

### CLI Flags
| Flag | Description |
| :--- | :--- |
| `--tray` | Start minimized in the system tray (used by Windows login task) |
| `--verify` | Run the built-in 35-check hardware & logic verification suite |
| `--probe-fan` | Print detected HP model, board ID, admin status, and BIOS WMI probe |
| `--no-elevate` | Skip automatic UAC elevation prompt (standard monitoring mode) |

---

## Project Structure

```text
throttling_protection/
├── build.ps1                 # Compiles ThermalGuard.exe with built-in csc.exe
├── Start-ThermalGuard.bat    # Convenience launcher
├── ThermalGuard.exe          # Built native x64 binary (~238 KB)
├── thermalguard.cfg          # User configuration (auto-created)
├── fonts/                    # Bundled Inter Tight static TTF fonts
├── icon/
│   ├── cpu.svg               # Source vector icon (embedded resource)
│   └── ThermalGuard.ico      # Multi-size Windows icon (16–256px)
├── logs/                     # Thermal event logs
└── src/
    ├── Program.cs            # Entry point, CLI flags, UAC elevation, mutex
    ├── VerificationSuite.cs  # Automated 35-check --verify suite
    ├── Config/               # AppConfig persistence & sanitization
    ├── Hardware/             # HP BIOS WMI, FanHealthTracker, PowerSafety, Telemetry
    ├── Logging/              # ThermalLogger
    ├── Monitoring/           # ProcessCulpritAnalyzer, ThermalProtectionEngine
    ├── Native/               # NvmlInterop (direct nvml.dll P/Invoke)
    └── UI/                   # MainForm, SwissTheme, SwissControls, ModernDropdown, TrayIconHelper
```

---

## Building & Verifying

Requires Windows with .NET Framework 4.x (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`).

```powershell
# Recompile ThermalGuard.exe (embeds icon/ThermalGuard.ico and icon/cpu.svg)
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1

# Run the built-in 35-check verification suite
.\ThermalGuard.exe --verify
```

> If `ThermalGuard.exe` is currently running, exit it from the system tray before running `build.ps1`.

---

## Practical Tips Until a Fan Replacement
- Keep **Turbo Boost OFF** during normal work/browsing — cuts CPU heat significantly with minimal everyday impact.
- **Elevate the rear of the laptop** by 1–2 cm for better passive airflow.
- Avoid sustained heavy gaming/rendering while plugged in if a fan bearing is failing.
- Keep automatic failsafes enabled at all times, especially when using **Quiet Pause (Indefinite)**.
