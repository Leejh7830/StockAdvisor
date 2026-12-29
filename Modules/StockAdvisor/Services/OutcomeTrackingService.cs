using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using GateHelper.StockAdvisor.Models;

namespace GateHelper.StockAdvisor.Services
{
    public class OutcomeGroupSummary
    {
        public string StrategyVersion { get; set; } = "unknown";
        public string HorizonUnit { get; set; } = "trading_days";
        public int HorizonDays { get; set; }
        public int SampleCount { get; set; }
        public int RawSampleCount { get; set; }
        public int DuplicateExcludedCount => Math.Max(0, RawSampleCount - SampleCount);
        public int UniqueTickers { get; set; }
        public int UniqueSignalDays { get; set; }
        public decimal WinRatePct { get; set; }
        public decimal AvgNetReturnPct { get; set; }
        public decimal MedianNetReturnPct { get; set; }
        public decimal MaxLossPct { get; set; }
        public decimal? AvgExcessReturnPct { get; set; }
        public bool MeetsMinSampleThreshold => SampleCount >= OutcomeTrackingService.MinSampleSizeForTuning;
    }

    /// <summary>
    /// recommendations.jsonl에 기록된 매수 추천의 사후 5거래일·20거래일 성과를 추적하여
    /// 프로젝트 루트 outcomes.jsonl에 append하는 사후 검증 성적표 서비스.
    /// (ticker + ts + horizon_days 복합 키로 1:1 연결, 거래일 기준 평가, 기간 중 고가/저가 MFE·MAE,
    ///  익일 시가 진입 수익률, 시장 지수 대비 초과수익, 수수료·세금·슬리피지 구분 기록)
    /// </summary>
    public static class OutcomeTrackingService
    {
        public static readonly int[] DefaultHorizons = new[] { 5, 20 };

        /// <summary>
        /// 가중치·기준 튜닝 시 최소 요구 표본 수 (우연과 실력 구분 원칙)
        /// </summary>
        public const int MinSampleSizeForTuning = 30;

        // 시장별 왕복 거래비용 + 슬리피지 기준 (백분율 %)
        // [Muse CS-5] KR: 왕복 위탁수수료 0.03% (0.015%×2) + 2026년 증권거래세 0.20% = 0.23%, 슬리피지 0.10% (0.05%×2) -> 합계 0.33%
        public const decimal KrFeeTaxPercent = 0.23m;
        public const decimal KrSlippagePercent = 0.10m;

        // US: 왕복 위탁수수료 0.50% (0.25%×2) + SEC/FINRA 제비용 0.01% = 0.51%, 슬리피지 0.10% (0.05%×2) -> 합계 0.61%
        public const decimal UsFeeTaxPercent = 0.51m;
        public const decimal UsSlippagePercent = 0.10m;

        private static readonly object _fileLock = new object();
        private static DateTime _lastAutoRunUtc = DateTime.MinValue;
        private static readonly HttpClient _benchHttpClient = CreateBenchHttpClient();

        private static HttpClient CreateBenchHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
            client.DefaultRequestHeaders.Add("Accept", "application/json, text/plain, */*");
            return client;
        }

        /// <summary>
        /// 테스트용 경로 오버라이드 (null이면 프로젝트 루트 recommendations.jsonl / outcomes.jsonl / rejected_signals.jsonl / rejected_outcomes.jsonl 사용)
        /// </summary>
        public static string RecommendationsPathOverride { get; set; } = null;
        public static string OutcomesPathOverride { get; set; } = null;
        public static string RejectedSignalsPathOverride { get; set; } = null;
        public static string RejectedOutcomesPathOverride { get; set; } = null;

        public static string ResolveRejectedSignalsPath()
        {
            if (!string.IsNullOrWhiteSpace(RejectedSignalsPathOverride))
            {
                return RejectedSignalsPathOverride;
            }
            return RecommendationLogService.ResolveRejectedLogFilePath();
        }

        public static string ResolveRejectedOutcomesPath()
        {
            if (!string.IsNullOrWhiteSpace(RejectedOutcomesPathOverride))
            {
                return RejectedOutcomesPathOverride;
            }
            string rejPath = ResolveRejectedSignalsPath();
            string dir = Path.GetDirectoryName(rejPath) ?? AppDomain.CurrentDomain.BaseDirectory;
            return Path.Combine(dir, "rejected_outcomes.jsonl");
        }

        public static string ResolveOutcomesPath()
        {
            if (!string.IsNullOrWhiteSpace(OutcomesPathOverride))
            {
                return OutcomesPathOverride;
            }
            string recPath = ResolveRecommendationsPath();
            string dir = Path.GetDirectoryName(recPath) ?? AppDomain.CurrentDomain.BaseDirectory;
            return Path.Combine(dir, "outcomes.jsonl");
        }

        public static string ResolveRecommendationsPath()
        {
            if (!string.IsNullOrWhiteSpace(RecommendationsPathOverride))
            {
                return RecommendationsPathOverride;
            }
            return RecommendationLogService.ResolveLogFilePath();
        }

        /// <summary>
        /// 수수료·세금·슬리피지 반영 전/후 수익률을 계산합니다.
        /// </summary>
        public static (decimal GrossReturnPct, decimal FeeTaxPct, decimal SlippagePct, decimal TotalCostPct, decimal NetReturnPct)
            ComputeReturns(decimal entryPrice, decimal exitPrice, string market)
        {
            if (entryPrice <= 0m || exitPrice <= 0m)
            {
                return (0m, 0m, 0m, 0m, 0m);
            }

            bool isUs = string.Equals(market, "US", StringComparison.OrdinalIgnoreCase);
            decimal feeTax = isUs ? UsFeeTaxPercent : KrFeeTaxPercent;
            decimal slippage = isUs ? UsSlippagePercent : KrSlippagePercent;
            decimal totalCost = feeTax + slippage;

            decimal gross = Math.Round((exitPrice - entryPrice) / entryPrice * 100m, 2);
            decimal net = Math.Round(gross - totalCost, 2);
            return (gross, feeTax, slippage, totalCost, net);
        }

