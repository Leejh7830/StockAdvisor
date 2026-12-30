using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;

namespace GateHelper.StockAdvisor.Toss
{
    /// <summary>
    /// [Muse CX] 토스증권 Open API 전용 격리 폼 (0단계 조회 전용 · Read-Only)
    /// - 키 입력(DPAPI 암호화), 연결 테스트, 계좌·수수료 조회, 잔고/예수금 대조(KRW/USD 분리),
    ///   조건주문(OCO) 만료·미보호 점검, 주문/체결 조회를 한 폼에 격리.
    /// - 1단계 실주문 경로는 사용자 별도 승인 전까지 미포함/잠금 상태 유지.
    /// </summary>
    public class TossIntegrationForm : Form
    {
        private readonly MarketRegion _activeMarket;
        private readonly Func<MarketRegion, PortfolioData> _getLocalPortfolio;
        private readonly Action<MarketRegion, PortfolioData> _saveAndRefreshLocalPortfolio;
        private readonly Action _onOptionsUpdated;

        private TossApiClient _client;
        private TossApiConfig _config;
        private TossReadOnlySnapshot _snapshot;

        // 상단 상태 배너
        private Label _lblStageBadge;
        private Label _lblKillSwitchBadge;
        private Label _lblConnStatus;
        private Label _lblAlertBanner;

        // 탭 1: 키 설정 & 연결 테스트
        private TextBox _txtClientId;
        private TextBox _txtClientSecret;
        private CheckBox _chkShowSecret;
        private ComboBox _cboAccounts;
        private Button _btnSaveKey;
        private Button _btnTestConnect;
        private Button _btnResetCircuit;
        private Label _lblCommissionInfo;
        private Button _btnApplyCommission;
        private Label _lblKeyLoadNotice;

        // 탭 2: 잔고 & 예수금 대조 (CW-4)
        private Label _lblKrwCash;
        private Label _lblUsdCash;
        private ComboBox _cboDiffMarket;
        private CheckBox _chkSyncCash;
        private Button _btnRefreshAll;
        private Button _btnApplySync;
        private ListView _lvDiff;

        // 탭 3: 조건주문(OCO) & 주문/체결 (CW-3)
        private Label _lblConditionalWarn;
        private ListView _lvConditional;
        private ComboBox _cboOrderStatus;
        private ListView _lvOrders;

        private bool _isBusy;

        public TossIntegrationForm(
            MarketRegion activeMarket,
            Func<MarketRegion, PortfolioData> getLocalPortfolio,
            Action<MarketRegion, PortfolioData> saveAndRefreshLocalPortfolio,
            Action onOptionsUpdated = null)
        {
            _activeMarket = activeMarket;
            _getLocalPortfolio = getLocalPortfolio;
            _saveAndRefreshLocalPortfolio = saveAndRefreshLocalPortfolio;
            _onOptionsUpdated = onOptionsUpdated;

            var loaded = TossApiClient.LoadConfig();
            _config = loaded.Config;
            _client = new TossApiClient(_config);

            InitializeUi();
            BindConfigToUi(loaded.FileExists, loaded.LoadError);
        }

        private void InitializeUi()
        {
            this.Text = "🏦 토스증권 Open API 연동 (0단계 조회 전용 · 격리 테스트 폼)";
            this.Size = new Size(1040, 740);
            this.MinimumSize = new Size(920, 640);
            this.StartPosition = FormStartPosition.CenterParent;
            this.BackColor = Color.FromArgb(18, 22, 32);
            this.ForeColor = Color.FromArgb(230, 238, 248);
            this.Font = new Font("Malgun Gothic", 9f);

            // 1. 상단 상태 바
            var pnlHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = 74,
                BackColor = Color.FromArgb(24, 30, 44),
                Padding = new Padding(14, 10, 14, 8)
            };

            _lblStageBadge = new Label
            {
                Text = "🔒 0단계: 조회 전용 (실주문 미승인 · 차단)",
                AutoSize = true,
                Location = new Point(14, 10),
                BackColor = Color.FromArgb(30, 64, 96),
                ForeColor = Color.FromArgb(150, 225, 255),
                Font = new Font("Malgun Gothic", 9f, FontStyle.Bold),
                Padding = new Padding(8, 3, 8, 3)
            };

            _lblKillSwitchBadge = new Label
            {
                Text = "🛑 주문 긴급 정지: 잠금 (0단계)",
                AutoSize = true,
                Location = new Point(295, 10),
                BackColor = Color.FromArgb(88, 30, 36),
                ForeColor = Color.FromArgb(255, 185, 185),
                Font = new Font("Malgun Gothic", 9f, FontStyle.Bold),
                Padding = new Padding(8, 3, 8, 3)
            };

            _lblConnStatus = new Label
            {
                Text = "⚪ 미연결",
                AutoSize = true,
                Location = new Point(525, 13),
                ForeColor = Color.FromArgb(185, 198, 215),
                Font = new Font("Malgun Gothic", 9f, FontStyle.Bold)
            };

            _lblAlertBanner = new Label
            {
                Text = "안내: API 키는 Windows DPAPI로 _meta/toss_api_config.dat에 암호화 저장되며, 허용 IP가 등록된 PC에서만 통신됩니다.",
                Location = new Point(14, 42),
                Size = new Size(990, 22),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                ForeColor = Color.FromArgb(165, 190, 220),
                Font = new Font("Malgun Gothic", 8.5f)
            };

            pnlHeader.Controls.AddRange(new Control[] { _lblStageBadge, _lblKillSwitchBadge, _lblConnStatus, _lblAlertBanner });

