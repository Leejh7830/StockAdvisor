using System;
using System.Drawing;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;
using GateHelper.StockAdvisor.Services;

namespace GateHelper.StockAdvisor
{
    public class StockItemDialog : Form
    {
        private TextBox txtSearchQuery;
        private TextBox txtCode;
        private TextBox txtName;
        private RadioButton rdoHolding;
        private RadioButton rdoWatchlist;
        private NumericUpDown numQuantity;
        private NumericUpDown numBuyPrice;
        private TextBox txtMemo;
        private Button btnFetchPrice;
        private Button btnSave;
        private Button btnCancel;
        private CheckBox chkBrokerOrder;
        private CheckBox chkDeductDepositCash;
        private Label lblPreviewPrice;
        private StockSearchPopup _searchPopup;

        private bool _isPriceVerified = false;
        private decimal _verifiedCurrentPrice = 0m;
        private string _verifiedReutersCode = string.Empty;
        private MarketRegion _dialogMarket = MarketRegion.KR;
        private readonly bool _isConvertToHoldingMode = false;
        private readonly bool _wasInitiallyWatchlist = false;
        private readonly bool _wasInitiallyHolding = false;
        private bool _hasAutoCheckedWatchlistConvert = false;

        public StockHoldingItem Item { get; private set; }
        public bool DeductFromDepositCash => chkDeductDepositCash != null && chkDeductDepositCash.Enabled && chkDeductDepositCash.Checked;

        /// <summary>
        /// [Muse CS / CT-2] 신규 매수/보유 전환/병합 추가 시 계좌 예수금에서 매수금액 + 매수수수료(편도)를 차감합니다.
        /// (매도 합산·추가매수 차감과 동일 규칙 및 AA 클램프 규칙 통일: 음수 방지 + 실제 차감액/부족분 투명 반환)
        /// </summary>
        public static (bool Deducted, decimal RequestedAmount, decimal ActualDeducted, decimal Shortfall)
            ApplyDepositCashDeduction(PortfolioData portfolio, int quantity, decimal buyPrice, bool deductRequested, MarketRegion? market = null, bool includeCommission = true)
        {
            if (!deductRequested || portfolio == null || quantity <= 0 || buyPrice <= 0m)
            {
                return (false, 0m, 0m, 0m);
            }

            decimal baseAmount = quantity * buyPrice;
            decimal buyComm = includeCommission
                ? TradeCostHelper.CalculateCommission(baseAmount, market ?? MarketFormatHelper.ActiveMarket)
                : 0m;
            decimal requested = baseAmount + buyComm;
            decimal available = Math.Max(0m, portfolio.DepositCash);
            decimal actual = Math.Min(available, requested);
            decimal shortfall = Math.Max(0m, requested - available);
            portfolio.DepositCash = Math.Max(0m, portfolio.DepositCash - requested);
            return (true, requested, actual, shortfall);
        }

