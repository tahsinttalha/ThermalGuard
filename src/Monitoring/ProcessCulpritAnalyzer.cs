using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;
using ThermalGuard.Logging;
using ThermalGuard.Native;

namespace ThermalGuard.Monitoring
{
    public class ProcessCulprit
    {
        public int Pid { get; set; }
        public string Name { get; set; }
        public string WindowTitle { get; set; }
        public double CpuPercent { get; set; }
        public double GpuPercent { get; set; }
        public bool UsesNvidiaGpu { get; set; }
        public long NvidiaVramMb { get; set; }
        public long MemoryMb { get; set; }
        public double ThermalImpactScore { get; set; }
        public bool IsProtectedSystem { get; set; }
        public bool IsSoftThrottled { get; set; }
        public string SafetyTag { get; set; }
        public string ImpactReason { get; set; }
    }

    /// <summary>
    /// Fast, lightweight per-process CPU & GPU culprit detector with safe kill
    /// and soft-throttling (Idle priority + E-core/2-core affinity cap).
    /// </summary>
    public class ProcessCulpritAnalyzer
    {
        private static readonly HashSet<string> ProtectedProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon",
            "services", "lsass", "svchost", "fontdrvhost", "dwm", "explorer",
            "Memory Compression", "ntoskrnl", "sihost", "ctfmon", "audiodg",
            "SecurityHealthService", "MsMpEng", "WmiPrvSE", "ThermalGuard"
        };

