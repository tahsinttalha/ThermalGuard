using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using ThermalGuard.Config;
using ThermalGuard.Logging;
using ThermalGuard.Native;

namespace ThermalGuard.Hardware
{
    public enum ThermalSeverity
    {
        Safe = 0,
        Elevated = 1,
        Throttling = 2,
        Critical = 3
    }

    public class ComponentHealthSnapshot
    {
        public int BatteryPercent { get; set; }
        public bool IsPluggedIn { get; set; }
        public bool BatteryHeatWarning { get; set; }
        public string BatterySummary { get; set; }
        public string DiskHealthSummary { get; set; }
        public bool DiskWarning { get; set; }

        public ComponentHealthSnapshot()
        {
            BatteryPercent = -1;
            BatterySummary = "N/A";
            DiskHealthSummary = "Checking...";
        }
    }

    public class TelemetrySnapshot
    {
        public DateTime Timestamp { get; set; }

        // CPU
        public string CpuName { get; set; }
        public double CpuTempC { get; set; }
        public double CpuTempRateCPerMin { get; set; }
        public double CpuUtilizationPercent { get; set; }
        public int CpuClockMhz { get; set; }
        public int CpuBaseClockMhz { get; set; }
        public int CpuPercentOfMaxFreq { get; set; }
        public uint CpuPerfLimitFlags { get; set; }
        public uint AcpiThrottleReasons { get; set; }
        public uint AcpiPassiveLimitPercent { get; set; }
        public bool CpuIsThrottling { get; set; }
        public string CpuThrottleReason { get; set; }
        public bool CpuHasPowerOrOsLimit { get; set; }
        public string CpuLimitNote { get; set; }

        // GPU
        public NvidiaGpuSnapshot Gpu { get; set; }
        public bool GpuIsThrottling { get; set; }
        public string GpuThrottleReason { get; set; }

        // Fan
        public FanTelemetry Fan { get; set; }

        // Component Health (Battery & Disks)
        public ComponentHealthSnapshot Health { get; set; }

        // Combined Verdict
        public ThermalSeverity OverallSeverity { get; set; }
        public bool AnyThrottling { get { return CpuIsThrottling || GpuIsThrottling; } }
        public bool RapidTempSpike { get; set; }
        public string AlertHeadline { get; set; }

        public TelemetrySnapshot()
        {
            Timestamp = DateTime.UtcNow;
            CpuName = "CPU";
            CpuThrottleReason = "None";
            CpuLimitNote = "None";
            GpuThrottleReason = "None";
            AlertHeadline = "Cool & Protected";
            Gpu = new NvidiaGpuSnapshot();
            Fan = new FanTelemetry();
            Health = new ComponentHealthSnapshot();
            AcpiPassiveLimitPercent = 100;
        }
    }

    public class SystemTelemetry : IDisposable
    {
        private readonly NvmlInterop _nvml;
        private readonly HpBiosFanController _fanController;

        private PerformanceCounter _cpuUtilityCounter;
        private PerformanceCounter _cpuFreqCounter;
        private PerformanceCounter _cpuPctMaxCounter;
        private PerformanceCounter _cpuLimitFlagsCounter;
        private bool _countersReady;

        private class ThermalZoneCounters
        {
            public PerformanceCounter HighPrecisionTemp;
            public PerformanceCounter FallbackTemp;
            public PerformanceCounter ThrottleReasons;
            public PerformanceCounter PassiveLimit;
        }
        private readonly List<ThermalZoneCounters> _tzCounters = new List<ThermalZoneCounters>();
        private bool _tzCountersReady;

        private string _cpuName = "CPU";
        private int _cpuBaseClockMhz = 2100;

        // Sliding window for thermal spike velocity calculation
        private readonly Queue<KeyValuePair<DateTime, double>> _cpuTempHistory = new Queue<KeyValuePair<DateTime, double>>();
        private DateTime _lastDiskPoll = DateTime.MinValue;
        private DateTime _lastFanPoll = DateTime.MinValue;
        private DateTime _lastBiosTempPoll = DateTime.MinValue;
        private FanTelemetry _cachedFan;
        private readonly FanHealthTracker _fanHealth = new FanHealthTracker();
        private bool _prevFan1Stalled;
        private bool _prevFan2Stalled;
        private string _cachedDiskSummary = "Checking...";
        private bool _cachedDiskWarning;
        private ComponentHealthSnapshot _cachedHealth = new ComponentHealthSnapshot();