        /// <summary>
        /// 백그라운드 자동 호출용 (최소 6시간 간격으로만 실행하여 불필요한 I/O 및 API 호출 차단)
        /// </summary>
        public static async Task TryEvaluatePendingOutcomesThrottledAsync()
        {
            if ((DateTime.UtcNow - _lastAutoRunUtc).TotalHours < 6.0) return;
            _lastAutoRunUtc = DateTime.UtcNow;
            try
            {
                await EvaluatePendingOutcomesWithCandlesAsync(DateTimeOffset.Now, null, null).ConfigureAwait(false);
                await EvaluatePendingRejectedOutcomesWithCandlesAsync(DateTimeOffset.Now, null, null).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "OutcomeTrackingService.TryEvaluatePendingOutcomesThrottledAsync");
            }
        }

        /// <summary>
        /// 하위 호환 진입점:
        /// - priceResolver == null이면 거래일·고가/저가·MFE/MAE·익일시가·초과수익을 모두 계산하는 정식 캔들 엔진 실행
        /// - priceResolver != null이면 기존 단일 종가 리졸버 기반 달력일 평가 실행(기존 단위 테스트 하위 호환)
        /// </summary>
        public static async Task<int> EvaluatePendingOutcomesAsync(
            DateTimeOffset? asOfNow = null,
            Func<string, DateTime, Task<(bool Found, DateTime PriceDate, decimal ClosePrice)>> priceResolver = null)
        {
            if (priceResolver == null)
            {
                return await EvaluatePendingOutcomesWithCandlesAsync(asOfNow, null, null).ConfigureAwait(false);
            }

            DateTimeOffset now = asOfNow ?? DateTimeOffset.Now;
            string recPath = ResolveRecommendationsPath();
            string outPath = ResolveOutcomesPath();
            if (!File.Exists(recPath)) return 0;

            var existingKeys = LoadExistingOutcomeKeys(outPath);
            var recLines = File.ReadAllLines(recPath, Encoding.UTF8);
            var newLines = new List<string>();

            foreach (string rawLine in recLines)
            {
                if (string.IsNullOrWhiteSpace(rawLine)) continue;
                JObject rec = ParseJsonRawDates(rawLine);
                if (rec == null) continue;

                string ts = rec["ts"]?.ToString()?.Trim();
                string ticker = rec["ticker"]?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(ts) || string.IsNullOrWhiteSpace(ticker)) continue;
                if (!DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset signalTs)) continue;

                decimal entryPrice = TryGetDecimal(rec["price_at_signal"]);
                if (entryPrice <= 0m) continue;

                string name = rec["name"]?.ToString() ?? string.Empty;
                string market = rec["market"]?.ToString() ?? (MarketFormatHelper.IsUsTicker(ticker) ? "US" : "KR");
                string action = rec["action"]?.ToString() ?? string.Empty;
                string source = rec["source"]?.ToString() ?? "portfolio";
                string strategyVersion = rec["strategy_version"]?.ToString() ?? "unknown";
                string signalId = rec["signal_id"]?.ToString() ?? $"{market}:{ticker.TrimStart('0')}:{ts}";
                decimal targetPrice = TryGetDecimal(rec["target"]);
                decimal stopPrice = TryGetDecimal(rec["stop_loss"]);

                foreach (int horizon in DefaultHorizons)
                {
                    string key = BuildOutcomeKey(ticker, ts, horizon);
                    if (existingKeys.Contains(key)) continue;

                    DateTime targetDate = signalTs.Date.AddDays(horizon);
                    if (now.Date < targetDate) continue;

                    var priceRes = await priceResolver(ticker, targetDate).ConfigureAwait(false);
                    if (!priceRes.Found || priceRes.ClosePrice <= 0m) continue;

                    var ret = ComputeReturns(entryPrice, priceRes.ClosePrice, market);
                    var outcomeObj = new
                    {
                        schema_version = 2,
                        signal_id = signalId,
                        ts = ts,
                        evaluated_at = now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
                        ticker = ticker,
                        name = name,
                        market = market,
                        source = source,
                        action = action,
                        strategy_version = strategyVersion,
                        horizon_days = horizon,
                        horizon_unit = "calendar_days",
                        price_at_signal = entryPrice,
                        price_at_horizon = priceRes.ClosePrice,
                        price_date = priceRes.PriceDate.ToString("yyyy-MM-dd"),
                        gross_return_pct = ret.GrossReturnPct,
                        net_return_pct = ret.NetReturnPct,
                        cost_breakdown = new
                        {
                            fee_tax_pct = ret.FeeTaxPct,
                            slippage_pct = ret.SlippagePct,
                            total_cost_pct = ret.TotalCostPct
                        },
                        hit_target = targetPrice > 0m && priceRes.ClosePrice >= targetPrice,
                        hit_stop = stopPrice > 0m && priceRes.ClosePrice <= stopPrice
                    };

                    newLines.Add(JsonConvert.SerializeObject(outcomeObj, Formatting.None));
                    existingKeys.Add(key);
                }
            }

            AppendLinesSafe(outPath, newLines);
            return newLines.Count;
        }

        /// <summary>
        /// 정식 성적표 평가 엔진 (거래일 5일·20일 기준, 기간 중 고가/저가 목표·손절 도달 + first_hit + MFE/MAE,
        /// 익일 시가 진입 수익률, 시장 지수 대비 초과수익 산출)
        /// </summary>
        public static async Task<int> EvaluatePendingOutcomesWithCandlesAsync(
            DateTimeOffset? asOfNow = null,
            Func<string, Task<List<DailyCandle>>> candleSeriesResolver = null,
            Func<string, Task<List<DailyCandle>>> benchmarkSeriesResolver = null)
        {
            DateTimeOffset now = asOfNow ?? DateTimeOffset.Now;
            string recPath = ResolveRecommendationsPath();
            string outPath = ResolveOutcomesPath();
            if (!File.Exists(recPath)) return 0;

            var existingKeys = LoadExistingOutcomeKeys(outPath);
            var recLines = File.ReadAllLines(recPath, Encoding.UTF8);

            var cResolver = candleSeriesResolver ?? DefaultCandleSeriesResolverAsync;
            var bResolver = benchmarkSeriesResolver ?? DefaultBenchmarkSeriesResolverAsync;

            var candleCache = new Dictionary<string, List<DailyCandle>>(StringComparer.OrdinalIgnoreCase);
            var benchCache = new Dictionary<string, List<DailyCandle>>(StringComparer.OrdinalIgnoreCase);
            var newLines = new List<string>();

            foreach (string rawLine in recLines)
            {
                if (string.IsNullOrWhiteSpace(rawLine)) continue;
                JObject rec = ParseJsonRawDates(rawLine);
                if (rec == null) continue;

                string ts = rec["ts"]?.ToString()?.Trim();
                string ticker = rec["ticker"]?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(ts) || string.IsNullOrWhiteSpace(ticker)) continue;
                if (!DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset signalTs)) continue;

                decimal entryPrice = TryGetDecimal(rec["price_at_signal"]);
                if (entryPrice <= 0m) continue;

                string name = rec["name"]?.ToString() ?? string.Empty;
                string market = rec["market"]?.ToString() ?? (MarketFormatHelper.IsUsTicker(ticker) ? "US" : "KR");
                string action = rec["action"]?.ToString() ?? string.Empty;
                string source = rec["source"]?.ToString() ?? "portfolio";
                string strategyVersion = rec["strategy_version"]?.ToString() ?? "unknown";
                string signalId = rec["signal_id"]?.ToString() ?? $"{market}:{ticker.TrimStart('0')}:{ts}";
                string marketSession = rec["market_session"]?.ToString() ?? "unknown";
                string benchSymbol = rec["benchmark_symbol"]?.ToString() ?? (string.Equals(market, "US", StringComparison.OrdinalIgnoreCase) ? ".INX" : "KOSPI");
                decimal? benchAtSignal = rec["benchmark_at_signal"]?.Type == JTokenType.Float || rec["benchmark_at_signal"]?.Type == JTokenType.Integer
                    ? rec["benchmark_at_signal"].Value<decimal>()
                    : (decimal?)null;
                decimal targetPrice = TryGetDecimal(rec["target"]);
                decimal stopPrice = TryGetDecimal(rec["stop_loss"]);

                // 미평가 horizon이 하나라도 있는지 먼저 체크 (불필요한 API 호출 방지)
                bool anyPending = false;
                foreach (int h in DefaultHorizons)
                {
                    if (!existingKeys.Contains(BuildOutcomeKey(ticker, ts, h)))
                    {
                        anyPending = true;
                        break;
                    }
                }
                if (!anyPending) continue;

                if (!candleCache.TryGetValue(ticker, out var candlesAsc))
                {
                    var rawCandles = await cResolver(ticker).ConfigureAwait(false);
                    candlesAsc = (rawCandles ?? new List<DailyCandle>())
                        .Where(c => c != null && c.Date != DateTime.MinValue && c.Close > 0m)
                        .GroupBy(c => c.Date.Date)
                        .Select(g => g.First())
                        .OrderBy(c => c.Date.Date)
                        .ToList();
                    candleCache[ticker] = candlesAsc;
                }

                // [Muse CG-1] 시장별 거래일(KR=KST, US=ET) 기준 신호일 및 정규장 종가 확정일 계산 (하루 밀림·장중 확정 방지)
                MarketRegion mktRegion = string.Equals(market, "US", StringComparison.OrdinalIgnoreCase) ? MarketRegion.US : MarketRegion.KR;
                DateTime signalMarketDate = StockVerdictHelper.ToMarketDate(signalTs, mktRegion);
                DateTime evalMarketDate = StockVerdictHelper.ToMarketDate(now, mktRegion);
                DateTime lastClosedMarketDate = StockVerdictHelper.GetLastClosedMarketDate(now, mktRegion);

                // 신호 거래일 이후(strictly after signalMarketDate) & 종가 확정일(lastClosedMarketDate) 이하의 실제 거래일 캔들 추출
                var postCandles = candlesAsc
                    .Where(c => c.Date.Date > signalMarketDate && c.Date.Date <= lastClosedMarketDate)
                    .ToList();

                // [Muse H·K·P: 평가 창 밀림 방지 + 영구 재조회 차단]
                // 1) 90달력일 초과 오래된 신호인데 신호 이후 캔들이 아예 없는 경우(상폐/티커변경 등) -> unverifiable_window_expired 마킹
                // 2) candlesAsc[0].Date > signalMarketDate 이면서 조회 상한(60건)에 도달했거나 14일 초과 이격 -> 창 잘림으로 unverifiable_window_expired 마킹
                // 3) candlesAsc[0].Date <= signalMarketDate 이면 신호일 이전 캔들까지 온전히 확보된 것이므로(거래정지 등) 정상 평가 허용
                bool markExpired = false;
                if (postCandles.Count == 0)
                {
                    if ((evalMarketDate - signalMarketDate).TotalDays > 90.0)
                    {
                        markExpired = true;
                    }
                    else
                    {
                        continue;
                    }
                }
                else
                {
                    double firstCandleGapDays = (postCandles[0].Date.Date - signalMarketDate).TotalDays;
                    bool isMissingSignalDateHistory = candlesAsc.Count > 0 && candlesAsc[0].Date.Date > signalMarketDate;
                    bool hitFetchCap = candlesAsc.Count >= 60;
                    if (isMissingSignalDateHistory && (hitFetchCap || firstCandleGapDays > 14.0))
                    {
                        markExpired = true;
                    }
                }

                if (markExpired)
                {
                    foreach (int h in DefaultHorizons)
                    {
                        string expKey = BuildOutcomeKey(ticker, ts, h);
                        if (existingKeys.Contains(expKey)) continue;
                        var expiredObj = new
                        {
                            schema_version = 2,
                            signal_id = signalId,
                            ts = ts,
                            evaluated_at = now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
                            ticker = ticker,
                            name = name,
                            market = market,
                            source = source,
                            strategy_version = strategyVersion,
                            horizon_days = h,
                            horizon_unit = "trading_days",
                            status = "unverifiable_window_expired"
                        };
                        newLines.Add(JsonConvert.SerializeObject(expiredObj, Formatting.None));
                        existingKeys.Add(expKey);
                    }
                    continue;
                }

                // 벤치마크 지수 일봉 캐시 조회 (초과수익 계산용)
                if (!benchCache.TryGetValue(benchSymbol, out var benchAsc))
                {
                    var rawBench = await bResolver(benchSymbol).ConfigureAwait(false);
                    benchAsc = (rawBench ?? new List<DailyCandle>())
                        .Where(c => c != null && c.Date != DateTime.MinValue && c.Close > 0m)
                        .GroupBy(c => c.Date.Date)
                        .Select(g => g.First())
                        .OrderBy(c => c.Date.Date)
                        .ToList();
                    benchCache[benchSymbol] = benchAsc;
                }

                // 추천 기록에 benchmark_at_signal이 없더라도 벤치마크 일봉에 신호일 종가가 있으면 보완
                decimal? resolvedBenchEntry = benchAtSignal;
                if ((!resolvedBenchEntry.HasValue || resolvedBenchEntry.Value <= 0m) && benchAsc.Count > 0)
                {
                    var bEntry = benchAsc.LastOrDefault(b => b.Date.Date <= signalMarketDate);
                    if (bEntry != null && bEntry.Close > 0m) resolvedBenchEntry = bEntry.Close;
                }

                foreach (int horizon in DefaultHorizons)
                {
                    string key = BuildOutcomeKey(ticker, ts, horizon);
                    if (existingKeys.Contains(key)) continue;

                    // 정확히 N 거래일이 경과했는지 확인
                    if (postCandles.Count < horizon)
                    {
                        // [Muse S] 신호 후 90일 초과 경과 + 마지막 캔들도 30일 초과 정지(상폐/티커변경 등)인 부분 캔들 잔존 신호는
                        // 부족한 기간만 unverifiable_window_expired로 마킹해 영구 재조회/"평가 대기"를 종료(거래정지 후 최근 재개 종목은 보존)
                        bool isStalePartial = (evalMarketDate - signalMarketDate).TotalDays > 90.0 &&
                                              (evalMarketDate - postCandles[postCandles.Count - 1].Date.Date).TotalDays > 30.0;
                        if (isStalePartial)
                        {
                            var expiredObj = new
                            {
                                schema_version = 2,
                                signal_id = signalId,
                                ts = ts,
                                evaluated_at = now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
                                ticker = ticker,
                                name = name,
                                market = market,
                                source = source,
                                strategy_version = strategyVersion,
                                horizon_days = horizon,
                                horizon_unit = "trading_days",
                                status = "unverifiable_window_expired"
                            };
                            newLines.Add(JsonConvert.SerializeObject(expiredObj, Formatting.None));
                            existingKeys.Add(key);
                        }
                        continue;
                    }

                    var window = postCandles.Take(horizon).ToList();
                    var firstCandle = window[0];
                    var exitCandle = window[horizon - 1];

                    var ret = ComputeReturns(entryPrice, exitCandle.Close, market);

                    // 익일 시가 진입 현실성 수익률 병기
                    decimal nextOpenPrice = firstCandle.Open > 0m ? firstCandle.Open : firstCandle.Close;
                    var nextOpenRet = ComputeReturns(nextOpenPrice, exitCandle.Close, market);

                    // 기간 중 고가/저가 기준 목표·손절 도달 및 MFE/MAE + first_hit 판정
                    decimal maxHigh = decimal.MinValue;
                    decimal minLow = decimal.MaxValue;
                    bool hitTargetHigh = false;
                    bool hitStopLow = false;
                    string firstHit = "none";

                    foreach (var c in window)
                    {
                        decimal hi = c.High > 0m ? c.High : c.Close;
                        decimal lo = c.Low > 0m ? c.Low : c.Close;
                        if (hi > maxHigh) maxHigh = hi;
                        if (lo < minLow) minLow = lo;

                        bool dayHitT = targetPrice > 0m && hi >= targetPrice;
                        bool dayHitS = stopPrice > 0m && lo <= stopPrice;
                        if (dayHitT) hitTargetHigh = true;
                        if (dayHitS) hitStopLow = true;

                        if (firstHit == "none" && (dayHitT || dayHitS))
                        {
                            if (dayHitT && dayHitS) firstHit = "same_day_both"; // 일봉 한계: 장중 선후 불명(보수 해석)
                            else if (dayHitS) firstHit = "stop";
                            else firstHit = "target";
                        }
                    }

                    decimal mfePct = maxHigh > decimal.MinValue ? Math.Round((maxHigh - entryPrice) / entryPrice * 100m, 2) : 0m;
                    decimal maePct = minLow < decimal.MaxValue ? Math.Round((minLow - entryPrice) / entryPrice * 100m, 2) : 0m;

                    // 벤치마크 초과수익 계산
                    decimal? benchAtHorizon = null;
                    decimal? benchReturnPct = null;
                    decimal? excessReturnPct = null;
                    if (resolvedBenchEntry.HasValue && resolvedBenchEntry.Value > 0m && benchAsc.Count > 0)
                    {
                        var bExit = benchAsc.LastOrDefault(b => b.Date.Date <= exitCandle.Date.Date);
                        if (bExit != null && bExit.Close > 0m)
                        {
                            benchAtHorizon = bExit.Close;
                            benchReturnPct = Math.Round((bExit.Close - resolvedBenchEntry.Value) / resolvedBenchEntry.Value * 100m, 2);
                            excessReturnPct = Math.Round(ret.NetReturnPct - benchReturnPct.Value, 2);
                        }
                    }

                    var outcomeObj = new
                    {
                        schema_version = 2,
                        signal_id = signalId,
                        ts = ts,
                        evaluated_at = now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
                        ticker = ticker,
                        name = name,
                        market = market,
                        source = source,
                        market_session = marketSession,
                        action = action,
                        strategy_version = strategyVersion,
                        horizon_days = horizon,
                        horizon_unit = "trading_days",
                        window_definition = "T+1_to_T+N_trading_days",
                        price_at_signal = entryPrice,
                        next_open_price = nextOpenPrice,
                        price_at_horizon = exitCandle.Close,
                        price_date = exitCandle.Date.ToString("yyyy-MM-dd"),
                        gross_return_pct = ret.GrossReturnPct,
                        net_return_pct = ret.NetReturnPct,
                        next_open_gross_return_pct = nextOpenRet.GrossReturnPct,
                        next_open_net_return_pct = nextOpenRet.NetReturnPct,
                        cost_breakdown = new
                        {
                            fee_tax_pct = ret.FeeTaxPct,
                            slippage_pct = ret.SlippagePct,
                            total_cost_pct = ret.TotalCostPct
                        },
                        benchmark_symbol = benchSymbol,
                        benchmark_at_signal = resolvedBenchEntry,
                        benchmark_at_horizon = benchAtHorizon,
                        benchmark_return_pct = benchReturnPct,
                        excess_return_pct = excessReturnPct,
                        hit_target = hitTargetHigh,
                        hit_stop = hitStopLow,
                        hit_target_close = targetPrice > 0m && exitCandle.Close >= targetPrice,
                        hit_stop_close = stopPrice > 0m && exitCandle.Close <= stopPrice,
                        first_hit = firstHit,
                        mfe_pct = mfePct,
                        mae_pct = maePct
                    };

                    newLines.Add(JsonConvert.SerializeObject(outcomeObj, Formatting.None));
                    existingKeys.Add(key);
                }
            }

            AppendLinesSafe(outPath, newLines);
            return newLines.Count;
        }

        /// <summary>
        /// outcomes.jsonl을 전략 버전·기간 단위·기간별로 집계하여 승률, 평균·중앙값 순수익률, 최대 손실, 초과수익, 표본 수(n)를 산출합니다.
        /// (recentDays / marketFilter 지정 시 해당 기간·시장으로 필터링된 요약을 반환하여 성적표 목록과 100% 일치시킵니다.)
        /// </summary>
        public static List<OutcomeGroupSummary> SummarizeOutcomes(
            string outcomesPath = null,
            int? recentDays = null,
            string marketFilter = null,
            DateTime? asOfDate = null,
            string sourceFilter = null)
        {
            string path = string.IsNullOrWhiteSpace(outcomesPath) ? ResolveOutcomesPath() : outcomesPath;
            var results = new List<OutcomeGroupSummary>();
            if (!File.Exists(path)) return results;

            DateTime cutoffDate = (recentDays.HasValue && recentDays.Value > 0)
                ? (asOfDate ?? DateTime.Today).Date.AddDays(-recentDays.Value)
                : DateTime.MinValue;

            var rows = new List<JObject>();
            string[] lines;
            try { lines = File.ReadAllLines(path, Encoding.UTF8); }
            catch { return results; }

            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var obj = ParseJsonRawDates(line);
                if (obj == null) continue;
                try
                {
                    string status = obj["status"]?.ToString();
                    if (string.Equals(status, "unverifiable_window_expired", StringComparison.OrdinalIgnoreCase)) continue;

                    if (!string.IsNullOrWhiteSpace(marketFilter) &&
                        !string.Equals(marketFilter, "ALL", StringComparison.OrdinalIgnoreCase))
                    {
                        string mkt = obj["market"]?.ToString() ?? "KR";
                        if (!string.Equals(mkt, marketFilter, StringComparison.OrdinalIgnoreCase)) continue;
                    }

                    if (!string.IsNullOrWhiteSpace(sourceFilter) &&
                        !string.Equals(sourceFilter, "ALL", StringComparison.OrdinalIgnoreCase))
                    {
                        string src = obj["source"]?.ToString() ?? "portfolio";
                        if (!string.Equals(src, sourceFilter, StringComparison.OrdinalIgnoreCase)) continue;
                    }

                    if (cutoffDate != DateTime.MinValue)
                    {
                        string tsStr = obj["ts"]?.ToString();
                        DateTime sigDate = DateTime.MinValue;
                        if (DateTimeOffset.TryParse(tsStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset dto))
                            sigDate = dto.Date;
                        else if (!string.IsNullOrEmpty(tsStr) && tsStr.Length >= 10)
                            DateTime.TryParseExact(tsStr.Substring(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out sigDate);
                        if (sigDate != DateTime.MinValue && sigDate.Date < cutoffDate) continue;
                    }

                    // [Muse R] 숫자·정수 타입 검증(깨진 줄 방어 — horizon_days/net_return_pct 문자열 등 예외 차단)
                    var netTok = obj["net_return_pct"];
                    var horizonTok = obj["horizon_days"];
                    if (netTok == null || (netTok.Type != JTokenType.Float && netTok.Type != JTokenType.Integer)) continue;
                    if (horizonTok == null || horizonTok.Type != JTokenType.Integer || horizonTok.Value<int>() <= 0) continue;

                    rows.Add(obj);
                }
                catch { }
            }

            var groups = rows.GroupBy(r => new
            {
                Strategy = r["strategy_version"]?.ToString() ?? "unknown",
                Unit = r["horizon_unit"]?.ToString() ?? "calendar_days",
                Horizon = r["horizon_days"]?.Value<int>() ?? 0
            });

            foreach (var g in groups)
            {
                // [Muse AK] 과거 이미 누적된 동일 종목·동일 시장 거래일 중복 기록은 원본 파일을 지우지 않고
                // 집계 시점에만 (시장, 정규화 티커, 시장 거래일)당 최초 1건(ts 오름차순)을 대표 표본으로 채택
                int rawCount = g.Count();
                var dedupEntries = g
                    .Select(r =>
                    {
                        string mkt = (r["market"]?.ToString() ?? "KR").Trim().ToUpperInvariant();
                        string tk = (r["ticker"]?.ToString() ?? string.Empty).Trim().TrimStart('0').ToUpperInvariant();
                        if (string.IsNullOrEmpty(tk)) tk = (r["ticker"]?.ToString() ?? string.Empty).Trim().ToUpperInvariant();
                        string tsStr = r["ts"]?.ToString() ?? string.Empty;
                        MarketRegion mktRegion = string.Equals(mkt, "US", StringComparison.OrdinalIgnoreCase) ? MarketRegion.US : MarketRegion.KR;
                        string day = tsStr.Length >= 10 ? tsStr.Substring(0, 10) : tsStr;
                        if (DateTimeOffset.TryParse(tsStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset dto))
                        {
                            day = StockVerdictHelper.ToMarketDateString(dto, mktRegion);
                        }
                        return new { Row = r, Market = mkt, NormTicker = tk, MarketDay = day, Ts = tsStr };
                    })
                    .GroupBy(x => $"{x.Market}|{x.NormTicker}|{x.MarketDay}", StringComparer.OrdinalIgnoreCase)
                    .Select(dg => dg.OrderBy(x => x.Ts, StringComparer.Ordinal).First())
                    .ToList();

                var nets = dedupEntries.Select(x => x.Row["net_return_pct"]?.Value<decimal>() ?? 0m).OrderBy(x => x).ToList();
                if (nets.Count == 0) continue;

                var excessList = dedupEntries
                    .Where(x => x.Row["excess_return_pct"]?.Type == JTokenType.Float || x.Row["excess_return_pct"]?.Type == JTokenType.Integer)
                    .Select(x => x.Row["excess_return_pct"].Value<decimal>())
                    .ToList();

                int mid = nets.Count / 2;
                decimal median = nets.Count % 2 == 0 ? Math.Round((nets[mid - 1] + nets[mid]) / 2m, 2) : nets[mid];

                results.Add(new OutcomeGroupSummary
                {
                    StrategyVersion = g.Key.Strategy,
                    HorizonUnit = g.Key.Unit,
                    HorizonDays = g.Key.Horizon,
                    SampleCount = nets.Count,
                    RawSampleCount = rawCount,
                    // [Muse AL] dedup 키와 동일한 정규화 티커(앞자리 0 제거)·시장 거래일 기준으로 고유 종목·신호일 산출
                    UniqueTickers = dedupEntries.Select(x => $"{x.Market}:{x.NormTicker}").Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    UniqueSignalDays = dedupEntries.Select(x => x.MarketDay).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    WinRatePct = Math.Round((decimal)nets.Count(x => x > 0m) / nets.Count * 100m, 1),
                    AvgNetReturnPct = Math.Round(nets.Average(), 2),
                    MedianNetReturnPct = median,
                    MaxLossPct = nets.Min(),
                    AvgExcessReturnPct = excessList.Count > 0 ? (decimal?)Math.Round(excessList.Average(), 2) : null
                });
            }

            return results;
        }

        private static void AppendLinesSafe(string outPath, List<string> newLines)
        {
            if (newLines == null || newLines.Count == 0) return;
            lock (_fileLock)
            {
                string dir = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.AppendAllLines(outPath, newLines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
        }

        private static JObject ParseJsonRawDates(string json)
        {
            try
            {
                using (var sr = new StringReader(json))
                using (var jr = new JsonTextReader(sr) { DateParseHandling = DateParseHandling.None })
                {
                    return JObject.Load(jr);
                }
            }
            catch
            {
                return null;
            }
        }

        public static string BuildOutcomeKey(string ticker, string ts, int horizonDays)
        {
            return $"{ticker.Trim().ToUpperInvariant()}|{ts.Trim()}|{horizonDays}";
        }

        public static string BuildRejectedOutcomeKey(string ticker, string ts, int horizonDays, string decision)
        {
            return $"{ticker.Trim().ToUpperInvariant()}|{ts.Trim()}|{horizonDays}|{(decision ?? string.Empty).Trim().ToLowerInvariant()}";
        }

        /// <summary>
        /// [Muse Y] rejected_signals.jsonl의 실제 guards 식별자를 7단계 차단 우선순위 대표 범주로 매핑합니다.
        /// 목록에 없는 신규/미정의 가드는 'other'로 귀속하되, 원본 guards 배열은 별도 필드에 그대로 보존합니다.
        /// </summary>
        public static string ResolvePrimaryGuard(IEnumerable<string> guards)
        {
            if (guards == null) return "none";
            var list = guards.Where(g => !string.IsNullOrWhiteSpace(g))
                             .Select(g => g.Trim().ToLowerInvariant())
                             .ToList();
            if (list.Count == 0) return "none";

            // 1. 데이터/체온 미수신
            if (list.Any(g => g == "market_temp_unavailable" || g == "supply_data_missing" || g == "finance_data_missing" || g == "disclosure_data_missing"))
                return "data_missing";
            // 2. 치명 지뢰 / 당일 급락
            if (list.Any(g => g == "critical_landmine" || g == "sharp_drop_guard"))
                return "landmine_or_plunge";
            // 3. 공포장 방어 모드
            if (list.Any(g => g == "fear_defense_mode"))
                return "fear_defense";
            // 4. RSI 과열 / 예비 과열
            if (list.Any(g => g == "rsi_overheat_guard" || g == "rsi_pre_overheat_guard"))
                return "overheat";
            // 5. 과매도 구간
            if (list.Any(g => g == "oversold_zone_guard"))
                return "oversold";
            // 6. 메이저 쌍끌이 매도
            if (list.Any(g => g == "major_sell_guard"))
                return "major_sell";
            // 7. 눌림목 타점 이격
            if (list.Any(g => g == "pullback_disparity_guard"))
                return "pullback_disparity";

            return "other";
        }

        /// <summary>
        /// [W + Muse X~Z] rejected_signals.jsonl의 near_miss·guard_blocked 탈락 신호를
        /// 거래일 기준 5일·20일 사후 평가하여 rejected_outcomes.jsonl에 기록합니다.
        /// - held_skip은 평가·기록 자체를 건너뜁니다(Muse Z: 이미 보유 중인 종목은 기회비용/차단 대상이 아니므로 API 비용·혼동 방지).
        /// - target/stop_loss 한쪽만 유효한 경우 hit_target·hit_stop을 각각 독립 null 처리하고 first_hit만 not_applicable 처리합니다(Muse X).
        /// </summary>
        public static async Task<int> EvaluatePendingRejectedOutcomesWithCandlesAsync(
            DateTimeOffset? asOfNow = null,
            Func<string, Task<List<DailyCandle>>> candleSeriesResolver = null,
            Func<string, Task<List<DailyCandle>>> benchmarkSeriesResolver = null)
        {
            DateTimeOffset now = asOfNow ?? DateTimeOffset.Now;
            string rejPath = ResolveRejectedSignalsPath();
            string outPath = ResolveRejectedOutcomesPath();
            if (!File.Exists(rejPath)) return 0;

            var existingKeys = LoadExistingRejectedOutcomeKeys(outPath);
            var recLines = File.ReadAllLines(rejPath, Encoding.UTF8);

            var cResolver = candleSeriesResolver ?? DefaultCandleSeriesResolverAsync;
            var bResolver = benchmarkSeriesResolver ?? DefaultBenchmarkSeriesResolverAsync;

            var candleCache = new Dictionary<string, List<DailyCandle>>(StringComparer.OrdinalIgnoreCase);
            var benchCache = new Dictionary<string, List<DailyCandle>>(StringComparer.OrdinalIgnoreCase);
            var newLines = new List<string>();

            foreach (string rawLine in recLines)
            {
                if (string.IsNullOrWhiteSpace(rawLine)) continue;
                JObject rec = ParseJsonRawDates(rawLine);
                if (rec == null) continue;

                string decision = rec["decision"]?.ToString()?.Trim();
                // [Muse Z] held_skip은 평가·기록 자체를 제외 (near_miss / guard_blocked만 평가)
                if (!string.Equals(decision, "near_miss", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(decision, "guard_blocked", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string ts = rec["ts"]?.ToString()?.Trim();
                string ticker = rec["ticker"]?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(ts) || string.IsNullOrWhiteSpace(ticker)) continue;
                if (!DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset signalTs)) continue;

                decimal entryPrice = TryGetDecimal(rec["price_at_signal"]);
                if (entryPrice <= 0m) continue;

                string name = rec["name"]?.ToString() ?? string.Empty;
                string market = rec["market"]?.ToString() ?? (MarketFormatHelper.IsUsTicker(ticker) ? "US" : "KR");
                string action = rec["action"]?.ToString() ?? string.Empty;
                string source = rec["source"]?.ToString() ?? "portfolio";
                string strategyVersion = rec["strategy_version"]?.ToString() ?? "unknown";
                string signalId = rec["signal_id"]?.ToString() ?? $"{market}:{ticker.TrimStart('0')}:{ts}";
                string benchSymbol = rec["benchmark_symbol"]?.ToString() ?? (string.Equals(market, "US", StringComparison.OrdinalIgnoreCase) ? ".INX" : "KOSPI");
                decimal? benchAtSignal = rec["benchmark_at_signal"]?.Type == JTokenType.Float || rec["benchmark_at_signal"]?.Type == JTokenType.Integer
                    ? rec["benchmark_at_signal"].Value<decimal>()
                    : (decimal?)null;
                decimal targetPrice = TryGetDecimal(rec["target"]);
                decimal stopPrice = TryGetDecimal(rec["stop_loss"]);

                var rawGuards = new List<string>();
                if (rec["guards"] is JArray gArr)
                {
                    foreach (var g in gArr)
                    {
                        string gs = g?.ToString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(gs)) rawGuards.Add(gs);
                    }
                }
                string primaryGuard = ResolvePrimaryGuard(rawGuards);

                bool anyPending = false;
                foreach (int h in DefaultHorizons)
                {
                    if (!existingKeys.Contains(BuildRejectedOutcomeKey(ticker, ts, h, decision)))
                    {
                        anyPending = true;
                        break;
                    }
                }
                if (!anyPending) continue;

                if (!candleCache.TryGetValue(ticker, out var candlesAsc))
                {
                    var rawCandles = await cResolver(ticker).ConfigureAwait(false);
                    candlesAsc = (rawCandles ?? new List<DailyCandle>())
                        .Where(c => c != null && c.Date != DateTime.MinValue && c.Close > 0m)
                        .GroupBy(c => c.Date.Date)
                        .Select(g => g.First())
                        .OrderBy(c => c.Date.Date)
                        .ToList();
                    candleCache[ticker] = candlesAsc;
                }

                // [Muse CG-1] 탈락 신호 평가도 시장 거래일 + 정규장 마감 확정일 기준 통일
                MarketRegion rejMktRegion = string.Equals(market, "US", StringComparison.OrdinalIgnoreCase) ? MarketRegion.US : MarketRegion.KR;
                DateTime rejSignalMarketDate = StockVerdictHelper.ToMarketDate(signalTs, rejMktRegion);
                DateTime rejEvalMarketDate = StockVerdictHelper.ToMarketDate(now, rejMktRegion);
                DateTime rejLastClosedMarketDate = StockVerdictHelper.GetLastClosedMarketDate(now, rejMktRegion);

                var postCandles = candlesAsc
                    .Where(c => c.Date.Date > rejSignalMarketDate && c.Date.Date <= rejLastClosedMarketDate)
                    .ToList();

                bool markExpired = false;
                if (postCandles.Count == 0)
                {
                    if ((rejEvalMarketDate - rejSignalMarketDate).TotalDays > 90.0) markExpired = true;
                    else continue;
                }
                else
                {
                    double firstCandleGapDays = (postCandles[0].Date.Date - rejSignalMarketDate).TotalDays;
                    bool isMissingSignalDateHistory = candlesAsc.Count > 0 && candlesAsc[0].Date.Date > rejSignalMarketDate;
                    bool hitFetchCap = candlesAsc.Count >= 60;
                    if (isMissingSignalDateHistory && (hitFetchCap || firstCandleGapDays > 14.0))
                    {
                        markExpired = true;
                    }
                }

                if (markExpired)
                {
                    foreach (int h in DefaultHorizons)
                    {
                        string expKey = BuildRejectedOutcomeKey(ticker, ts, h, decision);
                        if (existingKeys.Contains(expKey)) continue;
                        var expiredObj = new
                        {
                            schema_version = 2,
                            signal_id = signalId,
                            ts = ts,
                            evaluated_at = now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
                            ticker = ticker,
                            name = name,
                            market = market,
                            source = source,
                            decision = decision,
                            primary_guard = primaryGuard,
                            guards = rawGuards,
                            strategy_version = strategyVersion,
                            horizon_days = h,
                            horizon_unit = "trading_days",
                            status = "unverifiable_window_expired"
                        };
                        newLines.Add(JsonConvert.SerializeObject(expiredObj, Formatting.None));
                        existingKeys.Add(expKey);
                    }
                    continue;
                }

                if (!benchCache.TryGetValue(benchSymbol, out var benchAsc))
                {
                    var rawBench = await bResolver(benchSymbol).ConfigureAwait(false);
                    benchAsc = (rawBench ?? new List<DailyCandle>())
                        .Where(c => c != null && c.Date != DateTime.MinValue && c.Close > 0m)
                        .GroupBy(c => c.Date.Date)
                        .Select(g => g.First())
                        .OrderBy(c => c.Date.Date)
                        .ToList();
                    benchCache[benchSymbol] = benchAsc;
                }

                decimal? resolvedBenchEntry = benchAtSignal;
                if ((!resolvedBenchEntry.HasValue || resolvedBenchEntry.Value <= 0m) && benchAsc.Count > 0)
                {
                    var bEntry = benchAsc.LastOrDefault(b => b.Date.Date <= signalTs.Date);
                    if (bEntry != null && bEntry.Close > 0m) resolvedBenchEntry = bEntry.Close;
                }

                foreach (int horizon in DefaultHorizons)
                {
                    string key = BuildRejectedOutcomeKey(ticker, ts, horizon, decision);
                    if (existingKeys.Contains(key)) continue;

                    if (postCandles.Count < horizon)
                    {
                        bool isStalePartial = (now.Date - signalTs.Date).TotalDays > 90.0 &&
                                              (now.Date - postCandles[postCandles.Count - 1].Date.Date).TotalDays > 30.0;
                        if (isStalePartial)
                        {
                            var expiredObj = new
                            {
                                schema_version = 2,
                                signal_id = signalId,
                                ts = ts,
                                evaluated_at = now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
                                ticker = ticker,
                                name = name,
                                market = market,
                                source = source,
                                decision = decision,
                                primary_guard = primaryGuard,
                                guards = rawGuards,
                                strategy_version = strategyVersion,
                                horizon_days = horizon,
                                horizon_unit = "trading_days",
                                status = "unverifiable_window_expired"
                            };
                            newLines.Add(JsonConvert.SerializeObject(expiredObj, Formatting.None));
                            existingKeys.Add(key);
                        }
                        continue;
                    }

                    var window = postCandles.Take(horizon).ToList();
                    var firstCandle = window[0];
                    var exitCandle = window[horizon - 1];

                    var ret = ComputeReturns(entryPrice, exitCandle.Close, market);
                    decimal nextOpenPrice = firstCandle.Open > 0m ? firstCandle.Open : firstCandle.Close;
                    var nextOpenRet = ComputeReturns(nextOpenPrice, exitCandle.Close, market);

                    decimal maxHigh = window.Max(c => c.High > 0m ? c.High : c.Close);
                    decimal minLow = window.Min(c => c.Low > 0m ? c.Low : c.Close);
                    decimal mfePct = Math.Round((maxHigh - entryPrice) / entryPrice * 100m, 2);
                    decimal maePct = Math.Round((minLow - entryPrice) / entryPrice * 100m, 2);

                    // [Muse X] target/stop 한쪽만 유효하면 각각 독립 산출, first_hit만 둘 다 유효할 때 계산(그 외 not_applicable)
                    bool hasTarget = targetPrice > 0m;
                    bool hasStop = stopPrice > 0m;
                    bool rawHitTarget = false;
                    bool rawHitStop = false;
                    string firstHit = (hasTarget && hasStop) ? "none" : "not_applicable";

                    foreach (var c in window)
                    {
                        decimal hi = c.High > 0m ? c.High : c.Close;
                        decimal lo = c.Low > 0m ? c.Low : c.Close;
                        bool tHitDay = hasTarget && hi >= targetPrice;
                        bool sHitDay = hasStop && lo <= stopPrice;
                        if (tHitDay) rawHitTarget = true;
                        if (sHitDay) rawHitStop = true;

                        if (hasTarget && hasStop && firstHit == "none")
                        {
                            if (tHitDay && sHitDay) firstHit = "both_same_day";
                            else if (sHitDay) firstHit = "stop_first";
                            else if (tHitDay) firstHit = "target_first";
                        }
                    }

                    bool? hitTargetOut = hasTarget ? (bool?)rawHitTarget : null;
                    bool? hitStopOut = hasStop ? (bool?)rawHitStop : null;

                    decimal? benchReturnPct = null;
                    decimal? excessReturnPct = null;
                    if (resolvedBenchEntry.HasValue && resolvedBenchEntry.Value > 0m && benchAsc.Count > 0)
                    {
                        var bExit = benchAsc.LastOrDefault(b => b.Date.Date <= exitCandle.Date.Date);
                        if (bExit != null && bExit.Close > 0m)
                        {
                            benchReturnPct = Math.Round((bExit.Close - resolvedBenchEntry.Value) / resolvedBenchEntry.Value * 100m, 2);
                            excessReturnPct = Math.Round(ret.NetReturnPct - benchReturnPct.Value, 2);
                        }
                    }

                    var outcomeObj = new
                    {
                        schema_version = 2,
                        signal_id = signalId,
                        ts = ts,
                        evaluated_at = now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
                        ticker = ticker,
                        name = name,
                        market = market,
                        source = source,
                        decision = decision,
                        primary_guard = primaryGuard,
                        guards = rawGuards,
                        action = action,
                        strategy_version = strategyVersion,
                        horizon_days = horizon,
                        horizon_unit = "trading_days",
                        status = "evaluated",
                        price_at_signal = entryPrice,
                        next_open_price = nextOpenPrice,
                        price_at_horizon = exitCandle.Close,
                        price_date = exitCandle.Date.ToString("yyyy-MM-dd"),
                        gross_return_pct = ret.GrossReturnPct,
                        net_return_pct = ret.NetReturnPct,
                        next_open_net_return_pct = nextOpenRet.NetReturnPct,
                        mfe_pct = mfePct,
                        mae_pct = maePct,
                        benchmark_symbol = benchSymbol,
                        benchmark_return_pct = benchReturnPct,
                        excess_return_pct = excessReturnPct,
                        cost_breakdown = new
                        {
                            fee_tax_pct = ret.FeeTaxPct,
                            slippage_pct = ret.SlippagePct,
                            total_cost_pct = ret.TotalCostPct
                        },
                        hit_target = hitTargetOut,
                        hit_stop = hitStopOut,
                        first_hit = firstHit
                    };

                    newLines.Add(JsonConvert.SerializeObject(outcomeObj, Formatting.None));
                    existingKeys.Add(key);
                }
            }

            if (newLines.Count > 0)
            {
                lock (_fileLock)
                {
                    string dir = Path.GetDirectoryName(outPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                    File.AppendAllLines(outPath, newLines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                }
            }

            return newLines.Count;
        }

        private static HashSet<string> LoadExistingRejectedOutcomeKeys(string outPath)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(outPath)) return keys;

            string[] lines;
            try { lines = File.ReadAllLines(outPath, Encoding.UTF8); }
            catch { return keys; }

            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var obj = ParseJsonRawDates(line);
                if (obj == null) continue;
                try
                {
                    string ticker = obj["ticker"]?.ToString();
                    string ts = obj["ts"]?.ToString();
                    string decision = obj["decision"]?.ToString();
                    var hTok = obj["horizon_days"];
                    if (hTok == null || hTok.Type != JTokenType.Integer) continue;
                    int horizon = hTok.Value<int>();
                    if (!string.IsNullOrWhiteSpace(ticker) && !string.IsNullOrWhiteSpace(ts) &&
                        !string.IsNullOrWhiteSpace(decision) && horizon > 0)
                    {
                        keys.Add(BuildRejectedOutcomeKey(ticker, ts, horizon, decision));
                    }
                }
                catch { }
            }

            return keys;
        }

        private static decimal TryGetDecimal(JToken token)
        {
            if (token == null) return 0m;
            if (token.Type == JTokenType.Float || token.Type == JTokenType.Integer)
            {
                try { return token.Value<decimal>(); }
                catch { return 0m; }
            }
            return 0m;
        }

        private static HashSet<string> LoadExistingOutcomeKeys(string outPath)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(outPath)) return keys;

            string[] lines;
            try { lines = File.ReadAllLines(outPath, Encoding.UTF8); }
            catch { return keys; }

            // [Muse V] 줄 단위 try/catch 격리: 깨진 줄 1건이 뒤따르는 정상 기존 키 로드를 중단시켜 중복 평가를 유발하지 않도록 방어
            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var obj = ParseJsonRawDates(line);
                if (obj == null) continue;
                try
                {
                    string ticker = obj["ticker"]?.ToString();
                    string ts = obj["ts"]?.ToString();
                    var hTok = obj["horizon_days"];
                    if (hTok == null || hTok.Type != JTokenType.Integer) continue;
                    int horizon = hTok.Value<int>();
                    if (!string.IsNullOrWhiteSpace(ticker) && !string.IsNullOrWhiteSpace(ts) && horizon > 0)
                    {
                        keys.Add(BuildOutcomeKey(ticker, ts, horizon));
                    }
                }
                catch { }
            }

            return keys;
        }

        private static async Task<List<DailyCandle>> DefaultCandleSeriesResolverAsync(string ticker)
        {
            try
            {
                return await TechnicalIndicatorService.Fetch20DailyCandlesAsync(ticker).ConfigureAwait(false);
            }
            catch
            {
                return new List<DailyCandle>();
            }
        }

        private static async Task<List<DailyCandle>> DefaultBenchmarkSeriesResolverAsync(string benchSymbol)
        {
            var list = new List<DailyCandle>();
            try
            {
                bool isUs = string.Equals(benchSymbol, ".INX", StringComparison.OrdinalIgnoreCase);
                string url = isUs
                    ? "https://api.stock.naver.com/index/.INX/price?pageSize=60&page=1"
                    : "https://m.stock.naver.com/api/index/KOSPI/price?pageSize=60&page=1";

                using (var resp = await _benchHttpClient.GetAsync(url).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) return list;
                    string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(json)) return list;

                    var token = JToken.Parse(json);
                    JArray arr = token as JArray ?? (token as JObject)?["value"] as JArray;
                    if (arr == null) return list;

                    foreach (var it in arr)
                    {
                        string ds = it["localTradedAt"]?.ToString();
                        string cs = it["closePrice"]?.ToString()?.Replace(",", "").Trim();
                        if (DateTime.TryParse(ds, out DateTime dt) &&
                            decimal.TryParse(cs, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal close) &&
                            close > 0m)
                        {
                            list.Add(new DailyCandle { Date = dt.Date, Close = close, Open = close, High = close, Low = close });
                        }
                    }
                }
            }
            catch { }
            return list;
        }
    }
}
