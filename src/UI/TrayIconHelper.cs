using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using ThermalGuard.Hardware;

namespace ThermalGuard.UI
{
    public static class TrayIconHelper
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private static string _cachedSvgXml;
        private static readonly object _svgLock = new object();

        public static bool IsTaskbarLightTheme()
        {
            try
            {
                using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (rk != null)
                    {
                        object val = rk.GetValue("SystemUsesLightTheme");
                        if (val is int) return ((int)val) != 0;
                    }
                }
            }
            catch
            {
            }
            return false; // Default to dark taskbar (white icon)
        }

        public static Color ResolveThermalColor(int cpuTempC, int gpuTempC, ThermalSeverity severity, bool lightBackground)
        {
            int peak = Math.Max(cpuTempC, gpuTempC);

            // High usage / throttling / critical -> RED
            if (severity >= ThermalSeverity.Throttling || cpuTempC >= 82 || gpuTempC >= 76)
            {
                return lightBackground
                    ? Color.FromArgb(220, 38, 38)   // Red 600
                    : Color.FromArgb(239, 68, 68);  // Red 500
            }

            // Moderate heat / elevated -> YELLOW / AMBER
            if (severity == ThermalSeverity.Elevated || cpuTempC >= 65 || gpuTempC >= 60)
            {
                return lightBackground
                    ? Color.FromArgb(217, 119, 6)   // Amber 600 (crisp on white)
                    : Color.FromArgb(250, 204, 21); // Yellow 400 (crisp on dark)
            }

            // Optimal warm/active range -> GREEN
            if (peak >= 46)
            {
                return lightBackground
                    ? Color.FromArgb(22, 163, 74)   // Green 600
                    : Color.FromArgb(34, 197, 94);  // Green 500
            }

            // Cold / basically zero heat -> BLUE
            if (peak > 0)
            {
                return lightBackground
                    ? Color.FromArgb(2, 132, 199)   // Sky 600
                    : Color.FromArgb(56, 189, 248); // Sky 400
            }

            // Fallback neutral icon: dark on light background, white on dark background
            return lightBackground
                ? Color.FromArgb(24, 24, 27)
                : Color.White;
        }

        public static Icon CreateBaseCpuIcon(bool? lightBackground)
        {
            bool light = lightBackground.HasValue ? lightBackground.Value : IsTaskbarLightTheme();
            Color fill = light ? Color.FromArgb(24, 24, 27) : Color.White;
            return CreateSvgCpuIcon(fill, 32);
        }

        public static Icon CreateTemperatureIcon(int tempC, ThermalSeverity severity)
        {
            return CreateTemperatureIcon(tempC, 0, severity);
        }

        public static Icon CreateTemperatureIcon(int cpuTempC, int gpuTempC, ThermalSeverity severity)
        {
            bool light = IsTaskbarLightTheme();
            Color fill = ResolveThermalColor(cpuTempC, gpuTempC, severity, light);
            return CreateSvgCpuIcon(fill, 32);
        }

        private static string LoadCpuSvgXml()
        {
            lock (_svgLock)
            {
                if (_cachedSvgXml != null) return _cachedSvgXml;

                // 1. Embedded manifest resource (always available even if exe is moved)
                try
                {
                    Assembly asm = Assembly.GetExecutingAssembly();
                    using (Stream s = asm.GetManifestResourceStream("ThermalGuard.cpu.svg"))
                    {
                        if (s != null)
                        {
                            using (StreamReader sr = new StreamReader(s))
                            {
                                _cachedSvgXml = sr.ReadToEnd();
                                return _cachedSvgXml;
                            }
                        }
                    }
                }
                catch
                {
                }

                // 2. Fallback to icon\cpu.svg beside exe
                try
                {
                    string diskPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icon", "cpu.svg");
                    if (File.Exists(diskPath))
                    {
                        _cachedSvgXml = File.ReadAllText(diskPath);
                        return _cachedSvgXml;
                    }
                }
                catch
                {
                }

                _cachedSvgXml = "";
                return _cachedSvgXml;
            }
        }

        private static List<string> TokenizeSvgPath(string d)
        {
            List<string> tokens = new List<string>();
            MatchCollection mc = Regex.Matches(d, @"[MmCcZz]|[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?");
            for (int i = 0; i < mc.Count; i++)
                tokens.Add(mc[i].Value);
            return tokens;
        }

        private static GraphicsPath BuildCpuGraphicsPath(string svgXml)
        {
            GraphicsPath path = new GraphicsPath(FillMode.Alternate);
            if (string.IsNullOrEmpty(svgXml)) return path;

            MatchCollection matches = Regex.Matches(svgXml, @"d=""([^""]+)""");
            foreach (Match pm in matches)
            {
                List<string> t = TokenizeSvgPath(pm.Groups[1].Value);
                int i = 0;
                char cmd = '\0';
                float cx = 0f, cy = 0f, sx = 0f, sy = 0f;
                CultureInfo inv = CultureInfo.InvariantCulture;

                while (i < t.Count)
                {
                    string tok = t[i];
                    if (tok.Length == 1 && char.IsLetter(tok[0]))
                    {
                        cmd = tok[0];
                        i++;
                        if (cmd == 'Z' || cmd == 'z')
                        {
                            path.CloseFigure();
                            cx = sx;
                            cy = sy;
                            continue;
                        }
                    }

                    if ((cmd == 'M' || cmd == 'm') && i + 1 < t.Count)
                    {
                        float x = float.Parse(t[i++], inv);
                        float y = float.Parse(t[i++], inv);
                        if (cmd == 'm') { x += cx; y += cy; }
                        path.StartFigure();
                        cx = x; cy = y; sx = x; sy = y;
                        cmd = (cmd == 'M') ? 'L' : 'l';
                    }
                    else if ((cmd == 'C' || cmd == 'c') && i + 5 < t.Count)
                    {
                        float x1 = float.Parse(t[i++], inv);
                        float y1 = float.Parse(t[i++], inv);
                        float x2 = float.Parse(t[i++], inv);
                        float y2 = float.Parse(t[i++], inv);
                        float x3 = float.Parse(t[i++], inv);
                        float y3 = float.Parse(t[i++], inv);
                        if (cmd == 'c')
                        {
                            x1 += cx; y1 += cy;
                            x2 += cx; y2 += cy;
                            x3 += cx; y3 += cy;
                        }
                        path.AddBezier(cx, cy, x1, y1, x2, y2, x3, y3);
                        cx = x3; cy = y3;
                    }
                    else
                    {
                        i++;
                    }
                }
            }

            return path;
        }

        private static Icon CreateSvgCpuIcon(Color fillColor, int size)
        {
            using (Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                string svgXml = LoadCpuSvgXml();
                using (GraphicsPath gp = BuildCpuGraphicsPath(svgXml))
                using (SolidBrush br = new SolidBrush(fillColor))
                {
                    if (gp.PointCount > 0)
                    {
                        RectangleF b = gp.GetBounds();
                        float maxDim = Math.Max(b.Width, b.Height);
                        float pad = size * 0.06f;
                        float scale = (size - pad * 2f) / maxDim;
                        float tx = (size - b.Width * scale) / 2f - b.X * scale;
                        float ty = (size - b.Height * scale) / 2f - b.Y * scale;

                        using (Matrix m = new Matrix())
                        {
                            m.Translate(tx, ty);
                            m.Scale(scale, scale, MatrixOrder.Prepend);
                            gp.Transform(m);
                        }
                        g.FillPath(br, gp);
                    }
                    else
                    {
                        // Simple geometric fallback if SVG is missing
                        int m = size / 6;
                        g.FillRectangle(br, m, m, size - m * 2, size - m * 2);
                    }
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)tmp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }
    }
}
