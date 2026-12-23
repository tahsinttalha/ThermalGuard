using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using ThermalGuard.Config;
using ThermalGuard.Hardware;
using ThermalGuard.Monitoring;
using ThermalGuard.Native;

namespace ThermalGuard
{
    /// <summary>
    /// Built-in end-to-end verification suite (--verify) that validates:
    /// 1. Live CPU thermal zone, performance counters, battery & disk telemetry
    /// 2. Live NVIDIA NVML RTX 3050 telemetry & throttle reason decoding
    /// 3. HP Victus BIOS WMI detection & safe readback
    /// 4. Throttling detection & Emergency Thermal Failsafe hysteresis state machine
    /// 5. Live Process Culprit detection, Soft-Throttle (Idle + E-cores), Protected process guard, and Kill
    /// 6. Windows Power Safety read/write/restore round-trip via powrprof.dll
    /// 7. Memory & CPU lightweight footprint verification
    /// </summary>
    public static class VerificationSuite
    {
        private static int _passed;
        private static int _failed;

        public static int RunAll()
        {
            Console.WriteLine("============================================================");
            Console.WriteLine("  ThermalGuard Automated Verification Suite");
            Console.WriteLine("============================================================");

            AppConfig cfg = new AppConfig();
            using (NvmlInterop nvml = new NvmlInterop())
            using (HpBiosFanController fan = new HpBiosFanController())
            {
                using (SystemTelemetry telemetry = new SystemTelemetry(nvml, fan))
                {
                    PowerSafetyController power = new PowerSafetyController(nvml, fan);
                    ProcessCulpritAnalyzer analyzer = new ProcessCulpritAnalyzer();
                    ThermalProtectionEngine engine = new ThermalProtectionEngine(telemetry, analyzer, power, cfg);

                    // TEST 1: Live Telemetry Poll
                    Console.WriteLine("\n[1/7] Testing Live CPU, Thermal Zone, Battery & Disk Telemetry...");
                    TelemetrySnapshot snap = telemetry.Poll(cfg);
                    Assert(snap.CpuTempC > 15.0 && snap.CpuTempC < 115.0,
                        string.Format("CPU Thermal Zone readable ({0:0.0} C)", snap.CpuTempC));
                    Assert(snap.CpuClockMhz > 200,
                        string.Format("CPU Clock readable ({0} MHz / Base {1} MHz)", snap.CpuClockMhz, snap.CpuBaseClockMhz));
                    Assert(snap.Health != null && snap.Health.BatteryPercent >= 0,
                        string.Format("Battery health readable ({0})", snap.Health != null ? snap.Health.BatterySummary : "null"));
                    Assert(snap.Health != null && !string.IsNullOrEmpty(snap.Health.DiskHealthSummary),
                        string.Format("Storage health readable ({0})", snap.Health != null ? snap.Health.DiskHealthSummary : "null"));

                    // TEST 2: Live NVIDIA NVML GPU Telemetry & Bitmask Decoding
                    Console.WriteLine("\n[2/7] Testing NVIDIA NVML Native P/Invoke & Throttle Reason Decoder...");
                    Assert(nvml.IsAvailable && snap.Gpu.Available,
                        string.Format("NVML initialized ({0}, {1:0.0} C, {2} MHz, {3:0.00} W)",
                            snap.Gpu.Name, snap.Gpu.TemperatureC, snap.Gpu.GraphicsClockMhz, snap.Gpu.PowerDrawWatts));
                    Assert(snap.Gpu.TemperatureC > 10.0 && snap.Gpu.TemperatureC < 115.0,
                        string.Format("GPU temperature in valid range ({0:0.0} C)", snap.Gpu.TemperatureC));

                    NvidiaGpuSnapshot decoded = new NvidiaGpuSnapshot();
                    NvmlInterop.DecodeThrottleReasons(
                        NvmlInterop.NVML_CLOCKS_THROTTLE_REASON_HW_THERMAL_SLOWDOWN |
                        NvmlInterop.NVML_CLOCKS_THROTTLE_REASON_SW_THERMAL_SLOWDOWN, decoded);
                    Assert(decoded.IsThermalThrottling && decoded.IsHwThermalSlowdown && decoded.IsSwThermalSlowdown,
                        "NVML HW/SW thermal throttle bitmask decoded accurately (" + decoded.ThrottleSummary + ")");

                    // TEST 3: HP BIOS WMI Interface Detection & Individual Fan RPM Health Tracker
                    Console.WriteLine("\n[3/7] Testing HP Victus BIOS WMI Detection & Dual-Fan RPM Health Tracker...");
                    Assert(!string.IsNullOrEmpty(fan.SystemModel) && fan.SystemModel.IndexOf("HP", StringComparison.OrdinalIgnoreCase) >= 0,
                        string.Format("HP Laptop detected: {0} (Board: {1})", fan.SystemModel, fan.BoardProduct));
                    Console.WriteLine("  INFO: HP WMI direct control available now = " + fan.IsWmiAvailable +
                        " (Status: " + fan.LastStatus + ")");

                    RunFanHealthTrackerTests();

                    // TEST 4: Throttling Detection, False-Positive Regression, Debounce & Failsafe State Machine
                    Console.WriteLine("\n[4/7] Testing Throttling Detector, False-Positive Guard, Debounce & Hysteresis...");
                    // 4a. Regression test: OS power limit flag (0x1) at cool temp (43C) must NOT trigger thermal throttling!
                    AppConfig capCfg = new AppConfig { CpuMaxStatePercent = 85, DisableCpuTurboBoost = true };
                    TelemetrySnapshot simCoolCap = new TelemetrySnapshot();
                    simCoolCap.CpuTempC = 43.1;
                    simCoolCap.CpuPerfLimitFlags = 0x1; // PROCTHROTTLEMAX cap raises 0x1 at idle
                    simCoolCap.Gpu = new NvidiaGpuSnapshot { Available = true, TemperatureC = 39.0 };
                    SystemTelemetry.EvaluateThrottling(simCoolCap, capCfg);
                    Assert(!simCoolCap.CpuIsThrottling && simCoolCap.CpuHasPowerOrOsLimit && simCoolCap.OverallSeverity == ThermalSeverity.Safe,
                        "Cool CPU with PerformanceLimitFlags=0x1 NOT flagged as thermal throttling (" + simCoolCap.CpuLimitNote + ")");

                    // 4b. Regression test: GPU generic HW_SLOWDOWN alone at cool 40C must NOT trigger thermal throttling
                    NvidiaGpuSnapshot coolHwSlow = new NvidiaGpuSnapshot { Available = true, TemperatureC = 40.0 };
                    NvmlInterop.DecodeThrottleReasons(NvmlInterop.NVML_CLOCKS_THROTTLE_REASON_HW_SLOWDOWN, coolHwSlow);
                    TelemetrySnapshot simGpuCool = new TelemetrySnapshot { CpuTempC = 45.0, Gpu = coolHwSlow };
                    SystemTelemetry.EvaluateThrottling(simGpuCool, cfg);
                    Assert(!coolHwSlow.IsThermalThrottling && !simGpuCool.GpuIsThrottling,
                        "Cool GPU with generic HW_SLOWDOWN NOT flagged as thermal throttling");

                    // 4c. Real multi-signal CPU & GPU thermal throttling detected
                    TelemetrySnapshot simThrottle = new TelemetrySnapshot();
                    simThrottle.CpuTempC = 85.0;
                    simThrottle.AcpiThrottleReasons = 1;
                    simThrottle.Gpu = new NvidiaGpuSnapshot { Available = true, TemperatureC = 79.0, IsThermalThrottling = true, ThrottleSummary = "SW Thermal Slowdown" };
                    SystemTelemetry.EvaluateThrottling(simThrottle, cfg);
                    Assert(simThrottle.CpuIsThrottling && simThrottle.GpuIsThrottling && simThrottle.OverallSeverity == ThermalSeverity.Throttling,
                        "Multi-signal CPU & GPU throttling detected (" + simThrottle.AlertHeadline + ")");

                    // 4d. 2-tick debounce & 5-minute cooldown check
                    AppConfig debCfg = new AppConfig { EnableAutoCpuCapOnThrottle = false, EnableAutoGpuCoolOnThrottle = false, AlertCooldownSeconds = 300 };
                    ThermalProtectionEngine debEngine = new ThermalProtectionEngine(telemetry, analyzer, power, debCfg);
                    ProtectionTickResult d1 = debEngine.EvaluateSafetyState(simThrottle, new List<ProcessCulprit>());
                    ProtectionTickResult d2 = debEngine.EvaluateSafetyState(simThrottle, new List<ProcessCulprit>());
                    ProtectionTickResult d3 = debEngine.EvaluateSafetyState(simThrottle, new List<ProcessCulprit>());
                    Assert(!d1.ShouldNotifyThrottle && d2.ShouldNotifyThrottle && !d3.ShouldNotifyThrottle,
                        "2-tick debounce & 300s cooldown prevented single-blip & repeat notification spam");

                    // Test critical failsafe trigger & 10C hysteresis recovery
                    AppConfig simCfg = new AppConfig();
                    simCfg.EnableAutoCpuCapOnThrottle = false; // don't alter host power during unit test
                    simCfg.EnableAutoGpuCoolOnThrottle = false;
                    simCfg.EnableAutoFailsafeFanRelease = true;
                    ThermalProtectionEngine simEngine = new ThermalProtectionEngine(telemetry, analyzer, power, simCfg);

                    TelemetrySnapshot simCrit = new TelemetrySnapshot();
                    simCrit.CpuTempC = 92.0; // >= 89C critical
                    simCrit.Gpu = new NvidiaGpuSnapshot { Available = true, TemperatureC = 60.0 };
                    SystemTelemetry.EvaluateThrottling(simCrit, simCfg);
                    ProtectionTickResult critRes = simEngine.EvaluateSafetyState(simCrit, new List<ProcessCulprit>());
                    Assert(simEngine.IsFailsafeActive && critRes.ShouldNotifyThrottle,
                        "Critical heat triggered Failsafe + Immediate Alert Notification");

                    TelemetrySnapshot simStillWarm = new TelemetrySnapshot();
                    simStillWarm.CpuTempC = 83.0; // within hysteresis band (> 79C)
                    simStillWarm.Gpu = new NvidiaGpuSnapshot { Available = true, TemperatureC = 55.0 };
                    SystemTelemetry.EvaluateThrottling(simStillWarm, simCfg);
                    simEngine.EvaluateSafetyState(simStillWarm, new List<ProcessCulprit>());
                    Assert(simEngine.IsFailsafeActive,
                        "Failsafe stays latched inside 10C hysteresis band (83C)");

                    TelemetrySnapshot simCool = new TelemetrySnapshot();
                    simCool.CpuTempC = 72.0; // <= 79C cooled safely
                    simCool.Gpu = new NvidiaGpuSnapshot { Available = true, TemperatureC = 48.0 };
                    SystemTelemetry.EvaluateThrottling(simCool, simCfg);
                    simEngine.EvaluateSafetyState(simCool, new List<ProcessCulprit>());
                    Assert(!simEngine.IsFailsafeActive,
                        "Failsafe cleanly released after cooling below hysteresis threshold (72C)");

                    // TEST 5: Live Process Culprit Detection, Protected Guard, Soft-Throttle & Kill
                    Console.WriteLine("\n[5/7] Testing Live Process Culprit Detection, Soft-Throttle & Safe Kill...");
                    string protMsg;
                    bool blockedProt = !analyzer.KillProcess(4, false, out protMsg);
                    Assert(blockedProt && ProcessCulpritAnalyzer.IsProtectedProcess("csrss", 500) && ProcessCulpritAnalyzer.IsProtectedProcess("explorer", 1234),
                        "System-critical process protection guard blocked unsafe kill (" + protMsg + ")");

                    // Spawn a controlled synthetic CPU-load child process (PowerShell tight loop)
                    Process burner = null;
                    try
                    {
                        ProcessStartInfo psi = new ProcessStartInfo();
                        psi.FileName = "powershell.exe";
                        psi.Arguments = "-NoProfile -Command \"$x=0; while($true){ $x = ($x + 1) % 1000000 }\"";
                        psi.CreateNoWindow = true;
                        psi.UseShellExecute = false;
                        burner = Process.Start(psi);

                        // Prime baseline sample, let burner spin briefly, then sample culprits
                        analyzer.SampleTopCulprits(snap.Gpu.RunningProcesses, 15);
                        Thread.Sleep(1100);
                        List<ProcessCulprit> found = analyzer.SampleTopCulprits(snap.Gpu.RunningProcesses, 15);

                        ProcessCulprit burnerCulprit = null;
                        for (int i = 0; i < found.Count; i++)
                        {
                            if (found[i].Pid == burner.Id)
                            {
                                burnerCulprit = found[i];
                                break;
                            }
                        }

                        Assert(burnerCulprit != null && burnerCulprit.CpuPercent > 2.0,
                            string.Format("Synthetic CPU culprit detected accurately (PID {0}, CPU {1:0.0}%, Score {2:0.0})",
                                burner.Id,
                                burnerCulprit != null ? burnerCulprit.CpuPercent : 0,
                                burnerCulprit != null ? burnerCulprit.ThermalImpactScore : 0));

                        string throttleMsg;
                        bool throttledOk = analyzer.SoftThrottleProcess(burner.Id, out throttleMsg);
                        Assert(throttledOk && burner.PriorityClass == ProcessPriorityClass.Idle,
                            "Soft-Throttle applied successfully (" + throttleMsg + ")");

                        string killMsg;
                        bool killedOk = analyzer.KillProcess(burner.Id, false, out killMsg);
                        Assert(killedOk && burner.HasExited,
                            "Instant Kill terminated culprit cleanly (" + killMsg + ")");
                    }
                    finally
                    {
                        if (burner != null)
                        {
                            try { if (!burner.HasExited) burner.Kill(); } catch { }
                            try { burner.Dispose(); } catch { }
                        }
                    }

                    // TEST 6: Native Windows Power Safety Read/Write/Restore Round-Trip
                    Console.WriteLine("\n[6/7] Testing Windows Power Safety Controller (powrprof.dll)...");
                    uint origMaxState = power.CurrentCpuMaxStateAc;
                    uint origBoost = power.CurrentBoostModeAc;
                    string pMsg;
                    bool capOk = power.SetCpuMaxState(98, out pMsg);
                    bool restoreOk = power.SetCpuMaxState((int)origMaxState, out pMsg);
                    Assert(capOk && restoreOk && power.CurrentCpuMaxStateAc == origMaxState,
                        string.Format("powrprof.dll CPU Max State write & clean restore verified (stock={0}%, boostMode={1})",
                            origMaxState, origBoost));

                    // TEST 7: Resource Footprint (Lightweight Check)
                    Console.WriteLine("\n[7/7] Measuring Resource Footprint (Lightweight Verification)...");
                    Process self = Process.GetCurrentProcess();
                    double ramMb = self.WorkingSet64 / (1024.0 * 1024.0);
                    FileInfo exeInfo = new FileInfo(Process.GetCurrentProcess().MainModule.FileName);
                    double exeKb = exeInfo.Length / 1024.0;
                    Assert(ramMb < 120.0 && exeKb < 500.0,
                        string.Format("Ultra-lightweight footprint confirmed: Binary={0:0.0} KB, RAM={1:0.0} MB", exeKb, ramMb));
                }
            }

            Console.WriteLine("\n============================================================");
            Console.WriteLine(string.Format("  VERIFICATION SUMMARY: {0} PASSED, {1} FAILED", _passed, _failed));
            Console.WriteLine("============================================================");
            return _failed == 0 ? 0 : 1;
        }

