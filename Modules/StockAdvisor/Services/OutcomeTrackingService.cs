using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using GateHelper.StockAdvisor.Models;

namespace GateHelper.StockAdvisor.Services
{
    /// <summary>
    /// recommendations.jsonl에 기록된 매수 추천의 사후 5일·20일 성과를 추적하여
    /// 프로젝트 루트 outcomes.jsonl에 append하는 사후 검증 서비스.
    /// (ticker + ts + horizon_days 복합 키로 추천 기록과 1:1 정확 연결, 수수료·세금·슬리피지 반영/미반영 수익률 구분 기록)
    /// </summary>
    public static class OutcomeTrackingService
    {
        public static readonly int[] DefaultHorizons = new[] { 5, 20 };

        // 시장별 왕복 거래비용 + 슬리피지 기준 (백분율 %)
        // KR: 왕복 위탁수수료 0.03% (0.015%×2) + 증권거래세 0.18% = 0.21%, 슬리피지 0.10% (0.05%×2) -> 합계 0.31%
        public const decimal KrFeeTaxPercent = 0.21m;
        public const decimal KrSlippagePercent = 0.10m;

        // US: 왕복 위탁수수료 0.50% (0.25%×2) + SEC/FINRA 제비용 0.01% = 0.51%, 슬리피지 0.10% (0.05%×2) -> 합계 0.61%
        public const decimal UsFeeTaxPercent = 0.51m;
        public const decimal UsSlippagePercent = 0.10m;

        private static readonly object _fileLock = new object();
        private static DateTime _lastAutoRunUtc = DateTime.MinValue;

        /// <summary>
        /// 테스트용 경로 오버라이드 (null이면 프로젝트 루트 recommendations.jsonl / outcomes.jsonl 사용)
        /// </summary>
        public static string RecommendationsPathOverride { get; set; } = null;
        public static string OutcomesPathOverride { get; set; } = null;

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
                await EvaluatePendingOutcomesAsync(DateTimeOffset.Now, null).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "OutcomeTrackingService.TryEvaluatePendingOutcomesThrottledAsync");
            }
        }

        /// <summary>
        /// recommendations.jsonl에서 5일·20일 경과 미평가 추천을 찾아 outcomes.jsonl에 기록합니다.
        /// </summary>
        /// <param name="asOfNow">평가 기준 시각 (테스트 시 임의 미래 시각 주입 가능)</param>
        /// <param name="priceResolver">종목코드·목표일 기준으로 (발견여부, 실제종가일, 종가)를 반환하는 해결기 (null이면 네이버 일봉 조회 사용)</param>
        /// <returns>이번 실행에서 새로 기록된 성과 건수</returns>
        public static async Task<int> EvaluatePendingOutcomesAsync(
            DateTimeOffset? asOfNow = null,
            Func<string, DateTime, Task<(bool Found, DateTime PriceDate, decimal ClosePrice)>> priceResolver = null)
        {
            DateTimeOffset now = asOfNow ?? DateTimeOffset.Now;
            string recPath = ResolveRecommendationsPath();
            string outPath = ResolveOutcomesPath();

            if (!File.Exists(recPath)) return 0;

            var existingKeys = LoadExistingOutcomeKeys(outPath);
            var recLines = File.ReadAllLines(recPath, Encoding.UTF8);
            var resolver = priceResolver ?? DefaultCandlePriceResolverAsync;

            var newLines = new List<string>();
            foreach (string rawLine in recLines)
            {
                if (string.IsNullOrWhiteSpace(rawLine)) continue;

                JObject rec = ParseJsonRawDates(rawLine);
                if (rec == null) continue;

                string ts = rec["ts"]?.ToString()?.Trim();
                string ticker = rec["ticker"]?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(ts) || string.IsNullOrWhiteSpace(ticker)) continue;

                if (!DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset signalTs))
                {
                    continue;
                }

                decimal entryPrice = rec["price_at_signal"]?.Value<decimal>() ?? 0m;
                if (entryPrice <= 0m) continue;

                string name = rec["name"]?.ToString() ?? string.Empty;
                string market = rec["market"]?.ToString() ?? (MarketFormatHelper.IsUsTicker(ticker) ? "US" : "KR");
                string action = rec["action"]?.ToString() ?? string.Empty;
                string strategyVersion = rec["strategy_version"]?.ToString() ?? "unknown";
                decimal targetPrice = rec["target"]?.Value<decimal>() ?? 0m;
                decimal stopPrice = rec["stop_loss"]?.Value<decimal>() ?? 0m;

                foreach (int horizon in DefaultHorizons)
                {
                    string key = BuildOutcomeKey(ticker, ts, horizon);
                    if (existingKeys.Contains(key)) continue;

                    DateTime targetDate = signalTs.Date.AddDays(horizon);
                    if (now.Date < targetDate) continue; // 아직 해당 기간 미경과

                    var priceRes = await resolver(ticker, targetDate).ConfigureAwait(false);
                    if (!priceRes.Found || priceRes.ClosePrice <= 0m) continue;

                    var ret = ComputeReturns(entryPrice, priceRes.ClosePrice, market);

                    var outcomeObj = new
                    {
                        ts = ts,
                        evaluated_at = now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
                        ticker = ticker,
                        name = name,
                        market = market,
                        action = action,
                        strategy_version = strategyVersion,
                        horizon_days = horizon,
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

                    string jsonLine = JsonConvert.SerializeObject(outcomeObj, Formatting.None);
                    newLines.Add(jsonLine);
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

        private static string BuildOutcomeKey(string ticker, string ts, int horizonDays)
        {
            return $"{ticker.Trim().ToUpperInvariant()}|{ts.Trim()}|{horizonDays}";
        }

        private static HashSet<string> LoadExistingOutcomeKeys(string outPath)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(outPath)) return keys;

            try
            {
                foreach (string line in File.ReadAllLines(outPath, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var obj = ParseJsonRawDates(line);
                    if (obj == null) continue;
                    string ticker = obj["ticker"]?.ToString();
                    string ts = obj["ts"]?.ToString();
                    int horizon = obj["horizon_days"]?.Value<int>() ?? 0;
                    if (!string.IsNullOrWhiteSpace(ticker) && !string.IsNullOrWhiteSpace(ts) && horizon > 0)
                    {
                        keys.Add(BuildOutcomeKey(ticker, ts, horizon));
                    }
                }
            }
            catch { }

            return keys;
        }

        private static async Task<(bool Found, DateTime PriceDate, decimal ClosePrice)> DefaultCandlePriceResolverAsync(string ticker, DateTime targetDate)
        {
            try
            {
                var ind = await TechnicalIndicatorService.AnalyzeIndicatorsAsync(ticker, 0m).ConfigureAwait(false);
                if (ind == null || !ind.IsSuccess || ind.Candles == null || ind.Candles.Count == 0)
                {
                    return (false, DateTime.MinValue, 0m);
                }

                // targetDate 당일 또는 이후 가장 가까운 영업일 종가 탐색 (미래 선참조 없이 targetDate 도달 영업일 종가 사용)
                DailyCandle matched = null;
                DateTime matchedDate = DateTime.MaxValue;
                foreach (var c in ind.Candles)
                {
                    if (c.Date == DateTime.MinValue || c.Close <= 0m) continue;
                    if (c.Date.Date >= targetDate.Date && c.Date.Date < matchedDate)
                    {
                        matchedDate = c.Date.Date;
                        matched = c;
                    }
                }

                if (matched != null)
                {
                    return (true, matchedDate, matched.Close);
                }
            }
            catch { }

            return (false, DateTime.MinValue, 0m);
        }
    }
}
