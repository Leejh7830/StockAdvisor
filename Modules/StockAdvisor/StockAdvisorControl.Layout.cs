using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;

namespace GateHelper.StockAdvisor
{
    public partial class StockAdvisorControl
    {
        #region UI Layout Construction

        private void BuildUiLayout()
        {
            this.SuspendLayout();

            // 1. 상단 슬림 툴바 헤더 (Height = 54, 버튼 테두리 잘림 100% 방지)
            var pnlHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = 54,
                BackColor = Color.FromArgb(20, 25, 36),
                Padding = new Padding(12, 8, 12, 8)
            };

            // 좌측: 타이틀, KR/US 마켓 전환 토글, 시장 상태 신호등·체온계 및 부가기능 ON/OFF 토글 (최소 창 폭 1080px 무겹침 설계: 550 + 488 + 24 = 1062px)
            var pnlLeft = new Panel
            {
                Dock = DockStyle.Left,
                Width = 550,
                BackColor = Color.Transparent
            };

            var lblHeaderTitle = new Label
            {
                Text = "StockAdvisor",
                Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 230, 255),
                AutoSize = true,
                Location = new Point(0, 8)
            };

            _btnMarketKr = CreateNeonButton("KR", Color.FromArgb(14, 62, 86), Color.FromArgb(0, 220, 255), Color.FromArgb(0, 235, 255));
            _btnMarketKr.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            _btnMarketKr.Size = new Size(32, 34);
            _btnMarketKr.Location = new Point(96, 2);
            _btnMarketKr.Click += (s, e) => SwitchMarket(MarketRegion.KR);

            _btnMarketUs = CreateNeonButton("US", Color.FromArgb(26, 32, 44), Color.FromArgb(52, 64, 84), Color.FromArgb(135, 155, 180));
            _btnMarketUs.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            _btnMarketUs.Size = new Size(32, 34);
            _btnMarketUs.Location = new Point(130, 2);
            _btnMarketUs.Click += (s, e) => SwitchMarket(MarketRegion.US);

            var ttMarket = new ToolTip();
            ttMarket.SetToolTip(_btnMarketKr, "국내 주식(KRX · 원화) 포트폴리오 모드");
            ttMarket.SetToolTip(_btnMarketUs, "미국 주식(NASDAQ/NYSE · 달러) 포트폴리오 모드 (국내 데이터와 완전 분리 저장)");

            // 신호등 뱃지 (가로 1행 단정 레이아웃 - 클릭 시 뉴스 창에서 ON/OFF 제어 가능)
            _lblTrafficLight = new Label
            {
                Text = "● 시장안전 (뉴스)",
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Malgun Gothic", 8.2f, FontStyle.Bold),
                ForeColor = Color.FromArgb(70, 220, 140),
                BackColor = Color.FromArgb(28, 36, 50),
                BorderStyle = BorderStyle.None,
                Size = new Size(108, 34),
                Location = new Point(166, 2),
                Cursor = Cursors.Hand
            };
            _lblTrafficLight.MouseEnter += (s, e) => _lblTrafficLight.BackColor = Color.FromArgb(42, 54, 74);
            _lblTrafficLight.MouseLeave += (s, e) =>
            {
                _lblTrafficLight.BackColor = _enableMarketNews
                    ? Color.FromArgb(28, 36, 50)
                    : Color.FromArgb(22, 26, 36);
            };
            _lblTrafficLight.Paint += (s, e) =>
            {
                ControlPaint.DrawBorder(e.Graphics, _lblTrafficLight.ClientRectangle, Color.FromArgb(70, 85, 110), ButtonBorderStyle.Solid);
            };
            _lblTrafficLight.Click += (s, e) => ShowMarketIntelNewsDialog();

            var ttTraffic = new ToolTip();
            ttTraffic.SetToolTip(_lblTrafficLight, "클릭 시 실시간 뉴스 창이 열리며, 창 상단에서 시장뉴스 ON/OFF를 전환할 수 있습니다.");

            // 시장 체온계 뱃지 (코스피/S&P500 20일선 이격도 기반 실시간 과열/공포 측정기 — 공포방어 문구 120px 실측 기준 128px 확보)
            _lblMarketThermometer = new Label
            {
                Text = "체온 36.5℃ [정상]",
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Malgun Gothic", 8.2f, FontStyle.Bold),
                ForeColor = Color.FromArgb(70, 230, 150),
                BackColor = Color.FromArgb(22, 40, 36),
                BorderStyle = BorderStyle.None,
                Size = new Size(128, 34),
                Location = new Point(278, 2),
                Cursor = Cursors.Hand
            };
            _lblMarketThermometer.MouseEnter += (s, e) => _lblMarketThermometer.BackColor = Color.FromArgb(32, 54, 48);
            _lblMarketThermometer.MouseLeave += (s, e) => _lblMarketThermometer.BackColor = _marketTemperature?.BadgeBackColor ?? Color.FromArgb(22, 40, 36);
            _lblMarketThermometer.Paint += (s, e) =>
            {
                // 테두리 1px 잘림 방지: ControlPaint.DrawBorder로 4면 테두리 정밀 렌더링
                Color borderColor = _marketTemperature != null ? _lblMarketThermometer.ForeColor : Color.FromArgb(70, 85, 110);
                ControlPaint.DrawBorder(e.Graphics, _lblMarketThermometer.ClientRectangle, borderColor, ButtonBorderStyle.Solid);
            };
            _lblMarketThermometer.Click += (s, e) => ShowMarketThermometerDialog();

            var ttThermo = new ToolTip();
            ttThermo.SetToolTip(_lblMarketThermometer, "클릭 시 시장 심리 대시보드(코스피/S&P500 체온계 · 글로벌 공포탐욕)가 열립니다.");

            // 상단 부가기능 ON/OFF 토글 (실적발표 / 자금흐름 — 기본 OFF, 실측 54px 기준 68px 확보, OFF 시 HTTP·리소스 0)
            _btnToggleEarnings = CreateNeonButton("실적 OFF", Color.FromArgb(22, 26, 36), Color.FromArgb(62, 74, 96), Color.FromArgb(135, 150, 175));
            _btnToggleEarnings.Font = new Font("Malgun Gothic", 8.2f, FontStyle.Bold);
            _btnToggleEarnings.Size = new Size(68, 34);
            _btnToggleEarnings.Location = new Point(410, 2);
            _btnToggleEarnings.Click += (s, e) => SetEarningsRadarEnabled(!_enableEarningsRadar);

            _btnToggleMoneyFlow = CreateNeonButton("자금 OFF", Color.FromArgb(22, 26, 36), Color.FromArgb(62, 74, 96), Color.FromArgb(135, 150, 175));
            _btnToggleMoneyFlow.Font = new Font("Malgun Gothic", 8.2f, FontStyle.Bold);
            _btnToggleMoneyFlow.Size = new Size(68, 34);
            _btnToggleMoneyFlow.Location = new Point(482, 2);
            _btnToggleMoneyFlow.Click += (s, e) => SetMoneyFlowLeaderEnabled(!_enableMoneyFlowLeader);

