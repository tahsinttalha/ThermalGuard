using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace ThermalGuard.Native
{
    public class NvmlProcessInfo
    {
        public int Pid { get; set; }
        public long UsedMemoryMb { get; set; }
        public bool IsGraphics { get; set; }
        public bool IsCompute { get; set; }
    }

    public class NvidiaGpuSnapshot
    {
        public bool Available { get; set; }
        public string Name { get; set; }
        public double TemperatureC { get; set; }
        public uint GraphicsClockMhz { get; set; }
        public uint MaxGraphicsClockMhz { get; set; }
        public double PowerDrawWatts { get; set; }
        public uint GpuUtilizationPercent { get; set; }
        public uint MemoryUtilizationPercent { get; set; }
        public ulong ThrottleReasonsBitmask { get; set; }
        public bool IsThermalThrottling { get; set; }
        public bool IsHwThermalSlowdown { get; set; }
        public bool IsSwThermalSlowdown { get; set; }
        public bool IsHwSlowdown { get; set; }
        public bool IsPowerThrottling { get; set; }
        public string ThrottleSummary { get; set; }
        public List<NvmlProcessInfo> RunningProcesses { get; set; }

        public NvidiaGpuSnapshot()
        {
            Name = "No NVIDIA GPU";
            ThrottleSummary = "None";
            RunningProcesses = new List<NvmlProcessInfo>();
        }
    }

    public class NvmlInterop : IDisposable
    {
        // NVML return codes
        private const int NVML_SUCCESS = 0;
        private const int NVML_ERROR_INSUFFICIENT_SIZE = 7;

        // NVML sensor & clock types
        private const uint NVML_TEMPERATURE_GPU = 0;
        private const uint NVML_CLOCK_GRAPHICS = 0;

        // NVML Clock Throttle / Event Reason bitmasks
        public const ulong NVML_CLOCKS_THROTTLE_REASON_GPU_IDLE = 0x0000000000000001UL;
        public const ulong NVML_CLOCKS_THROTTLE_REASON_APPLICATIONS_CLOCKS_SETTING = 0x0000000000000002UL;
        public const ulong NVML_CLOCKS_THROTTLE_REASON_SW_POWER_CAP = 0x0000000000000004UL;
        public const ulong NVML_CLOCKS_THROTTLE_REASON_HW_SLOWDOWN = 0x0000000000000008UL;
        public const ulong NVML_CLOCKS_THROTTLE_REASON_SYNC_BOOST = 0x0000000000000010UL;
        public const ulong NVML_CLOCKS_THROTTLE_REASON_SW_THERMAL_SLOWDOWN = 0x0000000000000020UL;
        public const ulong NVML_CLOCKS_THROTTLE_REASON_HW_THERMAL_SLOWDOWN = 0x0000000000000040UL;
        public const ulong NVML_CLOCKS_THROTTLE_REASON_HW_POWER_BRAKE_SLOWDOWN = 0x0000000000000080UL;

        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlUtilization
        {
            public uint Gpu;
            public uint Memory;
        }

        // nvmlProcessInfo_v2_t (24 bytes on 64-bit)
        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlProcessInfoV2
        {
            public uint Pid;
            public ulong UsedGpuMemory;
            public uint GpuInstanceId;
            public uint ComputeInstanceId;
        }

        [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")]
        private static extern int nvmlInit_v2();

        [DllImport("nvml.dll", EntryPoint = "nvmlShutdown")]
        private static extern int nvmlShutdown();

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetCount_v2")]
        private static extern int nvmlDeviceGetCount_v2(out uint deviceCount);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
        private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetName", CharSet = CharSet.Ansi)]
        private static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature")]
        private static extern int nvmlDeviceGetTemperature(IntPtr device, uint sensorType, out uint temp);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetClockInfo")]
        private static extern int nvmlDeviceGetClockInfo(IntPtr device, uint clockType, out uint clock);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetMaxClockInfo")]
        private static extern int nvmlDeviceGetMaxClockInfo(IntPtr device, uint clockType, out uint clock);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPowerUsage")]
        private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint powerMilliWatts);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetUtilizationRates")]
        private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization utilization);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetCurrentClocksEventReasons")]
        private static extern int nvmlDeviceGetCurrentClocksEventReasons(IntPtr device, out ulong clocksEventReasons);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetCurrentClocksThrottleReasons")]
        private static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr device, out ulong clocksThrottleReasons);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetGraphicsRunningProcesses_v3")]
        private static extern int nvmlDeviceGetGraphicsRunningProcesses_v3(IntPtr device, ref uint infoCount, [Out] NvmlProcessInfoV2[] infos);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetComputeRunningProcesses_v3")]
        private static extern int nvmlDeviceGetComputeRunningProcesses_v3(IntPtr device, ref uint infoCount, [Out] NvmlProcessInfoV2[] infos);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceSetGpuLockedClocks")]
        private static extern int nvmlDeviceSetGpuLockedClocks(IntPtr device, uint minGpuClockMHz, uint maxGpuClockMHz);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceResetGpuLockedClocks")]
        private static extern int nvmlDeviceResetGpuLockedClocks(IntPtr device);

        private bool _initialized;
        private IntPtr _device = IntPtr.Zero;
        private string _gpuName = "No NVIDIA GPU";
        private uint _maxClockMhz;
        private bool _clockLocked;

        public bool IsAvailable { get { return _initialized && _device != IntPtr.Zero; } }
        public string GpuName { get { return _gpuName; } }
        public bool IsClockLocked { get { return _clockLocked; } }

        public NvmlInterop()
        {
            TryInitialize();
        }

        private void TryInitialize()
        {
            try
            {
                if (nvmlInit_v2() != NVML_SUCCESS)
                {
                    return;
                }
                _initialized = true;

                uint count;
                if (nvmlDeviceGetCount_v2(out count) != NVML_SUCCESS || count == 0)
                {
                    return;
                }

                if (nvmlDeviceGetHandleByIndex_v2(0, out _device) != NVML_SUCCESS)
                {
                    _device = IntPtr.Zero;
                    return;
                }

                StringBuilder sb = new StringBuilder(128);
                if (nvmlDeviceGetName(_device, sb, 128) == NVML_SUCCESS)
                {
                    _gpuName = sb.ToString();
                }

                uint maxClk;
                if (nvmlDeviceGetMaxClockInfo(_device, NVML_CLOCK_GRAPHICS, out maxClk) == NVML_SUCCESS)
                {
                    _maxClockMhz = maxClk;
                }
            }
            catch
            {
                _initialized = false;
                _device = IntPtr.Zero;
            }
        }

        public NvidiaGpuSnapshot Poll()
        {
            return Poll(true);
        }

        public NvidiaGpuSnapshot Poll(bool includeProcesses)
        {
            NvidiaGpuSnapshot snap = new NvidiaGpuSnapshot();
            if (!IsAvailable)
            {
                return snap;
            }

            snap.Available = true;
            snap.Name = _gpuName;
            snap.MaxGraphicsClockMhz = _maxClockMhz;

            try
            {
                uint temp;
                if (nvmlDeviceGetTemperature(_device, NVML_TEMPERATURE_GPU, out temp) == NVML_SUCCESS)
                {
                    snap.TemperatureC = temp;
                }

                uint clk;
                if (nvmlDeviceGetClockInfo(_device, NVML_CLOCK_GRAPHICS, out clk) == NVML_SUCCESS)
                {
                    snap.GraphicsClockMhz = clk;
                }

                uint mw;
                if (nvmlDeviceGetPowerUsage(_device, out mw) == NVML_SUCCESS)
                {
                    snap.PowerDrawWatts = mw / 1000.0;
                }

                NvmlUtilization util;
                if (nvmlDeviceGetUtilizationRates(_device, out util) == NVML_SUCCESS)
                {
                    snap.GpuUtilizationPercent = util.Gpu;
                    snap.MemoryUtilizationPercent = util.Memory;
                }

                ulong reasons = 0;
                int rc = -1;
                try
                {
                    rc = nvmlDeviceGetCurrentClocksEventReasons(_device, out reasons);
                }
                catch (EntryPointNotFoundException)
                {
                    rc = nvmlDeviceGetCurrentClocksThrottleReasons(_device, out reasons);
                }

                if (rc == NVML_SUCCESS)
                {
                    DecodeThrottleReasons(reasons, snap);
                }

                if (includeProcesses)
                {
                    CollectRunningProcesses(snap.RunningProcesses);
                }
            }
            catch
            {
                // Keep partial telemetry safe
            }

            return snap;
        }

        public static void DecodeThrottleReasons(ulong reasons, NvidiaGpuSnapshot snap)
        {
            snap.ThrottleReasonsBitmask = reasons;
            snap.IsHwThermalSlowdown = (reasons & NVML_CLOCKS_THROTTLE_REASON_HW_THERMAL_SLOWDOWN) != 0;
            snap.IsSwThermalSlowdown = (reasons & NVML_CLOCKS_THROTTLE_REASON_SW_THERMAL_SLOWDOWN) != 0;
            snap.IsHwSlowdown = (reasons & NVML_CLOCKS_THROTTLE_REASON_HW_SLOWDOWN) != 0;
            bool swPwr = (reasons & NVML_CLOCKS_THROTTLE_REASON_SW_POWER_CAP) != 0;
            bool hwPwr = (reasons & NVML_CLOCKS_THROTTLE_REASON_HW_POWER_BRAKE_SLOWDOWN) != 0;

            // Only flag true HW/SW thermal slowdown unconditionally; generic HW_SLOWDOWN can occur on low power/battery.
            snap.IsThermalThrottling = snap.IsHwThermalSlowdown || snap.IsSwThermalSlowdown;
            snap.IsPowerThrottling = swPwr || hwPwr;

            List<string> active = new List<string>();
            if (snap.IsHwThermalSlowdown) active.Add("HW Thermal Slowdown");
            if (snap.IsSwThermalSlowdown) active.Add("SW Thermal Slowdown");
            if (snap.IsHwSlowdown && !snap.IsHwThermalSlowdown) active.Add("HW Slowdown");
            if (hwPwr) active.Add("HW Power Brake");
            if (swPwr) active.Add("SW Power Cap");

            snap.ThrottleSummary = active.Count > 0 ? string.Join(", ", active.ToArray()) : "None";
        }

        private void CollectRunningProcesses(List<NvmlProcessInfo> output)
        {
            Dictionary<int, NvmlProcessInfo> map = new Dictionary<int, NvmlProcessInfo>();
            QueryProcesses(true, map);
            QueryProcesses(false, map);
            foreach (KeyValuePair<int, NvmlProcessInfo> kv in map)
            {
                output.Add(kv.Value);
            }
        }

        private void QueryProcesses(bool graphics, Dictionary<int, NvmlProcessInfo> map)
        {
            try
            {
                uint count = 32;
                NvmlProcessInfoV2[] arr = new NvmlProcessInfoV2[count];
                int rc = graphics
                    ? nvmlDeviceGetGraphicsRunningProcesses_v3(_device, ref count, arr)
                    : nvmlDeviceGetComputeRunningProcesses_v3(_device, ref count, arr);

                if (rc == NVML_ERROR_INSUFFICIENT_SIZE && count > 0 && count <= 256)
                {
                    arr = new NvmlProcessInfoV2[count];
                    rc = graphics
                        ? nvmlDeviceGetGraphicsRunningProcesses_v3(_device, ref count, arr)
                        : nvmlDeviceGetComputeRunningProcesses_v3(_device, ref count, arr);
                }

                if (rc != NVML_SUCCESS) return;

                for (int i = 0; i < count && i < arr.Length; i++)
                {
                    int pid = (int)arr[i].Pid;
                    if (pid <= 0) continue;

                    long memMb = 0;
                    // On Windows WDDM, NVML often returns ulong.MaxValue (NVML_VALUE_NOT_AVAILABLE)
                    if (arr[i].UsedGpuMemory != ulong.MaxValue && arr[i].UsedGpuMemory < (1UL << 40))
                    {
                        memMb = (long)(arr[i].UsedGpuMemory / (1024UL * 1024UL));
                    }

                    NvmlProcessInfo existing;
                    if (!map.TryGetValue(pid, out existing))
                    {
                        existing = new NvmlProcessInfo { Pid = pid, UsedMemoryMb = memMb };
                        map[pid] = existing;
                    }
                    else if (memMb > existing.UsedMemoryMb)
                    {
                        existing.UsedMemoryMb = memMb;
                    }

                    if (graphics) existing.IsGraphics = true;
                    else existing.IsCompute = true;
                }
            }
            catch
            {
                // Ignore if NVML version lacks _v3 entry point
            }
        }

        public bool SetMaxClockCap(uint maxClockMhz, out string statusMessage)
        {
            if (!IsAvailable)
            {
                statusMessage = "NVIDIA GPU not available via NVML.";
                return false;
            }

            try
            {
                if (maxClockMhz == 0)
                {
                    int rcReset = nvmlDeviceResetGpuLockedClocks(_device);
                    if (rcReset == NVML_SUCCESS)
                    {
                        _clockLocked = false;
                        statusMessage = "NVIDIA GPU clocks unlocked (stock boost).";
                        return true;
                    }
                    statusMessage = "Failed to unlock GPU clocks (NVML code " + rcReset + " - requires Administrator).";
                    return false;
                }

                int rc = nvmlDeviceSetGpuLockedClocks(_device, 210, maxClockMhz);
                if (rc == NVML_SUCCESS)
                {
                    _clockLocked = true;
                    statusMessage = string.Format("NVIDIA GPU capped to {0} MHz (Cool Mode).", maxClockMhz);
                    return true;
                }
                statusMessage = "GPU clock cap requires Administrator privileges (NVML code " + rc + ").";
                return false;
            }
            catch (Exception ex)
            {
                statusMessage = "GPU clock cap error: " + ex.Message;
                return false;
            }
        }

        public void Dispose()
        {
            try
            {
                if (_initialized && _device != IntPtr.Zero && _clockLocked)
                {
                    nvmlDeviceResetGpuLockedClocks(_device);
                    _clockLocked = false;
                }
            }
            catch
            {
            }

            if (_initialized)
            {
                try { nvmlShutdown(); } catch { }
                _initialized = false;
            }
        }
    }
}
