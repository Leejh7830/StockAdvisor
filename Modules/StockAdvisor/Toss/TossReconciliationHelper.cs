using System;
using System.Collections.Generic;
using System.Linq;
using GateHelper.StockAdvisor.Models;

namespace GateHelper.StockAdvisor.Toss
{
    public enum TossDiffStatus
    {
        Match,      // 수량·평단가 일치
        Diff,       // 수량 또는 평단가 차이
        TossOnly,   // 토스 계좌에만 보유 (로컬 미보유/관심)
        LocalOnly   // [Muse CW-4] 토스에 없는 로컬 보유 종목
    }

    public class TossHoldingDiffItem
    {
        public TossDiffStatus Status { get; set; }
        public string MarketCountry { get; set; } = "KR";
        public string Symbol { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public decimal TossQuantity { get; set; }
        public int LocalQuantity { get; set; }
        public decimal TossAvgPrice { get; set; }
        public decimal LocalAvgPrice { get; set; }
        public decimal LastPrice { get; set; }
        public decimal ProfitLoss { get; set; }
        public decimal ProfitRate { get; set; }

        public string StatusLabel
        {
            get
            {
                switch (Status)
                {
                    case TossDiffStatus.Match: return "✅ 일치";
                    case TossDiffStatus.Diff: return "⚠ 수량/평단 차이";
                    case TossDiffStatus.TossOnly: return "🟦 토스만 보유";
                    case TossDiffStatus.LocalOnly: return "🟧 로컬만 보유(토스 없음)";
                    default: return "-";
                }
            }
        }
    }

    public class TossConditionalCoverageReport
    {
        public List<TossConditionalOrderSummary> ExpiringSoonOrders { get; set; } = new List<TossConditionalOrderSummary>();
        public List<TossHoldingItem> UnprotectedHoldings { get; set; } = new List<TossHoldingItem>();
    }

    public class TossSyncApplyResult
    {
        public int AddedCount { get; set; }
        public int UpdatedCount { get; set; }
        public int LocalOnlyPreservedCount { get; set; }
        public bool CashUpdated { get; set; }
    }

    /// <summary>
    /// 토스 실잔고 vs 로컬 포트폴리오 대조·반영 및 조건주문 만료/미보호 점검 헬퍼 (순수 로직, 테스트 가능)
    /// </summary>
    public static class TossReconciliationHelper
    {
        public static string NormalizeSymbol(string symbol, string marketCountry)
        {
            string s = (symbol ?? string.Empty).Trim().ToUpperInvariant();
            if (string.Equals(marketCountry, "KR", StringComparison.OrdinalIgnoreCase))
            {
                return s.TrimStart('0');
            }
            return s;
        }

