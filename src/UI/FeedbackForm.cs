using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace ThermalGuard.UI
{
    /// <summary>
    /// Lightweight in-app Feedback dialog styled with ThermalGuard's pill UI.
    /// Delivers feedback free directly to tahsinttalha@gmail.com via FormSubmit.co
    /// (zero backend / zero API keys), with 1-click mailto and GitHub Issues fallbacks.
    /// </summary>
    public class FeedbackForm : Form
    {
        private const string RecipientEmail = "tahsinttalha@gmail.com";
        private const string FormSubmitAjaxUrl = "https://formsubmit.co/ajax/tahsinttalha@gmail.com";
        private const string GitHubIssuesUrl = "https://github.com/tahsinttalha/ThermalGuard/issues/new";

        private readonly float _scale;
        private readonly string _systemInfo;

        private ModernDropdown _cmbCategory;
        private TextBox _txtEmail;
        private TextBox _txtMessage;
        private CheckBox _chkIncludeInfo;
        private Label _lblStatus;
        private SwissButton _btnSend;
        private SwissButton _btnEmail;
        private SwissButton _btnCancel;

        public FeedbackForm(string systemInfo)
        {
            _systemInfo = systemInfo ?? "";
            _scale = SwissTheme.ComputeScale(this);
            InitializeUi();
        }

        private int S(int px) { return SwissTheme.S(_scale, px); }

        private void InitializeUi()
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = "Send Feedback — ThermalGuard";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = SwissTheme.Canvas;
            ForeColor = SwissTheme.Ink;
            Font = SwissTheme.FontRegular(8.6f);
            ClientSize = new Size(S(472), S(438));
            Icon = TrayIconHelper.CreateBaseCpuIcon(null);

            int pad = S(24);
            int cardW = ClientSize.Width - pad * 2;
            int cardH = ClientSize.Height - pad * 2;

            Panel card = new Panel();
            card.Location = new Point(pad, pad);
            card.Size = new Size(cardW, cardH);
            card.BackColor = SwissTheme.Surface;
            SwissTheme.EnableDoubleBuffer(card);
            card.Paint += delegate(object s, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.Clear(SwissTheme.Canvas);
                SwissTheme.DrawCardChrome(e.Graphics, card.ClientRectangle, _scale);
            };
            Controls.Add(card);

            int cp = S(22);
            int innerW = cardW - cp * 2;
            int y = S(20);

            Label lblTitle = new Label();
            lblTitle.UseMnemonic = false;
            lblTitle.Text = "Send Feedback";
            lblTitle.Font = SwissTheme.FontH1(14.5f);
            lblTitle.ForeColor = SwissTheme.Ink;
            lblTitle.Location = new Point(cp, y);
            lblTitle.Size = new Size(innerW, S(28));
            card.Controls.Add(lblTitle);
            y += S(28);

            Label lblSub = new Label();
            lblSub.UseMnemonic = false;
            lblSub.Text = "Delivered directly to " + RecipientEmail + " · Free & no account required";
            lblSub.Font = SwissTheme.FontRegular(7.7f);
            lblSub.ForeColor = SwissTheme.InkMuted;
            lblSub.Location = new Point(cp, y);
            lblSub.Size = new Size(innerW, S(18));
            card.Controls.Add(lblSub);
            y += S(28);

            Label lblCat = new Label();
            lblCat.UseMnemonic = false;
            lblCat.Text = "CATEGORY";
            lblCat.Font = SwissTheme.FontBold(6.9f);
            lblCat.ForeColor = SwissTheme.InkLight;
            lblCat.Location = new Point(cp, y);
            lblCat.Size = new Size(innerW, S(15));
            card.Controls.Add(lblCat);
            y += S(17);

            _cmbCategory = new ModernDropdown(_scale);
            _cmbCategory.Location = new Point(cp, y);
            _cmbCategory.Size = new Size(innerW, S(30));
            _cmbCategory.Items.Add("Bug Report", "Something isn't working properly");
            _cmbCategory.Items.Add("Feature Request", "Suggest an improvement or option");
            _cmbCategory.Items.Add("Fan Control", "HP BIOS / RPM / Quiet Pause feedback");
            _cmbCategory.Items.Add("UI / Design", "Layout, fonts, colors, or tray icon");
            _cmbCategory.Items.Add("General Feedback", "Comments, questions, or praise");
            _cmbCategory.SelectedIndex = 0;
            card.Controls.Add(_cmbCategory);
            y += S(40);

            Label lblEmail = new Label();
            lblEmail.UseMnemonic = false;
            lblEmail.Text = "YOUR EMAIL (OPTIONAL, FOR REPLIES)";
            lblEmail.Font = SwissTheme.FontBold(6.9f);
            lblEmail.ForeColor = SwissTheme.InkLight;
            lblEmail.Location = new Point(cp, y);
            lblEmail.Size = new Size(innerW, S(15));
            card.Controls.Add(lblEmail);
            y += S(17);

            Panel emailWrap = MakeInputPill(card, cp, y, innerW, S(30));
            _txtEmail = new TextBox();
            _txtEmail.BorderStyle = BorderStyle.None;
            _txtEmail.BackColor = SwissTheme.SurfaceSubtle;
            _txtEmail.ForeColor = SwissTheme.Ink;
            _txtEmail.Font = SwissTheme.FontRegular(8.5f);
            _txtEmail.Location = new Point(S(12), S(7));
            _txtEmail.Size = new Size(innerW - S(24), S(18));
            emailWrap.Controls.Add(_txtEmail);
            y += S(40);

            Label lblMsg = new Label();
            lblMsg.UseMnemonic = false;
            lblMsg.Text = "MESSAGE";
            lblMsg.Font = SwissTheme.FontBold(6.9f);
            lblMsg.ForeColor = SwissTheme.InkLight;
            lblMsg.Location = new Point(cp, y);
            lblMsg.Size = new Size(innerW, S(15));
            card.Controls.Add(lblMsg);
            y += S(17);

            Panel msgWrap = MakeInputRounded(card, cp, y, innerW, S(98), SwissTheme.ShapeMedium * _scale);
            _txtMessage = new TextBox();
            _txtMessage.BorderStyle = BorderStyle.None;
            _txtMessage.Multiline = true;
            _txtMessage.ScrollBars = ScrollBars.Vertical;
            _txtMessage.BackColor = SwissTheme.SurfaceSubtle;
            _txtMessage.ForeColor = SwissTheme.Ink;
            _txtMessage.Font = SwissTheme.FontRegular(8.5f);
            _txtMessage.Location = new Point(S(12), S(10));
            _txtMessage.Size = new Size(innerW - S(24), S(78));
            msgWrap.Controls.Add(_txtMessage);
            y += S(106);

            _chkIncludeInfo = new CheckBox();
            _chkIncludeInfo.UseMnemonic = false;
            _chkIncludeInfo.Text = "Include anonymous system info (model, board, temps)";
            _chkIncludeInfo.Checked = true;
            _chkIncludeInfo.ForeColor = SwissTheme.InkMuted;
            _chkIncludeInfo.Font = SwissTheme.FontRegular(7.7f);
            _chkIncludeInfo.BackColor = SwissTheme.Surface;
            _chkIncludeInfo.Location = new Point(cp, y);
            _chkIncludeInfo.Size = new Size(innerW, S(20));
            card.Controls.Add(_chkIncludeInfo);
            y += S(24);

            _lblStatus = new Label();
            _lblStatus.UseMnemonic = false;
            _lblStatus.Text = "";
            _lblStatus.ForeColor = SwissTheme.InkMuted;
            _lblStatus.Font = SwissTheme.FontRegular(7.6f);
            _lblStatus.Location = new Point(cp, y);
            _lblStatus.Size = new Size(innerW, S(20));
            _lblStatus.AutoEllipsis = true;
            card.Controls.Add(_lblStatus);
            y += S(24);

            _btnSend = new SwissButton("Send Feedback", _scale);
            _btnSend.IsPrimary = true;
            _btnSend.Size = new Size(S(118), S(30));
            _btnSend.Location = new Point(cp, y);
            _btnSend.Click += delegate { OnSendClicked(); };
            card.Controls.Add(_btnSend);

            _btnEmail = new SwissButton("Email App", _scale);
            _btnEmail.Size = new Size(S(88), S(30));
            _btnEmail.Location = new Point(cp + S(126), y);
            _btnEmail.Click += delegate { OpenMailtoFallback(); };
            card.Controls.Add(_btnEmail);

            SwissButton btnGitHub = new SwissButton("GitHub", _scale);
            btnGitHub.Size = new Size(S(74), S(30));
            btnGitHub.Location = new Point(cp + S(222), y);
            btnGitHub.Click += delegate { OpenUrl(GitHubIssuesUrl); };
            card.Controls.Add(btnGitHub);

            _btnCancel = new SwissButton("Close", _scale);
            _btnCancel.Size = new Size(S(68), S(30));
            _btnCancel.Location = new Point(cardW - cp - S(68), y);
            _btnCancel.Click += delegate { Close(); };
            card.Controls.Add(_btnCancel);
        }

        private Panel MakeInputPill(Panel parent, int x, int y, int w, int h)
        {
            return MakeInputRounded(parent, x, y, w, h, h / 2f);
        }

        private Panel MakeInputRounded(Panel parent, int x, int y, int w, int h, float rad)
        {
            Panel wrap = new Panel();
            wrap.Location = new Point(x, y);
            wrap.Size = new Size(w, h);
            wrap.BackColor = SwissTheme.Surface;
            SwissTheme.EnableDoubleBuffer(wrap);
            wrap.Paint += delegate(object s, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.Clear(SwissTheme.Surface);
                SwissTheme.FillRoundRect(e.Graphics, SwissTheme.SurfaceSubtle,
                    new RectangleF(0.5f, 0.5f, wrap.Width - 1.5f, wrap.Height - 1.5f), rad);
            };
            parent.Controls.Add(wrap);
            return wrap;
        }

        private string SelectedCategory()
        {
            int idx = _cmbCategory.SelectedIndex;
            if (idx >= 0 && idx < _cmbCategory.Items.Count)
                return _cmbCategory.Items[idx].Title;
            return "General Feedback";
        }

        private string BuildBodyText()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(_txtMessage.Text.Trim());
            if (_chkIncludeInfo.Checked && !string.IsNullOrEmpty(_systemInfo))
            {
                sb.AppendLine();
                sb.AppendLine("--- System Info ---");
                sb.AppendLine(_systemInfo);
            }
            return sb.ToString();
        }

        private void OnSendClicked()
        {
            string msg = _txtMessage.Text.Trim();
            if (msg.Length < 4)
            {
                _lblStatus.Text = "Please enter a short message before sending.";
                _lblStatus.ForeColor = SwissTheme.RedText;
                return;
            }

            string category = SelectedCategory();
            string replyEmail = _txtEmail.Text.Trim();
            string body = BuildBodyText();

            _btnSend.Enabled = false;
            _btnSend.Text = "Sending...";
            _lblStatus.Text = "Sending feedback to " + RecipientEmail + "...";
            _lblStatus.ForeColor = SwissTheme.InkMuted;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string error;
                bool needsActivation;
                bool ok = PostToFormSubmit(category, replyEmail, body, out needsActivation, out error);
                try
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            _btnSend.Enabled = true;
                            _btnSend.Text = "Send Feedback";
                            if (ok)
                            {
                                _lblStatus.Text = needsActivation
                                    ? "First-time setup: confirm the activation email sent to " + RecipientEmail + "."
                                    : "Feedback sent! Thank you.";
                                _lblStatus.ForeColor = SwissTheme.GreenText;
                                _txtMessage.Text = "";
                            }
                            else
                            {
                                _lblStatus.Text = "Could not send directly (" + error + "). Try 'Email App' or 'GitHub'.";
                                _lblStatus.ForeColor = SwissTheme.AmberText;
                            }
                        });
                    }
                }
                catch { }
            });
        }

        private static bool PostToFormSubmit(string category, string replyEmail, string body, out bool needsActivation, out string error)
        {
            needsActivation = false;
            error = "";
            try
            {
                // Ensure TLS 1.2 on .NET Framework 4.x
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;

                StringBuilder json = new StringBuilder();
                json.Append("{");
                json.Append("\"_subject\":").Append(JsonQuote("[ThermalGuard Feedback] " + category)).Append(",");
                json.Append("\"category\":").Append(JsonQuote(category)).Append(",");
                if (!string.IsNullOrEmpty(replyEmail))
                    json.Append("\"email\":").Append(JsonQuote(replyEmail)).Append(",");
                json.Append("\"message\":").Append(JsonQuote(body)).Append(",");
                json.Append("\"_captcha\":\"false\",");
                json.Append("\"_template\":\"table\"");
                json.Append("}");

                byte[] payload = Encoding.UTF8.GetBytes(json.ToString());
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(FormSubmitAjaxUrl);
                req.Method = "POST";
                req.ContentType = "application/json";
                req.Accept = "application/json";
                req.Referer = "https://github.com/tahsinttalha/ThermalGuard";
                req.Timeout = 10000;
                req.ReadWriteTimeout = 10000;
                req.ContentLength = payload.Length;

                using (Stream st = req.GetRequestStream())
                {
                    st.Write(payload, 0, payload.Length);
                }

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string text = sr.ReadToEnd();
                    if (text.IndexOf("Activation", StringComparison.OrdinalIgnoreCase) >= 0)
                        needsActivation = true;
                    return resp.StatusCode == HttpStatusCode.OK &&
                           text.IndexOf("\"success\":\"false\"", StringComparison.OrdinalIgnoreCase) < 0 &&
                           text.IndexOf("\"success\":false", StringComparison.OrdinalIgnoreCase) < 0;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static string JsonQuote(string s)
        {
            if (s == null) return "\"\"";
            StringBuilder sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ')
                            sb.AppendFormat("\\u{0:x4}", (int)c);
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        private void OpenMailtoFallback()
        {
            string subject = "[ThermalGuard Feedback] " + SelectedCategory();
            string body = BuildBodyText();
            string url = "mailto:" + RecipientEmail +
                         "?subject=" + Uri.EscapeDataString(subject) +
                         "&body=" + Uri.EscapeDataString(body);
            OpenUrl(url);
        }

        private static void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
            }
        }
    }
}
