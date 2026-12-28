using System;
using System.Drawing;

namespace GateHelper.StockAdvisor.Models
{
    /// <summary>
    /// 최종 투자 행동 판정 상세 모델
    /// </summary>
    public class StockVerdictInfo
    {
        public ActionVerdictType Type { get; set; } = ActionVerdictType.HoldOrWatch;
        public string BadgeText { get; set; } = "관망";
        public string TitleText { get; set; } = "[ AI 참모 최종 결론 : 관망 및 지지선 확인 대기 ]";
        public string GuideText { get; set; } = "추세 방향성 탐색 중. 20일 지지선 안착 확인 전까지 진입 보류";
        public string BuyPriceText { get; set; } = "• 매수가: [관망 대기] (1차 -원 | 2차 -원)";
        public Color BackColor { get; set; } = Color.FromArgb(36, 32, 20);
        public Color ForeColor { get; set; } = Color.FromArgb(255, 220, 90);
        public Color BorderColor { get; set; } = Color.FromArgb(160, 130, 40);
        public Color ListBadgeColor { get; set; } = Color.FromArgb(240, 200, 80);
        public bool CanBuy { get; set; } = false;
        public bool IsEmergency { get; set; } = false;
        public string EmergencyReason { get; set; } = string.Empty;
        /// <summary>
        /// 비매수(CanBuy=false) 시 구조화된 탈락·차단 분류 ("guard_blocked" / "near_miss" / "held_skip" / "")
        /// </summary>
        public string RejectionCategory { get; set; } = string.Empty;
    }

    /// <summary>
    /// 객관적 정량 지표와 AI 진단을 종합하여 단 1초 만에 명쾌한 결론을 내려주는 헬퍼
    /// </summary>
    public static class StockVerdictHelper
    {
        /// <summary>
        /// 실시간 시장 체온계 연동 값 (MarketThermometerService 기준: 34.5℃ 미만 [공포] 시 방어 모드 자동 가동)
        /// </summary>
        public static decimal CurrentMarketTemperature { get; set; } = 36.5m;

        private static bool _hasValidMarketTemperature = false;

        /// <summary>
        /// 시장 체온 데이터 최대 유효 기간 (기본 30분 — 갱신이 멈추면 오래된 값으로 정상 시장을 가정하지 않고 자동 보수 모드 전환)
        /// </summary>
        public static TimeSpan MarketTemperatureMaxAge { get; set; } = TimeSpan.FromMinutes(30);

        /// <summary>
        /// 마지막 시장 체온 정상 수신 시각 (UTC)
        /// </summary>
        public static DateTime LastMarketTemperatureUpdatedUtc { get; private set; } = DateTime.MinValue;

        /// <summary>
        /// 단위 테스트용 UTC 시각 공급자 (운영 기본값: DateTime.UtcNow)
        /// </summary>
        public static Func<DateTime> UtcNowProvider { get; set; } = () => DateTime.UtcNow;

        /// <summary>
        /// 시장 체온 데이터가 실제 정상 조회되었고 유효 기간(30분) 이내인지 여부
        /// (조회 실패·미수신·만료 시 이전·초기값 36.5℃를 정상 시장으로 간주하지 않음)
        /// </summary>
        public static bool IsMarketTemperatureValid
        {
            get
            {
                if (!_hasValidMarketTemperature || LastMarketTemperatureUpdatedUtc == DateTime.MinValue) return false;
                DateTime nowUtc = UtcNowProvider != null ? UtcNowProvider() : DateTime.UtcNow;
                return (nowUtc - LastMarketTemperatureUpdatedUtc) <= MarketTemperatureMaxAge;
            }
            set
            {
                _hasValidMarketTemperature = value;
                if (value)
                {
                    LastMarketTemperatureUpdatedUtc = UtcNowProvider != null ? UtcNowProvider() : DateTime.UtcNow;
                }
                else
                {
                    LastMarketTemperatureUpdatedUtc = DateTime.MinValue;
                }
            }
        }

        /// <summary>
        /// 마지막 시장 체온과 함께 수신된 기준 지수 가격(KR: KOSPI, US: S&P500 .INX) — 추천 성적표 초과수익 계산용
        /// </summary>
        public static decimal CurrentBenchmarkPrice { get; set; } = 0m;
        public static string CurrentBenchmarkSymbol { get; set; } = "KOSPI";
        public static decimal? CurrentBenchmark20DayReturnPercent { get; set; } = null;

        /// <summary>
        /// 시장 체온 조회 결과를 반영합니다. 실패 시 이전 정상값을 유지하지 않고 보수(매수 보류) 상태로 전환합니다.
        /// updatedAtUtc를 전달하면 캐시된 결과를 재적용하더라도 실제 수신 시각 기준으로 30분 TTL이 정확히 만료됩니다.
        /// </summary>
        public static void ApplyMarketTemperatureResult(bool isSuccess, decimal temperature)
        {
            ApplyMarketTemperatureResult(isSuccess, temperature, null, 0m, null, null);
        }

        public static void ApplyMarketTemperatureResult(
            bool isSuccess,
            decimal temperature,
            DateTime? updatedAtUtc,
            decimal benchmarkPrice = 0m,
            string benchmarkSymbol = null,
            decimal? benchmark20DayReturnPercent = null)
        {
            if (isSuccess && temperature > 0m)
            {
                CurrentMarketTemperature = temperature;
                _hasValidMarketTemperature = true;
                if (updatedAtUtc.HasValue && updatedAtUtc.Value != DateTime.MinValue)
                {
                    LastMarketTemperatureUpdatedUtc = updatedAtUtc.Value.Kind == DateTimeKind.Utc
                        ? updatedAtUtc.Value
                        : updatedAtUtc.Value.ToUniversalTime();
                }
                else
                {
                    LastMarketTemperatureUpdatedUtc = UtcNowProvider != null ? UtcNowProvider() : DateTime.UtcNow;
                }

                if (benchmarkPrice > 0m)
                {
                    CurrentBenchmarkPrice = benchmarkPrice;
                    CurrentBenchmark20DayReturnPercent = benchmark20DayReturnPercent;
                    if (!string.IsNullOrWhiteSpace(benchmarkSymbol))
                    {
                        CurrentBenchmarkSymbol = benchmarkSymbol;
                    }
                }
            }
            else
            {
                _hasValidMarketTemperature = false;
                LastMarketTemperatureUpdatedUtc = DateTime.MinValue;
            }
        }

        public static bool IsFearDefenseMode => IsMarketTemperatureValid && CurrentMarketTemperature > 0m && CurrentMarketTemperature < 34.5m;

        private static readonly TimeZoneInfo KstTimeZone = ResolveKstTimeZone();
        private static readonly TimeZoneInfo UsEasternTimeZone = ResolveUsEasternTimeZone();

