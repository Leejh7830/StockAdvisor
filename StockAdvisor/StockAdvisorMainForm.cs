using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using MaterialSkin;
using MaterialSkin.Controls;
using GateHelper.StockAdvisor.Models;

namespace GateHelper.StockAdvisor.Standalone
{
    public class StockAdvisorMainForm : MaterialForm
    {
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        private const int SW_RESTORE = 9;

        private StockAdvisorControl _stockAdvisorControl;
        private MarketLauncherControl _launcherControl;
        private NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private Button _btnMinimizeToTray;
        private ToolTip _trayToolTip;
        private EventWaitHandle _wakeEvent;
        private RegisteredWaitHandle _registeredWakeHandle;
        private FormWindowState _previousNonMinimizedState = FormWindowState.Normal;
        private bool _hasShownTrayNotice = false;
        private bool _isExplicitExit = false;

        private Panel _hostPanel;

        public StockAdvisorMainForm()
        {
            InitializeWindow();
            InitializeBody();
            InitializeSystemTray();
            InitializeTrayButton();
            StartSingleInstanceWakeListener();
        }

        private void OnThemeChanged(Services.StockThemeSpec spec)
        {
            if (spec == null || this.IsDisposed) return;
            try
            {
                if (_hostPanel != null && !_hostPanel.IsDisposed)
                {
                    _hostPanel.BackColor = spec.HostBackColor;
                }
                this.Invalidate(true);
            }
            catch { }
        }

        private Icon LoadStockAdvisorIcon()
        {
            try
            {
                string icoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resource_TEMP", "stockadvisor_icon.ico");
                if (File.Exists(icoPath))
                {
                    return new Icon(icoPath);
                }
            }
            catch { }

            try
            {
                return Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }

            return null;
        }

        private void InitializeWindow()
        {
            this.SuspendLayout();
            this.AutoScaleDimensions = new SizeF(7F, 12F);
            this.AutoScaleMode = AutoScaleMode.Font;
            this.ClientSize = new Size(1280, 820);
            this.MinimumSize = new Size(1080, 680);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Text = "StockAdvisor — AI 주식 리스크 참모";
            this.DoubleBuffered = true;

            // 빈 호스트 패널을 AddFormToManage 이전에 먼저 추가하여
            // 이후 _stockAdvisorControl 삽입 시 MaterialForm.ControlAdded가 내부 폰트/색상을 덮어쓰지 못하도록 완전 격리
            _hostPanel = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(18, 20, 26),
                Font = Control.DefaultFont,
                Padding = new Padding(0)
            };
            this.Controls.Add(_hostPanel);
            this.ResumeLayout(false);

            // 저장된 다중 테마 프리셋 적용 (기본 Retro — MaterialSkin 기본 파란색 대체)
            var initSpec = Services.StockThemeManager.AttachForm(
                this,
                Services.StockThemeManager.ParsePreset(Util_Option.LoadUserOptions().UiTheme));

            // MaterialSkin이 호스트 패널에 적용한 기본 배경/폰트 복원
            _hostPanel.BackColor = initSpec.HostBackColor;
            _hostPanel.Font = Control.DefaultFont;

            Services.StockThemeManager.ThemeChanged += OnThemeChanged;
            this.FormClosed += (s, e) =>
            {
                Services.StockThemeManager.ThemeChanged -= OnThemeChanged;
                Services.StockThemeManager.DetachForm(this);
            };

            try
            {
                var appIcon = LoadStockAdvisorIcon();
                if (appIcon != null)
                {
                    this.Icon = appIcon;
                }
            }
            catch { }
        }

        private void InitializeBody()
        {
            // 최초 실행 시 외부 API/토큰 호출 0건으로 KR/US 마켓 런처 화면 표시
            _launcherControl = new MarketLauncherControl
            {
                Dock = DockStyle.Fill,
                Font = Control.DefaultFont
            };
            _launcherControl.MarketSelected += OnLauncherMarketSelected;
            _hostPanel.Controls.Add(_launcherControl);
        }

        private void OnLauncherMarketSelected(MarketRegion selectedMarket)
        {
            if (_stockAdvisorControl != null) return;

            _hostPanel.SuspendLayout();
            try
            {
                if (_launcherControl != null)
                {
                    _hostPanel.Controls.Remove(_launcherControl);
                    _launcherControl.Dispose();
                    _launcherControl = null;
                }

                _stockAdvisorControl = new StockAdvisorControl(selectedMarket)
                {
                    Dock = DockStyle.Fill,
                    Font = Control.DefaultFont,
                    RequestHostActivate = ShowMainWindow
                };
                _hostPanel.Controls.Add(_stockAdvisorControl);
            }
            finally
            {
                _hostPanel.ResumeLayout(true);
            }
        }