            // 2. 메인 탭 컨트롤
            var tabs = new TabControl
            {
                Dock = DockStyle.Fill,
                Font = new Font("Malgun Gothic", 9.2f, FontStyle.Bold)
            };

            var tabSetup = new TabPage("🔑 1. 키 설정 · 연결 테스트") { BackColor = Color.FromArgb(20, 25, 36), Padding = new Padding(14) };
            var tabDiff = new TabPage("📊 2. 잔고 · 예수금 대조 (Diff)") { BackColor = Color.FromArgb(20, 25, 36), Padding = new Padding(12) };
            var tabOrders = new TabPage("🛡️ 3. 조건주문(OCO) · 주문/체결") { BackColor = Color.FromArgb(20, 25, 36), Padding = new Padding(12) };

            BuildSetupTab(tabSetup);
            BuildDiffTab(tabDiff);
            BuildOrdersTab(tabOrders);

            tabs.TabPages.AddRange(new[] { tabSetup, tabDiff, tabOrders });

            this.Controls.Add(tabs);
            this.Controls.Add(pnlHeader);
        }

        private void BuildSetupTab(TabPage tab)
        {
            var grpAuth = new GroupBox
            {
                Text = "토스증권 Open API 인증 (DPAPI 암호화 · 토큰 메모리 전용)",
                Location = new Point(14, 14),
                Size = new Size(960, 210),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                ForeColor = Color.FromArgb(130, 210, 255)
            };

            var lblId = new Label { Text = "Client ID:", Location = new Point(18, 34), Size = new Size(105, 22), ForeColor = Color.White };
            _txtClientId = new TextBox
            {
                Location = new Point(128, 30),
                Size = new Size(460, 26),
                BackColor = Color.FromArgb(28, 35, 50),
                ForeColor = Color.White,
                Font = new Font("Consolas", 9.5f)
            };

            var lblSecret = new Label { Text = "Client Secret:", Location = new Point(18, 70), Size = new Size(105, 22), ForeColor = Color.White };
            _txtClientSecret = new TextBox
            {
                Location = new Point(128, 66),
                Size = new Size(460, 26),
                UseSystemPasswordChar = true,
                BackColor = Color.FromArgb(28, 35, 50),
                ForeColor = Color.White,
                Font = new Font("Consolas", 9.5f)
            };

            _chkShowSecret = new CheckBox
            {
                Text = "표시",
                Location = new Point(598, 69),
                AutoSize = true,
                ForeColor = Color.FromArgb(180, 195, 215)
            };
            _chkShowSecret.CheckedChanged += (s, e) => _txtClientSecret.UseSystemPasswordChar = !_chkShowSecret.Checked;

            _btnSaveKey = CreateButton("💾 DPAPI 암호화 저장", Color.FromArgb(28, 68, 110), Color.White);
            _btnSaveKey.Location = new Point(128, 106);
            _btnSaveKey.Size = new Size(165, 32);
            _btnSaveKey.Click += (s, e) => SaveCredentials();

            _btnTestConnect = CreateButton("🔗 연결 테스트 & 전체 조회", Color.FromArgb(24, 96, 68), Color.White);
            _btnTestConnect.Location = new Point(304, 106);
            _btnTestConnect.Size = new Size(205, 32);
            _btnTestConnect.Click += async (s, e) => await RefreshSnapshotAsync();

            _btnResetCircuit = CreateButton("🔓 잠금 해제", Color.FromArgb(110, 68, 24), Color.White);
            _btnResetCircuit.Location = new Point(520, 106);
            _btnResetCircuit.Size = new Size(115, 32);
            _btnResetCircuit.Click += (s, e) =>
            {
                _client.ResetCircuitBreaker();
                SetStatus("⚪ 잠금 해제됨 — 다시 연결 테스트를 눌러 주세요.", Color.FromArgb(180, 220, 255));
            };

            _lblKeyLoadNotice = new Label
            {
                Text = "저장 경로: _meta/toss_api_config.dat (현재 Windows 사용자 DPAPI 암호화 · Git 차단)",
                Location = new Point(128, 148),
                Size = new Size(800, 44),
                ForeColor = Color.FromArgb(155, 175, 200),
                Font = new Font("Malgun Gothic", 8.3f)
            };

            grpAuth.Controls.AddRange(new Control[]
            {
                lblId, _txtClientId, lblSecret, _txtClientSecret, _chkShowSecret,
                _btnSaveKey, _btnTestConnect, _btnResetCircuit, _lblKeyLoadNotice
            });

            // 계좌 및 수수료 그룹 (CV-4)
            var grpAccount = new GroupBox
            {
                Text = "연결 계좌 · 실제 수수료율 동기화 (GET /api/v1/accounts, /commissions)",
                Location = new Point(14, 236),
                Size = new Size(960, 130),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                ForeColor = Color.FromArgb(255, 210, 110)
            };

            var lblAcc = new Label { Text = "종합매매 계좌:", Location = new Point(18, 34), Size = new Size(105, 22), ForeColor = Color.White };
            _cboAccounts = new ComboBox
            {
                Location = new Point(128, 30),
                Size = new Size(340, 26),
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(28, 35, 50),
                ForeColor = Color.White
            };
            _cboAccounts.SelectedIndexChanged += (s, e) =>
            {
                if (_cboAccounts.SelectedItem is TossAccountInfo acc)
                {
                    _config.SelectedAccountSeq = acc.AccountSeq;
                    TossApiClient.SaveConfig(_config, out _);
                }
            };

            _lblCommissionInfo = new Label
            {
                Text = "수수료율: 아직 조회되지 않았습니다. [연결 테스트 & 전체 조회]를 눌러 주세요.",
                Location = new Point(128, 70),
                Size = new Size(560, 42),
                ForeColor = Color.FromArgb(215, 230, 245),
                Font = new Font("Malgun Gothic", 8.8f)
            };

            _btnApplyCommission = CreateButton("💸 계좌 수수료율 옵션에 적용", Color.FromArgb(72, 58, 128), Color.White);
            _btnApplyCommission.Location = new Point(700, 66);
            _btnApplyCommission.Size = new Size(230, 32);
            _btnApplyCommission.Enabled = false;
            _btnApplyCommission.Click += (s, e) => ApplyCommissionsToOptions();

            grpAccount.Controls.AddRange(new Control[] { lblAcc, _cboAccounts, _lblCommissionInfo, _btnApplyCommission });

            // 1단계 예정 안전 한도 미리보기 (읽기 전용)
            var grpGuard = new GroupBox
            {
                Text = "1단계 반자동 예정 안전 한도 (현재 0단계에서는 실주문 비활성 · 참고 표시)",
                Location = new Point(14, 380),
                Size = new Size(960, 145),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                ForeColor = Color.FromArgb(180, 195, 215)
            };

            var lblGuardText = new Label
            {
                Location = new Point(18, 28),
                Size = new Size(920, 104),
                ForeColor = Color.FromArgb(190, 205, 225),
                Font = new Font("Malgun Gothic", 8.8f),
                Text =
                    "• 0단계(현재): 조회 전용(Read-Only). 실주문 및 조건주문 생성/수정/취소 API는 호출되지 않습니다.\n" +
                    "• 1단계 예정 한도 기본값: 종목당 1회 최대 KR 100,000원 / US $100 · 일일 총 매수 상한 KR 300,000원 / US $300 · 일일 최대 5회.\n" +
                    "• 토큰 1개 제약 대응(CW-1): 401 시 재발급은 1회만 수행하며, 반복 401 시 서킷 브레이커로 즉시 잠깁니다.\n" +
                    "• 허용 IP 변경 시(403): WTS 설정 > Open API > 허용 IP 관리에서 현재 PC의 공인 IP를 갱신한 뒤 [잠금 해제]하세요."
            };
            grpGuard.Controls.Add(lblGuardText);

            tab.Controls.AddRange(new Control[] { grpAuth, grpAccount, grpGuard });
        }

