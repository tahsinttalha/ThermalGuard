using System.Reflection;

[assembly: AssemblyTitle("ThermalGuard")]
[assembly: AssemblyDescription("Lightweight Windows CPU/GPU throttling shield and fan bearing saver")]
[assembly: AssemblyProduct("ThermalGuard")]
[assembly: AssemblyCopyright("Copyright (c) 2026 tahsinttalha — MIT License")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace ThermalGuard
{
    public static class AppVersion
    {
        public const string Current = "1.0.0";
        public const string Tag = "v1.0.0";
        public const string RepoSlug = "tahsinttalha/ThermalGuard";
        public const string RepoUrl = "https://github.com/tahsinttalha/ThermalGuard";
        public const string ReleasesUrl = "https://github.com/tahsinttalha/ThermalGuard/releases";
        public const string LatestReleaseApiUrl = "https://api.github.com/repos/tahsinttalha/ThermalGuard/releases/latest";
        public const string HardwareIssueUrl = "https://github.com/tahsinttalha/ThermalGuard/issues/new?template=hardware_profile.md";
    }
}
