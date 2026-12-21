using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace GateHelper.StockAdvisor.Models
{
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
        public string Memo { get; set; } = string.Empty;

        [JsonIgnore]
        public bool IsBuyRecord => string.Equals(TradeType, "추가매수", StringComparison.OrdinalIgnoreCase);

        [JsonIgnore]
        public decimal RealizedProfit => IsBuyRecord ? 0m : (SellPrice - BuyPrice) * Quantity;

        [JsonIgnore]
        public decimal ProfitRate => (!IsBuyRecord && BuyPrice > 0m) ? Math.Round((SellPrice - BuyPrice) / BuyPrice * 100m, 2) : 0m;

        [JsonIgnore]
        public bool IsWin => !IsBuyRecord && SellPrice > BuyPrice;
    }

    /// <summary>
    /// 매매 복기 전용 독립 JSON 저장소 (평상시 0B 디스크 I/O, 기록/삭제 시에만 저장)
    /// </summary>
    public static class TradeJournalStorage
    {
        private static readonly string JournalFilePathKr = Path.Combine(Util.MetaFolder, "stock_trade_journal.json");
        private static readonly string JournalFilePathUs = Path.Combine(Util.MetaFolder, "stock_trade_journal_us.json");

        private static string GetFilePath(MarketRegion? market = null)
        {
            var m = market ?? MarketFormatHelper.ActiveMarket;
            return m == MarketRegion.US ? JournalFilePathUs : JournalFilePathKr;
        }

        public static List<TradeJournalEntry> LoadEntries(MarketRegion? market = null)
        {
            try
            {
                string path = GetFilePath(market);
                if (!File.Exists(path)) return new List<TradeJournalEntry>();
                string json = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(json)) return new List<TradeJournalEntry>();
                return JsonConvert.DeserializeObject<List<TradeJournalEntry>>(json) ?? new List<TradeJournalEntry>();
            }
            catch
            {
                return new List<TradeJournalEntry>();
            }
        }

        public static void SaveEntries(List<TradeJournalEntry> entries, MarketRegion? market = null)
        {
            try
            {
                string path = GetFilePath(market);
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                string json = JsonConvert.SerializeObject(entries ?? new List<TradeJournalEntry>(), Formatting.Indented);
                File.WriteAllText(path, json);
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "TradeJournalStorage.SaveEntries");
            }
        }
    }
}