        private void BuildDiffTab(TabPage tab)
        {
            // 통화별 예수금 분리 표시 카드 (CW-4)
            var pnlCash = new Panel
            {
                Dock = DockStyle.Top,
                Height = 64,
                BackColor = Color.FromArgb(26, 33, 48),
                Padding = new Padding(12, 8, 12, 8)
            };

            _lblKrwCash = new Label
            {
                Text = "🇰🇷 KRW 예수금 — 토스 매수가능: 미조회  |  로컬 KR 예수금: -",
                Location = new Point(12, 8),
                Size = new Size(950, 22),
                ForeColor = Color.FromArgb(140, 230, 185),
                Font = new Font("Malgun Gothic", 9.2f, FontStyle.Bold)
            };

            _lblUsdCash = new Label
            {
                Text = "🇺🇸 USD 예수금 — 토스 매수가능: 미조회  |  로컬 US 예수금: -",
                Location = new Point(12, 34),
                Size = new Size(950, 22),
                ForeColor = Color.FromArgb(135, 205, 255),
                Font = new Font("Malgun Gothic", 9.2f, FontStyle.Bold)
            };

            pnlCash.Controls.AddRange(new Control[] { _lblKrwCash, _lblUsdCash });

            // 대조 툴바
            var pnlTools = new Panel
            {
                Dock = DockStyle.Top,
                Height = 44,
                Padding = new Padding(0, 6, 0, 6)
            };

            var lblFilter = new Label { Text = "시장:", Location = new Point(4, 12), AutoSize = true, ForeColor = Color.White };
            _cboDiffMarket = new ComboBox
            {
                Location = new Point(46, 8),
                Size = new Size(135, 26),
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(28, 35, 50),
                ForeColor = Color.White
            };
            _cboDiffMarket.Items.AddRange(new object[] { "전체 (KR + US)", "국내 (KR)", "미국 (US)" });
            _cboDiffMarket.SelectedIndex = 0;
            _cboDiffMarket.SelectedIndexChanged += (s, e) => RenderDiffList();

            _btnRefreshAll = CreateButton("🔄 토스 전체 조회", Color.FromArgb(24, 96, 68), Color.White);
            _btnRefreshAll.Location = new Point(195, 6);
            _btnRefreshAll.Size = new Size(145, 30);
            _btnRefreshAll.Click += async (s, e) => await RefreshSnapshotAsync();

            _chkSyncCash = new CheckBox
            {
                Text = "예수금도 함께 반영",
                Checked = true,
                Location = new Point(560, 11),
                AutoSize = true,
                ForeColor = Color.FromArgb(200, 220, 240)
            };

            _btnApplySync = CreateButton($"📥 {(_activeMarket == MarketRegion.US ? "US" : "KR")} 로컬에 토스 잔고 반영", Color.FromArgb(40, 82, 138), Color.White);
            _btnApplySync.Location = new Point(715, 6);
            _btnApplySync.Size = new Size(245, 30);
            _btnApplySync.Enabled = false;
            _btnApplySync.Click += (s, e) => ApplyTossSyncToActiveMarket();

            pnlTools.Controls.AddRange(new Control[] { lblFilter, _cboDiffMarket, _btnRefreshAll, _chkSyncCash, _btnApplySync });

            _lvDiff = CreateStyledListView();
            _lvDiff.Columns.Add("대조 상태", 160);
            _lvDiff.Columns.Add("시장", 55);
            _lvDiff.Columns.Add("종목코드", 85);
            _lvDiff.Columns.Add("종목명", 160);
            _lvDiff.Columns.Add("토스 수량", 80, HorizontalAlignment.Right);
            _lvDiff.Columns.Add("로컬 수량", 80, HorizontalAlignment.Right);
            _lvDiff.Columns.Add("토스 평단가", 100, HorizontalAlignment.Right);
            _lvDiff.Columns.Add("로컬 평단가", 100, HorizontalAlignment.Right);
            _lvDiff.Columns.Add("현재가", 95, HorizontalAlignment.Right);
            _lvDiff.Columns.Add("수익률", 75, HorizontalAlignment.Right);

            tab.Controls.Add(_lvDiff);
            tab.Controls.Add(pnlTools);
            tab.Controls.Add(pnlCash);
        }

