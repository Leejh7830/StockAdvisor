using System;
using System.Drawing;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;
using GateHelper.StockAdvisor.Services;

namespace GateHelper.StockAdvisor
{
    public class StockAdvisorOptionDialog : Form
    {
        private readonly PortfolioData _portfolio;

        private CheckBox _chkAutoPriceSync;
        private ComboBox _cboPriceInterval;
        private CheckBox _chkEnablePriceAlert;
        private CheckBox _chkEnableLeaderRadarAlert;
        private CheckBox _chkAutoMarketSwitch;
        private CheckBox _chkAutoWatchlistReconcile;
        private CheckBox _chkEnableKrAlerts;
        private CheckBox _chkEnableUsAlerts;
        private CheckBox _chkEnableMobilePush;
        private TextBox _txtTelegramToken;
        private TextBox _txtTelegramChatId;
        private NumericUpDown _numKrCommissionRate;
        private NumericUpDown _numUsCommissionRate;
        private Button _btnDetectChatId;
        private Button _btnTestPush;
        private Button _btnScoreHelp;
        private Button _btnKbSetting;
        private Button _btnGeminiSetting;
        private Button _btnSave;
        private Button _btnCancel;

        public bool OptionsChanged { get; private set; } = false;

        public StockAdvisorOptionDialog(PortfolioData portfolio)
        {
            _portfolio = portfolio ?? new PortfolioData();
            InitializeComponent();
            LoadConfigToUi();
        }

        private void InitializeComponent()
        {
            Text = "주식 리스크 참모 환경 설정 (StockAdvisor Options)";
            ClientSize = new Size(640, 860);
            MinimumSize = new Size(640, 720);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Color.FromArgb(18, 22, 32);
            ForeColor = Color.FromArgb(230, 235, 245);
            Font = new Font("Malgun Gothic", 9.2f);

            var pnlMain = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                Padding = new Padding(20, 16, 20, 16),
                BackColor = Color.FromArgb(18, 22, 32)
            };

            // 1. 상단 타이틀 배너
            var lblTitle = new Label
            {
                Text = "⚙ 주식 리스크 참모 환경 설정",
                Font = new Font("Malgun Gothic", 13f, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 216, 255),
                Location = new Point(5, 5),
                Size = new Size(590, 28)
            };

            var lblSubtitle = new Label
            {
                Text = "실시간 시세 및 AI 참모 진단 자동 동기화 주기 설정, 점수 산출 가이드 열람",
                Font = new Font("Segoe UI", 8.8f),
                ForeColor = Color.FromArgb(150, 165, 185),
                Location = new Point(5, 34),
                Size = new Size(590, 20)
            };

            // 2. 그룹 1: 자동 동기화 주기 설정
            var grpSync = new GroupBox
            {
                Text = "⏱️ 실시간 자동 동기화 & 목표가/손절가 알림 설정",
                Location = new Point(5, 64),
                Size = new Size(590, 350),
                ForeColor = Color.FromArgb(120, 210, 255),
                Font = new Font("Malgun Gothic", 9.5f, FontStyle.Bold),
                Padding = new Padding(14)
            };

            // (1) 실시간 시세 동기화
            _chkAutoPriceSync = new CheckBox
            {
                Text = "실시간 시세 자동 동기화 활성화 (네이버 금융 스크래핑)",
                Location = new Point(16, 28),
                Size = new Size(390, 26),
                Font = new Font("Malgun Gothic", 9.2f),
                ForeColor = Color.FromArgb(235, 240, 250),
                Cursor = Cursors.Hand
            };

            var lblPriceInterval = new Label
            {
                Text = "동기화 주기:",
                Location = new Point(36, 60),
                Size = new Size(80, 24),
                Font = new Font("Segoe UI", 9f),
                ForeColor = Color.FromArgb(180, 195, 215),
                TextAlign = ContentAlignment.MiddleLeft
            };

            _cboPriceInterval = new ComboBox
            {
                Location = new Point(120, 58),
                Size = new Size(160, 26),
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(28, 34, 48),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9f)
            };
            _cboPriceInterval.Items.AddRange(new object[] { "3분", "5분 (권장)", "10분", "15분", "30분" });

