using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using ThermalGuard.Config;
using ThermalGuard.Hardware;
using ThermalGuard.Logging;
using ThermalGuard.Monitoring;
using ThermalGuard.Native;

namespace ThermalGuard.UI
{
    public class MainForm : Form
    {
        private readonly AppConfig _config;
        private readonly NvmlInterop _nvml;
        private readonly IFanBackend _fanController;
        private readonly SystemTelemetry _telemetry;
        private readonly PowerSafetyController _powerSafety;
        private readonly ProcessCulpritAnalyzer _culprits;
        private readonly ThermalProtectionEngine _engine;
        private readonly bool _isAdmin;
        private readonly float _scale;

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private NotifyIcon _trayIcon;
        private Icon _currentTrayIcon;
        private Color _lastTrayColor = Color.Empty;

        private ThrottleAlertForm _alertForm;
        private System.Windows.Forms.Timer _pollTimer;
        private int _pollInFlight;
        private DateTime _lastProcessScanUtc = DateTime.MinValue;
        private DateTime _lastFanPollUtc = DateTime.MinValue;
        private DateTime _lastFanChartSampleUtc = DateTime.MinValue;
        private bool _forceNextProcessScan;
        private bool _forceNextFanPoll;
        private bool _isClosingForExit;
        private bool _suppressControlEvents;
        private bool _sleepDialogOpen;

        private TelemetrySnapshot _lastSnapshot;
        private List<ProcessCulprit> _lastCulprits = new List<ProcessCulprit>();

        // Navigation
        private int _activeTab;
        private readonly string[] _tabNames = new string[] { "Dashboard", "Fan & Safety", "Processes", "Settings" };
        private readonly Rectangle[] _navRects = new Rectangle[4];
        private int _hoverNav = -1;
        private Panel _navBar;
        private Panel _pageHeader;
        private Label _lblPageTitle;
        private Panel _pageActions;
        private Panel _statusPillPanel;
        private Label _lblFooterStatus;
        private Label _lblFooterHw;
        private Panel[] _tabPages = new Panel[4];

        // Dashboard Widgets
        private SwissSummaryCard _cardCpu;
        private SwissSummaryCard _cardGpuFan;
        private SwissAreaChartCard _chartCpu;
        private SwissDualFanCard _chartFans;
        private SwissAreaChartCard _chartGpu;
        private SwissProcessTable _dashProcesses;

        // Processes Tab
        private SwissProcessTable _fullProcesses;

        // Fan & Safety Tab
        private SwissFanUnitStrip _fanUnitStrip;
        private SwissRadioTile[] _fanTiles = new SwissRadioTile[4];
        private TrackBar _trkFan1;
        private TrackBar _trkFan2;
        private Label _lblFan1Val;
        private Label _lblFan2Val;
        private ModernDropdown _cmbPauseTarget;
        private ModernDropdown _cmbPauseDuration;
        private ModernNumeric _nudPauseCustomMin;
        private Label _lblPauseCustomUnit;
        private SwissButton _btnPauseToggle;
        private Label _lblPauseStatus;
        private int _pauseRowPad;
        private int _pauseRowInnerW;
        private int _pauseRowY;
        private bool _lastPauseWasActive;
        private Label _lblBiosAccess;
        private Label _lblBiosTable;
        private Label _lblBiosDiag;
        private CheckBox _chkDisableTurbo;
        private TrackBar _trkCpuMaxState;
        private Label _lblCpuMaxStateVal;
        private ModernDropdown _cmbGpuClockCap;
        private ModernDropdown _cmbBearingFan;
        private Label _lblHealthBattery;
        private Label _lblHealthDisk;
        private Label _lblHealthNote;
        private SwissButton _btnHeaderBearing;

        // Settings Tab
        private ModernNumeric _numCpuAlert;
        private ModernNumeric _numCpuCrit;
        private ModernNumeric _numGpuAlert;
        private ModernNumeric _numGpuCrit;
        private ModernDropdown _cmbCooldown;
        private ModernDropdown _cmbPollMode;
        private Label _lblSnoozeState;
        private CheckBox _chkFailsafeFan;
        private CheckBox _chkAutoCapThrottle;
        private CheckBox _chkEmergencySleep;
        private CheckBox _chkSoundAlert;
        private CheckBox _chkPopupAlert;
        private CheckBox _chkStartMinimized;
        private CheckBox _chkStartWithWindows;

        // Status pill cache
        private string _statusPillText = "Cool & Protected";
        private Color _statusPillColor = SwissTheme.Green;

        public MainForm(bool startMinimized)
        {
            _scale = SwissTheme.ComputeScale(this);
            _isAdmin = IsAdministrator();
            _config = AppConfig.Load();
            _nvml = new NvmlInterop();
            _fanController = FanBackendFactory.Create();
            _telemetry = new SystemTelemetry(_nvml, _fanController);
            _powerSafety = new PowerSafetyController(_nvml, _fanController);
            _culprits = new ProcessCulpritAnalyzer();
            _engine = new ThermalProtectionEngine(_telemetry, _culprits, _powerSafety, _config);

            ThermalLogger.Info("ThermalGuard started. Admin=" + _isAdmin +
                ", Model=" + _fanController.SystemModel +
                ", Board=" + _fanController.BoardProduct +
                ", GPU=" + _nvml.GpuName);

            InitializeUI();
            SyncControlsFromConfig();

            if (startMinimized)
            {
                EnsureTrayInitialized();
                _trayIcon.Visible = true;
            }

            _alertForm = new ThrottleAlertForm(
                _culprits,
                delegate { OnActivateBearingSaver(); },
                delegate { RestoreFromTray(); },
                delegate(int mins) { SnoozeForMinutes(mins); });

            _pollTimer = new System.Windows.Forms.Timer();
            _pollTimer.Interval = _config.PollIntervalMs;
            _pollTimer.Tick += delegate { TriggerAsyncPoll(false); };
            _pollTimer.Start();

            // Run slower startup tasks asynchronously AFTER the window is shown so UI opens instantly
            Shown += delegate
            {
                if (!startMinimized)
                {
                    WindowState = FormWindowState.Normal;
                    TopMost = true;
                    BringToFront();
                    Activate();
                    try { SetForegroundWindow(Handle); } catch { }
                    TopMost = false;
                }

                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { ApplySavedHardwarePreferences(); } catch { }
                    try { MigrateLegacyStartupToElevatedTask(); } catch { }
                    bool startupOn = false;
                    try { startupOn = IsStartupEnabled(); } catch { }
                    try
                    {
                        if (!IsDisposed && IsHandleCreated)
                        {
                            BeginInvoke((MethodInvoker)delegate
                            {
                                _suppressControlEvents = true;
                                try
                                {
                                    if (_chkStartWithWindows != null)
                                        _chkStartWithWindows.Checked = startupOn;
                                }
                                finally { _suppressControlEvents = false; }
                            });
                        }
                    }
                    catch { }
                });
            };

            // Immediate initial telemetry poll (runs on background thread)
            TriggerAsyncPoll(true);

