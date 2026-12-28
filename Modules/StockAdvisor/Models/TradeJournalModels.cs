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