        /// <summary>
        /// [Muse CW-4] 토스 보유 종목과 로컬 보유 종목을 대조해 일치/차이/토스만/로컬만(토스에 없는 로컬 보유)을 모두 분류한다.
        /// </summary>
        public static List<TossHoldingDiffItem> CompareHoldings(
            IEnumerable<TossHoldingItem> tossHoldings,
            IEnumerable<StockHoldingItem> localItems,
            MarketRegion market)
        {
            string targetMkt = market == MarketRegion.US ? "US" : "KR";
            var tossList = (tossHoldings ?? Enumerable.Empty<TossHoldingItem>())
                .Where(h => h != null && h.Quantity > 0m && string.Equals(h.MarketCountry, targetMkt, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var localHoldings = (localItems ?? Enumerable.Empty<StockHoldingItem>())
                .Where(x => x != null && x.Quantity > 0)
                .ToList();

            var localMap = new Dictionary<string, StockHoldingItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var l in localHoldings)
            {
                string key = NormalizeSymbol(l.StockCode, targetMkt);
                if (!string.IsNullOrEmpty(key) && !localMap.ContainsKey(key))
                {
                    localMap[key] = l;
                }
            }

            var matchedLocalKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var diffs = new List<TossHoldingDiffItem>();

            foreach (var th in tossList)
            {
                string key = NormalizeSymbol(th.Symbol, targetMkt);
                if (localMap.TryGetValue(key, out var lh))
                {
                    matchedLocalKeys.Add(key);
                    decimal priceTol = market == MarketRegion.US ? 0.01m : 1m;
                    bool qtySame = th.Quantity == lh.Quantity;
                    bool priceSame = Math.Abs(th.AveragePurchasePrice - lh.BuyPrice) <= priceTol;

                    diffs.Add(new TossHoldingDiffItem
                    {
                        Status = (qtySame && priceSame) ? TossDiffStatus.Match : TossDiffStatus.Diff,
                        MarketCountry = targetMkt,
                        Symbol = th.Symbol,
                        Name = string.IsNullOrWhiteSpace(th.Name) ? lh.StockName : th.Name,
                        TossQuantity = th.Quantity,
                        LocalQuantity = lh.Quantity,
                        TossAvgPrice = th.AveragePurchasePrice,
                        LocalAvgPrice = lh.BuyPrice,
                        LastPrice = th.LastPrice,
                        ProfitLoss = th.ProfitLoss,
                        ProfitRate = th.ProfitRate
                    });
                }
                else
                {
                    diffs.Add(new TossHoldingDiffItem
                    {
                        Status = TossDiffStatus.TossOnly,
                        MarketCountry = targetMkt,
                        Symbol = th.Symbol,
                        Name = th.Name,
                        TossQuantity = th.Quantity,
                        LocalQuantity = 0,
                        TossAvgPrice = th.AveragePurchasePrice,
                        LocalAvgPrice = 0m,
                        LastPrice = th.LastPrice,
                        ProfitLoss = th.ProfitLoss,
                        ProfitRate = th.ProfitRate
                    });
                }
            }

            // 토스에 없는 로컬 보유 종목 (CW-4)
            foreach (var lh in localHoldings)
            {
                string key = NormalizeSymbol(lh.StockCode, targetMkt);
                if (!matchedLocalKeys.Contains(key))
                {
                    diffs.Add(new TossHoldingDiffItem
                    {
                        Status = TossDiffStatus.LocalOnly,
                        MarketCountry = targetMkt,
                        Symbol = lh.StockCode,
                        Name = lh.StockName,
                        TossQuantity = 0m,
                        LocalQuantity = lh.Quantity,
                        TossAvgPrice = 0m,
                        LocalAvgPrice = lh.BuyPrice,
                        LastPrice = lh.CurrentPrice,
                        ProfitLoss = (lh.CurrentPrice - lh.BuyPrice) * lh.Quantity,
                        ProfitRate = lh.BuyPrice > 0m ? Math.Round((lh.CurrentPrice - lh.BuyPrice) / lh.BuyPrice * 100m, 2) : 0m
                    });
                }
            }

            return diffs;
        }

        /// <summary>
        /// [Muse CW-3] 만료 임박 조건주문(기본 7일 이내) 및 활성 조건주문이 없는 보유 종목을 점검한다.
        /// </summary>
        public static TossConditionalCoverageReport CheckConditionalOrderCoverage(
            IEnumerable<TossHoldingItem> tossHoldings,
            IEnumerable<TossConditionalOrderSummary> openConditionalOrders,
            DateTime today,
            int warnDays = 7)
        {
            var report = new TossConditionalCoverageReport();
            var openList = (openConditionalOrders ?? Enumerable.Empty<TossConditionalOrderSummary>())
                .Where(c => c != null && !string.Equals(c.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(c.Status, "EXPIRED", StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var c in openList)
            {
                if (c.IsExpiringSoon(today, warnDays))
                {
                    report.ExpiringSoonOrders.Add(c);
                }
            }

            var protectedSymbols = new HashSet<string>(
                openList.Select(c => $"{c.Market}:{NormalizeSymbol(c.Symbol, c.Market)}"),
                StringComparer.OrdinalIgnoreCase);

            foreach (var h in (tossHoldings ?? Enumerable.Empty<TossHoldingItem>()).Where(x => x != null && x.Quantity > 0m))
            {
                string key = $"{h.MarketCountry}:{NormalizeSymbol(h.Symbol, h.MarketCountry)}";
                if (!protectedSymbols.Contains(key))
                {
                    report.UnprotectedHoldings.Add(h);
                }
            }

            return report;
        }

        /// <summary>
        /// 사용자 명시 승인 시에만 토스 잔고·예수금을 로컬 포트폴리오에 반영한다.
        /// - 로컬 관심종목(Quantity==0), 목표가, 손절가, EntryStrategy, Memo 보존
        /// - 토스에 없는 로컬 보유 종목(LOCAL_ONLY)은 자동 삭제하지 않고 그대로 보존(건수만 반환)
        /// </summary>
        public static TossSyncApplyResult ApplySyncToPortfolio(
            PortfolioData portfolio,
            IEnumerable<TossHoldingItem> tossHoldings,
            decimal? tossCashBuyingPower,
            MarketRegion market,
            bool syncCash)
        {
            var res = new TossSyncApplyResult();
            if (portfolio == null) return res;
            if (portfolio.Items == null) portfolio.Items = new List<StockHoldingItem>();

            string targetMkt = market == MarketRegion.US ? "US" : "KR";
            var tossList = (tossHoldings ?? Enumerable.Empty<TossHoldingItem>())
                .Where(h => h != null && h.Quantity > 0m && string.Equals(h.MarketCountry, targetMkt, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var tossKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var th in tossList)
            {
                string norm = NormalizeSymbol(th.Symbol, targetMkt);
                tossKeys.Add(norm);

                int intQty = (int)Math.Floor(th.Quantity);
                if (intQty <= 0) continue; // 소수점 전용 1주 미만은 정수 보유 모델에 무리하게 0으로 덮어쓰지 않음

                var existing = portfolio.Items.FirstOrDefault(x => NormalizeSymbol(x.StockCode, targetMkt) == norm);
                if (existing != null)
                {
                    if (existing.Quantity != intQty || existing.BuyPrice != th.AveragePurchasePrice)
                    {
                        existing.Quantity = intQty;
                        existing.BuyPrice = th.AveragePurchasePrice;
                        if (th.LastPrice > 0m) existing.CurrentPrice = th.LastPrice;
                        res.UpdatedCount++;
                    }
                }
                else
                {
                    portfolio.Items.Add(new StockHoldingItem
                    {
                        StockCode = th.Symbol,
                        StockName = string.IsNullOrWhiteSpace(th.Name) ? th.Symbol : th.Name,
                        Quantity = intQty,
                        BuyPrice = th.AveragePurchasePrice,
                        CurrentPrice = th.LastPrice > 0m ? th.LastPrice : th.AveragePurchasePrice
                    });
                    res.AddedCount++;
                }
            }

            // 토스에 없는 로컬 보유 종목은 자동 삭제하지 않고 카운트만 집계 (CW-4)
            res.LocalOnlyPreservedCount = portfolio.Items.Count(x =>
                x != null && x.Quantity > 0 && !tossKeys.Contains(NormalizeSymbol(x.StockCode, targetMkt)));

            if (syncCash && tossCashBuyingPower.HasValue && tossCashBuyingPower.Value >= 0m)
            {
                portfolio.DepositCash = tossCashBuyingPower.Value;
                res.CashUpdated = true;
            }

            return res;
        }
    }
}
