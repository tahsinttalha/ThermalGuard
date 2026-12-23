using System;
using System.Management;
using ThermalGuard.Config;

namespace ThermalGuard.Hardware
{
    public enum LaptopVendor
    {
        Generic = 0,
        HP = 1,
        Asus = 2,
        Lenovo = 3,
        Dell = 4,
        Acer = 5,
        MSI = 6
    }

    public class SystemHardwareIdentity
    {
        public string Manufacturer { get; set; }
        public string Model { get; set; }
        public string BoardProduct { get; set; }
        public LaptopVendor Vendor { get; set; }

        public SystemHardwareIdentity()
        {
            Manufacturer = "Unknown";
            Model = "Unknown PC";
            BoardProduct = "Unknown";
            Vendor = LaptopVendor.Generic;
        }

        public static LaptopVendor ClassifyVendor(string manufacturer, string model)
        {
            string mfg = (manufacturer ?? "").ToLowerInvariant();
            string mdl = (model ?? "").ToLowerInvariant();
            string combined = mfg + " " + mdl;

            if (combined.Contains("hewlett") || mfg.Contains("hp") || combined.Contains("victus") || combined.Contains("omen") || combined.Contains("pavilion") || combined.Contains("envy"))
                return LaptopVendor.HP;
            if (combined.Contains("asus") || combined.Contains("asustek") || combined.Contains("rog ") || combined.Contains("tuf ") || combined.Contains("zenbook") || combined.Contains("vivobook"))
                return LaptopVendor.Asus;
            if (combined.Contains("lenovo") || combined.Contains("legion") || combined.Contains("thinkpad") || combined.Contains("ideapad") || combined.Contains("loq"))
                return LaptopVendor.Lenovo;
            if (combined.Contains("dell") || combined.Contains("alienware") || combined.Contains("xps ") || combined.Contains("inspiron") || combined.Contains("latitude"))
                return LaptopVendor.Dell;
            if (combined.Contains("acer") || combined.Contains("predator") || combined.Contains("nitro") || combined.Contains("swift") || combined.Contains("aspire"))
                return LaptopVendor.Acer;
            if (combined.Contains("micro-star") || mfg.Contains("msi") || combined.Contains("stealth") || combined.Contains("katana") || combined.Contains("raider"))
                return LaptopVendor.MSI;

            return LaptopVendor.Generic;
        }

        public static string VendorDisplayName(LaptopVendor vendor)
        {
            switch (vendor)
            {
                case LaptopVendor.HP: return "HP";
                case LaptopVendor.Asus: return "ASUS";
                case LaptopVendor.Lenovo: return "Lenovo";
                case LaptopVendor.Dell: return "Dell";
                case LaptopVendor.Acer: return "Acer";
                case LaptopVendor.MSI: return "MSI";
                default: return "Generic PC";
            }
        }

        public static SystemHardwareIdentity Detect()
        {
            SystemHardwareIdentity id = new SystemHardwareIdentity();
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Manufacturer, Model FROM Win32_ComputerSystem"))
                {
                    foreach (ManagementObject obj in s.Get())
                    {
                        id.Manufacturer = Convert.ToString(obj["Manufacturer"] ?? "").Trim();
                        id.Model = Convert.ToString(obj["Model"] ?? "").Trim();
                        break;
                    }
                }
            }
            catch
            {
            }

            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Product FROM Win32_BaseBoard"))
                {
                    foreach (ManagementObject obj in s.Get())
                    {
                        string prod = Convert.ToString(obj["Product"] ?? "").Trim();
                        if (!string.IsNullOrEmpty(prod)) id.BoardProduct = prod;
                        break;
                    }
                }
            }
            catch
            {
            }

            id.Vendor = ClassifyVendor(id.Manufacturer, id.Model);
            return id;
        }
    }

    /// <summary>
    /// Vendor-agnostic fan control & hardware diagnostics backend.
    /// Allows HP Victus/OMEN native WMI control alongside safe, read-only probing
    /// and graceful fallback on ASUS, Lenovo, Dell, Acer, MSI, and generic Windows PCs.
    /// </summary>
    public interface IFanBackend : IDisposable
    {
        LaptopVendor Vendor { get; }
        string VendorDisplayName { get; }
        string BackendName { get; }
        bool IsDirectFanControlSupported { get; }

        bool IsWmiAvailable { get; }
        bool IsAccessDenied { get; }
        bool ManualWriteSupported { get; }
        string BoardProduct { get; }
        string SystemModel { get; }
        FanControlMode CurrentMode { get; }
        string LastStatus { get; }
        uint LastReturnCode { get; }
        int TableMinRpm { get; }
        int TableMaxRpm { get; }
        int EffectiveMinManualRpm { get; }
        int EffectiveMaxManualRpm { get; }
        string RawTableHex { get; }
        string ManualVerifyNote { get; }
        string DiagnosticSummary { get; }

        bool IsPauseActive { get; }
        bool IsPauseIndefinite { get; }
        int PausedFanMask { get; }
        int PauseRemainingSeconds { get; }

        string RunDiagnosticProbe();
        FanTelemetry Poll();
        FanTelemetry Poll(bool pollBiosTemp);
        bool SetMode(FanControlMode mode, int customLevelHundredsRpm, out string message);
        bool SetMode(FanControlMode mode, int fan1LevelHundredsRpm, int fan2LevelHundredsRpm, out string message);
        bool StartTimedFanOff(
            bool offFan1,
            bool offFan2,
            int durationSeconds,
            double cpuTempC,
            double gpuTempC,
            double cpuResumeLimitC,
            double gpuResumeLimitC,
            out string message);
        bool CheckTimedFanOffSafety(
            double cpuTempC,
            double gpuTempC,
            double cpuResumeLimitC,
            double gpuResumeLimitC,
            out string resumeMessage);
        bool CancelTimedFanOff(out string message);
    }

    public static class FanBackendFactory
    {
        public static IFanBackend Create()
        {
            SystemHardwareIdentity id = SystemHardwareIdentity.Detect();
            if (id.Vendor == LaptopVendor.HP)
            {
                return new HpBiosFanController();
            }
            return new GenericVendorFanBackend(id);
        }
    }
}
