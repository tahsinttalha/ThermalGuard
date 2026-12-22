using System;
using System.Collections.Generic;
using ThermalGuard.Config;
using ThermalGuard.Hardware;
using ThermalGuard.Logging;

namespace ThermalGuard.Monitoring
{
    public class ProtectionTickResult
    {
        public TelemetrySnapshot Telemetry { get; set; }
        public List<ProcessCulprit> TopCulprits { get; set; }
        public bool ShouldNotifyThrottle { get; set; }
        public bool ShouldOfferEmergencySleep { get; set; }
        public string SafetyActionTaken { get; set; }

        public ProtectionTickResult()
        {
            TopCulprits = new List<ProcessCulprit>();
            SafetyActionTaken = "";
        }
    }

    /// <summary>
    /// Coordinates telemetry polling, culprit attribution, throttling alert cooldowns,
    /// automatic thermal failsafe fan release, and emergency sleep guard.
    /// </summary>
    public class ThermalProtectionEngine
    {
        private readonly SystemTelemetry _telemetry;
        private readonly ProcessCulpritAnalyzer _culprits;
        private readonly PowerSafetyController _powerSafety;
        private readonly AppConfig _config;

        private DateTime _snoozedUntil = DateTime.MinValue;
        private DateTime _lastAlertUtc = DateTime.MinValue;
        private bool _failsafeActive;
        private bool _wasAlerting;
        private int _consecutiveThrottleTicks;
        private DateTime _emergencyHeatStartUtc = DateTime.MinValue;

        public bool IsFailsafeActive { get { return _failsafeActive; } }
        public DateTime SnoozedUntilUtc { get { return _snoozedUntil; } }
        public bool IsSnoozed { get { return DateTime.UtcNow < _snoozedUntil; } }

        public ThermalProtectionEngine(
            SystemTelemetry telemetry,
            ProcessCulpritAnalyzer culprits,
            PowerSafetyController powerSafety,
            AppConfig config)
        {
            _telemetry = telemetry;
            _culprits = culprits;
            _powerSafety = powerSafety;
            _config = config;
        }

        public void SnoozeAlerts(TimeSpan duration)
        {
            _snoozedUntil = DateTime.UtcNow.Add(duration);
            ThermalLogger.Info("Alerts snoozed for " + (int)duration.TotalMinutes + " minute(s).");
        }

        public void ClearSnooze()
        {
            _snoozedUntil = DateTime.MinValue;
        }

        public ProtectionTickResult Tick()
        {
            return Tick(true, false, false, false);
        }

        public ProtectionTickResult Tick(bool scanProcesses, bool refreshGpuCounters, bool forceFanPoll, bool includeWindowTitles)
        {
            // Light poll first: skip expensive per-process & NVML process enumeration unless requested
            bool wantGpuProcs = scanProcesses && refreshGpuCounters;
            TelemetrySnapshot snap = _telemetry.Poll(_config, wantGpuProcs, forceFanPoll);

            bool hotOrThrottling = snap.AnyThrottling || snap.OverallSeverity >= ThermalSeverity.Elevated;
            List<ProcessCulprit> top = null;

            if (scanProcesses || hotOrThrottling)
            {
                // If heat/throttling just spiked and we didn't fetch NVML procs yet, grab them once for attribution
                if (hotOrThrottling && !wantGpuProcs && _telemetry.Nvml != null && _telemetry.Nvml.IsAvailable)
                {
                    snap.Gpu = _telemetry.Nvml.Poll(true);
                }

                bool shouldRefreshGpuCounters = refreshGpuCounters || snap.AnyThrottling || snap.OverallSeverity == ThermalSeverity.Critical;
                top = _culprits.SampleTopCulprits(
                    snap.Gpu != null ? snap.Gpu.RunningProcesses : null,
                    15,
                    shouldRefreshGpuCounters,
                    includeWindowTitles);
            }

            return EvaluateSafetyState(snap, top);
        }

