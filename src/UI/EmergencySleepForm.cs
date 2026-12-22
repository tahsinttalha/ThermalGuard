using System;
using System.Drawing;
using System.Windows.Forms;
using ThermalGuard.Hardware;

namespace ThermalGuard.UI
{
    /// <summary>
    /// Cancelable 10-second countdown dialog before Emergency Safe Sleep.
    /// Minimal Swiss light styling, DPI-scaled.
    /// </summary>
    public class EmergencySleepForm : Form
    {
        private int _secondsLeft = 10;
        private readonly Timer _timer;
        private readonly Label _lblCountdown;
        private bool _cancelled;

        public EmergencySleepForm(double cpuTempC, double gpuTempC)
        {
            float scale = SwissTheme.ComputeScale(this);
            AutoScaleMode = AutoScaleMode.None;
            Text = "ThermalGuard — Critical Temperature";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            TopMost = true;
            ControlBox = false;
            ClientSize = new Size(SwissTheme.S(scale, 420), SwissTheme.S(scale, 185));
            BackColor = SwissTheme.Surface;
            Paint += delegate(object s, PaintEventArgs e)
            {
                using (SolidBrush top = new SolidBrush(SwissTheme.Red))
                    e.Graphics.FillRectangle(top, 0, 0, Width, Math.Max(3, SwissTheme.S(scale, 3)));
            };

            Label lblTitle = new Label();
            lblTitle.Text = "Critical Overheat Protection";
            lblTitle.ForeColor = SwissTheme.RedText;
            lblTitle.Font = SwissTheme.FontBold(11.5f);
            lblTitle.Location = new Point(SwissTheme.S(scale, 20), SwissTheme.S(scale, 18));
            lblTitle.Size = new Size(ClientSize.Width - SwissTheme.S(scale, 40), SwissTheme.S(scale, 26));
            lblTitle.TextAlign = ContentAlignment.MiddleCenter;
            Controls.Add(lblTitle);

            Label lblDetail = new Label();
            lblDetail.Text = string.Format("Sustained critical temperature detected (CPU {0:0.0}°C · GPU {1:0.0}°C).\nEntering Safe Sleep to protect your hardware.",
                cpuTempC, gpuTempC);
            lblDetail.ForeColor = SwissTheme.InkMuted;
            lblDetail.Font = SwissTheme.FontRegular(8.6f);
            lblDetail.Location = new Point(SwissTheme.S(scale, 20), SwissTheme.S(scale, 50));
            lblDetail.Size = new Size(ClientSize.Width - SwissTheme.S(scale, 40), SwissTheme.S(scale, 44));
            lblDetail.TextAlign = ContentAlignment.MiddleCenter;
            Controls.Add(lblDetail);

            _lblCountdown = new Label();
            _lblCountdown.Text = "Sleeping in 10 seconds";
            _lblCountdown.ForeColor = SwissTheme.Ink;
            _lblCountdown.Font = SwissTheme.FontSemi(10.0f);
            _lblCountdown.Location = new Point(SwissTheme.S(scale, 20), SwissTheme.S(scale, 98));
            _lblCountdown.Size = new Size(ClientSize.Width - SwissTheme.S(scale, 40), SwissTheme.S(scale, 24));
            _lblCountdown.TextAlign = ContentAlignment.MiddleCenter;
            Controls.Add(_lblCountdown);

            SwissButton btnCancel = new SwissButton("Cancel Sleep", scale);
            btnCancel.IsDanger = true;
            btnCancel.Location = new Point(SwissTheme.S(scale, 130), SwissTheme.S(scale, 134));
            btnCancel.Size = new Size(SwissTheme.S(scale, 160), SwissTheme.S(scale, 32));
            btnCancel.Click += delegate
            {
                _cancelled = true;
                _timer.Stop();
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(btnCancel);

            _timer = new Timer();
            _timer.Interval = 1000;
            _timer.Tick += delegate
            {
                _secondsLeft--;
                if (_secondsLeft <= 0)
                {
                    _timer.Stop();
                    if (!_cancelled)
                    {
                        PowerSafetyController.TriggerSafeSleep();
                    }
                    DialogResult = DialogResult.OK;
                    Close();
                }
                else
                {
                    _lblCountdown.Text = "Sleeping in " + _secondsLeft + " seconds";
                }
            };
            _timer.Start();
        }
    }
}
