using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using GateHelper.StockAdvisor.Models;

namespace GateHelper.StockAdvisor.Services
{
    public class UnifiedScoreResult
    {
        public int ChartScore { get; set; } = 5;          // 가중치 30%
        public int SupplyFinanceScore { get; set; } = 5;  // 가중치 25%
        public int NewsScore { get; set; } = 5;           // 가중치 25%
        public int RiskScore { get; set; } = 5;           // 가중치 20%
        public int FinalScore { get; set; } = 5;
        public PositionGrade Grade { get; set; } = PositionGrade.B;
    }

    public class SupplyAndLandmineDto
    {
        public string StockCode { get; set; } = string.Empty;

        // 수급 지표
        public string SupplyBadge { get; set; } = "수급대기";
        public string SupplyDetail { get; set; } = string.Empty;
        public long ForeignNetQuantity { get; set; } = 0;
        public long OrganNetQuantity { get; set; } = 0;
        public long IndividualNetQuantity { get; set; } = 0;

        // 지뢰 탐지 지표 (기본값은 "데이터없음" — 조회 성공 전까지 절대 안전으로 간주하지 않음)
        public string LandmineBadge { get; set; } = "데이터없음";
        public string LandmineDetail { get; set; } = "[데이터 없음] 재무·공시 조회 전 (안전 미확인)";
        public bool HasCriticalLandmine { get; set; } = false;
        public bool HasMarketWarning { get; set; } = false;
        public string MarketWarningDetail { get; set; } = string.Empty;
        public decimal DebtRatio { get; set; } = 0m;
        public int ConsecutiveLossYears { get; set; } = 0;
        public string RecentDisclosuresSummary { get; set; } = string.Empty;

        // 데이터 조회 성공 여부 플래그 (실패 시 안전으로 오판 방지)
        public bool IsSupplySuccess { get; set; } = false;
        public bool IsFinanceSuccess { get; set; } = false;
        public bool IsDisclosureSuccess { get; set; } = false;
    }

    /// <summary>
    /// 네이버 증권 오픈 API 기반 실시간 외인/기관 수급 분석 및 재무·공시 지뢰 탐지기
    /// (Zero-Resource: 정적 클라이언트, 0-GC, 3개 엔드포인트 병렬 수집)
    /// </summary>
    public static class StockIntelligenceService
    {
        private static readonly HttpClient _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(5)
        };

