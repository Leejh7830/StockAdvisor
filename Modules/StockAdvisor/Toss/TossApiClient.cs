using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using GateHelper.StockAdvisor.Security;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GateHelper.StockAdvisor.Toss
{
    /// <summary>
    /// 토스증권 Open API v1.2.32 클라이언트 — 0단계 조회 전용 (Read-Only)
    /// - 실주문 생성/정정/취소(POST /orders, POST /conditional-orders 등)는 0단계에 포함하지 않음.
    /// - DPAPI 암호화 설정 저장(_meta/toss_api_config.dat), 토큰 메모리 전용, 키/토큰/계좌식별자 로그 기록 금지.
    /// - [Muse CW-1] 토큰 1개 제약 대응: 401 시 재발급은 요청당 1회만 허용, 반복 401 시 서킷 브레이커 즉시 잠금.
    /// - [Muse CV-1] 403 IP 차단(access_denied / IP address not allowed) 전용 감지 및 안내.
    /// </summary>
    public class TossApiClient : IDisposable
    {
        public const string BaseUrl = "https://openapi.tossinvest.com";
        public const string ConfigFileName = "toss_api_config.dat";
        public const int MaxConsecutiveFailuresBeforeTrip = 3;

        private readonly HttpClient _httpClient;
        private readonly bool _ownsHttpClient;
        private readonly SemaphoreSlim _tokenLock = new SemaphoreSlim(1, 1);

        private TossApiConfig _config;
        private TossAuthToken _cachedToken;
        private int _consecutiveFailures;
        private bool _isCircuitOpen;
        private bool _isIpBlocked;
        private string _circuitOpenReason = string.Empty;

        public bool IsConfigured => _config != null && _config.IsConfigured;
        public bool IsCircuitOpen => _isCircuitOpen;
        public bool IsIpBlocked => _isIpBlocked;
        public string CircuitOpenReason => _circuitOpenReason;
        public int ConsecutiveFailures => _consecutiveFailures;
        public int TokenRefreshCount { get; private set; }

        public TossApiClient(TossApiConfig config = null, HttpMessageHandler customHandler = null)
        {
            _config = config ?? LoadConfig().Config;
            if (customHandler != null)
            {
                _httpClient = new HttpClient(customHandler, disposeHandler: false)
                {
                    Timeout = TimeSpan.FromSeconds(12)
                };
                _ownsHttpClient = true;
            }
            else
            {
                var defaultHandler = new HttpClientHandler
                {
                    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
                };
                _httpClient = new HttpClient(defaultHandler, disposeHandler: true)
                {
                    Timeout = TimeSpan.FromSeconds(12)
                };
                _ownsHttpClient = true;
            }
        }

        public void UpdateConfig(TossApiConfig config)
        {
            _config = config ?? new TossApiConfig();
            _cachedToken = null;
            ResetCircuitBreaker();
        }

        public void ResetCircuitBreaker()
        {
            _isCircuitOpen = false;
            _isIpBlocked = false;
            _circuitOpenReason = string.Empty;
            _consecutiveFailures = 0;
        }

        public static string GetConfigFilePath()
        {
            return Path.Combine(Util.MetaFolder, ConfigFileName);
        }

        /// <summary>
        /// DPAPI 암호화 설정 로드 (파일 미존재와 복호화 실패/손상을 명확히 구분)
        /// </summary>
        public static (TossApiConfig Config, bool FileExists, string LoadError) LoadConfig()
        {
            string path = GetConfigFilePath();
            if (!DpapiHelper.TryLoadEncryptedFile(path, out string json, out bool exists, out string err))
            {
                return (new TossApiConfig(), exists, $"DPAPI 복호화 실패: {err}");
            }

            if (!exists || string.IsNullOrWhiteSpace(json))
            {
                return (new TossApiConfig(), exists, string.Empty);
            }

            try
            {
                var cfg = JsonConvert.DeserializeObject<TossApiConfig>(json) ?? new TossApiConfig();
                // 0단계 강제 잠금: 파일이 수동 편집되어도 실주문 플래그는 켜지지 않도록 방어
                cfg.OrderEnabled = false;
                return (cfg, true, string.Empty);
            }
            catch (Exception ex)
            {
                return (new TossApiConfig(), true, $"설정 파싱 실패: {ex.Message}");
            }
        }

        public static bool SaveConfig(TossApiConfig config, out string error)
        {
            error = string.Empty;
            if (config == null)
            {
                error = "저장할 설정이 없습니다.";
                return false;
            }

            try
            {
                config.OrderEnabled = false; // 0단계 강제 잠금
                string path = GetConfigFilePath();
                string json = JsonConvert.SerializeObject(config, Formatting.Indented);
                DpapiHelper.SaveEncryptedFile(path, json);
                return File.Exists(path);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// OAuth2 Client Credentials 액세스 토큰 발급/캐시 반환
        /// </summary>
        public async Task<TossApiResult<TossAuthToken>> GetAccessTokenAsync(bool forceRefresh = false, CancellationToken ct = default)
        {
            if (!IsConfigured)
            {
                return TossApiResult<TossAuthToken>.Fail("토스증권 Open API Client ID / Secret이 설정되지 않았습니다.");
            }

            if (_isCircuitOpen)
            {
                return TossApiResult<TossAuthToken>.Fail(
                    _circuitOpenReason,
                    _isIpBlocked ? 403 : 401,
                    _isIpBlocked ? "ip_not_allowed" : "circuit_open",
                    ipBlocked: _isIpBlocked,
                    circuitOpen: true);
            }

            if (!forceRefresh && _cachedToken != null && !_cachedToken.IsExpired)
            {
                return TossApiResult<TossAuthToken>.Ok(_cachedToken);
            }

            await _tokenLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_isCircuitOpen)
                {
                    return TossApiResult<TossAuthToken>.Fail(_circuitOpenReason, _isIpBlocked ? 403 : 401, "circuit_open", _isIpBlocked, true);
                }

                if (!forceRefresh && _cachedToken != null && !_cachedToken.IsExpired)
                {
                    return TossApiResult<TossAuthToken>.Ok(_cachedToken);
                }

                var formFields = new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials",
                    ["client_id"] = _config.ClientId.Trim(),
                    ["client_secret"] = _config.ClientSecret.Trim()
                };

                using (var req = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/oauth2/token"))
                using (var content = new FormUrlEncodedContent(formFields))
                {
                    req.Content = content;
                    req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                    using (var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        int code = (int)resp.StatusCode;
                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);

                        if (resp.IsSuccessStatusCode)
                        {
                            var jo = JObject.Parse(body);
                            string accessToken = jo["access_token"]?.ToString() ?? string.Empty;
                            if (string.IsNullOrWhiteSpace(accessToken))
                            {
                                RegisterFailure("토큰 응답에 access_token이 비어 있습니다.");
                                return TossApiResult<TossAuthToken>.Fail("토큰 응답이 올바르지 않습니다.", code, "invalid_token_response");
                            }

                            _cachedToken = new TossAuthToken
                            {
                                AccessToken = accessToken,
                                TokenType = jo["token_type"]?.ToString() ?? "Bearer",
                                ExpiresInSeconds = jo["expires_in"]?.Value<int>() ?? 86400,
                                IssuedAtUtc = DateTime.UtcNow
                            };
                            TokenRefreshCount++;
                            _consecutiveFailures = 0;
                            return TossApiResult<TossAuthToken>.Ok(_cachedToken, code);
                        }

                        var oauthErr = ParseOAuthError(body);

                        // [Muse CV-1] 403 허용되지 않은 IP 전용 감지
                        if (code == 403 && (oauthErr.Error.Equals("access_denied", StringComparison.OrdinalIgnoreCase)
                                            || oauthErr.Description.IndexOf("IP", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            _isIpBlocked = true;
                            _isCircuitOpen = true;
                            _circuitOpenReason = "허용되지 않은 공인 IP에서의 요청입니다(403). 토스증권 WTS 설정 > Open API > 허용 IP 관리에서 현재 PC의 공인 IP를 등록한 뒤 [잠금 해제]를 눌러 주세요.";
                            return TossApiResult<TossAuthToken>.Fail(_circuitOpenReason, code, oauthErr.Error, ipBlocked: true, circuitOpen: true);
                        }

                        if (code == 401)
                        {
                            string detail = !string.IsNullOrWhiteSpace(oauthErr.Description)
                                ? oauthErr.Description
                                : (!string.IsNullOrWhiteSpace(oauthErr.Error) ? oauthErr.Error : "Client authentication failed");
                            RegisterFailure($"Client ID 또는 Client Secret 인증 실패(401): {detail}");
                            return TossApiResult<TossAuthToken>.Fail(
                                $"토스 API 인증 실패(401): {detail}",
                                code,
                                oauthErr.Error,
                                circuitOpen: _isCircuitOpen);
                        }

                        if (code == 429)
                        {
                            RegisterFailure("토스 API 요청 한도 초과(429). 잠시 후 다시 시도하세요.");
                            return TossApiResult<TossAuthToken>.Fail("요청 한도 초과(429). 잠시 후 다시 시도하세요.", code, "rate_limit_exceeded", circuitOpen: _isCircuitOpen, rateLimited: true);
                        }

                        if (code >= 500)
                        {
                            RegisterFailure($"토스 API 서버 일시 오류({code}).");
                        }

                        return TossApiResult<TossAuthToken>.Fail(
                            $"토큰 발급 실패({code}): {oauthErr.Error} {oauthErr.Description}".Trim(),
                            code,
                            oauthErr.Error,
                            circuitOpen: _isCircuitOpen);
                    }
                }
            }
            catch (Exception ex)
            {
                RegisterFailure($"네트워크 오류: {ex.Message}");
                return TossApiResult<TossAuthToken>.Fail($"토큰 발급 네트워크 오류: {ex.Message}", 0, "network_error", circuitOpen: _isCircuitOpen);
            }
            finally
            {
                _tokenLock.Release();
            }
        }

        /// <summary>
        /// GET /api/v1/accounts — 종합매매(BROKERAGE) 계좌 목록 조회
        /// </summary>
        public async Task<TossApiResult<List<TossAccountInfo>>> GetAccountsAsync(CancellationToken ct = default)
        {
            var raw = await SendAuthorizedGetAsync("/api/v1/accounts", accountSeq: null, ct).ConfigureAwait(false);
            if (!raw.IsSuccess) return PropagateFail<List<TossAccountInfo>>(raw);

            var list = new List<TossAccountInfo>();
            var arr = ExtractResultArray(raw.Data, "accounts", "items");
            if (arr != null)
            {
                foreach (var item in arr)
                {
                    string seq = item["accountSeq"]?.ToString() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(seq)) continue;
                    string accNo = item["accountNumber"]?.ToString() ?? string.Empty;
                    list.Add(new TossAccountInfo
                    {
                        AccountSeq = seq,
                        AccountType = item["accountType"]?.ToString() ?? "BROKERAGE",
                        AccountName = item["accountName"]?.ToString() ?? item["nickname"]?.ToString() ?? "종합매매",
                        AccountNumberMasked = MaskAccountNumber(accNo)
                    });
                }
            }
            return TossApiResult<List<TossAccountInfo>>.Ok(list, raw.StatusCode);
        }

        /// <summary>
        /// GET /api/v1/holdings — 국내(KR)·미국(US) 보유 종목 통합 조회
        /// </summary>
        public async Task<TossApiResult<List<TossHoldingItem>>> GetHoldingsAsync(string accountSeq, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(accountSeq))
                return TossApiResult<List<TossHoldingItem>>.Fail("계좌(accountSeq)가 선택되지 않았습니다.");

            var raw = await SendAuthorizedGetAsync("/api/v1/holdings", accountSeq, ct).ConfigureAwait(false);
            if (!raw.IsSuccess) return PropagateFail<List<TossHoldingItem>>(raw);

            var list = new List<TossHoldingItem>();
            var arr = ExtractResultArray(raw.Data, "items");
            if (arr != null)
            {
                foreach (var item in arr)
                {
                    string symbol = item["symbol"]?.ToString() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(symbol)) continue;

                    decimal qty = ParseDecimal(item["quantity"]);
                    decimal avgPrice = ParseDecimal(item["averagePurchasePrice"]);
                    decimal lastPrice = ParseDecimal(item["lastPrice"]);
                    decimal mv = ParseNestedMoney(item["marketValue"], item["currency"]?.ToString());
                    decimal pl = ParseNestedMoney(item["profitLoss"], item["currency"]?.ToString());
                    decimal pr = ParseDecimal(item["profitLoss"]?["rate"]);
                    if (pr == 0m && avgPrice > 0m && lastPrice > 0m)
                    {
                        pr = Math.Round((lastPrice - avgPrice) / avgPrice * 100m, 2);
                    }

                    list.Add(new TossHoldingItem
                    {
                        Symbol = symbol,
                        Name = item["name"]?.ToString() ?? symbol,
                        MarketCountry = item["marketCountry"]?.ToString() ?? "KR",
                        Currency = item["currency"]?.ToString() ?? "KRW",
                        Quantity = qty,
                        AveragePurchasePrice = avgPrice,
                        LastPrice = lastPrice,
                        MarketValue = mv > 0m ? mv : qty * lastPrice,
                        ProfitLoss = pl,
                        ProfitRate = pr
                    });
                }
            }
            return TossApiResult<List<TossHoldingItem>>.Ok(list, raw.StatusCode);
        }

        /// <summary>
        /// GET /api/v1/buying-power?currency=KRW|USD — 현금 기반 매수가능금액(예수금) 조회
        /// </summary>
        public async Task<TossApiResult<TossBuyingPowerInfo>> GetBuyingPowerAsync(string accountSeq, string currency, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(accountSeq))
                return TossApiResult<TossBuyingPowerInfo>.Fail("계좌(accountSeq)가 선택되지 않았습니다.");

            string cur = string.IsNullOrWhiteSpace(currency) ? "KRW" : currency.Trim().ToUpperInvariant();
            var raw = await SendAuthorizedGetAsync($"/api/v1/buying-power?currency={Uri.EscapeDataString(cur)}", accountSeq, ct).ConfigureAwait(false);
            if (!raw.IsSuccess) return PropagateFail<TossBuyingPowerInfo>(raw);

            var resultObj = raw.Data?["result"] as JObject ?? raw.Data;
            var info = new TossBuyingPowerInfo
            {
                Currency = resultObj?["currency"]?.ToString() ?? cur,
                CashBuyingPower = ParseDecimal(resultObj?["cashBuyingPower"])
            };
            return TossApiResult<TossBuyingPowerInfo>.Ok(info, raw.StatusCode);
        }

        /// <summary>
        /// GET /api/v1/commissions — 계좌 실제 적용 시장별 수수료율 조회
        /// </summary>
        public async Task<TossApiResult<List<TossCommissionInfo>>> GetCommissionsAsync(string accountSeq, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(accountSeq))
                return TossApiResult<List<TossCommissionInfo>>.Fail("계좌(accountSeq)가 선택되지 않았습니다.");

            var raw = await SendAuthorizedGetAsync("/api/v1/commissions", accountSeq, ct).ConfigureAwait(false);
            if (!raw.IsSuccess) return PropagateFail<List<TossCommissionInfo>>(raw);

            var list = new List<TossCommissionInfo>();
            var arr = ExtractResultArray(raw.Data, "commissions", "items");
            if (arr != null)
            {
                foreach (var item in arr)
                {
                    string mkt = item["marketCountry"]?.ToString() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(mkt)) continue;
                    list.Add(new TossCommissionInfo
                    {
                        MarketCountry = mkt,
                        CommissionRate = ParseDecimal(item["commissionRate"]),
                        StartDate = item["startDate"]?.ToString() ?? string.Empty,
                        EndDate = item["endDate"]?.ToString() ?? string.Empty
                    });
                }
            }
            return TossApiResult<List<TossCommissionInfo>>.Ok(list, raw.StatusCode);
        }

        /// <summary>
        /// GET /api/v1/orders?status=OPEN|CLOSED — 주문 및 체결 내역 조회
        /// </summary>
        public async Task<TossApiResult<List<TossOrderSummary>>> GetOrdersAsync(string accountSeq, string status = "OPEN", int limit = 30, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(accountSeq))
                return TossApiResult<List<TossOrderSummary>>.Fail("계좌(accountSeq)가 선택되지 않았습니다.");

            string st = string.Equals(status, "CLOSED", StringComparison.OrdinalIgnoreCase) ? "CLOSED" : "OPEN";
            string path = st == "CLOSED"
                ? $"/api/v1/orders?status=CLOSED&limit={Math.Max(1, Math.Min(100, limit))}"
                : "/api/v1/orders?status=OPEN";

            var raw = await SendAuthorizedGetAsync(path, accountSeq, ct).ConfigureAwait(false);
            if (!raw.IsSuccess) return PropagateFail<List<TossOrderSummary>>(raw);

            var list = new List<TossOrderSummary>();
            var arr = ExtractResultArray(raw.Data, "orders", "items");
            if (arr != null)
            {
                foreach (var item in arr)
                {
                    var exec = item["execution"] as JObject;
                    list.Add(new TossOrderSummary
                    {
                        OrderId = item["orderId"]?.ToString() ?? string.Empty,
                        Symbol = item["symbol"]?.ToString() ?? string.Empty,
                        Side = item["side"]?.ToString() ?? string.Empty,
                        OrderType = item["orderType"]?.ToString() ?? string.Empty,
                        TimeInForce = item["timeInForce"]?.ToString() ?? string.Empty,
                        Status = item["status"]?.ToString() ?? string.Empty,
                        Price = ParseNullableDecimal(item["price"]),
                        Quantity = ParseDecimal(item["quantity"]),
                        Currency = item["currency"]?.ToString() ?? "KRW",
                        OrderedAt = item["orderedAt"]?.ToString() ?? string.Empty,
                        FilledQuantity = ParseDecimal(exec?["filledQuantity"]),
                        AverageFilledPrice = ParseNullableDecimal(exec?["averageFilledPrice"]),
                        FilledAmount = ParseNullableDecimal(exec?["filledAmount"]),
                        Commission = ParseNullableDecimal(exec?["commission"]),
                        Tax = ParseNullableDecimal(exec?["tax"])
                    });
                }
            }
            return TossApiResult<List<TossOrderSummary>>.Ok(list, raw.StatusCode);
        }

        /// <summary>
        /// GET /api/v1/conditional-orders?status=OPEN|CLOSED — 조건주문(SINGLE/OCO/OTO) 감시 현황 조회
        /// </summary>
        public async Task<TossApiResult<List<TossConditionalOrderSummary>>> GetConditionalOrdersAsync(string accountSeq, string status = "OPEN", int limit = 50, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(accountSeq))
                return TossApiResult<List<TossConditionalOrderSummary>>.Fail("계좌(accountSeq)가 선택되지 않았습니다.");

            string st = string.Equals(status, "CLOSED", StringComparison.OrdinalIgnoreCase) ? "CLOSED" : "OPEN";
            string path = $"/api/v1/conditional-orders?status={st}&limit={Math.Max(1, Math.Min(100, limit))}";

            var raw = await SendAuthorizedGetAsync(path, accountSeq, ct).ConfigureAwait(false);
            if (!raw.IsSuccess) return PropagateFail<List<TossConditionalOrderSummary>>(raw);

            var list = new List<TossConditionalOrderSummary>();
            var arr = ExtractResultArray(raw.Data, "conditionalOrders", "items");
            if (arr != null)
            {
                foreach (var item in arr)
                {
                    var first = item["first"] as JObject;
                    var second = item["second"] as JObject;
                    list.Add(new TossConditionalOrderSummary
                    {
                        ConditionalOrderId = item["conditionalOrderId"]?.ToString() ?? string.Empty,
                        Type = item["type"]?.ToString() ?? string.Empty,
                        Status = item["status"]?.ToString() ?? string.Empty,
                        Symbol = item["symbol"]?.ToString() ?? string.Empty,
                        Market = item["market"]?.ToString() ?? string.Empty,
                        Quantity = ParseDecimal(item["quantity"]),
                        OrderType = item["orderType"]?.ToString() ?? string.Empty,
                        ExpireDate = item["expireDate"]?.ToString() ?? string.Empty,
                        CreatedAt = item["createdAt"]?.ToString() ?? string.Empty,
                        FirstSide = first?["orderSide"]?.ToString() ?? string.Empty,
                        FirstStatus = first?["status"]?.ToString() ?? string.Empty,
                        FirstTriggerPrice = ParseNullableDecimal(first?["triggerPrice"]),
                        FirstOrderPrice = ParseNullableDecimal(first?["orderPrice"]),
                        FirstTriggeredOrderId = first?["triggeredOrderId"]?.ToString() ?? string.Empty,
                        SecondSide = second?["orderSide"]?.ToString() ?? string.Empty,
                        SecondStatus = second?["status"]?.ToString() ?? string.Empty,
                        SecondTriggerPrice = ParseNullableDecimal(second?["triggerPrice"]),
                        SecondOrderPrice = ParseNullableDecimal(second?["orderPrice"]),
                        SecondTriggeredOrderId = second?["triggeredOrderId"]?.ToString() ?? string.Empty
                    });
                }
            }
            return TossApiResult<List<TossConditionalOrderSummary>>.Ok(list, raw.StatusCode);
        }

        // =========================================================================
        // [Muse CY] 1단계 격리 테스트용 조회 · 주문 · OCO 메서드
        // - 모든 주문/조건주문 생성·수정 시 confirmHighValueOrder = false 하드코딩
        // - 모든 호출은 CW-1 401 단일 재발급 + 서킷 브레이커 공통 경로 사용
        // =========================================================================

        /// <summary>
        /// GET /api/v1/prices?symbols={symbol} — 종목 현재가 조회 (OCO 검증 및 하단 지정가 계산용)
        /// </summary>
        public async Task<TossApiResult<decimal>> GetCurrentPriceAsync(string symbol, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(symbol))
                return TossApiResult<decimal>.Fail("종목 심볼을 입력해 주세요.");

            string clean = symbol.Trim().ToUpperInvariant();
            var raw = await SendAuthorizedGetAsync($"/api/v1/prices?symbols={Uri.EscapeDataString(clean)}", accountSeq: null, ct).ConfigureAwait(false);
            if (!raw.IsSuccess) return PropagateFail<decimal>(raw);

            var arr = ExtractResultArray(raw.Data, "prices", "items");
            if (arr != null && arr.Count > 0)
            {
                var first = arr[0];
                decimal p = ParseDecimal(first["price"] ?? first["lastPrice"] ?? first["close"]);
                if (p > 0m) return TossApiResult<decimal>.Ok(p, raw.StatusCode);
            }
            var resObj = raw.Data?["result"] as JObject;
            if (resObj != null)
            {
                decimal p = ParseDecimal(resObj["price"] ?? resObj["lastPrice"]);
                if (p > 0m) return TossApiResult<decimal>.Ok(p, raw.StatusCode);
            }
            return TossApiResult<decimal>.Fail($"현재가 조회 결과가 비어 있습니다 ({clean}).", raw.StatusCode, "empty_price");
        }

        /// <summary>
        /// GET /api/v1/sellable-quantity?symbol={symbol} — 매도 가능 수량 조회 (OCO 등록 직전 수량 보정용)
        /// </summary>
        public async Task<TossApiResult<decimal>> GetSellableQuantityAsync(string accountSeq, string symbol, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(accountSeq))
                return TossApiResult<decimal>.Fail("계좌(accountSeq)가 선택되지 않았습니다.");
            if (string.IsNullOrWhiteSpace(symbol))
                return TossApiResult<decimal>.Fail("종목 심볼이 비어 있습니다.");

            string clean = symbol.Trim().ToUpperInvariant();
            var raw = await SendAuthorizedGetAsync($"/api/v1/sellable-quantity?symbol={Uri.EscapeDataString(clean)}", accountSeq, ct).ConfigureAwait(false);
            if (!raw.IsSuccess) return PropagateFail<decimal>(raw);

            var resObj = raw.Data?["result"] as JObject ?? raw.Data;
            decimal qty = ParseDecimal(resObj?["sellableQuantity"]);
            return TossApiResult<decimal>.Ok(qty, raw.StatusCode);
        }

        /// <summary>
        /// GET /api/v1/orders/{orderId} — 단건 주문 상태·체결 상세 조회
        /// </summary>
        public async Task<TossApiResult<TossOrderSummary>> GetOrderDetailAsync(string accountSeq, string orderId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(accountSeq))
                return TossApiResult<TossOrderSummary>.Fail("계좌(accountSeq)가 선택되지 않았습니다.");
            if (string.IsNullOrWhiteSpace(orderId))
                return TossApiResult<TossOrderSummary>.Fail("주문 ID(orderId)가 비어 있습니다.");

            var raw = await SendAuthorizedGetAsync($"/api/v1/orders/{Uri.EscapeDataString(orderId.Trim())}", accountSeq, ct).ConfigureAwait(false);
            if (!raw.IsSuccess) return PropagateFail<TossOrderSummary>(raw);

            var item = raw.Data?["result"] as JObject ?? raw.Data;
            var exec = item?["execution"] as JObject;
            var summary = new TossOrderSummary
            {
                OrderId = item?["orderId"]?.ToString() ?? orderId,
                Symbol = item?["symbol"]?.ToString() ?? string.Empty,
                Side = item?["side"]?.ToString() ?? string.Empty,
                OrderType = item?["orderType"]?.ToString() ?? string.Empty,
                TimeInForce = item?["timeInForce"]?.ToString() ?? string.Empty,
                Status = item?["status"]?.ToString() ?? string.Empty,
                Price = ParseNullableDecimal(item?["price"]),
                Quantity = ParseDecimal(item?["quantity"]),
                Currency = item?["currency"]?.ToString() ?? "KRW",
                OrderedAt = item?["orderedAt"]?.ToString() ?? string.Empty,
                FilledQuantity = ParseDecimal(exec?["filledQuantity"]),
                AverageFilledPrice = ParseNullableDecimal(exec?["averageFilledPrice"]),
                FilledAmount = ParseNullableDecimal(exec?["filledAmount"]),
                Commission = ParseNullableDecimal(exec?["commission"]),
                Tax = ParseNullableDecimal(exec?["tax"])
            };
            return TossApiResult<TossOrderSummary>.Ok(summary, raw.StatusCode);
        }

        /// <summary>
        /// POST /api/v1/orders — 신규 매수/매도 주문 생성 (clientOrderId 멱등성 키 + confirmHighValueOrder=false 고정)
        /// </summary>
        public async Task<TossApiResult<TossOrderCreateResponse>> CreateOrderAsync(string accountSeq, TossOrderCreateRequest request, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(accountSeq))
                return TossApiResult<TossOrderCreateResponse>.Fail("계좌(accountSeq)가 선택되지 않았습니다.");
            if (request == null || string.IsNullOrWhiteSpace(request.Symbol) || request.Quantity <= 0m)
                return TossApiResult<TossOrderCreateResponse>.Fail("주문 종목 또는 수량이 올바르지 않습니다.");

            string clientOrderId = string.IsNullOrWhiteSpace(request.ClientOrderId)
                ? TossOrderGuardHelper.GenerateClientOrderId("ord")
                : request.ClientOrderId.Trim();

            var bodyObj = new JObject
            {
                ["clientOrderId"] = clientOrderId,
                ["symbol"] = request.Symbol.Trim().ToUpperInvariant(),
                ["side"] = request.Side.Trim().ToUpperInvariant(),
                ["orderType"] = request.OrderType.Trim().ToUpperInvariant(),
                ["timeInForce"] = string.IsNullOrWhiteSpace(request.TimeInForce) ? "DAY" : request.TimeInForce.Trim().ToUpperInvariant(),
                ["quantity"] = request.Quantity.ToString(CultureInfo.InvariantCulture),
                ["confirmHighValueOrder"] = false // [Muse CY] 1억원 이상 고액 주문 이중 차단 고정
            };

            if (string.Equals(request.OrderType, "LIMIT", StringComparison.OrdinalIgnoreCase))
            {
                if (!request.Price.HasValue || request.Price.Value <= 0m)
                    return TossApiResult<TossOrderCreateResponse>.Fail("지정가(LIMIT) 주문은 주문 가격이 필수입니다.");
                bodyObj["price"] = request.Price.Value.ToString(CultureInfo.InvariantCulture);
            }

            var raw = await SendAuthorizedRequestAsync(HttpMethod.Post, "/api/v1/orders", accountSeq, bodyObj.ToString(Formatting.None), ct).ConfigureAwait(false);
            if (!raw.IsSuccess) return PropagateFail<TossOrderCreateResponse>(raw);

            var resObj = raw.Data?["result"] as JObject ?? raw.Data;
            return TossApiResult<TossOrderCreateResponse>.Ok(new TossOrderCreateResponse
            {
                OrderId = resObj?["orderId"]?.ToString() ?? string.Empty,
                ClientOrderId = resObj?["clientOrderId"]?.ToString() ?? clientOrderId
            }, raw.StatusCode);
        }

        /// <summary>
        /// POST /api/v1/orders/{orderId}/cancel — 미체결 주문 취소
        /// </summary>
        public async Task<TossApiResult<bool>> CancelOrderAsync(string accountSeq, string orderId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(accountSeq))
                return TossApiResult<bool>.Fail("계좌(accountSeq)가 선택되지 않았습니다.");
            if (string.IsNullOrWhiteSpace(orderId))
                return TossApiResult<bool>.Fail("취소할 주문 ID(orderId)가 비어 있습니다.");

            var raw = await SendAuthorizedRequestAsync(HttpMethod.Post, $"/api/v1/orders/{Uri.EscapeDataString(orderId.Trim())}/cancel", accountSeq, null, ct).ConfigureAwait(false);
            if (!raw.IsSuccess) return PropagateFail<bool>(raw);
            return TossApiResult<bool>.Ok(true, raw.StatusCode);
        }

        /// <summary>
        /// POST /api/v1/conditional-orders — OCO(익절·손절 동시 감시) 조건주문 생성 (confirmHighValueOrder=false 고정)
        /// </summary>
        public async Task<TossApiResult<TossConditionalOrderIdResponse>> CreateConditionalOrderAsync(string accountSeq, TossConditionalOrderCreateRequest request, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(accountSeq))
                return TossApiResult<TossConditionalOrderIdResponse>.Fail("계좌(accountSeq)가 선택되지 않았습니다.");
            if (request == null || string.IsNullOrWhiteSpace(request.Symbol) || request.First == null || request.Quantity <= 0m)
                return TossApiResult<TossConditionalOrderIdResponse>.Fail("조건주문 요청 값이 올바르지 않습니다.");

            string clientOrderId = string.IsNullOrWhiteSpace(request.ClientOrderId)
                ? TossOrderGuardHelper.GenerateClientOrderId("oco")
                : request.ClientOrderId.Trim();

            var bodyObj = new JObject
            {
                ["clientOrderId"] = clientOrderId,
                ["symbol"] = request.Symbol.Trim().ToUpperInvariant(),
                ["type"] = request.Type.Trim().ToUpperInvariant(),
                ["quantity"] = request.Quantity.ToString(CultureInfo.InvariantCulture),
                ["orderType"] = request.OrderType.Trim().ToUpperInvariant(),
                ["expireDate"] = request.ExpireDate,
                ["first"] = BuildConditionLegJson(request.First, request.OrderType),
                ["confirmHighValueOrder"] = false // [Muse CY] 고액 주문 이중 차단 고정
            };
            if (request.Second != null)
            {
                bodyObj["second"] = BuildConditionLegJson(request.Second, request.OrderType);
            }

            var raw = await SendAuthorizedRequestAsync(HttpMethod.Post, "/api/v1/conditional-orders", accountSeq, bodyObj.ToString(Formatting.None), ct).ConfigureAwait(false);
            if (!raw.IsSuccess) return PropagateFail<TossConditionalOrderIdResponse>(raw);

            var resObj = raw.Data?["result"] as JObject ?? raw.Data;
            return TossApiResult<TossConditionalOrderIdResponse>.Ok(new TossConditionalOrderIdResponse
            {
                ConditionalOrderId = resObj?["conditionalOrderId"]?.ToString() ?? string.Empty,
                ClientOrderId = resObj?["clientOrderId"]?.ToString() ?? clientOrderId
            }, raw.StatusCode);
        }

        /// <summary>
        /// POST /api/v1/conditional-orders/{conditionalOrderId}/modify — 조건주문 수정 (기존 취소 + 신규 생성 → 새 conditionalOrderId 반환)
        /// </summary>
        public async Task<TossApiResult<TossConditionalOrderIdResponse>> ModifyConditionalOrderAsync(string accountSeq, string conditionalOrderId, TossConditionalOrderModifyRequest request, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(accountSeq))
                return TossApiResult<TossConditionalOrderIdResponse>.Fail("계좌(accountSeq)가 선택되지 않았습니다.");
            if (string.IsNullOrWhiteSpace(conditionalOrderId) || request == null || request.First == null)
                return TossApiResult<TossConditionalOrderIdResponse>.Fail("수정할 조건주문 ID 또는 요청 값이 비어 있습니다.");

            var bodyObj = new JObject
            {
                ["type"] = request.Type.Trim().ToUpperInvariant(),
                ["quantity"] = request.Quantity.ToString(CultureInfo.InvariantCulture),
                ["orderType"] = request.OrderType.Trim().ToUpperInvariant(),
                ["expireDate"] = request.ExpireDate,
                ["first"] = BuildConditionLegJson(request.First, request.OrderType),
                ["confirmHighValueOrder"] = false
            };
            if (request.Second != null)
            {
                bodyObj["second"] = BuildConditionLegJson(request.Second, request.OrderType);
            }

            var raw = await SendAuthorizedRequestAsync(HttpMethod.Post, $"/api/v1/conditional-orders/{Uri.EscapeDataString(conditionalOrderId.Trim())}/modify", accountSeq, bodyObj.ToString(Formatting.None), ct).ConfigureAwait(false);
            if (!raw.IsSuccess) return PropagateFail<TossConditionalOrderIdResponse>(raw);

            var resObj = raw.Data?["result"] as JObject ?? raw.Data;
            return TossApiResult<TossConditionalOrderIdResponse>.Ok(new TossConditionalOrderIdResponse
            {
                ConditionalOrderId = resObj?["conditionalOrderId"]?.ToString() ?? string.Empty
            }, raw.StatusCode);
        }

        /// <summary>
        /// DELETE /api/v1/conditional-orders/{conditionalOrderId} — 조건주문 취소
        /// </summary>
        public async Task<TossApiResult<bool>> DeleteConditionalOrderAsync(string accountSeq, string conditionalOrderId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(accountSeq))
                return TossApiResult<bool>.Fail("계좌(accountSeq)가 선택되지 않았습니다.");
            if (string.IsNullOrWhiteSpace(conditionalOrderId))
                return TossApiResult<bool>.Fail("취소할 조건주문 ID가 비어 있습니다.");

            var raw = await SendAuthorizedRequestAsync(HttpMethod.Delete, $"/api/v1/conditional-orders/{Uri.EscapeDataString(conditionalOrderId.Trim())}", accountSeq, null, ct).ConfigureAwait(false);
            if (!raw.IsSuccess) return PropagateFail<bool>(raw);
            return TossApiResult<bool>.Ok(true, raw.StatusCode);
        }

        private static JObject BuildConditionLegJson(TossConditionLegRequest leg, string groupOrderType)
        {
            var obj = new JObject
            {
                ["orderSide"] = leg.OrderSide.Trim().ToUpperInvariant(),
                ["triggerPrice"] = leg.TriggerPrice.ToString(CultureInfo.InvariantCulture)
            };
            if (string.Equals(groupOrderType, "LIMIT", StringComparison.OrdinalIgnoreCase) && leg.OrderPrice.HasValue)
            {
                obj["orderPrice"] = leg.OrderPrice.Value.ToString(CultureInfo.InvariantCulture);
            }
            return obj;
        }

        private Task<TossApiResult<JObject>> SendAuthorizedGetAsync(string relativePath, string accountSeq, CancellationToken ct)
        {
            return SendAuthorizedRequestAsync(HttpMethod.Get, relativePath, accountSeq, null, ct);
        }

        /// <summary>
        /// 인증 헤더 + X-Tossinvest-Account 포함 HTTP 요청(GET/POST/DELETE) 공통 실행.
        /// [Muse CW-1] 401 응답 시 토큰 재발급은 요청당 정확히 1회만 수행하고, 재발급 후에도 401이면 서킷 브레이커를 즉시 잠근다.
        /// </summary>
        private async Task<TossApiResult<JObject>> SendAuthorizedRequestAsync(HttpMethod method, string relativePath, string accountSeq, string jsonBody, CancellationToken ct)
        {
            if (_isCircuitOpen)
            {
                return TossApiResult<JObject>.Fail(_circuitOpenReason, _isIpBlocked ? 403 : 401, "circuit_open", _isIpBlocked, true);
            }

            bool retriedAuth = false;

            while (true)
            {
                var tokenRes = await GetAccessTokenAsync(forceRefresh: retriedAuth, ct).ConfigureAwait(false);
                if (!tokenRes.IsSuccess)
                {
                    return TossApiResult<JObject>.Fail(tokenRes.ErrorMessage, tokenRes.StatusCode, tokenRes.ErrorCode, tokenRes.IsIpBlocked, tokenRes.IsAuthCircuitOpen, tokenRes.IsRateLimited);
                }

                try
                {
                    using (var req = new HttpRequestMessage(method, $"{BaseUrl}{relativePath}"))
                    {
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenRes.Data.AccessToken);
                        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                        if (!string.IsNullOrWhiteSpace(accountSeq))
                        {
                            req.Headers.Add("X-Tossinvest-Account", accountSeq);
                        }
                        if (!string.IsNullOrEmpty(jsonBody))
                        {
                            req.Content = new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json");
                        }

                        using (var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false))
                        {
                            int code = (int)resp.StatusCode;
                            string body = resp.Content != null
                                ? await resp.Content.ReadAsStringAsync().ConfigureAwait(false)
                                : string.Empty;

                            if (resp.IsSuccessStatusCode)
                            {
                                _consecutiveFailures = 0;
                                var jo = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body);
                                return TossApiResult<JObject>.Ok(jo, code);
                            }

                            // [Muse CW-1] 401 단일 재발급 정책
                            if (code == 401)
                            {
                                _cachedToken = null;
                                if (!retriedAuth)
                                {
                                    retriedAuth = true;
                                    continue;
                                }

                                // 재발급 후에도 401 반복 -> 즉시 서킷 브레이커 잠금 (토큰 뺏기 루프 차단)
                                _isCircuitOpen = true;
                                _circuitOpenReason = "토큰 재발급 후에도 인증 오류(401)가 반복되어 연결을 잠갔습니다. 다른 도구·세션에서 동일 API 키로 토큰을 재발급하고 있는지 확인한 뒤 [잠금 해제]를 눌러 주세요.";
                                return TossApiResult<JObject>.Fail(_circuitOpenReason, 401, "token_conflict_circuit_open", circuitOpen: true);
                            }

                            var apiErr = ParseApiError(body);

                            if (code == 403)
                            {
                                bool ipBlocked = apiErr.Code.IndexOf("ip", StringComparison.OrdinalIgnoreCase) >= 0
                                                 || apiErr.Message.IndexOf("IP", StringComparison.OrdinalIgnoreCase) >= 0;
                                if (ipBlocked)
                                {
                                    _isIpBlocked = true;
                                    _isCircuitOpen = true;
                                    _circuitOpenReason = "허용되지 않은 공인 IP입니다(403). 토스증권 WTS 설정 > Open API > 허용 IP 관리에서 현재 PC IP를 등록하세요.";
                                    return TossApiResult<JObject>.Fail(_circuitOpenReason, 403, apiErr.Code, ipBlocked: true, circuitOpen: true);
                                }
                                RegisterFailure($"권한 부족(403): {apiErr.Message}");
                                return TossApiResult<JObject>.Fail($"권한 부족(403): {apiErr.Message}", 403, apiErr.Code, circuitOpen: _isCircuitOpen);
                            }

                            if (code == 429)
                            {
                                RegisterFailure("요청 한도 초과(429).");
                                return TossApiResult<JObject>.Fail("토스 API 요청 한도를 초과했습니다(429). 잠시 후 다시 시도하세요.", 429, "rate-limit-exceeded", circuitOpen: _isCircuitOpen, rateLimited: true);
                            }

                            if (code >= 500)
                            {
                                RegisterFailure($"토스 API 서버 오류({code}).");
                            }

                            return TossApiResult<JObject>.Fail(
                                $"API 요청 실패({code} {apiErr.Code}): {apiErr.Message}".Trim(),
                                code,
                                apiErr.Code,
                                circuitOpen: _isCircuitOpen);
                        }
                    }
                }
                catch (Exception ex)
                {
                    RegisterFailure($"네트워크 오류: {ex.Message}");
                    return TossApiResult<JObject>.Fail($"API 통신 오류: {ex.Message}", 0, "network_error", circuitOpen: _isCircuitOpen);
                }
            }
        }

        private void RegisterFailure(string reason)
        {
            _consecutiveFailures++;
            if (_consecutiveFailures >= MaxConsecutiveFailuresBeforeTrip)
            {
                _isCircuitOpen = true;
                _circuitOpenReason = $"연속 {_consecutiveFailures}회 실패로 연결이 일시 잠겼습니다. ({reason})";
            }
        }

        private static TossApiResult<T> PropagateFail<T>(TossApiResult<JObject> src)
        {
            return TossApiResult<T>.Fail(src.ErrorMessage, src.StatusCode, src.ErrorCode, src.IsIpBlocked, src.IsAuthCircuitOpen, src.IsRateLimited);
        }

        private static (string Error, string Description) ParseOAuthError(string body)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(body))
                {
                    var jo = JObject.Parse(body);
                    return (jo["error"]?.ToString() ?? string.Empty, jo["error_description"]?.ToString() ?? string.Empty);
                }
            }
            catch { }
            return (string.Empty, string.Empty);
        }

        private static (string Code, string Message) ParseApiError(string body)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(body))
                {
                    var jo = JObject.Parse(body);
                    var err = jo["error"] as JObject;
                    if (err != null)
                    {
                        return (err["code"]?.ToString() ?? string.Empty, err["message"]?.ToString() ?? string.Empty);
                    }
                    return (jo["code"]?.ToString() ?? string.Empty, jo["message"]?.ToString() ?? string.Empty);
                }
            }
            catch { }
            return (string.Empty, string.Empty);
        }

        private static JArray ExtractResultArray(JObject root, params string[] candidateProperties)
        {
            if (root == null) return null;
            var resultToken = root["result"];
            if (resultToken is JArray directArr) return directArr;
            if (resultToken is JObject resultObj)
            {
                foreach (var prop in candidateProperties)
                {
                    if (resultObj[prop] is JArray nestedArr) return nestedArr;
                }
            }
            foreach (var prop in candidateProperties)
            {
                if (root[prop] is JArray topArr) return topArr;
            }
            return null;
        }

        private static decimal ParseDecimal(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return 0m;
            if (decimal.TryParse(token.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal val))
                return val;
            return 0m;
        }

        private static decimal? ParseNullableDecimal(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return null;
            if (decimal.TryParse(token.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal val))
                return val;
            return null;
        }

        private static decimal ParseNestedMoney(JToken token, string currency)
        {
            if (token == null || token.Type == JTokenType.Null) return 0m;
            if (token is JObject obj)
            {
                string key = string.Equals(currency, "USD", StringComparison.OrdinalIgnoreCase) ? "usd" : "krw";
                if (obj[key] != null) return ParseDecimal(obj[key]);
                if (obj["amount"] != null) return ParseDecimal(obj["amount"]);
                if (obj["krw"] != null) return ParseDecimal(obj["krw"]);
                if (obj["usd"] != null) return ParseDecimal(obj["usd"]);
                return 0m;
            }
            return ParseDecimal(token);
        }

        public static string MaskAccountNumber(string accountNumber)
        {
            if (string.IsNullOrWhiteSpace(accountNumber)) return string.Empty;
            string clean = accountNumber.Trim();
            if (clean.Length <= 4) return "****";
            return new string('*', clean.Length - 4) + clean.Substring(clean.Length - 4);
        }

        public void Dispose()
        {
            if (_ownsHttpClient)
            {
                _httpClient?.Dispose();
            }
            _tokenLock?.Dispose();
        }
    }
}
