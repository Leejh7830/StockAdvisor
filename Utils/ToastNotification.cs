using System;
using System.Drawing;
using System.Windows.Forms;

namespace GateHelper
{
    public enum ToastIcon
    {
        Info,
        Warning,
        Error,
        Success
    }

    public class ToastNotification : Form
    {
        private static readonly Font FontTitle = new Font("Malgun Gothic", 10, FontStyle.Bold);
        private static readonly Font FontMessage = new Font("Malgun Gothic", 9, FontStyle.Regular);
        private static readonly Font FontHint = new Font("Malgun Gothic", 8, FontStyle.Regular);
        private static readonly Bitmap IconWarning = SystemIcons.Warning.ToBitmap();
        private static readonly Bitmap IconError = SystemIcons.Error.ToBitmap();
        private static readonly Bitmap IconInfo = SystemIcons.Information.ToBitmap();
        private static readonly Bitmap IconSuccess = SystemIcons.Asterisk.ToBitmap();
        private static readonly SolidBrush BrushGaugeTrack = new SolidBrush(Color.FromArgb(62, 66, 76));
        private static readonly SolidBrush BrushGaugeSuccess = new SolidBrush(Color.FromArgb(0, 230, 118));
        private static readonly SolidBrush BrushGaugeInfo = new SolidBrush(Color.FromArgb(0, 216, 255));
        private static readonly SolidBrush BrushGaugeWarning = new SolidBrush(Color.FromArgb(255, 193, 7));
        private static readonly SolidBrush BrushGaugeError = new SolidBrush(Color.FromArgb(255, 85, 95));

        private Timer _animationTimer;
        private Timer _autoCloseTimer;
        private bool _isClosing = false;
        private readonly ToastIcon _iconType;
        private readonly int _autoCloseMs;
        private DateTime _countdownStartUtc;
        private double _remainingRatio = 1.0;
        private const double OpacityStep = 0.08;

        public ToastNotification(string message, string title, ToastIcon iconType, int autoCloseMs = 3000)
        {
            _iconType = iconType;
            _autoCloseMs = autoCloseMs;

            this.FormBorderStyle = FormBorderStyle.None;
            this.ShowInTaskbar = false;
            this.TopMost = true;
            this.StartPosition = FormStartPosition.Manual;
            this.BackColor = Color.FromArgb(40, 40, 40); // Dark Gray
            this.ForeColor = Color.White;
            this.Size = new Size(400, 100);
            this.Opacity = 0.0;
            this.DoubleBuffered = true;
            this.Padding = new Padding(15);
            
            // 네이티브 HRGN 핸들 누수 방지 (DeleteObject 필수 호출)
            IntPtr hrgn = CreateRoundRectRgn(0, 0, Width, Height, 15, 15);
            try
            {
                this.Region = System.Drawing.Region.FromHrgn(hrgn);
            }
            finally
            {
                if (hrgn != IntPtr.Zero) DeleteObject(hrgn);
            }

            // Icon
            PictureBox pbIcon = new PictureBox();
            pbIcon.Size = new Size(32, 32);
            pbIcon.Location = new Point(15, 29);
            pbIcon.SizeMode = PictureBoxSizeMode.Zoom;
            
            switch (iconType)
            {
                case ToastIcon.Warning:
                    pbIcon.Image = IconWarning;
                    break;
                case ToastIcon.Error:
                    pbIcon.Image = IconError;
                    break;
                case ToastIcon.Info:
                    pbIcon.Image = IconInfo;
                    break;
                case ToastIcon.Success:
                    pbIcon.Image = IconSuccess;
                    break;
            }

            // Title
            Label lblTitle = new Label();
            lblTitle.Text = $"[StockAdvisor] {title}";
            lblTitle.Font = FontTitle;
            lblTitle.Location = new Point(60, 15);
            lblTitle.AutoSize = true;
            lblTitle.UseMnemonic = false;
            lblTitle.ForeColor = Color.FromArgb(255, 215, 0); // Gold/Yellowish for visibility

            // Message
            Label lblMessage = new Label();
            lblMessage.Text = message;
            lblMessage.Font = FontMessage;
            lblMessage.Location = new Point(60, 38);
            lblMessage.Size = new Size(325, 48);
            lblMessage.UseMnemonic = false;
            lblMessage.ForeColor = Color.FromArgb(220, 220, 220);
            
            // Close Hint (자동 닫힘 안내)
            Label lblCloseHint = new Label();
            lblCloseHint.Text = (autoCloseMs > 0) ? $"{Math.Max(1, (int)Math.Round(autoCloseMs / 1000.0))}초 후 자동 닫힘" : "클릭하여 닫기";
            lblCloseHint.Font = FontHint;
            lblCloseHint.ForeColor = Color.Gray;
            lblCloseHint.AutoSize = true;
            lblCloseHint.Location = new Point(this.Width - 95, 10);

            this.Controls.Add(pbIcon);
            this.Controls.Add(lblTitle);
            this.Controls.Add(lblMessage);
            this.Controls.Add(lblCloseHint);

            // Add click events to dismiss
            this.Click += ToastNotification_Click;
            pbIcon.Click += ToastNotification_Click;
            lblTitle.Click += ToastNotification_Click;
            lblMessage.Click += ToastNotification_Click;
            lblCloseHint.Click += ToastNotification_Click;

            // Positioning at bottom right
            Rectangle workingArea = Screen.PrimaryScreen.WorkingArea;
            this.Location = new Point(workingArea.Right - this.Width - 20, workingArea.Bottom - this.Height - 20);

            // Animation Timer
            _animationTimer = new Timer();
            _animationTimer.Interval = 20; // 20ms
            _animationTimer.Tick += AnimationTimer_Tick;

            // 자동 닫힘 카운트다운 + 하단 게이지 갱신 타이머 (50ms 주기, 하단 4px 바만 부분 무효화)
            if (autoCloseMs > 0)
            {
                _autoCloseTimer = new Timer();
                _autoCloseTimer.Interval = 50;
                _autoCloseTimer.Tick += (s, e) =>
                {
                    double elapsedMs = (DateTime.UtcNow - _countdownStartUtc).TotalMilliseconds;
                    _remainingRatio = Math.Max(0.0, Math.Min(1.0, 1.0 - (elapsedMs / _autoCloseMs)));

                    if (elapsedMs >= _autoCloseMs)
                    {
                        _autoCloseTimer.Stop();
                        _autoCloseTimer.Dispose();
                        _autoCloseTimer = null;
                        if (!_isClosing)
                        {
                            _isClosing = true;
                            _animationTimer?.Start();
                        }
                        return;
                    }

                    if (!this.IsDisposed)
                    {
                        this.Invalidate(new Rectangle(0, this.Height - 4, this.Width, 4));
                    }
                };
            }
        }