        private static void RunFanHealthTrackerTests()
        {
            FanHealthTracker tracker = new FanHealthTracker();
            FanUnitHealth f1, f2;
            DateTime t0 = new DateTime(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc);

            // 1. Non-Admin / WMI unavailable -> honest Unavailable, no false stall
            FanTelemetry unavail = new FanTelemetry { WmiSupported = false, ReadSucceeded = false, FanCount = 2 };
            tracker.Update(unavail, 80.0, 75.0, 2, out f1, out f2);
            Assert(f1.State == FanHealthState.Unavailable && f2.State == FanHealthState.Unavailable && f1.SessionMinRpm < 0,
                "WMI unavailable yields Unavailable state with no false stall or bogus min/max");

            // 2. Individual RPM tracking including 0 RPM on Fan 2 at cool idle (no false stall)
            FanTelemetry coolIdle = new FanTelemetry
            {
                WmiSupported = true, ReadSucceeded = true, FanCount = 2,
                ActiveMode = FanControlMode.BiosAuto,
                Fan1Rpm = 2200, Fan2Rpm = 0, ReadTimestampUtc = t0
            };
            tracker.Update(coolIdle, 45.0, 40.0, 0, out f1, out f2);
            Assert(f1.CurrentRpm == 2200 && f2.CurrentRpm == 0 && coolIdle.RpmDelta == 2200 &&
                   f1.State == FanHealthState.Normal && f2.State == FanHealthState.IdleStopped,
                "Individual Fan 1/2 RPM tracked accurately (cool idle 0 RPM not flagged as stall)");

            // 3. Bearing-flagged fan: BearingWatch at 2000 RPM, HighRpmStrain at 3200 RPM (while healthy fan stays Normal)
            FanHealthTracker bearTracker = new FanHealthTracker();
            FanTelemetry bearRead = new FanTelemetry
            {
                WmiSupported = true, ReadSucceeded = true, FanCount = 2,
                ActiveMode = FanControlMode.BiosAuto,
                Fan1Rpm = 2000, Fan2Rpm = 2000, ReadTimestampUtc = t0
            };
            bearTracker.Update(bearRead, 50.0, 45.0, 2, out f1, out f2);
            bool watchOk = f1.State == FanHealthState.Normal && f2.State == FanHealthState.BearingWatch;

            bearRead.Fan1Rpm = 3200; bearRead.Fan2Rpm = 3200; bearRead.ReadTimestampUtc = t0.AddSeconds(3);
            bearTracker.Update(bearRead, 62.0, 58.0, 2, out f1, out f2);
            Assert(watchOk && f1.State == FanHealthState.Normal && f2.State == FanHealthState.HighRpmStrain && f2.IsWarning,
                "Flagged bearing fan shows BearingWatch at 2000 RPM and warns HighRpmStrain at 3200 RPM");

            // 4. Possible Stall debounce (1st tick checking, duplicate timestamp ignored, 2nd distinct tick flags PossibleStall)
            FanHealthTracker stallTracker = new FanHealthTracker();
            FanTelemetry stallRead = new FanTelemetry
            {
                WmiSupported = true, ReadSucceeded = true, FanCount = 2,
                ActiveMode = FanControlMode.BiosAuto,
                Fan1Rpm = 3000, Fan2Rpm = 0, ReadTimestampUtc = t0
            };
            stallTracker.Update(stallRead, 72.0, 70.0, 2, out f1, out f2);
            bool firstPending = f2.State == FanHealthState.IdleStopped && !f2.IsCritical;
            // Re-evaluating the same cached timestamp must NOT advance stall streak
            stallTracker.Update(stallRead, 72.0, 70.0, 2, out f1, out f2);
            bool dupIgnored = f2.State == FanHealthState.IdleStopped;
            stallRead.ReadTimestampUtc = t0.AddSeconds(3);
            stallTracker.Update(stallRead, 73.0, 71.0, 2, out f1, out f2);
            Assert(firstPending && dupIgnored && f2.State == FanHealthState.PossibleStall && f2.IsCritical,
                "PossibleStall requires 2 distinct consecutive qualifying reads (duplicate cached reads ignored)");

            // 5. Smooth ramp-up in BiosAuto must NOT trigger UnsteadyRpm
            FanHealthTracker rampTracker = new FanHealthTracker();
            int[] ramp = new int[] { 1800, 2100, 2400, 2700 };
            for (int i = 0; i < ramp.Length; i++)
            {
                FanTelemetry r = new FanTelemetry
                {
                    WmiSupported = true, ReadSucceeded = true, FanCount = 2,
                    ActiveMode = FanControlMode.BiosAuto,
                    Fan1Rpm = ramp[i], Fan2Rpm = 2000, ReadTimestampUtc = t0.AddSeconds(i * 3)
                };
                rampTracker.Update(r, 60.0 + i * 2, 48.0, 0, out f1, out f2);
            }
            Assert(f1.State == FanHealthState.Normal && f1.SessionMinRpm == 1800 && f1.SessionMaxRpm == 2700,
                "Smooth BiosAuto ramp-up not flagged as unsteady (session range 1800-2700 RPM)");

            // 6. Erratic oscillating RPM (bearing drag/hunting) triggers UnsteadyRpm
            FanHealthTracker huntTracker = new FanHealthTracker();
            int[] hunt = new int[] { 2400, 1500, 2500, 1600 };
            for (int i = 0; i < hunt.Length; i++)
            {
                FanTelemetry h = new FanTelemetry
                {
                    WmiSupported = true, ReadSucceeded = true, FanCount = 2,
                    ActiveMode = FanControlMode.BiosAuto,
                    Fan1Rpm = 2200, Fan2Rpm = hunt[i], ReadTimestampUtc = t0.AddSeconds(i * 3)
                };
                huntTracker.Update(h, 52.0, 46.0, 2, out f1, out f2);
            }
            Assert(f1.State == FanHealthState.Normal && f2.State == FanHealthState.UnsteadyRpm && f2.IsWarning,
                "Oscillating RPM (2400->1500->2500->1600) detected as UnsteadyRpm bearing drag");

            // 7. Failed transient read preserves session min/max without corrupting them
            FanTelemetry failedRead = new FanTelemetry
            {
                WmiSupported = true, ReadSucceeded = false, FanCount = 2,
                ActiveMode = FanControlMode.BiosAuto, Fan1Rpm = -1, Fan2Rpm = -1
            };
            huntTracker.Update(failedRead, 52.0, 46.0, 2, out f1, out f2);
            Assert(f2.State == FanHealthState.Unavailable && f2.SessionMinRpm == 1500 && f2.SessionMaxRpm == 2500,
                "Transient failed read reports Unavailable without corrupting session min/max");

            // 8. Regression test for HP Victus 8DCD stubbed 0x2F table (must NOT clamp custom RPM to 2400!)
            byte[] stub8dcd = new byte[] { 0x01, 0x0C, 0x18, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
            int tMin, tMax;
            bool stubParsed = HpBiosFanController.TryParseFanTableRange(stub8dcd, out tMin, out tMax);
            Assert(!stubParsed && tMin == -1 && tMax == -1,
                "Stubbed 8DCD 0x2F table (01-0C-18-00...) ignored instead of locking 2400 RPM floor");

            // 9. Valid multi-entry Victus S 0x2F table parses exact min/max range
            byte[] validTbl = new byte[] { 0x03, 0x00, 0x14, 0x12, 0x20, 0x1E, 0x1C, 0x30, 0x28, 0x26, 0x40 };
            bool validParsed = HpBiosFanController.TryParseFanTableRange(validTbl, out tMin, out tMax);
            Assert(validParsed && tMin == 18 && tMax == 40,
                string.Format("Valid multi-entry Victus S 0x2F table parsed ({0}-{1} RPM)", tMin * 100, tMax * 100));

            // 10. Custom RPM clamping allows 1400 RPM without clamping to 2400, keeps 0=Auto, floors 1..11 to 1200
            using (HpBiosFanController fcTest = new HpBiosFanController())
            {
                Assert(fcTest.ClampCustomLevelByte(0) == 0 &&
                       fcTest.ClampCustomLevelByte(14) == 14 &&
                       fcTest.ClampCustomLevelByte(5) == 12 &&
                       fcTest.ClampCustomLevelByte(40) == 40,
                    string.Format("Custom RPM clamping honest (0->0, 5->{0}, 14->{1}, 40->{2})",
                        fcTest.ClampCustomLevelByte(5) * 100,
                        fcTest.ClampCustomLevelByte(14) * 100,
                        fcTest.ClampCustomLevelByte(40) * 100));
            }

            // 11. Independent & timed-off 0x2E payload mapping (verified on 8DCD: 0x00 = Auto ~2000 RPM, 0x01 = spin down!)
            byte[] pF1Off = HpBiosFanController.ComputeTimedOffPayload(true, false, 18, 22);
            byte[] pF2Off = HpBiosFanController.ComputeTimedOffPayload(false, true, 18, 22);
            byte[] pBothOff = HpBiosFanController.ComputeTimedOffPayload(true, true, 18, 22);
            Assert(pF1Off[0] == 1 && pF1Off[1] == 22 &&
                   pF2Off[0] == 18 && pF2Off[1] == 1 &&
                   pBothOff[0] == 1 && pBothOff[1] == 1,
                "Timed fan-off payload uses 0x01 for paused fans (never 0x00 which releases to BIOS Auto on 8DCD)");

            // 12. Paused fan at 0 RPM under load does NOT trigger false PossibleStall bearing alert
            FanHealthTracker pauseTracker = new FanHealthTracker();
            FanTelemetry pRead = new FanTelemetry
            {
                WmiSupported = true, ReadSucceeded = true, FanCount = 2,
                ActiveMode = FanControlMode.CustomLowRpm,
                Fan1Rpm = 2800, Fan2Rpm = 0, ReadTimestampUtc = t0
            };
            pauseTracker.Update(pRead, 70.0, 68.0, 2, 2, out f1, out f2);
            pRead.ReadTimestampUtc = t0.AddSeconds(3);
            pauseTracker.Update(pRead, 71.0, 69.0, 2, 2, out f1, out f2);
            Assert(f2.State == FanHealthState.IdleStopped && f2.StatusText == "Paused (quiet)" && !f2.IsCritical,
                "Intentionally paused Fan 2 at 0 RPM reports 'Paused (quiet)' with no false stall alert");

            // 13. Custom & indefinite fan-off duration formatting and config sanitization
            AppConfig indefCfg = new AppConfig { FanOffDurationSeconds = 0 };
            indefCfg.Sanitize();
            AppConfig customCfg = new AppConfig { FanOffDurationSeconds = 2700 };
            customCfg.Sanitize();
            AppConfig tooLongCfg = new AppConfig { FanOffDurationSeconds = 200000 };
            tooLongCfg.Sanitize();
            Assert(indefCfg.FanOffDurationSeconds == 0 &&
                   customCfg.FanOffDurationSeconds == 2700 &&
                   tooLongCfg.FanOffDurationSeconds == 86400 &&
                   HpBiosFanController.FormatPauseRemaining(0, true) == "∞" &&
                   HpBiosFanController.FormatPauseRemaining(95, false) == "01:35" &&
                   HpBiosFanController.FormatPauseRemaining(3665, false) == "1:01:05",
                "Fan-off duration supports indefinite (0), custom values up to 24h, and H:MM:SS/MM:SS/∞ formatting");

            // 14. Thermal CPU icon color mapping (Blue cold, Green optimal, Yellow moderate, Red throttling)
            Color cCold = ThermalGuard.UI.TrayIconHelper.ResolveThermalColor(36, 34, ThermalSeverity.Safe, false);
            Color cOpt = ThermalGuard.UI.TrayIconHelper.ResolveThermalColor(55, 48, ThermalSeverity.Safe, false);
            Color cMod = ThermalGuard.UI.TrayIconHelper.ResolveThermalColor(70, 58, ThermalSeverity.Elevated, false);
            Color cHot = ThermalGuard.UI.TrayIconHelper.ResolveThermalColor(88, 79, ThermalSeverity.Throttling, false);
            Color cNeutralDark = ThermalGuard.UI.TrayIconHelper.ResolveThermalColor(0, 0, ThermalSeverity.Safe, false);
            Color cNeutralLight = ThermalGuard.UI.TrayIconHelper.ResolveThermalColor(0, 0, ThermalSeverity.Safe, true);
            Assert(cCold.B > cCold.R && cOpt.G > cOpt.R && cMod.R > cMod.B && cMod.G > cMod.B && cHot.R > cHot.G &&
                   cNeutralDark == Color.White && cNeutralLight.R < 50,
                "CPU tray icon resolves Blue (cold), Green (optimal), Yellow (moderate), Red (throttling), White/Dark neutral");

            // 15. Cross-vendor laptop classification (Acer, ASUS, Lenovo, Dell, HP, MSI, Generic)
            Assert(SystemHardwareIdentity.ClassifyVendor("ASUSTeK COMPUTER INC.", "ROG Zephyrus G14") == LaptopVendor.Asus &&
                   SystemHardwareIdentity.ClassifyVendor("LENOVO", "Legion 5 15ACH6H") == LaptopVendor.Lenovo &&
                   SystemHardwareIdentity.ClassifyVendor("Dell Inc.", "XPS 15 9530") == LaptopVendor.Dell &&
                   SystemHardwareIdentity.ClassifyVendor("Acer", "Nitro AN515-58") == LaptopVendor.Acer &&
                   SystemHardwareIdentity.ClassifyVendor("Micro-Star International Co.", "Katana 15") == LaptopVendor.MSI &&
                   SystemHardwareIdentity.ClassifyVendor("HP", "Victus by HP 15-fa2xxx") == LaptopVendor.HP &&
                   SystemHardwareIdentity.ClassifyVendor("Custom OEM", "Desktop PC") == LaptopVendor.Generic,
                "Cross-vendor classification identifies HP, ASUS, Lenovo, Dell, Acer, MSI, and Generic PCs");

            // 16. Non-HP safe fallback backend refuses blind EC writes & returns diagnostic probe
            GenericVendorFanBackend dellStub = new GenericVendorFanBackend(new SystemHardwareIdentity
            {
                Manufacturer = "Dell Inc.",
                Model = "XPS 15",
                BoardProduct = "0ABCDE",
                Vendor = LaptopVendor.Dell
            });
            string fallbackMsg;
            bool fallbackWrite = dellStub.SetMode(FanControlMode.MinimumBearingSaver, 16, out fallbackMsg);
            bool fallbackPause = dellStub.StartTimedFanOff(false, true, 120, 45, 42, 72, 66, out fallbackMsg);
            Assert(!fallbackWrite && !fallbackPause && !dellStub.IsDirectFanControlSupported &&
                   GenericVendorFanBackend.GetProbeTargetsForVendor(LaptopVendor.Acer).Length >= 2 &&
                   GenericVendorFanBackend.GetProbeTargetsForVendor(LaptopVendor.Asus).Length >= 2 &&
                   GenericVendorFanBackend.GetProbeTargetsForVendor(LaptopVendor.Lenovo).Length >= 2,
                "Non-HP vendor backend runs safely read-only (blocks blind EC writes) with WMI probe targets for Acer/ASUS/Lenovo/Dell");

            // 17. GitHub release semver comparison for in-app update checker
            Assert(UpdateChecker.IsNewerVersion("1.0.0", "v1.0.1") &&
                   UpdateChecker.IsNewerVersion("1.0.0", "1.2.0") &&
                   !UpdateChecker.IsNewerVersion("1.0.0", "v1.0.0") &&
                   !UpdateChecker.IsNewerVersion("1.2.0", "v1.1.9"),
                "UpdateChecker semver comparison accurately detects newer GitHub releases");
        }

        private static void Assert(bool condition, string description)
        {
            if (condition)
            {
                _passed++;
                Console.WriteLine("  [PASS] " + description);
            }
            else
            {
                _failed++;
                Console.WriteLine("  [FAIL] " + description);
            }
        }
    }
}
