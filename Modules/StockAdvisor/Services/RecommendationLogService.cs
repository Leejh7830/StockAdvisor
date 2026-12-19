using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using GateHelper.StockAdvisor.Models;
using Newtonsoft.Json;

namespace GateHelper.StockAdvisor.Services
{
    /// <summary>
    /// 신규 매수 추천 판정이 발생할 때만 프로젝트 루트의 recommendations.jsonl에
    /// 1줄 JSON(JSONL)으로 사후 검증용 스냅샷을 append하는 서비스.
    /// (동일 종목·동일 매수 판정 중복 기록 차단, 비밀 정보 0% 포함, Zero-Resource)
    /// </summary>
    public static class RecommendationLogService
    {
        private static readonly object _syncLock = new object();
        private static readonly Dictionary<string, string> _lastStateByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static bool _isSeeded = false;
        private static string _cachedStrategyVersion = null;

        /// <summary>
        /// 테스트용 파일 경로 오버라이드 (null이면 프로젝트 루트의 recommendations.jsonl 사용)
        /// </summary>
        public static string LogFilePathOverride { get; set; }

        /// <summary>
        /// 테스트 격리를 위해 메모리 내 중복 방지 상태를 초기화합니다.
        /// </summary>
        public static void ResetStateForTesting()
        {
            lock (_syncLock)
            {
                _lastStateByKey.Clear();
                _isSeeded = false;
            }
        }

        public static string ResolveLogFilePath()
        {
            if (!string.IsNullOrWhiteSpace(LogFilePathOverride))
            {
                return LogFilePathOverride;
            }

            string repoRoot = FindRepositoryRoot(AppDomain.CurrentDomain.BaseDirectory)
                              ?? FindRepositoryRoot(Environment.CurrentDirectory)
                              ?? AppDomain.CurrentDomain.BaseDirectory;
            return Path.Combine(repoRoot, "recommendations.jsonl");
        }

        /// <summary>
        /// 판정 상태가 새로 [매수추천]으로 전환되었을 때만 1줄 JSON을 append합니다.
        /// 반환값: 실제로 새 줄을 기록했으면 true, 중복이거나 비매수 판정이면 false.
        /// </summary>
        public static bool RecordIfBuyTransition(StockHoldingItem item, StockVerdictInfo verdict, MarketRegion market)
        {
            if (item == null || verdict == null || string.IsNullOrWhiteSpace(item.StockCode)) return false;

            string path = ResolveLogFilePath();
            string normTicker = item.StockCode.Trim().TrimStart('0');
            if (string.IsNullOrEmpty(normTicker)) normTicker = item.StockCode.Trim();
            string marketCode = market == MarketRegion.US ? "US" : "KR";
            string stateKey = $"{marketCode}:{normTicker}";

            string actionText = BuildActionLabel(item, verdict);

            lock (_syncLock)
            {
                EnsureSeededFromFileNoLock(path);

                if (!verdict.CanBuy)
                {
                    // 비매수 상태로 전환되었음을 기록해 두어, 추후 진짜 새 매수추천이 뜨면 다시 기록되도록 함
                    _lastStateByKey[stateKey] = "NON_BUY";
                    return false;
                }

                // 이미 동일한 매수 판정이 직전에 기록되어 있으면 중복 기록 차단
                if (_lastStateByKey.TryGetValue(stateKey, out string prevState) &&
                    string.Equals(prevState, actionText, StringComparison.Ordinal))
                {
                    return false;
                }

                var record = BuildRecordObject(item, verdict, marketCode, actionText);
                string line = JsonConvert.SerializeObject(record, Formatting.None);

                try
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                    File.AppendAllText(path, line + Environment.NewLine, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    _lastStateByKey[stateKey] = actionText;
                    return true;
                }
                catch (Exception ex)
                {
                    LogManager.LogException(ex, LogManager.Level.Warning, "RecommendationLogService.RecordIfBuyTransition");
                    return false;
                }
            }
        }

        private static string BuildActionLabel(StockHoldingItem item, StockVerdictInfo verdict)
        {
            string actionDisplay = verdict.BadgeText ?? string.Empty;
            if (verdict.CanBuy)
            {
                string tbRaw = item.TimingBadge ?? string.Empty;
                if (tbRaw.Contains("골든") || tbRaw.Contains("눌림목")) actionDisplay = "매수추천(눌림목)";
                else if (tbRaw.Contains("과매도")) actionDisplay = "매수추천(과매도)";
            }
            return actionDisplay;
        }

        private static object BuildRecordObject(StockHoldingItem item, StockVerdictInfo verdict, string marketCode, string actionText)
        {
            decimal targetPrice = item.RecommendedTargetPrice > 0m ? item.RecommendedTargetPrice : item.ResistancePrice;
            decimal stopPrice = item.TargetStopPrice > 0m
                ? item.TargetStopPrice
                : (item.SupportPrice > 0m ? Math.Round(item.SupportPrice * 0.97m, marketCode == "US" ? 2 : 0) : 0m);
            decimal supportDisp = (item.SupportPrice > 0m && item.CurrentPrice > 0m)
                ? Math.Round((item.CurrentPrice - item.SupportPrice) / item.SupportPrice * 100m, 2)
                : 0m;