        private static TimeZoneInfo ResolveKstTimeZone()
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById("Korea Standard Time"); }
            catch { return TimeZoneInfo.CreateCustomTimeZone("KST", TimeSpan.FromHours(9), "Korea Standard Time", "Korea Standard Time"); }
        }

        private static TimeZoneInfo ResolveUsEasternTimeZone()
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
            catch { return TimeZoneInfo.CreateCustomTimeZone("EST", TimeSpan.FromHours(-5), "Eastern Standard Time", "Eastern Standard Time"); }
        }

        /// <summary>
        /// 사용자 PC의 윈도우 로컬 시간대와 무관하게 항상 대한민국 표준시(KST, UTC+9)를 반환합니다.
        /// </summary>
        public static DateTime KstNow => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, KstTimeZone);

        /// <summary>
        /// 미국 동부 표준시(ET, 서머타임 자동 반영)를 반환합니다.
        /// </summary>
        public static DateTime UsNow => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, UsEasternTimeZone);

        /// <summary>
        /// 임의의 DateTimeOffset을 시장별 거래일 날짜 문자열(yyyy-MM-dd)로 변환합니다. (KR: KST, US: ET)
        /// </summary>
        public static string ToMarketDateString(DateTimeOffset dto, MarketRegion market)
        {
            return ToMarketDate(dto, market).ToString("yyyy-MM-dd");
        }

        /// <summary>
        /// [Muse CG-1] 임의의 DateTimeOffset을 시장별 거래일 DateTime(날짜)으로 변환합니다. (KR: KST, US: ET)
        /// </summary>
        public static DateTime ToMarketDate(DateTimeOffset dto, MarketRegion market)
        {
            var tz = market == MarketRegion.US ? UsEasternTimeZone : KstTimeZone;
            return TimeZoneInfo.ConvertTime(dto, tz).Date;
        }

        // 미국 NYSE/NASDAQ 주요 공식 휴장일 목록 (2025~2028, ET 날짜 기준 — 매년 연말 갱신)
        private static readonly System.Collections.Generic.HashSet<string> UsMarketHolidays = new System.Collections.Generic.HashSet<string>
        {
            // 2025
            "2025-01-01", "2025-01-20", "2025-02-17", "2025-04-18", "2025-05-26",
            "2025-06-19", "2025-07-04", "2025-09-01", "2025-11-27", "2025-12-25",
            // 2026
            "2026-01-01", "2026-01-19", "2026-02-16", "2026-04-03", "2026-05-25",
            "2026-06-19", "2026-07-03", "2026-09-07", "2026-11-26", "2026-12-25",
            // 2027 (12/31은 2028-01-01 토요일 대체 휴장)
            "2027-01-01", "2027-01-18", "2027-02-15", "2027-03-26", "2027-05-31",
            "2027-06-18", "2027-07-05", "2027-09-06", "2027-11-25", "2027-12-24", "2027-12-31",
            // 2028
            "2028-01-17", "2028-02-21", "2028-04-14", "2028-05-29", "2028-06-19",
            "2028-07-04", "2028-09-04", "2028-11-23", "2028-12-25"
        };

        /// <summary>
        /// [Muse CG-9] 미국 NYSE/NASDAQ 공식 휴장일 여부 (ET 날짜 기준)
        /// </summary>
        public static bool IsUsMarketHoliday(DateTime etDate)
        {
            return UsMarketHolidays.Contains(etDate.ToString("yyyy-MM-dd"));
        }

        /// <summary>
        /// [Muse CG-1] 평가 기준 시각에서 정규장 종가가 확정된 마지막 시장 거래일을 반환합니다.
        /// (정규장 마감 전에는 당일 장중 미확정 캔들을 제외하기 위해 전일 날짜 반환 — KR 15:30 KST / US 16:00 ET)
        /// </summary>
        public static DateTime GetLastClosedMarketDate(DateTimeOffset evalNow, MarketRegion market)
        {
            var tz = market == MarketRegion.US ? UsEasternTimeZone : KstTimeZone;
            DateTime mktLocal = TimeZoneInfo.ConvertTime(evalNow, tz).DateTime;
            TimeSpan closeTime = market == MarketRegion.US
                ? TimeSpan.FromHours(16)
                : TimeSpan.FromMinutes(15 * 60 + 30);

            if (mktLocal.DayOfWeek == DayOfWeek.Saturday || mktLocal.DayOfWeek == DayOfWeek.Sunday)
            {
                return mktLocal.Date;
            }
            if (market == MarketRegion.KR && IsKrxHoliday(mktLocal))
            {
                return mktLocal.Date;
            }
            if (market == MarketRegion.US && IsUsMarketHoliday(mktLocal))
            {
                return mktLocal.Date;
            }
            return mktLocal.TimeOfDay >= closeTime ? mktLocal.Date : mktLocal.Date.AddDays(-1);
        }

        // KRX 음력·대체공휴일 목록 (2025~2028) — 고정 공휴일(1/1, 3/1, 5/1, 5/5, 6/6, 8/15, 10/3, 10/9, 12/25, 12/31)은 자동 판별
        private static readonly System.Collections.Generic.HashSet<string> KrxVariableHolidays = new System.Collections.Generic.HashSet<string>
        {
            // 2025
            "2025-01-27", "2025-01-28", "2025-01-29", "2025-01-30", "2025-03-03", "2025-05-06", "2025-06-03",
            "2025-10-06", "2025-10-07", "2025-10-08",
            // 2026
            "2026-02-16", "2026-02-17", "2026-02-18", "2026-03-02", "2026-05-25", "2026-06-03",
            "2026-08-17", "2026-09-24", "2026-09-25", "2026-10-05",
            // 2027
            "2027-02-08", "2027-02-09", "2027-05-13", "2027-08-16", "2027-09-14", "2027-09-15", "2027-09-16",
            "2027-10-04", "2027-10-11", "2027-12-27",
            // 2028
            "2028-01-26", "2028-01-27", "2028-01-28", "2028-05-02", "2028-10-02", "2028-10-04"
        };

        /// <summary>
        /// KRX 공식 휴장일(법정 공휴일·근로자의날·연말 휴장일) 여부 (KST 날짜 기준)
        /// </summary>
        public static bool IsKrxHoliday(DateTime kstDate)
        {
            int m = kstDate.Month;
            int d = kstDate.Day;
            if ((m == 1 && d == 1) || (m == 3 && d == 1) || (m == 5 && d == 1) || (m == 5 && d == 5) ||
                (m == 6 && d == 6) || (m == 8 && d == 15) || (m == 10 && d == 3) || (m == 10 && d == 9) ||
                (m == 12 && d == 25) || (m == 12 && d == 31))
            {
                return true;
            }
            return KrxVariableHolidays.Contains(kstDate.ToString("yyyy-MM-dd"));
        }

        /// <summary>
        /// KRX 정규장 개장 시간 여부 (한국 표준시 평일 09:00 ~ 15:30, 법정 공휴일·휴장일 제외).
        /// </summary>
        public static bool IsKrxRegularMarketHours()
        {
            DateTime kst = KstNow;
            if (kst.DayOfWeek == DayOfWeek.Saturday || kst.DayOfWeek == DayOfWeek.Sunday) return false;
            if (IsKrxHoliday(kst)) return false;
            var t = kst.TimeOfDay;
            return t >= TimeSpan.FromHours(9) && t <= TimeSpan.FromMinutes(15 * 60 + 30);
        }

        /// <summary>
        /// 미국 정규장 개장 시간 여부 (미국 동부시간 평일 09:30 ~ 16:00, 서머타임 및 공식 휴장일 자동 반영).
        /// </summary>
        public static bool IsUsRegularMarketHours()
        {
            DateTime et = UsNow;
            if (et.DayOfWeek == DayOfWeek.Saturday || et.DayOfWeek == DayOfWeek.Sunday) return false;
            if (IsUsMarketHoliday(et)) return false;
            var t = et.TimeOfDay;
            return t >= TimeSpan.FromMinutes(9 * 60 + 30) && t <= TimeSpan.FromHours(16);
        }

        public static bool IsRegularMarketHours(MarketRegion market)
        {
            return market == MarketRegion.US ? IsUsRegularMarketHours() : IsKrxRegularMarketHours();
        }

        /// <summary>
        /// 당일 급락 판정 단일 기준 (급락 탭 · 급락주의 뱃지 · ⚠️ 위급 강조 100% 통일)
        /// </summary>
        public const decimal PlungeThresholdPercent = -4.0m;

        /// <summary>
        /// 스팩(SPAC · 기업인수목적회사) 여부 판별
        /// </summary>
        public static bool IsSpacStock(string stockName)
        {
            if (string.IsNullOrWhiteSpace(stockName)) return false;
            return stockName.Contains("스팩") || stockName.ToUpperInvariant().Contains("SPAC");
        }

        /// <summary>
        /// 국내 우선주 여부 판별 (KRX 6자리 코드 끝자리 '0' 제외 + 종목명 끝 '우/우B/우C/우(전환)')
        /// </summary>
        public static bool IsPreferredStock(string stockCode, string stockName)
        {
            if (string.IsNullOrWhiteSpace(stockCode) || string.IsNullOrWhiteSpace(stockName)) return false;
            string code = stockCode.Trim();
            string name = stockName.Trim();
            if (code.Length != 6 || code[5] == '0') return false;

            return name.EndsWith("우", StringComparison.Ordinal) ||
                   name.EndsWith("우B", StringComparison.OrdinalIgnoreCase) ||
                   name.EndsWith("우C", StringComparison.OrdinalIgnoreCase) ||
                   name.EndsWith("우(전환)", StringComparison.Ordinal);
        }

        /// <summary>
        /// 일반 스윙 매매 대상에서 자동 제외할 특수 종목(스팩·우선주) 여부
        /// </summary>
        public static bool IsExcludedSpecialStock(string stockCode, string stockName)
        {
            return IsSpacStock(stockName) || IsPreferredStock(stockCode, stockName);
        }

        public static StockVerdictInfo Evaluate(StockHoldingItem item)
        {
            if (item == null)
            {
                return new StockVerdictInfo
                {
                    Type = ActionVerdictType.HoldOrWatch,
                    BadgeText = "선택대기",
                    TitleText = "[ AI 참모 최종 결론 : 좌측 종목을 선택하세요 ]",
                    GuideText = "종목을 선택하시면 단일화된 최종 행동 결론이 표시됩니다.",
                    BuyPriceText = "• 매수가: - 원",
                    BackColor = Color.FromArgb(24, 28, 38),
                    ForeColor = Color.FromArgb(170, 185, 205),
                    BorderColor = Color.FromArgb(48, 56, 74),
                    ListBadgeColor = Color.FromArgb(140, 155, 175),
                    CanBuy = false
                };
            }

            var info = new StockVerdictInfo();
            MarketRegion market = MarketFormatHelper.DetectMarket(item.StockCode);

            // 1. 위급 종목 판단 (당일 -4.0% 이하 급락 또는 손절가 이탈 — 장기/ETF 적립 모드는 단기 손절 위급 제외)
            decimal stopPrice = item.TargetStopPrice > 0 ? item.TargetStopPrice : (item.SupportPrice > 0 ? item.SupportPrice * 0.97m : item.CurrentPrice * 0.93m);
            if (!item.IsLongTermEtf)
            {
                if (item.ChangeRate <= PlungeThresholdPercent)
                {
                    info.IsEmergency = true;
                    info.EmergencyReason = $"당일 급락({item.ChangeRate:+0.00;-0.00}%)";
                }
                else if (stopPrice > 0 && item.CurrentPrice > 0 && item.CurrentPrice <= stopPrice)
                {
                    info.IsEmergency = true;
                    info.EmergencyReason = $"손절가({MarketFormatHelper.FormatPrice(stopPrice, market)}) 터치/이탈";
                }
            }

            // 단일 권고 매수가 기초 문자열 구성 (3단 구조 심플화: 불필요한 상시 2차 매수가 제거)
            string buy1Str = item.RecommendedBuyPrice > 0 ? MarketFormatHelper.FormatPrice(item.RecommendedBuyPrice, market) : (item.CurrentPrice > 0 ? MarketFormatHelper.FormatPrice(item.CurrentPrice, market) : "-");

            // [장기 지수/배당 ETF 전용 적립 모드] 단기 20일선 칼손절 대신 하락 구간 분할 적립 전략 안내
            if (item.IsLongTermEtf)
            {
                info.RejectionCategory = "excluded";
                bool isEtfPlunge = item.ChangeRate <= PlungeThresholdPercent;
                bool isEtfOversold = (item.Rsi > 0m && item.Rsi <= 40.0m) || (stopPrice > 0 && item.CurrentPrice > 0 && item.CurrentPrice <= stopPrice);
                if (isEtfPlunge)
                {
                    info.Type = ActionVerdictType.SharpDropAlert;
                    info.BadgeText = "ETF급락";
                    info.TitleText = "[ 장기/ETF 모드 : 당일 -4% 이상 급락 — 분할 적립 기회 관찰 ]";
                    info.GuideText = $"장기 지수/배당 ETF가 당일 {item.ChangeRate:+0.00;-0.00}% 급락했습니다. 단기 칼손절 대신 장 마감/지지 확인 후 여유 현금으로 분할 적립을 검토하세요.";
                    info.BuyPriceText = $"• 적립가: {buy1Str} 부근 분할 적립 (급락 구간 · 칼손절 제외)";
                    info.BackColor = Color.FromArgb(46, 26, 16);
                    info.ForeColor = Color.FromArgb(255, 175, 75);
                    info.BorderColor = Color.FromArgb(220, 120, 30);
                    info.ListBadgeColor = Color.FromArgb(255, 160, 60);
                    info.CanBuy = false;
                }
                else if (item.Rsi >= 72.0m)
                {
                    info.Type = ActionVerdictType.TakeProfit;
                    info.BadgeText = "ETF과열";
                    info.TitleText = "[ 장기/ETF 모드 : 단기 과열 / 적립 속도 조절 권고 ]";
                    info.GuideText = $"장기 ETF 단기 과열(RSI {item.Rsi:F1}). 추격 적립을 잠시 멈추고 눌림목 조정 시 적립 재개 권장";
                    info.BuyPriceText = $"• 적립가: [추격 보류] (눌림목 대기선: {buy1Str})";
                    info.BackColor = Color.FromArgb(16, 32, 54);
                    info.ForeColor = Color.FromArgb(100, 215, 255);
                    info.BorderColor = Color.FromArgb(50, 130, 210);
                    info.ListBadgeColor = Color.FromArgb(70, 190, 255);
                    info.CanBuy = false;
                }
                else if (isEtfOversold)
                {
                    info.Type = ActionVerdictType.OversoldBounce;
                    info.BadgeText = "ETF적립";
                    info.TitleText = "[ 장기/ETF 모드 : 하락 구간 분할 적립 기회 (칼손절 제외) ]";
                    info.GuideText = $"장기 지수/배당 ETF 침체 구간(RSI {item.Rsi:F1}). 단기 손절 대신 여유 현금으로 소액 분할 적립을 권장합니다.";
                    info.BuyPriceText = $"• 적립가: {buy1Str} 부근 분할 적립 (장기 ETF 모드 · 손절 경보 제외)";
                    info.BackColor = Color.FromArgb(16, 44, 38);
                    info.ForeColor = Color.FromArgb(80, 240, 200);
                    info.BorderColor = Color.FromArgb(36, 160, 135);
                    info.ListBadgeColor = Color.FromArgb(0, 225, 185);
                    info.CanBuy = false;
                }
                else
                {
                    info.Type = ActionVerdictType.HoldOrWatch;
                    info.BadgeText = "ETF보유";
                    info.TitleText = "[ 장기/ETF 모드 : 장기 보유 및 정기 적립 유지 (칼손절 제외) ]";
                    info.GuideText = "장기 지수/배당 ETF 모드 적용 중. 단기 등락에 의한 칼손절을 비활성화하고 장기 우상향 보유를 유지합니다.";
                    info.BuyPriceText = $"• 적립 참고가: {buy1Str} (조정 시 분할 적립)";
                    info.BackColor = Color.FromArgb(24, 34, 48);
                    info.ForeColor = Color.FromArgb(150, 210, 255);
                    info.BorderColor = Color.FromArgb(65, 110, 165);
                    info.ListBadgeColor = Color.FromArgb(120, 190, 255);
                    info.CanBuy = false;
                }
                return info;
            }

            // [추매 이벤트 조건] 보유 중이고 현재가가 지지선에서 하락을 멈추고 지지 반등(수급 양호, 지뢰 없음, 당일 양봉/보합)할 때만 2차 추매 정보 활성화
            bool isSecondaryBuyTriggered = item.Quantity > 0 && !item.HasCriticalLandmine && item.ChangeRate >= -0.5m &&
                                           item.CurrentPrice <= item.BuyPrice * 0.96m && item.CurrentPrice > stopPrice;
            string secBuyAppend = isSecondaryBuyTriggered ? $"   [★지지선 반등 확인! 2차추매 가능: {MarketFormatHelper.FormatPrice(item.CurrentPrice, market)}]" : "";

            // 2. 판정 로직 분기
            // [급락 경보 인터락] 당일 -4.0% 이하 급락 중인 종목은 지지선 붕괴 위험이 크므로 매수 배제 및 급락주의 경보
            bool isSharpDrop = item.ChangeRate <= PlungeThresholdPercent;
            bool isHeld = item.Quantity > 0;
            bool isStopBreached = isHeld && stopPrice > 0 && item.CurrentPrice > 0 && item.CurrentPrice <= stopPrice;

            // [스팩(SPAC) · 우선주 자동 매수 제외 인터락] 미보유 스팩·우선주는 정량 착시 매수추천 원천 차단
            if (!isHeld && IsExcludedSpecialStock(item.StockCode, item.StockName))
            {
                info.RejectionCategory = "excluded";
                bool isSpac = IsSpacStock(item.StockName);
                string kindName = isSpac ? "스팩(SPAC)" : "우선주";
                info.Type = ActionVerdictType.AvoidOrReduce;
                info.BadgeText = "매수금지";
                info.TitleText = $"[ AI 참모 최종 결론 : {kindName} 신규 매수 제외 ]";
                info.GuideText = isSpac
                    ? "스팩(SPAC)은 실제 사업이 없는 합병 목적 페이퍼컴퍼니입니다. 정량 착시 진입을 방지하기 위해 매수추천에서 자동 제외됩니다."
                    : "우선주는 보통주 대비 거래량이 적고 호가가 얇아 급등락·슬리피지 위험이 큽니다. 일반 보통주 중심 매매를 위해 자동 제외됩니다.";
                info.BuyPriceText = $"• 매수가: [매수 제외] ({kindName} 자동 차단 — 일괄관리 '매수금지 제외'로 정리 가능)";
                info.BackColor = Color.FromArgb(48, 18, 26);
                info.ForeColor = Color.FromArgb(255, 110, 125);
                info.BorderColor = Color.FromArgb(220, 60, 80);
                info.ListBadgeColor = Color.FromArgb(255, 95, 110);
                info.CanBuy = false;
                return info;
            }

            // 과매도 반등: RSI 36.5 이하 침체권 + 손익비/안전 우수(RiskScore >= 7) + 악재/지뢰 없음 + 단기 급락(-4% 초과) 아님
            bool isOversold = item.Rsi <= 36.5m && item.Rsi > 0m && item.RiskScore >= 7 && !item.HasCriticalLandmine && !isSharpDrop;

            // [매수 승인 판정 우선 계산] 종합 6점 이상(B등급 이상)에 지뢰가 없고 급락이 아닐 때
            // (과매도 반등 요건 충족 시 역배열로 인한 차트 5점 캡 예외 인정하여 레이더와 100% 일치)
            bool isBuy = (item.Grade == PositionGrade.A || item.FinalScore >= 7 ||
                         (item.FinalScore >= 6 && ((item.ChartScore >= 6 && item.SupplyFinanceScore >= 5) || isOversold)))
                         && item.Grade != PositionGrade.C && item.Grade != PositionGrade.F
                         && !item.HasCriticalLandmine && !isSharpDrop;

            // [회피/비중축소 인터락 — 100% 실시간 정량 팩트 기준 독립]
            // 종합 3점 이하(위험 구간), 치명적 지뢰 발생, 또는 보유 종목 손절 방어선 실제 이탈 시에만 매수금지/비중축소 발령
            // (4~5점은 '관망' 완충 구간으로 두어 6점↔4점 경계선에서 매수추천↔매수금지 극단적 핑퐁 방지)
            bool isAvoid = (item.Grade == PositionGrade.F || item.FinalScore <= 3 || item.HasCriticalLandmine || isStopBreached);

            // 보유 종목 손절가 이탈 또는 치명적 지뢰는 당일 급락(-4%)보다 최우선으로 비중축소/매수금지 경보 발령
            bool isHardAvoid = item.HasCriticalLandmine || isStopBreached;

            bool isOverheat = item.Rsi >= 68.0m || (item.TimingBadge != null && item.TimingBadge.Contains("과열"));
            decimal targetPriceForVerdict = item.RecommendedTargetPrice > 0 ? item.RecommendedTargetPrice : item.ResistancePrice;
            bool isTargetReached = isHeld && targetPriceForVerdict > 0m && item.CurrentPrice >= targetPriceForVerdict && item.ProfitRate > 0m;

            if (isSharpDrop && !isHardAvoid)
            {
                // [Muse T] 급락 분기가 회피 분기보다 먼저 실행되므로, 지뢰/손절이탈이 없더라도 F등급·3점 이하(isAvoid)는 "avoid"로 일관 분류
                if (isAvoid)
                {
                    info.RejectionCategory = "avoid";
                }
                else
                {
                    bool wouldPassBaseScore = (item.Grade == PositionGrade.A || item.FinalScore >= 7 ||
                                               (item.FinalScore >= 6 && ((item.ChartScore >= 6 && item.SupplyFinanceScore >= 5) ||
                                                (item.Rsi <= 36.5m && item.Rsi > 0m && item.RiskScore >= 7))))
                                              && item.Grade != PositionGrade.C && item.Grade != PositionGrade.F
                                              && !item.HasCriticalLandmine;
                    info.RejectionCategory = wouldPassBaseScore ? "guard_blocked" : "near_miss";
                }
                info.Type = ActionVerdictType.SharpDropAlert;
                if (isHeld)
                {
                    info.BadgeText = "급락주의";
                    info.TitleText = "[ AI 참모 최종 결론 : 당일 급락 발생! 성급한 물타기 금지 ]";
                    info.GuideText = $"당일 등락률({item.ChangeRate:+0.00;-0.00}%) 급락 발생. 하방 지지선 안착 확인 전까지 추가 매수 보류 및 관망 권고";
                    info.BuyPriceText = $"• 매수가: [진입 보류] (당일 급락 {item.ChangeRate:+0.00;-0.00}%로 섣부른 물타기 금지)";
                }
                else
                {
                    info.BadgeText = "급락주의";
                    info.TitleText = "[ AI 참모 최종 결론 : 당일 급락! 떨어지는 칼날 진입 금지 ]";
                    info.GuideText = $"당일 {item.ChangeRate:+0.00;-0.00}% 급락 중. 바닥 지지 확인 전까지 섣부른 역발상 매수를 엄격히 금지합니다.";
                    info.BuyPriceText = $"• 매수가: [진입 보류] (당일 -4% 초과 급락으로 하방 지지선 확인 전 진입 불가)";
                }
                info.BackColor = Color.FromArgb(46, 26, 16);
                info.ForeColor = Color.FromArgb(255, 175, 75);
                info.BorderColor = Color.FromArgb(220, 120, 30);
                info.ListBadgeColor = Color.FromArgb(255, 160, 60);
                info.CanBuy = false;
            }
            else if (isAvoid)
            {
                info.RejectionCategory = "avoid";
                info.Type = ActionVerdictType.AvoidOrReduce;
                if (isHeld)
                {
                    info.BadgeText = "비중축소";
                    info.TitleText = "[ AI 참모 최종 결론 : 반등 시 비중 축소 / 손절 권고 ]";
                    if (item.LastDiagnosis?.PolicyImpact < 0)
                    {
                        info.GuideText = $"정책/규제 악재({item.LastDiagnosis.PolicyImpact}점) 및 역배열 지속. 추가 손실 방지를 위해 반등 시 비중 40~50% 축소 권고";
                    }
                    else if (item.HasCriticalLandmine)
                    {
                        info.GuideText = "재무/공시 지뢰(적자/CB 등) 탐지! 손실 고착화 방지를 위해 조속한 비중 축소 및 리스크 정리 권고";
                    }
                    else if (isStopBreached)
                    {
                        if (IsFearDefenseMode)
                        {
                            info.GuideText = $"⚠️ 공포장(체온 {CurrentMarketTemperature:F1}℃) 방어선({MarketFormatHelper.FormatPrice(stopPrice, market)}) 이탈! 장중 투매 털림 방지를 위해 [1차 50% 선제 축소 + 종가 확인 후 잔량 청산] 2단계 분할 손절 권고";
                        }
                        else
                        {
                            info.GuideText = $"현재가가 손절 방어선({MarketFormatHelper.FormatPrice(stopPrice, market)})을 이탈했습니다! 추가 하락 방지를 위해 원칙에 따른 비중 축소/손절 권고";
                        }
                    }
                    else
                    {
                        info.GuideText = "하락 추세 지속. 추가 하락에 대비하여 기술적 반등 구간에서 단계적 비중 축소 권고";
                    }
                    info.BuyPriceText = $"• 매수가: [매수 불가] (종합 {item.Grade}등급으로 추가 매수 절대 금지)";
                }
                else
                {
                    info.BadgeText = "매수금지";
                    info.TitleText = "[ AI 참모 최종 결론 : 신규 매수 금지 (리스크 경보) ]";
                    if (item.LastDiagnosis?.PolicyImpact < 0)
                    {
                        info.GuideText = $"정책/규제 악재({item.LastDiagnosis.PolicyImpact}점) 및 역배열 지속. 신규 진입 절대 금지";
                    }
                    else if (item.HasCriticalLandmine)
                    {
                        info.GuideText = "재무/공시 지뢰(적자/CB 등) 탐지! 신규 진입 절대 금지 및 리스크 주의";
                    }
                    else
                    {
                        info.GuideText = "하락 추세 및 불확실성 지속. 신규 매수를 금지하며 안전한 지지선 형성 대기";
                    }
                    info.BuyPriceText = $"• 매수가: [진입 금지] (종합 {item.Grade}등급으로 매수 불가)";
                }

                info.BackColor = Color.FromArgb(48, 18, 26);
                info.ForeColor = Color.FromArgb(255, 120, 130);
                info.BorderColor = Color.FromArgb(200, 50, 70);
                info.ListBadgeColor = Color.FromArgb(255, 95, 110);
                info.CanBuy = false;
            }
            else if (isOverheat || isTargetReached)
            {
                info.RejectionCategory = isBuy ? "guard_blocked" : "near_miss";
                if (isHeld)
                {
                    info.Type = ActionVerdictType.TakeProfit;
                    if (isTargetReached && !isOverheat)
                    {
                        info.BadgeText = "목표도달";
                        if (market == MarketRegion.US)
                        {
                            info.TitleText = "[ AI 참모 최종 결론 : 1차 목표가 도달! 보수적 수익 확정 권고 (US) ]";
                            info.GuideText = $"현재가가 1차 목표가({MarketFormatHelper.FormatPrice(targetPriceForVerdict, market)})에 도달했습니다! (수익률 +{item.ProfitRate:F1}%) 미국 대형주 특성상 70~100% 보수적 수익 확정을 권고합니다.";
                        }
                        else
                        {
                            info.TitleText = "[ AI 참모 최종 결론 : 1차 목표가 도달! 50% 분할익절 + 본절 스탑 권고 (KR) ]";
                            info.GuideText = $"현재가가 1차 목표가({MarketFormatHelper.FormatPrice(targetPriceForVerdict, market)})에 도달했습니다! (수익률 +{item.ProfitRate:F1}%) 50% 분할 익절 후 손절선을 본절(매수가)로 상향하고 잔여 물량은 2차 목표가까지 추세 홀딩하세요.";
                        }
                        info.BuyPriceText = $"• 매수가: [익절 구간] (1차 목표가 {MarketFormatHelper.FormatPrice(targetPriceForVerdict, market)} 도달 — 추가 매수 금지)";
                    }
                    else
                    {
                        info.BadgeText = "과열주의";
                        if (market == MarketRegion.US)
                        {
                            info.TitleText = "[ AI 참모 최종 결론 : 단기 과열 구간 / 수익 확정 권고 (US) ]";
                            info.GuideText = "단기 과열 슈팅 구간! 미국장 특성상 보유 물량의 70~100%를 수익 확정하고 눌림목 재진입을 노리세요.";
                        }
                        else
                        {
                            info.TitleText = "[ AI 참모 최종 결론 : 단기 과열 구간 / 50% 분할익절 + 본절 스탑 권고 (KR) ]";
                            info.GuideText = "단기 과열 슈팅 구간! 보유 물량의 50%를 분할 익절하여 수익을 확정하고 잔여 물량은 본절 스탑으로 추세를 이어가세요.";
                        }
                        info.BuyPriceText = $"• 매수가: [추격 금지] (20일 눌림목 대기선: {buy1Str} 도달 시에만 검토)";
                    }
                    info.BackColor = Color.FromArgb(16, 32, 54);
                    info.ForeColor = Color.FromArgb(100, 215, 255);
                    info.BorderColor = Color.FromArgb(50, 130, 210);
                    info.ListBadgeColor = Color.FromArgb(70, 190, 255);
                }
                else
                {
                    // [사용자 요청] 미보유 종목의 단기 과열 시 타이밍 안전벨트는 '과열(추격금지)', 최종 액션은 '관망'으로 통일
                    info.Type = ActionVerdictType.HoldOrWatch;
                    info.BadgeText = "관망";
                    info.TitleText = "[ AI 참모 최종 결론 : 단기 과열 구간 / 추격 매수 금지 및 관망 ]";
                    info.GuideText = "단기 과열 슈팅 구간! 지금 사면 상투 물림 위험. 20일선 눌림목 도달 시까지 관망 유지";
                    info.BuyPriceText = $"• 매수가: [추격 금지] (20일 눌림목 대기선: {buy1Str} 도달 시에만 검토)";
                    info.BackColor = Color.FromArgb(36, 32, 20);
                    info.ForeColor = Color.FromArgb(255, 220, 90);
                    info.BorderColor = Color.FromArgb(170, 140, 40);
                    info.ListBadgeColor = Color.FromArgb(240, 200, 80);
                }
                info.CanBuy = false;
            }
            else if (isBuy)
            {
                info.RejectionCategory = "guard_blocked"; // 아래 가드 통과 후 CanBuy=true가 되면 ""로 클리어
                // [데이터 무결성 방어 1] 시장 체온 조회 실패/미수신 시 이전·초기값(36.5℃)으로 정상 시장을 가정하지 않고 보수 모드(매수 보류) 전환
                if (!IsMarketTemperatureValid)
                {
                    info.Type = ActionVerdictType.HoldOrWatch;
                    info.BadgeText = "관망";
                    info.TitleText = "[ 시장 체온 미수신 — 보수 모드 : 신규 매수 보류 ]";
                    info.GuideText = $"개별 점수({item.FinalScore}점)는 양호하나 시장 체온 데이터를 정상 수신하지 못했습니다. 미수신 시 정상 시장으로 간주하지 않으며, 지수 수신 복구 후 진입을 검토하세요.";
                    info.BuyPriceText = $"• 매수가: [시장 데이터 미수신 보류] (수신 복구 후 기준선: {buy1Str})";
                    info.BackColor = Color.FromArgb(36, 32, 24);
                    info.ForeColor = Color.FromArgb(255, 205, 110);
                    info.BorderColor = Color.FromArgb(165, 125, 50);
                    info.ListBadgeColor = Color.FromArgb(240, 195, 95);
                    info.CanBuy = false;
                    return info;
                }

                // [데이터 무결성 방어 2] 수급·재무·공시 조회 실패("데이터없음") 시 안전/중립으로 간주하지 않고 신규 매수 보류
                // [Muse CC-3] 이미 확인된 시장경보가 있으면 데이터 미수신 보류에도 경보 상태를 병기해 가려지지 않게 함
                bool isIntelMissing = !item.IsSupplyDataValid || !item.IsFinanceDataValid || !item.IsDisclosureDataValid ||
                                      (!string.IsNullOrEmpty(item.LandmineBadge) && item.LandmineBadge.Contains("데이터없음"));
                if (isIntelMissing)
                {
                    bool hasConfirmedWarn = IsMarketWarningActive(item);
                    info.Type = ActionVerdictType.HoldOrWatch;
                    info.BadgeText = hasConfirmedWarn ? "관망(경보·미확인)" : "관망";
                    info.TitleText = hasConfirmedWarn
                        ? "[ 시장경보 지정 + 일부 데이터 미수신 : 매수 보류 ]"
                        : "[ 수급·재무·공시 데이터 미수신 : 안전 미확인 매수 보류 ]";
                    info.GuideText = hasConfirmedWarn
                        ? $"거래소 시장경보가 확인되었으며 일부 재무·수급 데이터도 미수신 상태입니다. 경보 해제 및 정상 조회 후 진입을 검토하세요."
                        : $"차트·점수({item.FinalScore}점)는 양호하나 수급·재무·공시 중 일부 데이터 조회에 실패했습니다. 데이터 없음은 안전이 아니므로 정상 조회 후 진입을 검토하세요.";
                    info.BuyPriceText = $"• 매수가: [핵심 데이터 미확인 보류] (재조회 후 기준선: {buy1Str})";
                    info.BackColor = Color.FromArgb(36, 32, 24);
                    info.ForeColor = Color.FromArgb(255, 205, 110);
                    info.BorderColor = Color.FromArgb(165, 125, 50);
                    info.ListBadgeColor = Color.FromArgb(240, 195, 95);
                    info.CanBuy = false;
                    return info;
                }

                // [공포장 방어 모드] 시장 체온 35.0°C 이하 전면 하락장에서는 초우량 과매도 양봉 반등(8점+) 외 신규 매수를 자동 보수화
                if (IsFearDefenseMode && !(item.FinalScore >= 8 && isOversold && item.ChangeRate >= 0m))
                {
                    info.Type = ActionVerdictType.HoldOrWatch;
                    info.BadgeText = "관망";
                    info.TitleText = $"[ 공포장 방어 모드 (체온 {CurrentMarketTemperature:F1}℃) : 현금 관망 권고 ]";
                    info.GuideText = $"개별 점수({item.FinalScore}점)는 양호하나 시장 체온이 공포(34.5℃ 미만) 구간입니다. 현금 비중을 유지하고 체온 34.5℃ 이상(조정/정상) 회복 시 진입을 검토하세요.";
                    info.BuyPriceText = $"• 매수가: [공포장 진입 보류] (반등 확인 후 기준선: {buy1Str})";
                    info.BackColor = Color.FromArgb(40, 28, 22);
                    info.ForeColor = Color.FromArgb(255, 195, 110);
                    info.BorderColor = Color.FromArgb(180, 110, 45);
                    info.ListBadgeColor = Color.FromArgb(245, 180, 90);
                    info.CanBuy = false;
                    return info;
                }

                // [Muse BZ] 시장경보(투자주의/투자경고/투자위험/단기과열) 관망 가드 (관심 신규매수 + 보유 추가매수 모두 관망, 보유 매도/손절 불변)
                if (IsMarketWarningActive(item))
                {
                    string warnDetail = !string.IsNullOrWhiteSpace(item.MarketWarningDetail)
                        ? item.MarketWarningDetail
                        : (item.LandmineBadge ?? "시장경보");
                    info.Type = ActionVerdictType.HoldOrWatch;
                    info.BadgeText = "관망(경보)";
                    info.TitleText = item.IsWatchlist
                        ? "[ 시장경보 지정 종목 : 신규 매수 보류 · 관망 ]"
                        : "[ 시장경보 지정 종목 : 추가 매수 보류 · 기존 보유 유지 ]";
                    info.GuideText = $"거래소 시장경보({warnDetail}) 지정 중입니다. 단기 변동성·거래정지 위험이 크므로 경보 해제 확인 전까지 {(item.IsWatchlist ? "신규 진입" : "추가 매수")}을 보류합니다.";
                    info.BuyPriceText = $"• 매수가: [시장경보 진입 보류] (해제 후 기준선: {buy1Str})";
                    info.BackColor = Color.FromArgb(44, 30, 20);
                    info.ForeColor = Color.FromArgb(255, 185, 90);
                    info.BorderColor = Color.FromArgb(200, 120, 40);
                    info.ListBadgeColor = Color.FromArgb(255, 175, 70);
                    info.CanBuy = false;
                    return info;
                }

                // [Muse CB] 손절 후 재진입 대기 규칙 (당일 손절 종목 재추천 차단 · 익일 손절가 회복 시에만 재진입 허용)
                if (IsStopLossCooldownActive(item))
                {
                    string slPriceStr = item.LastStopLossPrice > 0m ? MarketFormatHelper.FormatPrice(item.LastStopLossPrice, market) : "손절가";
                    info.Type = ActionVerdictType.HoldOrWatch;
                    info.BadgeText = "손절후대기";
                    info.TitleText = "[ 손절 후 재진입 대기 : 당일 재매수 차단 ]";
                    info.GuideText = $"최근({item.LastStopLossDate}) 손절 청산된 종목입니다. 손절 직후 재진입 왕복을 막기 위해 당일은 대기하며, 다음 거래일 {slPriceStr} 회복 및 점수 유지 시 재진입을 검토하세요.";
                    info.BuyPriceText = $"• 매수가: [손절 후 대기] (회복 기준: {slPriceStr} 초과)";
                    info.BackColor = Color.FromArgb(38, 30, 42);
                    info.ForeColor = Color.FromArgb(215, 180, 255);
                    info.BorderColor = Color.FromArgb(145, 105, 200);
                    info.ListBadgeColor = Color.FromArgb(205, 170, 250);
                    info.CanBuy = false;
                    return info;
                }

                // [미국장 실적발표(어닝) D-3 신규 매수 차단 안전벨트 — 0ms, HTTP 0건]
                // 미보유 US 종목이 실적 발표 D-3~D-Day 구간이면 어닝 갭(±10~15%) 도박성 진입을 막기 위해 신규 매수 보류(보유 종목 손절/익절 유지)
                if (!isHeld && market == MarketRegion.US)
                {
                    int? upcomingDays = null;
                    if (item.EarningsDaysRemaining.HasValue && item.EarningsDaysRemaining.Value >= 0 && item.EarningsDaysRemaining.Value <= 3)
                    {
                        upcomingDays = item.EarningsDaysRemaining.Value;
                    }
                    else
                    {
                        var upcomingUs = GateHelper.StockAdvisor.Services.EarningsRadarService.GetUpcomingUsEarnings(item.StockCode, 3);
                        if (upcomingUs != null)
                        {
                            int d = (upcomingUs.EarningsDate.Date - UsNow.Date).Days;
                            if (d >= 0 && d <= 3) upcomingDays = d;
                        }
                    }

                    if (upcomingDays.HasValue)
                    {
                        string dLabel = upcomingDays.Value == 0 ? "D-Day" : $"D-{upcomingDays.Value}";
                        info.Type = ActionVerdictType.HoldOrWatch;
                        info.BadgeText = "관망(어닝)";
                        info.TitleText = $"[ 미국장 실적 발표 {dLabel} 임박 : 신규 매수 보류 (어닝 안전벨트) ]";
                        info.GuideText = $"개별 점수({item.FinalScore}점)는 양호하나 미국장 실적 발표({dLabel})가 임박해 어닝 갭 변동성(±10%+) 위험이 큽니다. 실적 발표 확인 후 진입을 검토하세요. (적용 범위: 미국 16대 대형주 프리셋 고정 발표일 기준 · 그 외 종목 및 타 분기 실적은 미적용, 추가 API 0건)";
                        info.BuyPriceText = $"• 매수가: [어닝 발표 {dLabel} 보류] (실적 확인 후 기준선: {buy1Str})";
                        info.BackColor = Color.FromArgb(40, 28, 22);
                        info.ForeColor = Color.FromArgb(255, 195, 110);
                        info.BorderColor = Color.FromArgb(180, 110, 45);
                        info.ListBadgeColor = Color.FromArgb(245, 180, 90);
                        info.CanBuy = false;
                        return info;
                    }
                }

                // [메이저 매도(외인·기관 동시 투매) 차단 인터락]
                // 차트·재무(주주환원 등)가 우수해도 외인·기관 쌍끌이 매도 중에는 신규 진입 보류(관망)
                bool isMajorSell = !string.IsNullOrEmpty(item.MajorSupplyBadge) &&
                                   (item.MajorSupplyBadge.Contains("쌍끌이매도") ||
                                    (item.MajorSupplyBadge.Contains("메이저") && item.MajorSupplyBadge.Contains("매도")));
                if (isMajorSell)
                {
                    info.Type = ActionVerdictType.HoldOrWatch;
                    info.BadgeText = "관망";
                    info.TitleText = "[ AI 참모 최종 결론 : 메이저(외인·기관) 동시 매도 / 수급 진정 대기 ]";
                    info.GuideText = $"종합 점수({item.FinalScore}점)는 우수하나 외국인·기관 동시 매도(메이저 매도)가 진행 중입니다. 수급 이탈이 진정될 때까지 진입을 보류하고 관망하세요.";
                    info.BuyPriceText = $"• 매수가: [수급 진정 대기] (메이저 매도 종료 시 기준선: {buy1Str})";
                    info.BackColor = Color.FromArgb(40, 28, 22);
                    info.ForeColor = Color.FromArgb(255, 195, 110);
                    info.BorderColor = Color.FromArgb(180, 110, 45);
                    info.ListBadgeColor = Color.FromArgb(245, 180, 90);
                    info.CanBuy = false;
                    return info;
                }

                if (isOversold || (item.Rsi > 0m && item.Rsi <= 36.5m))
                {
                    // [KR/US 시장별 과매도 반등 진입 규칙 차별화 — 18개월 465건 백테스트 기반]
                    // 1) KR(국내장): 과매도 역발상 진입은 승률이 낮아 전면 [관망] 처리 (순수 골든 눌림목 중심 매수추천)
                    // 2) US(미국장): 정배열 고점 이탈 초기(MA20>=MA60 & 현재가<MA20) 차단 + 확실한 양봉 반등(+0.5%↑ & 양봉) 확인 시에만 [매수추천]
                    if (market == MarketRegion.KR)
                    {
                        info.Type = ActionVerdictType.HoldOrWatch;
                        info.BadgeText = "관망";
                        info.TitleText = "[ AI 참모 최종 결론 : 과매도 침체권 / 골든 눌림목 전환 대기 (관망) ]";
                        info.GuideText = $"종합 {item.FinalScore}점 · RSI({item.Rsi:F1}) 과매도 구간이나, 국내장 특성상 과매도 역발상 진입은 승률이 낮아 관망 처리됩니다. 20일선 지지 안착 및 정배열 골든 눌림목 전환 시 진입을 권고합니다.";
                        info.BuyPriceText = $"• 매수가: [관망 대기] (지지 안착 확인선: {buy1Str})";
                        info.BackColor = Color.FromArgb(36, 32, 20);
                        info.ForeColor = Color.FromArgb(255, 220, 90);
                        info.BorderColor = Color.FromArgb(170, 140, 40);
                        info.ListBadgeColor = Color.FromArgb(240, 200, 80);
                        info.CanBuy = false;
                    }
                    else
                    {
                        EvaluateRecentCandleContext(item, out bool isHighAltitudeDrop, out bool isBullishCandle);
                        bool isUsGreenBounce = item.ChangeRate >= 0.5m && isBullishCandle;

                        if (isHighAltitudeDrop)
                        {
                            info.Type = ActionVerdictType.HoldOrWatch;
                            info.BadgeText = "관망";
                            info.TitleText = "[ AI 참모 최종 결론 : 고점 이탈 초기 과매도 / 바닥 안착 대기 (관망) ]";
                            info.GuideText = $"중기 정배열 고점에서 20일선을 이탈하며 RSI({item.Rsi:F1}) 과매도로 급락한 초기 구간입니다. 추가 하락 위험이 커 바닥 안착 확인 전까지 관망을 권고합니다.";
                            info.BuyPriceText = $"• 매수가: [바닥 확인 대기] (희망 지지선: {buy1Str})";
                            info.BackColor = Color.FromArgb(36, 32, 20);
                            info.ForeColor = Color.FromArgb(255, 220, 90);
                            info.BorderColor = Color.FromArgb(170, 140, 40);
                            info.ListBadgeColor = Color.FromArgb(240, 200, 80);
                            info.CanBuy = false;
                        }
                        else if (!isUsGreenBounce || (isHeld && item.CurrentPrice <= stopPrice))
                        {
                            info.Type = ActionVerdictType.HoldOrWatch;
                            info.BadgeText = "관망";
                            info.TitleText = "[ AI 참모 최종 결론 : 과매도 침체권 / 양봉 반등 확인 대기 (관망) ]";
                            info.GuideText = $"종합 우량(점수 {item.FinalScore}점) 및 RSI({item.Rsi:F1}) 침체권이나 당일 확실한 양봉 반등(+0.5% 이상 양봉)이 미확인 상태입니다. 반등 확인 전까지 관망을 권고합니다.";
                            info.BuyPriceText = $"• 매수가: [양봉 반등 대기] (희망 진입가: {buy1Str})";
                            info.BackColor = Color.FromArgb(36, 32, 20);
                            info.ForeColor = Color.FromArgb(255, 220, 90);
                            info.BorderColor = Color.FromArgb(170, 140, 40);
                            info.ListBadgeColor = Color.FromArgb(240, 200, 80);
                            info.CanBuy = false;
                        }
                        else
                        {
                            info.Type = ActionVerdictType.OversoldBounce;
                            info.BadgeText = "매수추천";
                            info.TitleText = isHeld
                                ? "[ AI 참모 최종 결론 : RSI 과매도 양봉 반등 확인 & 추매 추천 (US) ]"
                                : "[ AI 참모 최종 결론 : RSI 과매도 양봉 반등 확인 & 분할 매수 추천 (US) ]";
                            info.GuideText = $"종합 우량(점수 {item.FinalScore}점) · RSI({item.Rsi:F1}) 침체권에서 양봉 반등({item.ChangeRate:+0.00;-0.00}%)이 확인되었습니다. 지지선 방어 조건으로 분할 진입 유효합니다.";
                            info.BuyPriceText = isHeld ? $"• 매수가: {buy1Str}{secBuyAppend}" : $"• 매수가: {buy1Str}";
                            info.BackColor = Color.FromArgb(16, 44, 28);
                            info.ForeColor = Color.FromArgb(90, 255, 170);
                            info.BorderColor = Color.FromArgb(40, 170, 90);
                            info.ListBadgeColor = Color.FromArgb(0, 230, 118);
                            info.CanBuy = true;
                            info.RejectionCategory = string.Empty;
                        }
                    }
                }
                else
                {
                    info.Type = ActionVerdictType.BuyEntry;
                    if (isHeld)
                    {
                        // [보유 종목 추가 매수(불타기/추매) 인터락]
                        // 1. RSI 58 이상 과열 진입 구간: 추가 매수 금지, 기존 물량만 수익 극대화 홀딩
                        // 2. 현재가가 권고 매수가보다 3.5% 이상 높을 때: 평단을 높이는 불타기를 막고 [관망] 유지
                        bool isHeldWaitingPullback = (item.RecommendedBuyPrice > 0 && item.CurrentPrice > item.RecommendedBuyPrice * 1.035m) ||
                                                     (item.RecommendedBuyPrice <= 0 && item.TimingBadge != null && item.TimingBadge.Contains("눌림목 대기")) ||
                                                     (item.TimingBadge != null && item.TimingBadge.Contains("과열"));

                        if (item.Rsi >= 58.0m)
                        {
                            info.Type = ActionVerdictType.HoldOrWatch;
                            info.BadgeText = "관망";
                            info.TitleText = "[ AI 참모 최종 결론 : 우량 상승추세 지속 / 불타기 금지 및 관망 ]";
                            info.GuideText = $"종합 우량(점수 {item.FinalScore}점) 및 상승 추세 유지. 기존 물량은 수익 극대화 홀딩하되, RSI({item.Rsi:F1}) 상승권으로 추가 매수는 자제하고 관망 권고";
                            info.BuyPriceText = $"• 매수가: [추매 보류] (상승 추세 홀딩 중 / 추가 매수는 20일선 눌림목까지 대기)";
                            info.BackColor = Color.FromArgb(36, 32, 20);
                            info.ForeColor = Color.FromArgb(255, 220, 90);
                            info.BorderColor = Color.FromArgb(170, 140, 40);
                            info.ListBadgeColor = Color.FromArgb(240, 200, 80);
                            info.CanBuy = false;
                            info.RejectionCategory = "held_skip";
                        }
                        else if (isHeldWaitingPullback)
                        {
                            info.Type = ActionVerdictType.HoldOrWatch;
                            info.BadgeText = "관망";
                            info.TitleText = "[ AI 참모 최종 결론 : 우량 보유 중이나 타점 이격 / 불타기 금지 및 관망 ]";
                            info.GuideText = $"종합 우량(점수 {item.FinalScore}점)이나 현재 주가가 눌림목 권고선보다 높아 추가 매수(불타기) 시 평단 상승 위험. 기존 물량 홀딩 및 지지선 관망 권고";
                            info.BuyPriceText = $"• 매수가: [추매 대기] (눌림목 대기선: {buy1Str})";
                            info.BackColor = Color.FromArgb(36, 32, 20);
                            info.ForeColor = Color.FromArgb(255, 220, 90);
                            info.BorderColor = Color.FromArgb(170, 140, 40);
                            info.ListBadgeColor = Color.FromArgb(240, 200, 80);
                            info.CanBuy = false;
                            info.RejectionCategory = "held_skip";
                        }
                        else
                        {
                            info.BadgeText = "매수추천";
                            info.TitleText = "[ AI 참모 최종 결론 : 눌림목 지지 안착 / 분할 추매 추천 ]";
                            info.GuideText = $"종합 우량(점수 {item.FinalScore}점) 및 지지선 안착 확인. 기존 물량 홀딩 및 매수가 부근 분할 추매 유효";
                            info.BuyPriceText = $"• 매수가: {buy1Str}{secBuyAppend}";
                            info.BackColor = Color.FromArgb(16, 44, 28);
                            info.ForeColor = Color.FromArgb(90, 255, 170);
                            info.BorderColor = Color.FromArgb(40, 170, 90);
                            info.ListBadgeColor = Color.FromArgb(0, 230, 118);
                            info.CanBuy = true;
                            info.RejectionCategory = string.Empty;
                        }
                    }
                    else
                    {
                        // [관심 종목 진입 타점 인터락]
                        // 우량주(isBuy)라도 권고 매수가 +3.5% 초과, RSI 65 이상(과열 직전), 또는 타이밍 배지가 '눌림목 대기/과열'이면
                        // 좌·우 컬럼 모순 및 추격 매수 방지를 위해 최종 액션을 '관망'으로 통일
                        bool isWaitingPullback = (item.RecommendedBuyPrice > 0 && item.CurrentPrice > item.RecommendedBuyPrice * 1.035m) ||
                                                 item.Rsi >= 65.0m ||
                                                 (item.TimingBadge != null && (item.TimingBadge.Contains("눌림목 대기") || item.TimingBadge.Contains("과열")));

                        if (isWaitingPullback)
                        {
                            info.Type = ActionVerdictType.HoldOrWatch;
                            info.BadgeText = "관망";
                            info.TitleText = "[ AI 참모 최종 결론 : 우량주이나 현재 타점 이격 / 눌림목 관망 대기 ]";
                            info.GuideText = $"종합 우량(점수 {item.FinalScore}점, {item.Grade}등급) 종목이나 현재 단기 슈팅으로 권고 매수가({buy1Str})와 이격 발생. 20일선 눌림목 안착 시까지 추격 금지 및 관망 권고";
                            info.BuyPriceText = $"• 매수가: [눌림목 대기] (희망 진입가: {buy1Str})";
                            info.BackColor = Color.FromArgb(36, 32, 20);
                            info.ForeColor = Color.FromArgb(255, 220, 90);
                            info.BorderColor = Color.FromArgb(170, 140, 40);
                            info.ListBadgeColor = Color.FromArgb(240, 200, 80);
                            info.CanBuy = false;
                            info.RejectionCategory = "guard_blocked";
                        }
                        else
                        {
                            info.BadgeText = "매수추천";
                            info.TitleText = "[ AI 참모 최종 결론 : 20일 눌림목 분할 매수 추천 ]";
                            info.GuideText = $"종합 우량(점수 {item.FinalScore}점) 및 지지선 안착 확인. 권고 매수가 부근 분할 진입 권장";
                            info.BuyPriceText = $"• 매수가: {buy1Str}";
                            info.BackColor = Color.FromArgb(16, 44, 28);
                            info.ForeColor = Color.FromArgb(90, 255, 170);
                            info.BorderColor = Color.FromArgb(40, 170, 90);
                            info.ListBadgeColor = Color.FromArgb(0, 230, 118);
                            info.CanBuy = true;
                            info.RejectionCategory = string.Empty;
                        }
                    }
                }
            }
            else
            {
                info.Type = ActionVerdictType.HoldOrWatch;
                info.BadgeText = "관망";
                info.TitleText = "[ AI 참모 최종 결론 : 관망 및 지지선 확인 대기 ]";
                info.GuideText = $"종합 {item.FinalScore}점({item.Grade}등급). 추세 방향성 탐색 중으로 무리한 진입을 자제하고 지지선 안착 대기";
                info.BuyPriceText = $"• 매수가: [관망 대기] (희망 진입가: {buy1Str})";
                info.BackColor = Color.FromArgb(36, 32, 20);
                info.ForeColor = Color.FromArgb(255, 220, 90);
                info.BorderColor = Color.FromArgb(170, 140, 40);
                info.ListBadgeColor = Color.FromArgb(240, 200, 80);
                info.CanBuy = false;
                info.RejectionCategory = "near_miss";
            }

            return info;
        }

        /// <summary>
        /// 최근 일봉(RecentCandles) 기반 정배열 고점 이탈 초기 여부 및 당일 양봉 반등 여부를 0-GC로 판별합니다.
        /// </summary>
        private static void EvaluateRecentCandleContext(StockHoldingItem item, out bool isHighAltitudeDrop, out bool isBullishCandle)
        {
            isHighAltitudeDrop = false;
            isBullishCandle = item != null && item.ChangeRate > 0m;

            var candles = item?.RecentCandles;
            if (candles == null || candles.Count == 0) return;

            decimal todayClose = item.CurrentPrice > 0m ? item.CurrentPrice : candles[0].Close;
            decimal todayOpen = candles[0].Open;
            if (todayOpen > 0m)
            {
                isBullishCandle = todayClose > todayOpen;
            }

            int count20 = Math.Min(20, candles.Count);
            decimal sum20 = 0m;
            for (int i = 0; i < count20; i++) sum20 += candles[i].Close;
            decimal ma20 = count20 > 0 ? sum20 / count20 : 0m;

            int count60 = Math.Min(60, candles.Count);
            decimal sum60 = 0m;
            for (int i = 0; i < count60; i++) sum60 += candles[i].Close;
            decimal ma60 = count60 > 0 ? sum60 / count60 : 0m;

            // 중기 정배열(MA20 >= MA60) 고점 구간에서 20일선을 하향 이탈한 급락 초기 판별
            if (count60 >= 25 && ma60 > 0m && ma20 >= ma60 && todayClose > 0m && todayClose < ma20)
            {
                isHighAltitudeDrop = true;
            }
        }

        /// <summary>
        /// [Muse BZ] 시장경보(투자주의/투자경고/투자위험/단기과열) 활성 여부 단일 판정 헬퍼
        /// </summary>
        public static bool IsMarketWarningActive(StockHoldingItem item)
        {
            if (item == null) return false;
            if (item.HasMarketWarning) return true;
            string badge = item.LandmineBadge ?? string.Empty;
            return badge.Contains("과열경고") ||
                   badge.Contains("투자경고") ||
                   badge.Contains("투자위험") ||
                   badge.Contains("투자주의") ||
                   badge.Contains("단기과열");
        }

        /// <summary>
        /// [Muse CB] 손절 후 재진입 대기 활성 여부 판정 헬퍼.
        /// - 당일 손절(LastStopLossDate == today): 무조건 차단
        /// - 익일~5일 이내: CurrentPrice <= LastStopLossPrice이면 아직 손절가 미회복으로 차단 (초과 회복 시 허용)
        /// - 5일 초과 경과: 자동 만료 (영구 봉인 방지)
        /// </summary>
        public static bool IsStopLossCooldownActive(StockHoldingItem item, DateTime? marketNowOverride = null)
        {
            if (item == null || !item.IsWatchlist || string.IsNullOrWhiteSpace(item.LastStopLossDate)) return false;
            if (!DateTime.TryParseExact(item.LastStopLossDate.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime slDate))
            {
                return false;
            }

            MarketRegion market = MarketFormatHelper.DetectMarket(item.StockCode);
            DateTime utcNow = (UtcNowProvider != null ? UtcNowProvider() : DateTime.UtcNow);
            DateTime mktNow = marketNowOverride ?? TimeZoneInfo.ConvertTimeFromUtc(utcNow, market == MarketRegion.US ? UsEasternTimeZone : KstTimeZone);
            double elapsedDays = (mktNow.Date - slDate.Date).TotalDays;
            if (elapsedDays < 0 || elapsedDays > 5.0) return false;

            // 당일 손절: 무조건 재진입 차단
            if (elapsedDays == 0) return true;

            // 다음 거래일 이후: 손절가 회복(현재가 > 손절가) 시 재진입 허용, 미회복 시 대기 유지
            if (item.LastStopLossPrice > 0m && item.CurrentPrice > 0m && item.CurrentPrice <= item.LastStopLossPrice)
            {
                return true;
            }
            return false;
        }

        /// <summary>
        /// [Muse CC-2] 손절 후 재진입 표본 오염 방지: 손절일로부터 1~maxDays(기본 14일) 이내의 재진입만 true로 태깅한다.
        /// (오래전 손절 이력이 영구히 is_post_stoploss_reentry=true로 남는 문제 차단)
        /// </summary>
        public static bool IsWithinPostStopLossWindow(StockHoldingItem item, int maxDays = 14, DateTime? marketNowOverride = null)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.LastStopLossDate)) return false;
            if (!DateTime.TryParseExact(item.LastStopLossDate.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime slDate))
            {
                return false;
            }
            MarketRegion market = MarketFormatHelper.DetectMarket(item.StockCode);
            DateTime utcNow = (UtcNowProvider != null ? UtcNowProvider() : DateTime.UtcNow);
            DateTime mktNow = marketNowOverride ?? TimeZoneInfo.ConvertTimeFromUtc(utcNow, market == MarketRegion.US ? UsEasternTimeZone : KstTimeZone);
            double elapsedDays = (mktNow.Date - slDate.Date).TotalDays;
            return elapsedDays >= 1.0 && elapsedDays <= maxDays;
        }

        /// <summary>
        /// 최종 액션 뱃지 우선순위 정렬 가중치 (매수추천 > 과열주의 > 관망 > 급락주의 > 비중축소/매수금지)
        /// </summary>
        public static int GetActionPriority(string badgeText)
        {
            if (string.IsNullOrEmpty(badgeText)) return 0;
            if (badgeText.Contains("매수추천")) return 5;
            if (badgeText.Contains("과열주의") || badgeText.Contains("목표도달") || badgeText.Contains("ETF과열")) return 4;
            if (badgeText.Contains("관망") || badgeText.Contains("ETF적립") || badgeText.Contains("ETF보유")) return 3;
            if (badgeText.Contains("급락주의") || badgeText.Contains("ETF급락")) return 2;
            if (badgeText.Contains("비중축소") || badgeText.Contains("매수금지")) return 1;
            return 0;
        }
    }
}
