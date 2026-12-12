using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;

namespace GateHelper.StockAdvisor
{
    public class BulkSelectRow
    {
        public string StockCode { get; set; } = string.Empty;
        public string StockName { get; set; } = string.Empty;
        public decimal CurrentPrice { get; set; } = 0m;
        public decimal ChangeRate { get; set; } = 0m;
        public string GradeScoreText { get; set; } = string.Empty;
        public string SupplyBadge { get; set; } = string.Empty;
        public string ReasonOrStrategy { get; set; } = string.Empty;
        public object TagObject { get; set; }
    }

    /// <summary>
    /// 일괄관리(매수추천 선택 등록 / 매수금지 선택 제외) 공용 체크리스트 선택 다이얼로그
    /// </summary>
    public class BulkStockSelectionDialog : Form
    {
        private readonly bool _isAddMode;
        private readonly List<BulkSelectRow> _rows;
        private readonly Func<string, Form, bool> _onEvaluateStock;

        private ListView _lvItems;
        private Label _lblCount;
        private Button _btnConfirm;
        private bool _isBulkChecking = false;
        private bool _isDoubleClick = false;

        private static readonly Font BoldFont = new Font("Segoe UI", 9.0f, FontStyle.Bold);

        public List<BulkSelectRow> SelectedRows { get; private set; } = new List<BulkSelectRow>();

        public BulkStockSelectionDialog(
            bool isAddMode,
            string title,
            string subtitle,
            List<BulkSelectRow> rows,
            Func<string, Form, bool> onEvaluateStock = null)
        {
            _isAddMode = isAddMode;
            _rows = rows ?? new List<BulkSelectRow>();
            _onEvaluateStock = onEvaluateStock;

            this.Text = title;
            this.Size = new Size(860, 540);
            this.MinimumSize = new Size(740, 440);
            this.StartPosition = FormStartPosition.CenterParent;
            this.BackColor = Color.FromArgb(18, 22, 32);
            this.ForeColor = Color.White;
            this.Font = new Font("Malgun Gothic", 9f);
            this.KeyPreview = true;
            this.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { this.DialogResult = DialogResult.Cancel; this.Close(); } };

            InitializeCustomUi(title, subtitle);
            PopulateItems();
        }

        private void InitializeCustomUi(string title, string subtitle)
        {
            Color accent = _isAddMode ? Color.FromArgb(60, 235, 155) : Color.FromArgb(255, 115, 130);

            // 1. 상단 헤더
            var pnlHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = 64,
                BackColor = Color.FromArgb(24, 28, 40),
                Padding = new Padding(16, 10, 16, 8)
            };

            var lblTitle = new Label
            {
                Text = title,
                UseMnemonic = false,
                Font = new Font("Malgun Gothic", 11.2f, FontStyle.Bold),
                ForeColor = accent,
                Dock = DockStyle.Top,
                Height = 24
            };

            var lblSub = new Label
            {
                Text = subtitle,
                UseMnemonic = false,
                Font = new Font("Malgun Gothic", 8.6f),
                ForeColor = Color.FromArgb(175, 195, 225),
                Dock = DockStyle.Bottom,
                Height = 20
            };

            pnlHeader.Controls.Add(lblSub);
            pnlHeader.Controls.Add(lblTitle);

            // 2. 전체 선택/해제 툴바
            var pnlTools = new Panel
            {
                Dock = DockStyle.Top,
                Height = 36,
                BackColor = Color.FromArgb(16, 20, 28),
                Padding = new Padding(14, 5, 14, 5)
            };

