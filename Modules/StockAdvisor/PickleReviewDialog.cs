using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;
using GateHelper.StockAdvisor.Services;

namespace GateHelper.StockAdvisor
{
    /// <summary>
    /// [Muse CI] 피클 보조 검토 연동 다이얼로그 (추천목록 CSV 복사 · 피클 의견 CSV 붙여넣기 미리보기 · 성적표 저장)
    /// 피클 의견은 기록·비교 전용이며 매수 판정/점수/주문에 영향을 주지 않습니다.
    /// </summary>
    public class PickleReviewDialog : Form
    {
        private readonly IReadOnlyList<StockHoldingItem> _portfolioItems;
        private readonly MarketRegion _market;
        private PickleParseResult _lastParsed;

        private Label _lblSourceWarning;
        private Label _lblSummary;
        private ListView _lvPreview;
        private Button _btnSave;

        private static readonly Font TitleFont = new Font("Malgun Gothic", 11f, FontStyle.Bold);
        private static readonly Font BoldFont = new Font("Malgun Gothic", 9f, FontStyle.Bold);
        private static readonly Font RegularFont = new Font("Malgun Gothic", 8.8f);

        public PickleReviewDialog(IReadOnlyList<StockHoldingItem> portfolioItems, MarketRegion market)
        {
            _portfolioItems = portfolioItems ?? new List<StockHoldingItem>();
            _market = market;

            this.Text = "🥒 피클 보조 검토 연동 (추천목록 내보내기 · 의견 붙여넣기)";
            this.Size = new Size(1060, 620);
            this.MinimumSize = new Size(880, 480);
            this.StartPosition = FormStartPosition.CenterParent;
            this.BackColor = Color.FromArgb(16, 20, 28);
            this.ForeColor = Color.White;
            this.Font = RegularFont;
            this.KeyPreview = true;
            this.ShowIcon = false;

            this.KeyDown += (s, e) =>
            {
                if (e.Control && e.KeyCode == Keys.V)
                {
                    PasteFromClipboard();
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    this.Close();
                }
            };

            InitializeCustomUi();
        }

        private void InitializeCustomUi()
        {
            var pnlTop = new Panel
            {
                Dock = DockStyle.Top,
                Height = 112,
                BackColor = Color.FromArgb(22, 27, 38),
                Padding = new Padding(16, 10, 16, 8)
            };

            var lblTitle = new Label
            {
                Text = "🥒 피클 보조 검토 연동 — 추천목록 CSV 내보내기 · 피클 의견 붙여넣기 (기록·성적표 비교 전용)",
                Font = TitleFont,
                ForeColor = Color.FromArgb(110, 240, 175),
                Dock = DockStyle.Top,
                Height = 24
            };

            var lblSub = new Label
            {
                Text = "① [주력 매수추천 CSV 복사]로 추천목록을 피클에 전달 → ② 피클 검토의견 CSV를 복사 후 [피클 의견 붙여넣기(Ctrl+V)] → ③ 매칭 미리보기 확인 후 성적표 저장 (매수 게이트 미적용)",
                Font = RegularFont,
                ForeColor = Color.FromArgb(165, 185, 210),
                Dock = DockStyle.Top,
                Height = 22
            };

            var pnlActions = new Panel { Dock = DockStyle.Bottom, Height = 38, BackColor = Color.Transparent };

            var btnExport = CreateButton("📋 주력 매수추천 CSV 복사", Color.FromArgb(18, 52, 74), Color.FromArgb(0, 210, 255), Color.FromArgb(215, 248, 255), 210);
            btnExport.Location = new Point(0, 3);
            btnExport.Click += (s, e) => ExportBuyRecommendationsToClipboard();

            var btnPaste = CreateButton("📥 피클 의견 붙여넣기 (Ctrl+V)", Color.FromArgb(18, 56, 40), Color.FromArgb(0, 230, 130), Color.FromArgb(220, 255, 235), 230);
            btnPaste.Location = new Point(218, 3);
            btnPaste.Click += (s, e) => PasteFromClipboard();

            var btnClear = CreateButton("초기화", Color.FromArgb(34, 40, 54), Color.FromArgb(90, 110, 140), Color.FromArgb(200, 215, 235), 76);
            btnClear.Location = new Point(456, 3);
            btnClear.Click += (s, e) => ClearPreview();

            _lblSummary = new Label
            {
                Text = "대기 중 — 피클 의견 CSV를 붙여넣어 미리보기를 확인하세요.",
                ForeColor = Color.FromArgb(180, 200, 225),
                Font = BoldFont,
                AutoSize = true,
                Location = new Point(546, 10)
            };

            pnlActions.Controls.Add(btnExport);
            pnlActions.Controls.Add(btnPaste);
            pnlActions.Controls.Add(btnClear);
            pnlActions.Controls.Add(_lblSummary);

            pnlTop.Controls.Add(pnlActions);
            pnlTop.Controls.Add(lblSub);
            pnlTop.Controls.Add(lblTitle);

            _lblSourceWarning = new Label
            {
                Dock = DockStyle.Top,
                Height = 30,
                BackColor = Color.FromArgb(68, 38, 18),
                ForeColor = Color.FromArgb(255, 205, 110),
                Font = BoldFont,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(16, 0, 16, 0),
                Visible = false
            };

            var pnlBottom = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 48,
                BackColor = Color.FromArgb(20, 25, 36),
                Padding = new Padding(16, 8, 16, 8)
            };

