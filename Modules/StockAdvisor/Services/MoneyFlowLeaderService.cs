using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using GateHelper.StockAdvisor.Models;
using Newtonsoft.Json.Linq;

namespace GateHelper.StockAdvisor.Services
{
    public enum MoneyFlowGroupType
    {
        Theme,    // 실시간 급등 테마
        Industry  // 실시간 강세 업종
    }

    public class MoneyFlowMemberStock
    {
        public string StockCode { get; set; } = string.Empty;
        public string StockName { get; set; } = string.Empty;
        public string MarketType { get; set; } = "KOSPI";
        public decimal CurrentPrice { get; set; } = 0m;
        public decimal ChangeRate { get; set; } = 0m;
        public long TradingValueRaw { get; set; } = 0;
        public string TradingValueText { get; set; } = string.Empty;
        public string RoleBadge { get; set; } = "-";
        public bool IsAlreadyInPortfolio { get; set; } = false;
    }

    public class MoneyFlowGroupItem
    {
        public int GroupNo { get; set; } = 0;
        public string GroupName { get; set; } = string.Empty;
        public MoneyFlowGroupType GroupType { get; set; } = MoneyFlowGroupType.Theme;
        public decimal ChangeRate { get; set; } = 0m;
        public int TotalCount { get; set; } = 0;
        public int RiseCount { get; set; } = 0;
        public int FallCount { get; set; } = 0;
        public int SteadyCount { get; set; } = 0;
        public decimal RiseRatio => TotalCount > 0 ? Math.Round((decimal)RiseCount / TotalCount * 100m, 0) : 0m;

        public long TotalTradingValueRaw { get; set; } = 0;
        public string TotalTradingValueText { get; set; } = "-";
        public double PowerScore { get; set; } = 0.0;
        public string PowerBadge { get; set; } = string.Empty;
        public bool IsCoreLeader { get; set; } = false;

        public MoneyFlowMemberStock LeaderStock { get; set; }
        public MoneyFlowMemberStock SubLeaderStock { get; set; }
        public List<MoneyFlowMemberStock> Members { get; set; } = new List<MoneyFlowMemberStock>();
    }

    /// <summary>
    /// 네이버 증권 실시간 테마·업종 자금 유입(거래대금) 및 대장주/부대장주를 병렬 수집하는 서비스
    /// (Zero-Resource: 60초 램 캐시, SemaphoreSlim(10), 0B SSD I/O, Gemini 토큰 0)
    /// </summary>
    public static class MoneyFlowLeaderService
    {
        private static readonly HttpClient _httpClient;
        private static readonly Dictionary<MoneyFlowGroupType, List<MoneyFlowGroupItem>> _cache = new Dictionary<MoneyFlowGroupType, List<MoneyFlowGroupItem>>();
        private static readonly Dictionary<MoneyFlowGroupType, DateTime> _cacheTimes = new Dictionary<MoneyFlowGroupType, DateTime>();
        private static readonly object _cacheLock = new object();
        private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(60);

