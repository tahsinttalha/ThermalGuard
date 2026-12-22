using System;
using System.Runtime.InteropServices;
using ThermalGuard.Config;
using ThermalGuard.Logging;
using ThermalGuard.Native;

namespace ThermalGuard.Hardware
{
    /// <summary>
    /// Native Windows Power & Hardware Safety Controller using powrprof.dll P/Invoke.
    /// Zero subprocess spawning overhead. Snapshots original values so everything
    /// can be cleanly restored to stock defaults at any time.
    /// </summary>
    public class PowerSafetyController
    {
        private static readonly Guid GUID_SUB_PROCESSOR = new Guid("54533251-82be-4824-96c1-47b60b740d00");
        private static readonly Guid GUID_PROCTHROTTLEMAX = new Guid("bc5038f7-23e0-4960-96da-33abaf5935ec");
        private static readonly Guid GUID_PERFBOOSTMODE = new Guid("be337238-0d82-4146-a960-4f3749d470c7");
        private static readonly Guid GUID_PROCFREQMAX = new Guid("75b0ae3f-bce0-45a7-8c89-c9611c25e100");

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetActiveScheme(IntPtr UserRootPowerKey, out IntPtr ActivePolicyGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerSetActiveScheme(IntPtr UserRootPowerKey, ref Guid SchemeGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadACValueIndex(
            IntPtr RootPowerKey,
            ref Guid SchemeGuid,
            ref Guid SubGroupOfPowerSettingsGuid,
            ref Guid PowerSettingGuid,
            out uint AcValueIndex);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadDCValueIndex(
            IntPtr RootPowerKey,
            ref Guid SchemeGuid,
            ref Guid SubGroupOfPowerSettingsGuid,
            ref Guid PowerSettingGuid,
            out uint DcValueIndex);

        [DllImport("powrprof.dll")]
        private static extern uint PowerWriteACValueIndex(
            IntPtr RootPowerKey,
            ref Guid SchemeGuid,
            ref Guid SubGroupOfPowerSettingsGuid,
            ref Guid PowerSettingGuid,
            uint AcValueIndex);

        [DllImport("powrprof.dll")]
        private static extern uint PowerWriteDCValueIndex(
            IntPtr RootPowerKey,
            ref Guid SchemeGuid,
            ref Guid SubGroupOfPowerSettingsGuid,
            ref Guid PowerSettingGuid,
            uint DcValueIndex);

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        private readonly NvmlInterop _nvml;
        private readonly HpBiosFanController _fanController;

        private bool _stockCaptured;
        private uint _stockBoostAc = 2;
        private uint _stockBoostDc = 2;
        private uint _stockMaxStateAc = 100;
        private uint _stockMaxStateDc = 100;
        private uint _stockMaxFreqAc = 0;
        private uint _stockMaxFreqDc = 0;

        public uint CurrentCpuMaxStateAc { get; private set; }
        public uint CurrentBoostModeAc { get; private set; }
        public int CurrentGpuClockCapMhz { get; private set; }
        public bool EmergencyProtectionEngaged { get; private set; }

        public PowerSafetyController(NvmlInterop nvml, HpBiosFanController fanController)
        {
            _nvml = nvml;
            _fanController = fanController;
            CaptureStockSettings();
        }

        private bool GetActiveScheme(out Guid scheme)
        {
            scheme = Guid.Empty;
            IntPtr ptr = IntPtr.Zero;
            try
            {
                if (PowerGetActiveScheme(IntPtr.Zero, out ptr) == 0 && ptr != IntPtr.Zero)
                {
                    scheme = (Guid)Marshal.PtrToStructure(ptr, typeof(Guid));
                    return true;
                }
            }
            catch { }
            finally
            {
                if (ptr != IntPtr.Zero) LocalFree(ptr);
            }
            return false;
        }

        public void CaptureStockSettings()
        {
            Guid scheme;
            if (!GetActiveScheme(out scheme)) return;

            Guid sub = GUID_SUB_PROCESSOR;
            Guid boost = GUID_PERFBOOSTMODE;
            Guid maxState = GUID_PROCTHROTTLEMAX;
            Guid maxFreq = GUID_PROCFREQMAX;

            uint val;
            if (PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, out val) == 0)
            {
                _stockBoostAc = val;
                CurrentBoostModeAc = val;
            }
            if (PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, out val) == 0)
            {
                _stockBoostDc = val;
            }
            if (PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref maxState, out val) == 0)
            {
                _stockMaxStateAc = val;
                CurrentCpuMaxStateAc = val;
            }
            if (PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref maxState, out val) == 0)
            {
                _stockMaxStateDc = val;
            }
            if (PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref maxFreq, out val) == 0)
            {
                _stockMaxFreqAc = val;
            }
            if (PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref maxFreq, out val) == 0)
            {
                _stockMaxFreqDc = val;
            }

            _stockCaptured = true;
        }

        public bool SetCpuTurboBoostDisabled(bool disable, out string message)
        {
            Guid scheme;
            if (!GetActiveScheme(out scheme))
            {
                message = "Could not query active Windows power scheme.";
                return false;
            }

            Guid sub = GUID_SUB_PROCESSOR;
            Guid boost = GUID_PERFBOOSTMODE;
            uint targetAc = disable ? 0u : (_stockBoostAc == 0 ? 2u : _stockBoostAc);
            uint targetDc = disable ? 0u : (_stockBoostDc == 0 ? 2u : _stockBoostDc);

            uint r1 = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, targetAc);
            uint r2 = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, targetDc);
            uint r3 = PowerSetActiveScheme(IntPtr.Zero, ref scheme);

            if (r1 == 0 && r2 == 0 && r3 == 0)
            {
                CurrentBoostModeAc = targetAc;
                message = disable
                    ? "Intel Turbo Boost DISABLED (cuts CPU heat by ~50-65%)."
                    : "Intel Turbo Boost restored to stock.";
                ThermalLogger.Info(message);
                return true;
            }

            message = string.Format("Turbo Boost toggle failed (rc={0}/{1}/{2}).", r1, r2, r3);
            return false;
        }

        public bool SetCpuMaxState(int percent, out string message)
        {
            percent = Math.Max(30, Math.Min(100, percent));
            Guid scheme;
            if (!GetActiveScheme(out scheme))
            {
                message = "Could not query active Windows power scheme.";
                return false;
            }

            Guid sub = GUID_SUB_PROCESSOR;
            Guid maxState = GUID_PROCTHROTTLEMAX;
            uint val = (uint)percent;

            uint r1 = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref maxState, val);
            uint r2 = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref maxState, val);
            uint r3 = PowerSetActiveScheme(IntPtr.Zero, ref scheme);

            if (r1 == 0 && r2 == 0 && r3 == 0)
            {
                CurrentCpuMaxStateAc = val;
                message = string.Format("Max CPU State capped to {0}%.", percent);
                ThermalLogger.Info(message);
                return true;
            }

            message = string.Format("CPU Max State change failed (rc={0}/{1}/{2}).", r1, r2, r3);
            return false;
        }

        public bool SetGpuClockCap(int maxClockMhz, out string message)
        {
            if (_nvml == null || !_nvml.IsAvailable)
            {
                message = "NVIDIA NVML unavailable.";
                return false;
            }

            bool ok = _nvml.SetMaxClockCap((uint)Math.Max(0, maxClockMhz), out message);
            if (ok)
            {
                CurrentGpuClockCapMhz = maxClockMhz;
                ThermalLogger.Info(message);
            }
            return ok;
        }

        /// <summary>
        /// One-click Bearing Saver Preset: minimizes fan load while actively keeping
        /// CPU & GPU heat low so bearings last and components stay safe.
        /// </summary>
        public string ApplyBearingSaverPreset(AppConfig cfg)
        {
            cfg.DisableCpuTurboBoost = true;
            cfg.CpuMaxStatePercent = 85;
            cfg.GpuClockCapMhz = 1050;
            cfg.DesiredFanMode = FanControlMode.MinimumBearingSaver;
            cfg.EnableAutoFailsafeFanRelease = true;
            cfg.EnableAutoCpuCapOnThrottle = true;
            cfg.Save();

            string m1, m2, m3, m4;
            SetCpuTurboBoostDisabled(true, out m1);
            SetCpuMaxState(85, out m2);
            SetGpuClockCap(1050, out m3);
            _fanController.SetMode(FanControlMode.MinimumBearingSaver, cfg.CustomFanLevelHundredsRpm, out m4);

            string summary = "Bearing Saver Preset Activated: Turbo OFF | CPU 85% | GPU 1050 MHz cap | Fan Min + Thermal Failsafe ON.";
            ThermalLogger.Info(summary);
            return summary;
        }

        public string EngageEmergencyThrottleProtection(AppConfig cfg, bool releaseFanFailsafe)
        {
            string m1, m2, m3;
            System.Collections.Generic.List<string> actions = new System.Collections.Generic.List<string>();

            if (cfg.EnableAutoCpuCapOnThrottle)
            {
                int targetPct = Math.Min(cfg.CpuMaxStatePercent, 65);
                bool changed = false;
                if (CurrentBoostModeAc != 0)
                {
                    SetCpuTurboBoostDisabled(true, out m1);
                    changed = true;
                }
                if (CurrentCpuMaxStateAc > (uint)targetPct)
                {
                    SetCpuMaxState(targetPct, out m2);
                    changed = true;
                }
                actions.Add(changed ? "CPU capped to " + targetPct + "% (Turbo OFF)" : "CPU already capped (" + CurrentCpuMaxStateAc + "%)");
            }
            if (cfg.EnableAutoGpuCoolOnThrottle && _nvml != null && _nvml.IsAvailable)
            {
                if (CurrentGpuClockCapMhz <= 0 || CurrentGpuClockCapMhz > 900)
                {
                    if (SetGpuClockCap(900, out m3))
                    {
                        actions.Add("GPU capped to 900 MHz");
                    }
                }
                else
                {
                    actions.Add("GPU already capped (" + CurrentGpuClockCapMhz + " MHz)");
                }
            }
            if (releaseFanFailsafe && cfg.EnableAutoFailsafeFanRelease)
            {
                string fm;
                _fanController.SetMode(FanControlMode.EmergencyFailsafe, 0, out fm);
                actions.Add("Fan Failsafe released to BIOS cooling");
            }

            EmergencyProtectionEngaged = true;
            string note = actions.Count > 0
                ? "AUTO-PROTECTION ENGAGED: " + string.Join(", ", actions.ToArray()) + "!"
                : "THERMAL FAILSAFE ARMED (monitoring critical heat).";
            ThermalLogger.Alert(note);
            return note;
        }

        public void ClearEmergencyFlag()
        {
            EmergencyProtectionEngaged = false;
        }

        public string RestoreStockDefaults(AppConfig cfg)
        {
            Guid scheme;
            if (_stockCaptured && GetActiveScheme(out scheme))
            {
                Guid sub = GUID_SUB_PROCESSOR;
                Guid boost = GUID_PERFBOOSTMODE;
                Guid maxState = GUID_PROCTHROTTLEMAX;
                Guid maxFreq = GUID_PROCFREQMAX;

                // Always restore true stock defaults (100% CPU, Turbo enabled) even if
                // the app previously started while a cap (e.g., 65%) was left active.
                uint restoreBoostAc = _stockBoostAc == 0 ? 2u : _stockBoostAc;
                uint restoreBoostDc = _stockBoostDc == 0 ? 2u : _stockBoostDc;

                PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, restoreBoostAc);
                PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, restoreBoostDc);
                PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref maxState, 100u);
                PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref maxState, 100u);
                PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref maxFreq, _stockMaxFreqAc);
                PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref maxFreq, _stockMaxFreqDc);
                PowerSetActiveScheme(IntPtr.Zero, ref scheme);

                CurrentBoostModeAc = restoreBoostAc;
                CurrentCpuMaxStateAc = 100u;
            }

            string gm;
            SetGpuClockCap(0, out gm);

            string fm;
            _fanController.SetMode(FanControlMode.BiosAuto, 0, out fm);

            cfg.DisableCpuTurboBoost = false;
            cfg.CpuMaxStatePercent = 100;
            cfg.GpuClockCapMhz = 0;
            cfg.DesiredFanMode = FanControlMode.BiosAuto;
            cfg.Save();

            EmergencyProtectionEngaged = false;
            string msg = "All power, GPU clock, and HP BIOS fan settings restored to stock defaults.";
            ThermalLogger.Info(msg);
            return msg;
        }

        public static bool TriggerSafeSleep()
        {
            ThermalLogger.Alert("Triggering Emergency Safe Sleep to prevent thermal hardware damage!");
            return SetSuspendState(false, false, false);
        }
    }
}
