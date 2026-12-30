using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using GateHelper.StockAdvisor.Models;
using Newtonsoft.Json;

namespace GateHelper.StockAdvisor.Toss
{
    public class TossGuardCheckResult
    {
        public bool Allowed { get; set; }
        public string BlockReason { get; set; } = string.Empty;

        public static TossGuardCheckResult Pass() => new TossGuardCheckResult { Allowed = true };
        public static TossGuardCheckResult Block(string reason) => new TossGuardCheckResult { Allowed = false, BlockReason = reason ?? "주문 차단" };
    }

    public class TossOrderLedgerEntry
    {
        [JsonProperty("ts")]
        public string Timestamp { get; set; } = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
        [JsonProperty("action")]
        public string Action { get; set; } = string.Empty; // BUY_SUBMIT, ORDER_CANCEL, OCO_CREATE, OCO_MODIFY, OCO_DELETE, SELL_LIQUIDATE
        [JsonProperty("client_order_id")]
        public string ClientOrderId { get; set; } = string.Empty;
        [JsonProperty("order_id")]
        public string OrderId { get; set; } = string.Empty;
        [JsonProperty("conditional_order_id")]
        public string ConditionalOrderId { get; set; } = string.Empty;
        [JsonProperty("prev_conditional_order_id")]
        public string PrevConditionalOrderId { get; set; } = string.Empty;
        [JsonProperty("market")]
        public string Market { get; set; } = "KR";
        [JsonProperty("symbol")]
        public string Symbol { get; set; } = string.Empty;
        [JsonProperty("side")]
        public string Side { get; set; } = string.Empty;
        [JsonProperty("qty")]
        public decimal Quantity { get; set; }
        [JsonProperty("price")]
        public decimal Price { get; set; }
        [JsonProperty("notional")]
        public decimal Notional { get; set; }
        [JsonProperty("status")]
        public string Status { get; set; } = string.Empty;
        [JsonProperty("note")]
        public string Note { get; set; } = string.Empty;
    }

    /// <summary>
    /// [Muse CV-2/CV-3/CW-2/CY] 토스 1단계 호가단위 정렬, 손절 지정가 버퍼, 하드 한도 가드,
    /// 급락 갭 미체결 감지, 로컬 주문 원장(_meta/toss_order_ledger.jsonl) 순수 헬퍼.
    /// </summary>
    public static class TossOrderGuardHelper
    {
        public const string LedgerFileName = "toss_order_ledger.jsonl";
        public const decimal DefaultStopLossBufferPct = 0.5m;
        public const decimal MinStopLossBufferPct = 0.0m;
        public const decimal MaxStopLossBufferPct = 2.0m;

        public static string GetLedgerFilePath() => Path.Combine(Util.MetaFolder, LedgerFileName);