        static MoneyFlowLeaderService()
        {
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            }
            catch { }

            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            _httpClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(7)
            };
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        }

        /// <summary>
        /// 테마 + 업종을 통합 스캔하여 '큰돈(거래대금) + 동반 상승(상승비율)' 단일 핵심 순위로 반환합니다.
        /// (500억 미만 소형 잡주 테마는 IsCoreLeader = false로 자동 구분)
        /// </summary>
        public static async Task<List<MoneyFlowGroupItem>> FetchCoreMoneyFlowAsync(bool forceRefresh = false, IProgress<int> progress = null)
        {
            if (MarketFormatHelper.ActiveMarket == MarketRegion.US)
            {
                return await FetchUsCoreMoneyFlowAsync(forceRefresh, progress).ConfigureAwait(false);
            }

            int pTheme = 0, pInd = 0;
            var progTheme = new Progress<int>(v => { pTheme = v; progress?.Report((pTheme + pInd) / 2); });
            var progInd = new Progress<int>(v => { pInd = v; progress?.Report((pTheme + pInd) / 2); });

            var tTheme = FetchGroupsAsync(MoneyFlowGroupType.Theme, forceRefresh, progTheme);
            var tInd = FetchGroupsAsync(MoneyFlowGroupType.Industry, forceRefresh, progInd);
            await Task.WhenAll(tTheme, tInd).ConfigureAwait(false);

            var combined = new List<MoneyFlowGroupItem>();
            if (tTheme.Result != null) combined.AddRange(tTheme.Result);
            if (tInd.Result != null) combined.AddRange(tInd.Result);

            foreach (var grp in combined)
            {
                double eok = Math.Max(1.0, grp.TotalTradingValueRaw / 100000000.0);
                // 종합 자금력 점수: 거래대금 규모(로그) + 상승 확산비율 + 등락 강도
                grp.PowerScore = Math.Log10(eok) * 20.0 + (double)grp.RiseRatio * 0.35 + (double)grp.ChangeRate * 3.0;

                // 진짜 돈이 몰린 핵심 주도 기준: 거래대금 500억 이상 & 상승(+) & 상승비율 55% 이상
                grp.IsCoreLeader = grp.TotalTradingValueRaw >= 50000000000L && grp.ChangeRate > 0m && grp.RiseRatio >= 55m;

                if (grp.IsCoreLeader && grp.TotalTradingValueRaw >= 500000000000L && grp.RiseRatio >= 65m)
                {
                    grp.PowerBadge = "🔥 핵심주도";
                }
                else if (grp.IsCoreLeader && grp.TotalTradingValueRaw >= 100000000000L && grp.RiseRatio >= 60m)
                {
                    grp.PowerBadge = "💰 자금집중";
                }
                else if (grp.IsCoreLeader)
                {
                    grp.PowerBadge = "📈 강세유입";
                }
                else
                {
                    grp.PowerBadge = "소형/약세";
                }
            }

            return combined
                .OrderByDescending(x => x.IsCoreLeader ? 1 : 0)
                .ThenByDescending(x => x.PowerScore)
                .ToList();
        }

        /// <summary>
        /// 미국 8대 핵심 섹터 자금 흐름 & 대장주 (미국 주도주 레이더 3분 캐시 재활용 — 추가 API 호출 0건)
        /// </summary>
        private static async Task<List<MoneyFlowGroupItem>> FetchUsCoreMoneyFlowAsync(bool forceRefresh, IProgress<int> progress)
        {
            var usLeaders = await MarketLeaderRadarService.ScanMarketLeadersAsync(forceRefresh, progress).ConfigureAwait(false);
            if (usLeaders == null || usLeaders.Count == 0) return new List<MoneyFlowGroupItem>();

            var sectorLookup = MarketLeaderRadarService.UsLeaderUniverse
                .ToDictionary(x => x.Code, x => x.Sector, StringComparer.OrdinalIgnoreCase);

            var groups = new List<MoneyFlowGroupItem>();
            int groupNo = 1;
            foreach (var grp in usLeaders.GroupBy(x => sectorLookup.TryGetValue(x.StockCode, out var sec) ? sec : "기타"))
            {
                var members = grp.OrderByDescending(x => x.TradingValueRaw).Select((m, idx) => new MoneyFlowMemberStock
                {
                    StockCode = m.StockCode,
                    StockName = m.StockName,
                    MarketType = m.MarketType,
                    CurrentPrice = m.CurrentPrice,
                    ChangeRate = m.ChangeRate,
                    TradingValueRaw = m.TradingValueRaw,
                    TradingValueText = m.TradingValueText,
                    RoleBadge = idx == 0 ? "대장주" : (idx == 1 ? "부대장" : "-")
                }).ToList();

                long totalVal = members.Sum(x => x.TradingValueRaw);
                decimal avgChg = members.Count > 0 ? Math.Round(members.Average(x => x.ChangeRate), 2) : 0m;
                int riseCnt = members.Count(x => x.ChangeRate > 0m);
                int fallCnt = members.Count(x => x.ChangeRate < 0m);
                int steadyCnt = members.Count - riseCnt - fallCnt;

                var item = new MoneyFlowGroupItem
                {
                    GroupNo = groupNo++,
                    GroupName = grp.Key,
                    GroupType = MoneyFlowGroupType.Industry,
                    ChangeRate = avgChg,
                    TotalCount = members.Count,
                    RiseCount = riseCnt,
                    FallCount = fallCnt,
                    SteadyCount = steadyCnt,
                    TotalTradingValueRaw = totalVal,
                    TotalTradingValueText = totalVal >= 1_000_000_000L ? $"${totalVal / 1_000_000_000.0:F1}B" : $"${totalVal / 1_000_000.0:F0}M",
                    LeaderStock = members.FirstOrDefault(),
                    SubLeaderStock = members.Skip(1).FirstOrDefault(),
                    Members = members
                };

                item.PowerScore = Math.Log10(Math.Max(1.0, totalVal / 1_000_000.0)) * 20.0 + (double)item.RiseRatio * 0.35 + (double)avgChg * 3.0;
                item.IsCoreLeader = avgChg > 0m && item.RiseRatio >= 50m;
                item.PowerBadge = item.IsCoreLeader && avgChg >= 1.0m ? "🔥 핵심주도" : (item.IsCoreLeader ? "💰 자금집중" : "관망");
                groups.Add(item);
            }

            return groups.OrderByDescending(x => x.PowerScore).ToList();
        }

        public static async Task<List<MoneyFlowGroupItem>> FetchGroupsAsync(MoneyFlowGroupType type, bool forceRefresh = false, IProgress<int> progress = null)
        {
            lock (_cacheLock)
            {
                if (!forceRefresh &&
                    _cache.TryGetValue(type, out var cached) &&
                    _cacheTimes.TryGetValue(type, out var dt) &&
                    (DateTime.Now - dt) < CacheDuration)
                {
                    return new List<MoneyFlowGroupItem>(cached);
                }
            }

            string endpoint = type == MoneyFlowGroupType.Theme ? "theme" : "industry";
            string listUrl = $"https://m.stock.naver.com/api/stocks/{endpoint}?page=1&pageSize=18";
            var groups = new List<MoneyFlowGroupItem>();

            try
            {
                using (var resp = await _httpClient.GetAsync(listUrl).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) return groups;
                    string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(json)) return groups;

                    var root = JObject.Parse(json);
                    var arr = root["groups"] as JArray;
                    if (arr == null) return groups;

                    foreach (var g in arr)
                    {
                        int no = g["no"]?.Value<int>() ?? 0;
                        string name = g["name"]?.ToString();
                        if (no <= 0 || string.IsNullOrWhiteSpace(name)) continue;

                        groups.Add(new MoneyFlowGroupItem
                        {
                            GroupNo = no,
                            GroupName = name,
                            GroupType = type,
                            ChangeRate = ParseDecimal(g["changeRate"]?.ToString()),
                            TotalCount = g["totalCount"]?.Value<int>() ?? 0,
                            RiseCount = g["riseCount"]?.Value<int>() ?? 0,
                            FallCount = g["fallCount"]?.Value<int>() ?? 0,
                            SteadyCount = g["steadyCount"]?.Value<int>() ?? 0
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, $"MoneyFlowLeaderService.FetchGroups.{endpoint}");
                return groups;
            }

            if (groups.Count == 0) return groups;

            // 각 테마/업종별 구성 종목 및 거래대금·대장주 병렬 수집
            int total = groups.Count;
            int done = 0;
            using (var sem = new SemaphoreSlim(10))
            {
                var tasks = groups.Select(async grp =>
                {
                    await sem.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        var members = await FetchGroupMembersAsync(endpoint, grp.GroupNo).ConfigureAwait(false);
                        grp.Members = members;
                        grp.TotalTradingValueRaw = members.Sum(m => m.TradingValueRaw);
                        grp.TotalTradingValueText = FormatKrw(grp.TotalTradingValueRaw);

                        // 대장주/부대장주 선별: 상승(+) 종목 중 실질 거래대금(100억 이상) 우선 + 등락률·거래대금 종합 랭킹
                        var ranked = members
                            .OrderByDescending(m => m.ChangeRate > 0m ? 1 : 0)
                            .ThenByDescending(m => m.TradingValueRaw >= 10000000000L ? 1 : 0)
                            .ThenByDescending(m => (double)m.ChangeRate * 1.5 + Math.Log10(Math.Max(1.0, m.TradingValueRaw / 100000000.0)) * 4.0)
                            .ToList();

                        if (ranked.Count > 0)
                        {
                            grp.LeaderStock = ranked[0];
                            ranked[0].RoleBadge = "👑 대장주";
                        }
                        if (ranked.Count > 1)
                        {
                            grp.SubLeaderStock = ranked[1];
                            ranked[1].RoleBadge = "🥈 부대장";
                        }
                        for (int i = 2; i < ranked.Count; i++)
                        {
                            ranked[i].RoleBadge = ranked[i].ChangeRate >= 3.0m ? "강세" : "구성주";
                        }
                        grp.Members = ranked;
                    }
                    catch { }
                    finally
                    {
                        sem.Release();
                        int c = Interlocked.Increment(ref done);
                        progress?.Report((int)((double)c / total * 100));
                    }
                });

                await Task.WhenAll(tasks).ConfigureAwait(false);
            }

            lock (_cacheLock)
            {
                _cache[type] = groups;
                _cacheTimes[type] = DateTime.Now;
            }

            return new List<MoneyFlowGroupItem>(groups);
        }

        private static async Task<List<MoneyFlowMemberStock>> FetchGroupMembersAsync(string endpoint, int groupNo)
        {
            var list = new List<MoneyFlowMemberStock>();
            string url = $"https://m.stock.naver.com/api/stocks/{endpoint}/{groupNo}?page=1&pageSize=15";

            using (var resp = await _httpClient.GetAsync(url).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode) return list;
                string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(json)) return list;

                var root = JObject.Parse(json);
                var arr = root["stocks"] as JArray;
                if (arr == null) return list;

                foreach (var s in arr)
                {
                    string code = s["itemCode"]?.ToString();
                    string name = s["stockName"]?.ToString();
                    if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name)) continue;

                    decimal close = ParseDecimal(s["closePriceRaw"]?.ToString() ?? s["closePrice"]?.ToString());
                    decimal change = ParseDecimal(s["fluctuationsRatio"]?.ToString());
                    long tval = ParseLong(s["accumulatedTradingValueRaw"]?.ToString());
                    string mkt = s["stockExchangeType"]?["name"]?.ToString() ?? "KOSPI";

                    list.Add(new MoneyFlowMemberStock
                    {
                        StockCode = code,
                        StockName = name,
                        MarketType = mkt,
                        CurrentPrice = close,
                        ChangeRate = change,
                        TradingValueRaw = tval,
                        TradingValueText = FormatKrw(tval)
                    });
                }
            }

            return list;
        }

        private static decimal ParseDecimal(string val)
        {
            if (string.IsNullOrWhiteSpace(val)) return 0m;
            string clean = val.Replace(",", "").Trim();
            return decimal.TryParse(clean, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal res) ? res : 0m;
        }

        private static long ParseLong(string val)
        {
            if (string.IsNullOrWhiteSpace(val)) return 0L;
            string clean = val.Replace(",", "").Trim();
            return long.TryParse(clean, NumberStyles.Any, CultureInfo.InvariantCulture, out long res) ? res : 0L;
        }

        private static string FormatKrw(long val)
        {
            if (val >= 1000000000000L) return $"{val / 1000000000000.0:F2}조원";
            if (val >= 100000000L) return $"{val / 100000000.0:N0}억원";
            if (val >= 10000L) return $"{val / 10000.0:N0}만원";
            return $"{val:N0}원";
        }
    }
}
