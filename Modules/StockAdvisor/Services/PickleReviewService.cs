using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using GateHelper.StockAdvisor.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GateHelper.StockAdvisor.Services
{
    public enum PickleRowStatus
    {
        Matched,
        Unmatched,
        FormatError
    }

    public class PickleParsedRow
    {
        public int LineNumber { get; set; }
        public string RawLine { get; set; } = string.Empty;
        public string Ticker { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Verdict { get; set; } = string.Empty; // "통과" / "보류" / "탈락"
        public decimal? Score { get; set; }
        public string ReviewDate { get; set; } = string.Empty; // YYYY-MM-DD
        public string Reason { get; set; } = string.Empty;

        public PickleRowStatus Status { get; set; } = PickleRowStatus.FormatError;
        public string ErrorReason { get; set; } = string.Empty;
        public string MatchedSignalId { get; set; } = string.Empty;
        public string MatchedRecTs { get; set; } = string.Empty;
        public string MatchedMarket { get; set; } = string.Empty;
        public string MatchedMarketDate { get; set; } = string.Empty;
        public string MatchedName { get; set; } = string.Empty;
        public string ConflictWithExistingVerdict { get; set; } = string.Empty;
    }

    public class PickleParseResult
    {
        public string SourceHeader { get; set; } = string.Empty;
        public string GeneratedHeader { get; set; } = string.Empty;
        public bool HasUnexpectedSourceWarning { get; set; } = false;
        public string SourceWarningMessage { get; set; } = string.Empty;
        public List<PickleParsedRow> Rows { get; set; } = new List<PickleParsedRow>();

        public int MatchedCount => Rows.Count(r => r.Status == PickleRowStatus.Matched);
        public int UnmatchedCount => Rows.Count(r => r.Status == PickleRowStatus.Unmatched);
        public int FormatErrorCount => Rows.Count(r => r.Status == PickleRowStatus.FormatError);
        public int SaveableCount => Rows.Count(r => r.Status == PickleRowStatus.Matched || r.Status == PickleRowStatus.Unmatched);
    }

    public class PickleOutcomeGroupSummary
    {
        public string PickleVerdict { get; set; } = string.Empty; // 통과 / 보류 / 탈락 / 미검토
        public int HorizonDays { get; set; }
        public int SampleCount { get; set; }
        public int UniqueTickers { get; set; }
        public int UniqueSignalDays { get; set; }
        public decimal WinRatePct { get; set; }
        public decimal AvgNetReturnPct { get; set; }
        public decimal TargetHitRatePct { get; set; }
        public bool MeetsMinSampleThreshold => SampleCount >= OutcomeTrackingService.MinSampleSizeForTuning;
    }

    /// <summary>
    /// [Muse CI] 피클 보조 검토 연동 서비스 (기록·표시·성적표 분리 비교 전용 · 매수 게이트/점수/주문 0% 무영향)
    /// </summary>
    public static class PickleReviewService
    {
        public const string ExportSourceHeader = "# 출처: StockAdvisor 주력 추천목록";
        public const string ExpectedPickleSourceKeyword = "피클";
        public const string CsvHeaderLine = "종목코드,종목명,판정,점수,기준일,근거";

        private static readonly object _fileLock = new object();

        public static string PickleReviewsPathOverride { get; set; }

        public static string ResolvePickleReviewsPath()
        {
            if (!string.IsNullOrWhiteSpace(PickleReviewsPathOverride))
            {
                return PickleReviewsPathOverride;
            }
            string recPath = RecommendationLogService.ResolveLogFilePath();
            string dir = Path.GetDirectoryName(recPath);
            if (string.IsNullOrWhiteSpace(dir)) dir = AppDomain.CurrentDomain.BaseDirectory;
            return Path.Combine(dir, "pickle_reviews.jsonl");
        }

        /// <summary>
        /// 기능 1: 현재 매수추천 종목 목록을 피클 검토용 CSV(출처 헤더 포함)로 내보냅니다.
        /// 한 줄 한 종목, 점수는 숫자만, 기준일은 YYYY-MM-DD.
        /// </summary>
        public static string ExportRecommendationsCsv(
            IEnumerable<StockHoldingItem> items,
            MarketRegion market,
            DateTimeOffset? generatedAt = null)
        {
            DateTimeOffset now = generatedAt ?? DateTimeOffset.Now;
            DateTime kstLocal = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById("Korea Standard Time")).DateTime;
            string marketDate = StockVerdictHelper.ToMarketDateString(now, market);

            var sb = new StringBuilder();
            sb.AppendLine(ExportSourceHeader);
            sb.AppendLine($"# 생성: {kstLocal:yyyy-MM-dd HH:mm} KST");
            sb.AppendLine(CsvHeaderLine);

            if (items != null)
            {
                var buyItems = new List<(StockHoldingItem Item, StockVerdictInfo Verdict)>();
                foreach (var itm in items)
                {
                    if (itm == null || string.IsNullOrWhiteSpace(itm.StockCode)) continue;
                    var v = StockVerdictHelper.Evaluate(itm);
                    if (v.CanBuy)
                    {
                        buyItems.Add((itm, v));
                    }
                }

                // 매수 우선순위 순 정렬
                var rankMap = BuyPriorityRankService.RankCandidates(buyItems.Select(x => x.Item).ToList());
                var orderedItems = buyItems
                    .OrderBy(x =>
                    {
                        string key = BuyPriorityRankService.NormalizeCode(x.Item.StockCode);
                        return rankMap.TryGetValue(key, out var info) ? info.Rank : int.MaxValue;
                    })
                    .ToList();

                foreach (var pair in orderedItems)
                {
                    var itm = pair.Item;
                    var v = pair.Verdict;
                    string code = EscapeCsvField((itm.StockCode ?? string.Empty).Trim());
                    string name = EscapeCsvField((itm.StockName ?? string.Empty).Trim());
                    string verdictText = EscapeCsvField((v.BadgeText ?? "매수추천").Trim());
                    string scoreNum = itm.FinalScore.ToString(CultureInfo.InvariantCulture);

                    var reasonParts = new List<string>();
                    if (!string.IsNullOrWhiteSpace(itm.TimingBadge)) reasonParts.Add(itm.TimingBadge.Trim());
                    if (!string.IsNullOrWhiteSpace(itm.MajorSupplyBadge)) reasonParts.Add(itm.MajorSupplyBadge.Trim());
                    if (!string.IsNullOrWhiteSpace(itm.LandmineBadge)) reasonParts.Add(itm.LandmineBadge.Trim());
                    if (itm.Rsi > 0m) reasonParts.Add($"RSI {itm.Rsi:F0}");
                    string reason = EscapeCsvField(string.Join(" · ", reasonParts));

                    sb.AppendLine($"{code},{name},{verdictText},{scoreNum},{marketDate},{reason}");
                }
            }

            return sb.ToString();
        }

        public const int MaxMatchLookbackDays = 3;

        /// <summary>
        /// 기능 2: 피클 검토의견 CSV를 파싱해 출처 확인·형식 검증·종목코드 기준 성적표 매칭 미리보기를 생성합니다.
        /// 형식 오류 행은 미리보기에서 사유와 함께 표시하고, 유효 행(매칭+미매칭) 저장을 막지 않습니다.
        /// </summary>
        public static PickleParseResult ParsePickleCsv(string rawCsv, string recommendationsPathOverride = null, string pickleReviewsPathOverride = null)
        {
            var result = new PickleParseResult();
            if (string.IsNullOrWhiteSpace(rawCsv)) return result;

            var recIndex = LoadRecommendationLookup(recommendationsPathOverride ?? RecommendationLogService.ResolveLogFilePath());
            var existingByTickerDate = LoadExistingVerdictMap(string.IsNullOrWhiteSpace(pickleReviewsPathOverride) ? ResolvePickleReviewsPath() : pickleReviewsPathOverride);
            string[] lines = rawCsv.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);

            for (int i = 0; i < lines.Length; i++)
            {
                string rawLine = lines[i];
                string trimmed = (rawLine ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(trimmed)) continue;

                // '#' 주석 줄은 데이터로 읽지 않고 출처/생성 헤더 확인에만 사용
                if (trimmed.StartsWith("#", StringComparison.Ordinal))
                {
                    string body = trimmed.TrimStart('#').Trim();
                    if (body.StartsWith("출처:", StringComparison.OrdinalIgnoreCase) ||
                        body.StartsWith("출처 :", StringComparison.OrdinalIgnoreCase))
                    {
                        result.SourceHeader = body;
                        bool looksLikeStockAdvisor = body.IndexOf("StockAdvisor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                     body.IndexOf("주력 추천목록", StringComparison.OrdinalIgnoreCase) >= 0;
                        bool looksLikePickle = body.IndexOf(ExpectedPickleSourceKeyword, StringComparison.OrdinalIgnoreCase) >= 0;
                        if (looksLikeStockAdvisor || !looksLikePickle)
                        {
                            result.HasUnexpectedSourceWarning = true;
                            result.SourceWarningMessage = looksLikeStockAdvisor
                                ? "⚠️ 출처 불일치 경고: StockAdvisor 주력 추천목록 CSV를 붙여넣은 것으로 보입니다. 피클 보조 검토의견 CSV인지 확인하세요."
                                : $"⚠️ 출처 확인 필요: 예상 출처('피클')와 다른 헤더입니다 ({body}).";
                        }
                    }
                    else if (body.StartsWith("생성:", StringComparison.OrdinalIgnoreCase) ||
                             body.StartsWith("생성 :", StringComparison.OrdinalIgnoreCase))
                    {
                        result.GeneratedHeader = body;
                    }
                    continue;
                }

                var fields = ParseCsvFields(trimmed);
                if (fields.Count >= 3 &&
                    fields[0].Replace(" ", "").Equals("종목코드", StringComparison.OrdinalIgnoreCase) &&
                    fields[1].Replace(" ", "").Equals("종목명", StringComparison.OrdinalIgnoreCase))
                {
                    continue; // CSV 컬럼 헤더 행 건너뜀
                }

                var row = new PickleParsedRow
                {
                    LineNumber = i + 1,
                    RawLine = trimmed
                };

                if (fields.Count < 5)
                {
                    row.Status = PickleRowStatus.FormatError;
                    row.ErrorReason = $"컬럼 수 부족 ({fields.Count}열 — 최소 5열 필요: 종목코드,종목명,판정,점수,기준일[,근거])";
                    result.Rows.Add(row);
                    continue;
                }

                row.Ticker = fields[0].Trim().Trim('\'', '"');
                row.Name = fields[1].Trim();
                string rawVerdict = fields[2].Trim();
                string rawScore = fields[3].Trim();
                string rawDate = fields[4].Trim();
                row.Reason = fields.Count >= 6 ? string.Join(",", fields.Skip(5)).Trim() : string.Empty;

                if (string.IsNullOrWhiteSpace(row.Ticker))
                {
                    row.Status = PickleRowStatus.FormatError;
                    row.ErrorReason = "종목코드 누락";
                    result.Rows.Add(row);
                    continue;
                }

                string normVerdict = NormalizePickleVerdict(rawVerdict);
                if (string.IsNullOrEmpty(normVerdict))
                {
                    row.Status = PickleRowStatus.FormatError;
                    row.ErrorReason = $"판정 형식 오류 ('{rawVerdict}' — 통과/보류/탈락 중 하나여야 함)";
                    result.Rows.Add(row);
                    continue;
                }
                row.Verdict = normVerdict;

                if (!string.IsNullOrWhiteSpace(rawScore))
                {
                    if (decimal.TryParse(rawScore, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal parsedScore))
                    {
                        row.Score = parsedScore;
                    }
                    else
                    {
                        row.Status = PickleRowStatus.FormatError;
                        row.ErrorReason = $"점수 숫자 형식 오류 ('{rawScore}')";
                        result.Rows.Add(row);
                        continue;
                    }
                }

                if (!DateTime.TryParseExact(rawDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsedDate))
                {
                    row.Status = PickleRowStatus.FormatError;
                    row.ErrorReason = $"기준일 형식 오류 ('{rawDate}' — YYYY-MM-DD 필요)";
                    result.Rows.Add(row);
                    continue;
                }
                row.ReviewDate = parsedDate.ToString("yyyy-MM-dd");

                // [Muse CJ-2] 종목코드 정규화 + 기준일 당일 또는 직전 3달력일 이내(미래·오래된 과거 신호 차단) 추천만 매칭
                string normTicker = NormalizeTicker(row.Ticker);
                if (existingByTickerDate.TryGetValue(BuildTickerDateKey(row.Ticker, row.ReviewDate), out string prevVerdict) &&
                    !string.Equals(prevVerdict, row.Verdict, StringComparison.Ordinal))
                {
                    row.ConflictWithExistingVerdict = prevVerdict;
                }

                if (recIndex.TryGetValue(normTicker, out var candidates) && candidates.Count > 0)
                {
                    RecLookupEntry bestMatch = null;
                    double bestDiffDays = double.MaxValue;
                    foreach (var cand in candidates)
                    {
                        if (!DateTime.TryParseExact(cand.MarketDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime candDate))
                            continue;
                        double diffDays = (parsedDate - candDate).TotalDays;
                        // 0 <= diffDays <= MaxMatchLookbackDays (미래 신호 diffDays < 0 및 3일 초과 과거 신호 배제)
                        if (diffDays >= 0.0 && diffDays <= MaxMatchLookbackDays && diffDays <= bestDiffDays)
                        {
                            bestDiffDays = diffDays;
                            bestMatch = cand;
                        }
                    }

                    if (bestMatch != null)
                    {
                        row.Status = PickleRowStatus.Matched;
                        row.MatchedSignalId = bestMatch.SignalId;
                        row.MatchedRecTs = bestMatch.Ts;
                        row.MatchedMarket = bestMatch.Market;
                        row.MatchedMarketDate = bestMatch.MarketDate;
                        row.MatchedName = bestMatch.Name;
                    }
                    else
                    {
                        row.Status = PickleRowStatus.Unmatched;
                    }
                }
                else
                {
                    // 매칭 실패 종목도 버리지 않고 Unmatched로 표시·보존
                    row.Status = PickleRowStatus.Unmatched;
                }

                result.Rows.Add(row);
            }

            return result;
        }

        /// <summary>
        /// 유효 행(Matched + Unmatched)을 pickle_reviews.jsonl에 중복 없이 저장합니다. (FormatError 행은 제외)
        /// </summary>
        public static (int SavedCount, int DuplicateSkippedCount, int FormatErrorSkippedCount) SavePickleReviews(
            PickleParseResult parseResult,
            string pickleReviewsPathOverride = null)
        {
            if (parseResult == null || parseResult.Rows == null || parseResult.Rows.Count == 0)
            {
                return (0, 0, 0);
            }

            string path = string.IsNullOrWhiteSpace(pickleReviewsPathOverride)
                ? ResolvePickleReviewsPath()
                : pickleReviewsPathOverride;

            int saved = 0;
            int dupSkipped = 0;
            int errSkipped = 0;

            lock (_fileLock)
            {
                // [Muse CJ-3] 동일 (종목, 기준일) 키로 최신 내용 갱신(상반 판정 공존 차단 + 점수/근거 정정 허용)
                var orderedKeys = new List<string>();
                var recordByKey = new Dictionary<string, (string JsonLine, string Fingerprint)>(StringComparer.OrdinalIgnoreCase);

                if (File.Exists(path))
                {
                    foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        try
                        {
                            var jo = JObject.Parse(line);
                            string tk = jo["ticker"]?.ToString();
                            string dt = jo["review_date"]?.ToString();
                            string vd = jo["pickle_verdict"]?.ToString();
                            string sc = jo["pickle_score"]?.ToString() ?? string.Empty;
                            string rs = jo["reason"]?.ToString() ?? string.Empty;
                            string k = BuildTickerDateKey(tk, dt);
                            if (!string.IsNullOrEmpty(k))
                            {
                                if (!recordByKey.ContainsKey(k)) orderedKeys.Add(k);
                                recordByKey[k] = (line, $"{vd}|{sc}|{rs}");
                            }
                        }
                        catch { }
                    }
                }

                string savedAt = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
                bool changed = false;

                foreach (var row in parseResult.Rows)
                {
                    if (row.Status == PickleRowStatus.FormatError)
                    {
                        errSkipped++;
                        continue;
                    }

                    string key = BuildTickerDateKey(row.Ticker, row.ReviewDate);
                    string scoreStr = row.Score.HasValue ? row.Score.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
                    string fingerprint = $"{row.Verdict}|{scoreStr}|{row.Reason ?? string.Empty}";

                    if (recordByKey.TryGetValue(key, out var existingRec) &&
                        string.Equals(existingRec.Fingerprint, fingerprint, StringComparison.Ordinal))
                    {
                        dupSkipped++;
                        continue;
                    }

                    var obj = new
                    {
                        schema_version = 1,
                        saved_at = savedAt,
                        source_header = parseResult.SourceHeader,
                        ticker = row.Ticker,
                        norm_ticker = NormalizeTicker(row.Ticker),
                        name = row.Name,
                        pickle_verdict = row.Verdict,
                        pickle_score = row.Score,
                        review_date = row.ReviewDate,
                        reason = row.Reason,
                        matched = row.Status == PickleRowStatus.Matched,
                        matched_signal_id = row.MatchedSignalId,
                        matched_rec_ts = row.MatchedRecTs,
                        matched_market = row.MatchedMarket,
                        matched_market_date = row.MatchedMarketDate
                    };

                    string newJson = JsonConvert.SerializeObject(obj, Formatting.None);
                    if (!recordByKey.ContainsKey(key)) orderedKeys.Add(key);
                    recordByKey[key] = (newJson, fingerprint);
                    changed = true;
                    saved++;
                }

                if (changed)
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                    var finalLines = orderedKeys.Select(k => recordByKey[k].JsonLine).ToList();
                    File.WriteAllLines(path, finalLines, Encoding.UTF8);
                }
            }

            return (saved, dupSkipped, errSkipped);
        }

        /// <summary>
        /// 성적표 outcomes.jsonl과 pickle_reviews.jsonl을 조인해 피클 판정별(통과/보류/탈락/미검토) 분리 성과를 집계합니다.
        /// </summary>
        public static List<PickleOutcomeGroupSummary> SummarizeByPickleVerdict(
            string outcomesPathOverride = null,
            string pickleReviewsPathOverride = null,
            string marketFilter = null)
        {
            string outPath = string.IsNullOrWhiteSpace(outcomesPathOverride)
                ? OutcomeTrackingService.ResolveOutcomesPath()
                : outcomesPathOverride;
            string pklPath = string.IsNullOrWhiteSpace(pickleReviewsPathOverride)
                ? ResolvePickleReviewsPath()
                : pickleReviewsPathOverride;

            if (!File.Exists(outPath)) return new List<PickleOutcomeGroupSummary>();

            var bySignalId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var byTickerDate = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (File.Exists(pklPath))
            {
                foreach (string line in File.ReadAllLines(pklPath, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var jo = JObject.Parse(line);
                        string v = jo["pickle_verdict"]?.ToString()?.Trim();
                        if (string.IsNullOrEmpty(v)) continue;

                        string sigId = jo["matched_signal_id"]?.ToString()?.Trim();
                        if (!string.IsNullOrEmpty(sigId))
                        {
                            bySignalId[sigId] = v;
                        }

                        string normTk = NormalizeTicker(jo["ticker"]?.ToString());
                        string revDate = jo["review_date"]?.ToString()?.Trim();
                        if (!string.IsNullOrEmpty(normTk) && !string.IsNullOrEmpty(revDate))
                        {
                            byTickerDate[$"{normTk}|{revDate}"] = v;
                        }
                    }
                    catch { }
                }
            }

            var buckets = new Dictionary<string, List<(string Ticker, string Day, decimal NetPct, bool HitTarget)>>(StringComparer.OrdinalIgnoreCase);

            foreach (string line in File.ReadAllLines(outPath, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var jo = JObject.Parse(line);
                    string status = jo["status"]?.ToString()?.Trim();
                    if (string.Equals(status, "unverifiable_window_expired", StringComparison.OrdinalIgnoreCase)) continue;

                    string mkt = jo["market"]?.ToString()?.Trim() ?? "KR";
                    if (!string.IsNullOrWhiteSpace(marketFilter) &&
                        !string.Equals(marketFilter, "전체", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(mkt, marketFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    int horizon = jo["horizon_days"]?.Value<int>() ?? 0;
                    if (horizon <= 0) continue;

                    if (jo["net_return_pct"] == null || jo["net_return_pct"].Type == JTokenType.Null) continue;
                    decimal netPct = jo["net_return_pct"].Value<decimal>();
                    bool hitTarget = jo["hit_target"]?.Type == JTokenType.Boolean && jo["hit_target"].Value<bool>();

                    string sigId = jo["signal_id"]?.ToString()?.Trim() ?? string.Empty;
                    string normTk = NormalizeTicker(jo["ticker"]?.ToString());
                    string tsRaw = jo["ts"]?.ToString()?.Trim() ?? string.Empty;
                    string mktDay = string.Empty;
                    if (DateTimeOffset.TryParse(tsRaw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset dto))
                    {
                        MarketRegion mr = string.Equals(mkt, "US", StringComparison.OrdinalIgnoreCase) ? MarketRegion.US : MarketRegion.KR;
                        mktDay = StockVerdictHelper.ToMarketDateString(dto, mr);
                    }

                    string pickleVerdict = "미검토";
                    if (!string.IsNullOrEmpty(sigId) && bySignalId.TryGetValue(sigId, out string vById))
                    {
                        pickleVerdict = vById;
                    }
                    else if (!string.IsNullOrEmpty(normTk) && !string.IsNullOrEmpty(mktDay) &&
                             byTickerDate.TryGetValue($"{normTk}|{mktDay}", out string vByKey))
                    {
                        pickleVerdict = vByKey;
                    }

                    string bucketKey = $"{pickleVerdict}|{horizon}";
                    if (!buckets.TryGetValue(bucketKey, out var list))
                    {
                        list = new List<(string, string, decimal, bool)>();
                        buckets[bucketKey] = list;
                    }
                    list.Add((normTk, mktDay, netPct, hitTarget));
                }
                catch { }
            }

            var verdictOrder = new Dictionary<string, int> { { "통과", 0 }, { "보류", 1 }, { "탈락", 2 }, { "미검토", 3 } };
            var summaries = new List<PickleOutcomeGroupSummary>();
            foreach (var kv in buckets)
            {
                var parts = kv.Key.Split('|');
                string pVerdict = parts[0];
                int h = int.Parse(parts[1], CultureInfo.InvariantCulture);
                var rows = kv.Value;
                int n = rows.Count;
                if (n == 0) continue;

                summaries.Add(new PickleOutcomeGroupSummary
                {
                    PickleVerdict = pVerdict,
                    HorizonDays = h,
                    SampleCount = n,
                    UniqueTickers = rows.Select(r => r.Ticker).Where(t => !string.IsNullOrEmpty(t)).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    UniqueSignalDays = rows.Select(r => r.Day).Where(d => !string.IsNullOrEmpty(d)).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    WinRatePct = Math.Round((decimal)rows.Count(r => r.NetPct > 0m) / n * 100m, 1),
                    AvgNetReturnPct = Math.Round(rows.Average(r => r.NetPct), 2),
                    TargetHitRatePct = Math.Round((decimal)rows.Count(r => r.HitTarget) / n * 100m, 1)
                });
            }

            return summaries
                .OrderBy(s => s.HorizonDays)
                .ThenBy(s => verdictOrder.TryGetValue(s.PickleVerdict, out int ord) ? ord : 9)
                .ToList();
        }

        /// <summary>
        /// [Muse CJ-4] 부분 문자열 오인('미통과' -> '통과')을 차단하기 위해 정확 일치 및 허용 접미사만 정규화합니다.
        /// </summary>
        public static string NormalizePickleVerdict(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string s = raw.Trim();
            if (s.Equals("통과", StringComparison.Ordinal) || s.Equals("PASS", StringComparison.OrdinalIgnoreCase) || s.StartsWith("통과(", StringComparison.Ordinal)) return "통과";
            if (s.Equals("보류", StringComparison.Ordinal) || s.Equals("HOLD", StringComparison.OrdinalIgnoreCase) || s.StartsWith("보류(", StringComparison.Ordinal)) return "보류";
            if (s.Equals("탈락", StringComparison.Ordinal) || s.Equals("FAIL", StringComparison.OrdinalIgnoreCase) || s.Equals("REJECT", StringComparison.OrdinalIgnoreCase) || s.StartsWith("탈락(", StringComparison.Ordinal)) return "탈락";
            return string.Empty;
        }

        private static string NormalizeTicker(string raw)
        {
            string s = (raw ?? string.Empty).Trim().Trim('\'', '"');
            string noZero = s.TrimStart('0');
            return string.IsNullOrEmpty(noZero) ? s : noZero;
        }

        private static string BuildTickerDateKey(string ticker, string reviewDate)
        {
            return $"{NormalizeTicker(ticker)}|{(reviewDate ?? string.Empty).Trim()}";
        }

        private static Dictionary<string, string> LoadExistingVerdictMap(string path)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return map;
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var jo = JObject.Parse(line);
                    string tk = jo["ticker"]?.ToString();
                    string dt = jo["review_date"]?.ToString();
                    string vd = jo["pickle_verdict"]?.ToString();
                    if (!string.IsNullOrEmpty(tk) && !string.IsNullOrEmpty(dt) && !string.IsNullOrEmpty(vd))
                    {
                        map[BuildTickerDateKey(tk, dt)] = vd;
                    }
                }
                catch { }
            }
            return map;
        }

        private class RecLookupEntry
        {
            public string SignalId { get; set; }
            public string Ts { get; set; }
            public string Market { get; set; }
            public string MarketDate { get; set; }
            public string Name { get; set; }
        }

        private static Dictionary<string, List<RecLookupEntry>> LoadRecommendationLookup(string recPath)
        {
            var dict = new Dictionary<string, List<RecLookupEntry>>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(recPath) || !File.Exists(recPath)) return dict;

            foreach (string line in File.ReadAllLines(recPath, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var jo = JObject.Parse(line);
                    string tk = NormalizeTicker(jo["ticker"]?.ToString());
                    if (string.IsNullOrEmpty(tk)) continue;

                    string ts = jo["ts"]?.ToString()?.Trim() ?? string.Empty;
                    string mkt = jo["market"]?.ToString()?.Trim() ?? "KR";
                    string mktDate = jo["signal_market_date"]?.ToString()?.Trim();
                    if (string.IsNullOrEmpty(mktDate) &&
                        DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset dto))
                    {
                        MarketRegion mr = string.Equals(mkt, "US", StringComparison.OrdinalIgnoreCase) ? MarketRegion.US : MarketRegion.KR;
                        mktDate = StockVerdictHelper.ToMarketDateString(dto, mr);
                    }

                    if (!dict.TryGetValue(tk, out var list))
                    {
                        list = new List<RecLookupEntry>();
                        dict[tk] = list;
                    }
                    list.Add(new RecLookupEntry
                    {
                        SignalId = jo["signal_id"]?.ToString()?.Trim() ?? $"{mkt}:{tk}:{ts}",
                        Ts = ts,
                        Market = mkt,
                        MarketDate = mktDate ?? string.Empty,
                        Name = jo["name"]?.ToString()?.Trim() ?? string.Empty
                    });
                }
                catch { }
            }
            return dict;
        }

        private static string EscapeCsvField(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            string clean = value.Replace("\r", " ").Replace("\n", " ");
            if (clean.Contains(",") || clean.Contains("\""))
            {
                return "\"" + clean.Replace("\"", "\"\"") + "\"";
            }
            return clean;
        }

        private static List<string> ParseCsvFields(string line)
        {
            var fields = new List<string>();
            if (line == null) return fields;

            var sb = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"')
                        {
                            sb.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                else
                {
                    if (c == '"') inQuotes = true;
                    else if (c == ',')
                    {
                        fields.Add(sb.ToString());
                        sb.Clear();
                    }
                    else sb.Append(c);
                }
            }
            fields.Add(sb.ToString());
            return fields;
        }
    }
}
