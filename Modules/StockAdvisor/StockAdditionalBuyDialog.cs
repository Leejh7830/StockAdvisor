using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;

namespace GateHelper.StockAdvisor
{
    /// <summary>
    /// 보유 종목 추가매수(추매) 체결 반영 다이얼로그
    /// - 가중평균 평단가 자동 계산, 예약매수 체크 해제, 예수금 차감(선택), 매매복기 추가매수 이력 기록(선택)
    /// </summary>
    public class StockAdditionalBuyDialog : Form
    {
        private readonly StockHoldingItem _item;
        private readonly MarketRegion _market;

        private NumericUpDown _numAddPrice;
        private NumericUpDown _numAddQty;
        private Label _lblPreview;
        private CheckBox _chkDeductDepositCash;
        private CheckBox _chkRegisterJournal;
        private TextBox _txtMemo;

        public decimal AddedPrice => _numAddPrice.Value;
        public int AddedQuantity => (int)_numAddQty.Value;
        public bool DeductFromDepositCash => _chkDeductDepositCash.Checked;
        public bool RegisterToTradeJournal => _chkRegisterJournal.Checked;
        public string Memo => _txtMemo.Text.Trim();

        public StockAdditionalBuyDialog(StockHoldingItem item)
        {
            _item = item ?? throw new ArgumentNullException(nameof(item));
            _market = MarketFormatHelper.DetectMarket(_item.StockCode);
            InitializeUi();
            UpdatePreview();
        }

        /// <summary>
        /// 가중평균 평단가 계산기 (KR: 원 단위 반올림 AwayFromZero / US: 센트 소수 2자리 반올림 AwayFromZero)
        /// </summary>
        public static (int NewQuantity, decimal NewAvgPrice, decimal AddedAmount) CalculateWeightedAverage(
            int currentQty,
            decimal currentAvgPrice,
            int addedQty,
            decimal addedPrice,
            MarketRegion market)
        {
            if (addedQty <= 0 || addedPrice <= 0m)
            {
                return (currentQty, currentAvgPrice, 0m);
            }

            int safeCurrentQty = Math.Max(0, currentQty);
            decimal safeCurrentAvg = Math.Max(0m, currentAvgPrice);
            int newQty = safeCurrentQty + addedQty;
            decimal addedAmount = addedPrice * addedQty;
            decimal totalCost = (safeCurrentQty * safeCurrentAvg) + addedAmount;
            int decimals = market == MarketRegion.US ? 2 : 0;
            decimal newAvg = newQty > 0
                ? Math.Round(totalCost / newQty, decimals, MidpointRounding.AwayFromZero)
                : 0m;
            return (newQty, newAvg, addedAmount);
        }

        /// <summary>
        /// 추가매수 입력 방어 인터락 (수량·가격 0 이하 차단, 수량↔가격 뒤바뀜 의심 및 비정상 괴리 경고)
        /// </summary>
        public static (bool IsValid, bool NeedsConfirmation, string Message) ValidateInput(
            int addedQty,
            decimal addedPrice,
            decimal referencePrice,
            MarketRegion market)
        {
            if (addedQty <= 0)
            {
                return (false, false, "추가매수 체결 수량은 1주 이상이어야 합니다.");
            }
            if (addedPrice <= 0m)
            {
                return (false, false, "추가매수 체결 단가를 0보다 크게 입력해주세요.");
            }

            bool isUs = market == MarketRegion.US;
            decimal lowPriceThreshold = isUs ? 1m : 100m;
            decimal highTotalThreshold = isUs ? 25000m : 30000000m;
            decimal totalAddedAmount = addedQty * addedPrice;

            var warnings = new List<string>();
            if (addedQty >= 1000 && addedPrice <= lowPriceThreshold)
            {
                warnings.Add("🚨 [수량 ↔ 체결가 뒤바뀜 강력 의심!] 수량이 매우 크고 체결가가 매우 작습니다.");
            }
            if (addedPrice <= lowPriceThreshold)
            {
                warnings.Add($"• 체결 단가가 기준 이하({MarketFormatHelper.FormatPrice(addedPrice, market)})로 비정상적으로 낮습니다.");
            }
            if (addedQty > 100)
            {
                warnings.Add($"• 추가매수 수량이 100주를 초과({addedQty:N0}주)했습니다.");
            }
            if (referencePrice > 0m)
            {
                decimal diffRatio = Math.Abs(addedPrice - referencePrice) / referencePrice;
                if (diffRatio >= 0.50m)
                {
                    warnings.Add($"• 체결 단가({MarketFormatHelper.FormatPrice(addedPrice, market)})가 현재가({MarketFormatHelper.FormatPrice(referencePrice, market)})와 50% 이상 차이납니다.");
                }
            }
            if (totalAddedAmount >= highTotalThreshold)
            {
                warnings.Add($"• 추가 매입 금액이 {MarketFormatHelper.FormatPrice(totalAddedAmount, market)}으로 매우 큽니다.");
            }

            if (warnings.Count > 0)
            {
                string msg = "입력하신 추가매수 내역에 오입력 의심 항목이 있습니다:\n\n" +
                             string.Join("\n", warnings) +
                             "\n\n그대로 반영하시겠습니까?";
                return (true, true, msg);
            }

            return (true, false, string.Empty);
        }