        /// <summary>
        /// 멱등성 키(clientOrderId) 생성: 영숫자·하이픈만 사용, 최대 36자 준수
        /// </summary>
        public static string GenerateClientOrderId(string prefix = "sa")
        {
            string cleanPrefix = string.IsNullOrWhiteSpace(prefix) ? "sa" : new string(prefix.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            if (cleanPrefix.Length > 8) cleanPrefix = cleanPrefix.Substring(0, 8);
            string ts = DateTime.UtcNow.ToString("yyMMddHHmmss");
            string rand = Guid.NewGuid().ToString("N").Substring(0, 10);
            string id = $"{cleanPrefix}-{ts}-{rand}";
            return id.Length > 36 ? id.Substring(0, 36) : id;
        }

        /// <summary>
        /// 시장별 호가단위 반환 (KRX 현행 호가단위 + ETF 5원 예외, US $1 기준 0.01/0.0001)
        /// </summary>
        public static decimal GetTickSize(decimal price, MarketRegion market, bool isKrEtf = false)
        {
            if (market == MarketRegion.US)
            {
                return price < 1m ? 0.0001m : 0.01m;
            }

            if (isKrEtf && price >= 2000m) return 5m;
            if (price < 2000m) return 1m;
            if (price < 5000m) return 5m;
            if (price < 20000m) return 10m;
            if (price < 50000m) return 50m;
            if (price < 200000m) return 100m;
            if (price < 500000m) return 500m;
            return 1000m;
        }

        /// <summary>
        /// 가격을 시장 호가단위에 맞게 정렬 (roundDown=true 시 내림, false 시 반올림)
        /// </summary>
        public static decimal AlignTickPrice(decimal price, MarketRegion market, bool isKrEtf = false, bool roundDown = true)
        {
            if (price <= 0m) return 0m;
            decimal tick = GetTickSize(price, market, isKrEtf);
            decimal units = price / tick;
            decimal aligned = roundDown ? Math.Floor(units) * tick : Math.Round(units, 0, MidpointRounding.AwayFromZero) * tick;
            if (aligned <= 0m) aligned = tick;
            return market == MarketRegion.US
                ? Math.Round(aligned, price < 1m ? 4 : 2, MidpointRounding.AwayFromZero)
                : Math.Floor(aligned);
        }

        /// <summary>
        /// [Muse CW-2] 손절 지정가 버퍼 계산: 손절 트리거가 대비 bufferPct%(기본 0.5%) 하향 후 호가단위 정렬.
        /// bufferPct > 0인데 호가단위 반올림으로 트리거가와 같아지면 최소 1호가 하향 보정.
        /// </summary>
        public static decimal CalculateStopLimitOrderPrice(decimal stopTriggerPrice, decimal bufferPct, MarketRegion market, bool isKrEtf = false)
        {
            if (stopTriggerPrice <= 0m) return 0m;
            decimal clampedPct = Math.Max(MinStopLossBufferPct, Math.Min(MaxStopLossBufferPct, bufferPct));
            decimal alignedTrigger = AlignTickPrice(stopTriggerPrice, market, isKrEtf, roundDown: true);
            if (clampedPct <= 0m) return alignedTrigger;

            decimal raw = alignedTrigger * (1m - (clampedPct / 100m));
            decimal aligned = AlignTickPrice(raw, market, isKrEtf, roundDown: true);

            if (aligned >= alignedTrigger)
            {
                decimal tick = GetTickSize(alignedTrigger, market, isKrEtf);
                decimal oneTickDown = alignedTrigger - tick;
                if (oneTickDown > 0m)
                {
                    aligned = AlignTickPrice(oneTickDown, market, isKrEtf, roundDown: true);
                }
            }
            return aligned;
        }

        /// <summary>
        /// 토스 공식 OCO 제약 검증: first.triggerPrice > 현재가 > second.triggerPrice, 지정가 필수
        /// </summary>
        public static TossGuardCheckResult ValidateOcoPrices(
            decimal currentPrice,
            decimal takeProfitTrigger,
            decimal takeProfitOrder,
            decimal stopLossTrigger,
            decimal stopLossOrder,
            decimal quantity)
        {
            if (quantity <= 0m) return TossGuardCheckResult.Block("OCO 수량은 1주 이상이어야 합니다.");
            if (currentPrice <= 0m) return TossGuardCheckResult.Block("현재가를 먼저 조회해 주세요.");
            if (takeProfitTrigger <= currentPrice)
                return TossGuardCheckResult.Block($"익절 감시가({takeProfitTrigger})는 현재가({currentPrice})보다 높아야 합니다.");
            if (stopLossTrigger >= currentPrice)
                return TossGuardCheckResult.Block($"손절 감시가({stopLossTrigger})는 현재가({currentPrice})보다 낮아야 합니다.");
            if (takeProfitOrder <= 0m || stopLossOrder <= 0m)
                return TossGuardCheckResult.Block("OCO는 지정가(LIMIT) 전용이므로 익절·손절 주문가격이 모두 필요합니다.");
            if (stopLossOrder > stopLossTrigger)
                return TossGuardCheckResult.Block("손절 주문가격은 손절 감시가 이하여야 합니다.");

            return TossGuardCheckResult.Pass();
        }

        /// <summary>
        /// [Muse CV-3 / CY] 긴급 정지 스위치 + 종목당 1회 상한 + 일일 매수 총액/횟수 하드 가드레일 검증
        /// </summary>
        public static TossGuardCheckResult ValidateOrderGuard(
            bool killSwitchUnlocked,
            TossApiConfig config,
            MarketRegion market,
            string side,
            decimal quantity,
            decimal estimatedPrice,
            decimal todayBuyNotional,
            int todayOrderCount)
        {
            if (!killSwitchUnlocked)
                return TossGuardCheckResult.Block("🛑 주문 긴급 정지가 잠겨 있습니다. 폼 상단의 [주문 허용] 스위치를 켠 뒤 다시 시도하세요.");

            if (config == null)
                return TossGuardCheckResult.Block("토스 API 설정이 로드되지 않았습니다.");

            if (quantity <= 0m)
                return TossGuardCheckResult.Block("주문 수량은 1주 이상이어야 합니다.");

            if (todayOrderCount >= config.MaxDailyOrderCount)
                return TossGuardCheckResult.Block($"일일 최대 주문 횟수 상한({config.MaxDailyOrderCount}회)에 도달했습니다.");

            bool isBuy = string.Equals(side, "BUY", StringComparison.OrdinalIgnoreCase);
            decimal notional = quantity * Math.Max(0m, estimatedPrice);

            if (isBuy)
            {
                decimal maxSingle = market == MarketRegion.US ? config.MaxOrderAmountUs : config.MaxOrderAmountKr;
                decimal maxDaily = market == MarketRegion.US ? config.MaxDailyBuyAmountUs : config.MaxDailyBuyAmountKr;
                string unit = market == MarketRegion.US ? "$" : "원";

                if (notional > maxSingle)
                    return TossGuardCheckResult.Block($"1회 주문금액({notional:N2}{unit})이 종목당 1회 상한({maxSingle:N2}{unit})을 초과했습니다.");

                if (todayBuyNotional + notional > maxDaily)
                    return TossGuardCheckResult.Block($"금일 누적 매수금액({todayBuyNotional + notional:N2}{unit})이 일일 상한({maxDaily:N2}{unit})을 초과합니다.");
            }

            return TossGuardCheckResult.Pass();
        }

        /// <summary>
        /// [Muse CW-2] 급락 갭으로 손절 지정가 주문이 미체결 상태로 방치된 경우 즉시 감지
        /// </summary>
        public static (bool IsGapUnfilled, string AlertMessage) DetectUnfilledStopLossGap(
            TossOrderSummary stopOrder,
            decimal currentPrice)
        {
            if (stopOrder == null || currentPrice <= 0m) return (false, string.Empty);
            if (!string.Equals(stopOrder.Side, "SELL", StringComparison.OrdinalIgnoreCase)) return (false, string.Empty);

            bool isOpen = string.Equals(stopOrder.Status, "PENDING", StringComparison.OrdinalIgnoreCase)
                          || string.Equals(stopOrder.Status, "PARTIAL_FILLED", StringComparison.OrdinalIgnoreCase);
            if (!isOpen) return (false, string.Empty);

            if (stopOrder.Price.HasValue && stopOrder.Price.Value > 0m && currentPrice < stopOrder.Price.Value)
            {
                decimal remain = Math.Max(0m, stopOrder.Quantity - stopOrder.FilledQuantity);
                string msg = $"🚨 [토스 손절 미체결 갭 경고] {stopOrder.Symbol} 현재가({currentPrice})가 손절 지정가({stopOrder.Price.Value}) 아래로 하락해 잔량 {remain:0.####}주가 미체결 상태입니다. 즉시 토스 앱 또는 폼에서 시장가 청산을 확인하세요!";
                return (true, msg);
            }
            return (false, string.Empty);
        }

        /// <summary>
        /// 로컬 주문 원장 기록 (_meta/toss_order_ledger.jsonl, 키/토큰/계좌번호 절대 미기록)
        /// </summary>
        public static void AppendLedger(TossOrderLedgerEntry entry)
        {
            if (entry == null) return;
            try
            {
                string path = GetLedgerFilePath();
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                string line = JsonConvert.SerializeObject(entry, Formatting.None);
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "TossOrderGuardHelper.AppendLedger");
            }
        }

