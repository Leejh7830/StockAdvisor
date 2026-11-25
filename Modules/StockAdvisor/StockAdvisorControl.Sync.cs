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

            try
            {
                var priceTask = RefreshPricesInternalAsync();
                var intelTask = GlobalMarketPollerService.FetchMarketIntelAsync();
                await Task.WhenAll(priceTask, intelTask);

                UpdateMacroTicker(intelTask.Result);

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

                SavePortfolio();
                UpdateUi();
                _ = RefreshMarketThermometerAsync();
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
                            var priceDto = await NaverStockPriceService.FetchPriceAsync(item.StockCode);
                            if (priceDto.IsSuccess)
                            {
                                item.IsPriceScrapeSuccess = true;
                                item.ScrapeErrorMessage = string.Empty;
                                item.LastScrapedTime = priceDto.ScrapedAt;
                                item.CurrentPrice = priceDto.CurrentPrice;
                                item.ChangeRate = priceDto.ChangeRate;
                                item.ChangePrice = priceDto.ChangePrice;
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
                            var indTask = TechnicalIndicatorService.AnalyzeIndicatorsAsync(item.StockCode, item.CurrentPrice);
                            var intelTask = StockIntelligenceService.AnalyzeAsync(item.StockCode);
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
                                        if (IsRegularMarketHours(DateTime.Now) && this.IsHandleCreated && !this.IsDisposed)
                                        {
                                            this.BeginInvoke(new Action(() =>
                                            {
                                                StockToastNotification.ShowAlert(
                                                    alertItm.StockName,
                                                    alertItm.StockCode,
                                                    alertItm.CurrentPrice,
                                                    chgTarget,
                                                    alertItm.ChangeRate,
                                                    ToastAlertType.TargetChanged,
                                                    onClickAction: () => SelectAndFocusStock(alertItm.StockCode),
                                                    message: $"[{alertItm.StockName}] AI 익절가 변경: {prevT:N0}원 ➔ {chgTarget:N0}원 (MTS 정정 권고)"
                                                );
                                            }));
                                        }
                                        item.LastDiagnosedTargetPrice = newTarget;
                                    }
                                    else if (item.LastDiagnosedTargetPrice <= 0)
                                    {
                                        item.LastDiagnosedTargetPrice = newTarget;
                                    }

                                    if (!item.IsLongTermEtf && item.LastDiagnosedStopPrice > 0 && newStop > 0 && Math.Abs(newStop - item.LastDiagnosedStopPrice) / item.LastDiagnosedStopPrice >= 0.015m)
                                    {
                                        decimal chgStop = newStop;
                                        decimal prevS = item.LastDiagnosedStopPrice;
                                        StockHoldingItem alertItm = item;
                                        if (IsRegularMarketHours(DateTime.Now) && this.IsHandleCreated && !this.IsDisposed)
                                        {
                                            this.BeginInvoke(new Action(() =>
                                            {
                                                StockToastNotification.ShowAlert(
                                                    alertItm.StockName,
                                                    alertItm.StockCode,
                                                    alertItm.CurrentPrice,
                                                    chgStop,
                                                    alertItm.ChangeRate,
                                                    ToastAlertType.StopChanged,
                                                    onClickAction: () => SelectAndFocusStock(alertItm.StockCode),
                                                    message: $"[{alertItm.StockName}] AI 손절가 변경: {prevS:N0}원 ➔ {chgStop:N0}원 (MTS 정정 권고)"
                                                );
                                            }));
                                        }
                                        item.LastDiagnosedStopPrice = newStop;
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

                            // 수급 및 지뢰 탐지 지표 반영
                            item.MajorSupplyBadge = intel.SupplyBadge;
                            item.MajorSupplyDetail = intel.SupplyDetail;
                            item.LandmineBadge = intel.LandmineBadge;
                            item.LandmineDetail = intel.LandmineDetail;
                            item.HasCriticalLandmine = intel.HasCriticalLandmine;
                            item.DebtRatio = intel.DebtRatio;
                            item.ConsecutiveLossYears = intel.ConsecutiveLossYears;

                            // 4대 정통 퀀트 팩터 단일 산출기 적용 (지표 수집 성공 시 또는 최초 미산출 시에만 갱신)
                            if (ind.IsSuccess || item.FinalScore <= 0)
                            {
                                int preservedAiNewsScore = 0;
                                if (item.LastDiagnosis != null &&
                                    !item.LastDiagnosis.IsFallbackRule &&
                                    item.LastDiagnosis.NewsScore > 0 &&
                                    (DateTime.Now - item.LastDiagnosis.DiagnosedAt).TotalHours <= 24.0)
                                {
                                    preservedAiNewsScore = item.LastDiagnosis.NewsScore;
                                }

                                var unifiedScore = StockIntelligenceService.CalculateUnifiedScores(
                                    ind,
                                    intel,
                                    preservedAiNewsScore);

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

            try
            {
                // 1. 최신 시세 갱신 및 글로벌 지표 병렬 수집
                var priceTask = RefreshPricesInternalAsync();
                var intelTask = GlobalMarketPollerService.FetchMarketIntelAsync();
                await Task.WhenAll(priceTask, intelTask);

                var marketIntel = intelTask.Result;
                UpdateMacroTicker(marketIntel);

                // 2. AI 리스크 진단 실행 (글로벌 매크로 스냅샷 주입)
                var diagResult = await GeminiRiskAdvisorService.DiagnosePortfolioAsync(_portfolio.Items, marketIntel);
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

                            matched.LastDiagnosis = itemDiag;
                            matched.NewsScore = itemDiag.NewsScore;
                            matched.FinalScore = itemDiag.FinalScore;
                        }
                    }

                    SavePortfolio();
                    UpdateUi();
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
                bool needTimer = (_portfolio != null) && (_portfolio.AutoPriceSyncEnabled || _portfolio.AutoAiDiagnosisEnabled || _portfolio.EnablePriceTouchAlert || _portfolio.EnableLeaderRadarAutoAlert);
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
            if (_portfolio.Items.Count == 0 && !_portfolio.EnableLeaderRadarAutoAlert) return;
            if (_isAiDiagnosing || _isRefreshingPrice) return;

            Form parentForm = this.FindForm();
            bool isMinimizedOrHidden = (parentForm == null || !parentForm.Visible || parentForm.WindowState == FormWindowState.Minimized);
            bool isControlVisible = this.Visible && !isMinimizedOrHidden;
            bool anyAlertEnabled = _portfolio.EnablePriceTouchAlert || _portfolio.EnableLeaderRadarAutoAlert;

            // 창이 비활성 상태이고 백그라운드 가격 도달/레이더 감시도 꺼져 있다면 즉시 패스
            if (!isControlVisible && (!isMinimizedOrHidden || !anyAlertEnabled))
            {
                return;
            }

            DateTime now = DateTime.Now;

            // [초절전 백그라운드 감시 모드] 메인 창이 최소화/트레이 상태일 때 (GDI+/UI 렌더링 0, CPU 0%)
            if (isMinimizedOrHidden && anyAlertEnabled)
            {
                int intervalMin = Math.Max(1, _portfolio.PriceSyncIntervalMinutes);
                if (_lastAutoPriceSyncTime == DateTime.MinValue || now - _lastAutoPriceSyncTime >= TimeSpan.FromMinutes(intervalMin))
                {
                    _lastAutoPriceSyncTime = now;
                    await RunBackgroundPriceCheckAsync();
                }
                return;
            }

            // [포그라운드 일반 동기화 모드]
            // 1. AI 참모 진단 주기 체크 (AI 진단 내부에 시세 갱신이 포함되므로 우선 처리)
            if (_portfolio.AutoAiDiagnosisEnabled && _portfolio.AiDiagnosisIntervalMinutes > 0)
            {
                if (_lastAutoAiDiagnoseTime == DateTime.MinValue)
                {
                    _lastAutoAiDiagnoseTime = now;
                }
                else if (now - _lastAutoAiDiagnoseTime >= TimeSpan.FromMinutes(_portfolio.AiDiagnosisIntervalMinutes))
                {
                    _lastAutoAiDiagnoseTime = now;
                    _lastAutoPriceSyncTime = now;
                    await RunAiDiagnosisAsync(isSilent: true);
                    return;
                }
            }

            // 2. 실시간 시세 동기화 및 가격 도달/주도주 레이더 감시 주기 체크
            if ((_portfolio.AutoPriceSyncEnabled || anyAlertEnabled) && _portfolio.PriceSyncIntervalMinutes > 0)
            {
                // [9시 장 개장 즉시 감지 인터락] 9:00:00~9:01:30 사이 장 개장 첫 시세를 딜레이 없이 0초 만에 즉시 동기화!
                if (now.Hour == 9 && now.Minute <= 1 && !_hasTriggeredMarketOpenSync)
                {
                    _hasTriggeredMarketOpenSync = true;
                    _lastAutoPriceSyncTime = now;
                    await RefreshPricesAsync();
                    return;
                }
                if (now.Hour != 9) _hasTriggeredMarketOpenSync = false;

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
                // UI 렌더링과 차트 그리기를 건너뛰고 오직 초경량 백그라운드 HTTP 시세 수집 및 가격 터치 판정만 수행
                await RefreshPricesInternalAsync();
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
                var res = await MarketThermometerService.GetMarketTemperatureAsync().ConfigureAwait(false);
                _marketTemperature = res;

                bool prevFear = StockVerdictHelper.IsFearDefenseMode;
                if (res != null && res.IsSuccess)
                {
                    StockVerdictHelper.CurrentMarketTemperature = res.Temperature;
                }
                bool fearChanged = (prevFear != StockVerdictHelper.IsFearDefenseMode);

                if (this.IsHandleCreated && !this.IsDisposed)
                {
                    this.BeginInvoke(new Action(() =>
                    {
                        if (_lblMarketThermometer == null) return;
                        if (res != null && res.IsSuccess)
                        {
                            bool isFear = res.Temperature < 34.5m;
                            _lblMarketThermometer.Text = isFear ? $"{res.BadgeText} · 방어" : res.BadgeText;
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
                                else if (_portfolio.WasInFearMarket && res.Temperature >= 35.5m)
                                {
                                    string todayKey = DateTime.Today.ToString("yyyy-MM-dd");
                                    if (_portfolio.LastReEntryAlertDate != todayKey)
                                    {
                                        _portfolio.WasInFearMarket = false;
                                        _portfolio.LastReEntryAlertDate = todayKey;
                                        SavePortfolio();

                                        string reEntryMsg =
                                            $"🟢 [하락장 진정 — 분할 재진입 시그널]\n" +
                                            $"• 시장 체온이 공포(34.5℃ 미만)에서 {res.Temperature:F1}℃로 회복되었습니다.\n" +
                                            $"• 보유 현금의 20~30%부터 우량주(A·B등급 눌림목) 단계적 분할 재진입을 검토하세요.";

                                        ToastNotification.Show(reEntryMsg, "하락장 진정 · 재진입 시그널", ToastIcon.Success);

                                        if (_portfolio.EnableMobilePushAlert &&
                                            !string.IsNullOrWhiteSpace(_portfolio.TelegramBotToken) &&
                                            !string.IsNullOrWhiteSpace(_portfolio.TelegramChatId))
                                        {
                                            _ = MobilePushAlertService.SendTelegramAsync(_portfolio.TelegramBotToken, _portfolio.TelegramChatId, reEntryMsg);
                                        }
                                    }
                                }
                            }
                        }
                        else
                        {
                            _lblMarketThermometer.Text = "체온 대기";
                            _lblMarketThermometer.ForeColor = Color.FromArgb(180, 190, 210);
                            _lblMarketThermometer.BackColor = Color.FromArgb(28, 36, 50);
                        }
                    }));
                }
            }
            catch { }
        }

        private async Task RefreshEarningsScheduleAsync()
        {
            try
            {
                var snapshot = _portfolio.Items.ToList();
                var schedules = await EarningsRadarService.GetEarningsScheduleAsync(snapshot);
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
            if (_btnEarningsRadar == null) return;

            int urgentCount = _portfolio.Items.Count(x => x.EarningsDaysRemaining.HasValue && x.EarningsDaysRemaining.Value >= 0 && x.EarningsDaysRemaining.Value <= 7);
            int minDays = _portfolio.Items
                .Where(x => x.EarningsDaysRemaining.HasValue && x.EarningsDaysRemaining.Value >= 0 && x.EarningsDaysRemaining.Value <= 7)
                .Select(x => x.EarningsDaysRemaining.Value)
                .DefaultIfEmpty(999)
                .Min();

            if (urgentCount > 0)
            {
                string badge = minDays == 0 ? "오늘!" : $"D-{minDays}";
                _earningsRadarButtonText = $"실적발표 {badge}";
                if (minDays == 0)
                {
                    _btnEarningsRadar.BackColor = Color.FromArgb(58, 20, 28);
                    _btnEarningsRadar.FlatAppearance.BorderColor = Color.FromArgb(255, 80, 80);
                    _btnEarningsRadar.ForeColor = Color.FromArgb(255, 120, 120);
                }
                else if (minDays <= 3)
                {
                    _btnEarningsRadar.BackColor = Color.FromArgb(48, 28, 16);
                    _btnEarningsRadar.FlatAppearance.BorderColor = Color.FromArgb(255, 160, 50);
                    _btnEarningsRadar.ForeColor = Color.FromArgb(255, 200, 100);
                }
                else
                {
                    _btnEarningsRadar.BackColor = Color.FromArgb(42, 34, 18);
                    _btnEarningsRadar.FlatAppearance.BorderColor = Color.FromArgb(255, 215, 64);
                    _btnEarningsRadar.ForeColor = Color.FromArgb(255, 235, 150);
                }
                _btnEarningsRadar.Invalidate();
            }
            else
            {
                _earningsRadarButtonText = "실적발표";
                _btnEarningsRadar.BackColor = Color.FromArgb(42, 24, 46);
                _btnEarningsRadar.FlatAppearance.BorderColor = Color.FromArgb(210, 110, 255);
                _btnEarningsRadar.ForeColor = Color.FromArgb(245, 225, 255);
                _btnEarningsRadar.Invalidate();
            }
        }

        #endregion

        #region [Price Touch Alert Notifications]

        /// <summary>
        /// KRX 정규장 시간 여부 (평일 09:00 ~ 15:30). 정규장 외(프리/애프터마켓·주말)에는 시세 갱신·AI 진단만 수행하고 알람은 차단합니다.
        /// </summary>
        private static bool IsRegularMarketHours(DateTime now)
        {
            if (now.DayOfWeek == DayOfWeek.Saturday || now.DayOfWeek == DayOfWeek.Sunday) return false;
            var t = now.TimeOfDay;
            return t >= TimeSpan.FromHours(9) && t <= TimeSpan.FromMinutes(15 * 60 + 30);
        }

        private void CheckAndDispatchPriceTouchAlerts()
        {
            if (_portfolio == null || !_portfolio.EnablePriceTouchAlert || _portfolio.Items.Count == 0) return;
            if (!IsRegularMarketHours(DateTime.Now)) return;

            foreach (var item in _portfolio.Items.ToList())
            {
                if (item.CurrentPrice <= 0 || !item.IsPriceScrapeSuccess || item.IsAlertMuted) continue;

                var verdict = StockVerdictHelper.Evaluate(item);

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
                                            message: $"[{nearItem.StockName}] 목표가({hitPrice:N0}원) 1.5% 이내 도달 임박! 분할 익절 준비"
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
                    stopPrice = Math.Round(stopPrice, 0);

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
                                            message: $"[{nearStopItem.StockName}] 손절 방어선({hitPrice:N0}원) 1.5% 접근 경고! 지지 여부 주시"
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
                                                message: $"[{nearBuyItem.StockName}] AI 권고 매수가({hitBuy:N0}원) 1.5% 접근 임박! 분할 매수 준비"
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

        private async Task CheckAndDispatchLeaderRadarAlertsAsync()
        {
            if (_portfolio == null || !_portfolio.EnableLeaderRadarAutoAlert) return;
            if (!IsRegularMarketHours(DateTime.Now)) return;

            try
            {
                var portfolioCodes = new HashSet<string>(_portfolio.Items.ToList().Select(x => x.StockCode.TrimStart('0')), StringComparer.OrdinalIgnoreCase);
                var leaders = await MarketLeaderRadarService.ScanMarketLeadersAsync(forceRefresh: false).ConfigureAwait(false);
                if (leaders == null || leaders.Count == 0) return;

                int newAlertCount = 0;

                foreach (var leader in leaders)
                {
                    if (string.IsNullOrEmpty(leader.StockCode) || leader.CurrentPrice <= 0 || leader.RecommendedBuyPrice <= 0) continue;
                    // ETF/ETN 종목은 노이즈 방지를 위해 자동 알림 대상에서 제외
                    if (leader.IsEtf) continue;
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
                                        });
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

