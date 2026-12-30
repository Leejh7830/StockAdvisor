using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;
using GateHelper.StockAdvisor.Security;
using GateHelper.StockAdvisor.Services;
using GateHelper.StockAdvisor.Toss;
using Newtonsoft.Json;

namespace GateHelper.StockAdvisor
{
    public partial class StockAdvisorControl : UserControl
    {
        private PortfolioData _portfolio = new PortfolioData();
        private MarketRegion _activeMarket = MarketRegion.KR;
        private bool _enableMarketNews = true;
        private bool _enableEarningsRadar = false;
        private bool _enableMoneyFlowLeader = false;
        private bool _enableKrAlerts = true;
        private bool _enableUsAlerts = true;
        private static readonly string SaveFilePathKr = Path.Combine(Util.MetaFolder, "stock_portfolio.dat");
        private static readonly string SaveFilePathUs = Path.Combine(Util.MetaFolder, "stock_portfolio_us.dat");
        private string CurrentSaveFilePath => _activeMarket == MarketRegion.US ? SaveFilePathUs : SaveFilePathKr;
        private static readonly string AlertHistoryFilePathKr = Path.Combine(Util.MetaFolder, "stock_alert_history.json");
        private static readonly string AlertHistoryFilePathUs = Path.Combine(Util.MetaFolder, "stock_alert_history_us.json");
        private string CurrentAlertHistoryFilePath => _activeMarket == MarketRegion.US ? AlertHistoryFilePathUs : AlertHistoryFilePathKr;

        // UI 컨트롤 요소
        private Panel _pnlHeader;
        private Label _lblHeaderTitle;
        private Button _btnMarketKr;
        private Button _btnMarketUs;
        private Label _lblTrafficLight;
        private Label _lblMarketThermometer;
        private MarketTemperatureResult _marketTemperature;
        private Button _btnDiagnose;
        private Button _btnLeaderRadar; // 📡 주도주 AI 매수 레이더
        private Button _btnEvaluateStock;
        private Button _btnRefreshPrice;
        private Button _btnOption;
        private Button _btnAlertHistory; // 실시간 가격 도달 알림 기록 열기
        private static readonly List<StockAlertLogItem> _alertHistory = new List<StockAlertLogItem>();
        private ToolStripMenuItem _mnuEarningsRadar; // 실적 발표 D-Day 레이더 (부가 도구 메뉴)
        private ToolStripMenuItem _mnuMoneyFlow;     // 자금 흐름 & 섹터·테마 대장주 (부가 도구 메뉴)
        private ToolStripMenuItem _mnuThemeRoot;     // UI 테마 변경 서브메뉴 (부가 도구 메뉴)

        private Timer _autoSyncTimer;
        private DateTime _lastAutoPriceSyncTime = DateTime.MinValue;
        private bool _hasTriggeredMarketOpenSync = false; // 9시 장 개장 즉시 시세 동기화 가드 플래그

        private SplitContainer _splitMain;
        private Panel _pnlListFilter;
        private Button _btnFilterAll;
        private Button _btnFilterHolding;
        private Button _btnFilterWatchlist;
        private Button _btnFilterBuyOnly;
        private Button _btnFilterReservedBuy;
        private Button _btnFilterUnsetOnly;
        private Button _btnFilterPlungeOnly;
        private Button _btnBulkManage;
        private ToolStripDropDown _bulkManageDropDown;
        private bool _isBulkAddingLeaders = false;
        private Timer _bulkManageBlinkTimer;
        private bool _bulkBlinkToggleState = false;
        private bool _isRefreshingBulkBlink = false;
        private string _lastUnownedBuySignature = string.Empty;
        private string _acknowledgedUnownedBuySignature = string.Empty;
        private Label _lblFilterSummary;
        private StockFilterMode _filterMode = StockFilterMode.All;
        private ListView _lvStocks;
        private Panel _pnlDetail;

        // 상세 패널 요소 (슬림 4단 구조)
        private Label _lblDetailTitle;
        private Label _lblFinalVerdict;          // AI 참모 최종 결론 바 (0.1초 직관 배지)
        private Label _lblDetailPriceTargets;
        private MiniCandleChartControl _miniChart; // 20일 일봉 & AI 타점 미니 차트
        private Label _lblDetailSummary;
        private RichTextBox _rtbDetailReason;
        private Button _btnEditItem;
        private Button _btnDeleteItem;

        // 제로 리소스 폰트 및 브러시 캐시 (루프 및 Paint 내 new 방지, GC 0B)
        internal static readonly Font SubItemBoldFont = new Font("Segoe UI", 9.2f, FontStyle.Bold);
        internal static readonly Font DiagnoseTitleFont = new Font("Malgun Gothic", 8.2f, FontStyle.Bold);
        internal static readonly Font DiagnoseDefaultFont = new Font("Malgun Gothic", 8.5f, FontStyle.Bold);
        internal static readonly Font DiagnoseSubFont = new Font("Segoe UI", 7.2f, FontStyle.Regular);
        internal static readonly Font RtbDividerFont = new Font("Segoe UI", 8.5f);
        internal static readonly Font RtbHeaderBoldFont = new Font("Malgun Gothic", 9.2f, FontStyle.Bold);
        internal static readonly Font RtbSectionFont = new Font("Malgun Gothic", 10.3f, FontStyle.Bold);
        internal static readonly Font RtbBodyFont = new Font("Malgun Gothic", 9.3f);
        internal static readonly Font RtbSubFont = new Font("Malgun Gothic", 8.8f);
        internal static readonly Font RtbSubBoldFont = new Font("Malgun Gothic", 8.8f, FontStyle.Bold);
        internal static readonly Pen HeaderBorderPen = new Pen(Color.FromArgb(42, 50, 70));
        internal static readonly SolidBrush BrushCyanBright = new SolidBrush(Color.FromArgb(0, 245, 255));
        internal static readonly SolidBrush BrushCyanSub = new SolidBrush(Color.FromArgb(160, 235, 255));
        internal static readonly SolidBrush BrushMutedTitle = new SolidBrush(Color.FromArgb(140, 160, 185));
        internal static readonly SolidBrush BrushGoldTitle = new SolidBrush(Color.FromArgb(255, 235, 160));
        internal static readonly SolidBrush BrushGoldSub = new SolidBrush(Color.FromArgb(255, 210, 110));
        internal static readonly StringFormat CenterStringFormat = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };

        private DateTime? _lastDiagnoseSuccessTime = null;
        private string _diagnoseCustomStatus = null;
        private DateTime? _lastPriceRefreshSuccessTime = null;
        private string _priceRefreshCustomStatus = null;

        // 하단 상태바
        private Panel _pnlFooter;
        private Label _lblAccountSummary;
        private Label _lblLastUpdated;
        private Timer _telegramPollTimer;

        // 비동기 작업 및 UI 이벤트 플래그
        private bool _isAiDiagnosing = false;
        private bool _isRefreshingPrice = false;
        private bool _isPortfolioLoadFailed = false; // [Muse CG-2] 손상/복호화 실패 시 덮어쓰기 차단 가드
        private bool _isAlertHistoryLoadFailed = false; // [Muse CH] 알림 기록 손상 시 덮어쓰기 차단 가드
        private int _marketSwitchGeneration = 0;     // [Muse CG-4] 시장 전환 교차 오염 차단 세대 토큰
        private readonly HashSet<string> _alertedRadarCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // 주도주 레이더 중복 토스트 알림 방지 캐시

        // 리스트뷰 컬럼 정렬 상태 (12: 최종 액션 우선)
        private int _sortColumn = 12;
        private SortOrder _sortOrder = SortOrder.Descending;
        private static readonly string[] OriginalColumnNames = new[]
        {
            "종목명 (자동청산)", "현재가", "전일대비", "평단", "보유", "손익금(원)", "수익률", "종합점수",
            "수급(외인·기관)", "지뢰검증", "14일 RSI", "5일 거래량", "최종 액션", "매입금액(원)"
        };
        private static readonly string[] OriginalColumnNamesUs = new[]
        {
            "종목명 (앱주문체크)", "현재가($)", "전일대비", "평단($)", "보유", "손익금($)", "수익률", "종합점수",
            "월가/수급", "지뢰검증", "14일 RSI", "5일 거래량", "최종 액션", "매입금액($)"
        };
        private GlobalMarketSnapshot _macroSnapshot;

        public StockAdvisorControl() : this(MarketRegion.KR)
        {
        }

        public StockAdvisorControl(MarketRegion initialMarket)
        {
            _activeMarket = initialMarket;
            MarketFormatHelper.ActiveMarket = initialMarket;
            InitializeComponent();
            BuildUiLayout();
            ApplyThemeSpec(StockThemeManager.GetCurrentSpec());
            StockThemeManager.ThemeChanged += ApplyThemeSpec;
            UpdateMarketToggleStyles();
            var initOpts = Util_Option.LoadUserOptions();
            _enableMarketNews = initOpts.EnableMarketNews;
            _enableEarningsRadar = initOpts.EnableEarningsRadar;
            _enableMoneyFlowLeader = initOpts.EnableMoneyFlowLeader;
            _enableKrAlerts = initOpts.EnableKrAlerts;
            _enableUsAlerts = initOpts.EnableUsAlerts;
            LoadPortfolio();
            LoadAlertHistory();
            // [Muse CP / CQ-2] 성적표 4종 _meta 자동 이동을 실앱 진입점에서 명시적(opt-in) 1회 수행 (실패 시 기존 경로 유지 + 상태바 경고 표시)
            RecommendationLogService.RunOneTimeLegacyMigration();
            if (!string.IsNullOrWhiteSpace(RecommendationLogService.LastMigrationWarning) && _lblLastUpdated != null && !_lblLastUpdated.IsDisposed)
            {
                _lblLastUpdated.Text = RecommendationLogService.LastMigrationWarning;
                _lblLastUpdated.ForeColor = Color.FromArgb(255, 165, 95);
            }
            UpdateAuxiliaryFeatureToggleStyles();
            UpdateUi();
            UpdateAlertHistoryButtonText();

            SetupAutoSyncTimers();
            SetupTelegramPollTimer();
            _ = RefreshMarketThermometerAsync();
            if (_enableEarningsRadar)
            {
                _ = RefreshEarningsScheduleAsync();
            }

            StockToastNotification.AlertLogged += OnAlertLogged;
            MobilePushAlertService.TelegramSendFailed += OnTelegramSendFailed;

            this.VisibleChanged += (s, e) =>
            {
                if (!this.Visible)
                {
                    // 실시간 가격 도달 감시, 레이더 자동 알림, 텔레그램 모바일 푸시, 또는 시세감지 자동 정리가 활성화되어 있으면 백그라운드 타이머 유지
                    if (_portfolio == null || (!_portfolio.EnablePriceTouchAlert && !_portfolio.EnableLeaderRadarAutoAlert && !_portfolio.EnableMobilePushAlert && !_portfolio.EnableAutoWatchlistReconcile))
                    {
                        _autoSyncTimer?.Stop();
                    }
                }
                else
                {
                    SetupAutoSyncTimers();
                    _ = RefreshMarketThermometerAsync();
                    if (_enableEarningsRadar)
                    {
                        _ = RefreshEarningsScheduleAsync();
                    }
                    _ = RefreshPricesAsync();
                    UpdateUi(); // 백그라운드에서 갱신된 시세/상태 동기화
                    UpdateAlertHistoryButtonText();
                }
            };
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            AdjustSplitter();
        }

        private void AdjustSplitter()
        {
            if (_splitMain == null || this.Width < 600) return;
            try
            {
                // 화면 전체 너비에 따른 최적 반응형 분할:
                // 넓은 화면(FHD 1920px 등 최대화)에서는 우측 리포트 패널에 36% (최대 720px)를 할당하여 줄바꿈 최소화 및 시원한 가독성 확보
                // 좁은 화면에서도 최소 460px를 보장
                int rightWidth = (int)(this.Width * 0.36);
                rightWidth = Math.Max(460, Math.Min(720, rightWidth));
                int targetDist = this.Width - rightWidth;

                if (targetDist >= 500 && targetDist < this.Width - 200)
                {
                    _splitMain.SplitterDistance = targetDist;
                }
            }
            catch { }
        }

