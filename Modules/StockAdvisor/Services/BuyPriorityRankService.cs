using System;
using System.Collections.Generic;
using System.Linq;
using GateHelper.StockAdvisor.Models;

namespace GateHelper.StockAdvisor.Services
{
    public class BuyPriorityRankInfo
    {
        public string StockCode { get; set; } = string.Empty;
        public string StockName { get; set; } = string.Empty;
        public bool IsHeld { get; set; } = false;
        public int Rank { get; set; } = 0;
        public int CandidateCount { get; set; } = 0;
        public decimal PriorityScore { get; set; } = 0m;
        public decimal? EntryGapPct { get; set; }
        public int FinalScore { get; set; }
        public int LandminePriority { get; set; }
        public string LandmineLabel { get; set; } = string.Empty;
        public int SupplyPriority { get; set; }
        public string SupplyLabel { get; set; } = string.Empty;
        public decimal Rsi { get; set; }
        public int RiskScore { get; set; }
        public decimal EntryScore { get; set; }
        public decimal LandmineBonus { get; set; }
        public decimal RsiPenalty { get; set; }
        public string ReasonSummary { get; set; } = string.Empty;
    }

    /// <summary>
    /// [Muse BN] 매수추천(CanBuy) 종목 자동 우선순위 순번·근거 산출 엔진 (표시·정렬 전용, 판정·점수 가중치 불변).
    /// - AI 진단은 순위 계산에 0% 미사용(해설 전용 유지)
    /// - 업종 중복은 종목명 키워드 추정 오분류("기타 업종" 편중) 방지를 위해 미반영
    /// - 수급·손익비는 종합점수 이중 반영 방지를 위해 동점 가르기(tie-breaker)로만 사용
    /// </summary>
    public static class BuyPriorityRankService
    {
        public const string RankRuleVersion = "rank-v1.0";

        public static string NormalizeCode(string code)
        {
            string trimmed = (code ?? string.Empty).Trim();
            string noZero = trimmed.TrimStart('0');
            return string.IsNullOrEmpty(noZero) ? trimmed : noZero;
        }

        public static Dictionary<string, BuyPriorityRankInfo> RankCandidates(IEnumerable<StockHoldingItem> items)
        {
            var result = new Dictionary<string, BuyPriorityRankInfo>(StringComparer.OrdinalIgnoreCase);
            if (items == null) return result;

            var scored = new List<BuyPriorityRankInfo>();
            foreach (var item in items)
            {
                if (item == null || item.IsLongTermEtf || MarketLeaderRadarService.IsEtfStock(item.StockName)) continue;
                var verdict = StockVerdictHelper.Evaluate(item);
                if (!verdict.CanBuy) continue;

                scored.Add(EvaluateCandidate(item));
            }

            if (scored.Count == 0) return result;

            var ordered = scored
                .OrderByDescending(x => x.PriorityScore)
                .ThenByDescending(x => x.SupplyPriority)
                .ThenByDescending(x => x.RiskScore)
                .ThenBy(x => x.EntryGapPct ?? 999m)
                .ThenBy(x => x.StockName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            int total = ordered.Count;
            for (int i = 0; i < total; i++)
            {
                var info = ordered[i];
                info.Rank = i + 1;
                info.CandidateCount = total;
                info.ReasonSummary = BuildReasonSummary(info);
                string key = NormalizeCode(info.StockCode);
                if (!string.IsNullOrEmpty(key) && !result.ContainsKey(key))
                {
                    result[key] = info;
                }
            }

            return result;
        }

        public static BuyPriorityRankInfo EvaluateCandidate(StockHoldingItem item)
        {
            decimal? entryGapPct = null;
            decimal entryScore = 0m;
            if (item.RecommendedBuyPrice > 0m && item.CurrentPrice > 0m)
            {
                entryGapPct = Math.Round((item.CurrentPrice - item.RecommendedBuyPrice) / item.RecommendedBuyPrice * 100m, 2);
                decimal g = entryGapPct.Value;
                if (g <= 0m) entryScore = 20m;
                else if (g <= 1.5m) entryScore = 14m;
                else if (g <= 3.0m) entryScore = 6m;
                else entryScore = Math.Max(-10m, Math.Round(-2m * (g - 3.0m), 2));
            }

            int landminePrio = LandmineHelper.GetLandminePriority(item);
            string landmineLabel = LandmineHelper.GetSimplifiedBadge(item).Text;
            // 우수(4)=+15, 안전(3)=+8, 주의(2)=0 -> 우수 vs 주의(+15)가 점수 1점(10) 차이를 역전하되 2점(20) 차이는 유지
            decimal landmineBonus = landminePrio >= 4 ? 15m : (landminePrio == 3 ? 8m : 0m);

            decimal rsiPenalty = 0m;
            if (item.Rsi > 65m) rsiPenalty = -12m;
            else if (item.Rsi > 60m) rsiPenalty = -7m;
            else if (item.Rsi > 55m) rsiPenalty = -3m;

            int supplyPrio = SupplyHelper.GetSupplyPriority(item);
            string supplyLabel = SupplyHelper.GetSupplyInfo(item).Text;

            decimal totalScore = Math.Round((item.FinalScore * 10m) + landmineBonus + entryScore + rsiPenalty, 2);

            return new BuyPriorityRankInfo
            {
                StockCode = item.StockCode ?? string.Empty,
                StockName = item.StockName ?? string.Empty,
                IsHeld = item.Quantity > 0,
                FinalScore = item.FinalScore,
                PriorityScore = totalScore,
                EntryGapPct = entryGapPct,
                EntryScore = entryScore,
                LandminePriority = landminePrio,
                LandmineLabel = landmineLabel,
                LandmineBonus = landmineBonus,
                SupplyPriority = supplyPrio,
                SupplyLabel = supplyLabel,
                Rsi = item.Rsi,
                RiskScore = item.RiskScore,
                RsiPenalty = rsiPenalty
            };
        }

        private static string BuildReasonSummary(BuyPriorityRankInfo info)
        {
            string kindTag = info.IsHeld ? "추매" : "신규";
            string gapStr = info.EntryGapPct.HasValue
                ? $"진입가 {info.EntryGapPct.Value:+0.0;-0.0;0.0}%"
                : "진입가 미산출";
            string rsiStr = info.Rsi > 0m ? $"RSI {info.Rsi:F0}" : "RSI -";
            return $"{kindTag} · {info.FinalScore}점·{info.LandmineLabel}·{gapStr}·{info.SupplyLabel}·{rsiStr}";
        }
    }
}