        private void BuildOrdersTab(TabPage tab)
        {
            _lblConditionalWarn = new Label
            {
                Dock = DockStyle.Top,
                Height = 46,
                BackColor = Color.FromArgb(36, 30, 22),
                ForeColor = Color.FromArgb(255, 215, 130),
                Padding = new Padding(10, 6, 10, 6),
                Font = new Font("Malgun Gothic", 8.8f, FontStyle.Bold),
                Text = "🛡️ 조건주문(OCO) 점검: 조회 후 만료 임박(7일 이내) 및 조건주문 미보호 보유 종목을 자동 표시합니다."
            };

            var split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                SplitterDistance = 230,
                BackColor = Color.FromArgb(32, 38, 52)
            };

            // 상단: 조건주문(OCO) 현황
            var lblCondTitle = new Label
            {
                Dock = DockStyle.Top,
                Height = 26,
                Text = "📌 진행 중 조건주문 (OPEN — OCO / SINGLE / OTO · 앱 등록분 포함)",
                ForeColor = Color.FromArgb(145, 220, 255),
                Font = new Font("Malgun Gothic", 9f, FontStyle.Bold),
                Padding = new Padding(4, 4, 0, 0)
            };

            _lvConditional = CreateStyledListView();
            _lvConditional.Columns.Add("타입", 65);
            _lvConditional.Columns.Add("상태", 85);
            _lvConditional.Columns.Add("시장", 50);
            _lvConditional.Columns.Add("종목", 85);
            _lvConditional.Columns.Add("수량", 65, HorizontalAlignment.Right);
            _lvConditional.Columns.Add("1차(익절) 트리거/지정가", 175, HorizontalAlignment.Right);
            _lvConditional.Columns.Add("2차(손절) 트리거/지정가", 175, HorizontalAlignment.Right);
            _lvConditional.Columns.Add("만료일", 95);
            _lvConditional.Columns.Add("만료 점검", 145);

            split.Panel1.Controls.Add(_lvConditional);
            split.Panel1.Controls.Add(lblCondTitle);

            // 하단: 주문 및 체결 내역
            var pnlOrderBar = new Panel { Dock = DockStyle.Top, Height = 34 };
            var lblOrdTitle = new Label
            {
                Text = "🧾 주문 · 체결 내역:",
                Location = new Point(4, 8),
                AutoSize = true,
                ForeColor = Color.FromArgb(145, 220, 255),
                Font = new Font("Malgun Gothic", 9f, FontStyle.Bold)
            };
            _cboOrderStatus = new ComboBox
            {
                Location = new Point(140, 4),
                Size = new Size(165, 24),
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(28, 35, 50),
                ForeColor = Color.White
            };
            _cboOrderStatus.Items.AddRange(new object[] { "진행 중 (OPEN)", "종료/체결 (CLOSED)" });
            _cboOrderStatus.SelectedIndex = 1;
            _cboOrderStatus.SelectedIndexChanged += (s, e) => RenderOrdersList();

            pnlOrderBar.Controls.AddRange(new Control[] { lblOrdTitle, _cboOrderStatus });

            _lvOrders = CreateStyledListView();
            _lvOrders.Columns.Add("상태", 105);
            _lvOrders.Columns.Add("방향", 55);
            _lvOrders.Columns.Add("종목", 85);
            _lvOrders.Columns.Add("유형", 75);
            _lvOrders.Columns.Add("주문수량", 75, HorizontalAlignment.Right);
            _lvOrders.Columns.Add("체결수량", 75, HorizontalAlignment.Right);
            _lvOrders.Columns.Add("평균체결가", 100, HorizontalAlignment.Right);
            _lvOrders.Columns.Add("수수료", 80, HorizontalAlignment.Right);
            _lvOrders.Columns.Add("세금", 80, HorizontalAlignment.Right);
            _lvOrders.Columns.Add("주문시각", 155);

            split.Panel2.Controls.Add(_lvOrders);
            split.Panel2.Controls.Add(pnlOrderBar);

