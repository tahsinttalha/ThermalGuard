using System;
using System.Management;
using System.Text;
using ThermalGuard.Config;
using ThermalGuard.Logging;

namespace ThermalGuard.Hardware
{
    public class FanTelemetry
    {
        public bool WmiSupported { get; set; }
        public bool HasControlAccess { get; set; }
        public bool ManualWriteSupported { get; set; }
        public bool ReadSucceeded { get; set; }
        public DateTime ReadTimestampUtc { get; set; }
        public int ReadOpcode { get; set; }
        public string RawFanBytesHex { get; set; }
        public int Fan1Rpm { get; set; }
        public int Fan2Rpm { get; set; }
        public int RpmDelta { get { return (Fan1Rpm >= 0 && Fan2Rpm >= 0) ? Math.Abs(Fan1Rpm - Fan2Rpm) : -1; } }
        public int FanCount { get; set; }
        public int TableMinRpm { get; set; }
        public int TableMaxRpm { get; set; }
        public double BiosTempC { get; set; }
        public uint LastReturnCode { get; set; }
        public FanControlMode ActiveMode { get; set; }
        public string StatusText { get; set; }
        public DateTime LastKeepAlive { get; set; }
        public bool IsPauseActive { get; set; }
        public bool IsPauseIndefinite { get; set; }
        public int PausedFanMask { get; set; }
        public int PauseRemainingSeconds { get; set; }
        public FanUnitHealth Fan1Health { get; set; }
        public FanUnitHealth Fan2Health { get; set; }

        public FanTelemetry()
        {
            Fan1Rpm = -1;
            Fan2Rpm = -1;
            BiosTempC = -1;
            TableMinRpm = -1;
            TableMaxRpm = -1;
            ReadTimestampUtc = DateTime.MinValue;
            RawFanBytesHex = "";
            StatusText = "Initializing HP BIOS WMI...";
            Fan1Health = new FanUnitHealth(1);
            Fan2Health = new FanUnitHealth(2);
        }

        public FanTelemetry Clone()
        {
            FanTelemetry copy = new FanTelemetry();
            copy.WmiSupported = WmiSupported;
            copy.HasControlAccess = HasControlAccess;
            copy.ManualWriteSupported = ManualWriteSupported;
            copy.ReadSucceeded = ReadSucceeded;
            copy.ReadTimestampUtc = ReadTimestampUtc;
            copy.ReadOpcode = ReadOpcode;
            copy.RawFanBytesHex = RawFanBytesHex;
            copy.Fan1Rpm = Fan1Rpm;
            copy.Fan2Rpm = Fan2Rpm;
            copy.FanCount = FanCount;
            copy.TableMinRpm = TableMinRpm;
            copy.TableMaxRpm = TableMaxRpm;
            copy.BiosTempC = BiosTempC;
            copy.LastReturnCode = LastReturnCode;
            copy.ActiveMode = ActiveMode;
            copy.StatusText = StatusText;
            copy.LastKeepAlive = LastKeepAlive;
            copy.IsPauseActive = IsPauseActive;
            copy.IsPauseIndefinite = IsPauseIndefinite;
            copy.PausedFanMask = PausedFanMask;
            copy.PauseRemainingSeconds = PauseRemainingSeconds;
            copy.Fan1Health = Fan1Health;
            copy.Fan2Health = Fan2Health;
            return copy;
        }
    }

    /// <summary>
    /// Thread-safe HP OMEN / Victus BIOS WMI controller (root\wmi -> hpqBIntM).
    /// Checks BIOS rwReturnCode honestly, caches WMI class metadata to minimize overhead,
    /// probes Victus S (0x2D/0x2E/0x2F) and legacy (0x11) opcodes, and only keeps alive
    /// manual fan overrides when BIOS actually accepts them (rc == 0).
    /// </summary>
    public class HpBiosFanController : IFanBackend
    {
        private const uint CMD_OMEN = 0x20008;
        private const uint TYPE_GET_FAN_COUNT = 0x10;
        private const uint TYPE_GET_FAN_SPEED_LEGACY = 0x11;
        private const uint TYPE_SET_THERMAL_PROFILE = 0x1A;
        private const uint TYPE_GET_TEMP = 0x23;
        private const uint TYPE_GET_MAX_FAN = 0x26;
        private const uint TYPE_SET_MAX_FAN = 0x27;
        private const uint TYPE_GET_FAN_LEVEL = 0x2D;
        private const uint TYPE_SET_FAN_LEVEL = 0x2E;
        private const uint TYPE_GET_FAN_TABLE = 0x2F;

        // "SECU" signature bytes expected by HP BIOS WMI
        private static readonly byte[] SignSecu = new byte[] { 0x53, 0x45, 0x43, 0x55 };

        private readonly object _wmiLock = new object();
        private ManagementScope _wmiScope;
        private ManagementObject _biosInstance;
        private ManagementClass _dataInClass;
        private string _boardProduct = "Unknown";
        private string _systemModel = "Unknown";
        private bool _wmiAvailable;
        private bool _wmiAccessDenied;
        private int _fanCount = 2;
        private FanControlMode _currentMode = FanControlMode.BiosAuto;
        private int _targetFan1Level = 16;
        private int _targetFan2Level = 16;
        private DateTime _lastKeepAlive = DateTime.MinValue;
        private string _lastStatus = "Not initialized";
        private uint _lastReturnCode;
        private double _lastBiosTempC = -1;

        // Timed / Indefinite Quiet Pause (fan-off) state — NEVER persisted across restarts for safety
        private bool _pauseActive;
        private bool _pauseIndefinite;
        private int _pausedFanMask; // bit 0 = Fan 1 (CPU), bit 1 = Fan 2 (GPU)
        private byte _pauseByte1;
        private byte _pauseByte2;
        private DateTime _pauseEndsUtc = DateTime.MinValue;
        private FanControlMode _prePauseMode = FanControlMode.BiosAuto;

