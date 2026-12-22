using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace ThermalGuard.Config
{
    public enum FanControlMode
    {
        BiosAuto = 0,
        QuietProfile = 1,
        MinimumBearingSaver = 2,
        CustomLowRpm = 3,
        EmergencyFailsafe = 4
    }

    public class AppConfig
    {
        public double CpuAlertTempC { get; set; }
        public double CpuCriticalTempC { get; set; }
        public double GpuAlertTempC { get; set; }
        public double GpuCriticalTempC { get; set; }
        public double SpikeRateAlertCPerMin { get; set; }

        public FanControlMode DesiredFanMode { get; set; }
        public int CustomFanLevelHundredsRpm { get; set; } // legacy shared value (kept synced for compatibility)
        public int CustomFan1LevelHundredsRpm { get; set; } // Fan 1 (CPU), 12..45 (1200..4500 RPM)
        public int CustomFan2LevelHundredsRpm { get; set; } // Fan 2 (GPU), 12..45 (1200..4500 RPM)
        public int FanOffDurationSeconds { get; set; } // 0 = indefinite (no timer), or 30..86400s (up to 24h)
        public int BadBearingFanIndex { get; set; } // 0 = unspecified (watch both), 1 = Fan 1 (CPU), 2 = Fan 2 (GPU)
        public bool EnableAutoFailsafeFanRelease { get; set; }
        public bool EnableAutoCpuCapOnThrottle { get; set; }
        public bool EnableAutoGpuCoolOnThrottle { get; set; }
        public bool EnableEmergencySleepGuard { get; set; }
        public double EmergencySleepCpuTempC { get; set; }
        public double EmergencySleepGpuTempC { get; set; }

        public bool DisableCpuTurboBoost { get; set; }
        public int CpuMaxStatePercent { get; set; }
        public int GpuClockCapMhz { get; set; } // 0 = stock/unlocked

        public bool EnableSoundAlert { get; set; }
        public bool EnablePopupAlert { get; set; }
        public int AlertCooldownSeconds { get; set; }
        public bool StartMinimizedToTray { get; set; }
        public int PollIntervalMs { get; set; }

        public AppConfig()
        {
            CpuAlertTempC = 82.0;
            CpuCriticalTempC = 89.0;
            GpuAlertTempC = 76.0;
            GpuCriticalTempC = 83.0;
            SpikeRateAlertCPerMin = 15.0;

            DesiredFanMode = FanControlMode.BiosAuto;
            CustomFanLevelHundredsRpm = 16; // 1600 RPM gentle floor
            CustomFan1LevelHundredsRpm = 16;
            CustomFan2LevelHundredsRpm = 16;
            FanOffDurationSeconds = 120; // 2 minutes default quiet pause
            BadBearingFanIndex = 0; // 0 = watch both honestly until user designates Fan 1 or Fan 2
            EnableAutoFailsafeFanRelease = true;
            EnableAutoCpuCapOnThrottle = true;
            EnableAutoGpuCoolOnThrottle = true;
            EnableEmergencySleepGuard = false;
            EmergencySleepCpuTempC = 96.0;
            EmergencySleepGpuTempC = 90.0;

            DisableCpuTurboBoost = false;
            CpuMaxStatePercent = 100;
            GpuClockCapMhz = 0;

            EnableSoundAlert = true;
            EnablePopupAlert = true;
            AlertCooldownSeconds = 300;
            StartMinimizedToTray = false;
            PollIntervalMs = 3000;
        }

        public static string GetConfigPath()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string localPath = Path.Combine(baseDir, "thermalguard.cfg");
            try
            {
                // Verify we can write beside the exe (portable); otherwise use LocalAppData
                string testDir = baseDir;
                if (Directory.Exists(testDir))
                {
                    return localPath;
                }
            }
            catch
            {
            }

            string appData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ThermalGuard");
            Directory.CreateDirectory(appData);
            return Path.Combine(appData, "thermalguard.cfg");
        }

        public static AppConfig Load()
        {
            AppConfig cfg = new AppConfig();
            string path = GetConfigPath();
            if (!File.Exists(path))
            {
                return cfg;
            }

            bool sawFan1 = false;
            bool sawFan2 = false;
            try
            {
                string[] lines = File.ReadAllLines(path);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    if (key == "CustomFan1LevelHundredsRpm") sawFan1 = true;
                    if (key == "CustomFan2LevelHundredsRpm") sawFan2 = true;
                    ApplyKeyValue(cfg, key, val);
                }
            }
            catch
            {
                // Fallback to safe defaults if config is corrupted
            }

            if (!sawFan1) cfg.CustomFan1LevelHundredsRpm = cfg.CustomFanLevelHundredsRpm >= 12 ? cfg.CustomFanLevelHundredsRpm : 12;
            if (!sawFan2) cfg.CustomFan2LevelHundredsRpm = cfg.CustomFanLevelHundredsRpm >= 12 ? cfg.CustomFanLevelHundredsRpm : 12;
            cfg.Sanitize();
            return cfg;
        }

        private static void ApplyKeyValue(AppConfig cfg, string key, string val)
        {
            double d;
            int n;
            bool b;
            CultureInfo inv = CultureInfo.InvariantCulture;

            switch (key)
            {
                case "CpuAlertTempC":
                    if (double.TryParse(val, NumberStyles.Float, inv, out d)) cfg.CpuAlertTempC = d;
                    break;
                case "CpuCriticalTempC":
                    if (double.TryParse(val, NumberStyles.Float, inv, out d)) cfg.CpuCriticalTempC = d;
                    break;
                case "GpuAlertTempC":
                    if (double.TryParse(val, NumberStyles.Float, inv, out d)) cfg.GpuAlertTempC = d;
                    break;
                case "GpuCriticalTempC":
                    if (double.TryParse(val, NumberStyles.Float, inv, out d)) cfg.GpuCriticalTempC = d;
                    break;
                case "SpikeRateAlertCPerMin":
                    if (double.TryParse(val, NumberStyles.Float, inv, out d)) cfg.SpikeRateAlertCPerMin = d;
                    break;
                case "DesiredFanMode":
                    if (int.TryParse(val, out n) && Enum.IsDefined(typeof(FanControlMode), n))
                        cfg.DesiredFanMode = (FanControlMode)n;
                    break;
                case "CustomFanLevelHundredsRpm":
                    if (int.TryParse(val, out n)) cfg.CustomFanLevelHundredsRpm = n;
                    break;
                case "CustomFan1LevelHundredsRpm":
                    if (int.TryParse(val, out n)) cfg.CustomFan1LevelHundredsRpm = n;
                    break;
                case "CustomFan2LevelHundredsRpm":
                    if (int.TryParse(val, out n)) cfg.CustomFan2LevelHundredsRpm = n;
                    break;
                case "FanOffDurationSeconds":
                    if (int.TryParse(val, out n)) cfg.FanOffDurationSeconds = n;
                    break;
                case "BadBearingFanIndex":
                    if (int.TryParse(val, out n)) cfg.BadBearingFanIndex = n;
                    break;
                case "EnableAutoFailsafeFanRelease":
                    if (bool.TryParse(val, out b)) cfg.EnableAutoFailsafeFanRelease = b;
                    break;
                case "EnableAutoCpuCapOnThrottle":
                    if (bool.TryParse(val, out b)) cfg.EnableAutoCpuCapOnThrottle = b;
                    break;
                case "EnableAutoGpuCoolOnThrottle":
                    if (bool.TryParse(val, out b)) cfg.EnableAutoGpuCoolOnThrottle = b;
                    break;
                case "EnableEmergencySleepGuard":
                    if (bool.TryParse(val, out b)) cfg.EnableEmergencySleepGuard = b;
                    break;
                case "EmergencySleepCpuTempC":
                    if (double.TryParse(val, NumberStyles.Float, inv, out d)) cfg.EmergencySleepCpuTempC = d;
                    break;
                case "EmergencySleepGpuTempC":
                    if (double.TryParse(val, NumberStyles.Float, inv, out d)) cfg.EmergencySleepGpuTempC = d;
                    break;
                case "DisableCpuTurboBoost":
                    if (bool.TryParse(val, out b)) cfg.DisableCpuTurboBoost = b;
                    break;
                case "CpuMaxStatePercent":
                    if (int.TryParse(val, out n)) cfg.CpuMaxStatePercent = n;
                    break;
                case "GpuClockCapMhz":
                    if (int.TryParse(val, out n)) cfg.GpuClockCapMhz = n;
                    break;
                case "EnableSoundAlert":
                    if (bool.TryParse(val, out b)) cfg.EnableSoundAlert = b;
                    break;
                case "EnablePopupAlert":
                    if (bool.TryParse(val, out b)) cfg.EnablePopupAlert = b;
                    break;
                case "AlertCooldownSeconds":
                    if (int.TryParse(val, out n)) cfg.AlertCooldownSeconds = n;
                    break;
                case "StartMinimizedToTray":
                    if (bool.TryParse(val, out b)) cfg.StartMinimizedToTray = b;
                    break;
                case "PollIntervalMs":
                    if (int.TryParse(val, out n)) cfg.PollIntervalMs = n;
                    break;
            }
        }

        public void Sanitize()
        {
            if (CpuAlertTempC < 55) CpuAlertTempC = 55;
            if (CpuAlertTempC > 95) CpuAlertTempC = 95;
            if (CpuCriticalTempC < CpuAlertTempC + 3) CpuCriticalTempC = CpuAlertTempC + 3;
            if (CpuCriticalTempC > 99) CpuCriticalTempC = 99;

            if (GpuAlertTempC < 55) GpuAlertTempC = 55;
            if (GpuAlertTempC > 90) GpuAlertTempC = 90;
            if (GpuCriticalTempC < GpuAlertTempC + 3) GpuCriticalTempC = GpuAlertTempC + 3;
            if (GpuCriticalTempC > 95) GpuCriticalTempC = 95;

            if (CustomFanLevelHundredsRpm < 0) CustomFanLevelHundredsRpm = 0;
            if (CustomFanLevelHundredsRpm > 45) CustomFanLevelHundredsRpm = 45;

            if (CustomFan1LevelHundredsRpm < 12) CustomFan1LevelHundredsRpm = 12;
            if (CustomFan1LevelHundredsRpm > 45) CustomFan1LevelHundredsRpm = 45;
            if (CustomFan2LevelHundredsRpm < 12) CustomFan2LevelHundredsRpm = 12;
            if (CustomFan2LevelHundredsRpm > 45) CustomFan2LevelHundredsRpm = 45;
            if (FanOffDurationSeconds != 0)
            {
                if (FanOffDurationSeconds < 30) FanOffDurationSeconds = 30;
                if (FanOffDurationSeconds > 86400) FanOffDurationSeconds = 86400;
            }

            if (BadBearingFanIndex < 0 || BadBearingFanIndex > 2) BadBearingFanIndex = 0;

            if (CpuMaxStatePercent < 30) CpuMaxStatePercent = 30;
            if (CpuMaxStatePercent > 100) CpuMaxStatePercent = 100;

            if (GpuClockCapMhz < 0) GpuClockCapMhz = 0;
            if (GpuClockCapMhz > 2500) GpuClockCapMhz = 2500;

            if (AlertCooldownSeconds < 60) AlertCooldownSeconds = 60;
            if (AlertCooldownSeconds > 1800) AlertCooldownSeconds = 1800;

            if (PollIntervalMs < 1000) PollIntervalMs = 1000;
            if (PollIntervalMs > 10000) PollIntervalMs = 10000;
        }

        public void Save()
        {
            Sanitize();
            CultureInfo inv = CultureInfo.InvariantCulture;
            List<string> lines = new List<string>();
            lines.Add("# ThermalGuard Configuration");
            lines.Add("CpuAlertTempC=" + CpuAlertTempC.ToString("0.0", inv));
            lines.Add("CpuCriticalTempC=" + CpuCriticalTempC.ToString("0.0", inv));
            lines.Add("GpuAlertTempC=" + GpuAlertTempC.ToString("0.0", inv));
            lines.Add("GpuCriticalTempC=" + GpuCriticalTempC.ToString("0.0", inv));
            lines.Add("SpikeRateAlertCPerMin=" + SpikeRateAlertCPerMin.ToString("0.0", inv));
            lines.Add("DesiredFanMode=" + ((int)DesiredFanMode).ToString(inv));
            lines.Add("CustomFanLevelHundredsRpm=" + CustomFanLevelHundredsRpm.ToString(inv));
            lines.Add("CustomFan1LevelHundredsRpm=" + CustomFan1LevelHundredsRpm.ToString(inv));
            lines.Add("CustomFan2LevelHundredsRpm=" + CustomFan2LevelHundredsRpm.ToString(inv));
            lines.Add("FanOffDurationSeconds=" + FanOffDurationSeconds.ToString(inv));
            lines.Add("BadBearingFanIndex=" + BadBearingFanIndex.ToString(inv));
            lines.Add("EnableAutoFailsafeFanRelease=" + EnableAutoFailsafeFanRelease.ToString());
            lines.Add("EnableAutoCpuCapOnThrottle=" + EnableAutoCpuCapOnThrottle.ToString());
            lines.Add("EnableAutoGpuCoolOnThrottle=" + EnableAutoGpuCoolOnThrottle.ToString());
            lines.Add("EnableEmergencySleepGuard=" + EnableEmergencySleepGuard.ToString());
            lines.Add("EmergencySleepCpuTempC=" + EmergencySleepCpuTempC.ToString("0.0", inv));
            lines.Add("EmergencySleepGpuTempC=" + EmergencySleepGpuTempC.ToString("0.0", inv));
            lines.Add("DisableCpuTurboBoost=" + DisableCpuTurboBoost.ToString());
            lines.Add("CpuMaxStatePercent=" + CpuMaxStatePercent.ToString(inv));
            lines.Add("GpuClockCapMhz=" + GpuClockCapMhz.ToString(inv));
            lines.Add("EnableSoundAlert=" + EnableSoundAlert.ToString());
            lines.Add("EnablePopupAlert=" + EnablePopupAlert.ToString());
            lines.Add("AlertCooldownSeconds=" + AlertCooldownSeconds.ToString(inv));
            lines.Add("StartMinimizedToTray=" + StartMinimizedToTray.ToString());
            lines.Add("PollIntervalMs=" + PollIntervalMs.ToString(inv));

            try
            {
                File.WriteAllLines(GetConfigPath(), lines.ToArray());
            }
            catch
            {
                // Ignore write error if read-only location
            }
        }
    }
}
