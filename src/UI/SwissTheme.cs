using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;

namespace ThermalGuard.UI
{
    public enum SwissIconKind
    {
        Thermometer,
        Pulse,
        Clock,
        Shield,
        Fan,
        Battery,
        Bolt,
        CpuChip
    }

    /// <summary>
    /// Material Design 3 (m3.material.io) inspired token system: tonal surface containers,
    /// primary/secondary/error color roles, M3 corner-radius shape scale (8/12/full),
    /// state layers (8% hover / 12% press), and DPI-aware GDI+ vector primitives.
    /// </summary>
    public static class SwissTheme
    {
        // M3 Shape Scale (logical dp radii)
        public const float ShapeSmall = 8f;
        public const float ShapeMedium = 12f;
        public const float ShapeLarge = 16f;

        // User's Custom Palette (borderless 50%-radius pill fills — NO borders!)
        public static readonly Color PaletteMint = Color.FromArgb(133, 242, 150);   // #85F296 (Safe / Optimal / Admin)
        public static readonly Color PalettePeach = Color.FromArgb(242, 180, 133);  // #F2B485 (Moderate / Elevated)
        public static readonly Color PaletteSky = Color.FromArgb(131, 194, 252);    // #83C2FC (Cold / Fan 1 / Selected)
        public static readonly Color PalettePink = Color.FromArgb(247, 168, 212);   // #F7A8D4 (Fan 2 / Secondary)
        public static readonly Color PaletteRed = Color.FromArgb(255, 56, 56);      // #FF3838 (Critical / Throttling)
        public static readonly Color PaletteBlue = Color.FromArgb(69, 121, 255);    // #4579FF (Primary / Active Nav)
        public static readonly Color PaletteYellow = Color.FromArgb(255, 255, 171); // #FFFFAB (Pause / Mild Warning)

        // Clean Neutral Surfaces & Ink Roles
        public static readonly Color Canvas = Color.FromArgb(244, 246, 249);        // light neutral canvas
        public static readonly Color Surface = Color.FromArgb(255, 255, 255);       // pure white card
        public static readonly Color SurfaceSubtle = Color.FromArgb(237, 240, 244); // subtle tonal fill
        public static readonly Color HoverBg = Color.FromArgb(228, 233, 239);       // hover pill fill
        public static readonly Color Border = Color.FromArgb(228, 232, 238);        // soft card edge
        public static readonly Color BorderStrong = Color.FromArgb(196, 204, 214);  // neutral divider
        public static readonly Color GridLine = Color.FromArgb(222, 228, 234);      // chart grid

        // Primary & Secondary Roles mapped to user's palette
        public static readonly Color Primary = PaletteBlue;                         // #4579FF
        public static readonly Color PrimaryContainer = Color.FromArgb(215, 234, 255); // soft sky tint
        public static readonly Color OnPrimaryContainer = Color.FromArgb(17, 19, 21);
        public static readonly Color SecondaryContainer = Color.FromArgb(220, 237, 254); // soft #83C2FC selection tint

        public static readonly Color NavActive = PaletteBlue;                       // #4579FF
        public static readonly Color Ink = Color.FromArgb(17, 19, 21);              // crisp near-black
        public static readonly Color InkMuted = Color.FromArgb(92, 98, 106);        // balanced muted gray
        public static readonly Color InkLight = Color.FromArgb(132, 140, 150);      // subtle micro label

        // Semantic Accents mapped directly to user's palette
        public static readonly Color Green = PaletteMint;                           // #85F296
        public static readonly Color GreenSoft = Color.FromArgb(52, 133, 242, 150);
        public static readonly Color GreenText = Color.FromArgb(16, 104, 38);
        public static readonly Color Amber = PalettePeach;                          // #F2B485
        public static readonly Color AmberSoft = Color.FromArgb(58, 242, 180, 133);
        public static readonly Color AmberText = Color.FromArgb(132, 66, 14);
        public static readonly Color Red = PaletteRed;                              // #FF3838
        public static readonly Color RedSoft = Color.FromArgb(32, 255, 56, 56);
        public static readonly Color RedText = Color.FromArgb(196, 18, 18);
        public static readonly Color SlatePill = PaletteSky;                        // #83C2FC
        public static readonly Color Fan1Blue = PaletteSky;                         // #83C2FC
        public static readonly Color Fan2Violet = PalettePink;                      // #F7A8D4

