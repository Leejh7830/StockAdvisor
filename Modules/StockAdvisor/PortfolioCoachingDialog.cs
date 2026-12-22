using System;
using System.Drawing;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;
using GateHelper.StockAdvisor.Services;

namespace GateHelper.StockAdvisor
{
    /// <summary>
    /// 수동 [AI 참모 진단] 완료 시 내 계좌 전체를 4가지 시각(현금·공격성 / 리스크·우선정리 / 섹터·기회 / 시장심리·역발상)으로
    /// 종합 코칭해 주는 다크 네온 요약 팝업 (Zero-Resource: 정적 폰트 캐시, DoubleBuffered, 0B 디스크 I/O)
    /// </summary>
    public class PortfolioCoachingDialog : Form
    {
        private static readonly Font FontHeader = new Font("Malgun Gothic", 12.5f, FontStyle.Bold);
        private static readonly Font FontSub = new Font("Malgun Gothic", 8.6f);
        private static readonly Font FontPill = new Font("Malgun Gothic", 8.5f, FontStyle.Bold);
        private static readonly Font FontCardTitle = new Font("Malgun Gothic", 9.8f, FontStyle.Bold);
        private static readonly Font FontCardBody = new Font("Malgun Gothic", 9.0f);
        private static readonly Font FontActionTitle = new Font("Malgun Gothic", 9.5f, FontStyle.Bold);
        private static readonly Font FontActionBody = new Font("Malgun Gothic", 9.4f, FontStyle.Bold);
        private static readonly Pen PenCardBorder = new Pen(Color.FromArgb(44, 56, 78), 1f);
        private static readonly Pen PenActionTop = new Pen(Color.FromArgb(0, 210, 130), 1.5f);
        private static readonly SolidBrush BrushAccentCash = new SolidBrush(Color.FromArgb(0, 216, 255));
        private static readonly SolidBrush BrushAccentTrim = new SolidBrush(Color.FromArgb(255, 95, 105));
        private static readonly SolidBrush BrushAccentSector = new SolidBrush(Color.FromArgb(0, 230, 128));
        private static readonly SolidBrush BrushAccentSentiment = new SolidBrush(Color.FromArgb(185, 140, 255));

        private readonly PortfolioCoachingResult _result;
        private readonly MarketRegion _market;

        public PortfolioCoachingDialog(PortfolioCoachingResult result, MarketRegion market)
        {
            _result = result ?? new PortfolioCoachingResult();
            _market = market;

            string mktTag = market == MarketRegion.US ? "[미국 US]" : "[국내 KR]";
            this.Text = $"🤖 AI 포트폴리오 다각도 종합 코칭 {mktTag}";
            this.Size = new Size(920, 650);
            this.MinimumSize = new Size(800, 560);
            this.StartPosition = FormStartPosition.CenterParent;
            this.BackColor = Color.FromArgb(14, 18, 26);
            this.ForeColor = Color.White;
            this.Font = FontCardBody;
            this.ShowIcon = false;
            this.DoubleBuffered = true;
            this.KeyPreview = true;
            this.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) this.Close(); };