        /// <summary>
        /// Pure state-machine evaluation separated so unit tests can verify failsafe,
        /// throttling alerts, hysteresis, and emergency sleep logic deterministically.
        /// </summary>
        public ProtectionTickResult EvaluateSafetyState(TelemetrySnapshot snap, List<ProcessCulprit> top)
        {
            ProtectionTickResult res = new ProtectionTickResult();
            res.Telemetry = snap;
            res.TopCulprits = top ?? new List<ProcessCulprit>();

            DateTime now = DateTime.UtcNow;
            double gpuTemp = (snap.Gpu != null && snap.Gpu.Available) ? snap.Gpu.TemperatureC : 0;

            // 2. Debounced, Edge-Triggered Thermal Notification Logic
            // Critical heat alerts immediately; standard throttling requires 2 consecutive ticks to avoid transient blips.
            double gpuAlert = _config.GpuAlertTempC;
            bool isCritical = snap.OverallSeverity == ThermalSeverity.Critical;
            if (snap.AnyThrottling || isCritical)
            {
                _consecutiveThrottleTicks++;
            }
            else
            {
                _consecutiveThrottleTicks = 0;
                // Hysteresis reset: require cooling 5C below alert thresholds before re-arming edge trigger
                if (snap.CpuTempC < _config.CpuAlertTempC - 5.0 && (gpuTemp <= 0 || gpuTemp < gpuAlert - 5.0))
                {
                    _wasAlerting = false;
                }
            }

            // 1. Critical Thermal Failsafe: Release Minimum Fan hold so hardware NEVER cooks
            bool hitCritical = snap.CpuTempC >= _config.CpuCriticalTempC ||
                               (gpuTemp > 0 && gpuTemp >= _config.GpuCriticalTempC);

            if (hitCritical && !_failsafeActive)
            {
                _failsafeActive = true;
                bool needsFanRelease = _config.EnableAutoFailsafeFanRelease &&
                    (_telemetry.FanController.CurrentMode == FanControlMode.MinimumBearingSaver ||
                     _telemetry.FanController.CurrentMode == FanControlMode.CustomLowRpm ||
                     _telemetry.FanController.CurrentMode == FanControlMode.QuietProfile);

                res.SafetyActionTaken = _powerSafety.EngageEmergencyThrottleProtection(_config, needsFanRelease);
            }
            else if (_failsafeActive)
            {
                // Hysteresis: wait until temps cool by at least 10C below critical before clearing failsafe
                bool cooledDown = snap.CpuTempC <= (_config.CpuCriticalTempC - 10.0) &&
                                  (gpuTemp <= 0 || gpuTemp <= (_config.GpuCriticalTempC - 10.0));
                if (cooledDown)
                {
                    _failsafeActive = false;
                    _powerSafety.ClearEmergencyFlag();
                    string fm;
                    _telemetry.FanController.SetMode(_config.DesiredFanMode, _config.CustomFan1LevelHundredsRpm, _config.CustomFan2LevelHundredsRpm, out fm);
                    res.SafetyActionTaken = "Temps cooled safely - restored preferred fan mode (" + _config.DesiredFanMode + ").";
                    ThermalLogger.Info(res.SafetyActionTaken);
                }
            }
            else if (snap.AnyThrottling && !_powerSafety.EmergencyProtectionEngaged &&
                     _consecutiveThrottleTicks >= 2 &&
                     (_config.EnableAutoCpuCapOnThrottle || _config.EnableAutoGpuCoolOnThrottle))
            {
                // Only engage auto-protection after sustained real thermal throttling (2 consecutive ticks),
                // never on a single transient spike or cool power-limit flag.
                res.SafetyActionTaken = _powerSafety.EngageEmergencyThrottleProtection(_config, false);
            }

            bool confirmedAlert = isCritical || (_consecutiveThrottleTicks >= 2);
            if (confirmedAlert)
            {
                bool notSnoozed = now >= _snoozedUntil;
                double cooldownSec = Math.Max(60, _config.AlertCooldownSeconds);
                bool enteringAlert = !_wasAlerting;
                bool cooldownPassed = (now - _lastAlertUtc).TotalSeconds >= cooldownSec;

                if (notSnoozed && (enteringAlert || cooldownPassed))
                {
                    _wasAlerting = true;
                    _lastAlertUtc = now;
                    res.ShouldNotifyThrottle = true;

                    string culpritName = res.TopCulprits.Count > 0
                        ? string.Format("{0} (CPU {1:0.0}%, GPU {2:0.0}%)",
                            res.TopCulprits[0].Name, res.TopCulprits[0].CpuPercent, res.TopCulprits[0].GpuPercent)
                        : "Unknown";

                    ThermalLogger.Alert(string.Format("{0} | CPU={1:0.0}C GPU={2:0.0}C | Top Culprit: {3}",
                        snap.AlertHeadline, snap.CpuTempC, gpuTemp, culpritName));
                }
            }

            // 3. Optional Emergency Sleep Guard (sustained extreme heat >= 10s)
            if (_config.EnableEmergencySleepGuard)
            {
                bool extremeHeat = snap.CpuTempC >= _config.EmergencySleepCpuTempC ||
                                   (gpuTemp > 0 && gpuTemp >= _config.EmergencySleepGpuTempC);
                if (extremeHeat)
                {
                    if (_emergencyHeatStartUtc == DateTime.MinValue)
                    {
                        _emergencyHeatStartUtc = now;
                    }
                    else if ((now - _emergencyHeatStartUtc).TotalSeconds >= 10.0)
                    {
                        res.ShouldOfferEmergencySleep = true;
                        _emergencyHeatStartUtc = now; // reset so it doesn't spam
                    }
                }
                else
                {
                    _emergencyHeatStartUtc = DateTime.MinValue;
                }
            }
            else
            {
                _emergencyHeatStartUtc = DateTime.MinValue;
            }

            return res;
        }
    }
}