        public StockItemDialog(StockHoldingItem existingItem = null, bool forceConvertToHolding = false)
        {
            _isConvertToHoldingMode = forceConvertToHolding;
            _wasInitiallyWatchlist = existingItem != null && existingItem.IsWatchlist;
            _wasInitiallyHolding = existingItem != null && !existingItem.IsWatchlist && existingItem.Quantity > 0;
            _dialogMarket = existingItem != null
                ? MarketFormatHelper.DetectMarket(existingItem.StockCode)
                : MarketFormatHelper.ActiveMarket;

            string marketLabel = _dialogMarket == MarketRegion.US ? " [미국 US]" : "";
            string baseTitle = existingItem == null
                ? "📌 보유 / 관심 종목 등록"
                : (forceConvertToHolding ? "🛒 관심종목 매수 완료 (보유 전환)" : "✏️ 종목 정보 수정");
            this.Text = baseTitle + marketLabel;
            this.Size = new Size(540, 594);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.BackColor = Color.FromArgb(20, 24, 34);
            this.ForeColor = Color.White;

            InitializeCustomUi();

            if (existingItem != null)
            {
                Item = existingItem;
                _verifiedReutersCode = existingItem.ReutersCode ?? string.Empty;
                txtSearchQuery.Text = existingItem.StockName;
                txtCode.Text = existingItem.StockCode;
                txtName.Text = existingItem.StockName;
                numQuantity.Value = Math.Max(0, existingItem.Quantity);
                numBuyPrice.Value = Math.Max(0, existingItem.BuyPrice);
                txtMemo.Text = existingItem.Memo;
                // [Muse CG-3] 관심종목은 예약매수(IsReservedBuyOrderSet), 보유종목은 자동청산(IsBrokerOrderSet)에서 초기 체크 상태 로드
                chkBrokerOrder.Checked = existingItem.IsWatchlist ? existingItem.IsReservedBuyOrderSet : existingItem.IsBrokerOrderSet;
                lblPreviewPrice.Text = $"현재가: {MarketFormatHelper.FormatPrice(existingItem.CurrentPrice, _dialogMarket)} ({existingItem.ChangeRate:+0.00;-0.00}%)";
                _verifiedCurrentPrice = existingItem.CurrentPrice;
                _isPriceVerified = true;

                if (forceConvertToHolding)
                {
                    rdoHolding.Checked = true;
                    chkBrokerOrder.Checked = false; // 보유 전환 시 기존 예약매수 체크 해제 (자동청산 미설정 상태)
                    chkDeductDepositCash.Checked = true; // 실제 매수 체결 반영 경로이므로 예수금 차감 기본 체크
                    numQuantity.Value = Math.Max(1, existingItem.Quantity);
                    decimal defaultBuy = existingItem.CurrentPrice > 0m
                        ? (_dialogMarket == MarketRegion.US ? Math.Round(existingItem.CurrentPrice, 2) : Math.Round(existingItem.CurrentPrice, 0))
                        : existingItem.BuyPrice;
                    numBuyPrice.Value = Math.Max(0, Math.Min(numBuyPrice.Maximum, defaultBuy));
                    UpdateDeductDepositCashUi();
                    this.Shown += (s, e) =>
                    {
                        numQuantity.Focus();
                        numQuantity.Select(0, numQuantity.Text.Length);
                    };
                }
                else if (existingItem.IsWatchlist)
                {
                    rdoWatchlist.Checked = true;
                    chkDeductDepositCash.Checked = false;
                    UpdateDeductDepositCashUi();
                }
                else
                {
                    rdoHolding.Checked = true;
                    chkDeductDepositCash.Checked = false; // 기존 보유 수정 시 이중 차감 방지를 위해 기본 해제
                    UpdateDeductDepositCashUi();
                }
            }
            else
            {
                Item = new StockHoldingItem();
                chkDeductDepositCash.Checked = false; // 기존 보유 종목 사후 등록 이중 차감 방지를 위해 기본 해제
                UpdateDeductDepositCashUi();
            }
        }

        private void UpdateDeductDepositCashUi(bool autoCheckOnWatchlistConvert = false)
        {
            if (chkDeductDepositCash == null) return;
            bool isHolding = rdoHolding != null && rdoHolding.Checked;

            // [Muse AH] 기존 보유 종목 수정 시 전체 매수금액 이중 차감 원천 방지 (추매는 전용 '추가매수 반영' 사용)
            if (_wasInitiallyHolding)
            {
                chkDeductDepositCash.Enabled = false;
                chkDeductDepositCash.Checked = false;
                chkDeductDepositCash.Text = "기존 보유 수정 시 미차감 (추매는 우클릭 [추가매수 반영] 이용)";
                return;
            }

            chkDeductDepositCash.Enabled = isHolding;
            if (!isHolding)
            {
                chkDeductDepositCash.Checked = false;
                chkDeductDepositCash.Text = "예수금에서 매수금액 차감 (보유 종목 선택 시 활성화)";
                return;
            }

            // [Muse AH/AI] 종목수정에서 관심→보유로 최초 전환 시 1회만 자동 체크 (사용자의 수동 해제 의도 존중)
            if (autoCheckOnWatchlistConvert && _wasInitiallyWatchlist && !_hasAutoCheckedWatchlistConvert)
            {
                _hasAutoCheckedWatchlistConvert = true;
                chkDeductDepositCash.Checked = true;
            }

            decimal estBase = numQuantity.Value * numBuyPrice.Value;
            decimal estComm = TradeCostHelper.CalculateCommission(estBase, _dialogMarket);
            decimal estTotal = estBase + estComm;
            string amtStr = estTotal > 0m ? MarketFormatHelper.FormatPrice(estTotal, _dialogMarket) : "0";
            string commStr = estComm > 0m ? $" · 수수료 {MarketFormatHelper.FormatPrice(estComm, _dialogMarket)} 포함" : " · 수수료 포함";
            chkDeductDepositCash.Text = $"예수금에서 매수금액 차감 (예상: {amtStr}{commStr})";
        }