            // (2) 실시간 목표가/손절가/매수가 터치 알림 (AI 자동 진단 옵션 제거 — 수동 클릭 전용)
            _chkEnablePriceAlert = new CheckBox
            {
                Text = "보유 종목 목표가/손절가 및 관심 종목 AI 매수가 도달 시 실시간 알림",
                Location = new Point(16, 100),
                Size = new Size(540, 26),
                Font = new Font("Malgun Gothic", 9.2f, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 230, 180),
                Cursor = Cursors.Hand
            };

            // (3) 주도주 레이더 종목(관심 미등록 포함) 자동 알림 옵션
            _chkEnableLeaderRadarAlert = new CheckBox
            {
                Text = "주도주 매수 레이더 종목도 AI 권고 매수가 도달 시 자동 토스트 알림 (미등록 포함)",
                Location = new Point(16, 130),
                Size = new Size(555, 26),
                Font = new Font("Malgun Gothic", 9.2f, FontStyle.Bold),
                ForeColor = Color.FromArgb(255, 130, 235),
                Cursor = Cursors.Hand
            };

            // (3-2) 백그라운드·텔레그램 개장 시장 자동 전환 옵션
            _chkAutoMarketSwitch = new CheckBox
            {
                Text = "🌐 백그라운드·텔레그램 알림 시 현재 개장 중인 시장(KR/US)으로 자동 전환",
                Location = new Point(16, 160),
                Size = new Size(555, 26),
                Font = new Font("Malgun Gothic", 9.2f, FontStyle.Bold),
                ForeColor = Color.FromArgb(110, 220, 255),
                Cursor = Cursors.Hand
            };

            // (3-3) 시세감지 주기 매수추천 자동 등록 · 매수금지 자동 제외 옵션 (기본 꺼짐)
            _chkAutoWatchlistReconcile = new CheckBox
            {
                Text = "시세감지마다 매수추천 자동 등록 · 매수금지 제외 (현재 시장 · 보유·예약 보호)",
                Location = new Point(16, 190),
                Size = new Size(560, 26),
                Font = new Font("Malgun Gothic", 9.0f, FontStyle.Bold),
                ForeColor = Color.FromArgb(255, 215, 110),
                Cursor = Cursors.Hand
            };

            // (3-4) 시장별 알림(토스트 + 텔레그램) 허용 체크박스 (KR/US 공통 영구 설정)
            _chkEnableKrAlerts = new CheckBox
            {
                Text = "KR (국내장) 알림 허용 (토스트·텔레그램)",
                Location = new Point(16, 220),
                Size = new Size(272, 24),
                Font = new Font("Malgun Gothic", 9.0f, FontStyle.Bold),
                ForeColor = Color.FromArgb(120, 235, 175),
                Cursor = Cursors.Hand
            };
            _chkEnableUsAlerts = new CheckBox
            {
                Text = "US (미국장) 알림 허용 (토스트·텔레그램)",
                Location = new Point(296, 220),
                Size = new Size(276, 24),
                Font = new Font("Malgun Gothic", 9.0f, FontStyle.Bold),
                ForeColor = Color.FromArgb(125, 200, 255),
                Cursor = Cursors.Hand
            };

            // (4) 토큰 안심 가이드 박스
            var lblTokenTip = new Label
            {
                Text = "💡 [토큰 안심 가이드]\n" +
                       "• 시세 동기화 및 주도주 레이더 감시는 네이버 금융 기반으로 Gemini AI 토큰 소모가 전혀 없습니다.\n" +
                       "• AI 종합진단은 사용자가 상단 [AI 참모 진단] 버튼을 직접 클릭하거나 종목을 더블클릭할 때만\n" +
                       "  실행됩니다. (자동 주기 호출 없음 · 마지막 종합진단은 [부가 도구]에서 언제든 다시 볼 수 있습니다.)\n" +
                       "• 창이 최소화되거나 다른 탭으로 전환 시 그래픽 연산은 중지되고 초절전 감시만 작동합니다.",
                Location = new Point(16, 250),
                Size = new Size(556, 86),
                BackColor = Color.FromArgb(24, 30, 44),
                ForeColor = Color.FromArgb(160, 205, 240),
                Font = new Font("Segoe UI", 8.2f),
                BorderStyle = BorderStyle.FixedSingle,
                Padding = new Padding(8, 6, 8, 6)
            };

