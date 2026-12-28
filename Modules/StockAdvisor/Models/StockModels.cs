using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace GateHelper.StockAdvisor.Models
{
    /// <summary>
    /// 거래 시장 권역 (국내 KR / 미국 US)
    /// </summary>
    public enum MarketRegion
    {
        KR,
        US
    }

    /// <summary>
    /// 국내(KRW)/미국(USD) 티커 판별, 통화 포맷, 호가 단위 정돈 통합 헬퍼
    /// </summary>
    public static class MarketFormatHelper
    {
        public static MarketRegion ActiveMarket { get; set; } = MarketRegion.KR;
        public static decimal UsdKrwRate { get; set; } = 1400m;

        public static string FormatKrwApprox(decimal usdAmount)
        {
            decimal krw = Math.Abs(usdAmount) * (UsdKrwRate > 0m ? UsdKrwRate : 1400m);
            if (krw >= 100000000m) return $"약 {krw / 100000000m:N2}억원";
            if (krw >= 1000000m) return $"약 {krw / 10000m:N0}만원";
            if (krw >= 10000m) return $"약 {krw / 10000m:N1}만원";
            return $"약 {krw:N0}원";
        }

        public static string FormatSignedKrwApprox(decimal usdAmount)
        {
            if (usdAmount == 0m) return "약 0원";
            string sign = usdAmount > 0m ? "+" : "-";
            decimal krw = Math.Abs(usdAmount) * (UsdKrwRate > 0m ? UsdKrwRate : 1400m);
            if (krw >= 100000000m) return $"약 {sign}{krw / 100000000m:N2}억원";
            if (krw >= 1000000m) return $"약 {sign}{krw / 10000m:N0}만원";
            if (krw >= 10000m) return $"약 {sign}{krw / 10000m:N1}만원";
            return $"약 {sign}{krw:N0}원";
        }

        private static readonly Regex UsTickerRegex = new Regex(@"^[A-Z]{1,5}(\.[A-Z]{1,2})?$", RegexOptions.Compiled);

        public static bool IsUsTicker(string stockCode)
        {
            if (string.IsNullOrWhiteSpace(stockCode)) return false;
            string clean = stockCode.Trim().ToUpperInvariant();
            if (clean.EndsWith(".O") || clean.EndsWith(".N") || clean.EndsWith(".A")) return true;
            return UsTickerRegex.IsMatch(clean);
        }

        public static MarketRegion DetectMarket(string stockCode, MarketRegion? fallback = null)
        {
            if (!string.IsNullOrWhiteSpace(stockCode))
            {
                if (IsUsTicker(stockCode)) return MarketRegion.US;
                if (Regex.IsMatch(stockCode.Trim(), @"^\d{6}$")) return MarketRegion.KR;
            }
            return fallback ?? ActiveMarket;
        }

        public static string CurrencyUnit(MarketRegion market) => market == MarketRegion.US ? "$" : "원";

        public static string FormatPrice(decimal price, MarketRegion market)
        {
            return market == MarketRegion.US ? $"${price:N2}" : $"{price:N0}원";
        }

        public static string Fmt(decimal price) => FormatPrice(price, ActiveMarket);

        public static string FmtSigned(decimal amount) => FormatSignedAmount(amount, ActiveMarket);

        public static string FormatPriceValue(decimal price, MarketRegion market)
        {
            return market == MarketRegion.US ? $"${price:N2}" : $"{price:N0}";
        }

        public static string FormatSignedAmount(decimal amount, MarketRegion market)
        {
            if (market == MarketRegion.US)
            {
                if (amount > 0m) return $"+${amount:N2}";
                if (amount < 0m) return $"-${Math.Abs(amount):N2}";
                return "$0.00";
            }
            return $"{amount:+0,0;-0,0;0}원";
        }

        public static string FormatSignedAmountValue(decimal amount, MarketRegion market)
        {
            if (market == MarketRegion.US)
            {
                if (amount > 0m) return $"+${amount:N2}";
                if (amount < 0m) return $"-${Math.Abs(amount):N2}";
                return "$0.00";
            }
            return $"{amount:+0,0;-0,0;0}";
        }

        public static decimal RoundUsTick(decimal price, bool roundDown = true)
        {
            if (price <= 0m) return 0m;
            return roundDown
                ? Math.Floor(price * 100m) / 100m
                : Math.Ceiling(price * 100m) / 100m;
        }
    }

    /// <summary>
    /// 차트 렌더링 및 기술적 분석용 일봉 캔들 DTO
    /// </summary>
    public class DailyCandle
    {
        public DateTime Date { get; set; }
        public decimal Close { get; set; }
        public decimal Open { get; set; }
        public decimal High { get; set; }
        public decimal Low { get; set; }
        public long Volume { get; set; }
    }

    /// <summary>
    /// AI 4대 종합 등급 (A, B, C, F)
    /// - 🟢 A (8, 9, 10점): 초록색 (우수/안전)
    /// - 🟡 B (6, 7점): 노란색 (주의/관망)
    /// - 🟠 C (3, 4, 5점): 주황색 (경고/경계)
    /// - 🔴 F (0, 1, 2점): 빨간색 (위험/탈출)
    /// </summary>
    public enum PositionGrade
    {
        A, // 8, 9, 10점: 우수/안전 (초록)
        B, // 6, 7점: 양호/관망 (노랑)
        C, // 3, 4, 5점: 주의/경계 (주황)
        F  // 0, 1, 2점: 위험/손절 (빨강)
    }

    public static class GradeHelper
    {
        public static PositionGrade CalculateGrade(int finalScore, decimal rsi = 50m, decimal profitRate = 0m)
        {
            if (finalScore >= 8) return PositionGrade.A; // 8, 9, 10점
            if (finalScore >= 6) return PositionGrade.B; // 6, 7점
            if (finalScore >= 3) return PositionGrade.C; // 3, 4, 5점
            return PositionGrade.F; // 0, 1, 2점
        }

        public static Color GetGradeColor(PositionGrade grade)
        {
            switch (grade)
            {
                case PositionGrade.A:
                    return Color.FromArgb(0, 230, 118); // 초록색 (8,9,10점)
                case PositionGrade.B:
                    return Color.FromArgb(255, 214, 0); // 노란색 (6,7점)
                case PositionGrade.C:
                    return Color.FromArgb(255, 145, 0); // 주황색 (3,4,5점)
                case PositionGrade.F:
                default:
                    return Color.FromArgb(255, 68, 68); // 빨간색 (0,1,2점)
            }
        }

        public static string GetGradeDescription(PositionGrade grade)
        {
            switch (grade)
            {
                case PositionGrade.A: return "A (우수/안전: 8~10점)";
                case PositionGrade.B: return "B (양호/주의: 6~7점)";
                case PositionGrade.C: return "C (경계/경고: 3~5점)";
                case PositionGrade.F: return "F (위험/탈출: 0~2점)";
                default: return "-";
            }
        }
    }

    /// <summary>
    /// 메인 테이블 지뢰검증 간결 4단계 뱃지 & 컬러 헬퍼
    /// - 우수 (주주환원 친화 공시 등 호재): 연초록 (0, 230, 118)
    /// - 안전 (부채 건전 + 악재 지뢰 0건 기본 클린): 연초록 (0, 230, 118)
    /// - 주의 (부채비율 250% 이상): 주황색 (255, 170, 50)
    /// - 위험 (CB/BW, 유상증자, 감사의견거절, 3년적자, 횡령 등): 빨간색 (255, 75, 75)
    /// </summary>
    public static class LandmineHelper
    {
        public static (string Text, Color Color, bool IsBold) GetSimplifiedBadge(StockHoldingItem item)
        {
            if (item == null) return ("미확인", Color.FromArgb(165, 175, 195), false);

            string raw = item.LandmineBadge ?? string.Empty;
            if (item.HasCriticalLandmine || raw.Contains("적자") || raw.Contains("CB") || raw.Contains("BW") || raw.Contains("유상") || raw.Contains("위기") || raw.Contains("횡령") || raw.Contains("감사"))
            {
                return ("위험", Color.FromArgb(255, 75, 75), true);
            }
            if (!item.IsFinanceDataValid || !item.IsDisclosureDataValid || raw.Contains("데이터없음") || raw.Contains("미확인"))
            {
                return ("미확인", Color.FromArgb(165, 175, 195), false);
            }
            if (raw.Contains("부채") || raw.Contains("과열") || item.DebtRatio >= 250m)
            {
                return ("주의", Color.FromArgb(255, 170, 50), true);
            }
            if (raw.Contains("환원") || raw.Contains("우수"))
            {
                return ("우수", Color.FromArgb(0, 230, 118), true);
            }
            return ("안전", Color.FromArgb(0, 230, 118), false);
        }

        public static int GetLandminePriority(StockHoldingItem item)
        {
            var badge = GetSimplifiedBadge(item).Text;
            switch (badge)
            {
                case "우수": return 4;
                case "안전": return 3;
                case "주의": return 2;
                case "위험": return 1;
                default: return 0;
            }
        }
    }

    /// <summary>
    /// 수급(외인·기관) 컬럼 뱃지 & 컬러 헬퍼
    /// - 메이저 매수 (외인+기관 쌍끌이 순매수): 🟢 연초록 (0, 230, 118)
    /// - 외인/기관 매수 (외인연속매수, 외인매수, 기관연속매수, 기관매수): 🔵 하늘색 (100, 200, 255)
    /// - 수급공방: 🟡 노란색 (240, 200, 80)
    /// - 개미홀로매수: 🟠 주황색 (255, 160, 60)
    /// - 메이저 매도 (외인+기관 쌍끌이 이탈): 🔴 빨간색 (255, 75, 75)
    /// </summary>
    public static class SupplyHelper
    {
        public static (string Text, Color Color, bool IsBold) GetSupplyInfo(string rawBadge)
        {
            string badge = TextCleanHelper.StripEmoji(rawBadge ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(badge) || badge == "수급대기")
            {
                return ("수급대기", Color.FromArgb(170, 185, 205), false);
            }

            // 1. 메이저 매수 (기존 메이저쌍끌이) 또는 미국 월가강력매수: 연초록 (0, 230, 118)
            if (badge.Contains("쌍끌이") && !badge.Contains("매도") || badge.Contains("메이저") && badge.Contains("매수") || badge.Contains("월가강력매수"))
            {
                return (badge.Contains("월가") ? "월가 강력매수" : "메이저 매수", Color.FromArgb(0, 230, 118), true);
            }

            // 2. 메이저 매도 (기존 메이저쌍끌이매도) 또는 미국 월가매도경고: 빨간색 (255, 75, 75)
            if (badge.Contains("메이저") && badge.Contains("매도") || badge.Contains("쌍끌이매도") || badge.Contains("월가매도"))
            {
                return (badge.Contains("월가") ? "월가 매도경고" : "메이저 매도", Color.FromArgb(255, 75, 75), true);
            }

            // 3. 개미홀로매수: 주황색 (255, 160, 60)
            if (badge.Contains("개미"))
            {
                return ("개미홀로매수", Color.FromArgb(255, 160, 60), false);
            }

            // 4. 수급공방 또는 월가중립: 노란색 (240, 200, 80)
            if (badge.Contains("공방") || badge.Contains("월가중립"))
            {
                return (badge.Contains("월가") ? "월가 중립" : "수급공방", Color.FromArgb(240, 200, 80), false);
            }

            // 5. 외인/기관 매수 또는 월가매수우위: 하늘색 (100, 200, 255)
            if (badge.Contains("외인") || badge.Contains("기관") || badge.Contains("월가매수"))
            {
                return (badge.Contains("월가") ? "월가 매수우위" : badge, Color.FromArgb(100, 200, 255), false);
            }

            return (badge, Color.FromArgb(170, 185, 205), false);
        }

        public static (string Text, Color Color, bool IsBold) GetSupplyInfo(StockHoldingItem item)
        {
            return GetSupplyInfo(item?.MajorSupplyBadge);
        }

        public static int GetSupplyPriority(string rawBadge)
        {
            var info = GetSupplyInfo(rawBadge);
            string text = info.Text;
            if (text == "메이저 매수" || text == "월가 강력매수") return 6;
            if (text.Contains("연속매수")) return 5;
            if (text.Contains("외인매수") || text.Contains("기관매수") || text == "월가 매수우위") return 4;
            if (text == "수급공방" || text == "월가 중립") return 3;
            if (text.Contains("개미")) return 2;
            if (text == "메이저 매도" || text == "월가 매도경고") return 1;
            return 0;
        }

        public static int GetSupplyPriority(StockHoldingItem item)
        {
            return GetSupplyPriority(item?.MajorSupplyBadge);
        }
    }

    public class PositionSizingResult
    {
        public int Quantity { get; set; }
        public decimal EstimatedAmount { get; set; }
        public decimal AccountRiskPercent { get; set; }
        public decimal WeightPercent { get; set; }
        public string SummaryText { get; set; } = string.Empty;
    }

    /// <summary>
    /// 보수적 포지션 사이징(권장 매수 수량) 자동 계산기
    /// - 3중 상한: ① 손절 시 계좌 리스크 1.0% 이내  ② 1종목 최대 비중 10.0% 이내  ③ 현재 예수금 잔액 이내
    /// </summary>
    public static class PositionSizingHelper
    {
        public static PositionSizingResult CalculateConservativeOrder(
            decimal entryPrice,
            decimal stopPrice,
            decimal totalAccountAmount,
            decimal depositCash,
            MarketRegion? market = null)
        {
            var res = new PositionSizingResult();
            MarketRegion activeMarket = market ?? MarketFormatHelper.ActiveMarket;
            decimal totalAccount = totalAccountAmount > 0m ? totalAccountAmount : depositCash;

            if (entryPrice <= 0m)
            {
                res.SummaryText = "• 권장 수량: - (가격 정보 없음)";
                return res;
            }

            if (totalAccount <= 0m)
            {
                res.SummaryText = "• 권장 수량: 상단 [계좌비중]에서 예수금을 입력하면 자동 계산됩니다";
                return res;
            }

            // 1. 손절 시 1주당 위험 금액 (손절가가 비정상이거나 너무 좁으면 최소 3% 방어폭 가정)
            decimal riskPerShare = (stopPrice > 0m && entryPrice > stopPrice)
                ? Math.Max(entryPrice - stopPrice, entryPrice * 0.03m)
                : entryPrice * 0.07m;

            // 2. 보수적 3중 상한 계산 (계좌 리스크 1.0% / 1종목 최대 비중 10.0% / 가용 예수금)
            int qtyByRisk = (int)Math.Floor((totalAccount * 0.010m) / riskPerShare);
            int qtyByWeight = (int)Math.Floor((totalAccount * 0.100m) / entryPrice);
            int recommendedQty = Math.Min(qtyByRisk, qtyByWeight);

            if (depositCash > 0m)
            {
                int qtyByCash = (int)Math.Floor(depositCash / entryPrice);
                if (qtyByCash <= 0)
                {
                    res.Quantity = 0;
                    res.SummaryText = $"• 권장 수량: 0주 (예수금 {MarketFormatHelper.FormatPrice(depositCash, activeMarket)} 부족 · 1주가 {MarketFormatHelper.FormatPrice(entryPrice, activeMarket)})";
                    return res;
                }
                recommendedQty = Math.Min(recommendedQty, qtyByCash);
            }

            // 보수적 계산 결과 0주라도 총자산 12% 이내 & 예수금 내 1주 매수 가능하면 최소 1주 제안
            if (recommendedQty <= 0 && entryPrice <= totalAccount * 0.12m && (depositCash <= 0m || entryPrice <= depositCash))
            {
                recommendedQty = 1;
            }

            if (recommendedQty <= 0)
            {
                res.Quantity = 0;
                res.SummaryText = $"• 권장 수량: 0주 (1주 {MarketFormatHelper.FormatPrice(entryPrice, activeMarket)}이 총자산 대비 과다 · 소액/저가 종목 권장)";
                return res;
            }

            decimal estAmount = recommendedQty * entryPrice;
            decimal estRiskPct = Math.Round((recommendedQty * riskPerShare) / totalAccount * 100m, 2);
            decimal estWeightPct = Math.Round(estAmount / totalAccount * 100m, 1);

            res.Quantity = recommendedQty;
            res.EstimatedAmount = estAmount;
            res.AccountRiskPercent = estRiskPct;
            res.WeightPercent = estWeightPct;

            string cashNote = depositCash <= 0m ? " · 예수금 미입력" : string.Empty;
            string krwSub = activeMarket == MarketRegion.US ? $" / {MarketFormatHelper.FormatKrwApprox(estAmount)}" : string.Empty;
            res.SummaryText = $"• 권장 수량: {recommendedQty:N0}주 (약 {MarketFormatHelper.FormatPrice(estAmount, activeMarket)}{krwSub} · 손절시 총자산 -{estRiskPct:F1}% / 비중 {estWeightPct:F1}%{cashNote})";
            return res;
        }
    }

    public enum PositionGroup
    {
        GroupA, // 반등 시 손절 / 비중 축소 권고 (적색/주황)
        GroupB, // 관망 및 현상 유지 / 지지선 확인 (황색/회색)
        GroupC  // 분할 매수 검토 / 실적 모멘텀 유효 (녹색/청색)
    }

    /// <summary>
    /// 메인 종목 리스트뷰 표시 필터 모드 (전체 / 보유 종목 / 관심 종목)
    /// </summary>
    public enum StockFilterMode
    {
        All,                // 전체 종목
        HoldingOnly,        // 보유 종목 (수량 > 0)
        WatchlistOnly,      // 🎯 관심 종목 (수량 == 0, 매수 타점 대기)
        BuyRecommendedOnly, // 🟢 지금 매수추천 종목만 (CanBuy == true)
        ReservedBuyOnly,    // 📌 HTS 예약매수 걸림 관심종목만 (IsWatchlist && IsBrokerOrderSet)
        BrokerUnsetOnly,    // ⚠ 보유 중 증권앱 주문 미설정 종목만
        PlungeOnly          // 🔻 당일 급락 종목만 (등락률 -4.0% 이하)
    }

    public enum OverallRiskLevel
    {
        Safe,    // 🟢 안전 (거시 지표 안정 및 리스크 낮음)
        Caution, // 🟡 주의 (변동성 확대 또는 주요 정책 발표 임박)
        Panic    // 🔴 비상 (돌발 악재, 글로벌 수출통제 또는 폭락 국면)
    }

    /// <summary>
    /// 사용자의 개별 보유/관심 종목 DTO
    /// </summary>
    public class StockHoldingItem
    {
        public string StockCode { get; set; } = string.Empty;
        public string ReutersCode { get; set; } = string.Empty;
        public string StockName { get; set; } = string.Empty;
        public int Quantity { get; set; } = 0;
        public decimal BuyPrice { get; set; } = 0m;
        public decimal CurrentPrice { get; set; } = 0m;
        public decimal ChangeRate { get; set; } = 0m;
        public decimal ChangePrice { get; set; } = 0m;
        [JsonIgnore]
        public bool IsOverMarketSession { get; set; } = false;
        public string Memo { get; set; } = string.Empty;

        /// <summary>
        /// 매수 진입 시점에 자동 기록되는 진입 전략 스냅샷 (매도·복기 시 자동 채움용)
        /// </summary>
        public string EntryStrategy { get; set; } = string.Empty;

        public static string NormalizeEntryStrategy(StockHoldingItem item)
        {
            if (item == null) return "수동/기타";
            if (!string.IsNullOrWhiteSpace(item.EntryStrategy)) return item.EntryStrategy;
            if (item.IsLongTermEtf) return "분할매수";

            string badge = (item.TimingBadge ?? string.Empty) + " " + (item.EntryTimingBadge ?? string.Empty);
            if (badge.Contains("과매도")) return "과매도 반등";
            if (badge.Contains("눌림목")) return "골든 눌림목";
            if (badge.Contains("돌파") || badge.Contains("폭발")) return "거래대금 폭발";
            if (badge.Contains("분할")) return "분할매수";
            return "수동/기타";
        }

        /// <summary>
        /// 실제 증권사 앱(MTS/HTS)에 보유종목 자동청산(손절/익절) 주문이 설정되었는지 여부 (종목명 앞 체크박스)
        /// </summary>
        public bool IsBrokerOrderSet { get; set; } = false;

        /// <summary>
        /// 실제 증권사 앱(MTS/HTS)에 예약매수(신규/추가매수) 주문을 걸어뒀는지 여부 (최종 액션 앞 체크박스)
        /// </summary>
        public bool IsReservedBuyOrderSet { get; set; } = false;

        /// <summary>
        /// [Muse BM] 예약매수 체크가 설정된 해당 시장 거래일 (yyyy-MM-dd, 장 마감 후 자동 초기화 기준)
        /// </summary>
        public string ReservedBuyOrderMarketDate { get; set; } = string.Empty;

        /// <summary>
        /// [Muse BZ] 거래소 시장경보(투자주의/투자경고/투자위험/단기과열/거래정지 예고) 지정 중 여부
        /// </summary>
        public bool HasMarketWarning { get; set; } = false;

        /// <summary>
        /// [Muse BZ] 시장경보 상세 사유 (최근 지정 공시 제목)
        /// </summary>
        public string MarketWarningDetail { get; set; } = string.Empty;

        /// <summary>
        /// [Muse CB] 최근 손절 청산 거래일 (yyyy-MM-dd, 당일 재매수 차단 및 익일 손절가 회복 확인 기준)
        /// </summary>
        public string LastStopLossDate { get; set; } = string.Empty;

        /// <summary>
        /// [Muse CB] 최근 손절 청산 가격 (다음 거래일 종가/현재가 회복 기준)
        /// </summary>
        public decimal LastStopLossPrice { get; set; } = 0m;

        // --- 객관적 정량 지표 & 4대 점수 체계 ---
        /// <summary>
        /// 차트 점수 (1~10점): 20일 일봉 정배열, 거래량 수급, 추세 기반 (가중치 30%)
        /// </summary>
        public int ChartScore { get; set; } = 5;

        /// <summary>
        /// 수급·재무 점수 (1~10점): 외인/기관 순매수 수급 + 부채비율/배당 건전성 (가중치 25%)
        /// </summary>
        public int SupplyFinanceScore { get; set; } = 5;

        /// <summary>
        /// 뉴스·공시 점수 (1~10점): 공시, 수출통제, 실적 팩트 기반 호악재 감성 (가중치 25%)
        /// </summary>
        public int NewsScore { get; set; } = 5;

        /// <summary>
        /// 손익비/안전 점수 (1~10점): 20일 지지선까지의 거리(손절폭 %) (가중치 20%)
        /// </summary>
        public int RiskScore { get; set; } = 5;

        /// <summary>
        /// 최종 종목 점수 (1~10점): [차트 30% + 수급재무 25% + 뉴스 25% + 손익비 20%]
        /// </summary>
        public int FinalScore { get; set; } = 5;

        /// <summary>
        /// 14일 RSI 상대강도지수 (0~100)
        /// </summary>
        public decimal Rsi { get; set; } = 50m;

        /// <summary>
        /// 최근 5일 평균 대비 당일 거래량 비율 (%)
        /// </summary>
        public decimal VolumeRatio { get; set; } = 100m;

        /// <summary>
        /// 최근 20일 지지선 (최저가 / 1차 손절 기준선)
        /// </summary>
        public decimal SupportPrice { get; set; } = 0m;

        /// <summary>
        /// 최근 20일 저항선 (최고가 / 1차 목표가)
        /// </summary>
        public decimal ResistancePrice { get; set; } = 0m;

        /// <summary>
        /// 지지선까지의 하방 위험률 (%)
        /// </summary>
        public decimal DownsideRiskPercent { get; set; } = 0m;

        /// <summary>
        /// 14일 평균진폭률 ATR% (관측 로깅 전용 — 점수/판정 로직 미반영)
        /// </summary>
        public decimal AtrPercent { get; set; } = 0m;

        /// <summary>
        /// 최근 20거래일 수익률 (%) (관측 로깅 전용 — 20일 이상 일봉 확보 시에만 산출, 미만 시 null)
        /// </summary>
        public decimal? Return20DayPercent { get; set; } = null;

        /// <summary>
        /// [Muse CM-1] 관측 로깅 전용: 20거래일 일간 종가 수익률 표본 표준편차 연환산 변동성(%, √252)
        /// </summary>
        public decimal? AnnualizedVolatilityPercent { get; set; } = null;

        /// <summary>
        /// [Muse CM-1] 관측 로깅 전용: 20일·2σ 볼린저 밴드 %B ((현재가 - Lower) / (Upper - Lower))
        /// </summary>
        public decimal? BollingerPercentB { get; set; } = null;

        /// <summary>
        /// [Muse CM-1] 관측 로깅 전용: 5거래일 등락률(%)
        /// </summary>
        public decimal? Return5DayPercent { get; set; } = null;

        /// <summary>
        /// 타이밍 상태 뱃지 (🔴 과열(매수금지), 🟢 골든 눌림목, 🟡 눌림목 대기, 🔵 과매도반등, ⚪ 관망유지, ❌ 보유불필요)
        /// </summary>
        public string TimingBadge { get; set; } = "관망유지";

        /// <summary>
        /// 추격매수 방지 경고 및 타이밍 가이드 코멘트
        /// </summary>
        public string TimingWarning { get; set; } = string.Empty;

        // --- 수급 및 스마트 머니(외인/기관) 지표 ---
        /// <summary>
        /// 외인/기관 수급 뱃지 (예: 쌍끌이매수, 외인매수, 기관매수, 개미매수, 쌍끌이매도, 수급대기)
        /// </summary>
        public string MajorSupplyBadge { get; set; } = "수급대기";
        public string MajorSupplyDetail { get; set; } = string.Empty;

        // --- 재무 및 공시 지뢰 탐지 지표 ---
        /// <summary>
        /// 재무/공시 지뢰 탐지 뱃지 (예: 클린안전, 3년적자, CB발행, 부채과다, 주주환원)
        /// </summary>
        public string LandmineBadge { get; set; } = "클린안전";
        public string LandmineDetail { get; set; } = string.Empty;
        public bool HasCriticalLandmine { get; set; } = false;
        public decimal DebtRatio { get; set; } = 0m;
        public int ConsecutiveLossYears { get; set; } = 0;
        public bool IsSupplyDataValid { get; set; } = true;
        public bool IsFinanceDataValid { get; set; } = true;
        public bool IsDisclosureDataValid { get; set; } = true;
        public string RecentDisclosuresSummary { get; set; } = string.Empty;

        // --- 실적 발표(어닝) D-Day 레이더 지표 ---
        public int? EarningsDaysRemaining { get; set; } = null;
        public string EarningsPeriodTitle { get; set; } = string.Empty;
        public DateTime? EarningsAnnouncementDate { get; set; } = null;

        /// <summary>
        /// 장기 지수/배당 ETF 적립 모드 (true: 단기 20일선 칼손절 경고 제외, 하락 구간 분할 적립 가이드)
        /// </summary>
        public bool IsLongTermEtf { get; set; } = false;

        /// <summary>
        /// 시세감지 주기 자동 정리 옵션에 의해 관심종목으로 자동 편입되었는지 여부 (성적표 source="portfolio_auto" 출처 구분용)
        /// </summary>
        public bool IsAutoAdded { get; set; } = false;

        /// <summary>
        /// 보유 수량이 0 이하인 경우 관심 종목(매수 대기)으로 자동 판정
        /// </summary>
        [JsonIgnore]
        public bool IsWatchlist => Quantity <= 0;

        // --- 목표가/손절가/매수가 실시간 터치 알림 상태 추적 (중복 도배 방지용 세션 상태) ---
        [JsonIgnore]
        public bool WasTargetAlerted { get; set; } = false;

        [JsonIgnore]
        public bool WasStopAlerted { get; set; } = false;

        [JsonIgnore]
        public bool WasBuyAlerted { get; set; } = false;

        [JsonIgnore]
        public bool WasSecondaryBuyAlerted { get; set; } = false;

        [JsonIgnore]
        public bool WasReservedBuyCancelAlerted { get; set; } = false;

        [JsonIgnore]
        public DateTime LastStopChangeAlertUtc { get; set; } = DateTime.MinValue;

        // [신규] 근처(도달 임박 1.5%) 사전 알림 상태 추적 (중복 방지)
        [JsonIgnore]
        public bool WasTargetNearAlerted { get; set; } = false;

        [JsonIgnore]
        public bool WasStopNearAlerted { get; set; } = false;

        [JsonIgnore]
        public bool WasBuyNearAlerted { get; set; } = false;

        // [신규] 이전 진단 타점 보관 (손절/익절가 변동 감지용)
        [JsonIgnore]
        public decimal LastDiagnosedTargetPrice { get; set; } = 0m;

        [JsonIgnore]
        public decimal LastDiagnosedStopPrice { get; set; } = 0m;

        /// <summary>
        /// 해당 종목의 실시간 가격 도달 및 타점 변동 알림(토스트) 수신 거부(Mute) 여부 (영구 저장)
        /// </summary>
        public bool IsAlertMuted { get; set; } = false;

        /// <summary>
        /// 미니 캔들 차트용 최근 20일 일봉 데이터 캐시 (런타임 메모리 유지, 0-IO)
        /// </summary>
        [JsonIgnore]
        public List<DailyCandle> RecentCandles { get; set; }

        // --- 네이버 스크래핑 무결성 검증 필터 ---
        public bool IsPriceScrapeSuccess { get; set; } = true;
        public string ScrapeErrorMessage { get; set; } = string.Empty;
        public DateTime? LastScrapedTime { get; set; } = null;

        // --- AI 퀀트 권고 매수가 및 진입 타점 ---
        public decimal RecommendedBuyPrice { get; set; } = 0m;  // 1차 눌림목 권고 매수가
        public decimal SecondaryBuyPrice { get; set; } = 0m;    // 2차 분할/눌림목 권고 매수가 (물타기/추매 지지선)
        public decimal TargetStopPrice { get; set; } = 0m;       // 2차 방어선 / 손절 기준가
        public string EntryTimingBadge { get; set; } = "관망대기"; // 진입 판정 뱃지
        public string EntryTimingGuide { get; set; } = string.Empty; // 구체적 매수 가이드 문구

        // --- AI 퀀트 권고 매도(익절) 타점 & 청산 시나리오 ---
        public decimal RecommendedTargetPrice { get; set; } = 0m; // 1차 권고 목표가 (분할 익절선)
        public decimal SecondaryTargetPrice { get; set; } = 0m;   // 2차 최종 목표가 (슈팅/과열 청산선)
        public string ExitTimingBadge { get; set; } = "추세보유"; // 매도 판정 뱃지
        public string ExitTimingGuide { get; set; } = string.Empty; // 구체적 익절 가이드 문구

        // --- 정통 퀀트 우량주 8대 필터 요약 ---
        public string QuantBadge { get; set; } = "퀀트대기";
        public string QuantSummary { get; set; } = string.Empty;

        // 최종 AI 진단 결과
        public StockRiskDiagnosis LastDiagnosis { get; set; }

        [JsonIgnore]
        public decimal TotalBuyAmount => Quantity * BuyPrice;

        [JsonIgnore]
        public decimal TotalEvalAmount => Quantity * CurrentPrice;

        [JsonIgnore]
        public decimal ProfitAmount => (Quantity > 0 && BuyPrice > 0) ? (TotalEvalAmount - TotalBuyAmount) : 0m;

        [JsonIgnore]
        public decimal ProfitRate => (BuyPrice > 0) ? ((CurrentPrice - BuyPrice) / BuyPrice * 100m) : 0m;

        [JsonIgnore]
        public decimal WeightPercent { get; set; } = 0m;

        [JsonIgnore]
        public PositionGrade Grade => GradeHelper.CalculateGrade(FinalScore, Rsi, ChangeRate);
    }

    /// <summary>
    /// LLM 3축 리스크 평가 및 진단 DTO
    /// </summary>
    public class StockRiskDiagnosis
    {
        public string StockCode { get; set; } = string.Empty;
        public string ReutersCode { get; set; } = string.Empty;
        public string StockName { get; set; } = string.Empty;

        /// <summary>
        /// AI 6대 종합 등급 (S, A, B, C, D, F)
        /// </summary>
        public PositionGrade? Grade { get; set; }

        /// <summary>
        /// 1. 출처 신뢰도 (1~5점)
        /// </summary>
        public int SourceReliability { get; set; } = 3;

        /// <summary>
        /// 2. 정책/실적 직결도 (-5 ~ +5점)
        /// </summary>
        public int PolicyImpact { get; set; } = 0;

        /// <summary>
        /// 뉴스 팩트 감성 점수 (1~10점)
        /// </summary>
        public int NewsScore { get; set; } = 5;

        /// <summary>
        /// 차트 기술적 점수 (1~10점)
        /// </summary>
        public int ChartScore { get; set; } = 5;

        /// <summary>
        /// 수급·재무 점수 (1~10점)
        /// </summary>
        public int SupplyFinanceScore { get; set; } = 5;

        /// <summary>
        /// 손익비 안전 점수 (1~10점)
        /// </summary>
        public int RiskScore { get; set; } = 5;

        /// <summary>
        /// 최종 종합 점수 (1~10점)
        /// </summary>
        public int FinalScore { get; set; } = 5;

        /// <summary>
        /// 타이밍 가이드 코멘트
        /// </summary>
        public string TimingWarning { get; set; } = string.Empty;

        /// <summary>
        /// 3. 포지션 분류 (Group A: 반등시 손절, Group B: 관망/유지, Group C: 분할매수)
        /// </summary>
        public PositionGroup Group { get; set; } = PositionGroup.GroupB;

        /// <summary>
        /// 구체적 실행 권고 (예: "비중 30% 축소", "손절가 182,000원 설정", "관망")
        /// </summary>
        public string RecommendedAction { get; set; } = string.Empty;

        /// <summary>
        /// 추천 손절/방어선 기준가
        /// </summary>
        public decimal TargetCutPrice { get; set; } = 0m;

        /// <summary>
        /// 진단 상세 사유 및 대응 논리
        /// </summary>
        public string ReasonSummary { get; set; } = string.Empty;

        /// <summary>
        /// 진단 엔진 출처 (예: "Gemini AI (gemini-2.5-flash)" 또는 "자체 정량 룰 엔진")
        /// </summary>
        public string DiagnosisSource { get; set; } = string.Empty;

        /// <summary>
        /// 실제 뉴스·공시 근거 자료가 제공되어 Gemini 뉴스 점수가 산출되었는지 여부
        /// </summary>
        public bool HasNewsEvidence { get; set; } = false;

        /// <summary>
        /// 근거 자료 기반 Gemini 뉴스 점수 (자료 없음 시 null -> 화면에 '근거 없음' 표시)
        /// </summary>
        public int? GroundedNewsScore { get; set; } = null;

        public bool IsFallbackRule { get; set; } = false;

        public DateTime DiagnosedAt { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// 장전/장중 종합 시장 리스크 브리핑
    /// </summary>
    public class MarketBriefing
    {
        public OverallRiskLevel RiskLevel { get; set; } = OverallRiskLevel.Safe;
        public string Line1 { get; set; } = "시장 지표 및 글로벌 동향 수집 대기 중입니다.";
        public string Line2 { get; set; } = "AI 리스크 진단을 실행하여 맞춤 포지션 분석을 받아보세요.";
        public string Line3 { get; set; } = "비상 상황 발생 시 언제든 리스크 참모의 권고를 확인하세요.";
        public string GlobalIssuesSummary { get; set; } = string.Empty;
        public DateTime GeneratedAt { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// 암호화되어 로컬에 저장되는 포트폴리오 루트 데이터
    /// </summary>
    public class PortfolioData
    {
        public MarketRegion Market { get; set; } = MarketRegion.KR;
        public List<StockHoldingItem> Items { get; set; } = new List<StockHoldingItem>();
        public MarketBriefing LastBriefing { get; set; } = new MarketBriefing();
        /// <summary>
        /// 마지막 수동 [AI 참모 진단] 클릭 시 생성된 다각도 종합 코칭 결과 (팝업 닫은 뒤 다시 보기용)
        /// </summary>
        public GateHelper.StockAdvisor.Services.PortfolioCoachingResult LastCoaching { get; set; } = null;

        // 2단계 KB증권 Open API 대비 인증 필드 (DPAPI 암호화 보관)
        public string KbAppKey { get; set; } = string.Empty;
        public string KbAppSecret { get; set; } = string.Empty;
        public string KbAccountNumber { get; set; } = string.Empty;

        // 자동 동기화 옵션 (시세 동기화 전용 — AI 진단은 수동 클릭 전용)
        public bool AutoPriceSyncEnabled { get; set; } = false;
        public int PriceSyncIntervalMinutes { get; set; } = 5;

        // 보유 종목 목표가/손절가 도달 시 실시간 토스트 알림 활성화 (기본 true)
        public bool EnablePriceTouchAlert { get; set; } = true;

        // 주도주 매수 레이더 종목(관심 미등록 포함)이 AI 권고 매수가 도달 시 자동 토스트 알림 활성화 (기본 true)
        public bool EnableLeaderRadarAutoAlert { get; set; } = true;

        // 백그라운드·텔레그램 알림 시 현재 개장 중인 시장(KR/US)으로 자동 전환 (기본 true)
        public bool EnableAutoMarketSwitchForAlerts { get; set; } = true;

        // 시세감지 주기마다 미등록 매수추천 주도주 자동 등록 + 매수금지 관심종목 자동 제외 (기본 false — 수동 방식 유지)
        public bool EnableAutoWatchlistReconcile { get; set; } = false;

        // 계좌 보유 현금 (예수금, 원 단위 - 현금 vs 주식 비중 차트 분석용)
        public decimal DepositCash { get; set; } = 0m;

        // 스마트폰 실시간 푸시 알림 설정 (텔레그램 봇)
        public bool EnableMobilePushAlert { get; set; } = false;
        public string TelegramBotToken { get; set; } = string.Empty;
        public string TelegramChatId { get; set; } = string.Empty;

        // 하락장(공포 34.5℃ 미만) 방어 및 반등 재진입(35.5℃ 이상 회복) 시그널 추적
        public bool WasInFearMarket { get; set; } = false;
        public string LastReEntryAlertDate { get; set; } = string.Empty;

        // 주도주 레이더 · 일괄관리 공통 필터 설정 (재실행 시 유지)
        public bool RadarExcludeEtf { get; set; } = true;
        public bool RadarUseMaxPrice { get; set; } = false;
        public string RadarMaxPriceMan { get; set; } = "30";

        // 상단 시장뉴스 / 글로벌 매크로 수집 활성화 여부 (OFF 시 네트워크 요청 0건)
        public bool EnableMarketNews { get; set; } = true;

        /// <summary>
        /// [Muse CB] 손절 청산 종목별 재진입 대기 기록 (전량 청산 후 당일 재등록 시에도 유지)
        /// </summary>
        public Dictionary<string, StopLossCooldownRecord> StopLossCooldowns { get; set; } = new Dictionary<string, StopLossCooldownRecord>(StringComparer.OrdinalIgnoreCase);
    }

    public class StopLossCooldownRecord
    {
        public string StopLossDate { get; set; } = string.Empty;
        public decimal StopLossPrice { get; set; } = 0m;
    }

    public enum ToastAlertType
    {
        TargetHit,      // 목표가 도달 (익절 권고)
        StopHit,        // 손절 방어선 터치/이탈 (리스크 관리 권고)
        BuyHit,         // ★ 적정 매수가 도달 (관심종목 1차 진입 / 보유종목 추가매수)
        TargetNear,     // [신규] 목표가 1.5% 이내 도달 임박 (분할 익절 준비)
        StopNear,       // [신규] 손절가 1.5% 이내 접근 임박 (리스크 방어 경고)
        BuyNear,        // [신규] 관심종목 매수가 1.5% 이내 접근 임박 (분할 매수 준비)
        TargetChanged,        // [신규] 앱주문 종목 익절가 변경 감지 (MTS/HTS 정정 권고)
        StopChanged,          // [신규] 앱주문 종목 손절가 변경 감지 (MTS/HTS 정정 권고)
        WatchlistReconciled,  // [Muse BL] 시세감지 관심종목 자동 정리 요약 알림
        ReservedBuyCancel     // [Muse BL] 매수추천 탈락에 따른 HTS 예약매수 취소 검토 알림
    }

    /// <summary>
    /// 목표가/손절가/적정매수가 도달 알림 이력 항목 (메모리 전용, 0B 디스크 I/O)
    /// </summary>
    public class StockAlertLogItem
    {
        public DateTime AlertTime { get; set; } = DateTime.Now;
        public string StockCode { get; set; } = string.Empty;
        public string ReutersCode { get; set; } = string.Empty;
        public string StockName { get; set; } = string.Empty;
        public ToastAlertType AlertType { get; set; } = ToastAlertType.TargetHit;
        public decimal CurrentPrice { get; set; } = 0m;
        public decimal TriggerPrice { get; set; } = 0m;
        public decimal ChangeRate { get; set; } = 0m;
        public string Message { get; set; } = string.Empty;
        public string SubText { get; set; } = string.Empty;
        public bool IsRead { get; set; } = false;
    }

    /// <summary>
    /// 정통 퀀트 조건식 개별 검증 항목
    /// </summary>
    public class QuantFilterItem
    {
        public string Id { get; set; } = string.Empty;       // E, C, D, F, G, H, I, B
        public string Name { get; set; } = string.Empty;     // 시가총액, ROE, 부채비율 등
        public string Criteria { get; set; } = string.Empty; // 10% 이상, 150% 이하 등
        public string ActualValue { get; set; } = "-";       // 19.09% 등
        public bool IsPassed { get; set; } = false;
        public string Description { get; set; } = string.Empty;
    }

    /// <summary>
    /// 정통 퀀트 8대 황금 필터 종합 분석 결과
    /// </summary>
    public class QuantAnalysisResult
    {
        public string StockCode { get; set; } = string.Empty;
        public string ReutersCode { get; set; } = string.Empty;
        public string StockName { get; set; } = string.Empty;
        public decimal CurrentPrice { get; set; } = 0m;
        public string MarketCapText { get; set; } = "-";
        public decimal Roe { get; set; } = 0m;
        public decimal OperatingMargin { get; set; } = 0m;
        public decimal DebtRatio { get; set; } = 0m;
        public decimal Per { get; set; } = 0m;
        public decimal Pbr { get; set; } = 0m;
        public decimal DividendYield { get; set; } = 0m;
        public decimal ForeignRate { get; set; } = 0m;
        public decimal Rsi { get; set; } = 0m;

        public int PassCount { get; set; } = 0;
        public int TotalCount { get; set; } = 8;
        public string QuantGradeBadge { get; set; } = "보통";
        public List<QuantFilterItem> Items { get; set; } = new List<QuantFilterItem>();

        public decimal PassPercent => (TotalCount > 0) ? ((decimal)PassCount / TotalCount * 100m) : 0m;

        // 증권사 애널리스트 컨센서스 (순수 참고용 — 매수추천·점수 판정 로직 미반영)
        public decimal ConsensusTargetPrice { get; set; } = 0m;
        public decimal ConsensusRecommMean { get; set; } = 0m;
        public string ConsensusDate { get; set; } = string.Empty;
    }

    /// <summary>
    /// UI 표시 전 모든 이모지 및 특수기호 난립을 차단하고 단정하게 정돈하는 헬퍼
    /// </summary>
    public static class TextCleanHelper
    {
        private static readonly Regex EmojiRegex = new Regex(@"[\uD800-\uDBFF][\uDC00-\uDFFF]|[\u2600-\u27BF]|[\u2300-\u23FF]|[\uFE00-\uFE0F]", RegexOptions.Compiled);

        public static string StripEmoji(string input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;
            return EmojiRegex.Replace(input, "").Trim();
        }
    }

    /// <summary>
    /// AI 참모가 내리는 최종 투자 행동 판정 열거형
    /// </summary>
    public enum ActionVerdictType
    {
        AvoidOrReduce,   // 🔴 매수 금지 / 비중 축소 (역배열, C/F등급, 지뢰 악재)
        SharpDropAlert,  // 🟠 급락 주의 (당일 -4% 초과 급락, 떨어지는 칼날 진입 보류)
        TakeProfit,      // 🔵 추격매수 금지 / 분할 익절 (RSI 68+ 과열 슈팅)
        HoldOrWatch,     // 🟡 관망 대기 / 지지선 확인 대기 (중립 B등급, 방향성 탐색)
        OversoldBounce,  // 🟢 과매도 반등 (RSI 36.5 이하 + 20일 지지선 안착 역발상 분할 매수)
        BuyEntry         // 🟢 적극 분할 매수 진입 유효 (A등급/우량 B등급, 20일선 눌림목 안착)
    }

}
