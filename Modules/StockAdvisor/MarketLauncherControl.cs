using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;

namespace GateHelper.StockAdvisor
{
    /// <summary>
    /// 프로그램 최초 실행 시 API·토큰 호출 0건으로 대기하며
    /// 실시간 표준시(KST/ET) 및 개장/휴장 상태를 네온 카드로 표시하는 KR/US 마켓 런처 화면
    /// </summary>
    public class MarketLauncherControl : UserControl
    {
        public event Action<MarketRegion> MarketSelected;

        private readonly Timer _clockTimer;
        private Label _lblBrandTitle;
        private Label _lblSubtitle;
        private Label _lblClockBanner;
        private NeonMarketCard _cardKr;
        private NeonMarketCard _cardUs;
        private Label _lblFooterHint;

        public MarketLauncherControl()
        {
            this.DoubleBuffered = true;
            this.BackColor = Color.FromArgb(14, 17, 24);
            this.ForeColor = Color.White;
            this.Dock = DockStyle.Fill;

            BuildUi();
            UpdateClockAndMarketStatus();

            _clockTimer = new Timer { Interval = 1000 };
            _clockTimer.Tick += (s, e) => UpdateClockAndMarketStatus();
            _clockTimer.Start();

            this.Disposed += (s, e) =>
            {
                _clockTimer?.Stop();
                _clockTimer?.Dispose();
            };
        }