        public void OnTabVisibilityChanged(bool isVisible)
        {
            if (isVisible)
            {
                // 탭 진입 시에는 가벼운 정량 시세 새로고침만 수행 (AI 자동 진단 없음 — 수동 클릭 전용)
                _ = RefreshPricesAsync();
            }
        }

        #region Business Logic & Data Binding

        /// <summary>
        /// [백그라운드·텔레그램 자동 시장 전환]
        /// 옵션이 켜져 있을 때 현재 정규장이 개장 중인 시장(KR 또는 US)과 활성 탭이 다르면 자동으로 전환합니다.
        /// (KR 09:00~15:30 KST / US 09:30~16:00 ET — 두 시장은 겹치지 않음)
        /// </summary>
        private bool TryAutoSwitchToOpenMarket()
        {
            if (_portfolio == null || !_portfolio.EnableAutoMarketSwitchForAlerts) return false;
            if (_isAiDiagnosing || _isRefreshingPrice) return false;
            if (DateTime.UtcNow < _telegramManualMarketOverrideUntilUtc) return false;

            MarketRegion? openMarket = null;
            if (StockVerdictHelper.IsKrxRegularMarketHours())
            {
                openMarket = MarketRegion.KR;
            }
            else if (StockVerdictHelper.IsUsRegularMarketHours())
            {
                openMarket = MarketRegion.US;
            }

            if (!openMarket.HasValue || openMarket.Value == _activeMarket) return false;

            SwitchMarket(openMarket.Value);
            // 반대 시장 파일의 이전 옵션값으로 자동 전환이 꺼지지 않도록 옵션 상태 유지
            if (_portfolio != null && !_portfolio.EnableAutoMarketSwitchForAlerts)
            {
                _portfolio.EnableAutoMarketSwitchForAlerts = true;
                SavePortfolio();
            }
            return true;
        }

        private void OnTelegramSendFailed(string errorMessage)
        {
            if (this.IsDisposed || !this.IsHandleCreated) return;
            try
            {
                this.BeginInvoke(new Action(() =>
                {
                    if (this.IsDisposed || _lblLastUpdated == null || _lblLastUpdated.IsDisposed) return;
                    string shortErr = string.IsNullOrWhiteSpace(errorMessage) ? "통신 오류" : errorMessage.Trim();
                    if (shortErr.Length > 48) shortErr = shortErr.Substring(0, 48) + "...";
                    _lblLastUpdated.Text = $"⚠️ 텔레그램 발송 실패 ({DateTime.Now:HH:mm:ss}): {shortErr}";
                    _lblLastUpdated.ForeColor = Color.FromArgb(255, 165, 95);
                }));
            }
            catch { }
        }

        private void SwitchMarket(MarketRegion targetMarket)
        {
            if (_activeMarket == targetMarket) return;

            // [Muse CG-4] 시세 갱신 또는 AI 진단 진행 중에는 시장 전환을 차단하여 반대 시장 파일 교차 오염 원천 방지
            if (_isRefreshingPrice || _isAiDiagnosing)
            {
                if (_lblLastUpdated != null && !_lblLastUpdated.IsDisposed)
                {
                    _lblLastUpdated.Text = "⚠️ 시세 갱신 또는 AI 진단 진행 중에는 시장을 전환할 수 없습니다. 완료 후 다시 시도하세요.";
                    _lblLastUpdated.ForeColor = Color.FromArgb(255, 195, 95);
                }
                return;
            }

            SavePortfolio();
            _marketSwitchGeneration++;
            _activeMarket = targetMarket;
            MarketFormatHelper.ActiveMarket = targetMarket;
            _isPortfolioLoadFailed = false;
            _lastPriceRefreshSuccessTime = null;
            _lastDiagnoseSuccessTime = null;
            _lastAutoPriceSyncTime = DateTime.Now;
            _lastUnownedBuySignature = string.Empty;
            _acknowledgedUnownedBuySignature = string.Empty;
            _marketTemperature = null;
            _filterMode = StockFilterMode.All;

            LoadPortfolio();
            LoadAlertHistory();
            SetupAutoSyncTimers();
            SetupTelegramPollTimer();
            UpdateMarketToggleStyles();
            UpdateUi();
            UpdateAlertHistoryButtonText();
            _ = RefreshMarketThermometerAsync();
            _ = RefreshPricesAsync();
        }

        private void UpdateMarketToggleStyles()
        {
            if (_btnMarketKr == null || _btnMarketUs == null) return;
            bool isKr = _activeMarket == MarketRegion.KR;

            _btnMarketKr.BackColor = isKr ? Color.FromArgb(14, 62, 86) : Color.FromArgb(26, 32, 44);
            _btnMarketKr.ForeColor = isKr ? Color.FromArgb(0, 235, 255) : Color.FromArgb(135, 155, 180);
            _btnMarketKr.FlatAppearance.BorderColor = isKr ? Color.FromArgb(0, 220, 255) : Color.FromArgb(52, 64, 84);

            _btnMarketUs.BackColor = !isKr ? Color.FromArgb(24, 54, 96) : Color.FromArgb(26, 32, 44);
            _btnMarketUs.ForeColor = !isKr ? Color.FromArgb(120, 200, 255) : Color.FromArgb(135, 155, 180);
            _btnMarketUs.FlatAppearance.BorderColor = !isKr ? Color.FromArgb(80, 175, 255) : Color.FromArgb(52, 64, 84);
        }

        private void LoadPortfolio()
        {
            _isPortfolioLoadFailed = false;
            try
            {
                bool loaded = DpapiHelper.TryLoadEncryptedFile(CurrentSaveFilePath, out string json, out bool fileExists, out string loadErr);
                if (!loaded && fileExists)
                {
                    // [Muse CG-2] 기존 포트폴리오 파일이 존재하나 복호화/읽기 실패 -> 절대 기본 예시로 덮어쓰지 않고 보호 잠금 + 경고 표시
                    _isPortfolioLoadFailed = true;
                    _portfolio = new PortfolioData { Market = _activeMarket };
                    if (_lblLastUpdated != null && !_lblLastUpdated.IsDisposed)
                    {
                        _lblLastUpdated.Text = "⚠️ 포트폴리오 파일 복호화/읽기 실패 — 원본 보호를 위해 자동 저장이 일시 중단되었습니다.";
                        _lblLastUpdated.ForeColor = Color.FromArgb(255, 110, 110);
                    }
                    LogManager.LogException(new IOException($"포트폴리오 파일 복호화 실패({CurrentSaveFilePath}): {loadErr}"), LogManager.Level.Warning, "StockAdvisorControl.LoadPortfolio");
                    return;
                }

                if (!string.IsNullOrWhiteSpace(json))
                {
                    var deserialized = JsonConvert.DeserializeObject<PortfolioData>(json);
                    if (deserialized == null)
                    {
                        throw new JsonException("포트폴리오 JSON 역직렬화 결과가 null입니다.");
                    }
                    _portfolio = deserialized;
                    _portfolio.Market = _activeMarket;
                    foreach (var itm in _portfolio.Items)
                    {
                        itm.MajorSupplyBadge = TextCleanHelper.StripEmoji(itm.MajorSupplyBadge);
                        itm.LandmineBadge = TextCleanHelper.StripEmoji(itm.LandmineBadge);
                        itm.TimingBadge = TextCleanHelper.StripEmoji(itm.TimingBadge);
                        itm.EntryTimingBadge = TextCleanHelper.StripEmoji(itm.EntryTimingBadge);
                        itm.ExitTimingBadge = TextCleanHelper.StripEmoji(itm.ExitTimingBadge);
                        itm.QuantBadge = TextCleanHelper.StripEmoji(itm.QuantBadge);
                        // 구버전 호환: 관심종목에 IsBrokerOrderSet으로 저장됐던 예약매수 체크를 IsReservedBuyOrderSet으로 자동 이관
                        if (itm.IsWatchlist && itm.IsBrokerOrderSet)
                        {
                            itm.IsReservedBuyOrderSet = true;
                            itm.IsBrokerOrderSet = false;
                        }
                        // [Muse AW] 실적발표 OFF 상태로 로드 시 디스크의 오래된 D-day가 향후 ON 전환 직후 노출되지 않도록 초기화
                        if (!_enableEarningsRadar)
                        {
                            itm.EarningsDaysRemaining = null;
                            itm.EarningsPeriodTitle = null;
                            itm.EarningsAnnouncementDate = null;
                        }
                        // [Muse CB] 포트폴리오 손절 쿨다운 기록 동기화 (전량 청산 후 재등록된 종목에도 적용)
                        if (_portfolio.StopLossCooldowns != null)
                        {
                            string normSl = BuyPriorityRankService.NormalizeCode(itm.StockCode);
                            if (_portfolio.StopLossCooldowns.TryGetValue(normSl, out var slRec) && slRec != null && !string.IsNullOrWhiteSpace(slRec.StopLossDate))
                            {
                                itm.LastStopLossDate = slRec.StopLossDate;
                                itm.LastStopLossPrice = slRec.StopLossPrice;
                            }
                        }
                    }
                    if (WatchlistAutoReconcileService.ResetExpiredReservedBuyOrders(_portfolio, _activeMarket) > 0)
                    {
                        SavePortfolio();
                    }
                }
                else
                {
                    _portfolio = new PortfolioData { Market = _activeMarket };
                    if (_activeMarket == MarketRegion.US)
                    {
                        // 미국장 최초 전환 시 대표 관심 종목(0주) 시딩 — 실제 보유 금액 왜곡 0%
                        _portfolio.Items.Add(new StockHoldingItem
                        {
                            StockCode = "NVDA",
                            ReutersCode = "NVDA.O",
                            StockName = "엔비디아",
                            Quantity = 0,
                            BuyPrice = 0m,
                            Memo = "AI 반도체 글로벌 대장주 (미국장 관심종목)"
                        });
                        _portfolio.Items.Add(new StockHoldingItem
                        {
                            StockCode = "AAPL",
                            ReutersCode = "AAPL.O",
                            StockName = "애플",
                            Quantity = 0,
                            BuyPrice = 0m,
                            Memo = "빅테크 핵심 우량주 (미국장 관심종목)"
                        });
                        _portfolio.Items.Add(new StockHoldingItem
                        {
                            StockCode = "QQQ",
                            ReutersCode = "QQQ.O",
                            StockName = "Invesco QQQ Trust",
                            Quantity = 0,
                            BuyPrice = 0m,
                            IsLongTermEtf = true,
                            Memo = "나스닥 100 대표 지수 ETF (장기 적립 모드)"
                        });
                    }
                    else
                    {
                        // 최초 실행 시 기본 예시 종목 (삼성전자, SK하이닉스) 탑재
                        _portfolio.Items.Add(new StockHoldingItem
                        {
                            StockCode = "005930",
                            StockName = "삼성전자",
                            Quantity = 50,
                            BuyPrice = 75000,
                            Memo = "반도체 HBM 공급망 모멘텀 및 정책 동향 주목"
                        });
                        _portfolio.Items.Add(new StockHoldingItem
                        {
                            StockCode = "000660",
                            StockName = "SK하이닉스",
                            Quantity = 20,
                            BuyPrice = 195000,
                            Memo = "HBM3E 독점 납품 및 AI 서버 수요"
                        });
                    }
                    SavePortfolio();
                }
            }
            catch (Exception ex)
            {
                // [Muse CG-2] 기존 파일 역직렬화/손상 예외 시 원본 덮어쓰기 차단
                if (File.Exists(CurrentSaveFilePath))
                {
                    _isPortfolioLoadFailed = true;
                    if (_lblLastUpdated != null && !_lblLastUpdated.IsDisposed)
                    {
                        _lblLastUpdated.Text = "⚠️ 포트폴리오 파일 손상 감지 — 원본 보호를 위해 자동 저장이 일시 중단되었습니다.";
                        _lblLastUpdated.ForeColor = Color.FromArgb(255, 110, 110);
                    }
                }
                LogManager.LogException(ex, LogManager.Level.Warning, "StockAdvisorControl.LoadPortfolio");
                _portfolio = new PortfolioData { Market = _activeMarket };
            }

            // 미국장 포트폴리오에 텔레그램 봇 설정이 비어 있으면 국내(KR) DPAPI 설정에서 자동 상속 (재입력 불필요 · 암호화 유지)
            if (_activeMarket == MarketRegion.US && _portfolio != null &&
                (string.IsNullOrWhiteSpace(_portfolio.TelegramBotToken) || string.IsNullOrWhiteSpace(_portfolio.TelegramChatId)))
            {
                try
                {
                    string krJson = DpapiHelper.LoadEncryptedFile(SaveFilePathKr);
                    if (!string.IsNullOrWhiteSpace(krJson))
                    {
                        var krPort = JsonConvert.DeserializeObject<PortfolioData>(krJson);
                        if (krPort != null && !string.IsNullOrWhiteSpace(krPort.TelegramBotToken) && !string.IsNullOrWhiteSpace(krPort.TelegramChatId))
                        {
                            _portfolio.TelegramBotToken = krPort.TelegramBotToken;
                            _portfolio.TelegramChatId = krPort.TelegramChatId;
                            _portfolio.EnableMobilePushAlert = krPort.EnableMobilePushAlert;
                            SavePortfolio();
                        }
                    }
                }
                catch { }
            }

            // 저장된 주도주·일괄관리 공통 필터 복원 및 영구 저장 콜백 연결
            MarketLeaderRadarDialog.SavedExcludeEtf = _portfolio.RadarExcludeEtf;
            MarketLeaderRadarDialog.SavedUseMaxPrice = _portfolio.RadarUseMaxPrice;
            string defaultMaxPrice = _activeMarket == MarketRegion.US ? "200" : "30";
            MarketLeaderRadarDialog.SavedMaxPriceManText = string.IsNullOrWhiteSpace(_portfolio.RadarMaxPriceMan) ? defaultMaxPrice : _portfolio.RadarMaxPriceMan;
            MarketLeaderRadarDialog.OnFilterOptionsChanged = PersistRadarFilterOptions;

            // 30분 이내 기존 AI 진단 결과를 공유 캐시에 시딩 (재실행 직후 종목평가 열람 시에도 0토큰 재사용)
            if (_portfolio?.Items != null)
            {
                foreach (var itm in _portfolio.Items)
                {
                    if (itm?.LastDiagnosis != null) GeminiRiskAdvisorService.SeedCache(itm.LastDiagnosis);
                }
            }

            UpdateDiagnoseButtonStatus(false);
            UpdatePriceRefreshButtonStatus(false);
        }