            var reasons = new List<string>();
            if (!string.IsNullOrWhiteSpace(verdict.TitleText)) reasons.Add(verdict.TitleText.Trim());
            if (!string.IsNullOrWhiteSpace(verdict.GuideText)) reasons.Add(verdict.GuideText.Trim());
            if (!string.IsNullOrWhiteSpace(item.TimingBadge)) reasons.Add($"타이밍:{item.TimingBadge.Trim()}");
            if (!string.IsNullOrWhiteSpace(item.MajorSupplyBadge)) reasons.Add($"수급:{item.MajorSupplyBadge.Trim()}");
            if (!string.IsNullOrWhiteSpace(item.LandmineBadge)) reasons.Add($"지뢰검증:{item.LandmineBadge.Trim()}");

            var appliedGuards = new List<string>();
            if (StockVerdictHelper.IsFearDefenseMode) appliedGuards.Add("fear_defense_mode");
            if (!StockVerdictHelper.IsMarketTemperatureValid) appliedGuards.Add("market_temp_unavailable");
            if (!item.IsFinanceDataValid) appliedGuards.Add("finance_data_missing");
            if (!item.IsDisclosureDataValid) appliedGuards.Add("disclosure_data_missing");
            if (item.HasCriticalLandmine) appliedGuards.Add("critical_landmine");
            if (item.ChangeRate <= StockVerdictHelper.PlungeThresholdPercent) appliedGuards.Add("sharp_drop_guard");
            if (item.Rsi >= 68.0m) appliedGuards.Add("rsi_overheat_guard");

            return new
            {
                ts = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
                ticker = item.StockCode,
                name = item.StockName,
                market = marketCode,
                action = actionText,
                price_at_signal = item.CurrentPrice,
                scores = new
                {
                    total = item.FinalScore,
                    chart = item.ChartScore,
                    supply_finance = item.SupplyFinanceScore,
                    news_disclosure = item.NewsScore,
                    risk_reward = item.RiskScore
                },
                reasons = reasons,
                indicators = new
                {
                    rsi = item.Rsi,
                    volume_ratio = item.VolumeRatio,
                    recommended_buy_price = item.RecommendedBuyPrice,
                    support_price = item.SupportPrice,
                    support_disparity_pct = supportDisp,
                    resistance_price = item.ResistancePrice,
                    downside_risk_pct = item.DownsideRiskPercent,
                    change_rate = item.ChangeRate,
                    debt_ratio = item.DebtRatio,
                    consecutive_loss_years = item.ConsecutiveLossYears,
                    market_temperature = StockVerdictHelper.IsMarketTemperatureValid ? (decimal?)StockVerdictHelper.CurrentMarketTemperature : null
                },
                guards = appliedGuards,
                data_ok = new
                {
                    price_ok = item.IsPriceScrapeSuccess,
                    supply_ok = item.IsSupplyDataValid,
                    finance_ok = item.IsFinanceDataValid,
                    disclosure_ok = item.IsDisclosureDataValid,
                    market_temp_ok = StockVerdictHelper.IsMarketTemperatureValid
                },
                stop_loss = stopPrice,
                target = targetPrice,
                horizon_days = 20,
                strategy_version = ResolveStrategyVersion()
            };
        }

        private static void EnsureSeededFromFileNoLock(string path)
        {
            if (_isSeeded) return;
            _isSeeded = true;
            try
            {
                if (!File.Exists(path)) return;
                foreach (string rawLine in File.ReadLines(path))
                {
                    if (string.IsNullOrWhiteSpace(rawLine)) continue;
                    try
                    {
                        var obj = Newtonsoft.Json.Linq.JObject.Parse(rawLine);
                        string mkt = obj["market"]?.ToString() ?? "KR";
                        string ticker = (obj["ticker"]?.ToString() ?? string.Empty).Trim().TrimStart('0');
                        string act = obj["action"]?.ToString() ?? string.Empty;
                        if (!string.IsNullOrEmpty(ticker) && !string.IsNullOrEmpty(act))
                        {
                            _lastStateByKey[$"{mkt}:{ticker}"] = act;
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        public static string ResolveStrategyVersion()
        {
            if (!string.IsNullOrEmpty(_cachedStrategyVersion)) return _cachedStrategyVersion;
            try
            {
                string repoRoot = FindRepositoryRoot(AppDomain.CurrentDomain.BaseDirectory)
                                  ?? FindRepositoryRoot(Environment.CurrentDirectory);
                if (!string.IsNullOrEmpty(repoRoot))
                {
                    string headPath = Path.Combine(repoRoot, ".git", "HEAD");
                    if (File.Exists(headPath))
                    {
                        string headText = File.ReadAllText(headPath).Trim();
                        string hash = headText;
                        if (headText.StartsWith("ref:", StringComparison.OrdinalIgnoreCase))
                        {
                            string refRel = headText.Substring(4).Trim().Replace('/', Path.DirectorySeparatorChar);
                            string refPath = Path.Combine(repoRoot, ".git", refRel);
                            if (File.Exists(refPath))
                            {
                                hash = File.ReadAllText(refPath).Trim();
                            }
                        }
                        if (!string.IsNullOrWhiteSpace(hash) && hash.Length >= 7)
                        {
                            _cachedStrategyVersion = hash.Substring(0, 7);
                            return _cachedStrategyVersion;
                        }
                    }
                }
            }
            catch { }
            _cachedStrategyVersion = "unknown";
            return _cachedStrategyVersion;
        }

        private static string FindRepositoryRoot(string startDir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(startDir)) return null;
                var dir = new DirectoryInfo(startDir);
                for (int i = 0; i < 6 && dir != null; i++)
                {
                    if (File.Exists(Path.Combine(dir.FullName, "StockAdvisor.csproj")) ||
                        Directory.Exists(Path.Combine(dir.FullName, ".git")))
                    {
                        return dir.FullName;
                    }
                    dir = dir.Parent;
                }
            }
            catch { }
            return null;
        }
    }
}
