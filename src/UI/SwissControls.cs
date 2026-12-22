using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using ThermalGuard.Hardware;
using ThermalGuard.Monitoring;

namespace ThermalGuard.UI
{
    public struct SwissMetricItem
    {
        public SwissIconKind Icon;
        public string Value;
        public string Unit;
        public string Label;
        public Color ValueColor;
    }

    /// <summary>
    /// Airthings-inspired summary card with title, subtitle, pill badge, hairline divider,
    /// and a clean 2x2 vector-icon metric grid. Pure GDI+ paint prevents DPI overlap.
    /// </summary>
    public class SwissSummaryCard : Control
    {
        private readonly float _scale;
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public string PillText { get; set; }
        public Color PillColor { get; set; }
        private readonly SwissMetricItem[] _metrics = new SwissMetricItem[4];

        public SwissSummaryCard(float scale)
        {
            _scale = scale;
            Title = "";
            Subtitle = "";
            PillText = "";
            PillColor = SwissTheme.SlatePill;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = SwissTheme.Canvas;
        }

        public void SetMetric(int index, SwissIconKind icon, string value, string unit, string label, Color valueColor)
        {
            if (index < 0 || index >= 4) return;
            _metrics[index].Icon = icon;
            _metrics[index].Value = value ?? "--";
            _metrics[index].Unit = unit ?? "";
            _metrics[index].Label = label ?? "";
            _metrics[index].ValueColor = valueColor;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(SwissTheme.Canvas);
            SwissTheme.DrawCardChrome(g, ClientRectangle, _scale);

            int padX = SwissTheme.S(_scale, 22);
            int headerH = SwissTheme.S(_scale, 56);

            // Right pill badge
            int pillRight = Width - padX;
            if (!string.IsNullOrEmpty(PillText))
            {
                using (Font fPill = SwissTheme.FontSemi(7.2f))
                {
                    Size sz = TextRenderer.MeasureText(PillText, fPill, new Size(SwissTheme.S(_scale, 160), SwissTheme.S(_scale, 24)), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                    int pw = sz.Width + SwissTheme.S(_scale, 16);
                    int ph = SwissTheme.S(_scale, 20);
                    int px = pillRight - pw;
                    int py = (headerH - ph) / 2;
                    RectangleF pr = new RectangleF(px, py, pw, ph);
                    SwissTheme.FillRoundRect(g, PillColor, pr, ph / 2f);
                    TextRenderer.DrawText(g, PillText, fPill, Rectangle.Round(pr), SwissTheme.ContrastTextFor(PillColor),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                    pillRight = px - SwissTheme.S(_scale, 12);
                }
            }

            // Title & subtitle
            int titleW = Math.Max(40, pillRight - padX);
            using (Font fTitle = SwissTheme.FontBold(10.8f))
            using (Font fSub = SwissTheme.FontRegular(7.8f))
            {
                TextRenderer.DrawText(g, Title, fTitle,
                    new Rectangle(padX, SwissTheme.S(_scale, 11), titleW, SwissTheme.S(_scale, 22)),
                    SwissTheme.Ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                TextRenderer.DrawText(g, Subtitle, fSub,
                    new Rectangle(padX, SwissTheme.S(_scale, 32), titleW, SwissTheme.S(_scale, 16)),
                    SwissTheme.InkMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }

            // Hairline divider
            using (Pen div = new Pen(SwissTheme.Border, 1f))
            {
                g.DrawLine(div, SwissTheme.S(_scale, 1), headerH, Width - SwissTheme.S(_scale, 2), headerH);
            }

            // 2x2 metric grid with huge breathing space
            int gridTop = headerH + SwissTheme.S(_scale, 12);
            int gridBottom = Height - SwissTheme.S(_scale, 10);
            int gridH = Math.Max(20, gridBottom - gridTop);
            int cellW = (Width - padX * 2) / 2;
            int cellH = gridH / 2;

            using (Font fVal = SwissTheme.FontBold(14.5f))
            using (Font fUnit = SwissTheme.FontRegular(7.4f))
            using (Font fLbl = SwissTheme.FontRegular(6.8f))
            {
                for (int i = 0; i < 4; i++)
                {
                    int col = i % 2;
                    int row = i / 2;
                    int cx = padX + col * cellW;
                    int cy = gridTop + row * cellH;
                    int iconSize = SwissTheme.S(_scale, 22);
                    int midY = cy + cellH / 2;

                    SwissMetricItem m = _metrics[i];
                    RectangleF iconBox = new RectangleF(cx, midY - iconSize / 2f, iconSize, iconSize);
                    SwissTheme.DrawMetricIcon(g, m.Icon, iconBox, SwissTheme.InkMuted);

                    int tx = cx + iconSize + SwissTheme.S(_scale, 10);
                    int tw = Math.Max(24, cellW - iconSize - SwissTheme.S(_scale, 18));

                    // Value + small unit inline (tucked tightly beside number, Swiss Airthings style)
                    Size vSz = TextRenderer.MeasureText(g, m.Value, fVal, new Size(tw, SwissTheme.S(_scale, 30)),
                        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                    int blockTop = midY - SwissTheme.S(_scale, 19);

                    TextRenderer.DrawText(g, m.Value, fVal,
                        new Rectangle(tx, blockTop, tw, SwissTheme.S(_scale, 25)),
                        m.ValueColor.IsEmpty ? SwissTheme.Ink : m.ValueColor,
                        TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

                    if (!string.IsNullOrEmpty(m.Unit))
                    {
                        int ux = tx + vSz.Width + SwissTheme.S(_scale, 1);
                        int uw = Math.Max(10, (tx + tw) - ux);
                        if (uw > SwissTheme.S(_scale, 12))
                        {
                            TextRenderer.DrawText(g, m.Unit, fUnit,
                                new Rectangle(ux, blockTop + SwissTheme.S(_scale, 5), uw, SwissTheme.S(_scale, 18)),
                                SwissTheme.InkMuted,
                                TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                        }
                    }

                    TextRenderer.DrawText(g, (m.Label ?? "").ToUpperInvariant(), fLbl,
                        new Rectangle(tx, blockTop + SwissTheme.S(_scale, 25), tw, SwissTheme.S(_scale, 14)),
                        SwissTheme.InkLight,
                        TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }
            }
        }
    }

    public struct ChartSample
    {
        public DateTime TimeUtc;
        public double Value;
    }

    /// <summary>
    /// Airthings-inspired thermal line/area chart card with KPI + colored underline bar,
    /// optional timeframe pills, horizontal dashed grid lines, and alert threshold line.
    /// </summary>
    public class SwissAreaChartCard : Control
    {
        private readonly float _scale;
        private readonly List<ChartSample> _samples = new List<ChartSample>();
        private const int MaxSamples = 1200; // ~1 hour at 3s polling

        private readonly string[] _windows = new string[] { "1 MIN", "5 MIN", "15 MIN", "ALL" };
        private readonly int[] _windowSeconds = new int[] { 60, 300, 900, 0 };
        private readonly Rectangle[] _pillRects = new Rectangle[4];
        private int _activeWindowIndex = 1; // default 5 MIN

        public string Title { get; set; }
        public string Subtitle { get; set; }
        public SwissIconKind KpiIcon { get; set; }
        public string KpiValue { get; set; }
        public string KpiLabel { get; set; }
        public Color KpiAccent { get; set; }
        public double AlertThreshold { get; set; }
        public double MinY { get; set; }
        public double MaxY { get; set; }
        public bool ShowWindowSelector { get; set; }

        public SwissAreaChartCard(float scale)
        {
            _scale = scale;
            Title = "";
            Subtitle = "";
            KpiIcon = SwissIconKind.Thermometer;
            KpiValue = "--°";
            KpiLabel = "TEMP";
            KpiAccent = SwissTheme.Green;
            AlertThreshold = 82.0;
            MinY = 25.0;
            MaxY = 100.0;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = SwissTheme.Canvas;
        }

        public void AddSample(DateTime utcNow, double value)
        {
            if (value <= 0) return;
            _samples.Add(new ChartSample { TimeUtc = utcNow, Value = value });
            if (_samples.Count > MaxSamples)
            {
                _samples.RemoveAt(0);
            }
            if (Visible) Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (ShowWindowSelector)
            {
                bool onPill = false;
                for (int i = 0; i < _pillRects.Length; i++)
                {
                    if (_pillRects[i].Contains(e.Location)) { onPill = true; break; }
                }
                Cursor = onPill ? Cursors.Hand : Cursors.Default;
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (ShowWindowSelector && e.Button == MouseButtons.Left)
            {
                for (int i = 0; i < _pillRects.Length; i++)
                {
                    if (_pillRects[i].Contains(e.Location))
                    {
                        _activeWindowIndex = i;
                        Invalidate();
                        break;
                    }
                }
            }
            base.OnMouseClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(SwissTheme.Canvas);
            SwissTheme.DrawCardChrome(g, ClientRectangle, _scale);

            int padX = SwissTheme.S(_scale, 22);
            int headerH = SwissTheme.S(_scale, ShowWindowSelector ? 56 : 52);

            // Title & subtitle (left) — dynamically adapts width so KPI & timeframe pills never overlap at 960px
            int leftW = SwissTheme.S(_scale, ShowWindowSelector ? (Width < SwissTheme.S(_scale, 620) ? 140 : 185) : 170);
            using (Font fTitle = SwissTheme.FontBold(10.5f))
            using (Font fSub = SwissTheme.FontRegular(7.6f))
            {
                TextRenderer.DrawText(g, Title, fTitle,
                    new Rectangle(padX, SwissTheme.S(_scale, 10), leftW, SwissTheme.S(_scale, 22)),
                    SwissTheme.Ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, Subtitle, fSub,
                    new Rectangle(padX, SwissTheme.S(_scale, 30), leftW, SwissTheme.S(_scale, 16)),
                    SwissTheme.InkMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }

            // Optional timeframe pill buttons (measure first so KPI cleanly fits between title & pills)
            int pillsLeft = Width - padX;
            if (ShowWindowSelector)
            {
                using (Font fPill = SwissTheme.FontSemi(7.0f))
                {
                    int right = Width - padX;
                    int ph = SwissTheme.S(_scale, 22);
                    int py = (headerH - ph) / 2;
                    for (int i = _windows.Length - 1; i >= 0; i--)
                    {
                        Size sz = TextRenderer.MeasureText(_windows[i], fPill, new Size(SwissTheme.S(_scale, 80), ph), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                        int pw = sz.Width + SwissTheme.S(_scale, 14);
                        int px = right - pw;
                        _pillRects[i] = new Rectangle(px, py, pw, ph);
                        bool active = (i == _activeWindowIndex);
                        if (active)
                        {
                            SwissTheme.FillRoundRect(g, SwissTheme.NavActive, new RectangleF(px, py, pw, ph), ph / 2f);
                        }
                        TextRenderer.DrawText(g, _windows[i], fPill, _pillRects[i],
                            active ? Color.White : SwissTheme.InkMuted,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                        right = px - SwissTheme.S(_scale, 4);
                    }
                    pillsLeft = right;
                }
            }

            // KPI readout + green/amber/red underline bar (Airthings signature detail!)
            using (Font fKpi = SwissTheme.FontBold(14.5f))
            using (Font fLbl = SwissTheme.FontRegular(6.8f))
            {
                int iconSz = SwissTheme.S(_scale, 20);
                Size valSz = TextRenderer.MeasureText(KpiValue, fKpi, new Size(SwissTheme.S(_scale, 120), SwissTheme.S(_scale, 26)),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                int kpiTotalW = iconSz + SwissTheme.S(_scale, 7) + Math.Max(valSz.Width, SwissTheme.S(_scale, 44));
                int kx;
                if (ShowWindowSelector)
                {
                    int minKx = padX + leftW + SwissTheme.S(_scale, 10);
                    int maxKx = Math.Max(minKx, pillsLeft - SwissTheme.S(_scale, 10) - kpiTotalW);
                    kx = Math.Min(maxKx, minKx + Math.Max(0, (maxKx - minKx) / 2));
                }
                else
                {
                    kx = Math.Max(padX + SwissTheme.S(_scale, 150), Width - padX - kpiTotalW);
                }
                int ky = SwissTheme.S(_scale, 9);

                SwissTheme.DrawMetricIcon(g, KpiIcon, new RectangleF(kx, ky + SwissTheme.S(_scale, 8), iconSz, iconSz), SwissTheme.InkMuted);
                int tx = kx + iconSz + SwissTheme.S(_scale, 7);
                TextRenderer.DrawText(g, KpiValue, fKpi,
                    new Rectangle(tx, ky, SwissTheme.S(_scale, 95), SwissTheme.S(_scale, 24)),
                    SwissTheme.Ink, TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, KpiLabel.ToUpperInvariant(), fLbl,
                    new Rectangle(tx, ky + SwissTheme.S(_scale, 23), SwissTheme.S(_scale, 95), SwissTheme.S(_scale, 13)),
                    SwissTheme.InkMuted, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

                // Colored underline accent directly under KPI
                using (SolidBrush ub = new SolidBrush(KpiAccent))
                {
                    int barH = Math.Max(2, SwissTheme.S(_scale, 3));
                    g.FillRectangle(ub, kx, headerH - barH - 1, kpiTotalW, barH);
                }
            }

            // Hairline divider
            using (Pen div = new Pen(SwissTheme.Border, 1f))
            {
                g.DrawLine(div, SwissTheme.S(_scale, 1), headerH, Width - SwissTheme.S(_scale, 2), headerH);
            }

            // Chart plot area
            int plotLeft = padX + SwissTheme.S(_scale, 26);
            int plotRight = Width - padX;
            int plotTop = headerH + SwissTheme.S(_scale, 14);
            int plotBottom = Height - SwissTheme.S(_scale, 24);
            int plotW = Math.Max(40, plotRight - plotLeft);
            int plotH = Math.Max(30, plotBottom - plotTop);

            // Horizontal dashed grid lines
            int[] yTicks = new int[] { 30, 50, 70, 90 };
            using (Pen grid = new Pen(SwissTheme.GridLine, 1f))
            using (Font fAxis = SwissTheme.FontRegular(7.0f))
            {
                grid.DashStyle = DashStyle.Dash;
                grid.DashPattern = new float[] { 2.5f, 2.5f };

                for (int i = 0; i < yTicks.Length; i++)
                {
                    if (yTicks[i] < MinY || yTicks[i] > MaxY) continue;
                    float y = ValueToY(yTicks[i], plotTop, plotH);
                    g.DrawLine(grid, plotLeft, y, plotRight, y);
                    TextRenderer.DrawText(g, yTicks[i].ToString(), fAxis,
                        new Rectangle(padX - SwissTheme.S(_scale, 2), (int)(y - SwissTheme.S(_scale, 8)), SwissTheme.S(_scale, 24), SwissTheme.S(_scale, 16)),
                        SwissTheme.InkLight, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }

                // Alert threshold subtle dashed line
                if (AlertThreshold >= MinY && AlertThreshold <= MaxY)
                {
                    using (Pen alertPen = new Pen(Color.FromArgb(140, SwissTheme.Red), 1f))
                    {
                        alertPen.DashStyle = DashStyle.Dash;
                        alertPen.DashPattern = new float[] { 4f, 4f };
                        float ay = ValueToY(AlertThreshold, plotTop, plotH);
                        g.DrawLine(alertPen, plotLeft, ay, plotRight, ay);
                    }
                }

                // Filter visible samples for selected window
                List<ChartSample> visible = GetVisibleSamples();
                if (visible.Count == 0)
                {
                    TextRenderer.DrawText(g, "Waiting for sensor samples...", fAxis,
                        new Rectangle(plotLeft, plotTop, plotW, plotH),
                        SwissTheme.InkLight, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    return;
                }

                DateTime tEnd = visible[visible.Count - 1].TimeUtc;
                int winSec = ShowWindowSelector ? _windowSeconds[_activeWindowIndex] : 300;
                DateTime tStart = (winSec > 0)
                    ? tEnd.AddSeconds(-winSec)
                    : visible[0].TimeUtc;
                double spanSec = Math.Max(10.0, (tEnd - tStart).TotalSeconds);

                // Minimal bottom X ticks
                int ticks = ShowWindowSelector ? 4 : 3;
                for (int i = 0; i < ticks; i++)
                {
                    float frac = ticks == 1 ? 1f : (float)i / (ticks - 1);
                    float tx = plotLeft + frac * plotW;
                    DateTime dt = tStart.AddSeconds(frac * spanSec).ToLocalTime();
                    string lbl = (i == ticks - 1) ? "now" : dt.ToString("HH:mm:ss");
                    if (lbl.Length > 5 && !ShowWindowSelector) lbl = dt.ToString("HH:mm");
                    TextFormatFlags align = i == 0 ? TextFormatFlags.Left : (i == ticks - 1 ? TextFormatFlags.Right : TextFormatFlags.HorizontalCenter);
                    int boxW = SwissTheme.S(_scale, 64);
                    int bx = i == 0 ? (int)tx : (i == ticks - 1 ? (int)tx - boxW : (int)tx - boxW / 2);
                    TextRenderer.DrawText(g, lbl, fAxis,
                        new Rectangle(bx, plotBottom + SwissTheme.S(_scale, 4), boxW, SwissTheme.S(_scale, 16)),
                        SwissTheme.InkLight, align | TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }

                // Map points
                PointF[] pts = new PointF[visible.Count];
                for (int i = 0; i < visible.Count; i++)
                {
                    double fracX = (visible[i].TimeUtc - tStart).TotalSeconds / spanSec;
                    if (fracX < 0) fracX = 0;
                    if (fracX > 1) fracX = 1;
                    pts[i] = new PointF(
                        (float)(plotLeft + fracX * plotW),
                        ValueToY(visible[i].Value, plotTop, plotH));
                }

                if (pts.Length == 1)
                {
                    using (SolidBrush db = new SolidBrush(KpiAccent))
                    {
                        float r = 3f * _scale;
                        g.FillEllipse(db, pts[0].X - r, pts[0].Y - r, r * 2f, r * 2f);
                    }
                    return;
                }

                // Soft translucent area fill under line
                using (GraphicsPath area = new GraphicsPath())
                {
                    area.AddLine(pts[0].X, plotBottom, pts[0].X, pts[0].Y);
                    if (pts.Length >= 3)
                        area.AddCurve(pts, 0.35f);
                    else
                        area.AddLines(pts);
                    area.AddLine(pts[pts.Length - 1].X, pts[pts.Length - 1].Y, pts[pts.Length - 1].X, plotBottom);
                    area.CloseFigure();

                    Color fillTop = Color.FromArgb(30, KpiAccent);
                    Color fillBot = Color.FromArgb(4, KpiAccent);
                    using (LinearGradientBrush lgb = new LinearGradientBrush(
                        new Rectangle(plotLeft, plotTop, plotW, Math.Max(2, plotH)), fillTop, fillBot, 90f))
                    {
                        g.FillPath(lgb, area);
                    }
                }

                // Smooth thin colored series stroke
                using (Pen line = new Pen(KpiAccent, Math.Max(1.6f, 1.75f * _scale)))
                {
                    line.LineJoin = LineJoin.Round;
                    line.StartCap = LineCap.Round;
                    line.EndCap = LineCap.Round;
                    if (pts.Length >= 3)
                        g.DrawCurve(line, pts, 0.35f);
                    else
                        g.DrawLines(line, pts);
                }

                // Crisp live endpoint dot
                PointF last = pts[pts.Length - 1];
                float dr = 3.2f * _scale;
                using (SolidBrush halo = new SolidBrush(Color.FromArgb(65, KpiAccent)))
                using (SolidBrush dot = new SolidBrush(KpiAccent))
                {
                    g.FillEllipse(halo, last.X - dr * 1.9f, last.Y - dr * 1.9f, dr * 3.8f, dr * 3.8f);
                    g.FillEllipse(dot, last.X - dr, last.Y - dr, dr * 2f, dr * 2f);
                }
            }
        }

        private List<ChartSample> GetVisibleSamples()
        {
            if (_samples.Count == 0) return _samples;
            int winSec = ShowWindowSelector ? _windowSeconds[_activeWindowIndex] : 300;
            if (winSec <= 0) return _samples;

            DateTime cutoff = _samples[_samples.Count - 1].TimeUtc.AddSeconds(-winSec);
            List<ChartSample> list = new List<ChartSample>();
            for (int i = 0; i < _samples.Count; i++)
            {
                if (_samples[i].TimeUtc >= cutoff)
                {
                    list.Add(_samples[i]);
                }
            }
            if (list.Count == 0) list.Add(_samples[_samples.Count - 1]);
            return list;
        }

        private float ValueToY(double val, int plotTop, int plotH)
        {
            double clamped = Math.Max(MinY, Math.Min(MaxY, val));
            double norm = (clamped - MinY) / Math.Max(1.0, MaxY - MinY);
            return (float)(plotTop + plotH - norm * plotH);
        }
    }

    public class ProcessActionEventArgs : EventArgs
    {
        public int Pid { get; set; }
        public string ProcessName { get; set; }
        public string Action { get; set; } // "throttle", "restore", "kill", "killall"
    }

    /// <summary>
    /// Minimal Swiss hairline process table with inline Throttle/Kill pills.
    /// Used both as a compact 4-row card on Dashboard and full-height table on Processes.
    /// </summary>
    public class SwissProcessTable : Control
    {
        private readonly float _scale;
        private List<ProcessCulprit> _rows = new List<ProcessCulprit>();
        private int _hoverRow = -1;
        private int _selectedPid = -1;

        private struct RowHit
        {
            public int Pid;
            public string Name;
            public Rectangle RowRect;
            public Rectangle ThrottleRect;
            public Rectangle KillRect;
            public bool IsProtected;
            public bool IsThrottled;
        }
        private readonly List<RowHit> _hits = new List<RowHit>();
        private Rectangle _linkRect = Rectangle.Empty;

        public string Title { get; set; }
        public string Subtitle { get; set; }
        public bool CompactMode { get; set; }
        public int MaxVisibleRows { get; set; }
        public string HeaderLinkText { get; set; }

        public int SelectedPid { get { return _selectedPid; } }
        public string SelectedName
        {
            get
            {
                for (int i = 0; i < _rows.Count; i++)
                    if (_rows[i].Pid == _selectedPid) return _rows[i].Name;
                return null;
            }
        }

        public event EventHandler<ProcessActionEventArgs> ProcessAction;
        public event EventHandler HeaderLinkClicked;

        public SwissProcessTable(float scale)
        {
            _scale = scale;
            Title = "Active Load";
            Subtitle = "Top processes";
            MaxVisibleRows = 12;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = SwissTheme.Canvas;
        }

        public void SetRows(List<ProcessCulprit> culprits)
        {
            _rows = culprits ?? new List<ProcessCulprit>();
            if (Visible) Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int newHover = -1;
            bool hand = _linkRect.Contains(e.Location);
            for (int i = 0; i < _hits.Count; i++)
            {
                if (_hits[i].RowRect.Contains(e.Location))
                {
                    newHover = i;
                    if (!_hits[i].IsProtected && (_hits[i].ThrottleRect.Contains(e.Location) || _hits[i].KillRect.Contains(e.Location)))
                    {
                        hand = true;
                    }
                    break;
                }
            }
            Cursor = hand ? Cursors.Hand : Cursors.Default;
            if (newHover != _hoverRow)
            {
                _hoverRow = newHover;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hoverRow != -1) { _hoverRow = -1; Invalidate(); }
            Cursor = Cursors.Default;
            base.OnMouseLeave(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;

            if (_linkRect.Contains(e.Location) && HeaderLinkClicked != null)
            {
                HeaderLinkClicked(this, EventArgs.Empty);
                return;
            }

            for (int i = 0; i < _hits.Count; i++)
            {
                RowHit h = _hits[i];
                if (!h.IsProtected && h.ThrottleRect.Contains(e.Location))
                {
                    if (ProcessAction != null)
                        ProcessAction(this, new ProcessActionEventArgs { Pid = h.Pid, ProcessName = h.Name, Action = h.IsThrottled ? "restore" : "throttle" });
                    return;
                }
                if (!h.IsProtected && h.KillRect.Contains(e.Location))
                {
                    if (ProcessAction != null)
                        ProcessAction(this, new ProcessActionEventArgs { Pid = h.Pid, ProcessName = h.Name, Action = "kill" });
                    return;
                }
                if (h.RowRect.Contains(e.Location))
                {
                    _selectedPid = h.Pid;
                    Invalidate();
                    return;
                }
            }
            base.OnMouseClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(SwissTheme.Canvas);
            SwissTheme.DrawCardChrome(g, ClientRectangle, _scale);

            _hits.Clear();
            _linkRect = Rectangle.Empty;

            int padX = SwissTheme.S(_scale, 22);
            int headerH = SwissTheme.S(_scale, 52);

            using (Font fTitle = SwissTheme.FontBold(10.5f))
            using (Font fSub = SwissTheme.FontRegular(7.6f))
            {
                int rightReserve = string.IsNullOrEmpty(HeaderLinkText) ? 0 : SwissTheme.S(_scale, 90);
                TextRenderer.DrawText(g, Title, fTitle,
                    new Rectangle(padX, SwissTheme.S(_scale, 10), Math.Max(40, Width - padX * 2 - rightReserve), SwissTheme.S(_scale, 22)),
                    SwissTheme.Ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, Subtitle, fSub,
                    new Rectangle(padX, SwissTheme.S(_scale, 30), Math.Max(40, Width - padX * 2 - rightReserve), SwissTheme.S(_scale, 16)),
                    SwissTheme.InkMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                if (!string.IsNullOrEmpty(HeaderLinkText))
                {
                    Size lsz = TextRenderer.MeasureText(HeaderLinkText, fSub, new Size(SwissTheme.S(_scale, 120), SwissTheme.S(_scale, 24)), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                    _linkRect = new Rectangle(Width - padX - lsz.Width - SwissTheme.S(_scale, 4), SwissTheme.S(_scale, 15), lsz.Width + SwissTheme.S(_scale, 6), SwissTheme.S(_scale, 22));
                    TextRenderer.DrawText(g, HeaderLinkText, fSub, _linkRect, SwissTheme.InkMuted,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                }
            }

            using (Pen div = new Pen(SwissTheme.Border, 1f))
            {
                g.DrawLine(div, SwissTheme.S(_scale, 1), headerH, Width - SwissTheme.S(_scale, 2), headerH);
            }

            // Column headers
            int colHeadY = headerH + SwissTheme.S(_scale, 4);
            int colHeadH = SwissTheme.S(_scale, 22);
            int tableW = Width - padX * 2;
            int actionW = SwissTheme.S(_scale, CompactMode ? 114 : 138);
            int memW = CompactMode ? 0 : SwissTheme.S(_scale, 76);
            int statusW = CompactMode ? 0 : SwissTheme.S(_scale, 108);
            int gpuW = SwissTheme.S(_scale, CompactMode ? 58 : 80);
            int cpuW = SwissTheme.S(_scale, CompactMode ? 52 : 70);
            int nameW = Math.Max(SwissTheme.S(_scale, 80), tableW - actionW - memW - statusW - gpuW - cpuW - SwissTheme.S(_scale, 8));

            int xName = padX;
            int xCpu = xName + nameW;
            int xGpu = xCpu + cpuW;
            int xMem = xGpu + gpuW;
            int xStatus = xMem + memW;
            int xAct = Width - padX - actionW;

            using (Font fCol = SwissTheme.FontSemi(6.8f))
            {
                TextRenderer.DrawText(g, "APPLICATION", fCol, new Rectangle(xName, colHeadY, nameW, colHeadH), SwissTheme.InkLight, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, "CPU", fCol, new Rectangle(xCpu, colHeadY, cpuW, colHeadH), SwissTheme.InkLight, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, "GPU", fCol, new Rectangle(xGpu, colHeadY, gpuW, colHeadH), SwissTheme.InkLight, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (!CompactMode)
                {
                    TextRenderer.DrawText(g, "RAM", fCol, new Rectangle(xMem, colHeadY, memW, colHeadH), SwissTheme.InkLight, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    TextRenderer.DrawText(g, "STATUS", fCol, new Rectangle(xStatus + SwissTheme.S(_scale, 12), colHeadY, statusW - SwissTheme.S(_scale, 12), colHeadH), SwissTheme.InkLight, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
                TextRenderer.DrawText(g, "ACTION", fCol, new Rectangle(xAct, colHeadY, actionW, colHeadH), SwissTheme.InkLight, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }

            int listTop = colHeadY + colHeadH;
            int availH = Height - listTop - SwissTheme.S(_scale, 8);
            int rowH = SwissTheme.S(_scale, CompactMode ? 24 : 30);
            int maxRowsByHeight = Math.Max(0, availH / rowH);
            int count = Math.Min(_rows.Count, Math.Min(MaxVisibleRows, maxRowsByHeight));

            if (count == 0)
            {
                using (Font fEmpty = SwissTheme.FontRegular(8.2f))
                {
                    TextRenderer.DrawText(g, "System quiet — no heavy active processes.", fEmpty,
                        new Rectangle(padX, listTop, tableW, Math.Max(rowH, availH)),
                        SwissTheme.InkLight, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
                return;
            }

            using (Font fCell = SwissTheme.FontRegular(CompactMode ? 7.9f : 8.3f))
            using (Font fCellSemi = SwissTheme.FontSemi(CompactMode ? 7.9f : 8.3f))
            using (Font fBtn = SwissTheme.FontSemi(6.9f))
            using (Pen rowDiv = new Pen(Color.FromArgb(238, 241, 244), 1f))
            {
                for (int i = 0; i < count; i++)
                {
                    ProcessCulprit c = _rows[i];
                    int ry = listTop + i * rowH;
                    Rectangle rowRect = new Rectangle(padX - SwissTheme.S(_scale, 6), ry, tableW + SwissTheme.S(_scale, 12), rowH);

                    if (c.Pid == _selectedPid)
                    {
                        using (SolidBrush sb = new SolidBrush(Color.FromArgb(233, 239, 244)))
                            g.FillRectangle(sb, rowRect);
                    }
                    else if (i == _hoverRow)
                    {
                        using (SolidBrush hb = new SolidBrush(SwissTheme.SurfaceSubtle))
                            g.FillRectangle(hb, rowRect);
                    }

                    if (i > 0)
                    {
                        g.DrawLine(rowDiv, xName, ry, Width - padX, ry);
                    }

                    Color nameCol = c.IsProtectedSystem ? SwissTheme.InkMuted : SwissTheme.Ink;
                    string display = CompactMode ? c.Name : string.Format("{0}  ({1})", c.Name, c.Pid);
                    TextRenderer.DrawText(g, display, c.IsProtectedSystem ? fCell : fCellSemi,
                        new Rectangle(xName, ry, nameW, rowH), nameCol,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                    Color cpuCol = c.CpuPercent >= 15 ? SwissTheme.RedText : (c.CpuPercent >= 6 ? SwissTheme.AmberText : SwissTheme.InkMuted);
                    TextRenderer.DrawText(g, string.Format("{0:0.0}%", c.CpuPercent), fCell,
                        new Rectangle(xCpu, ry, cpuW, rowH), cpuCol,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                    string gpuTxt = c.UsesNvidiaGpu ? string.Format("{0:0}%*", c.GpuPercent) : string.Format("{0:0.0}%", c.GpuPercent);
                    Color gpuCol = c.GpuPercent >= 15 ? SwissTheme.RedText : (c.UsesNvidiaGpu ? SwissTheme.AmberText : SwissTheme.InkMuted);
                    TextRenderer.DrawText(g, gpuTxt, fCell,
                        new Rectangle(xGpu, ry, gpuW, rowH), gpuCol,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                    if (!CompactMode)
                    {
                        TextRenderer.DrawText(g, c.MemoryMb + " MB", fCell,
                            new Rectangle(xMem, ry, memW, rowH), SwissTheme.InkMuted,
                            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                        string st = c.IsProtectedSystem ? "System" : (c.IsSoftThrottled ? "E-Cores" : "Active");
                        Color stCol = c.IsProtectedSystem ? SwissTheme.InkLight : (c.IsSoftThrottled ? SwissTheme.GreenText : SwissTheme.InkMuted);
                        TextRenderer.DrawText(g, st, fCell,
                            new Rectangle(xStatus + SwissTheme.S(_scale, 12), ry, statusW - SwissTheme.S(_scale, 12), rowH), stCol,
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    }

                    RowHit hit = new RowHit
                    {
                        Pid = c.Pid,
                        Name = c.Name,
                        RowRect = rowRect,
                        IsProtected = c.IsProtectedSystem,
                        IsThrottled = c.IsSoftThrottled
                    };

                    if (c.IsProtectedSystem)
                    {
                        TextRenderer.DrawText(g, "Protected", fBtn,
                            new Rectangle(xAct, ry, actionW, rowH), SwissTheme.InkLight,
                            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    }
                    else
                    {
                        int bh = SwissTheme.S(_scale, CompactMode ? 18 : 21);
                        int by = ry + (rowH - bh) / 2;
                        int killW = SwissTheme.S(_scale, CompactMode ? 36 : 44);
                        int thrW = SwissTheme.S(_scale, CompactMode ? 54 : 68);
                        int killX = Width - padX - killW;
                        int thrX = killX - SwissTheme.S(_scale, 5) - thrW;

                        hit.ThrottleRect = new Rectangle(thrX, by, thrW, bh);
                        hit.KillRect = new Rectangle(killX, by, killW, bh);

                        Color thrBg = c.IsSoftThrottled ? SwissTheme.PaletteMint : SwissTheme.SurfaceSubtle;
                        SwissTheme.FillRoundRect(g, thrBg, hit.ThrottleRect, bh / 2f);
                        TextRenderer.DrawText(g, c.IsSoftThrottled ? "Restore" : "Throttle", fBtn, hit.ThrottleRect,
                            SwissTheme.ContrastTextFor(thrBg),
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                        SwissTheme.FillRoundRect(g, SwissTheme.PaletteRed, hit.KillRect, bh / 2f);
                        TextRenderer.DrawText(g, "Kill", fBtn, hit.KillRect, SwissTheme.ContrastTextFor(SwissTheme.PaletteRed),
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    }

                    _hits.Add(hit);
                }
            }
        }
    }

    /// <summary>
    /// Flat Swiss radio tile for fan control mode selection.
    /// </summary>
    public class SwissRadioTile : Control
    {
        private readonly float _scale;
        private bool _selected;
        private bool _hovered;

        public string Title { get; set; }
        public string Description { get; set; }
        public bool Selected
        {
            get { return _selected; }
            set { if (_selected != value) { _selected = value; Invalidate(); } }
        }

        public SwissRadioTile(string title, string description, float scale)
        {
            Title = title;
            Description = description;
            _scale = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            BackColor = SwissTheme.Surface;
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // Borderless Fan Control option rows (no outer border, clean padding/margins, tight title-to-desc spacing)
            g.Clear(SwissTheme.Surface);
            Color bg = _selected ? SwissTheme.SecondaryContainer : (_hovered ? SwissTheme.SurfaceSubtle : SwissTheme.Surface);
            float rad = Math.Min(SwissTheme.S(_scale, 14), Height / 2f);
            RectangleF r = new RectangleF(0f, 0f, Width, Height);
            if (_selected || _hovered)
                SwissTheme.FillRoundRect(g, bg, r, rad);

            // Minimal borderless circle radio indicator
            int radPx = SwissTheme.S(_scale, 14);
            int rx = SwissTheme.S(_scale, 12);
            int ry = (Height - radPx) / 2;
            using (SolidBrush outer = new SolidBrush(_selected ? SwissTheme.PaletteBlue : SwissTheme.HoverBg))
            {
                g.FillEllipse(outer, rx, ry, radPx, radPx);
            }
            if (_selected)
            {
                int inner = SwissTheme.S(_scale, 6);
                using (SolidBrush db = new SolidBrush(Color.White))
                {
                    g.FillEllipse(db, rx + (radPx - inner) / 2f, ry + (radPx - inner) / 2f, inner, inner);
                }
            }

            int tx = rx + radPx + SwissTheme.S(_scale, 12);
            int tw = Math.Max(40, Width - tx - SwissTheme.S(_scale, 12));
            // Tight distance between heading and description
            int blockH = SwissTheme.S(_scale, 31);
            int titleY = Math.Max(SwissTheme.S(_scale, 2), (Height - blockH) / 2);
            int descY = titleY + SwissTheme.S(_scale, 16);
            using (Font fTitle = SwissTheme.FontBold(Height < SwissTheme.S(_scale, 41) ? 8.6f : 9.0f))
            using (Font fDesc = SwissTheme.FontRegular(Height < SwissTheme.S(_scale, 41) ? 7.3f : 7.5f))
            {
                TextRenderer.DrawText(g, Title, fTitle,
                    new Rectangle(tx, titleY, tw, SwissTheme.S(_scale, 17)),
                    SwissTheme.Ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, Description, fDesc,
                    new Rectangle(tx, descY, tw, SwissTheme.S(_scale, 15)),
                    SwissTheme.InkMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }
    }

    public struct DualFanSample
    {
        public DateTime TimeUtc;
        public int Fan1Rpm; // -1 if unavailable
        public int Fan2Rpm; // -1 if unavailable
    }

    /// <summary>
    /// Airthings-inspired dual-fan live RPM card showing both Fan 1 (CPU) and Fan 2 (GPU)
    /// individually with bearing-health indicators and an honest straight-segment dual-series
    /// RPM chart (never overshoots below 0 RPM when a fan stops or stalls).
    /// </summary>
    public class SwissDualFanCard : Control
    {
        private readonly float _scale;
        private readonly List<DualFanSample> _samples = new List<DualFanSample>();
        private const int MaxSamples = 600;
        private const int WindowSeconds = 300; // 5 MIN matching GPU card

        public string Title { get; set; }
        public string Subtitle { get; set; }
        public string PillText { get; set; }
        public Color PillColor { get; set; }
        public bool WmiSupported { get; set; }
        public bool ReadSucceeded { get; set; }
        public FanUnitHealth Fan1Health { get; set; }
        public FanUnitHealth Fan2Health { get; set; }

        public SwissDualFanCard(float scale)
        {
            _scale = scale;
            Title = "Cooling Fans";
            Subtitle = "Individual RPM monitor";
            PillText = "Auto";
            PillColor = SwissTheme.SlatePill;
            Fan1Health = new FanUnitHealth(1);
            Fan2Health = new FanUnitHealth(2);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = SwissTheme.Canvas;
        }

        public void AddSample(DateTime timeUtc, int fan1Rpm, int fan2Rpm)
        {
            if (fan1Rpm < 0 && fan2Rpm < 0) return;
            _samples.Add(new DualFanSample { TimeUtc = timeUtc, Fan1Rpm = fan1Rpm, Fan2Rpm = fan2Rpm });
            if (_samples.Count > MaxSamples) _samples.RemoveAt(0);
            if (Visible) Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(SwissTheme.Canvas);
            SwissTheme.DrawCardChrome(g, ClientRectangle, _scale);

            int padX = SwissTheme.S(_scale, 20);
            int headerH = SwissTheme.S(_scale, 44);

            // Mode pill (right)
            int pillRight = Width - padX;
            if (!string.IsNullOrEmpty(PillText))
            {
                using (Font fPill = SwissTheme.FontSemi(7.0f))
                {
                    Size sz = TextRenderer.MeasureText(PillText, fPill, new Size(SwissTheme.S(_scale, 110), SwissTheme.S(_scale, 22)), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                    int pw = sz.Width + SwissTheme.S(_scale, 14);
                    int ph = SwissTheme.S(_scale, 19);
                    int px = pillRight - pw;
                    int py = (headerH - ph) / 2;
                    RectangleF pr = new RectangleF(px, py, pw, ph);
                    SwissTheme.FillRoundRect(g, PillColor, pr, ph / 2f);
                    TextRenderer.DrawText(g, PillText, fPill, Rectangle.Round(pr), SwissTheme.ContrastTextFor(PillColor),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                    pillRight = px - SwissTheme.S(_scale, 8);
                }
            }

            // Title & subtitle
            int titleW = Math.Max(40, pillRight - padX);
            using (Font fTitle = SwissTheme.FontBold(10.2f))
            using (Font fSub = SwissTheme.FontRegular(7.3f))
            {
                TextRenderer.DrawText(g, Title, fTitle,
                    new Rectangle(padX, SwissTheme.S(_scale, 6), titleW, SwissTheme.S(_scale, 20)),
                    SwissTheme.Ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, Subtitle, fSub,
                    new Rectangle(padX, SwissTheme.S(_scale, 24), titleW, SwissTheme.S(_scale, 15)),
                    SwissTheme.InkMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }

            // Header hairline divider
            using (Pen div = new Pen(SwissTheme.Border, 1f))
            {
                g.DrawLine(div, 1, headerH, Width - 2, headerH);
            }

            // Dual KPI strip: Fan 1 (CPU) | Fan 2 (GPU)
            int kpiTop = headerH;
            int kpiH = SwissTheme.S(_scale, 42);
            int midX = Width / 2;

            using (Pen vDiv = new Pen(SwissTheme.Border, 1f))
            {
                g.DrawLine(vDiv, midX, kpiTop + SwissTheme.S(_scale, 6), midX, kpiTop + kpiH - SwissTheme.S(_scale, 6));
            }

            DrawFanKpi(g, new Rectangle(padX, kpiTop, Math.Max(40, midX - padX - SwissTheme.S(_scale, 10)), kpiH),
                Fan1Health, SwissTheme.Fan1Blue, "FAN 1 · CPU");
            DrawFanKpi(g, new Rectangle(midX + SwissTheme.S(_scale, 12), kpiTop, Math.Max(40, Width - padX - (midX + SwissTheme.S(_scale, 12))), kpiH),
                Fan2Health, SwissTheme.Fan2Violet, "FAN 2 · GPU");

            // Dual-series RPM time-series plot
            int plotLeft = padX + SwissTheme.S(_scale, 26);
            int plotRight = Width - padX;
            int plotTop = kpiTop + kpiH + SwissTheme.S(_scale, 10);
            int plotBottom = Height - SwissTheme.S(_scale, 22);
            int plotW = Math.Max(40, plotRight - plotLeft);
            int plotH = Math.Max(26, plotBottom - plotTop);

            List<DualFanSample> visible = GetVisibleSamples();
            using (Font fAxis = SwissTheme.FontRegular(6.8f))
            {
                if (!WmiSupported && visible.Count == 0)
                {
                    using (Pen borderBox = new Pen(SwissTheme.Border, 1f))
                    {
                        borderBox.DashStyle = DashStyle.Dash;
                        borderBox.DashPattern = new float[] { 3f, 3f };
                        g.DrawRectangle(borderBox, plotLeft, plotTop, plotW, plotH);
                    }
                    TextRenderer.DrawText(g, "Elevate to Admin to read HP BIOS fan RPM", fAxis,
                        new Rectangle(plotLeft, plotTop, plotW, plotH),
                        SwissTheme.InkLight, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    return;
                }

                // Auto-scale Y axis cleanly in 1000 RPM steps (minimum 4000 RPM ceiling)
                int peak = 0;
                for (int i = 0; i < visible.Count; i++)
                {
                    if (visible[i].Fan1Rpm > peak) peak = visible[i].Fan1Rpm;
                    if (visible[i].Fan2Rpm > peak) peak = visible[i].Fan2Rpm;
                }
                int maxY = Math.Max(4000, ((peak + 1199) / 1000) * 1000);
                if (maxY < 4000) maxY = 4000;
                int midYVal = maxY / 2;
                int[] yTicks = new int[] { 0, midYVal, maxY };

                using (Pen grid = new Pen(SwissTheme.GridLine, 1f))
                {
                    grid.DashStyle = DashStyle.Dash;
                    grid.DashPattern = new float[] { 2.5f, 2.5f };

                    for (int i = 0; i < yTicks.Length; i++)
                    {
                        float y = RpmToY(yTicks[i], maxY, plotTop, plotH);
                        g.DrawLine(grid, plotLeft, y, plotRight, y);
                        string lbl = FormatTickK(yTicks[i]);
                        TextRenderer.DrawText(g, lbl, fAxis,
                            new Rectangle(padX - SwissTheme.S(_scale, 2), (int)(y - SwissTheme.S(_scale, 9)), SwissTheme.S(_scale, 24), SwissTheme.S(_scale, 14)),
                            SwissTheme.InkLight, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                    }
                }

                if (visible.Count == 0)
                {
                    TextRenderer.DrawText(g, "Waiting for fan RPM samples...", fAxis,
                        new Rectangle(plotLeft, plotTop, plotW, plotH),
                        SwissTheme.InkLight, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    return;
                }

                DateTime tEnd = visible[visible.Count - 1].TimeUtc;
                DateTime tStart = tEnd.AddSeconds(-WindowSeconds);
                double spanSec = Math.Max(10.0, (tEnd - tStart).TotalSeconds);

                // Bottom X ticks
                int ticks = 3;
                for (int i = 0; i < ticks; i++)
                {
                    float frac = (float)i / (ticks - 1);
                    float tx = plotLeft + frac * plotW;
                    DateTime dt = tStart.AddSeconds(frac * spanSec).ToLocalTime();
                    string lbl = (i == ticks - 1) ? "now" : dt.ToString("HH:mm");
                    TextFormatFlags align = i == 0 ? TextFormatFlags.Left : (i == ticks - 1 ? TextFormatFlags.Right : TextFormatFlags.HorizontalCenter);
                    int boxW = SwissTheme.S(_scale, 52);
                    int bx = i == 0 ? (int)tx : (i == ticks - 1 ? (int)tx - boxW : (int)tx - boxW / 2);
                    TextRenderer.DrawText(g, lbl, fAxis,
                        new Rectangle(bx, plotBottom + SwissTheme.S(_scale, 3), boxW, SwissTheme.S(_scale, 14)),
                        SwissTheme.InkLight, align | TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }

                // Draw Fan 2 first, Fan 1 second (distinct colors, straight segments for honest 0 RPM drops)
                DrawFanSeries(g, visible, false, tStart, spanSec, maxY, plotLeft, plotTop, plotW, plotH, SwissTheme.Fan2Violet);
                DrawFanSeries(g, visible, true, tStart, spanSec, maxY, plotLeft, plotTop, plotW, plotH, SwissTheme.Fan1Blue);
            }
        }

        private void DrawFanKpi(Graphics g, Rectangle area, FanUnitHealth h, Color seriesColor, string baseLabel)
        {
            string valStr;
            string unitStr = "";
            Color valColor = SwissTheme.Ink;
            Color barColor = seriesColor;
            string labelText = baseLabel;

            if (!WmiSupported)
            {
                valStr = "Admin";
                valColor = SwissTheme.InkLight;
                barColor = SwissTheme.BorderStrong;
            }
            else if (h == null || h.CurrentRpm < 0)
            {
                valStr = (h != null && h.StatusText == "Not present") ? "N/A" : "--";
                valColor = SwissTheme.InkLight;
                barColor = SwissTheme.BorderStrong;
            }
            else
            {
                valStr = h.CurrentRpm.ToString();
                unitStr = "RPM";
                if (h.State == FanHealthState.PossibleStall)
                {
                    valColor = SwissTheme.RedText;
                    barColor = SwissTheme.Red;
                    labelText = h.FanIndex == 1 ? "FAN 1 · STALL" : "FAN 2 · STALL";
                }
                else if (h.IsCritical)
                {
                    valColor = SwissTheme.RedText;
                    barColor = SwissTheme.Red;
                    labelText = h.IsFlaggedBearingFan
                        ? (h.FanIndex == 1 ? "FAN 1 · WEAR" : "FAN 2 · WEAR")
                        : (h.FanIndex == 1 ? "FAN 1 · MAX" : "FAN 2 · MAX");
                }
                else if (h.State == FanHealthState.UnsteadyRpm)
                {
                    valColor = SwissTheme.AmberText;
                    barColor = SwissTheme.Amber;
                    labelText = h.FanIndex == 1 ? "FAN 1 · UNSTEADY" : "FAN 2 · UNSTEADY";
                }
                else if (h.State == FanHealthState.HighRpmStrain)
                {
                    valColor = SwissTheme.AmberText;
                    barColor = SwissTheme.Amber;
                    labelText = h.IsFlaggedBearingFan
                        ? (h.FanIndex == 1 ? "FAN 1 · STRAIN" : "FAN 2 · STRAIN")
                        : (h.FanIndex == 1 ? "FAN 1 · HIGH" : "FAN 2 · HIGH");
                }
                else if (h.IsFlaggedBearingFan)
                {
                    labelText = h.FanIndex == 1 ? "FAN 1 · BEARING" : "FAN 2 · BEARING";
                }
            }

            int dotSz = SwissTheme.S(_scale, 7);
            int iconSz = SwissTheme.S(_scale, 16);
            int tx = area.X + iconSz + SwissTheme.S(_scale, 6);
            int tw = Math.Max(20, area.Right - tx);

            SwissTheme.DrawMetricIcon(g, SwissIconKind.Fan,
                new RectangleF(area.X, area.Y + SwissTheme.S(_scale, 9), iconSz, iconSz), seriesColor);

            using (Font fVal = SwissTheme.FontBold(12.8f))
            using (Font fUnit = SwissTheme.FontRegular(6.8f))
            using (Font fLbl = SwissTheme.FontSemi(6.2f))
            {
                Size vSz = TextRenderer.MeasureText(g, valStr, fVal, new Size(tw, SwissTheme.S(_scale, 22)),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, valStr, fVal,
                    new Rectangle(tx, area.Y + SwissTheme.S(_scale, 4), tw, SwissTheme.S(_scale, 21)),
                    valColor, TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

                if (!string.IsNullOrEmpty(unitStr))
                {
                    int ux = tx + vSz.Width + SwissTheme.S(_scale, 2);
                    int uw = Math.Max(0, area.Right - ux);
                    if (uw > SwissTheme.S(_scale, 16))
                    {
                        TextRenderer.DrawText(g, unitStr, fUnit,
                            new Rectangle(ux, area.Y + SwissTheme.S(_scale, 9), uw, SwissTheme.S(_scale, 15)),
                            SwissTheme.InkMuted, TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                    }
                }

                // Small bearing-watch amber dot on right of label row when flagged
                int lblRightReserve = 0;
                if (h != null && h.IsFlaggedBearingFan)
                {
                    lblRightReserve = dotSz + SwissTheme.S(_scale, 4);
                    using (SolidBrush bd = new SolidBrush(h.IsCritical ? SwissTheme.Red : SwissTheme.Amber))
                        g.FillEllipse(bd, area.Right - dotSz, area.Y + SwissTheme.S(_scale, 27), dotSz, dotSz);
                }

                Color lblCol = (h != null && h.IsCritical) ? SwissTheme.RedText
                    : ((h != null && (h.IsWarning || h.IsFlaggedBearingFan)) ? SwissTheme.AmberText : SwissTheme.InkMuted);
                TextRenderer.DrawText(g, labelText, fLbl,
                    new Rectangle(tx, area.Y + SwissTheme.S(_scale, 24), Math.Max(16, tw - lblRightReserve), SwissTheme.S(_scale, 13)),
                    lblCol, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }

            // Clean underline bar matching Airthings KPI accent
            int barH = Math.Max(2, SwissTheme.S(_scale, 3));
            using (SolidBrush ub = new SolidBrush(barColor))
            {
                g.FillRectangle(ub, area.X, area.Bottom - barH, Math.Max(12, area.Width), barH);
            }
        }

        private void DrawFanSeries(
            Graphics g,
            List<DualFanSample> visible,
            bool isFan1,
            DateTime tStart,
            double spanSec,
            int maxY,
            int plotLeft,
            int plotTop,
            int plotW,
            int plotH,
            Color color)
        {
            List<PointF> pts = new List<PointF>(visible.Count);
            for (int i = 0; i < visible.Count; i++)
            {
                int val = isFan1 ? visible[i].Fan1Rpm : visible[i].Fan2Rpm;
                if (val < 0) continue;
                double fracX = (visible[i].TimeUtc - tStart).TotalSeconds / spanSec;
                if (fracX < 0) fracX = 0;
                if (fracX > 1) fracX = 1;
                pts.Add(new PointF(
                    (float)(plotLeft + fracX * plotW),
                    RpmToY(val, maxY, plotTop, plotH)));
            }

            if (pts.Count == 0) return;

            if (pts.Count >= 2)
            {
                using (Pen line = new Pen(color, Math.Max(1.5f, 1.65f * _scale)))
                {
                    line.LineJoin = LineJoin.Round;
                    line.StartCap = LineCap.Round;
                    line.EndCap = LineCap.Round;
                    g.DrawLines(line, pts.ToArray());
                }
            }

            PointF last = pts[pts.Count - 1];
            float dr = 2.8f * _scale;
            using (SolidBrush halo = new SolidBrush(Color.FromArgb(60, color)))
            using (SolidBrush dot = new SolidBrush(color))
            {
                g.FillEllipse(halo, last.X - dr * 1.85f, last.Y - dr * 1.85f, dr * 3.7f, dr * 3.7f);
                g.FillEllipse(dot, last.X - dr, last.Y - dr, dr * 2f, dr * 2f);
            }
        }

        private List<DualFanSample> GetVisibleSamples()
        {
            if (_samples.Count == 0) return _samples;
            DateTime cutoff = _samples[_samples.Count - 1].TimeUtc.AddSeconds(-WindowSeconds);
            List<DualFanSample> list = new List<DualFanSample>();
            for (int i = 0; i < _samples.Count; i++)
            {
                if (_samples[i].TimeUtc >= cutoff) list.Add(_samples[i]);
            }
            if (list.Count == 0) list.Add(_samples[_samples.Count - 1]);
            return list;
        }

        private static float RpmToY(int rpm, int maxY, int plotTop, int plotH)
        {
            double clamped = Math.Max(0, Math.Min(maxY, rpm));
            double norm = clamped / Math.Max(1.0, maxY);
            return (float)(plotTop + plotH - norm * plotH);
        }

        private static string FormatTickK(int rpm)
        {
            if (rpm <= 0) return "0";
            if (rpm % 1000 == 0) return (rpm / 1000) + "k";
            return (rpm / 1000.0).ToString("0.0") + "k";
        }
    }

    /// <summary>
    /// Side-by-side read-only dual-fan RPM readout strip for the Fan & Safety page,
    /// displaying exact RPM, proportional bar, session min/max, and bearing-health status
    /// for both Fan 1 (CPU) and Fan 2 (GPU).
    /// </summary>
    public class SwissFanUnitStrip : Control
    {
        private readonly float _scale;
        public bool WmiSupported { get; set; }
        public int ScaleMaxRpm { get; set; }
        public FanUnitHealth Fan1Health { get; set; }
        public FanUnitHealth Fan2Health { get; set; }

        public SwissFanUnitStrip(float scale)
        {
            _scale = scale;
            ScaleMaxRpm = 5000;
            Fan1Health = new FanUnitHealth(1);
            Fan2Health = new FanUnitHealth(2);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = SwissTheme.Surface;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(SwissTheme.Surface);

            int gap = SwissTheme.S(_scale, 10);
            int cardW = Math.Max(60, (Width - gap) / 2);
            DrawUnitBox(g, new Rectangle(0, 0, cardW, Height), Fan1Health, SwissTheme.Fan1Blue, "FAN 1 · CPU");
            DrawUnitBox(g, new Rectangle(cardW + gap, 0, Math.Max(60, Width - cardW - gap), Height), Fan2Health, SwissTheme.Fan2Violet, "FAN 2 · GPU");
        }

        private void DrawUnitBox(Graphics g, Rectangle box, FanUnitHealth h, Color seriesColor, string title)
        {
            RectangleF r = new RectangleF(box.X + 0.5f, box.Y + 0.5f, box.Width - 1.5f, box.Height - 1.5f);
            Color borderCol = SwissTheme.Border;
            if (h != null && h.IsCritical) borderCol = Color.FromArgb(228, 152, 150);
            else if (h != null && h.IsWarning) borderCol = Color.FromArgb(234, 198, 128);

            SwissTheme.FillRoundRect(g, SwissTheme.SurfaceSubtle, r, SwissTheme.ShapeMedium * _scale);

            int pad = SwissTheme.S(_scale, 10);
            int innerW = Math.Max(40, box.Width - pad * 2);

            Color statusCol = SwissTheme.InkMuted;
            string statusTxt = "Unavailable";
            if (!WmiSupported)
            {
                statusTxt = "Admin req.";
                statusCol = SwissTheme.AmberText;
            }
            else if (h != null)
            {
                statusTxt = h.StatusText ?? "--";
                if (h.IsCritical) statusCol = SwissTheme.RedText;
                else if (h.IsWarning || h.IsFlaggedBearingFan) statusCol = SwissTheme.AmberText;
                else if (h.State == FanHealthState.Normal) statusCol = SwissTheme.GreenText;
            }

            // Top row: Fan icon + name + status text
            int iconSz = SwissTheme.S(_scale, 13);
            SwissTheme.DrawMetricIcon(g, SwissIconKind.Fan, new RectangleF(box.X + pad, box.Y + SwissTheme.S(_scale, 7), iconSz, iconSz), seriesColor);
            using (Font fLbl = SwissTheme.FontSemi(6.6f))
            using (Font fSt = SwissTheme.FontSemi(6.6f))
            {
                int stW = Math.Min(innerW / 2 + SwissTheme.S(_scale, 14), TextRenderer.MeasureText(statusTxt, fSt, new Size(innerW, SwissTheme.S(_scale, 14)), TextFormatFlags.NoPrefix).Width + SwissTheme.S(_scale, 4));
                TextRenderer.DrawText(g, title, fLbl,
                    new Rectangle(box.X + pad + iconSz + SwissTheme.S(_scale, 4), box.Y + SwissTheme.S(_scale, 6), Math.Max(20, innerW - iconSz - stW - SwissTheme.S(_scale, 6)), SwissTheme.S(_scale, 14)),
                    SwissTheme.InkMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, statusTxt, fSt,
                    new Rectangle(box.Right - pad - stW, box.Y + SwissTheme.S(_scale, 6), stW, SwissTheme.S(_scale, 14)),
                    statusCol, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }

            // Middle row: RPM figure + proportional flat bar
            string valTxt = !WmiSupported ? "Admin" : ((h != null && h.CurrentRpm >= 0) ? (h.CurrentRpm + " RPM") : "-- RPM");
            Color valCol = (h != null && h.IsCritical) ? SwissTheme.RedText
                : ((h != null && h.IsWarning) ? SwissTheme.AmberText
                : (!WmiSupported || h == null || h.CurrentRpm < 0 ? SwissTheme.InkLight : SwissTheme.Ink));
            using (Font fVal = SwissTheme.FontBold(11.4f))
            {
                int valW = SwissTheme.S(_scale, 86);
                TextRenderer.DrawText(g, valTxt, fVal,
                    new Rectangle(box.X + pad, box.Y + SwissTheme.S(_scale, 21), valW, SwissTheme.S(_scale, 20)),
                    valCol, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

                int barX = box.X + pad + valW + SwissTheme.S(_scale, 4);
                int barW = Math.Max(16, box.Right - pad - barX);
                int barH = Math.Max(4, SwissTheme.S(_scale, 5));
                int barY = box.Y + SwissTheme.S(_scale, 29);

                SwissTheme.FillRoundRect(g, SwissTheme.Border, new RectangleF(barX, barY, barW, barH), barH / 2f);
                if (WmiSupported && h != null && h.CurrentRpm > 0)
                {
                    int denom = Math.Max(4000, Math.Max(ScaleMaxRpm, h.SessionMaxRpm));
                    float frac = Math.Min(1f, Math.Max(0.03f, (float)h.CurrentRpm / denom));
                    Color fillCol = h.IsCritical ? SwissTheme.Red : (h.IsWarning ? SwissTheme.Amber : seriesColor);
                    SwissTheme.FillRoundRect(g, fillCol, new RectangleF(barX, barY, Math.Max(barH, barW * frac), barH), barH / 2f);
                }
            }

            // Bottom row: Session min / max range
            string foot;
            if (!WmiSupported)
            {
                foot = "Click 'Standard · Elevate' in top bar";
            }
            else if (h != null && h.SessionMinRpm >= 0 && h.SessionMaxRpm >= 0)
            {
                foot = string.Format("Range: {0} – {1} RPM{2}",
                    h.SessionMinRpm, h.SessionMaxRpm, h.IsFlaggedBearingFan ? "  ·  Bearing fan" : "");
            }
            else
            {
                foot = h != null && h.StatusText == "Not present" ? "Single-fan chassis" : "Waiting for BIOS reading...";
            }
            using (Font fFoot = SwissTheme.FontRegular(6.8f))
            {
                TextRenderer.DrawText(g, foot, fFoot,
                    new Rectangle(box.X + pad, box.Y + SwissTheme.S(_scale, 42), innerW, SwissTheme.S(_scale, 14)),
                    SwissTheme.InkLight, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }
    }
}