            grpSync.Controls.Add(lblTokenTip);
            grpSync.Controls.Add(_chkEnableUsAlerts);
            grpSync.Controls.Add(_chkEnableKrAlerts);
            grpSync.Controls.Add(_chkAutoWatchlistReconcile);
            grpSync.Controls.Add(_chkAutoMarketSwitch);
            grpSync.Controls.Add(_chkEnableLeaderRadarAlert);
            grpSync.Controls.Add(_chkEnablePriceAlert);
            grpSync.Controls.Add(_cboPriceInterval);
            grpSync.Controls.Add(lblPriceInterval);
            grpSync.Controls.Add(_chkAutoPriceSync);

            // 3. 그룹 2: 점수 산출 가이드 및 외부 연동 바로가기
            var grpDocs = new GroupBox
            {
                Text = "📖 점수 산출 기준 및 연동 설정 바로가기",
                Location = new Point(5, 425),
                Size = new Size(590, 140),
                ForeColor = Color.FromArgb(255, 205, 110),
                Font = new Font("Malgun Gothic", 9.5f, FontStyle.Bold),
                Padding = new Padding(14)
            };

            _btnScoreHelp = CreateButton("❓ 4대 진단 종합점수 산출 기준 열기", Color.FromArgb(20, 45, 65), Color.FromArgb(0, 216, 255), Color.FromArgb(220, 245, 255));
            _btnScoreHelp.Location = new Point(16, 30);
            _btnScoreHelp.Size = new Size(310, 36);
            _btnScoreHelp.Font = new Font("Malgun Gothic", 9.2f, FontStyle.Bold);
            _btnScoreHelp.Click += (s, e) =>
            {
                using (var dlg = new StockScoreHelpDialog())
                {
                    dlg.ShowDialog(this);
                }
            };

            var lblHelpDesc = new Label
            {
                Text = "(차트·뉴스·손익비·종합점수 공식 및 타이밍 안전벨트 가이드)",
                Location = new Point(334, 38),
                Size = new Size(245, 22),
                Font = new Font("Segoe UI", 8.2f),
                ForeColor = Color.FromArgb(160, 175, 195)
            };

            _btnKbSetting = CreateButton("KB증권 API 설정", Color.FromArgb(38, 30, 20), Color.FromArgb(255, 180, 50), Color.FromArgb(255, 235, 190));
            _btnKbSetting.Location = new Point(16, 80);
            _btnKbSetting.Size = new Size(180, 34);
            _btnKbSetting.Font = new Font("Malgun Gothic", 8.8f);
            _btnKbSetting.Click += (s, e) =>
            {
                using (var dlg = new KbSecSettingDialog())
                {
                    dlg.ShowDialog(this);
                }
            };

            _btnGeminiSetting = CreateButton("🔑 Gemini API Key 관리", Color.FromArgb(24, 36, 52), Color.FromArgb(100, 190, 255), Color.FromArgb(215, 235, 255));
            _btnGeminiSetting.Location = new Point(206, 80);
            _btnGeminiSetting.Size = new Size(180, 34);
            _btnGeminiSetting.Font = new Font("Malgun Gothic", 8.8f);
            _btnGeminiSetting.Click += (s, e) =>
            {
                using (var form = new GateHelper.MysteryTime.MysteryApiKeyForm(GeminiRiskAdvisorService.GetApiKey()))
                {
                    form.ShowDialog(this);
                }
            };

            grpDocs.Controls.Add(_btnGeminiSetting);
            grpDocs.Controls.Add(_btnKbSetting);
            grpDocs.Controls.Add(lblHelpDesc);
            grpDocs.Controls.Add(_btnScoreHelp);

            // 3-2. 그룹 3: 스마트폰 실시간 푸시 알림 설정 (텔레그램 봇)
            var grpMobilePush = new GroupBox
            {
                Text = "📱 스마트폰 실시간 푸시 알림 (텔레그램 봇)",
                Location = new Point(5, 575),
                Size = new Size(590, 140),
                ForeColor = Color.FromArgb(0, 230, 150),
                Font = new Font("Malgun Gothic", 9.5f, FontStyle.Bold),
                Padding = new Padding(14)
            };

            _chkEnableMobilePush = new CheckBox
            {
                Text = "실시간 가격·타점 알림 발생 시 내 스마트폰으로 즉시 푸시 전송",
                Location = new Point(16, 26),
                Size = new Size(460, 24),
                Font = new Font("Malgun Gothic", 9f),
                ForeColor = Color.FromArgb(235, 245, 255),
                Cursor = Cursors.Hand
            };

