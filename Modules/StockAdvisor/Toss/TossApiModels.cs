using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace GateHelper.StockAdvisor.Toss
{
    /// <summary>
    /// 토스증권 Open API 로컬 설정 (Windows DPAPI 암호화 전용 — 평문/user_options.json 저장 금지)
    /// </summary>
    public class TossApiConfig
    {
        public string ClientId { get; set; } = string.Empty;
        public string ClientSecret { get; set; } = string.Empty;
        public string SelectedAccountSeq { get; set; } = string.Empty;

        /// <summary>
        /// 0단계 조회 전용 잠금 플래그 (1단계 실주문 승인 전까지 항상 false 유지)
        /// </summary>
        public bool OrderEnabled { get; set; } = false;

        // 1단계 예정 하드 가드레일 기본값
        public decimal MaxOrderAmountKr { get; set; } = 100000m;
        public decimal MaxOrderAmountUs { get; set; } = 100m;
        public decimal MaxDailyBuyAmountKr { get; set; } = 300000m;
        public decimal MaxDailyBuyAmountUs { get; set; } = 300m;
        public int MaxDailyOrderCount { get; set; } = 5;
        public decimal StopLossLimitBufferPct { get; set; } = 0.5m; // [Muse CW-2] 손절 지정가 버퍼 기본 -0.5%

        [JsonIgnore]
        public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
    }

    /// <summary>
    /// OAuth2 메모리 전용 액세스 토큰 (디스크 저장 금지)
    /// </summary>
    public class TossAuthToken
    {
        public string AccessToken { get; set; } = string.Empty;
        public string TokenType { get; set; } = "Bearer";
        public int ExpiresInSeconds { get; set; } = 86400;
        public DateTime IssuedAtUtc { get; set; } = DateTime.UtcNow;

        public bool IsExpired => string.IsNullOrWhiteSpace(AccessToken) || DateTime.UtcNow >= IssuedAtUtc.AddSeconds(Math.Max(60, ExpiresInSeconds - 120));
    }

    public class TossApiResult<T>
    {
        public bool IsSuccess { get; set; }
        public T Data { get; set; }
        public int StatusCode { get; set; }
        public string ErrorCode { get; set; } = string.Empty;
        public string ErrorMessage { get; set; } = string.Empty;
        public bool IsIpBlocked { get; set; }
        public bool IsAuthCircuitOpen { get; set; }
        public bool IsRateLimited { get; set; }

        public static TossApiResult<T> Ok(T data, int statusCode = 200) => new TossApiResult<T>
        {
            IsSuccess = true,
            Data = data,
            StatusCode = statusCode
        };

        public static TossApiResult<T> Fail(string message, int statusCode = 0, string errorCode = "", bool ipBlocked = false, bool circuitOpen = false, bool rateLimited = false) => new TossApiResult<T>
        {
            IsSuccess = false,
            StatusCode = statusCode,
            ErrorCode = errorCode ?? string.Empty,
            ErrorMessage = message ?? "알 수 없는 오류",
            IsIpBlocked = ipBlocked,
            IsAuthCircuitOpen = circuitOpen,
            IsRateLimited = rateLimited
        };
    }

    public class TossAccountInfo
    {
        public string AccountSeq { get; set; } = string.Empty;
        public string AccountType { get; set; } = string.Empty;
        public string AccountName { get; set; } = string.Empty;
        public string AccountNumberMasked { get; set; } = string.Empty;

        public override string ToString()
        {
            string label = string.IsNullOrWhiteSpace(AccountName) ? AccountType : AccountName;
            return string.IsNullOrWhiteSpace(AccountNumberMasked)
                ? $"{label} ({AccountType})"
                : $"{label} [{AccountNumberMasked}]";
        }
    }

    public class TossHoldingItem
    {
        public string Symbol { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string MarketCountry { get; set; } = "KR"; // KR / US
        public string Currency { get; set; } = "KRW";     // KRW / USD
        public decimal Quantity { get; set; }
        public decimal AveragePurchasePrice { get; set; }
        public decimal LastPrice { get; set; }
        public decimal MarketValue { get; set; }
        public decimal ProfitLoss { get; set; }
        public decimal ProfitRate { get; set; }
    }

    public class TossBuyingPowerInfo
    {
        public string Currency { get; set; } = "KRW";
        public decimal CashBuyingPower { get; set; }
    }

    public class TossCommissionInfo
    {
        public string MarketCountry { get; set; } = "KR"; // KR / US
        /// <summary>
        /// 소수 비율 (예: 0.00015 = 0.015%)
        /// </summary>
        public decimal CommissionRate { get; set; }
        public decimal CommissionRatePct => Math.Round(CommissionRate * 100m, 4);
        public string StartDate { get; set; } = string.Empty;
        public string EndDate { get; set; } = string.Empty;
    }

    public class TossOrderSummary
    {
        public string OrderId { get; set; } = string.Empty;
        public string Symbol { get; set; } = string.Empty;
        public string Side { get; set; } = string.Empty;        // BUY / SELL
        public string OrderType { get; set; } = string.Empty;   // LIMIT / MARKET
        public string TimeInForce { get; set; } = string.Empty; // DAY / CLS / OPG
        public string Status { get; set; } = string.Empty;
        public decimal? Price { get; set; }
        public decimal Quantity { get; set; }
        public string Currency { get; set; } = "KRW";
        public string OrderedAt { get; set; } = string.Empty;
        public decimal FilledQuantity { get; set; }
        public decimal? AverageFilledPrice { get; set; }
        public decimal? FilledAmount { get; set; }
        public decimal? Commission { get; set; }
        public decimal? Tax { get; set; }
    }

    public class TossConditionalOrderSummary
    {
        public string ConditionalOrderId { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;      // SINGLE / OCO / OTO
        public string Status { get; set; } = string.Empty;    // WATCHING / PAUSED / ORDERING / ORDERED / COMPLETED / EXPIRED
        public string Symbol { get; set; } = string.Empty;
        public string Market { get; set; } = string.Empty;    // KR / US
        public decimal Quantity { get; set; }
        public string OrderType { get; set; } = string.Empty; // LIMIT / MARKET
        public string ExpireDate { get; set; } = string.Empty;
        public string CreatedAt { get; set; } = string.Empty;

        public string FirstSide { get; set; } = string.Empty;
        public string FirstStatus { get; set; } = string.Empty;
        public decimal? FirstTriggerPrice { get; set; }
        public decimal? FirstOrderPrice { get; set; }
        public string FirstTriggeredOrderId { get; set; } = string.Empty;

        public string SecondSide { get; set; } = string.Empty;
        public string SecondStatus { get; set; } = string.Empty;
        public decimal? SecondTriggerPrice { get; set; }
        public decimal? SecondOrderPrice { get; set; }
        public string SecondTriggeredOrderId { get; set; } = string.Empty;

        public int? GetDaysUntilExpire(DateTime today)
        {
            if (DateTime.TryParse(ExpireDate, out DateTime exp))
            {
                return (int)(exp.Date - today.Date).TotalDays;
            }
            return null;
        }

        public bool IsExpiringSoon(DateTime today, int warnDays = 7)
        {
            int? days = GetDaysUntilExpire(today);
            return days.HasValue && days.Value <= warnDays;
        }
    }

    public class TossReadOnlySnapshot
    {
        public List<TossAccountInfo> Accounts { get; set; } = new List<TossAccountInfo>();
        public string ActiveAccountSeq { get; set; } = string.Empty;
        public List<TossHoldingItem> Holdings { get; set; } = new List<TossHoldingItem>();
        public TossBuyingPowerInfo KrwBuyingPower { get; set; }
        public TossBuyingPowerInfo UsdBuyingPower { get; set; }
        public List<TossCommissionInfo> Commissions { get; set; } = new List<TossCommissionInfo>();
        public List<TossOrderSummary> OpenOrders { get; set; } = new List<TossOrderSummary>();
        public List<TossOrderSummary> ClosedOrders { get; set; } = new List<TossOrderSummary>();
        public List<TossConditionalOrderSummary> OpenConditionalOrders { get; set; } = new List<TossConditionalOrderSummary>();
        public DateTime FetchedAt { get; set; } = DateTime.Now;
    }

    // =========================================================================
    // [Muse CY] 1단계 격리 테스트용 주문 · OCO 조건주문 요청/응답 모델
    // =========================================================================
    public class TossOrderCreateRequest
    {
        public string ClientOrderId { get; set; } = string.Empty;
        public string Symbol { get; set; } = string.Empty;
        public string Side { get; set; } = "BUY";          // BUY / SELL
        public string OrderType { get; set; } = "LIMIT";   // LIMIT / MARKET
        public string TimeInForce { get; set; } = "DAY";   // DAY / CLS / OPG
        public decimal Quantity { get; set; }
        public decimal? Price { get; set; }                // LIMIT 필수, MARKET null
    }

    public class TossOrderCreateResponse
    {
        public string OrderId { get; set; } = string.Empty;
        public string ClientOrderId { get; set; } = string.Empty;
    }

    public class TossConditionLegRequest
    {
        public string OrderSide { get; set; } = "SELL";
        public decimal TriggerPrice { get; set; }
        public decimal? OrderPrice { get; set; }
    }

    public class TossConditionalOrderCreateRequest
    {
        public string ClientOrderId { get; set; } = string.Empty;
        public string Symbol { get; set; } = string.Empty;
        public string Type { get; set; } = "OCO";          // SINGLE / OCO / OTO
        public decimal Quantity { get; set; }
        public string OrderType { get; set; } = "LIMIT";   // OCO는 LIMIT 전용
        public string ExpireDate { get; set; } = DateTime.Today.AddDays(90).ToString("yyyy-MM-dd");
        public TossConditionLegRequest First { get; set; }
        public TossConditionLegRequest Second { get; set; }
    }

    public class TossConditionalOrderModifyRequest
    {
        public string Type { get; set; } = "OCO";
        public decimal Quantity { get; set; }
        public string OrderType { get; set; } = "LIMIT";
        public string ExpireDate { get; set; } = DateTime.Today.AddDays(90).ToString("yyyy-MM-dd");
        public TossConditionLegRequest First { get; set; }
        public TossConditionLegRequest Second { get; set; }
    }

    public class TossConditionalOrderIdResponse
    {
        public string ConditionalOrderId { get; set; } = string.Empty;
        public string ClientOrderId { get; set; } = string.Empty;
    }
}