        public string CpuName { get { return _cpuName; } }
        public int CpuBaseClockMhz { get { return _cpuBaseClockMhz; } }
        public NvmlInterop Nvml { get { return _nvml; } }
        public HpBiosFanController FanController { get { return _fanController; } }
        public FanHealthTracker FanHealth { get { return _fanHealth; } }

        public SystemTelemetry(NvmlInterop nvml, HpBiosFanController fanController)
        {
            _nvml = nvml;
            _fanController = fanController;
            InitStaticCpuInfo();
            InitPerfCounters();
        }

        private void InitStaticCpuInfo()
        {
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Name, MaxClockSpeed FROM Win32_Processor"))
                {
                    foreach (ManagementObject obj in s.Get())
                    {
                        _cpuName = Convert.ToString(obj["Name"]).Trim();
                        object maxClk = obj["MaxClockSpeed"];
                        if (maxClk != null)
                        {
                            int mhz = Convert.ToInt32(maxClk);
                            if (mhz > 500) _cpuBaseClockMhz = mhz;
                        }
                        break;
                    }
                }
            }
            catch { }
        }

        private void InitPerfCounters()
        {
            try
            {
                _cpuUtilityCounter = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total", true);
                _cpuFreqCounter = new PerformanceCounter("Processor Information", "Processor Frequency", "_Total", true);
                _cpuPctMaxCounter = new PerformanceCounter("Processor Information", "% of Maximum Frequency", "_Total", true);
                _cpuLimitFlagsCounter = new PerformanceCounter("Processor Information", "Performance Limit Flags", "_Total", true);

                // Prime counters
                _cpuUtilityCounter.NextValue();
                _cpuFreqCounter.NextValue();
                _cpuPctMaxCounter.NextValue();
                _cpuLimitFlagsCounter.NextValue();
                _countersReady = true;
            }
            catch
            {
                _countersReady = false;
            }

            // Use lightweight PDH counters for ACPI Thermal Zones instead of WMI Win32_PerfFormattedData
            // (eliminates constant WmiPrvSE.exe wakeups and CPU spikes)
            try
            {
                PerformanceCounterCategory tzCat = new PerformanceCounterCategory("Thermal Zone Information");
                string[] zones = tzCat.GetInstanceNames();
                for (int i = 0; i < zones.Length; i++)
                {
                    ThermalZoneCounters tz = new ThermalZoneCounters();
                    try { tz.HighPrecisionTemp = new PerformanceCounter("Thermal Zone Information", "High Precision Temperature", zones[i], true); tz.HighPrecisionTemp.NextValue(); } catch { }
                    try { tz.FallbackTemp = new PerformanceCounter("Thermal Zone Information", "Temperature", zones[i], true); tz.FallbackTemp.NextValue(); } catch { }
                    try { tz.ThrottleReasons = new PerformanceCounter("Thermal Zone Information", "Throttle Reasons", zones[i], true); tz.ThrottleReasons.NextValue(); } catch { }
                    try { tz.PassiveLimit = new PerformanceCounter("Thermal Zone Information", "% Passive Limit", zones[i], true); tz.PassiveLimit.NextValue(); } catch { }
                    if (tz.HighPrecisionTemp != null || tz.FallbackTemp != null)
                    {
                        _tzCounters.Add(tz);
                    }
                }
                _tzCountersReady = _tzCounters.Count > 0;
            }
            catch
            {
                _tzCountersReady = false;
            }
        }

        public TelemetrySnapshot Poll(AppConfig cfg)
        {
            return Poll(cfg, true, true);
        }