            var ttAuxToggle = new ToolTip();
            ttAuxToggle.SetToolTip(_btnToggleEarnings, "실적발표 캘린더·어닝 레이더 ON/OFF (OFF 시 일정 조회·배지·리소스 0)");
            ttAuxToggle.SetToolTip(_btnToggleMoneyFlow, "자금흐름·섹터/테마 대장주 ON/OFF (OFF 시 수집 정지·리소스 0)");

            pnlLeft.Controls.Add(lblHeaderTitle);
            pnlLeft.Controls.Add(_btnMarketKr);
            pnlLeft.Controls.Add(_btnMarketUs);
            pnlLeft.Controls.Add(_lblTrafficLight);
            pnlLeft.Controls.Add(_lblMarketThermometer);
            pnlLeft.Controls.Add(_btnToggleEarnings);
            pnlLeft.Controls.Add(_btnToggleMoneyFlow);

            // 우측: 핵심 액션 버튼 (가로 1행 나열 FlowLayoutPanel)
            var flpButtons = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                BackColor = Color.Transparent,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };

            _btnDiagnose = CreateNeonButton("", Color.FromArgb(24, 28, 38), Color.FromArgb(50, 60, 80), Color.FromArgb(140, 160, 185));
            _btnDiagnose.Size = new Size(116, 34);
            _btnDiagnose.Margin = new Padding(2, 1, 2, 1);
            _btnDiagnose.Click += async (s, e) => await RunAiDiagnosisAsync();

            // 사용자 요청: AI 참모진단 성공 시 버튼 안 텍스트 아래에 동기화 시간을 작게 표시
            _btnDiagnose.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                if (!string.IsNullOrEmpty(_diagnoseCustomStatus))
                {
                    g.DrawString("AI 참모 진단", DiagnoseTitleFont, BrushGoldTitle, new RectangleF(0, 2, _btnDiagnose.Width, 15), CenterStringFormat);
                    g.DrawString(_diagnoseCustomStatus, DiagnoseSubFont, BrushGoldSub, new RectangleF(0, 17, _btnDiagnose.Width, 14), CenterStringFormat);
                }
                else if (_lastDiagnoseSuccessTime.HasValue)
                {
                    g.DrawString("AI 참모 진단", DiagnoseTitleFont, BrushCyanBright, new RectangleF(0, 2, _btnDiagnose.Width, 15), CenterStringFormat);
                    string timeText = $"{_lastDiagnoseSuccessTime.Value:HH:mm:ss} 동기화";
                    g.DrawString(timeText, DiagnoseSubFont, BrushCyanSub, new RectangleF(0, 17, _btnDiagnose.Width, 14), CenterStringFormat);
                }
                else
                {
                    g.DrawString("AI 참모 진단", DiagnoseDefaultFont, BrushMutedTitle, new RectangleF(0, 0, _btnDiagnose.Width, _btnDiagnose.Height), CenterStringFormat);
                }
            };

            _btnLeaderRadar = CreateNeonButton("주도주 레이더", Color.FromArgb(52, 20, 50), Color.FromArgb(255, 90, 215), Color.FromArgb(255, 220, 248));
            _btnLeaderRadar.Font = new Font("Malgun Gothic", 8.8f, FontStyle.Bold);
            _btnLeaderRadar.Size = new Size(95, 34);
            _btnLeaderRadar.Margin = new Padding(2, 1, 2, 1);
            _btnLeaderRadar.Click += (s, e) => ShowMarketLeaderRadarDialog();

            _btnEvaluateStock = CreateNeonButton("종목 평가", Color.FromArgb(16, 44, 58), Color.FromArgb(0, 220, 245), Color.FromArgb(215, 250, 255));
            _btnEvaluateStock.Font = new Font("Malgun Gothic", 8.8f, FontStyle.Bold);
            _btnEvaluateStock.Size = new Size(76, 34);
            _btnEvaluateStock.Margin = new Padding(2, 1, 2, 1);
            _btnEvaluateStock.Click += (s, e) => ShowStockEvaluatorDialog();

            _btnRefreshPrice = CreateNeonButton("", Color.FromArgb(20, 34, 56), Color.FromArgb(64, 150, 255), Color.FromArgb(215, 235, 255));
            _btnRefreshPrice.Size = new Size(95, 34);
            _btnRefreshPrice.Margin = new Padding(2, 1, 2, 1);
            _btnRefreshPrice.Click += async (s, e) => await RefreshPricesAsync();

            // 사용자 요청: 시세 갱신도 버튼 안 텍스트 아래에 동기화 시간을 작게 표시
            _btnRefreshPrice.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                if (!string.IsNullOrEmpty(_priceRefreshCustomStatus))
                {
                    g.DrawString("시세 갱신", DiagnoseTitleFont, BrushGoldTitle, new RectangleF(0, 2, _btnRefreshPrice.Width, 15), CenterStringFormat);
                    g.DrawString(_priceRefreshCustomStatus, DiagnoseSubFont, BrushGoldSub, new RectangleF(0, 17, _btnRefreshPrice.Width, 14), CenterStringFormat);
                }
                else if (_lastPriceRefreshSuccessTime.HasValue)
                {
                    g.DrawString("시세 갱신", DiagnoseTitleFont, BrushCyanBright, new RectangleF(0, 2, _btnRefreshPrice.Width, 15), CenterStringFormat);
                    string timeText = $"{_lastPriceRefreshSuccessTime.Value:HH:mm:ss} 동기화";
                    g.DrawString(timeText, DiagnoseSubFont, BrushCyanSub, new RectangleF(0, 17, _btnRefreshPrice.Width, 14), CenterStringFormat);
                }
                else
                {
                    g.DrawString("시세 갱신", DiagnoseDefaultFont, BrushMutedTitle, new RectangleF(0, 0, _btnRefreshPrice.Width, _btnRefreshPrice.Height), CenterStringFormat);
                }
            };

            // 부가 도구 드롭다운 메뉴 (공간 절약 및 사용자 맞춤 메뉴화)
            var cmsMoreTools = new ContextMenuStrip();
            var mnuMarketClose = new ToolStripMenuItem("🌇 정규장 마감 결산 리포트");
            mnuMarketClose.Click += (s, e) => ShowMarketCloseReportDialog();
            _mnuEarningsRadar = new ToolStripMenuItem("📅 실적발표 캘린더 && 어닝 레이더");
            _mnuEarningsRadar.Click += (s, e) => ShowEarningsRadarDialog();
            _mnuMoneyFlow = new ToolStripMenuItem("🔥 자금 흐름 && 섹터·테마 대장주");
            _mnuMoneyFlow.Click += (s, e) => ShowMoneyFlowLeaderDialog();
            var mnuLastCoaching = new ToolStripMenuItem("🤖 마지막 AI 종합진단 다시 보기");
            mnuLastCoaching.Click += (s, e) => ShowLastPortfolioCoachingDialog();
            var mnuOrderCompare = new ToolStripMenuItem("MTS/HTS 자동청산(익절·손절) 설정 대조기");
            mnuOrderCompare.Click += (s, e) => ShowBrokerOrderComparisonDialog();
            var mnuAllocationChart = new ToolStripMenuItem("📊 계좌 섹터 && 현금 비중 분석 차트");
            mnuAllocationChart.Click += (s, e) => ShowAccountAllocationChartDialog();
            var mnuTradeJournal = new ToolStripMenuItem("📓 매매 복기 && 전략 승률 일지");
            mnuTradeJournal.Click += (s, e) => ShowTradeJournalDialog();
            var mnuScorecard = new ToolStripMenuItem("📊 추천 성적표 (정량 추천 성과)");
            mnuScorecard.Click += (s, e) => ShowRecommendationScorecardDialog();
            var mnuImport = new ToolStripMenuItem("증권사 계좌 잔고 가져오기 (엑셀/CSV)");
            mnuImport.Click += (s, e) => ShowImportPortfolioDialog();
            var mnuKbSec = new ToolStripMenuItem("[미사용] KB증권 Open API 실시간 잔고 연동 설정");
            mnuKbSec.Click += (s, e) => ShowKbSettingDialog();
            var mnuHelpScore = new ToolStripMenuItem("AI 종목 종합 평가 점수 산출 기준 안내");
            mnuHelpScore.Click += (s, e) => ShowScoreHelpDialog();

            cmsMoreTools.Items.Add(mnuMarketClose);
            cmsMoreTools.Items.Add(_mnuEarningsRadar);
            cmsMoreTools.Items.Add(_mnuMoneyFlow);
            cmsMoreTools.Items.Add(new ToolStripSeparator());
            cmsMoreTools.Items.Add(mnuLastCoaching);
            cmsMoreTools.Items.Add(mnuOrderCompare);
            cmsMoreTools.Items.Add(new ToolStripSeparator());
            cmsMoreTools.Items.Add(mnuAllocationChart);
            cmsMoreTools.Items.Add(mnuTradeJournal);
            cmsMoreTools.Items.Add(mnuScorecard);
            cmsMoreTools.Items.Add(new ToolStripSeparator());
            cmsMoreTools.Items.Add(mnuImport);
            cmsMoreTools.Items.Add(mnuKbSec);
            cmsMoreTools.Items.Add(new ToolStripSeparator());
            cmsMoreTools.Items.Add(mnuHelpScore);

            var btnMoreTools = CreateNeonButton("부가 도구 ▾", Color.FromArgb(34, 28, 48), Color.FromArgb(180, 130, 250), Color.FromArgb(235, 220, 255));
            btnMoreTools.Font = new Font("Malgun Gothic", 8.8f, FontStyle.Bold);
            btnMoreTools.Padding = new Padding(0, 3, 0, 0); // ▾ 특수문자로 인한 텍스트 상단 치우침 보정
            btnMoreTools.Size = new Size(86, 34);
            btnMoreTools.Margin = new Padding(2, 1, 2, 1);
            btnMoreTools.Click += (s, e) =>
            {
                cmsMoreTools.Show(btnMoreTools, new Point(0, btnMoreTools.Height));
            };

            flpButtons.Controls.Add(_btnDiagnose);
            flpButtons.Controls.Add(_btnLeaderRadar);
            flpButtons.Controls.Add(_btnEvaluateStock);
            flpButtons.Controls.Add(_btnRefreshPrice);
            flpButtons.Controls.Add(btnMoreTools);

            pnlHeader.Controls.Add(flpButtons);
            pnlHeader.Controls.Add(pnlLeft);

            pnlHeader.Paint += (s, e) =>
            {
                e.Graphics.DrawLine(HeaderBorderPen, 0, pnlHeader.Height - 1, pnlHeader.Width, pnlHeader.Height - 1);
            };

            _pnlHeader = pnlHeader;

            // 2. 하단 계좌 요약 상태바
            _pnlFooter = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 36,
                BackColor = Color.FromArgb(20, 24, 32),
                Padding = new Padding(12, 6, 12, 6)
            };

            _lblAccountSummary = new Label
            {
                Text = "총 매수: 0원  |  총 평가: 0원  |  손익: 0원 (0.00%)",
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(200, 220, 245),
                Dock = DockStyle.Left,
                AutoSize = true
            };

            _lblLastUpdated = new Label
            {
                Text = "동기화: 대기 중",
                Font = new Font("Malgun Gothic", 8.8f),
                ForeColor = Color.FromArgb(130, 160, 195),
                Dock = DockStyle.Right,
                TextAlign = ContentAlignment.MiddleRight,
                AutoSize = true
            };

            // 도킹 순서: Right 도킹 먼저 추가 후 Left 추가
            _pnlFooter.Controls.Add(_lblLastUpdated);
            _pnlFooter.Controls.Add(_lblAccountSummary);

            // 3. 중앙 분할 컨테이너 (좌측 리스트뷰 15대 컬럼 쾌적 확보 960px, 우측 상세 카드 쾌적 확보)
            _splitMain = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                SplitterDistance = 960,
                BackColor = Color.FromArgb(30, 34, 46)
            };

            // 좌측: 종목 리스트뷰 (OwnerDraw 분리 체크박스: 보유=종목명 앞 자동청산, 관심=최종액션 앞 예약매수)
            _lvStocks = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                CheckBoxes = false,
                OwnerDraw = true,
                GridLines = false,
                BackColor = Color.FromArgb(18, 20, 26),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.2f),
                BorderStyle = BorderStyle.None,
                ShowItemToolTips = true
            };
            _lvStocks.Columns.Add("종목명 (자동청산)", 142);
            _lvStocks.Columns.Add("현재가", 74, HorizontalAlignment.Right);
            _lvStocks.Columns.Add("전일대비", 66, HorizontalAlignment.Right);
            _lvStocks.Columns.Add("평단", 72, HorizontalAlignment.Right);
            _lvStocks.Columns.Add("보유", 54, HorizontalAlignment.Right);
            _lvStocks.Columns.Add("손익금(원)", 80, HorizontalAlignment.Right);
            _lvStocks.Columns.Add("수익률", 66, HorizontalAlignment.Right);
            _lvStocks.Columns.Add("종합점수", 70, HorizontalAlignment.Center);
            _lvStocks.Columns.Add("수급(외인·기관)", 100, HorizontalAlignment.Center);
            _lvStocks.Columns.Add("지뢰검증", 68, HorizontalAlignment.Center);
            _lvStocks.Columns.Add("14일 RSI", 60, HorizontalAlignment.Right);
            _lvStocks.Columns.Add("5일 거래량", 72, HorizontalAlignment.Right);
            _lvStocks.Columns.Add("최종 액션", 148, HorizontalAlignment.Left);

            // 표시 순서 최적화: [최종 액션](데이터 인덱스 12)을 [종합점수](표시 7) 바로 뒤인 [표시 위치 8]로 전진 배치!
            _lvStocks.Columns[12].DisplayIndex = 8;

            _lvStocks.DrawColumnHeader += (s, e) => { e.DrawDefault = true; };
            _lvStocks.DrawItem += (s, e) => { e.DrawDefault = false; };
            _lvStocks.DrawSubItem += LvStocks_DrawSubItem;
            _lvStocks.Resize += (s, e) => AutoFitLastColumn();
            _lvStocks.SelectedIndexChanged += LvStocks_SelectedIndexChanged;
            _lvStocks.ColumnClick += LvStocks_ColumnClick;
            _lvStocks.DoubleClick += (s, e) =>
            {
                if (_lvStocks.SelectedItems.Count > 0 && _lvStocks.SelectedItems[0].Tag is StockHoldingItem sel)
                {
                    ShowStockEvaluatorDialog(sel.StockCode);
                }
            };
            _lvStocks.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Left && e.Clicks == 1)
                {
                    var hit = _lvStocks.HitTest(e.Location);
                    if (hit.Item?.Tag is StockHoldingItem clickedItem && hit.SubItem != null)
                    {
                        int subIdx = hit.Item.SubItems.IndexOf(hit.SubItem);
                        bool hitHoldBox = !clickedItem.IsWatchlist && subIdx == 0 &&
                                          e.X >= hit.SubItem.Bounds.Left && e.X <= hit.SubItem.Bounds.Left + 22;
                        bool hitBuyReserveBox = subIdx == 12 &&
                                                e.X >= hit.SubItem.Bounds.Left && e.X <= hit.SubItem.Bounds.Left + 22;
                        if (hitHoldBox)
                        {
                            ToggleBrokerOrderSet(clickedItem);
                            return;
                        }
                        if (hitBuyReserveBox)
                        {
                            ToggleReservedBuyOrderSet(clickedItem);
                            return;
                        }
                    }
                }
            };
            _lvStocks.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Insert)
                {
                    ShowAddStockDialog();
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Delete)
                {
                    DeleteSelectedStock();
                    e.Handled = true;
                }
            };

            // 우클릭 컨텍스트 메뉴 설정
            var ctx = new ContextMenuStrip();
            var mnuToggleOrder = new ToolStripMenuItem("증권앱 주문 설정 (체크박스 토글)");
            mnuToggleOrder.Click += (s, e) =>
            {
                if (_lvStocks.SelectedItems.Count > 0 && _lvStocks.SelectedItems[0].Tag is StockHoldingItem selItm)
                {
                    if (selItm.IsWatchlist) ToggleReservedBuyOrderSet(selItm);
                    else ToggleBrokerOrderSet(selItm);
                }
            };

            var mnuToggleAlertMute = new ToolStripMenuItem("🔕 실시간 알림 끄기 (Mute)");
            mnuToggleAlertMute.Click += (s, e) =>
            {
                if (_lvStocks.SelectedItems.Count > 0 && _lvStocks.SelectedItems[0].Tag is StockHoldingItem selItm)
                {
                    SetStockAlertMuted(selItm.StockCode, !selItm.IsAlertMuted);
                }
            };

            var mnuToggleLongTermEtf = new ToolStripMenuItem("🛡️ 장기/ETF 적립 모드 (칼손절 제외)");
            mnuToggleLongTermEtf.Click += (s, e) =>
            {
                if (_lvStocks.SelectedItems.Count > 0 && _lvStocks.SelectedItems[0].Tag is StockHoldingItem selItm)
                {
                    ToggleLongTermEtfMode(selItm);
                }
            };

            var mnuAdd = new ToolStripMenuItem("새 종목 추가 (Insert)");
            mnuAdd.Click += (s, e) => ShowAddStockDialog();
            var mnuBuyComplete = new ToolStripMenuItem("🛒 매수 완료 (보유 전환)");
            mnuBuyComplete.Font = new Font("Malgun Gothic", 9f, FontStyle.Bold);
            mnuBuyComplete.ForeColor = Color.FromArgb(0, 170, 110);
            mnuBuyComplete.Click += (s, e) => ConvertSelectedWatchlistToHolding();
            var mnuAdditionalBuy = new ToolStripMenuItem("➕ 추가매수 반영 (평단 자동계산)");
            mnuAdditionalBuy.Font = new Font("Malgun Gothic", 9f, FontStyle.Bold);
            mnuAdditionalBuy.ForeColor = Color.FromArgb(0, 155, 210);
            mnuAdditionalBuy.Click += (s, e) => ApplyAdditionalBuyToSelectedStock();
            var mnuSell = new ToolStripMenuItem("💰 종목 판매 (청산 · 매매복기)");
            mnuSell.Font = new Font("Malgun Gothic", 9f, FontStyle.Bold);
            mnuSell.Click += (s, e) => SellSelectedStock();
            var mnuEdit = new ToolStripMenuItem("종목 정보 수정");
            mnuEdit.Click += (s, e) => EditSelectedStock();
            var mnuDelete = new ToolStripMenuItem("종목 삭제");
            mnuDelete.Click += (s, e) => DeleteSelectedStock();
            var mnuNaver = new ToolStripMenuItem("네이버 증권 웹페이지 열기");
            mnuNaver.Click += (s, e) => OpenNaverFinanceWeb();

            ctx.Items.Add(mnuToggleOrder);
            ctx.Items.Add(mnuToggleAlertMute);
            ctx.Items.Add(mnuToggleLongTermEtf);
            ctx.Items.Add(new ToolStripSeparator());
            ctx.Items.Add(mnuAdd);
            ctx.Items.Add(new ToolStripSeparator());
            ctx.Items.Add(mnuBuyComplete);
            ctx.Items.Add(mnuAdditionalBuy);
            ctx.Items.Add(mnuSell);
            ctx.Items.Add(mnuEdit);
            ctx.Items.Add(mnuDelete);
            ctx.Items.Add(new ToolStripSeparator());
            ctx.Items.Add(mnuNaver);

            ctx.Opening += (s, e) =>
            {
                Point pt = _lvStocks.PointToClient(Cursor.Position);
                var hit = _lvStocks.HitTest(pt);
                if (hit.Item != null && !hit.Item.Selected)
                {
                    _lvStocks.SelectedItems.Clear();
                    hit.Item.Selected = true;
                }
                else if (hit.Item == null)
                {
                    _lvStocks.SelectedItems.Clear();
                }

                bool hasSelection = _lvStocks.SelectedItems.Count > 0;
                mnuToggleOrder.Enabled = hasSelection;
                mnuToggleAlertMute.Enabled = hasSelection;
                mnuToggleLongTermEtf.Enabled = hasSelection;
                if (hasSelection && _lvStocks.SelectedItems[0].Tag is StockHoldingItem selItm)
                {
                    mnuToggleOrder.Text = selItm.IsWatchlist
                        ? (selItm.IsReservedBuyOrderSet ? "✓ HTS 예약매수 걸림 (체크 해제)" : "HTS 예약매수 걸림으로 체크")
                        : (selItm.IsBrokerOrderSet ? "✓ HTS 자동청산 설정됨 (체크 해제)" : "HTS 자동청산 걸림으로 체크");

                    string safeName = (selItm.StockName ?? string.Empty).Replace("&", "&&");
                    mnuToggleAlertMute.Text = selItm.IsAlertMuted
                        ? $"🔔 [{safeName}] 실시간 알림 다시 켜기"
                        : $"🔕 [{safeName}] 실시간 알림 끄기 (Mute)";
                    mnuToggleAlertMute.ForeColor = selItm.IsAlertMuted ? Color.FromArgb(0, 220, 120) : Color.FromArgb(255, 120, 130);

                    mnuToggleLongTermEtf.Text = selItm.IsLongTermEtf
                        ? $"✓ [{safeName}] 장기/ETF 적립 모드 해제 (일반 스윙)"
                        : $"🛡️ [{safeName}] 장기/ETF 적립 모드 켜기 (칼손절 제외)";
                    mnuToggleLongTermEtf.ForeColor = selItm.IsLongTermEtf ? Color.FromArgb(0, 225, 185) : SystemColors.ControlText;
                }
                else
                {
                    mnuToggleOrder.Text = "증권앱 주문 설정 (체크박스 토글)";
                    mnuToggleAlertMute.Text = "🔕 실시간 가격 알림 끄기 (Mute)";
                    mnuToggleAlertMute.ForeColor = SystemColors.ControlText;
                    mnuToggleLongTermEtf.Text = "🛡️ 장기/ETF 적립 모드 (칼손절 제외)";
                    mnuToggleLongTermEtf.ForeColor = SystemColors.ControlText;
                }

                bool isHolding = hasSelection && _lvStocks.SelectedItems[0].Tag is StockHoldingItem holdChk && !holdChk.IsWatchlist && holdChk.Quantity > 0;
                bool isWatchlist = hasSelection && _lvStocks.SelectedItems[0].Tag is StockHoldingItem watchChk && watchChk.IsWatchlist;
                mnuBuyComplete.Enabled = isWatchlist;
                mnuAdditionalBuy.Enabled = isHolding;
                mnuSell.Enabled = isHolding;
                mnuEdit.Enabled = hasSelection;
                mnuDelete.Enabled = hasSelection;
                mnuNaver.Enabled = hasSelection;
            };

            _lvStocks.ContextMenuStrip = ctx;

            // 리스트 더블 버퍼링 적용 (깜빡임 0)
            typeof(ListView).InvokeMember("DoubleBuffered",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.SetProperty,
                null, _lvStocks, new object[] { true });

            // 좌측 상단: 관심/보유 필터 바 (34px)
            _pnlListFilter = new Panel
            {
                Dock = DockStyle.Top,
                Height = 34,
                BackColor = Color.FromArgb(16, 20, 28),
                Padding = new Padding(6, 4, 8, 4)
            };

            var flpFilter = new FlowLayoutPanel
            {
                Dock = DockStyle.Left,
                AutoSize = true,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                BackColor = Color.Transparent,
                Margin = new Padding(0)
            };

            _btnFilterAll = CreateFilterTabButton("전체 (0)", StockFilterMode.All);
            _btnFilterHolding = CreateFilterTabButton("보유 (0)", StockFilterMode.HoldingOnly);
            _btnFilterWatchlist = CreateFilterTabButton("★ 관심 (0)", StockFilterMode.WatchlistOnly);
            _btnFilterBuyOnly = CreateFilterTabButton("🟢 매수추천 (0)", StockFilterMode.BuyRecommendedOnly);
            _btnFilterReservedBuy = CreateFilterTabButton("📌 예약매수 (0)", StockFilterMode.ReservedBuyOnly);
            _btnFilterUnsetOnly = CreateFilterTabButton("⚠ 앱미설정 (0)", StockFilterMode.BrokerUnsetOnly);
            _btnFilterPlungeOnly = CreateFilterTabButton("🔻 급락 (0)", StockFilterMode.PlungeOnly);

            _btnBulkManage = new Button
            {
                Text = "⚙ 일괄관리 ▾",
                Font = new Font("Malgun Gothic", 8.3f, FontStyle.Bold),
                AutoSize = true,
                Height = 25,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(24, 34, 52),
                ForeColor = Color.FromArgb(145, 220, 255),
                Cursor = Cursors.Hand,
                Margin = new Padding(8, 0, 0, 0),
                Padding = new Padding(6, 0, 6, 0)
            };
            _btnBulkManage.FlatAppearance.BorderColor = Color.FromArgb(65, 115, 170);
            _btnBulkManage.FlatAppearance.MouseOverBackColor = Color.FromArgb(34, 48, 72);
            InitializeBulkManageDropDown();
            InitBulkManageBlinkTimer();

            flpFilter.Controls.Add(_btnFilterAll);
            flpFilter.Controls.Add(_btnFilterHolding);
            flpFilter.Controls.Add(_btnFilterWatchlist);
            flpFilter.Controls.Add(_btnFilterBuyOnly);
            flpFilter.Controls.Add(_btnFilterReservedBuy);
            flpFilter.Controls.Add(_btnFilterUnsetOnly);
            flpFilter.Controls.Add(_btnFilterPlungeOnly);
            flpFilter.Controls.Add(_btnBulkManage);

            _lblFilterSummary = new Label
            {
                Text = "보유 0종목 | 관심 0종목",
                Font = new Font("Malgun Gothic", 8.8f),
                ForeColor = Color.FromArgb(130, 160, 195),
                Dock = DockStyle.Right,
                TextAlign = ContentAlignment.MiddleRight,
                AutoSize = true
            };

            _pnlListFilter.Controls.Add(_lblFilterSummary);
            _pnlListFilter.Controls.Add(flpFilter);

            _splitMain.Panel1.Controls.Add(_lvStocks);
            _splitMain.Panel1.Controls.Add(_pnlListFilter);

            // WinForms DockStyle.Top 인터락: 필터바를 상단에 고정하고 리스트뷰를 Fill 영역으로 배치
            _pnlListFilter.SendToBack();
            _lvStocks.BringToFront();

            // 우측: 선택 종목 AI 상세 진단 카드 (440px 와이드 레이아웃)
            _pnlDetail = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(24, 28, 38),
                Padding = new Padding(12)
            };

            // 1. 종목명 및 현재가 타이틀
            _lblDetailTitle = new Label
            {
                Text = "선택된 종목이 없습니다",
                UseMnemonic = false,
                Font = new Font("Malgun Gothic", 10.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(140, 200, 255),
                Dock = DockStyle.Top,
                Height = 28,
                AutoEllipsis = true
            };

            // 2. AI 참모 최종 결론 바 (0.1초 직관 배지 + 행동 지침 — 3줄 이상 시에도 잘림 방지 64px 확보)
            _lblFinalVerdict = new Label
            {
                Text = "[ AI 참모 최종 결론 : 좌측 목록에서 종목을 선택하세요 ]\n종목을 선택하시면 단일화된 최종 행동 결론이 표시됩니다.",
                UseMnemonic = false,
                Font = new Font("Malgun Gothic", 8.8f, FontStyle.Bold),
                ForeColor = Color.FromArgb(255, 220, 90),
                BackColor = Color.FromArgb(36, 32, 20),
                BorderStyle = BorderStyle.FixedSingle,
                Dock = DockStyle.Top,
                Height = 64,
                Padding = new Padding(8, 4, 8, 4),
                TextAlign = ContentAlignment.MiddleLeft
            };

            // 3. 핵심 가격 타점 바 (목표가 / 손절가 / 인터락 매수가 단일 표시)
            _lblDetailPriceTargets = new Label
            {
                Text = "• 목표가: - 원   |   손절가: - 원\n• 매수가: 1차 - 원   |   2차(추매): - 원",
                Font = new Font("Malgun Gothic", 9.2f, FontStyle.Bold),
                ForeColor = Color.FromArgb(220, 240, 255),
                BackColor = Color.FromArgb(18, 26, 38),
                BorderStyle = BorderStyle.FixedSingle,
                Dock = DockStyle.Top,
                Height = 82,
                Padding = new Padding(8, 4, 8, 4),
                TextAlign = ContentAlignment.MiddleLeft
            };

            // 4. 일봉 캔들 & AI 타점 미니 차트 (60일/20일 기간 토글 인라인 뷰어)
            _miniChart = new MiniCandleChartControl
            {
                Dock = DockStyle.Top,
                Height = 156
            };

            // 5. 진단 스펙 & 수급 지뢰 요약 바 (권고 액션 중복 제거 후 2줄 압축)
            _lblDetailSummary = new Label
            {
                Text = "• 종합 점수: -점 / 10점\n• 수급: -   |   지뢰: -",
                Font = new Font("Malgun Gothic", 8.8f),
                ForeColor = Color.FromArgb(190, 210, 235),
                Dock = DockStyle.Top,
                Height = 44,
                Padding = new Padding(2, 4, 2, 2)
            };

            var lblReasonTitle = new Label
            {
                Text = "[AI 참모 심층 진단 사유 및 대응 논리]",
                Font = new Font("Malgun Gothic", 9.2f, FontStyle.Bold),
                ForeColor = Color.FromArgb(100, 215, 255),
                Dock = DockStyle.Top,
                Height = 26,
                Padding = new Padding(0, 4, 0, 0)
            };

            _rtbDetailReason = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BackColor = Color.FromArgb(14, 18, 26),
                ForeColor = Color.FromArgb(235, 240, 252),
                Font = new Font("Malgun Gothic", 9.5f),
                BorderStyle = BorderStyle.FixedSingle,
                ScrollBars = RichTextBoxScrollBars.Vertical,
                DetectUrls = false
            };

            var pnlDetailBtns = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 42,
                Padding = new Padding(0, 4, 0, 0)
            };

            var pnlLeftBtns = new FlowLayoutPanel
            {
                Dock = DockStyle.Left,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0)
            };

            _btnOption = CreateNeonButton("Option", Color.FromArgb(20, 32, 46), Color.FromArgb(0, 216, 255), Color.FromArgb(200, 240, 255), 84);
            _btnOption.Font = new Font("Malgun Gothic", 9f, FontStyle.Bold);
            _btnOption.Margin = new Padding(0, 2, 6, 2);
            _btnOption.Cursor = Cursors.Hand;
            _btnOption.Click += (s, e) => ShowOptionDialog();

            var ttOpt = new ToolTip();
            ttOpt.SetToolTip(_btnOption, "시세·AI 진단 자동 동기화 주기 설정 및 점수 산출 가이드 열기");

            _btnAlertHistory = CreateNeonButton("알림 기록", Color.FromArgb(20, 28, 40), Color.FromArgb(60, 85, 120), Color.FromArgb(170, 195, 230), 100);
            _btnAlertHistory.Font = new Font("Malgun Gothic", 9f, FontStyle.Bold);
            _btnAlertHistory.Margin = new Padding(0, 2, 6, 2); // Option 및 우측 버튼과 동일한 Top/Bottom 마진 2px로 수평 완벽 정렬
            _btnAlertHistory.Padding = new Padding(0, 1, 0, 0); // 텍스트 상하 수직 정렬 최적화
            _btnAlertHistory.Cursor = Cursors.Hand;
            _btnAlertHistory.Click += (s, e) => ShowAlertHistoryDialog();

            var ttHist = new ToolTip();
            ttHist.SetToolTip(_btnAlertHistory, "실시간 가격 도달(목표가/손절가/적정매수가) 토스트 알림 누적 기록 열기");

            pnlLeftBtns.Controls.Add(_btnOption);
            pnlLeftBtns.Controls.Add(_btnAlertHistory);

            var pnlRightBtns = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Margin = new Padding(0)
            };

            _btnDeleteItem = CreateNeonButton("[삭제]", Color.FromArgb(48, 18, 24), Color.FromArgb(255, 65, 85), Color.FromArgb(255, 220, 225), 80);
            _btnDeleteItem.Click += (s, e) => DeleteSelectedStock();

            _btnEditItem = CreateNeonButton("[수정]", Color.FromArgb(18, 36, 56), Color.FromArgb(64, 150, 255), Color.FromArgb(215, 235, 255), 80);
            _btnEditItem.Click += (s, e) => EditSelectedStock();

            pnlRightBtns.Controls.Add(_btnDeleteItem);
            pnlRightBtns.Controls.Add(_btnEditItem);

            pnlDetailBtns.Controls.Add(pnlLeftBtns);
            pnlDetailBtns.Controls.Add(pnlRightBtns);

            // 도킹 역순: 마지막에 맨 위 컨트롤이 오도록 추가 (Fill -> Top 5 -> Top 4 -> Top 3 -> Top 2 -> Top 1 -> Bottom)
            _pnlDetail.Controls.Add(_rtbDetailReason);
            _pnlDetail.Controls.Add(lblReasonTitle);
            _pnlDetail.Controls.Add(_lblDetailSummary);
            _pnlDetail.Controls.Add(_miniChart);
            _pnlDetail.Controls.Add(_lblDetailPriceTargets);
            _pnlDetail.Controls.Add(_lblFinalVerdict);
            _pnlDetail.Controls.Add(_lblDetailTitle);
            _pnlDetail.Controls.Add(pnlDetailBtns);

            _splitMain.Panel2.Controls.Add(_pnlDetail);

            // 메인 컨트롤 배치 (도킹 역순)
            this.Controls.Add(_splitMain);
            this.Controls.Add(_pnlFooter);
            this.Controls.Add(_pnlHeader);

            this.ResumeLayout(false);
        }

        private void InitializeBulkManageDropDown()
        {
            const string defaultDesc = "원하는 일괄 작업에 마우스를 올리면 상세 설명이 표시됩니다.";
            const string buyAddDesc = "전체 주도주 중 매수추천 종목을 일괄 등록합니다.";
            const string excludeDesc = "내 종목 리스트에서 매수금지 종목을 일괄 제외합니다.";

            var pnlPopup = new Panel
            {
                Size = new Size(420, 146),
                BackColor = Color.FromArgb(18, 24, 36),
                Padding = new Padding(1)
            };
            pnlPopup.Paint += (s, e) =>
            {
                ControlPaint.DrawBorder(e.Graphics, pnlPopup.ClientRectangle, Color.FromArgb(65, 115, 175), ButtonBorderStyle.Solid);
            };

            // 상단 호버 설명 바 (고DPI 환경에서도 텍스트 잘림 0% 여유 폭 확보)
            var lblDesc = new Label
            {
                Text = defaultDesc,
                Location = new Point(12, 10),
                Size = new Size(396, 30),
                BackColor = Color.FromArgb(26, 34, 50),
                ForeColor = Color.FromArgb(175, 200, 230),
                Font = new Font("Malgun Gothic", 8.5f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleCenter
            };
            lblDesc.Paint += (s, e) =>
            {
                ControlPaint.DrawBorder(e.Graphics, lblDesc.ClientRectangle, Color.FromArgb(48, 66, 94), ButtonBorderStyle.Solid);
            };

            // 좌측: 매수추천 등록 버튼
            var btnBuyAdd = new Button
            {
                Text = "🟢 매수추천 등록",
                Location = new Point(12, 48),
                Size = new Size(192, 36),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(16, 48, 36),
                ForeColor = Color.FromArgb(60, 235, 155),
                Font = new Font("Malgun Gothic", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnBuyAdd.FlatAppearance.BorderColor = Color.FromArgb(0, 165, 105);
            btnBuyAdd.FlatAppearance.MouseOverBackColor = Color.FromArgb(22, 66, 48);

            // 우측: 매수금지 제외 버튼
            var btnExclude = new Button
            {
                Text = "🚫 매수금지 제외",
                Location = new Point(216, 48),
                Size = new Size(192, 36),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(52, 22, 28),
                ForeColor = Color.FromArgb(255, 130, 145),
                Font = new Font("Malgun Gothic", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnExclude.FlatAppearance.BorderColor = Color.FromArgb(170, 60, 75);
            btnExclude.FlatAppearance.MouseOverBackColor = Color.FromArgb(72, 30, 38);

            // 좌측 매수추천 등록 하단 옵션 체크 (주도주 레이더 옵션과 실시간 1:1 연동)
            bool isSyncingOptions = false;

            var chkIncludeEtf = new CheckBox
            {
                Text = "ETF/ETN 포함",
                Location = new Point(14, 92),
                AutoSize = true,
                ForeColor = Color.FromArgb(195, 215, 240),
                Font = new Font("Malgun Gothic", 8.5f),
                Checked = !MarketLeaderRadarDialog.SavedExcludeEtf,
                Cursor = Cursors.Hand
            };

            var chkMaxPrice = new CheckBox
            {
                Text = "",
                Location = new Point(14, 117),
                AutoSize = true,
                Checked = MarketLeaderRadarDialog.SavedUseMaxPrice,
                Cursor = Cursors.Hand
            };

            var txtMaxPriceMan = new TextBox
            {
                Text = MarketLeaderRadarDialog.SavedMaxPriceManText,
                Location = new Point(32, 114),
                Size = new Size(46, 22),
                TextAlign = HorizontalAlignment.Right,
                BackColor = Color.FromArgb(26, 34, 50),
                ForeColor = Color.FromArgb(0, 230, 255),
                Font = new Font("Malgun Gothic", 8.8f, FontStyle.Bold),
                BorderStyle = BorderStyle.FixedSingle,
                MaxLength = 4
            };
            txtMaxPriceMan.KeyPress += (s, e) =>
            {
                if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar))
                {
                    e.Handled = true;
                }
            };

            Func<string> formatBulkPriceUnit = () =>
            {
                if (_activeMarket != MarketRegion.US) return "만원 이하";
                if (decimal.TryParse(txtMaxPriceMan.Text.Trim(), out decimal usd) && usd > 0m)
                    return $"$ 이하 ({MarketFormatHelper.FormatKrwApprox(usd)})";
                return "$ 이하";
            };

            var lblMaxPriceUnit = new Label
            {
                Text = formatBulkPriceUnit(),
                Location = new Point(82, 116),
                AutoSize = true,
                ForeColor = Color.FromArgb(195, 215, 240),
                Font = new Font("Malgun Gothic", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            lblMaxPriceUnit.Click += (s, e) => chkMaxPrice.Checked = !chkMaxPrice.Checked;

            chkIncludeEtf.CheckedChanged += (s, e) =>
            {
                if (isSyncingOptions) return;
                MarketLeaderRadarDialog.SavedExcludeEtf = !chkIncludeEtf.Checked;
            };
            chkMaxPrice.CheckedChanged += (s, e) =>
            {
                if (isSyncingOptions) return;
                MarketLeaderRadarDialog.SavedUseMaxPrice = chkMaxPrice.Checked;
            };
            txtMaxPriceMan.TextChanged += (s, e) =>
            {
                if (isSyncingOptions) return;
                string val = txtMaxPriceMan.Text.Trim();
                MarketLeaderRadarDialog.SavedMaxPriceManText = val;
                lblMaxPriceUnit.Text = formatBulkPriceUnit();
                if (!string.IsNullOrEmpty(val) && !chkMaxPrice.Checked)
                {
                    chkMaxPrice.Checked = true;
                }
            };

            // 우측 매수금지 제외 하단 보호 안내
            var lblExcludeHint = new Label
            {
                Text = "• 보유 종목(1주 이상)은\n  절대 제외되지 않습니다.",
                Location = new Point(218, 95),
                Size = new Size(190, 40),
                ForeColor = Color.FromArgb(135, 155, 185),
                Font = new Font("Malgun Gothic", 8.2f)
            };

            // 호버 시 상단 설명 실시간 전환
            Action showBuyDesc = () =>
            {
                lblDesc.Text = buyAddDesc;
                lblDesc.ForeColor = Color.FromArgb(75, 240, 165);
            };
            Action showExcludeDesc = () =>
            {
                lblDesc.Text = excludeDesc;
                lblDesc.ForeColor = Color.FromArgb(255, 145, 155);
            };
            Action resetDesc = () =>
            {
                lblDesc.Text = defaultDesc;
                lblDesc.ForeColor = Color.FromArgb(175, 200, 230);
            };

            btnBuyAdd.MouseEnter += (s, e) => showBuyDesc();
            btnBuyAdd.MouseLeave += (s, e) => resetDesc();
            chkIncludeEtf.MouseEnter += (s, e) => showBuyDesc();
            chkMaxPrice.MouseEnter += (s, e) => showBuyDesc();
            txtMaxPriceMan.MouseEnter += (s, e) => showBuyDesc();
            lblMaxPriceUnit.MouseEnter += (s, e) => showBuyDesc();

            btnExclude.MouseEnter += (s, e) => showExcludeDesc();
            btnExclude.MouseLeave += (s, e) => resetDesc();
            lblExcludeHint.MouseEnter += (s, e) => showExcludeDesc();

            pnlPopup.Controls.Add(lblDesc);
            pnlPopup.Controls.Add(btnBuyAdd);
            pnlPopup.Controls.Add(btnExclude);
            pnlPopup.Controls.Add(chkIncludeEtf);
            pnlPopup.Controls.Add(chkMaxPrice);
            pnlPopup.Controls.Add(txtMaxPriceMan);
            pnlPopup.Controls.Add(lblMaxPriceUnit);
            pnlPopup.Controls.Add(lblExcludeHint);

            var host = new ToolStripControlHost(pnlPopup)
            {
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                AutoSize = false,
                Size = pnlPopup.Size
            };

            DateTime lastClosedUtc = DateTime.MinValue;

            _bulkManageDropDown = new ToolStripDropDown
            {
                Padding = Padding.Empty,
                Margin = Padding.Empty,
                AutoClose = true,
                BackColor = Color.FromArgb(18, 24, 36)
            };
            _bulkManageDropDown.Items.Add(host);
            _bulkManageDropDown.Closed += (s, e) =>
            {
                lastClosedUtc = DateTime.UtcNow;
                PersistRadarFilterOptions();
            };

            btnBuyAdd.Click += async (s, e) =>
            {
                _bulkManageDropDown.Close();
                await BulkAddRecommendedLeadersAsync();
            };

            btnExclude.Click += (s, e) =>
            {
                _bulkManageDropDown.Close();
                CleanDoNotBuyWatchlistStocks();
            };

            _btnBulkManage.Click += (s, e) =>
            {
                // 일괄관리 버튼 클릭 시 미등록 매수추천 점멸 알림 즉시 해제 (1회 알림)
                AcknowledgeBulkManageBlink();

                // 열린 상태에서 버튼 재클릭 시 AutoClose 직후 다시 열리는 현상 방지 (정확한 열기/닫기 토글)
                if (_bulkManageDropDown.Visible)
                {
                    _bulkManageDropDown.Close();
                    return;
                }
                if ((DateTime.UtcNow - lastClosedUtc).TotalMilliseconds < 250)
                {
                    return;
                }

                isSyncingOptions = true;
                try
                {
                    chkIncludeEtf.Checked = !MarketLeaderRadarDialog.SavedExcludeEtf;
                    chkMaxPrice.Checked = MarketLeaderRadarDialog.SavedUseMaxPrice;
                    txtMaxPriceMan.Text = MarketLeaderRadarDialog.SavedMaxPriceManText;
                    lblMaxPriceUnit.Text = formatBulkPriceUnit();
                    resetDesc();
                }
                finally
                {
                    isSyncingOptions = false;
                }
                _bulkManageDropDown.Show(_btnBulkManage, new Point(0, _btnBulkManage.Height + 2));
            };
        }

        private void AutoFitLastColumn()
        {
            if (_lvStocks == null || _lvStocks.Columns.Count < 13) return;
            try
            {
                // 화면 표시 순서상 가장 마지막(DisplayIndex가 가장 큰) 컬럼을 찾아서 남은 폭을 채워줌
                ColumnHeader displayLastCol = null;
                int maxDisplayIdx = -1;
                foreach (ColumnHeader col in _lvStocks.Columns)
                {
                    if (col.DisplayIndex > maxDisplayIdx)
                    {
                        maxDisplayIdx = col.DisplayIndex;
                        displayLastCol = col;
                    }
                }

                if (displayLastCol == null) return;

                int otherColsWidth = 0;
                foreach (ColumnHeader col in _lvStocks.Columns)
                {
                    if (col != displayLastCol)
                    {
                        otherColsWidth += col.Width;
                    }
                }

                int remain = _lvStocks.ClientSize.Width - otherColsWidth - 4;
                displayLastCol.Width = Math.Max(120, remain);
            }
            catch { }
        }

        private Button CreateNeonButton(string text, Color bg, Color borderColor, Color foreColor, int width = 0)
        {
            var btn = new Button
            {
                Text = text,
                BackColor = bg,
                ForeColor = foreColor,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Malgun Gothic", 9.0f, FontStyle.Bold),
                Width = width,
                Height = 34,
                Margin = new Padding(2),
                Padding = new Padding(0),
                TextAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = borderColor;

            int hr = Math.Min(255, bg.R + 25);
            int hg = Math.Min(255, bg.G + 25);
            int hb = Math.Min(255, bg.B + 25);
            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(hr, hg, hb);
            btn.FlatAppearance.MouseDownBackColor = Color.FromArgb(Math.Max(0, bg.R - 10), Math.Max(0, bg.G - 10), Math.Max(0, bg.B - 10));

            return btn;
        }

        private Button CreateFilterTabButton(string text, StockFilterMode mode)
        {
            var btn = new Button
            {
                Text = text,
                Tag = mode,
                Font = new Font("Malgun Gothic", 8.4f, FontStyle.Bold),
                AutoSize = true,
                MinimumSize = new Size(76, 26),
                Height = 26,
                Padding = new Padding(6, 0, 6, 0),
                FlatStyle = FlatStyle.Flat,
                BackColor = (mode == _filterMode) ? Color.FromArgb(18, 52, 74) : Color.FromArgb(24, 28, 38),
                ForeColor = (mode == _filterMode) ? Color.FromArgb(0, 216, 255) : Color.FromArgb(140, 160, 185),
                Margin = new Padding(2, 0, 3, 0),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = (mode == _filterMode) ? Color.FromArgb(0, 216, 255) : Color.FromArgb(42, 54, 72);
            btn.Click += (s, e) =>
            {
                SetFilterMode(mode);
            };
            return btn;
        }

        #endregion
    }
}

