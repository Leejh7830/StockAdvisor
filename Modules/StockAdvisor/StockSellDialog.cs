using System;
using System.Drawing;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;

namespace GateHelper.StockAdvisor
{
    /// <summary>
    /// 보유 종목 판매(전량/분할 청산) 입력 및 매매복기 자동 등록 선택 다이얼로그
    /// </summary>
    public class StockSellDialog : Form
    {
        private readonly StockHoldingItem _item;
        private readonly MarketRegion _market;

        private NumericUpDown _numSellPrice;
        private NumericUpDown _numSellQty;
        private NumericUpDown _numBuyCommission;
        private NumericUpDown _numSellCommission;
        private NumericUpDown _numSellTax;
        private Label _lblTaxRuleNote;
        private Label _lblEstProfit;
        private ComboBox _cboExitReason;
        private TextBox _txtMemo;
        private CheckBox _chkRegisterJournal;
        private CheckBox _chkAddToDepositCash;
        private bool _isUpdatingAutoCosts = false;
        private bool _manualSellCommission = false;
        private bool _manualBuyCommission = false;
        private bool _manualSellTax = false;
        private string _lastTaxRuleBaseNote = string.Empty;
        private bool _lastTaxIsEtfExempt = false;

        public decimal SellPrice => _numSellPrice.Value;
        public int SellQuantity => (int)_numSellQty.Value;
        public decimal BuyCommission => _numBuyCommission.Value;
        public decimal SellCommission => _numSellCommission.Value;
        public decimal SellTax => _numSellTax.Value;
        public decimal NetProceeds => (_numSellPrice.Value * (int)_numSellQty.Value) - _numSellCommission.Value - _numSellTax.Value;
        public bool RegisterToTradeJournal => _chkRegisterJournal.Checked;
        public bool AddProceedsToDepositCash => _chkAddToDepositCash.Checked;
        public string ExitReason => _cboExitReason.SelectedItem?.ToString() ?? "수동 청산";
        public string Memo => _txtMemo.Text.Trim();

        public StockSellDialog(StockHoldingItem item)
        {
            _item = item ?? throw new ArgumentNullException(nameof(item));
            _market = MarketFormatHelper.DetectMarket(_item.StockCode);
            InitializeUi();
            RecalculateAutoCosts(force: true);
            UpdateEstimatedProfit();
        }