        public TelemetrySnapshot Poll(AppConfig cfg, bool includeGpuProcesses, bool forceFanPoll)
        {
            TelemetrySnapshot snap = new TelemetrySnapshot();
            snap.Timestamp = DateTime.UtcNow;
            snap.CpuName = _cpuName;
            snap.CpuBaseClockMhz = _cpuBaseClockMhz;

            // 1. CPU Performance Counters (microsecond overhead via PDH)
            if (_countersReady)
            {
                try
                {
                    snap.CpuUtilizationPercent = Math.Min(100.0, Math.Max(0.0, _cpuUtilityCounter.NextValue()));
                    snap.CpuClockMhz = (int)Math.Round(_cpuFreqCounter.NextValue());
                    snap.CpuPercentOfMaxFreq = (int)Math.Round(_cpuPctMaxCounter.NextValue());
                    snap.CpuPerfLimitFlags = (uint)Math.Max(0, _cpuLimitFlagsCounter.NextValue());
                }
                catch
                {
                    PollCpuViaWmiFallback(snap);
                }
            }
            else
            {
                PollCpuViaWmiFallback(snap);
            }

            // 2. ACPI Thermal Zone (0.1C precision via PDH, zero WmiPrvSE wakeup)
            PollThermalZone(snap);

            // 3. HP BIOS Fan & BIOS Temp (throttled to reduce ACPI/EC mailbox interrupts; 100% read-only)
            DateTime nowUtc = DateTime.UtcNow;
            if (forceFanPoll || _cachedFan == null || (nowUtc - _lastFanPoll).TotalSeconds >= 5.0)
            {
                bool pollBiosTemp = snap.CpuTempC <= 0 || (nowUtc - _lastBiosTempPoll).TotalSeconds >= 12.0;
                _cachedFan = _fanController.Poll(pollBiosTemp);
                _lastFanPoll = nowUtc;
                if (pollBiosTemp) _lastBiosTempPoll = nowUtc;
            }
            snap.Fan = _cachedFan != null ? _cachedFan.Clone() : new FanTelemetry();

            if (snap.CpuTempC <= 0 && snap.Fan.BiosTempC > 0)
            {
                snap.CpuTempC = snap.Fan.BiosTempC;
            }
            else if (snap.Fan.BiosTempC > snap.CpuTempC && snap.Fan.BiosTempC < 115)
            {
                // Use the hotter of ACPI TZ01 and HP BIOS sensor for maximum safety
                snap.CpuTempC = snap.Fan.BiosTempC;
            }

            // 4. NVIDIA GPU via direct NVML (skip per-process enumeration during quiet idle polling)
            snap.Gpu = _nvml.Poll(includeGpuProcesses);

            // 4a. Enforce Timed Quiet Pause (fan-off) timer & thermal auto-resume even when minimized
            double gpuTempForFan = (snap.Gpu != null && snap.Gpu.Available) ? snap.Gpu.TemperatureC : 0;
            double pauseCpuLimit = Math.Min(72.0, cfg.CpuAlertTempC - 10.0);
            double pauseGpuLimit = Math.Min(66.0, cfg.GpuAlertTempC - 10.0);
            string pauseResumeMsg;
            if (_fanController.CheckTimedFanOffSafety(snap.CpuTempC, gpuTempForFan, pauseCpuLimit, pauseGpuLimit, out pauseResumeMsg))
            {
                snap.Fan.IsPauseActive = false;
                snap.Fan.IsPauseIndefinite = false;
                snap.Fan.PausedFanMask = 0;
                snap.Fan.PauseRemainingSeconds = 0;
                snap.Fan.ActiveMode = _fanController.CurrentMode;
                snap.Fan.StatusText = pauseResumeMsg;
                if (_cachedFan != null)
                {
                    _cachedFan.IsPauseActive = false;
                    _cachedFan.IsPauseIndefinite = false;
                    _cachedFan.PausedFanMask = 0;
                    _cachedFan.PauseRemainingSeconds = 0;
                    _cachedFan.ActiveMode = _fanController.CurrentMode;
                    _cachedFan.StatusText = pauseResumeMsg;
                }
            }
            else
            {
                snap.Fan.IsPauseActive = _fanController.IsPauseActive;
                snap.Fan.IsPauseIndefinite = _fanController.IsPauseIndefinite;
                snap.Fan.PausedFanMask = _fanController.PausedFanMask;
                snap.Fan.PauseRemainingSeconds = _fanController.PauseRemainingSeconds;
            }

            // 4b. Passive per-fan RPM & bearing-health tracking (never spins up either fan)
            FanUnitHealth f1Health;
            FanUnitHealth f2Health;
            _fanHealth.Update(snap.Fan, snap.CpuTempC, gpuTempForFan, cfg.BadBearingFanIndex, snap.Fan.PausedFanMask, out f1Health, out f2Health);
            snap.Fan.Fan1Health = f1Health;
            snap.Fan.Fan2Health = f2Health;

            bool f1Stalled = f1Health.State == FanHealthState.PossibleStall;
            bool f2Stalled = f2Health.State == FanHealthState.PossibleStall;
            if (f1Stalled && !_prevFan1Stalled)
            {
                ThermalLogger.Alert(string.Format("Fan 1 (CPU) reports 0 RPM under load/heat (CPU={0:0.0}C, Fan2={1} RPM) — check for bearing stall.",
                    snap.CpuTempC, snap.Fan.Fan2Rpm));
            }
            if (f2Stalled && !_prevFan2Stalled)
            {
                ThermalLogger.Alert(string.Format("Fan 2 (GPU) reports 0 RPM under load/heat (GPU={0:0.0}C, Fan1={1} RPM) — check for bearing stall.",
                    gpuTempForFan, snap.Fan.Fan1Rpm));
            }
            _prevFan1Stalled = f1Stalled;
            _prevFan2Stalled = f2Stalled;

            // 5. Thermal velocity (C/min over last ~20 seconds)
            snap.CpuTempRateCPerMin = UpdateAndComputeTempRate(snap.Timestamp, snap.CpuTempC);

            // 6. Battery (zero-WMI PowerStatus) & Disk health (every 5 minutes)
            if ((DateTime.UtcNow - _lastDiskPoll).TotalSeconds >= 300.0)
            {
                PollDiskHealth();
                _lastDiskPoll = DateTime.UtcNow;
            }
            _cachedHealth = BuildBatteryAndHealthSnapshot(snap.CpuTempC, snap.Gpu.Available ? snap.Gpu.TemperatureC : 0);
            snap.Health = _cachedHealth;

            // 7. Evaluate CPU & GPU Throttling + Overall Severity
            EvaluateThrottling(snap, cfg);

            return snap;
        }