        private static readonly Regex GpuPidRegex = new Regex(@"pid_(\d+)_", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private struct CpuSample
        {
            public TimeSpan TotalCpu;
            public DateTime Timestamp;
        }

        private readonly Dictionary<int, CpuSample> _prevCpuSamples = new Dictionary<int, CpuSample>();
        private readonly HashSet<int> _softThrottledPids = new HashSet<int>();
        private readonly Dictionary<int, double> _cachedGpuEnginePct = new Dictionary<int, double>();
        private readonly object _gpuLock = new object();
        private readonly int _logicalCoreCount;
        private readonly int _selfPid;
        private DateTime _lastGpuCounterSample = DateTime.MinValue;
        private int _gpuSampleRunning;

        public ProcessCulpritAnalyzer()
        {
            _logicalCoreCount = Math.Max(1, Environment.ProcessorCount);
            _selfPid = Process.GetCurrentProcess().Id;
        }

        public static bool IsProtectedProcess(string processName, int pid)
        {
            if (pid <= 4) return true;
            if (string.IsNullOrEmpty(processName)) return true;
            return ProtectedProcesses.Contains(processName);
        }

        /// <summary>
        /// Samples all active processes and returns the top heat culprits ranked by ThermalImpactScore.
        /// </summary>
        public List<ProcessCulprit> SampleTopCulprits(List<NvmlProcessInfo> nvmlProcesses, int maxResults)
        {
            return SampleTopCulprits(nvmlProcesses, maxResults, false, false);
        }

        public List<ProcessCulprit> SampleTopCulprits(List<NvmlProcessInfo> nvmlProcesses, int maxResults, bool refreshGpuCounters, bool includeWindowTitles)
        {
            DateTime now = DateTime.UtcNow;

            // Only sample heavyweight Windows GPU Engine PDH counters on explicit demand
            // (active throttling alert or Processes tab view) with a 15-second floor.
            if (refreshGpuCounters && (now - _lastGpuCounterSample).TotalSeconds >= 15.0)
            {
                TriggerAsyncGpuEngineRefresh();
            }

            Dictionary<int, NvmlProcessInfo> nvMap = new Dictionary<int, NvmlProcessInfo>();
            if (nvmlProcesses != null)
            {
                for (int i = 0; i < nvmlProcesses.Count; i++)
                {
                    nvMap[nvmlProcesses[i].Pid] = nvmlProcesses[i];
                }
            }

            Dictionary<int, double> gpuMapSnapshot = new Dictionary<int, double>();
            lock (_gpuLock)
            {
                foreach (KeyValuePair<int, double> kv in _cachedGpuEnginePct)
                {
                    gpuMapSnapshot[kv.Key] = kv.Value;
                }
            }

            HashSet<int> alivePids = new HashSet<int>();
            List<ProcessCulprit> culprits = new List<ProcessCulprit>();

            Process[] procs = Process.GetProcesses();
            for (int i = 0; i < procs.Length; i++)
            {
                Process p = procs[i];
                try
                {
                    int pid = p.Id;
                    alivePids.Add(pid);
                    if (pid <= 4 || pid == _selfPid) continue;

                    string name = p.ProcessName;
                    double cpuPct = 0;

                    try
                    {
                        TimeSpan currentCpu = p.TotalProcessorTime;
                        CpuSample prev;
                        if (_prevCpuSamples.TryGetValue(pid, out prev))
                        {
                            double elapsedMs = (now - prev.Timestamp).TotalMilliseconds;
                            if (elapsedMs > 100)
                            {
                                double cpuDeltaMs = (currentCpu - prev.TotalCpu).TotalMilliseconds;
                                if (cpuDeltaMs >= 0)
                                {
                                    cpuPct = (cpuDeltaMs / (elapsedMs * _logicalCoreCount)) * 100.0;
                                    if (cpuPct > 100.0) cpuPct = 100.0;
                                }
                            }
                        }
                        _prevCpuSamples[pid] = new CpuSample { TotalCpu = currentCpu, Timestamp = now };
                    }
                    catch
                    {
                        // Access denied for some protected/elevated services when running non-admin
                    }

                    double gpuPct = 0;
                    gpuMapSnapshot.TryGetValue(pid, out gpuPct);

                    NvmlProcessInfo nvInfo;
                    bool onNvidia = nvMap.TryGetValue(pid, out nvInfo);
                    long vramMb = onNvidia ? nvInfo.UsedMemoryMb : 0;

                    long memMb = 0;
                    try { memMb = p.WorkingSet64 / (1024L * 1024L); } catch { }

                    // Composite thermal impact score: prioritizes active CPU & GPU heat producers
                    double score = (cpuPct * 1.15) + (gpuPct * 1.35) + (onNvidia ? 18.0 : 0.0) + (memMb > 1024 ? 2.0 : 0.0);

                    if (cpuPct < 0.3 && gpuPct < 0.5 && !onNvidia && memMb < 350)
                    {
                        continue;
                    }

                    bool isProt = IsProtectedProcess(name, pid);
                    string title = "";
                    if (includeWindowTitles)
                    {
                        try { title = p.MainWindowTitle; } catch { }
                    }

                    List<string> reasons = new List<string>();
                    if (cpuPct >= 8.0) reasons.Add(string.Format("CPU {0:0.0}%", cpuPct));
                    if (gpuPct >= 5.0) reasons.Add(string.Format("GPU {0:0.0}%", gpuPct));
                    if (onNvidia) reasons.Add("Active on RTX GPU");
                    if (reasons.Count == 0) reasons.Add("Background Load");

                    ProcessCulprit c = new ProcessCulprit();
                    c.Pid = pid;
                    c.Name = name;
                    c.WindowTitle = title ?? "";
                    c.CpuPercent = Math.Round(cpuPct, 1);
                    c.GpuPercent = Math.Round(gpuPct, 1);
                    c.UsesNvidiaGpu = onNvidia;
                    c.NvidiaVramMb = vramMb;
                    c.MemoryMb = memMb;
                    c.ThermalImpactScore = Math.Round(score, 1);
                    c.IsProtectedSystem = isProt;
                    c.IsSoftThrottled = _softThrottledPids.Contains(pid);
                    c.SafetyTag = isProt ? "SYSTEM (Protected)" : (c.IsSoftThrottled ? "THROTTLED" : "Safe to Close");
                    c.ImpactReason = string.Join(" + ", reasons.ToArray());

                    culprits.Add(c);
                }
                catch
                {
                    // Process exited during iteration
                }
                finally
                {
                    try { p.Dispose(); } catch { }
                }
            }

            // Cleanup stale PIDs to keep memory footprint tiny
            List<int> stale = new List<int>();
            foreach (int pid in _prevCpuSamples.Keys)
            {
                if (!alivePids.Contains(pid)) stale.Add(pid);
            }
            for (int i = 0; i < stale.Count; i++)
            {
                _prevCpuSamples.Remove(stale[i]);
                _softThrottledPids.Remove(stale[i]);
            }

            culprits.Sort(delegate(ProcessCulprit a, ProcessCulprit b)
            {
                int cmp = b.ThermalImpactScore.CompareTo(a.ThermalImpactScore);
                if (cmp != 0) return cmp;
                return b.CpuPercent.CompareTo(a.CpuPercent);
            });

            if (culprits.Count > maxResults)
            {
                culprits.RemoveRange(maxResults, culprits.Count - maxResults);
            }
            return culprits;
        }

        private void TriggerAsyncGpuEngineRefresh()
        {
            if (Interlocked.CompareExchange(ref _gpuSampleRunning, 1, 0) != 0) return;
            _lastGpuCounterSample = DateTime.UtcNow;

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    PerformanceCounterCategory cat = new PerformanceCounterCategory("GPU Engine");
                    string[] instances = cat.GetInstanceNames();
                    Dictionary<int, double> totals = new Dictionary<int, double>();

                    // Sample GPU Engine utilization counters safely
                    List<KeyValuePair<int, PerformanceCounter>> counters = new List<KeyValuePair<int, PerformanceCounter>>();
                    for (int i = 0; i < instances.Length; i++)
                    {
                        string inst = instances[i];
                        // Only sample heat-producing GPU engines (3D, Compute, Video) to keep CPU overhead near zero
                        if (inst.IndexOf("engtype_3D", StringComparison.OrdinalIgnoreCase) < 0 &&
                            inst.IndexOf("engtype_Compute", StringComparison.OrdinalIgnoreCase) < 0 &&
                            inst.IndexOf("engtype_Video", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            continue;
                        }
                        Match m = GpuPidRegex.Match(inst);
                        if (!m.Success) continue;
                        int pid;
                        if (!int.TryParse(m.Groups[1].Value, out pid)) continue;
                        if (pid <= 4) continue;

                        try
                        {
                            PerformanceCounter pc = new PerformanceCounter("GPU Engine", "Utilization Percentage", inst, true);
                            pc.NextValue(); // prime
                            counters.Add(new KeyValuePair<int, PerformanceCounter>(pid, pc));
                        }
                        catch { }
                    }

                    if (counters.Count > 0)
                    {
                        Thread.Sleep(250);
                        for (int i = 0; i < counters.Count; i++)
                        {
                            try
                            {
                                float val = counters[i].Value.NextValue();
                                if (val > 0.1f)
                                {
                                    int pid = counters[i].Key;
                                    double cur;
                                    totals.TryGetValue(pid, out cur);
                                    totals[pid] = Math.Min(100.0, cur + val);
                                }
                            }
                            catch { }
                            finally
                            {
                                try { counters[i].Value.Dispose(); } catch { }
                            }
                        }
                    }

                    lock (_gpuLock)
                    {
                        _cachedGpuEnginePct.Clear();
                        foreach (KeyValuePair<int, double> kv in totals)
                        {
                            _cachedGpuEnginePct[kv.Key] = Math.Round(kv.Value, 1);
                        }
                    }
                }
                catch
                {
                    // GPU Engine counter may be unavailable on some drivers
                }
                finally
                {
                    Interlocked.Exchange(ref _gpuSampleRunning, 0);
                }
            });
        }

        public bool KillProcess(int pid, bool killAllWithSameName, out string message)
        {
            try
            {
                using (Process target = Process.GetProcessById(pid))
                {
                    string name = target.ProcessName;
                    if (IsProtectedProcess(name, pid))
                    {
                        message = "Blocked: '" + name + "' is a protected Windows system process.";
                        return false;
                    }

                    if (killAllWithSameName)
                    {
                        int killed = 0;
                        Process[] same = Process.GetProcessesByName(name);
                        for (int i = 0; i < same.Length; i++)
                        {
                            try
                            {
                                if (same[i].Id != _selfPid && !IsProtectedProcess(same[i].ProcessName, same[i].Id))
                                {
                                    same[i].Kill();
                                    killed++;
                                }
                            }
                            catch { }
                            finally { try { same[i].Dispose(); } catch { } }
                        }
                        message = string.Format("Closed {0} process(es) of '{1}'.", killed, name);
                        ThermalLogger.Info("User killed app group: " + message);
                        return killed > 0;
                    }
                    else
                    {
                        try
                        {
                            if (target.CloseMainWindow())
                            {
                                if (target.WaitForExit(1200))
                                {
                                    message = string.Format("Gracefully closed '{0}' (PID {1}).", name, pid);
                                    ThermalLogger.Info(message);
                                    return true;
                                }
                            }
                        }
                        catch { }

                        target.Kill();
                        target.WaitForExit(1500);
                        message = string.Format("Terminated '{0}' (PID {1}).", name, pid);
                        ThermalLogger.Info(message);
                        return true;
                    }
                }
            }
            catch (ArgumentException)
            {
                message = "Process (PID " + pid + ") has already exited.";
                return true;
            }
            catch (Exception ex)
            {
                message = "Failed to close PID " + pid + ": " + ex.Message + " (try running as Administrator).";
                return false;
            }
        }

        /// <summary>
        /// Soft-throttles a hot app without closing it: drops priority to Idle and
        /// pins it to the last 2 logical cores (efficiency cores on 13th Gen hybrid Intel CPUs!).
        /// </summary>
        public bool SoftThrottleProcess(int pid, out string message)
        {
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    string name = p.ProcessName;
                    if (IsProtectedProcess(name, pid))
                    {
                        message = "Blocked: '" + name + "' is a protected Windows system process.";
                        return false;
                    }

                    p.PriorityClass = ProcessPriorityClass.Idle;

                    // Pin to the top 2 logical cores (on Intel 13th Gen i5-13420H: cores 10 & 11 are E-cores!)
                    long mask = 0;
                    int cores = Math.Min(62, Environment.ProcessorCount);
                    if (cores >= 2)
                    {
                        mask = (1L << (cores - 1)) | (1L << (cores - 2));
                    }
                    else
                    {
                        mask = 1L;
                    }
                    p.ProcessorAffinity = new IntPtr(mask);

                    _softThrottledPids.Add(pid);
                    message = string.Format("Soft-throttled '{0}' (PID {1}): Idle priority + pinned to 2 efficiency cores.", name, pid);
                    ThermalLogger.Info(message);
                    return true;
                }
            }
            catch (Exception ex)
            {
                message = "Failed to throttle PID " + pid + ": " + ex.Message;
                return false;
            }
        }

        public bool RestoreProcessPriority(int pid, out string message)
        {
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    p.PriorityClass = ProcessPriorityClass.Normal;
                    int cores = Math.Min(62, Environment.ProcessorCount);
                    long allMask = (1L << cores) - 1L;
                    p.ProcessorAffinity = new IntPtr(allMask);
                    _softThrottledPids.Remove(pid);
                    message = string.Format("Restored '{0}' (PID {1}) to Normal priority & all cores.", p.ProcessName, pid);
                    ThermalLogger.Info(message);
                    return true;
                }
            }
            catch (Exception ex)
            {
                message = "Failed to restore PID " + pid + ": " + ex.Message;
                return false;
            }
        }
    }
}
