using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;
using GateHelper.StockAdvisor.Services;

namespace GateHelper.StockAdvisor
{
    public class MarketThermometerDialog : Form
    {
        private MarketTemperatureResult _result;
        private MarketSentimentSnapshot _sentiment;
        private readonly MarketRegion _market;

        private Panel _pnlTop;
        private Label _lblHeader;
        private Label _lblSyncTime;
        private Label _lblKospiStatus;

        // 글로벌 공포·탐욕 & VIX 카드
        private Label _lblFgScore;
        private Label _lblFgBadge;
        private Panel _pnlFgGauge;
        private Label _lblFgDetail;

        // 국내 개미지수 카드
        private Label _lblAntScore;
        private Label _lblAntBadge;
        private Panel _pnlAntGauge;
        private Label _lblAntDetail;

        private Label _lblGuideContent;
        private Button _btnRefresh;

        // Zero-Resource 정적 GDI+ 캐시
        private static readonly Brush BrushGaugeBg = new SolidBrush(Color.FromArgb(30, 38, 54));
        private static readonly Brush BrushSegBlue = new SolidBrush(Color.FromArgb(70, 170, 255));
        private static readonly Brush BrushSegCyan = new SolidBrush(Color.FromArgb(75, 220, 155));
        private static readonly Brush BrushSegYellow = new SolidBrush(Color.FromArgb(245, 205, 75));
        private static readonly Brush BrushSegOrange = new SolidBrush(Color.FromArgb(255, 155, 65));
        private static readonly Brush BrushSegRed = new SolidBrush(Color.FromArgb(255, 85, 95));
        private static readonly Brush BrushMarker = new SolidBrush(Color.White);
        private static readonly Pen PenMarkerBorder = new Pen(Color.FromArgb(14, 18, 28), 2f);

        public MarketThermometerDialog(MarketTemperatureResult result)
        {
            _market = MarketFormatHelper.ActiveMarket;
            _result = result ?? new MarketTemperatureResult();
            _sentiment = new MarketSentimentSnapshot();
            InitializeComponent();
            UpdateUi();

            this.Shown += async (s, e) => await LoadSentimentAsync(false);
        }

        private void InitializeComponent()
        {
            this.Text = "실시간 시장 심리 대시보드 (시장 체온계 · 공포탐욕 · 개미지수)";
            this.Size = new Size(760, 680);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ShowIcon = false;
            this.BackColor = Color.FromArgb(18, 22, 32);
            this.ForeColor = Color.White;
            this.Font = new Font("Malgun Gothic", 9f);
            this.KeyPreview = true;
            this.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) this.Close(); };

            // 1. 상단 코스피 시장 체온 배너
            _pnlTop = new Panel
            {
                Dock = DockStyle.Top,
                Height = 112,
                Padding = new Padding(16, 10, 16, 8)
            };

            var pnlTitleRow = new Panel
            {
                Dock = DockStyle.Top,
                Height = 34,
                BackColor = Color.Transparent
            };

            _lblHeader = new Label
            {
                Text = $"현재 시장 체온 : {_result.Temperature:F1}℃ [{_result.StatusName}]",
                Font = new Font("Malgun Gothic", 13.5f, FontStyle.Bold),
                Dock = DockStyle.Left,
                AutoSize = true
            };

            _lblSyncTime = new Label
            {
                Text = $"동기화: {_result.UpdatedAt:yyyy-MM-dd HH:mm:ss}",
                Font = new Font("Malgun Gothic", 8.8f, FontStyle.Bold),
                ForeColor = Color.FromArgb(180, 220, 255),
                Dock = DockStyle.Right,
                TextAlign = ContentAlignment.MiddleRight,
                AutoSize = true,
                Padding = new Padding(0, 6, 0, 0)
            };

            pnlTitleRow.Controls.Add(_lblSyncTime);
            pnlTitleRow.Controls.Add(_lblHeader);

