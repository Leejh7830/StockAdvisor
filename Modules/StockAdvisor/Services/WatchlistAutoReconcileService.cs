using System;
using System.Collections.Generic;
using System.Linq;
using GateHelper.StockAdvisor.Models;

namespace GateHelper.StockAdvisor.Services
{
    public class WatchlistAutoReconcileResult
    {
        public bool SkippedDueToIncompleteScan { get; set; }
        public bool SkippedRemoveDueToIncompletePrices { get; set; }
        public List<StockHoldingItem> AddedItems { get; set; } = new List<StockHoldingItem>();
        public List<StockHoldingItem> RemovedItems { get; set; } = new List<StockHoldingItem>();
        public int ProtectedReservedBuyCount { get; set; }
        public int SkippedCooldownCount { get; set; }
        public bool HasChanges => AddedItems.Count > 0 || RemovedItems.Count > 0;
    }

    /// <summary>
    /// 시세 감지 주기마다 미등록 매수추천 주도주를 관심종목에 자동 등록하고,
    /// 매수금지(AvoidOrReduce) 관심종목을 자동 제외하는 순수 정량 정리 엔진.
    /// - 보유 종목(Quantity > 0) 및 HTS 예약매수 체크(IsReservedBuyOrderSet) 관심종목은 절대 제외하지 않음
    /// - 불완전 스캔/시세 실패 시 오작동 방어(해당 주기 건너뜀)
    /// - 같은 거래일 내 자동 제외된 종목은 당일 재자동등록 쿨다운으로 경계 핑퐁 차단
    /// </summary>
    public static class WatchlistAutoReconcileService
    {
        private static readonly object _lock = new object();
        private static readonly HashSet<string> _removedTodayKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static void ResetCooldownForTesting()
        {
            lock (_lock)
            {
                _removedTodayKeys.Clear();
            }
        }

        /// <summary>
        /// 해당 종목이 오늘(거래일 기준) 자동 제외되어 당일 재자동등록 쿨다운 상태인지 여부를 반환합니다.
        /// (일괄관리 버튼 깜빡임 판정에서 쿨다운 스킵 종목을 제외하는 데 사용)
        /// </summary>
        public static bool IsInCooldown(MarketRegion market, string stockCode, DateTime? marketDateOverride = null)
        {
            if (string.IsNullOrWhiteSpace(stockCode)) return false;
            DateTime marketDate = marketDateOverride ?? (market == MarketRegion.US ? StockVerdictHelper.UsNow : StockVerdictHelper.KstNow);
            string key = BuildCooldownKey(market, stockCode, marketDate);
            lock (_lock)
            {
                return _removedTodayKeys.Contains(key);
            }
        }

