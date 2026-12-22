using System;
using System.Collections.Generic;
using ThermalGuard.Config;

namespace ThermalGuard.Hardware
{
    public enum FanHealthState
    {
        Unavailable = 0,
        Normal = 1,
        IdleStopped = 2,
        BearingWatch = 3,
        HighRpmStrain = 4,
        UnsteadyRpm = 5,
        PossibleStall = 6
    }

    public class FanUnitHealth
    {
        public int FanIndex { get; set; } // 1 = CPU, 2 = GPU
        public string Label { get; set; } // e.g. "Fan 1 (CPU)"
        public int CurrentRpm { get; set; }
        public int PreviousRpm { get; set; }
        public int SessionMinRpm { get; set; }
        public int SessionMaxRpm { get; set; }
        public bool IsFlaggedBearingFan { get; set; }
        public bool IsWarning { get; set; }
        public bool IsCritical { get; set; }
        public FanHealthState State { get; set; }
        public string StatusText { get; set; }

        public FanUnitHealth(int fanIndex)
        {
            FanIndex = fanIndex;
            Label = fanIndex == 1 ? "Fan 1 (CPU)" : "Fan 2 (GPU)";
            CurrentRpm = -1;
            PreviousRpm = -1;
            SessionMinRpm = -1;
            SessionMaxRpm = -1;
            State = FanHealthState.Unavailable;
            StatusText = "Unavailable";
        }
    }

    /// <summary>
    /// Passive, read-only individual fan RPM health tracker tailored for a laptop
    /// where one fan has a failing bearing. Never writes to or spins up either fan.
    /// Tracks session min/max RPM, flags bearing-watch speed strain, detects erratic
    /// hunting/oscillation within the same fan mode, and alerts on possible stalls
    /// only after 2 consecutive qualifying reads.
    /// </summary>
    public class FanHealthTracker
    {
        private struct Sample
        {
            public DateTime TimeUtc;
            public int Rpm;
            public FanControlMode Mode;
        }

        private class UnitState
        {
            public readonly int FanIndex;
            public int LastRpm = -1;
            public int PrevRpm = -1;
            public int MinRpm = -1;
            public int MaxRpm = -1;
            public int StallStreak;
            public bool HadValidRead;
            public readonly List<Sample> History = new List<Sample>();

            public UnitState(int fanIndex)
            {
                FanIndex = fanIndex;
            }
        }

        private const int MaxHistorySamples = 6;
        private const double HistoryWindowSeconds = 45.0;
        private const int MinOscillationSwingRpm = 700;

        private readonly object _lock = new object();
        private readonly UnitState _fan1 = new UnitState(1);
        private readonly UnitState _fan2 = new UnitState(2);
        private DateTime _lastProcessedUtc = DateTime.MinValue;
        private double _lastCpuTempC;
        private double _lastGpuTempC;
        private FanControlMode _lastMode = FanControlMode.BiosAuto;
        private bool _lastWmiSupported;
        private bool _lastReadSucceeded;
        private int _lastFanCount = 2;

        public void Update(
            FanTelemetry fan,
            double cpuTempC,
            double gpuTempC,
            int badBearingFanIndex,
            out FanUnitHealth fan1Health,
            out FanUnitHealth fan2Health)
        {
            Update(fan, cpuTempC, gpuTempC, badBearingFanIndex, fan != null ? fan.PausedFanMask : 0, out fan1Health, out fan2Health);
        }

