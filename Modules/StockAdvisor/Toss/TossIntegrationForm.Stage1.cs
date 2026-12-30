using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;
using GateHelper.StockAdvisor.Services;

namespace GateHelper.StockAdvisor.Toss
{
    /// <summary>
    /// [Muse CY / CX / CW-2] 토스증권 Open API 1단계 격리 테스트 탭 (Step 1·Step 2 전용)
    /// - Step 1: 저가 종목 1주 하단 지정가 접수 -> 상태 확인 -> 취소 왕복
    /// - Step 2: 소액 1주 실체결 -> 매도가능수량 확인 -> OCO 등록 -> modify(새 ID 교체) -> delete -> 수동 청산
    /// - 긴급 정지 스위치 기본 잠금(false), confirmHighValueOrder=false 고정, 1회/일일/횟수 하드 한도 강제
    /// </summary>
    public partial class TossIntegrationForm
    {
        // 탭 4: 1단계 테스트 컨트롤
        private NumericUpDown _numMaxSingleKr;
        private NumericUpDown _numMaxDailyKr;
        private NumericUpDown _numMaxDailyCount;
        private NumericUpDown _numStopBufferPct;
        private Label _lblTodayUsage;

        private ComboBox _cboTestMarket;
        private TextBox _txtTestSymbol;
        private CheckBox _chkTestIsEtf;
        private Button _btnFetchTestPrice;
        private Label _lblTestCurrentPrice;

        private NumericUpDown _numTestQty;
        private NumericUpDown _numTestOrderPrice;
        private TextBox _txtActiveOrderId;

        private NumericUpDown _numOcoTpTrigger;
        private NumericUpDown _numOcoSlTrigger;
        private Label _lblOcoSlOrderPreview;
        private TextBox _txtActiveOcoId;
        private TextBox _txtStage1Log;

        private decimal _lastFetchedTestPrice = 0m;

        private void ToggleKillSwitch()
        {
            if (!_isOrderUnlocked)
            {
                var confirm = MessageBox.Show(
                    this,
                    "⚠️ 토스증권 Open API는 모의투자 서버가 없는 실전 환경입니다.\n\n" +
                    "주문 긴급 정지 잠금을 해제하면 [4. 1단계 테스트 주문 · OCO 검증] 탭에서\n" +
                    "설정한 소액 한도 내에서 실제 주문(Step 1·2)을 접수할 수 있습니다.\n" +
                    "(창을 닫거나 프로그램을 재시작하면 자동으로 다시 잠깁니다.)\n\n" +
                    "실전 소액 테스트를 위해 주문 잠금을 해제하시겠습니까?",
                    "1단계 실주문 잠금 해제 확인",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);

                if (confirm != DialogResult.Yes) return;
                _isOrderUnlocked = true;
                _btnKillSwitch.Text = "🟢 주문 허용 중 (클릭 시 즉시 긴급 정지)";
                _btnKillSwitch.BackColor = Color.FromArgb(24, 118, 72);
                _btnKillSwitch.ForeColor = Color.White;
                AppendStage1Log("🔓 주문 긴급 정지 잠금 해제됨 (실전 소액 테스트 모드 활성)");
            }
            else
            {
                _isOrderUnlocked = false;
                _btnKillSwitch.Text = "🛑 주문 긴급 정지: 잠금 (클릭해 해제)";
                _btnKillSwitch.BackColor = Color.FromArgb(120, 32, 38);
                _btnKillSwitch.ForeColor = Color.FromArgb(255, 210, 210);
                AppendStage1Log("🛑 주문 긴급 정지 작동 — 모든 신규 주문·OCO 등록이 즉시 차단되었습니다.");
            }
        }