            BuildUi();
        }

        private void BuildUi()
        {
            string mktTag = _market == MarketRegion.US ? "🇺🇸 미국 주식" : "🇰🇷 국내 주식";

            // 1. 상단 헤더
            var pnlHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = 82,
                BackColor = Color.FromArgb(20, 26, 38),
                Padding = new Padding(18, 10, 18, 8)
            };

            var lblTitle = new Label
            {
                Text = $"🤖 AI 포트폴리오 다각도 종합 코칭 ({mktTag})",
                Font = FontHeader,
                ForeColor = Color.FromArgb(0, 230, 255),
                Dock = DockStyle.Top,
                Height = 28,
                UseMnemonic = false
            };

            var lblEngine = new Label
            {
                Text = $"엔진: {_result.SourceEngine}  |  생성: {_result.GeneratedAt:yyyy-MM-dd HH:mm:ss}",
                Font = FontSub,
                ForeColor = _result.IsGeminiUsed ? Color.FromArgb(100, 245, 175) : Color.FromArgb(255, 205, 100),
                Dock = DockStyle.Top,
                Height = 18,
                UseMnemonic = false
            };

            var lblMetrics = new Label
            {
                Text = $"{_result.MetricsSummaryText}",
                Font = FontPill,
                ForeColor = Color.FromArgb(210, 228, 248),
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.BottomLeft,
                AutoEllipsis = true,
                UseMnemonic = false
            };

            pnlHeader.Controls.Add(lblMetrics);
            pnlHeader.Controls.Add(lblEngine);
            pnlHeader.Controls.Add(lblTitle);

            // 2. 중앙 2x2 다각도 조언 카드 그리드
            var tblCards = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 2,
                Padding = new Padding(14, 12, 14, 8),
                BackColor = Color.FromArgb(14, 18, 26)
            };
            tblCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            tblCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            tblCards.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            tblCards.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

            tblCards.Controls.Add(CreatePerspectiveCard(
                "💰 1. 현금 비중 & 투자 공격성 시각",
                _result.CashStanceAdvice,
                Color.FromArgb(0, 216, 255),
                BrushAccentCash), 0, 0);

            tblCards.Controls.Add(CreatePerspectiveCard(
                "🚨 2. 리스크 & 우선 정리·축소 시각",
                _result.UrgentTrimAdvice,
                Color.FromArgb(255, 95, 105),
                BrushAccentTrim), 1, 0);

            tblCards.Controls.Add(CreatePerspectiveCard(
                "🎯 3. 섹터 균형(키워드 추정) & 매수 기회 시각",
                _result.SectorOpportunityAdvice,
                Color.FromArgb(0, 230, 128),
                BrushAccentSector), 0, 1);

            tblCards.Controls.Add(CreatePerspectiveCard(
                "🧠 4. 시장 심리 & 역발상 거시 시각",
                _result.SentimentContrarianAdvice,
                Color.FromArgb(185, 140, 255),
                BrushAccentSentiment), 1, 1);

            // 3. 하단 오늘의 1순위 행동 지침 배너
            var pnlAction = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 76,
                BackColor = Color.FromArgb(20, 36, 30),
                Padding = new Padding(18, 8, 18, 8)
            };
            pnlAction.Paint += (s, e) =>
            {
                e.Graphics.DrawLine(PenActionTop, 0, 0, pnlAction.Width, 0);
            };

            var lblActionHead = new Label
            {
                Text = "⚡ 오늘의 1순위 행동 지침",
                Font = FontActionTitle,
                ForeColor = Color.FromArgb(255, 215, 70),
                Dock = DockStyle.Top,
                Height = 20,
                UseMnemonic = false
            };

            var lblActionBody = new Label
            {
                Text = _result.TodayActionPlan,
                Font = FontActionBody,
                ForeColor = Color.FromArgb(225, 255, 240),
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false
            };

            pnlAction.Controls.Add(lblActionBody);
            pnlAction.Controls.Add(lblActionHead);

            // 4. 하단 푸터 버튼 바
            var pnlFooter = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 48,
                BackColor = Color.FromArgb(20, 26, 38),
                Padding = new Padding(16, 7, 16, 7)
            };

            var lblNote = new Label
            {
                Text = "※ 참고용 AI 코칭 브리핑입니다. 최종 매매 판단과 비중 조절은 본인 원칙에 따라 결정하세요.",
                Font = FontSub,
                ForeColor = Color.FromArgb(140, 160, 185),
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                UseMnemonic = false
            };

            var btnCopy = new Button
            {
                Text = "📋 코칭 내용 복사",
                Dock = DockStyle.Right,
                Width = 128,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(24, 42, 62),
                ForeColor = Color.FromArgb(145, 225, 255),
                Font = FontPill,
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 8, 0)
            };
            btnCopy.FlatAppearance.BorderColor = Color.FromArgb(55, 115, 165);
            btnCopy.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetText(_result.ToPlainText());
                    btnCopy.Text = "✔ 복사 완료!";
                }
                catch { }
            };

            var pnlSpacer = new Panel { Dock = DockStyle.Right, Width = 8 };

            var btnClose = new Button
            {
                Text = "닫기 (Esc)",
                Dock = DockStyle.Right,
                Width = 96,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(36, 44, 60),
                ForeColor = Color.White,
                Font = FontPill,
                Cursor = Cursors.Hand
            };
            btnClose.FlatAppearance.BorderColor = Color.FromArgb(75, 95, 125);
            btnClose.Click += (s, e) => this.Close();

            pnlFooter.Controls.Add(lblNote);
            pnlFooter.Controls.Add(btnCopy);
            pnlFooter.Controls.Add(pnlSpacer);
            pnlFooter.Controls.Add(btnClose);

            this.Controls.Add(tblCards);
            this.Controls.Add(pnlAction);
            this.Controls.Add(pnlHeader);
            this.Controls.Add(pnlFooter);
        }

        private static Panel CreatePerspectiveCard(string title, string bodyText, Color accentColor, SolidBrush accentBrush)
        {
            var card = new Panel
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(6),
                BackColor = Color.FromArgb(22, 28, 42),
                Padding = new Padding(14, 10, 12, 10)
            };

            card.Paint += (s, e) =>
            {
                e.Graphics.DrawRectangle(PenCardBorder, 0, 0, card.Width - 1, card.Height - 1);
                e.Graphics.FillRectangle(accentBrush, 0, 0, 4, card.Height);
            };

            var lblTitle = new Label
            {
                Text = title,
                Font = FontCardTitle,
                ForeColor = accentColor,
                Dock = DockStyle.Top,
                Height = 26,
                UseMnemonic = false
            };

            var rtbBody = new RichTextBox
            {
                Text = string.IsNullOrWhiteSpace(bodyText) ? "분석 데이터 없음" : bodyText.Trim(),
                Font = FontCardBody,
                ForeColor = Color.FromArgb(228, 236, 248),
                BackColor = Color.FromArgb(22, 28, 42),
                BorderStyle = BorderStyle.None,
                ReadOnly = true,
                ScrollBars = RichTextBoxScrollBars.Vertical,
                Dock = DockStyle.Fill,
                TabStop = false
            };

            card.Controls.Add(rtbBody);
            card.Controls.Add(lblTitle);
            return card;
        }
    }
}