            tab.Controls.Add(split);
            tab.Controls.Add(_lblConditionalWarn);
        }

        private void BindConfigToUi(bool fileExists, string loadError)
        {
            _txtClientId.Text = _config.ClientId ?? string.Empty;
            _txtClientSecret.Text = _config.ClientSecret ?? string.Empty;

            if (!string.IsNullOrWhiteSpace(loadError))
            {
                _lblKeyLoadNotice.Text = $"⚠ 기존 DPAPI 설정 로드 오류: {loadError} (키를 다시 입력해 저장하세요)";
                _lblKeyLoadNotice.ForeColor = Color.FromArgb(255, 165, 110);
            }
            else if (fileExists && _config.IsConfigured)
            {
                _lblKeyLoadNotice.Text = "✅ DPAPI 암호화 키가 로드되었습니다. [연결 테스트 & 전체 조회]를 눌러 계좌를 확인하세요.";
                _lblKeyLoadNotice.ForeColor = Color.FromArgb(130, 230, 175);
            }

            UpdateLocalCashDisplayOnly();
        }

        private void SaveCredentials()
        {
            string id = _txtClientId.Text.Trim();
            string secret = _txtClientSecret.Text.Trim();
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(secret))
            {
                MessageBox.Show(this, "Client ID와 Client Secret을 모두 입력해 주세요.", "입력 필요", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _config.ClientId = id;
            _config.ClientSecret = secret;
            _config.OrderEnabled = false;

            if (!TossApiClient.SaveConfig(_config, out string err))
            {
                MessageBox.Show(this, $"DPAPI 암호화 저장 실패:\n{err}", "저장 실패", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            _client.UpdateConfig(_config);
            _lblKeyLoadNotice.Text = "✅ DPAPI 암호화 저장 완료 (_meta/toss_api_config.dat). 이제 [연결 테스트 & 전체 조회]를 실행하세요.";
            _lblKeyLoadNotice.ForeColor = Color.FromArgb(130, 230, 175);
            SetStatus("⚪ 키 저장 완료 — 연결 테스트 대기", Color.FromArgb(180, 220, 255));
        }

        private async Task RefreshSnapshotAsync()
        {
            if (_isBusy) return;

            // 입력창 값이 바뀌어 있으면 메모리 설정에 즉시 반영
            if (!string.IsNullOrWhiteSpace(_txtClientId.Text) && !string.IsNullOrWhiteSpace(_txtClientSecret.Text))
            {
                if (_config.ClientId != _txtClientId.Text.Trim() || _config.ClientSecret != _txtClientSecret.Text.Trim())
                {
                    _config.ClientId = _txtClientId.Text.Trim();
                    _config.ClientSecret = _txtClientSecret.Text.Trim();
                    _client.UpdateConfig(_config);
                }
            }

            if (!_client.IsConfigured)
            {
                MessageBox.Show(this, "먼저 1번 탭에서 토스증권 Open API Client ID와 Secret을 입력하고 저장해 주세요.", "API 키 필요", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            SetBusy(true);
            SetStatus("⏳ 토스 Open API 연결 및 계좌 조회 중...", Color.FromArgb(255, 225, 130));

            try
            {
                // 1. 계좌 목록 조회
                var accRes = await _client.GetAccountsAsync();
                if (!accRes.IsSuccess)
                {
                    HandleApiFailure(accRes.ErrorMessage, accRes.IsIpBlocked, accRes.IsAuthCircuitOpen);
                    return;
                }

                var accounts = accRes.Data ?? new List<TossAccountInfo>();
                if (accounts.Count == 0)
                {
                    SetStatus("🟠 조회 가능한 종합매매 계좌가 없습니다.", Color.FromArgb(255, 190, 110));
                    return;
                }

                _cboAccounts.Items.Clear();
                foreach (var a in accounts) _cboAccounts.Items.Add(a);

                var activeAcc = accounts.FirstOrDefault(a => a.AccountSeq == _config.SelectedAccountSeq) ?? accounts[0];
                _cboAccounts.SelectedItem = activeAcc;
                _config.SelectedAccountSeq = activeAcc.AccountSeq;
                TossApiClient.SaveConfig(_config, out _);

                string seq = activeAcc.AccountSeq;

                // 2. 잔고·예수금(KRW/USD)·수수료·조건주문·주문내역 순차/병렬 조회 (Rate Limit 여유)
                var holdingsTask = _client.GetHoldingsAsync(seq);
                var krwTask = _client.GetBuyingPowerAsync(seq, "KRW");
                var usdTask = _client.GetBuyingPowerAsync(seq, "USD");
                var commTask = _client.GetCommissionsAsync(seq);
                var condTask = _client.GetConditionalOrdersAsync(seq, "OPEN");
                var openOrdTask = _client.GetOrdersAsync(seq, "OPEN");
                var closedOrdTask = _client.GetOrdersAsync(seq, "CLOSED", 30);

                await Task.WhenAll(holdingsTask, krwTask, usdTask, commTask, condTask, openOrdTask, closedOrdTask);

                if (!holdingsTask.Result.IsSuccess)
                {
                    HandleApiFailure(holdingsTask.Result.ErrorMessage, holdingsTask.Result.IsIpBlocked, holdingsTask.Result.IsAuthCircuitOpen);
                    return;
                }

                _snapshot = new TossReadOnlySnapshot
                {
                    Accounts = accounts,
                    ActiveAccountSeq = seq,
                    Holdings = holdingsTask.Result.Data ?? new List<TossHoldingItem>(),
                    KrwBuyingPower = krwTask.Result.IsSuccess ? krwTask.Result.Data : null,
                    UsdBuyingPower = usdTask.Result.IsSuccess ? usdTask.Result.Data : null,
                    Commissions = commTask.Result.IsSuccess ? (commTask.Result.Data ?? new List<TossCommissionInfo>()) : new List<TossCommissionInfo>(),
                    OpenConditionalOrders = condTask.Result.IsSuccess ? (condTask.Result.Data ?? new List<TossConditionalOrderSummary>()) : new List<TossConditionalOrderSummary>(),
                    OpenOrders = openOrdTask.Result.IsSuccess ? (openOrdTask.Result.Data ?? new List<TossOrderSummary>()) : new List<TossOrderSummary>(),
                    ClosedOrders = closedOrdTask.Result.IsSuccess ? (closedOrdTask.Result.Data ?? new List<TossOrderSummary>()) : new List<TossOrderSummary>(),
                    FetchedAt = DateTime.Now
                };

                RenderAllSnapshotViews();
                SetStatus($"🟢 연결 정상 · {_snapshot.FetchedAt:HH:mm:ss} 조회 완료 (보유 {_snapshot.Holdings.Count}종목 · 조건주문 {_snapshot.OpenConditionalOrders.Count}건)", Color.FromArgb(120, 240, 175));
                _lblAlertBanner.Text = "✅ 0단계 조회 성공: 잔고 대조 탭과 조건주문 탭에서 실계좌 상태를 확인하세요. (자동 덮어쓰기 없음)";
                _lblAlertBanner.ForeColor = Color.FromArgb(140, 230, 185);
            }
            catch (Exception ex)
            {
                HandleApiFailure($"조회 중 예외 발생: {ex.Message}", false, _client.IsCircuitOpen);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void HandleApiFailure(string message, bool ipBlocked, bool circuitOpen)
        {
            if (ipBlocked)
            {
                SetStatus("🔴 허용되지 않은 공인 IP (403 차단)", Color.FromArgb(255, 110, 110));
            }
            else if (circuitOpen)
            {
                SetStatus("🟠 서킷 브레이커 잠김 (재연결 필요)", Color.FromArgb(255, 180, 95));
            }
            else
            {
                SetStatus("❌ 연결 실패", Color.FromArgb(255, 130, 130));
            }

            _lblAlertBanner.Text = "⚠ " + message;
            _lblAlertBanner.ForeColor = Color.FromArgb(255, 165, 130);
            MessageBox.Show(this, message, ipBlocked ? "허용 IP 등록 필요" : "토스 API 조회 실패", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void RenderAllSnapshotViews()
        {
            if (_snapshot == null) return;

            // 수수료 표시 (CV-4)
            if (_snapshot.Commissions.Count > 0)
            {
                var parts = _snapshot.Commissions.Select(c => $"{c.MarketCountry}: {c.CommissionRatePct:0.####}%");
                _lblCommissionInfo.Text = "계좌 실제 수수료율 → " + string.Join("  |  ", parts);
                _btnApplyCommission.Enabled = true;
            }
            else
            {
                _lblCommissionInfo.Text = "계좌 수수료율 정보를 조회하지 못했습니다.";
                _btnApplyCommission.Enabled = false;
            }

            UpdateLocalCashDisplayOnly();
            RenderDiffList();
            RenderConditionalOrders();
            RenderOrdersList();
            _btnApplySync.Enabled = true;
        }

        private void UpdateLocalCashDisplayOnly()
        {
            var localKr = _getLocalPortfolio?.Invoke(MarketRegion.KR);
            var localUs = _getLocalPortfolio?.Invoke(MarketRegion.US);

            string tossKrw = _snapshot?.KrwBuyingPower != null ? $"{_snapshot.KrwBuyingPower.CashBuyingPower:N0}원" : "미조회";
            string tossUsd = _snapshot?.UsdBuyingPower != null ? $"${_snapshot.UsdBuyingPower.CashBuyingPower:N2}" : "미조회";
            string locKrw = localKr != null ? $"{localKr.DepositCash:N0}원" : "-";
            string locUsd = localUs != null ? $"${localUs.DepositCash:N2}" : "-";

            _lblKrwCash.Text = $"🇰🇷 KRW 예수금 — 토스 매수가능: {tossKrw}   |   로컬 KR 예수금: {locKrw}";
            _lblUsdCash.Text = $"🇺🇸 USD 예수금 — 토스 매수가능: {tossUsd}   |   로컬 US 예수금: {locUsd}";
        }

        private void RenderDiffList()
        {
            _lvDiff.BeginUpdate();
            _lvDiff.Items.Clear();
            try
            {
                if (_snapshot == null) return;
                int mode = _cboDiffMarket.SelectedIndex; // 0: All, 1: KR, 2: US
                var allDiffs = new List<TossHoldingDiffItem>();

                if (mode == 0 || mode == 1)
                {
                    var localKr = _getLocalPortfolio?.Invoke(MarketRegion.KR);
                    allDiffs.AddRange(TossReconciliationHelper.CompareHoldings(_snapshot.Holdings, localKr?.Items, MarketRegion.KR));
                }
                if (mode == 0 || mode == 2)
                {
                    var localUs = _getLocalPortfolio?.Invoke(MarketRegion.US);
                    allDiffs.AddRange(TossReconciliationHelper.CompareHoldings(_snapshot.Holdings, localUs?.Items, MarketRegion.US));
                }

                foreach (var d in allDiffs)
                {
                    bool isUs = string.Equals(d.MarketCountry, "US", StringComparison.OrdinalIgnoreCase);
                    string pFmt = isUs ? "$#,##0.00" : "#,##0원";

                    var lvi = new ListViewItem(d.StatusLabel);
                    lvi.SubItems.Add(d.MarketCountry);
                    lvi.SubItems.Add(d.Symbol);
                    lvi.SubItems.Add(d.Name);
                    lvi.SubItems.Add(d.TossQuantity.ToString("0.####"));
                    lvi.SubItems.Add(d.LocalQuantity.ToString("N0"));
                    lvi.SubItems.Add(d.TossAvgPrice > 0m ? d.TossAvgPrice.ToString(pFmt) : "-");
                    lvi.SubItems.Add(d.LocalAvgPrice > 0m ? d.LocalAvgPrice.ToString(pFmt) : "-");
                    lvi.SubItems.Add(d.LastPrice > 0m ? d.LastPrice.ToString(pFmt) : "-");
                    lvi.SubItems.Add($"{d.ProfitRate:+0.00;-0.00;0.00}%");

                    if (d.Status == TossDiffStatus.Diff) lvi.ForeColor = Color.FromArgb(255, 220, 120);
                    else if (d.Status == TossDiffStatus.TossOnly) lvi.ForeColor = Color.FromArgb(130, 210, 255);
                    else if (d.Status == TossDiffStatus.LocalOnly) lvi.ForeColor = Color.FromArgb(255, 175, 115);
                    else lvi.ForeColor = Color.FromArgb(145, 235, 175);

                    _lvDiff.Items.Add(lvi);
                }
            }
            finally
            {
                _lvDiff.EndUpdate();
            }
        }

        private void RenderConditionalOrders()
        {
            _lvConditional.BeginUpdate();
            _lvConditional.Items.Clear();
            try
            {
                if (_snapshot == null) return;
                DateTime today = DateTime.Today;
                var report = TossReconciliationHelper.CheckConditionalOrderCoverage(_snapshot.Holdings, _snapshot.OpenConditionalOrders, today);

                foreach (var c in _snapshot.OpenConditionalOrders)
                {
                    bool isUs = string.Equals(c.Market, "US", StringComparison.OrdinalIgnoreCase);
                    string f = isUs ? "$#,##0.00" : "#,##0";

                    string leg1 = c.FirstTriggerPrice.HasValue
                        ? $"{c.FirstTriggerPrice.Value.ToString(f)} / {(c.FirstOrderPrice.HasValue ? c.FirstOrderPrice.Value.ToString(f) : "시장가")}"
                        : "-";
                    string leg2 = c.SecondTriggerPrice.HasValue
                        ? $"{c.SecondTriggerPrice.Value.ToString(f)} / {(c.SecondOrderPrice.HasValue ? c.SecondOrderPrice.Value.ToString(f) : "시장가")}"
                        : "-";

                    int? daysLeft = c.GetDaysUntilExpire(today);
                    string expWarn = !daysLeft.HasValue ? "-"
                        : daysLeft.Value < 0 ? "🔴 만료됨"
                        : daysLeft.Value <= 7 ? $"⚠ D-{daysLeft.Value} 만료 임박"
                        : $"정상 (D-{daysLeft.Value})";

                    var lvi = new ListViewItem(c.Type);
                    lvi.SubItems.Add(c.Status);
                    lvi.SubItems.Add(c.Market);
                    lvi.SubItems.Add(c.Symbol);
                    lvi.SubItems.Add(c.Quantity.ToString("0.####"));
                    lvi.SubItems.Add(leg1);
                    lvi.SubItems.Add(leg2);
                    lvi.SubItems.Add(c.ExpireDate);
                    lvi.SubItems.Add(expWarn);

                    if (daysLeft.HasValue && daysLeft.Value <= 7) lvi.ForeColor = Color.FromArgb(255, 175, 100);
                    _lvConditional.Items.Add(lvi);
                }

                // CW-3 만료 임박 및 미보호 보유 종목 경고 배너
                var msgs = new List<string>();
                if (report.ExpiringSoonOrders.Count > 0)
                {
                    msgs.Add($"⚠ 만료 임박(7일 이내) 조건주문 {report.ExpiringSoonOrders.Count}건");
                }
                if (report.UnprotectedHoldings.Count > 0)
                {
                    string syms = string.Join(", ", report.UnprotectedHoldings.Take(5).Select(h => $"{h.Name}({h.Symbol})"));
                    if (report.UnprotectedHoldings.Count > 5) syms += $" 외 {report.UnprotectedHoldings.Count - 5}종목";
                    msgs.Add($"🛡 조건주문 미보호 보유 {report.UnprotectedHoldings.Count}종목: {syms}");
                }

                if (msgs.Count > 0)
                {
                    _lblConditionalWarn.Text = string.Join("   |   ", msgs);
                    _lblConditionalWarn.ForeColor = Color.FromArgb(255, 195, 110);
                }
                else
                {
                    _lblConditionalWarn.Text = "✅ 모든 보유 종목의 조건주문(OCO) 만료·보호 상태가 정상입니다.";
                    _lblConditionalWarn.ForeColor = Color.FromArgb(130, 235, 175);
                }
            }
            finally
            {
                _lvConditional.EndUpdate();
            }
        }

        private void RenderOrdersList()
        {
            _lvOrders.BeginUpdate();
            _lvOrders.Items.Clear();
            try
            {
                if (_snapshot == null) return;
                var list = _cboOrderStatus.SelectedIndex == 0 ? _snapshot.OpenOrders : _snapshot.ClosedOrders;
                foreach (var o in list)
                {
                    bool isUs = string.Equals(o.Currency, "USD", StringComparison.OrdinalIgnoreCase);
                    string f = isUs ? "$#,##0.00" : "#,##0";

                    var lvi = new ListViewItem(o.Status);
                    lvi.SubItems.Add(o.Side);
                    lvi.SubItems.Add(o.Symbol);
                    lvi.SubItems.Add($"{o.OrderType}/{o.TimeInForce}");
                    lvi.SubItems.Add(o.Quantity.ToString("0.####"));
                    lvi.SubItems.Add(o.FilledQuantity.ToString("0.####"));
                    lvi.SubItems.Add(o.AverageFilledPrice.HasValue ? o.AverageFilledPrice.Value.ToString(f) : "-");
                    lvi.SubItems.Add(o.Commission.HasValue ? o.Commission.Value.ToString(f) : "-");
                    lvi.SubItems.Add(o.Tax.HasValue ? o.Tax.Value.ToString(f) : "-");
                    lvi.SubItems.Add(o.OrderedAt);

                    if (o.Side == "BUY") lvi.ForeColor = Color.FromArgb(255, 155, 155);
                    else if (o.Side == "SELL") lvi.ForeColor = Color.FromArgb(140, 200, 255);

                    _lvOrders.Items.Add(lvi);
                }
            }
            finally
            {
                _lvOrders.EndUpdate();
            }
        }

        private void ApplyCommissionsToOptions()
        {
            if (_snapshot == null || _snapshot.Commissions.Count == 0) return;
            var opts = Util_Option.LoadUserOptions();
            var applied = new List<string>();

            var kr = _snapshot.Commissions.FirstOrDefault(c => string.Equals(c.MarketCountry, "KR", StringComparison.OrdinalIgnoreCase));
            var us = _snapshot.Commissions.FirstOrDefault(c => string.Equals(c.MarketCountry, "US", StringComparison.OrdinalIgnoreCase));

            if (kr != null)
            {
                opts.KrCommissionRatePct = TradeCostHelper.ClampRate(kr.CommissionRatePct);
                applied.Add($"KR {opts.KrCommissionRatePct:0.####}%");
            }
            if (us != null)
            {
                opts.UsCommissionRatePct = TradeCostHelper.ClampRate(us.CommissionRatePct);
                applied.Add($"US {opts.UsCommissionRatePct:0.####}%");
            }

            if (!Util_Option.SaveUserOptions(opts, out string err))
            {
                MessageBox.Show(this, $"수수료율 옵션 저장 실패:\n{err}", "저장 실패", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _onOptionsUpdated?.Invoke();
            MessageBox.Show(this, $"토스 계좌 실제 수수료율이 옵션에 반영되었습니다.\n({string.Join(", ", applied)})", "수수료율 적용 완료", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void ApplyTossSyncToActiveMarket()
        {
            if (_snapshot == null) return;
            var localPortfolio = _getLocalPortfolio?.Invoke(_activeMarket);
            if (localPortfolio == null) return;

            string mktName = _activeMarket == MarketRegion.US ? "미국(US)" : "국내(KR)";
            decimal? tossCash = _activeMarket == MarketRegion.US
                ? _snapshot.UsdBuyingPower?.CashBuyingPower
                : _snapshot.KrwBuyingPower?.CashBuyingPower;

            var confirm = MessageBox.Show(
                this,
                $"토스증권 {mktName} 실잔고를 현재 로컬 포트폴리오에 반영하시겠습니까?\n\n" +
                "• 보유 수량·매수 평단가가 토스 실잔고 기준으로 갱신됩니다.\n" +
                "• 로컬 관심종목, 목표가, 손절가, 진입전략은 그대로 보존됩니다.\n" +
                "• 토스에 없는 로컬 보유 종목(🟧)은 자동 삭제하지 않고 유지합니다.\n" +
                (_chkSyncCash.Checked && tossCash.HasValue ? $"• 예수금도 토스 매수가능금액으로 갱신됩니다." : "• 예수금은 변경하지 않습니다."),
                "토스 잔고 수동 반영 확인",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (confirm != DialogResult.Yes) return;

            var res = TossReconciliationHelper.ApplySyncToPortfolio(localPortfolio, _snapshot.Holdings, tossCash, _activeMarket, _chkSyncCash.Checked);
            _saveAndRefreshLocalPortfolio?.Invoke(_activeMarket, localPortfolio);
            UpdateLocalCashDisplayOnly();
            RenderDiffList();

            MessageBox.Show(
                this,
                $"{mktName} 포트폴리오 반영 완료:\n" +
                $"• 신규 보유 추가: {res.AddedCount}건\n" +
                $"• 수량/평단 갱신: {res.UpdatedCount}건\n" +
                $"• 토스에 없는 로컬 보유 유지: {res.LocalOnlyPreservedCount}건\n" +
                $"• 예수금 갱신: {(res.CashUpdated ? "반영됨" : "유지")}",
                "반영 완료",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        private void SetBusy(bool busy)
        {
            _isBusy = busy;
            _btnTestConnect.Enabled = !busy;
            _btnRefreshAll.Enabled = !busy;
            _btnSaveKey.Enabled = !busy;
        }

        private void SetStatus(string text, Color color)
        {
            _lblConnStatus.Text = text;
            _lblConnStatus.ForeColor = color;
        }

        private static ListView CreateStyledListView()
        {
            return new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                BackColor = Color.FromArgb(22, 27, 38),
                ForeColor = Color.FromArgb(230, 238, 248),
                Font = new Font("Malgun Gothic", 8.8f),
                HideSelection = false
            };
        }

        private static Button CreateButton(string text, Color back, Color fore)
        {
            var btn = new Button
            {
                Text = text,
                BackColor = back,
                ForeColor = fore,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand,
                Font = new Font("Malgun Gothic", 8.8f, FontStyle.Bold)
            };
            btn.FlatAppearance.BorderSize = 0;
            return btn;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _client?.Dispose();
            base.OnFormClosed(e);
        }
    }
}