        private void BuildStage1Tab(TabPage tab)
        {
            // 1. 안전 한도 & 손절 지정가 버퍼 바 (CW-2 / CY)
            var grpLimits = new GroupBox
            {
                Text = "🛡️ 1단계 하드 안전 한도 · 손절 지정가 버퍼(CW-2) · confirmHighValueOrder=false 고정",
                Dock = DockStyle.Top,
                Height = 82,
                ForeColor = Color.FromArgb(255, 210, 110)
            };

            var lblSingle = new Label { Text = "1회 상한(원):", Location = new Point(12, 26), AutoSize = true, ForeColor = Color.White };
            _numMaxSingleKr = new NumericUpDown
            {
                Location = new Point(98, 22),
                Size = new Size(95, 24),
                Minimum = 1000,
                Maximum = 1000000,
                Increment = 10000,
                ThousandsSeparator = true,
                Value = Math.Max(1000m, Math.Min(1000000m, _config.MaxOrderAmountKr)),
                BackColor = Color.FromArgb(28, 35, 50),
                ForeColor = Color.White
            };
            _numMaxSingleKr.ValueChanged += (s, e) => _config.MaxOrderAmountKr = _numMaxSingleKr.Value;

            var lblDaily = new Label { Text = "일일 상한(원):", Location = new Point(204, 26), AutoSize = true, ForeColor = Color.White };
            _numMaxDailyKr = new NumericUpDown
            {
                Location = new Point(292, 22),
                Size = new Size(95, 24),
                Minimum = 1000,
                Maximum = 1000000,
                Increment = 50000,
                ThousandsSeparator = true,
                Value = Math.Max(1000m, Math.Min(1000000m, _config.MaxDailyBuyAmountKr)),
                BackColor = Color.FromArgb(28, 35, 50),
                ForeColor = Color.White
            };
            _numMaxDailyKr.ValueChanged += (s, e) => _config.MaxDailyBuyAmountKr = _numMaxDailyKr.Value;

            var lblCnt = new Label { Text = "일일 횟수:", Location = new Point(398, 26), AutoSize = true, ForeColor = Color.White };
            _numMaxDailyCount = new NumericUpDown
            {
                Location = new Point(464, 22),
                Size = new Size(52, 24),
                Minimum = 1,
                Maximum = 20,
                Value = Math.Max(1, Math.Min(20, _config.MaxDailyOrderCount)),
                BackColor = Color.FromArgb(28, 35, 50),
                ForeColor = Color.White
            };
            _numMaxDailyCount.ValueChanged += (s, e) => _config.MaxDailyOrderCount = (int)_numMaxDailyCount.Value;

            var lblBuf = new Label { Text = "손절 버퍼(-%):", Location = new Point(528, 26), AutoSize = true, ForeColor = Color.FromArgb(255, 185, 140) };
            _numStopBufferPct = new NumericUpDown
            {
                Location = new Point(622, 22),
                Size = new Size(64, 24),
                Minimum = TossOrderGuardHelper.MinStopLossBufferPct,
                Maximum = TossOrderGuardHelper.MaxStopLossBufferPct,
                DecimalPlaces = 2,
                Increment = 0.1m,
                Value = Math.Max(0m, Math.Min(2m, _config.StopLossLimitBufferPct)),
                BackColor = Color.FromArgb(28, 35, 50),
                ForeColor = Color.White
            };
            _numStopBufferPct.ValueChanged += (s, e) =>
            {
                _config.StopLossLimitBufferPct = _numStopBufferPct.Value;
                UpdateOcoStopOrderPreview();
            };

            _lblTodayUsage = new Label
            {
                Text = "금일 원장 사용: KR 0원 / 0회 (US 1회 상한 $100 · 일일 $300)",
                Location = new Point(12, 54),
                Size = new Size(940, 20),
                ForeColor = Color.FromArgb(160, 215, 250),
                Font = new Font("Malgun Gothic", 8.4f)
            };

            grpLimits.Controls.AddRange(new Control[]
            {
                lblSingle, _numMaxSingleKr, lblDaily, _numMaxDailyKr,
                lblCnt, _numMaxDailyCount, lblBuf, _numStopBufferPct, _lblTodayUsage
            });

            // 2. 종목 & 현재가 조회 바
            var grpSymbol = new GroupBox
            {
                Text = "📌 테스트 종목 선택 · 현재가 조회 (Step 1·2 공통)",
                Dock = DockStyle.Top,
                Height = 68,
                ForeColor = Color.FromArgb(145, 220, 255)
            };

            _cboTestMarket = new ComboBox
            {
                Location = new Point(12, 24),
                Size = new Size(76, 25),
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(28, 35, 50),
                ForeColor = Color.White
            };
            _cboTestMarket.Items.AddRange(new object[] { "KR", "US" });
            _cboTestMarket.SelectedIndex = 0;
            _cboTestMarket.SelectedIndexChanged += (s, e) => UpdateMarketNumericPrecision();

            var lblSym = new Label { Text = "종목코드:", Location = new Point(98, 28), AutoSize = true, ForeColor = Color.White };
            _txtTestSymbol = new TextBox
            {
                Location = new Point(160, 24),
                Size = new Size(105, 25),
                Text = "005930",
                BackColor = Color.FromArgb(28, 35, 50),
                ForeColor = Color.White,
                Font = new Font("Consolas", 9.5f, FontStyle.Bold)
            };

            _chkTestIsEtf = new CheckBox
            {
                Text = "KR ETF (5원 호가)",
                Location = new Point(274, 27),
                AutoSize = true,
                ForeColor = Color.FromArgb(190, 215, 240)
            };
            _chkTestIsEtf.CheckedChanged += (s, e) => UpdateOcoStopOrderPreview();

            _btnFetchTestPrice = CreateButton("🔍 현재가 조회 & 추천가 세팅", Color.FromArgb(28, 72, 112), Color.White);
            _btnFetchTestPrice.Location = new Point(410, 22);
            _btnFetchTestPrice.Size = new Size(195, 28);
            _btnFetchTestPrice.Click += async (s, e) => await FetchTestPriceAndPopulateAsync();

            _lblTestCurrentPrice = new Label
            {
                Text = "현재가: 미조회",
                Location = new Point(618, 27),
                Size = new Size(340, 22),
                ForeColor = Color.FromArgb(135, 240, 180),
                Font = new Font("Malgun Gothic", 9.2f, FontStyle.Bold)
            };

            grpSymbol.Controls.AddRange(new Control[] { _cboTestMarket, lblSym, _txtTestSymbol, _chkTestIsEtf, _btnFetchTestPrice, _lblTestCurrentPrice });

            // 3. Step 1 & Step 2 실행 패널
            var grpSteps = new GroupBox
            {
                Text = "🧪 Step 1 (접수→상태→취소 왕복) & Step 2 (1주 실체결→OCO 등록→수정(새ID)→취소→청산)",
                Dock = DockStyle.Top,
                Height = 205,
                ForeColor = Color.FromArgb(145, 235, 185)
            };

            var lblQty = new Label { Text = "수량:", Location = new Point(12, 28), AutoSize = true, ForeColor = Color.White };
            _numTestQty = new NumericUpDown
            {
                Location = new Point(52, 24),
                Size = new Size(56, 24),
                Minimum = 1,
                Maximum = 100,
                Value = 1,
                BackColor = Color.FromArgb(28, 35, 50),
                ForeColor = Color.White
            };

            var lblOrdPrice = new Label { Text = "지정가:", Location = new Point(118, 28), AutoSize = true, ForeColor = Color.White };
            _numTestOrderPrice = new NumericUpDown
            {
                Location = new Point(168, 24),
                Size = new Size(105, 24),
                Minimum = 0,
                Maximum = 10000000,
                ThousandsSeparator = true,
                BackColor = Color.FromArgb(28, 35, 50),
                ForeColor = Color.White
            };

            var btnStep1Buy = CreateButton("1-A. 하단 지정가 매수", Color.FromArgb(32, 92, 138), Color.White);
            btnStep1Buy.Location = new Point(284, 22);
            btnStep1Buy.Size = new Size(155, 28);
            btnStep1Buy.Click += async (s, e) => await SubmitTestBuyOrderAsync(isMarketOrder: false);

            var btnStep2BuyMkt = CreateButton("2-A. 시장가 1주 매수", Color.FromArgb(128, 72, 24), Color.White);
            btnStep2BuyMkt.Location = new Point(448, 22);
            btnStep2BuyMkt.Size = new Size(150, 28);
            btnStep2BuyMkt.Click += async (s, e) => await SubmitTestBuyOrderAsync(isMarketOrder: true);

            var btnCheckOrder = CreateButton("1-B/2-B. 주문·체결 확인", Color.FromArgb(38, 86, 68), Color.White);
            btnCheckOrder.Location = new Point(606, 22);
            btnCheckOrder.Size = new Size(158, 28);
            btnCheckOrder.Click += async (s, e) => await CheckActiveOrderDetailAsync();

            var btnCancelOrder = CreateButton("1-C. 미체결 취소", Color.FromArgb(132, 42, 48), Color.White);
            btnCancelOrder.Location = new Point(772, 22);
            btnCancelOrder.Size = new Size(125, 28);
            btnCancelOrder.Click += async (s, e) => await CancelActiveOrderAsync();

            var lblActOrd = new Label { Text = "추적 OrderID:", Location = new Point(12, 62), AutoSize = true, ForeColor = Color.FromArgb(175, 195, 220) };
            _txtActiveOrderId = new TextBox
            {
                Location = new Point(108, 58),
                Size = new Size(340, 24),
                BackColor = Color.FromArgb(24, 30, 42),
                ForeColor = Color.FromArgb(190, 230, 255),
                Font = new Font("Consolas", 8.5f)
            };

            var lblActOco = new Label { Text = "추적 OCO ID:", Location = new Point(460, 62), AutoSize = true, ForeColor = Color.FromArgb(175, 195, 220) };
            _txtActiveOcoId = new TextBox
            {
                Location = new Point(552, 58),
                Size = new Size(345, 24),
                BackColor = Color.FromArgb(24, 30, 42),
                ForeColor = Color.FromArgb(255, 225, 150),
                Font = new Font("Consolas", 8.5f)
            };

            // OCO 가격 입력 줄
            var lblTp = new Label { Text = "OCO 익절가:", Location = new Point(12, 100), AutoSize = true, ForeColor = Color.FromArgb(135, 240, 175) };
            _numOcoTpTrigger = new NumericUpDown
            {
                Location = new Point(96, 96),
                Size = new Size(105, 24),
                Minimum = 0,
                Maximum = 10000000,
                ThousandsSeparator = true,
                BackColor = Color.FromArgb(28, 35, 50),
                ForeColor = Color.White
            };

            var lblSl = new Label { Text = "OCO 손절 감시가:", Location = new Point(212, 100), AutoSize = true, ForeColor = Color.FromArgb(255, 155, 155) };
            _numOcoSlTrigger = new NumericUpDown
            {
                Location = new Point(324, 96),
                Size = new Size(105, 24),
                Minimum = 0,
                Maximum = 10000000,
                ThousandsSeparator = true,
                BackColor = Color.FromArgb(28, 35, 50),
                ForeColor = Color.White
            };
            _numOcoSlTrigger.ValueChanged += (s, e) => UpdateOcoStopOrderPreview();

            _lblOcoSlOrderPreview = new Label
            {
                Text = "→ 손절 지정가(버퍼 적용): -",
                Location = new Point(440, 100),
                Size = new Size(460, 22),
                ForeColor = Color.FromArgb(255, 200, 130),
                Font = new Font("Malgun Gothic", 8.6f, FontStyle.Bold)
            };

            // Step 2 OCO 버튼 줄
            var btnOcoCreate = CreateButton("2-C. OCO 등록", Color.FromArgb(30, 104, 78), Color.White);
            btnOcoCreate.Location = new Point(12, 134);
            btnOcoCreate.Size = new Size(135, 30);
            btnOcoCreate.Click += async (s, e) => await CreateTestOcoAsync();

            var btnOcoModify = CreateButton("2-D. OCO 수정(새ID)", Color.FromArgb(88, 68, 148), Color.White);
            btnOcoModify.Location = new Point(156, 134);
            btnOcoModify.Size = new Size(160, 30);
            btnOcoModify.Click += async (s, e) => await ModifyTestOcoAsync();

            var btnOcoDelete = CreateButton("2-E. OCO 취소", Color.FromArgb(136, 52, 52), Color.White);
            btnOcoDelete.Location = new Point(325, 134);
            btnOcoDelete.Size = new Size(130, 30);
            btnOcoDelete.Click += async (s, e) => await DeleteTestOcoAsync();

            var btnLiquidate = CreateButton("2-F. 보유 1주 수동 청산(시장가)", Color.FromArgb(148, 80, 24), Color.White);
            btnLiquidate.Location = new Point(464, 134);
            btnLiquidate.Size = new Size(215, 30);
            btnLiquidate.Click += async (s, e) => await LiquidateTestHoldingAsync();

            var btnGapCheck = CreateButton("⚠ 손절 미체결 갭 점검", Color.FromArgb(108, 42, 78), Color.White);
            btnGapCheck.Location = new Point(688, 134);
            btnGapCheck.Size = new Size(175, 30);
            btnGapCheck.Click += async (s, e) => await CheckStopLossGapAlertAsync();

            var lblOcoNote = new Label
            {
                Text = "※ OCO는 지정가(LIMIT) 전용이며 KR은 KRX 정규장만 발동됩니다. 수정(2-D) 시 기존 ID는 무효화되고 새 conditionalOrderId로 자동 교체됩니다.",
                Location = new Point(12, 174),
                Size = new Size(950, 20),
                ForeColor = Color.FromArgb(165, 185, 210),
                Font = new Font("Malgun Gothic", 8.2f)
            };

            grpSteps.Controls.AddRange(new Control[]
            {
                lblQty, _numTestQty, lblOrdPrice, _numTestOrderPrice,
                btnStep1Buy, btnStep2BuyMkt, btnCheckOrder, btnCancelOrder,
                lblActOrd, _txtActiveOrderId, lblActOco, _txtActiveOcoId,
                lblTp, _numOcoTpTrigger, lblSl, _numOcoSlTrigger, _lblOcoSlOrderPreview,
                btnOcoCreate, btnOcoModify, btnOcoDelete, btnLiquidate, btnGapCheck, lblOcoNote
            });

            // 4. 하단 실행 로그
            _txtStage1Log = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(14, 18, 26),
                ForeColor = Color.FromArgb(195, 230, 210),
                Font = new Font("Consolas", 8.8f),
                Text = "[1단계 격리 테스트 준비 완료] 먼저 1번 탭에서 계좌 연결 후, 상단 [🛑 주문 긴급 정지] 잠금을 해제하고 Step 1부터 진행하세요." + Environment.NewLine
            };

