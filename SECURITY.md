# Security Policy

## Why ThermalGuard Requests Administrator Privileges
ThermalGuard requests UAC elevation so Windows permits:
- Read-only ACPI thermal zones and vendor BIOS WMI diagnostics
- Verified HP OMEN/Victus BIOS WMI fan control (`root\wmi` → `hpqBIntM`)
- NVIDIA NVML GPU clock capping (`nvml.dll`)
- Accurate process attribution, E-core affinity soft-throttling, and terminating runaway processes
- Optional elevated Windows startup via Task Scheduler (`/RL HIGHEST`)

## Hardware Safety Guarantees
- **No blind EC writes:** On Acer, ASUS, Lenovo, Dell, MSI, and generic PCs, ThermalGuard runs strictly in **read-only safe mode** for fan writes until a board profile is explicitly verified.
- **No persistence of fan-off states:** Quiet Pause (including Indefinite mode) is never persisted across restarts, and thermal auto-resume remains armed at all times.
- **Protected Windows processes:** Critical OS processes (`System`, `csrss`, `dwm`, `explorer`, etc.) are blocked from termination.
- **No hidden telemetry:** ThermalGuard collects zero background analytics. Network calls only occur when you explicitly click **Check Updates** (GitHub Releases API) or **Send Feedback** (FormSubmit.co).

## Reporting a Vulnerability
Please report security issues privately by emailing **tahsinttalha@gmail.com** with `[ThermalGuard Security]` in the subject line. Include steps to reproduce and your Windows version/hardware model.