        private void UpdatePriceRefreshButtonStatus(bool isSyncSuccess, string customStatus = null, DateTime? syncTime = null)
        {
            if (_btnRefreshPrice == null) return;

            _priceRefreshCustomStatus = customStatus;
            _btnRefreshPrice.Text = ""; // 텍스트를 비워 Paint 이벤트에서 상단 타이틀 + 하단 작은 동기화시간을 선명하게 직접 렌더링

            if (isSyncSuccess)
            {
                _lastPriceRefreshSuccessTime = syncTime ?? DateTime.Now;
                _btnRefreshPrice.BackColor = Color.FromArgb(14, 52, 74);
                _btnRefreshPrice.FlatAppearance.BorderColor = Color.FromArgb(0, 220, 255);
                _btnRefreshPrice.ForeColor = Color.FromArgb(0, 245, 255);
            }
            else if (!string.IsNullOrEmpty(customStatus))
            {
                _btnRefreshPrice.BackColor = Color.FromArgb(40, 36, 18);
                _btnRefreshPrice.FlatAppearance.BorderColor = Color.FromArgb(255, 190, 40);
                _btnRefreshPrice.ForeColor = Color.FromArgb(255, 235, 160);
            }
            else
            {
                if (_lastPriceRefreshSuccessTime.HasValue)
                {
                    _btnRefreshPrice.BackColor = Color.FromArgb(14, 52, 74);
                    _btnRefreshPrice.FlatAppearance.BorderColor = Color.FromArgb(0, 220, 255);
                    _btnRefreshPrice.ForeColor = Color.FromArgb(0, 245, 255);
                }
                else
                {
                    _lastPriceRefreshSuccessTime = null;
                    _btnRefreshPrice.BackColor = Color.FromArgb(20, 34, 56);
                    _btnRefreshPrice.FlatAppearance.BorderColor = Color.FromArgb(64, 150, 255);
                    _btnRefreshPrice.ForeColor = Color.FromArgb(215, 235, 255);
                }
            }

            _btnRefreshPrice.Invalidate();
        }

        private void UpdateDiagnoseButtonStatus(bool isSyncSuccess, string customStatus = null, DateTime? syncTime = null)
        {
            if (_btnDiagnose == null) return;

            _diagnoseCustomStatus = customStatus;
            _btnDiagnose.Text = ""; // 텍스트를 비워 Paint 이벤트에서 상단 타이틀 + 하단 작은 동기화시간을 선명하게 직접 렌더링

            if (isSyncSuccess)
            {
                _lastDiagnoseSuccessTime = syncTime ?? (_portfolio?.LastBriefing?.GeneratedAt ?? DateTime.Now);
                _btnDiagnose.BackColor = Color.FromArgb(14, 52, 74);
                _btnDiagnose.FlatAppearance.BorderColor = Color.FromArgb(0, 220, 255);
                _btnDiagnose.ForeColor = Color.FromArgb(0, 245, 255);
            }
            else if (!string.IsNullOrEmpty(customStatus))
            {
                _btnDiagnose.BackColor = Color.FromArgb(40, 36, 18);
                _btnDiagnose.FlatAppearance.BorderColor = Color.FromArgb(255, 190, 40);
                _btnDiagnose.ForeColor = Color.FromArgb(255, 235, 160);
            }
            else
            {
                if (_portfolio?.LastBriefing != null && _portfolio.LastBriefing.GeneratedAt > DateTime.MinValue)
                {
                    _lastDiagnoseSuccessTime = _portfolio.LastBriefing.GeneratedAt;
                    _btnDiagnose.BackColor = Color.FromArgb(14, 52, 74);
                    _btnDiagnose.FlatAppearance.BorderColor = Color.FromArgb(0, 220, 255);
                    _btnDiagnose.ForeColor = Color.FromArgb(0, 245, 255);
                }
                else
                {
                    _lastDiagnoseSuccessTime = null;
                    _btnDiagnose.BackColor = Color.FromArgb(24, 28, 38);
                    _btnDiagnose.FlatAppearance.BorderColor = Color.FromArgb(50, 60, 80);
                    _btnDiagnose.ForeColor = Color.FromArgb(140, 160, 185);
                }
            }

            _btnDiagnose.Invalidate();
        }

        private void UpdateDiagnoseButtonText(string customStatus = null)
        {
            UpdateDiagnoseButtonStatus(false, customStatus);
        }

        private void PersistRadarFilterOptions()
        {
            if (_portfolio == null) return;
            bool excludeEtf = MarketLeaderRadarDialog.SavedExcludeEtf;
            bool useMaxPrice = MarketLeaderRadarDialog.SavedUseMaxPrice;
            string maxPriceMan = (MarketLeaderRadarDialog.SavedMaxPriceManText ?? string.Empty).Trim();

            if (_portfolio.RadarExcludeEtf == excludeEtf &&
                _portfolio.RadarUseMaxPrice == useMaxPrice &&
                string.Equals(_portfolio.RadarMaxPriceMan ?? string.Empty, maxPriceMan, StringComparison.Ordinal))
            {
                return;
            }

            _portfolio.RadarExcludeEtf = excludeEtf;
            _portfolio.RadarUseMaxPrice = useMaxPrice;
            _portfolio.RadarMaxPriceMan = maxPriceMan;
            SavePortfolio();
        }

        private readonly object _savePortfolioLock = new object();
        private bool _isOpeningThermometer = false;

        private void SavePortfolio()
        {
            // [Muse CG-2] 손상/복호화 실패로 로드에 실패한 상태에서는 원본 파일 덮어쓰기 원천 차단
            if (_isPortfolioLoadFailed) return;

            lock (_savePortfolioLock)
            {
                try
                {
                    if (_portfolio != null) _portfolio.Market = _activeMarket;
                    string json = JsonConvert.SerializeObject(_portfolio, Formatting.Indented);
                    DpapiHelper.SaveEncryptedFile(CurrentSaveFilePath, json);
                }
                catch (Exception ex)
                {
                    LogManager.LogException(ex, LogManager.Level.Warning, "StockAdvisorControl.SavePortfolio");
                }
            }
        }

        #endregion

        #region Dialog Openers & User Actions

        private void SetMarketNewsEnabled(bool enabled)
        {
            _enableMarketNews = enabled;
            if (!enabled)
            {
                _macroSnapshot = null;
            }
            var appOpt = Util_Option.LoadUserOptions();
            appOpt.EnableMarketNews = enabled;
            Util_Option.SaveUserOptions(appOpt);

            if (_portfolio != null)
            {
                _portfolio.EnableMarketNews = enabled;
                SavePortfolio();
            }
            UpdateUi();
        }

        private void SetEarningsRadarEnabled(bool enabled)
        {
            _enableEarningsRadar = enabled;
            var appOpt = Util_Option.LoadUserOptions();
            appOpt.EnableEarningsRadar = enabled;
            Util_Option.SaveUserOptions(appOpt);

            // [Muse AW] OFF 전환뿐 아니라 ON 복귀 시에도 기존 메모리·디스크의 오래된 D-day를 먼저 비운 뒤 최신 재조회 결과만 표시
            if (_portfolio?.Items != null)
            {
                foreach (var itm in _portfolio.Items)
                {
                    if (itm == null) continue;
                    itm.EarningsDaysRemaining = null;
                    itm.EarningsPeriodTitle = null;
                    itm.EarningsAnnouncementDate = null;
                }
            }

            UpdateAuxiliaryFeatureToggleStyles();
            UpdateUi();

            if (enabled)
            {
                _ = RefreshEarningsScheduleAsync();
            }
        }

        private void SetMoneyFlowLeaderEnabled(bool enabled)
        {
            _enableMoneyFlowLeader = enabled;
            var appOpt = Util_Option.LoadUserOptions();
            appOpt.EnableMoneyFlowLeader = enabled;
            Util_Option.SaveUserOptions(appOpt);
            UpdateAuxiliaryFeatureToggleStyles();
        }

        private void UpdateAuxiliaryFeatureToggleStyles()
        {
            UpdateEarningsRadarButtonBadge();
            if (_mnuMoneyFlow != null)
            {
                _mnuMoneyFlow.Text = _enableMoneyFlowLeader
                    ? "🔥 자금 흐름 && 섹터·테마 대장주"
                    : "🔥 자금 흐름 && 섹터·테마 대장주 (OFF)";
                _mnuMoneyFlow.ForeColor = _enableMoneyFlowLeader ? SystemColors.ControlText : SystemColors.GrayText;
            }
        }