            tab.Controls.Add(_txtStage1Log);
            tab.Controls.Add(grpSteps);
            tab.Controls.Add(grpSymbol);
            tab.Controls.Add(grpLimits);

            UpdateTodayUsageDisplay();
        }

        private MarketRegion GetSelectedTestMarket() => _cboTestMarket.SelectedIndex == 1 ? MarketRegion.US : MarketRegion.KR;

        private string GetActiveAccountSeqOrWarn()
        {
            string seq = _snapshot?.ActiveAccountSeq ?? _config?.SelectedAccountSeq ?? string.Empty;
            if (string.IsNullOrWhiteSpace(seq))
            {
                MessageBox.Show(this, "먼저 1번 탭에서 [🔗 연결 테스트 & 전체 조회]를 실행해 계좌를 연결해 주세요.", "계좌 미연결", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return string.Empty;
            }
            return seq;
        }

        private void UpdateMarketNumericPrecision()
        {
            bool isUs = GetSelectedTestMarket() == MarketRegion.US;
            int dec = isUs ? 2 : 0;
            _numTestOrderPrice.DecimalPlaces = dec;
            _numOcoTpTrigger.DecimalPlaces = dec;
            _numOcoSlTrigger.DecimalPlaces = dec;
            _chkTestIsEtf.Enabled = !isUs;
            UpdateOcoStopOrderPreview();
            UpdateTodayUsageDisplay();
        }

        private void UpdateOcoStopOrderPreview()
        {
            if (_lblOcoSlOrderPreview == null) return;
            var market = GetSelectedTestMarket();
            decimal slTrigger = _numOcoSlTrigger.Value;
            if (slTrigger <= 0m)
            {
                _lblOcoSlOrderPreview.Text = "→ 손절 지정가(버퍼 적용): 현재가 조회 후 자동 계산";
                return;
            }

            decimal slOrder = TossOrderGuardHelper.CalculateStopLimitOrderPrice(slTrigger, _numStopBufferPct.Value, market, _chkTestIsEtf.Checked);
            string fmt = market == MarketRegion.US ? "$#,##0.00" : "#,##0원";
            _lblOcoSlOrderPreview.Text = $"→ 손절 지정가(버퍼 -{_numStopBufferPct.Value:0.00}% 정렬): {slOrder.ToString(fmt)}";
        }

        private void UpdateTodayUsageDisplay()
        {
            if (_lblTodayUsage == null) return;
            var krUsage = TossOrderGuardHelper.GetTodayOrderUsage(MarketRegion.KR, DateTime.Today);
            var usUsage = TossOrderGuardHelper.GetTodayOrderUsage(MarketRegion.US, DateTime.Today);
            _lblTodayUsage.Text = $"금일 원장 사용: KR {krUsage.TodayBuyNotional:N0}원 · US ${usUsage.TodayBuyNotional:N2} · 총 {Math.Max(krUsage.TodayOrderCount, usUsage.TodayOrderCount)}/{_config.MaxDailyOrderCount}회 (원장: _meta/toss_order_ledger.jsonl)";
        }

        private void AppendStage1Log(string message)
        {
            if (_txtStage1Log == null || _txtStage1Log.IsDisposed) return;
            _txtStage1Log.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        }

        private async Task FetchTestPriceAndPopulateAsync()
        {
            string sym = _txtTestSymbol.Text.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(sym)) return;

            var res = await _client.GetCurrentPriceAsync(sym);
            if (!res.IsSuccess)
            {
                AppendStage1Log($"❌ 현재가 조회 실패({sym}): {res.ErrorMessage}");
                MessageBox.Show(this, res.ErrorMessage, "현재가 조회 실패", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var market = GetSelectedTestMarket();
            bool isEtf = market == MarketRegion.KR && _chkTestIsEtf.Checked;
            _lastFetchedTestPrice = res.Data;
            string fmt = market == MarketRegion.US ? "$#,##0.00" : "#,##0원";
            _lblTestCurrentPrice.Text = $"현재가({sym}): {_lastFetchedTestPrice.ToString(fmt)}";

            // Step 1용 하단 지정가(-3% 호가 정렬), Step 2용 익절(+3%) · 손절(-2%) 자동 제안
            decimal lowerBuy = TossOrderGuardHelper.AlignTickPrice(_lastFetchedTestPrice * 0.97m, market, isEtf, roundDown: true);
            decimal tp = TossOrderGuardHelper.AlignTickPrice(_lastFetchedTestPrice * 1.03m, market, isEtf, roundDown: false);
            decimal sl = TossOrderGuardHelper.AlignTickPrice(_lastFetchedTestPrice * 0.98m, market, isEtf, roundDown: true);

            _numTestOrderPrice.Value = Math.Min(_numTestOrderPrice.Maximum, lowerBuy);
            _numOcoTpTrigger.Value = Math.Min(_numOcoTpTrigger.Maximum, tp);
            _numOcoSlTrigger.Value = Math.Min(_numOcoSlTrigger.Maximum, sl);
            UpdateOcoStopOrderPreview();
            AppendStage1Log($"🔍 현재가 조회 성공({sym}): {_lastFetchedTestPrice.ToString(fmt)} | 제안 하단지정가 {lowerBuy.ToString(fmt)}, 익절 {tp.ToString(fmt)}, 손절 {sl.ToString(fmt)}");
        }

        private async Task SubmitTestBuyOrderAsync(bool isMarketOrder)
        {
            string seq = GetActiveAccountSeqOrWarn();
            if (string.IsNullOrEmpty(seq)) return;

            var market = GetSelectedTestMarket();
            string sym = _txtTestSymbol.Text.Trim().ToUpperInvariant();
            decimal qty = _numTestQty.Value;
            bool isEtf = market == MarketRegion.KR && _chkTestIsEtf.Checked;
            decimal price = isMarketOrder
                ? _lastFetchedTestPrice
                : TossOrderGuardHelper.AlignTickPrice(_numTestOrderPrice.Value, market, isEtf, roundDown: true);

            if (price <= 0m)
            {
                MessageBox.Show(this, "먼저 [🔍 현재가 조회]를 눌러 기준 가격을 확인해 주세요.", "가격 필요", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // 1. 하드 가드레일 (긴급정지 + 1회 상한 + 일일 상한 + 횟수 상한)
            var usage = TossOrderGuardHelper.GetTodayOrderUsage(market, DateTime.Today);
            var guard = TossOrderGuardHelper.ValidateOrderGuard(_isOrderUnlocked, _config, market, "BUY", qty, price, usage.TodayBuyNotional, usage.TodayOrderCount);
            if (!guard.Allowed)
            {
                AppendStage1Log($"🚫 주문 차단: {guard.BlockReason}");
                MessageBox.Show(this, guard.BlockReason, "주문 가드레일 차단", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // 2. 중복 주문 방지 사전 조회 (OPEN 주문 + 매수가능금액)
            var openOrdersRes = await _client.GetOrdersAsync(seq, "OPEN");
            if (!openOrdersRes.IsSuccess)
            {
                HandleApiFailure(openOrdersRes.ErrorMessage, openOrdersRes.IsIpBlocked, openOrdersRes.IsAuthCircuitOpen);
                return;
            }
            if (openOrdersRes.Data.Any(o => string.Equals(o.Symbol, sym, StringComparison.OrdinalIgnoreCase) && string.Equals(o.Side, "BUY", StringComparison.OrdinalIgnoreCase)))
            {
                string dupMsg = $"이미 {sym} 미체결(OPEN) 매수 주문이 존재하여 중복 주문을 차단했습니다.";
                AppendStage1Log("🚫 " + dupMsg);
                MessageBox.Show(this, dupMsg, "중복 주문 차단", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string cur = market == MarketRegion.US ? "USD" : "KRW";
            var bpRes = await _client.GetBuyingPowerAsync(seq, cur);
            decimal notional = qty * price;
            if (bpRes.IsSuccess && bpRes.Data != null && bpRes.Data.CashBuyingPower < notional)
            {
                string bpMsg = $"매수가능금액({bpRes.Data.CashBuyingPower:N2} {cur})이 예상 주문금액({notional:N2} {cur})보다 부족합니다.";
                AppendStage1Log("🚫 " + bpMsg);
                MessageBox.Show(this, bpMsg, "예수금 부족", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string clientOrderId = TossOrderGuardHelper.GenerateClientOrderId(isMarketOrder ? "buy2" : "buy1");
            string ordTypeStr = isMarketOrder ? "시장가(MARKET)" : $"지정가(LIMIT) {price}";

            var confirm = MessageBox.Show(
                this,
                $"[실전 소액 테스트 주문 확인]\n\n" +
                $"• 종목: {sym} ({market})\n" +
                $"• 방향/유형: 매수(BUY) / {ordTypeStr}\n" +
                $"• 수량: {qty}주 (예상금액: {notional:N2} {cur})\n" +
                $"• 멱등키(clientOrderId): {clientOrderId}\n" +
                $"• confirmHighValueOrder: false (고정)\n\n" +
                $"실제 토스증권 계좌로 주문을 접수하시겠습니까?",
                "실주문 최종 확인",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2);
            if (confirm != DialogResult.Yes) return;

            var createRes = await _client.CreateOrderAsync(seq, new TossOrderCreateRequest
            {
                ClientOrderId = clientOrderId,
                Symbol = sym,
                Side = "BUY",
                OrderType = isMarketOrder ? "MARKET" : "LIMIT",
                TimeInForce = "DAY",
                Quantity = qty,
                Price = isMarketOrder ? (decimal?)null : price
            });

            if (!createRes.IsSuccess)
            {
                AppendStage1Log($"❌ 매수 주문 실패({sym}): {createRes.ErrorMessage}");
                HandleApiFailure(createRes.ErrorMessage, createRes.IsIpBlocked, createRes.IsAuthCircuitOpen);
                return;
            }

            _txtActiveOrderId.Text = createRes.Data.OrderId;
            TossOrderGuardHelper.AppendLedger(new TossOrderLedgerEntry
            {
                Action = "BUY_SUBMIT",
                ClientOrderId = clientOrderId,
                OrderId = createRes.Data.OrderId,
                Market = market == MarketRegion.US ? "US" : "KR",
                Symbol = sym,
                Side = "BUY",
                Quantity = qty,
                Price = price,
                Notional = notional,
                Status = "SUBMITTED",
                Note = isMarketOrder ? "Step2 market buy" : "Step1 lower limit buy"
            });
            UpdateTodayUsageDisplay();
            AppendStage1Log($"✅ 매수 주문 접수 완료! symbol={sym}, qty={qty}, orderId={createRes.Data.OrderId}, clientOrderId={clientOrderId}");
        }

        private async Task CheckActiveOrderDetailAsync()
        {
            string seq = GetActiveAccountSeqOrWarn();
            if (string.IsNullOrEmpty(seq)) return;

            string orderId = _txtActiveOrderId.Text.Trim();
            if (string.IsNullOrWhiteSpace(orderId))
            {
                MessageBox.Show(this, "추적할 OrderID가 없습니다. 먼저 주문을 접수하거나 ID를 입력하세요.", "OrderID 필요", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var detailRes = await _client.GetOrderDetailAsync(seq, orderId);
            if (!detailRes.IsSuccess)
            {
                AppendStage1Log($"❌ 주문 상세 조회 실패: {detailRes.ErrorMessage}");
                return;
            }

            var o = detailRes.Data;
            var sellableRes = await _client.GetSellableQuantityAsync(seq, o.Symbol);
            string sellableText = sellableRes.IsSuccess ? $"{sellableRes.Data:0.####}주" : "조회실패";

            AppendStage1Log($"🔎 주문 상태({o.Symbol}): status={o.Status}, 주문={o.Quantity}, 체결={o.FilledQuantity}, 평단={o.AverageFilledPrice}, 수수료={o.Commission}, 세금={o.Tax}, 매도가능={sellableText}");
        }

        private async Task CancelActiveOrderAsync()
        {
            string seq = GetActiveAccountSeqOrWarn();
            if (string.IsNullOrEmpty(seq)) return;

            string orderId = _txtActiveOrderId.Text.Trim();
            if (string.IsNullOrWhiteSpace(orderId))
            {
                MessageBox.Show(this, "취소할 OrderID가 없습니다.", "OrderID 필요", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var cancelRes = await _client.CancelOrderAsync(seq, orderId);
            if (!cancelRes.IsSuccess)
            {
                AppendStage1Log($"❌ 주문 취소 실패: {cancelRes.ErrorMessage}");
                HandleApiFailure(cancelRes.ErrorMessage, cancelRes.IsIpBlocked, cancelRes.IsAuthCircuitOpen);
                return;
            }

            TossOrderGuardHelper.AppendLedger(new TossOrderLedgerEntry
            {
                Action = "ORDER_CANCEL",
                OrderId = orderId,
                Market = GetSelectedTestMarket() == MarketRegion.US ? "US" : "KR",
                Symbol = _txtTestSymbol.Text.Trim().ToUpperInvariant(),
                Status = "CANCELED",
                Note = "Step1 order cancel"
            });
            AppendStage1Log($"✅ 주문 취소 요청 완료! orderId={orderId} (1-B 버튼으로 CANCELED 최종 상태를 확인하세요)");
        }

        private async Task CreateTestOcoAsync()
        {
            string seq = GetActiveAccountSeqOrWarn();
            if (string.IsNullOrEmpty(seq)) return;
            if (!_isOrderUnlocked)
            {
                MessageBox.Show(this, "🛑 주문 긴급 정지가 잠겨 있습니다. 상단 스위치를 해제한 뒤 진행하세요.", "긴급 정지 잠금", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var market = GetSelectedTestMarket();
            bool isEtf = market == MarketRegion.KR && _chkTestIsEtf.Checked;
            string sym = _txtTestSymbol.Text.Trim().ToUpperInvariant();

            // 1. 매도가능수량 조회 및 수량 보정
            var sellableRes = await _client.GetSellableQuantityAsync(seq, sym);
            if (!sellableRes.IsSuccess)
            {
                AppendStage1Log($"❌ 매도가능수량 조회 실패({sym}): {sellableRes.ErrorMessage}");
                return;
            }
            decimal targetQty = Math.Min(_numTestQty.Value, Math.Floor(sellableRes.Data));
            if (targetQty <= 0m)
            {
                MessageBox.Show(this, $"{sym} 매도 가능 수량이 0주입니다. 먼저 1주 체결 후 OCO를 등록하세요.", "보유 수량 없음", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // 2. 종목당 그룹 조건주문 1개 제한 선조회 (외부/기존 OCO 자동 덮어쓰기 금지)
            var openConds = await _client.GetConditionalOrdersAsync(seq, "OPEN");
            if (openConds.IsSuccess && openConds.Data != null)
            {
                var existing = openConds.Data.FirstOrDefault(c => string.Equals(c.Symbol, sym, StringComparison.OrdinalIgnoreCase) && string.Equals(c.Type, "OCO", StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    _txtActiveOcoId.Text = existing.ConditionalOrderId;
                    var choice = MessageBox.Show(
                        this,
                        $"이미 {sym}에 진행 중인 OCO 조건주문(ID: {existing.ConditionalOrderId})이 존재합니다.\n토스증권은 종목당 그룹 조건주문(OCO) 1개만 허용합니다.\n\n[예] 기존 OCO를 새 조건으로 수정(교체)  |  [아니오] 기존 OCO 유지",
                        "기존 OCO 감지 (종목당 1개 제한)",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2);
                    if (choice == DialogResult.Yes)
                    {
                        await ModifyTestOcoAsync();
                    }
                    return;
                }
            }

            // 3. OCO 가격 정렬 및 사전 검증
            decimal tp = TossOrderGuardHelper.AlignTickPrice(_numOcoTpTrigger.Value, market, isEtf, roundDown: false);
            decimal slTrigger = TossOrderGuardHelper.AlignTickPrice(_numOcoSlTrigger.Value, market, isEtf, roundDown: true);
            decimal slOrder = TossOrderGuardHelper.CalculateStopLimitOrderPrice(slTrigger, _numStopBufferPct.Value, market, isEtf);

            var priceCheck = TossOrderGuardHelper.ValidateOcoPrices(_lastFetchedTestPrice, tp, tp, slTrigger, slOrder, targetQty);
            if (!priceCheck.Allowed)
            {
                AppendStage1Log($"🚫 OCO 조건 오류: {priceCheck.BlockReason}");
                MessageBox.Show(this, priceCheck.BlockReason, "OCO 조건 검증 실패", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string expireDate = DateTime.Today.AddDays(90).ToString("yyyy-MM-dd");
            string clientOrderId = TossOrderGuardHelper.GenerateClientOrderId("oco");

            var createRes = await _client.CreateConditionalOrderAsync(seq, new TossConditionalOrderCreateRequest
            {
                ClientOrderId = clientOrderId,
                Symbol = sym,
                Type = "OCO",
                Quantity = targetQty,
                OrderType = "LIMIT",
                ExpireDate = expireDate,
                First = new TossConditionLegRequest { OrderSide = "SELL", TriggerPrice = tp, OrderPrice = tp },
                Second = new TossConditionLegRequest { OrderSide = "SELL", TriggerPrice = slTrigger, OrderPrice = slOrder }
            });

            if (!createRes.IsSuccess)
            {
                AppendStage1Log($"❌ OCO 등록 실패({sym}): {createRes.ErrorMessage}");
                HandleApiFailure(createRes.ErrorMessage, createRes.IsIpBlocked, createRes.IsAuthCircuitOpen);
                return;
            }

            _txtActiveOcoId.Text = createRes.Data.ConditionalOrderId;
            TossOrderGuardHelper.AppendLedger(new TossOrderLedgerEntry
            {
                Action = "OCO_CREATE",
                ClientOrderId = clientOrderId,
                ConditionalOrderId = createRes.Data.ConditionalOrderId,
                Market = market == MarketRegion.US ? "US" : "KR",
                Symbol = sym,
                Side = "SELL",
                Quantity = targetQty,
                Price = slOrder,
                Status = "WATCHING",
                Note = $"TP={tp}, SL_trigger={slTrigger}, SL_limit={slOrder}, exp={expireDate}"
            });
            AppendStage1Log($"✅ OCO 등록 완료! id={createRes.Data.ConditionalOrderId}, qty={targetQty}, 익절={tp}, 손절감시={slTrigger}/지정가={slOrder}, 만료={expireDate}");
        }

        private async Task ModifyTestOcoAsync()
        {
            string seq = GetActiveAccountSeqOrWarn();
            if (string.IsNullOrEmpty(seq)) return;
            if (!_isOrderUnlocked)
            {
                MessageBox.Show(this, "🛑 주문 긴급 정지가 잠겨 있습니다.", "긴급 정지 잠금", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string prevId = _txtActiveOcoId.Text.Trim();
            if (string.IsNullOrWhiteSpace(prevId))
            {
                MessageBox.Show(this, "수정할 OCO ID가 없습니다. 먼저 2-C로 OCO를 등록하세요.", "OCO ID 필요", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var market = GetSelectedTestMarket();
            bool isEtf = market == MarketRegion.KR && _chkTestIsEtf.Checked;
            string sym = _txtTestSymbol.Text.Trim().ToUpperInvariant();
            decimal qty = _numTestQty.Value;
            decimal tp = TossOrderGuardHelper.AlignTickPrice(_numOcoTpTrigger.Value, market, isEtf, roundDown: false);
            decimal slTrigger = TossOrderGuardHelper.AlignTickPrice(_numOcoSlTrigger.Value, market, isEtf, roundDown: true);
            decimal slOrder = TossOrderGuardHelper.CalculateStopLimitOrderPrice(slTrigger, _numStopBufferPct.Value, market, isEtf);
            string expireDate = DateTime.Today.AddDays(90).ToString("yyyy-MM-dd");

            var modRes = await _client.ModifyConditionalOrderAsync(seq, prevId, new TossConditionalOrderModifyRequest
            {
                Type = "OCO",
                Quantity = qty,
                OrderType = "LIMIT",
                ExpireDate = expireDate,
                First = new TossConditionLegRequest { OrderSide = "SELL", TriggerPrice = tp, OrderPrice = tp },
                Second = new TossConditionLegRequest { OrderSide = "SELL", TriggerPrice = slTrigger, OrderPrice = slOrder }
            });

            if (!modRes.IsSuccess)
            {
                AppendStage1Log($"❌ OCO 수정 실패(prevId={prevId}): {modRes.ErrorMessage}");
                HandleApiFailure(modRes.ErrorMessage, modRes.IsIpBlocked, modRes.IsAuthCircuitOpen);
                return;
            }

            string newId = modRes.Data.ConditionalOrderId;
            _txtActiveOcoId.Text = newId; // 공식 스펙: 수정 시 기존 ID 무효화 -> 새 ID 즉시 교체!
            TossOrderGuardHelper.AppendLedger(new TossOrderLedgerEntry
            {
                Action = "OCO_MODIFY",
                PrevConditionalOrderId = prevId,
                ConditionalOrderId = newId,
                Market = market == MarketRegion.US ? "US" : "KR",
                Symbol = sym,
                Side = "SELL",
                Quantity = qty,
                Price = slOrder,
                Status = "WATCHING",
                Note = $"ID replaced {prevId} -> {newId}"
            });
            AppendStage1Log($"✅ OCO 수정 완료 (새 ID 자동 교체)! {prevId} → {newId}");
        }

        private async Task DeleteTestOcoAsync()
        {
            string seq = GetActiveAccountSeqOrWarn();
            if (string.IsNullOrEmpty(seq)) return;

            string ocoId = _txtActiveOcoId.Text.Trim();
            if (string.IsNullOrWhiteSpace(ocoId))
            {
                MessageBox.Show(this, "취소할 OCO ID가 없습니다.", "OCO ID 필요", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var delRes = await _client.DeleteConditionalOrderAsync(seq, ocoId);
            if (!delRes.IsSuccess)
            {
                AppendStage1Log($"❌ OCO 취소 실패({ocoId}): {delRes.ErrorMessage}");
                HandleApiFailure(delRes.ErrorMessage, delRes.IsIpBlocked, delRes.IsAuthCircuitOpen);
                return;
            }

            TossOrderGuardHelper.AppendLedger(new TossOrderLedgerEntry
            {
                Action = "OCO_DELETE",
                ConditionalOrderId = ocoId,
                Market = GetSelectedTestMarket() == MarketRegion.US ? "US" : "KR",
                Symbol = _txtTestSymbol.Text.Trim().ToUpperInvariant(),
                Status = "DELETED",
                Note = "Step2 OCO delete"
            });
            _txtActiveOcoId.Text = string.Empty;
            AppendStage1Log($"✅ OCO 취소(DELETE) 완료! id={ocoId}");
        }

        private async Task LiquidateTestHoldingAsync()
        {
            string seq = GetActiveAccountSeqOrWarn();
            if (string.IsNullOrEmpty(seq)) return;

            var market = GetSelectedTestMarket();
            string sym = _txtTestSymbol.Text.Trim().ToUpperInvariant();
            decimal qty = _numTestQty.Value;

            var usage = TossOrderGuardHelper.GetTodayOrderUsage(market, DateTime.Today);
            var guard = TossOrderGuardHelper.ValidateOrderGuard(_isOrderUnlocked, _config, market, "SELL", qty, _lastFetchedTestPrice, usage.TodayBuyNotional, usage.TodayOrderCount);
            if (!guard.Allowed)
            {
                AppendStage1Log($"🚫 청산 차단: {guard.BlockReason}");
                MessageBox.Show(this, guard.BlockReason, "주문 가드레일 차단", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var confirm = MessageBox.Show(
                this,
                $"[Step 2 수동 청산 확인]\n\n{sym} {qty}주를 시장가(MARKET) 매도로 청산하시겠습니까?\n(※ 걸려 있는 OCO가 있으면 먼저 2-E로 취소한 뒤 진행하세요.)",
                "보유 수동 청산 확인",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (confirm != DialogResult.Yes) return;

            string clientOrderId = TossOrderGuardHelper.GenerateClientOrderId("sell");
            var res = await _client.CreateOrderAsync(seq, new TossOrderCreateRequest
            {
                ClientOrderId = clientOrderId,
                Symbol = sym,
                Side = "SELL",
                OrderType = "MARKET",
                TimeInForce = "DAY",
                Quantity = qty,
                Price = null
            });

            if (!res.IsSuccess)
            {
                AppendStage1Log($"❌ 수동 청산 실패({sym}): {res.ErrorMessage}");
                HandleApiFailure(res.ErrorMessage, res.IsIpBlocked, res.IsAuthCircuitOpen);
                return;
            }

            _txtActiveOrderId.Text = res.Data.OrderId;
            TossOrderGuardHelper.AppendLedger(new TossOrderLedgerEntry
            {
                Action = "SELL_LIQUIDATE",
                ClientOrderId = clientOrderId,
                OrderId = res.Data.OrderId,
                Market = market == MarketRegion.US ? "US" : "KR",
                Symbol = sym,
                Side = "SELL",
                Quantity = qty,
                Price = _lastFetchedTestPrice,
                Notional = qty * _lastFetchedTestPrice,
                Status = "SUBMITTED",
                Note = "Step2 manual market liquidation"
            });
            UpdateTodayUsageDisplay();
            AppendStage1Log($"✅ 시장가 청산 주문 접수 완료! symbol={sym}, qty={qty}, orderId={res.Data.OrderId}");
        }

        /// <summary>
        /// [Muse CW-2] 급락 갭으로 손절 지정가가 미체결 상태에 빠진 경우 즉시 화면 경고 + 텔레그램 알림 발송
        /// </summary>
        private async Task CheckStopLossGapAlertAsync()
        {
            string seq = GetActiveAccountSeqOrWarn();
            if (string.IsNullOrEmpty(seq)) return;

            var openOrdersRes = await _client.GetOrdersAsync(seq, "OPEN");
            if (!openOrdersRes.IsSuccess || openOrdersRes.Data == null)
            {
                AppendStage1Log($"❌ 미체결 주문 점검 실패: {openOrdersRes.ErrorMessage}");
                return;
            }

            int alertCount = 0;
            foreach (var ord in openOrdersRes.Data.Where(o => string.Equals(o.Side, "SELL", StringComparison.OrdinalIgnoreCase) && o.Price.HasValue))
            {
                var pRes = await _client.GetCurrentPriceAsync(ord.Symbol);
                if (!pRes.IsSuccess) continue;

                var gap = TossOrderGuardHelper.DetectUnfilledStopLossGap(ord, pRes.Data);
                if (gap.IsGapUnfilled)
                {
                    alertCount++;
                    AppendStage1Log(gap.AlertMessage);
                    await TrySendTelegramGapAlertAsync(gap.AlertMessage);
                    MessageBox.Show(this, gap.AlertMessage, "🚨 손절 미체결 갭 경고", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }

            if (alertCount == 0)
            {
                AppendStage1Log("✅ 급락 갭 미체결 손절 주문이 없습니다.");
            }
        }

        private async Task TrySendTelegramGapAlertAsync(string message)
        {
            try
            {
                var pf = _getLocalPortfolio?.Invoke(MarketRegion.KR) ?? _getLocalPortfolio?.Invoke(MarketRegion.US);
                if (pf != null && pf.EnableMobilePushAlert
                    && !string.IsNullOrWhiteSpace(pf.TelegramBotToken)
                    && !string.IsNullOrWhiteSpace(pf.TelegramChatId))
                {
                    await MobilePushAlertService.SendTelegramAsync(pf.TelegramBotToken, pf.TelegramChatId, message);
                }
            }
            catch { }
        }
    }
}