        static StockIntelligenceService()
        {
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            }
            catch { }
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        }

        public static async Task<SupplyAndLandmineDto> AnalyzeAsync(string stockCode)
        {
            var result = new SupplyAndLandmineDto { StockCode = stockCode };
            if (string.IsNullOrWhiteSpace(stockCode)) return result;

            if (MarketFormatHelper.IsUsTicker(stockCode))
            {
                return await AnalyzeUsAsync(stockCode).ConfigureAwait(false);
            }

            try
            {
                // 3개 엔드포인트 병렬 비동기 조회
                var trendTask = FetchTrendAsync(stockCode);
                var financeTask = FetchFinanceAsync(stockCode);
                var disclosureTask = FetchDisclosureAsync(stockCode);

                await Task.WhenAll(trendTask, financeTask, disclosureTask);

                // 1. 수급 분석 결과 반영
                var trendData = trendTask.Result;
                if (trendData != null)
                {
                    result.IsSupplySuccess = trendData.IsSuccess;
                    result.SupplyBadge = trendData.IsSuccess ? trendData.Badge : "수급조회실패";
                    result.SupplyDetail = trendData.IsSuccess ? trendData.Detail : "수급 데이터 조회 실패";
                    result.ForeignNetQuantity = trendData.ForeignNet;
                    result.OrganNetQuantity = trendData.OrganNet;
                    result.IndividualNetQuantity = trendData.IndividualNet;
                }

                // 2. 재무/공시 지뢰 결과 통합 분석
                var finData = financeTask.Result;
                var discData = disclosureTask.Result;

                result.IsFinanceSuccess = finData != null && finData.IsSuccess;
                result.IsDisclosureSuccess = discData != null && discData.IsSuccess;
                result.DebtRatio = finData != null ? finData.DebtRatio : 0m;
                result.ConsecutiveLossYears = finData != null ? finData.ConsecutiveLossYears : 0;
                result.RecentDisclosuresSummary = (discData != null && discData.RecentDatedEntries != null && discData.RecentDatedEntries.Count > 0)
                    ? string.Join(" / ", discData.RecentDatedEntries)
                    : (discData != null ? discData.RecentSummary : string.Empty);

                ApplyLandmineClassification(
                    result,
                    result.IsFinanceSuccess,
                    result.IsDisclosureSuccess,
                    discData != null && discData.HasCriticalLandmine,
                    discData?.CriticalBadge,
                    discData?.CriticalDetail,
                    discData != null && discData.HasOverheatWarning,
                    discData?.OverheatDetail,
                    discData != null && discData.HasShareholderFriendly,
                    discData?.ShareholderDetail);
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, $"StockIntelligenceService.AnalyzeAsync({stockCode})");
            }

            return result;
        }

        /// <summary>
        /// 미국 주식 전용 월가 컨센서스(목표가·투자의견) 및 연간 재무 건전성(연속적자·부채비율) 병렬 분석기
        /// </summary>
        private static async Task<SupplyAndLandmineDto> AnalyzeUsAsync(string stockCode)
        {
            var result = new SupplyAndLandmineDto { StockCode = stockCode };
            string clean = (stockCode ?? string.Empty).Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(clean)) return result;

            try
            {
                string reuters = clean.Contains(".") ? clean : $"{clean}.O";
                string integJson = await FetchUsApiWithFallbackAsync(reuters, clean, "integration").ConfigureAwait(false);
                string finJson = await FetchUsApiWithFallbackAsync(reuters, clean, "finance/annual").ConfigureAwait(false);

                // 1. 월가 애널리스트 컨센서스 (수급 대체 팩터)
                decimal recommMean = 0m;
                decimal targetMean = 0m;
                if (!string.IsNullOrWhiteSpace(integJson))
                {
                    var root = JObject.Parse(integJson);
                    var consensus = root["consensusInfo"] as JObject;
                    if (consensus != null)
                    {
                        string recommStr = consensus["recommMean"]?.ToString()?.Replace(",", "").Trim();
                        string targetStr = consensus["priceTargetMean"]?.ToString()?.Replace(",", "").Trim();
                        decimal.TryParse(recommStr, NumberStyles.Any, CultureInfo.InvariantCulture, out recommMean);
                        decimal.TryParse(targetStr, NumberStyles.Any, CultureInfo.InvariantCulture, out targetMean);
                    }
                }

                if (recommMean >= 4.0m)
                {
                    result.SupplyBadge = "월가강력매수";
                    result.SupplyDetail = targetMean > 0m
                        ? $"월가 컨센서스 강력매수 ({recommMean:F2}/5.0 · 목표가 ${targetMean:N2})"
                        : $"월가 컨센서스 강력매수 ({recommMean:F2}/5.0)";
                }
                else if (recommMean >= 3.4m)
                {
                    result.SupplyBadge = "월가매수우위";
                    result.SupplyDetail = targetMean > 0m
                        ? $"월가 컨센서스 매수 우위 ({recommMean:F2}/5.0 · 목표가 ${targetMean:N2})"
                        : $"월가 컨센서스 매수 우위 ({recommMean:F2}/5.0)";
                }
                else if (recommMean > 0m && recommMean <= 2.4m)
                {
                    result.SupplyBadge = "월가매도경고";
                    result.SupplyDetail = $"월가 컨센서스 비중축소/매도 경고 ({recommMean:F2}/5.0)";
                }
                else if (recommMean > 0m)
                {
                    result.SupplyBadge = "월가중립";
                    result.SupplyDetail = targetMean > 0m
                        ? $"월가 컨센서스 중립 ({recommMean:F2}/5.0 · 목표가 ${targetMean:N2})"
                        : $"월가 컨센서스 중립 ({recommMean:F2}/5.0)";
                }
                else
                {
                    result.SupplyBadge = "수급대기";
                    result.SupplyDetail = "월가 컨센서스 집계 없음 (ETF 또는 신규/소형주)";
                }

                // 2. 미국 기업 재무 건전성 (연속 적자 · 부채비율)
                decimal debtRatio = 0m;
                int consecutiveLoss = 0;
                if (!string.IsNullOrWhiteSpace(finJson))
                {
                    var root = JObject.Parse(finJson);
                    var rowList = (root["financeInfo"]?["rowList"] ?? root["rowList"]) as JArray;
                    if (rowList != null)
                    {
                        int currentYear = DateTime.Now.Year;
                        foreach (var row in rowList)
                        {
                            string title = row["title"]?.ToString() ?? string.Empty;
                            var cols = row["columns"] as JObject;
                            if (cols == null) continue;

                            if (title.Contains("영업이익") || string.Equals(title, "EBIT", StringComparison.OrdinalIgnoreCase))
                            {
                                int lossRun = 0;
                                foreach (var prop in cols.Properties())
                                {
                                    string key = prop.Name ?? string.Empty;
                                    var cell = prop.Value as JObject;
                                    if (cell == null) continue;
                                    if (key.Contains("E") || cell["isConsensus"]?.ToString() == "Y") continue;
                                    if (key.Length >= 4 && int.TryParse(key.Substring(0, 4), out int fy) && fy >= currentYear) continue;

                                    string valStr = cell["value"]?.ToString()?.Replace(",", "").Trim();
                                    if (string.IsNullOrEmpty(valStr) || valStr == "-") continue;

                                    bool isMinus = cell["cx"]?.ToString() == "minus" ||
                                                   (decimal.TryParse(valStr, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal opVal) && opVal < 0m);
                                    if (isMinus) lossRun++;
                                    else lossRun = 0;
                                }
                                consecutiveLoss = lossRun;
                            }
                            else if (title.Contains("부채비율"))
                            {
                                foreach (var prop in cols.Properties())
                                {
                                    string valStr = prop.Value["value"]?.ToString()?.Replace(",", "").Trim();
                                    if (!string.IsNullOrEmpty(valStr) && valStr != "-" &&
                                        decimal.TryParse(valStr, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal d))
                                    {
                                        debtRatio = d;
                                    }
                                }
                            }
                        }
                    }
                }

                result.IsSupplySuccess = !string.IsNullOrWhiteSpace(integJson);
                result.IsFinanceSuccess = !string.IsNullOrWhiteSpace(finJson);
                result.IsDisclosureSuccess = true; // 미국 종목은 국내 DART 공시 대상 아님
                result.DebtRatio = debtRatio;
                result.ConsecutiveLossYears = consecutiveLoss;

                if (consecutiveLoss >= 3)
                {
                    result.HasCriticalLandmine = true;
                    result.LandmineBadge = "3년연속적자";
                    result.LandmineDetail = "[재무지뢰] 3개년 연속 영업손실 기록 (실적 턴어라운드 확인 전 보수 접근)";
                }
                else if (!result.IsFinanceSuccess)
                {
                    result.HasCriticalLandmine = false;
                    result.LandmineBadge = "데이터없음";
                    result.LandmineDetail = "[데이터 없음] 미국 재무 데이터 조회 실패 — 안전으로 간주하지 않음";
                }
                else if (debtRatio >= 250m)
                {
                    result.HasCriticalLandmine = false;
                    result.LandmineBadge = "부채주의";
                    result.LandmineDetail = $"[재무주의] 부채비율 {debtRatio:F1}% 과다 (금리/재무 건전성 점검 필요)";
                }
                else
                {
                    result.HasCriticalLandmine = false;
                    result.LandmineBadge = "클린안전";
                    result.LandmineDetail = debtRatio > 0m
                        ? $"부채비율 {debtRatio:F0}% 건전 | 연속 적자 지뢰 0건"
                        : "재무 지뢰 없음 (ETF 또는 재무 건전)";
                }
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, $"StockIntelligenceService.AnalyzeUsAsync({stockCode})");
            }

            return result;
        }

        private static async Task<string> FetchUsApiWithFallbackAsync(string primaryReuters, string cleanCode, string endpoint)
        {
            try
            {
                var candidates = new List<string> { primaryReuters };
                if (!cleanCode.Contains("."))
                {
                    candidates.Add(cleanCode);
                    candidates.Add($"{cleanCode}.N");
                    candidates.Add($"{cleanCode}.A");
                }

                foreach (var cand in candidates)
                {
                    using (var resp = await _httpClient.GetAsync($"https://api.stock.naver.com/stock/{cand}/{endpoint}").ConfigureAwait(false))
                    {
                        if (resp.IsSuccessStatusCode)
                        {
                            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            if (!string.IsNullOrWhiteSpace(body) && body.Length > 10)
                            {
                                return body;
                            }
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        #region Internal Fetchers

        /// <summary>
        /// 재무·공시 조회 성공 여부를 반영해 지뢰 배지를 분류합니다.
        /// 원칙: 데이터가 조회 실패(없음)인 경우 절대 "클린안전"으로 간주하지 않고 "데이터없음"으로 보류 처리합니다.
        /// </summary>
        public static void ApplyLandmineClassification(
            SupplyAndLandmineDto result,
            bool financeSuccess,
            bool disclosureSuccess,
            bool hasCriticalDisclosure,
            string criticalBadge,
            string criticalDetail,
            bool hasOverheatWarning,
            string overheatDetail,
            bool hasShareholderFriendly,
            string shareholderDetail)
        {
            if (result == null) return;
            result.IsFinanceSuccess = financeSuccess;
            result.IsDisclosureSuccess = disclosureSuccess;
            // [Muse BZ] 시장경보 여부는 재무 조회 실패("데이터없음")에 가려지지 않도록 독립 필드로 항상 보존
            result.HasMarketWarning = hasOverheatWarning;
            result.MarketWarningDetail = hasOverheatWarning ? (overheatDetail ?? string.Empty) : string.Empty;

            if (hasCriticalDisclosure)
            {
                result.HasCriticalLandmine = true;
                result.LandmineBadge = criticalBadge ?? "공시지뢰";
                result.LandmineDetail = $"[공시지뢰] {criticalDetail}";
            }
            else if (financeSuccess && result.ConsecutiveLossYears >= 3)
            {
                result.HasCriticalLandmine = true;
                result.LandmineBadge = "3년연속적자";
                result.LandmineDetail = "[재무지뢰] 3개년 연속 영업손실 (관리종목/상폐 위험)";
            }
            else if (!financeSuccess || !disclosureSuccess)
            {
                result.HasCriticalLandmine = false;
                result.LandmineBadge = "데이터없음";
                string missing = (!financeSuccess && !disclosureSuccess)
                    ? "재무·공시"
                    : (!financeSuccess ? "재무" : "공시");
                result.LandmineDetail = $"[데이터 없음] {missing} 데이터 조회 실패 — 안전으로 간주하지 않음 (매수 보류)";
            }
            else if (hasOverheatWarning)
            {
                result.HasCriticalLandmine = false;
                result.LandmineBadge = "과열경고";
                result.LandmineDetail = $"[과열주의] {overheatDetail} (기업 부실 아님 · 단기 급등 추격 금지)";
            }
            else if (result.DebtRatio >= 250m)
            {
                result.HasCriticalLandmine = false;
                result.LandmineBadge = "부채주의";
                result.LandmineDetail = $"[재무주의] 부채비율 {result.DebtRatio:F1}% 과다 (재무 건전성 점검 필요)";
            }
            else if (hasShareholderFriendly)
            {
                result.HasCriticalLandmine = false;
                result.LandmineBadge = "주주환원";
                result.LandmineDetail = $"[호재공시] {shareholderDetail}";
            }
            else
            {
                result.HasCriticalLandmine = false;
                result.LandmineBadge = "클린안전";
                result.LandmineDetail = result.DebtRatio > 0m
                    ? $"부채비율 {result.DebtRatio:F0}% 건전 | 최근 CB/유증 지뢰 0건"
                    : "재무 조회 완료 · 최근 CB/유증 지뢰 0건";
            }
        }

        private class TrendResult
        {
            public bool IsSuccess { get; set; } = false;
            public string Badge { get; set; } = "수급대기";
            public string Detail { get; set; } = string.Empty;
            public long ForeignNet { get; set; }
            public long OrganNet { get; set; }
            public long IndividualNet { get; set; }
        }

        private static async Task<TrendResult> FetchTrendAsync(string stockCode)
        {
            var res = new TrendResult();
            try
            {
                string url = $"https://m.stock.naver.com/api/stock/{stockCode}/trend";
                string json = await _httpClient.GetStringAsync(url);
                var arr = JArray.Parse(json);
                if (arr.Count == 0) return res;

                // 가장 최근 일자 및 최근 3일간 누적 계산
                long latestFor = 0;
                long latestOrg = 0;
                long latestInd = 0;

                int forBuyDays = 0;
                int orgBuyDays = 0;
                int checkDays = Math.Min(3, arr.Count);

                for (int i = 0; i < checkDays; i++)
                {
                    var item = arr[i];
                    long f = ParseQuantity(item["foreignerPureBuyQuant"]?.ToString());
                    long o = ParseQuantity(item["organPureBuyQuant"]?.ToString());
                    long ind = ParseQuantity(item["individualPureBuyQuant"]?.ToString());

                    if (i == 0)
                    {
                        latestFor = f;
                        latestOrg = o;
                        latestInd = ind;
                    }

                    if (f > 0) forBuyDays++;
                    if (o > 0) orgBuyDays++;
                }

                res.ForeignNet = latestFor;
                res.OrganNet = latestOrg;
                res.IndividualNet = latestInd;

                // 수급 뱃지 판정
                if (latestFor > 0 && latestOrg > 0)
                {
                    res.Badge = "메이저 매수";
                    res.Detail = $"외인(+{latestFor:N0}) & 기관(+{latestOrg:N0}) 동시 순매수 유입";
                }
                else if (forBuyDays >= 2 && orgBuyDays >= 2)
                {
                    res.Badge = "메이저 매수";
                    res.Detail = $"최근 3일 중 2일 이상 외인·기관 연속 매집";
                }
                else if (latestFor > 0 && latestOrg <= 0)
                {
                    res.Badge = forBuyDays >= 2 ? "외인연속매수" : "외인매수";
                    res.Detail = $"외국인 순매수(+{latestFor:N0}주) 주도";
                }
                else if (latestOrg > 0 && latestFor <= 0)
                {
                    res.Badge = orgBuyDays >= 2 ? "기관연속매수" : "기관매수";
                    res.Detail = $"기관 순매수(+{latestOrg:N0}주) 주도";
                }
                else if (latestFor < 0 && latestOrg < 0 && latestInd > 0)
                {
                    res.Badge = "개미홀로매수";
                    res.Detail = $"외인({latestFor:N0})/기관({latestOrg:N0}) 쌍끌이 매도, 개인만 매수 중 (주의)";
                }
                else if (latestFor < 0 && latestOrg < 0)
                {
                    res.Badge = "메이저 매도";
                    res.Detail = $"외인과 기관이 동시 이탈 중 (리스크 관리 필요)";
                }
                else
                {
                    res.Badge = "수급공방";
                    res.Detail = $"외인 {latestFor:+0;-0;0} / 기관 {latestOrg:+0;-0;0}";
                }
                res.IsSuccess = true;
            }
            catch { }
            return res;
        }

        private class FinanceResult
        {
            public bool IsSuccess { get; set; } = false;
            public decimal DebtRatio { get; set; } = 0m;
            public int ConsecutiveLossYears { get; set; } = 0;
        }

        private static async Task<FinanceResult> FetchFinanceAsync(string stockCode)
        {
            var res = new FinanceResult();
            try
            {
                string url = $"https://m.stock.naver.com/api/stock/{stockCode}/finance/annual";
                string json = await _httpClient.GetStringAsync(url);
                var root = JObject.Parse(json);
                var rowList = root["financeInfo"]?["rowList"] as JArray;
                if (rowList == null) return res;

                foreach (var row in rowList)
                {
                    string title = row["title"]?.ToString() ?? string.Empty;
                    var cols = row["columns"] as JObject;
                    if (cols == null) continue;

                    if (title == "영업이익")
                    {
                        // 확정 결산 연도의 최근 연속 적자(cx == "minus")만 정밀 집계 (미래 추정치(E) 제외, 흑자 전환 시 연속 카운트 초기화)
                        int consecutiveLoss = 0;
                        int currentYear = DateTime.Now.Year;
                        foreach (var prop in cols.Properties())
                        {
                            string key = prop.Name ?? string.Empty;
                            var cell = prop.Value as JObject;
                            if (cell == null) continue;

                            // 미래 컨센서스 추정치 컬럼 제외 (예: "(E)" 또는 현재 연도 이상 추정치)
                            if (key.Contains("E") || cell["isConsensus"]?.ToString() == "Y") continue;
                            if (key.Length >= 4 && int.TryParse(key.Substring(0, 4), out int fy) && fy >= currentYear) continue;

                            string valStr = cell["value"]?.ToString()?.Replace(",", "").Trim();
                            if (string.IsNullOrEmpty(valStr) || valStr == "-") continue;

                            bool isMinus = cell["cx"]?.ToString() == "minus" ||
                                           (decimal.TryParse(valStr, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal opVal) && opVal < 0m);
                            if (isMinus)
                            {
                                consecutiveLoss++;
                            }
                            else
                            {
                                consecutiveLoss = 0;
                            }
                        }
                        res.ConsecutiveLossYears = consecutiveLoss;
                    }
                    else if (title == "부채비율")
                    {
                        // 가장 최근 결산 연도의 부채비율 추출
                        foreach (var prop in cols.Properties())
                        {
                            string valStr = prop.Value["value"]?.ToString();
                            if (!string.IsNullOrEmpty(valStr) && valStr != "-")
                            {
                                if (decimal.TryParse(valStr.Replace(",", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal d))
                                {
                                    res.DebtRatio = d; // 가장 최근 값으로 갱신
                                }
                            }
                        }
                    }
                }
                res.IsSuccess = true;
            }
            catch { }
            return res;
        }

        public const int CriticalLandmineLookbackDays = 180;
        public const int ShareholderFriendlyLookbackDays = 90;
        public const int OverheatWarningLookbackDays = 30;
        public const int RecentSummaryLookbackDays = 90;

        public class DisclosureResult
        {
            public bool IsSuccess { get; set; } = false;
            public bool HasCriticalLandmine { get; set; } = false;
            public string CriticalBadge { get; set; } = string.Empty;
            public string CriticalDetail { get; set; } = string.Empty;

            public bool HasOverheatWarning { get; set; } = false;
            public string OverheatDetail { get; set; } = string.Empty;

            public bool HasShareholderFriendly { get; set; } = false;
            public string ShareholderDetail { get; set; } = string.Empty;

            public string RecentSummary { get; set; } = string.Empty;
            public List<string> RecentDatedEntries { get; set; } = new List<string>();
        }

        private static bool TryParseDisclosureDate(JToken item, out DateTime parsedDate)
        {
            parsedDate = DateTime.MinValue;
            if (item == null) return false;
            string raw = item["datetime"]?.ToString()
                ?? item["date"]?.ToString()
                ?? item["rceptDt"]?.ToString();
            if (string.IsNullOrWhiteSpace(raw)) return false;

            if (DateTime.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out parsedDate))
            {
                return true;
            }
            string digits = raw.Replace("-", "").Replace(".", "").Replace("/", "").Trim();
            if (digits.Length >= 8 &&
                DateTime.TryParseExact(digits.Substring(0, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsedDate))
            {
                return true;
            }
            return false;
        }

        /// <summary>
        /// 공시 JSON 배열에 날짜 유효 기간(지뢰 180일, 주주환원·요약 90일, 단기과열 30일)을 적용해 정량 분석합니다.
        /// (단위 테스트 및 실전 수집 공용 단일 판정기)
        /// </summary>
        public static DisclosureResult ParseDisclosures(JArray arr, DateTime referenceNow)
        {
            var res = new DisclosureResult();
            if (arr == null) return res;

            int checkCount = Math.Min(20, arr.Count);
            int nonEmptyTitleCount = 0;
            int parsedDateCount = 0;
            int unparsedRiskTitleCount = 0;
            var resolvedWarningTypes = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < checkCount; i++)
            {
                var entry = arr[i];
                string title = entry?["title"]?.ToString() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(title)) continue;
                nonEmptyTitleCount++;

                // 날짜 파싱: 날짜가 확인되지 않거나 기준 기간을 초과한 오래된 공시는 자동 제외
                // 단, 지뢰/과열 위험 키워드가 포함된 공시의 날짜 파싱이 실패하면 지뢰 누락을 막기 위해 실패 카운트 기록
                if (!TryParseDisclosureDate(entry, out DateTime discDate))
                {
                    if (IsRiskOrOverheatDisclosureTitle(title))
                    {
                        unparsedRiskTitleCount++;
                    }
                    continue;
                }
                parsedDateCount++;
                double ageDays = (referenceNow.Date - discDate.Date).TotalDays;
                if (ageDays < -1.0) ageDays = 0.0; // 시간대 차이로 인한 미래 1일 보정

                string source = entry["author"]?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(source)) source = "DART";

                // 최근 90일 이내 공시만 요약 및 Gemini 근거 목록에 포함
                if (ageDays <= RecentSummaryLookbackDays)
                {
                    if (string.IsNullOrEmpty(res.RecentSummary))
                    {
                        res.RecentSummary = $"[{discDate:yyyy-MM-dd}|{source}] {title}";
                    }
                    if (res.RecentDatedEntries.Count < 3)
                    {
                        res.RecentDatedEntries.Add($"[{discDate:yyyy-MM-dd}|{source}] {title}");
                    }
                }

                bool isResolvedOrCancelled = title.Contains("해제") || title.Contains("해소") || title.Contains("미해당") || title.Contains("무혐의") || title.Contains("혐의없음") || title.Contains("철회");

                // 1. [Muse BZ/CC-3] 거래소 시장경보 (투자주의/투자경고/투자위험/단기과열/매매거래정지 예고, 최근 30일 이내)
                // 공시는 최신순 정렬이며 경보 종류별로 해제·지정을 독립 추적해 '단기과열 해제'가 과거 '투자경고 지정'을 끄지 않게 분리
                string warnCategory = null;
                if (title.Contains("매매거래정지 예고")) warnCategory = "매매거래정지 예고";
                else if (title.Contains("투자위험")) warnCategory = "투자위험";
                else if (title.Contains("투자경고")) warnCategory = "투자경고";
                else if (title.Contains("투자주의")) warnCategory = "투자주의";
                else if (title.Contains("단기과열")) warnCategory = "단기과열";

                if (warnCategory != null)
                {
                    if (ageDays <= OverheatWarningLookbackDays && !res.HasOverheatWarning && !resolvedWarningTypes.Contains(warnCategory))
                    {
                        if (isResolvedOrCancelled)
                        {
                            resolvedWarningTypes.Add(warnCategory);
                        }
                        else
                        {
                            res.HasOverheatWarning = true;
                            res.OverheatDetail = $"[{discDate:yyyy-MM-dd}] {title}";
                        }
                    }
                    continue;
                }

                // 2. 치명적 지뢰 공시 (최근 180일 이내만 반영 — 오래전 CB/유상증자 영구 지뢰 오판 방지)
                if (!res.HasCriticalLandmine && ageDays <= CriticalLandmineLookbackDays && !isResolvedOrCancelled)
                {
                    bool isCbBwKeyword = title.Contains("전환사채") || title.Contains("신주인수권부사채") || title.Contains("CB발행") || title.Contains("BW발행");
                    if (isCbBwKeyword && !title.Contains("취득") && !title.Contains("소각") && !title.Contains("상환"))
                    {
                        if (title.Contains("발행") || title.Contains("결정"))
                        {
                            res.HasCriticalLandmine = true;
                            res.CriticalBadge = "CB/BW발행";
                            res.CriticalDetail = $"[{discDate:yyyy-MM-dd}] {title}";
                        }
                    }
                    else if (title.Contains("유상증자 결정") || title.Contains("유상증자결정"))
                    {
                        res.HasCriticalLandmine = true;
                        res.CriticalBadge = "유상증자";
                        res.CriticalDetail = $"[{discDate:yyyy-MM-dd}] {title}";
                    }
                    else if (title.Contains("감사의견") && (title.Contains("거절") || title.Contains("한정") || title.Contains("부적정")))
                    {
                        res.HasCriticalLandmine = true;
                        res.CriticalBadge = "감사의견거절";
                        res.CriticalDetail = $"[{discDate:yyyy-MM-dd}] {title}";
                    }
                    else if ((title.Contains("관리종목") || title.Contains("상장폐지") || title.Contains("거래정지")) && !title.Contains("예고"))
                    {
                        res.HasCriticalLandmine = true;
                        res.CriticalBadge = "관리종목위기";
                        res.CriticalDetail = $"[{discDate:yyyy-MM-dd}] {title}";
                    }
                    else if (title.Contains("횡령") || title.Contains("배임"))
                    {
                        res.HasCriticalLandmine = true;
                        res.CriticalBadge = "횡령배임발생";
                        res.CriticalDetail = $"[{discDate:yyyy-MM-dd}] {title}";
                    }
                }

                // 3. 주주 친화 호재 공시 (최근 90일 이내만 반영)
                if (!res.HasShareholderFriendly && ageDays <= ShareholderFriendlyLookbackDays)
                {
                    if (title.Contains("자기주식 취득") || title.Contains("주식 소각") || title.Contains("배당 결정"))
                    {
                        res.HasShareholderFriendly = true;
                        res.ShareholderDetail = $"[{discDate:yyyy-MM-dd}] {title}";
                    }
                }
            }

            // 1) 지뢰/과열 키워드가 포함된 공시의 날짜를 파싱하지 못한 경우 -> 지뢰 누락 방지를 위해 보수적으로 조회 실패 처리
            // 2) 공시 항목이 존재하는데 단 1건도 날짜를 파싱하지 못한 경우(API 스키마 변경/오류) -> 조회 실패 처리
            // 3) 반대로 빈 배열(arr.Count == 0, 공시 자체가 없는 신규/소형주)은 정상 조회("공시 없음", IsSuccess = true)로 구분
            res.IsSuccess = (unparsedRiskTitleCount == 0) && (nonEmptyTitleCount == 0 || parsedDateCount > 0);
            return res;
        }

        private static bool IsRiskOrOverheatDisclosureTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return false;
            bool isResolvedOrCancelled = title.Contains("해제") || title.Contains("해소") || title.Contains("미해당") ||
                                         title.Contains("무혐의") || title.Contains("혐의없음") || title.Contains("철회");
            if (isResolvedOrCancelled) return false;

            if (title.Contains("매매거래정지 예고") || title.Contains("투자위험") || title.Contains("투자경고") || title.Contains("투자주의") || title.Contains("단기과열")) return true;
            if ((title.Contains("전환사채") || title.Contains("신주인수권부사채") || title.Contains("CB발행") || title.Contains("BW발행")) &&
                !title.Contains("취득") && !title.Contains("소각") && !title.Contains("상환") &&
                (title.Contains("발행") || title.Contains("결정"))) return true;
            if (title.Contains("유상증자 결정") || title.Contains("유상증자결정")) return true;
            if (title.Contains("감사의견") && (title.Contains("거절") || title.Contains("한정") || title.Contains("부적정"))) return true;
            if ((title.Contains("관리종목") || title.Contains("상장폐지") || title.Contains("거래정지")) && !title.Contains("예고")) return true;
            if (title.Contains("횡령") || title.Contains("배임")) return true;
            return false;
        }

        private static async Task<DisclosureResult> FetchDisclosureAsync(string stockCode)
        {
            var res = new DisclosureResult();
            try
            {
                string url = $"https://m.stock.naver.com/api/stock/{stockCode}/disclosure";
                string json = await _httpClient.GetStringAsync(url);
                var arr = JArray.Parse(json);
                return ParseDisclosures(arr, StockVerdictHelper.KstNow);
            }
            catch { }
            return res;
        }

        private static long ParseQuantity(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0;
            string clean = raw.Replace("+", "").Replace(",", "").Trim();
            if (long.TryParse(clean, out long val)) return val;
            return 0;
        }

        #endregion

        #region Quant 8 Golden Filter Analysis

        /// <summary>
        /// 정통 퀀트 8대 황금 필터 실시간 검증 (시총, ROE, 영업이익률, 부채비율, PER, PBR, 배당, 14일 RSI)
        /// </summary>
        public static async Task<GateHelper.StockAdvisor.Models.QuantAnalysisResult> AnalyzeQuantAsync(string stockCode, decimal currentRsi = 0m)
        {
            var result = new GateHelper.StockAdvisor.Models.QuantAnalysisResult
            {
                StockCode = stockCode,
                Rsi = currentRsi
            };

            if (string.IsNullOrWhiteSpace(stockCode)) return result;

            try
            {
                // integration 및 finance/annual 병렬 조회
                var integrationTask = FetchIntegrationAsync(stockCode);
                var financeTask = FetchFinanceRowListAsync(stockCode);

                await Task.WhenAll(integrationTask, financeTask);

                var integ = integrationTask.Result;
                var finDict = financeTask.Result;

                // 증권사 애널리스트 컨센서스 추출 (순수 참고용 — 퀀트 통과율/점수에 미반영)
                if (integ.TryGetValue("__consensusTarget", out string cTargetStr) && !string.IsNullOrWhiteSpace(cTargetStr))
                {
                    if (decimal.TryParse(cTargetStr.Replace(",", "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal cTarget) && cTarget > 0m)
                    {
                        result.ConsensusTargetPrice = cTarget;
                    }
                }
                if (integ.TryGetValue("__consensusRecomm", out string cRecommStr) && !string.IsNullOrWhiteSpace(cRecommStr))
                {
                    if (decimal.TryParse(cRecommStr.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal cRecomm) && cRecomm > 0m)
                    {
                        result.ConsensusRecommMean = cRecomm;
                    }
                }
                if (integ.TryGetValue("__consensusDate", out string cDateStr) && !string.IsNullOrWhiteSpace(cDateStr))
                {
                    result.ConsensusDate = cDateStr;
                }

                // 1. 시가총액 (국내 1조원 이상 / 미국 $1B(10억 USD) 이상)
                string capRaw = integ.ContainsKey("시총") ? integ["시총"] : "-";
                result.MarketCapText = capRaw;
                bool capPassed = false;
                if (capRaw.Contains("USD"))
                {
                    if (capRaw.Contains("조"))
                    {
                        capPassed = true;
                    }
                    else if (capRaw.Contains("억"))
                    {
                        string numPart = capRaw.Replace("USD", "").Replace("억", "").Replace(",", "").Trim();
                        if (decimal.TryParse(numPart, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal capEokUsd))
                        {
                            capPassed = (capEokUsd >= 10m); // 10억 USD ($1B) 이상
                        }
                    }
                }
                else if (capRaw.Contains("조"))
                {
                    capPassed = true; // 1조 이상 무조건 통과
                }
                else if (capRaw.Contains("억"))
                {
                    string numPart = capRaw.Replace("억", "").Replace(",", "").Trim();
                    if (decimal.TryParse(numPart, out decimal capEok))
                    {
                        capPassed = (capEok >= 10000m);
                    }
                }

                result.Items.Add(new GateHelper.StockAdvisor.Models.QuantFilterItem
                {
                    Id = "E",
                    Name = "시가총액",
                    Criteria = "1조원 이상",
                    ActualValue = capRaw,
                    IsPassed = capPassed,
                    Description = "클수록 안전하다. 상장폐지나 세력 작전을 원천 차단하는 중견·대기업 체급 필터"
                });

                // 2. ROE (자기자본이익률 8% 이상 - 한국 시장 턴어라운드 및 사이클 적정화)
                decimal roe = finDict.ContainsKey("ROE") ? finDict["ROE"] : 0m;
                result.Roe = roe;
                bool roePassed = (roe >= 8.0m);
                result.Items.Add(new GateHelper.StockAdvisor.Models.QuantFilterItem
                {
                    Id = "C",
                    Name = "ROE",
                    Criteria = "8.0% 이상",
                    ActualValue = roe > 0 ? $"{roe:F2}%" : (finDict.ContainsKey("ROE") ? $"{roe:F2}%" : "-"),
                    IsPassed = roePassed,
                    Description = "높을수록 알짜 우량 기업이다. 자본 대비 순이익 창출 능력 (연 8% 이상 우량)"
                });

                // 3. 영업이익률 (5% 이상)
                decimal opMargin = finDict.ContainsKey("영업이익률") ? finDict["영업이익률"] : 0m;
                result.OperatingMargin = opMargin;
                bool opPassed = (opMargin >= 5.0m);
                result.Items.Add(new GateHelper.StockAdvisor.Models.QuantFilterItem
                {
                    Id = "D",
                    Name = "영업이익률",
                    Criteria = "5.0% 이상",
                    ActualValue = opMargin != 0m ? $"{opMargin:F2}%" : (finDict.ContainsKey("영업이익률") ? $"{opMargin:F2}%" : "-"),
                    IsPassed = opPassed,
                    Description = "높을수록 마진이 좋다. 가격 결정력과 제품 경쟁력이 높은 비즈니스 (연 5% 이상)"
                });

                // 4. 부채비율 (200% 이하 - 제조업/설비투자 현실 반영 안전선)
                decimal debt = finDict.ContainsKey("부채비율") ? finDict["부채비율"] : 0m;
                result.DebtRatio = debt;
                bool debtPassed = (debt > 0m && debt <= 200.0m);
                result.Items.Add(new GateHelper.StockAdvisor.Models.QuantFilterItem
                {
                    Id = "F",
                    Name = "부채비율",
                    Criteria = "200.0% 이하",
                    ActualValue = debt > 0 ? $"{debt:F2}%" : (finDict.ContainsKey("부채비율") ? $"{debt:F2}%" : "-"),
                    IsPassed = debtPassed,
                    Description = "낮을수록 빚이 적어 안전하다. 고금리/불황에도 부도 위험 없는 탄탄한 재무 구조 (200% 이하)"
                });

                // 5. PER (25.0배 이하 적정 밸류 / 고마진 성장주는 35배 이하 허용)
                decimal per = 0m;
                if (integ.ContainsKey("PER"))
                {
                    string pRaw = integ["PER"].Replace("배", "").Trim();
                    decimal.TryParse(pRaw, out per);
                }
                else if (finDict.ContainsKey("PER"))
                {
                    per = finDict["PER"];
                }
                result.Per = per;
                bool isGrowthPer = (opMargin >= 12.0m || roe >= 12.0m);
                bool perPassed = (per > 0m && (per <= 25.0m || (isGrowthPer && per <= 35.0m)));
                string perCriteria = isGrowthPer ? "35.0배 이하 (성장)" : "25.0배 이하";
                result.Items.Add(new GateHelper.StockAdvisor.Models.QuantFilterItem
                {
                    Id = "G",
                    Name = "PER",
                    Criteria = perCriteria,
                    ActualValue = per > 0 ? $"{per:F2}배" : "-",
                    IsPassed = perPassed,
                    Description = "낮을수록 저평가되어 좋다. 번 돈 대비 주가가 싼 상태 (고마진 성장주는 35배 이하)"
                });

                // 6. PBR (3.0배 이하 / 고ROE 알짜주는 4.0배 이하 허용)
                decimal pbr = 0m;
                if (integ.ContainsKey("PBR"))
                {
                    string pbRaw = integ["PBR"].Replace("배", "").Trim();
                    decimal.TryParse(pbRaw, out pbr);
                }
                else if (finDict.ContainsKey("PBR"))
                {
                    pbr = finDict["PBR"];
                }
                result.Pbr = pbr;
                bool isHighRoePbr = (roe >= 12.0m);
                bool pbrPassed = (pbr > 0m && (pbr <= 3.0m || (isHighRoePbr && pbr <= 4.0m)));
                string pbrCriteria = isHighRoePbr ? "4.0배 이하 (고ROE)" : "3.0배 이하";
                result.Items.Add(new GateHelper.StockAdvisor.Models.QuantFilterItem
                {
                    Id = "H",
                    Name = "PBR",
                    Criteria = pbrCriteria,
                    ActualValue = pbr > 0 ? $"{pbr:F2}배" : "-",
                    IsPassed = pbrPassed,
                    Description = "낮을수록 자산가치 대비 싸다. 청산가치에 가까워 하방 단단 (고ROE주는 4배 이하)"
                });

                // 7. 배당수익률 (2.0% ~ 20.0% 또는 고성장 ROE 재투자)
                decimal divYield = 0m;
                if (integ.ContainsKey("배당수익률"))
                {
                    string dRaw = integ["배당수익률"].Replace("%", "").Trim();
                    decimal.TryParse(dRaw, out divYield);
                }
                result.DividendYield = divYield;
                bool isHighGrowth = (roe >= 15.0m && opMargin >= 10.0m);
                bool divPassed = (divYield >= 2.0m && divYield <= 20.0m) || isHighGrowth;
                string divCriteria = isHighGrowth ? "2.0% 이상 (성장재투자)" : "2.0% 이상";
                string divActual = divYield > 0 ? (isHighGrowth && divYield < 2.0m ? $"{divYield:F2}% (성장주)" : $"{divYield:F2}%") : (isHighGrowth ? "성장재투자" : "-");
                string divDesc = isHighGrowth && divYield < 2.0m
                    ? "높을수록 배당 방어력이 좋다. (ROE 15% & 영업이익률 10% 이상 고성장주는 이익을 배당 대신 사업에 재투자하므로 정상 통과 처리)"
                    : "높을수록 배당 방어력이 좋다. 주가 하락 시 배당금이 쏠쏠한 안전판 (성장주는 재투자 ROE 평가)";

                result.Items.Add(new GateHelper.StockAdvisor.Models.QuantFilterItem
                {
                    Id = "I",
                    Name = "배당수익률",
                    Criteria = divCriteria,
                    ActualValue = divActual,
                    IsPassed = divPassed,
                    Description = divDesc
                });

                // 8. 14일 RSI (미과열 및 눌림목/과매도 매수 유효 구간)
                bool rsiPassed = (currentRsi > 0m && currentRsi <= 60.0m);
                result.Items.Add(new GateHelper.StockAdvisor.Models.QuantFilterItem
                {
                    Id = "B",
                    Name = "14일 RSI",
                    Criteria = "60.0 이하",
                    ActualValue = currentRsi > 0 ? $"{currentRsi:F1}" : "-",
                    IsPassed = rsiPassed,
                    Description = "낮을수록 바닥권이라 좋다. 단기 과열 슈팅을 피하고 눌림목/과매도 구간에서 안전 진입"
                });

                // 통과 개수 계산
                int passCount = 0;
                foreach (var itm in result.Items)
                {
                    if (itm.IsPassed) passCount++;
                }
                result.PassCount = passCount;
                result.TotalCount = result.Items.Count;

                // 퀀트 뱃지 등급 부여 (군더더기 수식어 배제)
                if (passCount == 8) result.QuantGradeBadge = "8/8 전항목 통과";
                else if (passCount >= 6) result.QuantGradeBadge = $"{passCount}/8 우량 통과";
                else if (passCount >= 4) result.QuantGradeBadge = $"{passCount}/8 부분 통과";
                else result.QuantGradeBadge = $"{passCount}/8 기준 미달";
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, $"StockIntelligenceService.AnalyzeQuantAsync({stockCode})");
            }

            return result;
        }

        private static async Task<Dictionary<string, string>> FetchIntegrationAsync(string stockCode)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string json;
                string basicJsonUs = null;
                if (MarketFormatHelper.IsUsTicker(stockCode))
                {
                    string clean = (stockCode ?? string.Empty).Trim().ToUpperInvariant();
                    string reuters = clean.Contains(".") ? clean : $"{clean}.O";
                    var tInteg = FetchUsApiWithFallbackAsync(reuters, clean, "integration");
                    var tBasic = FetchUsApiWithFallbackAsync(reuters, clean, "basic");
                    await Task.WhenAll(tInteg, tBasic).ConfigureAwait(false);
                    json = tInteg.Result;
                    basicJsonUs = tBasic.Result;
                }
                else
                {
                    string url = $"https://m.stock.naver.com/api/stock/{stockCode}/integration";
                    json = await _httpClient.GetStringAsync(url).ConfigureAwait(false);
                }

                // 미국 종목은 시총·PER·PBR·배당수익률이 basic의 stockItemTotalInfos에 존재
                if (!string.IsNullOrWhiteSpace(basicJsonUs))
                {
                    var bRoot = JObject.Parse(basicJsonUs);
                    var bInfos = bRoot["stockItemTotalInfos"] as JArray;
                    if (bInfos != null)
                    {
                        foreach (var item in bInfos)
                        {
                            string k = item["key"]?.ToString() ?? string.Empty;
                            string v = item["value"]?.ToString() ?? string.Empty;
                            if (!string.IsNullOrEmpty(k)) dict[k] = v;
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(json)) return dict;
                var root = JObject.Parse(json);
                var totalInfos = root["totalInfos"] as JArray;
                if (totalInfos != null)
                {
                    foreach (var item in totalInfos)
                    {
                        string k = item["key"]?.ToString() ?? string.Empty;
                        string v = item["value"]?.ToString() ?? string.Empty;
                        if (!string.IsNullOrEmpty(k)) dict[k] = v;
                    }
                }

                var consensus = root["consensusInfo"] as JObject;
                if (consensus != null)
                {
                    string targetMean = consensus["priceTargetMean"]?.ToString();
                    string recommMean = consensus["recommMean"]?.ToString();
                    string createDate = consensus["createDate"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(targetMean)) dict["__consensusTarget"] = targetMean;
                    if (!string.IsNullOrWhiteSpace(recommMean)) dict["__consensusRecomm"] = recommMean;
                    if (!string.IsNullOrWhiteSpace(createDate)) dict["__consensusDate"] = createDate;
                }
            }
            catch { }
            return dict;
        }

        private static async Task<Dictionary<string, decimal>> FetchFinanceRowListAsync(string stockCode)
        {
            var dict = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string json;
                if (MarketFormatHelper.IsUsTicker(stockCode))
                {
                    string clean = (stockCode ?? string.Empty).Trim().ToUpperInvariant();
                    string reuters = clean.Contains(".") ? clean : $"{clean}.O";
                    json = await FetchUsApiWithFallbackAsync(reuters, clean, "finance/annual").ConfigureAwait(false);
                }
                else
                {
                    string url = $"https://m.stock.naver.com/api/stock/{stockCode}/finance/annual";
                    json = await _httpClient.GetStringAsync(url).ConfigureAwait(false);
                }
                if (string.IsNullOrWhiteSpace(json)) return dict;
                var root = JObject.Parse(json);
                var rowList = (root["financeInfo"]?["rowList"] ?? root["rowList"]) as JArray;
                if (rowList == null) return dict;

                foreach (var row in rowList)
                {
                    string title = row["title"]?.ToString() ?? string.Empty;
                    var cols = row["columns"] as JObject;
                    if (cols == null) continue;

                    // 가장 최신 연도 컬럼의 값 파싱
                    decimal latestVal = 0m;
                    foreach (var prop in cols.Properties())
                    {
                        string valStr = prop.Value["value"]?.ToString()?.Replace(",", "").Trim();
                        if (decimal.TryParse(valStr, out decimal parsed))
                        {
                            latestVal = parsed;
                        }
                    }
                    dict[title] = latestVal;
                }

                // 미국 종목(finance/annual)은 '영업이익률'·'ROE' 행 대신 매출액·EBIT·PER·PBR·ROA를 제공하므로 정밀 파생 산출
                if (!dict.ContainsKey("영업이익률") &&
                    dict.TryGetValue("매출액", out decimal rev) && rev > 0m &&
                    dict.TryGetValue("EBIT", out decimal ebit))
                {
                    dict["영업이익률"] = Math.Round(ebit / rev * 100m, 2);
                }
                if (!dict.ContainsKey("ROE"))
                {
                    if (dict.TryGetValue("PER", out decimal perVal) && perVal > 0m &&
                        dict.TryGetValue("PBR", out decimal pbrVal) && pbrVal > 0m)
                    {
                        dict["ROE"] = Math.Round((pbrVal / perVal) * 100m, 2); // ROE = PBR / PER
                    }
                    else if (dict.TryGetValue("ROA", out decimal roaVal) && roaVal != 0m)
                    {
                        dict["ROE"] = roaVal;
                    }
                }
            }
            catch { }
            return dict;
        }

        #endregion

        #region [Unified 4-Factor Score Engine]

        /// <summary>
        /// 4대 정통 퀀트 팩터(차트 30%, 수급·재무 25%, 뉴스·공시 25%, 손익비 20%) 기반 종합 점수 및 등급 단일 산출기
        /// (보유 여부 및 개인 계좌 정보와 100% 독립된 순수 객관적 시장 가치 산출)
        /// </summary>
        public static UnifiedScoreResult CalculateUnifiedScores(
            TechnicalIndicatorService.IndicatorAnalysisResult tech,
            SupplyAndLandmineDto intel,
            int customNewsScore = 0)
        {
            var res = new UnifiedScoreResult();

            // 1. 차트 점수 (30%): 20일선 이격도, RSI, 거래량 기반 (1~10점)
            res.ChartScore = tech != null ? Math.Max(1, Math.Min(10, tech.ChartScore)) : 5;

            // 2. 수급·재무 점수 (25%): 외인/기관 순매수 수급 + 부채비율 + 배당/주주환원 건전성 (1~10점)
            int sfScore = 5;
            if (intel != null)
            {
                // 수급 반영 (국내 외인/기관 수급 + 미국 월가 컨센서스 통합 지원)
                if (!string.IsNullOrEmpty(intel.SupplyBadge))
                {
                    if (intel.SupplyBadge.Contains("쌍끌이매수") || (intel.SupplyBadge.Contains("메이저") && intel.SupplyBadge.Contains("매수")) || intel.SupplyBadge.Contains("월가강력매수")) sfScore += 2;
                    else if (intel.SupplyBadge.Contains("외인") || intel.SupplyBadge.Contains("기관") || intel.SupplyBadge.Contains("월가매수")) sfScore += 1;
                    else if (intel.SupplyBadge.Contains("쌍끌이매도") || (intel.SupplyBadge.Contains("메이저") && intel.SupplyBadge.Contains("매도")) || intel.SupplyBadge.Contains("월가매도")) sfScore -= 2;
                    else if (intel.SupplyBadge.Contains("개미")) sfScore -= 1;
                }

                // 재무/지뢰 반영
                if (!string.IsNullOrEmpty(intel.LandmineBadge) && intel.LandmineBadge.Contains("주주환원")) sfScore += 2;
                if (intel.DebtRatio > 0 && intel.DebtRatio <= 100m) sfScore += 1;
                else if (intel.DebtRatio >= 250m) sfScore -= 1;
                if (intel.ConsecutiveLossYears >= 2) sfScore -= 2;

                // 치명적 지뢰(3년 연속 적자, CB/BW 발행 등) 탐지 시 강제 1점
                if (intel.HasCriticalLandmine) sfScore = 1;
            }
            res.SupplyFinanceScore = Math.Max(1, Math.Min(10, sfScore));

            // 3. 뉴스·공시 점수 (25%): DART 공시 모니터링 + Gemini AI 팩트 진단 (1~10점)
            int nScore = 5;
            if (customNewsScore > 0)
            {
                nScore = customNewsScore;
            }
            else if (intel != null && !string.IsNullOrEmpty(intel.RecentDisclosuresSummary))
            {
                string disc = intel.RecentDisclosuresSummary;
                if (disc.Contains("배당") || disc.Contains("취득") || disc.Contains("공급계약") || disc.Contains("호실적")) nScore += 1;
                if (disc.Contains("적자") || disc.Contains("소송") || disc.Contains("손실") || disc.Contains("감자")) nScore -= 2;
            }
            res.NewsScore = Math.Max(1, Math.Min(10, nScore));

            // 4. 손익비 점수 (20%): 20일 지지선 하방 리스크(Downside Risk) 대비 목표가 매력도 (1~10점)
            res.RiskScore = tech != null ? Math.Max(1, Math.Min(10, tech.RiskScore)) : 5;

            // 5. 최종 종합 점수 산출
            // AI 뉴스 진단이 있거나 유의미한 공시 시그널(5점 외)이 있으면 4대 팩터(30/25/25/20) 적용.
            // 레이더 스캔 등 AI 뉴스 미진단 & 중립 공시(5점) 상태에서는 25%가 5점에 묶여 우량주 점수가 깎이는 왜곡을 방지하기 위해
            // 3대 객관 정량 팩터(차트 40% + 수급·재무 33% + 손익비 27%)로 공정 재정규화.
            double rawFinal;
            if (customNewsScore > 0 || res.NewsScore != 5)
            {
                rawFinal = (res.ChartScore * 0.30) + (res.SupplyFinanceScore * 0.25) + (res.NewsScore * 0.25) + (res.RiskScore * 0.20);
            }
            else
            {
                rawFinal = (res.ChartScore * 0.40) + (res.SupplyFinanceScore * 0.33) + (res.RiskScore * 0.27);
            }
            int finalScore = (int)Math.Round(rawFinal, MidpointRounding.AwayFromZero);

            // 치명적 지뢰 감지 시 F등급 강제 강등 (최대 2점 캡)
            if (intel != null && intel.HasCriticalLandmine)
            {
                finalScore = Math.Min(finalScore, 2);
            }
            res.FinalScore = Math.Max(1, Math.Min(10, finalScore));

            // 6. 등급 산정 (보유 수익률과 독립적으로 순수 종합 점수 및 RSI 과열 여부만으로 객관 산정)
            decimal rsi = tech != null ? tech.Rsi : 50m;
            res.Grade = GradeHelper.CalculateGrade(res.FinalScore, rsi, 0m);

            return res;
        }

        #endregion
    }
}

