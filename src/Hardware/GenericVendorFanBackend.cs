using System;
using System.Collections.Generic;
using System.Management;
using System.Text;
using ThermalGuard.Config;

namespace ThermalGuard.Hardware
{
    /// <summary>
    /// Safe, read-only vendor backend for ASUS, Lenovo, Dell, Acer, MSI, and generic Windows PCs.
    /// Never sends blind/unverified EC writes to unknown boards. Detects available vendor WMI
    /// interfaces read-only for diagnostics & community hardware-profile submissions while keeping
    /// 100% of ThermalGuard's throttling protection, power/Turbo caps, GPU caps, and process controls active.
    /// </summary>
    public sealed class GenericVendorFanBackend : IFanBackend
    {
        private readonly SystemHardwareIdentity _identity;
        private readonly List<string> _detectedInterfaces = new List<string>();
        private FanControlMode _currentMode = FanControlMode.BiosAuto;
        private string _lastStatus;
        private string _diagSummary;

        public LaptopVendor Vendor { get { return _identity.Vendor; } }
        public string VendorDisplayName { get { return SystemHardwareIdentity.VendorDisplayName(_identity.Vendor); } }
        public string BackendName { get { return VendorDisplayName + " Safe Mode"; } }
        public bool IsDirectFanControlSupported { get { return false; } }

        public bool IsWmiAvailable { get { return false; } }
        public bool IsAccessDenied { get { return false; } }
        public bool ManualWriteSupported { get { return false; } }
        public string BoardProduct { get { return _identity.BoardProduct; } }
        public string SystemModel { get { return string.IsNullOrEmpty(_identity.Model) ? VendorDisplayName : _identity.Model; } }
        public FanControlMode CurrentMode { get { return _currentMode; } }
        public string LastStatus { get { return _lastStatus; } }
        public uint LastReturnCode { get { return 0; } }
        public int TableMinRpm { get { return -1; } }
        public int TableMaxRpm { get { return -1; } }
        public int EffectiveMinManualRpm { get { return 1200; } }
        public int EffectiveMaxManualRpm { get { return 4500; } }
        public string RawTableHex { get { return ""; } }
        public string ManualVerifyNote { get { return ""; } }
        public string DiagnosticSummary { get { return _diagSummary; } }

        public bool IsPauseActive { get { return false; } }
        public bool IsPauseIndefinite { get { return false; } }
        public int PausedFanMask { get { return 0; } }
        public int PauseRemainingSeconds { get { return 0; } }

        public GenericVendorFanBackend(SystemHardwareIdentity identity)
        {
            _identity = identity ?? new SystemHardwareIdentity();
            ProbeVendorWmiReadOnly();
        }

        public static string[] GetProbeTargetsForVendor(LaptopVendor vendor)
        {
            switch (vendor)
            {
                case LaptopVendor.Asus:
                    return new string[]
                    {
                        @"root\wmi:AsusAtkWmi_WMNB",
                        @"root\wmi:ASUSHW",
                        @"root\wmi:AsusWMI"
                    };
                case LaptopVendor.Lenovo:
                    return new string[]
                    {
                        @"root\wmi:LENOVO_GAMEZONE_DATA",
                        @"root\wmi:LENOVO_WMI_METHOD",
                        @"root\wmi:LENOVO_FAN_TEST_DATA",
                        @"root\wmi:LENOVO_OTHER_METHOD"
                    };
                case LaptopVendor.Dell:
                    return new string[]
                    {
                        @"root\dcim\sysman:DCIM_BIOSService",
                        @"root\dcim\sysman:DCIM_ThermalInformation",
                        @"root\wmi:DellBios",
                        @"root\wmi:AWCCWmiMethodFunction"
                    };
                case LaptopVendor.Acer:
                    return new string[]
                    {
                        @"root\wmi:WMID_Acer",
                        @"root\wmi:AcerGamingWMI",
                        @"root\wmi:Acer_WMI",
                        @"root\wmi:WSAT_BiosData"
                    };
                case LaptopVendor.MSI:
                    return new string[]
                    {
                        @"root\wmi:MSI_ACPI",
                        @"root\wmi:MSI_System"
                    };
                default:
                    return new string[]
                    {
                        @"root\wmi:MSAcpi_ThermalZoneTemperature"
                    };
            }
        }

