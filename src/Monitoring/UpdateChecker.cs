using System;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;

namespace ThermalGuard.Monitoring
{
    public class UpdateCheckResult
    {
        public bool Succeeded { get; set; }
        public bool UpdateAvailable { get; set; }
        public string CurrentVersion { get; set; }
        public string LatestVersion { get; set; }
        public string ReleaseUrl { get; set; }
        public string ErrorMessage { get; set; }
    }

    /// <summary>
    /// Lightweight, privacy-safe GitHub Releases update checker (TLS 1.2, zero dependencies).
    /// Only runs when explicitly triggered by the user — zero background telemetry.
    /// </summary>
    public static class UpdateChecker
    {
        public static bool IsNewerVersion(string currentVer, string latestTagOrVer)
        {
            Version c;
            Version l;
            if (!TryParseSemver(currentVer, out c) || !TryParseSemver(latestTagOrVer, out l))
                return false;
            return l > c;
        }

        private static bool TryParseSemver(string raw, out Version parsed)
        {
            parsed = null;
            if (string.IsNullOrEmpty(raw)) return false;
            string clean = raw.Trim();
            if (clean.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                clean = clean.Substring(1);
            int dash = clean.IndexOf('-');
            if (dash > 0) clean = clean.Substring(0, dash);
            string[] parts = clean.Split('.');
            if (parts.Length == 2) clean = clean + ".0";
            return Version.TryParse(clean, out parsed);
        }

        public static void CheckAsync(Action<UpdateCheckResult> callback)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateCheckResult res = CheckSync();
                if (callback != null) callback(res);
            });
        }

        public static UpdateCheckResult CheckSync()
        {
            UpdateCheckResult res = new UpdateCheckResult
            {
                CurrentVersion = AppVersion.Current,
                LatestVersion = AppVersion.Current,
                ReleaseUrl = AppVersion.ReleasesUrl
            };

            try
            {
                // Ensure TLS 1.2 on .NET Framework 4.x
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;

                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(AppVersion.LatestReleaseApiUrl);
                req.Method = "GET";
                req.Accept = "application/vnd.github+json";
                req.UserAgent = "ThermalGuard/" + AppVersion.Current;
                req.Timeout = 8000;
                req.ReadWriteTimeout = 8000;

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream()))
                {
                    string json = sr.ReadToEnd();
                    Match mTag = Regex.Match(json, @"""tag_name""\s*:\s*""([^""]+)""");
                    Match mUrl = Regex.Match(json, @"""html_url""\s*:\s*""([^""]+)""");
                    if (mTag.Success)
                    {
                        res.LatestVersion = mTag.Groups[1].Value.TrimStart('v', 'V');
                        if (mUrl.Success) res.ReleaseUrl = mUrl.Groups[1].Value;
                        res.UpdateAvailable = IsNewerVersion(AppVersion.Current, res.LatestVersion);
                        res.Succeeded = true;
                        return res;
                    }
                    res.ErrorMessage = "No release tag found.";
                    return res;
                }
            }
            catch (WebException wex)
            {
                HttpWebResponse hr = wex.Response as HttpWebResponse;
                if (hr != null && hr.StatusCode == HttpStatusCode.NotFound)
                {
                    res.ErrorMessage = "No GitHub releases published yet.";
                    return res;
                }
                res.ErrorMessage = wex.Message;
                return res;
            }
            catch (Exception ex)
            {
                res.ErrorMessage = ex.Message;
                return res;
            }
        }
    }
}