        // Custom Font Loading (3 isolated PrivateFontCollections so GDI+ never conflates weights!)
        private static readonly PrivateFontCollection _pfcH1 = new PrivateFontCollection();
        private static readonly PrivateFontCollection _pfcBold = new PrivateFontCollection();
        private static readonly PrivateFontCollection _pfcMedium = new PrivateFontCollection();
        private static FontFamily _famInterTightExtraBold;
        private static FontFamily _famInterTightBold;
        private static FontFamily _famInterMedium;
        private static bool _fontsLoaded;
        private static readonly object _fontLock = new object();

        private static void EnsureFontsLoaded()
        {
            if (_fontsLoaded) return;
            lock (_fontLock)
            {
                if (_fontsLoaded) return;
                _fontsLoaded = true;
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                _famInterTightExtraBold = TryLoadSingleFont(
                    _pfcH1,
                    Path.Combine(baseDir, "fonts", "InterTight-ExtraBold.ttf"),
                    @"D:\Software\Fonts\Inter_Tight\static\InterTight-ExtraBold.ttf");
                _famInterTightBold = TryLoadSingleFont(
                    _pfcBold,
                    Path.Combine(baseDir, "fonts", "InterTight-Bold.ttf"),
                    @"D:\Software\Fonts\Inter_Tight\static\InterTight-Bold.ttf");
                _famInterMedium = TryLoadSingleFont(
                    _pfcMedium,
                    Path.Combine(baseDir, "fonts", "InterTight-SemiBold.ttf"),
                    @"D:\Software\Fonts\Inter_Tight\static\InterTight-SemiBold.ttf");
            }
        }

        private static FontFamily TryLoadSingleFont(PrivateFontCollection pfc, string localPath, string fallbackPath)
        {
            string chosen = File.Exists(localPath) ? localPath : (File.Exists(fallbackPath) ? fallbackPath : null);
            if (chosen == null) return null;
            try
            {
                pfc.AddFontFile(chosen);
                if (pfc.Families.Length > 0)
                    return pfc.Families[0];
            }
            catch
            {
            }
            return null;
        }

        public static void EnableDoubleBuffer(Control c)
        {
            if (c == null) return;
            try
            {
                typeof(Control).InvokeMember(
                    "DoubleBuffered",
                    System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.SetProperty,
                    null, c, new object[] { true });
            }
            catch
            {
            }
        }

        public static Color ContrastTextFor(Color fill)
        {
            // Perceived luminance for crisp legible pill text
            double lum = (0.299 * fill.R + 0.587 * fill.G + 0.114 * fill.B) / 255.0;
            return lum >= 0.62 ? Ink : Color.White;
        }

        public static float ComputeScale(Control c)
        {
            try
            {
                using (Graphics g = c.CreateGraphics())
                {
                    float s = g.DpiX / 96f;
                    if (s < 1.0f) return 1.0f;
                    if (s > 2.25f) return 2.25f;
                    return s;
                }
            }
            catch
            {
                return 1.0f;
            }
        }

        public static int S(float scale, int logicalPx)
        {
            return (int)Math.Round(logicalPx * scale);
        }

        public static Font FontH1(float pt)
        {
            EnsureFontsLoaded();
            if (_famInterTightExtraBold != null) return new Font(_famInterTightExtraBold, pt, FontStyle.Regular);
            return new Font("Segoe UI", pt, FontStyle.Bold);
        }

        public static Font FontRegular(float pt)
        {
            EnsureFontsLoaded();
            if (_famInterMedium != null) return new Font(_famInterMedium, pt, FontStyle.Regular);
            return new Font("Segoe UI", pt, FontStyle.Regular);
        }