        private void BuildUi()
        {
            _lblBrandTitle = new Label
            {
                Text = "STOCKADVISOR",
                Font = new Font("Segoe UI", 22f, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 230, 255),
                AutoSize = true,
                BackColor = Color.Transparent
            };

            _lblSubtitle = new Label
            {
                Text = "AI 주식 퀀트 · 리스크 대응 플랫폼 — 시작할 시장을 선택하세요 (대기 중 API · 토큰 소모 0)",
                Font = new Font("Malgun Gothic", 9.8f),
                ForeColor = Color.FromArgb(160, 180, 208),
                AutoSize = true,
                BackColor = Color.Transparent
            };

            _lblClockBanner = new Label
            {
                Text = "표준시 동기화 중...",
                Font = new Font("Consolas", 10.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(200, 235, 255),
                BackColor = Color.FromArgb(22, 28, 42),
                TextAlign = ContentAlignment.MiddleCenter,
                Size = new Size(560, 34)
            };
            _lblClockBanner.Paint += (s, e) =>
            {
                ControlPaint.DrawBorder(e.Graphics, _lblClockBanner.ClientRectangle, Color.FromArgb(52, 74, 108), ButtonBorderStyle.Solid);
            };

            _cardKr = new NeonMarketCard(
                marketCode: "KR",
                marketTitle: "한국 주식 (KRX)",
                marketSub: "KOSPI · KOSDAQ · 원화(KRW)",
                hoursText: "정규장 09:00 ~ 15:30 (KST)",
                ctaText: "▶  KR 한국장 시작하기",
                accentColor: Color.FromArgb(0, 230, 140));
            _cardKr.CardClicked += () => SelectMarket(MarketRegion.KR);

            _cardUs = new NeonMarketCard(
                marketCode: "US",
                marketTitle: "미국 주식 (NASDAQ · NYSE)",
                marketSub: "S&P 500 · 빅테크 · 달러(USD)",
                hoursText: "정규장 09:30 ~ 16:00 (ET · 서머타임 자동)",
                ctaText: "▶  US 미국장 시작하기",
                accentColor: Color.FromArgb(0, 210, 255));
            _cardUs.CardClicked += () => SelectMarket(MarketRegion.US);

            _lblFooterHint = new Label
            {
                Text = "※ 선택한 시장 1곳만 시세·AI를 호출하여 API 및 토큰 한도를 절약합니다. 진입 후에도 상단 [KR / US] 버튼으로 언제든 전환 가능합니다.",
                Font = new Font("Malgun Gothic", 8.6f),
                ForeColor = Color.FromArgb(125, 145, 172),
                AutoSize = true,
                BackColor = Color.Transparent
            };

            this.Controls.Add(_lblBrandTitle);
            this.Controls.Add(_lblSubtitle);
            this.Controls.Add(_lblClockBanner);
            this.Controls.Add(_cardKr);
            this.Controls.Add(_cardUs);
            this.Controls.Add(_lblFooterHint);

            this.Resize += (s, e) => LayoutCentered();
            LayoutCentered();
        }

        private void LayoutCentered()
        {
            if (_cardKr == null || _cardUs == null) return;
            int w = this.ClientSize.Width;
            int h = this.ClientSize.Height;
            if (w < 200 || h < 200) return;

            const int cardW = 370;
            const int cardH = 310;
            const int gap = 36;
            int totalCardsW = cardW * 2 + gap;
            int totalContentH = 42 + 28 + 52 + cardH + 42;
            int topY = Math.Max(28, (h - totalContentH) / 2);

            _lblBrandTitle.Location = new Point((w - _lblBrandTitle.Width) / 2, topY);
            _lblSubtitle.Location = new Point((w - _lblSubtitle.Width) / 2, topY + 42);
            _lblClockBanner.Location = new Point((w - _lblClockBanner.Width) / 2, topY + 74);

            int cardsY = topY + 126;
            int leftX = (w - totalCardsW) / 2;
            _cardKr.SetBounds(leftX, cardsY, cardW, cardH);
            _cardUs.SetBounds(leftX + cardW + gap, cardsY, cardW, cardH);

            _lblFooterHint.Location = new Point((w - _lblFooterHint.Width) / 2, cardsY + cardH + 24);
        }

        private void UpdateClockAndMarketStatus()
        {
            if (this.IsDisposed) return;

            DateTime kst = StockVerdictHelper.KstNow;
            DateTime et = StockVerdictHelper.UsNow;
            bool krOpen = StockVerdictHelper.IsKrxRegularMarketHours();
            bool usOpen = StockVerdictHelper.IsUsRegularMarketHours();

            _lblClockBanner.Text = $"KST (한국) {kst:yyyy-MM-dd HH:mm:ss}   |   ET (미 동부) {et:yyyy-MM-dd HH:mm:ss}";

            _cardKr.UpdateMarketState(krOpen, $"현재 한국 시각 : {kst:HH:mm:ss} KST");
            _cardUs.UpdateMarketState(usOpen, $"현재 미 동부 시각 : {et:HH:mm:ss} ET");
        }

        private void SelectMarket(MarketRegion market)
        {
            _clockTimer?.Stop();
            MarketSelected?.Invoke(market);
        }

        /// <summary>
        /// 다크 네온 글로우 마켓 선택 카드 (Zero-Resource, DoubleBuffered)
        /// </summary>
        private sealed class NeonMarketCard : Panel
        {
            public event Action CardClicked;

            private readonly string _marketCode;
            private readonly string _marketTitle;
            private readonly string _marketSub;
            private readonly string _hoursText;
            private readonly string _ctaText;
            private readonly Color _accentColor;

            private bool _isHovered = false;
            private bool _isMarketOpen = false;
            private string _localTimeLine = string.Empty;

            private static readonly Font FontCode = new Font("Segoe UI", 34f, FontStyle.Bold);
            private static readonly Font FontTitle = new Font("Malgun Gothic", 13.5f, FontStyle.Bold);
            private static readonly Font FontSub = new Font("Malgun Gothic", 9.2f);
            private static readonly Font FontStatus = new Font("Malgun Gothic", 10.5f, FontStyle.Bold);
            private static readonly Font FontHours = new Font("Malgun Gothic", 8.8f);
            private static readonly Font FontCta = new Font("Malgun Gothic", 10f, FontStyle.Bold);

            public NeonMarketCard(string marketCode, string marketTitle, string marketSub, string hoursText, string ctaText, Color accentColor)
            {
                _marketCode = marketCode;
                _marketTitle = marketTitle;
                _marketSub = marketSub;
                _hoursText = hoursText;
                _ctaText = ctaText;
                _accentColor = accentColor;

                this.DoubleBuffered = true;
                this.Cursor = Cursors.Hand;
                this.BackColor = Color.FromArgb(20, 25, 36);

                this.MouseEnter += (s, e) => { _isHovered = true; this.Invalidate(); };
                this.MouseLeave += (s, e) => { _isHovered = false; this.Invalidate(); };
                this.Click += (s, e) => CardClicked?.Invoke();
            }

            public void UpdateMarketState(bool isOpen, string localTimeLine)
            {
                _isMarketOpen = isOpen;
                _localTimeLine = localTimeLine;
                this.Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                int w = this.ClientSize.Width;
                int h = this.ClientSize.Height;

                Color bg = _isHovered
                    ? Color.FromArgb(26, 34, 50)
                    : (_isMarketOpen ? Color.FromArgb(20, 30, 42) : Color.FromArgb(19, 23, 33));

                using (var bgBrush = new SolidBrush(bg))
                {
                    g.FillRectangle(bgBrush, 0, 0, w, h);
                }

                // 상단 네온 액센트 바
                Color topBarColor = _isMarketOpen || _isHovered
                    ? _accentColor
                    : Color.FromArgb(65, 80, 106);
                using (var topBrush = new SolidBrush(topBarColor))
                {
                    g.FillRectangle(topBrush, 0, 0, w, 4);
                }

                // 외곽 네온 글로우 테두리
                int borderAlpha = _isHovered ? 240 : (_isMarketOpen ? 190 : 85);
                borderAlpha = Math.Max(0, Math.Min(255, borderAlpha));
                using (var pen = new Pen(Color.FromArgb(borderAlpha, _accentColor), _isHovered ? 2.2f : 1.5f))
                {
                    g.DrawRectangle(pen, 1, 1, w - 3, h - 3);
                }

                var centerFlags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;

                // 1. 대형 마켓 코드 (KR / US)
                Color codeColor = _isMarketOpen || _isHovered ? _accentColor : Color.FromArgb(165, 185, 210);
                TextRenderer.DrawText(g, _marketCode, FontCode, new Rectangle(0, 22, w, 58), codeColor, centerFlags);

                // 2. 시장 명칭 & 설명
                TextRenderer.DrawText(g, _marketTitle, FontTitle, new Rectangle(0, 82, w, 28), Color.White, centerFlags);
                TextRenderer.DrawText(g, _marketSub, FontSub, new Rectangle(0, 110, w, 22), Color.FromArgb(150, 170, 198), centerFlags);

                // 3. 개장 / 휴장 상태 배지
                Rectangle statusRect = new Rectangle(46, 146, w - 92, 36);
                Color statusBg = _isMarketOpen ? Color.FromArgb(16, 56, 44) : Color.FromArgb(28, 33, 46);
                Color statusBorder = _isMarketOpen ? Color.FromArgb(0, 230, 130) : Color.FromArgb(75, 88, 112);
                Color statusFg = _isMarketOpen ? Color.FromArgb(70, 250, 165) : Color.FromArgb(150, 165, 188);
                string statusText = _isMarketOpen ? "●  정규장 개장 중" : "○  장 마감 (휴장)";

                using (var sb = new SolidBrush(statusBg))
                using (var sp = new Pen(statusBorder, 1.2f))
                {
                    g.FillRectangle(sb, statusRect);
                    g.DrawRectangle(sp, statusRect);
                }
                TextRenderer.DrawText(g, statusText, FontStatus, statusRect, statusFg, centerFlags);

                // 4. 거래 시간 및 현지 시각
                TextRenderer.DrawText(g, _hoursText, FontHours, new Rectangle(0, 194, w, 22), Color.FromArgb(170, 190, 215), centerFlags);
                TextRenderer.DrawText(g, _localTimeLine, FontHours, new Rectangle(0, 216, w, 20), Color.FromArgb(130, 155, 185), centerFlags);

                // 5. 하단 시작하기 CTA 버튼 바
                Rectangle ctaRect = new Rectangle(36, h - 56, w - 72, 38);
                Color ctaBg = _isHovered ? _accentColor : Color.FromArgb(26, 36, 54);
                Color ctaFg = _isHovered ? Color.FromArgb(12, 18, 28) : _accentColor;
                using (var cb = new SolidBrush(ctaBg))
                using (var cp = new Pen(_accentColor, 1.4f))
                {
                    g.FillRectangle(cb, ctaRect);
                    g.DrawRectangle(cp, ctaRect);
                }
                TextRenderer.DrawText(g, _ctaText, FontCta, ctaRect, ctaFg, centerFlags);
            }
        }
    }
}