        private void InitializeTrayButton()
        {
            try
            {
                var skinManager = MaterialSkinManager.Instance;
                Color statusBg = skinManager?.ColorScheme?.DarkPrimaryColor ?? Color.FromArgb(48, 63, 159);

                _btnMinimizeToTray = new Button
                {
                    Size = new Size(26, 24),
                    FlatStyle = FlatStyle.Flat,
                    BackColor = statusBg,
                    ForeColor = Color.FromArgb(220, 235, 255),
                    Font = new Font("Segoe UI Emoji", 8.5f),
                    Text = "📥",
                    Cursor = Cursors.Hand,
                    Margin = Padding.Empty,
                    Padding = Padding.Empty,
                    TabStop = false
                };
                _btnMinimizeToTray.FlatAppearance.BorderSize = 0;
                _btnMinimizeToTray.FlatAppearance.MouseOverBackColor = Color.FromArgb(0, 160, 230);
                _btnMinimizeToTray.FlatAppearance.MouseDownBackColor = Color.FromArgb(0, 120, 180);
                _btnMinimizeToTray.Click += (s, e) => MinimizeToTray();

                _trayToolTip = new ToolTip();
                _trayToolTip.SetToolTip(_btnMinimizeToTray, "시스템 트레이로 최소화 (작업표시줄에서 숨기고 백그라운드 초절전 감시)");

                this.Controls.Add(_btnMinimizeToTray);
                _btnMinimizeToTray.BringToFront();
                UpdateTrayButtonPosition();
            }
            catch { }
        }

        private void UpdateTrayButtonPosition()
        {
            if (_btnMinimizeToTray != null && !_btnMinimizeToTray.IsDisposed)
            {
                int btnWidth = 26;
                int btnHeight = 24;
                int x = this.Width - 72 - btnWidth;
                _btnMinimizeToTray.Size = new Size(btnWidth, btnHeight);
                _btnMinimizeToTray.Location = new Point(x, 0);
                _btnMinimizeToTray.BringToFront();
            }
        }

        private void InitializeSystemTray()
        {
            try
            {
                _trayMenu = new ContextMenuStrip();

                var mnuOpen = new ToolStripMenuItem("★ StockAdvisor 열기");
                mnuOpen.Font = new Font("Malgun Gothic", 9f, FontStyle.Bold);
                mnuOpen.Click += (s, e) => ShowMainWindow();

                var mnuAlertHistory = new ToolStripMenuItem("가격 도달 알림 기록");
                mnuAlertHistory.Click += (s, e) =>
                {
                    ShowMainWindow();
                    _stockAdvisorControl?.ShowAlertHistoryDialog();
                };

                var mnuRefresh = new ToolStripMenuItem("실시간 시세 즉시 갱신");
                mnuRefresh.Click += async (s, e) =>
                {
                    if (_stockAdvisorControl != null)
                    {
                        await _stockAdvisorControl.RefreshPricesAsync();
                    }
                };

                var mnuExit = new ToolStripMenuItem("StockAdvisor 종료");
                mnuExit.Click += (s, e) =>
                {
                    _isExplicitExit = true;
                    if (_trayIcon != null) _trayIcon.Visible = false;
                    Application.Exit();
                };

                _trayMenu.Items.Add(mnuOpen);
                _trayMenu.Items.Add(mnuAlertHistory);
                _trayMenu.Items.Add(new ToolStripSeparator());
                _trayMenu.Items.Add(mnuRefresh);
                _trayMenu.Items.Add(new ToolStripSeparator());
                _trayMenu.Items.Add(mnuExit);

                _trayIcon = new NotifyIcon
                {
                    Text = "StockAdvisor - AI 주식 리스크 참모 (초절전 감시 중)",
                    ContextMenuStrip = _trayMenu,
                    Visible = false
                };

                try
                {
                    _trayIcon.Icon = LoadStockAdvisorIcon() ?? this.Icon;
                }
                catch
                {
                    _trayIcon.Icon = this.Icon;
                }

                _trayIcon.DoubleClick += (s, e) => ShowMainWindow();
                _trayIcon.BalloonTipClicked += (s, e) => ShowMainWindow();

                StockToastNotification.AlertLogged += OnStockAlertLogged;
            }
            catch { }
        }

