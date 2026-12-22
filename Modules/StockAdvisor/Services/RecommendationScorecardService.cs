using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GateHelper.StockAdvisor.Services
{
    public class ScorecardOutcomeCell
    {
        public bool IsEvaluated { get; set; }
        public bool IsExpiredUnverifiable { get; set; }
        public decimal NetReturnPct { get; set; }
        public decimal? ExcessReturnPct { get; set; }
        public bool HitTarget { get; set; }
        public bool HitStop { get; set; }
        public string FirstHit { get; set; } = "none";
        public string HorizonUnit { get; set; } = "trading_days";

        public string ReturnDisplayText
        {
            get
            {
                if (IsExpiredUnverifiable) return "평가 불가(만료)";
                if (!IsEvaluated) return "평가 대기";
                string ret = $"{NetReturnPct:+0.00;-0.00;0.00}%";
                if (ExcessReturnPct.HasValue)
                    ret += $" (초과 {ExcessReturnPct.Value:+0.0;-0.0;0.0}%)";
                return ret;
            }
        }

        public string HitDisplayText
        {
            get
            {
                if (IsExpiredUnverifiable) return "-";
                if (!IsEvaluated) return "평가 대기";
                if (FirstHit == "same_day_both") return "목표·손절 동시";
                if (FirstHit == "target") return HitStop ? "목표선도달(후손절)" : "목표 도달";
                if (FirstHit == "stop") return HitTarget ? "손절선이탈(후반등)" : "손절 이탈";
                if (HitTarget && HitStop) return "목표·손절";
                if (HitTarget) return "목표 도달";
                if (HitStop) return "손절 이탈";
                return "미도달";
            }
        }
    }

    public class ScorecardRow
    {
        public string SignalId { get; set; } = string.Empty;
        public string RawTs { get; set; } = string.Empty;
        public DateTime SignalDate { get; set; } = DateTime.MinValue;
        public string SignalDateText => SignalDate != DateTime.MinValue ? SignalDate.ToString("yyyy-MM-dd") : "-";
        public string Market { get; set; } = "KR";
        public string Ticker { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty;
        public decimal PriceAtSignal { get; set; }
        public int TotalScore { get; set; }
        public int ChartScore { get; set; }
        public int SupplyFinanceScore { get; set; }
        public int NewsScore { get; set; }
        public int RiskScore { get; set; }
        public decimal TargetPrice { get; set; }
        public decimal StopLossPrice { get; set; }
        public string StrategyVersion { get; set; } = "unknown";
        public ScorecardOutcomeCell Horizon5 { get; set; } = new ScorecardOutcomeCell();
        public ScorecardOutcomeCell Horizon20 { get; set; } = new ScorecardOutcomeCell();
    }

    public class RejectedSignalRow
    {
        public DateTime SignalDate { get; set; } = DateTime.MinValue;
        public string SignalDateText => SignalDate != DateTime.MinValue ? SignalDate.ToString("yyyy-MM-dd") : "-";
        public string Market { get; set; } = "KR";
        public string Ticker { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Decision { get; set; } = "near_miss";
        public string Action { get; set; } = string.Empty;
        public decimal PriceAtSignal { get; set; }
        public int TotalScore { get; set; }
        public int ChartScore { get; set; }
        public int SupplyFinanceScore { get; set; }
        public int NewsScore { get; set; }
        public int RiskScore { get; set; }
        public string GuardsText { get; set; } = string.Empty;
    }

    public class SampleReadinessResult
    {
        public bool IsReady { get; set; }
        public string EvaluatedVersion { get; set; } = string.Empty;
        public int Samples5d { get; set; }
        public int Samples20d { get; set; }
        public int UniqueTickers5d { get; set; }
        public int UniqueSignalDays5d { get; set; }
        public int UniqueTickers20d { get; set; }
        public int UniqueSignalDays20d { get; set; }
    }

    public class RejectedOutcomeSummary
    {
        public string Decision { get; set; } = "guard_blocked";
        public string PrimaryGuard { get; set; } = "none";
        public int HorizonDays { get; set; }
        public int SampleCount { get; set; }
        public int UniqueTickers { get; set; }
        public int UniqueSignalDays { get; set; }
        public decimal AvgNetReturnPct { get; set; }
        public decimal MedianNetReturnPct { get; set; }
        public bool MeetsMinSampleThreshold => SampleCount >= OutcomeTrackingService.MinSampleSizeForTuning;
    }

    public class ScorecardLoadResult
    {
        public List<ScorecardRow> Recommendations { get; set; } = new List<ScorecardRow>();
        public List<RejectedSignalRow> RejectedSignals { get; set; } = new List<RejectedSignalRow>();
        public List<OutcomeGroupSummary> Summaries { get; set; } = new List<OutcomeGroupSummary>();
        public List<RejectedOutcomeSummary> RejectedSummaries { get; set; } = new List<RejectedOutcomeSummary>();
        public List<string> ReadErrors { get; set; } = new List<string>();
        public int SkippedMalformedLines { get; set; }
        public bool HasReadError => ReadErrors.Count > 0;
        public bool HasAnyRecommendations => Recommendations.Count > 0;
        public bool HasAnyRejected => RejectedSignals.Count > 0;
    }

    /// <summary>
    /// recommendations.jsonl / outcomes.jsonl / rejected_signals.jsonl을 읽기 전용으로 파싱·조인·필터링하는 성적표 로더.
    /// (파일 수정·네트워크 호출·타이머 0% — UI와 단위 테스트 공용)
    /// </summary>
    public static class RecommendationScorecardService
    {
        public static ScorecardLoadResult Load(
            string recommendationsPath = null,
            string outcomesPath = null,
            string rejectedPath = null,
            int? recentDays = null,
            string marketFilter = null,
            DateTime? asOfDate = null,
            string rejectedOutcomesPath = null)
        {
            string recPath = string.IsNullOrWhiteSpace(recommendationsPath) ? RecommendationLogService.ResolveLogFilePath() : recommendationsPath;
            string outPath = string.IsNullOrWhiteSpace(outcomesPath) ? OutcomeTrackingService.ResolveOutcomesPath() : outcomesPath;
            string rejPath = string.IsNullOrWhiteSpace(rejectedPath) ? RecommendationLogService.ResolveRejectedLogFilePath() : rejectedPath;
            string rejOutPath = string.IsNullOrWhiteSpace(rejectedOutcomesPath) ? OutcomeTrackingService.ResolveRejectedOutcomesPath() : rejectedOutcomesPath;

            DateTime cutoffDate = (recentDays.HasValue && recentDays.Value > 0)
                ? (asOfDate ?? DateTime.Today).Date.AddDays(-recentDays.Value)
                : DateTime.MinValue;

            var result = new ScorecardLoadResult();
            int malformed = 0;

            // 1. outcomes.jsonl 맵 구성 (ticker|ts|horizon -> JObject)
            var outcomeMap = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(outPath))
            {
                var outLines = SafeReadLines(outPath, out string outErr);
                if (!string.IsNullOrEmpty(outErr)) result.ReadErrors.Add($"outcomes.jsonl: {outErr}");
                foreach (string line in outLines)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var obj = ParseRaw(line);
                    if (obj == null) { malformed++; continue; }
                    try
                    {
                        string ticker = obj["ticker"]?.ToString();
                        string ts = obj["ts"]?.ToString();
                        int horizon = obj["horizon_days"]?.Value<int>() ?? 0;
                        // 타입 검증: 평가 완료 행이면 net_return_pct가 숫자여야 함
                        string status = obj["status"]?.ToString();
                        if (!string.Equals(status, "unverifiable_window_expired", StringComparison.OrdinalIgnoreCase))
                        {
                            var _ = obj["net_return_pct"]?.Value<decimal>() ?? 0m;
                        }
                        if (!string.IsNullOrWhiteSpace(ticker) && !string.IsNullOrWhiteSpace(ts) && horizon > 0)
                        {
                            outcomeMap[OutcomeTrackingService.BuildOutcomeKey(ticker, ts, horizon)] = obj;
                        }
                        else
                        {
                            malformed++;
                        }
                    }
                    catch
                    {
                        malformed++;
                    }
                }
            }

            // 2. recommendations.jsonl 파싱 + 성과 조인
            if (File.Exists(recPath))
            {
                var recLines = SafeReadLines(recPath, out string recErr);
                if (!string.IsNullOrEmpty(recErr)) result.ReadErrors.Add($"recommendations.jsonl: {recErr}");
                foreach (string line in recLines)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var obj = ParseRaw(line);
                    if (obj == null) { malformed++; continue; }

                    try
                    {
                        string ts = obj["ts"]?.ToString()?.Trim();
                        string ticker = obj["ticker"]?.ToString()?.Trim();
                        if (string.IsNullOrWhiteSpace(ts) || string.IsNullOrWhiteSpace(ticker)) { malformed++; continue; }

                        DateTime sigDate = ParseSignalDate(ts);
                        string market = (obj["market"]?.ToString() ?? "KR").Trim().ToUpperInvariant();

                        if (cutoffDate != DateTime.MinValue && sigDate != DateTime.MinValue && sigDate.Date < cutoffDate) continue;
                        if (!string.IsNullOrWhiteSpace(marketFilter) &&
                            !string.Equals(marketFilter, "ALL", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(market, marketFilter, StringComparison.OrdinalIgnoreCase)) continue;

                        var row = new ScorecardRow
                        {
                            SignalId = obj["signal_id"]?.ToString() ?? string.Empty,
                            RawTs = ts,
                            SignalDate = sigDate,
                            Market = market,
                            Ticker = ticker,
                            Name = obj["name"]?.ToString() ?? ticker,
                            Action = obj["action"]?.ToString() ?? "매수추천",
                            PriceAtSignal = obj["price_at_signal"]?.Value<decimal>() ?? 0m,
                            TotalScore = obj["scores"]?["total"]?.Value<int>() ?? 0,
                            ChartScore = obj["scores"]?["chart"]?.Value<int>() ?? 0,
                            SupplyFinanceScore = obj["scores"]?["supply_finance"]?.Value<int>() ?? 0,
                            NewsScore = obj["scores"]?["news_disclosure"]?.Value<int>() ?? 0,
                            RiskScore = obj["scores"]?["risk_reward"]?.Value<int>() ?? 0,
                            TargetPrice = obj["target"]?.Value<decimal>() ?? 0m,
                            StopLossPrice = obj["stop_loss"]?.Value<decimal>() ?? 0m,
                            StrategyVersion = obj["strategy_version"]?.ToString() ?? "unknown",
                            Horizon5 = BuildOutcomeCell(outcomeMap, ticker, ts, 5, ref malformed),
                            Horizon20 = BuildOutcomeCell(outcomeMap, ticker, ts, 20, ref malformed)
                        };
                        result.Recommendations.Add(row);
                    }
                    catch
                    {
                        malformed++;
                    }
                }
            }

            // 최신 날짜순 정렬
            result.Recommendations = result.Recommendations
                .OrderByDescending(r => r.SignalDate)
                .ThenByDescending(r => r.RawTs, StringComparer.Ordinal)
                .ToList();

            // 3. rejected_signals.jsonl 파싱
            if (File.Exists(rejPath))
            {
                var rejLines = SafeReadLines(rejPath, out string rejErr);
                if (!string.IsNullOrEmpty(rejErr)) result.ReadErrors.Add($"rejected_signals.jsonl: {rejErr}");
                foreach (string line in rejLines)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var obj = ParseRaw(line);
                    if (obj == null) { malformed++; continue; }

                    try
                    {
                        string ts = obj["ts"]?.ToString()?.Trim();
                        string ticker = obj["ticker"]?.ToString()?.Trim();
                        if (string.IsNullOrWhiteSpace(ts) || string.IsNullOrWhiteSpace(ticker)) { malformed++; continue; }

                        DateTime sigDate = ParseSignalDate(ts);
                        string market = (obj["market"]?.ToString() ?? "KR").Trim().ToUpperInvariant();

                        if (cutoffDate != DateTime.MinValue && sigDate != DateTime.MinValue && sigDate.Date < cutoffDate) continue;
                        if (!string.IsNullOrWhiteSpace(marketFilter) &&
                            !string.Equals(marketFilter, "ALL", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(market, marketFilter, StringComparison.OrdinalIgnoreCase)) continue;

                        var guardsArr = obj["guards"] as JArray;
                        string guardsText = guardsArr != null && guardsArr.Count > 0
                            ? string.Join(", ", guardsArr.Select(g => g.ToString()))
                            : "-";

                        result.RejectedSignals.Add(new RejectedSignalRow
                        {
                            SignalDate = sigDate,
                            Market = market,
                            Ticker = ticker,
                            Name = obj["name"]?.ToString() ?? ticker,
                            Decision = obj["decision"]?.ToString() ?? "near_miss",
                            Action = obj["action"]?.ToString() ?? "관망",
                            PriceAtSignal = obj["price_at_signal"]?.Value<decimal>() ?? 0m,
                            TotalScore = obj["scores"]?["total"]?.Value<int>() ?? 0,
                            ChartScore = obj["scores"]?["chart"]?.Value<int>() ?? 0,
                            SupplyFinanceScore = obj["scores"]?["supply_finance"]?.Value<int>() ?? 0,
                            NewsScore = obj["scores"]?["news_disclosure"]?.Value<int>() ?? 0,
                            RiskScore = obj["scores"]?["risk_reward"]?.Value<int>() ?? 0,
                            GuardsText = guardsText
                        });
                    }
                    catch
                    {
                        malformed++;
                    }
                }
            }

            result.RejectedSignals = result.RejectedSignals
                .OrderByDescending(r => r.SignalDate)
                .ToList();

            // 4. 상단 요약은 현재 기간·시장 필터와 동일한 조건으로 OutcomeTrackingService.SummarizeOutcomes() 재사용
            result.Summaries = OutcomeTrackingService.SummarizeOutcomes(outPath, recentDays, marketFilter, asOfDate);
            // 5. [Muse AB] 탈락·차단 사후 성과(rejected_outcomes.jsonl)는 매수 추천 요약과 완전 분리해 별도 집계
            result.RejectedSummaries = SummarizeRejectedOutcomes(rejOutPath, recentDays, marketFilter, asOfDate);
            result.SkippedMalformedLines = malformed;
            return result;
        }

        /// <summary>
        /// [Muse AB] rejected_outcomes.jsonl을 읽기 전용으로 파싱해 decision·primary_guard·horizon별 요약(고유 종목·신호일 포함)을 반환합니다.
        /// (매수 추천 요약과 절대 섞지 않음, unverifiable_window_expired 및 held_skip 제외)
        /// </summary>
        public static List<RejectedOutcomeSummary> SummarizeRejectedOutcomes(
            string rejectedOutcomesPath,
            int? recentDays = null,
            string marketFilter = null,
            DateTime? asOfDate = null)
        {
            var result = new List<RejectedOutcomeSummary>();
            if (string.IsNullOrWhiteSpace(rejectedOutcomesPath) || !File.Exists(rejectedOutcomesPath)) return result;

            DateTime cutoffDate = (recentDays.HasValue && recentDays.Value > 0)
                ? (asOfDate ?? DateTime.Today).Date.AddDays(-recentDays.Value)
                : DateTime.MinValue;

            var rows = new List<(string Decision, string PrimaryGuard, int Horizon, string Ticker, string SignalDay, decimal NetRet)>();
            var lines = SafeReadLines(rejectedOutcomesPath, out _);
            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var obj = ParseRaw(line);
                if (obj == null) continue;
                try
                {
                    if (string.Equals(obj["status"]?.ToString(), "unverifiable_window_expired", StringComparison.OrdinalIgnoreCase)) continue;
                    string decision = obj["decision"]?.ToString()?.Trim();
                    if (!string.Equals(decision, "near_miss", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(decision, "guard_blocked", StringComparison.OrdinalIgnoreCase)) continue;

                    string ts = obj["ts"]?.ToString()?.Trim();
                    string ticker = obj["ticker"]?.ToString()?.Trim();
                    if (string.IsNullOrWhiteSpace(ts) || string.IsNullOrWhiteSpace(ticker)) continue;

                    DateTime sigDate = ParseSignalDate(ts);
                    string market = (obj["market"]?.ToString() ?? "KR").Trim().ToUpperInvariant();
                    if (cutoffDate != DateTime.MinValue && sigDate != DateTime.MinValue && sigDate.Date < cutoffDate) continue;
                    if (!string.IsNullOrWhiteSpace(marketFilter) &&
                        !string.Equals(marketFilter, "ALL", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(market, marketFilter, StringComparison.OrdinalIgnoreCase)) continue;

                    var hTok = obj["horizon_days"];
                    var retTok = obj["net_return_pct"];
                    if (hTok == null || hTok.Type != JTokenType.Integer) continue;
                    if (retTok == null || (retTok.Type != JTokenType.Float && retTok.Type != JTokenType.Integer)) continue;

                    int horizon = hTok.Value<int>();
                    if (horizon <= 0) continue;
                    decimal netRet = retTok.Value<decimal>();
                    string primaryGuard = obj["primary_guard"]?.ToString()?.Trim();
                    if (string.IsNullOrWhiteSpace(primaryGuard)) primaryGuard = "none";

                    string sigDay = sigDate != DateTime.MinValue ? sigDate.ToString("yyyy-MM-dd") : ts.Substring(0, Math.Min(10, ts.Length));
                    rows.Add((decision.ToLowerInvariant(), primaryGuard.ToLowerInvariant(), horizon, ticker.ToUpperInvariant(), sigDay, netRet));
                }
                catch { }
            }

            foreach (var grp in rows.GroupBy(r => new { r.Decision, r.PrimaryGuard, r.Horizon })
                                    .OrderByDescending(g => g.Count())
                                    .ThenBy(g => g.Key.Decision)
                                    .ThenBy(g => g.Key.PrimaryGuard)
                                    .ThenBy(g => g.Key.Horizon))
            {
                var rets = grp.Select(x => x.NetRet).OrderBy(x => x).ToList();
                int n = rets.Count;
                decimal median = (n % 2 == 1) ? rets[n / 2] : Math.Round((rets[n / 2 - 1] + rets[n / 2]) / 2m, 2);

                result.Add(new RejectedOutcomeSummary
                {
                    Decision = grp.Key.Decision,
                    PrimaryGuard = grp.Key.PrimaryGuard,
                    HorizonDays = grp.Key.Horizon,
                    SampleCount = n,
                    UniqueTickers = grp.Select(x => x.Ticker).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    UniqueSignalDays = grp.Select(x => x.SignalDay).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    AvgNetReturnPct = Math.Round(rets.Average(), 2),
                    MedianNetReturnPct = median
                });
            }

            return result;
        }

        /// <summary>
        /// [Muse U] 동일 strategy_version 내에서 거래일 5일·20일 표본이 모두 최소 기준(30건) 이상인지 판정합니다.
        /// (서로 다른 버전의 5일·20일 최대값을 섞어 충족으로 오판하지 않도록 버전별 독립 판정)
        /// </summary>
        public static SampleReadinessResult EvaluateSampleReadiness(List<OutcomeGroupSummary> summaries)
        {
            var res = new SampleReadinessResult();
            if (summaries == null || summaries.Count == 0) return res;

            int minRequired = OutcomeTrackingService.MinSampleSizeForTuning;
            var tradingGroups = summaries
                .Where(s => string.Equals(s.HorizonUnit, "trading_days", StringComparison.OrdinalIgnoreCase))
                .GroupBy(s => s.StrategyVersion ?? "unknown")
                .Select(g =>
                {
                    var g5 = g.Where(x => x.HorizonDays == 5).OrderByDescending(x => x.SampleCount).FirstOrDefault();
                    var g20 = g.Where(x => x.HorizonDays == 20).OrderByDescending(x => x.SampleCount).FirstOrDefault();
                    return new
                    {
                        Version = g.Key,
                        N5 = g5?.SampleCount ?? 0,
                        N20 = g20?.SampleCount ?? 0,
                        UT5 = g5?.UniqueTickers ?? 0,
                        UD5 = g5?.UniqueSignalDays ?? 0,
                        UT20 = g20?.UniqueTickers ?? 0,
                        UD20 = g20?.UniqueSignalDays ?? 0
                    };
                })
                .ToList();

            if (tradingGroups.Count == 0) return res;

            var ready = tradingGroups
                .Where(x => x.N5 >= minRequired && x.N20 >= minRequired)
                .OrderByDescending(x => Math.Min(x.N5, x.N20))
                .ThenByDescending(x => x.N5 + x.N20)
                .FirstOrDefault();

            if (ready != null)
            {
                res.IsReady = true;
                res.EvaluatedVersion = ready.Version;
                res.Samples5d = ready.N5;
                res.Samples20d = ready.N20;
                res.UniqueTickers5d = ready.UT5;
                res.UniqueSignalDays5d = ready.UD5;
                res.UniqueTickers20d = ready.UT20;
                res.UniqueSignalDays20d = ready.UD20;
                return res;
            }

            var best = tradingGroups
                .OrderByDescending(x => Math.Min(x.N5, x.N20))
                .ThenByDescending(x => x.N5 + x.N20)
                .First();

            res.IsReady = false;
            res.EvaluatedVersion = best.Version;
            res.Samples5d = best.N5;
            res.Samples20d = best.N20;
            res.UniqueTickers5d = best.UT5;
            res.UniqueSignalDays5d = best.UD5;
            res.UniqueTickers20d = best.UT20;
            res.UniqueSignalDays20d = best.UD20;
            return res;
        }

        private static ScorecardOutcomeCell BuildOutcomeCell(Dictionary<string, JObject> map, string ticker, string ts, int horizon, ref int malformedCount)
        {
            var cell = new ScorecardOutcomeCell();
            string key = OutcomeTrackingService.BuildOutcomeKey(ticker, ts, horizon);
            if (!map.TryGetValue(key, out var obj) || obj == null) return cell;

            try
            {
                string status = obj["status"]?.ToString();
                if (string.Equals(status, "unverifiable_window_expired", StringComparison.OrdinalIgnoreCase))
                {
                    cell.IsExpiredUnverifiable = true;
                    return cell;
                }

                cell.NetReturnPct = obj["net_return_pct"]?.Value<decimal>() ?? 0m;
                cell.ExcessReturnPct = (obj["excess_return_pct"]?.Type == JTokenType.Float || obj["excess_return_pct"]?.Type == JTokenType.Integer)
                    ? obj["excess_return_pct"].Value<decimal>()
                    : (decimal?)null;
                cell.HitTarget = obj["hit_target"]?.Type == JTokenType.Boolean && obj["hit_target"].Value<bool>();
                cell.HitStop = obj["hit_stop"]?.Type == JTokenType.Boolean && obj["hit_stop"].Value<bool>();
                cell.FirstHit = obj["first_hit"]?.ToString() ?? "none";
                cell.HorizonUnit = obj["horizon_unit"]?.ToString() ?? "calendar_days";
                cell.IsEvaluated = true;
                return cell;
            }
            catch
            {
                // [Muse R] 성과 셀 1건의 타입 오류가 추천 행 전체를 탈락시키지 않도록 셀 단위로 격리
                malformedCount++;
                return new ScorecardOutcomeCell();
            }
        }

        private static IEnumerable<string> SafeReadLines(string path, out string readError)
        {
            readError = null;
            try
            {
                return File.ReadAllLines(path, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                readError = ex.Message;
                return Array.Empty<string>();
            }
        }

        private static JObject ParseRaw(string line)
        {
            try
            {
                using (var sr = new StringReader(line))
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

        private static DateTime ParseSignalDate(string ts)
        {
            if (DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset dto))
                return dto.Date;
            if (ts != null && ts.Length >= 10 && DateTime.TryParseExact(ts.Substring(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d))
                return d;
            return DateTime.MinValue;
        }
    }
}
