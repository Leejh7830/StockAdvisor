using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;
using GateHelper.StockAdvisor.Services;
using GateHelper.StockAdvisor.Trading;

namespace GateHelper.StockAdvisor
{
    public partial class StockAdvisorControl
    {
        #region [Price & Indicator Synchronization]

        public async Task RefreshPricesAsync()
        {
            if (_isRefreshingPrice) return;
            _isRefreshingPrice = true;
            _btnRefreshPrice.Enabled = false;
            UpdatePriceRefreshButtonStatus(false, "조회 중...");
            int startGen = _marketSwitchGeneration;
            MarketRegion startMarket = _activeMarket;

            try
            {
                var priceTask = RefreshPricesInternalAsync();
                var fxTask = startMarket == MarketRegion.US
                    ? NaverStockPriceService.FetchUsdKrwRateAsync()
                    : Task.FromResult(MarketFormatHelper.UsdKrwRate);
                bool newsEnabled = _enableMarketNews;
                var intelTask = newsEnabled
                    ? GlobalMarketPollerService.FetchMarketIntelAsync()
                    : Task.FromResult<GlobalMarketSnapshot>(null);
                await Task.WhenAll(priceTask, intelTask, fxTask);

                // [Muse CG-4] 비동기 대기 중 시장이 전환되었다면 반대 시장 파일/UI 오염 방지를 위해 즉시 폐기
                if (_marketSwitchGeneration != startGen || _activeMarket != startMarket) return;

                if (newsEnabled && intelTask.Result != null)
                {
                    UpdateMacroTicker(intelTask.Result);
                }

                int failCount = 0;
                foreach (var itm in _portfolio.Items)
                {
                    if (!itm.IsPriceScrapeSuccess) failCount++;
                }

                if (_lblLastUpdated != null)
                {
                    if (failCount > 0)
                    {
                        _lblLastUpdated.Text = $"동기화: {DateTime.Now:yyyy-MM-dd HH:mm:ss} ({failCount}건 수집 실패)";
                        _lblLastUpdated.ForeColor = Color.FromArgb(255, 120, 100);
                    }
                    else
                    {
                        _lblLastUpdated.Text = $"동기화: {DateTime.Now:yyyy-MM-dd HH:mm:ss} (전 종목 정상)";
                        _lblLastUpdated.ForeColor = Color.FromArgb(100, 255, 180);
                    }
                }

                WatchlistAutoReconcileService.ResetExpiredReservedBuyOrders(_portfolio, _activeMarket);
                SavePortfolio();
                UpdateUi();
                await RefreshMarketThermometerAsync();
                // [Muse CG-7] 장외·주말·휴장일에는 전날 종가 기반 표본 부풀림·자동정리를 방지하기 위해 정규장 시간에만 실행
                if (IsRegularMarketHours())
                {
                    RecordBuyRecommendationsSnapshot();
                    await RunAutoWatchlistReconcileIfEnabledAsync();
                }
                _ = OutcomeTrackingService.TryEvaluatePendingOutcomesThrottledAsync();
                CheckAndDispatchPriceTouchAlerts();
                _ = CheckAndDispatchLeaderRadarAlertsAsync();

                // 상단 버튼: 시세 갱신 성공 시 밝은 색상 및 동기화 시간 게시
                UpdatePriceRefreshButtonStatus(true, syncTime: DateTime.Now);
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "StockAdvisorControl.RefreshPricesAsync");
                UpdatePriceRefreshButtonStatus(false, "[실패] 재시도");
            }
            finally
            {
                _isRefreshingPrice = false;
                _btnRefreshPrice.Enabled = true;
                if (_lastPriceRefreshSuccessTime.HasValue)
                {
                    UpdatePriceRefreshButtonStatus(true, syncTime: _lastPriceRefreshSuccessTime.Value);
                }
                else
                {
                    UpdatePriceRefreshButtonStatus(false);
                }
            }
        }