        public static List<TossOrderLedgerEntry> ReadLedger()
        {
            var list = new List<TossOrderLedgerEntry>();
            try
            {
                string path = GetLedgerFilePath();
                if (!File.Exists(path)) return list;
                foreach (var line in File.ReadAllLines(path))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var item = JsonConvert.DeserializeObject<TossOrderLedgerEntry>(line);
                        if (item != null) list.Add(item);
                    }
                    catch { }
                }
            }
            catch { }
            return list;
        }

        public static (decimal TodayBuyNotional, int TodayOrderCount) GetTodayOrderUsage(MarketRegion market, DateTime today)
        {
            string mkt = market == MarketRegion.US ? "US" : "KR";
            string datePrefix = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            decimal buyTotal = 0m;
            int orderCount = 0;

            foreach (var e in ReadLedger())
            {
                if (string.IsNullOrWhiteSpace(e.Timestamp) || !e.Timestamp.StartsWith(datePrefix, StringComparison.Ordinal))
                    continue;

                if (string.Equals(e.Action, "BUY_SUBMIT", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(e.Action, "SELL_LIQUIDATE", StringComparison.OrdinalIgnoreCase))
                {
                    orderCount++;
                    if (string.Equals(e.Action, "BUY_SUBMIT", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(e.Market, mkt, StringComparison.OrdinalIgnoreCase))
                    {
                        buyTotal += Math.Max(0m, e.Notional);
                    }
                }
            }

            return (buyTotal, orderCount);
        }
    }
}
