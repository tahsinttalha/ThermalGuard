using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using ThermalGuard.Hardware;
using ThermalGuard.Monitoring;

namespace ThermalGuard.UI
{
    /// <summary>
    /// Minimal Swiss light emergency popup shown only on confirmed thermal throttling
    /// (or manual Test Alert preview). Non-focus-stealing, DPI-scaled, zero overlap.
    /// </summary>
    public class ThrottleAlertForm : Form
    {
        private readonly ProcessCulpritAnalyzer _analyzer;
        private readonly Action _onActivateBearingSaver;
        private readonly Action _onOpenDashboard;
        private readonly Action<int> _onSnoozeMinutes;
        private readonly float _scale;

        private Label _lblHeadline;
        private Label _lblMetrics;
        private Label _lblFeedback;
        private Panel _culpritsPanel;

        protected override bool ShowWithoutActivation { get { return true; } }

        public ThrottleAlertForm(
            ProcessCulpritAnalyzer analyzer,
            Action onActivateBearingSaver,
            Action onOpenDashboard,
            Action<int> onSnoozeMinutes)
        {
            _analyzer = analyzer;
            _onActivateBearingSaver = onActivateBearingSaver;
            _onOpenDashboard = onOpenDashboard;
            _onSnoozeMinutes = onSnoozeMinutes;
            _scale = SwissTheme.ComputeScale(this);

            InitializeUI();
        }

        private int S(int px) { return SwissTheme.S(_scale, px); }

        private void InitializeUI()
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = "ThermalGuard Alert";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            ShowInTaskbar = false;
            ClientSize = new Size(S(460), S(350));
            BackColor = SwissTheme.Surface;
            Paint += delegate(object s, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (Pen border = new Pen(SwissTheme.BorderStrong, 1f))
                {
                    e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
                }
                using (SolidBrush topBar = new SolidBrush(SwissTheme.Red))
                {
                    e.Graphics.FillRectangle(topBar, 0, 0, Width, Math.Max(3, S(3)));
                }
            };

            // Header strip
            Panel header = new Panel();
            header.Location = new Point(S(18), S(14));
            header.Size = new Size(ClientSize.Width - S(36), S(48));
            header.BackColor = SwissTheme.Surface;
            Controls.Add(header);

            SwissButton btnClose = new SwissButton("×", _scale);
            btnClose.Location = new Point(header.Width - S(26), S(2));
            btnClose.Size = new Size(S(26), S(24));
            btnClose.Click += delegate { Hide(); };
            header.Controls.Add(btnClose);

            _lblHeadline = new Label();
            _lblHeadline.Text = "Thermal Throttling Detected";
            _lblHeadline.ForeColor = SwissTheme.RedText;
            _lblHeadline.Font = SwissTheme.FontBold(10.2f);
            _lblHeadline.Location = new Point(0, 0);
            _lblHeadline.Size = new Size(header.Width - S(34), S(24));
            _lblHeadline.AutoEllipsis = true;
            header.Controls.Add(_lblHeadline);

            _lblMetrics = new Label();
            _lblMetrics.Text = "CPU --°C | GPU --°C";
            _lblMetrics.ForeColor = SwissTheme.InkMuted;
            _lblMetrics.Font = SwissTheme.FontRegular(8.0f);
            _lblMetrics.Location = new Point(0, S(26));
            _lblMetrics.Size = new Size(header.Width, S(18));
            header.Controls.Add(_lblMetrics);

            // Hairline divider
            Panel div = new Panel();
            div.Location = new Point(S(18), S(68));
            div.Size = new Size(ClientSize.Width - S(36), 1);
            div.BackColor = SwissTheme.Border;
            Controls.Add(div);

            Label lblSub = new Label();
            lblSub.Text = "TOP ACTIVE PROCESSES";
            lblSub.ForeColor = SwissTheme.InkLight;
            lblSub.Font = SwissTheme.FontSemi(6.9f);
            lblSub.Location = new Point(S(18), S(78));
            lblSub.Size = new Size(ClientSize.Width - S(36), S(16));
            Controls.Add(lblSub);