        private void InitializeCustomUi()
        {
            var pnlMain = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(22, 18, 22, 18),
                ColumnCount = 2,
                RowCount = 11,
                BackColor = Color.FromArgb(20, 24, 34)
            };
            pnlMain.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
            pnlMain.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            pnlMain.RowStyles.Add(new RowStyle(SizeType.Absolute, 32)); // 0: 검색
            pnlMain.RowStyles.Add(new RowStyle(SizeType.Absolute, 32)); // 1: 코드
            pnlMain.RowStyles.Add(new RowStyle(SizeType.Absolute, 32)); // 2: 종목명
            pnlMain.RowStyles.Add(new RowStyle(SizeType.Absolute, 32)); // 3: 종목 구분(보유 vs 관심)
            pnlMain.RowStyles.Add(new RowStyle(SizeType.Absolute, 32)); // 4: 수량
            pnlMain.RowStyles.Add(new RowStyle(SizeType.Absolute, 32)); // 5: 매수가
            pnlMain.RowStyles.Add(new RowStyle(SizeType.Absolute, 28)); // 6: 안내 라벨
            pnlMain.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); // 7: 메모
            pnlMain.RowStyles.Add(new RowStyle(SizeType.Absolute, 32)); // 8: 증권앱 주문 체크
            pnlMain.RowStyles.Add(new RowStyle(SizeType.Absolute, 32)); // 9: 예수금 차감 체크
            pnlMain.RowStyles.Add(new RowStyle(SizeType.Absolute, 45)); // 10: 버튼 행

            Font lblFont = new Font("Malgun Gothic", 9.5f, FontStyle.Bold);
            Font inputFont = new Font("Segoe UI", 9.5f);