        public static Font FontBold(float pt)
        {
            EnsureFontsLoaded();
            if (_famInterTightBold != null) return new Font(_famInterTightBold, pt, FontStyle.Bold);
            return new Font("Segoe UI", pt, FontStyle.Bold);
        }

        public static Font FontSemi(float pt)
        {
            EnsureFontsLoaded();
            if (_famInterTightBold != null) return new Font(_famInterTightBold, pt, FontStyle.Bold);
            return new Font("Segoe UI Semibold", pt, FontStyle.Bold);
        }

        public static Color TempAccent(double tempC, double alertC, double critC)
        {
            if (tempC <= 0) return InkLight;
            if (tempC >= critC) return Red;
            if (tempC >= alertC) return Red;
            if (tempC >= alertC - 8.0) return Amber;
            return Green;
        }

        public static Color SeverityAccent(ThermalGuard.Hardware.ThermalSeverity sev)
        {
            switch (sev)
            {
                case ThermalGuard.Hardware.ThermalSeverity.Critical: return Red;
                case ThermalGuard.Hardware.ThermalSeverity.Throttling: return Red;
                case ThermalGuard.Hardware.ThermalSeverity.Elevated: return Amber;
                default: return Green;
            }
        }

        public static GraphicsPath CreateRoundedRect(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            if (r.Width <= 0f || r.Height <= 0f)
            {
                p.AddRectangle(r);
                return p;
            }
            float maxRad = Math.Min(r.Width, r.Height) / 2f;
            if (radius > maxRad) radius = maxRad;
            if (radius <= 0.25f)
            {
                p.AddRectangle(r);
                return p;
            }
            float d = radius * 2f;
            // Clamp slightly below full dimension so GDI+ AddArc never emits degenerate zero-length segments
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRoundRect(Graphics g, Color fill, RectangleF r, float radius)
        {
            using (GraphicsPath path = CreateRoundedRect(r, radius))
            using (SolidBrush br = new SolidBrush(fill))
            {
                g.FillPath(br, path);
            }
        }

        public static void DrawRoundRect(Graphics g, Color stroke, float width, RectangleF r, float radius)
        {
            using (GraphicsPath path = CreateRoundedRect(r, radius))
            using (Pen pen = new Pen(stroke, width))
            {
                g.DrawPath(pen, path);
            }
        }

        public static void DrawCardChrome(Graphics g, Rectangle bounds, float scale)
        {
            // M3 Elevated/Outlined Card: 12dp medium corner radius, subtle ambient elevation shadow,
            // pure surfaceContainerLowest fill, and soft outlineVariant border.
            float rad = ShapeMedium * scale;
            RectangleF shadowR = new RectangleF(1.0f, 2.0f, bounds.Width - 2.0f, bounds.Height - 2.5f);
            FillRoundRect(g, Color.FromArgb(12, 0, 24, 30), shadowR, rad);

            RectangleF r = new RectangleF(0.5f, 0.5f, bounds.Width - 1.5f, bounds.Height - 2.5f);
            FillRoundRect(g, Surface, r, rad);
            DrawRoundRect(g, Border, 1f, r, rad);
        }

        public static void DrawBrandMark(Graphics g, RectangleF box)
        {
            // M3 tonal badge container with embedded thermal teal chip mark
            float rad = Math.Min(box.Width, box.Height) * 0.28f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            FillRoundRect(g, PrimaryContainer, box, rad);
            float pad = box.Width * 0.20f;
            RectangleF inner = new RectangleF(box.X + pad, box.Y + pad, box.Width - pad * 2f, box.Height - pad * 2f);
            DrawMetricIcon(g, SwissIconKind.CpuChip, inner, Primary);
        }

        public static void DrawMetricIcon(Graphics g, SwissIconKind kind, RectangleF box, Color strokeColor)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float penW = Math.Max(1.25f, box.Width * 0.075f);
            float cx = box.X + box.Width / 2f;
            float cy = box.Y + box.Height / 2f;
            float s = Math.Min(box.Width, box.Height) * 0.42f;

            using (Pen p = new Pen(strokeColor, penW))
            using (SolidBrush b = new SolidBrush(strokeColor))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;

                switch (kind)
                {
                    case SwissIconKind.Thermometer:
                        float stemW = s * 0.42f;
                        g.DrawArc(p, cx - stemW / 2f, cy - s, stemW, stemW, 180, 180);
                        g.DrawLine(p, cx - stemW / 2f, cy - s + stemW / 2f, cx - stemW / 2f, cy + s * 0.25f);
                        g.DrawLine(p, cx + stemW / 2f, cy - s + stemW / 2f, cx + stemW / 2f, cy + s * 0.25f);
                        float bulbR = s * 0.46f;
                        g.DrawEllipse(p, cx - bulbR, cy + s * 0.14f, bulbR * 2f, bulbR * 2f);
                        g.DrawLine(p, cx, cy - s * 0.30f, cx, cy + s * 0.45f);
                        g.FillEllipse(b, cx - bulbR * 0.46f, cy + s * 0.36f, bulbR * 0.92f, bulbR * 0.92f);
                        break;

                    case SwissIconKind.Pulse:
                        PointF[] pts = new PointF[]
                        {
                            new PointF(cx - s, cy + s * 0.05f),
                            new PointF(cx - s * 0.45f, cy + s * 0.05f),
                            new PointF(cx - s * 0.18f, cy - s * 0.65f),
                            new PointF(cx + s * 0.18f, cy + s * 0.68f),
                            new PointF(cx + s * 0.45f, cy + s * 0.05f),
                            new PointF(cx + s, cy + s * 0.05f)
                        };
                        g.DrawLines(p, pts);
                        break;

                    case SwissIconKind.Clock:
                        g.DrawEllipse(p, cx - s * 0.9f, cy - s * 0.9f, s * 1.8f, s * 1.8f);
                        g.DrawLine(p, cx, cy, cx, cy - s * 0.48f);
                        g.DrawLine(p, cx, cy, cx + s * 0.38f, cy + s * 0.2f);
                        break;

                    case SwissIconKind.Shield:
                        PointF[] sh = new PointF[]
                        {
                            new PointF(cx, cy - s * 0.95f),
                            new PointF(cx + s * 0.78f, cy - s * 0.56f),
                            new PointF(cx + s * 0.68f, cy + s * 0.18f),
                            new PointF(cx, cy + s * 0.95f),
                            new PointF(cx - s * 0.68f, cy + s * 0.18f),
                            new PointF(cx - s * 0.78f, cy - s * 0.56f)
                        };
                        g.DrawPolygon(p, sh);
                        g.DrawLine(p, cx - s * 0.3f, cy, cx - s * 0.05f, cy + s * 0.26f);
                        g.DrawLine(p, cx - s * 0.05f, cy + s * 0.26f, cx + s * 0.35f, cy - s * 0.22f);
                        break;

                    case SwissIconKind.Fan:
                        g.DrawEllipse(p, cx - s * 0.25f, cy - s * 0.25f, s * 0.5f, s * 0.5f);
                        for (int i = 0; i < 3; i++)
                        {
                            double ang = (i * 120.0 - 90.0) * Math.PI / 180.0;
                            float bx = cx + (float)(Math.Cos(ang) * s * 0.60f);
                            float by = cy + (float)(Math.Sin(ang) * s * 0.60f);
                            g.DrawEllipse(p, bx - s * 0.34f, by - s * 0.34f, s * 0.68f, s * 0.68f);
                        }
                        break;

                    case SwissIconKind.Battery:
                        RectangleF body = new RectangleF(cx - s * 0.9f, cy - s * 0.52f, s * 1.56f, s * 1.04f);
                        g.DrawRectangle(p, body.X, body.Y, body.Width, body.Height);
                        g.DrawLine(p, body.Right + s * 0.18f, cy - s * 0.22f, body.Right + s * 0.18f, cy + s * 0.22f);
                        g.FillRectangle(b, body.X + penW * 1.6f, body.Y + penW * 1.6f, body.Width * 0.55f, body.Height - penW * 3.2f);
                        break;

                    case SwissIconKind.Bolt:
                        PointF[] bolt = new PointF[]
                        {
                            new PointF(cx + s * 0.15f, cy - s * 0.92f),
                            new PointF(cx - s * 0.52f, cy + s * 0.08f),
                            new PointF(cx - s * 0.04f, cy + s * 0.08f),
                            new PointF(cx - s * 0.16f, cy + s * 0.92f),
                            new PointF(cx + s * 0.52f, cy - s * 0.10f),
                            new PointF(cx + s * 0.04f, cy - s * 0.10f)
                        };
                        g.DrawPolygon(p, bolt);
                        break;

                    case SwissIconKind.CpuChip:
                        float c = s * 0.62f;
                        g.DrawRectangle(p, cx - c, cy - c, c * 2f, c * 2f);
                        for (int i = -1; i <= 1; i++)
                        {
                            float off = i * c * 0.55f;
                            g.DrawLine(p, cx + off, cy - c, cx + off, cy - s);
                            g.DrawLine(p, cx + off, cy + c, cx + off, cy + s);
                            g.DrawLine(p, cx - c, cy + off, cx - s, cy + off);
                            g.DrawLine(p, cx + c, cy + off, cx + s, cy + off);
                        }
                        break;
                }
            }
        }
    }

    /// <summary>
    /// Minimal Swiss flat outlined button (inspired by Airthings "Add new tile").
    /// Zero heavy WinForms borders, crisp hover tint.
    /// </summary>
    public class SwissButton : Control
    {
        private bool _hovered;
        private bool _pressed;
        private readonly float _scale;

        public bool IsPrimary { get; set; }
        public bool IsDanger { get; set; }
        public bool IsActiveGreen { get; set; }

        public SwissButton(string text, float scale)
        {
            Text = text;
            _scale = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
            Font = SwissTheme.FontRegular(8.2f);
            BackColor = Color.Transparent;
            ForeColor = SwissTheme.Ink;
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Color bg = SwissTheme.SurfaceSubtle;
            Color fg = SwissTheme.Ink;

            if (!Enabled)
            {
                bg = SwissTheme.SurfaceSubtle;
                fg = SwissTheme.InkLight;
            }
            else if (IsPrimary)
            {
                // Solid borderless pill fill (#4579FF)
                bg = _pressed ? Color.FromArgb(46, 98, 232) : (_hovered ? Color.FromArgb(88, 136, 255) : SwissTheme.PaletteBlue);
                fg = SwissTheme.ContrastTextFor(bg);
            }
            else if (IsActiveGreen)
            {
                // Solid borderless mint pill fill (#85F296)
                bg = _pressed ? Color.FromArgb(112, 224, 130) : (_hovered ? Color.FromArgb(148, 246, 164) : SwissTheme.PaletteMint);
                fg = SwissTheme.ContrastTextFor(bg);
            }
            else if (IsDanger)
            {
                // Solid borderless red pill fill (#FF3838)
                bg = _pressed ? Color.FromArgb(224, 38, 38) : (_hovered ? Color.FromArgb(255, 82, 82) : SwissTheme.PaletteRed);
                fg = SwissTheme.ContrastTextFor(bg);
            }
            else if (_pressed)
            {
                bg = SwissTheme.PaletteSky;
                fg = SwissTheme.ContrastTextFor(bg);
            }
            else if (_hovered)
            {
                bg = SwissTheme.HoverBg;
                fg = SwissTheme.Ink;
            }

            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float pillRad = Math.Max(4f, r.Height / 2f); // 50% radius pill, ZERO borders
            SwissTheme.FillRoundRect(g, bg, r, pillRad);

            TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fg, flags);
        }
    }
}