        public void Update(
            FanTelemetry fan,
            double cpuTempC,
            double gpuTempC,
            int badBearingFanIndex,
            int pausedFanMask,
            out FanUnitHealth fan1Health,
            out FanUnitHealth fan2Health)
        {
            lock (_lock)
            {
                if (fan == null)
                {
                    fan1Health = new FanUnitHealth(1);
                    fan2Health = new FanUnitHealth(2);
                    return;
                }

                _lastWmiSupported = fan.WmiSupported;
                _lastReadSucceeded = fan.ReadSucceeded;
                _lastFanCount = fan.FanCount > 0 ? fan.FanCount : 2;
                _lastCpuTempC = cpuTempC;
                _lastGpuTempC = gpuTempC;
                _lastMode = fan.ActiveMode;

                bool f1Paused = (pausedFanMask & 1) != 0;
                bool f2Paused = (pausedFanMask & 2) != 0;

                bool isNewSample = fan.WmiSupported && fan.ReadSucceeded &&
                                   fan.ReadTimestampUtc != DateTime.MinValue &&
                                   fan.ReadTimestampUtc != _lastProcessedUtc;

                if (isNewSample)
                {
                    _lastProcessedUtc = fan.ReadTimestampUtc;
                    RecordUnitSample(_fan1, fan.Fan1Rpm, fan.Fan2Rpm, cpuTempC, gpuTempC, fan.ActiveMode, fan.ReadTimestampUtc, true, f1Paused);
                    bool fan2Present = _lastFanCount >= 2 || fan.Fan2Rpm >= 0;
                    RecordUnitSample(_fan2, fan.Fan2Rpm, fan.Fan1Rpm, cpuTempC, gpuTempC, fan.ActiveMode, fan.ReadTimestampUtc, fan2Present, f2Paused);
                }

                fan1Health = BuildHealthSnapshot(_fan1, fan.Fan1Rpm, true, badBearingFanIndex, f1Paused);
                bool hasFan2 = _lastFanCount >= 2 || fan.Fan2Rpm >= 0;
                fan2Health = BuildHealthSnapshot(_fan2, fan.Fan2Rpm, hasFan2, badBearingFanIndex, f2Paused);
            }
        }

        private void RecordUnitSample(
            UnitState u,
            int rpm,
            int otherRpm,
            double cpuTempC,
            double gpuTempC,
            FanControlMode mode,
            DateTime timestampUtc,
            bool present,
            bool isPaused)
        {
            if (!present || rpm < 0)
            {
                return;
            }

            if (u.HadValidRead)
            {
                u.PrevRpm = u.LastRpm;
            }
            u.LastRpm = rpm;
            u.HadValidRead = true;

            if (u.MinRpm < 0 || rpm < u.MinRpm) u.MinRpm = rpm;
            if (u.MaxRpm < 0 || rpm > u.MaxRpm) u.MaxRpm = rpm;

            u.History.Add(new Sample { TimeUtc = timestampUtc, Rpm = rpm, Mode = mode });
            DateTime cutoff = timestampUtc.AddSeconds(-HistoryWindowSeconds);
            while (u.History.Count > MaxHistorySamples || (u.History.Count > 1 && u.History[0].TimeUtc < cutoff))
            {
                u.History.RemoveAt(0);
            }

            bool stallSuspected = false;
            if (rpm == 0 && !isPaused)
            {
                double myTemp = u.FanIndex == 1 ? cpuTempC : gpuTempC;
                double myHotC = u.FanIndex == 1 ? 70.0 : 66.0;
                stallSuspected = (otherRpm >= 2400) ||
                                 (myTemp >= myHotC) ||
                                 (cpuTempC >= 78.0);
            }

            if (stallSuspected)
            {
                u.StallStreak++;
            }
            else
            {
                u.StallStreak = 0;
            }
        }

