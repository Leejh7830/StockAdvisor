using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace GateHelper.StockAdvisor.Models
{
    /// <summary>
    /// [Muse CS / CT-1~CT-5] 매수·매도 수수료 및 증권거래세·제비용 단일 계산 SSOT
    ///
    /// [연도별 국내 증권거래세율 갱신 가이드]
    /// - 2026년 기준: 코스피 0.05%(증권거래세) + 0.15%(농어촌특별세) = 0.20%, 코스닥 0.20% (합산 동일 0.20%)
    /// - 국내 상장 ETF / ETN: 증권거래세법상 거래세 0.00% 면제
    /// - 향후 세법 개정 시 아래 `KrSellTaxRatePct_2026` 상수 1곳을 갱신하고,
    ///   성적표 가상 성과 기준(`OutcomeTrackingService.KrFeeTaxPercent`)도 함께 맞춥니다.
    /// </summary>
    public static class TradeCostHelper
    {
        public const decimal DefaultKrCommissionRatePct = 0.015m; // 국내 온라인 표준 0.015% (편도)
        public const decimal DefaultUsCommissionRatePct = 0.25m;  // 미국 온라인 표준 0.25% (편도)
        public const decimal KrSellTaxRatePct_2026 = 0.20m;       // 2026년 국내 일반주식 매도세율 0.20%
        public const decimal UsSellFeeRatePct = 0.01m;            // 미국 SEC/FINRA 제비용 기본 0.01% (양도세 연말 별도 정산)

        /// <summary>
        /// 테스트에서 AppSettings 파일 I/O 없이 시장별 수수료율을 주입할 때 사용 (실앱에서는 null)
        /// </summary>
        public static Func<MarketRegion, decimal> CommissionRateProviderOverride { get; set; }

        public static decimal GetConfiguredCommissionRatePct(MarketRegion market)
        {
            if (CommissionRateProviderOverride != null)
            {
                return ClampRate(CommissionRateProviderOverride(market));
            }

            try
            {
                var opts = Util_Option.LoadUserOptions();
                if (opts != null)
                {
                    return market == MarketRegion.US
                        ? ClampRate(opts.UsCommissionRatePct)
                        : ClampRate(opts.KrCommissionRatePct);
                }
            }
            catch { }

            return market == MarketRegion.US ? DefaultUsCommissionRatePct : DefaultKrCommissionRatePct;
        }

        public static decimal ClampRate(decimal ratePct)
        {
            if (ratePct < 0m) return 0m;
            if (ratePct > 5m) return 5m;
            return ratePct;
        }

        private static readonly string[] KrEtfPrefixBrands = new[]
        {
            "KODEX", "TIGER", "KBSTAR", "HANARO", "KOSEF", "ARIRANG",
            "KIWOOM", "TIMEFOLIO", "KOACT", "TREX", "KINDEX", "FOCUS", "SMART",
            "ACE", "SOL", "PLUS", "RISE", "WOORI", "1Q", "HK", "BNK", "WON", "VITA"
        };

        /// <summary>
        /// [Muse CU-1] 국내 상장 ETF/ETN 거래세 면제 여부 판별 (브랜드 접두사 단어 경계 검사로 일반 종목 오판 방지)
        /// </summary>
        public static bool IsTaxExemptKrEtfOrEtn(string stockName, bool isLongTermEtf = false)
        {
            if (isLongTermEtf) return true;
            if (string.IsNullOrWhiteSpace(stockName)) return false;

            string trimmed = stockName.Trim();
            string upper = trimmed.ToUpperInvariant();

            // 1) ETF / ETN 명시 키워드 (단어 경계 또는 끝자리)
            if (System.Text.RegularExpressions.Regex.IsMatch(upper, @"(^|[\s\(\)\[\]_\-])(ETF|ETN)($|[\s\(\)\[\]_\-])"))
            {
                return true;
            }

            // 2) 국내 ETF 운용사 브랜드 접두사 + 공백/구분자 경계 (예: "ACE 미국S&P500" OK, "ACETech"/"솔브레인" 제외)
            foreach (var brand in KrEtfPrefixBrands)
            {
                if (upper.Equals(brand, StringComparison.Ordinal)) return true;
                if (upper.StartsWith(brand + " ", StringComparison.Ordinal)
                    || upper.StartsWith(brand + "-", StringComparison.Ordinal)
                    || upper.StartsWith(brand + "_", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 편도 위탁수수료 계산 (KR: 원 미만 절사, US: 센트 소수 2자리 반올림)
        /// </summary>
        public static decimal CalculateCommission(decimal amount, MarketRegion market, decimal? customRatePct = null)
        {
            if (amount <= 0m) return 0m;
            decimal ratePct = customRatePct.HasValue ? ClampRate(customRatePct.Value) : GetConfiguredCommissionRatePct(market);
            if (ratePct <= 0m) return 0m;

            decimal raw = amount * (ratePct / 100m);
            return market == MarketRegion.US
                ? Math.Round(raw, 2, MidpointRounding.AwayFromZero)
                : Math.Floor(raw);
        }

        /// <summary>
        /// 매도 세금/제비용 계산
        /// - KR 일반주식: 2026년 0.20% (원 미만 절사)
        /// - KR ETF/ETN: 0.00% 면제
        /// - US: SEC/FINRA 제비용 0.01% (센트 반올림, 양도세 별도)
        /// </summary>
        public static (decimal TaxAmount, bool IsEtfExempt, string TaxRuleLabel) CalculateSellTax(
            decimal sellAmount,
            MarketRegion market,
            string stockName,
            bool isLongTermEtf = false)
        {
            if (market == MarketRegion.US)
            {
                decimal usFee = sellAmount > 0m
                    ? Math.Round(sellAmount * (UsSellFeeRatePct / 100m), 2, MidpointRounding.AwayFromZero)
                    : 0m;
                return (usFee, false, $"SEC/FINRA {UsSellFeeRatePct:0.00}% · 양도세 별도");
            }

            if (IsTaxExemptKrEtfOrEtn(stockName, isLongTermEtf))
            {
                return (0m, true, "ETF/ETN 거래세 면제 (0%)");
            }

            decimal krTax = sellAmount > 0m
                ? Math.Floor(sellAmount * (KrSellTaxRatePct_2026 / 100m))
                : 0m;
            return (krTax, false, $"2026 거래세 {KrSellTaxRatePct_2026:0.00}%");
        }
    }

    /// <summary>
    /// 독립 매매 복기 및 전략 승률 통계 기록 항목 (AI 진단평가 로직과 100% 분리)
    /// </summary>
    public class TradeJournalEntry
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public DateTime TradeDate { get; set; } = DateTime.Now;
        /// <summary>
        /// 거래 구분 ("매도" 기본값 — 기존 기록 100% 하위 호환 / "추가매수" — 승률·실현손익 집계 제외 이력용)
        /// </summary>
        public string TradeType { get; set; } = "매도";
        public string StockCode { get; set; } = string.Empty;
        public string StockName { get; set; } = string.Empty;
        public string EntryStrategy { get; set; } = "수동/기타";
        public string ExitReason { get; set; } = "수동 청산";
        public decimal BuyPrice { get; set; } = 0m;
        public decimal SellPrice { get; set; } = 0m;
        public int Quantity { get; set; } = 0;
        /// <summary>
        /// [Muse CS/CT-1] 매수 수수료 (기존 기록은 0으로 로드되어 100% 하위 호환)
        /// </summary>
        public decimal BuyCommission { get; set; } = 0m;
        /// <summary>
        /// [Muse CS/CT-1] 매도 수수료 (기존 기록은 0으로 로드되어 100% 하위 호환)
        /// </summary>
        public decimal Commission { get; set; } = 0m;
        /// <summary>
        /// [Muse CS] 매도 세금·제비용 (KR 거래세 / US SEC·FINRA, 기존 기록은 0으로 로드)
        /// </summary>
        public decimal Tax { get; set; } = 0m;
        public string Memo { get; set; } = string.Empty;

        [JsonIgnore]
        public bool IsBuyRecord => string.Equals(TradeType, "추가매수", StringComparison.OrdinalIgnoreCase);

        [JsonIgnore]
        public decimal TotalCost => BuyCommission + Commission + Tax;

        [JsonIgnore]
        public decimal RealizedProfit => IsBuyRecord ? 0m : ((SellPrice - BuyPrice) * Quantity) - TotalCost;

        [JsonIgnore]
        public decimal ProfitRate => (!IsBuyRecord && BuyPrice > 0m && Quantity > 0)
            ? Math.Round(RealizedProfit / (BuyPrice * Quantity) * 100m, 2)
            : 0m;

        [JsonIgnore]
        public bool IsWin => !IsBuyRecord && RealizedProfit > 0m;
    }

    /// <summary>
    /// 매매 복기 전용 독립 JSON 저장소 (평상시 0B 디스크 I/O, 기록/삭제 시에만 저장)
    /// </summary>
    public static class TradeJournalStorage
    {
        private static readonly string JournalFilePathKr = Path.Combine(Util.MetaFolder, "stock_trade_journal.json");
        private static readonly string JournalFilePathUs = Path.Combine(Util.MetaFolder, "stock_trade_journal_us.json");

        /// <summary>
        /// 테스트 전용 경로 오버라이드 (실앱에서는 null 유지)
        /// </summary>
        public static string FilePathOverride { get; set; }

        /// <summary>
        /// [Muse CG-2] 마지막 로드에서 손상/읽기 실패가 발생한 파일 경로 집합 (덮어쓰기 방지 가드)
        /// </summary>
        private static readonly HashSet<string> _corruptedFilePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static bool LastLoadCorrupted { get; private set; }
        public static string LastLoadError { get; private set; }

        private static string GetFilePath(MarketRegion? market = null)
        {
            if (!string.IsNullOrWhiteSpace(FilePathOverride)) return FilePathOverride;
            var m = market ?? MarketFormatHelper.ActiveMarket;
            return m == MarketRegion.US ? JournalFilePathUs : JournalFilePathKr;
        }

        public static bool TryLoadEntries(out List<TradeJournalEntry> entries, out bool fileCorrupted, out string error, MarketRegion? market = null)
        {
            entries = new List<TradeJournalEntry>();
            fileCorrupted = false;
            error = string.Empty;
            string path = GetFilePath(market);
            try
            {
                if (!File.Exists(path))
                {
                    _corruptedFilePaths.Remove(path);
                    LastLoadCorrupted = false;
                    LastLoadError = null;
                    return true;
                }

                string json = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(json))
                {
                    _corruptedFilePaths.Remove(path);
                    LastLoadCorrupted = false;
                    LastLoadError = null;
                    return true;
                }

                var parsed = JsonConvert.DeserializeObject<List<TradeJournalEntry>>(json);
                if (parsed == null)
                {
                    throw new JsonException("매매복기 JSON 역직렬화 결과가 null입니다.");
                }

                entries = parsed;
                _corruptedFilePaths.Remove(path);
                LastLoadCorrupted = false;
                LastLoadError = null;
                return true;
            }
            catch (Exception ex)
            {
                fileCorrupted = true;
                error = ex.Message;
                _corruptedFilePaths.Add(path);
                LastLoadCorrupted = true;
                LastLoadError = ex.Message;
                LogManager.LogException(ex, LogManager.Level.Warning, "TradeJournalStorage.TryLoadEntries");
                return false;
            }
        }

        public static List<TradeJournalEntry> LoadEntries(MarketRegion? market = null)
        {
            TryLoadEntries(out var entries, out _, out _, market);
            return entries;
        }

        public static bool SaveEntries(List<TradeJournalEntry> entries, MarketRegion? market = null)
        {
            try
            {
                string path = GetFilePath(market);
                // [Muse CG-2] 손상된 원본 파일이 로드 실패 상태이면 빈/부분 목록으로 원본을 덮어쓰지 않고 차단
                if (_corruptedFilePaths.Contains(path) && File.Exists(path))
                {
                    LogManager.LogException(new IOException("손상된 매매복기 원본 보호를 위해 덮어쓰기를 차단했습니다."), LogManager.Level.Warning, "TradeJournalStorage.SaveEntries");
                    return false;
                }

                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                string json = JsonConvert.SerializeObject(entries ?? new List<TradeJournalEntry>(), Formatting.Indented);
                File.WriteAllText(path, json);
                return true;
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "TradeJournalStorage.SaveEntries");
                return false;
            }
        }
    }
}