            // Culprits container
            _culpritsPanel = new Panel();
            _culpritsPanel.Location = new Point(S(18), S(98));
            _culpritsPanel.Size = new Size(ClientSize.Width - S(36), S(178));
            _culpritsPanel.BackColor = SwissTheme.Surface;
            _culpritsPanel.AutoScroll = true;
            Controls.Add(_culpritsPanel);

            // Feedback note
            _lblFeedback = new Label();
            _lblFeedback.Text = "Throttle pins an app to E-cores without closing unsaved work.";
            _lblFeedback.ForeColor = SwissTheme.InkMuted;
            _lblFeedback.Font = SwissTheme.FontRegular(7.4f);
            _lblFeedback.Location = new Point(S(18), S(284));
            _lblFeedback.Size = new Size(ClientSize.Width - S(36), S(18));
            _lblFeedback.AutoEllipsis = true;
            Controls.Add(_lblFeedback);

            // Footer buttons
            int fy = S(308);
            int bh = S(28);
            int x = S(18);

            SwissButton btnCool = new SwissButton("Bearing Saver", _scale);
            btnCool.IsPrimary = true;
            btnCool.Location = new Point(x, fy);
            btnCool.Size = new Size(S(118), bh);
            btnCool.Click += delegate
            {
                if (_onActivateBearingSaver != null) _onActivateBearingSaver();
                _lblFeedback.Text = "Bearing Saver mode activated.";
                _lblFeedback.ForeColor = SwissTheme.GreenText;
            };
            Controls.Add(btnCool);
            x += S(126);

            SwissButton btnDash = new SwissButton("Dashboard", _scale);
            btnDash.Location = new Point(x, fy);
            btnDash.Size = new Size(S(96), bh);
            btnDash.Click += delegate
            {
                if (_onOpenDashboard != null) _onOpenDashboard();
                Hide();
            };
            Controls.Add(btnDash);
            x += S(104);

            SwissButton btnSnooze = new SwissButton("Snooze 15m", _scale);
            btnSnooze.Location = new Point(x, fy);
            btnSnooze.Size = new Size(S(96), bh);
            btnSnooze.Click += delegate
            {
                if (_onSnoozeMinutes != null) _onSnoozeMinutes(15);
                Hide();
            };
            Controls.Add(btnSnooze);
            x += S(104);

            SwissButton btnDismiss = new SwissButton("Dismiss", _scale);
            btnDismiss.Location = new Point(x, fy);
            btnDismiss.Size = new Size(ClientSize.Width - S(18) - x, bh);
            btnDismiss.Click += delegate { Hide(); };
            Controls.Add(btnDismiss);
        }

        public void ShowAlert(TelemetrySnapshot snap, List<ProcessCulprit> culprits)
        {
            _lblHeadline.Text = snap.AlertHeadline;
            double gpuT = (snap.Gpu != null && snap.Gpu.Available) ? snap.Gpu.TemperatureC : 0;
            string fanPart = "";
            if (snap.Fan != null && snap.Fan.WmiSupported && snap.Fan.ReadSucceeded)
            {
                if (snap.Fan.Fan2Rpm >= 0)
                    fanPart = string.Format("  ·  F1 {0} / F2 {1} RPM", snap.Fan.Fan1Rpm, snap.Fan.Fan2Rpm);
                else if (snap.Fan.Fan1Rpm >= 0)
                    fanPart = string.Format("  ·  F1 {0} RPM", snap.Fan.Fan1Rpm);
            }
            _lblMetrics.Text = string.Format("CPU {0:0.0}°C ({1:0}%)  ·  GPU {2:0.0}°C ({3}%){4}",
                snap.CpuTempC, snap.CpuUtilizationPercent,
                gpuT, snap.Gpu != null ? snap.Gpu.GpuUtilizationPercent : 0, fanPart);

            _culpritsPanel.SuspendLayout();
            _culpritsPanel.Controls.Clear();

            int rowW = _culpritsPanel.Width - S(4);
            int y = 0;
            int shown = 0;
            if (culprits != null)
            {
                for (int i = 0; i < culprits.Count && shown < 5; i++)
                {
                    Panel row = CreateCulpritRow(culprits[i], y, rowW);
                    _culpritsPanel.Controls.Add(row);
                    y += S(35);
                    shown++;
                }
            }

            if (shown == 0)
            {
                Label empty = new Label();
                empty.Text = "No single heavy user app detected — check airflow or cooling.";
                empty.ForeColor = SwissTheme.InkLight;
                empty.Font = SwissTheme.FontRegular(8.0f);
                empty.Location = new Point(0, S(12));
                empty.Size = new Size(rowW, S(24));
                _culpritsPanel.Controls.Add(empty);
            }

            _culpritsPanel.ResumeLayout();

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - S(18), wa.Bottom - Height - S(18));