            // Only start minimized when launched with --tray (e.g., Windows startup).
            // Opening ThermalGuard directly always shows the dashboard first; closing (X) sends it to the tray.
            if (startMinimized)
            {
                WindowState = FormWindowState.Minimized;
                ShowInTaskbar = false;
                Load += delegate { Hide(); };
            }
        }

        private int S(int px) { return SwissTheme.S(_scale, px); }

        public static bool IsAdministrator()
        {
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                WindowsPrincipal p = new WindowsPrincipal(id);
                return p.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        private void InitializeUI()
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = "ThermalGuard";
            BackColor = SwissTheme.Canvas;
            ForeColor = SwissTheme.Ink;
            Font = SwissTheme.FontRegular(8.8f);
            DoubleBuffered = true;

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int targetW = Math.Min(wa.Width - S(40), S(1160));
            int targetH = Math.Min(wa.Height - S(36), S(724));
            ClientSize = new Size(Math.Max(S(960), targetW), Math.Max(S(620), targetH));
            MinimumSize = new Size(S(960), S(650));
            StartPosition = FormStartPosition.CenterScreen;
            Icon = TrayIconHelper.CreateBaseCpuIcon(null);

            // 1. M3 Top Navigation Bar (surfaceContainer with pill active indicators)
            _navBar = new Panel();
            _navBar.Dock = DockStyle.Top;
            _navBar.Height = S(60);
            _navBar.BackColor = SwissTheme.SurfaceSubtle;
            _navBar.Paint += PaintNavBar;
            SwissTheme.EnableDoubleBuffer(_navBar);
            _navBar.MouseMove += NavBarMouseMove;
            _navBar.MouseLeave += delegate { _hoverNav = -1; _navBar.Cursor = Cursors.Default; _navBar.Invalidate(); };
            _navBar.MouseClick += NavBarMouseClick;
            Controls.Add(_navBar);

            // 2. Subtle M3 bottom status bar
            Panel footer = new Panel();
            footer.Dock = DockStyle.Bottom;
            footer.Height = S(28);
            footer.BackColor = SwissTheme.SurfaceSubtle;
            footer.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(SwissTheme.Border))
                    e.Graphics.DrawLine(p, 0, 0, footer.Width, 0);
            };
            SwissTheme.EnableDoubleBuffer(footer);
            Controls.Add(footer);

            _lblFooterHw = new Label();
            _lblFooterHw.Dock = DockStyle.Right;
            _lblFooterHw.Width = S(360);
            _lblFooterHw.Padding = new Padding(0, 0, S(24), 0);
            _lblFooterHw.TextAlign = ContentAlignment.MiddleRight;
            _lblFooterHw.ForeColor = SwissTheme.InkLight;
            _lblFooterHw.Font = SwissTheme.FontRegular(7.3f);
            _lblFooterHw.Text = BuildHardwareFooterText();
            footer.Controls.Add(_lblFooterHw);

            _lblFooterStatus = new Label();
            _lblFooterStatus.Dock = DockStyle.Fill;
            _lblFooterStatus.Padding = new Padding(S(24), 0, 0, 0);
            _lblFooterStatus.TextAlign = ContentAlignment.MiddleLeft;
            _lblFooterStatus.ForeColor = SwissTheme.InkMuted;
            _lblFooterStatus.Font = SwissTheme.FontRegular(7.4f);
            _lblFooterStatus.AutoEllipsis = true;
            _lblFooterStatus.Text = "Ready — monitoring cleanly with low overhead.";
            footer.Controls.Add(_lblFooterStatus);

            // 3. Page header row (title + minimal outlined action buttons + status dot)
            _pageHeader = new Panel();
            _pageHeader.Dock = DockStyle.Top;
            _pageHeader.Height = S(56);
            _pageHeader.BackColor = SwissTheme.Canvas;
            SwissTheme.EnableDoubleBuffer(_pageHeader);
            Controls.Add(_pageHeader);
            _pageHeader.BringToFront();

            _statusPillPanel = new Panel();
            _statusPillPanel.Dock = DockStyle.Right;
            _statusPillPanel.Width = S(260);
            _statusPillPanel.BackColor = SwissTheme.Canvas;
            _statusPillPanel.Paint += PaintStatusPill;
            SwissTheme.EnableDoubleBuffer(_statusPillPanel);
            _pageHeader.Controls.Add(_statusPillPanel);

            _lblPageTitle = new Label();
            _lblPageTitle.Text = "Dashboard";
            _lblPageTitle.UseMnemonic = false;
            _lblPageTitle.ForeColor = SwissTheme.Ink;
            _lblPageTitle.Font = SwissTheme.FontH1(17.5f);
            _lblPageTitle.Location = new Point(S(24), S(10));
            _lblPageTitle.Size = new Size(S(172), S(34));
            _lblPageTitle.TextAlign = ContentAlignment.MiddleLeft;
            _pageHeader.Controls.Add(_lblPageTitle);

            _pageActions = new Panel();
            _pageActions.Location = new Point(S(200), S(13));
            _pageActions.Size = new Size(S(640), S(30));
            _pageActions.BackColor = SwissTheme.Canvas;
            _pageHeader.Controls.Add(_pageActions);

            // 4. Content container hosting 4 zero-scroll tab pages
            Panel contentHost = new Panel();
            contentHost.Dock = DockStyle.Fill;
            contentHost.BackColor = SwissTheme.Canvas;
            contentHost.Padding = new Padding(S(24), 0, S(24), S(16));
            SwissTheme.EnableDoubleBuffer(contentHost);
            Controls.Add(contentHost);
            contentHost.BringToFront();

            _tabPages[0] = BuildDashboardPage();
            _tabPages[1] = BuildFanSafetyPage();
            _tabPages[2] = BuildProcessesPage();
            _tabPages[3] = BuildSettingsPage();

            for (int i = 0; i < _tabPages.Length; i++)
            {
                _tabPages[i].Dock = DockStyle.Fill;
                _tabPages[i].BackColor = SwissTheme.Canvas;
                _tabPages[i].Visible = (i == 0);
                contentHost.Controls.Add(_tabPages[i]);
            }

            RebuildHeaderActions();
            FormClosing += OnMainFormClosing;
            Shown += delegate
            {
                if (_lastSnapshot != null)
                {
                    UpdateStatusPill(_lastSnapshot);
                    UpdateDashboardCards(_lastSnapshot);
                    UpdateFanSafetyMonitor(_lastSnapshot);
                    UpdateHealthLabels(_lastSnapshot);
                }
                if (_lastCulprits != null && _lastCulprits.Count > 0)
                {
                    _dashProcesses.SetRows(_lastCulprits);
                    _fullProcesses.SetRows(_lastCulprits);
                }
                _forceNextProcessScan = true;
                TriggerAsyncPoll(true);
            };
            Resize += delegate { if (WindowState == FormWindowState.Normal) { AdjustPollInterval(); } };
        }

        private string BuildHardwareFooterText()
        {
            string model = ShortenModel(_fanController.SystemModel);
            string gpu = ShortenGpu(_nvml.GpuName);
            return string.Format("{0} ({1})  ·  {2}", model, _fanController.BoardProduct, gpu);
        }

        private static string ShortenModel(string s)
        {
            if (string.IsNullOrEmpty(s)) return "Laptop";
            s = s.Replace("HP Victus by HP Gaming Laptop ", "Victus ");
            s = s.Replace("by HP ", "");
            return s.Trim();
        }

        private static string ShortenCpu(string s)
        {
            if (string.IsNullOrEmpty(s)) return "CPU";
            s = s.Replace("13th Gen ", "").Replace("12th Gen ", "").Replace("14th Gen ", "")
                 .Replace("Intel(R) Core(TM) ", "Intel ").Replace(" Processor", "");
            return s.Trim();
        }

        private static string ShortenGpu(string s)
        {
            if (string.IsNullOrEmpty(s)) return "GPU N/A";
            s = s.Replace("NVIDIA GeForce ", "").Replace(" Laptop GPU", "");
            return s.Trim();
        }

        // ============================================================
        // TOP NAV BAR (MATERIAL DESIGN 3 PILL INDICATORS)
        // ============================================================
        private void PaintNavBar(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(SwissTheme.SurfaceSubtle);

            // Subtle M3 bottom divider (outlineVariant)
            using (Pen p = new Pen(SwissTheme.Border))
                g.DrawLine(p, 0, _navBar.Height - 1, _navBar.Width, _navBar.Height - 1);

            // Brand mark (M3 tonal container + chip) + wordmark
            int markSz = S(32);
            SwissTheme.DrawBrandMark(g, new RectangleF(S(24), (_navBar.Height - markSz) / 2f, markSz, markSz));

            using (Font fBrand = SwissTheme.FontSemi(10.0f))
            {
                TextRenderer.DrawText(g, "ThermalGuard", fBrand,
                    new Rectangle(S(64), 0, S(160), _navBar.Height),
                    SwissTheme.Ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }

            // Center pill navigation tabs (50% radius, borderless #4579FF fill when active)
            int tabW = S(116);
            int tabH = S(36);
            int tabGap = S(6);
            int totalTabsW = tabW * _tabNames.Length + tabGap * (_tabNames.Length - 1);
            int rightReserve = S(175);
            int startX = Math.Max(S(220), (_navBar.Width - totalTabsW) / 2);
            if (startX + totalTabsW > _navBar.Width - rightReserve)
                startX = Math.Max(S(200), _navBar.Width - rightReserve - totalTabsW);
            int tabY = (_navBar.Height - tabH) / 2;

            using (Font fTab = SwissTheme.FontBold(8.8f))
            {
                for (int i = 0; i < _tabNames.Length; i++)
                {
                    Rectangle r = new Rectangle(startX + i * (tabW + tabGap), tabY, tabW, tabH);
                    _navRects[i] = r;
                    bool active = (i == _activeTab);
                    float pillRad = tabH / 2f;
                    if (active)
                    {
                        SwissTheme.FillRoundRect(g, SwissTheme.PaletteBlue, r, pillRad);
                    }
                    else if (i == _hoverNav)
                    {
                        SwissTheme.FillRoundRect(g, SwissTheme.HoverBg, r, pillRad);
                    }
                    TextRenderer.DrawText(g, _tabNames[i], fTab, r,
                        active ? SwissTheme.ContrastTextFor(SwissTheme.PaletteBlue) : SwissTheme.InkMuted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                }
            }

            // Right privilege pill (borderless 50% radius: #85F296 Admin / #FFFFAB Standard)
            using (Font fPriv = SwissTheme.FontBold(7.7f))
            {
                string privText = _isAdmin ? "Admin Access" : "Standard · Elevate";
                Color chipBg = _isAdmin ? SwissTheme.PaletteMint : SwissTheme.PaletteYellow;
                Color chipFg = SwissTheme.ContrastTextFor(chipBg);
                Size tsz = TextRenderer.MeasureText(privText, fPriv);
                int ch = S(28);
                int cw = tsz.Width + S(24);
                int cx = _navBar.Width - S(24) - cw;
                int cy = (_navBar.Height - ch) / 2;
                RectangleF chipRect = new RectangleF(cx, cy, cw, ch);
                SwissTheme.FillRoundRect(g, chipBg, chipRect, ch / 2f);

                TextRenderer.DrawText(g, privText, fPriv, Rectangle.Round(chipRect), chipFg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }
        }

        private void NavBarMouseMove(object sender, MouseEventArgs e)
        {
            int found = -1;
            for (int i = 0; i < _navRects.Length; i++)
            {
                if (_navRects[i].Contains(e.Location)) { found = i; break; }
            }
            bool overElevate = !_isAdmin && e.X >= _navBar.Width - S(155);
            _navBar.Cursor = (found >= 0 || overElevate) ? Cursors.Hand : Cursors.Default;
            if (found != _hoverNav) { _hoverNav = found; _navBar.Invalidate(); }
        }

        private void NavBarMouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            for (int i = 0; i < _navRects.Length; i++)
            {
                if (_navRects[i].Contains(e.Location))
                {
                    SwitchTab(i);
                    return;
                }
            }
            if (!_isAdmin && e.X >= _navBar.Width - S(155))
            {
                RelaunchAsAdmin();
            }
        }

        private void SwitchTab(int index)
        {
            if (index < 0 || index >= _tabPages.Length) return;
            _activeTab = index;
            for (int i = 0; i < _tabPages.Length; i++)
            {
                _tabPages[i].Visible = (i == index);
            }
            _lblPageTitle.Text = _tabNames[index];
            RebuildHeaderActions();
            _navBar.Invalidate();
            AdjustPollInterval();

            // Immediately populate newly visible tab from cached telemetry so there's zero "Checking..." flash
            if (_lastSnapshot != null)
            {
                UpdateStatusPill(_lastSnapshot);
                if (index == 0)
                {
                    UpdateDashboardCards(_lastSnapshot);
                    if (_lastCulprits != null) _dashProcesses.SetRows(_lastCulprits);
                }
                else if (index == 1)
                {
                    UpdateFanSafetyMonitor(_lastSnapshot);
                    UpdatePauseUiState();
                    UpdateHealthLabels(_lastSnapshot);
                    UpdateBiosDiagLabels();
                }
                else if (index == 2 && _lastCulprits != null)
                {
                    _fullProcesses.SetRows(_lastCulprits);
                }
                else if (index == 3)
                {
                    UpdateSnoozeText();
                }
            }

            if (index == 2)
            {
                _forceNextProcessScan = true;
                TriggerAsyncPoll(false);
            }
        }

        private void PaintStatusPill(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(SwissTheme.Canvas);

            using (Font f = SwissTheme.FontBold(7.9f))
            {
                Size sz = TextRenderer.MeasureText(_statusPillText, f, new Size(S(210), S(26)),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                int pw = sz.Width + S(24);
                int ph = S(26);
                int px = _statusPillPanel.Width - S(24) - pw;
                int py = (_statusPillPanel.Height - ph) / 2;

                RectangleF r = new RectangleF(px, py, pw, ph);
                SwissTheme.FillRoundRect(g, _statusPillColor, r, ph / 2f);

                TextRenderer.DrawText(g, _statusPillText, f, Rectangle.Round(r),
                    SwissTheme.ContrastTextFor(_statusPillColor),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }
        }

        private void RebuildHeaderActions()
        {
            _pageActions.Controls.Clear();
            _btnHeaderBearing = null;

            int x = 0;
            int bh = S(28);
            int gap = S(8);

            if (_activeTab == 0)
            {
                _btnHeaderBearing = new SwissButton("Bearing Saver", _scale);
                _btnHeaderBearing.Size = new Size(S(112), bh);
                _btnHeaderBearing.Location = new Point(x, 0);
                _btnHeaderBearing.IsActiveGreen = IsBearingSaverConfigured();
                _btnHeaderBearing.Click += delegate { OnActivateBearingSaver(); };
                _pageActions.Controls.Add(_btnHeaderBearing);
                x += _btnHeaderBearing.Width + gap;

                SwissButton btnStock = new SwissButton("Restore Stock", _scale);
                btnStock.Size = new Size(S(106), bh);
                btnStock.Location = new Point(x, 0);
                btnStock.Click += delegate { OnRestoreStock(); };
                _pageActions.Controls.Add(btnStock);
                x += btnStock.Width + gap;

                SwissButton btnTest = new SwissButton("Test Alert", _scale);
                btnTest.Size = new Size(S(88), bh);
                btnTest.Location = new Point(x, 0);
                btnTest.Click += delegate { TriggerTestAlert(); };
                _pageActions.Controls.Add(btnTest);
            }
            else if (_activeTab == 1)
            {
                _btnHeaderBearing = new SwissButton("Bearing Saver", _scale);
                _btnHeaderBearing.Size = new Size(S(112), bh);
                _btnHeaderBearing.Location = new Point(x, 0);
                _btnHeaderBearing.IsActiveGreen = IsBearingSaverConfigured();
                _btnHeaderBearing.Click += delegate { OnActivateBearingSaver(); };
                _pageActions.Controls.Add(_btnHeaderBearing);
                x += _btnHeaderBearing.Width + gap;

                SwissButton btnStock = new SwissButton("Restore Stock", _scale);
                btnStock.Size = new Size(S(106), bh);
                btnStock.Location = new Point(x, 0);
                btnStock.Click += delegate { OnRestoreStock(); };
                _pageActions.Controls.Add(btnStock);
                x += btnStock.Width + gap;

                SwissButton btnProbe = new SwissButton("Probe BIOS", _scale);
                btnProbe.Size = new Size(S(92), bh);
                btnProbe.Location = new Point(x, 0);
                btnProbe.Click += delegate { OnProbeBios(); };
                _pageActions.Controls.Add(btnProbe);
            }
            else if (_activeTab == 2)
            {
                SwissButton btnRefresh = new SwissButton("Refresh", _scale);
                btnRefresh.Size = new Size(S(82), bh);
                btnRefresh.Location = new Point(x, 0);
                btnRefresh.Click += delegate
                {
                    _forceNextProcessScan = true;
                    TriggerAsyncPoll(true);
                    SetStatusLog("Refreshing process & GPU attribution...");
                };
                _pageActions.Controls.Add(btnRefresh);
                x += btnRefresh.Width + gap;

                SwissButton btnKillAll = new SwissButton("Kill App Group", _scale);
                btnKillAll.IsDanger = true;
                btnKillAll.Size = new Size(S(108), bh);
                btnKillAll.Location = new Point(x, 0);
                btnKillAll.Click += delegate { ActOnSelectedTableProcess("killall"); };
                _pageActions.Controls.Add(btnKillAll);
                x += btnKillAll.Width + gap;

                SwissButton btnRestore = new SwissButton("Restore Priority", _scale);
                btnRestore.Size = new Size(S(116), bh);
                btnRestore.Location = new Point(x, 0);
                btnRestore.Click += delegate { ActOnSelectedTableProcess("restore"); };
                _pageActions.Controls.Add(btnRestore);
            }
            else if (_activeTab == 3)
            {
                SwissButton btnSnooze = new SwissButton("Snooze 15m", _scale);
                btnSnooze.Size = new Size(S(96), bh);
                btnSnooze.Location = new Point(x, 0);
                btnSnooze.Click += delegate { SnoozeForMinutes(15); };
                _pageActions.Controls.Add(btnSnooze);
                x += btnSnooze.Width + gap;

                SwissButton btnLog = new SwissButton("Open Log", _scale);
                btnLog.Size = new Size(S(88), bh);
                btnLog.Location = new Point(x, 0);
                btnLog.Click += delegate { OpenLogFile(); };
                _pageActions.Controls.Add(btnLog);
                x += btnLog.Width + gap;

                SwissButton btnFeedback = new SwissButton("Feedback", _scale);
                btnFeedback.IsPrimary = true;
                btnFeedback.Size = new Size(S(90), bh);
                btnFeedback.Location = new Point(x, 0);
                btnFeedback.Click += delegate { OpenFeedbackDialog(); };
                _pageActions.Controls.Add(btnFeedback);
            }
        }

        private bool IsBearingSaverConfigured()
        {
            return _config.DisableCpuTurboBoost && _config.CpuMaxStatePercent <= 85 &&
                   _config.DesiredFanMode == FanControlMode.MinimumBearingSaver;
        }

        // ============================================================
        // TAB 0: DASHBOARD (AIRTHINGS 3-TIER ZERO-SCROLL GRID)
        // ============================================================
        private Panel BuildDashboardPage()
        {
            Panel page = new Panel();
            TableLayoutPanel grid = new TableLayoutPanel();
            grid.Dock = DockStyle.Fill;
            grid.BackColor = SwissTheme.Canvas;
            grid.ColumnCount = 2;
            grid.RowCount = 3;
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 29f));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 38f));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 33f));
            page.Controls.Add(grid);

            int halfGap = S(8);

            // Row 1 Left: Processor Summary Card
            _cardCpu = new SwissSummaryCard(_scale);
            _cardCpu.Dock = DockStyle.Fill;
            _cardCpu.Margin = new Padding(0, 0, halfGap, S(14));
            _cardCpu.Title = "Processor";
            _cardCpu.Subtitle = ShortenCpu(_telemetry.CpuName);
            _cardCpu.PillText = "Protected";
            _cardCpu.PillColor = SwissTheme.SlatePill;
            _cardCpu.SetMetric(0, SwissIconKind.Thermometer, "--", "°C", "TEMP", SwissTheme.Ink);
            _cardCpu.SetMetric(1, SwissIconKind.Pulse, "--", "%", "LOAD", SwissTheme.Ink);
            _cardCpu.SetMetric(2, SwissIconKind.Clock, "--", "GHz", "CLOCK", SwissTheme.Ink);
            _cardCpu.SetMetric(3, SwissIconKind.Shield, "--", "%", "MAX CAP", SwissTheme.Ink);
            grid.Controls.Add(_cardCpu, 0, 0);

            // Row 1 Right: Graphics & Cooling Summary Card
            _cardGpuFan = new SwissSummaryCard(_scale);
            _cardGpuFan.Dock = DockStyle.Fill;
            _cardGpuFan.Margin = new Padding(halfGap, 0, 0, S(14));
            _cardGpuFan.Title = "Graphics & Cooling";
            _cardGpuFan.Subtitle = ShortenGpu(_nvml.GpuName) + " · " + _fanController.BoardProduct;
            _cardGpuFan.PillText = FormatFanPill(_config.DesiredFanMode);
            _cardGpuFan.PillColor = SwissTheme.SlatePill;
            _cardGpuFan.SetMetric(0, SwissIconKind.Thermometer, "--", "°C", "GPU TEMP", SwissTheme.Ink);
            _cardGpuFan.SetMetric(1, SwissIconKind.Bolt, "--", "W", "GPU DRAW", SwissTheme.Ink);
            _cardGpuFan.SetMetric(2, SwissIconKind.Fan, "--", "RPM", "FAN 1 / 2", SwissTheme.Ink);
            _cardGpuFan.SetMetric(3, SwissIconKind.Battery, "--", "%", "BATTERY", SwissTheme.Ink);
            grid.Controls.Add(_cardGpuFan, 1, 0);

            // Row 2 Split: Left = CPU Temperature Chart (61%), Right = Individual Dual-Fan RPM Monitor (39%)
            TableLayoutPanel row2 = new TableLayoutPanel();
            row2.Dock = DockStyle.Fill;
            row2.BackColor = SwissTheme.Canvas;
            row2.Margin = new Padding(0, 0, 0, S(14));
            row2.ColumnCount = 2;
            row2.RowCount = 1;
            row2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 61f));
            row2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 39f));
            row2.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            grid.Controls.Add(row2, 0, 1);
            grid.SetColumnSpan(row2, 2);

            _chartCpu = new SwissAreaChartCard(_scale);
            _chartCpu.Dock = DockStyle.Fill;
            _chartCpu.Margin = new Padding(0, 0, halfGap, 0);
            _chartCpu.Title = "CPU Temperature";
            _chartCpu.Subtitle = "ACPI TZ01 · Live curve";
            _chartCpu.KpiIcon = SwissIconKind.Thermometer;
            _chartCpu.KpiValue = "--°";
            _chartCpu.KpiLabel = "TEMP";
            _chartCpu.MinY = 25;
            _chartCpu.MaxY = 100;
            _chartCpu.AlertThreshold = _config.CpuAlertTempC;
            _chartCpu.ShowWindowSelector = true;
            row2.Controls.Add(_chartCpu, 0, 0);

            _chartFans = new SwissDualFanCard(_scale);
            _chartFans.Dock = DockStyle.Fill;
            _chartFans.Margin = new Padding(halfGap, 0, 0, 0);
            _chartFans.Title = "Cooling Fans";
            _chartFans.Subtitle = "Individual RPM · Read-only";
            _chartFans.PillText = FormatFanPill(_config.DesiredFanMode);
            _chartFans.WmiSupported = _fanController.IsWmiAvailable;
            row2.Controls.Add(_chartFans, 1, 0);

            // Row 3 Left: GPU Temperature Compact Area Chart
            _chartGpu = new SwissAreaChartCard(_scale);
            _chartGpu.Dock = DockStyle.Fill;
            _chartGpu.Margin = new Padding(0, 0, halfGap, 0);
            _chartGpu.Title = "GPU Temperature";
            _chartGpu.Subtitle = ShortenGpu(_nvml.GpuName);
            _chartGpu.KpiIcon = SwissIconKind.Thermometer;
            _chartGpu.KpiValue = "--°";
            _chartGpu.KpiLabel = "TEMP";
            _chartGpu.MinY = 25;
            _chartGpu.MaxY = 95;
            _chartGpu.AlertThreshold = _config.GpuAlertTempC;
            _chartGpu.ShowWindowSelector = false;
            grid.Controls.Add(_chartGpu, 0, 2);

            // Row 3 Right: Minimal 4-Row Active Processes Card
            _dashProcesses = new SwissProcessTable(_scale);
            _dashProcesses.Dock = DockStyle.Fill;
            _dashProcesses.Margin = new Padding(halfGap, 0, 0, 0);
            _dashProcesses.Title = "Active Load";
            _dashProcesses.Subtitle = "Top processes · E-core throttle or close";
            _dashProcesses.CompactMode = true;
            _dashProcesses.MaxVisibleRows = 4;
            _dashProcesses.HeaderLinkText = "View all →";
            _dashProcesses.HeaderLinkClicked += delegate { SwitchTab(2); };
            _dashProcesses.ProcessAction += HandleProcessAction;
            grid.Controls.Add(_dashProcesses, 1, 2);

            return page;
        }

        // ============================================================
        // TAB 1: FAN & SAFETY (2 CLEAN CARDS, ZERO SCROLL)
        // ============================================================
        private Panel BuildFanSafetyPage()
        {
            Panel page = new Panel();
            TableLayoutPanel grid = new TableLayoutPanel();
            grid.Dock = DockStyle.Fill;
            grid.ColumnCount = 2;
            grid.RowCount = 1;
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            page.Controls.Add(grid);

            // Left Card: Fan Control
            Panel leftCard = CreateWhiteCard();
            leftCard.Margin = new Padding(0, 0, S(12), 0);
            leftCard.Size = new Size(S(548), S(540));
            AddCardHeader(leftCard, "Fan Control", _fanController.BackendName + " · " + _fanController.BoardProduct);
            grid.Controls.Add(leftCard, 0, 0);

            int pad = S(28);
            int innerW = leftCard.Width - pad * 2;
            int y = S(66);

            // Live side-by-side read-only Fan 1 & Fan 2 RPM monitor
            _fanUnitStrip = new SwissFanUnitStrip(_scale);
            _fanUnitStrip.Location = new Point(pad, y);
            _fanUnitStrip.Size = new Size(innerW, S(58));
            _fanUnitStrip.WmiSupported = _fanController.IsWmiAvailable;
            leftCard.Controls.Add(_fanUnitStrip);
            y += S(64);

            string[] titles = new string[]
            {
                "BIOS Auto (Stock Curve)",
                "HP Quiet / Eco Profile",
                "Minimum Fan (Bearing Saver)",
                "Custom Individual Fan Speeds"
            };
            string[] descs = new string[]
            {
                "Standard HP embedded controller curve (releases manual lock)",
                "Lower thermal profile via BIOS opcode 0x1A",
                "Holds lowest safe RPM (1600 RPM) on both fans to protect bearing",
                "Independent Fan 1 & Fan 2 speeds below + timed Quiet Pause"
            };

            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                SwissRadioTile tile = new SwissRadioTile(titles[i], descs[i], _scale);
                tile.Location = new Point(pad, y);
                tile.Size = new Size(innerW, S(38));
                tile.Click += delegate { SelectFanMode(idx); };
                _fanTiles[i] = tile;
                leftCard.Controls.Add(tile);
                y += S(42);
            }

            // Individual Fan 1 (CPU) & Fan 2 (GPU) RPM sliders
            y += S(4);
            int applyW = S(68);
            int sliderGap = S(10);
            int sliderGroupW = Math.Max(S(110), (innerW - applyW - sliderGap * 2) / 2);

            _lblFan1Val = new Label();
            _lblFan1Val.UseMnemonic = false;
            _lblFan1Val.Text = "Fan 1 (CPU): 1600 RPM";
            _lblFan1Val.ForeColor = SwissTheme.Fan1Blue;
            _lblFan1Val.Font = SwissTheme.FontSemi(7.8f);
            _lblFan1Val.Location = new Point(pad, y);
            _lblFan1Val.Size = new Size(sliderGroupW, S(17));
            leftCard.Controls.Add(_lblFan1Val);

            _lblFan2Val = new Label();
            _lblFan2Val.UseMnemonic = false;
            _lblFan2Val.Text = "Fan 2 (GPU): 1600 RPM";
            _lblFan2Val.ForeColor = SwissTheme.Fan2Violet;
            _lblFan2Val.Font = SwissTheme.FontSemi(7.8f);
            _lblFan2Val.Location = new Point(pad + sliderGroupW + sliderGap, y);
            _lblFan2Val.Size = new Size(sliderGroupW, S(17));
            leftCard.Controls.Add(_lblFan2Val);

            _trkFan1 = new TrackBar();
            _trkFan1.AutoSize = false;
            _trkFan1.TickStyle = TickStyle.None;
            _trkFan1.Minimum = 12;
            _trkFan1.Maximum = 45;
            _trkFan1.SmallChange = 1;
            _trkFan1.LargeChange = 4;
            _trkFan1.Value = 16;
            _trkFan1.BackColor = SwissTheme.Surface;
            _trkFan1.Location = new Point(pad - S(4), y + S(17));
            _trkFan1.Size = new Size(sliderGroupW + S(8), S(22));
            _trkFan1.ValueChanged += delegate { UpdateCustomRpmLabels(); };
            _trkFan1.MouseUp += delegate { if (!_suppressControlEvents && _config.DesiredFanMode == FanControlMode.CustomLowRpm) OnFanControlChanged(); };
            _trkFan1.KeyUp += delegate { if (!_suppressControlEvents && _config.DesiredFanMode == FanControlMode.CustomLowRpm) OnFanControlChanged(); };
            leftCard.Controls.Add(_trkFan1);

            _trkFan2 = new TrackBar();
            _trkFan2.AutoSize = false;
            _trkFan2.TickStyle = TickStyle.None;
            _trkFan2.Minimum = 12;
            _trkFan2.Maximum = 45;
            _trkFan2.SmallChange = 1;
            _trkFan2.LargeChange = 4;
            _trkFan2.Value = 16;
            _trkFan2.BackColor = SwissTheme.Surface;
            _trkFan2.Location = new Point(pad + sliderGroupW + sliderGap - S(4), y + S(17));
            _trkFan2.Size = new Size(sliderGroupW + S(8), S(22));
            _trkFan2.ValueChanged += delegate { UpdateCustomRpmLabels(); };
            _trkFan2.MouseUp += delegate { if (!_suppressControlEvents && _config.DesiredFanMode == FanControlMode.CustomLowRpm) OnFanControlChanged(); };
            _trkFan2.KeyUp += delegate { if (!_suppressControlEvents && _config.DesiredFanMode == FanControlMode.CustomLowRpm) OnFanControlChanged(); };
            leftCard.Controls.Add(_trkFan2);

            SwissButton btnApplyRpm = new SwissButton("Apply", _scale);
            btnApplyRpm.Size = new Size(applyW, S(25));
            btnApplyRpm.Location = new Point(leftCard.Width - pad - applyW, y + S(13));
            btnApplyRpm.Click += delegate
            {
                SelectFanMode(3); // already calls OnFanControlChanged() once
            };
            leftCard.Controls.Add(btnApplyRpm);
            y += S(45);

            // Quiet Pause row (turn Fan 1, Fan 2, or Both OFF for preset, custom, or indefinite with thermal auto-resume)
            _pauseRowPad = pad;
            _pauseRowInnerW = innerW;
            _pauseRowY = y;

            _cmbPauseTarget = new ModernDropdown(_scale);
            _cmbPauseTarget.Font = SwissTheme.FontRegular(8.0f);
            _cmbPauseTarget.Location = new Point(pad, y);
            _cmbPauseTarget.Size = new Size(S(108), S(28));
            _cmbPauseTarget.Items.Add("Fan 1 Off", "CPU cooling fan");
            _cmbPauseTarget.Items.Add("Fan 2 Off", "GPU cooling fan");
            _cmbPauseTarget.Items.Add("Both Off", "CPU + GPU fans");
            _cmbPauseTarget.SelectedIndex = 0;
            leftCard.Controls.Add(_cmbPauseTarget);

            _cmbPauseDuration = new ModernDropdown(_scale);
            _cmbPauseDuration.Font = SwissTheme.FontRegular(8.0f);
            _cmbPauseDuration.Location = new Point(pad + S(116), y);
            _cmbPauseDuration.Size = new Size(S(112), S(28));
            _cmbPauseDuration.Items.Add("1 min", "Short quiet pause");
            _cmbPauseDuration.Items.Add("2 min", "Brief break");
            _cmbPauseDuration.Items.Add("3 min", "Quick session");
            _cmbPauseDuration.Items.Add("5 min", "Standard pause");
            _cmbPauseDuration.Items.Add("Custom", "Set any duration (1–1440m)");
            _cmbPauseDuration.Items.Add("Indefinite", "Off until heat limit or resume");
            _cmbPauseDuration.SelectedIndex = 1;
            _cmbPauseDuration.SelectedIndexChanged += delegate
            {
                if (_suppressControlEvents) return;
                LayoutPauseRow();
                _config.FanOffDurationSeconds = GetSelectedPauseDurationSeconds();
                _config.Save();
            };
            leftCard.Controls.Add(_cmbPauseDuration);

            _nudPauseCustomMin = new ModernNumeric(_scale);
            _nudPauseCustomMin.Minimum = 1;
            _nudPauseCustomMin.Maximum = 1440;
            _nudPauseCustomMin.Value = 15;
            _nudPauseCustomMin.Font = SwissTheme.FontRegular(8.0f);
            _nudPauseCustomMin.Size = new Size(S(64), S(28));
            _nudPauseCustomMin.Location = new Point(pad + S(236), y);
            _nudPauseCustomMin.Visible = false;
            _nudPauseCustomMin.ValueChanged += delegate
            {
                if (_suppressControlEvents) return;
                if (_cmbPauseDuration.SelectedIndex == 4)
                {
                    _config.FanOffDurationSeconds = (int)_nudPauseCustomMin.Value * 60;
                    _config.Save();
                }
            };
            leftCard.Controls.Add(_nudPauseCustomMin);

            _lblPauseCustomUnit = new Label();
            _lblPauseCustomUnit.UseMnemonic = false;
            _lblPauseCustomUnit.Text = "m";
            _lblPauseCustomUnit.ForeColor = SwissTheme.InkMuted;
            _lblPauseCustomUnit.Font = SwissTheme.FontRegular(7.8f);
            _lblPauseCustomUnit.Location = new Point(pad + S(302), y + S(3));
            _lblPauseCustomUnit.Size = new Size(S(14), S(21));
            _lblPauseCustomUnit.TextAlign = ContentAlignment.MiddleLeft;
            _lblPauseCustomUnit.Visible = false;
            leftCard.Controls.Add(_lblPauseCustomUnit);

            _btnPauseToggle = new SwissButton("Turn Off", _scale);
            _btnPauseToggle.IsDanger = true;
            _btnPauseToggle.Size = new Size(S(84), S(28));
            _btnPauseToggle.Location = new Point(pad + S(236), y);
            _btnPauseToggle.Click += delegate { OnToggleTimedFanPause(); };
            leftCard.Controls.Add(_btnPauseToggle);

            _lblPauseStatus = new Label();
            _lblPauseStatus.UseMnemonic = false;
            _lblPauseStatus.Text = "Auto-on at 72°/66°C";
            _lblPauseStatus.ForeColor = SwissTheme.InkMuted;
            _lblPauseStatus.Font = SwissTheme.FontRegular(7.4f);
            _lblPauseStatus.Location = new Point(pad + S(278), y + S(2));
            _lblPauseStatus.Size = new Size(Math.Max(S(70), innerW - S(278)), S(21));
            _lblPauseStatus.TextAlign = ContentAlignment.MiddleLeft;
            _lblPauseStatus.AutoEllipsis = true;
            leftCard.Controls.Add(_lblPauseStatus);
            y += S(33);

            // Hairline divider + BIOS diagnostics
            Panel divLeft = AddDivider(leftCard, pad, y);
            y += S(8);

            Label lblDiagTitle = MakeMicroLabel("BIOS DIAGNOSTICS", pad, y);
            leftCard.Controls.Add(lblDiagTitle);
            y += S(16);

            _lblBiosAccess = MakeInfoLabel("WMI Access: Checking...", pad, y, innerW);
            leftCard.Controls.Add(_lblBiosAccess);
            y += S(18);

            _lblBiosTable = MakeInfoLabel("Fan Table Range: --", pad, y, innerW);
            leftCard.Controls.Add(_lblBiosTable);
            y += S(18);

            _lblBiosDiag = new Label();
            _lblBiosDiag.UseMnemonic = false;
            _lblBiosDiag.Text = _fanController.LastStatus;
            _lblBiosDiag.ForeColor = SwissTheme.InkMuted;
            _lblBiosDiag.Font = SwissTheme.FontRegular(7.3f);
            _lblBiosDiag.Location = new Point(pad, y);
            _lblBiosDiag.Size = new Size(innerW, S(44));
            leftCard.Controls.Add(_lblBiosDiag);

            // Explicit responsive layout for leftCard so margins are always symmetric at every DPI/window size
            leftCard.Resize += delegate
            {
                int w = Math.Max(S(200), leftCard.ClientSize.Width - pad * 2);
                _fanUnitStrip.Width = w;
                for (int i = 0; i < _fanTiles.Length; i++)
                    _fanTiles[i].Width = w;
                int sgw = Math.Max(S(90), (w - applyW - sliderGap * 2) / 2);
                _lblFan1Val.Width = sgw;
                _trkFan1.Width = sgw + S(8);
                _lblFan2Val.Left = pad + sgw + sliderGap;
                _lblFan2Val.Width = sgw;
                _trkFan2.Left = pad + sgw + sliderGap - S(4);
                _trkFan2.Width = sgw + S(8);
                btnApplyRpm.Left = leftCard.ClientSize.Width - pad - applyW;
                _pauseRowInnerW = w;
                LayoutPauseRow();
                divLeft.Width = w;
                _lblBiosAccess.Width = w;
                _lblBiosTable.Width = w;
                _lblBiosDiag.Width = w;
            };

            // Right Card: Power & Heat Caps
            Panel rightCard = CreateWhiteCard();
            rightCard.Margin = new Padding(S(12), 0, 0, 0);
            rightCard.Size = new Size(S(548), S(540));
            AddCardHeader(rightCard, "Power & Heat Caps", "Hardware-safe heat reduction without fan stress");
            grid.Controls.Add(rightCard, 1, 0);

            int rInnerW = rightCard.Width - pad * 2;
            int ry = S(70);

            _chkDisableTurbo = MakeSwissCheck("Disable Intel Turbo Boost (cuts CPU heat ~50–65%)", pad, ry, rInnerW);
            _chkDisableTurbo.CheckedChanged += delegate { OnTurboToggleChanged(); };
            rightCard.Controls.Add(_chkDisableTurbo);
            ry += S(32);

            _lblCpuMaxStateVal = new Label();
            _lblCpuMaxStateVal.UseMnemonic = false;
            _lblCpuMaxStateVal.Text = "CPU Maximum State: 85%";
            _lblCpuMaxStateVal.ForeColor = SwissTheme.Ink;
            _lblCpuMaxStateVal.Font = SwissTheme.FontSemi(8.4f);
            _lblCpuMaxStateVal.Location = new Point(pad, ry);
            _lblCpuMaxStateVal.Size = new Size(S(260), S(20));
            rightCard.Controls.Add(_lblCpuMaxStateVal);

            SwissButton btnApplyCpu = new SwissButton("Apply Cap", _scale);
            btnApplyCpu.Size = new Size(S(92), S(25));
            btnApplyCpu.Location = new Point(rightCard.Width - pad - S(92), ry - S(3));
            btnApplyCpu.Click += delegate { OnCpuMaxStateChanged(); };
            rightCard.Controls.Add(btnApplyCpu);
            ry += S(24);

            _trkCpuMaxState = new TrackBar();
            _trkCpuMaxState.Minimum = 40;
            _trkCpuMaxState.Maximum = 100;
            _trkCpuMaxState.TickFrequency = 10;
            _trkCpuMaxState.BackColor = SwissTheme.Surface;
            _trkCpuMaxState.Location = new Point(pad - S(4), ry);
            _trkCpuMaxState.Size = new Size(rInnerW + S(8), S(34));
            _trkCpuMaxState.ValueChanged += delegate { _lblCpuMaxStateVal.Text = "CPU Maximum State: " + _trkCpuMaxState.Value + "%"; };
            _trkCpuMaxState.MouseUp += delegate { if (!_suppressControlEvents) OnCpuMaxStateChanged(); };
            _trkCpuMaxState.KeyUp += delegate { if (!_suppressControlEvents) OnCpuMaxStateChanged(); };
            rightCard.Controls.Add(_trkCpuMaxState);
            ry += S(44);

            Label lblGpuCap = new Label();
            lblGpuCap.UseMnemonic = false;
            lblGpuCap.Text = "NVIDIA GPU Clock Cap";
            lblGpuCap.ForeColor = SwissTheme.Ink;
            lblGpuCap.Font = SwissTheme.FontSemi(8.4f);
            lblGpuCap.Location = new Point(pad, ry);
            lblGpuCap.Size = new Size(S(220), S(19));
            rightCard.Controls.Add(lblGpuCap);
            ry += S(22);

            _cmbGpuClockCap = new ModernDropdown(_scale);
            _cmbGpuClockCap.Font = SwissTheme.FontRegular(8.4f);
            _cmbGpuClockCap.Location = new Point(pad, ry);
            _cmbGpuClockCap.Size = new Size(S(260), S(28));
            _cmbGpuClockCap.Items.Add("Stock (Unlocked)", "Full NVIDIA boost clocks");
            _cmbGpuClockCap.Items.Add("Cool Cap · 1500 MHz", "Balanced gaming & temp");
            _cmbGpuClockCap.Items.Add("Quiet Cap · 1200 MHz", "Lower noise & power");
            _cmbGpuClockCap.Items.Add("Bearing Saver · 1050 MHz", "Gentle thermals");
            _cmbGpuClockCap.Items.Add("Ultra Cool · 900 MHz", "Minimal heat output");
            _cmbGpuClockCap.SelectedIndexChanged += delegate { OnGpuClockCapChanged(); };
            rightCard.Controls.Add(_cmbGpuClockCap);
            ry += S(40);

            Panel divR1 = AddDivider(rightCard, pad, ry);
            ry += S(12);

            rightCard.Controls.Add(MakeMicroLabel("COMPONENT HEALTH", pad, ry));
            ry += S(19);

            _lblHealthBattery = MakeInfoLabel("Battery: Checking...", pad, ry, rInnerW);
            rightCard.Controls.Add(_lblHealthBattery);
            ry += S(21);

            _lblHealthDisk = MakeInfoLabel("Storage: Checking...", pad, ry, rInnerW);
            rightCard.Controls.Add(_lblHealthDisk);
            ry += S(30);

            Panel divR2 = AddDivider(rightCard, pad, ry);
            ry += S(12);

            rightCard.Controls.Add(MakeMicroLabel("BEARING WATCH & NOTE", pad, ry));
            ry += S(20);

            Label lblBearingFan = MakeFieldLabel("Damaged-bearing fan", pad, ry + S(3), S(140));
            rightCard.Controls.Add(lblBearingFan);

            _cmbBearingFan = new ModernDropdown(_scale);
            _cmbBearingFan.Font = SwissTheme.FontRegular(8.2f);
            _cmbBearingFan.Location = new Point(pad + S(144), ry);
            _cmbBearingFan.Size = new Size(S(216), S(28));
            _cmbBearingFan.Items.Add("Watch both fans", "Not specified");
            _cmbBearingFan.Items.Add("Fan 1 (CPU)", "Earlier RPM warnings");
            _cmbBearingFan.Items.Add("Fan 2 (GPU)", "Earlier RPM warnings");
            _cmbBearingFan.SelectedIndexChanged += delegate { OnBearingFanChanged(); };
            rightCard.Controls.Add(_cmbBearingFan);
            ry += S(32);

            _lblHealthNote = new Label();
            _lblHealthNote.UseMnemonic = false;
            _lblHealthNote.Text = "Monitoring is 100% read-only and never pulses or spins up either fan. Select the failing-bearing fan above for earlier strain warnings (3000 RPM amber / 4000 RPM alert). If board " + _fanController.BoardProduct +
                " locks 0x2E writes, Turbo OFF + CPU/GPU caps still keep temps and fan speeds low.";
            _lblHealthNote.ForeColor = SwissTheme.InkMuted;
            _lblHealthNote.Font = SwissTheme.FontRegular(7.6f);
            _lblHealthNote.Location = new Point(pad, ry);
            _lblHealthNote.Size = new Size(rInnerW, S(64));
            rightCard.Controls.Add(_lblHealthNote);

            rightCard.Resize += delegate
            {
                int w = Math.Max(S(200), rightCard.ClientSize.Width - pad * 2);
                _chkDisableTurbo.Width = w;
                btnApplyCpu.Left = rightCard.ClientSize.Width - pad - btnApplyCpu.Width;
                _trkCpuMaxState.Width = w + S(8);
                divR1.Width = w;
                divR2.Width = w;
                _lblHealthBattery.Width = w;
                _lblHealthDisk.Width = w;
                _lblHealthNote.Width = w;
            };

            return page;
        }

        // ============================================================
        // TAB 2: PROCESSES (FULL SWISS TABLE, ZERO SCROLL)
        // ============================================================
        private Panel BuildProcessesPage()
        {
            Panel page = new Panel();
            _fullProcesses = new SwissProcessTable(_scale);
            _fullProcesses.Dock = DockStyle.Fill;
            _fullProcesses.Title = "Running Processes";
            _fullProcesses.Subtitle = "Live thermal attribution · Scanned only while this tab is open or during real heat events";
            _fullProcesses.CompactMode = false;
            _fullProcesses.MaxVisibleRows = 16;
            _fullProcesses.ProcessAction += HandleProcessAction;
            page.Controls.Add(_fullProcesses);
            return page;
        }

        // ============================================================
        // TAB 3: SETTINGS (2 CLEAN CARDS, ZERO SCROLL)
        // ============================================================
        private Panel BuildSettingsPage()
        {
            Panel page = new Panel();
            TableLayoutPanel grid = new TableLayoutPanel();
            grid.Dock = DockStyle.Fill;
            grid.ColumnCount = 2;
            grid.RowCount = 1;
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            page.Controls.Add(grid);

            int pad = S(22);

            // Left Card: Thresholds & Polling
            Panel leftCard = CreateWhiteCard();
            leftCard.Margin = new Padding(0, 0, S(8), 0);
            leftCard.Size = new Size(S(548), S(540));
            AddCardHeader(leftCard, "Alerts & Polling", "Only fires on genuine thermal throttling — never power caps");
            grid.Controls.Add(leftCard, 0, 0);

            int ly = S(74);
            leftCard.Controls.Add(MakeMicroLabel("TEMPERATURE THRESHOLDS (°C)", pad, ly));
            ly += S(26);

            leftCard.Controls.Add(MakeFieldLabel("CPU Alert", pad, ly + S(3), S(90)));
            _numCpuAlert = MakeNumeric(pad + S(96), ly, 60, 95, 82);
            _numCpuAlert.ValueChanged += delegate { SaveThresholds(); };
            leftCard.Controls.Add(_numCpuAlert);

            leftCard.Controls.Add(MakeFieldLabel("CPU Critical", pad + S(200), ly + S(3), S(90)));
            _numCpuCrit = MakeNumeric(pad + S(296), ly, 65, 99, 89);
            _numCpuCrit.ValueChanged += delegate { SaveThresholds(); };
            leftCard.Controls.Add(_numCpuCrit);
            ly += S(38);

            leftCard.Controls.Add(MakeFieldLabel("GPU Alert", pad, ly + S(3), S(90)));
            _numGpuAlert = MakeNumeric(pad + S(96), ly, 55, 90, 76);
            _numGpuAlert.ValueChanged += delegate { SaveThresholds(); };
            leftCard.Controls.Add(_numGpuAlert);

            leftCard.Controls.Add(MakeFieldLabel("GPU Critical", pad + S(200), ly + S(3), S(90)));
            _numGpuCrit = MakeNumeric(pad + S(296), ly, 60, 95, 83);
            _numGpuCrit.ValueChanged += delegate { SaveThresholds(); };
            leftCard.Controls.Add(_numGpuCrit);
            ly += S(54);

            AddDivider(leftCard, pad, ly);
            ly += S(16);

            leftCard.Controls.Add(MakeMicroLabel("NOTIFICATION COOLDOWN", pad, ly));
            ly += S(24);
            _cmbCooldown = new ModernDropdown(_scale);
            _cmbCooldown.Font = SwissTheme.FontRegular(8.4f);
            _cmbCooldown.Location = new Point(pad, ly);
            _cmbCooldown.Size = new Size(S(240), S(30));
            _cmbCooldown.Items.Add("1 minute", "Frequent alerts");
            _cmbCooldown.Items.Add("2 minutes", "Short cooldown");
            _cmbCooldown.Items.Add("5 minutes", "Recommended");
            _cmbCooldown.Items.Add("10 minutes", "Relaxed alerts");
            _cmbCooldown.Items.Add("15 minutes", "Minimal interruptions");
            _cmbCooldown.SelectedIndexChanged += delegate { SavePollingAndCooldown(); };
            leftCard.Controls.Add(_cmbCooldown);
            ly += S(48);

            leftCard.Controls.Add(MakeMicroLabel("TELEMETRY POLLING OVERHEAD", pad, ly));
            ly += S(24);
            _cmbPollMode = new ModernDropdown(_scale);
            _cmbPollMode.Font = SwissTheme.FontRegular(8.4f);
            _cmbPollMode.Location = new Point(pad, ly);
            _cmbPollMode.Size = new Size(S(240), S(30));
            _cmbPollMode.Items.Add("Ultra-Light · 3s", "Recommended");
            _cmbPollMode.Items.Add("Eco · 5s", "Lowest CPU usage");
            _cmbPollMode.Items.Add("Balanced · 2s", "More responsive");
            _cmbPollMode.Items.Add("Fast · 1s", "Live debugging");
            _cmbPollMode.SelectedIndexChanged += delegate { SavePollingAndCooldown(); };
            leftCard.Controls.Add(_cmbPollMode);
            ly += S(50);

            AddDivider(leftCard, pad, ly);
            ly += S(16);

            _lblSnoozeState = MakeInfoLabel("Alerts active (2-tick debounce · 5°C hysteresis)", pad, ly, leftCard.Width - pad * 2);
            leftCard.Controls.Add(_lblSnoozeState);
            ly += S(30);

            SwissButton btnClearSnooze = new SwissButton("Resume Alerts", _scale);
            btnClearSnooze.Size = new Size(S(112), S(28));
            btnClearSnooze.Location = new Point(pad, ly);
            btnClearSnooze.Click += delegate { _engine.ClearSnooze(); UpdateSnoozeText(); SetStatusLog("Alerts resumed."); };
            leftCard.Controls.Add(btnClearSnooze);

            // Right Card: Protection & Startup
            Panel rightCard = CreateWhiteCard();
            rightCard.Margin = new Padding(S(8), 0, 0, 0);
            rightCard.Size = new Size(S(548), S(540));
            AddCardHeader(rightCard, "Protection & System", "Safety guards, notifications, and startup behavior");
            grid.Controls.Add(rightCard, 1, 0);

            int ry = S(74);
            rightCard.Controls.Add(MakeMicroLabel("AUTOMATION", pad, ry));
            ry += S(26);

            _chkFailsafeFan = MakeSwissCheck("Auto-release fan hold back to BIOS at critical heat", pad, ry, rightCard.Width - pad * 2);
            _chkFailsafeFan.CheckedChanged += delegate { SaveSafetyToggles(); };
            rightCard.Controls.Add(_chkFailsafeFan);
            ry += S(30);

            _chkAutoCapThrottle = MakeSwissCheck("Auto-cap CPU & GPU on confirmed thermal throttling", pad, ry, rightCard.Width - pad * 2);
            _chkAutoCapThrottle.CheckedChanged += delegate { SaveSafetyToggles(); };
            rightCard.Controls.Add(_chkAutoCapThrottle);
            ry += S(30);

            _chkEmergencySleep = MakeSwissCheck("Emergency sleep guard (96°C+ sustained for 10s)", pad, ry, rightCard.Width - pad * 2);
            _chkEmergencySleep.CheckedChanged += delegate { SaveSafetyToggles(); };
            rightCard.Controls.Add(_chkEmergencySleep);
            ry += S(40);

            AddDivider(rightCard, pad, ry);
            ry += S(16);

            rightCard.Controls.Add(MakeMicroLabel("NOTIFICATIONS & STARTUP", pad, ry));
            ry += S(26);

            _chkPopupAlert = MakeSwissCheck("Show desktop alert popup on thermal throttling", pad, ry, rightCard.Width - pad * 2);
            _chkPopupAlert.CheckedChanged += delegate { SaveSafetyToggles(); };
            rightCard.Controls.Add(_chkPopupAlert);
            ry += S(30);

            _chkSoundAlert = MakeSwissCheck("Play gentle system chime on thermal throttling", pad, ry, rightCard.Width - pad * 2);
            _chkSoundAlert.CheckedChanged += delegate { SaveSafetyToggles(); };
            rightCard.Controls.Add(_chkSoundAlert);
            ry += S(30);

            _chkStartMinimized = MakeSwissCheck("Start minimized to system tray", pad, ry, rightCard.Width - pad * 2);
            _chkStartMinimized.CheckedChanged += delegate { SaveSafetyToggles(); };
            rightCard.Controls.Add(_chkStartMinimized);
            ry += S(30);

            _chkStartWithWindows = MakeSwissCheck("Launch ThermalGuard at Windows login", pad, ry, rightCard.Width - pad * 2);
            // Populated asynchronously after window shows to avoid blocking startup on schtasks.exe
            _chkStartWithWindows.Checked = HasLegacyRunKey();
            _chkStartWithWindows.CheckedChanged += delegate
            {
                if (_suppressControlEvents) return;
                SetStartupEnabled(_chkStartWithWindows.Checked);
            };
            rightCard.Controls.Add(_chkStartWithWindows);
            ry += S(46);

            AddDivider(rightCard, pad, ry);
            ry += S(16);

            SwissButton btnOpenLog = new SwissButton("Open Log File", _scale);
            btnOpenLog.Size = new Size(S(112), S(28));
            btnOpenLog.Location = new Point(pad, ry);
            btnOpenLog.Click += delegate { OpenLogFile(); };
            rightCard.Controls.Add(btnOpenLog);

            SwissButton btnClearLog = new SwissButton("Clear Log", _scale);
            btnClearLog.Size = new Size(S(90), S(28));
            btnClearLog.Location = new Point(pad + S(120), ry);
            btnClearLog.Click += delegate
            {
                try
                {
                    File.WriteAllText(ThermalLogger.LogPath, "");
                    SetStatusLog("Event log cleared.");
                }
                catch (Exception ex) { SetStatusLog("Could not clear log: " + ex.Message); }
            };
            rightCard.Controls.Add(btnClearLog);

            SwissButton btnSendFeedback = new SwissButton("Send Feedback", _scale);
            btnSendFeedback.IsPrimary = true;
            btnSendFeedback.Size = new Size(S(116), S(28));
            btnSendFeedback.Location = new Point(pad + S(218), ry);
            btnSendFeedback.Click += delegate { OpenFeedbackDialog(); };
            rightCard.Controls.Add(btnSendFeedback);
            ry += S(40);

            AddDivider(rightCard, pad, ry);
            ry += S(14);

            rightCard.Controls.Add(MakeMicroLabel("VERSION & UPDATES · " + AppVersion.Tag.ToUpperInvariant(), pad, ry));
            ry += S(22);

            SwissButton btnCheckUpdate = new SwissButton("Check Updates", _scale);
            btnCheckUpdate.Size = new Size(S(118), S(28));
            btnCheckUpdate.Location = new Point(pad, ry);
            btnCheckUpdate.Click += delegate { OnCheckForUpdates(btnCheckUpdate); };
            rightCard.Controls.Add(btnCheckUpdate);

            SwissButton btnExportProbe = new SwissButton("Copy HW Probe", _scale);
            btnExportProbe.Size = new Size(S(116), S(28));
            btnExportProbe.Location = new Point(pad + S(126), ry);
            btnExportProbe.Click += delegate { OnExportHardwareProbe(); };
            rightCard.Controls.Add(btnExportProbe);

            SwissButton btnSubmitHw = new SwissButton("Submit Board", _scale);
            btnSubmitHw.Size = new Size(S(106), S(28));
            btnSubmitHw.Location = new Point(pad + S(250), ry);
            btnSubmitHw.Click += delegate
            {
                try { Process.Start(new ProcessStartInfo(AppVersion.HardwareIssueUrl) { UseShellExecute = true }); }
                catch { }
            };
            rightCard.Controls.Add(btnSubmitHw);

            return page;
        }

        // ============================================================
        // UI FACTORY HELPERS
        // ============================================================
        private Panel CreateWhiteCard()
        {
            Panel p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = SwissTheme.Surface;
            SwissTheme.EnableDoubleBuffer(p);
            p.Paint += delegate(object s, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.Clear(SwissTheme.Canvas);
                SwissTheme.DrawCardChrome(e.Graphics, p.ClientRectangle, _scale);
            };
            return p;
        }

        private void AddCardHeader(Panel card, string title, string subtitle)
        {
            int pad = S(22);
            int headerH = S(56);
            Label lTitle = new Label();
            lTitle.UseMnemonic = false;
            lTitle.Text = title;
            lTitle.ForeColor = SwissTheme.Ink;
            lTitle.Font = SwissTheme.FontBold(10.8f);
            lTitle.Location = new Point(pad, S(10));
            lTitle.Size = new Size(Math.Max(S(100), card.Width - pad * 2), S(22));
            lTitle.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            card.Controls.Add(lTitle);

            Label lSub = new Label();
            lSub.UseMnemonic = false;
            lSub.Text = subtitle;
            lSub.ForeColor = SwissTheme.InkMuted;
            lSub.Font = SwissTheme.FontRegular(7.7f);
            lSub.Location = new Point(pad, S(31));
            lSub.Size = new Size(Math.Max(S(100), card.Width - pad * 2), S(17));
            lSub.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            lSub.AutoEllipsis = true;
            card.Controls.Add(lSub);

            Panel div = new Panel();
            div.Location = new Point(1, headerH);
            div.Size = new Size(Math.Max(S(100), card.Width - 2), 1);
            div.BackColor = SwissTheme.Border;
            div.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            card.Controls.Add(div);
        }

        private Panel AddDivider(Panel parent, int x, int y)
        {
            Panel d = new Panel();
            d.Location = new Point(x, y);
            d.Size = new Size(Math.Max(S(100), parent.Width - x * 2), 1);
            d.BackColor = SwissTheme.Border;
            d.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            parent.Controls.Add(d);
            return d;
        }

        private Label MakeMicroLabel(string text, int x, int y)
        {
            Label l = new Label();
            l.UseMnemonic = false;
            l.Text = text;
            l.ForeColor = SwissTheme.InkLight;
            l.Font = SwissTheme.FontSemi(6.9f);
            l.Location = new Point(x, y);
            l.Size = new Size(S(280), S(16));
            return l;
        }

        private Label MakeFieldLabel(string text, int x, int y, int w)
        {
            Label l = new Label();
            l.UseMnemonic = false;
            l.Text = text;
            l.ForeColor = SwissTheme.Ink;
            l.Font = SwissTheme.FontRegular(8.4f);
            l.Location = new Point(x, y);
            l.Size = new Size(w, S(20));
            return l;
        }

        private Label MakeInfoLabel(string text, int x, int y, int w)
        {
            Label l = new Label();
            l.UseMnemonic = false;
            l.Text = text;
            l.ForeColor = SwissTheme.Ink;
            l.Font = SwissTheme.FontRegular(8.2f);
            l.Location = new Point(x, y);
            l.Size = new Size(w, S(20));
            l.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            l.AutoEllipsis = true;
            return l;
        }

        private CheckBox MakeSwissCheck(string text, int x, int y, int w)
        {
            CheckBox cb = new CheckBox();
            cb.UseMnemonic = false;
            cb.Text = text;
            cb.ForeColor = SwissTheme.Ink;
            cb.BackColor = SwissTheme.Surface;
            cb.Font = SwissTheme.FontRegular(8.4f);
            cb.Location = new Point(x, y);
            cb.Size = new Size(Math.Max(S(200), w), S(24));
            cb.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            return cb;
        }

        private ModernNumeric MakeNumeric(int x, int y, int min, int max, int val)
        {
            ModernNumeric n = new ModernNumeric(_scale);
            n.Location = new Point(x, y);
            n.Size = new Size(S(74), S(28));
            n.Minimum = min;
            n.Maximum = max;
            n.Value = val;
            n.Font = SwissTheme.FontRegular(8.6f);
            return n;
        }

        // ============================================================
        // CONFIG SYNC & HARDWARE STARTUP
        // ============================================================
        private void SyncControlsFromConfig()
        {
            _suppressControlEvents = true;
            try
            {
                int fmIdx = (int)_config.DesiredFanMode;
                if (fmIdx < 0 || fmIdx > 3) fmIdx = 0;
                for (int i = 0; i < _fanTiles.Length; i++)
                    _fanTiles[i].Selected = (i == fmIdx);

                _trkFan1.Value = Math.Max(_trkFan1.Minimum, Math.Min(_trkFan1.Maximum, _config.CustomFan1LevelHundredsRpm));
                _trkFan2.Value = Math.Max(_trkFan2.Minimum, Math.Min(_trkFan2.Maximum, _config.CustomFan2LevelHundredsRpm));
                UpdateCustomRpmLabels();

                if (_config.FanOffDurationSeconds == 0)
                {
                    _cmbPauseDuration.SelectedIndex = 5; // Indefinite
                }
                else if (_config.FanOffDurationSeconds == 60) _cmbPauseDuration.SelectedIndex = 0;
                else if (_config.FanOffDurationSeconds == 120) _cmbPauseDuration.SelectedIndex = 1;
                else if (_config.FanOffDurationSeconds == 180) _cmbPauseDuration.SelectedIndex = 2;
                else if (_config.FanOffDurationSeconds == 300) _cmbPauseDuration.SelectedIndex = 3;
                else
                {
                    int customMin = Math.Max(1, Math.Min(1440, (int)Math.Round(_config.FanOffDurationSeconds / 60.0)));
                    _nudPauseCustomMin.Value = customMin;
                    _cmbPauseDuration.SelectedIndex = 4; // Custom
                }
                LayoutPauseRow();

                _chkDisableTurbo.Checked = _config.DisableCpuTurboBoost;
                _trkCpuMaxState.Value = Math.Max(_trkCpuMaxState.Minimum, Math.Min(_trkCpuMaxState.Maximum, _config.CpuMaxStatePercent));
                _lblCpuMaxStateVal.Text = "CPU Maximum State: " + _trkCpuMaxState.Value + "%";

                if (_config.GpuClockCapMhz <= 0) _cmbGpuClockCap.SelectedIndex = 0;
                else if (_config.GpuClockCapMhz >= 1450) _cmbGpuClockCap.SelectedIndex = 1;
                else if (_config.GpuClockCapMhz >= 1150) _cmbGpuClockCap.SelectedIndex = 2;
                else if (_config.GpuClockCapMhz >= 1000) _cmbGpuClockCap.SelectedIndex = 3;
                else _cmbGpuClockCap.SelectedIndex = 4;

                _cmbBearingFan.SelectedIndex = Math.Max(0, Math.Min(2, _config.BadBearingFanIndex));

                _numCpuAlert.Value = (decimal)Math.Max(60, Math.Min(95, _config.CpuAlertTempC));
                _numCpuCrit.Value = (decimal)Math.Max(65, Math.Min(99, _config.CpuCriticalTempC));
                _numGpuAlert.Value = (decimal)Math.Max(55, Math.Min(90, _config.GpuAlertTempC));
                _numGpuCrit.Value = (decimal)Math.Max(60, Math.Min(95, _config.GpuCriticalTempC));

                _chartCpu.AlertThreshold = _config.CpuAlertTempC;
                _chartGpu.AlertThreshold = _config.GpuAlertTempC;

                int[] cdVals = new int[] { 60, 120, 300, 600, 900 };
                int cdIdx = 2;
                for (int i = 0; i < cdVals.Length; i++)
                    if (_config.AlertCooldownSeconds <= cdVals[i]) { cdIdx = i; break; }
                _cmbCooldown.SelectedIndex = cdIdx;

                if (_config.PollIntervalMs >= 4500) _cmbPollMode.SelectedIndex = 1;
                else if (_config.PollIntervalMs >= 2800) _cmbPollMode.SelectedIndex = 0;
                else if (_config.PollIntervalMs >= 1800) _cmbPollMode.SelectedIndex = 2;
                else _cmbPollMode.SelectedIndex = 3;

                _chkFailsafeFan.Checked = _config.EnableAutoFailsafeFanRelease;
                _chkAutoCapThrottle.Checked = _config.EnableAutoCpuCapOnThrottle;
                _chkEmergencySleep.Checked = _config.EnableEmergencySleepGuard;
                _chkPopupAlert.Checked = _config.EnablePopupAlert;
                _chkSoundAlert.Checked = _config.EnableSoundAlert;
                _chkStartMinimized.Checked = _config.StartMinimizedToTray;

                if (_btnHeaderBearing != null) _btnHeaderBearing.IsActiveGreen = IsBearingSaverConfigured();
            }
            finally
            {
                _suppressControlEvents = false;
            }
            UpdateSnoozeText();
            UpdateBiosDiagLabels();
        }

        private void UpdateCustomRpmLabels()
        {
            _lblFan1Val.Text = string.Format("Fan 1 (CPU): {0} RPM", _trkFan1.Value * 100);
            _lblFan2Val.Text = string.Format("Fan 2 (GPU): {0} RPM", _trkFan2.Value * 100);
        }

        private int GetSelectedPauseDurationSeconds()
        {
            switch (_cmbPauseDuration.SelectedIndex)
            {
                case 0: return 60;
                case 1: return 120;
                case 2: return 180;
                case 3: return 300;
                case 4: return Math.Max(1, Math.Min(1440, (int)_nudPauseCustomMin.Value)) * 60;
                case 5: return 0; // Indefinite
                default: return 120;
            }
        }

        private void LayoutPauseRow()
        {
            if (_cmbPauseDuration == null || _btnPauseToggle == null || _lblPauseStatus == null) return;
            bool isCustom = _cmbPauseDuration.SelectedIndex == 4;
            if (_nudPauseCustomMin != null) _nudPauseCustomMin.Visible = isCustom;
            if (_lblPauseCustomUnit != null) _lblPauseCustomUnit.Visible = isCustom;

            int btnOffset = isCustom ? S(320) : S(236);
            int lblOffset = btnOffset + S(92);
            _btnPauseToggle.Location = new Point(_pauseRowPad + btnOffset, _pauseRowY);
            _lblPauseStatus.Location = new Point(_pauseRowPad + lblOffset, _pauseRowY + S(4));
            _lblPauseStatus.Width = Math.Max(S(60), _pauseRowInnerW - lblOffset);
        }

        private void UpdatePauseUiState()
        {
            if (_btnPauseToggle == null || _lblPauseStatus == null) return;
            double cpuLim = Math.Min(72.0, _config.CpuAlertTempC - 10.0);
            double gpuLim = Math.Min(66.0, _config.GpuAlertTempC - 10.0);

            if (_fanController.IsPauseActive)
            {
                bool indef = _fanController.IsPauseIndefinite;
                string timeText = indef
                    ? "Indef."
                    : (HpBiosFanController.FormatPauseRemaining(_fanController.PauseRemainingSeconds, false) + " left");
                int mask = _fanController.PausedFanMask;
                string who = mask == 3 ? "Both" : (mask == 1 ? "F1" : "F2");
                _btnPauseToggle.Text = "Resume";
                _btnPauseToggle.IsPrimary = false;
                _btnPauseToggle.IsDanger = false;
                _btnPauseToggle.IsActiveGreen = true;
                _lblPauseStatus.Text = string.Format("{0} off · {1} (max {2:0}°/{3:0}°)", who, timeText, cpuLim, gpuLim);
                _lblPauseStatus.ForeColor = SwissTheme.AmberText;
            }
            else
            {
                _btnPauseToggle.Text = "Turn Off";
                _btnPauseToggle.IsPrimary = false;
                _btnPauseToggle.IsActiveGreen = false;
                _btnPauseToggle.IsDanger = true;
                _lblPauseStatus.Text = string.Format("Auto-on at {0:0}°/{1:0}°C", cpuLim, gpuLim);
                _lblPauseStatus.ForeColor = SwissTheme.InkMuted;
            }
            _btnPauseToggle.Invalidate();
        }

        private void UpdateBiosDiagLabels()
        {
            if (!_fanController.IsDirectFanControlSupported && _fanController.Vendor != LaptopVendor.HP)
            {
                _lblBiosAccess.Text = string.Format("Backend: {0} ({1}) · Heat caps & throttling shield active",
                    _fanController.BackendName, _fanController.BoardProduct);
                _lblBiosAccess.ForeColor = SwissTheme.GreenText;
                _lblBiosTable.Text = "Fan Control: Read-only safety mode (submit 'Copy HW Probe' on GitHub)";
                _lblBiosDiag.Text = _fanController.LastStatus;
                _lblBiosDiag.ForeColor = SwissTheme.InkMuted;
                return;
            }

            if (_fanController.IsWmiAvailable)
            {
                _lblBiosAccess.Text = string.Format("WMI Access: Connected ({0}) · Manual 0x2E: {1}",
                    _fanController.BoardProduct,
                    _fanController.ManualWriteSupported ? "Ready / Supported" : "Locked by BIOS");
                _lblBiosAccess.ForeColor = _fanController.ManualWriteSupported ? SwissTheme.GreenText : SwissTheme.AmberText;
            }
            else
            {
                _lblBiosAccess.Text = "WMI Access: Administrator privileges required";
                _lblBiosAccess.ForeColor = SwissTheme.AmberText;
            }

            if (_fanController.TableMinRpm > 0 && _fanController.TableMaxRpm > 0 && _fanController.TableMaxRpm > _fanController.TableMinRpm)
            {
                _lblBiosTable.Text = string.Format("BIOS Fan Table: {0} – {1} RPM",
                    _fanController.TableMinRpm, _fanController.TableMaxRpm);
            }
            else if (_fanController.IsWmiAvailable && !string.IsNullOrEmpty(_fanController.RawTableHex))
            {
                _lblBiosTable.Text = string.Format("BIOS Fan Table: Minimal ({0}) · Using {1}–{2} RPM",
                    _fanController.RawTableHex, _fanController.EffectiveMinManualRpm, _fanController.EffectiveMaxManualRpm);
            }
            else
            {
                _lblBiosTable.Text = "BIOS Fan Table: Click 'Probe BIOS' as Admin to read";
            }

            _lblBiosDiag.Text = _fanController.LastStatus;
            string note = _fanController.ManualVerifyNote ?? "";
            if (note.StartsWith("Verified:"))
                _lblBiosDiag.ForeColor = SwissTheme.GreenText;
            else if (note.StartsWith("Target "))
                _lblBiosDiag.ForeColor = SwissTheme.AmberText;
            else
                _lblBiosDiag.ForeColor = SwissTheme.InkMuted;
        }

        private void ApplySavedHardwarePreferences()
        {
            string msg;
            if (_config.DisableCpuTurboBoost)
            {
                _powerSafety.SetCpuTurboBoostDisabled(true, out msg);
            }
            // Applies saved cap (also rescues any stuck 65% cap left by an older build back to 85%)
            if (_config.CpuMaxStatePercent < 100)
            {
                _powerSafety.SetCpuMaxState(_config.CpuMaxStatePercent, out msg);
            }
            if (_config.GpuClockCapMhz > 0 && _isAdmin)
            {
                _powerSafety.SetGpuClockCap(_config.GpuClockCapMhz, out msg);
            }
            if (_config.DesiredFanMode != FanControlMode.BiosAuto && _fanController.IsWmiAvailable)
            {
                _fanController.SetMode(_config.DesiredFanMode, _config.CustomFan1LevelHundredsRpm, _config.CustomFan2LevelHundredsRpm, out msg);
                UpdateBiosDiagLabels();
            }
        }

        private void EnsureTrayInitialized()
        {
            if (_trayIcon != null) return;
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Open Dashboard", null, delegate { RestoreFromTray(); });
            menu.Items.Add("Bearing Saver Mode", null, delegate { OnActivateBearingSaver(); });
            menu.Items.Add("Restore Stock Defaults", null, delegate { OnRestoreStock(); });
            menu.Items.Add("Snooze Alerts (15m)", null, delegate { SnoozeForMinutes(15); });
            menu.Items.Add("Send Feedback...", null, delegate { RestoreFromTray(); OpenFeedbackDialog(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit ThermalGuard", null, delegate { ExitApplication(); });

            _trayIcon = new NotifyIcon();
            _currentTrayIcon = TrayIconHelper.CreateBaseCpuIcon(null);
            _trayIcon.Icon = _currentTrayIcon;
            _trayIcon.Text = "ThermalGuard";
            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.Visible = false;
            _trayIcon.MouseClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) RestoreFromTray();
            };
            _trayIcon.MouseDoubleClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) RestoreFromTray();
            };
        }

        // ============================================================
        // ULTRA-LIGHTWEIGHT ADAPTIVE POLLING LOOP
        // ============================================================
        private void AdjustPollInterval()
        {
            if (_pollTimer == null) return;
            bool hidden = !Visible || WindowState == FormWindowState.Minimized;
            bool hot = _lastSnapshot != null && _lastSnapshot.OverallSeverity >= ThermalSeverity.Elevated;
            bool paused = _fanController != null && _fanController.IsPauseActive;

            int desired;
            if (hot) desired = Math.Min(1500, _config.PollIntervalMs);
            else if (paused) desired = Math.Min(2000, _config.PollIntervalMs);
            else if (hidden) desired = Math.Max(5000, _config.PollIntervalMs);
            else desired = _config.PollIntervalMs;

            if (_pollTimer.Interval != desired) _pollTimer.Interval = desired;
        }

        private void TriggerAsyncPoll(bool forceAll)
        {
            if (Interlocked.CompareExchange(ref _pollInFlight, 1, 0) != 0) return;

            bool isVisible = Visible && WindowState != FormWindowState.Minimized;
            bool onDash = isVisible && _activeTab == 0;
            bool onFanTab = isVisible && _activeTab == 1;
            bool onProcs = isVisible && _activeTab == 2;
            bool scanDue = forceAll || _forceNextProcessScan ||
                           (onProcs && (DateTime.UtcNow - _lastProcessScanUtc).TotalSeconds >= 2.5) ||
                           (onDash && (DateTime.UtcNow - _lastProcessScanUtc).TotalSeconds >= 6.0);
            bool refreshGpuCounters = onProcs || forceAll;
            bool forceFan = _forceNextFanPoll || forceAll ||
                            ((onDash || onFanTab) && (DateTime.UtcNow - _lastFanPollUtc).TotalSeconds >= 2.8);
            _forceNextProcessScan = false;
            _forceNextFanPoll = false;
            if (scanDue) _lastProcessScanUtc = DateTime.UtcNow;
            if (forceFan) _lastFanPollUtc = DateTime.UtcNow;

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    ProtectionTickResult result = _engine.Tick(scanDue, refreshGpuCounters, forceFan, onProcs);
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke((Action)delegate { ApplyTickToUI(result, isVisible); });
                    }
                }
                catch (Exception ex)
                {
                    ThermalLogger.Error("Poll error: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _pollInFlight, 0);
                }
            });
        }

        private void ApplyTickToUI(ProtectionTickResult result, bool isVisible)
        {
            TelemetrySnapshot s = result.Telemetry;
            _lastSnapshot = s;
            if (result.TopCulprits != null && result.TopCulprits.Count > 0)
            {
                _lastCulprits = result.TopCulprits;
            }

            // Always update tray icon (cached so GDI handle is recreated ONLY on integer temp/severity change!)
            UpdateTrayIcon(s);
            AdjustPollInterval();

            // Always store chart history even when minimized (cheap struct append, no repaint)
            _chartCpu.AddSample(s.Timestamp, s.CpuTempC);
            if (s.Gpu != null && s.Gpu.Available)
                _chartGpu.AddSample(s.Timestamp, s.Gpu.TemperatureC);
            if (s.Fan != null && s.Fan.WmiSupported && s.Fan.ReadSucceeded &&
                s.Fan.ReadTimestampUtc != DateTime.MinValue && s.Fan.ReadTimestampUtc != _lastFanChartSampleUtc)
            {
                _lastFanChartSampleUtc = s.Fan.ReadTimestampUtc;
                _chartFans.AddSample(s.Fan.ReadTimestampUtc, s.Fan.Fan1Rpm, s.Fan.Fan2Rpm);
            }

            // Skip all UI painting work if minimized/hidden!
            if (isVisible)
            {
                UpdateStatusPill(s);

                if (_activeTab == 0)
                {
                    UpdateDashboardCards(s);
                    if (_lastCulprits != null && _lastCulprits.Count > 0) _dashProcesses.SetRows(_lastCulprits);
                }
                else if (_activeTab == 1)
                {
                    UpdateFanSafetyMonitor(s);
                    UpdatePauseUiState();
                    UpdateHealthLabels(s);
                    UpdateBiosDiagLabels();
                }
                else if (_activeTab == 2 && _lastCulprits != null && _lastCulprits.Count > 0)
                {
                    _fullProcesses.SetRows(_lastCulprits);
                }
                else if (_activeTab == 3)
                {
                    UpdateSnoozeText();
                }
            }

            bool pauseNow = s.Fan != null && s.Fan.IsPauseActive;
            if (_lastPauseWasActive && !pauseNow && s.Fan != null && !string.IsNullOrEmpty(s.Fan.StatusText))
            {
                SetStatusLog(s.Fan.StatusText);
            }
            _lastPauseWasActive = pauseNow;

            if (!string.IsNullOrEmpty(result.SafetyActionTaken))
            {
                SetStatusLog(result.SafetyActionTaken);
            }

            // Fire notification ONLY on confirmed real thermal throttling / critical heat
            if (result.ShouldNotifyThrottle)
            {
                FireThrottlingNotification(s, _lastCulprits);
            }

            if (result.ShouldOfferEmergencySleep && !_sleepDialogOpen)
            {
                _sleepDialogOpen = true;
                try
                {
                    using (EmergencySleepForm dlg = new EmergencySleepForm(s.CpuTempC, s.Gpu != null ? s.Gpu.TemperatureC : 0))
                    {
                        dlg.ShowDialog(this);
                    }
                }
                finally
                {
                    _sleepDialogOpen = false;
                }
            }
        }

        private void UpdateStatusPill(TelemetrySnapshot s)
        {
            if (_engine.IsSnoozed)
            {
                int mins = Math.Max(1, (int)Math.Ceiling((_engine.SnoozedUntilUtc - DateTime.UtcNow).TotalMinutes));
                _statusPillText = "Snoozed · " + mins + "m";
                _statusPillColor = SwissTheme.InkLight;
            }
            else if (s.OverallSeverity == ThermalSeverity.Critical)
            {
                _statusPillText = "Critical Heat";
                _statusPillColor = SwissTheme.Red;
            }
            else if (s.OverallSeverity == ThermalSeverity.Throttling)
            {
                _statusPillText = "Thermal Throttling";
                _statusPillColor = SwissTheme.Red;
            }
            else if (s.OverallSeverity == ThermalSeverity.Elevated)
            {
                _statusPillText = s.RapidTempSpike ? "Temp Spike" : "Elevated";
                _statusPillColor = SwissTheme.Amber;
            }
            else if (s.Fan != null && s.Fan.IsPauseActive)
            {
                _statusPillText = "Fan Pause · " + HpBiosFanController.FormatPauseRemaining(s.Fan.PauseRemainingSeconds, s.Fan.IsPauseIndefinite);
                _statusPillColor = SwissTheme.Amber;
            }
            else if (HasFanState(s, FanHealthState.PossibleStall))
            {
                _statusPillText = "Fan Stall Warning";
                _statusPillColor = SwissTheme.Red;
            }
            else if (HasAnyFanBearingWarning(s))
            {
                _statusPillText = "Fan Bearing Warn";
                _statusPillColor = SwissTheme.Amber;
            }
            else if (s.CpuHasPowerOrOsLimit)
            {
                _statusPillText = "Cool · " + s.CpuLimitNote;
                _statusPillColor = SwissTheme.Green;
            }
            else
            {
                _statusPillText = "Cool & Protected";
                _statusPillColor = SwissTheme.Green;
            }
            _statusPillPanel.Invalidate();
        }

        private void UpdateDashboardCards(TelemetrySnapshot s)
        {
            // Processor Card
            Color cpuAccent = SwissTheme.TempAccent(s.CpuTempC, _config.CpuAlertTempC, _config.CpuCriticalTempC);
            string cpuTempStr = s.CpuTempC > 0 ? s.CpuTempC.ToString("0.0") : "--";
            double ghz = s.CpuClockMhz > 0 ? s.CpuClockMhz / 1000.0 : 0;

            _cardCpu.PillText = s.CpuIsThrottling ? "Throttling" : (s.CpuHasPowerOrOsLimit ? "Capped" : "Protected");
            _cardCpu.PillColor = s.CpuIsThrottling ? SwissTheme.Red : SwissTheme.SlatePill;
            _cardCpu.SetMetric(0, SwissIconKind.Thermometer, cpuTempStr, "°C", "TEMP", SwissTheme.Ink);
            _cardCpu.SetMetric(1, SwissIconKind.Pulse, s.CpuUtilizationPercent.ToString("0"), "%", "LOAD", SwissTheme.Ink);
            _cardCpu.SetMetric(2, SwissIconKind.Clock, ghz > 0 ? ghz.ToString("0.00") : "--", "GHz", "CLOCK", SwissTheme.Ink);
            _cardCpu.SetMetric(3, SwissIconKind.Shield, _powerSafety.CurrentCpuMaxStateAc.ToString(), "%",
                _powerSafety.CurrentBoostModeAc == 0 ? "CAP · NO TURBO" : "MAX CAP",
                s.CpuIsThrottling ? SwissTheme.RedText : SwissTheme.Ink);
            _cardCpu.Invalidate();

            // Graphics & Cooling Card
            bool hasGpu = s.Gpu != null && s.Gpu.Available;
            string gpuTempStr = hasGpu ? s.Gpu.TemperatureC.ToString("0") : "--";
            Color gpuAccent = hasGpu
                ? SwissTheme.TempAccent(s.Gpu.TemperatureC, _config.GpuAlertTempC, _config.GpuCriticalTempC)
                : SwissTheme.InkLight;

            string fanVal = "--";
            string fanUnit = "RPM";
            string fanLbl = "FAN 1 / 2";
            Color fanColor = SwissTheme.Ink;
            bool fanWmi = s.Fan != null && s.Fan.WmiSupported;
            bool fanOk = fanWmi && s.Fan.ReadSucceeded;
            bool fanStall = HasFanState(s, FanHealthState.PossibleStall);
            bool fanWarn = (s.Fan != null) &&
                ((s.Fan.Fan1Health != null && s.Fan.Fan1Health.IsWarning) ||
                 (s.Fan.Fan2Health != null && s.Fan.Fan2Health.IsWarning));
            bool fanCrit = (s.Fan != null) &&
                ((s.Fan.Fan1Health != null && s.Fan.Fan1Health.IsCritical) ||
                 (s.Fan.Fan2Health != null && s.Fan.Fan2Health.IsCritical));

            if (fanWmi)
            {
                if (fanOk && (s.Fan.Fan1Rpm >= 0 || s.Fan.Fan2Rpm >= 0))
                {
                    if (s.Fan.Fan2Rpm >= 0)
                    {
                        fanVal = (s.Fan.Fan1Rpm >= 0 ? s.Fan.Fan1Rpm.ToString() : "--") + " / " + s.Fan.Fan2Rpm;
                        fanUnit = "";
                        fanLbl = "FAN 1 / 2 RPM";
                    }
                    else
                    {
                        fanVal = s.Fan.Fan1Rpm.ToString();
                        fanUnit = "RPM";
                        fanLbl = "FAN 1 (CPU)";
                    }
                    fanColor = fanCrit ? SwissTheme.RedText : (fanWarn ? SwissTheme.AmberText : SwissTheme.Ink);
                }
                else
                {
                    fanVal = "--";
                    fanUnit = "RPM";
                    fanLbl = "FAN 1 / 2";
                }
            }
            else
            {
                fanVal = "Admin";
                fanUnit = "";
                fanLbl = "FAN CTRL";
                fanColor = SwissTheme.InkLight;
            }

            string batVal = (s.Health != null && s.Health.BatteryPercent >= 0) ? s.Health.BatteryPercent.ToString() : "--";
            string batLbl = (s.Health != null && s.Health.IsPluggedIn)
                ? (s.Health.BatteryHeatWarning ? "AC · HOT" : "AC · PLUGGED")
                : "BATTERY";

            FanControlMode activeFanMode = s.Fan != null ? s.Fan.ActiveMode : _config.DesiredFanMode;
            bool isPaused = s.Fan != null && s.Fan.IsPauseActive;
            _cardGpuFan.PillText = fanStall ? "Stall!" : (isPaused ? "Paused" : FormatFanPill(activeFanMode));
            _cardGpuFan.PillColor = (fanStall || activeFanMode == FanControlMode.EmergencyFailsafe)
                ? SwissTheme.Red
                : ((fanWarn || isPaused) ? SwissTheme.Amber : SwissTheme.SlatePill);
            _cardGpuFan.SetMetric(0, SwissIconKind.Thermometer, gpuTempStr, "°C", "GPU TEMP", SwissTheme.Ink);
            _cardGpuFan.SetMetric(1, SwissIconKind.Bolt, hasGpu ? s.Gpu.PowerDrawWatts.ToString("0.0") : "--", "W", "GPU DRAW", SwissTheme.Ink);
            _cardGpuFan.SetMetric(2, SwissIconKind.Fan, fanVal, fanUnit, fanLbl, fanColor);
            _cardGpuFan.SetMetric(3, SwissIconKind.Battery, batVal, "%", batLbl,
                (s.Health != null && s.Health.BatteryHeatWarning) ? SwissTheme.AmberText : SwissTheme.Ink);
            _cardGpuFan.Invalidate();

            // Dual-Fan Live RPM Card
            _chartFans.WmiSupported = fanWmi;
            _chartFans.ReadSucceeded = fanOk;
            _chartFans.Fan1Health = s.Fan != null ? s.Fan.Fan1Health : new FanUnitHealth(1);
            _chartFans.Fan2Health = s.Fan != null ? s.Fan.Fan2Health : new FanUnitHealth(2);
            _chartFans.PillText = fanStall ? "Stall!" : (isPaused ? "Paused" : FormatFanPill(activeFanMode));
            _chartFans.PillColor = (fanStall || activeFanMode == FanControlMode.EmergencyFailsafe)
                ? SwissTheme.Red
                : ((fanWarn || isPaused) ? SwissTheme.Amber : SwissTheme.SlatePill);
            _chartFans.Subtitle = BuildDualFanSubtitle(s);
            _chartFans.Invalidate();

            // Chart KPIs & accents
            _chartCpu.KpiValue = cpuTempStr + "°";
            _chartCpu.KpiAccent = cpuAccent;
            _chartCpu.Subtitle = s.CpuTempRateCPerMin >= 3.0
                ? string.Format("ACPI TZ01 · +{0:0.0}°/min", s.CpuTempRateCPerMin)
                : "ACPI TZ01 · Live curve";

            _chartGpu.KpiValue = gpuTempStr + "°";
            _chartGpu.KpiAccent = gpuAccent;
            _chartGpu.Subtitle = hasGpu
                ? string.Format("{0} · {1}% load · {2} MHz", ShortenGpu(s.Gpu.Name), s.Gpu.GpuUtilizationPercent, s.Gpu.GraphicsClockMhz)
                : "NVIDIA GPU unavailable";
        }

        private void UpdateFanSafetyMonitor(TelemetrySnapshot s)
        {
            if (_fanUnitStrip == null || s == null || s.Fan == null) return;
            _fanUnitStrip.WmiSupported = s.Fan.WmiSupported;
            _fanUnitStrip.ScaleMaxRpm = s.Fan.TableMaxRpm >= 4000 ? s.Fan.TableMaxRpm : 5000;
            _fanUnitStrip.Fan1Health = s.Fan.Fan1Health ?? new FanUnitHealth(1);
            _fanUnitStrip.Fan2Health = s.Fan.Fan2Health ?? new FanUnitHealth(2);
            _fanUnitStrip.Invalidate();
        }

        private string BuildDualFanSubtitle(TelemetrySnapshot s)
        {
            if (s == null || s.Fan == null || !s.Fan.WmiSupported)
                return "Admin required for HP BIOS RPM";
            if (!s.Fan.ReadSucceeded)
                return "HP BIOS · Awaiting reading...";

            FanUnitHealth f1 = s.Fan.Fan1Health;
            FanUnitHealth f2 = s.Fan.Fan2Health;
            if (s.Fan.IsPauseActive)
            {
                string who = s.Fan.PausedFanMask == 3 ? "Both fans" : (s.Fan.PausedFanMask == 1 ? "Fan 1" : "Fan 2");
                if (s.Fan.IsPauseIndefinite)
                    return string.Format("Quiet Pause: {0} off · Indefinite", who);
                return string.Format("Quiet Pause: {0} off · {1} left", who, HpBiosFanController.FormatPauseRemaining(s.Fan.PauseRemainingSeconds, false));
            }
            if (f1 != null && f1.State == FanHealthState.PossibleStall)
                return "Fan 1 reports 0 RPM under load/heat";
            if (f2 != null && f2.State == FanHealthState.PossibleStall)
                return "Fan 2 reports 0 RPM under load/heat";
            if (f1 != null && f1.State == FanHealthState.UnsteadyRpm)
                return "Fan 1 RPM unsteady (check bearing)";
            if (f2 != null && f2.State == FanHealthState.UnsteadyRpm)
                return "Fan 2 RPM unsteady (check bearing)";
            if (FanHealthTracker.ShouldNotifyImbalance(s.Fan))
                return string.Format("Large split · Δ {0} RPM", s.Fan.RpmDelta);
            if (_config.BadBearingFanIndex == 1)
                return s.Fan.RpmDelta >= 0 ? string.Format("Watching Fan 1 bearing · Δ {0} RPM", s.Fan.RpmDelta) : "Watching Fan 1 bearing";
            if (_config.BadBearingFanIndex == 2)
                return s.Fan.RpmDelta >= 0 ? string.Format("Watching Fan 2 bearing · Δ {0} RPM", s.Fan.RpmDelta) : "Watching Fan 2 bearing";
            return s.Fan.RpmDelta >= 0
                ? string.Format("Read-only · Δ {0} RPM", s.Fan.RpmDelta)
                : "HP BIOS · Read-only";
        }

        private static bool HasFanState(TelemetrySnapshot s, FanHealthState state)
        {
            if (s == null || s.Fan == null) return false;
            return (s.Fan.Fan1Health != null && s.Fan.Fan1Health.State == state) ||
                   (s.Fan.Fan2Health != null && s.Fan.Fan2Health.State == state);
        }

        private static bool HasAnyFanBearingWarning(TelemetrySnapshot s)
        {
            if (s == null || s.Fan == null) return false;
            FanUnitHealth f1 = s.Fan.Fan1Health;
            FanUnitHealth f2 = s.Fan.Fan2Health;
            if (f1 != null && (f1.State == FanHealthState.UnsteadyRpm || (f1.IsFlaggedBearingFan && f1.IsWarning)))
                return true;
            if (f2 != null && (f2.State == FanHealthState.UnsteadyRpm || (f2.IsFlaggedBearingFan && f2.IsWarning)))
                return true;
            return false;
        }

        private void UpdateHealthLabels(TelemetrySnapshot s)
        {
            if (s.Health == null) return;
            _lblHealthBattery.Text = "Battery: " + s.Health.BatterySummary;
            _lblHealthBattery.ForeColor = s.Health.BatteryHeatWarning ? SwissTheme.AmberText : SwissTheme.Ink;
            _lblHealthDisk.Text = "Storage: " + s.Health.DiskHealthSummary;
            _lblHealthDisk.ForeColor = s.Health.DiskWarning ? SwissTheme.RedText : SwissTheme.InkMuted;
        }

        private static string FormatFanPill(FanControlMode mode)
        {
            switch (mode)
            {
                case FanControlMode.QuietProfile: return "Quiet";
                case FanControlMode.MinimumBearingSaver: return "Min Fan";
                case FanControlMode.CustomLowRpm: return "Custom";
                case FanControlMode.EmergencyFailsafe: return "Failsafe";
                default: return "Auto";
            }
        }

        private void UpdateTrayIcon(TelemetrySnapshot s)
        {
            if (_trayIcon == null) return;
            int cpuRounded = (int)Math.Round(s.CpuTempC);
            int gpuRounded = (s.Gpu != null && s.Gpu.Available) ? (int)Math.Round(s.Gpu.TemperatureC) : 0;
            bool lightBg = TrayIconHelper.IsTaskbarLightTheme();
            Color nextColor = TrayIconHelper.ResolveThermalColor(cpuRounded, gpuRounded, s.OverallSeverity, lightBg);
            if (nextColor != _lastTrayColor)
            {
                _lastTrayColor = nextColor;
                Icon nextIcon = TrayIconHelper.CreateTemperatureIcon(cpuRounded, gpuRounded, s.OverallSeverity);
                Icon old = _currentTrayIcon;
                _currentTrayIcon = nextIcon;
                _trayIcon.Icon = nextIcon;
                if (old != null) old.Dispose();
            }

            double gpuT = (s.Gpu != null && s.Gpu.Available) ? s.Gpu.TemperatureC : 0;
            string tip;
            if (s.Fan != null && s.Fan.WmiSupported && s.Fan.ReadSucceeded && s.Fan.Fan1Rpm >= 0 && s.Fan.Fan2Rpm >= 0)
            {
                string f1Tag = (s.Fan.Fan1Health != null && s.Fan.Fan1Health.State == FanHealthState.PossibleStall) ? "!"
                    : ((s.Fan.IsPauseActive && (s.Fan.PausedFanMask & 1) != 0) ? "P" : "");
                string f2Tag = (s.Fan.Fan2Health != null && s.Fan.Fan2Health.State == FanHealthState.PossibleStall) ? "!"
                    : ((s.Fan.IsPauseActive && (s.Fan.PausedFanMask & 2) != 0) ? "P" : "");
                tip = string.Format("TG · {0:0}°/{1:0}°C · F1:{2}{3} F2:{4}{5} RPM",
                    s.CpuTempC, gpuT, s.Fan.Fan1Rpm, f1Tag, s.Fan.Fan2Rpm, f2Tag);
            }
            else if (s.Fan != null && s.Fan.WmiSupported && s.Fan.ReadSucceeded && s.Fan.Fan1Rpm >= 0)
            {
                tip = string.Format("ThermalGuard · {0:0}°/{1:0}°C · F1:{2} RPM", s.CpuTempC, gpuT, s.Fan.Fan1Rpm);
            }
            else
            {
                tip = string.Format("ThermalGuard · CPU {0:0}°C · GPU {1:0}°C", s.CpuTempC, gpuT);
            }
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            if (_trayIcon.Text != tip) _trayIcon.Text = tip;
        }

        private void UpdateSnoozeText()
        {
            if (_engine.IsSnoozed)
            {
                int mins = Math.Max(1, (int)Math.Ceiling((_engine.SnoozedUntilUtc - DateTime.UtcNow).TotalMinutes));
                _lblSnoozeState.Text = "Alerts snoozed (" + mins + " min remaining)";
                _lblSnoozeState.ForeColor = SwissTheme.AmberText;
            }
            else
            {
                _lblSnoozeState.Text = "Alerts active · 2-tick debounce · 5°C hysteresis";
                _lblSnoozeState.ForeColor = SwissTheme.InkMuted;
            }
        }

        // ============================================================
        // NOTIFICATIONS & ACTIONS
        // ============================================================
        private void FireThrottlingNotification(TelemetrySnapshot s, List<ProcessCulprit> culprits)
        {
            if (_config.EnableSoundAlert)
            {
                try { SystemSounds.Exclamation.Play(); } catch { }
            }
            if (_config.EnablePopupAlert && _alertForm != null && !_alertForm.IsDisposed)
            {
                _alertForm.ShowAlert(s, culprits);
            }
            if (_trayIcon != null)
            {
                string topApp = (culprits != null && culprits.Count > 0)
                    ? string.Format("Top process: {0} (CPU {1:0.0}%, GPU {2:0.0}%)",
                        culprits[0].Name, culprits[0].CpuPercent, culprits[0].GpuPercent)
                    : "Open ThermalGuard to inspect active apps.";
                _trayIcon.ShowBalloonTip(5000, "ThermalGuard · " + s.AlertHeadline, topApp, ToolTipIcon.Warning);
            }
        }

        private void TriggerTestAlert()
        {
            TelemetrySnapshot fake = _lastSnapshot ?? new TelemetrySnapshot();
            TelemetrySnapshot preview = new TelemetrySnapshot();
            preview.CpuTempC = fake.CpuTempC > 0 ? fake.CpuTempC : 84.0;
            preview.CpuUtilizationPercent = fake.CpuUtilizationPercent;
            preview.CpuClockMhz = fake.CpuClockMhz;
            preview.Gpu = fake.Gpu;
            preview.Fan = fake.Fan;
            preview.OverallSeverity = ThermalSeverity.Throttling;
            preview.AlertHeadline = "Test Alert — Notification Preview";

            FireThrottlingNotification(preview, _lastCulprits);
            SetStatusLog("Displayed alert preview.");
        }

        private void SnoozeForMinutes(int mins)
        {
            _engine.SnoozeAlerts(TimeSpan.FromMinutes(mins));
            UpdateSnoozeText();
            if (_lastSnapshot != null) UpdateStatusPill(_lastSnapshot);
            SetStatusLog("Thermal alerts snoozed for " + mins + " minutes.");
        }

        private void HandleProcessAction(object sender, ProcessActionEventArgs e)
        {
            string msg;
            if (e.Action == "kill")
            {
                _culprits.KillProcess(e.Pid, false, out msg);
                SetStatusLog(msg);
            }
            else if (e.Action == "throttle")
            {
                _culprits.SoftThrottleProcess(e.Pid, out msg);
                SetStatusLog(msg);
            }
            else if (e.Action == "restore")
            {
                _culprits.RestoreProcessPriority(e.Pid, out msg);
                SetStatusLog(msg);
            }
            _forceNextProcessScan = true;
            TriggerAsyncPoll(false);
        }

        private void ActOnSelectedTableProcess(string action)
        {
            int pid = _fullProcesses.SelectedPid;
            string name = _fullProcesses.SelectedName;
            if (pid <= 0 || string.IsNullOrEmpty(name))
            {
                SetStatusLog("Select a process row first.");
                return;
            }
            string msg;
            if (action == "killall")
            {
                DialogResult dr = MessageBox.Show(
                    "Close all running processes named '" + name + "'?",
                    "ThermalGuard",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (dr == DialogResult.Yes)
                {
                    _culprits.KillProcess(pid, true, out msg);
                    SetStatusLog(msg);
                }
            }
            else if (action == "restore")
            {
                _culprits.RestoreProcessPriority(pid, out msg);
                SetStatusLog(msg);
            }
            _forceNextProcessScan = true;
            TriggerAsyncPoll(false);
        }

        private void SelectFanMode(int idx)
        {
            if (idx < 0 || idx > 3) return;
            for (int i = 0; i < _fanTiles.Length; i++)
                _fanTiles[i].Selected = (i == idx);
            _config.DesiredFanMode = (FanControlMode)idx;
            OnFanControlChanged();
        }

        private void OnActivateBearingSaver()
        {
            string summary = _powerSafety.ApplyBearingSaverPreset(_config);
            SyncControlsFromConfig();
            _forceNextFanPoll = true;
            TriggerAsyncPoll(false);
            SetStatusLog(summary);
        }

        private void OnRestoreStock()
        {
            string summary = _powerSafety.RestoreStockDefaults(_config);
            SyncControlsFromConfig();
            _forceNextFanPoll = true;
            TriggerAsyncPoll(false);
            SetStatusLog(summary);
        }

        private void OnProbeBios()
        {
            SetStatusLog("Probing " + _fanController.BackendName + "...");
            ThreadPool.QueueUserWorkItem(delegate
            {
                string diag = _fanController.RunDiagnosticProbe();
                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke((Action)delegate
                    {
                        UpdateBiosDiagLabels();
                        _lblBiosDiag.Text = diag;
                        SetStatusLog("Hardware probe complete (" + _fanController.VendorDisplayName + ").");
                    });
                }
            });
        }

        private void OnExportHardwareProbe()
        {
            SetStatusLog("Collecting hardware probe report...");
            ThreadPool.QueueUserWorkItem(delegate
            {
                string probe = _fanController.RunDiagnosticProbe();
                string gpuInfo = (_nvml != null && _nvml.IsAvailable) ? _nvml.GpuName : "Not detected / non-NVIDIA";
                string full = "ThermalGuard " + AppVersion.Tag + " Hardware Probe" + Environment.NewLine +
                              "Admin: " + _isAdmin + Environment.NewLine +
                              "GPU: " + gpuInfo + Environment.NewLine +
                              probe;
                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke((Action)delegate
                    {
                        try
                        {
                            Clipboard.SetText(full);
                            SetStatusLog("Hardware probe copied to clipboard — paste it into a GitHub hardware issue!");
                        }
                        catch (Exception ex)
                        {
                            SetStatusLog("Could not copy probe: " + ex.Message);
                        }
                    });
                }
            });
        }

        private void OnCheckForUpdates(SwissButton btn)
        {
            btn.Enabled = false;
            btn.Text = "Checking...";
            SetStatusLog("Checking GitHub releases for updates...");
            UpdateChecker.CheckAsync(delegate(UpdateCheckResult res)
            {
                try
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke((Action)delegate
                        {
                            btn.Enabled = true;
                            btn.Text = "Check Updates";
                            if (!res.Succeeded)
                            {
                                SetStatusLog("Update check: " + res.ErrorMessage);
                                return;
                            }
                            if (res.UpdateAvailable)
                            {
                                DialogResult dr = MessageBox.Show(
                                    string.Format("A new version of ThermalGuard is available!\n\nCurrent: v{0}\nLatest: v{1}\n\nOpen the GitHub release page?",
                                        res.CurrentVersion, res.LatestVersion),
                                    "ThermalGuard Update Available",
                                    MessageBoxButtons.YesNo,
                                    MessageBoxIcon.Information);
                                if (dr == DialogResult.Yes)
                                {
                                    try { Process.Start(new ProcessStartInfo(res.ReleaseUrl) { UseShellExecute = true }); }
                                    catch { }
                                }
                                SetStatusLog("Update available: v" + res.LatestVersion);
                            }
                            else
                            {
                                SetStatusLog("ThermalGuard v" + res.CurrentVersion + " is up to date.");
                            }
                        });
                    }
                }
                catch { }
            });
        }

        private void OnFanControlChanged()
        {
            if (_suppressControlEvents) return;
            _config.CustomFan1LevelHundredsRpm = _trkFan1.Value;
            _config.CustomFan2LevelHundredsRpm = _trkFan2.Value;
            _config.CustomFanLevelHundredsRpm = (_trkFan1.Value + _trkFan2.Value) / 2;
            _config.Save();

            string msg;
            _fanController.SetMode(_config.DesiredFanMode, _config.CustomFan1LevelHundredsRpm, _config.CustomFan2LevelHundredsRpm, out msg);
            UpdatePauseUiState();
            UpdateBiosDiagLabels();
            if (_btnHeaderBearing != null) _btnHeaderBearing.IsActiveGreen = IsBearingSaverConfigured();
            _forceNextFanPoll = true;
            TriggerAsyncPoll(false);
            SetStatusLog(msg);
        }

        private void OnToggleTimedFanPause()
        {
            string msg;
            if (_fanController.IsPauseActive)
            {
                _fanController.CancelTimedFanOff(out msg);
                _lastPauseWasActive = false;
                UpdatePauseUiState();
                UpdateBiosDiagLabels();
                AdjustPollInterval();
                _forceNextFanPoll = true;
                TriggerAsyncPoll(false);
                SetStatusLog(msg);
                return;
            }

            int targetIdx = _cmbPauseTarget.SelectedIndex;
            bool offF1 = (targetIdx == 0 || targetIdx == 2);
            bool offF2 = (targetIdx == 1 || targetIdx == 2);
            int durSec = GetSelectedPauseDurationSeconds();

            double cpuT = _lastSnapshot != null ? _lastSnapshot.CpuTempC : 0;
            double gpuT = (_lastSnapshot != null && _lastSnapshot.Gpu != null && _lastSnapshot.Gpu.Available) ? _lastSnapshot.Gpu.TemperatureC : 0;
            double cpuLim = Math.Min(72.0, _config.CpuAlertTempC - 10.0);
            double gpuLim = Math.Min(66.0, _config.GpuAlertTempC - 10.0);

            _config.CustomFan1LevelHundredsRpm = _trkFan1.Value;
            _config.CustomFan2LevelHundredsRpm = _trkFan2.Value;
            _config.FanOffDurationSeconds = durSec;
            _config.Save();

            bool ok = _fanController.StartTimedFanOff(offF1, offF2, durSec, cpuT, gpuT, cpuLim, gpuLim, out msg);
            if (ok) _lastPauseWasActive = true;
            UpdatePauseUiState();
            UpdateBiosDiagLabels();
            AdjustPollInterval();
            _forceNextFanPoll = true;
            TriggerAsyncPoll(false);
            SetStatusLog(msg);
        }

        private void OnTurboToggleChanged()
        {
            if (_suppressControlEvents) return;
            _config.DisableCpuTurboBoost = _chkDisableTurbo.Checked;
            _config.Save();
            string msg;
            _powerSafety.SetCpuTurboBoostDisabled(_config.DisableCpuTurboBoost, out msg);
            if (_btnHeaderBearing != null) _btnHeaderBearing.IsActiveGreen = IsBearingSaverConfigured();
            SetStatusLog(msg);
        }

        private void OnCpuMaxStateChanged()
        {
            if (_suppressControlEvents) return;
            _config.CpuMaxStatePercent = _trkCpuMaxState.Value;
            _config.Save();
            string msg;
            _powerSafety.SetCpuMaxState(_config.CpuMaxStatePercent, out msg);
            if (_btnHeaderBearing != null) _btnHeaderBearing.IsActiveGreen = IsBearingSaverConfigured();
            SetStatusLog(msg);
        }

        private void OnGpuClockCapChanged()
        {
            if (_suppressControlEvents) return;
            int[] caps = new int[] { 0, 1500, 1200, 1050, 900 };
            int idx = _cmbGpuClockCap.SelectedIndex;
            int mhz = (idx >= 0 && idx < caps.Length) ? caps[idx] : 0;
            _config.GpuClockCapMhz = mhz;
            _config.Save();
            string msg;
            _powerSafety.SetGpuClockCap(mhz, out msg);
            SetStatusLog(msg);
        }

        private void OnBearingFanChanged()
        {
            if (_suppressControlEvents) return;
            int idx = _cmbBearingFan.SelectedIndex;
            if (idx < 0 || idx > 2) idx = 0;
            _config.BadBearingFanIndex = idx;
            _config.Save();

            if (_lastSnapshot != null && _lastSnapshot.Fan != null)
            {
                FanUnitHealth f1Health;
                FanUnitHealth f2Health;
                double gpuT = (_lastSnapshot.Gpu != null && _lastSnapshot.Gpu.Available) ? _lastSnapshot.Gpu.TemperatureC : 0;
                _telemetry.FanHealth.Update(_lastSnapshot.Fan, _lastSnapshot.CpuTempC, gpuT, _config.BadBearingFanIndex, out f1Health, out f2Health);
                _lastSnapshot.Fan.Fan1Health = f1Health;
                _lastSnapshot.Fan.Fan2Health = f2Health;
                UpdateStatusPill(_lastSnapshot);
                UpdateDashboardCards(_lastSnapshot);
                UpdateFanSafetyMonitor(_lastSnapshot);
            }

            string desc = idx == 1 ? "Fan 1 (CPU)" : (idx == 2 ? "Fan 2 (GPU)" : "both fans (unspecified)");
            SetStatusLog("Bearing watch updated: monitoring " + desc + " (read-only).");
        }

        private void SaveThresholds()
        {
            if (_suppressControlEvents) return;
            double cpuAlert = (double)_numCpuAlert.Value;
            double cpuCrit = Math.Max(cpuAlert + 3.0, (double)_numCpuCrit.Value);
            double gpuAlert = (double)_numGpuAlert.Value;
            double gpuCrit = Math.Max(gpuAlert + 3.0, (double)_numGpuCrit.Value);

            _config.CpuAlertTempC = cpuAlert;
            _config.CpuCriticalTempC = cpuCrit;
            _config.GpuAlertTempC = gpuAlert;
            _config.GpuCriticalTempC = gpuCrit;
            _config.Save();

            _chartCpu.AlertThreshold = cpuAlert;
            _chartGpu.AlertThreshold = gpuAlert;
            SetStatusLog(string.Format("Thresholds saved: CPU {0:0}° / {1:0}° · GPU {2:0}° / {3:0}°", cpuAlert, cpuCrit, gpuAlert, gpuCrit));
        }

        private void SavePollingAndCooldown()
        {
            if (_suppressControlEvents) return;
            int[] cdVals = new int[] { 60, 120, 300, 600, 900 };
            int cdIdx = _cmbCooldown.SelectedIndex;
            if (cdIdx >= 0 && cdIdx < cdVals.Length) _config.AlertCooldownSeconds = cdVals[cdIdx];

            int[] pollVals = new int[] { 3000, 5000, 2000, 1000 };
            int pIdx = _cmbPollMode.SelectedIndex;
            if (pIdx >= 0 && pIdx < pollVals.Length) _config.PollIntervalMs = pollVals[pIdx];

            _config.Save();
            AdjustPollInterval();
            SetStatusLog(string.Format("Saved: cooldown {0}m · polling {1}s", _config.AlertCooldownSeconds / 60, _config.PollIntervalMs / 1000));
        }

        private void SaveSafetyToggles()
        {
            if (_suppressControlEvents) return;
            _config.EnableAutoFailsafeFanRelease = _chkFailsafeFan.Checked;
            _config.EnableAutoCpuCapOnThrottle = _chkAutoCapThrottle.Checked;
            _config.EnableAutoGpuCoolOnThrottle = _chkAutoCapThrottle.Checked;
            _config.EnableEmergencySleepGuard = _chkEmergencySleep.Checked;
            _config.EnablePopupAlert = _chkPopupAlert.Checked;
            _config.EnableSoundAlert = _chkSoundAlert.Checked;
            _config.StartMinimizedToTray = _chkStartMinimized.Checked;
            _config.Save();
            SetStatusLog("Protection preferences saved.");
        }

        private void OpenFeedbackDialog()
        {
            string gpuInfo = (_nvml != null && _nvml.IsAvailable) ? _nvml.GpuName : "N/A";
            string temps = "";
            if (_lastSnapshot != null)
            {
                double gpuT = (_lastSnapshot.Gpu != null && _lastSnapshot.Gpu.Available) ? _lastSnapshot.Gpu.TemperatureC : 0;
                temps = string.Format(" | CPU {0:0.0}C / GPU {1:0}C", _lastSnapshot.CpuTempC, gpuT);
            }
            string sysInfo = string.Format("Model: {0} ({1}) | GPU: {2} | Admin: {3}{4}",
                _fanController.SystemModel, _fanController.BoardProduct, gpuInfo, _isAdmin, temps);
            using (FeedbackForm ff = new FeedbackForm(sysInfo))
            {
                ff.ShowDialog(this);
            }
        }

        private void OpenLogFile()
        {
            try
            {
                if (File.Exists(ThermalLogger.LogPath))
                    Process.Start("notepad.exe", "\"" + ThermalLogger.LogPath + "\"");
                else
                    SetStatusLog("Log file not created yet: " + ThermalLogger.LogPath);
            }
            catch (Exception ex) { SetStatusLog("Could not open log: " + ex.Message); }
        }

        private static bool HasScheduledStartupTask()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", "/Query /TN \"ThermalGuard\"");
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return false;
                    p.WaitForExit(3000);
                    return p.ExitCode == 0;
                }
            }
            catch { return false; }
        }

        private static bool HasLegacyRunKey()
        {
            try
            {
                using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    return rk != null && rk.GetValue("ThermalGuard") != null;
                }
            }
            catch { return false; }
        }

        private static bool RunSchtasks(string args, out string error)
        {
            error = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", args);
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) { error = "Failed to launch schtasks.exe"; return false; }
                    string stderr = p.StandardError.ReadToEnd();
                    p.WaitForExit(5000);
                    if (p.ExitCode != 0)
                    {
                        error = stderr.Trim();
                        return false;
                    }
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private void MigrateLegacyStartupToElevatedTask()
        {
            if (!_isAdmin) return;
            if (HasLegacyRunKey())
            {
                string err;
                string tr = "\\\"" + Application.ExecutablePath + "\\\" --tray";
                string args = "/Create /TN \"ThermalGuard\" /TR \"" + tr + "\" /SC ONLOGON /RL HIGHEST /F";
                if (RunSchtasks(args, out err))
                {
                    try
                    {
                        using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true))
                        {
                            if (rk != null) rk.DeleteValue("ThermalGuard", false);
                        }
                    }
                    catch { }
                    ThermalLogger.Info("Migrated Windows startup entry to elevated Scheduled Task (/RL HIGHEST).");
                }
            }
        }

        private static bool IsStartupEnabled()
        {
            return HasScheduledStartupTask() || HasLegacyRunKey();
        }

        private void SetStartupEnabled(bool enable)
        {
            try
            {
                if (enable)
                {
                    string err;
                    string tr = "\\\"" + Application.ExecutablePath + "\\\" --tray";
                    string args = "/Create /TN \"ThermalGuard\" /TR \"" + tr + "\" /SC ONLOGON /RL HIGHEST /F";
                    if (RunSchtasks(args, out err))
                    {
                        try
                        {
                            using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true))
                            {
                                if (rk != null) rk.DeleteValue("ThermalGuard", false);
                            }
                        }
                        catch { }
                        SetStatusLog("Added ThermalGuard to Windows startup with Admin privileges (minimized to tray).");
                    }
                    else
                    {
                        SetStatusLog("Elevated startup task failed (Admin required): " + err);
                    }
                }
                else
                {
                    string err;
                    RunSchtasks("/Delete /TN \"ThermalGuard\" /F", out err);
                    try
                    {
                        using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true))
                        {
                            if (rk != null) rk.DeleteValue("ThermalGuard", false);
                        }
                    }
                    catch { }
                    SetStatusLog("Removed ThermalGuard from Windows startup.");
                }
            }
            catch (Exception ex) { SetStatusLog("Startup error: " + ex.Message); }
        }

        private void RelaunchAsAdmin()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = Application.ExecutablePath;
                psi.Arguments = "--elevated";
                psi.Verb = "runas";
                psi.UseShellExecute = true;
                Process.Start(psi);
                ExitApplication();
            }
            catch { SetStatusLog("UAC cancelled — continuing in Standard mode."); }
        }

        private void RestoreFromTray()
        {
            if (_trayIcon != null) _trayIcon.Visible = false;
            if (!ShowInTaskbar) ShowInTaskbar = true;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            BringToFront();
            Activate();
            try { SetForegroundWindow(Handle); } catch { }
            AdjustPollInterval();
            TriggerAsyncPoll(false);
        }

        private void SetStatusLog(string text)
        {
            _lblFooterStatus.Text = "[" + DateTime.Now.ToString("HH:mm:ss") + "]  " + text;
        }

        private void OnMainFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_isClosingForExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                EnsureTrayInitialized();
                _trayIcon.Visible = true;
                // Do NOT toggle ShowInTaskbar after Hide() — WinForms RecreateHandle() flashes/re-opens the window!
                Hide();
                AdjustPollInterval();
                if (_lastSnapshot != null)
                    UpdateTrayIcon(_lastSnapshot);
                _trayIcon.ShowBalloonTip(2000, "ThermalGuard", "Running quietly in system tray.", ToolTipIcon.Info);
                return;
            }
            CleanupResources();
        }

        private void ExitApplication()
        {
            _isClosingForExit = true;
            CleanupResources();
            Application.Exit();
        }

        private void CleanupResources()
        {
            try { if (_pollTimer != null) { _pollTimer.Stop(); _pollTimer.Dispose(); } } catch { }
            try
            {
                if (_fanController != null && _fanController.IsWmiAvailable &&
                    (_fanController.IsPauseActive ||
                     _fanController.CurrentMode == FanControlMode.MinimumBearingSaver ||
                     _fanController.CurrentMode == FanControlMode.CustomLowRpm))
                {
                    string fm;
                    _fanController.SetMode(FanControlMode.BiosAuto, 0, out fm);
                }
            }
            catch { }

            try { if (_alertForm != null) _alertForm.Dispose(); } catch { }
            try { if (_telemetry != null) _telemetry.Dispose(); } catch { }
            try { if (_fanController != null) _fanController.Dispose(); } catch { }
            try { if (_nvml != null) _nvml.Dispose(); } catch { }
            try
            {
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                }
            }
            catch { }
            try { if (_currentTrayIcon != null) _currentTrayIcon.Dispose(); } catch { }
        }
    }
}