        // Detected capabilities (avoids spamming unsupported opcodes every poll)
        private int _fanReadOpcode = 0x2D; // 0x2D (Victus S), 0x11 (Legacy), 0 (unsupported)
        private bool _tempQuerySupported = true;
        private bool _manualWriteSupported = true; // cleared if 0x2E explicitly returns non-zero error
        private int _tableMinLevel = -1; // in 100s RPM (only set from valid multi-entry 0x2F table)
        private int _tableMaxLevel = -1; // in 100s RPM
        private string _rawTableHex = "";
        private string _diagSummary = "Not probed yet.";

        // Passive readback verification state for manual 0x2E writes
        private bool _hasPendingVerify;
        private bool _verifyLoggedForCurrentWrite;
        private int _pendingTargetLvl1;
        private int _pendingTargetLvl2;
        private DateTime _pendingVerifySinceUtc = DateTime.MinValue;
        private string _manualVerifyNote = "";

        public LaptopVendor Vendor { get { return LaptopVendor.HP; } }
        public string VendorDisplayName { get { return "HP"; } }
        public string BackendName { get { return "HP BIOS WMI"; } }
        public bool IsDirectFanControlSupported { get { return _wmiAvailable; } }

        public bool IsWmiAvailable { get { return _wmiAvailable; } }
        public bool IsAccessDenied { get { return _wmiAccessDenied; } }
        public bool ManualWriteSupported { get { return _wmiAvailable && _manualWriteSupported; } }
        public string BoardProduct { get { return _boardProduct; } }
        public string SystemModel { get { return _systemModel; } }
        public FanControlMode CurrentMode { get { return _currentMode; } }
        public string LastStatus { get { return _lastStatus; } }
        public uint LastReturnCode { get { return _lastReturnCode; } }
        public int TableMinRpm { get { return _tableMinLevel > 0 ? _tableMinLevel * 100 : -1; } }
        public int TableMaxRpm { get { return _tableMaxLevel > 0 ? _tableMaxLevel * 100 : -1; } }
        public int EffectiveMinManualRpm { get { return GetEffectiveMinLevel() * 100; } }
        public int EffectiveMaxManualRpm { get { return GetEffectiveMaxLevel() * 100; } }
        public string RawTableHex { get { return _rawTableHex; } }
        public string ManualVerifyNote { get { return _manualVerifyNote; } }
        public string DiagnosticSummary { get { return _diagSummary; } }
        public bool IsPauseActive { get { return _pauseActive; } }
        public bool IsPauseIndefinite { get { return _pauseActive && _pauseIndefinite; } }
        public int PausedFanMask { get { return _pauseActive ? _pausedFanMask : 0; } }
        public int PauseRemainingSeconds
        {
            get
            {
                if (!_pauseActive || _pauseIndefinite) return 0;
                double rem = (_pauseEndsUtc - DateTime.UtcNow).TotalSeconds;
                return rem > 0 ? (int)Math.Ceiling(rem) : 0;
            }
        }

        public static string FormatPauseRemaining(int remainingSeconds, bool indefinite)
        {
            if (indefinite) return "∞";
            if (remainingSeconds < 0) remainingSeconds = 0;
            if (remainingSeconds >= 3600)
            {
                int hrs = remainingSeconds / 3600;
                int mins = (remainingSeconds % 3600) / 60;
                int secs = remainingSeconds % 60;
                return string.Format("{0}:{1:00}:{2:00}", hrs, mins, secs);
            }
            return string.Format("{0:00}:{1:00}", remainingSeconds / 60, remainingSeconds % 60);
        }

        public HpBiosFanController()
        {
            DetectSystemAndWmi();
        }

        private void DetectSystemAndWmi()
        {
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Manufacturer, Model FROM Win32_ComputerSystem"))
                {
                    foreach (ManagementObject obj in s.Get())
                    {
                        _systemModel = string.Format("{0} {1}", obj["Manufacturer"], obj["Model"]).Trim();
                        break;
                    }
                }
            }
            catch { }

            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Product FROM Win32_BaseBoard"))
                {
                    foreach (ManagementObject obj in s.Get())
                    {
                        _boardProduct = Convert.ToString(obj["Product"]);
                        break;
                    }
                }
            }
            catch { }

