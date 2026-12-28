using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Threading.Tasks;
using GateHelper.StockAdvisor.Models;
using Newtonsoft.Json.Linq;

namespace GateHelper.StockAdvisor.Services
{
    /// <summary>
    /// 네이버 증권 20일 일봉 데이터를 기반으로 RSI(14일), 거래량 급증률, 이평선, 지지선 및 손익비를 계산하는 팩트 지표 엔진
    /// </summary>
    public static class TechnicalIndicatorService
    {
        private static readonly HttpClient _httpClient;

        static TechnicalIndicatorService()
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
            };
            _httpClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(8)
            };
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
            _httpClient.DefaultRequestHeaders.Add("Accept", "application/json, text/plain, */*");
        }

        public class IndicatorAnalysisResult
        {
            public bool IsSuccess { get; set; } = false;
            public decimal Rsi { get; set; } = 50m;
            public decimal VolumeRatio { get; set; } = 100m;
            public decimal ProjectedVolumeRatio { get; set; } = 100m;
            public decimal Ma5 { get; set; } = 0m;
            public decimal Ma20 { get; set; } = 0m;
            public decimal Ma60 { get; set; } = 0m;
            public decimal SupportPrice { get; set; } = 0m;
            public decimal ResistancePrice { get; set; } = 0m;
            public decimal DownsideRiskPercent { get; set; } = 0m;
            public decimal AtrPercent { get; set; } = 0m;
            public decimal? Return20DayPercent { get; set; } = null;
            public decimal? AnnualizedVolatilityPercent { get; set; } = null;
            public decimal? BollingerPercentB { get; set; } = null;
            public decimal? Return5DayPercent { get; set; } = null;
            public int ChartScore { get; set; } = 5;
            public int RiskScore { get; set; } = 5;
            public string TimingBadge { get; set; } = "관망유지";
            public string TimingWarning { get; set; } = string.Empty;

            // 20일 일봉 캔들 데이터 목록 (미니 차트 시각화용)
            public List<DailyCandle> Candles { get; set; } = new List<DailyCandle>();

            // AI 퀀트 권고 매수가 및 진입 타점
            public decimal RecommendedBuyPrice { get; set; } = 0m;
            public decimal SecondaryBuyPrice { get; set; } = 0m;
            public decimal TargetStopPrice { get; set; } = 0m;
            public string EntryTimingBadge { get; set; } = "관망대기";
            public string EntryTimingGuide { get; set; } = string.Empty;

            // AI 퀀트 권고 매도(익절) 타점 및 청산 시나리오
            public decimal RecommendedTargetPrice { get; set; } = 0m;
            public decimal SecondaryTargetPrice { get; set; } = 0m;
            public string ExitTimingBadge { get; set; } = "추세보유";
            public string ExitTimingGuide { get; set; } = string.Empty;
        }

        /// <summary>
        /// 특정 종목의 최근 20일 일봉을 수집하여 객관적 지표와 점수를 산출합니다.
        /// </summary>
        public static async Task<IndicatorAnalysisResult> AnalyzeIndicatorsAsync(string stockCode, decimal currentPrice)
        {
            var result = new IndicatorAnalysisResult();
            bool isUs = MarketFormatHelper.IsUsTicker(stockCode);
            MarketRegion market = isUs ? MarketRegion.US : MarketRegion.KR;
            try
            {
                var candles = await Fetch20DailyCandlesAsync(stockCode);
                result.Candles = candles ?? new List<DailyCandle>();
                if (candles == null || candles.Count < 5)
                {
                    // 데이터가 부족하면 기본 안전값 유지 (IsSuccess = false 유지하여 기존 정상 캐시 덮어쓰기 방지)
                    if (currentPrice > 0)
                    {
                        result.SupportPrice = RoundToMarketTick(currentPrice * 0.95m, market, roundDown: true);
                        result.ResistancePrice = RoundToMarketTick(currentPrice * 1.05m, market, roundDown: true);
                        result.TargetStopPrice = RoundToMarketTick(currentPrice * 0.93m, market, roundDown: true);
                    }
                    result.DownsideRiskPercent = 5.0m;
                    return result;
                }

                // 시세 조회 실패 등으로 currentPrice가 0이면 최근 종가로 안전 폴백 (0원 지표 오염 원천 차단)
                if (currentPrice <= 0m && candles[0].Close > 0m)
                {
                    currentPrice = candles[0].Close;
                }

                // 1. 지지선(최근 20일 최저가) & 저항선(최고가)
                decimal minLow = decimal.MaxValue;
                decimal maxHigh = decimal.MinValue;
                int scan20 = Math.Min(20, candles.Count);
                for (int i = 0; i < scan20; i++)
                {
                    var c = candles[i];
                    if (c.Low > 0 && c.Low < minLow) minLow = c.Low;
                    if (c.High > maxHigh) maxHigh = c.High;
                }
                if (minLow == decimal.MaxValue) minLow = currentPrice * 0.95m;
                if (maxHigh == decimal.MinValue) maxHigh = currentPrice * 1.05m;

                result.SupportPrice = minLow;
                result.ResistancePrice = maxHigh;

                if (currentPrice > 0 && currentPrice >= minLow)
                {
                    result.DownsideRiskPercent = Math.Round((currentPrice - minLow) / currentPrice * 100m, 1);
                }
                else if (currentPrice > 0 && minLow > 0 && currentPrice < minLow)
                {
                    // [치명 버그 차단] 20일 최저 지지선 붕괴(신저가 이탈) 시 안전(3%)으로 오판하지 않고 고위험(12%+)으로 엄격 반영
                    decimal breachPct = Math.Round((minLow - currentPrice) / currentPrice * 100m, 1);
                    result.DownsideRiskPercent = Math.Max(12.0m, 10.0m + breachPct);
                }
                else
                {
                    result.DownsideRiskPercent = 8.0m;
                }

                // 2. 이평선 (MA5, MA20, MA60)
                decimal sum5 = 0m;
                int count5 = Math.Min(5, candles.Count);
                for (int i = 0; i < count5; i++) sum5 += candles[i].Close;
                result.Ma5 = count5 > 0 ? Math.Round(sum5 / count5, 2) : 0m;

                decimal sum20 = 0m;
                int count20 = Math.Min(20, candles.Count);
                for (int i = 0; i < count20; i++) sum20 += candles[i].Close;
                result.Ma20 = count20 > 0 ? Math.Round(sum20 / count20, 2) : 0m;

                decimal sum60 = 0m;
                int count60 = Math.Min(60, candles.Count);
                for (int i = 0; i < count60; i++) sum60 += candles[i].Close;
                result.Ma60 = count60 > 0 ? Math.Round(sum60 / count60, 2) : 0m;

                // [우상향 정배열 동적 지지선 보정 — 직전 확정 종가 기준 닻 고정]
                // 장중 현재가 1틱 등락으로 MA20 ↔ 20일 최저가가 수시 전환되거나(currentPrice*0.99m 추적 포함)
                // 손절가가 분 단위로 흔들리는 현상을 차단하고, 확정 일봉 정배열 기준의 안정적 MA20 동적 지지선을 산출합니다.
                decimal settledClose = candles.Count >= 2 ? candles[1].Close : candles[0].Close;
                bool isHealthyUptrend = settledClose > 0m &&
                                        result.Ma20 > 0m &&
                                        settledClose > result.Ma20 &&
                                        result.Ma5 > result.Ma20 &&
                                        (result.Ma60 <= 0m || result.Ma20 >= result.Ma60);
                if (isHealthyUptrend && result.Ma20 > result.SupportPrice)
                {
                    int roundDigits = isUs ? 2 : 0;
                    decimal dynamicSupport = Math.Round(result.Ma20, roundDigits);
                    if (dynamicSupport > result.SupportPrice)
                    {
                        result.SupportPrice = dynamicSupport;
                        result.DownsideRiskPercent = currentPrice > 0m
                            ? Math.Max(0m, Math.Round((currentPrice - result.SupportPrice) / currentPrice * 100m, 1))
                            : 0m;
                    }
                }

                // 3. 거래량 급증률 (당일 vs 직전 5영업일 평균)
                if (candles.Count >= 2 && candles[0].Volume > 0)
                {
                    long prevSum = 0;
                    int prevCount = 0;
                    for (int i = 1; i < Math.Min(6, candles.Count); i++)
                    {
                        if (candles[i].Volume > 0)
                        {
                            prevSum += candles[i].Volume;
                            prevCount++;
                        }
                    }
                    if (prevCount > 0 && prevSum > 0)
                    {
                        decimal avgVol = (decimal)prevSum / prevCount;
                        result.VolumeRatio = Math.Round(((decimal)candles[0].Volume / avgVol) * 100m, 1);

                        // [장중 시간 보정 환산 거래량] 국내(KST 09:00~15:30) 및 미국(ET 09:30~16:00) 정규장 개장일에만 장중 페이스 환산 적용
                        decimal timeFactor = 1.0m;
                        if (!isUs)
                        {
                            DateTime now = StockVerdictHelper.KstNow;
                            if (candles[0].Date.Date == now.Date &&
                                now.DayOfWeek != DayOfWeek.Saturday &&
                                now.DayOfWeek != DayOfWeek.Sunday &&
                                !StockVerdictHelper.IsKrxHoliday(now))
                            {
                                var t = now.TimeOfDay;
                                if (t >= TimeSpan.FromHours(9) && t < TimeSpan.FromMinutes(15 * 60 + 30))
                                {
                                    double elapsedMin = (t - TimeSpan.FromHours(9)).TotalMinutes;
                                    timeFactor = (decimal)Math.Max(20.0, Math.Min(390.0, elapsedMin)) / 390m;
                                }
                            }
                        }
                        else
                        {
                            DateTime usNow = StockVerdictHelper.UsNow;
                            if (candles[0].Date.Date == usNow.Date &&
                                usNow.DayOfWeek != DayOfWeek.Saturday &&
                                usNow.DayOfWeek != DayOfWeek.Sunday)
                            {
                                var t = usNow.TimeOfDay;
                                var usOpen = TimeSpan.FromMinutes(9 * 60 + 30);
                                var usClose = TimeSpan.FromHours(16);
                                if (t >= usOpen && t < usClose)
                                {
                                    double elapsedMin = (t - usOpen).TotalMinutes;
                                    timeFactor = (decimal)Math.Max(20.0, Math.Min(390.0, elapsedMin)) / 390m;
                                }
                            }
                        }
                        result.ProjectedVolumeRatio = Math.Round(result.VolumeRatio / timeFactor, 1);
                    }
                }

                // 4. 14일 RSI 계산 (시간 순 정렬 필요: 과거 -> 현재)
                var sortedAsc = new List<DailyCandle>(candles);
                sortedAsc.Reverse(); // 과거가 인덱스 0

                if (sortedAsc.Count >= 14)
                {
                    decimal gainSum = 0m;
                    decimal lossSum = 0m;
                    int period = Math.Min(14, sortedAsc.Count - 1);

                    int startIdx = sortedAsc.Count - period;
                    for (int i = startIdx; i < sortedAsc.Count; i++)
                    {
                        decimal diff = sortedAsc[i].Close - sortedAsc[i - 1].Close;
                        if (diff > 0) gainSum += diff;
                        else if (diff < 0) lossSum += (-diff);
                    }

                    decimal avgGain = gainSum / period;
                    decimal avgLoss = lossSum / period;

                    if (avgGain == 0m && avgLoss == 0m)
                    {
                        // 거래정지·변동 0 종목을 RSI 100(극과열)으로 오판하지 않도록 중립 50 고정
                        result.Rsi = 50m;
                    }
                    else if (avgLoss == 0m)
                    {
                        result.Rsi = 100m;
                    }
                    else
                    {
                        decimal rs = avgGain / avgLoss;
                        result.Rsi = Math.Round(100m - (100m / (1m + rs)), 1);
                    }
                }

                // 4-2. 14일 ATR% 및 20일 수익률 계산 (관측 로깅 전용 — 점수/손절 공식 변경 없음, 추가 HTTP 0건)
                if (sortedAsc.Count >= 2 && currentPrice > 0m)
                {
                    int atrPeriod = Math.Min(14, sortedAsc.Count - 1);
                    int atrStart = sortedAsc.Count - atrPeriod;
                    decimal trSum = 0m;
                    int trCount = 0;
                    for (int i = atrStart; i < sortedAsc.Count; i++)
                    {
                        var cur = sortedAsc[i];
                        decimal prevClose = sortedAsc[i - 1].Close;
                        decimal hl = cur.High > 0m && cur.Low > 0m ? Math.Abs(cur.High - cur.Low) : 0m;
                        decimal hc = cur.High > 0m && prevClose > 0m ? Math.Abs(cur.High - prevClose) : 0m;
                        decimal lc = cur.Low > 0m && prevClose > 0m ? Math.Abs(cur.Low - prevClose) : 0m;
                        decimal tr = Math.Max(hl, Math.Max(hc, lc));
                        if (tr > 0m)
                        {
                            trSum += tr;
                            trCount++;
                        }
                    }
                    if (trCount > 0)
                    {
                        decimal atr14 = trSum / trCount;
                        result.AtrPercent = Math.Round((atr14 / currentPrice) * 100m, 2);
                    }

                    if (candles.Count >= 20 && candles[19].Close > 0m && candles[0].Close > 0m)
                    {
                        decimal baseClose = candles[19].Close;
                        result.Return20DayPercent = Math.Round((candles[0].Close - baseClose) / baseClose * 100m, 2);
                    }
                    else
                    {
                        result.Return20DayPercent = null;
                    }

                    // [Muse CM-1] 관측 로깅 전용 3대 보조 지표 (연환산 변동성 · 볼린저 %B · 5일 등락률, 추가 HTTP 0건, 점수/판정 불변)
                    var obs = ComputeObservationMetrics(sortedAsc, currentPrice);
                    result.AnnualizedVolatilityPercent = obs.AnnualizedVolatilityPercent;
                    result.BollingerPercentB = obs.BollingerPercentB;
                    result.Return5DayPercent = obs.Return5DayPercent;
                }

                // 5. 차트 점수 (1~10점) 정밀 계산
                double cScore = 5.0;

                // 정배열 및 단기 상승 추세
                if (currentPrice > result.Ma5) cScore += 1.5;
                if (result.Ma5 > result.Ma20) cScore += 1.5;

                // 거래량 실린 상승
                if (result.VolumeRatio >= 130m && candles[0].Close >= candles[0].Open) cScore += 1.5;
                else if (result.VolumeRatio >= 100m) cScore += 0.5;

                // 건강한 RSI (45~65)
                if (result.Rsi >= 45m && result.Rsi <= 65m) cScore += 1.0;

                // [중기 역배열 및 하락 추세 감점] 60일선(Ma60) 하회 시 하락 추세로 감점
                bool isUnderMa60 = result.Ma60 > 0m && currentPrice < result.Ma60;
                bool isDeadCross60 = result.Ma60 > 0m && result.Ma20 < result.Ma60; // 20일선이 60일선 아래 (역배열)
                if (isDeadCross60)
                {
                    cScore -= 2.0; // 중기 역배열 강력 감점
                }
                else if (isUnderMa60)
                {
                    cScore -= 1.0;
                }

                // 역배열 하락 추세 감점 (단, 20일 지지선 근접 과매도 반등 구간은 지지 테스트로 인정하여 과도한 감점 방지)
                if (currentPrice < result.Ma5 && result.Ma5 < result.Ma20)
                {
                    if (result.Rsi > 0m && result.Rsi <= 36.5m && result.DownsideRiskPercent <= 4.5m)
                        cScore = Math.Max(cScore, 5.5);
                    else
                        cScore -= 2.5;
                }
                else if (result.Rsi > 0m && result.Rsi <= 36.5m && result.DownsideRiskPercent <= 4.5m)
                {
                    cScore = Math.Max(cScore, 5.5);
                }

                // [역배열 차트 점수 캡 인터락] 20일선 < 60일선 완전 역배열이면서 현재가가 60일선 아래인 경우 최대 5점 캡
                if (isDeadCross60 && isUnderMa60)
                {
                    cScore = Math.Min(cScore, 5.0);
                }

                result.ChartScore = (int)Math.Max(1, Math.Min(10, Math.Round(cScore)));

                // 6. 손익비/안전 점수 (1~10점) 초기 계산 (하방 리스크 기반)
                // [신저가 왜곡 방지 인터락] 현재가가 20일 최저가를 계속 깨며 하락 중인 역배열 종목은 손익비 만점 왜곡 방지
                bool isBreakingNewLow = currentPrice <= minLow * 1.005m && (result.Ma5 < result.Ma20 || currentPrice < result.Ma5);
                if (isBreakingNewLow)
                {
                    // 바닥 이탈 하락 지속 구간: 손익비 3점 이하로 제한하여 매수 추천 방지
                    result.RiskScore = 3;
                }
                else if (result.DownsideRiskPercent <= 3.0m) result.RiskScore = 9;
                else if (result.DownsideRiskPercent <= 4.5m) result.RiskScore = 8;
                else if (result.DownsideRiskPercent <= 6.0m) result.RiskScore = 7;
                else if (result.DownsideRiskPercent <= 8.0m) result.RiskScore = 5;
                else if (result.DownsideRiskPercent <= 11.0m) result.RiskScore = 3;
                else result.RiskScore = 2;

                // 7. 타이밍 안전벨트 뱃지 & 경고 판정 (주도주 레이더와 100% 동일한 단일 기준 일치화)
                decimal ma20Disp = result.Ma20 > 0 ? ((currentPrice - result.Ma20) / result.Ma20 * 100m) : 0m;

                if (result.Rsi >= 68.0m)
                {
                    result.TimingBadge = "과열(추격금지)";
                    result.TimingWarning = $"[단기 과열] RSI({result.Rsi:F1}) 과열 구간 진입! 신규 매수 금지, 20일선 눌림목까지 대기 권고";
                }
                else if (result.Rsi <= 36.5m && result.Rsi > 0m)
                {
                    result.TimingBadge = "과매도 반등";
                    result.TimingWarning = $"[과매도 반등] RSI({result.Rsi:F1}) 침체권. 20일 지지선 확인 후 역발상 분할 매수 유효";
                }
                else if (result.ChartScore >= 6 && ma20Disp >= -4.5m && ma20Disp <= 3.5m && result.Rsi > 36.5m && result.Rsi <= 60.0m)
                {
                    // 주도주 레이더와 동일한 유연한 '골든 눌림목' 조건 (차트 6점 이상 + 20일선 이격 -4.5%~+3.5% 안착)
                    result.TimingBadge = "골든 눌림목";
                    result.TimingWarning = $"[최적 진입] 20일선({MarketFormatHelper.FormatPrice(result.Ma20, market)}, 이격 {ma20Disp:+0.0;-0.0}%) 지지선 안착된 골든 눌림목 매수 구간";
                }
                else if (result.ChartScore >= 6)
                {
                    result.TimingBadge = "눌림목 대기";
                    result.TimingWarning = $"[눌림목 대기] 우상향 추세이나 20일선 이격 존재({result.DownsideRiskPercent:F1}%). 20일선 눌림목까지 대기 권고";
                }
                else if (result.ChartScore <= 3)
                {
                    result.TimingBadge = "비중축소";
                    result.TimingWarning = $"[비중 축소] 역배열 추세 이탈 및 하방 리스크 확대. 반등 시 비중 축소 권고";
                }
                else
                {
                    result.TimingBadge = "관망";
                    result.TimingWarning = $"[관망 대기] 뚜렷한 추세 모멘텀 형성 전까지 시장 관망";
                }

                // 8. [단일 진실 공급원(SSOT)] 손절가 및 1·2차 목표가 선행 산출 + 손익비(R/R) 정밀 보정
                // (반드시 진입 타점 판정보다 먼저 실행하여, R/R이 나빠 RiskScore가 감점된 종목에 '과매도 분할매수존'이 잘못 부여되는 역전 현상 차단)
                decimal stopBase = result.SupportPrice > 0 ? result.SupportPrice : currentPrice * 0.95m;
                result.TargetStopPrice = RoundToMarketTick(stopBase * 0.97m, market, roundDown: true); // 지지선 -3% 이탈 시 손절선

                // [닻(Anchor) 고정 원칙 & 래칫(Ratchet) 상향 락: 장중 틱/순간 펌핑 및 경계선 핑퐁 왜곡 원천 차단]
                // 익절가는 객관적인 20일 일봉 최고 매물대(ResistancePrice)에 닻을 내리고 고정합니다.
                decimal baseTarget;
                if (result.ResistancePrice > 0m)
                {
                    // 저항선 1.8% 선제 익절 안전 버퍼
                    baseTarget = result.ResistancePrice * 0.982m;
                }
                else
                {
                    baseTarget = currentPrice * 1.08m;
                }

                // [돌파 히스테리시스 필터]
                // 현재가가 저항선을 완전히 돌파 안착(저항선 +2.0% 이상)했을 때만 상향 목표 적용 (1차 목표가 도달·익절 알림 선행 상향 누락 방지)
                if (result.ResistancePrice > 0 && currentPrice >= result.ResistancePrice * 1.02m)
                {
                    baseTarget = Math.Max(baseTarget, currentPrice * 1.05m);
                }

                result.RecommendedTargetPrice = RoundToMarketTick(baseTarget, market, roundDown: true);
                // [KR/US 시장별 2차 목표가 차별화 — 18개월 백테스트 기반]
                // KR(변동성·슈팅 강함): 1차 목표가 +9% (50% 분할익절 후 추세연장)
                // US(대형주 완만 우상향): 1차 목표가 +5% (1차 확정익절 중심, 현실적 상단 목표)
                decimal secondaryMultiplier = isUs ? 1.05m : 1.09m;
                result.SecondaryTargetPrice = RoundToMarketTick(result.RecommendedTargetPrice * secondaryMultiplier, market, roundDown: true);

                decimal upside1 = currentPrice > 0 ? ((result.RecommendedTargetPrice - currentPrice) / currentPrice * 100m) : 0m;

                // [손익비(Risk-Reward Ratio) 최종 정밀 보정 인터락]
                // 목표가까지 먹을 여력(upside1) 대비 손절가까지의 위험(DownsideRiskPercent)을 비교하여 왜곡 방지
                decimal stopLossRiskPercent = currentPrice > 0 && result.TargetStopPrice > 0 && currentPrice > result.TargetStopPrice
                    ? ((currentPrice - result.TargetStopPrice) / currentPrice * 100m)
                    : result.DownsideRiskPercent;
                if (stopLossRiskPercent <= 0m) stopLossRiskPercent = 3.0m;

                decimal riskRewardRatio = stopLossRiskPercent > 0 ? (upside1 / stopLossRiskPercent) : 1.0m;

                if (riskRewardRatio < 0.8m)
                {
                    // 먹을 여력(+3.7%)보다 손절 위험(-6.0%)이 더 큰 나쁜 손익비인 경우: 손익비 점수 4점 이하로 감점
                    result.RiskScore = Math.Min(result.RiskScore, 4);
                }
                else if (riskRewardRatio < 1.2m)
                {
                    // 먹을 여력과 손절 위험이 비슷한 경우: 최대 6점 캡
                    result.RiskScore = Math.Min(result.RiskScore, 6);
                }
                else if (riskRewardRatio >= 2.0m && result.DownsideRiskPercent <= 4.0m)
                {
                    // 상승 여력이 위험의 2배 이상인 이상적 손익비: 9~10점 유지
                    result.RiskScore = Math.Max(result.RiskScore, 9);
                }

                // 9. AI 퀀트 권고 매수가 및 진입 타점 계산 (보정 완료된 최종 RiskScore 사용)
                if (result.Rsi >= 68.0m || (result.Ma20 > 0 && currentPrice > result.Ma20 * 1.12m))
                {
                    decimal pullbackPrice = result.Ma20 > 0 ? result.Ma20 : currentPrice * 0.93m;
                    // 과열 시 1차 매수가도 절대 현재가보다 높을 수 없음
                    pullbackPrice = Math.Min(pullbackPrice, currentPrice * 0.96m);
                    result.RecommendedBuyPrice = RoundToMarketTick(pullbackPrice, market, roundDown: true);
                    result.EntryTimingBadge = "추격매수 금지 (대기)";
                    result.EntryTimingGuide = $"현재가 과열권! 지금 사지 말고 20일선 눌림목({MarketFormatHelper.FormatPrice(result.RecommendedBuyPrice, market)}) 도달 시 진입 권고";
                }
                else if (result.Rsi <= 36.5m && result.Rsi > 0m && result.RiskScore >= 7)
                {
                    // 과매도 반등: 현재가가 이미 지지선 부근이거나 침체권이므로 현재가 또는 지지선 안착가를 1차 매수가로 부여 (절대 현재가 초과 금지)
                    decimal entryBase = (result.SupportPrice > 0 && result.SupportPrice <= currentPrice)
                        ? result.SupportPrice
                        : currentPrice;
                    result.RecommendedBuyPrice = RoundToMarketTick(Math.Min(entryBase, currentPrice), market, roundDown: true);
                    result.EntryTimingBadge = "과매도 분할매수존";
                    result.EntryTimingGuide = $"RSI({result.Rsi:F1}) 침체 및 지지선 안착 구간! 권고 매수가({MarketFormatHelper.FormatPrice(result.RecommendedBuyPrice, market)}) 분할 진입 유효 (방어선: {MarketFormatHelper.FormatPrice(result.TargetStopPrice, market)})";
                }
                else
                {
                    // 일반 눌림목: 20일선 및 지지선 중간선 (단, 역배열이거나 지지선 이탈 시 1차 매수가가 현재가를 넘지 못하도록 엄격히 상한선 제한)
                    decimal safeEntry = (result.Ma20 > 0 && result.SupportPrice > 0)
                        ? (result.Ma20 + result.SupportPrice) / 2m
                        : currentPrice * 0.97m;

                    // [철벽 인터락] 1차 매수가는 신규 진입/추매 시점의 '현재가'보다 비쌀 수 없음!
                    if (safeEntry > currentPrice)
                    {
                        safeEntry = currentPrice;
                    }

                    result.RecommendedBuyPrice = RoundToMarketTick(safeEntry, market, roundDown: true);
                    result.EntryTimingBadge = "눌림목 분할 진입존";
                    result.EntryTimingGuide = $"20일 지지선 부근({MarketFormatHelper.FormatPrice(result.RecommendedBuyPrice, market)}) 도달 시 분할 진입 유효 (방어선: {MarketFormatHelper.FormatPrice(result.TargetStopPrice, market)})";
                }

                // [철벽 가격 계단 인터락] 권고 매수가는 어떠한 경우에도 손절가보다 높아야 함!
                if (result.RecommendedBuyPrice <= result.TargetStopPrice)
                {
                    result.RecommendedBuyPrice = RoundToMarketTick(result.TargetStopPrice * 1.02m, market, roundDown: false);
                }

                // 10. AI 퀀트 권고 매도(익절) 배지 및 청산 시나리오 부여

                if (result.Rsi >= 68.0m)
                {
                    result.ExitTimingBadge = isUs ? "RSI 과열 수익확정 (70~100%)" : "RSI 과열 분할익절 (50% + 본절)";
                    result.ExitTimingGuide = isUs
                        ? $"14일 RSI({result.Rsi:F1}) 과열 슈팅 구간! 1차 목표가({MarketFormatHelper.FormatPrice(result.RecommendedTargetPrice, market)}) 부근에서 70~100% 보수적 수익 확정을 권고합니다."
                        : $"14일 RSI({result.Rsi:F1}) 과열 슈팅 구간! 1차 목표가({MarketFormatHelper.FormatPrice(result.RecommendedTargetPrice, market)}) 도달 시 50% 분할 익절 후 본절 스탑으로 잔여 물량(2차: {MarketFormatHelper.FormatPrice(result.SecondaryTargetPrice, market)})을 운용하세요.";
                }
                else if (currentPrice >= result.RecommendedTargetPrice * 0.98m)
                {
                    result.ExitTimingBadge = isUs ? "1차 목표가 근접 (수익확정 대기)" : "1차 목표가 근접 (50% 분할익절 대기)";
                    result.ExitTimingGuide = isUs
                        ? $"1차 목표가({MarketFormatHelper.FormatPrice(result.RecommendedTargetPrice, market)}) 도달 직전! 미국장 특성상 70~100% 보수적 수익 확정을 준비하세요. (2차 참고: {MarketFormatHelper.FormatPrice(result.SecondaryTargetPrice, market)})"
                        : $"1차 저항 목표가({MarketFormatHelper.FormatPrice(result.RecommendedTargetPrice, market)}) 도달 직전! 50% 분할 익절 후 본절 스탑 상향으로 2차 목표가({MarketFormatHelper.FormatPrice(result.SecondaryTargetPrice, market)}) 돌파를 노리세요.";
                }
                else if (result.ChartScore <= 3)
                {
                    result.ExitTimingBadge = "추세 이탈 (반등 시 비중축소)";
                    result.ExitTimingGuide = $"역배열 하향 이탈 국면! 반등 시마다 비중을 축소하고, 손절 방어선({MarketFormatHelper.FormatPrice(result.TargetStopPrice, market)}) 이탈 시 전량 손절 권고";
                }
                else
                {
                    result.ExitTimingBadge = "추세 유지 (목표가 대기)";
                    result.ExitTimingGuide = $"1차 목표가({MarketFormatHelper.FormatPrice(result.RecommendedTargetPrice, market)}, +{upside1:F1}%)까지 상승 여력 유효. 손절 방어선({MarketFormatHelper.FormatPrice(result.TargetStopPrice, market)})을 지키며 홀딩";
                }

                result.IsSuccess = true;
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "TechnicalIndicatorService.AnalyzeIndicatorsAsync");
            }

            return result;
        }

        public static async Task<List<DailyCandle>> Fetch20DailyCandlesAsync(string stockCode)
        {
            var list = new List<DailyCandle>();
            string cleanCode = (stockCode ?? string.Empty).Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(cleanCode)) return list;

            bool isOverseas = cleanCode.EndsWith(".O") || cleanCode.EndsWith(".N") || cleanCode.EndsWith(".A") ||
                              System.Text.RegularExpressions.Regex.IsMatch(cleanCode, @"^[A-Z]{1,5}$");

            string url = isOverseas
                ? (cleanCode.Contains(".") ? $"https://api.stock.naver.com/stock/{cleanCode}/price?pageSize=60&page=1" : $"https://api.stock.naver.com/stock/{cleanCode}.O/price?pageSize=60&page=1")
                : $"https://m.stock.naver.com/api/stock/{cleanCode}/price?pageSize=60&page=1";

            string json = null;
            if (isOverseas && !cleanCode.Contains("."))
            {
                // 나스닥(.O) -> NYSE/AMEX 무접미사(KO, SPY 등) -> .N -> .A 순으로 폴백 조회
                string[] candidates = new[] { $"{cleanCode}.O", cleanCode, $"{cleanCode}.N", $"{cleanCode}.A" };
                foreach (var cand in candidates)
                {
                    using (var resp = await _httpClient.GetAsync($"https://api.stock.naver.com/stock/{cand}/price?pageSize=60&page=1").ConfigureAwait(false))
                    {
                        if (resp.IsSuccessStatusCode)
                        {
                            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            if (!string.IsNullOrWhiteSpace(body) && body.Length > 10)
                            {
                                json = body;
                                break;
                            }
                        }
                    }
                }
            }
            else
            {
                using (var response = await _httpClient.GetAsync(url).ConfigureAwait(false))
                {
                    if (response.IsSuccessStatusCode)
                    {
                        json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(json)) return list;
            var token = JToken.Parse(json);

            // 네이버 응답이 JArray이거나 JObject 내 "value" 키에 배열이 들어있는 경우 둘 다 처리
            JArray arr = null;
            if (token is JArray jarr) arr = jarr;
            else if (token is JObject jobj && jobj["value"] is JArray varr) arr = varr;

            if (arr == null) return list;

            foreach (var item in arr)
            {
                try
                {
                    var candle = new DailyCandle();
                    string closeStr = item["closePrice"]?.ToString() ?? "0";
                    string openStr = item["openPrice"]?.ToString() ?? "0";
                    string highStr = item["highPrice"]?.ToString() ?? "0";
                    string lowStr = item["lowPrice"]?.ToString() ?? "0";
                    long vol = 0;
                    long.TryParse(item["accumulatedTradingVolume"]?.ToString() ?? "0", out vol);

                    candle.Close = ParseDecimal(closeStr);
                    candle.Open = ParseDecimal(openStr);
                    candle.High = ParseDecimal(highStr);
                    candle.Low = ParseDecimal(lowStr);
                    candle.Volume = vol;

                    string dateStr = item["localTradedAt"]?.ToString();
                    if (DateTime.TryParse(dateStr, out DateTime dt)) candle.Date = dt;

                    if (candle.Close > 0)
                    {
                        list.Add(candle);
                    }
                }
                catch { }
            }

            return list;
        }

        private static decimal ParseDecimal(string val)
        {
            if (string.IsNullOrWhiteSpace(val)) return 0m;
            string clean = val.Replace(",", "").Trim();
            if (decimal.TryParse(clean, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal res))
            {
                return res;
            }
            return 0m;
        }

        public static decimal RoundToMarketTick(decimal price, MarketRegion market, bool roundDown = true)
        {
            if (market == MarketRegion.US)
            {
                return MarketFormatHelper.RoundUsTick(price, roundDown);
            }
            return RoundToKrxTick(price, roundDown);
        }

        /// <summary>
        /// KRX 한국거래소 표준 호가 단위(Tick Size) 정돈 헬퍼
        /// (실제 MTS/HTS 호가창에서 지정가 주문이 100% 체결될 수 있도록 실제 호가로 정돈)
        /// </summary>
        public static decimal RoundToKrxTick(decimal price, bool roundDown = true)
        {
            if (price <= 0) return 0m;

            decimal tick;
            if (price < 2000m) tick = 1m;
            else if (price < 5000m) tick = 5m;
            else if (price < 20000m) tick = 10m;
            else if (price < 50000m) tick = 50m;
            else if (price < 200000m) tick = 100m;
            else if (price < 500000m) tick = 500m;
            else tick = 1000m;

            if (roundDown)
                return Math.Floor(price / tick) * tick;
            else
                return Math.Ceiling(price / tick) * tick;
        }

        /// <summary>
        /// [Muse CM-1] 성적표 관측 로깅 전용 보조 지표 산출 (추가 HTTP 0건 · 점수/판정 불변):
        /// 1) 연환산 변동성(%): 최근 최대 20거래일 일간 종가 수익률의 표본 표준편차(분모 n-1, n≥10) × √252 × 100
        /// 2) 볼린저 %B (20일·2σ): (현재가 - Lower) / (Upper - Lower) (모표준편차 σ=0 또는 20봉 미만 시 null)
        /// 3) 5일 등락률(%): 5거래일 전 종가 대비 최신 종가 등락률 (6봉 미만 시 null)
        /// </summary>
        public static (decimal? AnnualizedVolatilityPercent, decimal? BollingerPercentB, decimal? Return5DayPercent)
            ComputeObservationMetrics(IList<DailyCandle> sortedAsc, decimal currentPrice)
        {
            decimal? annVolPct = null;
            decimal? bbPctB = null;
            decimal? ret5dPct = null;

            if (sortedAsc == null || sortedAsc.Count == 0)
            {
                return (null, null, null);
            }

            // 유효 종가만 오름차순 추출
            var closes = new List<decimal>(sortedAsc.Count);
            for (int i = 0; i < sortedAsc.Count; i++)
            {
                if (sortedAsc[i] != null && sortedAsc[i].Close > 0m)
                {
                    closes.Add(sortedAsc[i].Close);
                }
            }

            // 1) 5거래일 등락률 (최소 6개 종가 필요: t-5 대비 t)
            if (closes.Count >= 6)
            {
                decimal base5 = closes[closes.Count - 6];
                decimal latest = closes[closes.Count - 1];
                if (base5 > 0m)
                {
                    ret5dPct = Math.Round((latest - base5) / base5 * 100m, 2);
                }
            }

            // 2) 연환산 변동성 (최근 최대 20개 일간 수익률, 최소 10개 이상)
            if (closes.Count >= 11)
            {
                int returnCount = Math.Min(20, closes.Count - 1);
                int startIdx = closes.Count - returnCount;
                var rets = new double[returnCount];
                double sum = 0.0;
                for (int i = 0; i < returnCount; i++)
                {
                    double prev = (double)closes[startIdx + i - 1];
                    double cur = (double)closes[startIdx + i];
                    double r = (cur - prev) / prev;
                    rets[i] = r;
                    sum += r;
                }
                double mean = sum / returnCount;
                double sqSum = 0.0;
                for (int i = 0; i < returnCount; i++)
                {
                    double d = rets[i] - mean;
                    sqSum += d * d;
                }
                double sampleStd = Math.Sqrt(sqSum / (returnCount - 1));
                double annVol = sampleStd * Math.Sqrt(252.0) * 100.0;
                if (!double.IsNaN(annVol) && !double.IsInfinity(annVol))
                {
                    annVolPct = Math.Round((decimal)annVol, 2);
                }
            }

            // 3) 볼린저 %B (최근 20일 종가, 2σ)
            if (closes.Count >= 20)
            {
                int start20 = closes.Count - 20;
                double sum20 = 0.0;
                for (int i = start20; i < closes.Count; i++) sum20 += (double)closes[i];
                double sma20 = sum20 / 20.0;

                double sq20 = 0.0;
                for (int i = start20; i < closes.Count; i++)
                {
                    double d = (double)closes[i] - sma20;
                    sq20 += d * d;
                }
                double sigma20 = Math.Sqrt(sq20 / 20.0);
                if (sigma20 > 0.0)
                {
                    double upper = sma20 + 2.0 * sigma20;
                    double lower = sma20 - 2.0 * sigma20;
                    double px = currentPrice > 0m ? (double)currentPrice : (double)closes[closes.Count - 1];
                    double pctB = (px - lower) / (upper - lower);
                    if (!double.IsNaN(pctB) && !double.IsInfinity(pctB))
                    {
                        bbPctB = Math.Round((decimal)pctB, 3);
                    }
                }
            }

            return (annVolPct, bbPctB, ret5dPct);
        }
    }
}