        /// <summary>
        /// 보유 종목에 추가매수 결과를 반영합니다. (단위 테스트 및 UI 공용 단일 진입점)
        /// - 수량 합산, 가중평균 평단 갱신, 예약매수 체크 해제/경보 초기화, 예수금 차감(선택), 복기 항목 생성(선택)
        /// </summary>
        public static (bool Applied, int NewQuantity, decimal NewAvgPrice, decimal AddedAmount, decimal ActualCashDeducted, decimal CashShortfall, TradeJournalEntry JournalEntry)
            ApplyAdditionalBuy(
                StockHoldingItem item,
                PortfolioData portfolio,
                int addedQty,
                decimal addedPrice,
                bool deductDepositCash,
                bool registerJournal,
                string memo,
                MarketRegion market)
        {
            if (item == null || addedQty <= 0 || addedPrice <= 0m)
            {
                return (false, item?.Quantity ?? 0, item?.BuyPrice ?? 0m, 0m, 0m, 0m, null);
            }

            int oldQty = item.Quantity;
            decimal oldAvg = item.BuyPrice;
            var calc = CalculateWeightedAverage(oldQty, oldAvg, addedQty, addedPrice, market);

            item.Quantity = calc.NewQuantity;
            item.BuyPrice = calc.NewAvgPrice;
            item.IsReservedBuyOrderSet = false;
            item.WasReservedBuyCancelAlerted = false;

            if (string.IsNullOrWhiteSpace(item.EntryStrategy))
            {
                item.EntryStrategy = StockHoldingItem.NormalizeEntryStrategy(item);
            }

            decimal buyComm = TradeCostHelper.CalculateCommission(calc.AddedAmount, market);
            decimal totalDeductRequested = calc.AddedAmount + buyComm;
            decimal actualCashDeducted = 0m;
            decimal cashShortfall = 0m;
            if (deductDepositCash && portfolio != null)
            {
                decimal available = Math.Max(0m, portfolio.DepositCash);
                actualCashDeducted = Math.Min(available, totalDeductRequested);
                cashShortfall = Math.Max(0m, totalDeductRequested - available);
                portfolio.DepositCash = Math.Max(0m, portfolio.DepositCash - totalDeductRequested);
            }

            TradeJournalEntry journalEntry = null;
            if (registerJournal)
            {
                string autoNote = $"기존 {oldQty:N0}주({MarketFormatHelper.FormatPrice(oldAvg, market)}) → 합산 {calc.NewQuantity:N0}주({MarketFormatHelper.FormatPrice(calc.NewAvgPrice, market)})";
                string fullMemo = string.IsNullOrWhiteSpace(memo) ? autoNote : $"{memo.Trim()} | {autoNote}";
                journalEntry = new TradeJournalEntry
                {
                    TradeDate = DateTime.Now,
                    TradeType = "추가매수",
                    StockCode = item.StockCode,
                    StockName = item.StockName,
                    EntryStrategy = StockHoldingItem.NormalizeEntryStrategy(item),
                    ExitReason = "추가매수",
                    BuyPrice = addedPrice,
                    SellPrice = 0m,
                    Quantity = addedQty,
                    BuyCommission = buyComm,
                    Memo = fullMemo
                };
            }

            return (true, calc.NewQuantity, calc.NewAvgPrice, calc.AddedAmount, actualCashDeducted, cashShortfall, journalEntry);
        }