        private void ShowMarketIntelNewsDialog()
        {
            try
            {
                using (var dlg = new MarketIntelNewsDialog(_macroSnapshot, _portfolio?.Items, _enableMarketNews, SetMarketNewsEnabled))
                {
                    var parentForm = this.FindForm();
                    if (parentForm != null)
                    {
                        dlg.ShowDialog(parentForm);
                    }
                    else
                    {
                        dlg.ShowDialog(this);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("실시간 뉴스 브리핑 창을 여는 중 오류가 발생했습니다: " + ex.Message, "오류", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OpenNaverFinanceWeb()
        {
            if (_lvStocks.SelectedItems.Count == 0) return;
            var item = _lvStocks.SelectedItems[0].Tag as StockHoldingItem;
            if (item != null && !string.IsNullOrEmpty(item.StockCode))
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = $"https://finance.naver.com/item/main.naver?code={item.StockCode}",
                        UseShellExecute = true
                    });
                }
                catch { }
            }
        }

        private void ShowAddStockDialog()
        {
            using (var dlg = new StockItemDialog())
            {
                var parentForm = this.FindForm();
                var result = parentForm != null ? dlg.ShowDialog(parentForm) : dlg.ShowDialog(this);
                if (result == DialogResult.OK && dlg.Item != null)
                {
                    var existing = _portfolio.Items.Find(x => x.StockCode.TrimStart('0') == dlg.Item.StockCode.TrimStart('0'));
                    if (existing != null)
                    {
                        MergeStockItemOnAdd(existing, dlg.Item, _activeMarket);
                    }
                    else
                    {
                        if (dlg.Item.Quantity > 0 && string.IsNullOrWhiteSpace(dlg.Item.EntryStrategy))
                        {
                            dlg.Item.EntryStrategy = StockHoldingItem.NormalizeEntryStrategy(dlg.Item);
                        }
                        _portfolio.Items.Add(dlg.Item);
                    }

                    var cashRes = StockItemDialog.ApplyDepositCashDeduction(_portfolio, dlg.Item.Quantity, dlg.Item.BuyPrice, dlg.DeductFromDepositCash, _activeMarket);

                    SavePortfolio();
                    UpdateUi(); // AI 진단 중이더라도 등록 즉시 화면에 0.01초 만에 표시!
                    _ = RefreshPricesAsync();

                    if (cashRes.Deducted)
                    {
                        string cashMsg = cashRes.Shortfall > 0m
                            ? $"[{dlg.Item.StockName}] 예수금 -{MarketFormatHelper.FormatPrice(cashRes.ActualDeducted, _activeMarket)} 차감 (부족분 {MarketFormatHelper.FormatPrice(cashRes.Shortfall, _activeMarket)} → 잔고 0 보정, 예수금 확인 필요)"
                            : $"[{dlg.Item.StockName}] 예수금 -{MarketFormatHelper.FormatPrice(cashRes.ActualDeducted, _activeMarket)} 차감 (현재 {MarketFormatHelper.FormatPrice(_portfolio.DepositCash, _activeMarket)})";
                        ToastNotification.Show(cashMsg, "예수금 차감 반영", cashRes.Shortfall > 0m ? ToastIcon.Warning : ToastIcon.Info, autoCloseMs: 3500);
                    }
                }
            }
        }

        private void ShowImportPortfolioDialog()
        {
            using (var dlg = new SmartPortfolioImportDialog(_portfolio.Items))
            {
                var parentForm = this.FindForm();
                var result = parentForm != null ? dlg.ShowDialog(parentForm) : dlg.ShowDialog(this);
                if (result == DialogResult.OK && dlg.ResultItems != null && dlg.ResultItems.Count > 0)
                {
                    if (dlg.IsReplaceMode)
                    {
                        _portfolio.Items.Clear();
                    }

                    int addedCount = 0;
                    int updatedCount = 0;

                    foreach (var imported in dlg.ResultItems)
                    {
                        var existing = _portfolio.Items.Find(x =>
                            x.StockCode.TrimStart('0').Equals(imported.StockCode.TrimStart('0'), StringComparison.OrdinalIgnoreCase));

                        if (existing != null)
                        {
                            existing.Quantity = imported.Quantity;
                            existing.BuyPrice = imported.BuyPrice;
                            if (!string.IsNullOrEmpty(imported.Memo)) existing.Memo = imported.Memo;
                            updatedCount++;
                        }
                        else
                        {
                            _portfolio.Items.Add(imported);
                            addedCount++;
                        }
                    }

                    SavePortfolio();
                    UpdateUi();
                    _ = RefreshPricesAsync();

                    MessageBox.Show(parentForm ?? (IWin32Window)this,
                        $"총 {dlg.ResultItems.Count}개 종목이 성공적으로 반영되었습니다.\n(신규 추가: {addedCount}건, 기존 갱신: {updatedCount}건)\n실시간 시세 조회가 백그라운드에서 진행됩니다.",
                        "계좌 가져오기 완료", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        private void ShowTossIntegrationForm()
        {
            Func<MarketRegion, PortfolioData> loadByMarket = market =>
            {
                if (market == _activeMarket) return _portfolio;
                string path = market == MarketRegion.US ? SaveFilePathUs : SaveFilePathKr;
                try
                {
                    if (DpapiHelper.TryLoadEncryptedFile(path, out string json, out bool exists, out _) && exists && !string.IsNullOrWhiteSpace(json))
                    {
                        var loaded = Newtonsoft.Json.JsonConvert.DeserializeObject<PortfolioData>(json);
                        if (loaded != null) return loaded;
                    }
                }
                catch { }
                return new PortfolioData { Market = market };
            };

            Action<MarketRegion, PortfolioData> saveByMarket = (market, data) =>
            {
                if (market == _activeMarket)
                {
                    _portfolio = data;
                    SavePortfolio();
                    UpdateUi();
                }
            };

            using (var dlg = new TossIntegrationForm(_activeMarket, loadByMarket, saveByMarket, () => UpdateUi()))
            {
                var parentForm = this.FindForm();
                if (parentForm != null) dlg.ShowDialog(parentForm);
                else dlg.ShowDialog(this);
            }
        }

        private void ShowOptionDialog()
        {
            using (var dlg = new StockAdvisorOptionDialog(_portfolio))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK && dlg.OptionsChanged)
                {
                    var refreshedOpts = Util_Option.LoadUserOptions();
                    _enableKrAlerts = refreshedOpts.EnableKrAlerts;
                    _enableUsAlerts = refreshedOpts.EnableUsAlerts;
                    SavePortfolio();
                    SetupAutoSyncTimers();
                    UpdateUi();
                }
            }
        }

        public void ShowAlertHistoryDialog()
        {
            try
            {
                var existingCodes = new HashSet<string>(_portfolio.Items.Select(x => x.StockCode.TrimStart('0')), StringComparer.OrdinalIgnoreCase);
                using (var dlg = new StockAlertHistoryDialog(
                    _alertHistory,
                    code => SelectAndFocusStock(code),
                    existingCodes,
                    AddStockToWatchlist,
                    (code, owner) => ShowStockEvaluatorDialog(code, owner),
                    (code, mute) => SetStockAlertMuted(code, mute),
                    code => IsStockAlertMuted(code)))
                {
                    Form parent = this.FindForm();
                    if (parent != null) dlg.ShowDialog(parent);
                    else dlg.ShowDialog(this);
                }
                SaveAlertHistory();
                UpdateAlertHistoryButtonText();
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "StockAdvisorControl.ShowAlertHistoryDialog");
            }
        }

        public bool IsStockAlertMuted(string stockCode)
        {
            if (string.IsNullOrWhiteSpace(stockCode)) return false;
            string norm = stockCode.TrimStart('0');
            var match = _portfolio.Items.FirstOrDefault(x => x.StockCode.TrimStart('0').Equals(norm, StringComparison.OrdinalIgnoreCase));
            return match != null && match.IsAlertMuted;
        }

        public void SetStockAlertMuted(string stockCode, bool isMuted)
        {
            if (string.IsNullOrWhiteSpace(stockCode)) return;
            string norm = stockCode.TrimStart('0');
            var match = _portfolio.Items.FirstOrDefault(x => x.StockCode.TrimStart('0').Equals(norm, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                match.IsAlertMuted = isMuted;
                SavePortfolio();
                string status = isMuted ? "알림 끄기(Mute)가 설정되었습니다." : "알림이 다시 활성화되었습니다.";
                ToastNotification.Show($"[{match.StockName}]\n실시간 가격 및 타점 {status}", "알림 설정", ToastIcon.Info);
            }
        }

        /// <summary>
        /// [Muse CG-11] 기존 종목 병합 추가 시 US 평단 소수점 2자리 보존 및 예약매수 플래그 정리
        /// </summary>
        public static void MergeStockItemOnAdd(StockHoldingItem existing, StockHoldingItem added, MarketRegion market)
        {
            if (existing == null || added == null) return;
            bool wasWatchlist = existing.Quantity <= 0;
            if (existing.Quantity > 0 && existing.BuyPrice > 0m && added.Quantity > 0 && added.BuyPrice > 0m)
            {
                decimal totalCost = (existing.Quantity * existing.BuyPrice) + (added.Quantity * added.BuyPrice);
                existing.Quantity += added.Quantity;
                existing.BuyPrice = Math.Round(totalCost / existing.Quantity, market == MarketRegion.US ? 2 : 0);
            }
            else
            {
                existing.Quantity += added.Quantity;
                if (added.BuyPrice > 0m) existing.BuyPrice = added.BuyPrice;
            }
            if (!string.IsNullOrWhiteSpace(added.Memo)) existing.Memo = added.Memo;
            if (existing.Quantity > 0)
            {
                existing.IsReservedBuyOrderSet = false;
                existing.ReservedBuyOrderMarketDate = string.Empty;
                // [Muse CG-11 잔여] 폼에서 자동청산 주문 체크를 켰다면 기존 종목에도 반영
                if (added.IsBrokerOrderSet) existing.IsBrokerOrderSet = true;
                if (wasWatchlist && string.IsNullOrWhiteSpace(existing.EntryStrategy))
                {
                    existing.EntryStrategy = StockHoldingItem.NormalizeEntryStrategy(existing);
                }
            }
            else if (added.IsReservedBuyOrderSet)
            {
                existing.IsReservedBuyOrderSet = true;
                existing.ReservedBuyOrderMarketDate = added.ReservedBuyOrderMarketDate;
            }
        }

        private void LoadAlertHistory()
        {
            _isAlertHistoryLoadFailed = false;
            try
            {
                _alertHistory.Clear();
                string path = CurrentAlertHistoryFilePath;
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        var list = JsonConvert.DeserializeObject<List<StockAlertLogItem>>(json);
                        if (list == null)
                        {
                            throw new JsonException("알림 기록 JSON 역직렬화 결과가 null입니다.");
                        }
                        if (list.Count > 0)
                        {
                            lock (_alertHistory)
                            {
                                _alertHistory.Clear();
                                // 최근 300개만 보존 (Zero-Resource: 디스크/메모리 부하 원천 차단)
                                _alertHistory.AddRange(list.Take(300));
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // [Muse CH] 손상된 알림 기록 파일 로드 실패 시 덮어쓰기 차단 + 상태바 경고
                if (File.Exists(CurrentAlertHistoryFilePath))
                {
                    _isAlertHistoryLoadFailed = true;
                    if (_lblLastUpdated != null && !_lblLastUpdated.IsDisposed)
                    {
                        _lblLastUpdated.Text = "⚠️ 알림 기록 파일 손상 감지 — 원본 보호를 위해 알림 저장이 일시 중단되었습니다.";
                        _lblLastUpdated.ForeColor = Color.FromArgb(255, 165, 95);
                    }
                }
                LogManager.LogException(ex, LogManager.Level.Warning, "StockAdvisorControl.LoadAlertHistory");
            }
        }

        private void SaveAlertHistory()
        {
            if (_isAlertHistoryLoadFailed) return;
            try
            {
                List<StockAlertLogItem> snapshot;
                lock (_alertHistory)
                {
                    // 최대 300건 롤링 유지 (용량 50KB 미만 경량화)
                    if (_alertHistory.Count > 300)
                    {
                        _alertHistory.RemoveRange(300, _alertHistory.Count - 300);
                    }
                    snapshot = _alertHistory.ToList();
                }

                string path = CurrentAlertHistoryFilePath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = JsonConvert.SerializeObject(snapshot, Formatting.Indented);
                File.WriteAllText(path, json);
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "StockAdvisorControl.SaveAlertHistory");
            }
        }

        private void OnAlertLogged(StockAlertLogItem item)
        {
            if (item == null) return;
            lock (_alertHistory)
            {
                // 최신 알림이 맨 앞에 오도록 맨 앞에 삽입
                _alertHistory.Insert(0, item);
                if (_alertHistory.Count > 300)
                {
                    _alertHistory.RemoveAt(_alertHistory.Count - 1);
                }
            }
            SaveAlertHistory();
            if (_portfolio != null && _portfolio.EnableMobilePushAlert && IsMarketAlertAllowed())
            {
                _ = MobilePushAlertService.DispatchStockAlertAsync(_portfolio, item);
            }
            if (this.IsHandleCreated && !this.IsDisposed)
            {
                this.BeginInvoke(new Action(UpdateAlertHistoryButtonText));
            }
        }

        private void UpdateAlertHistoryButtonText()
        {
            if (_btnAlertHistory == null || _btnAlertHistory.IsDisposed) return;
            int unreadCount = 0;
            int totalCount = 0;
            lock (_alertHistory)
            {
                totalCount = _alertHistory.Count;
                unreadCount = _alertHistory.Count(x => !x.IsRead);
            }
            if (unreadCount > 0)
            {
                _btnAlertHistory.Text = $"알림 기록 ({unreadCount})";
                _btnAlertHistory.BackColor = Color.FromArgb(38, 30, 24);
                _btnAlertHistory.FlatAppearance.BorderColor = Color.FromArgb(255, 170, 0);
                _btnAlertHistory.ForeColor = Color.FromArgb(255, 220, 100);
            }
            else
            {
                _btnAlertHistory.Text = totalCount > 0 ? $"알림 기록 ({totalCount})" : "알림 기록";
                _btnAlertHistory.BackColor = Color.FromArgb(20, 28, 40);
                _btnAlertHistory.FlatAppearance.BorderColor = Color.FromArgb(60, 85, 120);
                _btnAlertHistory.ForeColor = Color.FromArgb(170, 195, 230);
            }
        }

        private void ToggleLongTermEtfMode(StockHoldingItem item)
        {
            if (item == null) return;
            item.IsLongTermEtf = !item.IsLongTermEtf;
            SavePortfolio();
            UpdateUi();

            string msg = item.IsLongTermEtf
                ? $"[{item.StockName}] 장기/ETF 적립 모드가 활성화되었습니다.\n(단기 20일선 칼손절 경고 제외 · 하락 구간 분할 적립 안내)"
                : $"[{item.StockName}] 장기/ETF 적립 모드가 해제되어 일반 스윙 기준으로 전환되었습니다.";
            ToastNotification.Show(msg, "종목 투자 모드 변경", ToastIcon.Info);
        }

        private void ApplyAdditionalBuyToSelectedStock()
        {
            if (_lvStocks.SelectedItems.Count == 0)
            {
                ToastNotification.Show("추가매수를 반영할 보유 종목을 먼저 선택해주세요.", "선택 필요", ToastIcon.Warning);
                return;
            }
            var item = _lvStocks.SelectedItems[0].Tag as StockHoldingItem;
            if (item == null || item.IsWatchlist || item.Quantity <= 0)
            {
                ToastNotification.Show("보유 중인 종목만 추가매수 반영이 가능합니다.", "추가매수 불가", ToastIcon.Warning);
                return;
            }

            using (var dlg = new StockAdditionalBuyDialog(item))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                var applied = StockAdditionalBuyDialog.ApplyAdditionalBuy(
                    item,
                    _portfolio,
                    dlg.AddedQuantity,
                    dlg.AddedPrice,
                    dlg.DeductFromDepositCash,
                    dlg.RegisterToTradeJournal,
                    dlg.Memo,
                    _activeMarket);

                if (!applied.Applied) return;

                bool journalSaved = true;
                if (applied.JournalEntry != null)
                {
                    var entries = TradeJournalStorage.LoadEntries(_activeMarket);
                    entries.Insert(0, applied.JournalEntry);
                    journalSaved = TradeJournalStorage.SaveEntries(entries, _activeMarket);
                }

                SavePortfolio();
                UpdateUi();
                _ = RefreshMarketThermometerAsync();

                string cashNote = string.Empty;
                if (dlg.DeductFromDepositCash)
                {
                    cashNote = applied.CashShortfall > 0m
                        ? $"\n• 예수금 -{MarketFormatHelper.FormatPrice(applied.ActualCashDeducted, _activeMarket)} 차감 (부족분 {MarketFormatHelper.FormatPrice(applied.CashShortfall, _activeMarket)} → 잔고 0 보정, 예수금 확인 필요)"
                        : $"\n• 예수금 -{MarketFormatHelper.FormatPrice(applied.ActualCashDeducted, _activeMarket)} 차감 (현재 {MarketFormatHelper.FormatPrice(_portfolio.DepositCash, _activeMarket)})";
                }
                string journalNote = applied.JournalEntry != null
                    ? (journalSaved ? "\n• 매매복기에 추가매수 이력이 기록되었습니다." : "\n• ⚠️ 매매복기 파일 손상으로 이력 저장이 차단되었습니다.")
                    : "";
                ToastNotification.Show(
                    $"[{item.StockName}] +{dlg.AddedQuantity:N0}주 ({MarketFormatHelper.FormatPrice(dlg.AddedPrice, _activeMarket)}) 반영 완료\n합산 {applied.NewQuantity:N0}주 · 새 평단 {MarketFormatHelper.FormatPrice(applied.NewAvgPrice, _activeMarket)} (예약매수 체크 해제){cashNote}{journalNote}",
                    "➕ 추가매수 반영 완료",
                    ToastIcon.Success,
                    autoCloseMs: 4000);
            }
        }

        private void SellSelectedStock()
        {
            if (_lvStocks.SelectedItems.Count == 0)
            {
                ToastNotification.Show("판매할 보유 종목을 목록에서 먼저 선택해주세요.", "선택 필요", ToastIcon.Warning);
                return;
            }
            var item = _lvStocks.SelectedItems[0].Tag as StockHoldingItem;
            if (item == null || item.IsWatchlist || item.Quantity <= 0)
            {
                ToastNotification.Show("보유 중인 종목만 판매 처리할 수 있습니다.", "판매 불가", ToastIcon.Warning);
                return;
            }

            using (var dlg = new StockSellDialog(item))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                decimal sellPrice = dlg.SellPrice;
                int sellQty = dlg.SellQuantity;
                decimal buyCommission = dlg.BuyCommission;
                decimal sellCommission = dlg.SellCommission;
                decimal sellTax = dlg.SellTax;
                decimal totalCost = buyCommission + sellCommission + sellTax;
                decimal realizedProfit = ((sellPrice - item.BuyPrice) * sellQty) - totalCost;
                decimal buyTotal = item.BuyPrice * sellQty;
                decimal profitRate = buyTotal > 0m ? Math.Round(realizedProfit / buyTotal * 100m, 2) : 0m;
                bool isFullSell = sellQty >= item.Quantity;

                // 1. 매매복기 등록 옵션이 체크되어 있으면 독립 매매복기 JSON에 자동 기록 (세후 기준 + 왕복 비용)
                bool sellJournalSaveFailed = false;
                if (dlg.RegisterToTradeJournal)
                {
                    var entries = TradeJournalStorage.LoadEntries();
                    entries.Insert(0, new TradeJournalEntry
                    {
                        TradeDate = DateTime.Now,
                        StockCode = item.StockCode,
                        StockName = item.StockName,
                        EntryStrategy = StockHoldingItem.NormalizeEntryStrategy(item),
                        ExitReason = dlg.ExitReason,
                        BuyPrice = item.BuyPrice,
                        SellPrice = sellPrice,
                        Quantity = sellQty,
                        BuyCommission = buyCommission,
                        Commission = sellCommission,
                        Tax = sellTax,
                        Memo = dlg.Memo
                    });
                    sellJournalSaveFailed = !TradeJournalStorage.SaveEntries(entries);
                }
                if (sellJournalSaveFailed)
                {
                    ToastNotification.Show("매매복기 파일 손상 보호로 이번 매도 복기 저장이 차단되었습니다. (_meta/stock_trade_journal*.json 확인 필요)", "매매복기 저장 차단", ToastIcon.Warning);
                }

                // 2. [Muse CS / CT-4] 세후 판매 대금(매도금 − 매도수수료 − 매도세금) 예수금 자동 합산 (체크 시)
                decimal netSellProceeds = (sellPrice * sellQty) - sellCommission - sellTax;
                bool negativeProceedsWarning = false;
                if (dlg.AddProceedsToDepositCash)
                {
                    if (netSellProceeds < 0m) negativeProceedsWarning = true;
                    _portfolio.DepositCash = Math.Max(0m, _portfolio.DepositCash + netSellProceeds);
                }

                // 3. [Muse CB/CC-1/CG-16] 손절선 준수 청산 또는 전량 매도 체결가가 손절선 +1% 이내인 경우 재진입 대기 기록 자동 저장
                bool isExplicitStopReason = string.Equals(dlg.ExitReason, "손절선 준수", StringComparison.OrdinalIgnoreCase);
                bool isPriceTriggeredFullStop = isFullSell && WatchlistAutoReconcileService.ShouldRecordImplicitStopLossAtPrice(item, sellPrice, _activeMarket);
                if (isExplicitStopReason || isPriceTriggeredFullStop)
                {
                    RecordStopLossCooldown(item, sellPrice);
                }

                // 4. 포트폴리오 수량 차감 또는 전량 청산 제거
                if (isFullSell)
                {
                    _portfolio.Items.Remove(item);
                }
                else
                {
                    item.Quantity -= sellQty;
                }

                SavePortfolio();
                UpdateUi();
                _ = RefreshMarketThermometerAsync();

                string costNote = totalCost > 0m ? $" (비용 -{MarketFormatHelper.Fmt(totalCost)})" : "";
                string cashNote = dlg.AddProceedsToDepositCash
                    ? (negativeProceedsWarning
                        ? $"\n• ⚠️ 매도 비용이 매도금액을 초과({MarketFormatHelper.FmtSigned(netSellProceeds)})해 예수금에서 차감 (현재 {MarketFormatHelper.Fmt(_portfolio.DepositCash)})"
                        : $"\n• 세후 예수금 +{MarketFormatHelper.Fmt(netSellProceeds)} 합산 (현재 {MarketFormatHelper.Fmt(_portfolio.DepositCash)})")
                    : "";
                string journalNote = dlg.RegisterToTradeJournal ? "\n• 매매복기에 세후 손익으로 자동 등록되었습니다." : "";
                string sellSummary = isFullSell ? $"전량({sellQty:N0}주) 판매 완료" : $"{sellQty:N0}주 부분 판매 (잔여 {item.Quantity:N0}주)";
                ToastNotification.Show(
                    $"[{item.StockName}] {MarketFormatHelper.Fmt(sellPrice)} × {sellSummary}\n세후 실현 손익: {MarketFormatHelper.FmtSigned(realizedProfit)} ({profitRate:+0.00;-0.00}%){costNote}{cashNote}{journalNote}",
                    "종목 판매 완료",
                    negativeProceedsWarning ? ToastIcon.Warning : (realizedProfit >= 0 ? ToastIcon.Success : ToastIcon.Info));
            }
        }

        private void ConvertSelectedWatchlistToHolding()
        {
            if (_lvStocks.SelectedItems.Count == 0)
            {
                ToastNotification.Show("보유 전환할 관심 종목을 먼저 선택해주세요.", "선택 필요", ToastIcon.Warning);
                return;
            }
            var item = _lvStocks.SelectedItems[0].Tag as StockHoldingItem;
            if (item == null || !item.IsWatchlist) return;

            using (var dlg = new StockItemDialog(item, forceConvertToHolding: true))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK && item.Quantity > 0)
                {
                    item.IsReservedBuyOrderSet = false; // 보유 전환(체결 완료) 시 기존 예약매수 체크만 해제 (자동청산 체크는 폼 입력값 그대로 반영)
                    item.WasReservedBuyCancelAlerted = false;
                    if (string.IsNullOrWhiteSpace(item.EntryStrategy))
                    {
                        item.EntryStrategy = StockHoldingItem.NormalizeEntryStrategy(item);
                    }
                    var cashRes = StockItemDialog.ApplyDepositCashDeduction(_portfolio, item.Quantity, item.BuyPrice, dlg.DeductFromDepositCash, _activeMarket);

                    SavePortfolio();
                    UpdateUi();
                    _ = RefreshPricesAsync();
                    string cashNote = string.Empty;
                    if (cashRes.Deducted)
                    {
                        cashNote = cashRes.Shortfall > 0m
                            ? $"\n• 예수금 -{MarketFormatHelper.FormatPrice(cashRes.ActualDeducted, _activeMarket)} 차감 (부족분 {MarketFormatHelper.FormatPrice(cashRes.Shortfall, _activeMarket)} → 잔고 0 보정, 예수금 확인 필요)"
                            : $"\n• 예수금 -{MarketFormatHelper.FormatPrice(cashRes.ActualDeducted, _activeMarket)} 차감 (현재 {MarketFormatHelper.FormatPrice(_portfolio.DepositCash, _activeMarket)})";
                    }
                    string exitNote = item.IsBrokerOrderSet
                        ? " · [✓ 자동청산 설정됨]"
                        : "\n※ HTS에서 손절/익절 자동청산을 설정한 뒤 종목명 앞 체크박스를 켜주세요.";
                    ToastNotification.Show(
                        $"[{item.StockName}] 보유 전환 완료 ({item.Quantity:N0}주 · 평단 {MarketFormatHelper.FormatPrice(item.BuyPrice, _activeMarket)}){exitNote}{cashNote}",
                        "🛒 매수 완료",
                        cashRes.Shortfall > 0m ? ToastIcon.Warning : ToastIcon.Success,
                        autoCloseMs: 4000);
                }
            }
        }