            // 1. 종목 검색창 (종목명 or 코드 자유 입력)
            var lblSearch = new Label { Text = "종목명 / 코드:", Font = lblFont, ForeColor = Color.FromArgb(0, 230, 255), Anchor = AnchorStyles.Left };
            var pnlCodeRow = new Panel
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(0)
            };

            _searchPopup = new StockSearchPopup();
            _searchPopup.StockSelected += async (item) =>
            {
                txtSearchQuery.Text = item.Name;
                string fetchKey = item.IsForeign && !string.IsNullOrEmpty(item.ReutersCode) ? item.ReutersCode : item.Code;
                await FetchPriceDirectAsync(fetchKey, item.Name);
            };
            this.FormClosing += (s, e) =>
            {
                _searchPopup?.Close();
                _searchPopup?.Dispose();
            };

            btnFetchPrice = new Button
            {
                Text = "시세 조회",
                Size = new Size(88, 26),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(24, 52, 85),
                ForeColor = Color.FromArgb(0, 216, 255),
                Font = new Font("Malgun Gothic", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnFetchPrice.FlatAppearance.BorderColor = Color.FromArgb(0, 180, 230);
            btnFetchPrice.Click += async (s, e) => await AutoFetchStockInfoAsync();

            txtSearchQuery = new TextBox
            {
                Font = inputFont,
                BackColor = Color.FromArgb(32, 38, 50),
                ForeColor = Color.White,
                MaxLength = 50,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            txtSearchQuery.KeyDown += async (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    await AutoFetchStockInfoAsync();
                }
                else if (e.KeyCode == Keys.Down && _searchPopup.Visible)
                {
                    _searchPopup.FocusList();
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Escape && _searchPopup.Visible)
                {
                    _searchPopup.Close();
                    e.Handled = true;
                }
            };

            void LayoutSearchRow()
            {
                int topY = 3;
                btnFetchPrice.Location = new Point(pnlCodeRow.Width - btnFetchPrice.Width - 3, topY);
                txtSearchQuery.Location = new Point(0, topY);
                txtSearchQuery.Width = Math.Max(50, btnFetchPrice.Left - 8);
            }
            pnlCodeRow.Resize += (s, e) => LayoutSearchRow();
            LayoutSearchRow();

            pnlCodeRow.Controls.Add(txtSearchQuery);
            pnlCodeRow.Controls.Add(btnFetchPrice);

            // 2. 자동 인식된 종목코드 (읽기 전용 표시)
            var lblCode = new Label { Text = "확정 종목코드:", Font = lblFont, ForeColor = Color.FromArgb(160, 180, 200), Anchor = AnchorStyles.Left };
            txtCode = new TextBox
            {
                Dock = DockStyle.Fill,
                Font = inputFont,
                BackColor = Color.FromArgb(24, 28, 38),
                ForeColor = Color.FromArgb(200, 220, 240),
                ReadOnly = true
            };

            // 3. 확정 종목명
            var lblName = new Label { Text = "확정 종목명:", Font = lblFont, ForeColor = Color.FromArgb(160, 180, 200), Anchor = AnchorStyles.Left };
            txtName = new TextBox
            {
                Dock = DockStyle.Fill,
                Font = inputFont,
                BackColor = Color.FromArgb(24, 28, 38),
                ForeColor = Color.FromArgb(200, 220, 240),
                ReadOnly = true
            };

            // 4. 종목 구분 (보유 vs 관심)
            var lblType = new Label { Text = "종목 구분:", Font = lblFont, ForeColor = Color.FromArgb(0, 230, 255), Anchor = AnchorStyles.Left };
            var pnlType = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0)
            };
            rdoHolding = new RadioButton
            {
                Text = "보유 종목",
                Font = inputFont,
                ForeColor = Color.FromArgb(235, 245, 255),
                AutoSize = true,
                Checked = true,
                Margin = new Padding(0, 4, 16, 0),
                Cursor = Cursors.Hand
            };
            rdoWatchlist = new RadioButton
            {
                Text = "★ 관심 종목 (0주 / 매수 타점 대기)",
                Font = inputFont,
                ForeColor = Color.FromArgb(0, 220, 255),
                AutoSize = true,
                Checked = false,
                Margin = new Padding(0, 4, 0, 0),
                Cursor = Cursors.Hand
            };

            rdoHolding.CheckedChanged += (s, e) =>
            {
                if (rdoHolding.Checked)
                {
                    numQuantity.Enabled = true;
                    numBuyPrice.Enabled = true;
                    if (numQuantity.Value <= 0) numQuantity.Value = 1;
                    lblPreviewPrice.Text = "※ 보유 종목으로 등록됩니다. 평단가와 목표가/손절가가 실시간 추적됩니다.";
                }
            };

            rdoWatchlist.CheckedChanged += (s, e) =>
            {
                if (rdoWatchlist.Checked)
                {
                    numQuantity.Value = 0;
                    numQuantity.Enabled = false;
                    numBuyPrice.Value = 0;
                    numBuyPrice.Enabled = false;
                    lblPreviewPrice.Text = "※ 관심 종목으로 등록됩니다. AI 1차 권고 매수가 도달 시 실시간 알림이 제공됩니다.";
                }
            };

            pnlType.Controls.Add(rdoHolding);
            pnlType.Controls.Add(rdoWatchlist);

            // 5. 보유 수량
            var lblQty = new Label { Text = "보유 수량:", Font = lblFont, ForeColor = Color.FromArgb(180, 200, 220), Anchor = AnchorStyles.Left };
            numQuantity = new NumericUpDown
            {
                Dock = DockStyle.Fill,
                Font = inputFont,
                BackColor = Color.FromArgb(32, 38, 50),
                ForeColor = Color.White,
                Maximum = 100000000,
                ThousandsSeparator = true
            };

            // 6. 매수 평단가
            var lblBuy = new Label { Text = _dialogMarket == MarketRegion.US ? "매수 평단가($):" : "매수 평단가:", Font = lblFont, ForeColor = Color.FromArgb(180, 200, 220), Anchor = AnchorStyles.Left };
            numBuyPrice = new NumericUpDown
            {
                Dock = DockStyle.Fill,
                Font = inputFont,
                BackColor = Color.FromArgb(32, 38, 50),
                ForeColor = Color.White,
                Maximum = 1000000000,
                DecimalPlaces = _dialogMarket == MarketRegion.US ? 2 : 0,
                ThousandsSeparator = true
            };
            SmartPriceStepHelper.Attach(numBuyPrice);

            // 7. 실시간 시세 상태 안내
            lblPreviewPrice = new Label
            {
                Text = "※ 종목명(카카오, 테슬라 등) 또는 코드 입력 후 Enter를 누르세요.",
                Font = new Font("Malgun Gothic", 8.5f),
                ForeColor = Color.FromArgb(120, 175, 220),
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };

            // 8. 투자 메모
            var lblMemo = new Label { Text = "투자 메모:", Font = lblFont, ForeColor = Color.FromArgb(180, 200, 220), Anchor = AnchorStyles.Left };
            txtMemo = new TextBox
            {
                Dock = DockStyle.Fill,
                Font = inputFont,
                BackColor = Color.FromArgb(32, 38, 50),
                ForeColor = Color.White,
                Multiline = true
            };

            // 9. 하단 버튼
            var pnlBtns = new Panel
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(0)
            };
            btnCancel = new Button
            {
                Text = "취소",
                Size = new Size(85, 34),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(35, 42, 56),
                ForeColor = Color.FromArgb(200, 215, 230),
                DialogResult = DialogResult.Cancel,
                Cursor = Cursors.Hand,
                Font = new Font("Malgun Gothic", 9f)
            };
            btnCancel.FlatAppearance.BorderSize = 1;
            btnCancel.FlatAppearance.BorderColor = Color.FromArgb(70, 85, 110);

            btnSave = new Button
            {
                Text = "✔ 등록/저장",
                Size = new Size(115, 34),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(16, 120, 175),
                ForeColor = Color.White,
                Font = new Font("Malgun Gothic", 9.2f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnSave.FlatAppearance.BorderSize = 1;
            btnSave.FlatAppearance.BorderColor = Color.FromArgb(0, 200, 255);
            btnSave.Click += async (s, e) => await HandleSaveClickAsync();

            void LayoutActionButtons()
            {
                int btnY = 5;
                btnCancel.Location = new Point(pnlBtns.Width - btnCancel.Width - 3, btnY);
                btnSave.Location = new Point(btnCancel.Left - btnSave.Width - 8, btnY);
            }
            pnlBtns.Resize += (s, e) => LayoutActionButtons();
            LayoutActionButtons();

            pnlBtns.Controls.Add(btnCancel);
            pnlBtns.Controls.Add(btnSave);

            // 8. 증권앱 주문 설정 체크박스 (단독 행 배치로 버튼과 겹침 0% 원천 방지)
            var lblBroker = new Label
            {
                Text = "증권앱 관리:",
                Font = lblFont,
                ForeColor = Color.FromArgb(0, 216, 255),
                Anchor = AnchorStyles.Left,
                AutoSize = true
            };

            chkBrokerOrder = new CheckBox
            {
                Text = "증권앱에 손절/익절 자동청산 주문 걸어둠 (보유종목)",
                Font = new Font("Malgun Gothic", 9f),
                ForeColor = Color.FromArgb(0, 225, 255),
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 4, 0, 0),
                Cursor = Cursors.Hand
            };

            void UpdateBrokerOrderText()
            {
                if (chkBrokerOrder == null) return;
                chkBrokerOrder.Text = rdoWatchlist.Checked
                    ? "증권앱에 지정가 예약매수 주문 걸어둠 (관심종목)"
                    : "증권앱에 손절/익절 자동청산 주문 걸어둠 (보유종목)";
            }
            rdoHolding.CheckedChanged += (s, e) => { UpdateBrokerOrderText(); UpdateDeductDepositCashUi(autoCheckOnWatchlistConvert: rdoHolding.Checked); };
            rdoWatchlist.CheckedChanged += (s, e) => { UpdateBrokerOrderText(); UpdateDeductDepositCashUi(); };
            numQuantity.ValueChanged += (s, e) => UpdateDeductDepositCashUi();
            numBuyPrice.ValueChanged += (s, e) => UpdateDeductDepositCashUi();
            UpdateBrokerOrderText();

            var lblDeposit = new Label
            {
                Text = "예수금 반영:",
                Font = lblFont,
                ForeColor = Color.FromArgb(120, 235, 175),
                Anchor = AnchorStyles.Left,
                AutoSize = true
            };
            chkDeductDepositCash = new CheckBox
            {
                Text = "예수금에서 매수금액 차감 (예상: 0 · 수수료 미포함)",
                Font = new Font("Malgun Gothic", 9f),
                ForeColor = Color.FromArgb(120, 235, 175),
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 4, 0, 0),
                Cursor = Cursors.Hand,
                Checked = _isConvertToHoldingMode
            };

            pnlMain.Controls.Add(lblSearch, 0, 0);
            pnlMain.Controls.Add(pnlCodeRow, 1, 0);

            pnlMain.Controls.Add(lblCode, 0, 1);
            pnlMain.Controls.Add(txtCode, 1, 1);

            pnlMain.Controls.Add(lblName, 0, 2);
            pnlMain.Controls.Add(txtName, 1, 2);

            pnlMain.Controls.Add(lblType, 0, 3);
            pnlMain.Controls.Add(pnlType, 1, 3);

            pnlMain.Controls.Add(lblQty, 0, 4);
            pnlMain.Controls.Add(numQuantity, 1, 4);

            pnlMain.Controls.Add(lblBuy, 0, 5);
            pnlMain.Controls.Add(numBuyPrice, 1, 5);

            pnlMain.Controls.Add(new Label(), 0, 6);
            pnlMain.Controls.Add(lblPreviewPrice, 1, 6);

            pnlMain.Controls.Add(lblMemo, 0, 7);
            pnlMain.Controls.Add(txtMemo, 1, 7);

            pnlMain.Controls.Add(lblBroker, 0, 8);
            pnlMain.Controls.Add(chkBrokerOrder, 1, 8);

            pnlMain.Controls.Add(lblDeposit, 0, 9);
            pnlMain.Controls.Add(chkDeductDepositCash, 1, 9);

            pnlMain.SetColumnSpan(pnlBtns, 2);
            pnlMain.Controls.Add(pnlBtns, 0, 10);

            this.Controls.Add(pnlMain);
            this.CancelButton = btnCancel;
        }

        private async Task<bool> AutoFetchStockInfoAsync()
        {
            string query = txtSearchQuery.Text.Trim();
            if (string.IsNullOrWhiteSpace(query))
            {
                lblPreviewPrice.Text = "종목명 또는 종목코드를 입력해주세요.";
                lblPreviewPrice.ForeColor = Color.Orange;
                return false;
            }

            // 6자리 순수 숫자 코드인 경우 직통 조회
            if (query.Length <= 6 && System.Text.RegularExpressions.Regex.IsMatch(query, @"^\d+$"))
            {
                _searchPopup?.Close();
                return await FetchPriceDirectAsync(query);
            }

            btnFetchPrice.Enabled = false;
            btnFetchPrice.Text = "검색 중...";
            lblPreviewPrice.Text = $"🔍 [{query}] 종목 후보 검색 중...";
            lblPreviewPrice.ForeColor = Color.FromArgb(0, 230, 255);

            try
            {
                var searchResults = await NaverStockPriceService.SearchStockAsync(query, _dialogMarket);
                if (searchResults == null || searchResults.Count == 0)
                {
                    _searchPopup?.Close();
                    _isPriceVerified = false;
                    lblPreviewPrice.Text = $"❌ '{query}' 종목을 네이버 증권에서 찾을 수 없습니다.";
                    lblPreviewPrice.ForeColor = Color.FromArgb(255, 110, 110);
                    return false;
                }

                if (searchResults.Count == 1)
                {
                    _searchPopup?.Close();
                    txtSearchQuery.Text = searchResults[0].Name;
                    string fetchKey = searchResults[0].IsForeign && !string.IsNullOrEmpty(searchResults[0].ReutersCode)
                        ? searchResults[0].ReutersCode
                        : searchResults[0].Code;
                    return await FetchPriceDirectAsync(fetchKey, searchResults[0].Name);
                }
                else
                {
                    // 2건 이상인 경우 드롭다운 후보 리스트 팝업 표시
                    lblPreviewPrice.Text = $"🔍 '{query}' 검색 결과 {searchResults.Count}건. 아래 목록에서 원하는 종목을 선택하세요.";
                    lblPreviewPrice.ForeColor = Color.FromArgb(120, 220, 255);
                    _searchPopup.ShowResults(txtSearchQuery, searchResults);
                    return false;
                }
            }
            catch (Exception ex)
            {
                lblPreviewPrice.Text = $"오류: {ex.Message}";
                lblPreviewPrice.ForeColor = Color.FromArgb(255, 110, 110);
                return false;
            }
            finally
            {
                btnFetchPrice.Enabled = true;
                btnFetchPrice.Text = "시세 조회";
            }
        }

        private async Task<bool> FetchPriceDirectAsync(string code, string fallbackName = null)
        {
            _searchPopup?.Close();
            btnFetchPrice.Enabled = false;
            btnFetchPrice.Text = "조회 중...";

            try
            {
                var priceInfo = await NaverStockPriceService.FetchPriceAsync(code);
                if (priceInfo.IsSuccess)
                {
                    txtCode.Text = priceInfo.StockCode;
                    txtName.Text = !string.IsNullOrEmpty(priceInfo.StockName) ? priceInfo.StockName : (fallbackName ?? string.Empty);
                    _verifiedReutersCode = priceInfo.ReutersCode ?? string.Empty;
                    if (priceInfo.IsForeign)
                    {
                        _dialogMarket = MarketRegion.US;
                        numBuyPrice.DecimalPlaces = 2;
                    }

                    if (numBuyPrice.Value == 0)
                    {
                        numBuyPrice.Value = priceInfo.CurrentPrice;
                    }

                    _verifiedCurrentPrice = priceInfo.CurrentPrice;
                    lblPreviewPrice.Text = $"✔ 조회 성공: {txtName.Text} | 현재가 {MarketFormatHelper.FormatPrice(priceInfo.CurrentPrice, _dialogMarket)} ({priceInfo.ChangeRate:+0.00;-0.00}%)";
                    lblPreviewPrice.ForeColor = Color.FromArgb(70, 230, 140);
                    _isPriceVerified = true;
                    return true;
                }
                else
                {
                    _isPriceVerified = false;
                    lblPreviewPrice.Text = $"❌ 조회 실패: {priceInfo.ErrorMessage}";
                    lblPreviewPrice.ForeColor = Color.FromArgb(255, 110, 110);
                    return false;
                }
            }
            catch (Exception ex)
            {
                _isPriceVerified = false;
                lblPreviewPrice.Text = $"오류: {ex.Message}";
                lblPreviewPrice.ForeColor = Color.FromArgb(255, 110, 110);
                return false;
            }
            finally
            {
                btnFetchPrice.Enabled = true;
                btnFetchPrice.Text = "시세 조회";
            }
        }

        private async Task HandleSaveClickAsync()
        {
            string searchInput = txtSearchQuery.Text.Trim();
            if (string.IsNullOrWhiteSpace(searchInput))
            {
                MessageBox.Show("종목명 또는 종목코드를 입력해주세요.", "입력 확인", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtSearchQuery.Focus();
                return;
            }

            // 시세 검증이 아직 안 된 상태라면 먼저 자동 조회를 시도
            if (!_isPriceVerified || string.IsNullOrWhiteSpace(txtCode.Text))
            {
                bool success = await AutoFetchStockInfoAsync();
                if (!success)
                {
                    MessageBox.Show(
                        "네이버 증권에서 조회되지 않는 종목입니다.\n\n" +
                        "오타나 비정상적인 종목명은 등록할 수 없습니다.\n" +
                        "정확한 종목명(예: 카카오, 삼성전자, 테슬라) 또는 종목코드를 입력해주세요.",
                        "종목 확인 실패",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    txtSearchQuery.Focus();
                    return;
                }
            }

            // 보유 종목 수량·평단 오입력 방어 인터락 (수량↔평단 뒤바뀜 및 비정상 금액 원천 방지)
            if (!rdoWatchlist.Checked)
            {
                int qty = (int)numQuantity.Value;
                decimal buyPrice = numBuyPrice.Value;

                if (qty <= 0)
                {
                    MessageBox.Show("보유 종목의 수량은 1주 이상이어야 합니다.\n(0주 관심종목으로 등록하려면 '★ 관심 종목'을 선택하세요.)", "수량 입력 확인", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    numQuantity.Focus();
                    return;
                }

                if (buyPrice <= 0m)
                {
                    MessageBox.Show("보유 종목의 매수 평단가를 입력해주세요.", "평단가 입력 확인", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    numBuyPrice.Focus();
                    return;
                }

                decimal totalBuyAmount = qty * buyPrice;
                var warnings = new System.Collections.Generic.List<string>();
                bool isUs = _dialogMarket == MarketRegion.US;
                decimal lowPriceThreshold = isUs ? 1m : 100m;
                decimal highTotalThreshold = isUs ? 25000m : 30000000m;

                if (qty >= 1000 && buyPrice <= lowPriceThreshold)
                {
                    warnings.Add("🚨 [수량 ↔ 평단가 뒤바뀜 강력 의심!] 수량이 매우 크고 평단가가 매우 작습니다.");
                }
                if (buyPrice <= lowPriceThreshold)
                {
                    warnings.Add($"• 매수 평단가가 기준 이하({MarketFormatHelper.FormatPrice(buyPrice, _dialogMarket)})로 비정상적으로 낮습니다.");
                }
                if (qty > 100)
                {
                    warnings.Add($"• 보유 수량이 100주를 초과({qty:N0}주)했습니다.");
                }
                if (_verifiedCurrentPrice > 0m)
                {
                    decimal diffRatio = Math.Abs(buyPrice - _verifiedCurrentPrice) / _verifiedCurrentPrice;
                    if (diffRatio >= 0.50m)
                    {
                        warnings.Add($"• 입력 평단({MarketFormatHelper.FormatPrice(buyPrice, _dialogMarket)})이 현재가({MarketFormatHelper.FormatPrice(_verifiedCurrentPrice, _dialogMarket)})와 {diffRatio * 100m:F0}% 이상 차이납니다.");
                    }
                }
                if (totalBuyAmount >= highTotalThreshold)
                {
                    warnings.Add($"• 1종목 총 매수금액이 {MarketFormatHelper.FormatPrice(totalBuyAmount, _dialogMarket)} 이상입니다.");
                }

                if (warnings.Count > 0)
                {
                    string currentPriceInfo = _verifiedCurrentPrice > 0m ? $" (현재가: {MarketFormatHelper.FormatPrice(_verifiedCurrentPrice, _dialogMarket)})" : string.Empty;
                    string msg =
                        "입력하신 보유 수량 또는 매수 평단가에 이상 징후가 감지되었습니다.\n" +
                        "수량과 평단가가 반대로 입력되지 않았는지 반드시 확인해 주세요!\n\n" +
                        string.Join("\n", warnings) + "\n\n" +
                        $"─────────────────────────\n" +
                        $"• 입력 수량 : {qty:N0}주\n" +
                        $"• 입력 평단 : {MarketFormatHelper.FormatPrice(buyPrice, _dialogMarket)}{currentPriceInfo}\n" +
                        $"• 총 매수금 : {MarketFormatHelper.FormatPrice(totalBuyAmount, _dialogMarket)}\n" +
                        $"─────────────────────────\n\n" +
                        "정말 이대로 저장하시겠습니까?";

                    var confirm = MessageBox.Show(
                        msg,
                        "⚠️ 수량·평단 오입력 방지 확인",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2);

                    if (confirm != DialogResult.Yes)
                    {
                        if (buyPrice <= lowPriceThreshold) numBuyPrice.Focus();
                        else numQuantity.Focus();
                        return;
                    }
                }
            }

            // 유효성 검증 완료 후 최종 저장
            Item.StockCode = txtCode.Text.Trim();
            Item.ReutersCode = _verifiedReutersCode;
            Item.StockName = txtName.Text.Trim();
            Item.Quantity = rdoWatchlist.Checked ? 0 : (int)numQuantity.Value;
            Item.BuyPrice = rdoWatchlist.Checked ? 0m : numBuyPrice.Value;
            Item.Memo = txtMemo.Text.Trim();
            ApplyOrderCheckboxToItem(Item, rdoWatchlist.Checked, chkBrokerOrder.Checked, _dialogMarket);

            this.DialogResult = DialogResult.OK;
            this.Close();
        }

        /// <summary>
        /// [Muse CG-3] 등록·수정 폼의 주문 체크박스를 관심종목(예약매수)과 보유종목(자동청산)에 정확히 분리 반영합니다.
        /// </summary>
        public static void ApplyOrderCheckboxToItem(StockHoldingItem item, bool isWatchlist, bool isChecked, MarketRegion market)
        {
            if (item == null) return;
            if (isWatchlist)
            {
                item.IsReservedBuyOrderSet = isChecked;
                item.IsBrokerOrderSet = false;
                item.ReservedBuyOrderMarketDate = isChecked
                    ? (market == MarketRegion.US ? StockVerdictHelper.UsNow : StockVerdictHelper.KstNow).ToString("yyyy-MM-dd")
                    : string.Empty;
            }
            else
            {
                item.IsBrokerOrderSet = isChecked;
                item.IsReservedBuyOrderSet = false;
                item.ReservedBuyOrderMarketDate = string.Empty;
            }
        }
    }

    /// <summary>
    /// 종목 가격대별 지능형 증감 단위(Increment) 자동 보정 헬퍼
    /// (100만원↑: 5,000원 | 10만원대: 1,000원 | 만원대: 100원 | 천원대: 50원 | 천원 미만: 10원)
    /// </summary>
    internal static class SmartPriceStepHelper
    {
        public static decimal GetPriceStep(decimal price)
        {
            decimal abs = Math.Abs(price);
            if (abs >= 1000000m) return 5000m;
            if (abs >= 100000m) return 1000m;
            if (abs >= 10000m) return 100m;
            if (abs >= 1000m) return 50m;
            return 10m;
        }

        public static void Attach(NumericUpDown nud)
        {
            if (nud == null) return;

            Action<decimal> applyStep = val =>
            {
                decimal step = nud.DecimalPlaces > 0 ? (Math.Abs(val) >= 100m ? 1.0m : 0.25m) : GetPriceStep(val);
                if (nud.Increment != step) nud.Increment = step;
            };

            applyStep(nud.Value);
            nud.ValueChanged += (s, e) => applyStep(nud.Value);

            if (nud.Controls.Count > 1 && nud.Controls[1] is TextBox innerTxt)
            {
                innerTxt.TextChanged += (s, e) =>
                {
                    string raw = (innerTxt.Text ?? string.Empty).Replace(",", "").Trim();
                    if (decimal.TryParse(raw, out decimal parsed))
                    {
                        applyStep(parsed);
                    }
                };
            }
        }
    }
}