        private FanUnitHealth BuildHealthSnapshot(UnitState u, int reportedRpm, bool present, int badBearingFanIndex, bool isPaused)
        {
            FanUnitHealth h = new FanUnitHealth(u.FanIndex);
            h.IsFlaggedBearingFan = (badBearingFanIndex == u.FanIndex);

            if (!present)
            {
                h.State = FanHealthState.Unavailable;
                h.StatusText = "Not present";
                return h;
            }

            if (!_lastWmiSupported)
            {
                h.State = FanHealthState.Unavailable;
                h.StatusText = "Admin required";
                return h;
            }

            if (!_lastReadSucceeded || reportedRpm < 0)
            {
                h.State = FanHealthState.Unavailable;
                h.StatusText = "Read pending";
                h.SessionMinRpm = u.MinRpm;
                h.SessionMaxRpm = u.MaxRpm;
                return h;
            }

            h.CurrentRpm = reportedRpm;
            h.PreviousRpm = u.PrevRpm;
            h.SessionMinRpm = u.MinRpm;
            h.SessionMaxRpm = u.MaxRpm;

            // 0. Intentional timed Quiet Pause (never false-alarm stall for a user-paused fan)
            if (isPaused && reportedRpm == 0)
            {
                h.State = FanHealthState.IdleStopped;
                h.StatusText = "Paused (quiet)";
                return h;
            }

            // 1. Possible stall / seize (2 consecutive qualifying reads at 0 RPM)
            if (!isPaused && reportedRpm == 0 && u.StallStreak >= 2)
            {
                h.State = FanHealthState.PossibleStall;
                h.IsWarning = true;
                h.IsCritical = true;
                h.StatusText = h.IsFlaggedBearingFan ? "Possible stall (bearing)" : "Possible stall";
                return h;
            }

            // 2. High-RPM bearing strain (tighter thresholds for user-flagged damaged bearing fan)
            int warnRpm = h.IsFlaggedBearingFan ? 3000 : 3800;
            int critRpm = h.IsFlaggedBearingFan ? 4000 : 4800;
            if (reportedRpm >= critRpm)
            {
                h.State = FanHealthState.HighRpmStrain;
                h.IsWarning = true;
                h.IsCritical = true;
                h.StatusText = h.IsFlaggedBearingFan ? "High bearing wear RPM" : "Max RPM";
                return h;
            }
            if (reportedRpm >= warnRpm)
            {
                h.State = FanHealthState.HighRpmStrain;
                h.IsWarning = true;
                h.StatusText = h.IsFlaggedBearingFan ? "Bearing strain" : "High RPM";
                return h;
            }

            // 3. Unsteady / oscillating RPM within the same fan mode (bearing drag / hunting)
            if (!isPaused && IsUnsteadySameMode(u))
            {
                h.State = FanHealthState.UnsteadyRpm;
                h.IsWarning = true;
                h.StatusText = h.IsFlaggedBearingFan ? "Unsteady (bearing drag)" : "Unsteady RPM";
                return h;
            }

            // 4. Calm idle 0 RPM
            if (reportedRpm == 0)
            {
                h.State = FanHealthState.IdleStopped;
                h.StatusText = u.StallStreak == 1 ? "Checking 0 RPM..." : "Stopped (cool)";
                return h;
            }

            // 5. Flagged damaged-bearing fan running calmly
            if (h.IsFlaggedBearingFan)
            {
                h.State = FanHealthState.BearingWatch;
                h.StatusText = "Bearing watch";
                return h;
            }

            // 6. Normal steady operation
            h.State = FanHealthState.Normal;
            h.StatusText = "Steady";
            return h;
        }

        private bool IsUnsteadySameMode(UnitState u)
        {
            if (u.History.Count < 4) return false;

            FanControlMode mode = _lastMode;
            int minR = int.MaxValue;
            int maxR = int.MinValue;
            int nonZeroCount = 0;

            for (int i = 0; i < u.History.Count; i++)
            {
                Sample s = u.History[i];
                if (s.Mode != mode) return false;
                if (s.Rpm < minR) minR = s.Rpm;
                if (s.Rpm > maxR) maxR = s.Rpm;
                if (s.Rpm > 0) nonZeroCount++;
            }

            if (nonZeroCount == 0 || (maxR - minR) < MinOscillationSwingRpm)
            {
                return false;
            }

            // Require either a direction reversal (hunting/oscillation) OR a large swing during a fixed manual mode
            if (mode == FanControlMode.MinimumBearingSaver || mode == FanControlMode.CustomLowRpm)
            {
                return true;
            }

            int lastDir = 0;
            for (int i = 1; i < u.History.Count; i++)
            {
                int diff = u.History[i].Rpm - u.History[i - 1].Rpm;
                if (Math.Abs(diff) < 200) continue; // ignore single 100-RPM quantization jitter
                int dir = diff > 0 ? 1 : -1;
                if (lastDir != 0 && dir != lastDir)
                {
                    return true;
                }
                lastDir = dir;
            }
            return false;
        }

        public static bool ShouldNotifyImbalance(FanTelemetry fan)
        {
            if (fan == null || !fan.WmiSupported || !fan.ReadSucceeded) return false;
            if (fan.Fan1Rpm < 0 || fan.Fan2Rpm < 0) return false;
            return Math.Abs(fan.Fan1Rpm - fan.Fan2Rpm) >= 1200;
        }
    }
}