            if (!Visible) Show();
            BringToFront();
        }

        private Panel CreateCulpritRow(ProcessCulprit culprit, int y, int width)
        {
            Panel row = new Panel();
            row.Location = new Point(0, y);
            row.Size = new Size(width, S(34));
            row.BackColor = SwissTheme.Surface;
            row.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen div = new Pen(Color.FromArgb(238, 241, 244)))
                    e.Graphics.DrawLine(div, 0, row.Height - 1, row.Width, row.Height - 1);
            };

            int actSpace = S(132);
            Label lblName = new Label();
            lblName.Text = string.Format("{0}  ({1})", culprit.Name, culprit.Pid);
            lblName.ForeColor = culprit.IsProtectedSystem ? SwissTheme.InkMuted : SwissTheme.Ink;
            lblName.Font = SwissTheme.FontSemi(8.1f);
            lblName.Location = new Point(0, S(2));
            lblName.Size = new Size(width - actSpace, S(16));
            lblName.AutoEllipsis = true;
            row.Controls.Add(lblName);

            Label lblStats = new Label();
            lblStats.Text = string.Format("CPU {0:0.0}% · GPU {1:0.0}%{2} · {3} MB",
                culprit.CpuPercent, culprit.GpuPercent, culprit.UsesNvidiaGpu ? " [RTX]" : "", culprit.MemoryMb);
            lblStats.ForeColor = SwissTheme.InkMuted;
            lblStats.Font = SwissTheme.FontRegular(7.1f);
            lblStats.Location = new Point(0, S(18));
            lblStats.Size = new Size(width - actSpace, S(14));
            lblStats.AutoEllipsis = true;
            row.Controls.Add(lblStats);

            if (culprit.IsProtectedSystem)
            {
                Label lblSys = new Label();
                lblSys.Text = "Protected";
                lblSys.ForeColor = SwissTheme.InkLight;
                lblSys.Font = SwissTheme.FontRegular(7.3f);
                lblSys.Location = new Point(width - S(68), S(9));
                lblSys.Size = new Size(S(68), S(16));
                lblSys.TextAlign = ContentAlignment.MiddleRight;
                row.Controls.Add(lblSys);
            }
            else
            {
                int pid = culprit.Pid;
                SwissButton btnThr = new SwissButton("Throttle", _scale);
                btnThr.Size = new Size(S(64), S(22));
                btnThr.Location = new Point(width - S(122), S(6));
                btnThr.Click += delegate
                {
                    string msg;
                    bool ok = _analyzer.SoftThrottleProcess(pid, out msg);
                    _lblFeedback.Text = msg;
                    _lblFeedback.ForeColor = ok ? SwissTheme.GreenText : SwissTheme.RedText;
                    if (ok) btnThr.Enabled = false;
                };
                row.Controls.Add(btnThr);

                SwissButton btnKill = new SwissButton("Kill", _scale);
                btnKill.IsDanger = true;
                btnKill.Size = new Size(S(50), S(22));
                btnKill.Location = new Point(width - S(52), S(6));
                btnKill.Click += delegate
                {
                    string msg;
                    bool ok = _analyzer.KillProcess(pid, false, out msg);
                    _lblFeedback.Text = msg;
                    _lblFeedback.ForeColor = ok ? SwissTheme.GreenText : SwissTheme.RedText;
                    if (ok) { btnKill.Enabled = false; btnThr.Enabled = false; }
                };
                row.Controls.Add(btnKill);
            }

            return row;
        }
    }
}