        private void ToastNotification_Click(object sender, EventArgs e)
        {
            if (!_isClosing)
            {
                if (_autoCloseTimer != null)
                {
                    _autoCloseTimer.Stop();
                    _autoCloseTimer.Dispose();
                    _autoCloseTimer = null;
                }
                _isClosing = true;
                _animationTimer.Start(); // Start fade out
            }
        }

        private void AnimationTimer_Tick(object sender, EventArgs e)
        {
            if (!_isClosing)
            {
                // Fade In
                if (this.Opacity < 1.0)
                {
                    this.Opacity += OpacityStep;
                }
                else
                {
                    this.Opacity = 1.0;
                    _animationTimer.Stop(); // Stay visible until autoCloseTimer or click
                    _countdownStartUtc = DateTime.UtcNow;
                    _autoCloseTimer?.Start();
                }
            }
            else
            {
                // Fade Out
                if (this.Opacity > 0.0)
                {
                    this.Opacity -= OpacityStep;
                }
                else
                {
                    _animationTimer.Stop();
                    this.Close();
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_autoCloseMs <= 0) return;

            int gaugeY = this.Height - 4;
            e.Graphics.FillRectangle(BrushGaugeTrack, 0, gaugeY, this.Width, 4);

            SolidBrush fillBrush;
            switch (_iconType)
            {
                case ToastIcon.Success: fillBrush = BrushGaugeSuccess; break;
                case ToastIcon.Warning: fillBrush = BrushGaugeWarning; break;
                case ToastIcon.Error: fillBrush = BrushGaugeError; break;
                default: fillBrush = BrushGaugeInfo; break;
            }

            int fillW = (int)Math.Round(this.Width * _remainingRatio);
            if (fillW > 0)
            {
                e.Graphics.FillRectangle(fillBrush, 0, gaugeY, fillW, 4);
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            _animationTimer.Start();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            if (_animationTimer != null)
            {
                _animationTimer.Stop();
                _animationTimer.Dispose();
                _animationTimer = null;
            }
            if (_autoCloseTimer != null)
            {
                _autoCloseTimer.Stop();
                _autoCloseTimer.Dispose();
                _autoCloseTimer = null;
            }
        }

        // Must be called on UI thread
        public static void Show(string message, string title = "알림", ToastIcon icon = ToastIcon.Info, int autoCloseMs = 3000)
        {
            // Create and show it
            // Normally Show() is non-blocking. If we are called from a background thread, 
            // we might need Control.Invoke. But PerformGateOneAutoLogin is called directly from BtnStart2_Click (UI thread).
            ToastNotification toast = new ToastNotification(message, title, icon, autoCloseMs);
            toast.Show();
        }

        // P/Invoke for rounded corners
        [System.Runtime.InteropServices.DllImport("Gdi32.dll", EntryPoint = "CreateRoundRectRgn")]
        private static extern IntPtr CreateRoundRectRgn
        (
            int nLeftRect,     // x-coordinate of upper-left corner
            int nTopRect,      // y-coordinate of upper-left corner
            int nRightRect,    // x-coordinate of lower-right corner
            int nBottomRect,   // y-coordinate of lower-right corner
            int nWidthEllipse, // width of ellipse
            int nHeightEllipse // height of ellipse
        );

        [System.Runtime.InteropServices.DllImport("Gdi32.dll", EntryPoint = "DeleteObject")]
        private static extern bool DeleteObject(IntPtr hObject);
    }
}
