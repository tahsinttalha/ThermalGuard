# Contributing to ThermalGuard

Thank you for helping make **ThermalGuard** better for laptops across every brand!

## Ways to Contribute

### 1. Submit Your Laptop's Hardware Probe (Acer, ASUS, Lenovo, Dell, MSI, HP)
You don't need to write code to help expand native fan control!
1. Open **ThermalGuard** → **Settings** → click **Copy HW Probe** (or run `.\ThermalGuard.exe --probe-fan` from PowerShell as Admin).
2. Click **Submit Board** (or open a [Hardware Profile Issue](https://github.com/tahsinttalha/ThermalGuard/issues/new?template=hardware_profile.md)).
3. Paste the probe output — it contains only your model, board ID, GPU name, and detected WMI classes (no personal data).

### 2. Report Bugs or Suggest Features
- Open a [Bug Report](https://github.com/tahsinttalha/ThermalGuard/issues/new?template=bug_report.md), or use the built-in **Feedback** button inside the app.

### 3. Code Contributions
ThermalGuard intentionally uses **zero external packages** and compiles with Windows' built-in 64-bit .NET Framework compiler (`csc.exe`).

```powershell
# 1. Build ThermalGuard.exe
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1

# 2. Run the automated verification suite (must pass 100%)
.\ThermalGuard.exe --verify
```

#### Hardware Safety Rule
- **Never** send unverified WMI/EC fan-write opcodes to unknown laptop boards.
- All new vendor fan backends must implement `IFanBackend` (`src/Hardware/IFanBackend.cs`), default safely to read-only when uncertain, and include unit tests in `src/VerificationSuite.cs`.
- All manual fan holds / Quiet Pause states must remain non-persistent across restarts and respect automatic thermal failsafe release.

#### Pull Request Checklist
- Builds cleanly with `build.ps1` (zero errors).
- Passes `.\ThermalGuard.exe --verify` with `0 FAILED`.
- Keeps binary lightweight and dependency-free.