            try
            {
                _wmiScope = new ManagementScope(@"\\.\root\wmi");
                _wmiScope.Connect();

                using (ManagementClass cls = new ManagementClass(_wmiScope, new ManagementPath("hpqBIntM"), null))
                {
                    foreach (ManagementObject inst in cls.GetInstances())
                    {
                        _biosInstance = inst;
                        _wmiAvailable = true;
                        break;
                    }
                }

                if (_wmiAvailable)
                {
                    _dataInClass = new ManagementClass(_wmiScope, new ManagementPath("hpqBDataIn"), null);
                    _lastStatus = "HP BIOS WMI connected (" + _boardProduct + ")";
                    ProbeCapabilitiesInternal();
                }
                else
                {
                    _lastStatus = "Admin required for HP BIOS fan control";
                    _diagSummary = "WMI instance hpqBIntM unavailable (run as Administrator).";
                }
            }
            catch (UnauthorizedAccessException)
            {
                _wmiAvailable = false;
                _wmiAccessDenied = true;
                _lastStatus = "Admin required for HP BIOS fan control";
                _diagSummary = "Access denied to root\\wmi (run as Administrator).";
            }
            catch (ManagementException mex)
            {
                _wmiAvailable = false;
                if (mex.ErrorCode == ManagementStatus.AccessDenied)
                {
                    _wmiAccessDenied = true;
                    _lastStatus = "Admin required for HP BIOS fan control";
                    _diagSummary = "Access denied to root\\wmi (run as Administrator).";
                }
                else
                {
                    _lastStatus = "HP BIOS WMI unavailable: " + mex.Message;
                    _diagSummary = _lastStatus;
                }
            }
            catch (Exception ex)
            {
                _wmiAvailable = false;
                _lastStatus = "HP BIOS WMI unavailable: " + ex.Message;
                _diagSummary = _lastStatus;
            }
        }

        private void ProbeCapabilitiesInternal()
        {
            StringBuilder sb = new StringBuilder();
            byte[] outData;
            uint rc;

            // Fan count (0x10)
            bool okCount = InvokeBios("hpqBIOSInt128", CMD_OMEN, TYPE_GET_FAN_COUNT, new byte[4], out outData, out rc);
            if (okCount && outData != null && outData.Length > 0 && outData[0] >= 1 && outData[0] <= 4)
            {
                _fanCount = outData[0];
            }
            sb.AppendFormat("0x10(Count) rc={0} val={1}; ", rc, _fanCount);

            // Victus S fan speed read (0x2D) vs Legacy (0x11)
            bool ok2D = InvokeBios("hpqBIOSInt128", CMD_OMEN, TYPE_GET_FAN_LEVEL, new byte[4], out outData, out rc);
            if (ok2D && outData != null && outData.Length >= 2)
            {
                _fanReadOpcode = 0x2D;
                sb.AppendFormat("0x2D(FanLvl) rc=0 [{0},{1}]; ", outData[0] * 100, outData[1] * 100);
            }
            else
            {
                uint rc2D = rc;
                bool ok11 = InvokeBios("hpqBIOSInt128", CMD_OMEN, TYPE_GET_FAN_SPEED_LEGACY, new byte[4], out outData, out rc);
                if (ok11 && outData != null && outData.Length >= 2)
                {
                    _fanReadOpcode = 0x11;
                    sb.AppendFormat("0x2D rc={0}; 0x11(Legacy) rc=0 [{1}]; ", rc2D, FormatHex(outData, 6));
                }
                else
                {
                    _fanReadOpcode = 0;
                    sb.AppendFormat("0x2D rc={0}; 0x11 rc={1}; ", rc2D, rc);
                }
            }

            // Fan table (0x2F) - extracts exact minimum/maximum supported RPM levels on Victus S
            bool ok2F = InvokeBios("hpqBIOSInt128", CMD_OMEN, TYPE_GET_FAN_TABLE, new byte[4], out outData, out rc);
            if (ok2F && outData != null && outData.Length >= 6)
            {
                _rawTableHex = FormatHex(outData, 8);
                ParseFanTable(outData);
                sb.AppendFormat("0x2F(Table) rc=0 min={0} max={1} hex={2}; ",
                    _tableMinLevel > 0 ? (_tableMinLevel * 100).ToString() : "?",
                    _tableMaxLevel > 0 ? (_tableMaxLevel * 100).ToString() : "?",
                    FormatHex(outData, 16));
            }
            else
            {
                _rawTableHex = "";
                sb.AppendFormat("0x2F(Table) rc={0}; ", rc);
            }

            // BIOS temp query (0x23)
            bool ok23 = InvokeBios("hpqBIOSInt128", CMD_OMEN, TYPE_GET_TEMP, new byte[4], out outData, out rc);
            if (ok23 && outData != null && outData.Length >= 1 && outData[0] > 10 && outData[0] < 120)
            {
                _tempQuerySupported = true;
                _lastBiosTempC = outData[0];
                sb.AppendFormat("0x23(Temp) rc=0 {0}C", outData[0]);
            }
            else
            {
                _tempQuerySupported = false;
                sb.AppendFormat("0x23(Temp) rc={0}", rc);
            }

            _diagSummary = sb.ToString();
            ThermalLogger.Info("HP BIOS probe (" + _boardProduct + "): " + _diagSummary);
        }

        public static bool TryParseFanTableRange(byte[] data, out int minLevel, out int maxLevel)
        {
            minLevel = -1;
            maxLevel = -1;
            // HP Victus S fan table format (per Linux hp-wmi):
            // header: [num_entries, unknown] followed by entries of (cpuRpm/100, gpuRpm/100, noise_db).
            // Some Victus 15 boards (e.g. 8DCD) return stubbed bytes like [01, 0C, 18, 00, 00, ...]
            // which MUST NOT be treated as a 2400 RPM minimum floor!
            if (data == null || data.Length < 8) return false;

            int declaredEntries = data[0];
            if (declaredEntries < 2 || declaredEntries > 20)
            {
                // Fallback only if byte[1] holds a valid multi-entry count and entries are actually populated
                declaredEntries = (data[1] >= 2 && data[1] <= 20) ? data[1] : 0;
            }
            if (declaredEntries < 2) return false;

            int minNonZero = int.MaxValue;
            int maxVal = 0;
            int validEntries = 0;
            int offset = 2;
            for (int i = 0; i < declaredEntries && offset + 2 < data.Length; i++)
            {
                int cpuLvl = data[offset];
                int gpuLvl = data[offset + 1];
                bool entryValid = false;
                if (cpuLvl >= 12 && cpuLvl <= 65)
                {
                    if (cpuLvl < minNonZero) minNonZero = cpuLvl;
                    if (cpuLvl > maxVal) maxVal = cpuLvl;
                    entryValid = true;
                }
                if (gpuLvl >= 12 && gpuLvl <= 65)
                {
                    if (gpuLvl < minNonZero) minNonZero = gpuLvl;
                    if (gpuLvl > maxVal) maxVal = gpuLvl;
                    entryValid = true;
                }
                if (entryValid) validEntries++;
                offset += 3;
            }

            // Require at least 2 real entries spanning a range so stubbed single-byte tables
            // never clamp custom RPM sliders up to 2400 RPM.
            if (validEntries >= 2 && minNonZero != int.MaxValue && maxVal > minNonZero)
            {
                minLevel = minNonZero;
                maxLevel = maxVal;
                return true;
            }
            return false;
        }

        private void ParseFanTable(byte[] data)
        {
            _tableMinLevel = -1;
            _tableMaxLevel = -1;
            try
            {
                int minLvl, maxLvl;
                if (TryParseFanTableRange(data, out minLvl, out maxLvl))
                {
                    _tableMinLevel = minLvl;
                    _tableMaxLevel = maxLvl;
                }
            }
            catch { }
        }

        public string RunDiagnosticProbe()
        {
            if (!_wmiAvailable)
            {
                return _diagSummary;
            }
            ProbeCapabilitiesInternal();
            return _diagSummary;
        }

        private bool InvokeBios(string methodName, uint command, uint commandType, byte[] payload, out byte[] outData, out uint returnCode)
        {
            bool ok = InvokeBiosOnce(methodName, command, commandType, payload, out outData, out returnCode);
            // Some HP BIOS builds return rc=5 (invalid input size) when expecting empty payload on read queries
            if (!ok && returnCode == 5 && payload != null && payload.Length > 0 && methodName != "hpqBIOSInt0")
            {
                ok = InvokeBiosOnce(methodName, command, commandType, new byte[0], out outData, out returnCode);
            }
            _lastReturnCode = returnCode;
            return ok;
        }

        private bool InvokeBiosOnce(string methodName, uint command, uint commandType, byte[] payload, out byte[] outData, out uint returnCode)
        {
            outData = null;
            returnCode = 0xFFFFFFFF;

            if (!_wmiAvailable || _biosInstance == null || _dataInClass == null)
            {
                return false;
            }

            lock (_wmiLock)
            {
                try
                {
                    using (ManagementObject dataIn = _dataInClass.CreateInstance())
                    {
                        dataIn["Sign"] = SignSecu;
                        dataIn["Command"] = command;
                        dataIn["CommandType"] = commandType;
                        dataIn["Size"] = (uint)(payload != null ? payload.Length : 0);
                        dataIn["hpqBData"] = payload ?? new byte[0];

                        using (ManagementBaseObject inParams = _biosInstance.GetMethodParameters(methodName))
                        {
                            inParams["InData"] = dataIn;
                            using (ManagementBaseObject result = _biosInstance.InvokeMethod(methodName, inParams, null))
                            {
                                if (result == null) return false;
                                ManagementBaseObject outObj = result["OutData"] as ManagementBaseObject;
                                if (outObj == null) return false;

                                object rcObj = outObj["rwReturnCode"];
                                if (rcObj != null) returnCode = Convert.ToUInt32(rcObj);

                                if (methodName != "hpqBIOSInt0")
                                {
                                    outData = outObj["Data"] as byte[];
                                }
                                // CRITICAL FIX: HP BIOS only succeeded when rwReturnCode == 0!
                                return returnCode == 0;
                            }
                        }
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    _wmiAccessDenied = true;
                    _lastStatus = "Access denied: Run as Administrator for HP BIOS fan control.";
                    return false;
                }
                catch (ManagementException mex)
                {
                    if (mex.ErrorCode == ManagementStatus.AccessDenied)
                    {
                        _wmiAccessDenied = true;
                        _lastStatus = "Access denied: Run as Administrator for HP BIOS fan control.";
                    }
                    else
                    {
                        _lastStatus = "HP BIOS error (0x" + commandType.ToString("X2") + "): " + mex.Message;
                    }
                    return false;
                }
                catch (Exception ex)
                {
                    _lastStatus = "HP BIOS error: " + ex.Message;
                    return false;
                }
            }
        }

        public FanTelemetry Poll()
        {
            return Poll(true);
        }

        public FanTelemetry Poll(bool pollBiosTemp)
        {
            FanTelemetry t = new FanTelemetry();
            t.WmiSupported = _wmiAvailable;
            t.HasControlAccess = _wmiAvailable && !_wmiAccessDenied;
            t.ManualWriteSupported = _wmiAvailable && _manualWriteSupported;
            t.FanCount = _fanCount;
            t.TableMinRpm = TableMinRpm;
            t.TableMaxRpm = TableMaxRpm;
            t.BiosTempC = _lastBiosTempC;
            t.LastReturnCode = _lastReturnCode;
            t.ActiveMode = _currentMode;
            t.LastKeepAlive = _lastKeepAlive;
            t.StatusText = _lastStatus;

            if (!_wmiAvailable)
            {
                return t;
            }

            byte[] fanData;
            uint rc;

            // 1. Query fan RPM using detected working opcode only (100% read-only; never spins fans up)
            if (_fanReadOpcode == 0x2D)
            {
                if (InvokeBios("hpqBIOSInt128", CMD_OMEN, TYPE_GET_FAN_LEVEL, new byte[4], out fanData, out rc))
                {
                    if (fanData != null && fanData.Length >= 2)
                    {
                        t.Fan1Rpm = fanData[0] * 100;
                        t.Fan2Rpm = (_fanCount >= 2 || fanData[1] > 0) ? fanData[1] * 100 : -1;
                        t.ReadSucceeded = true;
                        t.ReadTimestampUtc = DateTime.UtcNow;
                        t.ReadOpcode = 0x2D;
                        t.RawFanBytesHex = FormatHex(fanData, 4);
                    }
                }
            }
            else if (_fanReadOpcode == 0x11)
            {
                if (InvokeBios("hpqBIOSInt128", CMD_OMEN, TYPE_GET_FAN_SPEED_LEGACY, new byte[4], out fanData, out rc))
                {
                    if (fanData != null && fanData.Length >= 4)
                    {
                        // Legacy format can be u16 LE or byte * 100
                        int r1 = fanData[0] | (fanData[1] << 8);
                        int r2 = fanData[2] | (fanData[3] << 8);
                        t.Fan1Rpm = (r1 > 100 && r1 < 10000) ? r1 : fanData[0] * 100;
                        int parsed2 = (r2 > 100 && r2 < 10000) ? r2 : fanData[1] * 100;
                        t.Fan2Rpm = (_fanCount >= 2 || parsed2 > 0) ? parsed2 : -1;
                        t.ReadSucceeded = true;
                        t.ReadTimestampUtc = DateTime.UtcNow;
                        t.ReadOpcode = 0x11;
                        t.RawFanBytesHex = FormatHex(fanData, 6);
                    }
                    else if (fanData != null && fanData.Length >= 2)
                    {
                        t.Fan1Rpm = fanData[0] * 100;
                        t.Fan2Rpm = (_fanCount >= 2 || fanData[1] > 0) ? fanData[1] * 100 : -1;
                        t.ReadSucceeded = true;
                        t.ReadTimestampUtc = DateTime.UtcNow;
                        t.ReadOpcode = 0x11;
                        t.RawFanBytesHex = FormatHex(fanData, 4);
                    }
                }
            }

            // 2. Query BIOS temperature sensor (0x23) only occasionally to reduce SMM interrupts
            if (pollBiosTemp && _tempQuerySupported)
            {
                byte[] tempData;
                if (InvokeBios("hpqBIOSInt128", CMD_OMEN, TYPE_GET_TEMP, new byte[4], out tempData, out rc))
                {
                    if (tempData != null && tempData.Length >= 1 && tempData[0] > 10 && tempData[0] < 120)
                    {
                        _lastBiosTempC = tempData[0];
                        t.BiosTempC = _lastBiosTempC;
                    }
                }
            }

            // 3. Passive readback check after manual 0x2E write (~8s for RPM changes, ~12s coast-down for Quiet Pause)
            double settleSec = _pauseActive ? 12.0 : 8.0;
            if (_hasPendingVerify && t.ReadSucceeded &&
                (DateTime.UtcNow - _pendingVerifySinceUtc).TotalSeconds >= settleSec)
            {
                VerifyManualReadback(t);
            }

            // 4. Keep-alive refresh every 60s ONLY when BIOS actually accepted manual writes (rc == 0)
            // (HP Victus/OMEN EC watchdog resets manual fan override after ~120s)
            if (_manualWriteSupported && (DateTime.UtcNow - _lastKeepAlive).TotalSeconds >= 60)
            {
                if (_pauseActive)
                {
                    uint keepRc;
                    ApplyFanLevelInternal(_pauseByte1, _pauseByte2, out keepRc, false);
                }
                else if (_currentMode == FanControlMode.MinimumBearingSaver)
                {
                    byte minLvl = GetMinimumManualLevelByte();
                    uint keepRc;
                    ApplyFanLevelInternal(minLvl, minLvl, out keepRc, false);
                }
                else if (_currentMode == FanControlMode.CustomLowRpm)
                {
                    byte l1 = ClampCustomLevelByte(_targetFan1Level);
                    byte l2 = ClampCustomLevelByte(_targetFan2Level);
                    uint keepRc;
                    ApplyFanLevelInternal(l1, l2, out keepRc, false);
                }
            }

            t.ActiveMode = _currentMode;
            t.LastKeepAlive = _lastKeepAlive;
            t.LastReturnCode = _lastReturnCode;
            t.ManualWriteSupported = _manualWriteSupported;
            t.IsPauseActive = _pauseActive;
            t.PausedFanMask = _pauseActive ? _pausedFanMask : 0;
            t.PauseRemainingSeconds = PauseRemainingSeconds;
            t.StatusText = _lastStatus;
            return t;
        }

        private void VerifyManualReadback(FanTelemetry t)
        {
            int tgt1 = _pendingTargetLvl1 * 100;
            int tgt2 = _pendingTargetLvl2 * 100;

            bool f1Paused = _pauseActive && (_pausedFanMask & 1) != 0;
            bool f2Paused = _pauseActive && (_pausedFanMask & 2) != 0;

            bool f1Ok = f1Paused
                ? (t.Fan1Rpm >= 0 && t.Fan1Rpm <= 400)
                : (t.Fan1Rpm >= 0 && Math.Abs(t.Fan1Rpm - tgt1) <= 400);
            bool f2Ok = (t.Fan2Rpm < 0) || (f2Paused
                ? (t.Fan2Rpm <= 400)
                : Math.Abs(t.Fan2Rpm - tgt2) <= 400);

            string tgtDesc = string.Format("{0}/{1}", f1Paused ? "OFF" : tgt1.ToString(), f2Paused ? "OFF" : tgt2.ToString());
            string rbDesc = string.Format("{0}/{1}", t.Fan1Rpm, t.Fan2Rpm >= 0 ? t.Fan2Rpm.ToString() : "-");

            if (f1Ok && f2Ok)
            {
                _hasPendingVerify = false;
                _manualVerifyNote = _pauseActive
                    ? string.Format("Verified: Quiet Pause active ({0} RPM).", rbDesc)
                    : string.Format("Verified: BIOS holding {0} RPM (target {1}).", rbDesc, tgtDesc);
                _lastStatus = _manualVerifyNote;
                if (!_verifyLoggedForCurrentWrite)
                {
                    _verifyLoggedForCurrentWrite = true;
                    ThermalLogger.Info("Fan 0x2E verify OK: target=[" + tgtDesc + "] readback=[" + rbDesc + "]");
                }
            }
            else
            {
                // Keep watching passively without spamming 0x2E retries; log once honestly.
                if (!_verifyLoggedForCurrentWrite)
                {
                    _verifyLoggedForCurrentWrite = true;
                    if (_pauseActive)
                    {
                        _manualVerifyNote = string.Format(
                            "Off target [{0}] sent (rc=0), but BIOS reports {1} RPM — board {2} may enforce a min RPM floor instead of 0 RPM.",
                            tgtDesc, rbDesc, _boardProduct);
                    }
                    else
                    {
                        _manualVerifyNote = string.Format(
                            "Target [{0}] RPM sent (rc=0), but BIOS reports {1} RPM — board {2} may clamp min RPM or ignore 0x2E.",
                            tgtDesc, rbDesc, _boardProduct);
                    }
                    _lastStatus = _manualVerifyNote;
                    ThermalLogger.Info(string.Format(
                        "Fan 0x2E verify mismatch: target=[{0}] readback=[{1}] pauseMask={2} board={3}",
                        tgtDesc, rbDesc, _pausedFanMask, _boardProduct));
                }
                if ((DateTime.UtcNow - _pendingVerifySinceUtc).TotalSeconds >= 25.0)
                {
                    _hasPendingVerify = false;
                }
            }
        }

        private int GetEffectiveMinLevel()
        {
            if (_tableMinLevel >= 12 && _tableMinLevel <= 28 && _tableMaxLevel > _tableMinLevel)
            {
                return _tableMinLevel;
            }
            return 12; // 1200 RPM safe fallback when 0x2F table is stubbed/unavailable
        }

        private int GetEffectiveMaxLevel()
        {
            if (_tableMaxLevel >= 30 && _tableMaxLevel <= 65 && _tableMaxLevel > _tableMinLevel)
            {
                return _tableMaxLevel;
            }
            return 45; // 4500 RPM conservative cap
        }

        private byte GetMinimumManualLevelByte()
        {
            // IMPORTANT: On HP Victus S (0x2E), {0x00, 0x00} relinquishes control back to AUTO!
            // Use the lowest non-zero RPM from a valid multi-entry BIOS fan table (0x2F),
            // or 1600 RPM safe floor (gentler than typical 2000-2200 RPM idle).
            if (_tableMinLevel >= 12 && _tableMinLevel <= 28 && _tableMaxLevel > _tableMinLevel)
            {
                return (byte)_tableMinLevel;
            }
            return 16; // 1600 RPM gentle floor
        }

        public byte ClampCustomLevelByte(int requested)
        {
            if (requested <= 0) return 0; // explicit release to auto
            int minLvl = GetEffectiveMinLevel();
            int maxLvl = GetEffectiveMaxLevel();
            return (byte)Math.Max(minLvl, Math.Min(maxLvl, requested));
        }

        public bool SetMode(FanControlMode mode, int customLevelHundredsRpm, out string message)
        {
            return SetMode(mode, customLevelHundredsRpm, customLevelHundredsRpm, out message);
        }

        public bool SetMode(FanControlMode mode, int fan1LevelHundredsRpm, int fan2LevelHundredsRpm, out string message)
        {
            _targetFan1Level = Math.Max(0, Math.Min(45, fan1LevelHundredsRpm));
            _targetFan2Level = Math.Max(0, Math.Min(45, fan2LevelHundredsRpm));
            _pauseActive = false;
            _pauseIndefinite = false;
            _pausedFanMask = 0;

            if (!_wmiAvailable)
            {
                _currentMode = mode;
                message = "Admin required for HP BIOS fan control (CPU/GPU heat caps still active).";
                _lastStatus = message;
                return false;
            }

            byte[] outData;
            uint rc = 0;
            uint rcFan = 0;
            bool ok = false;

            switch (mode)
            {
                case FanControlMode.BiosAuto:
                    _hasPendingVerify = false;
                    _manualVerifyNote = "";
                    InvokeBios("hpqBIOSInt0", CMD_OMEN, TYPE_SET_MAX_FAN, new byte[] { 0x00 }, out outData, out rc);
                    if (_manualWriteSupported)
                    {
                        // {0x00, 0x00} releases manual override back to BIOS automatic curve on Victus S
                        ApplyFanLevelInternal(0x00, 0x00, out rcFan, false);
                    }
                    ok = InvokeBios("hpqBIOSInt0", CMD_OMEN, TYPE_SET_THERMAL_PROFILE, new byte[] { 0xFF, 0x30 }, out outData, out rc);
                    if (!ok)
                    {
                        ok = InvokeBios("hpqBIOSInt0", CMD_OMEN, TYPE_SET_THERMAL_PROFILE, new byte[] { 0xFF, 0x00 }, out outData, out rc);
                    }
                    _currentMode = FanControlMode.BiosAuto;
                    message = ok
                        ? "HP BIOS Auto (Balanced) active."
                        : string.Format("BIOS Auto sent (profile rc={0}, fan rc={1}).", rc, rcFan);
                    break;

                case FanControlMode.QuietProfile:
                    _hasPendingVerify = false;
                    _manualVerifyNote = "";
                    InvokeBios("hpqBIOSInt0", CMD_OMEN, TYPE_SET_MAX_FAN, new byte[] { 0x00 }, out outData, out rc);
                    if (_manualWriteSupported)
                    {
                        ApplyFanLevelInternal(0x00, 0x00, out rcFan, false);
                    }
                    ok = InvokeBios("hpqBIOSInt0", CMD_OMEN, TYPE_SET_THERMAL_PROFILE, new byte[] { 0xFF, 0x50 }, out outData, out rc);
                    if (!ok)
                    {
                        ok = InvokeBios("hpqBIOSInt0", CMD_OMEN, TYPE_SET_THERMAL_PROFILE, new byte[] { 0xFF, 0x01 }, out outData, out rc);
                    }
                    _currentMode = FanControlMode.QuietProfile;
                    message = ok
                        ? "HP Quiet / Eco thermal profile active (rc=0)."
                        : string.Format("Quiet profile rejected by BIOS (rc={0}) — using software heat caps.", rc);
                    break;

                case FanControlMode.MinimumBearingSaver:
                    InvokeBios("hpqBIOSInt0", CMD_OMEN, TYPE_SET_MAX_FAN, new byte[] { 0x00 }, out outData, out rc);
                    bool quietOk = InvokeBios("hpqBIOSInt0", CMD_OMEN, TYPE_SET_THERMAL_PROFILE, new byte[] { 0xFF, 0x50 }, out outData, out rc);
                    if (!quietOk)
                    {
                        quietOk = InvokeBios("hpqBIOSInt0", CMD_OMEN, TYPE_SET_THERMAL_PROFILE, new byte[] { 0xFF, 0x01 }, out outData, out rc);
                    }

                    byte minLvl = GetMinimumManualLevelByte();
                    bool fanOk = ApplyFanLevelInternal(minLvl, minLvl, out rcFan, true);
                    if (fanOk)
                    {
                        _manualWriteSupported = true;
                        ok = true;
                        _currentMode = FanControlMode.MinimumBearingSaver;
                        message = string.Format("Minimum Fan ({0} RPM) requested (rc=0, verifying readback in ~8s).", minLvl * 100);
                    }
                    else
                    {
                        _hasPendingVerify = false;
                        // BIOS refused 0x2E manual RPM override — be completely honest & stop keep-alive spam!
                        _manualWriteSupported = false;
                        _currentMode = quietOk ? FanControlMode.QuietProfile : FanControlMode.MinimumBearingSaver;
                        ok = quietOk;
                        message = quietOk
                            ? string.Format("BIOS locked manual RPM (0x2E rc={0}) · Quiet profile active.", rcFan)
                            : string.Format("BIOS rejected manual RPM (0x2E rc={0}, 0x1A rc={1}) · Using heat caps.", rcFan, rc);
                    }
                    break;

                case FanControlMode.CustomLowRpm:
                    InvokeBios("hpqBIOSInt0", CMD_OMEN, TYPE_SET_MAX_FAN, new byte[] { 0x00 }, out outData, out rc);
                    byte targetLvl1 = ClampCustomLevelByte(_targetFan1Level);
                    byte targetLvl2 = ClampCustomLevelByte(_targetFan2Level);
                    bool releaseBoth = (targetLvl1 == 0 && targetLvl2 == 0);
                    ok = ApplyFanLevelInternal(targetLvl1, targetLvl2, out rcFan, !releaseBoth);
                    if (ok)
                    {
                        _manualWriteSupported = true;
                        _currentMode = FanControlMode.CustomLowRpm;
                        if (releaseBoth)
                        {
                            _hasPendingVerify = false;
                            _manualVerifyNote = "";
                            message = "Fans released to BIOS Auto (rc=0).";
                        }
                        else
                        {
                            message = string.Format("Custom fans requested: F1 {0} / F2 {1} RPM (rc=0, verifying in ~8s).",
                                targetLvl1 * 100, targetLvl2 * 100);
                        }
                    }
                    else
                    {
                        _hasPendingVerify = false;
                        _manualWriteSupported = false;
                        _currentMode = FanControlMode.CustomLowRpm;
                        message = string.Format("BIOS rejected custom F1={0}/F2={1} RPM (0x2E rc={2}).",
                            targetLvl1 * 100, targetLvl2 * 100, rcFan);
                    }
                    break;

                case FanControlMode.EmergencyFailsafe:
                    _hasPendingVerify = false;
                    _manualVerifyNote = "";
                    if (_manualWriteSupported)
                    {
                        ApplyFanLevelInternal(0x00, 0x00, out rcFan, false);
                    }
                    InvokeBios("hpqBIOSInt0", CMD_OMEN, TYPE_SET_THERMAL_PROFILE, new byte[] { 0xFF, 0x30 }, out outData, out rc);
                    ok = InvokeBios("hpqBIOSInt0", CMD_OMEN, TYPE_SET_MAX_FAN, new byte[] { 0x01 }, out outData, out rc);
                    _currentMode = FanControlMode.EmergencyFailsafe;
                    message = "Emergency Failsafe: released fan override to protect hardware.";
                    ThermalLogger.Alert(message);
                    break;

                default:
                    message = "Unknown fan mode.";
                    break;
            }

            _lastStatus = message;
            ThermalLogger.Info("Fan mode -> " + mode + ": " + message);
            return ok;
        }

        public static byte[] ComputeTimedOffPayload(bool offFan1, bool offFan2, byte fallbackLvl1, byte fallbackLvl2)
        {
            // Verified on HP Victus 15 (Board 8DCD):
            //   0x00 releases that fan to BIOS Auto (~2000 RPM) — NOT Off!
            //   0x01 (100 RPM) actually commands spin-down / ultra-low / off (confirmed: [1,1] dropped fans to [1000,300] RPM in 9s).
            return new byte[]
            {
                offFan1 ? (byte)0x01 : fallbackLvl1,
                offFan2 ? (byte)0x01 : fallbackLvl2
            };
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
            if (!offFan1 && !offFan2)
            {
                message = "Select Fan 1, Fan 2, or Both to pause.";
                return false;
            }
            if (!_wmiAvailable)
            {
                message = "Admin required to pause fans via HP BIOS WMI.";
                return false;
            }
            if (!_manualWriteSupported)
            {
                message = "Manual 0x2E fan writes are locked on this BIOS.";
                return false;
            }
            if (cpuTempC >= cpuResumeLimitC - 6.0 || (gpuTempC > 0 && gpuTempC >= gpuResumeLimitC - 6.0))
            {
                message = string.Format("Too warm to pause fans (CPU {0:0}°C / GPU {1:0}°C) — cool below {2:0}°/{3:0}°C first.",
                    cpuTempC, gpuTempC, cpuResumeLimitC - 6.0, gpuResumeLimitC - 6.0);
                _lastStatus = message;
                return false;
            }

            bool indefinite = durationSeconds <= 0;
            int clampedSec = indefinite ? 0 : Math.Max(30, Math.Min(86400, durationSeconds));
            byte lvl1 = ClampCustomLevelByte(_targetFan1Level > 0 ? _targetFan1Level : 16);
            byte lvl2 = ClampCustomLevelByte(_targetFan2Level > 0 ? _targetFan2Level : 16);
            byte[] payload = ComputeTimedOffPayload(offFan1, offFan2, lvl1, lvl2);

            if (!_pauseActive)
            {
                _prePauseMode = _currentMode;
            }

            byte[] outData;
            uint rcMax;
            uint rcFan;
            InvokeBios("hpqBIOSInt0", CMD_OMEN, TYPE_SET_MAX_FAN, new byte[] { 0x00 }, out outData, out rcMax);

            _pauseActive = true;
            _pauseIndefinite = indefinite;
            _pausedFanMask = (offFan1 ? 1 : 0) | (offFan2 ? 2 : 0);
            _pauseByte1 = payload[0];
            _pauseByte2 = payload[1];
            _pauseEndsUtc = indefinite ? DateTime.MaxValue : DateTime.UtcNow.AddSeconds(clampedSec);

            bool ok = ApplyFanLevelInternal(payload[0], payload[1], out rcFan, true);
            string who = (offFan1 && offFan2) ? "Both fans" : (offFan1 ? "Fan 1 (CPU)" : "Fan 2 (GPU)");
            if (!ok)
            {
                _pauseActive = false;
                _pauseIndefinite = false;
                _pausedFanMask = 0;
                _hasPendingVerify = false;
                _currentMode = _prePauseMode;
                message = string.Format("BIOS rejected turning {0} off (0x2E rc={1}) — try 1200 RPM lowest quiet floor.", who, rcFan);
                _lastStatus = message;
                ThermalLogger.Info("Timed fan pause rejected: " + message);
                return false;
            }

            string durLabel;
            if (indefinite)
            {
                durLabel = "indefinitely";
            }
            else if (clampedSec >= 60 && clampedSec % 60 == 0)
            {
                durLabel = "for " + (clampedSec / 60) + "m";
            }
            else
            {
                durLabel = "for " + clampedSec + "s";
            }

            message = string.Format(
                "Quiet Pause: {0} off target [{1},{2}] {3} (auto-resumes at {4:0}°/{5:0}°C, verifying ~12s).",
                who, payload[0] * 100, payload[1] * 100, durLabel, cpuResumeLimitC, gpuResumeLimitC);
            _lastStatus = message;
            ThermalLogger.Info("Timed fan pause started: " + message);
            return true;
        }

        public bool CheckTimedFanOffSafety(
            double cpuTempC,
            double gpuTempC,
            double cpuResumeLimitC,
            double gpuResumeLimitC,
            out string resumeMessage)
        {
            resumeMessage = null;
            if (!_pauseActive) return false;

            if (cpuTempC >= cpuResumeLimitC || (gpuTempC > 0 && gpuTempC >= gpuResumeLimitC))
            {
                _pauseActive = false;
                _pauseIndefinite = false;
                _pausedFanMask = 0;
                _hasPendingVerify = false;
                string fm;
                SetMode(FanControlMode.BiosAuto, _targetFan1Level, _targetFan2Level, out fm);
                resumeMessage = string.Format("Quiet Pause ended early (CPU {0:0}°C / GPU {1:0}°C) — restored BIOS Auto.", cpuTempC, gpuTempC);
                _lastStatus = resumeMessage;
                ThermalLogger.Alert(resumeMessage);
                return true;
            }

            if (!_pauseIndefinite && DateTime.UtcNow >= _pauseEndsUtc)
            {
                string fm;
                FanControlMode restore = _prePauseMode;
                _pauseActive = false;
                _pauseIndefinite = false;
                _pausedFanMask = 0;
                SetMode(restore, _targetFan1Level, _targetFan2Level, out fm);
                resumeMessage = "Quiet Pause timer finished — restored " + restore + ".";
                _lastStatus = resumeMessage;
                ThermalLogger.Info(resumeMessage);
                return true;
            }

            return false;
        }

        public bool CancelTimedFanOff(out string message)
        {
            if (!_pauseActive)
            {
                message = "No quiet pause active.";
                return false;
            }
            FanControlMode restore = _prePauseMode;
            _pauseActive = false;
            _pauseIndefinite = false;
            _pausedFanMask = 0;
            bool ok = SetMode(restore, _targetFan1Level, _targetFan2Level, out message);
            message = "Quiet Pause ended — restored " + restore + ".";
            _lastStatus = message;
            return ok;
        }

        private bool ApplyFanLevelInternal(byte level1, byte level2, out uint rc, bool armVerify)
        {
            byte[] outData;
            uint preRc;
            // OmenMon-Reborn fix for 2023+ HP OMEN/Victus BIOS: invoke 0x10 (Get Fan Count)
            // immediately before 0x2E so firmware arms manual fan control instead of silently
            // ignoring 0x2E while still returning rc=0.
            InvokeBios("hpqBIOSInt128", CMD_OMEN, TYPE_GET_FAN_COUNT, new byte[4], out outData, out preRc);

            // Command 0x2E payload: [cpuFanLevel, gpuFanLevel] in 100s of RPM (0x00 releases back to auto on Victus S)
            byte[] payload = new byte[] { level1, level2 };
            bool ok = InvokeBios("hpqBIOSInt0", CMD_OMEN, TYPE_SET_FAN_LEVEL, payload, out outData, out rc);
            _lastKeepAlive = DateTime.UtcNow;

            if (ok && armVerify && (level1 > 0 || level2 > 0 || _pauseActive))
            {
                _hasPendingVerify = true;
                _verifyLoggedForCurrentWrite = false;
                _pendingTargetLvl1 = level1;
                _pendingTargetLvl2 = level2;
                _pendingVerifySinceUtc = DateTime.UtcNow;
                _manualVerifyNote = "Verifying BIOS readback...";
            }
            return ok;
        }

        private static string FormatHex(byte[] data, int maxLen)
        {
            if (data == null || data.Length == 0) return "";
            int n = Math.Min(data.Length, maxLen);
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < n; i++)
            {
                if (i > 0) sb.Append('-');
                sb.Append(data[i].ToString("X2"));
            }
            return sb.ToString();
        }

        public void Dispose()
        {
            lock (_wmiLock)
            {
                try { if (_dataInClass != null) _dataInClass.Dispose(); } catch { }
                try { if (_biosInstance != null) _biosInstance.Dispose(); } catch { }
                _dataInClass = null;
                _biosInstance = null;
                _wmiAvailable = false;
            }
        }
    }
}