            _btnSave = CreateButton("💾 유효 행 성적표에 저장", Color.FromArgb(20, 68, 44), Color.FromArgb(0, 230, 125), Color.White, 200);
            _btnSave.Dock = DockStyle.Left;
            _btnSave.Enabled = false;
            _btnSave.Click += (s, e) => SaveParsedReviews();

            var btnClose = CreateButton("닫기 (Esc)", Color.FromArgb(36, 42, 56), Color.FromArgb(90, 110, 140), Color.White, 96);
            btnClose.Dock = DockStyle.Right;
            btnClose.Click += (s, e) => this.Close();

            pnlBottom.Controls.Add(btnClose);
            pnlBottom.Controls.Add(_btnSave);

            _lvPreview = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                BackColor = Color.FromArgb(14, 18, 25),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.None,
                Font = RegularFont
            };
            _lvPreview.Columns.Add("상태", 112);
            _lvPreview.Columns.Add("종목코드", 84);
            _lvPreview.Columns.Add("종목명", 125);
            _lvPreview.Columns.Add("피클판정", 74, HorizontalAlignment.Center);
            _lvPreview.Columns.Add("피클점수", 72, HorizontalAlignment.Right);
            _lvPreview.Columns.Add("기준일", 92, HorizontalAlignment.Center);
            _lvPreview.Columns.Add("근거", 250);
            _lvPreview.Columns.Add("매칭 정보 / 오류 사유", 220);