        private void OnStockAlertLogged(Models.StockAlertLogItem item)
        {
            if (item == null || _trayIcon == null) return;
            try
            {
                if (this.WindowState == FormWindowState.Minimized || !this.Visible)
                {
                    string title = item.Message;
                    string body = $"현재가: {item.CurrentPrice:N0}원 ({item.ChangeRate:+0.00;-0.00}%) · 클릭 시 이동";
                    _trayIcon.ShowBalloonTip(3000, title, body, ToolTipIcon.Info);
                }
            }
            catch { }
        }

        private void StartSingleInstanceWakeListener()
        {
            try
            {
                _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, StockAdvisorProgram.SingleInstanceWakeEventName);
                _registeredWakeHandle = ThreadPool.RegisterWaitForSingleObject(
                    _wakeEvent,
                    (state, timedOut) =>
                    {
                        if (this.IsDisposed) return;
                        try
                        {
                            this.BeginInvoke(new Action(() => ShowMainWindow()));
                        }
                        catch { }
                    },
                    null,
                    -1,
                    false
                );
            }
            catch { }
        }

        public void MinimizeToTray()
        {
            try
            {
                if (!_hasShownTrayNotice)
                {
                    _hasShownTrayNotice = true;
                    MessageBox.Show(
                        this,
                        "StockAdvisor가 시스템 트레이로 이동합니다.\n\n• 실시간 시세 감시·가격 도달 알림·텔레그램 양방향 봇은 백그라운드에서 계속 정상 작동합니다.\n• 트레이 아이콘을 더블클릭하면 언제든 다시 열 수 있습니다.\n\n(이 안내는 프로그램 실행 후 최초 1회만 표시됩니다)",
                        "StockAdvisor 트레이 백그라운드 감시",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information
                    );
                }

                if (this.WindowState != FormWindowState.Minimized)
                {
                    _previousNonMinimizedState = this.WindowState;
                }

                this.WindowState = FormWindowState.Minimized;
                this.Hide();
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = true;
                    _trayIcon.ShowBalloonTip(2000, "StockAdvisor 트레이 가동", "작업표시줄에서 숨겨지고 시스템 트레이에서 초절전 감시 중입니다.", ToolTipIcon.Info);
                }
            }
            catch { }
        }

        public void ShowMainWindow()
        {
            try
            {
                if (!this.Visible) this.Show();
                if (this.WindowState == FormWindowState.Minimized)
                {
                    ShowWindow(this.Handle, SW_RESTORE);
                    this.WindowState = _previousNonMinimizedState;
                }
                this.ShowInTaskbar = true;
                if (_trayIcon != null) _trayIcon.Visible = false;
                UpdateTrayButtonPosition();
                this.BringToFront();
                this.Activate();
                SetForegroundWindow(this.Handle);
            }
            catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            UpdateTrayButtonPosition();
            _stockAdvisorControl?.OnTabVisibilityChanged(true);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateTrayButtonPosition();
            if (this.WindowState == FormWindowState.Minimized)
            {
                _stockAdvisorControl?.OnTabVisibilityChanged(false);
            }
            else if (this.Visible)
            {
                _previousNonMinimizedState = this.WindowState;
                _stockAdvisorControl?.OnTabVisibilityChanged(true);
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            bool isVis = this.Visible && this.WindowState != FormWindowState.Minimized;
            _stockAdvisorControl?.OnTabVisibilityChanged(isVis);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_isExplicitExit && e.CloseReason == CloseReason.UserClosing)
            {
                var confirm = MessageBox.Show(
                    this,
                    "StockAdvisor를 종료하시겠습니까?\n\n• 종료 시 실시간 시세 감시 및 텔레그램 봇이 중단됩니다.\n• 백그라운드 감시를 유지하려면 상단 [📥] 버튼으로 트레이 최소화하세요.",
                    "StockAdvisor 종료 확인",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2
                );

                if (confirm != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
            }

            base.OnFormClosing(e);
            StockToastNotification.AlertLogged -= OnStockAlertLogged;

            try
            {
                _registeredWakeHandle?.Unregister(null);
                _wakeEvent?.Dispose();
                _wakeEvent = null;
            }
            catch { }

            try
            {
                _btnMinimizeToTray?.Dispose();
                _btnMinimizeToTray = null;
                _trayToolTip?.Dispose();
                _trayToolTip = null;
            }
            catch { }

            try
            {
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                    _trayIcon = null;
                }
                _trayMenu?.Dispose();
                _trayMenu = null;
            }
            catch { }
        }
    }
}