        /// <summary>
        /// [Muse BM] 당일 한정 예약매수 체크(IsReservedBuyOrderSet) 장 마감 후 자동 초기화.
        /// - KR: 15:30 KST 이후 마감 / US: 16:00 ET 이후 마감, 주말·휴장일 포함
        /// - 체크 거래일(ReservedBuyOrderMarketDate)이 지난 거래일이거나 당일 장 마감 이후면 조용히 초기화
        /// - 날짜가 비어 있는 구버전 체크는 현재 정규장 중이면 오늘 날짜로 스탬프(당일 유지 후 마감 초기화), 장외면 즉시 초기화
        /// - 보유종목 수량·평단·자동청산 체크(IsBrokerOrderSet)·성적표는 일절 건드리지 않음
        /// </summary>
        public static int ResetExpiredReservedBuyOrders(PortfolioData portfolio, MarketRegion market, DateTime? marketNowOverride = null)
        {
            if (portfolio?.Items == null || portfolio.Items.Count == 0) return 0;

            DateTime marketNow = marketNowOverride ?? (market == MarketRegion.US ? StockVerdictHelper.UsNow : StockVerdictHelper.KstNow);
            string todayStr = marketNow.ToString("yyyy-MM-dd");
            bool isWeekendOrHoliday = marketNow.DayOfWeek == DayOfWeek.Saturday ||
                                      marketNow.DayOfWeek == DayOfWeek.Sunday ||
                                      (market == MarketRegion.KR && StockVerdictHelper.IsKrxHoliday(marketNow));
            bool isAfterClose = market == MarketRegion.US
                ? (marketNow.Hour >= 16)
                : (marketNow.Hour > 15 || (marketNow.Hour == 15 && marketNow.Minute >= 30));
            bool isBeforeOpen = market == MarketRegion.US
                ? (marketNow.Hour < 9 || (marketNow.Hour == 9 && marketNow.Minute < 30))
                : (marketNow.Hour < 9);
            bool isRegularSession = !isWeekendOrHoliday && !isBeforeOpen && !isAfterClose;

            int resetCount = 0;
            foreach (var item in portfolio.Items)
            {
                if (item == null || !item.IsReservedBuyOrderSet) continue;

                string savedDate = (item.ReservedBuyOrderMarketDate ?? string.Empty).Trim();
                bool shouldReset = false;

                if (string.IsNullOrEmpty(savedDate))
                {
                    if (isRegularSession)
                    {
                        // 구버전(날짜 미기록) 체크가 정규장 중에 로드된 경우 오늘 거래일로 승격해 마감 시점에 정리
                        item.ReservedBuyOrderMarketDate = todayStr;
                    }
                    else
                    {
                        // 장외·마감·주말에 발견된 날짜 없는 구버전 체크는 어제 잔재로 간주해 즉시 정리
                        shouldReset = true;
                    }
                }
                else if (!string.Equals(savedDate, todayStr, StringComparison.Ordinal))
                {
                    // 지난 거래일 체크 -> 즉시 초기화
                    shouldReset = true;
                }
                else if (isAfterClose || isWeekendOrHoliday)
                {
                    // 당일 체크였으나 해당 시장 정규장이 마감됨 -> 초기화
                    shouldReset = true;
                }

                if (shouldReset)
                {
                    item.IsReservedBuyOrderSet = false;
                    item.WasReservedBuyCancelAlerted = false;
                    item.ReservedBuyOrderMarketDate = string.Empty;
                    resetCount++;
                }
            }

            return resetCount;
        }

        /// <summary>
        /// [Muse CD] 갭 하락 체결 시에도 원래 손절선과 체결가 중 높은 쪽을 회복 기준가로 산출합니다.
        /// </summary>
        public static decimal ComputeStopLossRecoveryPrice(StockHoldingItem item, decimal exitPrice, MarketRegion market)
        {
            if (item == null) return Math.Max(0m, exitPrice);
            decimal effectiveStop = item.TargetStopPrice > 0m
                ? item.TargetStopPrice
                : (item.SupportPrice > 0m ? Math.Round(item.SupportPrice * 0.97m, market == MarketRegion.US ? 2 : 0) : 0m);
            return Math.Max(exitPrice, effectiveStop);
        }

        /// <summary>
        /// [Muse CD / CG-16] 보유 종목이 수정(수량 0)·삭제·매도될 때 지정 가격(현재가 또는 체결가)이 손절선 +1% 이내인지 판정합니다.
        /// </summary>
        public static bool ShouldRecordImplicitStopLossAtPrice(StockHoldingItem item, decimal exitPrice, MarketRegion market)
        {
            if (item == null || exitPrice <= 0m) return false;
            decimal effectiveStop = item.TargetStopPrice > 0m
                ? item.TargetStopPrice
                : (item.SupportPrice > 0m ? Math.Round(item.SupportPrice * 0.97m, market == MarketRegion.US ? 2 : 0) : 0m);
            return effectiveStop > 0m && exitPrice <= effectiveStop * 1.01m;
        }

        /// <summary>
        /// [Muse CD] 보유 종목이 수정(수량 0) 또는 삭제될 때 현재가가 손절선 +1% 이내인지 판정합니다.
        /// </summary>
        public static bool ShouldRecordImplicitStopLoss(StockHoldingItem item, MarketRegion market)
        {
            return item != null && ShouldRecordImplicitStopLossAtPrice(item, item.CurrentPrice, market);
        }