        private void InitializeUi()
        {
            this.Text = $"종목 판매 — {_item.StockName}";
            this.Size = new Size(465, 580);
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.StartPosition = FormStartPosition.CenterParent;
            this.BackColor = Color.FromArgb(18, 22, 32);
            this.ForeColor = Color.White;
            this.Font = new Font("Malgun Gothic", 9f);

            int y = 16;

            // 1. 헤더
            var lblHeader = new Label
            {
                Text = $"💰 {_item.StockName} ({_item.StockCode}) 판매",
                Font = new Font("Malgun Gothic", 12f, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 230, 180),
                Location = new Point(20, y),
                AutoSize = true,
                UseMnemonic = false
            };
            this.Controls.Add(lblHeader);
            y += 30;

            var lblInfo = new Label
            {
                Text = $"보유 평단: {MarketFormatHelper.FormatPrice(_item.BuyPrice, _market)}  |  현재가: {MarketFormatHelper.FormatPrice(_item.CurrentPrice, _market)}  |  보유: {_item.Quantity:N0}주",
                Font = new Font("Malgun Gothic", 8.5f),
                ForeColor = Color.FromArgb(165, 185, 210),
                Location = new Point(20, y),
                AutoSize = true
            };
            this.Controls.Add(lblInfo);
            y += 28;

            // 2. 판매 단가
            bool isUs = _market == MarketRegion.US;
            var lblPrice = new Label
            {
                Text = isUs ? "판매 단가 ($)" : "판매 단가 (원)",
                Location = new Point(20, y + 4),
                Size = new Size(105, 22),
                ForeColor = Color.FromArgb(215, 228, 245)
            };
            decimal defaultPrice = _item.CurrentPrice > 0 ? _item.CurrentPrice : _item.BuyPrice;
            _numSellPrice = new NumericUpDown
            {
                Location = new Point(130, y),
                Size = new Size(175, 26),
                Minimum = 0,
                Maximum = 100000000,
                ThousandsSeparator = true,
                DecimalPlaces = isUs ? 2 : 0,
                Value = Math.Max(0, Math.Min(100000000, Math.Round(defaultPrice, isUs ? 2 : 0))),
                BackColor = Color.FromArgb(28, 34, 48),
                ForeColor = Color.White,
                Font = new Font("Malgun Gothic", 10f, FontStyle.Bold)
            };
            _numSellPrice.ValueChanged += (s, e) => { RecalculateAutoCosts(force: false); UpdateEstimatedProfit(); };
            SmartPriceStepHelper.Attach(_numSellPrice);

            var btnCurPrice = CreateSmallQuickButton("현재가", new Point(315, y), 85);
            btnCurPrice.Click += (s, e) =>
            {
                if (_item.CurrentPrice > 0)
                {
                    _numSellPrice.Value = Math.Min(_numSellPrice.Maximum, Math.Round(_item.CurrentPrice, isUs ? 2 : 0));
                }
            };

            this.Controls.Add(lblPrice);
            this.Controls.Add(_numSellPrice);
            this.Controls.Add(btnCurPrice);
            y += 38;

            // 3. 판매 수량
            var lblQty = new Label
            {
                Text = "판매 수량 (주)",
                Location = new Point(20, y + 4),
                Size = new Size(105, 22),
                ForeColor = Color.FromArgb(215, 228, 245)
            };
            int maxQty = Math.Max(1, _item.Quantity);
            _numSellQty = new NumericUpDown
            {
                Location = new Point(130, y),
                Size = new Size(175, 26),
                Minimum = 1,
                Maximum = maxQty,
                ThousandsSeparator = true,
                Value = maxQty,
                BackColor = Color.FromArgb(28, 34, 48),
                ForeColor = Color.White,
                Font = new Font("Malgun Gothic", 10f, FontStyle.Bold)
            };
            _numSellQty.ValueChanged += (s, e) => { RecalculateAutoCosts(force: false); UpdateEstimatedProfit(); };

            var btnHalf = CreateSmallQuickButton("50%", new Point(315, y), 40);
            btnHalf.Click += (s, e) => _numSellQty.Value = Math.Max(1, maxQty / 2);

            var btnAll = CreateSmallQuickButton("전량", new Point(360, y), 40);
            btnAll.Click += (s, e) => _numSellQty.Value = maxQty;

            this.Controls.Add(lblQty);
            this.Controls.Add(_numSellQty);
            this.Controls.Add(btnHalf);
            this.Controls.Add(btnAll);
            y += 38;

            // 3-2. [Muse CS / CT-1 / CT-5] 수수료 및 매도 세금 자동 계산 + 수동 수정 영역
            decimal ratePct = TradeCostHelper.GetConfiguredCommissionRatePct(_market);
            string unitStr = isUs ? "$" : "원";

            var lblSellComm = new Label
            {
                Text = $"매도 수수료 ({unitStr})",
                Location = new Point(20, y + 4),
                Size = new Size(105, 22),
                ForeColor = Color.FromArgb(215, 228, 245)
            };
            _numSellCommission = new NumericUpDown
            {
                Location = new Point(130, y),
                Size = new Size(115, 25),
                Minimum = 0,
                Maximum = 100000000,
                ThousandsSeparator = true,
                DecimalPlaces = isUs ? 2 : 0,
                BackColor = Color.FromArgb(28, 34, 48),
                ForeColor = Color.White,
                Font = new Font("Malgun Gothic", 9.2f)
            };
            _numSellCommission.ValueChanged += (s, e) =>
            {
                if (!_isUpdatingAutoCosts)
                {
                    _manualSellCommission = true;
                    UpdateTaxRuleNoteDisplay();
                }
                UpdateEstimatedProfit();
            };

            var lblBuyComm = new Label
            {
                Text = "매수수수료",
                Location = new Point(252, y + 4),
                Size = new Size(68, 22),
                ForeColor = Color.FromArgb(165, 185, 210),
                Font = new Font("Malgun Gothic", 8.2f)
            };
            _numBuyCommission = new NumericUpDown
            {
                Location = new Point(322, y),
                Size = new Size(105, 25),
                Minimum = 0,
                Maximum = 100000000,
                ThousandsSeparator = true,
                DecimalPlaces = isUs ? 2 : 0,
                BackColor = Color.FromArgb(28, 34, 48),
                ForeColor = Color.White,
                Font = new Font("Malgun Gothic", 9.2f)
            };
            _numBuyCommission.ValueChanged += (s, e) =>
            {
                if (!_isUpdatingAutoCosts)
                {
                    _manualBuyCommission = true;
                    UpdateTaxRuleNoteDisplay();
                }
                UpdateEstimatedProfit();
            };

            this.Controls.Add(lblSellComm);
            this.Controls.Add(_numSellCommission);
            this.Controls.Add(lblBuyComm);
            this.Controls.Add(_numBuyCommission);
            y += 32;

            var lblSellTax = new Label
            {
                Text = isUs ? "제비용 ($)" : "매도 세금 (원)",
                Location = new Point(20, y + 4),
                Size = new Size(105, 22),
                ForeColor = Color.FromArgb(215, 228, 245)
            };
            _numSellTax = new NumericUpDown
            {
                Location = new Point(130, y),
                Size = new Size(115, 25),
                Minimum = 0,
                Maximum = 100000000,
                ThousandsSeparator = true,
                DecimalPlaces = isUs ? 2 : 0,
                BackColor = Color.FromArgb(28, 34, 48),
                ForeColor = Color.White,
                Font = new Font("Malgun Gothic", 9.2f)
            };
            _numSellTax.ValueChanged += (s, e) =>
            {
                if (!_isUpdatingAutoCosts)
                {
                    _manualSellTax = true;
                    UpdateTaxRuleNoteDisplay();
                }
                UpdateEstimatedProfit();
            };

            var btnAutoCalc = CreateSmallQuickButton("자동계산", new Point(352, y), 75);
            btnAutoCalc.Click += (s, e) =>
            {
                _manualSellCommission = false;
                _manualBuyCommission = false;
                _manualSellTax = false;
                RecalculateAutoCosts(force: true);
                UpdateEstimatedProfit();
            };

            this.Controls.Add(lblSellTax);
            this.Controls.Add(_numSellTax);
            this.Controls.Add(btnAutoCalc);
            y += 28;

            _lblTaxRuleNote = new Label
            {
                Text = $"수수료율 {ratePct:0.####}% 적용",
                Location = new Point(130, y),
                Size = new Size(305, 18),
                Font = new Font("Malgun Gothic", 8.0f),
                ForeColor = Color.FromArgb(140, 210, 245)
            };
            this.Controls.Add(_lblTaxRuleNote);
            y += 24;

            // 4. 예상 실현 손익 박스 (세후 왕복 손익 + 예수금 세후 입금액 병기)
            var pnlEst = new Panel
            {
                Location = new Point(20, y),
                Size = new Size(408, 52),
                BackColor = Color.FromArgb(24, 30, 44),
                BorderStyle = BorderStyle.FixedSingle
            };
            _lblEstProfit = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Malgun Gothic", 9.0f, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 230, 140)
            };
            pnlEst.Controls.Add(_lblEstProfit);
            this.Controls.Add(pnlEst);
            y += 62;

