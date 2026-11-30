using System;
using System.Drawing;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace GateHelper.StockAdvisor.Services
{
    public class MarketSentimentSnapshot
    {
        // 1. CNN 글로벌 공포·탐욕 지수 (0 ~ 100)
        public bool HasFearGreed { get; set; } = false;
        public decimal FearGreedScore { get; set; } = 50m;
        public string FearGreedRatingEn { get; set; } = string.Empty;
        public string FearGreedRatingKo { get; set; } = "데이터 대기";
        public decimal FearGreedPrevClose { get; set; } = 0m;
        public decimal FearGreedPrevWeek { get; set; } = 0m;
        public decimal FearGreedPrevMonth { get; set; } = 0m;
        public Color FearGreedColor { get; set; } = Color.FromArgb(180, 200, 225);

        // 2. CBOE VIX 공포 변동성 지수
        public bool HasVix { get; set; } = false;
        public decimal VixValue { get; set; } = 0m;
        public decimal VixChangeRate { get; set; } = 0m;
        public string VixStatusKo { get; set; } = "-";
        public Color VixColor { get; set; } = Color.FromArgb(180, 200, 225);

        // 3. 국내 개미지수 (KOSPI + KOSDAQ 실시간 개인/외국인/기관 순매수, 단위: 억원)
        public bool HasDomesticSupply { get; set; } = false;
        public string SupplyBizDate { get; set; } = string.Empty;
        public long KospiPersonal { get; set; } = 0;
        public long KospiForeign { get; set; } = 0;
        public long KospiInst { get; set; } = 0;
        public long KosdaqPersonal { get; set; } = 0;
        public long KosdaqForeign { get; set; } = 0;
        public long KosdaqInst { get; set; } = 0;

        public long TotalPersonal => KospiPersonal + KosdaqPersonal;
        public long TotalForeign => KospiForeign + KosdaqForeign;
        public long TotalInst => KospiInst + KosdaqInst;
        public long TotalSmartMoney => TotalForeign + TotalInst;

        /// <summary>
        /// 개미 과열/투매 지수 (0: 개미 투매·스마트머니 매집 ~ 50: 균형 ~ 100: 개미 극단 과열·설거지 경보)
        /// </summary>
        public int AntIndexScore { get; set; } = 50;
        public string AntIndexStatusKo { get; set; } = "수급 균형";
        public string AntIndexGuide { get; set; } = "개인·외국인·기관 수급 데이터를 불러오는 중입니다.";
        public Color AntIndexColor { get; set; } = Color.FromArgb(245, 205, 85);

        public DateTime UpdatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// 글로벌 공포·탐욕 지수(CNN Fear & Greed), CBOE VIX, 국내 개미지수(코스피+코스닥 투자자별 실시간 수급)를
    /// 0토큰·무료 API 병렬 수집 및 60초 램 캐시로 제공하는 시장 심리 서비스 (Zero-Resource: SSD I/O 0B)
    /// </summary>
    public static class MarketSentimentService
    {
        private static readonly HttpClient _httpClient;
        private static MarketSentimentSnapshot _cached = null;
        private static DateTime _lastFetched = DateTime.MinValue;
        private static readonly object _cacheLock = new object();
        private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(60);

        static MarketSentimentService()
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
            _httpClient.DefaultRequestHeaders.Add("Accept", "application/json, text/plain, */*");
        }

        public static async Task<MarketSentimentSnapshot> GetSentimentSnapshotAsync(bool forceRefresh = false)
        {
            lock (_cacheLock)
            {
                if (!forceRefresh && _cached != null && (DateTime.Now - _lastFetched) < CacheDuration)
                {
                    return _cached;
                }
            }

            var snap = new MarketSentimentSnapshot();

            var tFg = FetchCnnFearGreedAsync(snap);
            var tVix = FetchVixAsync(snap);
            var tKospi = FetchDomesticTrendAsync("KOSPI");
            var tKosdaq = FetchDomesticTrendAsync("KOSDAQ");

            await Task.WhenAll(tFg, tVix, tKospi, tKosdaq).ConfigureAwait(false);

            var kp = tKospi.Result;
            var kq = tKosdaq.Result;
            if (kp != null || kq != null)
            {
                snap.HasDomesticSupply = true;
                snap.SupplyBizDate = kp?.BizDate ?? kq?.BizDate ?? string.Empty;
                if (kp != null)
                {
                    snap.KospiPersonal = kp.Personal;
                    snap.KospiForeign = kp.Foreign;
                    snap.KospiInst = kp.Inst;
                }
                if (kq != null)
                {
                    snap.KosdaqPersonal = kq.Personal;
                    snap.KosdaqForeign = kq.Foreign;
                    snap.KosdaqInst = kq.Inst;
                }
                CalculateAntIndex(snap);
            }

            snap.UpdatedAt = DateTime.Now;

            lock (_cacheLock)
            {
                _cached = snap;
                _lastFetched = DateTime.Now;
            }

            return snap;
        }

        private static async Task FetchCnnFearGreedAsync(MarketSentimentSnapshot snap)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, "https://production.dataviz.cnn.io/index/fearandgreed/graphdata"))
                {
                    req.Headers.Referrer = new Uri("https://edition.cnn.com/");
                    using (var resp = await _httpClient.SendAsync(req).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) return;
                        string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(json)) return;

                        var root = JObject.Parse(json);
                        var fg = root["fear_and_greed"] as JObject;
                        if (fg == null) return;

                        decimal score = ParseDecimal(fg["score"]?.ToString());
                        string rating = fg["rating"]?.ToString() ?? string.Empty;

                        snap.HasFearGreed = true;
                        snap.FearGreedScore = Math.Round(score, 1);
                        snap.FearGreedRatingEn = rating;
                        snap.FearGreedPrevClose = Math.Round(ParseDecimal(fg["previous_close"]?.ToString()), 1);
                        snap.FearGreedPrevWeek = Math.Round(ParseDecimal(fg["previous_1_week"]?.ToString()), 1);
                        snap.FearGreedPrevMonth = Math.Round(ParseDecimal(fg["previous_1_month"]?.ToString()), 1);

                        if (score < 25m)
                        {
                            snap.FearGreedRatingKo = "극단적 공포";
                            snap.FearGreedColor = Color.FromArgb(80, 175, 255);
                        }
                        else if (score < 45m)
                        {
                            snap.FearGreedRatingKo = "공포";
                            snap.FearGreedColor = Color.FromArgb(120, 210, 255);
                        }
                        else if (score < 56m)
                        {
                            snap.FearGreedRatingKo = "중립";
                            snap.FearGreedColor = Color.FromArgb(245, 210, 90);
                        }
                        else if (score < 75m)
                        {
                            snap.FearGreedRatingKo = "탐욕";
                            snap.FearGreedColor = Color.FromArgb(255, 165, 70);
                        }
                        else
                        {
                            snap.FearGreedRatingKo = "극단적 탐욕";
                            snap.FearGreedColor = Color.FromArgb(255, 90, 100);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "MarketSentimentService.FetchCnnFearGreedAsync");
            }
        }

        private static async Task FetchVixAsync(MarketSentimentSnapshot snap)
        {
            try
            {
                using (var resp = await _httpClient.GetAsync("https://api.stock.naver.com/index/.VIX/basic").ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) return;
                    string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(json)) return;

                    var obj = JObject.Parse(json);
                    decimal val = ParseDecimal(obj["closePrice"]?.ToString());
                    decimal ratio = ParseDecimal(obj["fluctuationsRatio"]?.ToString());
                    if (val <= 0m) return;

                    snap.HasVix = true;
                    snap.VixValue = Math.Round(val, 2);
                    snap.VixChangeRate = Math.Round(ratio, 2);

                    if (val < 15m)
                    {
                        snap.VixStatusKo = "안정";
                        snap.VixColor = Color.FromArgb(70, 230, 145);
                    }
                    else if (val < 20m)
                    {
                        snap.VixStatusKo = "정상";
                        snap.VixColor = Color.FromArgb(145, 225, 175);
                    }
                    else if (val < 28m)
                    {
                        snap.VixStatusKo = "경계";
                        snap.VixColor = Color.FromArgb(255, 185, 65);
                    }
                    else
                    {
                        snap.VixStatusKo = "패닉";
                        snap.VixColor = Color.FromArgb(255, 95, 105);
                    }
                }
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "MarketSentimentService.FetchVixAsync");
            }
        }

        private class DomesticTrendData
        {
            public string BizDate;
            public long Personal;
            public long Foreign;
            public long Inst;
        }

        private static async Task<DomesticTrendData> FetchDomesticTrendAsync(string market)
        {
            try
            {
                string url = $"https://m.stock.naver.com/api/index/{market}/trend";
                using (var resp = await _httpClient.GetAsync(url).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) return null;
                    string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(json)) return null;

                    var token = JToken.Parse(json);
                    JObject row = null;
                    if (token is JArray arr && arr.Count > 0)
                    {
                        row = arr[0] as JObject;
                    }
                    else if (token is JObject obj)
                    {
                        row = obj;
                    }
                    if (row == null) return null;

                    return new DomesticTrendData
                    {
                        BizDate = row["bizdate"]?.ToString() ?? string.Empty,
                        Personal = ParseLong(row["personalValue"]?.ToString()),
                        Foreign = ParseLong(row["foreignValue"]?.ToString()),
                        Inst = ParseLong(row["institutionalValue"]?.ToString())
                    };
                }
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, $"MarketSentimentService.FetchDomesticTrendAsync.{market}");
                return null;
            }
        }

        private static void CalculateAntIndex(MarketSentimentSnapshot snap)
        {
            // 개인 순매수(+)와 스마트머니(외인+기관) 순매도(-)의 괴리를 tanh 곡선으로 0~100점 정규화
            // (±6,000억 → 약 23/77점, ±1조 → 약 12/88점, ±1.5조 → 약 5/95점 — 극단 수급에서도 강도 차이 유지)
            double divergence = (snap.TotalPersonal - snap.TotalSmartMoney) / 2.0; // 억원
            double rawScore = 50.0 + (50.0 * Math.Tanh(divergence / 10000.0));
            int score = Math.Max(0, Math.Min(100, (int)Math.Round(rawScore)));
            snap.AntIndexScore = score;

            if (score >= 75)
            {
                snap.AntIndexStatusKo = "개미 과열 · 설거지 경보";
                snap.AntIndexColor = Color.FromArgb(255, 90, 100);
                snap.AntIndexGuide = "개인 대규모 매수 & 외인·기관 이탈! 단기 고점 물량 떠넘기기(설거지) 경계, 추격 매수 자제";
            }
            else if (score >= 60)
            {
                snap.AntIndexStatusKo = "개미 매수 우위 (주의)";
                snap.AntIndexColor = Color.FromArgb(255, 175, 70);
                snap.AntIndexGuide = "개인 수급 쏠림 구간. 외인·기관 수급 전환 확인 전까지 보수적 분할 접근 권장";
            }
            else if (score >= 41)
            {
                snap.AntIndexStatusKo = "수급 균형 (중립)";
                snap.AntIndexColor = Color.FromArgb(245, 210, 90);
                snap.AntIndexGuide = "개인·외인·기관 수급 힘겨루기 구간. 지수보다 개별 주도주·실적주 선별 대응 유리";
            }
            else if (score >= 26)
            {
                snap.AntIndexStatusKo = "스마트머니 매집 (긍정)";
                snap.AntIndexColor = Color.FromArgb(80, 230, 150);
                snap.AntIndexGuide = "외인·기관 순매수 우위! 스마트머니 유입 주도주의 20일선 눌림목 공략 유효";
            }
            else
            {
                snap.AntIndexStatusKo = "개미 투매 · 스마트머니 싹쓸이";
                snap.AntIndexColor = Color.FromArgb(0, 225, 255);
                snap.AntIndexGuide = "개인 공포 투매 물량을 외인·기관이 대거 흡수 중! 역발상 우량 주도주 분할 매집 적기";
            }
        }

        private static decimal ParseDecimal(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0m;
            string clean = Regex.Replace(raw, @"[^\d.-]", "");
            return decimal.TryParse(clean, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal v) ? v : 0m;
        }

        private static long ParseLong(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0L;
            string clean = Regex.Replace(raw, @"[^\d-]", "");
            return long.TryParse(clean, NumberStyles.Any, CultureInfo.InvariantCulture, out long v) ? v : 0L;
        }
    }
}
