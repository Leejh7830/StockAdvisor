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
        private static readonly HashSet<string> _recordedBuyDayKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _rejectedDedupKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static bool _isSeeded = false;
        private static bool _isRejectedSeeded = false;
        private static bool _isMetaMigrated = false;
        private static string _fallbackLegacyDir = null;
        public static string LastMigrationWarning { get; private set; } = string.Empty;

        public static readonly string[] ScorecardFileNames = new[]
        {
            "recommendations.jsonl",
            "outcomes.jsonl",
            "rejected_signals.jsonl",
            "rejected_outcomes.jsonl"
        };
        /// <summary>
        /// [Muse BK] 명시적 판정 로직 버전 상수.
        /// 점수 가중치·손절 공식·매수 판정 기준·안전벨트가 실제로 변경될 때만 수동으로 인상합니다.
        /// v1.0-freeze -> v1.1-guard (Round 39): BZ 시장경보 관망 가드 + CB 손절 후 재진입 대기 규칙 도입.
        /// </summary>
        public const string CurrentStrategyVersion = "v1.1-guard";

        private static string _cachedCodeCommit = null;

        /// <summary>
        /// 테스트용 저장소 루트 경로 오버라이드 (null이면 실앱에서 FindRepositoryRoot 사용, 단 Util.MetaFolderOverride가 설정된 테스트에서는 실저장소 자동 이관 차단)
        /// </summary>
        public static string RepositoryRootOverride { get; set; } = null;

        /// <summary>
        /// 테스트용 시장 날짜 공급자 (null이면 운영 기본값 KR: KST / US: ET 사용)
        /// </summary>
        public static Func<MarketRegion, DateTime> MarketDateProvider { get; set; } = null;

        /// <summary>
        /// 테스트용 파일 경로 오버라이드 (null이면 프로젝트 루트의 recommendations.jsonl 사용)
        /// </summary>
        public static string LogFilePathOverride { get; set; }

        /// <summary>
        /// 테스트용 탈락·차단 종목 기록 경로 오버라이드 (null이면 프로젝트 루트의 rejected_signals.jsonl 사용)
        /// </summary>
        public static string RejectedLogFilePathOverride { get; set; }

        /// <summary>
        /// 테스트 격리를 위해 메모리 내 중복 방지 상태를 초기화합니다.
        /// </summary>
        public static void ResetStateForTesting()
        {
            lock (_syncLock)
            {
                _lastStateByKey.Clear();
                _recordedBuyDayKeys.Clear();
                _rejectedDedupKeys.Clear();
                _isSeeded = false;
                _isRejectedSeeded = false;
                _isMetaMigrated = false;
                _fallbackLegacyDir = null;
                LastMigrationWarning = string.Empty;
                MarketDateProvider = null;
            }
        }

        /// <summary>
        /// [Muse CP / Round 59] 기존 프로젝트 루트 또는 이원화된 루트 `_meta`에 흩어져 있던 성적표 4종을
        /// 단일 정본 `Util.MetaFolder`(실행경로 `_meta`)로 1회 자동 이동·병합합니다.
        /// 동일 파일이 양쪽에 있으면 정본 줄을 보존하고 없는 줄만 중복 없이 병합하며,
        /// 이동 실패 시 기록 소실·분산을 막기 위해 기존 경로를 계속 사용하도록 폴백하고 경고를 남깁니다.
        /// </summary>
        public static (bool Success, bool UsedFallback, int MovedCount, string Warning) MigrateScorecardFilesToMeta(string legacySourceDir, string canonicalMetaDir)
        {
            int moved = 0;
            try
            {
                if (string.IsNullOrWhiteSpace(legacySourceDir) || string.IsNullOrWhiteSpace(canonicalMetaDir))
                {
                    return (false, true, 0, "경로가 비어 있어 기존 경로를 유지합니다.");
                }

                string normSrc = Path.GetFullPath(legacySourceDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string normDst = Path.GetFullPath(canonicalMetaDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (string.Equals(normSrc, normDst, StringComparison.OrdinalIgnoreCase))
                {
                    return (true, false, 0, string.Empty);
                }

                // 옮길 레거시 파일이 하나라도 있는지 확인
                var existingLegacyFiles = new List<string>();
                if (Directory.Exists(normSrc))
                {
                    foreach (string fileName in ScorecardFileNames)
                    {
                        string src = Path.Combine(normSrc, fileName);
                        if (File.Exists(src)) existingLegacyFiles.Add(fileName);
                    }
                }

                if (existingLegacyFiles.Count == 0)
                {
                    return (true, false, 0, string.Empty);
                }

                if (!Directory.Exists(normDst))
                {
                    Directory.CreateDirectory(normDst);
                }

                // 1단계: 모든 대상 파일을 정본 _meta로 안전 복사/중복제외 병합 (중간 실패 시 원본 100% 무손실 보존)
                foreach (string fileName in existingLegacyFiles)
                {
                    string src = Path.Combine(normSrc, fileName);
                    string dst = Path.Combine(normDst, fileName);
                    if (!File.Exists(dst))
                    {
                        File.Copy(src, dst, overwrite: false);
                    }
                    else
                    {
                        var existingLines = new HashSet<string>(File.ReadAllLines(dst, Encoding.UTF8), StringComparer.Ordinal);
                        var toAppend = new List<string>();
                        foreach (string line in File.ReadAllLines(src, Encoding.UTF8))
                        {
                            if (!string.IsNullOrWhiteSpace(line) && existingLines.Add(line))
                            {
                                toAppend.Add(line);
                            }
                        }
                        if (toAppend.Count > 0)
                        {
                            File.AppendAllLines(dst, toAppend, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                        }
                    }
                }

                // 2단계: 모든 파일이 정본 _meta에 안착한 뒤에만 레거시 원본을 1세대 백업(*.migrated.bak)으로 보존 후 원경로 정리
                // [Muse CQ-1 / CR-1] 원본 무백업 삭제 금지 + 백업/정리 실패 시 조용히 성공 집계하지 않고 경고 로그 기록 및 moved 집계 제외
                var backupWarnings = new List<string>();
                foreach (string fileName in existingLegacyFiles)
                {
                    string src = Path.Combine(normSrc, fileName);
                    string bakPath = src + ".migrated.bak";
                    try
                    {
                        File.Copy(src, bakPath, overwrite: true);
                        File.Delete(src);
                        moved++;
                    }
                    catch (Exception bakEx)
                    {
                        backupWarnings.Add($"{fileName}({bakEx.Message})");
                        LogManager.LogException(bakEx, LogManager.Level.Warning, "RecommendationLogService.MigrateScorecardFilesToMeta.Backup");
                    }
                }

                string partialWarn = backupWarnings.Count > 0
                    ? $"⚠️ 성적표 정본 병합은 완료했으나 레거시 백업/정리 일부 실패: {string.Join(", ", backupWarnings)}"
                    : string.Empty;
                return (true, false, moved, partialWarn);
            }
            catch (Exception ex)
            {
                string warn = $"⚠️ 성적표 파일 _meta 통일 이동 실패 ({ex.Message}) — 기록 소실 방지를 위해 기존 경로를 계속 사용합니다.";
                LogManager.LogException(ex, LogManager.Level.Warning, "RecommendationLogService.MigrateScorecardFilesToMeta");
                return (false, true, moved, warn);
            }
        }

        /// <summary>
        /// [Muse CP / CQ-2] 실앱 진입점(컨트롤 생성자)에서 명시적으로 1회만 호출하는 레거시 성적표 이관(opt-in).
        /// 경로 조회 함수(`ResolveScorecardDirectory`)에는 파일 이동 부작용을 두지 않습니다.
        /// </summary>
        public static void RunOneTimeLegacyMigration()
        {
            string canonicalMeta = Util.MetaFolder;

            lock (_syncLock)
            {
                if (_isMetaMigrated) return;

                // [안전 격리 가드] 테스트 등에서 Util.MetaFolderOverride만 설정한 경우 실제 저장소 루트/실데이터를 절대 건드리지 않음
                string repoRoot = !string.IsNullOrWhiteSpace(RepositoryRootOverride)
                    ? RepositoryRootOverride
                    : (string.IsNullOrWhiteSpace(Util.MetaFolderOverride)
                        ? (FindRepositoryRoot(AppDomain.CurrentDomain.BaseDirectory) ?? FindRepositoryRoot(Environment.CurrentDirectory))
                        : null);

                if (!string.IsNullOrWhiteSpace(repoRoot))
                {
                    // 1) 프로젝트 루트 직하 레거시 파일 이관 (원본은 *.migrated.bak 1세대 백업 보존)
                    var migRoot = MigrateScorecardFilesToMeta(repoRoot, canonicalMeta);
                    if (migRoot.UsedFallback)
                    {
                        _fallbackLegacyDir = repoRoot;
                        LastMigrationWarning = migRoot.Warning ?? string.Empty;
                    }
                    else
                    {
                        // 2) 이원화됐던 프로젝트 루트 `_meta` 잔존 파일도 정본 `Util.MetaFolder`로 병합·이관
                        string repoMeta = Path.Combine(repoRoot, "_meta");
                        var migRepoMeta = MigrateScorecardFilesToMeta(repoMeta, canonicalMeta);
                        if (migRepoMeta.UsedFallback)
                        {
                            _fallbackLegacyDir = repoMeta;
                            LastMigrationWarning = migRepoMeta.Warning ?? string.Empty;
                        }
                    }
                }
                _isMetaMigrated = true;
            }
        }

        /// <summary>
        /// [Muse CP / CQ-2] 모든 사용자 데이터(포트폴리오·옵션·복기·알림·성적표 4종)의 단일 정본 폴더 `Util.MetaFolder`를 순수 조회합니다.
        /// 파일 이동·삭제 등 디스크 부작용이 전혀 없으며, 레거시 이관은 실앱 진입점의 `RunOneTimeLegacyMigration()`에서만 opt-in 수행됩니다.
        /// </summary>
        public static string ResolveScorecardDirectory()
        {
            lock (_syncLock)
            {
                return !string.IsNullOrWhiteSpace(_fallbackLegacyDir) ? _fallbackLegacyDir : Util.MetaFolder;
            }
        }

        public static string ResolveLogFilePath()
        {
            if (!string.IsNullOrWhiteSpace(LogFilePathOverride))
            {
                return LogFilePathOverride;
            }

            return Path.Combine(ResolveScorecardDirectory(), "recommendations.jsonl");
        }

        public static string ResolveRejectedLogFilePath()
        {
            if (!string.IsNullOrWhiteSpace(RejectedLogFilePathOverride))
            {
                return RejectedLogFilePathOverride;
            }

            string recPath = ResolveLogFilePath();
            string dir = Path.GetDirectoryName(recPath) ?? AppDomain.CurrentDomain.BaseDirectory;
            return Path.Combine(dir, "rejected_signals.jsonl");
        }

        /// <summary>
        /// 기준 근접 탈락(near_miss) 및 실제 가드 차단(guard_blocked) 종목을
        /// recommendations.jsonl과 분리된 rejected_signals.jsonl에 1일·1사유당 1회만 기록합니다.
        /// (6점이더라도 차트·수급 기본 조건 미달이거나 보유 중 추매 제한만 걸린 경우는 guard_blocked로 오분류하지 않음)
        /// </summary>
        public static bool RecordRejectedIfEligible(StockHoldingItem item, StockVerdictInfo verdict, MarketRegion market)
        {
            if (item == null || verdict == null || verdict.CanBuy || string.IsNullOrWhiteSpace(item.StockCode)) return false;
            if (item.FinalScore < 5) return false; // 4점 이하 명백한 비매수/회피 종목은 노이즈 방지를 위해 기록 제외

            var appliedGuards = BuildAppliedGuards(item);

            // [Muse J·O] 판정기(StockVerdictHelper.Evaluate)가 직접 부여한 RejectionCategory를 단일 진실 원천(SSOT)으로 사용
            // 장기 ETF·스팩·우선주("excluded") 및 지뢰·손절이탈·F등급("avoid")은 탈락/근접 분석 대상이 아니므로 기록 제외
            string decision = !string.IsNullOrWhiteSpace(verdict.RejectionCategory)
                ? verdict.RejectionCategory
                : "near_miss";
            if (string.Equals(decision, "excluded", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(decision, "avoid", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string marketCode = market == MarketRegion.US ? "US" : "KR";
            string normTicker = item.StockCode.Trim().TrimStart('0');
            if (string.IsNullOrEmpty(normTicker)) normTicker = item.StockCode.Trim();
            // [Muse L] 중복 억제 날짜를 PC 로컬이 아닌 시장별 거래일(KR: KST, US: ET) 기준으로 통일
            DateTime marketDate = market == MarketRegion.US ? StockVerdictHelper.UsNow : StockVerdictHelper.KstNow;
            string todayKey = marketDate.ToString("yyyy-MM-dd");
            string primaryReason = (verdict.BadgeText ?? "관망").Trim();
            string dedupKey = $"{marketCode}:{normTicker}:{todayKey}:{decision}:{primaryReason}";

            string path = ResolveRejectedLogFilePath();
            lock (_syncLock)
            {
                EnsureRejectedSeededFromFileNoLock(path);
                if (_rejectedDedupKeys.Contains(dedupKey)) return false;

                string recSource = item.IsAutoAdded ? "portfolio_auto" : "portfolio";
                var record = BuildRecordObject(item, verdict, marketCode, primaryReason, source: recSource, decision: decision, precomputedGuards: appliedGuards);
                string line = JsonConvert.SerializeObject(record, Formatting.None);

                try
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                    File.AppendAllText(path, line + Environment.NewLine, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    _rejectedDedupKeys.Add(dedupKey);
                    return true;
                }
                catch (Exception ex)
                {
                    LogManager.LogException(ex, LogManager.Level.Warning, "RecommendationLogService.RecordRejectedIfEligible");
                    return false;
                }
            }
        }

        /// <summary>
        /// [Muse AK] 시장 거래일(KR: KST / US: ET) 기준으로 종목당 1일 1회만 매수 추천을 기록합니다.
        /// 같은 날 판정 라벨 왕복("매수추천"↔"매수추천(눌림목)"), 장중 매수→비매수→매수 왕복, 재시작 후 재기록을 모두 차단하며,
        /// 다음 거래일의 새 추천은 정상 기록합니다.
        /// 반환값: 실제로 새 줄을 기록했으면 true, 중복이거나 비매수 판정이면 false.
        /// </summary>
        public static bool RecordIfBuyTransition(StockHoldingItem item, StockVerdictInfo verdict, MarketRegion market, BuyPriorityRankInfo priorityInfo = null)
        {
            if (item == null || verdict == null || string.IsNullOrWhiteSpace(item.StockCode)) return false;

            string path = ResolveLogFilePath();
            string normTicker = item.StockCode.Trim().TrimStart('0');
            if (string.IsNullOrEmpty(normTicker)) normTicker = item.StockCode.Trim();
            string marketCode = market == MarketRegion.US ? "US" : "KR";
            string stateKey = $"{marketCode}:{normTicker}";
            DateTime marketDate = MarketDateProvider != null
                ? MarketDateProvider(market)
                : (market == MarketRegion.US ? StockVerdictHelper.UsNow : StockVerdictHelper.KstNow);
            string dayKey = $"{marketCode}:{normTicker}:{marketDate:yyyy-MM-dd}";

            string actionText = BuildActionLabel(item, verdict);

            lock (_syncLock)
            {
                EnsureSeededFromFileNoLock(path);

                if (!verdict.CanBuy)
                {
                    _lastStateByKey[stateKey] = "NON_BUY";
                    return false;
                }

                // 같은 시장 거래일에 해당 종목이 이미 기록되어 있으면 라벨 변경·비매수 경유·재시작 여부와 무관하게 중복 차단
                if (_recordedBuyDayKeys.Contains(dayKey))
                {
                    return false;
                }

                string recSource = item.IsAutoAdded ? "portfolio_auto" : "portfolio";
                var record = BuildRecordObject(item, verdict, marketCode, actionText, source: recSource, decision: "buy", priorityInfo: priorityInfo);
                string line = JsonConvert.SerializeObject(record, Formatting.None);

                try
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                    File.AppendAllText(path, line + Environment.NewLine, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    _recordedBuyDayKeys.Add(dayKey);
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

        private static List<string> BuildAppliedGuards(StockHoldingItem item)
        {
            var appliedGuards = new List<string>();
            if (StockVerdictHelper.IsFearDefenseMode) appliedGuards.Add("fear_defense_mode");
            if (!StockVerdictHelper.IsMarketTemperatureValid) appliedGuards.Add("market_temp_unavailable");
            if (!item.IsSupplyDataValid) appliedGuards.Add("supply_data_missing");
            if (!item.IsFinanceDataValid) appliedGuards.Add("finance_data_missing");
            if (!item.IsDisclosureDataValid) appliedGuards.Add("disclosure_data_missing");
            if (item.HasCriticalLandmine) appliedGuards.Add("critical_landmine");
            if (StockVerdictHelper.IsMarketWarningActive(item)) appliedGuards.Add("market_warning_guard");
            if (StockVerdictHelper.IsStopLossCooldownActive(item)) appliedGuards.Add("stop_loss_cooldown_guard");
            if (item.ChangeRate <= StockVerdictHelper.PlungeThresholdPercent) appliedGuards.Add("sharp_drop_guard");
            if (item.Rsi >= 68.0m || (item.TimingBadge != null && item.TimingBadge.Contains("과열"))) appliedGuards.Add("rsi_overheat_guard");
            else if (item.Rsi >= 65.0m && item.Quantity == 0) appliedGuards.Add("rsi_pre_overheat_guard");
            if (item.Rsi > 0m && item.Rsi <= 36.5m) appliedGuards.Add("oversold_zone_guard");
            if (!string.IsNullOrEmpty(item.MajorSupplyBadge) &&
                (item.MajorSupplyBadge.Contains("쌍끌이매도") ||
                 (item.MajorSupplyBadge.Contains("메이저") && item.MajorSupplyBadge.Contains("매도"))))
            {
                appliedGuards.Add("major_sell_guard");
            }
            if ((item.RecommendedBuyPrice > 0m && item.CurrentPrice > item.RecommendedBuyPrice * 1.035m) ||
                (item.TimingBadge != null && item.TimingBadge.Contains("눌림목 대기")))
            {
                appliedGuards.Add("pullback_disparity_guard");
            }
            if (item.Quantity <= 0 && MarketFormatHelper.DetectMarket(item.StockCode) == MarketRegion.US)
            {
                bool hasUpcomingUsEarnings = (item.EarningsDaysRemaining.HasValue && item.EarningsDaysRemaining.Value >= 0 && item.EarningsDaysRemaining.Value <= 3) ||
                                             EarningsRadarService.GetUpcomingUsEarnings(item.StockCode, 3) != null;
                if (hasUpcomingUsEarnings)
                {
                    appliedGuards.Add("us_earnings_d3_guard");
                }
            }
            return appliedGuards;
        }

        private static object BuildRecordObject(
            StockHoldingItem item,
            StockVerdictInfo verdict,
            string marketCode,
            string actionText,
            string source = "portfolio",
            string decision = "buy",
            List<string> precomputedGuards = null,
            BuyPriorityRankInfo priorityInfo = null)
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

            var appliedGuards = precomputedGuards ?? BuildAppliedGuards(item);

            DateTimeOffset nowDto = DateTimeOffset.Now;
            string tsNow = nowDto.ToString("yyyy-MM-ddTHH:mm:sszzz");
            string normTicker = (item.StockCode ?? string.Empty).Trim().TrimStart('0');
            if (string.IsNullOrEmpty(normTicker)) normTicker = (item.StockCode ?? string.Empty).Trim();
            string signalId = $"{marketCode}:{normTicker}:{tsNow}";
            MarketRegion region = string.Equals(marketCode, "US", StringComparison.OrdinalIgnoreCase) ? MarketRegion.US : MarketRegion.KR;
            string signalMarketDate = StockVerdictHelper.ToMarketDateString(nowDto, region);
            string marketSession = StockVerdictHelper.IsRegularMarketHours(region) ? "regular" : "after_hours";

            string expectedBenchSymbol = region == MarketRegion.US ? ".INX" : "KOSPI";
            decimal? benchAtSignal = (StockVerdictHelper.IsMarketTemperatureValid &&
                                      StockVerdictHelper.CurrentBenchmarkPrice > 0m &&
                                      string.Equals(StockVerdictHelper.CurrentBenchmarkSymbol, expectedBenchSymbol, StringComparison.OrdinalIgnoreCase))
                ? (decimal?)StockVerdictHelper.CurrentBenchmarkPrice
                : null;
            decimal? rs20dPct = (benchAtSignal.HasValue && item.Return20DayPercent.HasValue && StockVerdictHelper.CurrentBenchmark20DayReturnPercent.HasValue)
                ? (decimal?)Math.Round(item.Return20DayPercent.Value - StockVerdictHelper.CurrentBenchmark20DayReturnPercent.Value, 2)
                : null;

            return new
            {
                schema_version = 2,
                signal_id = signalId,
                ts = tsNow,
                signal_market_date = signalMarketDate,
                source = source,
                decision = decision,
                ticker = item.StockCode,
                name = item.StockName,
                market = marketCode,
                market_session = marketSession,
                action = actionText,
                price_at_signal = item.CurrentPrice,
                benchmark_symbol = expectedBenchSymbol,
                benchmark_at_signal = benchAtSignal,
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
                    atr_pct = item.AtrPercent > 0m ? (decimal?)item.AtrPercent : null,
                    return_5d_pct = item.Return5DayPercent,
                    return_20d_pct = item.Return20DayPercent,
                    rs_20d_pct = rs20dPct,
                    annualized_volatility_pct = item.AnnualizedVolatilityPercent,
                    bollinger_pct_b = item.BollingerPercentB,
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
                horizon_unit = "trading_days",
                strategy_version = ResolveStrategyVersion(),
                code_commit = ResolveCodeCommit(),
                is_post_stoploss_reentry = StockVerdictHelper.IsWithinPostStopLossWindow(item, 14),
                rank_rule_version = priorityInfo != null ? BuyPriorityRankService.RankRuleVersion : null,
                priority_rank = priorityInfo != null ? (int?)priorityInfo.Rank : null,
                priority_candidate_count = priorityInfo != null ? (int?)priorityInfo.CandidateCount : null,
                priority_score = priorityInfo != null ? (decimal?)priorityInfo.PriorityScore : null,
                priority_components = priorityInfo != null ? new
                {
                    is_held = priorityInfo.IsHeld,
                    entry_gap_pct = priorityInfo.EntryGapPct,
                    landmine_priority = priorityInfo.LandminePriority,
                    landmine_label = priorityInfo.LandmineLabel,
                    supply_priority = priorityInfo.SupplyPriority,
                    supply_label = priorityInfo.SupplyLabel,
                    rsi = priorityInfo.Rsi,
                    risk_score = priorityInfo.RiskScore
                } : null
            };
        }

        private static void EnsureRejectedSeededFromFileNoLock(string path)
        {
            if (_isRejectedSeeded) return;
            _isRejectedSeeded = true;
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
                        string ts = obj["ts"]?.ToString() ?? string.Empty;
                        MarketRegion mktRegion = string.Equals(mkt, "US", StringComparison.OrdinalIgnoreCase) ? MarketRegion.US : MarketRegion.KR;
                        string day = string.Empty;
                        if (DateTimeOffset.TryParse(ts, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out DateTimeOffset parsedTs))
                        {
                            day = StockVerdictHelper.ToMarketDateString(parsedTs, mktRegion);
                        }
                        else if (ts.Length >= 10)
                        {
                            day = ts.Substring(0, 10);
                        }
                        string dec = obj["decision"]?.ToString() ?? "guard_blocked";
                        string act = (obj["action"]?.ToString() ?? "관망").Trim();
                        if (!string.IsNullOrEmpty(ticker) && !string.IsNullOrEmpty(day))
                        {
                            _rejectedDedupKeys.Add($"{mkt}:{ticker}:{day}:{dec}:{act}");
                        }
                    }
                    catch { }
                }
            }
            catch { }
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
                        Newtonsoft.Json.Linq.JObject obj;
                        using (var sr = new StringReader(rawLine))
                        using (var jr = new JsonTextReader(sr) { DateParseHandling = DateParseHandling.None })
                        {
                            obj = Newtonsoft.Json.Linq.JObject.Load(jr);
                        }
                        string mkt = obj["market"]?.ToString() ?? "KR";
                        string ticker = (obj["ticker"]?.ToString() ?? string.Empty).Trim().TrimStart('0');
                        if (string.IsNullOrEmpty(ticker)) ticker = (obj["ticker"]?.ToString() ?? string.Empty).Trim();
                        string act = obj["action"]?.ToString() ?? string.Empty;
                        string ts = obj["ts"]?.ToString() ?? string.Empty;
                        MarketRegion mktRegion = string.Equals(mkt, "US", StringComparison.OrdinalIgnoreCase) ? MarketRegion.US : MarketRegion.KR;
                        string day = string.Empty;
                        if (DateTimeOffset.TryParse(ts, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out DateTimeOffset parsedTs))
                        {
                            day = StockVerdictHelper.ToMarketDateString(parsedTs, mktRegion);
                        }
                        else if (ts.Length >= 10)
                        {
                            day = ts.Substring(0, 10);
                        }

                        if (!string.IsNullOrEmpty(ticker) && !string.IsNullOrEmpty(act))
                        {
                            _lastStateByKey[$"{mkt}:{ticker}"] = act;
                        }
                        if (!string.IsNullOrEmpty(ticker) && !string.IsNullOrEmpty(day))
                        {
                            _recordedBuyDayKeys.Add($"{mkt}:{ticker}:{day}");
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        public static string ResolveStrategyVersion()
        {
            return CurrentStrategyVersion;
        }

        public static string ResolveCodeCommit()
        {
            if (!string.IsNullOrEmpty(_cachedCodeCommit)) return _cachedCodeCommit;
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
                            _cachedCodeCommit = hash.Substring(0, 7);
                            return _cachedCodeCommit;
                        }
                    }
                }
            }
            catch { }
            _cachedCodeCommit = "unknown";
            return _cachedCodeCommit;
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