            // 5. 판매 대금 예수금 자동 합산 체크박스 (디폴트 체크됨 — 세후 순입금액 기준)
            _chkAddToDepositCash = new CheckBox
            {
                Text = "세후 판매 대금(매도금 − 매도수수료 − 세금)을 예수금에 자동 합산",
                Location = new Point(20, y),
                Size = new Size(410, 24),
                Checked = true,
                ForeColor = Color.FromArgb(120, 235, 175),
                Font = new Font("Malgun Gothic", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            this.Controls.Add(_chkAddToDepositCash);
            y += 28;

            // 6. 매매복기 등록 체크박스 (디폴트 체크됨)
            _chkRegisterJournal = new CheckBox
            {
                Text = "매매복기에 등록 (실현 손익 · 승률 통계에 자동 기록)",
                Location = new Point(20, y),
                Size = new Size(380, 24),
                Checked = true,
                ForeColor = Color.FromArgb(0, 225, 255),
                Font = new Font("Malgun Gothic", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _chkRegisterJournal.CheckedChanged += (s, e) =>
            {
                bool on = _chkRegisterJournal.Checked;
                _cboExitReason.Enabled = on;
                _txtMemo.Enabled = on;
            };
            this.Controls.Add(_chkRegisterJournal);
            y += 30;

            // 6. 청산 사유 & 메모 (매매복기 옵션 연동)
            var lblReason = new Label
            {
                Text = "청산 사유",
                Location = new Point(20, y + 4),
                Size = new Size(105, 22),
                ForeColor = Color.FromArgb(180, 195, 215)
            };
            _cboExitReason = new ComboBox
            {
                Location = new Point(130, y),
                Size = new Size(270, 25),
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(28, 34, 48),
                ForeColor = Color.White
            };
            _cboExitReason.Items.AddRange(new object[]
            {
                "목표가 익절",
                "분할 익절",
                "손절선 준수",
                "비중 축소/교체",
                "수동 청산"
            });
            if (_item.TargetStopPrice > 0m && _item.CurrentPrice > 0m && _item.CurrentPrice <= _item.TargetStopPrice)
                _cboExitReason.SelectedItem = "손절선 준수";
            else if (_item.BuyPrice > 0m && _item.CurrentPrice > 0m && _item.CurrentPrice < _item.BuyPrice)
                _cboExitReason.SelectedItem = "비중 축소/교체";
            else
                _cboExitReason.SelectedIndex = 0;
            this.Controls.Add(lblReason);
            this.Controls.Add(_cboExitReason);
            y += 34;

            var lblMemo = new Label
            {
                Text = "복기 메모 (선택)",
                Location = new Point(20, y + 4),
                Size = new Size(105, 22),
                ForeColor = Color.FromArgb(180, 195, 215)
            };
            _txtMemo = new TextBox
            {
                Location = new Point(130, y),
                Size = new Size(270, 24),
                BackColor = Color.FromArgb(28, 34, 48),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };
            this.Controls.Add(lblMemo);
            this.Controls.Add(_txtMemo);
            y += 42;

            // 7. 하단 확인/취소 버튼
            var btnOk = new Button
            {
                Text = "💰 판매 완료",
                Location = new Point(185, y),
                Size = new Size(115, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(0, 140, 105),
                ForeColor = Color.White,
                Font = new Font("Malgun Gothic", 9.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnOk.FlatAppearance.BorderSize = 0;
            btnOk.Click += (s, e) =>
            {
                if (_numSellPrice.Value <= 0)
                {
                    MessageBox.Show(this, "판매 단가를 0원보다 크게 입력해주세요.", "입력 확인", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                // [Muse CG-15] 현재가 대비 ±50% 초과 괴리 입력 시 오타 방지 확인창
                if (_item != null && _item.CurrentPrice > 0m)
                {
                    decimal ratio = _numSellPrice.Value / _item.CurrentPrice;
                    if (ratio < 0.5m || ratio > 1.5m)
                    {
                        var warn = MessageBox.Show(
                            this,
                            $"입력한 판매 단가({MarketFormatHelper.Fmt(_numSellPrice.Value)})가 현재가({MarketFormatHelper.Fmt(_item.CurrentPrice)}) 대비 ±50% 이상 차이납니다.\n오타가 아닌지 확인 후 그대로 진행하시겠습니까?",
                            "판매 단가 재확인",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Warning,
                            MessageBoxDefaultButton.Button2);
                        if (warn != DialogResult.Yes) return;
                    }
                }
                this.DialogResult = DialogResult.OK;
                this.Close();
            };

            var btnCancel = new Button
            {
                Text = "취소",
                Location = new Point(310, y),
                Size = new Size(90, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(42, 48, 64),
                ForeColor = Color.FromArgb(200, 210, 225),
                Font = new Font("Malgun Gothic", 9.5f),
                Cursor = Cursors.Hand
            };
            btnCancel.FlatAppearance.BorderSize = 0;
            btnCancel.Click += (s, e) =>
            {
                this.DialogResult = DialogResult.Cancel;
                this.Close();
            };

            this.Controls.Add(btnOk);
            this.Controls.Add(btnCancel);
            this.AcceptButton = btnOk;
            this.CancelButton = btnCancel;
        }

        private Button CreateSmallQuickButton(string text, Point loc, int width)
        {
            var btn = new Button
            {
                Text = text,
                Location = loc,
                Size = new Size(width, 26),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(34, 44, 64),
                ForeColor = Color.FromArgb(190, 220, 255),
                Font = new Font("Malgun Gothic", 8f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                TabStop = false
            };
            btn.FlatAppearance.BorderColor = Color.FromArgb(60, 82, 118);
            btn.FlatAppearance.BorderSize = 1;
            return btn;
        }

        private void RecalculateAutoCosts(bool force)
        {
            decimal sellAmount = _numSellPrice.Value * (int)_numSellQty.Value;
            decimal buyAmount = _item.BuyPrice * (int)_numSellQty.Value;
            decimal ratePct = TradeCostHelper.GetConfiguredCommissionRatePct(_market);
            decimal sellComm = TradeCostHelper.CalculateCommission(sellAmount, _market, ratePct);
            decimal buyComm = TradeCostHelper.CalculateCommission(buyAmount, _market, ratePct);
            var taxRes = TradeCostHelper.CalculateSellTax(sellAmount, _market, _item.StockName, _item.IsLongTermEtf);

            _lastTaxRuleBaseNote = $"수수료 {ratePct:0.####}% | {taxRes.TaxRuleLabel}";
            _lastTaxIsEtfExempt = taxRes.IsEtfExempt;

            _isUpdatingAutoCosts = true;
            try
            {
                // [Muse CU-2] 칸별 수동 잠금: 수정하지 않은 칸은 단가/수량 변경 시 계속 자동 갱신
                if (force || !_manualSellCommission)
                    _numSellCommission.Value = Math.Max(0m, Math.Min(_numSellCommission.Maximum, sellComm));
                if (force || !_manualBuyCommission)
                    _numBuyCommission.Value = Math.Max(0m, Math.Min(_numBuyCommission.Maximum, buyComm));
                if (force || !_manualSellTax)
                    _numSellTax.Value = Math.Max(0m, Math.Min(_numSellTax.Maximum, taxRes.TaxAmount));
            }
            finally
            {
                _isUpdatingAutoCosts = false;
            }

            UpdateTaxRuleNoteDisplay();
        }

        private void UpdateTaxRuleNoteDisplay()
        {
            bool anyManual = _manualSellCommission || _manualBuyCommission || _manualSellTax;
            _lblTaxRuleNote.Text = anyManual
                ? $"{_lastTaxRuleBaseNote} · ✎ 수동 수정됨"
                : _lastTaxRuleBaseNote;
            _lblTaxRuleNote.ForeColor = anyManual
                ? Color.FromArgb(255, 210, 120)
                : (_lastTaxIsEtfExempt ? Color.FromArgb(110, 240, 175) : Color.FromArgb(145, 200, 245));
        }

        private void UpdateEstimatedProfit()
        {
            decimal sellPrice = _numSellPrice.Value;
            int qty = (int)_numSellQty.Value;
            decimal buyPrice = _item.BuyPrice;
            decimal totalCost = _numBuyCommission.Value + _numSellCommission.Value + _numSellTax.Value;
            decimal netPnl = ((sellPrice - buyPrice) * qty) - totalCost;
            decimal buyTotal = buyPrice * qty;
            decimal netRate = buyTotal > 0m ? Math.Round(netPnl / buyTotal * 100m, 2) : 0m;
            decimal netProceeds = (sellPrice * qty) - _numSellCommission.Value - _numSellTax.Value;
            string mode = (qty >= _item.Quantity) ? "전량 청산" : $"부분 매도 (잔여 {_item.Quantity - qty:N0}주)";

            _lblEstProfit.Text = $"[{mode}] 세후 손익: {MarketFormatHelper.FormatSignedAmount(netPnl, _market)} ({netRate:+0.00;-0.00}%)\n" +
                                 $"예수금 순입금: {MarketFormatHelper.FormatPrice(netProceeds, _market)} (총비용 {MarketFormatHelper.FormatPrice(totalCost, _market)})";
            if (netPnl > 0) _lblEstProfit.ForeColor = Color.FromArgb(0, 230, 140);
            else if (netPnl < 0) _lblEstProfit.ForeColor = Color.FromArgb(255, 100, 110);
            else _lblEstProfit.ForeColor = Color.FromArgb(200, 210, 225);
        }
    }
}