        private void RecordBuyRecommendationsSnapshot()
        {
            try
            {
                // [Muse CG-7 잔여] AI 수동 진단 등 모든 호출 경로에서 장외·주말·휴장일 표본 기록 원천 차단
                if (!IsRegularMarketHours()) return;
                if (_portfolio == null || _portfolio.Items == null || _portfolio.Items.Count == 0) return;
                var snapshot = _portfolio.Items.ToList();
                var buyRanks = BuyPriorityRankService.RankCandidates(snapshot);
                foreach (var item in snapshot)
                {
                    if (item == null || item.IsLongTermEtf) continue;
                    var verdict = StockVerdictHelper.Evaluate(item);
                    BuyPriorityRankInfo rankInfo = null;
                    if (verdict.CanBuy)
                    {
                        buyRanks.TryGetValue(BuyPriorityRankService.NormalizeCode(item.StockCode), out rankInfo);
                    }
                    RecommendationLogService.RecordIfBuyTransition(item, verdict, _activeMarket, rankInfo);
                    if (!verdict.CanBuy)
                    {
                        RecommendationLogService.RecordRejectedIfEligible(item, verdict, _activeMarket);
                    }
                }
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "StockAdvisorControl.RecordBuyRecommendationsSnapshot");
            }
        }

        private async Task RefreshPricesInternalAsync()
        {
            var snapshot = _portfolio.Items.ToList();
            var tasks = new List<Task>();
            // [동시 연결 제한 인터락] 70+ 종목 동시 200+ HTTP 폭주로 인한 네이버 8초 타임아웃 및 지지선/손절가 0원 덮어쓰기 원천 차단
            using (var throttler = new System.Threading.SemaphoreSlim(10))
            {
                foreach (var item in snapshot)
                {
                    tasks.Add(Task.Run(async () =>
                    {
                        await throttler.WaitAsync().ConfigureAwait(false);
                        try
                        {
                            string queryCode = !string.IsNullOrWhiteSpace(item.ReutersCode) ? item.ReutersCode : item.StockCode;
                            var priceDto = await NaverStockPriceService.FetchPriceAsync(queryCode);
                            if (priceDto.IsSuccess)
                            {
                                item.IsPriceScrapeSuccess = true;
                                item.ScrapeErrorMessage = string.Empty;
                                item.LastScrapedTime = priceDto.ScrapedAt;
                                item.CurrentPrice = priceDto.CurrentPrice;
                                item.ChangeRate = priceDto.ChangeRate;
                                item.ChangePrice = priceDto.ChangePrice;
                                item.IsOverMarketSession = priceDto.IsOverMarketSession;
                                if (!string.IsNullOrWhiteSpace(priceDto.ReutersCode))
                                {
                                    item.ReutersCode = priceDto.ReutersCode;
                                }
                                if (!string.IsNullOrWhiteSpace(priceDto.StockName))
                                {
                                    item.StockName = priceDto.StockName;
                                }
                            }
                            else
                            {
                                item.IsPriceScrapeSuccess = false;
                                item.ScrapeErrorMessage = priceDto.ErrorMessage;
                            }

                            // 팩트 기술 지표, 수급 및 지뢰 탐지 병렬 비동기 수집
                            string indicatorCode = !string.IsNullOrWhiteSpace(item.ReutersCode) ? item.ReutersCode : item.StockCode;
                            var indTask = TechnicalIndicatorService.AnalyzeIndicatorsAsync(indicatorCode, item.CurrentPrice);
                            var intelTask = StockIntelligenceService.AnalyzeAsync(indicatorCode);
                            await Task.WhenAll(indTask, intelTask);

                            var ind = indTask.Result;
                            var intel = intelTask.Result;

                            // [치명 버그 차단] 일봉/지표 수집이 일시적 타임아웃으로 실패(ind.IsSuccess == false)한 경우,
                            // 기존에 정상 계산되어 있던 SupportPrice/TargetStopPrice를 0원으로 덮어쓰지 않고 안전 보존!
                            if (ind.IsSuccess)
                            {
                                // [사용자 요청 1] 앱주문 설정(IsBrokerOrderSet)된 종목의 AI 권고 익절가/손절가 변동 감지 및 알림 (알림 거부 종목 제외)
                                if (item.IsBrokerOrderSet && !item.IsWatchlist && !item.IsAlertMuted)
                                {
                                    decimal oldTarget = item.RecommendedTargetPrice > 0 ? item.RecommendedTargetPrice : item.ResistancePrice;
                                    decimal newTarget = ind.RecommendedTargetPrice > 0 ? ind.RecommendedTargetPrice : ind.ResistancePrice;

                                    decimal oldStop = item.TargetStopPrice > 0 ? item.TargetStopPrice : (item.SupportPrice > 0 ? item.SupportPrice * 0.97m : 0m);
                                    decimal newStop = ind.TargetStopPrice > 0 ? ind.TargetStopPrice : (ind.SupportPrice > 0 ? ind.SupportPrice * 0.97m : 0m);

                                    // [MTS 앱주문 타점 변동 알림 안정화 & 래칫(Ratchet) 상향 유지 필터]
                                    bool isTargetSignificant = false;
                                    if (item.LastDiagnosedTargetPrice > 0 && newTarget > 0)
                                    {
                                        decimal diffRate = (newTarget - item.LastDiagnosedTargetPrice) / item.LastDiagnosedTargetPrice;
                                        if (diffRate >= 0.015m)
                                        {
                                            isTargetSignificant = true;
                                        }
                                        else if (diffRate <= -0.025m)
                                        {
                                            isTargetSignificant = true;
                                        }
                                    }

                                    if (isTargetSignificant)
                                    {
                                        decimal chgTarget = newTarget;
                                        decimal prevT = item.LastDiagnosedTargetPrice;
                                        StockHoldingItem alertItm = item;
                                        if (IsRegularMarketHours() && IsMarketAlertAllowed() && this.IsHandleCreated && !this.IsDisposed)
                                        {
                                            this.BeginInvoke(new Action(() =>
                                            {
                                                if (this.IsDisposed) return;
                                                StockToastNotification.ShowAlert(
                                                    alertItm.StockName,
                                                    alertItm.StockCode,
                                                    alertItm.CurrentPrice,
                                                    chgTarget,
                                                    alertItm.ChangeRate,
                                                    ToastAlertType.TargetChanged,
                                                    onClickAction: () => SelectAndFocusStock(alertItm.StockCode),
                                                    message: $"[{alertItm.StockName}] AI 익절가 변경: {MarketFormatHelper.Fmt(prevT)} ➔ {MarketFormatHelper.Fmt(chgTarget)} (MTS 정정 권고)"
                                                );
                                            }));
                                            item.LastDiagnosedTargetPrice = newTarget;
                                        }
                                    }
                                    else if (item.LastDiagnosedTargetPrice <= 0)
                                    {
                                        item.LastDiagnosedTargetPrice = newTarget;
                                    }

                                    // 의미 있는 손절가 변동(±3.0% 이상) 시에만 정정 권고 알림 (종목당 30분 쿨다운으로 단기 반복 도배 방지)
                                    bool stopCooldownPassed = (DateTime.UtcNow - item.LastStopChangeAlertUtc).TotalMinutes >= 30.0;
                                    if (!item.IsLongTermEtf && item.LastDiagnosedStopPrice > 0 && newStop > 0 &&
                                        Math.Abs(newStop - item.LastDiagnosedStopPrice) / item.LastDiagnosedStopPrice >= 0.03m &&
                                        stopCooldownPassed)
                                    {
                                        decimal chgStop = newStop;
                                        decimal prevS = item.LastDiagnosedStopPrice;
                                        StockHoldingItem alertItm = item;
                                        if (IsRegularMarketHours() && IsMarketAlertAllowed() && this.IsHandleCreated && !this.IsDisposed)
                                        {
                                            this.BeginInvoke(new Action(() =>
                                            {
                                                if (this.IsDisposed) return;
                                                StockToastNotification.ShowAlert(
                                                    alertItm.StockName,
                                                    alertItm.StockCode,
                                                    alertItm.CurrentPrice,
                                                    chgStop,
                                                    alertItm.ChangeRate,
                                                    ToastAlertType.StopChanged,
                                                    onClickAction: () => SelectAndFocusStock(alertItm.StockCode),
                                                    message: $"[{alertItm.StockName}] AI 손절가 유의미 변경: {MarketFormatHelper.Fmt(prevS)} ➔ {MarketFormatHelper.Fmt(chgStop)} (MTS 정정 권고)"
                                                );
                                            }));
                                            item.LastDiagnosedStopPrice = newStop;
                                            item.LastStopChangeAlertUtc = DateTime.UtcNow;
                                        }
                                    }
                                    else if (item.LastDiagnosedStopPrice <= 0)
                                    {
                                        item.LastDiagnosedStopPrice = newStop;
                                    }
                                }

                                item.Rsi = ind.Rsi;
                                item.VolumeRatio = ind.VolumeRatio;
                                item.SupportPrice = ind.SupportPrice;
                                item.ResistancePrice = ind.ResistancePrice;
                                item.DownsideRiskPercent = ind.DownsideRiskPercent;
                                item.AtrPercent = ind.AtrPercent;
                                item.Return20DayPercent = ind.Return20DayPercent;
                                item.AnnualizedVolatilityPercent = ind.AnnualizedVolatilityPercent;
                                item.BollingerPercentB = ind.BollingerPercentB;
                                item.Return5DayPercent = ind.Return5DayPercent;
                                item.ChartScore = ind.ChartScore;
                                item.RiskScore = ind.RiskScore;
                                item.TimingBadge = ind.TimingBadge;
                                item.TimingWarning = ind.TimingWarning;
                                item.RecentCandles = ind.Candles;
                                item.RecommendedBuyPrice = ind.RecommendedBuyPrice;
                                item.SecondaryBuyPrice = ind.SecondaryBuyPrice;
                                item.TargetStopPrice = ind.TargetStopPrice;
                                item.EntryTimingBadge = ind.EntryTimingBadge;
                                item.EntryTimingGuide = ind.EntryTimingGuide;
                                item.RecommendedTargetPrice = ind.RecommendedTargetPrice;
                                item.SecondaryTargetPrice = ind.SecondaryTargetPrice;
                                item.ExitTimingBadge = ind.ExitTimingBadge;
                                item.ExitTimingGuide = ind.ExitTimingGuide;

                                // 비보유 종목이거나 초기 상태일 때도 기준 가격 추적 동기화
                                if (item.LastDiagnosedTargetPrice <= 0) item.LastDiagnosedTargetPrice = item.RecommendedTargetPrice > 0 ? item.RecommendedTargetPrice : item.ResistancePrice;
                                if (item.LastDiagnosedStopPrice <= 0) item.LastDiagnosedStopPrice = item.TargetStopPrice;
                            }

                            // 수급 및 지뢰 탐지 지표 반영 (조회 성공 플래그 포함 — 실패 시 안전 간주 차단)
                            item.IsSupplyDataValid = intel.IsSupplySuccess;
                            item.IsFinanceDataValid = intel.IsFinanceSuccess;
                            item.IsDisclosureDataValid = intel.IsDisclosureSuccess;
                            item.MajorSupplyBadge = intel.SupplyBadge;
                            item.MajorSupplyDetail = intel.SupplyDetail;
                            item.LandmineBadge = intel.LandmineBadge;
                            item.LandmineDetail = intel.LandmineDetail;
                            item.HasCriticalLandmine = intel.HasCriticalLandmine;
                            item.HasMarketWarning = intel.HasMarketWarning;
                            item.MarketWarningDetail = intel.MarketWarningDetail;
                            item.DebtRatio = intel.DebtRatio;
                            item.ConsecutiveLossYears = intel.ConsecutiveLossYears;
                            item.RecentDisclosuresSummary = intel.RecentDisclosuresSummary;

                            // 4대 정통 퀀트 팩터 단일 산출기 적용 (100% 실시간 정량 팩트 기준 — Gemini AI 토큰/응답과 완전 독립)
                            if (ind.IsSuccess || item.FinalScore <= 0)
                            {
                                var unifiedScore = StockIntelligenceService.CalculateUnifiedScores(
                                    ind,
                                    intel,
                                    0);

                                item.ChartScore = unifiedScore.ChartScore;
                                item.SupplyFinanceScore = unifiedScore.SupplyFinanceScore;
                                item.NewsScore = unifiedScore.NewsScore;
                                item.RiskScore = unifiedScore.RiskScore;
                                item.FinalScore = unifiedScore.FinalScore;
                            }
                        }
                        catch (Exception ex)
                        {
                            LogManager.LogException(ex, LogManager.Level.Warning, "StockAdvisorControl.RefreshPricesInternalAsync item loop");
                        }
                        finally
                        {
                            throttler.Release();
                        }
                    }));
                }
                await Task.WhenAll(tasks);
            }
            await RefreshEarningsScheduleAsync();
        }

        #endregion

        #region [AI Risk Diagnosis Execution]

        private async Task RunAiDiagnosisAsync(bool isSilent = false)
        {
            if (_isAiDiagnosing) return;
            if (_portfolio.Items.Count == 0)
            {
                if (!isSilent)
                {
                    MessageBox.Show("진단할 종목이 없습니다. [+ 종목 추가] 버튼을 눌러 먼저 종목을 등록하세요.", "종목 없음", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return;
            }

            _isAiDiagnosing = true;
            _btnDiagnose.Enabled = false;
            UpdateDiagnoseButtonStatus(false, "⏳ 분석 중...");
            int startGen = _marketSwitchGeneration;
            MarketRegion startMarket = _activeMarket;

            try
            {
                // 1. 최신 시세 갱신 및 글로벌 지표 병렬 수집 (시장뉴스 OFF 시 글로벌 지표 HTTP 생략)
                var priceTask = RefreshPricesInternalAsync();
                var fxTask = startMarket == MarketRegion.US
                    ? NaverStockPriceService.FetchUsdKrwRateAsync()
                    : Task.FromResult(MarketFormatHelper.UsdKrwRate);
                bool newsEnabled = _enableMarketNews;
                var intelTask = newsEnabled
                    ? GlobalMarketPollerService.FetchMarketIntelAsync()
                    : Task.FromResult<GlobalMarketSnapshot>(null);
                await Task.WhenAll(priceTask, intelTask, fxTask);

                if (_marketSwitchGeneration != startGen || _activeMarket != startMarket) return;

                var marketIntel = intelTask.Result;
                if (newsEnabled && marketIntel != null)
                {
                    UpdateMacroTicker(marketIntel);
                }

                // 2. AI 리스크 진단 실행 (글로벌 매크로 스냅샷 주입)
                var diagResult = await GeminiRiskAdvisorService.DiagnosePortfolioAsync(_portfolio.Items, marketIntel);
                if (_marketSwitchGeneration != startGen || _activeMarket != startMarket) return;
                if (diagResult.IsSuccess)
                {
                    _portfolio.LastBriefing = diagResult.Briefing;

                    // 종목별 결과 매핑
                    foreach (var itemDiag in diagResult.ItemDiagnoses)
                    {
                        var matched = _portfolio.Items.Find(x => x.StockCode.TrimStart('0') == itemDiag.StockCode.TrimStart('0'));
                        if (matched != null)
                        {
                            // [429/503 폴백 보호 인터락] API 한도 초과·통신 실패로 폴백이 발생했더라도,
                            // 최근 24시간 내에 정상 수집해 둔 실제 Gemini AI 진단이 이미 있다면 덮어쓰지 않고 보존!
                            // (실패 한 번으로 기존 AI 뉴스 점수 및 매수추천 판정이 흔들리는 현상 원천 차단)
                            bool hasFreshRealAiDiag = matched.LastDiagnosis != null &&
                                                      !matched.LastDiagnosis.IsFallbackRule &&
                                                      (DateTime.Now - matched.LastDiagnosis.DiagnosedAt).TotalHours <= 24.0;
                            if (itemDiag.IsFallbackRule && hasFreshRealAiDiag)
                            {
                                continue;
                            }

                            // AI 진단은 순수 해설·브리핑 전용 (정량 FinalScore / 매수추천 판정은 절대 건드리지 않음)
                            matched.LastDiagnosis = itemDiag;
                        }
                    }

                    SavePortfolio();
                    UpdateUi();
                    RecordBuyRecommendationsSnapshot();
                    CheckAndDispatchPriceTouchAlerts();
                    _ = CheckAndDispatchLeaderRadarAlertsAsync();

                    // 1. 하단 상태바에 진단 출처(실제 Gemini AI vs 자체 정량 룰) 및 선별 건수 투명 표시
                    if (_lblLastUpdated != null)
                    {
                        string scopeTag = diagResult.SkippedLowGradeCount > 0
                            ? $" · 핵심 {diagResult.AiTargetCount}종목 AI / C·F {diagResult.SkippedLowGradeCount}종목 절약"
                            : $" · {diagResult.AiTargetCount}종목";
                        string limitWarn = diagResult.AiTargetCount > 60
                            ? " · ⚠ AI 대상 60종목 초과(속도/한도 주의)"
                            : string.Empty;
                        string engineTag = diagResult.IsFallbackUsed
                            ? $"자체 정량 룰 진단 ({diagResult.ErrorMessage})"
                            : $"Gemini AI 진단 완료 ({diagResult.ModelUsed}{scopeTag}{limitWarn})";
                        _lblLastUpdated.Text = $"동기화: {DateTime.Now:yyyy-MM-dd HH:mm:ss} · {engineTag}";
                        _lblLastUpdated.ForeColor = diagResult.IsFallbackUsed || diagResult.AiTargetCount > 60
                            ? Color.FromArgb(255, 200, 90)
                            : Color.FromArgb(100, 255, 180);
                    }

                    // 2. 상단 버튼: 실제 AI vs 정량 룰 구분 표시
                    if (diagResult.IsFallbackUsed)
                    {
                        UpdateDiagnoseButtonStatus(true, $"정량룰 {DateTime.Now:HH:mm}");
                    }
                    else
                    {
                        UpdateDiagnoseButtonStatus(true, syncTime: DateTime.Now);
                    }
                    UpdatePriceRefreshButtonStatus(true, syncTime: DateTime.Now);

                    // 3. 수동 [AI 참모 진단] 클릭 시: 내 계좌 전체 다각도 포트폴리오 종합 코칭 팝업 표시 (자동 주기 진단 시 미실행 — 토큰 0 소모)
                    if (!isSilent && this.IsHandleCreated && !this.IsDisposed)
                    {
                        try
                        {
                            UpdateDiagnoseButtonStatus(false, "코칭 생성 중...");
                            var sentimentTask = MarketSentimentService.GetSentimentSnapshotAsync(forceRefresh: false);
                            var sentimentSnap = await sentimentTask;
                            var coaching = await GeminiRiskAdvisorService.GeneratePortfolioCoachingAsync(
                                _portfolio, _marketTemperature, sentimentSnap, _activeMarket, diagResult.ItemDiagnoses);

                            UpdateDiagnoseButtonStatus(true, diagResult.IsFallbackUsed ? $"정량룰 {DateTime.Now:HH:mm}" : null, diagResult.IsFallbackUsed ? (DateTime?)null : DateTime.Now);

                            if (!this.IsDisposed && coaching != null)
                            {
                                _portfolio.LastCoaching = coaching;
                                SavePortfolio();
                                Form ownerForm = this.FindForm();
                                using (var dlg = new PortfolioCoachingDialog(coaching, _activeMarket))
                                {
                                    dlg.ShowDialog(ownerForm ?? (IWin32Window)this);
                                }
                            }
                        }
                        catch (Exception coachEx)
                        {
                            LogManager.LogException(coachEx, LogManager.Level.Warning, "StockAdvisorControl.PortfolioCoaching");
                        }
                    }
                }
                else
                {
                    UpdateDiagnoseButtonStatus(false, "[실패] 재시도");
                    if (!isSilent)
                    {
                        MessageBox.Show(diagResult.ErrorMessage, "진단 실패", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                UpdateDiagnoseButtonStatus(false, "[오류] 통신 실패");
                if (!isSilent)
                {
                    MessageBox.Show($"진단 중 오류 발생: {ex.Message}", "오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally
            {
                _isAiDiagnosing = false;
                _btnDiagnose.Enabled = true;
            }
        }

        #endregion

        #region [KB OpenAPI Background Sync]

        private void SetupKbSyncTimer()
        {
            try
            {
                if (_activeMarket == MarketRegion.US)
                {
                    _kbSyncTimer?.Stop();
                    return;
                }
                var config = KbTradingClient.LoadConfig();
                if (config.AutoSyncIntervalMinutes > 0 && (config.IsConfigured || config.EnableSimulationWhenNoKey))
                {
                    if (_kbSyncTimer == null)
                    {
                        _kbSyncTimer = new Timer();
                        _kbSyncTimer.Tick += async (s, e) => await SyncFromKbOpenApiBackgroundAsync();
                    }
                    _kbSyncTimer.Interval = config.AutoSyncIntervalMinutes * 60 * 1000;
                    _kbSyncTimer.Start();
                }
                else
                {
                    _kbSyncTimer?.Stop();
                }
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "StockAdvisorControl.SetupKbSyncTimer");
            }
        }

        private async Task SyncFromKbOpenApiBackgroundAsync()
        {
            if (_activeMarket == MarketRegion.US) return;
            if (_isAiDiagnosing || _isRefreshingPrice) return;
            try
            {
                var config = KbTradingClient.LoadConfig();
                var client = new KbTradingClient(config.AppKey, config.AppSecret, config.IsMockTrading);
                var balance = await client.FetchBalanceAsync(config.AccountNumber);

                if (balance.IsSuccess && balance.Holdings != null && balance.Holdings.Count > 0)
                {
                    bool changed = false;
                    foreach (var h in balance.Holdings)
                    {
                        var existing = _portfolio.Items.Find(x => x.StockCode.TrimStart('0').Equals(h.StockCode.TrimStart('0'), StringComparison.OrdinalIgnoreCase));
                        if (existing != null)
                        {
                            if (existing.Quantity != h.HoldingQuantity || existing.BuyPrice != h.BuyAveragePrice)
                            {
                                existing.Quantity = h.HoldingQuantity;
                                existing.BuyPrice = h.BuyAveragePrice;
                                changed = true;
                            }
                        }
                    }

                    if (changed)
                    {
                        SavePortfolio();
                        UpdateUi();
                    }
                }
            }
            catch { }
        }

        #endregion

        #region [Auto-Sync Timers]

        private void SetupAutoSyncTimers()
        {
            try
            {
                bool needTimer = (_portfolio != null) && (
                    _portfolio.AutoPriceSyncEnabled ||
                    _portfolio.EnablePriceTouchAlert ||
                    _portfolio.EnableLeaderRadarAutoAlert ||
                    _portfolio.EnableAutoWatchlistReconcile);
                if (needTimer)
                {
                    if (_autoSyncTimer == null)
                    {
                        _autoSyncTimer = new Timer();
                        _autoSyncTimer.Interval = 10000; // 10초마다 인터벌 경과 체크
                        _autoSyncTimer.Tick += async (s, e) => await HandleAutoSyncTickAsync();
                    }
                    _autoSyncTimer.Start();
                }
                else
                {
                    _autoSyncTimer?.Stop();
                }
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "StockAdvisorControl.SetupAutoSyncTimers");
            }
        }

        private async Task HandleAutoSyncTickAsync()
        {
            if (_portfolio == null) return;
            if (_portfolio.Items.Count == 0 && !_portfolio.EnableLeaderRadarAutoAlert && !_portfolio.EnableAutoWatchlistReconcile) return;
            if (_isAiDiagnosing || _isRefreshingPrice) return;

            if (WatchlistAutoReconcileService.ResetExpiredReservedBuyOrders(_portfolio, _activeMarket) > 0)
            {
                SavePortfolio();
                UpdateUi();
            }

            Form parentForm = this.FindForm();
            bool isMinimizedOrHidden = (parentForm == null || !parentForm.Visible || parentForm.WindowState == FormWindowState.Minimized);
            bool isControlVisible = this.Visible && !isMinimizedOrHidden;
            bool anyAlertEnabled = _portfolio.EnablePriceTouchAlert || _portfolio.EnableLeaderRadarAutoAlert || _portfolio.EnableAutoWatchlistReconcile;

            // 창이 비활성 상태이고 백그라운드 가격 도달/레이더 감시도 꺼져 있다면 즉시 패스
            if (!isControlVisible && (!isMinimizedOrHidden || !anyAlertEnabled))
            {
                return;
            }

            DateTime now = DateTime.Now;

            // [초절전 백그라운드 감시 모드] 메인 창이 최소화/트레이 상태일 때 (활성 마켓 정규장 시간에만 감시 — 비정규장/휴장 시 API 호출 0건)
            if (isMinimizedOrHidden && anyAlertEnabled)
            {
                // 옵션 활성화 시 현재 개장 중인 시장(KR/US)으로 자동 전환하여 탭 변경 없이 24시간 대응
                TryAutoSwitchToOpenMarket();
                if (!IsRegularMarketHours()) return;
                int intervalMin = Math.Max(1, _portfolio.PriceSyncIntervalMinutes);
                if (_lastAutoPriceSyncTime == DateTime.MinValue || now - _lastAutoPriceSyncTime >= TimeSpan.FromMinutes(intervalMin))
                {
                    _lastAutoPriceSyncTime = now;
                    await RunBackgroundPriceCheckAsync();
                }
                return;
            }

            // [포그라운드 일반 동기화 모드] (AI 자동 진단 주기 제거 — 수동 클릭 전용)
            // 실시간 시세 동기화 및 가격 도달/주도주 레이더 감시 주기 체크
            if ((_portfolio.AutoPriceSyncEnabled || anyAlertEnabled) && _portfolio.PriceSyncIntervalMinutes > 0)
            {
                // [정규장 개장 즉시 감지 인터락] KR(09:00 KST) / US(09:30 ET) 개장 첫 시세 즉시 동기화
                if (_activeMarket == MarketRegion.US)
                {
                    DateTime usNow = StockVerdictHelper.UsNow;
                    if (usNow.DayOfWeek != DayOfWeek.Saturday && usNow.DayOfWeek != DayOfWeek.Sunday &&
                        usNow.Hour == 9 && usNow.Minute >= 30 && usNow.Minute <= 31 && !_hasTriggeredMarketOpenSync)
                    {
                        _hasTriggeredMarketOpenSync = true;
                        _lastAutoPriceSyncTime = now;
                        await RefreshPricesAsync();
                        return;
                    }
                    if (usNow.Hour != 9 || usNow.Minute < 30) _hasTriggeredMarketOpenSync = false;
                }
                else
                {
                    DateTime kstNow = StockVerdictHelper.KstNow;
                    if (kstNow.DayOfWeek != DayOfWeek.Saturday && kstNow.DayOfWeek != DayOfWeek.Sunday &&
                        !StockVerdictHelper.IsKrxHoliday(kstNow) &&
                        kstNow.Hour == 9 && kstNow.Minute <= 1 && !_hasTriggeredMarketOpenSync)
                    {
                        _hasTriggeredMarketOpenSync = true;
                        _lastAutoPriceSyncTime = now;
                        await RefreshPricesAsync();
                        return;
                    }
                    if (kstNow.Hour != 9) _hasTriggeredMarketOpenSync = false;
                }

                int intervalMin = Math.Max(1, _portfolio.PriceSyncIntervalMinutes);
                if (_lastAutoPriceSyncTime == DateTime.MinValue || now - _lastAutoPriceSyncTime >= TimeSpan.FromMinutes(intervalMin))
                {
                    _lastAutoPriceSyncTime = now;
                    await RefreshPricesAsync();
                }
            }
        }

        private async Task RunBackgroundPriceCheckAsync()
        {
            if (_isRefreshingPrice) return;
            _isRefreshingPrice = true;
            try
            {
                // 최소화 백그라운드에서도 시장 체온(공포장 방어 모드)을 최신화한 뒤 가격 터치 판정 수행
                await RefreshMarketThermometerAsync();
                await RefreshPricesInternalAsync();
                WatchlistAutoReconcileService.ResetExpiredReservedBuyOrders(_portfolio, _activeMarket);
                RecordBuyRecommendationsSnapshot();
                await RunAutoWatchlistReconcileIfEnabledAsync();
                CheckAndDispatchPriceTouchAlerts();
                await CheckAndDispatchLeaderRadarAlertsAsync();
                SavePortfolio();
                _lastPriceRefreshSuccessTime = DateTime.Now;
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "StockAdvisorControl.RunBackgroundPriceCheckAsync");
            }
            finally
            {
                _isRefreshingPrice = false;
            }
        }

        #endregion

        #region [Market Thermometer & Earnings Schedule]

        private async Task RefreshMarketThermometerAsync()
        {
            try
            {
                var res = await MarketThermometerService.GetMarketTemperatureAsync(_activeMarket).ConfigureAwait(false);
                _marketTemperature = res;

                bool prevFear = StockVerdictHelper.IsFearDefenseMode;
                bool prevValid = StockVerdictHelper.IsMarketTemperatureValid;
                string benchSymbol = _activeMarket == MarketRegion.US ? ".INX" : "KOSPI";
                StockVerdictHelper.ApplyMarketTemperatureResult(
                    res != null && res.IsSuccess,
                    res != null ? res.Temperature : 0m,
                    res != null ? (DateTime?)res.UpdatedAt.ToUniversalTime() : null,
                    res != null ? res.KospiCurrent : 0m,
                    benchSymbol,
                    res != null ? res.Benchmark20DayReturnPercent : (decimal?)null);
                bool fearChanged = (prevFear != StockVerdictHelper.IsFearDefenseMode) || (prevValid != StockVerdictHelper.IsMarketTemperatureValid);

                if (this.IsHandleCreated && !this.IsDisposed)
                {
                    this.BeginInvoke(new Action(() =>
                    {
                        if (_lblMarketThermometer == null) return;
                        if (res != null && res.IsSuccess)
                        {
                            bool isFear = res.Temperature < 34.5m;
                            _lblMarketThermometer.Text = isFear ? $"체온 {res.Temperature:F1}℃ [공포방어]" : res.BadgeText;
                            _lblMarketThermometer.ForeColor = res.BadgeForeColor;
                            _lblMarketThermometer.BackColor = res.BadgeBackColor;

                            // 공포장 방어 모드 전환 시 리스트 배지/카운트/상세 패널 즉시 재렌더링
                            if (fearChanged)
                            {
                                UpdateUi();
                            }

                            // [하락장 방어 & 재진입(Re-Entry) 시그널 상태 추적]
                            // MarketThermometerService 체온 스케일(31.0~41.5℃): < 34.5℃ 공포 진입 -> >= 35.5℃ 진정 회복 시 재진입 시그널
                            if (_portfolio != null)
                            {
                                if (isFear && !_portfolio.WasInFearMarket)
                                {
                                    _portfolio.WasInFearMarket = true;
                                    SavePortfolio();
                                }
                                else if (_portfolio.WasInFearMarket && res.Temperature >= 35.5m && IsRegularMarketHours() && IsMarketAlertAllowed())
                                {
                                    string todayKey = StockVerdictHelper.KstNow.ToString("yyyy-MM-dd");
                                    if (_portfolio.LastReEntryAlertDate != todayKey)
                                    {
                                        string reEntryMsg =
                                            $"🟢 [하락장 진정 — 분할 재진입 시그널]\n" +
                                            $"• 시장 체온이 공포(34.5℃ 미만)에서 {res.Temperature:F1}℃로 회복되었습니다.\n" +
                                            $"• 보유 현금의 20~30%부터 우량주(6점↑ 눌림목) 단계적 분할 재진입을 검토하세요.";

                                        ToastNotification.Show(reEntryMsg, "하락장 진정 · 재진입 시그널", ToastIcon.Success);

                                        bool tgConfigured = _portfolio.EnableMobilePushAlert &&
                                                            !string.IsNullOrWhiteSpace(_portfolio.TelegramBotToken) &&
                                                            !string.IsNullOrWhiteSpace(_portfolio.TelegramChatId);
                                        if (tgConfigured)
                                        {
                                            // [Muse CG-6] 텔레그램 발송 성공 확인 후에만 LastReEntryAlertDate 확정 저장 (발송 실패 시 재시도 가능)
                                            var portRef = _portfolio;
                                            string tokenCopy = portRef.TelegramBotToken;
                                            string chatCopy = portRef.TelegramChatId;
                                            _ = Task.Run(async () =>
                                            {
                                                var sendRes = await MobilePushAlertService.SendTelegramAsync(tokenCopy, chatCopy, reEntryMsg).ConfigureAwait(false);
                                                if (sendRes.Ok && !this.IsDisposed && this.IsHandleCreated)
                                                {
                                                    try
                                                    {
                                                        this.BeginInvoke(new Action(() =>
                                                        {
                                                            if (this.IsDisposed || !ReferenceEquals(_portfolio, portRef)) return;
                                                            _portfolio.WasInFearMarket = false;
                                                            _portfolio.LastReEntryAlertDate = todayKey;
                                                            SavePortfolio();
                                                        }));
                                                    }
                                                    catch { }
                                                }
                                            });
                                        }
                                        else
                                        {
                                            _portfolio.WasInFearMarket = false;
                                            _portfolio.LastReEntryAlertDate = todayKey;
                                            SavePortfolio();
                                        }
                                    }
                                }
                            }
                        }
                        else
                        {
                            _lblMarketThermometer.Text = "체온 미수신 · 보수";
                            _lblMarketThermometer.ForeColor = Color.FromArgb(255, 200, 110);
                            _lblMarketThermometer.BackColor = Color.FromArgb(52, 42, 26);
                            if (fearChanged)
                            {
                                UpdateUi();
                            }
                        }
                    }));
                }
            }
            catch
            {
                StockVerdictHelper.ApplyMarketTemperatureResult(false, 0m);
            }
        }

        private async Task RefreshEarningsScheduleAsync()
        {
            if (!_enableEarningsRadar) return;
            try
            {
                var snapshot = _portfolio.Items.ToList();
                var schedules = await EarningsRadarService.GetEarningsScheduleAsync(snapshot);
                if (!_enableEarningsRadar) return;
                foreach (var item in snapshot)
                {
                    var match = schedules.FirstOrDefault(x => x.StockCode.TrimStart('0') == item.StockCode.TrimStart('0'));
                    if (match != null)
                    {
                        item.EarningsDaysRemaining = match.DaysRemaining;
                        item.EarningsPeriodTitle = match.PeriodTitle;
                        item.EarningsAnnouncementDate = match.EarningsDate;
                    }
                }
                if (this.IsHandleCreated && !this.IsDisposed)
                {
                    this.BeginInvoke(new Action(() => UpdateEarningsRadarButtonBadge(schedules)));
                }
            }
            catch { }
        }

        private void UpdateEarningsRadarButtonBadge(List<EarningsScheduleItem> schedules = null)
        {
            if (_mnuEarningsRadar == null) return;
            if (!_enableEarningsRadar)
            {
                _mnuEarningsRadar.Text = "📅 실적발표 캘린더 && 어닝 레이더 (OFF)";
                _mnuEarningsRadar.ForeColor = SystemColors.GrayText;
                return;
            }

            int urgentCount = _portfolio.Items.Count(x => x.EarningsDaysRemaining.HasValue && x.EarningsDaysRemaining.Value >= 0 && x.EarningsDaysRemaining.Value <= 7);
            int minDays = _portfolio.Items
                .Where(x => x.EarningsDaysRemaining.HasValue && x.EarningsDaysRemaining.Value >= 0 && x.EarningsDaysRemaining.Value <= 7)
                .Select(x => x.EarningsDaysRemaining.Value)
                .DefaultIfEmpty(999)
                .Min();

            if (urgentCount > 0)
            {
                string badge = minDays == 0 ? "오늘!" : $"D-{minDays}";
                _mnuEarningsRadar.Text = $"📅 실적발표 캘린더 && 어닝 레이더 ({badge} · {urgentCount}건)";
                _mnuEarningsRadar.ForeColor = minDays <= 3 ? Color.FromArgb(200, 40, 40) : SystemColors.ControlText;
            }
            else
            {
                _mnuEarningsRadar.Text = "📅 실적발표 캘린더 && 어닝 레이더";
                _mnuEarningsRadar.ForeColor = SystemColors.ControlText;
            }
        }

        #endregion

        #region [Price Touch Alert Notifications]

        /// <summary>
        /// KRX 정규장 시간 여부 (한국 표준시 KST 평일 09:00 ~ 15:30). 사용자 윈도우 시간대와 무관하게 항상 KST 기준으로 판정합니다.
        /// </summary>
        private bool IsRegularMarketHours()
        {
            return StockVerdictHelper.IsRegularMarketHours(_activeMarket);
        }

        private bool IsMarketAlertAllowed()
        {
            return _activeMarket == MarketRegion.US ? _enableUsAlerts : _enableKrAlerts;
        }

        private void CheckAndDispatchPriceTouchAlerts()
        {
            if (_portfolio == null || !_portfolio.EnablePriceTouchAlert || _portfolio.Items.Count == 0) return;
            if (!IsRegularMarketHours() || !IsMarketAlertAllowed()) return;

            foreach (var item in _portfolio.Items.ToList())
            {
                if (item.CurrentPrice <= 0 || !item.IsPriceScrapeSuccess || item.IsAlertMuted) continue;

                var verdict = StockVerdictHelper.Evaluate(item);

                // ==========================================
                // 0. [공통] HTS 예약매수(신규/추가매수) 걸어둔 종목의 매수추천 탈락 즉시 경보
                // ==========================================
                if (item.IsReservedBuyOrderSet)
                {
                    if (verdict.CanBuy)
                    {
                        item.WasReservedBuyCancelAlerted = false;
                    }
                    else if (!item.WasReservedBuyCancelAlerted)
                    {
                        item.WasReservedBuyCancelAlerted = true;
                        StockHoldingItem cancelItem = item;
                        string reasonBadge = verdict.BadgeText;
                        decimal refBuy = cancelItem.RecommendedBuyPrice > 0m ? cancelItem.RecommendedBuyPrice : cancelItem.CurrentPrice;
                        if (this.IsHandleCreated && !this.IsDisposed)
                        {
                            this.BeginInvoke(new Action(() =>
                            {
                                StockToastNotification.ShowAlert(
                                    cancelItem.StockName,
                                    cancelItem.StockCode,
                                    cancelItem.CurrentPrice,
                                    refBuy,
                                    cancelItem.ChangeRate,
                                    ToastAlertType.ReservedBuyCancel,
                                    onClickAction: () => SelectAndFocusStock(cancelItem.StockCode),
                                    message: $"⚠️ [{cancelItem.StockName}] 매수추천 탈락({reasonBadge})! HTS 미체결 예약매수 취소 검토"
                                );
                            }));
                        }
                    }
                }

                // ==========================================
                // 1. 보유 종목 (Quantity > 0): 목표가/손절가/도달임박 감지
                // ==========================================
                if (!item.IsWatchlist)
                {
                    // (1) 목표가 계산 (1차 권고 목표가 우선 -> 20일 저항선)
                    decimal targetPrice = item.RecommendedTargetPrice > 0 ? item.RecommendedTargetPrice : item.ResistancePrice;
                    if (targetPrice > 0)
                    {
                        // 1-A. [사용자 요청 2] 목표가 1.5% 이내 도달 임박 사전 경보
                        decimal nearThreshold = targetPrice * 0.985m; // 1.5% 이내 접근
                        if (item.CurrentPrice >= nearThreshold && item.CurrentPrice < targetPrice)
                        {
                            if (!item.WasTargetNearAlerted && !item.WasTargetAlerted)
                            {
                                item.WasTargetNearAlerted = true;
                                StockHoldingItem nearItem = item;
                                decimal hitPrice = targetPrice;
                                if (this.IsHandleCreated && !this.IsDisposed)
                                {
                                    this.BeginInvoke(new Action(() =>
                                    {
                                        StockToastNotification.ShowAlert(
                                            nearItem.StockName,
                                            nearItem.StockCode,
                                            nearItem.CurrentPrice,
                                            hitPrice,
                                            nearItem.ChangeRate,
                                            ToastAlertType.TargetNear,
                                            onClickAction: () => SelectAndFocusStock(nearItem.StockCode),
                                            message: $"[{nearItem.StockName}] 목표가({MarketFormatHelper.Fmt(hitPrice)}) 1.5% 이내 도달 임박! 분할 익절 준비"
                                        );
                                    }));
                                }
                            }
                        }
                        else if (item.CurrentPrice < targetPrice * 0.97m)
                        {
                            item.WasTargetNearAlerted = false; // 충분히 멀어지면 재알림 가능
                        }

                        // 1-B. 목표가 100% 완전 도달 (익절 권고)
                        if (item.CurrentPrice >= targetPrice)
                        {
                            if (!item.WasTargetAlerted)
                            {
                                item.WasTargetAlerted = true;
                                StockHoldingItem targetItem = item;
                                decimal hitPrice = targetPrice;
                                if (this.IsHandleCreated && !this.IsDisposed)
                                {
                                    this.BeginInvoke(new Action(() =>
                                    {
                                        StockToastNotification.ShowAlert(
                                            targetItem.StockName,
                                            targetItem.StockCode,
                                            targetItem.CurrentPrice,
                                            hitPrice,
                                            targetItem.ChangeRate,
                                            ToastAlertType.TargetHit,
                                            onClickAction: () => SelectAndFocusStock(targetItem.StockCode)
                                        );
                                    }));
                                }
                            }
                        }
                        else if (item.CurrentPrice < targetPrice * 0.985m)
                        {
                            item.WasTargetAlerted = false;
                        }
                    }

                    // (2) 손절가 계산 (TechnicalIndicatorService에서 산출된 단일 손절가 SSOT 적용 — 평단가*0.93 왜곡 폴백 제거)
                    decimal stopPrice = item.TargetStopPrice > 0
                        ? item.TargetStopPrice
                        : (item.SupportPrice > 0 ? item.SupportPrice * 0.97m : 0m);
                    // [Muse CG-14] US 종목은 소수점 2자리 보존, KR은 정수 반올림
                    stopPrice = Math.Round(stopPrice, _activeMarket == MarketRegion.US ? 2 : 0);

                    // [이상 손절가 오발령 방지] 손절가가 현재가의 135%를 초과하는 비정상 수치(액면분할/통신오류 등)이면 알람 차단
                    if (!item.IsLongTermEtf && stopPrice > 0 && stopPrice <= item.CurrentPrice * 1.35m)
                    {
                        // 2-A. [사용자 요청 2] 손절가 1.5% 이내 접근 임박 사전 경보
                        decimal stopNearThreshold = stopPrice * 1.015m; // 손절선 +1.5% 이내 접근
                        if (item.CurrentPrice <= stopNearThreshold && item.CurrentPrice > stopPrice)
                        {
                            if (!item.WasStopNearAlerted && !item.WasStopAlerted)
                            {
                                item.WasStopNearAlerted = true;
                                StockHoldingItem nearStopItem = item;
                                decimal hitPrice = stopPrice;
                                if (this.IsHandleCreated && !this.IsDisposed)
                                {
                                    this.BeginInvoke(new Action(() =>
                                    {
                                        StockToastNotification.ShowAlert(
                                            nearStopItem.StockName,
                                            nearStopItem.StockCode,
                                            nearStopItem.CurrentPrice,
                                            hitPrice,
                                            nearStopItem.ChangeRate,
                                            ToastAlertType.StopNear,
                                            onClickAction: () => SelectAndFocusStock(nearStopItem.StockCode),
                                            message: $"[{nearStopItem.StockName}] 손절 방어선({MarketFormatHelper.Fmt(hitPrice)}) 1.5% 접근 경고! 지지 여부 주시"
                                        );
                                    }));
                                }
                            }
                        }
                        else if (item.CurrentPrice > stopPrice * 1.03m)
                        {
                            item.WasStopNearAlerted = false; // 반등하여 멀어지면 리셋
                        }

                        // 2-B. 손절선 100% 터치/이탈 (손절 방어 권고)
                        if (item.CurrentPrice <= stopPrice)
                        {
                            if (!item.WasStopAlerted)
                            {
                                item.WasStopAlerted = true;
                                StockHoldingItem stopItem = item;
                                decimal hitPrice = stopPrice;
                                if (this.IsHandleCreated && !this.IsDisposed)
                                {
                                    this.BeginInvoke(new Action(() => StockToastNotification.ShowAlert(
                                        stopItem.StockName, stopItem.StockCode, stopItem.CurrentPrice, hitPrice, stopItem.ChangeRate, ToastAlertType.StopHit,
                                        onClickAction: () => SelectAndFocusStock(stopItem.StockCode))));
                                }
                            }
                        }
                        else if (item.CurrentPrice > stopPrice * 1.015m)
                        {
                            item.WasStopAlerted = false;
                        }
                    }
                }
                // ==========================================
                // 2. 관심 종목 (IsWatchlist: 수량 0주): AI 1차 권고 매수가 도달 및 1.5% 도달임박 감지
                // ==========================================
                else
                {
                    // AI 인터락: C/F 등급이나 지뢰 종목은 가격이 떨어져도 매수 알림 원천 차단
                    if (verdict.CanBuy)
                    {
                        item.WasReservedBuyCancelAlerted = false; // 매수추천 유지·복귀 시 취소 경보 상태 리셋
                        decimal buyTarget = item.RecommendedBuyPrice > 0 ? item.RecommendedBuyPrice : item.SupportPrice;
                        if (buyTarget > 0)
                        {
                            // 2-A. [사용자 요청 2] 관심 종목 AI 권고 매수가 1.5% 이내 도달 임박 사전 알림
                            decimal buyNearThreshold = buyTarget * 1.015m; // 매수가 위 1.5% 이내 접근
                            if (item.CurrentPrice <= buyNearThreshold && item.CurrentPrice > buyTarget)
                            {
                                if (!item.WasBuyNearAlerted && !item.WasBuyAlerted)
                                {
                                    item.WasBuyNearAlerted = true;
                                    StockHoldingItem nearBuyItem = item;
                                    decimal hitBuy = buyTarget;
                                    if (this.IsHandleCreated && !this.IsDisposed)
                                    {
                                        this.BeginInvoke(new Action(() =>
                                        {
                                            StockToastNotification.ShowAlert(
                                                nearBuyItem.StockName,
                                                nearBuyItem.StockCode,
                                                nearBuyItem.CurrentPrice,
                                                hitBuy,
                                                nearBuyItem.ChangeRate,
                                                ToastAlertType.BuyNear,
                                                onClickAction: () => SelectAndFocusStock(nearBuyItem.StockCode),
                                                message: $"[{nearBuyItem.StockName}] AI 권고 매수가({MarketFormatHelper.Fmt(hitBuy)}) 1.5% 접근 임박! 분할 매수 준비"
                                            );
                                        }));
                                    }
                                }
                            }
                            else if (item.CurrentPrice > buyTarget * 1.03m)
                            {
                                item.WasBuyNearAlerted = false; // 가격이 다시 멀어지면 리셋
                            }

                            // 2-B. 매수가 100% 완전 도달 (진입 타점 권고)
                            if (item.CurrentPrice <= buyTarget)
                            {
                                if (!item.WasBuyAlerted)
                                {
                                    item.WasBuyAlerted = true;
                                    StockHoldingItem watchItem = item;
                                    decimal hitBuy = buyTarget;
                                    if (this.IsHandleCreated && !this.IsDisposed)
                                    {
                                        this.BeginInvoke(new Action(() => StockToastNotification.ShowAlert(
                                            watchItem.StockName, watchItem.StockCode, watchItem.CurrentPrice, hitBuy, watchItem.ChangeRate, ToastAlertType.BuyHit,
                                            onClickAction: () => SelectAndFocusStock(watchItem.StockCode))));
                                    }
                                }
                            }
                            else if (item.CurrentPrice > buyTarget * 1.015m)
                            {
                                item.WasBuyAlerted = false;
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// [옵션] 시세감지 주기마다 매수추천 주도주 자동 관심등록 · 매수금지(AvoidOrReduce) 관심종목 자동 제외.
        /// KR·US 양 시장 모두 지원하며, 스캔 대기 중 시장 전환/포트폴리오 교체 발생 시 해당 주기를 안전 폐기하고
        /// 리스트 변이는 반드시 UI 스레드에서 수행한다.
        /// </summary>
        private async Task RunAutoWatchlistReconcileIfEnabledAsync()
        {
            var startPortfolio = _portfolio;
            var startMarket = _activeMarket;
            if (startPortfolio == null || !startPortfolio.EnableAutoWatchlistReconcile) return;

            try
            {
                // KR·US 양 시장 모두 3분 RAM 캐시 + Single-Flight 재사용 (중복 HTTP 0건)
                List<MarketLeaderItem> leaders = await MarketLeaderRadarService
                    .ScanMarketLeadersAsync(forceRefresh: false, marketOverride: startMarket)
                    .ConfigureAwait(false);

                bool excludeEtf = MarketLeaderRadarDialog.SavedExcludeEtf;
                bool useMaxPrice = MarketLeaderRadarDialog.SavedUseMaxPrice;
                decimal maxPriceInput = 0m;
                if (useMaxPrice)
                {
                    decimal.TryParse(MarketLeaderRadarDialog.SavedMaxPriceManText, out maxPriceInput);
                }

                // [Muse AS] 스캔 대기 후 시장 전환·수동 편집 경합 방지: UI 스레드에서 동일 포트폴리오·시장 검증 후 변이 수행
                Action applyOnUiThread = () =>
                {
                    if (this.IsDisposed) return;
                    if (!ReferenceEquals(_portfolio, startPortfolio) || _activeMarket != startMarket || !_portfolio.EnableAutoWatchlistReconcile)
                    {
                        return;
                    }

                    var result = WatchlistAutoReconcileService.Reconcile(
                        _portfolio,
                        leaders,
                        startMarket,
                        excludeEtf,
                        useMaxPrice,
                        maxPriceInput);

                    if (result.HasChanges)
                    {
                        SavePortfolio();
                        // 신규 자동 등록된 매수추천 종목은 스캔 단계의 실제 NewsScore·TimingBadge를 유지한 채 source="portfolio_auto"로 기록
                        RecordBuyRecommendationsSnapshot();
                        UpdateUi();
                        if (leaders != null && leaders.Count > 0)
                        {
                            UpdateBulkManageBlinkFromLeaders(leaders);
                        }

                        string headline = $"🔄 시세감지 자동 정리 (+{result.AddedItems.Count} / -{result.RemovedItems.Count})";
                        var parts = new List<string>();
                        if (result.AddedItems.Count > 0)
                        {
                            parts.Add($"등록: {string.Join(", ", result.AddedItems.Take(3).Select(x => x.StockName))}{(result.AddedItems.Count > 3 ? $" 외 {result.AddedItems.Count - 3}" : "")}");
                        }
                        if (result.RemovedItems.Count > 0)
                        {
                            parts.Add($"제외: {string.Join(", ", result.RemovedItems.Take(3).Select(x => x.StockName))}{(result.RemovedItems.Count > 3 ? $" 외 {result.RemovedItems.Count - 3}" : "")}");
                        }
                        if (result.ProtectedReservedBuyCount > 0)
                        {
                            parts.Add($"예약매수 {result.ProtectedReservedBuyCount}건 보호");
                        }
                        string subText = string.Join(" | ", parts);

                        if (IsMarketAlertAllowed())
                        {
                            StockToastNotification.ShowAlert(
                                "관심종목 자동정리",
                                string.Empty,
                                0m,
                                0m,
                                0m,
                                ToastAlertType.WatchlistReconciled,
                                onClickAction: () => BringHostWindowToFront(),
                                message: headline,
                                subText: subText);
                        }
                    }
                    else if (leaders != null && leaders.Count > 0)
                    {
                        UpdateBulkManageBlinkFromLeaders(leaders);
                    }
                };

                if (this.IsHandleCreated && !this.IsDisposed)
                {
                    if (this.InvokeRequired)
                    {
                        this.Invoke(applyOnUiThread);
                    }
                    else
                    {
                        applyOnUiThread();
                    }
                }
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "StockAdvisorControl.RunAutoWatchlistReconcileIfEnabledAsync");
            }
        }

        private async Task CheckAndDispatchLeaderRadarAlertsAsync()
        {
            if (_portfolio == null || !_portfolio.EnableLeaderRadarAutoAlert) return;
            if (!IsRegularMarketHours() || !IsMarketAlertAllowed()) return;

            try
            {
                var portfolioCodes = new HashSet<string>(_portfolio.Items.ToList().Select(x => x.StockCode.TrimStart('0')), StringComparer.OrdinalIgnoreCase);
                var leaders = await MarketLeaderRadarService.ScanMarketLeadersAsync(forceRefresh: false).ConfigureAwait(false);
                if (leaders == null || leaders.Count == 0) return;

                if (this.IsHandleCreated && !this.IsDisposed)
                {
                    this.BeginInvoke(new Action(() => UpdateBulkManageBlinkFromLeaders(leaders)));
                }

                // 주도주 레이더 가격 상한 필터(KR: 만원 단위, US: 달러 단위) 동기화 적용
                decimal maxPriceLimit = 0m;
                if (MarketLeaderRadarDialog.SavedUseMaxPrice &&
                    decimal.TryParse((MarketLeaderRadarDialog.SavedMaxPriceManText ?? string.Empty).Trim(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal parsedMax) &&
                    parsedMax > 0m)
                {
                    maxPriceLimit = _activeMarket == MarketRegion.US ? parsedMax : parsedMax * 10000m;
                }

                int newAlertCount = 0;

                foreach (var leader in leaders)
                {
                    if (string.IsNullOrEmpty(leader.StockCode) || leader.CurrentPrice <= 0 || leader.RecommendedBuyPrice <= 0) continue;
                    // ETF/ETN 종목은 노이즈 방지를 위해 자동 알림 대상에서 제외
                    if (leader.IsEtf) continue;
                    // 가격 상한 필터 적용 (설정된 상한 초과 종목 자동 알림 제외)
                    if (maxPriceLimit > 0m && leader.CurrentPrice > maxPriceLimit) continue;
                    // [급락 인터락] 당일 -4% 초과 급락 종목은 자동 매수 알림 대상에서 원천 차단
                    if (leader.ChangeRate <= -4.0m) continue;
                    // [종목평가 단일 기준 인터락] 종합 6점 미만(C/F등급), 지뢰 탐지, 또는 종목평가 매수 불가(CanBuy == false) 종목은 매수가 알림 원천 차단
                    if (!leader.CanBuy || leader.FinalScore < 6 || leader.HasCriticalLandmine) continue;

                    string normCode = leader.StockCode.TrimStart('0');
                    if (portfolioCodes.Contains(normCode)) continue;

                    bool isBuyStrategy = leader.IsGoldenPullback || leader.IsOversoldBounce;
                    if (isBuyStrategy && leader.CurrentPrice <= leader.RecommendedBuyPrice)
                    {
                        bool shouldAlert = false;
                        lock (_alertedRadarCodes)
                        {
                            if (!_alertedRadarCodes.Contains(normCode)) { _alertedRadarCodes.Add(normCode); shouldAlert = true; }
                        }

                        if (shouldAlert)
                        {
                            newAlertCount++;
                            var target = leader;
                            decimal buyP = target.RecommendedBuyPrice;
                            decimal tgtP = target.RecommendedTargetPrice;
                            decimal stpP = target.TargetStopPrice > 0m
                                ? target.TargetStopPrice
                                : (target.SupportPrice > 0m ? Math.Round(target.SupportPrice * 0.97m, 0) : 0m);
                            decimal baseP = buyP > 0m ? buyP : target.CurrentPrice;

                            string tgtStr = tgtP > 0m
                                ? (baseP > 0m ? $"{MarketFormatHelper.Fmt(tgtP)} ({(tgtP - baseP) / baseP * 100m:+0.0;-0.0}%)" : $"{MarketFormatHelper.Fmt(tgtP)}")
                                : "미산출";
                            string stpStr = stpP > 0m
                                ? (baseP > 0m ? $"{MarketFormatHelper.Fmt(stpP)} ({(stpP - baseP) / baseP * 100m:+0.0;-0.0}%)" : $"{MarketFormatHelper.Fmt(stpP)}")
                                : "미산출";
                            string radarMsg = $"[주도주 레이더 {target.FinalScore}점] 매수추천가 {MarketFormatHelper.Fmt(buyP)} | 이익목표가 {tgtStr} | 손절가 {stpStr}";

                            if (this.IsHandleCreated && !this.IsDisposed)
                            {
                                this.BeginInvoke(new Action(() =>
                                {
                                    StockToastNotification.ShowAlert(
                                        target.StockName, target.StockCode, target.CurrentPrice, target.RecommendedBuyPrice, target.ChangeRate, ToastAlertType.BuyHit,
                                        onClickAction: () =>
                                        {
                                            BringHostWindowToFront();
                                            ShowMarketLeaderRadarDialog(target.StockCode);
                                        },
                                        message: radarMsg);
                                }));
                            }
                            if (newAlertCount >= 3) break;
                        }
                    }
                    else if (leader.CurrentPrice > leader.RecommendedBuyPrice * 1.015m)
                    {
                        lock (_alertedRadarCodes) { _alertedRadarCodes.Remove(normCode); }
                    }
                }
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "StockAdvisorControl.CheckAndDispatchLeaderRadarAlertsAsync");
            }
        }

        public Action RequestHostActivate { get; set; }

        private void BringHostWindowToFront()
        {
            if (RequestHostActivate != null)
            {
                RequestHostActivate();
                return;
            }

            Form form = this.FindForm();
            if (form != null)
            {
                if (!form.Visible) form.Show();
                if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
                form.BringToFront();
                form.Activate();
            }
        }

        private void SelectAndFocusStock(string code)
        {
            if (string.IsNullOrEmpty(code)) return;
            try
            {
                BringHostWindowToFront();

                if (_lvStocks == null || _lvStocks.IsDisposed) return;

                string normCode = code.TrimStart('0');
                var matchedItem = _portfolio?.Items?.FirstOrDefault(x => x.StockCode.TrimStart('0').Equals(normCode, StringComparison.OrdinalIgnoreCase));
                if (matchedItem == null) { ShowMarketLeaderRadarDialog(code); return; }

                if ((_filterMode == StockFilterMode.HoldingOnly && matchedItem.IsWatchlist) ||
                    (_filterMode == StockFilterMode.WatchlistOnly && !matchedItem.IsWatchlist) ||
                    (_filterMode == StockFilterMode.BuyRecommendedOnly && !StockVerdictHelper.Evaluate(matchedItem).CanBuy) ||
                    (_filterMode == StockFilterMode.BrokerUnsetOnly && (matchedItem.IsWatchlist || matchedItem.IsBrokerOrderSet)) ||
                    (_filterMode == StockFilterMode.PlungeOnly && (!matchedItem.IsPriceScrapeSuccess || matchedItem.ChangeRate > StockVerdictHelper.PlungeThresholdPercent)))
                {
                    SetFilterMode(StockFilterMode.All);
                }

                foreach (ListViewItem lvi in _lvStocks.Items)
                {
                    if (lvi.Tag is StockHoldingItem itm && itm.StockCode.TrimStart('0').Equals(normCode, StringComparison.OrdinalIgnoreCase))
                    {
                        _lvStocks.SelectedItems.Clear();
                        lvi.Selected = true;
                        lvi.EnsureVisible();
                        _lvStocks.Focus();
                        UpdateDetailPanel(itm);
                        break;
                    }
                }
            }
            catch (Exception ex) { LogManager.LogException(ex, LogManager.Level.Warning, "StockAdvisorControl.SelectAndFocusStock"); }
        }

        #endregion
    }
}