            this.Controls.Add(_lvPreview);
            this.Controls.Add(_lblSourceWarning);
            this.Controls.Add(pnlBottom);
            this.Controls.Add(pnlTop);
        }

        private void ExportBuyRecommendationsToClipboard()
        {
            string csv = PickleReviewService.ExportRecommendationsCsv(_portfolioItems, _market);
            Clipboard.SetText(csv);
            int dataLines = Math.Max(0, csv.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries).Length - 3);
            MessageBox.Show(
                this,
                $"[{_market}] 매수추천 {dataLines}종목을 피클 검토용 CSV 형식으로 클립보드에 복사했습니다.\n(출처 헤더 포함 · 바로 피클에 붙여넣기 가능)",
                "추천목록 CSV 복사 완료",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        private void PasteFromClipboard()
        {
            if (!Clipboard.ContainsText())
            {
                MessageBox.Show(this, "클립보드에 텍스트가 없습니다. 피클 검토의견 CSV를 복사한 뒤 다시 시도하세요.", "알림", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string text = Clipboard.GetText();
            _lastParsed = PickleReviewService.ParsePickleCsv(text);
            BindPreview(_lastParsed);
        }

        private void BindPreview(PickleParseResult parsed)
        {
            _lvPreview.BeginUpdate();
            _lvPreview.Items.Clear();

            _lblSourceWarning.Visible = parsed.HasUnexpectedSourceWarning;
            _lblSourceWarning.Text = parsed.SourceWarningMessage;

            foreach (var r in parsed.Rows)
            {
                string statusText = r.Status == PickleRowStatus.Matched
                    ? "✔ 성적표 매칭"
                    : (r.Status == PickleRowStatus.Unmatched ? "❓ 미매칭(보존)" : "❌ 형식오류(제외)");
                var lvi = new ListViewItem(statusText) { UseItemStyleForSubItems = false };
                lvi.ForeColor = r.Status == PickleRowStatus.Matched
                    ? Color.FromArgb(80, 235, 145)
                    : (r.Status == PickleRowStatus.Unmatched ? Color.FromArgb(255, 200, 90) : Color.FromArgb(255, 105, 115));
                lvi.Font = BoldFont;

                lvi.SubItems.Add(r.Ticker).ForeColor = Color.FromArgb(160, 185, 215);
                lvi.SubItems.Add(r.Name).ForeColor = Color.White;

                var subV = lvi.SubItems.Add(r.Verdict);
                subV.Font = BoldFont;
                subV.ForeColor = r.Verdict == "통과"
                    ? Color.FromArgb(80, 235, 145)
                    : (r.Verdict == "탈락" ? Color.FromArgb(255, 105, 115) : Color.FromArgb(255, 205, 90));

                lvi.SubItems.Add(r.Score.HasValue ? r.Score.Value.ToString("0.##") : "-").ForeColor = Color.FromArgb(200, 225, 250);
                lvi.SubItems.Add(r.ReviewDate).ForeColor = Color.FromArgb(180, 195, 220);
                lvi.SubItems.Add(r.Reason).ForeColor = Color.FromArgb(215, 225, 240);

                string conflictNote = !string.IsNullOrEmpty(r.ConflictWithExistingVerdict)
                    ? $" [⚠️ 기존 '{r.ConflictWithExistingVerdict}'→'{r.Verdict}' 갱신]"
                    : string.Empty;
                string detail = r.Status == PickleRowStatus.Matched
                    ? $"신호 매칭 ({r.MatchedMarket} · {r.MatchedMarketDate} · {r.MatchedName}){conflictNote}"
                    : (r.Status == PickleRowStatus.Unmatched ? $"성적표 미매칭 (직전 3일 내 추천 없음 · 의견 보존){conflictNote}" : r.ErrorReason);
                lvi.SubItems.Add(detail).ForeColor = r.Status == PickleRowStatus.FormatError
                    ? Color.FromArgb(255, 125, 130)
                    : Color.FromArgb(165, 185, 210);

                _lvPreview.Items.Add(lvi);
            }

            _lvPreview.EndUpdate();

            _lblSummary.Text = $"총 {parsed.Rows.Count}행 — 매칭 {parsed.MatchedCount} · 미매칭(보존) {parsed.UnmatchedCount} · 형식오류(제외) {parsed.FormatErrorCount}";
            _btnSave.Enabled = parsed.SaveableCount > 0;
        }

        private void SaveParsedReviews()
        {
            if (_lastParsed == null || _lastParsed.SaveableCount == 0) return;

            if (_lastParsed.HasUnexpectedSourceWarning)
            {
                var confirm = MessageBox.Show(
                    this,
                    _lastParsed.SourceWarningMessage + "\n\n그래도 성적표에 저장하시겠습니까?",
                    "출처 불일치 재확인",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);
                if (confirm != DialogResult.Yes) return;
            }

            var res = PickleReviewService.SavePickleReviews(_lastParsed);
            MessageBox.Show(
                this,
                $"피클 검토의견 저장 완료!\n• 신규 저장: {res.SavedCount}건 (매칭·미매칭 모두 보존)\n• 중복 건너뜀: {res.DuplicateSkippedCount}건\n• 형식오류 제외: {res.FormatErrorSkippedCount}건\n\n[부가 도구 → 추천 성적표]의 '피클 보조 검토 비교' 탭에서 통과/탈락 성과를 비교할 수 있습니다.",
                "피클 의견 저장 완료",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        private void ClearPreview()
        {
            _lastParsed = null;
            _lvPreview.Items.Clear();
            _lblSourceWarning.Visible = false;
            _lblSummary.Text = "초기화됨 — 피클 의견 CSV를 붙여넣어 주세요.";
            _btnSave.Enabled = false;
        }

        private static Button CreateButton(string text, Color bg, Color border, Color fore, int width)
        {
            var btn = new Button
            {
                Text = text,
                Width = width,
                Height = 32,
                FlatStyle = FlatStyle.Flat,
                BackColor = bg,
                ForeColor = fore,
                Font = BoldFont,
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = border;
            return btn;
        }
    }
}