            var lblTgToken = new Label
            {
                Text = "텔레그램 토큰:",
                Location = new Point(16, 60),
                Size = new Size(105, 22),
                Font = new Font("Malgun Gothic", 8.8f),
                ForeColor = Color.FromArgb(190, 205, 225)
            };
            _txtTelegramToken = new TextBox
            {
                Location = new Point(125, 57),
                Size = new Size(445, 24),
                BackColor = Color.FromArgb(28, 34, 48),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.8f)
            };

            var lblTgChat = new Label
            {
                Text = "내 채팅방 ID:",
                Location = new Point(16, 94),
                Size = new Size(105, 22),
                Font = new Font("Malgun Gothic", 8.8f),
                ForeColor = Color.FromArgb(190, 205, 225)
            };
            _txtTelegramChatId = new TextBox
            {
                Location = new Point(125, 91),
                Size = new Size(165, 24),
                BackColor = Color.FromArgb(28, 34, 48),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.8f)
            };

            _btnDetectChatId = CreateButton("🔍 내 ID 자동 찾기", Color.FromArgb(18, 48, 72), Color.FromArgb(0, 195, 255), Color.FromArgb(180, 240, 255));
            _btnDetectChatId.Location = new Point(298, 90);
            _btnDetectChatId.Size = new Size(135, 27);
            _btnDetectChatId.Font = new Font("Malgun Gothic", 8.5f, FontStyle.Bold);
            _btnDetectChatId.Click += async (s, e) =>
            {
                _btnDetectChatId.Enabled = false;
                _btnDetectChatId.Text = "탐색 중...";
                try
                {
                    var res = await MobilePushAlertService.DetectTelegramChatIdAsync(_txtTelegramToken.Text);
                    if (res.Ok)
                    {
                        _txtTelegramChatId.Text = res.ChatId;
                        MessageBox.Show($"[{res.DisplayName}] 님의 채팅방 ID({res.ChatId})를 자동으로 찾았습니다!\n이제 우측 [테스트 발송]을 눌러 휴대폰 수신을 확인해보세요.",
                            "Chat ID 탐지 성공", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    else
                    {
                        MessageBox.Show(res.Error, "Chat ID 탐지 실패", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                finally
                {
                    _btnDetectChatId.Enabled = true;
                    _btnDetectChatId.Text = "🔍 내 ID 자동 찾기";
                }
            };

            _btnTestPush = CreateButton("🔔 테스트 발송", Color.FromArgb(20, 56, 40), Color.FromArgb(0, 220, 130), Color.FromArgb(190, 255, 220));
            _btnTestPush.Location = new Point(440, 90);
            _btnTestPush.Size = new Size(130, 27);
            _btnTestPush.Font = new Font("Malgun Gothic", 8.5f, FontStyle.Bold);
            _btnTestPush.Click += async (s, e) =>
            {
                _btnTestPush.Enabled = false;
                _btnTestPush.Text = "발송 중...";
                try
                {
                    string testMsg = "✅ [StockAdvisor 주식 리스크 참모]\n스마트폰 실시간 알림 연동 테스트에 성공했습니다!";
                    if (string.IsNullOrWhiteSpace(_txtTelegramToken.Text) || string.IsNullOrWhiteSpace(_txtTelegramChatId.Text))
                    {
                        MessageBox.Show("먼저 텔레그램 토큰을 입력하고 [내 ID 자동 찾기]를 눌러주세요.", "입력 필요", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }

                    var tg = await MobilePushAlertService.SendTelegramAsync(_txtTelegramToken.Text, _txtTelegramChatId.Text, testMsg);
                    if (tg.Ok)
                    {
                        MessageBox.Show("휴대폰 텔레그램으로 테스트 알림을 발송했습니다! 스마트폰을 확인해 주세요.", "테스트 발송 성공", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    else
                    {
                        MessageBox.Show($"발송 중 오류가 발생했습니다:\n• 텔레그램 오류: {tg.Error}", "발송 오류", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                finally
                {
                    _btnTestPush.Enabled = true;
                    _btnTestPush.Text = "🔔 테스트 발송";
                }
            };

            grpMobilePush.Controls.AddRange(new Control[]
            {
                _chkEnableMobilePush, lblTgToken, _txtTelegramToken,
                lblTgChat, _txtTelegramChatId, _btnDetectChatId, _btnTestPush
            });

            // 3-3. 그룹 4: [Muse CS / CT-3] 매매 위탁수수료율 설정 (KR/US 편도 %)
            var grpFees = new GroupBox
            {
                Text = "💸 매매 위탁수수료율 설정 (편도 % · 매수/매도 예수금·복기 자동 반영)",
                Location = new Point(5, 722),
                Size = new Size(590, 82),
                ForeColor = Color.FromArgb(255, 210, 110),
                Font = new Font("Malgun Gothic", 9.2f, FontStyle.Bold),
                Padding = new Padding(12)
            };

            var lblKrFee = new Label
            {
                Text = "국내(KR) 수수료율(%):",
                Location = new Point(16, 27),
                Size = new Size(140, 22),
                Font = new Font("Malgun Gothic", 8.8f),
                ForeColor = Color.FromArgb(215, 228, 245)
            };
            _numKrCommissionRate = new NumericUpDown
            {
                Location = new Point(160, 24),
                Size = new Size(92, 24),
                DecimalPlaces = 4,
                Increment = 0.005m,
                Minimum = 0m,
                Maximum = 5m,
                Value = TradeCostHelper.DefaultKrCommissionRatePct,
                BackColor = Color.FromArgb(28, 34, 48),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f)
            };

            var lblUsFee = new Label
            {
                Text = "미국(US) 수수료율(%):",
                Location = new Point(280, 27),
                Size = new Size(140, 22),
                Font = new Font("Malgun Gothic", 8.8f),
                ForeColor = Color.FromArgb(215, 228, 245)
            };
            _numUsCommissionRate = new NumericUpDown
            {
                Location = new Point(424, 24),
                Size = new Size(92, 24),
                DecimalPlaces = 4,
                Increment = 0.01m,
                Minimum = 0m,
                Maximum = 5m,
                Value = TradeCostHelper.DefaultUsCommissionRatePct,
                BackColor = Color.FromArgb(28, 34, 48),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f)
            };

            var lblFeeGuide = new Label
            {
                Text = "※ 기본값(KR 0.015% / US 0.25%)은 일반 온라인 표준입니다. 실제 사용 중인 증권사(HTS) 계좌 요율에 맞춰 조정하세요.",
                Location = new Point(16, 54),
                Size = new Size(560, 20),
                Font = new Font("Malgun Gothic", 8.0f),
                ForeColor = Color.FromArgb(165, 185, 210)
            };

            grpFees.Controls.AddRange(new Control[]
            {
                lblKrFee, _numKrCommissionRate, lblUsFee, _numUsCommissionRate, lblFeeGuide
            });

            // 4. 하단 버튼 바
            var pnlBottom = new Panel
            {
                Location = new Point(5, 810),
                Size = new Size(590, 44)
            };

            _btnSave = CreateButton("설정 저장 (OK)", Color.FromArgb(16, 56, 40), Color.FromArgb(0, 230, 118), Color.FromArgb(220, 255, 235));
            _btnSave.Location = new Point(360, 4);
            _btnSave.Size = new Size(125, 36);
            _btnSave.Font = new Font("Malgun Gothic", 9.2f, FontStyle.Bold);
            _btnSave.Click += BtnSave_Click;

            _btnCancel = CreateButton("닫기", Color.FromArgb(35, 42, 54), Color.FromArgb(70, 85, 110), Color.FromArgb(200, 215, 230));
            _btnCancel.Location = new Point(495, 4);
            _btnCancel.Size = new Size(90, 36);
            _btnCancel.Font = new Font("Malgun Gothic", 9.2f);
            _btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };

            pnlBottom.Controls.Add(_btnCancel);
            pnlBottom.Controls.Add(_btnSave);

            // 메인 패널에 배치
            pnlMain.Controls.Add(pnlBottom);
            pnlMain.Controls.Add(grpFees);
            pnlMain.Controls.Add(grpMobilePush);
            pnlMain.Controls.Add(grpDocs);
            pnlMain.Controls.Add(grpSync);
            pnlMain.Controls.Add(lblSubtitle);
            pnlMain.Controls.Add(lblTitle);

            Controls.Add(pnlMain);
            AcceptButton = _btnSave;
            CancelButton = _btnCancel;
        }

        private void LoadConfigToUi()
        {
            _chkAutoPriceSync.Checked = _portfolio.AutoPriceSyncEnabled;
            SelectComboInterval(_cboPriceInterval, _portfolio.PriceSyncIntervalMinutes, defaultIndex: 1); // 기본 5분

            _chkEnablePriceAlert.Checked = _portfolio.EnablePriceTouchAlert;
            _chkEnableLeaderRadarAlert.Checked = _portfolio.EnableLeaderRadarAutoAlert;
            _chkAutoMarketSwitch.Checked = _portfolio.EnableAutoMarketSwitchForAlerts;
            _chkAutoWatchlistReconcile.Checked = _portfolio.EnableAutoWatchlistReconcile;

            var appOpts = Util_Option.LoadUserOptions();
            _chkEnableKrAlerts.Checked = appOpts.EnableKrAlerts;
            _chkEnableUsAlerts.Checked = appOpts.EnableUsAlerts;
            _numKrCommissionRate.Value = TradeCostHelper.ClampRate(appOpts.KrCommissionRatePct);
            _numUsCommissionRate.Value = TradeCostHelper.ClampRate(appOpts.UsCommissionRatePct);

            _chkEnableMobilePush.Checked = _portfolio.EnableMobilePushAlert;
            _txtTelegramToken.Text = _portfolio.TelegramBotToken ?? string.Empty;
            _txtTelegramChatId.Text = _portfolio.TelegramChatId ?? string.Empty;
        }

        private void SelectComboInterval(ComboBox cbo, int minutes, int defaultIndex)
        {
            for (int i = 0; i < cbo.Items.Count; i++)
            {
                string text = cbo.Items[i].ToString();
                if (text.StartsWith($"{minutes}분"))
                {
                    cbo.SelectedIndex = i;
                    return;
                }
            }
            cbo.SelectedIndex = (defaultIndex >= 0 && defaultIndex < cbo.Items.Count) ? defaultIndex : 0;
        }

        private int ParseComboInterval(ComboBox cbo, int defaultMinutes)
        {
            if (cbo.SelectedItem == null) return defaultMinutes;
            string text = cbo.SelectedItem.ToString();
            string digits = string.Empty;
            foreach (char c in text)
            {
                if (char.IsDigit(c)) digits += c;
                else if (digits.Length > 0) break;
            }
            return int.TryParse(digits, out int val) && val > 0 ? val : defaultMinutes;
        }

        private void BtnSave_Click(object sender, EventArgs e)
        {
            _portfolio.AutoPriceSyncEnabled = _chkAutoPriceSync.Checked;
            _portfolio.PriceSyncIntervalMinutes = ParseComboInterval(_cboPriceInterval, 5);

            _portfolio.EnablePriceTouchAlert = _chkEnablePriceAlert.Checked;
            _portfolio.EnableLeaderRadarAutoAlert = _chkEnableLeaderRadarAlert.Checked;
            _portfolio.EnableAutoMarketSwitchForAlerts = _chkAutoMarketSwitch.Checked;
            _portfolio.EnableAutoWatchlistReconcile = _chkAutoWatchlistReconcile.Checked;

            try
            {
                var appOpts = Util_Option.LoadUserOptions();
                appOpts.EnableKrAlerts = _chkEnableKrAlerts.Checked;
                appOpts.EnableUsAlerts = _chkEnableUsAlerts.Checked;
                appOpts.KrCommissionRatePct = TradeCostHelper.ClampRate(_numKrCommissionRate.Value);
                appOpts.UsCommissionRatePct = TradeCostHelper.ClampRate(_numUsCommissionRate.Value);
                Util_Option.SaveUserOptions(appOpts);
            }
            catch { }

            _portfolio.EnableMobilePushAlert = _chkEnableMobilePush.Checked;
            _portfolio.TelegramBotToken = _txtTelegramToken.Text.Trim();
            _portfolio.TelegramChatId = _txtTelegramChatId.Text.Trim();

            OptionsChanged = true;
            DialogResult = DialogResult.OK;
            Close();
        }

        private Button CreateButton(string text, Color bg, Color borderColor, Color foreColor)
        {
            var btn = new Button
            {
                Text = text,
                BackColor = bg,
                ForeColor = foreColor,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderColor = borderColor;
            btn.FlatAppearance.BorderSize = 1;
            return btn;
        }
    }
}
