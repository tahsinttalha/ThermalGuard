using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ThermalGuard.UI
{
    public class ModernDropdownItem
    {
        public string Title { get; set; }
        public string Subtitle { get; set; }

        public ModernDropdownItem(string title, string subtitle)
        {
            Title = title ?? "";
            Subtitle = subtitle ?? "";
        }

        public override string ToString()
        {
            return Title;
        }
    }

    public class ModernDropdownItemCollection
    {
        private readonly List<ModernDropdownItem> _items = new List<ModernDropdownItem>();
        private readonly ModernDropdown _owner;

        internal ModernDropdownItemCollection(ModernDropdown owner)
        {
            _owner = owner;
        }

        public int Count { get { return _items.Count; } }

        public ModernDropdownItem this[int index]
        {
            get { return _items[index]; }
        }

        public void Add(string title, string subtitle)
        {
            _items.Add(new ModernDropdownItem(title, subtitle));
            _owner.Invalidate();
        }

        public void Add(object item)
        {
            if (item is ModernDropdownItem)
                _items.Add((ModernDropdownItem)item);
            else
                _items.Add(new ModernDropdownItem(item != null ? item.ToString() : "", ""));
            _owner.Invalidate();
        }

        public void AddRange(object[] items)
        {
            if (items == null) return;
            for (int i = 0; i < items.Length; i++)
                Add(items[i]);
        }

        public void Clear()
        {
            _items.Clear();
            _owner.Invalidate();
        }
    }

    /// <summary>
    /// Borderless pill dropdown matching the user's modern reference design:
    /// - 50% radius rounded pill trigger with crisp chevron
    /// - Floating rounded popup menu with checkmark, optional subtitles, and hover pill
    /// - Smart placement: opens below when space allows, flips above when near bottom
    /// </summary>
    public class ModernDropdown : Control
    {
        private readonly float _scale;
        private readonly ModernDropdownItemCollection _items;
        private int _selectedIndex = -1;
        private bool _hovered;
        private bool _isOpen;
        private ModernDropdownPopup _popup;

        public event EventHandler SelectedIndexChanged;

        public ModernDropdownItemCollection Items { get { return _items; } }

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                if (value < -1) value = -1;
                if (value >= _items.Count) value = _items.Count - 1;
                if (_selectedIndex != value)
                {
                    _selectedIndex = value;
                    Invalidate();
                    if (SelectedIndexChanged != null)
                        SelectedIndexChanged(this, EventArgs.Empty);
                }
            }
        }

        public ModernDropdown(float scale)
        {
            _scale = scale;
            _items = new ModernDropdownItemCollection(this);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
            Font = SwissTheme.FontRegular(8.2f);
            BackColor = Color.Transparent;
            ForeColor = SwissTheme.Ink;
            Size = new Size(SwissTheme.S(_scale, 140), SwissTheme.S(_scale, 28));
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hovered = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hovered = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled)
            {
                if (_isOpen) ClosePopup();
                else OpenPopup();
            }
            base.OnMouseClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // Borderless 50%-radius pill fill
            Color bg = !Enabled
                ? SwissTheme.SurfaceSubtle
                : (_isOpen ? SwissTheme.HoverBg : (_hovered ? Color.FromArgb(228, 234, 240) : SwissTheme.SurfaceSubtle));
            Color fg = Enabled ? SwissTheme.Ink : SwissTheme.InkLight;

            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float rad = Math.Max(4f, r.Height / 2f);
            SwissTheme.FillRoundRect(g, bg, r, rad);

            string text = (_selectedIndex >= 0 && _selectedIndex < _items.Count)
                ? _items[_selectedIndex].Title
                : "";

            int chevArea = SwissTheme.S(_scale, 24);
            int padL = SwissTheme.S(_scale, 12);
            Rectangle textRect = new Rectangle(padL, 0, Math.Max(12, Width - padL - chevArea), Height);
            TextRenderer.DrawText(g, text, Font, textRect, fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            // Crisp vector chevron (down when closed, up when open)
            float cx = Width - SwissTheme.S(_scale, 14);
            float cy = Height / 2f;
            float hw = SwissTheme.S(_scale, 4);
            float hh = SwissTheme.S(_scale, 2);
            using (Pen cp = new Pen(SwissTheme.InkMuted, Math.Max(1.4f, 1.3f * _scale)))
            {
                cp.StartCap = LineCap.Round;
                cp.EndCap = LineCap.Round;
                cp.LineJoin = LineJoin.Round;
                if (_isOpen)
                {
                    g.DrawLines(cp, new PointF[]
                    {
                        new PointF(cx - hw, cy + hh),
                        new PointF(cx, cy - hh),
                        new PointF(cx + hw, cy + hh)
                    });
                }
                else
                {
                    g.DrawLines(cp, new PointF[]
                    {
                        new PointF(cx - hw, cy - hh),
                        new PointF(cx, cy + hh),
                        new PointF(cx + hw, cy - hh)
                    });
                }
            }
        }

        private void OpenPopup()
        {
            if (_items.Count == 0) return;
            ClosePopup();

            _isOpen = true;
            Invalidate();

            List<ModernDropdownItem> snapshot = new List<ModernDropdownItem>();
            for (int i = 0; i < _items.Count; i++) snapshot.Add(_items[i]);

            _popup = new ModernDropdownPopup(this, snapshot, _selectedIndex, _scale);
            _popup.ItemSelected += delegate(int idx)
            {
                ClosePopup();
                SelectedIndex = idx;
            };
            _popup.FormClosed += delegate
            {
                _isOpen = false;
                _popup = null;
                if (!IsDisposed) Invalidate();
            };

            Point screenPt = PointToScreen(new Point(0, 0));
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            int popW = _popup.Width;
            int popH = _popup.Height;
            int gap = SwissTheme.S(_scale, 6);

            int spaceBelow = wa.Bottom - (screenPt.Y + Height);
            int spaceAbove = screenPt.Y - wa.Top;

            int x = screenPt.X;
            if (x + popW > wa.Right - 4) x = wa.Right - popW - 4;
            if (x < wa.Left + 4) x = wa.Left + 4;

            // Smart direction: open below when space permits, flip above when tighter below
            int y;
            if (spaceBelow >= popH + gap || spaceBelow >= spaceAbove)
                y = screenPt.Y + Height + gap;
            else
                y = screenPt.Y - popH - gap;

            if (y < wa.Top + 4) y = wa.Top + 4;
            if (y + popH > wa.Bottom - 4) y = wa.Bottom - popH - 4;

            _popup.Location = new Point(x, y);
            Form ownerForm = FindForm();
            _popup.ShowWithShadow(ownerForm);
            _popup.Activate();
        }

        private void ClosePopup()
        {
            if (_popup != null)
            {
                ModernDropdownPopup p = _popup;
                _popup = null;
                try { p.Close(); } catch { }
            }
            if (_isOpen)
            {
                _isOpen = false;
                if (!IsDisposed) Invalidate();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ClosePopup();
            base.Dispose(disposing);
        }

        private sealed class ModernDropdownPopup : Form
        {
            private readonly List<ModernDropdownItem> _items;
            private readonly int _selectedIndex;
            private readonly float _scale;
            private readonly int _rowHeight;
            private readonly int _padY;
            private readonly int _padX;
            private int _hoverIndex = -1;
            private ShadowBackdropForm _shadow;
            private DateTime _shownUtc = DateTime.MinValue;

            public event Action<int> ItemSelected;

            public ModernDropdownPopup(Control owner, List<ModernDropdownItem> items, int selectedIndex, float scale)
            {
                _items = items;
                _selectedIndex = selectedIndex;
                _scale = scale;

                bool hasAnySubtitle = false;
                for (int i = 0; i < items.Count; i++)
                {
                    if (!string.IsNullOrEmpty(items[i].Subtitle)) { hasAnySubtitle = true; break; }
                }

                _rowHeight = hasAnySubtitle ? SwissTheme.S(scale, 46) : SwissTheme.S(scale, 34);
                _padY = SwissTheme.S(scale, 8);
                _padX = SwissTheme.S(scale, 8);

                int calcW = Math.Max(owner.Width, SwissTheme.S(scale, 168));
                using (Font fTitle = SwissTheme.FontSemi(8.8f))
                using (Font fSub = SwissTheme.FontRegular(7.6f))
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        Size ts = TextRenderer.MeasureText(items[i].Title, fTitle);
                        int need = ts.Width + SwissTheme.S(scale, 56);
                        if (!string.IsNullOrEmpty(items[i].Subtitle))
                        {
                            Size ss = TextRenderer.MeasureText(items[i].Subtitle, fSub);
                            need = Math.Max(need, ss.Width + SwissTheme.S(scale, 56));
                        }
                        if (need > calcW) calcW = need;
                    }
                }
                calcW = Math.Min(calcW, SwissTheme.S(scale, 320));
                int calcH = _padY * 2 + items.Count * _rowHeight;

                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                ShowInTaskbar = false;
                TopMost = true;
                BackColor = Color.White;
                Size = new Size(calcW, calcH);
                KeyPreview = true;
                DoubleBuffered = true;

                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.OptimizedDoubleBuffer, true);

                // Clean rounded window region (16dp radius)
                using (GraphicsPath gp = SwissTheme.CreateRoundedRect(new RectangleF(0, 0, Width, Height), SwissTheme.S(scale, 16)))
                {
                    Region = new Region(gp);
                }
            }

            [DllImport("user32.dll", SetLastError = true)]
            private static extern bool SetWindowPos(
                IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

            private const uint SWP_NOSIZE = 0x0001;
            private const uint SWP_NOMOVE = 0x0002;
            private const uint SWP_NOACTIVATE = 0x0010;

            public void ShowWithShadow(Form ownerForm)
            {
                _shownUtc = DateTime.UtcNow;
                try
                {
                    int spread = SwissTheme.S(_scale, 22);
                    int rad = SwissTheme.S(_scale, 16);
                    _shadow = new ShadowBackdropForm(Bounds, spread, rad, 38); // ~15% true peak opacity, centered (0,0)
                    _shadow.Show(ownerForm);
                }
                catch
                {
                }
                Show(ownerForm);
                try
                {
                    if (_shadow != null && !_shadow.IsDisposed)
                        SetWindowPos(_shadow.Handle, Handle, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                }
                catch
                {
                }
            }

            protected override void OnShown(EventArgs e)
            {
                base.OnShown(e);
                _shownUtc = DateTime.UtcNow;
            }

            protected override void OnFormClosed(FormClosedEventArgs e)
            {
                if (_shadow != null)
                {
                    try { _shadow.Close(); _shadow.Dispose(); } catch { }
                    _shadow = null;
                }
                base.OnFormClosed(e);
            }

            protected override void OnDeactivate(EventArgs e)
            {
                base.OnDeactivate(e);
                // Guard against spurious deactivation while the shadow backdrop/owner initializes
                if ((DateTime.UtcNow - _shownUtc).TotalMilliseconds < 180)
                    return;
                try { Close(); } catch { }
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    Close();
                    return;
                }
                base.OnKeyDown(e);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                int idx = HitTestRow(e.Y);
                if (idx != _hoverIndex)
                {
                    _hoverIndex = idx;
                    Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
                    Invalidate();
                }
                base.OnMouseMove(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                _hoverIndex = -1;
                Invalidate();
                base.OnMouseLeave(e);
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    int idx = HitTestRow(e.Y);
                    if (idx >= 0 && idx < _items.Count && ItemSelected != null)
                        ItemSelected(idx);
                }
                base.OnMouseClick(e);
            }

            private int HitTestRow(int y)
            {
                int rel = y - _padY;
                if (rel < 0) return -1;
                int idx = rel / _rowHeight;
                return (idx >= 0 && idx < _items.Count) ? idx : -1;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(Color.White);

                // Subtle soft outer ring (no harsh dark line)
                float rad = SwissTheme.S(_scale, 16);
                SwissTheme.DrawRoundRect(g, Color.FromArgb(228, 233, 238), 1f, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), rad);

                int checkColW = SwissTheme.S(_scale, 28);
                int innerRad = SwissTheme.S(_scale, 10);

                using (Font fTitle = SwissTheme.FontSemi(8.8f))
                using (Font fSub = SwissTheme.FontRegular(7.4f))
                {
                    for (int i = 0; i < _items.Count; i++)
                    {
                        ModernDropdownItem item = _items[i];
                        int ry = _padY + i * _rowHeight;
                        Rectangle rowRect = new Rectangle(_padX, ry, Width - _padX * 2, _rowHeight);

                        if (i == _hoverIndex)
                        {
                            SwissTheme.FillRoundRect(g, Color.FromArgb(238, 243, 248), rowRect, innerRad);
                        }
                        else if (i == _selectedIndex)
                        {
                            SwissTheme.FillRoundRect(g, Color.FromArgb(245, 248, 252), rowRect, innerRad);
                        }

                        // Checkmark on selected item (matches uploaded reference)
                        if (i == _selectedIndex)
                        {
                            float cx = _padX + SwissTheme.S(_scale, 12);
                            float cy = ry + _rowHeight / 2f;
                            using (Pen cp = new Pen(SwissTheme.Ink, Math.Max(1.6f, 1.5f * _scale)))
                            {
                                cp.StartCap = LineCap.Round;
                                cp.EndCap = LineCap.Round;
                                cp.LineJoin = LineJoin.Round;
                                g.DrawLines(cp, new PointF[]
                                {
                                    new PointF(cx - SwissTheme.S(_scale, 4), cy),
                                    new PointF(cx - SwissTheme.S(_scale, 1), cy + SwissTheme.S(_scale, 3)),
                                    new PointF(cx + SwissTheme.S(_scale, 4), cy - SwissTheme.S(_scale, 3))
                                });
                            }
                        }

                        int tx = _padX + checkColW;
                        int tw = Math.Max(20, Width - _padX * 2 - checkColW - SwissTheme.S(_scale, 8));

                        if (!string.IsNullOrEmpty(item.Subtitle))
                        {
                            TextRenderer.DrawText(g, item.Title, fTitle,
                                new Rectangle(tx, ry + SwissTheme.S(_scale, 6), tw, SwissTheme.S(_scale, 18)),
                                SwissTheme.Ink,
                                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                            TextRenderer.DrawText(g, item.Subtitle, fSub,
                                new Rectangle(tx, ry + SwissTheme.S(_scale, 23), tw, SwissTheme.S(_scale, 15)),
                                SwissTheme.InkMuted,
                                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                        }
                        else
                        {
                            TextRenderer.DrawText(g, item.Title, fTitle,
                                new Rectangle(tx, ry, tw, _rowHeight),
                                SwissTheme.Ink,
                                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Per-pixel alpha layered shadow form centered (x=0, y=0) directly behind the dropdown popup.
        /// Gives a true smooth symmetric soft shadow without Windows' one-sided CS_DROPSHADOW.
        /// </summary>
        private sealed class ShadowBackdropForm : Form
        {
            [DllImport("user32.dll", SetLastError = true)]
            private static extern bool UpdateLayeredWindow(
                IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
                IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

            [DllImport("user32.dll", SetLastError = true)]
            private static extern IntPtr GetDC(IntPtr hWnd);

            [DllImport("user32.dll")]
            private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

            [DllImport("gdi32.dll", SetLastError = true)]
            private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

            [DllImport("gdi32.dll", SetLastError = true)]
            private static extern bool DeleteDC(IntPtr hdc);

            [DllImport("gdi32.dll")]
            private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

            [DllImport("gdi32.dll", SetLastError = true)]
            private static extern bool DeleteObject(IntPtr hObject);

            [StructLayout(LayoutKind.Sequential)]
            private struct POINT { public int x, y; public POINT(int x, int y) { this.x = x; this.y = y; } }

            [StructLayout(LayoutKind.Sequential)]
            private struct SIZE { public int cx, cy; public SIZE(int cx, int cy) { this.cx = cx; this.cy = cy; } }

            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            private struct BLENDFUNCTION
            {
                public byte BlendOp;
                public byte BlendFlags;
                public byte SourceConstantAlpha;
                public byte AlphaFormat;
            }

            private const int WS_EX_LAYERED = 0x00080000;
            private const int WS_EX_TRANSPARENT = 0x00000020;
            private const int WS_EX_TOOLWINDOW = 0x00000080;
            private const int WS_EX_NOACTIVATE = 0x08000000;
            private const int ULW_ALPHA = 2;
            private const byte AC_SRC_OVER = 0;
            private const byte AC_SRC_ALPHA = 1;

            private readonly int _spread;
            private readonly int _cardRadius;
            private readonly int _peakAlpha;

            public ShadowBackdropForm(Rectangle cardBounds, int spread, int cardRadius, int peakAlpha)
            {
                _spread = spread;
                _cardRadius = cardRadius;
                _peakAlpha = peakAlpha;

                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                ShowInTaskbar = false;
                TopMost = true;
                Bounds = new Rectangle(
                    cardBounds.X - spread,
                    cardBounds.Y - spread,
                    cardBounds.Width + spread * 2,
                    cardBounds.Height + spread * 2);
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                    return cp;
                }
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                RenderLayeredShadow();
            }

            private void RenderLayeredShadow()
            {
                int w = Width;
                int h = Height;
                if (w <= 0 || h <= 0) return;

                using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.Clear(Color.Transparent);

                        // Subtle centered falloff: because 22 rings stack via alpha blending,
                        // keep each ring very light (~1..3/255) so cumulative edge opacity is ~15% total.
                        int maxPerRing = Math.Max(1, (int)Math.Round(_peakAlpha / 12.0));
                        for (int i = _spread; i >= 1; i--)
                        {
                            float t = 1f - ((float)i / _spread);
                            int a = (int)Math.Round(maxPerRing * t * t);
                            if (a <= 0) continue;
                            RectangleF rr = new RectangleF(_spread - i, _spread - i, w - (_spread - i) * 2f, h - (_spread - i) * 2f);
                            using (GraphicsPath gp = SwissTheme.CreateRoundedRect(rr, _cardRadius + i * 0.55f))
                            using (SolidBrush br = new SolidBrush(Color.FromArgb(a, 0, 0, 0)))
                            {
                                g.FillPath(br, gp);
                            }
                        }
                    }

                    IntPtr screenDc = GetDC(IntPtr.Zero);
                    IntPtr memDc = CreateCompatibleDC(screenDc);
                    IntPtr hBmp = IntPtr.Zero;
                    IntPtr oldBmp = IntPtr.Zero;
                    try
                    {
                        hBmp = bmp.GetHbitmap(Color.FromArgb(0));
                        oldBmp = SelectObject(memDc, hBmp);
                        SIZE size = new SIZE(w, h);
                        POINT src = new POINT(0, 0);
                        POINT dst = new POINT(Left, Top);
                        BLENDFUNCTION bf = new BLENDFUNCTION
                        {
                            BlendOp = AC_SRC_OVER,
                            BlendFlags = 0,
                            SourceConstantAlpha = 255,
                            AlphaFormat = AC_SRC_ALPHA
                        };
                        UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref bf, ULW_ALPHA);
                    }
                    finally
                    {
                        if (oldBmp != IntPtr.Zero) SelectObject(memDc, oldBmp);
                        if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
                        DeleteDC(memDc);
                        ReleaseDC(IntPtr.Zero, screenDc);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Borderless 50%-radius pill numeric spinner matching ModernDropdown style,
    /// with stacked crisp vector up (^) and down (v) chevrons, hover highlights, and mouse-wheel support.
    /// </summary>
    public class ModernNumeric : Control
    {
        private readonly float _scale;
        private decimal _min = 0;
        private decimal _max = 100;
        private decimal _val = 0;
        private bool _hoverControl;
        private int _hoverArrow; // 0 = none, 1 = up, -1 = down
        private bool _pressed;

        public event EventHandler ValueChanged;

        public decimal Minimum
        {
            get { return _min; }
            set { _min = value; if (_val < _min) Value = _min; }
        }

        public decimal Maximum
        {
            get { return _max; }
            set { _max = value; if (_val > _max) Value = _max; }
        }

        public decimal Value
        {
            get { return _val; }
            set
            {
                decimal clamped = value;
                if (clamped < _min) clamped = _min;
                if (clamped > _max) clamped = _max;
                if (_val != clamped)
                {
                    _val = clamped;
                    Invalidate();
                    if (ValueChanged != null)
                        ValueChanged(this, EventArgs.Empty);
                }
            }
        }

        public ModernNumeric(float scale)
        {
            _scale = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
            Font = SwissTheme.FontRegular(8.6f);
            BackColor = Color.Transparent;
            ForeColor = SwissTheme.Ink;
            Size = new Size(SwissTheme.S(_scale, 76), SwissTheme.S(_scale, 28));
        }

        private int HitArrow(Point p)
        {
            int arrowZoneX = Width - SwissTheme.S(_scale, 26);
            if (p.X >= arrowZoneX)
                return p.Y < Height / 2 ? 1 : -1;
            return 0;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hoverControl = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hoverControl = false;
            _hoverArrow = 0;
            _pressed = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int a = HitArrow(e.Location);
            if (a != _hoverArrow)
            {
                _hoverArrow = a;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled)
            {
                Focus();
                _pressed = true;
                int a = HitArrow(e.Location);
                if (a == 1) Value = _val + 1;
                else if (a == -1) Value = _val - 1;
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _pressed = false;
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (Enabled)
            {
                if (e.Delta > 0) Value = _val + 1;
                else if (e.Delta < 0) Value = _val - 1;
            }
            base.OnMouseWheel(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color bg = !Enabled
                ? SwissTheme.SurfaceSubtle
                : (_pressed ? SwissTheme.HoverBg : (_hoverControl ? Color.FromArgb(228, 234, 240) : SwissTheme.SurfaceSubtle));

            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float rad = Math.Max(4f, r.Height / 2f);
            SwissTheme.FillRoundRect(g, bg, r, rad);

            // Value text on left
            int arrowZoneW = SwissTheme.S(_scale, 24);
            int padL = SwissTheme.S(_scale, 13);
            Rectangle textRect = new Rectangle(padL, 0, Math.Max(12, Width - padL - arrowZoneW), Height);
            TextRenderer.DrawText(g, ((int)_val).ToString(), Font, textRect,
                Enabled ? SwissTheme.Ink : SwissTheme.InkLight,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

            // Stacked up (^) and down (v) chevrons on right
            float cx = Width - SwissTheme.S(_scale, 13);
            float midY = Height / 2f;
            float sep = Math.Max(3.5f, 3.8f * _scale);
            float hw = Math.Max(3f, 3.2f * _scale);
            float hh = Math.Max(1.8f, 1.9f * _scale);
            float penW = Math.Max(1.3f, 1.25f * _scale);

            Color upCol = (_hoverArrow == 1 && _val < _max) ? SwissTheme.Ink : SwissTheme.InkMuted;
            Color dnCol = (_hoverArrow == -1 && _val > _min) ? SwissTheme.Ink : SwissTheme.InkMuted;

            using (Pen pUp = new Pen(upCol, penW))
            using (Pen pDn = new Pen(dnCol, penW))
            {
                pUp.StartCap = LineCap.Round; pUp.EndCap = LineCap.Round; pUp.LineJoin = LineJoin.Round;
                pDn.StartCap = LineCap.Round; pDn.EndCap = LineCap.Round; pDn.LineJoin = LineJoin.Round;

                // Up chevron
                float uy = midY - sep;
                g.DrawLines(pUp, new PointF[]
                {
                    new PointF(cx - hw, uy + hh),
                    new PointF(cx, uy - hh),
                    new PointF(cx + hw, uy + hh)
                });

                // Down chevron
                float dy = midY + sep;
                g.DrawLines(pDn, new PointF[]
                {
                    new PointF(cx - hw, dy - hh),
                    new PointF(cx, dy + hh),
                    new PointF(cx + hw, dy - hh)
                });
            }
        }
    }
}
