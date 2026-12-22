using System;
using System.Collections.Generic;
using System.IO;

namespace ThermalGuard.Logging
{
    public static class ThermalLogger
    {
        private static readonly object SyncLock = new object();
        private static readonly List<string> RecentEntries = new List<string>();
        private const int MaxMemoryEntries = 150;
        private static string _logPath;

        public static string LogPath
        {
            get
            {
                if (_logPath == null)
                {
                    string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
                    try
                    {
                        Directory.CreateDirectory(dir);
                        _logPath = Path.Combine(dir, "thermal_events.log");
                    }
                    catch
                    {
                        string appData = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "ThermalGuard", "logs");
                        Directory.CreateDirectory(appData);
                        _logPath = Path.Combine(appData, "thermal_events.log");
                    }
                }
                return _logPath;
            }
        }

        public static void Log(string level, string message)
        {
            string line = string.Format("[{0}] [{1}] {2}",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                level,
                message);

            lock (SyncLock)
            {
                RecentEntries.Add(line);
                if (RecentEntries.Count > MaxMemoryEntries)
                {
                    RecentEntries.RemoveAt(0);
                }

                try
                {
                    FileInfo fi = new FileInfo(LogPath);
                    if (fi.Exists && fi.Length > 2 * 1024 * 1024)
                    {
                        string backup = LogPath + ".old";
                        if (File.Exists(backup)) File.Delete(backup);
                        File.Move(LogPath, backup);
                    }
                    File.AppendAllText(LogPath, line + Environment.NewLine);
                }
                catch
                {
                    // Never crash monitoring due to logging I/O
                }
            }
        }

        public static void Info(string msg) { Log("INFO", msg); }
        public static void Warn(string msg) { Log("WARN", msg); }
        public static void Alert(string msg) { Log("ALERT", msg); }
        public static void Error(string msg) { Log("ERROR", msg); }

        public static string[] GetRecentEntries(int count)
        {
            lock (SyncLock)
            {
                int start = Math.Max(0, RecentEntries.Count - count);
                string[] result = new string[RecentEntries.Count - start];
                for (int i = 0; i < result.Length; i++)
                {
                    result[i] = RecentEntries[start + i];
                }
                return result;
            }
        }
    }
}