        private static string NormalizeCode(string code)
        {
            string trimmed = (code ?? string.Empty).Trim();
            string noZero = trimmed.TrimStart('0');
            return string.IsNullOrEmpty(noZero) ? trimmed : noZero;
        }

        private static string BuildCooldownKey(MarketRegion market, string stockCode, DateTime marketDate)
        {
            string mkt = market == MarketRegion.US ? "US" : "KR";
            return $"{mkt}:{NormalizeCode(stockCode)}:{marketDate:yyyy-MM-dd}";
        }

        /// <summary>
        /// 포트폴리오와 주도주 스캔 결과를 대조해 자동 등록·자동 제외를 1주기 수행합니다.
        /// (옵션이 꺼져 있거나 null이면 아무 작업도 하지 않음)
        /// </summary>
        public static WatchlistAutoReconcileResult Reconcile(
            PortfolioData portfolio,
            List<MarketLeaderItem> leaders,
            MarketRegion market,
            bool excludeEtf,
            bool useMaxPrice,
            decimal maxPriceInput,
            DateTime? marketDateOverride = null)
        {
            var result = new WatchlistAutoReconcileResult();
            if (portfolio == null || portfolio.Items == null || !portfolio.EnableAutoWatchlistReconcile)
            {
                return result;
            }

            DateTime marketDate = marketDateOverride ?? (market == MarketRegion.US ? StockVerdictHelper.UsNow : StockVerdictHelper.KstNow);

            // 1. 자동 제외: 매수금지(AvoidOrReduce) 관심종목만 정리
            //    [불완전 시세 방어] 전체 종목의 절반 이상 시세 수집 실패 시 해당 주기 자동 제외 전면 보류
            int totalPortfolioCount = portfolio.Items.Count;
            int priceFailCount = portfolio.Items.Count(x => !x.IsPriceScrapeSuccess);
            bool isPortfolioPricesIncomplete = totalPortfolioCount > 0 && priceFailCount > 0 && (priceFailCount * 2 >= totalPortfolioCount);

            if (isPortfolioPricesIncomplete)
            {
                result.SkippedRemoveDueToIncompletePrices = true;
            }
            else
            {
                var toRemove = new List<StockHoldingItem>();
                foreach (var item in portfolio.Items)
                {
                    if (item == null) continue;
                    // 보유 종목(1주 이상)은 절대 자동 제외 금지
                    if (!item.IsWatchlist || item.Quantity > 0) continue;
                    // 장기/ETF 적립 모드 보호
                    if (item.IsLongTermEtf) continue;
                    // [Muse 보완] HTS 예약매수 체크가 걸린 관심종목은 예약 취소 경보 유실 방지를 위해 보호
                    if (item.IsReservedBuyOrderSet)
                    {
                        if (StockVerdictHelper.Evaluate(item).Type == ActionVerdictType.AvoidOrReduce)
                        {
                            result.ProtectedReservedBuyCount++;
                        }
                        continue;
                    }
                    // 개별 종목 데이터 조회 실패 상태에서는 오삭제 방지를 위해 자동 제외 보류
                    if (!item.IsPriceScrapeSuccess || !item.IsSupplyDataValid || !item.IsFinanceDataValid || !item.IsDisclosureDataValid)
                    {
                        continue;
                    }

                    var verdict = StockVerdictHelper.Evaluate(item);
                    if (verdict.Type == ActionVerdictType.AvoidOrReduce)
                    {
                        toRemove.Add(item);
                    }
                }

                foreach (var rem in toRemove)
                {
                    if (portfolio.Items.Remove(rem))
                    {
                        result.RemovedItems.Add(rem);
                        lock (_lock)
                        {
                            _removedTodayKeys.Add(BuildCooldownKey(market, rem.StockCode, marketDate));
                        }
                    }
                }
            }

            // 2. 자동 등록: 수동 일괄 등록(BulkAddRecommendedLeadersAsync)과 100% 동일한 기준·필터 적용
            //    [불완전 스캔 방어] 스캔 결과가 비었거나 절반 미만만 스캔 완료된 경우 자동 등록 건너뜀
            if (leaders == null || leaders.Count == 0)
            {
                result.SkippedDueToIncompleteScan = true;
                return result;
            }
            int scannedCount = leaders.Count(x => x != null && x.IsScanned);
            if (scannedCount == 0 || (scannedCount * 2 < leaders.Count))
            {
                result.SkippedDueToIncompleteScan = true;
                return result;
            }

            var existingCodes = new HashSet<string>(
                portfolio.Items.Select(x => NormalizeCode(x.StockCode)),
                StringComparer.OrdinalIgnoreCase);

            IEnumerable<MarketLeaderItem> q = leaders.Where(x => x != null);
            if (excludeEtf) q = q.Where(x => !x.IsEtf);
            if (useMaxPrice && maxPriceInput > 0m)
            {
                decimal maxLimit = market == MarketRegion.US ? maxPriceInput : (maxPriceInput * 10000m);
                q = q.Where(x => x.CurrentPrice > 0m && x.CurrentPrice <= maxLimit);
            }

            var addTargets = q.Where(x =>
                    x.IsScanned &&
                    !existingCodes.Contains(NormalizeCode(x.StockCode)) &&
                    !x.HasCriticalLandmine &&
                    x.CanBuy &&
                    x.ChangeRate > StockVerdictHelper.PlungeThresholdPercent &&
                    (x.Grade == PositionGrade.A || x.Grade == PositionGrade.B))
                .ToList();

            foreach (var leader in addTargets)
            {
                string normLeaderCode = NormalizeCode(leader.StockCode);
                string cdKey = BuildCooldownKey(market, leader.StockCode, marketDate);
                bool inCooldown;
                lock (_lock)
                {
                    inCooldown = _removedTodayKeys.Contains(cdKey);
                }
                // [Muse CB] 당일 손절 청산된 종목은 같은 날 자동 재등록 차단
                if (!inCooldown && portfolio.StopLossCooldowns != null &&
                    portfolio.StopLossCooldowns.TryGetValue(normLeaderCode, out var slRec) &&
                    slRec != null && string.Equals(slRec.StopLossDate, marketDate.ToString("yyyy-MM-dd"), StringComparison.Ordinal))
                {
                    inCooldown = true;
                }
                if (inCooldown)
                {
                    result.SkippedCooldownCount++;
                    continue;
                }

                var newItem = new StockHoldingItem
                {
                    StockCode = leader.StockCode,
                    ReutersCode = leader.ReutersCode ?? string.Empty,
                    StockName = leader.StockName,
                    Quantity = 0,
                    BuyPrice = 0m,
                    CurrentPrice = leader.CurrentPrice,
                    ChangeRate = leader.ChangeRate,
                    Rsi = leader.Rsi,
                    VolumeRatio = leader.VolumeRatio,
                    SupportPrice = leader.SupportPrice,
                    TargetStopPrice = leader.TargetStopPrice,
                    RecommendedBuyPrice = leader.RecommendedBuyPrice,
                    SecondaryBuyPrice = leader.SecondaryBuyPrice,
                    RecommendedTargetPrice = leader.RecommendedTargetPrice,
                    ChartScore = leader.ChartScore,
                    SupplyFinanceScore = leader.SupplyFinanceScore,
                    NewsScore = leader.NewsScore,
                    RiskScore = leader.RiskScore,
                    FinalScore = leader.FinalScore,
                    TimingBadge = leader.TimingBadge ?? string.Empty,
                    MajorSupplyBadge = leader.SupplyBadge ?? "수급대기",
                    LandmineBadge = leader.LandmineBadge ?? "클린안전",
                    HasCriticalLandmine = leader.HasCriticalLandmine,
                    IsPriceScrapeSuccess = leader.CurrentPrice > 0m,
                    IsSupplyDataValid = true,
                    IsFinanceDataValid = true,
                    IsDisclosureDataValid = true,
                    IsAutoAdded = true,
                    Memo = "[자동등록] 시세감지 주기 매수추천 주도주"
                };

                portfolio.Items.Add(newItem);
                existingCodes.Add(NormalizeCode(leader.StockCode));
                result.AddedItems.Add(newItem);
            }

            return result;
        }
    }
}