        private void ProbeVendorWmiReadOnly()
        {
            _detectedInterfaces.Clear();
            string[] targets = GetProbeTargetsForVendor(_identity.Vendor);
            for (int i = 0; i < targets.Length; i++)
            {
                string[] parts = targets[i].Split(':');
                if (parts.Length != 2) continue;
                if (WmiClassExists(parts[0], parts[1]))
                {
                    _detectedInterfaces.Add(targets[i]);
                }
            }

            if (_detectedInterfaces.Count > 0)
            {
                _diagSummary = string.Format("{0} ({1}) — detected {2} read-only WMI interface(s): {3}.",
                    VendorDisplayName, _identity.BoardProduct, _detectedInterfaces.Count, string.Join(", ", _detectedInterfaces.ToArray()));
                _lastStatus = string.Format(
                    "{0} detected ({1}) · Heat caps & throttling shield active. Direct fan writes are kept read-only until verified for this board.",
                    VendorDisplayName, _identity.BoardProduct);
            }
            else
            {
                _diagSummary = string.Format("{0} ({1}) — no vendor fan WMI interface detected yet; running universal Windows protection.",
                    VendorDisplayName, _identity.BoardProduct);
                _lastStatus = string.Format(
                    "{0} Safe Mode · CPU/GPU heat caps, Turbo Boost control, throttling alerts, and culprit throttling are fully active.",
                    VendorDisplayName);
            }
        }

        private static bool WmiClassExists(string scopePath, string className)
        {
            try
            {
                ManagementScope scope = new ManagementScope(scopePath);
                scope.Connect();
                using (ManagementClass cls = new ManagementClass(scope, new ManagementPath(className), null))
                {
                    cls.Get();
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public string RunDiagnosticProbe()
        {
            ProbeVendorWmiReadOnly();
            StringBuilder sb = new StringBuilder();
            sb.AppendFormat("Vendor: {0} ({1})", VendorDisplayName, _identity.Manufacturer);
            sb.AppendLine();
            sb.AppendFormat("Model: {0}", SystemModel);
            sb.AppendLine();
            sb.AppendFormat("Board: {0}", BoardProduct);
            sb.AppendLine();
            sb.AppendFormat("Backend: {0} (read-only safety mode)", BackendName);
            sb.AppendLine();
            sb.AppendFormat("Detected WMI Interfaces: {0}",
                _detectedInterfaces.Count > 0 ? string.Join(", ", _detectedInterfaces.ToArray()) : "None");
            sb.AppendLine();
            sb.AppendLine("ThermalGuard Protection: Active (ACPI thermal zones, NVML GPU, Turbo/CPU/GPU caps, E-core soft-throttle).");
            sb.AppendLine("Share this probe on GitHub Issues to help add verified fan control for your board!");
            string report = sb.ToString().Trim();
            _diagSummary = report.Replace(Environment.NewLine, " | ");
            return report;
        }

        public FanTelemetry Poll()
        {
            return Poll(false);
        }

        public FanTelemetry Poll(bool pollBiosTemp)
        {
            FanTelemetry t = new FanTelemetry();
            t.WmiSupported = false;
            t.HasControlAccess = false;
            t.ManualWriteSupported = false;
            t.ReadSucceeded = false;
            t.ReadTimestampUtc = DateTime.UtcNow;
            t.Fan1Rpm = -1;
            t.Fan2Rpm = -1;
            t.FanCount = 0;
            t.ActiveMode = _currentMode;
            t.StatusText = _lastStatus;
            return t;
        }

        public bool SetMode(FanControlMode mode, int customLevelHundredsRpm, out string message)
        {
            return SetMode(mode, customLevelHundredsRpm, customLevelHundredsRpm, out message);
        }

        public bool SetMode(FanControlMode mode, int fan1LevelHundredsRpm, int fan2LevelHundredsRpm, out string message)
        {
            _currentMode = mode;
            message = string.Format(
                "{0} Safe Mode: direct BIOS fan write is not yet verified for board {1}. CPU/GPU heat caps and throttling protection remain fully active.",
                VendorDisplayName, BoardProduct);
            _lastStatus = message;
            return false;
        }

        public bool StartTimedFanOff(
            bool offFan1,
            bool offFan2,
            int durationSeconds,
            double cpuTempC,
            double gpuTempC,
            double cpuResumeLimitC,
            double gpuResumeLimitC,
            out string message)
        {
            message = string.Format(
                "Quiet Pause (fan-off) is disabled on {0} ({1}) for safety until this board is verified. Use Turbo OFF + CPU/GPU caps to keep fans quiet.",
                VendorDisplayName, BoardProduct);
            _lastStatus = message;
            return false;
        }

        public bool CheckTimedFanOffSafety(
            double cpuTempC,
            double gpuTempC,
            double cpuResumeLimitC,
            double gpuResumeLimitC,
            out string resumeMessage)
        {
            resumeMessage = null;
            return false;
        }

        public bool CancelTimedFanOff(out string message)
        {
            message = "No quiet pause active.";
            return false;
        }

        public void Dispose()
        {
        }
    }
}