            var btnSelectAll = new Button
            {
                Text = "☑ 전체 선택",
                Size = new Size(92, 26),
                Location = new Point(14, 5),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(26, 34, 50),
                ForeColor = Color.FromArgb(195, 220, 245),
                Font = new Font("Malgun Gothic", 8.4f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnSelectAll.FlatAppearance.BorderColor = Color.FromArgb(55, 75, 105);
            btnSelectAll.Click += (s, e) => SetAllChecked(true);

            var btnUnselectAll = new Button
            {
                Text = "☐ 전체 해제",
                Size = new Size(92, 26),
                Location = new Point(112, 5),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(26, 34, 50),
                ForeColor = Color.FromArgb(175, 195, 220),
                Font = new Font("Malgun Gothic", 8.4f),
                Cursor = Cursors.Hand
            };
            btnUnselectAll.FlatAppearance.BorderColor = Color.FromArgb(55, 75, 105);
            btnUnselectAll.Click += (s, e) => SetAllChecked(false);

            _lblCount = new Label
            {
                Text = $"선택: {_rows.Count} / {_rows.Count}종목",
                Font = new Font("Malgun Gothic", 8.8f, FontStyle.Bold),
                ForeColor = accent,
                Dock = DockStyle.Right,
                AutoSize = true,
                TextAlign = ContentAlignment.MiddleRight,
                Padding = new Padding(0, 4, 0, 0)
            };

            pnlTools.Controls.Add(_lblCount);
            pnlTools.Controls.Add(btnSelectAll);
            pnlTools.Controls.Add(btnUnselectAll);

            // 3. 중앙 체크리스트 ListView
            _lvItems = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                CheckBoxes = true,
                FullRowSelect = true,
                GridLines = true,
                BackColor = Color.FromArgb(18, 20, 26),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.0f),
                BorderStyle = BorderStyle.None
            };
            _lvItems.Columns.Add("종목명 (체크)", 155);
            _lvItems.Columns.Add("현재가", 84, HorizontalAlignment.Right);
            _lvItems.Columns.Add("등락률", 72, HorizontalAlignment.Right);
            _lvItems.Columns.Add("종합점수", 68, HorizontalAlignment.Center);
            _lvItems.Columns.Add("수급", 98, HorizontalAlignment.Center);
            _lvItems.Columns.Add(_isAddMode ? "AI 전략 타점" : "제외 사유", 320);

            typeof(ListView).InvokeMember("DoubleBuffered",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.SetProperty,
                null, _lvItems, new object[] { true });

            _lvItems.Resize += (s, e) => AutoFitLastColumn();
            _lvItems.MouseDown += (s, e) => { if (e.Clicks > 1) _isDoubleClick = true; };
            _lvItems.ItemCheck += (s, e) =>
            {
                if (_isDoubleClick)
                {
                    e.NewValue = e.CurrentValue;
                    _isDoubleClick = false;
                }
            };
            _lvItems.ItemChecked += (s, e) =>
            {
                if (!_isBulkChecking) UpdateSelectionCount();
            };
            _lvItems.DoubleClick += (s, e) =>
            {
                if (_lvItems.SelectedItems.Count > 0 && _lvItems.SelectedItems[0].Tag is BulkSelectRow row && !string.IsNullOrEmpty(row.StockCode))
                {
                    _onEvaluateStock?.Invoke(row.StockCode, this);
                }
            };