        private void EditSelectedStock()
        {
            if (_lvStocks.SelectedItems.Count == 0)
            {
                ToastNotification.Show("수정할 종목을 목록에서 먼저 선택해주세요.", "선택 필요", ToastIcon.Warning);
                return;
            }
            var item = _lvStocks.SelectedItems[0].Tag as StockHoldingItem;
            if (item == null) return;

            bool wasWatchlistBeforeEdit = item.Quantity <= 0;
            using (var dlg = new StockItemDialog(item))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    if (wasWatchlistBeforeEdit && item.Quantity > 0 && string.IsNullOrWhiteSpace(item.EntryStrategy))
                    {
                        item.EntryStrategy = StockHoldingItem.NormalizeEntryStrategy(item);
                    }
                    if (wasWatchlistBeforeEdit && item.Quantity > 0)
                    {
                        item.IsReservedBuyOrderSet = false;
                        item.WasReservedBuyCancelAlerted = false;
                    }
                    // [Muse CC-1] 보유 -> 관심(수량 0) 전환 시 현재가가 손절선 이하(+1% 이내)였다면 HTS 손절 청산으로 자동 인식해 쿨다운 기록
                    if (!wasWatchlistBeforeEdit && item.Quantity <= 0)
                    {
                        TryRecordImplicitStopLossIfTriggered(item);
                    }
                    var cashRes = StockItemDialog.ApplyDepositCashDeduction(_portfolio, item.Quantity, item.BuyPrice, dlg.DeductFromDepositCash, _activeMarket);

                    SavePortfolio();
                    UpdateUi(); // 수정 즉시 화면에 반영!
                    _ = RefreshPricesAsync();

                    if (cashRes.Deducted)
                    {
                        string cashMsg = cashRes.Shortfall > 0m
                            ? $"[{item.StockName}] 예수금 -{MarketFormatHelper.FormatPrice(cashRes.ActualDeducted, _activeMarket)} 차감 (부족분 {MarketFormatHelper.FormatPrice(cashRes.Shortfall, _activeMarket)} → 잔고 0 보정, 예수금 확인 필요)"
                            : $"[{item.StockName}] 예수금 -{MarketFormatHelper.FormatPrice(cashRes.ActualDeducted, _activeMarket)} 차감 (현재 {MarketFormatHelper.FormatPrice(_portfolio.DepositCash, _activeMarket)})";
                        ToastNotification.Show(cashMsg, "예수금 차감 반영", cashRes.Shortfall > 0m ? ToastIcon.Warning : ToastIcon.Info, autoCloseMs: 3500);
                    }
                }
            }
        }

        private void DeleteSelectedStock()
        {
            if (_lvStocks.SelectedItems.Count == 0)
            {
                ToastNotification.Show("삭제할 종목을 목록에서 먼저 선택해주세요.", "선택 필요", ToastIcon.Warning);
                return;
            }
            var item = _lvStocks.SelectedItems[0].Tag as StockHoldingItem;
            if (item == null) return;

            var confirm = MessageBox.Show($"[{item.StockName}({item.StockCode})] 종목을 포트폴리오에서 삭제하시겠습니까?", "종목 삭제", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (confirm == DialogResult.Yes)
            {
                // [Muse CC-1] 보유 종목을 손절선 이하(+1% 이내) 상태에서 삭제하면 HTS 자동청산 반영으로 자동 인식해 당일 재등록 차단
                if (!item.IsWatchlist)
                {
                    TryRecordImplicitStopLossIfTriggered(item);
                }
                _portfolio.Items.Remove(item);
                SavePortfolio();
                UpdateUi();
                _ = RefreshMarketThermometerAsync();
            }
        }

        private void SelectUiTheme(StockThemePreset preset)
        {
            bool saveFailed = false;
            try
            {
                var opts = Util_Option.LoadUserOptions();
                opts.UiTheme = preset.ToString();
                Util_Option.SaveUserOptions(opts);
            }
            catch (Exception ex)
            {
                saveFailed = true;
                Debug.WriteLine($"[StockThemeManager] UiTheme save failed: {ex.Message}");
            }

            StockThemeManager.ApplyTheme(preset);
            if (saveFailed && _lblLastUpdated != null && !_lblLastUpdated.IsDisposed)
            {
                _lblLastUpdated.Text = "⚠️ 테마 설정 저장 실패 (재시작 시 초기화될 수 있음)";
            }
        }

        private void ApplyThemeSpec(StockThemeSpec spec)
        {
            if (spec == null || this.IsDisposed) return;

            if (this.InvokeRequired)
            {
                try { this.BeginInvoke(new Action(() => ApplyThemeSpec(spec))); } catch { }
                return;
            }

            this.BackColor = spec.HostBackColor;
            if (_pnlHeader != null) _pnlHeader.BackColor = spec.HeaderBackColor;
            if (_lblHeaderTitle != null) _lblHeaderTitle.ForeColor = spec.HeaderTitleColor;
            if (_pnlFooter != null) _pnlFooter.BackColor = spec.FooterBackColor;

            if (_mnuThemeRoot != null)
            {
                foreach (ToolStripItem item in _mnuThemeRoot.DropDownItems)
                {
                    if (item is ToolStripMenuItem mi && mi.Tag is StockThemePreset p)
                    {
                        mi.Checked = (p == spec.Preset);
                    }
                }
            }

            this.Invalidate(true);
        }

        private void RecordStopLossCooldown(StockHoldingItem item, decimal exitPrice)
        {
            if (item == null || _portfolio == null || string.IsNullOrWhiteSpace(item.StockCode)) return;
            DateTime mktNow = _activeMarket == MarketRegion.US ? StockVerdictHelper.UsNow : StockVerdictHelper.KstNow;
            string slDateStr = mktNow.ToString("yyyy-MM-dd");
            // [Muse CC-1 / CD] 갭 하락 체결로 체결가가 손절선보다 낮아져도 회복 기준은 원래 손절선과 체결가 중 높은 쪽 사용
            decimal recoveryRefPrice = WatchlistAutoReconcileService.ComputeStopLossRecoveryPrice(item, exitPrice, _activeMarket);
            string normSl = BuyPriorityRankService.NormalizeCode(item.StockCode);
            if (_portfolio.StopLossCooldowns == null)
            {
                _portfolio.StopLossCooldowns = new Dictionary<string, StopLossCooldownRecord>(StringComparer.OrdinalIgnoreCase);
            }
            _portfolio.StopLossCooldowns[normSl] = new StopLossCooldownRecord
            {
                StopLossDate = slDateStr,
                StopLossPrice = recoveryRefPrice
            };
            item.LastStopLossDate = slDateStr;
            item.LastStopLossPrice = recoveryRefPrice;
        }

        private void TryRecordImplicitStopLossIfTriggered(StockHoldingItem item)
        {
            if (WatchlistAutoReconcileService.ShouldRecordImplicitStopLoss(item, _activeMarket))
            {
                RecordStopLossCooldown(item, item.CurrentPrice);
            }
        }

        private async void ShowMarketThermometerDialog()
        {
            if (_isOpeningThermometer) return;
            _isOpeningThermometer = true;
            try
            {
                if (_marketTemperature == null || (DateTime.Now - _marketTemperature.UpdatedAt).TotalSeconds > 15)
                {
                    await RefreshMarketThermometerAsync();
                }

                if (this.IsDisposed || this.Disposing) return;
                using (var dlg = new MarketThermometerDialog(_marketTemperature))
                {
                    dlg.ShowDialog(this);
                }
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "StockAdvisorControl.ShowMarketThermometerDialog");
            }
            finally
            {
                _isOpeningThermometer = false;
            }
        }

        private bool ShowStockEvaluatorDialog(string customQuery = null, IWin32Window owner = null)
        {
            string initQuery = customQuery ?? "";
            if (string.IsNullOrEmpty(initQuery) && _lvStocks.SelectedItems.Count > 0)
            {
                var sel = _lvStocks.SelectedItems[0].Tag as StockHoldingItem;
                if (sel != null) initQuery = sel.StockName;
            }

            decimal totalEval = _portfolio?.Items?.Where(x => !x.IsWatchlist).Sum(x => x.TotalEvalAmount) ?? 0m;
            decimal depositCash = _portfolio?.DepositCash ?? 0m;
            decimal totalAccount = totalEval + depositCash;

            using (var dlg = new StockEvaluatorDialog(initQuery, totalAccount, depositCash))
            {
                var dlgResult = dlg.ShowDialog(owner ?? this);

                if (dlgResult == DialogResult.OK && dlg.AddedStockItem != null)
                {
                    var newItem = dlg.AddedStockItem;
                    var existing = _portfolio.Items.FirstOrDefault(x => x.StockCode.TrimStart('0').Equals(newItem.StockCode.TrimStart('0'), StringComparison.OrdinalIgnoreCase));
                    if (existing != null)
                    {
                        if (newItem.Quantity > 0)
                        {
                            if (existing.Quantity > 0 && existing.BuyPrice > 0m && newItem.BuyPrice > 0m)
                            {
                                decimal totalCost = (existing.Quantity * existing.BuyPrice) + (newItem.Quantity * newItem.BuyPrice);
                                existing.Quantity += newItem.Quantity;
                                existing.BuyPrice = Math.Round(totalCost / existing.Quantity, 0);
                            }
                            else
                            {
                                existing.BuyPrice = newItem.BuyPrice;
                                existing.Quantity += newItem.Quantity;
                            }
                        }
                        existing.CurrentPrice = newItem.CurrentPrice;
                        existing.ChangeRate = newItem.ChangeRate;
                        if (dlg.LatestAiDiagnosis != null)
                        {
                            existing.LastDiagnosis = dlg.LatestAiDiagnosis;
                        }
                    }
                    else
                    {
                        if (newItem.IsWatchlist && _filterMode == StockFilterMode.HoldingOnly) _filterMode = StockFilterMode.All;
                        else if (!newItem.IsWatchlist && _filterMode == StockFilterMode.WatchlistOnly) _filterMode = StockFilterMode.All;
                        _portfolio.Items.Add(newItem);
                    }

                    SavePortfolio();
                    UpdateUi();
                    string modeStr = newItem.IsWatchlist ? "관심 종목" : "보유 종목";
                    ToastNotification.Show($"[{newItem.StockName}]\n{modeStr}에 성공적으로 추가되었습니다.", "종목 추가 완료", ToastIcon.Success);
                    return true;
                }

                // 포트폴리오에 이미 등록된 종목을 더블클릭으로 열어 단건 AI 해설을 완료했다면 메인 리스트에도 즉시 반영 (정량 점수는 불변)
                if (dlg.LatestAiDiagnosis != null && !string.IsNullOrWhiteSpace(dlg.EvaluatedStockCode))
                {
                    var existing = _portfolio.Items.FirstOrDefault(x =>
                        x.StockCode.TrimStart('0').Equals(dlg.EvaluatedStockCode.TrimStart('0'), StringComparison.OrdinalIgnoreCase));
                    if (existing != null)
                    {
                        existing.LastDiagnosis = dlg.LatestAiDiagnosis;
                        SavePortfolio();
                        UpdateUi();
                        UpdateDetailPanel(existing);
                    }
                }
            }
            return false;
        }

        private void ShowLastPortfolioCoachingDialog()
        {
            if (_portfolio == null || _portfolio.LastCoaching == null)
            {
                ToastNotification.Show(
                    "저장된 최근 종합진단 결과가 없습니다.\n상단 [AI 참모 진단] 버튼을 클릭하면 종합진단이 생성되고 자동 저장됩니다.",
                    "종합진단 기록 없음",
                    ToastIcon.Info,
                    autoCloseMs: 3500);
                return;
            }

            Form ownerForm = this.FindForm();
            using (var dlg = new PortfolioCoachingDialog(_portfolio.LastCoaching, _activeMarket))
            {
                dlg.ShowDialog(ownerForm ?? (IWin32Window)this);
            }
        }

        private void ShowBrokerOrderComparisonDialog()
        {
            using (var dlg = new BrokerOrderComparisonDialog(_portfolio))
            {
                dlg.ShowDialog(this);
            }
        }

        private void PromptQuickEditDepositCash()
        {
            if (_portfolio == null) return;
            bool isUs = _activeMarket == MarketRegion.US;
            string unit = isUs ? "USD ($)" : "원";
            using (var dlg = new Form
            {
                Text = isUs ? "미국장(US) 가용 예수금 바로 수정" : "국내장(KR) 가용 예수금 바로 수정",
                Size = new Size(380, 185),
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                BackColor = Color.FromArgb(20, 24, 34),
                ForeColor = Color.White,
                Font = new Font("Malgun Gothic", 9.2f)
            })
            {
                var lbl = new Label
                {
                    Text = $"현재 {_activeMarket} 가용 예수금 ({unit}):",
                    Location = new Point(18, 20),
                    AutoSize = true,
                    ForeColor = Color.FromArgb(190, 215, 245)
                };
                var num = new NumericUpDown
                {
                    Location = new Point(18, 48),
                    Size = new Size(326, 28),
                    Minimum = 0m,
                    Maximum = 999999999999m,
                    DecimalPlaces = isUs ? 2 : 0,
                    ThousandsSeparator = true,
                    Increment = isUs ? 100m : 100000m,
                    Value = Math.Max(0m, Math.Min(999999999999m, _portfolio.DepositCash)),
                    BackColor = Color.FromArgb(28, 34, 48),
                    ForeColor = Color.White
                };
                var btnOk = new Button
                {
                    Text = "저장",
                    DialogResult = DialogResult.OK,
                    Location = new Point(180, 96),
                    Size = new Size(80, 32),
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(20, 72, 54),
                    ForeColor = Color.FromArgb(120, 255, 190)
                };
                var btnCancel = new Button
                {
                    Text = "취소",
                    DialogResult = DialogResult.Cancel,
                    Location = new Point(266, 96),
                    Size = new Size(78, 32),
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(36, 42, 56),
                    ForeColor = Color.LightGray
                };
                dlg.AcceptButton = btnOk;
                dlg.CancelButton = btnCancel;
                dlg.Controls.AddRange(new Control[] { lbl, num, btnOk, btnCancel });

                if (dlg.ShowDialog(this.FindForm()) == DialogResult.OK)
                {
                    _portfolio.DepositCash = num.Value;
                    SavePortfolio();
                    UpdateUi();
                }
            }
        }

        private void ShowAccountAllocationChartDialog()
        {
            string thermoBadge = _marketTemperature?.BadgeText ?? "체온 36.5℃ [정상]";
            decimal thermoTemp = _marketTemperature?.Temperature ?? 36.5m;
            using (var dlg = new AccountAllocationChartDialog(_portfolio, thermoBadge, thermoTemp, () => { SavePortfolio(); UpdateUi(); }))
            {
                dlg.ShowDialog(this);
            }
            UpdateUi();
        }

        private void InitBulkManageBlinkTimer()
        {
            if (_bulkManageBlinkTimer != null) return;
            _bulkManageBlinkTimer = new Timer { Interval = 650 };
            _bulkManageBlinkTimer.Tick += (s, e) =>
            {
                if (_btnBulkManage == null || _btnBulkManage.IsDisposed || !_btnBulkManage.Enabled)
                {
                    _bulkManageBlinkTimer.Stop();
                    return;
                }

                bool hasUnseen = !string.IsNullOrEmpty(_lastUnownedBuySignature) &&
                                 !string.Equals(_lastUnownedBuySignature, _acknowledgedUnownedBuySignature, StringComparison.OrdinalIgnoreCase);
                if (!hasUnseen)
                {
                    _bulkManageBlinkTimer.Stop();
                    ResetBulkManageButtonAppearance();
                    return;
                }

                _bulkBlinkToggleState = !_bulkBlinkToggleState;
                if (_bulkBlinkToggleState)
                {
                    _btnBulkManage.BackColor = Color.FromArgb(0, 180, 125);
                    _btnBulkManage.ForeColor = Color.FromArgb(10, 18, 24);
                    _btnBulkManage.FlatAppearance.BorderColor = Color.FromArgb(0, 245, 160);
                }
                else
                {
                    _btnBulkManage.BackColor = Color.FromArgb(20, 68, 92);
                    _btnBulkManage.ForeColor = Color.FromArgb(180, 245, 255);
                    _btnBulkManage.FlatAppearance.BorderColor = Color.FromArgb(0, 216, 255);
                }
            };
            this.Disposed += (s, e) => { _bulkManageBlinkTimer?.Stop(); _bulkManageBlinkTimer?.Dispose(); };
            _ = RefreshBulkManageBlinkAsync();
        }

        private async Task RefreshBulkManageBlinkAsync()
        {
            if (_isRefreshingBulkBlink || _portfolio == null) return;
            _isRefreshingBulkBlink = true;
            try
            {
                var leaders = await MarketLeaderRadarService.ScanMarketLeadersAsync(forceRefresh: false).ConfigureAwait(false);
                if (leaders == null || leaders.Count == 0 || this.IsDisposed || !this.IsHandleCreated) return;

                this.BeginInvoke(new Action(() => UpdateBulkManageBlinkFromLeaders(leaders)));
            }
            catch { }
            finally
            {
                _isRefreshingBulkBlink = false;
            }
        }

        private void ResetBulkManageButtonAppearance()
        {
            if (_btnBulkManage == null || _btnBulkManage.IsDisposed) return;
            _btnBulkManage.BackColor = Color.FromArgb(24, 34, 52);
            _btnBulkManage.ForeColor = Color.FromArgb(145, 220, 255);
            _btnBulkManage.FlatAppearance.BorderColor = Color.FromArgb(65, 115, 170);
            if (_btnBulkManage.Enabled)
            {
                _btnBulkManage.Text = "⚙ 일괄관리 ▾";
            }
        }

        private void AcknowledgeBulkManageBlink()
        {
            _acknowledgedUnownedBuySignature = _lastUnownedBuySignature;
            _bulkManageBlinkTimer?.Stop();
            ResetBulkManageButtonAppearance();
        }

        /// <summary>
        /// 주도주 레이더 스캔 결과 중 내 목록에 미등록된 매수추천 종목이 포착되면
        /// [⚙ 일괄관리 ▾] 버튼을 1회 점멸 알림 (클릭 시 즉시 해제, 신규 종목 포착 시에만 재점멸)
        /// </summary>
        private void UpdateBulkManageBlinkFromLeaders(List<MarketLeaderItem> leaders)
        {
            if (_portfolio == null || _btnBulkManage == null || _btnBulkManage.IsDisposed || leaders == null) return;

            bool excludeEtf = MarketLeaderRadarDialog.SavedExcludeEtf;
            bool useMaxPrice = MarketLeaderRadarDialog.SavedUseMaxPrice;
            decimal maxPriceMan = 0m;
            if (useMaxPrice)
            {
                decimal.TryParse((MarketLeaderRadarDialog.SavedMaxPriceManText ?? string.Empty).Trim(), out maxPriceMan);
            }

            var existingCodes = new HashSet<string>(
                _portfolio.Items.Select(x => (x.StockCode ?? string.Empty).Trim().TrimStart('0')),
                StringComparer.OrdinalIgnoreCase);

            IEnumerable<MarketLeaderItem> q = leaders;
            if (excludeEtf) q = q.Where(x => !x.IsEtf);
            if (useMaxPrice && maxPriceMan > 0m)
            {
                decimal maxLimit = _activeMarket == MarketRegion.US ? maxPriceMan : (maxPriceMan * 10000m);
                q = q.Where(x => x.CurrentPrice > 0m && x.CurrentPrice <= maxLimit);
            }

            bool excludeCooldown = _portfolio.EnableAutoWatchlistReconcile;
            var unownedCodes = q.Where(x =>
                    x.IsScanned &&
                    !string.IsNullOrWhiteSpace(x.StockCode) &&
                    !existingCodes.Contains(x.StockCode.Trim().TrimStart('0')) &&
                    (!excludeCooldown || !WatchlistAutoReconcileService.IsInCooldown(_activeMarket, x.StockCode)) &&
                    !x.HasCriticalLandmine &&
                    x.CanBuy &&
                    x.ChangeRate > StockVerdictHelper.PlungeThresholdPercent &&
                    (x.Grade == PositionGrade.A || x.Grade == PositionGrade.B))
                .Select(x => x.StockCode.Trim().TrimStart('0'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (unownedCodes.Count == 0)
            {
                _lastUnownedBuySignature = string.Empty;
                _bulkManageBlinkTimer?.Stop();
                ResetBulkManageButtonAppearance();
                return;
            }

            string currentSig = string.Join(",", unownedCodes);
            _lastUnownedBuySignature = currentSig;

            bool hasUnseen = !string.Equals(currentSig, _acknowledgedUnownedBuySignature, StringComparison.OrdinalIgnoreCase);
            if (hasUnseen && _btnBulkManage.Enabled)
            {
                _btnBulkManage.Text = $"⚙ 일괄관리 +{unownedCodes.Count} ▾";
                _bulkManageBlinkTimer?.Start();
            }
            else
            {
                _bulkManageBlinkTimer?.Stop();
                ResetBulkManageButtonAppearance();
            }
        }

        private async Task BulkAddRecommendedLeadersAsync()
        {
            if (_portfolio == null || _isBulkAddingLeaders) return;

            _isBulkAddingLeaders = true;
            string prevBtnText = _btnBulkManage?.Text ?? "⚙ 일괄관리 ▾";
            if (_btnBulkManage != null)
            {
                _btnBulkManage.Enabled = false;
                _btnBulkManage.Text = "⏳ 주도주 스캔 중...";
            }

            try
            {
                var leaders = await MarketLeaderRadarService.ScanMarketLeadersAsync(forceRefresh: false);
                if (leaders == null || leaders.Count == 0)
                {
                    ToastNotification.Show("주도주 시세 데이터를 불러오지 못했습니다. 잠시 후 다시 시도해 주세요.", "매수추천 일괄 등록", ToastIcon.Warning);
                    return;
                }

                bool excludeEtf = MarketLeaderRadarDialog.SavedExcludeEtf;
                bool useMaxPrice = MarketLeaderRadarDialog.SavedUseMaxPrice;
                decimal maxPriceMan = 0m;
                if (useMaxPrice)
                {
                    decimal.TryParse((MarketLeaderRadarDialog.SavedMaxPriceManText ?? string.Empty).Trim(), out maxPriceMan);
                }

                var existingCodes = new HashSet<string>(
                    _portfolio.Items.Select(x => x.StockCode.TrimStart('0')),
                    StringComparer.OrdinalIgnoreCase);

                IEnumerable<MarketLeaderItem> q = leaders;
                if (excludeEtf) q = q.Where(x => !x.IsEtf);
                if (useMaxPrice && maxPriceMan > 0m)
                {
                    decimal maxLimit = _activeMarket == MarketRegion.US ? maxPriceMan : (maxPriceMan * 10000m);
                    q = q.Where(x => x.CurrentPrice > 0m && x.CurrentPrice <= maxLimit);
                }

                var targets = q.Where(x =>
                        x.IsScanned &&
                        !existingCodes.Contains(x.StockCode.TrimStart('0')) &&
                        !x.HasCriticalLandmine &&
                        x.CanBuy &&
                        x.ChangeRate > StockVerdictHelper.PlungeThresholdPercent &&
                        (x.Grade == PositionGrade.A || x.Grade == PositionGrade.B))
                    .ToList();

                string priceUnitFilter = _activeMarket == MarketRegion.US ? $" [${maxPriceMan:N0} 이하]" : $" [{maxPriceMan:N0}만원 이하]";
                string filterDesc = (excludeEtf ? "[ETF 제외]" : "[ETF 포함]") +
                                    (useMaxPrice && maxPriceMan > 0m ? priceUnitFilter : "");

                if (targets.Count == 0)
                {
                    ToastNotification.Show($"현재 조건({filterDesc})에서 새로 등록할 매수추천 주도주가 없습니다.", "매수추천 일괄 등록", ToastIcon.Info);
                    return;
                }

                var rows = targets.Select(x => new BulkSelectRow
                {
                    StockCode = x.StockCode,
                    StockName = x.StockName,
                    CurrentPrice = x.CurrentPrice,
                    ChangeRate = x.ChangeRate,
                    GradeScoreText = $"{x.FinalScore}점",
                    SupplyBadge = x.SupplyBadge,
                    ReasonOrStrategy = x.PrimaryStrategyBadge,
                    TagObject = x
                }).ToList();

                using (var dlg = new BulkStockSelectionDialog(
                    isAddMode: true,
                    title: $"🟢 매수추천 주도주 선택 등록 ({rows.Count}종목)",
                    subtitle: $"적용 필터: {filterDesc} | 전체 주도주 중 6중 안전벨트를 통과한 미등록 종목입니다.",
                    rows: rows,
                    onEvaluateStock: (code, owner) => ShowStockEvaluatorDialog(code, owner)))
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK || dlg.SelectedRows.Count == 0) return;

                    int addedCount = 0;
                    foreach (var row in dlg.SelectedRows)
                    {
                        try
                        {
                            AddStockToWatchlist(row.StockCode, row.StockName, row.CurrentPrice);
                            addedCount++;
                        }
                        catch { }
                    }

                    if (addedCount > 0)
                    {
                        ToastNotification.Show($"선택한 매수추천 주도주 {addedCount}종목을 관심종목에 등록했습니다.", "매수추천 선택 등록 완료", ToastIcon.Success);
                    }
                }
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "StockAdvisorControl.BulkAddRecommendedLeadersAsync");
                ToastNotification.Show($"주도주 스캔 중 오류가 발생했습니다: {ex.Message}", "매수추천 일괄 등록", ToastIcon.Error);
            }
            finally
            {
                _isBulkAddingLeaders = false;
                if (_btnBulkManage != null && !_btnBulkManage.IsDisposed)
                {
                    _btnBulkManage.Enabled = true;
                    _btnBulkManage.Text = prevBtnText;
                }
            }
        }

        private void CleanDoNotBuyWatchlistStocks()
        {
            if (_portfolio?.Items == null || _portfolio.Items.Count == 0) return;

            // [Muse CG-8] 수동 일괄 제외에서도 자동정리와 동일하게 예약매수(IsReservedBuyOrderSet) 관심종목 보호
            var targets = _portfolio.Items
                .Where(x => x.IsWatchlist && !x.IsReservedBuyOrderSet && StockVerdictHelper.Evaluate(x).Type == ActionVerdictType.AvoidOrReduce)
                .ToList();

            if (targets.Count == 0)
            {
                ToastNotification.Show("제외할 매수금지 관심종목이 없습니다. (보유·예약매수 종목은 안전하게 보호됩니다)", "매수금지 일괄 제외", ToastIcon.Info);
                return;
            }

            var rows = targets.Select(x =>
            {
                var v = StockVerdictHelper.Evaluate(x);
                string reason = x.HasCriticalLandmine
                    ? $"[지뢰] {x.LandmineBadge}"
                    : (StockVerdictHelper.IsSpacStock(x.StockName) ? "스팩(SPAC) 자동 제외"
                    : (StockVerdictHelper.IsPreferredStock(x.StockCode, x.StockName) ? "우선주 자동 제외"
                    : v.GuideText));
                return new BulkSelectRow
                {
                    StockCode = x.StockCode,
                    StockName = x.StockName,
                    CurrentPrice = x.CurrentPrice,
                    ChangeRate = x.ChangeRate,
                    GradeScoreText = $"{x.FinalScore}점",
                    SupplyBadge = x.MajorSupplyBadge,
                    ReasonOrStrategy = reason,
                    TagObject = x
                };
            }).ToList();

            using (var dlg = new BulkStockSelectionDialog(
                isAddMode: false,
                title: $"🚫 매수금지 관심종목 선택 제외 ({rows.Count}종목)",
                subtitle: "체크된 관심종목만 목록에서 제외됩니다. (실제 보유 종목 1주 이상은 절대 제외되지 않습니다)",
                rows: rows,
                onEvaluateStock: (code, owner) => ShowStockEvaluatorDialog(code, owner)))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK || dlg.SelectedRows.Count == 0) return;

                int removedCount = 0;
                foreach (var row in dlg.SelectedRows)
                {
                    if (row.TagObject is StockHoldingItem item && _portfolio.Items.Remove(item))
                    {
                        removedCount++;
                    }
                }

                if (removedCount > 0)
                {
                    SavePortfolio();
                    UpdateUi();
                    ToastNotification.Show($"선택한 매수금지 관심종목 {removedCount}종목을 목록에서 제외했습니다.", "매수금지 선택 제외 완료", ToastIcon.Success);
                }
            }
        }

        private void ShowTradeJournalDialog()
        {
            using (var dlg = new TradeJournalDialog(_portfolio?.Items))
            {
                dlg.ShowDialog(this);
            }
        }

        private void ShowRecommendationScorecardDialog()
        {
            using (var dlg = new RecommendationScorecardDialog())
            {
                dlg.ShowDialog(this);
            }
        }

        private void ShowScoreHelpDialog() { using (var dlg = new StockScoreHelpDialog()) dlg.ShowDialog(this); }

        private void ShowEarningsRadarDialog()
        {
            using (var dlg = new EarningsRadarDialog(_portfolio.Items, _enableEarningsRadar, SetEarningsRadarEnabled))
            {
                dlg.ShowDialog(this);
            }
        }

        private void ShowMarketCloseReportDialog()
        {
            if (_portfolio == null || _portfolio.Items.Count == 0) { MessageBox.Show("현재 포트폴리오에 등록된 종목이 없습니다.", "장마감 결산", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            using (var dlg = new MarketCloseReportDialog(_portfolio.Items, _macroSnapshot, _enableEarningsRadar)) dlg.ShowDialog(this);
        }

        private void ShowMoneyFlowLeaderDialog()
        {
            var existingCodes = new HashSet<string>(_portfolio.Items.Select(x => x.StockCode.TrimStart('0')), StringComparer.OrdinalIgnoreCase);
            using (var dlg = new MoneyFlowLeaderDialog(existingCodes, AddStockToWatchlist, (code, owner) => ShowStockEvaluatorDialog(code, owner), _enableMoneyFlowLeader, SetMoneyFlowLeaderEnabled))
            {
                dlg.ShowDialog(this);
            }
        }

        private void ShowMarketLeaderRadarDialog(string initialSelectCode = null)
        {
            var existingCodes = new HashSet<string>(_portfolio.Items.Select(x => x.StockCode.TrimStart('0')), StringComparer.OrdinalIgnoreCase);
            using (var dlg = new MarketLeaderRadarDialog(existingCodes, AddStockToWatchlist, initialSelectCode, (code, owner) => ShowStockEvaluatorDialog(code, owner)))
            {
                dlg.ShowDialog(this);
            }
        }

        public void AddStockToWatchlist(string code, string name, decimal price)
        {
            if (string.IsNullOrWhiteSpace(code) || _portfolio == null) return;
            string cleanCode = code.Trim();

            // 중복 방지
            var existing = _portfolio.Items.FirstOrDefault(x => x.StockCode.TrimStart('0').Equals(cleanCode.TrimStart('0'), StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                SelectAndFocusStock(existing.StockCode);
                return;
            }

            var newItem = new StockHoldingItem
            {
                StockCode = cleanCode,
                StockName = name,
                CurrentPrice = price,
                BuyPrice = 0m,
                Quantity = 0,
                Memo = "주도주 AI 매수 레이더에서 관심 종목으로 발굴 및 등록",
                IsPriceScrapeSuccess = price > 0
            };

            if (_filterMode == StockFilterMode.HoldingOnly)
            {
                _filterMode = StockFilterMode.All;
            }

            _portfolio.Items.Add(newItem);
            SavePortfolio();
            UpdateUi();
            SelectAndFocusStock(cleanCode);

            // 비동기로 즉시 60일 일봉/수급/지뢰 분석 실행하여 타점 보강 및 자동 저장
            _ = Task.Run(async () =>
            {
                try
                {
                    var indTask = TechnicalIndicatorService.AnalyzeIndicatorsAsync(newItem.StockCode, newItem.CurrentPrice);
                    var intelTask = StockIntelligenceService.AnalyzeAsync(newItem.StockCode);
                    await Task.WhenAll(indTask, intelTask);

                    var ind = indTask.Result;
                    var intel = intelTask.Result;

                    if (ind != null && ind.IsSuccess)
                    {
                        newItem.Rsi = ind.Rsi;
                        newItem.VolumeRatio = ind.VolumeRatio;
                        newItem.SupportPrice = ind.SupportPrice;
                        newItem.ResistancePrice = ind.ResistancePrice;
                        newItem.DownsideRiskPercent = ind.DownsideRiskPercent;
                        newItem.AtrPercent = ind.AtrPercent;
                        newItem.Return20DayPercent = ind.Return20DayPercent;
                        newItem.AnnualizedVolatilityPercent = ind.AnnualizedVolatilityPercent;
                        newItem.BollingerPercentB = ind.BollingerPercentB;
                        newItem.Return5DayPercent = ind.Return5DayPercent;
                        newItem.ChartScore = ind.ChartScore;
                        newItem.RiskScore = ind.RiskScore;
                        newItem.TimingBadge = ind.TimingBadge;
                        newItem.TimingWarning = ind.TimingWarning;
                        newItem.RecentCandles = ind.Candles;
                        newItem.RecommendedBuyPrice = ind.RecommendedBuyPrice;
                        newItem.SecondaryBuyPrice = ind.SecondaryBuyPrice;
                        newItem.TargetStopPrice = ind.TargetStopPrice;
                        newItem.RecommendedTargetPrice = ind.RecommendedTargetPrice;
                        newItem.SecondaryTargetPrice = ind.SecondaryTargetPrice;
                    }
                    if (intel != null)
                    {
                        newItem.MajorSupplyBadge = intel.SupplyBadge;
                        newItem.MajorSupplyDetail = intel.SupplyDetail;
                        newItem.LandmineBadge = intel.LandmineBadge;
                        newItem.LandmineDetail = intel.LandmineDetail;
                        newItem.HasCriticalLandmine = intel.HasCriticalLandmine;
                        newItem.DebtRatio = intel.DebtRatio;
                        newItem.ConsecutiveLossYears = intel.ConsecutiveLossYears;
                    }
                    if (ind != null && ind.IsSuccess && intel != null)
                    {
                        var unifiedScore = StockIntelligenceService.CalculateUnifiedScores(ind, intel, 0);
                        newItem.ChartScore = unifiedScore.ChartScore;
                        newItem.SupplyFinanceScore = unifiedScore.SupplyFinanceScore;
                        newItem.NewsScore = unifiedScore.NewsScore;
                        newItem.RiskScore = unifiedScore.RiskScore;
                        newItem.FinalScore = unifiedScore.FinalScore;
                    }

                    if (this.IsHandleCreated && !this.IsDisposed)
                    {
                        this.BeginInvoke(new Action(() =>
                        {
                            if (this.IsDisposed) return;
                            SavePortfolio();
                            UpdateUi();
                        }));
                    }
                }
                catch { }
            });
        }

        #endregion
    }
}