        private void PollCpuViaWmiFallback(TelemetrySnapshot snap)
        {
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(
                    "SELECT PercentProcessorUtility, ProcessorFrequency, PercentofMaximumFrequency, PerformanceLimitFlags FROM Win32_PerfFormattedData_Counters_ProcessorInformation WHERE Name='_Total'"))
                {
                    foreach (ManagementObject obj in s.Get())
                    {
                        snap.CpuUtilizationPercent = Convert.ToDouble(obj["PercentProcessorUtility"]);
                        snap.CpuClockMhz = Convert.ToInt32(obj["ProcessorFrequency"]);
                        snap.CpuPercentOfMaxFreq = Convert.ToInt32(obj["PercentofMaximumFrequency"]);
                        snap.CpuPerfLimitFlags = Convert.ToUInt32(obj["PerformanceLimitFlags"]);
                        break;
                    }
                }
            }
            catch { }
        }

        private void PollThermalZone(TelemetrySnapshot snap)
        {
            if (_tzCountersReady)
            {
                try
                {
                    double maxTemp = -1;
                    uint combinedReasons = 0;
                    uint minPassiveLimit = 100;

                    for (int i = 0; i < _tzCounters.Count; i++)
                    {
                        ThermalZoneCounters tz = _tzCounters[i];
                        double tempC = -1;

                        if (tz.HighPrecisionTemp != null)
                        {
                            double rawHp = tz.HighPrecisionTemp.NextValue();
                            if (rawHp > 2000 && rawHp < 4500)
                            {
                                tempC = Math.Round((rawHp / 10.0) - 273.15, 1);
                            }
                        }
                        if (tempC < 0 && tz.FallbackTemp != null)
                        {
                            double raw = tz.FallbackTemp.NextValue();
                            if (raw > 200 && raw < 450)
                            {
                                tempC = Math.Round(raw - 273.15, 1);
                            }
                        }
                        if (tempC > maxTemp) maxTemp = tempC;

                        if (tz.ThrottleReasons != null)
                        {
                            combinedReasons |= (uint)Math.Max(0, tz.ThrottleReasons.NextValue());
                        }
                        if (tz.PassiveLimit != null)
                        {
                            uint plVal = (uint)Math.Max(0, tz.PassiveLimit.NextValue());
                            if (plVal > 0 && plVal < minPassiveLimit) minPassiveLimit = plVal;
                        }
                    }

                    if (maxTemp > 0)
                    {
                        snap.CpuTempC = maxTemp;
                        snap.AcpiThrottleReasons = combinedReasons;
                        snap.AcpiPassiveLimitPercent = minPassiveLimit;
                        return;
                    }
                }
                catch
                {
                    // Fall through to WMI fallback once if PDH read fails
                }
            }

            try
            {
                double maxTemp = -1;
                uint combinedReasons = 0;
                uint minPassiveLimit = 100;

                using (ManagementObjectSearcher s = new ManagementObjectSearcher(
                    "SELECT HighPrecisionTemperature, Temperature, ThrottleReasons, PercentPassiveLimit FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation"))
                {
                    foreach (ManagementObject obj in s.Get())
                    {
                        double tempC = -1;
                        object hpObj = obj["HighPrecisionTemperature"];
                        object tObj = obj["Temperature"];

                        if (hpObj != null)
                        {
                            double rawHp = Convert.ToDouble(hpObj);
                            if (rawHp > 2000 && rawHp < 4500)
                            {
                                tempC = Math.Round((rawHp / 10.0) - 273.15, 1);
                            }
                        }
                        if (tempC < 0 && tObj != null)
                        {
                            double raw = Convert.ToDouble(tObj);
                            if (raw > 200 && raw < 450)
                            {
                                tempC = Math.Round(raw - 273.15, 1);
                            }
                        }

                        if (tempC > maxTemp) maxTemp = tempC;

                        object tr = obj["ThrottleReasons"];
                        if (tr != null) combinedReasons |= Convert.ToUInt32(tr);

                        object pl = obj["PercentPassiveLimit"];
                        if (pl != null)
                        {
                            uint plVal = Convert.ToUInt32(pl);
                            if (plVal > 0 && plVal < minPassiveLimit) minPassiveLimit = plVal;
                        }
                    }
                }

                if (maxTemp > 0) snap.CpuTempC = maxTemp;
                snap.AcpiThrottleReasons = combinedReasons;
                snap.AcpiPassiveLimitPercent = minPassiveLimit;
            }
            catch { }
        }

        private double UpdateAndComputeTempRate(DateTime now, double tempC)
        {
            if (tempC <= 0) return 0;

            _cpuTempHistory.Enqueue(new KeyValuePair<DateTime, double>(now, tempC));
            while (_cpuTempHistory.Count > 2 && (now - _cpuTempHistory.Peek().Key).TotalSeconds > 20)
            {
                _cpuTempHistory.Dequeue();
            }

            if (_cpuTempHistory.Count < 2) return 0;
            KeyValuePair<DateTime, double> oldest = _cpuTempHistory.Peek();
            double elapsedMin = (now - oldest.Key).TotalSeconds / 60.0;
            if (elapsedMin < 0.08) return 0; // need at least ~5s

            return Math.Round((tempC - oldest.Value) / elapsedMin, 1);
        }

        private ComponentHealthSnapshot BuildBatteryAndHealthSnapshot(double cpuTemp, double gpuTemp)
        {
            ComponentHealthSnapshot h = new ComponentHealthSnapshot();
            try
            {
                System.Windows.Forms.PowerStatus ps = System.Windows.Forms.SystemInformation.PowerStatus;
                if (ps.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.NoSystemBattery &&
                    ps.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.Unknown)
                {
                    h.BatteryPercent = (int)Math.Round(Math.Max(0f, Math.Min(1f, ps.BatteryLifePercent)) * 100f);
                    h.IsPluggedIn = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
                    h.BatteryHeatWarning = h.IsPluggedIn && (cpuTemp >= 78 || gpuTemp >= 74);
                    h.BatterySummary = string.Format("{0}% ({1}){2}",
                        h.BatteryPercent,
                        h.IsPluggedIn ? "AC" : "BAT",
                        h.BatteryHeatWarning ? " · Hot Charge" : "");
                }
                else
                {
                    h.BatterySummary = "N/A";
                }
            }
            catch
            {
                h.BatterySummary = "Unavailable";
            }

            h.DiskHealthSummary = _cachedDiskSummary;
            h.DiskWarning = _cachedDiskWarning;
            return h;
        }

        private void PollDiskHealth()
        {
            try
            {
                List<string> disks = new List<string>();
                bool anyWarn = false;
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(
                    @"root\Microsoft\Windows\Storage",
                    "SELECT FriendlyName, HealthStatus FROM MSFT_PhysicalDisk"))
                {
                    foreach (ManagementObject obj in s.Get())
                    {
                        string name = Convert.ToString(obj["FriendlyName"]);
                        if (name.Length > 20) name = name.Substring(0, 20);
                        int health = Convert.ToInt32(obj["HealthStatus"]); // 0 = Healthy, 1 = Warning, 2 = Unhealthy
                        string statusStr = health == 0 ? "OK" : (health == 1 ? "WARN" : "CRITICAL");
                        if (health != 0) anyWarn = true;
                        disks.Add(name + ": " + statusStr);
                    }
                }
                _cachedDiskWarning = anyWarn;
                _cachedDiskSummary = disks.Count > 0 ? string.Join(" · ", disks.ToArray()) : "OK";
            }
            catch
            {
                _cachedDiskWarning = false;
                _cachedDiskSummary = "Healthy";
            }
        }

        public static void EvaluateThrottling(TelemetrySnapshot snap, AppConfig cfg)
        {
            List<string> cpuReasons = new List<string>();
            if (snap.AcpiThrottleReasons != 0)
            {
                cpuReasons.Add("ACPI Thermal Throttle (0x" + snap.AcpiThrottleReasons.ToString("X") + ")");
            }
            if (snap.AcpiPassiveLimitPercent < 100 && snap.AcpiPassiveLimitPercent > 0)
            {
                cpuReasons.Add("Passive Thermal Cap (" + snap.AcpiPassiveLimitPercent + "%)");
            }
            if (snap.CpuTempC >= cfg.CpuAlertTempC)
            {
                cpuReasons.Add(string.Format("High CPU Temp ({0:0.0}C >= {1:0.0}C)", snap.CpuTempC, cfg.CpuAlertTempC));
            }
            // Load-vs-Clock thermal droop heuristic (only when hot + under load, avoids false positives at idle or user power cap)
            if (snap.CpuUtilizationPercent >= 55 &&
                snap.CpuTempC >= 75.0 &&
                snap.CpuBaseClockMhz > 0 &&
                snap.CpuClockMhz > 0 &&
                snap.CpuClockMhz < (int)(snap.CpuBaseClockMhz * 0.80) &&
                cfg.CpuMaxStatePercent >= 90)
            {
                cpuReasons.Add(string.Format("Clock Droop Under Load ({0} MHz @ {1:0.0}C)", snap.CpuClockMhz, snap.CpuTempC));
            }

            // IMPORTANT: Windows PerformanceLimitFlags=0x1 is routinely raised by OS power caps
            // (e.g. PROCTHROTTLEMAX < 100%, Turbo OFF, Battery Saver, PL1) even at 40C idle!
            // Never treat it as thermal throttling unless temperature is actually approaching the alert threshold.
            snap.CpuHasPowerOrOsLimit = false;
            snap.CpuLimitNote = "None";
            if (snap.CpuPerfLimitFlags != 0)
            {
                bool userPowerCapActive = cfg.CpuMaxStatePercent < 100 || cfg.DisableCpuTurboBoost;
                bool tempIsHot = snap.CpuTempC >= cfg.CpuAlertTempC - 6.0;
                bool thermalBitSet = (snap.CpuPerfLimitFlags & 0x2u) != 0;

                if (tempIsHot && (thermalBitSet || (snap.CpuUtilizationPercent >= 45.0 && !userPowerCapActive)))
                {
                    cpuReasons.Add("CPU Perf Limit (0x" + snap.CpuPerfLimitFlags.ToString("X") + " @ " + snap.CpuTempC.ToString("0.0") + "C)");
                }
                else
                {
                    snap.CpuHasPowerOrOsLimit = true;
                    snap.CpuLimitNote = userPowerCapActive
                        ? string.Format("Power Cap ({0}%)", cfg.CpuMaxStatePercent)
                        : string.Format("OS/Power Limit (0x{0:X})", snap.CpuPerfLimitFlags);
                }
            }

            snap.CpuIsThrottling = cpuReasons.Count > 0;
            snap.CpuThrottleReason = cpuReasons.Count > 0 ? string.Join(" + ", cpuReasons.ToArray()) : "None";

            // GPU Throttling
            List<string> gpuReasons = new List<string>();
            if (snap.Gpu != null && snap.Gpu.Available)
            {
                if (snap.Gpu.IsThermalThrottling)
                {
                    gpuReasons.Add(snap.Gpu.ThrottleSummary);
                }
                else if (snap.Gpu.IsHwSlowdown && snap.Gpu.TemperatureC >= cfg.GpuAlertTempC - 6.0)
                {
                    gpuReasons.Add("HW Slowdown @ " + snap.Gpu.TemperatureC.ToString("0.0") + "C");
                }

                if (snap.Gpu.TemperatureC >= cfg.GpuAlertTempC)
                {
                    gpuReasons.Add(string.Format("High GPU Temp ({0:0.0}C >= {1:0.0}C)", snap.Gpu.TemperatureC, cfg.GpuAlertTempC));
                }
            }
            snap.GpuIsThrottling = gpuReasons.Count > 0;
            snap.GpuThrottleReason = gpuReasons.Count > 0 ? string.Join(" + ", gpuReasons.ToArray()) : "None";

            // Rapid heat spike detection
            snap.RapidTempSpike = snap.CpuTempC >= 72.0 && snap.CpuTempRateCPerMin >= cfg.SpikeRateAlertCPerMin;

            // Overall severity
            bool isCritical = snap.CpuTempC >= cfg.CpuCriticalTempC ||
                              (snap.Gpu != null && snap.Gpu.Available && snap.Gpu.TemperatureC >= cfg.GpuCriticalTempC);

            if (isCritical)
            {
                snap.OverallSeverity = ThermalSeverity.Critical;
                snap.AlertHeadline = string.Format("Critical Heat · CPU {0:0.0}° | GPU {1:0.0}°",
                    snap.CpuTempC, snap.Gpu != null && snap.Gpu.Available ? snap.Gpu.TemperatureC : 0);
            }
            else if (snap.CpuIsThrottling || snap.GpuIsThrottling)
            {
                snap.OverallSeverity = ThermalSeverity.Throttling;
                if (snap.CpuIsThrottling && snap.GpuIsThrottling)
                    snap.AlertHeadline = "CPU & GPU Thermal Throttling";
                else if (snap.CpuIsThrottling)
                    snap.AlertHeadline = "CPU Throttling: " + snap.CpuThrottleReason;
                else
                    snap.AlertHeadline = "GPU Throttling: " + snap.GpuThrottleReason;
            }
            else if (snap.RapidTempSpike ||
                     snap.CpuTempC >= cfg.CpuAlertTempC - 8.0 ||
                     (snap.Gpu != null && snap.Gpu.Available && snap.Gpu.TemperatureC >= cfg.GpuAlertTempC - 8.0))
            {
                snap.OverallSeverity = ThermalSeverity.Elevated;
                snap.AlertHeadline = snap.RapidTempSpike
                    ? string.Format("Temp Spike (+{0:0.0}°/min)", snap.CpuTempRateCPerMin)
                    : "Elevated Temperature";
            }
            else
            {
                snap.OverallSeverity = ThermalSeverity.Safe;
                snap.AlertHeadline = "Cool & Protected";
            }
        }

        public void Dispose()
        {
            try { if (_cpuUtilityCounter != null) _cpuUtilityCounter.Dispose(); } catch { }
            try { if (_cpuFreqCounter != null) _cpuFreqCounter.Dispose(); } catch { }
            try { if (_cpuPctMaxCounter != null) _cpuPctMaxCounter.Dispose(); } catch { }
            try { if (_cpuLimitFlagsCounter != null) _cpuLimitFlagsCounter.Dispose(); } catch { }
            for (int i = 0; i < _tzCounters.Count; i++)
            {
                ThermalZoneCounters tz = _tzCounters[i];
                try { if (tz.HighPrecisionTemp != null) tz.HighPrecisionTemp.Dispose(); } catch { }
                try { if (tz.FallbackTemp != null) tz.FallbackTemp.Dispose(); } catch { }
                try { if (tz.ThrottleReasons != null) tz.ThrottleReasons.Dispose(); } catch { }
                try { if (tz.PassiveLimit != null) tz.PassiveLimit.Dispose(); } catch { }
            }
            _tzCounters.Clear();
        }
    }
}