        private void InitializeUi()
        {
            bool isUs = _market == MarketRegion.US;
            this.Text = $"추가매수 반영 — {_item.StockName}";
            this.Size = new Size(450, 412);
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.StartPosition = FormStartPosition.CenterParent;
            this.BackColor = Color.FromArgb(18, 22, 32);
            this.ForeColor = Color.White;
            this.Font = new Font("Malgun Gothic", 9f);

            int y = 16;

            var lblHeader = new Label
            {
                Text = $"➕ {_item.StockName} ({_item.StockCode}) 추가매수 반영",
                Font = new Font("Malgun Gothic", 11.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 225, 255),
                Location = new Point(20, y),
                AutoSize = true,
                UseMnemonic = false
            };
            this.Controls.Add(lblHeader);
            y += 30;

            var lblInfo = new Label
            {
                Text = $"현재 보유: {_item.Quantity:N0}주  |  기존 평단: {MarketFormatHelper.FormatPrice(_item.BuyPrice, _market)}  |  현재가: {MarketFormatHelper.FormatPrice(_item.CurrentPrice, _market)}",
                Font = new Font("Malgun Gothic", 8.5f),
                ForeColor = Color.FromArgb(165, 185, 210),
                Location = new Point(20, y),
                AutoSize = true
            };
            this.Controls.Add(lblInfo);
            y += 28;

            // 1. 추가매수 체결 단가
            var lblPrice = new Label
            {
                Text = isUs ? "체결 단가 ($)" : "체결 단가 (원)",
                Location = new Point(20, y + 4),
                Size = new Size(105, 22),
                ForeColor = Color.FromArgb(215, 228, 245)
            };
            decimal defaultPrice = _item.CurrentPrice > 0m ? _item.CurrentPrice : _item.BuyPrice;
            _numAddPrice = new NumericUpDown
            {
                Location = new Point(130, y),
                Size = new Size(185, 26),
                Minimum = 0,
                Maximum = 100000000,
                ThousandsSeparator = true,
                DecimalPlaces = isUs ? 2 : 0,
                Value = Math.Max(0, Math.Min(100000000, Math.Round(defaultPrice, isUs ? 2 : 0))),
                BackColor = Color.FromArgb(28, 34, 48),
                ForeColor = Color.White,
                Font = new Font("Malgun Gothic", 10f, FontStyle.Bold)
            };
            _numAddPrice.ValueChanged += (s, e) => UpdatePreview();
            SmartPriceStepHelper.Attach(_numAddPrice);

            var btnCurPrice = CreateSmallQuickButton("현재가", new Point(325, y), 85);
            btnCurPrice.Click += (s, e) =>
            {
                if (_item.CurrentPrice > 0m)
                {
                    _numAddPrice.Value = Math.Min(_numAddPrice.Maximum, Math.Round(_item.CurrentPrice, isUs ? 2 : 0));
                }
            };
            this.Controls.Add(lblPrice);
            this.Controls.Add(_numAddPrice);
            this.Controls.Add(btnCurPrice);
            y += 38;

            // 2. 추가매수 체결 수량
            var lblQty = new Label
            {
                Text = "체결 수량 (주)",
                Location = new Point(20, y + 4),
                Size = new Size(105, 22),
                ForeColor = Color.FromArgb(215, 228, 245)
            };
            _numAddQty = new NumericUpDown
            {
                Location = new Point(130, y),
                Size = new Size(185, 26),
                Minimum = 1,
                Maximum = 10000000,
                ThousandsSeparator = true,
                Value = 1,
                BackColor = Color.FromArgb(28, 34, 48),
                ForeColor = Color.White,
                Font = new Font("Malgun Gothic", 10f, FontStyle.Bold)
            };
            _numAddQty.ValueChanged += (s, e) => UpdatePreview();

            var btnSameQty = CreateSmallQuickButton($"동일({_item.Quantity}주)", new Point(325, y), 85);
            btnSameQty.Click += (s, e) =>
            {
                if (_item.Quantity >= 1)
                {
                    _numAddQty.Value = Math.Min(_numAddQty.Maximum, _item.Quantity);
                }
            };
            this.Controls.Add(lblQty);
            this.Controls.Add(_numAddQty);
            this.Controls.Add(btnSameQty);
            y += 38;

            // 3. 반영 후 미리보기 박스
            _lblPreview = new Label
            {
                Location = new Point(20, y),
                Size = new Size(390, 44),
                BackColor = Color.FromArgb(24, 34, 52),
                ForeColor = Color.FromArgb(120, 235, 255),
                Font = new Font("Malgun Gothic", 9f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(10, 4, 10, 4),
                BorderStyle = BorderStyle.FixedSingle
            };
            this.Controls.Add(_lblPreview);
            y += 54;

            // 4. 예수금 차감 체크박스 (매도 다이얼로그 예수금 합산과 대칭: 기본 체크 · 수수료 포함)
            _chkDeductDepositCash = new CheckBox
            {
                Text = "매수 대금(수수료 포함)을 계좌 예수금(현금)에서 자동 차감",
                Location = new Point(20, y),
                Size = new Size(390, 24),
                Checked = true,
                ForeColor = Color.FromArgb(120, 235, 175),
                Font = new Font("Malgun Gothic", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            this.Controls.Add(_chkDeductDepositCash);
            y += 28;

            // 5. 매매복기 추가매수 이력 기록 체크박스 (매도 다이얼로그와 대칭: 기본 체크)
            _chkRegisterJournal = new CheckBox
            {
                Text = "매매복기에 추가매수 기록 남기기 (승률 통계 미포함 · 이력용)",
                Location = new Point(20, y),
                Size = new Size(390, 24),
                Checked = true,
                ForeColor = Color.FromArgb(0, 225, 255),
                Font = new Font("Malgun Gothic", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _chkRegisterJournal.CheckedChanged += (s, e) => _txtMemo.Enabled = _chkRegisterJournal.Checked;
            this.Controls.Add(_chkRegisterJournal);
            y += 32;

            // 6. 메모
            var lblMemo = new Label
            {
                Text = "메모 (선택)",
                Location = new Point(20, y + 4),
                Size = new Size(105, 22),
                ForeColor = Color.FromArgb(180, 195, 215)
            };
            _txtMemo = new TextBox
            {
                Location = new Point(130, y),
                Size = new Size(280, 24),
                BackColor = Color.FromArgb(28, 34, 48),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };
            this.Controls.Add(lblMemo);
            this.Controls.Add(_txtMemo);
            y += 42;

            // 7. 확인 / 취소 버튼
            var btnOk = new Button
            {
                Text = "➕ 추가매수 반영",
                Location = new Point(185, y),
                Size = new Size(125, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(0, 130, 185),
                ForeColor = Color.White,
                Font = new Font("Malgun Gothic", 9.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnOk.FlatAppearance.BorderSize = 0;
            btnOk.Click += (s, e) =>
            {
                var check = ValidateInput((int)_numAddQty.Value, _numAddPrice.Value, _item.CurrentPrice, _market);
                if (!check.IsValid)
                {
                    MessageBox.Show(this, check.Message, "입력 확인", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (check.NeedsConfirmation)
                {
                    var ans = MessageBox.Show(this, check.Message, "추가매수 오입력 확인", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                    if (ans != DialogResult.Yes) return;
                }
                this.DialogResult = DialogResult.OK;
                this.Close();
            };

            var btnCancel = new Button
            {
                Text = "취소",
                Location = new Point(320, y),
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

        private void UpdatePreview()
        {
            var calc = CalculateWeightedAverage(_item.Quantity, _item.BuyPrice, (int)_numAddQty.Value, _numAddPrice.Value, _market);
            decimal avgDelta = calc.NewAvgPrice - _item.BuyPrice;
            string deltaStr = avgDelta == 0m
                ? "변동없음"
                : MarketFormatHelper.FormatSignedAmount(avgDelta, _market);
            _lblPreview.Text =
                $"반영 후: {calc.NewQuantity:N0}주  |  새 평단: {MarketFormatHelper.FormatPrice(calc.NewAvgPrice, _market)} ({deltaStr})\n" +
                $"추가 매입액: {MarketFormatHelper.FormatPrice(calc.AddedAmount, _market)}  ·  예약매수 체크 자동 해제";
        }
    }
}