            _lblKospiStatus = new Label
            {
                Font = new Font("Malgun Gothic", 9f),
                ForeColor = Color.FromArgb(220, 232, 248),
                Dock = DockStyle.Fill
            };

            _pnlTop.Controls.Add(_lblKospiStatus);
            _pnlTop.Controls.Add(pnlTitleRow);

            // 2. 중앙 영역
            var pnlBody = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(16, 10, 16, 8)
            };

            // 2-1. 2열 심리 대시보드 카드 (글로벌 공포·탐욕 + 국내 개미지수)
            var tlpCards = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 205,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 0, 0, 8)
            };
            tlpCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            tlpCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            tlpCards.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            // 좌측 카드: 글로벌 공포·탐욕 지수 (CNN + VIX)
            var pnlFgCard = CreateSentimentCard(
                "🌐 글로벌 공포·탐욕 지수 (CNN · VIX)",
                Color.FromArgb(0, 225, 255),
                out _lblFgScore,
                out _lblFgBadge,
                out _pnlFgGauge,
                out _lblFgDetail,
                isAntGauge: false);
            pnlFgCard.Margin = new Padding(0, 0, 6, 0);

            // 우측 카드: 국내 개미지수(KR) 또는 미국 개미·옵션 투심 지수(US)
            string rightCardTitle = _market == MarketRegion.US
                ? "🇺🇸 미국 개미·투심 지수 (옵션·거래량 폭)"
                : "🐜 국내 개미지수 (개인 vs 외인·기관)";
            var pnlAntCard = CreateSentimentCard(
                rightCardTitle,
                Color.FromArgb(255, 195, 70),
                out _lblAntScore,
                out _lblAntBadge,
                out _pnlAntGauge,
                out _lblAntDetail,
                isAntGauge: true);
            pnlAntCard.Margin = new Padding(6, 0, 0, 0);

            tlpCards.Controls.Add(pnlFgCard, 0, 0);
            tlpCards.Controls.Add(pnlAntCard, 1, 0);

            // 2-2. 장세 진단 & 권고 행동 요령
            var lblGuideTitle = new Label
            {
                Text = "【 현재 장세 종합 진단 & 권고 행동 요령 】",
                UseMnemonic = false,
                Font = new Font("Malgun Gothic", 9.8f, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 230, 255),
                Dock = DockStyle.Top,
                Height = 28,
                Padding = new Padding(0, 6, 0, 0)
            };

            _lblGuideContent = new Label
            {
                Font = new Font("Malgun Gothic", 9f),
                ForeColor = Color.FromArgb(235, 245, 255),
                BackColor = Color.FromArgb(24, 28, 40),
                BorderStyle = BorderStyle.FixedSingle,
                Dock = DockStyle.Top,
                Height = 114,
                Padding = new Padding(10, 8, 10, 8)
            };

            // 2-3. 판정 기준표
            var lblStandardTitle = new Label
            {
                Text = "【 시장 체온계 · 심리 지표 해석 기준 】",
                Font = new Font("Malgun Gothic", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(180, 205, 235),
                Dock = DockStyle.Top,
                Height = 28,
                Padding = new Padding(0, 6, 0, 0)
            };

            string antStandardLine = _market == MarketRegion.US
                ? "• 미국 개미·투심 (0~100): 풋/콜 옵션(50%)·거래량폭(25%)·신고가(25%) 합산 — 25↓ 투매공포(기회) · 75↑ 콜옵션 과열(경계)"
                : "• 국내 개미지수 (0~100): 25↓ 개미투매·스마트머니 싹쓸이(기회) · 75↑ 개미 과열·외인기관 이탈(설거지 경보)";
            var lblStandardTable = new Label
            {
                Text = "• 체온 38.5℃↑ [과열] / 36.0~38.4℃ [정상·활황] / 34.5℃↓ [공포 투매 · 현금 방어]\n" +
                       "• CNN 공포·탐욕 (0~100): 25↓ 극단적 공포(역발상 관심) · 45~55 중립 · 75↑ 극단적 탐욕(익절 경계)\n" +
                       "• VIX 공포지수: 15↓ 안정 · 15~20 정상 · 20~28 경계 · 28↑ 변동성 패닉\n" +
                       antStandardLine,
                Font = new Font("Malgun Gothic", 8.4f),
                ForeColor = Color.FromArgb(170, 192, 218),
                BackColor = Color.FromArgb(20, 24, 34),
                BorderStyle = BorderStyle.FixedSingle,
                Dock = DockStyle.Fill,
                Padding = new Padding(10, 7, 10, 7)
            };

            pnlBody.Controls.Add(lblStandardTable);
            pnlBody.Controls.Add(lblStandardTitle);
            pnlBody.Controls.Add(_lblGuideContent);
            pnlBody.Controls.Add(lblGuideTitle);
            pnlBody.Controls.Add(tlpCards);

            // 3. 하단 액션 버튼
            var pnlBottom = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 48,
                BackColor = Color.FromArgb(20, 24, 34),
                Padding = new Padding(16, 8, 16, 8)
            };

            _btnRefresh = new Button
            {
                Text = "전체 동기화",
                Dock = DockStyle.Left,
                Width = 116,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(24, 38, 56),
                ForeColor = Color.FromArgb(100, 210, 255),
                Font = new Font("Malgun Gothic", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnRefresh.FlatAppearance.BorderColor = Color.FromArgb(0, 180, 230);
            _btnRefresh.Click += async (s, e) => await RefreshAllAsync();

            var btnClose = new Button
            {
                Text = "확인 (Esc)",
                DialogResult = DialogResult.OK,
                Dock = DockStyle.Right,
                Width = 100,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(32, 40, 56),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            btnClose.FlatAppearance.BorderColor = Color.FromArgb(70, 90, 130);

            pnlBottom.Controls.Add(_btnRefresh);
            pnlBottom.Controls.Add(btnClose);

            this.Controls.Add(pnlBody);
            this.Controls.Add(pnlBottom);
            this.Controls.Add(_pnlTop);
        }

        private Panel CreateSentimentCard(
            string title,
            Color titleColor,
            out Label lblScore,
            out Label lblBadge,
            out Panel pnlGauge,
            out Label lblDetail,
            bool isAntGauge)
        {
            var card = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(24, 30, 44),
                Padding = new Padding(12, 10, 12, 10)
            };
            card.Paint += (s, e) =>
            {
                ControlPaint.DrawBorder(e.Graphics, card.ClientRectangle, Color.FromArgb(52, 68, 96), ButtonBorderStyle.Solid);
            };

            var lblTitle = new Label
            {
                Text = title,
                Font = new Font("Malgun Gothic", 9.3f, FontStyle.Bold),
                ForeColor = titleColor,
                Dock = DockStyle.Top,
                Height = 22
            };

            var pnlScoreRow = new Panel
            {
                Dock = DockStyle.Top,
                Height = 36,
                BackColor = Color.Transparent
            };

            lblScore = new Label
            {
                Text = "조회 중...",
                Font = new Font("Segoe UI", 16f, FontStyle.Bold),
                ForeColor = Color.White,
                Dock = DockStyle.Left,
                AutoSize = true
            };

            lblBadge = new Label
            {
                Text = "",
                Font = new Font("Malgun Gothic", 8.8f, FontStyle.Bold),
                ForeColor = Color.FromArgb(180, 200, 225),
                Dock = DockStyle.Right,
                TextAlign = ContentAlignment.MiddleRight,
                AutoSize = true,
                Padding = new Padding(0, 8, 0, 0)
            };

            pnlScoreRow.Controls.Add(lblBadge);
            pnlScoreRow.Controls.Add(lblScore);

            pnlGauge = new Panel
            {
                Dock = DockStyle.Top,
                Height = 20,
                BackColor = Color.Transparent
            };
            Panel gaugeRef = pnlGauge;
            pnlGauge.Paint += (s, e) =>
            {
                decimal val;
                if (isAntGauge)
                {
                    if (_market == MarketRegion.US)
                        val = _sentiment != null && _sentiment.HasUsRetailSentiment ? _sentiment.UsAntIndexScore : 50m;
                    else
                        val = _sentiment != null && _sentiment.HasDomesticSupply ? _sentiment.AntIndexScore : 50m;
                }
                else
                {
                    val = _sentiment != null && _sentiment.HasFearGreed ? _sentiment.FearGreedScore : 50m;
                }
                DrawSentimentGauge(e.Graphics, gaugeRef.ClientRectangle, val);
            };

            lblDetail = new Label
            {
                Text = "실시간 데이터 수신 중...",
                Font = new Font("Malgun Gothic", 8.5f),
                ForeColor = Color.FromArgb(200, 218, 240),
                Dock = DockStyle.Fill,
                Padding = new Padding(0, 6, 0, 0)
            };

            card.Controls.Add(lblDetail);
            card.Controls.Add(pnlGauge);
            card.Controls.Add(pnlScoreRow);
            card.Controls.Add(lblTitle);

            return card;
        }

        private static void DrawSentimentGauge(Graphics g, Rectangle rect, decimal score)
        {
            if (rect.Width < 20 || rect.Height < 8) return;
            int barY = 5;
            int barH = 10;
            int w = rect.Width;

            g.FillRectangle(BrushGaugeBg, 0, barY, w, barH);

            int seg1 = (int)(w * 0.25);
            int seg2 = (int)(w * 0.20);
            int seg3 = (int)(w * 0.11);
            int seg4 = (int)(w * 0.19);
            int seg5 = w - (seg1 + seg2 + seg3 + seg4);

            g.FillRectangle(BrushSegBlue, 0, barY, seg1, barH);
            g.FillRectangle(BrushSegCyan, seg1, barY, seg2, barH);
            g.FillRectangle(BrushSegYellow, seg1 + seg2, barY, seg3, barH);
            g.FillRectangle(BrushSegOrange, seg1 + seg2 + seg3, barY, seg4, barH);
            g.FillRectangle(BrushSegRed, seg1 + seg2 + seg3 + seg4, barY, seg5, barH);

            double ratio = Math.Max(0.0, Math.Min(1.0, (double)score / 100.0));
            int markerX = Math.Max(4, Math.Min(w - 5, (int)(w * ratio)));
            g.FillRectangle(BrushMarker, markerX - 3, 2, 6, barH + 6);
            g.DrawRectangle(PenMarkerBorder, markerX - 3, 2, 6, barH + 6);
        }

        private async Task LoadSentimentAsync(bool forceRefresh)
        {
            try
            {
                _sentiment = await MarketSentimentService.GetSentimentSnapshotAsync(forceRefresh).ConfigureAwait(true);
                if (!this.IsDisposed) UpdateUi();
            }
            catch { }
        }

        private async Task RefreshAllAsync()
        {
            _btnRefresh.Enabled = false;
            _btnRefresh.Text = "동기화 중...";
            try
            {
                var tTemp = MarketThermometerService.GetMarketTemperatureAsync(_market, true);
                var tSent = MarketSentimentService.GetSentimentSnapshotAsync(true);
                await Task.WhenAll(tTemp, tSent).ConfigureAwait(true);
                _result = tTemp.Result ?? _result;
                _sentiment = tSent.Result ?? _sentiment;
                if (!this.IsDisposed) UpdateUi();
            }
            catch { }
            finally
            {
                if (!this.IsDisposed)
                {
                    _btnRefresh.Text = "전체 동기화";
                    _btnRefresh.Enabled = true;
                }
            }
        }

        private void UpdateUi()
        {
            _pnlTop.BackColor = _result.BadgeBackColor;
            _lblHeader.Text = $"현재 시장 체온 : {_result.Temperature:F1}℃ [{_result.StatusName}]";
            _lblHeader.ForeColor = _result.BadgeForeColor;
            _lblSyncTime.Text = $"동기화: {_result.UpdatedAt:yyyy-MM-dd HH:mm:ss}";

            string indexTitle = _market == MarketRegion.US ? "S&P 500 지수" : "코스피 종합 지수";
            string chgPrefix = _result.KospiChangeRate > 0 ? "+" : "";
            _lblKospiStatus.Text =
                $"• {indexTitle} : {_result.KospiCurrent:N2} pt ({chgPrefix}{_result.KospiChangeRate:F2}% | {_result.KospiChangePoint:+0.00;-0.00;0.00} pt)\n" +
                $"• 20일 이동평균선(MA20) : {_result.KospiMa20:N2} pt  (20일선 이격도: {_result.DisparityPercent:+0.00;-0.00;0.00}%)";

            // 좌측 카드: CNN 공포·탐욕 & VIX
            if (_sentiment != null && _sentiment.HasFearGreed)
            {
                _lblFgScore.Text = $"{_sentiment.FearGreedScore:F1} / 100";
                _lblFgScore.ForeColor = _sentiment.FearGreedColor;
                _lblFgBadge.Text = $"[{_sentiment.FearGreedRatingKo}]";
                _lblFgBadge.ForeColor = _sentiment.FearGreedColor;

                string vixLine = _sentiment.HasVix
                    ? $"• CBOE VIX : {_sentiment.VixValue:F2} ({_sentiment.VixChangeRate:+0.00;-0.00;0.00}%) [{_sentiment.VixStatusKo}]"
                    : "• CBOE VIX : 수신 대기";

                _lblFgDetail.Text =
                    $"• 추이 : 전일 {_sentiment.FearGreedPrevClose:F1}  |  1주전 {_sentiment.FearGreedPrevWeek:F1}  |  1달전 {_sentiment.FearGreedPrevMonth:F1}\n" +
                    $"{vixLine}\n" +
                    $"• 해석 : {GetFearGreedActionHint(_sentiment.FearGreedScore)}";
            }
            else if (_sentiment != null && _sentiment.HasVix)
            {
                _lblFgScore.Text = $"VIX {_sentiment.VixValue:F2}";
                _lblFgScore.ForeColor = _sentiment.VixColor;
                _lblFgBadge.Text = $"[{_sentiment.VixStatusKo}]";
                _lblFgBadge.ForeColor = _sentiment.VixColor;
                _lblFgDetail.Text = "• CNN 공포·탐욕 지수 일시 미응답\n• CBOE VIX 기준으로 변동성 경계 수준을 참고하세요.";
            }
            else if (_sentiment != null && _sentiment.UpdatedAt > DateTime.MinValue)
            {
                _lblFgScore.Text = "수신 대기";
                _lblFgScore.ForeColor = Color.FromArgb(160, 180, 205);
                _lblFgBadge.Text = "[일시 미응답]";
                _lblFgDetail.Text = "• 글로벌 심리 데이터 수신 지연 중입니다.\n• 잠시 후 하단 [전체 동기화]를 눌러 다시 시도해 주세요.";
            }

            // 우측 카드: 국내 개미지수(KR) 또는 미국 개미·투심 지수(US)
            if (_market == MarketRegion.US)
            {
                if (_sentiment != null && _sentiment.HasUsRetailSentiment)
                {
                    _lblAntScore.Text = $"{_sentiment.UsAntIndexScore} / 100";
                    _lblAntScore.ForeColor = _sentiment.UsAntIndexColor;
                    _lblAntBadge.Text = $"[{_sentiment.UsAntIndexStatusKo}]";
                    _lblAntBadge.ForeColor = _sentiment.UsAntIndexColor;

                    _lblAntDetail.Text =
                        $"• 풋/콜 옵션 투심 : {_sentiment.UsPutCallScore:F1}  |  52주 신고가 강도 : {_sentiment.UsStrengthScore:F1}\n" +
                        $"• 상승/하락 거래량 폭 : {_sentiment.UsBreadthScore:F1}  |  정크본드 수요 : {_sentiment.UsJunkBondScore:F1}\n" +
                        $"• 안전자산(국채) 선호도 : {_sentiment.UsSafeHavenScore:F1} (낮을수록 안전자산 쏠림)";
                }
                else if (_sentiment != null && _sentiment.UpdatedAt > DateTime.MinValue)
                {
                    _lblAntScore.Text = "수신 대기";
                    _lblAntScore.ForeColor = Color.FromArgb(160, 180, 205);
                    _lblAntBadge.Text = "[일시 미응답]";
                    _lblAntDetail.Text = "• 미국 옵션·거래량 투심 데이터 수신 지연 중입니다.\n• 잠시 후 하단 [전체 동기화]를 눌러 다시 시도해 주세요.";
                }
            }
            else if (_sentiment != null && _sentiment.HasDomesticSupply)
            {
                _lblAntScore.Text = $"{_sentiment.AntIndexScore} / 100";
                _lblAntScore.ForeColor = _sentiment.AntIndexColor;
                _lblAntBadge.Text = $"[{_sentiment.AntIndexStatusKo}]";
                _lblAntBadge.ForeColor = _sentiment.AntIndexColor;

                _lblAntDetail.Text =
                    $"• KOSPI  개인 {FmtEok(_sentiment.KospiPersonal)} | 외인 {FmtEok(_sentiment.KospiForeign)} | 기관 {FmtEok(_sentiment.KospiInst)}\n" +
                    $"• KOSDAQ 개인 {FmtEok(_sentiment.KosdaqPersonal)} | 외인 {FmtEok(_sentiment.KosdaqForeign)} | 기관 {FmtEok(_sentiment.KosdaqInst)}\n" +
                    $"• 합산 : 개인 {FmtEok(_sentiment.TotalPersonal)}  vs  스마트머니(외+기) {FmtEok(_sentiment.TotalSmartMoney)}";
            }
            else if (_sentiment != null && _sentiment.UpdatedAt > DateTime.MinValue)
            {
                _lblAntScore.Text = "수신 대기";
                _lblAntScore.ForeColor = Color.FromArgb(160, 180, 205);
                _lblAntBadge.Text = "[일시 미응답]";
                _lblAntDetail.Text = "• 국내 투자자별 수급 데이터 수신 지연 중입니다.\n• 잠시 후 하단 [전체 동기화]를 눌러 다시 시도해 주세요.";
            }

            _pnlFgGauge.Invalidate();
            _pnlAntGauge.Invalidate();

            string antGuideLine = string.Empty;
            if (_market == MarketRegion.US && _sentiment != null && _sentiment.HasUsRetailSentiment)
                antGuideLine = $"\n• 미국 투심 : {_sentiment.UsAntIndexGuide}";
            else if (_market == MarketRegion.KR && _sentiment != null && _sentiment.HasDomesticSupply)
                antGuideLine = $"\n• 수급 심리 : {_sentiment.AntIndexGuide}";

            _lblGuideContent.Text =
                $"• 진단 국면 : {_result.MarketPhase}  |  권고 비중 : {_result.CashRatioGuide}\n" +
                $"• 체온 지침 : {_result.ActionGuide}{antGuideLine}";
        }

        private static string FmtEok(long eok)
        {
            return eok > 0 ? $"+{eok:N0}억" : $"{eok:N0}억";
        }

        private static string GetFearGreedActionHint(decimal score)
        {
            if (score < 25m) return "극단적 공포 구간 — 투매 동참 금지, 우량주 분할 매집 검토";
            if (score < 45m) return "공포 심리 우세 — 지지선 확인 후 선별적 분할 접근";
            if (score < 56m) return "심리 중립 — 개별 실적·수급 주도주 중심 원칙 매매";
            if (score < 75m) return "탐욕 구간 — 보유 수익 관리 및 추격 매수 주의";
            return "극단적 탐욕 — 단기 과열 경보, 분할 익절·현금 확보 권장";
        }
    }
}