            // 4. 하단 버튼 바
            var pnlFooter = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 50,
                BackColor = Color.FromArgb(24, 28, 40),
                Padding = new Padding(16, 8, 16, 8)
            };

            var lblHint = new Label
            {
                Text = "※ 원하는 종목만 체크/해제 후 하단 버튼을 누르세요. (행 더블클릭 시 [종목 평가] 미리보기)",
                Font = new Font("Malgun Gothic", 8.5f),
                ForeColor = Color.FromArgb(165, 185, 215),
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };

            var btnCancel = new Button
            {
                Text = "취소",
                Size = new Size(80, 34),
                Dock = DockStyle.Right,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(32, 38, 52),
                ForeColor = Color.FromArgb(200, 215, 230),
                DialogResult = DialogResult.Cancel,
                Cursor = Cursors.Hand
            };
            btnCancel.FlatAppearance.BorderColor = Color.FromArgb(65, 80, 105);

            _btnConfirm = new Button
            {
                Text = _isAddMode ? $"✔ 선택 {_rows.Count}종목 관심등록" : $"🚫 선택 {_rows.Count}종목 제외",
                Size = new Size(176, 34),
                Dock = DockStyle.Right,
                FlatStyle = FlatStyle.Flat,
                BackColor = _isAddMode ? Color.FromArgb(16, 62, 46) : Color.FromArgb(68, 22, 30),
                ForeColor = accent,
                Font = new Font("Malgun Gothic", 9.0f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 8, 0)
            };
            _btnConfirm.FlatAppearance.BorderColor = accent;
            _btnConfirm.Click += (s, e) => ConfirmSelection();

            pnlFooter.Controls.Add(lblHint);
            pnlFooter.Controls.Add(_btnConfirm);
            pnlFooter.Controls.Add(btnCancel);

            this.Controls.Add(_lvItems);
            this.Controls.Add(pnlTools);
            this.Controls.Add(pnlHeader);
            this.Controls.Add(pnlFooter);
        }

        private void PopulateItems()
        {
            _isBulkChecking = true;
            _lvItems.BeginUpdate();
            _lvItems.Items.Clear();

            foreach (var row in _rows)
            {
                var lvi = new ListViewItem(new[]
                {
                    row.StockName,
                    row.CurrentPrice > 0m ? MarketFormatHelper.FormatPriceValue(row.CurrentPrice, MarketFormatHelper.ActiveMarket) : "-",
                    $"{row.ChangeRate:+0.00;-0.00;0.00}%",
                    row.GradeScoreText,
                    string.IsNullOrEmpty(row.SupplyBadge) ? "-" : row.SupplyBadge,
                    string.IsNullOrEmpty(row.ReasonOrStrategy) ? "-" : row.ReasonOrStrategy
                });
                lvi.Tag = row;
                lvi.Checked = true; // 기본 전체 선택
                lvi.UseItemStyleForSubItems = false;

                lvi.SubItems[0].ForeColor = Color.FromArgb(235, 245, 255);
                lvi.SubItems[0].Font = BoldFont;
                lvi.SubItems[1].ForeColor = Color.FromArgb(215, 230, 245);
                lvi.SubItems[2].ForeColor = row.ChangeRate > 0 ? Color.FromArgb(255, 95, 95) : (row.ChangeRate < 0 ? Color.FromArgb(85, 165, 255) : Color.Silver);
                lvi.SubItems[3].ForeColor = _isAddMode ? Color.FromArgb(70, 235, 155) : Color.FromArgb(255, 110, 125);
                lvi.SubItems[3].Font = BoldFont;
                lvi.SubItems[4].ForeColor = Color.FromArgb(170, 215, 255);
                lvi.SubItems[5].ForeColor = Color.FromArgb(205, 220, 240);

                _lvItems.Items.Add(lvi);
            }

            _lvItems.EndUpdate();
            _isBulkChecking = false;
            AutoFitLastColumn();
            UpdateSelectionCount();
        }

        private void SetAllChecked(bool isChecked)
        {
            _isBulkChecking = true;
            foreach (ListViewItem lvi in _lvItems.Items)
            {
                lvi.Checked = isChecked;
            }
            _isBulkChecking = false;
            UpdateSelectionCount();
        }

        private void UpdateSelectionCount()
        {
            int checkedCount = _lvItems.CheckedItems.Count;
            _lblCount.Text = $"선택: {checkedCount} / {_rows.Count}종목";
            _btnConfirm.Enabled = checkedCount > 0;
            _btnConfirm.Text = _isAddMode
                ? $"✔ 선택 {checkedCount}종목 관심등록"
                : $"🚫 선택 {checkedCount}종목 제외";
        }

        private void ConfirmSelection()
        {
            SelectedRows = _lvItems.CheckedItems
                .Cast<ListViewItem>()
                .Select(x => x.Tag as BulkSelectRow)
                .Where(x => x != null)
                .ToList();

            if (SelectedRows.Count == 0) return;

            this.DialogResult = DialogResult.OK;
            this.Close();
        }

        private void AutoFitLastColumn()
        {
            if (_lvItems == null || _lvItems.Columns.Count < 6) return;
            try
            {
                int fixedW = 0;
                for (int i = 0; i < 5; i++) fixedW += _lvItems.Columns[i].Width;
                int remain = _lvItems.ClientSize.Width - fixedW - 4;
                _lvItems.Columns[5].Width = Math.Max(180, remain);
            }
            catch { }
        }
    }
}
