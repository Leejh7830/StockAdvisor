using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using GateHelper.StockAdvisor.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GateHelper.StockAdvisor.Services
{
    public class DiagnosisResult
    {
        public bool IsSuccess { get; set; } = false;
        public bool IsFallbackUsed { get; set; } = false;
        public string ModelUsed { get; set; } = string.Empty;
        public string ErrorMessage { get; set; } = string.Empty;
        public int AiTargetCount { get; set; } = 0;
        public int SkippedLowGradeCount { get; set; } = 0;
        public MarketBriefing Briefing { get; set; } = new MarketBriefing();
        public List<StockRiskDiagnosis> ItemDiagnoses { get; set; } = new List<StockRiskDiagnosis>();
    }

    /// <summary>
    /// Gemini LLM 기반 주식 리스크 분석 및 3축 포지션 진단 서비스 (배치 분할 · SSOT 점수 정합성 보장)
    /// </summary>
    public static class GeminiRiskAdvisorService
    {
        private static readonly HttpClient _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(45)
        };

        public const string DefaultBatchModel = "gemini-3.5-flash-lite";
        public const string DefaultCoachingModel = "gemini-helium";

        // 무료 티어 최적 구성:
        // - 종목별 배치 분류·단건 진단: gemini-3.5-flash-lite (무료 ~500회/일) -> 3.1-flash-lite -> 3.6-flash
        // - 계좌 종합 코칭: gemini-helium (무료 ~20회/일 최상위) -> 3.6-flash -> 3.5-flash-lite
        public static readonly string[] BatchModelCandidates = new[]
        {
            "gemini-3.5-flash-lite",
            "gemini-3.1-flash-lite",
            "gemini-3.6-flash"
        };

        public static readonly string[] CoachingModelCandidates = new[]
        {
            "gemini-helium",
            "gemini-3.6-flash",
            "gemini-3.5-flash-lite"
        };

        private static string _activeModel = DefaultBatchModel;

        /// <summary>
        /// 구형·종료·자동라우팅 대상 모델명(1.5/2.0/2.5/latest 별칭)을 무료 최적 기본 모델(gemini-3.5-flash-lite)로 자동 보정합니다.
        /// </summary>
        public static string NormalizePreferredModel(string rawModel)
        {
            if (string.IsNullOrWhiteSpace(rawModel)) return DefaultBatchModel;
            string m = rawModel.Trim();
            if (m.StartsWith("gemini-1.5", StringComparison.OrdinalIgnoreCase) ||
                m.StartsWith("gemini-2.0", StringComparison.OrdinalIgnoreCase) ||
                m.StartsWith("gemini-2.5", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(m, "gemini-flash-latest", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(m, "gemini-flash-lite-latest", StringComparison.OrdinalIgnoreCase))
            {
                return DefaultBatchModel;
            }
            return m;
        }

        public static List<string> BuildBatchModelFallbackOrder(string preferredModel = null)
        {
            string pref = NormalizePreferredModel(string.IsNullOrWhiteSpace(preferredModel) ? UserPreferredModel : preferredModel);
            // [Muse AO] 배치·단건 경로는 무료 고한도·minimal 지원 후보군(BatchModelCandidates) 안으로 제한하여
            // 일 20회 한도 모델(gemini-helium 등)이 배치 1순위를 차지해 코칭 한도를 소모하거나 400을 유발하는 우회 차단
            bool isAllowedBatchModel = BatchModelCandidates.Contains(pref, StringComparer.OrdinalIgnoreCase);
            var list = new List<string> { isAllowedBatchModel ? pref : DefaultBatchModel };
            foreach (var m in BatchModelCandidates)
            {
                if (!list.Contains(m, StringComparer.OrdinalIgnoreCase)) list.Add(m);
            }
            return list;
        }

        public static List<string> BuildCoachingModelFallbackOrder()
        {
            return new List<string>(CoachingModelCandidates);
        }

        /// <summary>
        /// Gemini 3+/Helium 공식 REST 마이그레이션 규격에 맞춘 요청 본문 생성:
        /// - thinkingBudget 제거 -> thinkingLevel 사용 ("minimal": 고속 JSON 분류 / "low": 종합 코칭 추론)
        /// - deprecated 샘플링 파라미터(temperature/top_p/top_k) 제거
        /// - responseMimeType: "application/json" 유지
        /// </summary>
        public static string BuildGenerationRequestBody(string promptText, string modelName, string thinkingLevel, int maxOutputTokens)
        {
            string level = string.IsNullOrWhiteSpace(thinkingLevel) ? "minimal" : thinkingLevel.Trim().ToLowerInvariant();
            return JsonConvert.SerializeObject(new
            {
                contents = new[] { new { parts = new[] { new { text = promptText } } } },
                generationConfig = new
                {
                    maxOutputTokens = maxOutputTokens,
                    responseMimeType = "application/json",
                    thinkingConfig = new { thinkingLevel = level }
                }
            });
        }

        /// <summary>
        /// API 응답 JSON의 modelVersion(실제 응답 모델명)을 우선 추출하고, 없을 때만 요청 모델명으로 폴백합니다.
        /// </summary>
        public static string ResolveActualModelName(JObject resObj, string requestedModel)
        {
            string actual = resObj?["modelVersion"]?.ToString()?.Trim();
            return !string.IsNullOrWhiteSpace(actual) ? actual : (requestedModel ?? DefaultBatchModel);
        }

        public static string FormatEngineLabel(string actualModel, bool isFallbackModel)
        {
            string m = string.IsNullOrWhiteSpace(actualModel) ? DefaultBatchModel : actualModel.Trim();
            return isFallbackModel ? $"Gemini AI ({m} · 폴백)" : $"Gemini AI ({m})";
        }

        public static string UserPreferredModel
        {
            get
            {
                try
                {
                    return NormalizePreferredModel(Util_Option.LoadUserOptions()?.GeminiModel);
                }
                catch { }
                return DefaultBatchModel;
            }
            set
            {
                try
                {
                    string normalized = NormalizePreferredModel(value);
                    var opt = Util_Option.LoadUserOptions() ?? new AppSettings();
                    opt.GeminiModel = normalized;
                    Util_Option.SaveUserOptions(opt);
                    _activeModel = normalized;
                }
                catch { }
            }
        }

        public static string GetApiKey()
        {
            try
            {
                return Util_Option.LoadUserOptions()?.GeminiApiKey ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// 전체 일괄 AI 진단 대상 선별 기준: 보유 종목 전체 + 매수추천 종목 + S·A·B등급 관심종목만 Gemini AI 집중 호출
        /// (C·F등급 관심종목은 API 호출을 절약하여 자체 정량 룰로 0초 분류하고, 더블클릭 종목평가 시 단건 AI 진단 제공)
        /// </summary>
        public static bool IsEligibleForBatchAiDiagnosis(StockHoldingItem item)
        {
            if (item == null) return false;
            if (!item.IsWatchlist) return true; // 보유 종목은 등급 무관 100% AI 진단
            if (StockVerdictHelper.Evaluate(item).CanBuy) return true; // 매수추천 종목 포함
            if (item.HasCriticalLandmine) return false;

            var grade = GradeHelper.CalculateGrade(item.FinalScore, item.Rsi, item.ChangeRate);
            return grade == PositionGrade.A || grade == PositionGrade.B;
        }

        private static readonly Dictionary<string, StockRiskDiagnosis> _diagnosisCache = new Dictionary<string, StockRiskDiagnosis>(StringComparer.OrdinalIgnoreCase);
        private static readonly object _diagnosisCacheLock = new object();
        private static readonly TimeSpan DiagnosisCacheTtl = TimeSpan.FromMinutes(30);

        private static string NormalizeCacheKey(string stockCode)
        {
            return (stockCode ?? string.Empty).Trim().TrimStart('0').ToUpperInvariant();
        }

        public static void SeedCache(StockRiskDiagnosis diag)
        {
            if (diag == null || diag.IsFallbackRule || string.IsNullOrWhiteSpace(diag.StockCode)) return;
            if ((DateTime.Now - diag.DiagnosedAt) >= DiagnosisCacheTtl) return;
            string key = NormalizeCacheKey(diag.StockCode);
            if (string.IsNullOrEmpty(key)) return;
            lock (_diagnosisCacheLock)
            {
                _diagnosisCache[key] = diag;
            }
        }

        /// <summary>
        /// 종목평가창(더블클릭) 전용 1종목 초고속 단건 Gemini AI 진단 (30분 공유 캐시 히트 시 0토큰 즉시 반환)
        /// </summary>
        public static async Task<StockRiskDiagnosis> DiagnoseSingleStockAsync(StockHoldingItem item, GlobalMarketSnapshot marketIntel = null)
        {
            if (item == null) return null;

            // 1. 30분 공유 메모리 캐시 확인 (메인 AI 참모 진단 결과 또는 최근 단건 조회 결과 0토큰 재사용)
            string cacheKey = NormalizeCacheKey(item.StockCode);
            if (!string.IsNullOrEmpty(cacheKey))
            {
                lock (_diagnosisCacheLock)
                {
                    if (_diagnosisCache.TryGetValue(cacheKey, out var cached) &&
                        cached != null &&
                        !cached.IsFallbackRule &&
                        (DateTime.Now - cached.DiagnosedAt) < DiagnosisCacheTtl)
                    {
                        return cached;
                    }
                }
            }

            string apiKey = GetApiKey();
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                return RunHeuristicFallback(new List<StockHoldingItem> { item }, "Gemini API 키 미등록").ItemDiagnoses.FirstOrDefault();
            }

            try
            {
                var singleBatch = new List<StockHoldingItem> { item };
                var (ok, _, errMsg, _, diags) = await DiagnoseBatchWithGeminiAsync(singleBatch, marketIntel, apiKey, includeBriefing: false).ConfigureAwait(false);
                if (ok && diags != null && diags.Count > 0)
                {
                    return diags[0];
                }
                return RunHeuristicFallback(singleBatch, $"단건 AI 통신 실패({errMsg})").ItemDiagnoses.FirstOrDefault();
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "GeminiRiskAdvisorService.DiagnoseSingleStockAsync");
                return RunHeuristicFallback(new List<StockHoldingItem> { item }, $"단건 AI 예외({ex.Message})").ItemDiagnoses.FirstOrDefault();
            }
        }

        public static async Task<DiagnosisResult> DiagnosePortfolioAsync(List<StockHoldingItem> items, GlobalMarketSnapshot marketIntel = null)
        {
            var result = new DiagnosisResult();

            if (items == null || items.Count == 0)
            {
                result.ErrorMessage = "진단할 종목이 없습니다. 종목을 먼저 등록해 주세요.";
                return result;
            }

            string apiKey = GetApiKey();
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                return RunHeuristicFallback(items, "Gemini API 키 미등록 (자체 정량 룰 엔진 진단)");
            }

            try
            {
                // [스마트 2-Tier 선별] 보유 + 매수추천 + S·A·B등급만 Gemini AI 호출, 나머지 C·F 관심종목은 0초 정량 룰 분류
                var aiTargets = new List<StockHoldingItem>();
                var skippedLowGrade = new List<StockHoldingItem>();
                foreach (var itm in items)
                {
                    if (IsEligibleForBatchAiDiagnosis(itm))
                        aiTargets.Add(itm);
                    else
                        skippedLowGrade.Add(itm);
                }

                result.AiTargetCount = aiTargets.Count;
                result.SkippedLowGradeCount = skippedLowGrade.Count;

                // 보유 종목을 우선 배치하고, 12종목 단위로 안전하게 배치 분할 (응답 누락·토큰 잘림 원천 방지 + 2개 배치 병렬 처리)
                var orderedItems = aiTargets.OrderBy(x => x.IsWatchlist ? 1 : 0).ToList();
                const int batchSize = 12;
                int totalBatches = (int)Math.Ceiling((double)orderedItems.Count / batchSize);

                var batchResults = new (bool Ok, string ModelUsed, string Error, MarketBriefing Briefing, List<StockRiskDiagnosis> Diagnoses, List<StockHoldingItem> Batch)[totalBatches];
                if (totalBatches > 0)
                {
                    using (var sem = new System.Threading.SemaphoreSlim(2))
                    {
                        var tasks = new List<Task>();
                        for (int b = 0; b < totalBatches; b++)
                        {
                            int batchIdx = b;
                            var batch = orderedItems.Skip(batchIdx * batchSize).Take(batchSize).ToList();
                            bool includeBriefing = (batchIdx == 0);

                            tasks.Add(Task.Run(async () =>
                            {
                                await sem.WaitAsync().ConfigureAwait(false);
                                try
                                {
                                    var res = await DiagnoseBatchWithGeminiAsync(batch, marketIntel, apiKey, includeBriefing).ConfigureAwait(false);
                                    batchResults[batchIdx] = (res.Ok, res.ModelUsed, res.Error, res.Briefing, res.Diagnoses, batch);
                                }
                                finally
                                {
                                    sem.Release();
                                }
                            }));
                        }
                        await Task.WhenAll(tasks).ConfigureAwait(false);
                    }
                }

                var allDiagnoses = new List<StockRiskDiagnosis>();
                MarketBriefing primaryBriefing = null;
                string usedModel = string.Empty;
                string lastError = string.Empty;

                for (int b = 0; b < totalBatches; b++)
                {
                    var (ok, modelName, errMsg, briefing, batchDiags, batch) = batchResults[b];

                    if (!ok)
                    {
                        lastError = errMsg;
                        // 일부 배치 실패 시 해당 배치만 정량 룰 폴백으로 보완 (전체 실패 방지)
                        var fb = RunHeuristicFallback(batch, $"배치 {b + 1} 통신 실패({errMsg})");
                        if (primaryBriefing == null) primaryBriefing = fb.Briefing;
                        allDiagnoses.AddRange(fb.ItemDiagnoses);
                        continue;
                    }

                    if (string.IsNullOrEmpty(usedModel)) usedModel = modelName;
                    if (b == 0 && briefing != null) primaryBriefing = briefing;
                    allDiagnoses.AddRange(batchDiags);

                    // 응답에서 누락된 종목이 있으면 정량 룰로 안전 보완
                    var returnedCodes = new HashSet<string>(
                        batchDiags.Select(d => d.StockCode.TrimStart('0')),
                        StringComparer.OrdinalIgnoreCase);
                    var missing = batch.Where(x => !returnedCodes.Contains(x.StockCode.TrimStart('0'))).ToList();
                    if (missing.Count > 0)
                    {
                        var fbMissing = RunHeuristicFallback(missing, "AI 응답 누락 종목 자동 보완");
                        allDiagnoses.AddRange(fbMissing.ItemDiagnoses);
                    }
                }

                // C/F등급 관심종목은 API 호출 없이 자체 정량 룰 엔진으로 0초 분류 (더블클릭 시 단건 AI 진단 가능)
                if (skippedLowGrade.Count > 0)
                {
                    var fbSkipped = RunHeuristicFallback(skippedLowGrade, "C/F등급 API 절약 자동 분류 · 더블클릭 시 단건 AI 진단");
                    if (primaryBriefing == null) primaryBriefing = fbSkipped.Briefing;
                    allDiagnoses.AddRange(fbSkipped.ItemDiagnoses);
                }

                // 모든 AI 대상 배치가 실패했거나 AI 대상이 0건이었다면 폴백 플래그 명시
                if (string.IsNullOrEmpty(usedModel))
                {
                    result.IsSuccess = true;
                    result.IsFallbackUsed = true;
                    result.ModelUsed = "자체 정량 룰 엔진";
                    result.ErrorMessage = totalBatches == 0
                        ? "AI 대상 종목(보유/매수추천/S·A·B등급)이 없어 자체 정량 룰로 분류되었습니다."
                        : $"Gemini API 호출 실패({lastError})로 자체 정량 룰 진단으로 전환되었습니다.";
                    result.Briefing = primaryBriefing ?? new MarketBriefing();
                    result.ItemDiagnoses = allDiagnoses;
                    return result;
                }

                result.IsSuccess = true;
                result.IsFallbackUsed = false;
                result.ModelUsed = usedModel;
                result.Briefing = primaryBriefing ?? new MarketBriefing();
                result.ItemDiagnoses = allDiagnoses;
                return result;
            }
            catch (Exception ex)
            {
                LogManager.LogException(ex, LogManager.Level.Warning, "GeminiRiskAdvisorService.DiagnosePortfolioAsync");
                return RunHeuristicFallback(items, $"AI 통신 예외({ex.Message})");
            }
        }

        /// <summary>
        /// Gemini 배치 진단 프롬프트 생성 (종목별 최근 90일 이내 실제 공시 제목·날짜·출처를 근거로 주입하며,
        /// 제공 자료가 없을 때는 추측으로 newsScore를 생성하지 않도록 명시)
        /// </summary>
        public static string BuildBatchPrompt(List<StockHoldingItem> batch, GlobalMarketSnapshot marketIntel, MarketRegion batchMarket, bool includeBriefing)
        {
            var sbPrompt = new StringBuilder();
            bool isUsBatch = batchMarket == MarketRegion.US;

            if (isUsBatch)
            {
                sbPrompt.AppendLine("당신은 미국 증시(NASDAQ/NYSE), 연준(FOMC) 금리, 미국 기업 실적(어닝) 및 월가 컨센서스를 냉철하게 분석하는 [미국 주식 리스크 수석 참모]입니다.");
                sbPrompt.AppendLine("모든 가격 언급은 반드시 USD 달러($)로 표기하고, 정량 수치와 팩트 기반으로 간결하고 실행 가능한 포지션 조언을 제공하세요.");
            }
            else
            {
                sbPrompt.AppendLine("당신은 글로벌 매크로 정책, 미국 수출 통제(BIS), 실적 및 국내외 증시 리스크를 냉철하게 분석하는 [AI 주식 리스크 수석 참모]입니다.");
                sbPrompt.AppendLine("투자자의 뇌동매매와 패닉셀을 방지하고, 정량 수치와 팩트 기반으로 간결하고 실행 가능한 포지션 조언을 제공하세요.");
            }
            sbPrompt.AppendLine();

            if (includeBriefing && marketIntel != null)
            {
                sbPrompt.AppendLine("[실시간 글로벌 매크로 & 미국 반도체 지표]");
                foreach (var idx in marketIntel.Indices)
                {
                    sbPrompt.AppendLine($"- {idx.Name}({idx.Symbol}): {idx.ClosePrice} ({idx.ChangeRate:+0.00;-0.00}%)");
                }
                if (marketIntel.RecentPolicyHeadlines.Count > 0)
                {
                    sbPrompt.AppendLine("- 최근 미 연방 관보(수출통제/규제): " + string.Join(" / ", marketIntel.RecentPolicyHeadlines));
                }
                sbPrompt.AppendLine();
            }

            sbPrompt.AppendLine("[분석 대상 종목 목록 및 팩트 지표]");
            foreach (var item in batch)
            {
                string role = item.IsLongTermEtf ? "장기ETF" : (item.IsWatchlist ? "관심" : $"보유({item.ProfitRate:+0.0;-0.0}%)");
                string mine = item.HasCriticalLandmine
                    ? $"치명지뢰({item.LandmineBadge})"
                    : (item.LandmineBadge != null && item.LandmineBadge.Contains("주주환원")
                        ? "없음(호재:주주환원)"
                        : (item.LandmineBadge != null && item.LandmineBadge.Contains("클린") ? "없음(안전)" : item.LandmineBadge));
                string discEvidence = !string.IsNullOrWhiteSpace(item.RecentDisclosuresSummary)
                    ? item.RecentDisclosuresSummary
                    : "없음(근거자료 미제공)";
                sbPrompt.AppendLine($"- {item.StockName}({item.StockCode}) [{role}], 현재가:{MarketFormatHelper.FormatPrice(item.CurrentPrice, batchMarket)}, 등락:{item.ChangeRate:+0.0;-0.0}%, RSI:{item.Rsi:F1}, 거래량:{item.VolumeRatio:F0}%, 차트:{item.ChartScore}/10, 수급:{item.MajorSupplyBadge}, 재무지뢰:{mine}, 최근공시(90일이내):{discEvidence}, 지지선:{MarketFormatHelper.FormatPrice(item.SupportPrice, batchMarket)}(위험:{item.DownsideRiskPercent:F1}%), 손익비:{item.RiskScore}/10");
            }

            sbPrompt.AppendLine();
            sbPrompt.AppendLine("반드시 순수한 JSON으로만 응답하세요(코드블록·마크다운 제외).");
            sbPrompt.AppendLine("※ 절대 원칙 1: 14일 RSI가 68 이상이면 '과열 주의: 추격매수 금지 및 눌림목 대기'를 권고하세요.");
            sbPrompt.AppendLine("※ 절대 원칙 2: 치명지뢰(3년적자·CB/BW·유상증자)가 있는 종목은 반드시 GroupA(매수금지/비중축소)로 분류하세요.");
            sbPrompt.AppendLine("※ 절대 원칙 3: 장기ETF는 단기 손절 대신 분할 적립·보유 관점으로 조언하세요.");
            sbPrompt.AppendLine($"※ 절대 원칙 4: 위 {batch.Count}개 종목을 단 하나도 누락하지 말고 모두 diagnoses 배열에 포함하세요. reason은 핵심 1문장으로 간결하게 작성하세요.");
            sbPrompt.AppendLine("※ 절대 원칙 5(근거 엄수): '최근공시(90일이내)'에 실제 공시가 제공된 종목만 그 범위 안에서 newsScore(1~10)를 평가하세요. '없음(근거자료 미제공)'인 종목은 기억·추측으로 점수를 만들지 말고 newsScore를 반드시 null로 반환하세요.");
            sbPrompt.AppendLine("※ 서식 규칙: JSON 문자열 내부에 큰따옴표(\")와 줄바꿈을 넣지 말고 작은따옴표(')를 사용하세요.");
            sbPrompt.AppendLine("{");
            if (includeBriefing)
            {
                sbPrompt.AppendLine("  \"overallRisk\": \"Safe\" | \"Caution\" | \"Panic\",");
                sbPrompt.AppendLine("  \"line1\": \"핵심 요약 1행 (글로벌 증시/거시 정책)\",");
                sbPrompt.AppendLine(isUsBatch ? "  \"line2\": \"핵심 요약 2행 (미국 증시·빅테크/주력 섹터 영향)\"," : "  \"line2\": \"핵심 요약 2행 (국내 증시/주력 섹터 영향)\",");
                sbPrompt.AppendLine("  \"line3\": \"핵심 요약 3행 (오늘의 핵심 행동 지침)\",");
            }
            sbPrompt.AppendLine("  \"diagnoses\": [");
            sbPrompt.AppendLine("    {");
            sbPrompt.AppendLine(isUsBatch ? "      \"stockCode\": \"NVDA\"," : "      \"stockCode\": \"005930\",");
            sbPrompt.AppendLine("      \"newsScore\": 1~10 또는 null (최근공시 근거가 없을 때는 반드시 null),");
            sbPrompt.AppendLine("      \"reliability\": 1~5,");
            sbPrompt.AppendLine("      \"policyImpact\": -5~+5,");
            sbPrompt.AppendLine("      \"group\": \"GroupA\" | \"GroupB\" | \"GroupC\",");
            sbPrompt.AppendLine("      \"action\": \"구체적 실행 권고\",");
            sbPrompt.AppendLine("      \"targetCutPrice\": 손절가숫자,");
            sbPrompt.AppendLine("      \"reason\": \"핵심 근거 1문장\"");
            sbPrompt.AppendLine("    }");
            sbPrompt.AppendLine("  ]");
            sbPrompt.AppendLine("}");

            return sbPrompt.ToString();
        }

        /// <summary>
        /// Gemini 응답 JSON 토큰을 StockRiskDiagnosis로 파싱합니다.
        /// 실제 뉴스·공시 근거가 없는 종목은 모델이 임의로 숫자를 반환하더라도 강제로 '근거 없음(null)' 처리합니다.
        /// </summary>
        public static StockRiskDiagnosis ParseSingleDiagnosisToken(JToken token, StockHoldingItem matchedItem, string succeededModel)
        {
            if (token == null || matchedItem == null) return null;

            bool hasRealEvidence = !string.IsNullOrWhiteSpace(matchedItem.RecentDisclosuresSummary);
            int? groundedNewsScore = null;
            if (hasRealEvidence)
            {
                var nsTok = token["newsScore"];
                if (nsTok != null && nsTok.Type != JTokenType.Null)
                {
                    int parsedNs = SafeParseInt(nsTok, 0);
                    if (parsedNs >= 1 && parsedNs <= 10)
                    {
                        groundedNewsScore = parsedNs;
                    }
                }
            }

            int rel = Math.Max(1, Math.Min(5, SafeParseInt(token["reliability"], 3)));
            int pol = Math.Max(-5, Math.Min(5, SafeParseInt(token["policyImpact"], 0)));
            string grpStr = token["group"]?.ToString() ?? "GroupB";
            Enum.TryParse<PositionGroup>(grpStr, true, out var posGroup);

            string act = token["action"]?.ToString() ?? "관망 유지";
            decimal cut = matchedItem.TargetStopPrice > 0
                ? matchedItem.TargetStopPrice
                : SafeParseDecimal(token["targetCutPrice"], 0m);
            string rsn = token["reason"]?.ToString() ?? string.Empty;

            int cScore = matchedItem.ChartScore > 0 ? matchedItem.ChartScore : 5;
            int sfScore = matchedItem.SupplyFinanceScore > 0 ? matchedItem.SupplyFinanceScore : 5;
            int rScore = matchedItem.RiskScore > 0 ? matchedItem.RiskScore : 5;

            // [매수추천·종합점수 100% 정량 팩트 독립 원칙]
            // Gemini AI는 해설/브리핑 전용으로 동작하며, 기존 정량 종합점수(FinalScore) 및 매수추천 판정을 절대 변경하지 않음!
            int fScore = matchedItem.FinalScore > 0
                ? matchedItem.FinalScore
                : ComputeUnifiedFinalScore(cScore, sfScore, 5, rScore, matchedItem.HasCriticalLandmine, hasAiNews: false);

            // 치명적 지뢰 및 과열 안전벨트 강제 적용
            if (matchedItem.HasCriticalLandmine)
            {
                posGroup = PositionGroup.GroupA;
                if (!act.Contains("지뢰") && !act.Contains("금지"))
                {
                    act = "[지뢰경보] 매수 금지! " + act;
                }
            }
            else if (matchedItem.Rsi >= 68.0m && !act.Contains("과열"))
            {
                act = "[과열주의] 추격매수 금지! " + act;
                posGroup = PositionGroup.GroupB;
            }

            return new StockRiskDiagnosis
            {
                StockCode = matchedItem.StockCode,
                StockName = matchedItem.StockName,
                SourceReliability = rel,
                PolicyImpact = pol,
                HasNewsEvidence = hasRealEvidence && groundedNewsScore.HasValue,
                GroundedNewsScore = groundedNewsScore,
                NewsScore = groundedNewsScore ?? 0,
                ChartScore = cScore,
                SupplyFinanceScore = sfScore,
                RiskScore = rScore,
                FinalScore = fScore,
                TimingWarning = matchedItem.TimingWarning,
                Group = posGroup,
                Grade = GradeHelper.CalculateGrade(fScore, matchedItem.Rsi, matchedItem.ChangeRate),
                RecommendedAction = act,
                TargetCutPrice = cut,
                ReasonSummary = rsn,
                DiagnosisSource = $"Gemini AI ({succeededModel})",
                IsFallbackRule = false,
                DiagnosedAt = DateTime.Now
            };
        }

        private static async Task<(bool Ok, string ModelUsed, string Error, MarketBriefing Briefing, List<StockRiskDiagnosis> Diagnoses)>
            DiagnoseBatchWithGeminiAsync(List<StockHoldingItem> batch, GlobalMarketSnapshot marketIntel, string apiKey, bool includeBriefing)
        {
            bool isUsBatch = (batch != null && batch.Count > 0 && MarketFormatHelper.IsUsTicker(batch[0].StockCode))
                             || MarketFormatHelper.ActiveMarket == MarketRegion.US;
            MarketRegion batchMarket = isUsBatch ? MarketRegion.US : MarketRegion.KR;
            string promptText = BuildBatchPrompt(batch, marketIntel, batchMarket, includeBriefing);

            var modelsToTry = BuildBatchModelFallbackOrder(UserPreferredModel);

            string rawText = string.Empty;
            string succeededModel = string.Empty;
            bool usedFallbackModel = false;
            var errorLogs = new List<string>();

            for (int attemptIdx = 0; attemptIdx < modelsToTry.Count; attemptIdx++)
            {
                string modelName = modelsToTry[attemptIdx];
                try
                {
                    // 고속 JSON 분류: thinkingLevel="minimal", deprecated temperature 제거
                    string requestBody = BuildGenerationRequestBody(promptText, modelName, "minimal", 8192);

                    string apiUrl = $"https://generativelanguage.googleapis.com/v1beta/models/{modelName}:generateContent?key={apiKey}";
                    using (var content = new StringContent(requestBody, Encoding.UTF8, "application/json"))
                    {
                        var response = await _httpClient.PostAsync(apiUrl, content).ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode)
                        {
                            int statusCode = (int)response.StatusCode;
                            errorLogs.Add($"{modelName}:HTTP {statusCode}");
                            if (statusCode == 429)
                            {
                                await Task.Delay(1500).ConfigureAwait(false);
                            }
                            continue;
                        }

                        string resJson = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var resObj = JObject.Parse(resJson);
                        rawText = resObj["candidates"]?[0]?["content"]?["parts"]?[0]?["text"]?.ToString() ?? string.Empty;

                        if (!string.IsNullOrWhiteSpace(rawText))
                        {
                            _activeModel = modelName;
                            string actualModel = ResolveActualModelName(resObj, modelName);
                            usedFallbackModel = (attemptIdx > 0);
                            succeededModel = usedFallbackModel ? $"{actualModel} · 폴백" : actualModel;
                            break;
                        }
                    }
                }
                catch (Exception loopEx)
                {
                    errorLogs.Add($"{modelName}:{loopEx.GetType().Name}");
                    continue;
                }
            }

            if (string.IsNullOrWhiteSpace(rawText))
            {
                string summaryErr = errorLogs.Count > 0 ? string.Join(" / ", errorLogs.Take(2)) : "응답 없음";
                return (false, string.Empty, summaryErr, null, new List<StockRiskDiagnosis>());
            }

            rawText = rawText.Trim();
            if (rawText.StartsWith("```json")) rawText = rawText.Substring(7);
            if (rawText.StartsWith("```")) rawText = rawText.Substring(3);
            if (rawText.EndsWith("```")) rawText = rawText.Substring(0, rawText.Length - 3);
            rawText = rawText.Trim();

            int startIdx = rawText.IndexOf('{');
            int endIdx = rawText.LastIndexOf('}');
            if (startIdx >= 0 && endIdx > startIdx)
            {
                rawText = rawText.Substring(startIdx, endIdx - startIdx + 1);
            }

            JObject parsed;
            try
            {
                parsed = JObject.Parse(rawText);
            }
            catch
            {
                parsed = ExtractFieldsWithRegex(rawText);
            }

            MarketBriefing briefing = null;
            if (includeBriefing)
            {
                briefing = new MarketBriefing
                {
                    Line1 = parsed["line1"]?.ToString() ?? "글로벌 매크로 리스크 모니터링 중입니다.",
                    Line2 = parsed["line2"]?.ToString() ?? "개별 종목별 정책 영향도를 점검하세요.",
                    Line3 = parsed["line3"]?.ToString() ?? "감정적 매매를 지양하고 권고 지침을 준수하세요.",
                    GeneratedAt = DateTime.Now
                };
                string riskStr = parsed["overallRisk"]?.ToString() ?? "Safe";
                if (Enum.TryParse<OverallRiskLevel>(riskStr, true, out var rLevel))
                {
                    briefing.RiskLevel = rLevel;
                }
            }

            var diags = new List<StockRiskDiagnosis>();
            var diagArray = parsed["diagnoses"] as JArray;
            if (diagArray != null)
            {
                foreach (var token in diagArray)
                {
                    try
                    {
                        string code = token["stockCode"]?.ToString() ?? string.Empty;
                        var matchedItem = batch.Find(x => x.StockCode.TrimStart('0').Equals(code.TrimStart('0'), StringComparison.OrdinalIgnoreCase));
                        if (matchedItem == null) continue;

                        var parsedDiag = ParseSingleDiagnosisToken(token, matchedItem, succeededModel);
                        if (parsedDiag != null)
                        {
                            diags.Add(parsedDiag);
                        }
                    }
                    catch { }
                }
            }

            // 성공한 배치·단건 AI 진단 결과를 30분 공유 캐시에 등록 (종목평가창 재열람 시 0토큰 즉시 재사용)
            lock (_diagnosisCacheLock)
            {
                foreach (var d in diags)
                {
                    if (d != null && !d.IsFallbackRule && !string.IsNullOrWhiteSpace(d.StockCode))
                    {
                        string k = NormalizeCacheKey(d.StockCode);
                        if (!string.IsNullOrEmpty(k)) _diagnosisCache[k] = d;
                    }
                }
            }

            return (true, succeededModel, string.Empty, briefing, diags);
        }

        private static int SafeParseInt(JToken tok, int fallback)
        {
            if (tok == null || tok.Type == JTokenType.Null) return fallback;
            if (tok.Type == JTokenType.Integer) return tok.Value<int>();
            string s = tok.ToString().Replace(",", "").Trim();
            if (int.TryParse(s, out int iv)) return iv;
            if (decimal.TryParse(s, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal dv)) return (int)Math.Round(dv);
            return fallback;
        }

        private static decimal SafeParseDecimal(JToken tok, decimal fallback)
        {
            if (tok == null || tok.Type == JTokenType.Null) return fallback;
            if (tok.Type == JTokenType.Integer || tok.Type == JTokenType.Float) return tok.Value<decimal>();
            string s = tok.ToString().Replace(",", "").Trim();
            return decimal.TryParse(s, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal dv) ? dv : fallback;
        }

        /// <summary>
        /// StockIntelligenceService.CalculateUnifiedScores와 100% 동일한 SSOT 최종 점수 산출기 (점수 핑퐁 원천 차단)
        /// </summary>
        private static int ComputeUnifiedFinalScore(int cScore, int sfScore, int nScore, int rScore, bool hasCriticalLandmine, bool hasAiNews)
        {
            double rawFinal;
            if (hasAiNews || nScore != 5)
            {
                rawFinal = (cScore * 0.30) + (sfScore * 0.25) + (nScore * 0.25) + (rScore * 0.20);
            }
            else
            {
                rawFinal = (cScore * 0.40) + (sfScore * 0.33) + (rScore * 0.27);
            }

            int fScore = (int)Math.Round(rawFinal, MidpointRounding.AwayFromZero);
            if (hasCriticalLandmine)
            {
                fScore = Math.Min(fScore, 2);
            }
            return Math.Max(1, Math.Min(10, fScore));
        }

        private static JObject ExtractFieldsWithRegex(string text)
        {
            var obj = new JObject();

            var mRisk = Regex.Match(text, @"""overallRisk""\s*:\s*""?(\w+)""?", RegexOptions.IgnoreCase);
            obj["overallRisk"] = mRisk.Success ? mRisk.Groups[1].Value : "Caution";

            var mLine1 = Regex.Match(text, @"""line1""\s*:\s*""(.*?)(?<!\\)""\s*,", RegexOptions.Singleline);
            if (!mLine1.Success) mLine1 = Regex.Match(text, @"""line1""\s*:\s*""(.*?)""", RegexOptions.Singleline);
            obj["line1"] = mLine1.Success ? CleanJsonText(mLine1.Groups[1].Value) : "글로벌 매크로 리스크 모니터링 중입니다.";

            var mLine2 = Regex.Match(text, @"""line2""\s*:\s*""(.*?)(?<!\\)""\s*,", RegexOptions.Singleline);
            if (!mLine2.Success) mLine2 = Regex.Match(text, @"""line2""\s*:\s*""(.*?)""", RegexOptions.Singleline);
            obj["line2"] = mLine2.Success ? CleanJsonText(mLine2.Groups[1].Value) : "개별 종목별 정책 영향도를 점검하세요.";

            var mLine3 = Regex.Match(text, @"""line3""\s*:\s*""(.*?)(?<!\\)""\s*,", RegexOptions.Singleline);
            if (!mLine3.Success) mLine3 = Regex.Match(text, @"""line3""\s*:\s*""(.*?)""", RegexOptions.Singleline);
            obj["line3"] = mLine3.Success ? CleanJsonText(mLine3.Groups[1].Value) : "감정적 매매를 지양하고 권고 지침을 준수하세요.";

            var diagArray = new JArray();
            var itemMatches = Regex.Matches(text, @"\{[^{}]*""stockCode""[^{}]*\}", RegexOptions.Singleline);
            foreach (Match m in itemMatches)
            {
                string block = m.Value;
                var itemObj = new JObject();

                var mCode = Regex.Match(block, @"""stockCode""\s*:\s*""?(\w+)""?");
                itemObj["stockCode"] = mCode.Success ? mCode.Groups[1].Value : "";

                var mNews = Regex.Match(block, @"""newsScore""\s*:\s*(\d+)");
                itemObj["newsScore"] = mNews.Success ? int.Parse(mNews.Groups[1].Value) : 5;

                var mRel = Regex.Match(block, @"""reliability""\s*:\s*(\d+)");
                itemObj["reliability"] = mRel.Success ? int.Parse(mRel.Groups[1].Value) : 3;

                var mPol = Regex.Match(block, @"""policyImpact""\s*:\s*([+-]?\d+)");
                itemObj["policyImpact"] = mPol.Success ? int.Parse(mPol.Groups[1].Value) : 0;

                var mGrp = Regex.Match(block, @"""group""\s*:\s*""?(\w+)""?");
                itemObj["group"] = mGrp.Success ? mGrp.Groups[1].Value : "GroupB";

                var mAct = Regex.Match(block, @"""action""\s*:\s*""(.*?)""", RegexOptions.Singleline);
                itemObj["action"] = mAct.Success ? CleanJsonText(mAct.Groups[1].Value) : "관망 유지";

                var mCut = Regex.Match(block, @"""targetCutPrice""\s*:\s*([0-9.]+)");
                itemObj["targetCutPrice"] = mCut.Success ? decimal.Parse(mCut.Groups[1].Value) : 0m;

                var mRsn = Regex.Match(block, @"""reason""\s*:\s*""(.*?)""", RegexOptions.Singleline);
                itemObj["reason"] = mRsn.Success ? CleanJsonText(mRsn.Groups[1].Value) : "정상 진단 완료";

                diagArray.Add(itemObj);
            }
            obj["diagnoses"] = diagArray;
            return obj;
        }

        private static string CleanJsonText(string input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;
            return input.Replace("\r", " ").Replace("\n", " ").Replace("\"", "'").Trim();
        }

        /// <summary>
        /// API 키가 없거나 통신 실패 시 가동되는 정량 룰베이스 진단 엔진 (SSOT 기준 100% 준수)
        /// </summary>
        private static DiagnosisResult RunHeuristicFallback(List<StockHoldingItem> items, string note)
        {
            var res = new DiagnosisResult
            {
                IsSuccess = true,
                IsFallbackUsed = true,
                ModelUsed = "자체 정량 룰 엔진",
                ErrorMessage = note
            };
            res.Briefing = new MarketBriefing
            {
                RiskLevel = OverallRiskLevel.Caution,
                Line1 = $"◆ [자체 정량 룰 엔진] {note}",
                Line2 = "• 차트·수급·재무·손익비 4대 정량 지표와 20일 지지선 기준으로 리스크를 진단했습니다.",
                Line3 = "• Gemini API 키가 정상 연결되면 외신·공시 기반 심층 AI 분석이 자동 적용됩니다.",
                GeneratedAt = DateTime.Now
            };

            foreach (var item in items)
            {
                int cScore = item.ChartScore > 0 ? item.ChartScore : 5;
                int sfScore = item.SupplyFinanceScore > 0 ? item.SupplyFinanceScore : 5;
                int rScore = item.RiskScore > 0 ? item.RiskScore : 5;
                int nScore = item.NewsScore > 0 ? item.NewsScore : 5;
                int fScore = item.FinalScore > 0
                    ? item.FinalScore
                    : ComputeUnifiedFinalScore(cScore, sfScore, nScore, rScore, item.HasCriticalLandmine, hasAiNews: false);

                decimal ssotStop = item.TargetStopPrice > 0
                    ? item.TargetStopPrice
                    : (item.SupportPrice > 0 ? Math.Round(item.SupportPrice * 0.97m, 0) : Math.Round(item.CurrentPrice * 0.93m, 0));

                var diag = new StockRiskDiagnosis
                {
                    StockCode = item.StockCode,
                    StockName = item.StockName,
                    SourceReliability = 3,
                    PolicyImpact = 0,
                    ChartScore = cScore,
                    SupplyFinanceScore = sfScore,
                    RiskScore = rScore,
                    NewsScore = nScore,
                    FinalScore = fScore,
                    Grade = GradeHelper.CalculateGrade(fScore, item.Rsi, item.ChangeRate),
                    TargetCutPrice = ssotStop,
                    TimingWarning = item.TimingWarning,
                    DiagnosisSource = $"자체 정량 룰 엔진 ({note})",
                    IsFallbackRule = true,
                    DiagnosedAt = DateTime.Now
                };

                // 1순위: 치명적 지뢰 (보유/관심 무관 최우선 경고)
                if (item.HasCriticalLandmine)
                {
                    diag.Group = PositionGroup.GroupA;
                    diag.RecommendedAction = item.IsWatchlist
                        ? "[지뢰경보] 재무/공시 악재 탐지 — 신규 진입 절대 금지"
                        : "[지뢰경보] 재무/공시 악재 탐지 — 반등 시 비중 축소/정리 권고";
                    diag.ReasonSummary = $"재무/공시 치명적 지뢰({item.LandmineBadge})가 탐지되어 종합 점수가 {fScore}점(F등급)으로 제한되었습니다. 리스크 해소가 확인되기 전까지 신규 진입을 엄격히 금지합니다.";
                }
                // 2순위: 장기/ETF 적립 모드
                else if (item.IsLongTermEtf)
                {
                    diag.Group = PositionGroup.GroupB;
                    diag.RecommendedAction = "[장기ETF] 단기 칼손절 제외 — 하락 구간 분할 적립·보유 유지";
                    diag.ReasonSummary = $"장기 지수/배당 ETF 모드 적용 중입니다(현재 14일 RSI {item.Rsi:F1}). 단기 변동성에 흔들리지 않고 조정 시 여유 현금으로 분할 적립 전략을 유지하세요.";
                }
                // 3순위: 미보유 관심 종목
                else if (item.IsWatchlist || item.Quantity <= 0 || item.BuyPrice <= 0)
                {
                    if (fScore <= 4)
                    {
                        diag.Group = PositionGroup.GroupA;
                        diag.RecommendedAction = "[매수금지] 종합 점수 미달 — 추세 회복 전까지 진입 보류";
                        diag.ReasonSummary = $"현재 종합 {fScore}점({diag.Grade}등급), 수급({item.MajorSupplyBadge}) 상태로 매수 기준(6점 이상)에 미달합니다. 추세 및 수급 개선을 먼저 확인하세요.";
                    }
                    else if (item.Rsi >= 68.0m)
                    {
                        diag.Group = PositionGroup.GroupB;
                        diag.RecommendedAction = "[과열주의] 단기 과열 구간 — 20일선 눌림목 대기";
                        diag.ReasonSummary = $"진단 시점 RSI({item.Rsi:F1}) 과열 구간으로 추격 매수를 자제하세요. 20일 지지선({MarketFormatHelper.Fmt(item.RecommendedBuyPrice)}) 눌림목 조정 시 분할 진입이 유리합니다.";
                    }
                    else if (fScore >= 6 && item.Rsi > 0m && item.Rsi <= 36.5m && rScore >= 7 && item.ChangeRate > -4.0m)
                    {
                        diag.Group = PositionGroup.GroupC;
                        diag.RecommendedAction = item.ChangeRate <= -1.0m
                            ? "[관망] 과매도 침체권 — 하락 멈춤 및 지지 확인 대기"
                            : "[매수검토] 과매도 바닥권 — 소액 분할 진입 유효";
                        diag.ReasonSummary = $"종합 {fScore}점({diag.Grade}등급), RSI({item.Rsi:F1}) 침체권 및 손익비({rScore}점) 우수 구간입니다. 손절 방어선({MarketFormatHelper.Fmt(ssotStop)}) 준수 조건으로 분할 대응하세요.";
                    }
                    else
                    {
                        diag.Group = PositionGroup.GroupB;
                        diag.RecommendedAction = "[관망] 관심 종목 — 지지선 및 수급 유입 모니터링";
                        diag.ReasonSummary = $"종합 {fScore}점({diag.Grade}등급), 수급({item.MajorSupplyBadge})·재무({item.LandmineBadge}) 상태입니다. 권고 진입가({MarketFormatHelper.Fmt(item.RecommendedBuyPrice)}) 부근 지지 안착 여부를 관찰하세요.";
                    }
                }
                // 4순위: 보유 종목
                else
                {
                    decimal profitRate = item.ProfitRate;
                    if (item.CurrentPrice > 0 && ssotStop > 0 && item.CurrentPrice <= ssotStop)
                    {
                        diag.Group = PositionGroup.GroupA;
                        diag.RecommendedAction = "[방어선 이탈] 원칙에 따른 비중 축소 / 분할 손절 권고";
                        diag.ReasonSummary = $"현재가({MarketFormatHelper.Fmt(item.CurrentPrice)})가 20일 지지선 기반 손절 방어선({MarketFormatHelper.Fmt(ssotStop)})을 이탈했습니다(수익률 {profitRate:+0.0;-0.0}%). 추가 손실 고착화 방지를 위해 원칙에 따라 대응하세요.";
                    }
                    else if (item.Rsi >= 68.0m)
                    {
                        diag.Group = PositionGroup.GroupB;
                        diag.RecommendedAction = "[과열주의] 단기 과열 — 30~50% 분할 익절 검토";
                        diag.ReasonSummary = $"14일 RSI({item.Rsi:F1}) 과열 구간입니다(수익률 {profitRate:+0.0;-0.0}%). 목표가 부근에서 일부 분할 익절로 수익을 확정하세요.";
                    }
                    else if (profitRate <= -15m)
                    {
                        diag.Group = PositionGroup.GroupA;
                        diag.RecommendedAction = "[경계] 누적 손실 과다 — 반등 시 비중 축소 검토";
                        diag.ReasonSummary = $"누적 손실률 {profitRate:F1}% 구간입니다. 섣부른 물타기를 자제하고 방어선({MarketFormatHelper.Fmt(ssotStop)}) 및 반등 구간 비중 조절을 검토하세요.";
                    }
                    else
                    {
                        diag.Group = PositionGroup.GroupB;
                        diag.RecommendedAction = "[관망] 보유 유지 — 지지선·목표가 추세 관찰";
                        diag.ReasonSummary = $"종합 {fScore}점({diag.Grade}등급), 수익률 {profitRate:+0.0;-0.0}% 구간입니다. 손절 방어선({MarketFormatHelper.Fmt(ssotStop)})을 지키며 추세를 관찰하세요.";
                    }
                }

                res.ItemDiagnoses.Add(diag);
            }

            return res;
        }

        /// <summary>
        /// 클릭 종합진단용 프롬프트 생성기 (배치 진단 결과·보유 비중%·목표/손절 거리·현재 판정·매수후보 이격/손익비·섹터 추정 주의 포함)
        /// </summary>
        public static string BuildPortfolioCoachingPrompt(
            PortfolioData portfolio,
            MarketTemperatureResult thermo,
            MarketSentimentSnapshot sentiment,
            MarketRegion market,
            List<StockRiskDiagnosis> batchDiagnoses = null)
        {
            if (portfolio == null) portfolio = new PortfolioData { Market = market };
            var items = portfolio.Items ?? new List<StockHoldingItem>();
            var holdings = items.Where(x => !x.IsWatchlist && x.Quantity > 0).ToList();
            var watchlists = items.Where(x => x.IsWatchlist).ToList();

            decimal stockEval = holdings.Sum(x => x.TotalEvalAmount);
            decimal stockBuy = holdings.Sum(x => x.TotalBuyAmount);
            decimal cash = Math.Max(0m, portfolio.DepositCash);
            decimal totalAsset = stockEval + cash;
            decimal cashPct = totalAsset > 0m ? Math.Round(cash / totalAsset * 100m, 1) : 100m;
            decimal totalPnlPct = stockBuy > 0m ? Math.Round((stockEval - stockBuy) / stockBuy * 100m, 2) : 0m;

            var diagMap = new Dictionary<string, StockRiskDiagnosis>(StringComparer.OrdinalIgnoreCase);
            if (batchDiagnoses != null)
            {
                foreach (var d in batchDiagnoses)
                {
                    if (d != null && !string.IsNullOrWhiteSpace(d.StockCode))
                    {
                        string k = d.StockCode.Trim().TrimStart('0');
                        if (!string.IsNullOrEmpty(k)) diagMap[k] = d;
                    }
                }
            }

            var sectorTotals = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in holdings)
            {
                string sec = ClassifySectorSimple(h.StockName, market);
                if (!sectorTotals.ContainsKey(sec)) sectorTotals[sec] = 0m;
                sectorTotals[sec] += h.TotalEvalAmount;
            }
            var topSectors = sectorTotals
                .OrderByDescending(kv => kv.Value)
                .Select(kv => $"{kv.Key}({(stockEval > 0 ? Math.Round(kv.Value / stockEval * 100m, 0) : 0)}%)")
                .ToList();

            var trimCandidates = new List<string>();
            foreach (var h in holdings)
            {
                if (h.IsLongTermEtf) continue;
                var v = StockVerdictHelper.Evaluate(h);
                bool isWeak = h.FinalScore <= 4 || h.HasCriticalLandmine || h.ProfitRate <= -8m ||
                              v.BadgeText.Contains("비중축소") || v.BadgeText.Contains("급락") ||
                              (!string.IsNullOrEmpty(h.MajorSupplyBadge) && h.MajorSupplyBadge.Contains("메이저 매도"));
                if (isWeak)
                {
                    trimCandidates.Add($"{h.StockName}(점수:{h.FinalScore}, 수익:{h.ProfitRate:+0.0;-0.0}%, 액션:{v.BadgeText}, 수급:{h.MajorSupplyBadge})");
                }
            }

            var buyPicks = watchlists
                .Where(x => !x.IsLongTermEtf && !MarketLeaderRadarService.IsEtfStock(x.StockName))
                .Select(x => new { Item = x, Verdict = StockVerdictHelper.Evaluate(x) })
                .Where(x => x.Verdict.CanBuy)
                .OrderByDescending(x => x.Item.FinalScore)
                .Take(5)
                .Select(x =>
                {
                    string buyDist = (x.Item.CurrentPrice > 0m && x.Item.RecommendedBuyPrice > 0m)
                        ? $"현재가대비 {(x.Item.RecommendedBuyPrice - x.Item.CurrentPrice) / x.Item.CurrentPrice * 100m:+0.0;-0.0}%"
                        : "타점대기";
                    return $"{x.Item.StockName}({x.Item.FinalScore}점, 손익비 {x.Item.RiskScore}/10, RSI {x.Item.Rsi:F0}, 권고매수가 {MarketFormatHelper.FormatPrice(x.Item.RecommendedBuyPrice, market)} [{buyDist}])";
                })
                .ToList();

            string thermoText = thermo != null && thermo.IsSuccess
                ? $"{thermo.BadgeText} (20일선 이격 {thermo.DisparityPercent:+0.0;-0.0}%)"
                : "체온 수집 대기";
            int antScore = market == MarketRegion.US ? (sentiment?.UsAntIndexScore ?? 50) : (sentiment?.AntIndexScore ?? 50);
            string antStatus = market == MarketRegion.US ? (sentiment?.UsAntIndexStatusKo ?? "균형") : (sentiment?.AntIndexStatusKo ?? "균형");
            string fgText = sentiment != null && sentiment.HasFearGreed ? $"CNN 공포탐욕 {sentiment.FearGreedScore:F0}({sentiment.FearGreedRatingKo})" : "CNN 대기";
            string vixText = sentiment != null && sentiment.HasVix ? $"VIX {sentiment.VixValue:F1}({sentiment.VixStatusKo})" : "VIX 대기";

            var sb = new StringBuilder();
            sb.AppendLine($"당신은 개인 투자자를 전담하는 냉철하고 직설적인 멀티-퍼스펙티브 수석 포트폴리오 매니저입니다. 대상 시장: {(market == MarketRegion.US ? "미국 주식(US)" : "한국 주식(KR)")}.");
            sb.AppendLine("아래 실제 계좌 팩트를 보고, 뻔한 원론 대신 구체적인 종목명과 숫자를 인용해 4가지 서로 다른 시각에서 솔직하고 실전적인 조언을 한국어 JSON으로만 작성하세요.");
            sb.AppendLine();
            sb.AppendLine($"[계좌 요약] 총 자산 {MarketFormatHelper.FormatPrice(totalAsset, market)} | 주식 평가 {MarketFormatHelper.FormatPrice(stockEval, market)} (수익률 {totalPnlPct:+0.00;-0.00}%) | 예수금(현금) {MarketFormatHelper.FormatPrice(cash, market)} (현금 비중 {cashPct:F1}%)");
            sb.AppendLine($"[시장 환경] 체온: {thermoText} | {fgText} | {vixText} | 개미심리지수: {antScore}/100 ({antStatus})");
            sb.AppendLine($"[섹터 비중 — ※참고용 추정(종목명 키워드 기반, 실제 업종 분류와 다를 수 있음)] {(topSectors.Count > 0 ? string.Join(", ", topSectors) : "보유 종목 없음")}");
            sb.AppendLine($"[보유 종목 ({holdings.Count}개)]");
            foreach (var h in holdings.OrderByDescending(x => x.TotalEvalAmount).Take(15))
            {
                string etfTag = h.IsLongTermEtf ? "[장기/ETF보호]" : "";
                decimal weightPct = totalAsset > 0m ? Math.Round(h.TotalEvalAmount / totalAsset * 100m, 1) : 0m;
                var v = StockVerdictHelper.Evaluate(h);
                decimal tgtPx = h.RecommendedTargetPrice > 0m ? h.RecommendedTargetPrice : h.ResistancePrice;
                decimal stpPx = h.TargetStopPrice > 0m ? h.TargetStopPrice : (h.SupportPrice > 0m ? Math.Round(h.SupportPrice * 0.97m, market == MarketRegion.US ? 2 : 0) : 0m);
                string tgtDist = (h.CurrentPrice > 0m && tgtPx > 0m) ? $"{(tgtPx - h.CurrentPrice) / h.CurrentPrice * 100m:+0.0;-0.0}%" : "-";
                string stpDist = (h.CurrentPrice > 0m && stpPx > 0m) ? $"{(stpPx - h.CurrentPrice) / h.CurrentPrice * 100m:+0.0;-0.0}%" : "-";

                string batchKey = (h.StockCode ?? string.Empty).Trim().TrimStart('0');
                StockRiskDiagnosis d = null;
                if (!string.IsNullOrEmpty(batchKey)) diagMap.TryGetValue(batchKey, out d);
                if (d == null) d = h.LastDiagnosis;
                string diagNote = (d != null && !d.IsFallbackRule && !string.IsNullOrWhiteSpace(d.ReasonSummary))
                    ? $", 배치AI:[{d.Group}, 정책영향 {d.PolicyImpact:+0;-0;0}, 사유:{d.ReasonSummary}]"
                    : string.Empty;

                sb.AppendLine($"- {h.StockName} {etfTag}: 비중 {weightPct:F1}%(평가 {MarketFormatHelper.FormatPrice(h.TotalEvalAmount, market)}), 수익률 {h.ProfitRate:+0.0;-0.0}%, 판정 {v.BadgeText}, 종합 {h.FinalScore}점, 목표거리 {tgtDist}, 손절거리 {stpDist}, RSI {h.Rsi:F0}, 수급 {h.MajorSupplyBadge}, 지뢰 {h.LandmineBadge}{diagNote}");
            }
            sb.AppendLine($"[리스크·정리 검토 대상] {(trimCandidates.Count > 0 ? string.Join(" / ", trimCandidates) : "특별한 위험 종목 없음")}");
            sb.AppendLine($"[관심종목 중 현재 매수추천 ({buyPicks.Count}개)] {(buyPicks.Count > 0 ? string.Join(" / ", buyPicks) : "없음")}");
            sb.AppendLine();
            sb.AppendLine("반드시 아래 5개 키를 가진 순수 JSON 객체만 출력하세요 (각 항목은 2~4문장, 줄바꿈은 \\n 사용, 마크다운 기호 없이 깔끔한 문장):");
            sb.AppendLine("{");
            sb.AppendLine("  \"cash_stance\": \"예수금 비중과 현재 시장 체온·VIX 대비 너무 소극적인지/적정한지/과열인지 직설 평가 및 권장 현금·투입 비중\",");
            sb.AppendLine("  \"urgent_trim\": \"보유 종목 중 우선 정리·비중축소해야 할 종목과 사유 (장기/ETF보호 종목은 칼손절 강요 금지, 위험 종목 없으면 잘 유지 중이라고 명시)\",");
            sb.AppendLine("  \"sector_opportunity\": \"현재 섹터 쏠림/공백 지적(※종목명 키워드 추정 한계 감안) 및 매수추천 뜬 관심종목 중 우선 공략해 볼 후보 제안\",");
            sb.AppendLine("  \"sentiment_contrarian\": \"개미지수·CNN 공포탐욕·VIX 관점에서의 역발상 대응 시각 (개미 과열이면 경계, 공포·투매면 분할 기회 등)\",");
            sb.AppendLine("  \"today_action\": \"지금 당장 실행할 오늘의 1순위 행동 지침 1~2문장\"");
            sb.AppendLine("}");
            return sb.ToString();
        }

        /// <summary>
        /// 수동 [AI 참모 진단] 클릭 시 내 계좌 전체를 4가지 시각(현금·공격성 / 리스크·우선정리 / 섹터·기회 / 시장심리·역발상)으로
        /// 종합 코칭해 주는 단건 리포트 생성 (Gemini 2.5 Flash 우선, 실패 시 정량 룰 100% 폴백)
        /// </summary>
        public static async Task<PortfolioCoachingResult> GeneratePortfolioCoachingAsync(
            PortfolioData portfolio,
            MarketTemperatureResult thermo,
            MarketSentimentSnapshot sentiment,
            MarketRegion market,
            List<StockRiskDiagnosis> batchDiagnoses = null)
        {
            var result = new PortfolioCoachingResult
            {
                GeneratedAt = DateTime.Now
            };

            if (portfolio == null) portfolio = new PortfolioData { Market = market };
            var items = portfolio.Items ?? new List<StockHoldingItem>();
            var holdings = items.Where(x => !x.IsWatchlist && x.Quantity > 0).ToList();
            var watchlists = items.Where(x => x.IsWatchlist).ToList();

            decimal stockEval = holdings.Sum(x => x.TotalEvalAmount);
            decimal cash = Math.Max(0m, portfolio.DepositCash);
            decimal totalAsset = stockEval + cash;
            decimal cashPct = totalAsset > 0m ? Math.Round(cash / totalAsset * 100m, 1) : 100m;

            // 섹터별 보유 비중 계산 (종목명 키워드 기반 참고용 추정)
            var sectorTotals = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in holdings)
            {
                string sec = ClassifySectorSimple(h.StockName, market);
                if (!sectorTotals.ContainsKey(sec)) sectorTotals[sec] = 0m;
                sectorTotals[sec] += h.TotalEvalAmount;
            }
            var topSectors = sectorTotals
                .OrderByDescending(kv => kv.Value)
                .Select(kv => $"{kv.Key}({(stockEval > 0 ? Math.Round(kv.Value / stockEval * 100m, 0) : 0)}%)")
                .ToList();

            // 위험·우선정리 후보 (장기/ETF 적립 모드 제외)
            var trimCandidates = new List<string>();
            foreach (var h in holdings)
            {
                if (h.IsLongTermEtf) continue;
                var v = StockVerdictHelper.Evaluate(h);
                bool isWeak = h.FinalScore <= 4 || h.HasCriticalLandmine || h.ProfitRate <= -8m ||
                              v.BadgeText.Contains("비중축소") || v.BadgeText.Contains("급락") ||
                              (!string.IsNullOrEmpty(h.MajorSupplyBadge) && h.MajorSupplyBadge.Contains("메이저 매도"));
                if (isWeak)
                {
                    trimCandidates.Add($"{h.StockName}(점수:{h.FinalScore}, 수익:{h.ProfitRate:+0.0;-0.0}%, 액션:{v.BadgeText}, 수급:{h.MajorSupplyBadge})");
                }
            }

            // 관심종목 중 즉시 매수추천 후보
            var buyPicks = watchlists
                .Where(x => !x.IsLongTermEtf && !MarketLeaderRadarService.IsEtfStock(x.StockName))
                .Select(x => new { Item = x, Verdict = StockVerdictHelper.Evaluate(x) })
                .Where(x => x.Verdict.CanBuy)
                .OrderByDescending(x => x.Item.FinalScore)
                .Take(5)
                .Select(x => $"{x.Item.StockName}({x.Item.FinalScore}점, 손익비 {x.Item.RiskScore}/10, RSI {x.Item.Rsi:F0}, 매수가 {MarketFormatHelper.FormatPrice(x.Item.RecommendedBuyPrice, market)})")
                .ToList();

            string thermoText = thermo != null && thermo.IsSuccess
                ? $"{thermo.BadgeText} (20일선 이격 {thermo.DisparityPercent:+0.0;-0.0}%)"
                : "체온 수집 대기";

            int antScore = market == MarketRegion.US
                ? (sentiment?.UsAntIndexScore ?? 50)
                : (sentiment?.AntIndexScore ?? 50);
            string antStatus = market == MarketRegion.US
                ? (sentiment?.UsAntIndexStatusKo ?? "균형")
                : (sentiment?.AntIndexStatusKo ?? "균형");
            string fgText = sentiment != null && sentiment.HasFearGreed
                ? $"CNN 공포탐욕 {sentiment.FearGreedScore:F0}({sentiment.FearGreedRatingKo})"
                : "CNN 대기";
            string vixText = sentiment != null && sentiment.HasVix
                ? $"VIX {sentiment.VixValue:F1}({sentiment.VixStatusKo})"
                : "VIX 대기";

            result.MetricsSummaryText =
                $"총 자산: {MarketFormatHelper.FormatPrice(totalAsset, market)} (주식 {MarketFormatHelper.FormatPrice(stockEval, market)} · 현금 {cashPct:F1}%)  |  " +
                $"보유 {holdings.Count} · 관심 {watchlists.Count} (매수추천 {buyPicks.Count})  |  " +
                $"개미지수 {antScore}({antStatus}) · {fgText}";

            // Gemini API 호출 시도
            string apiKey = GetApiKey();
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                string promptText = BuildPortfolioCoachingPrompt(portfolio, thermo, sentiment, market, batchDiagnoses);

                var modelsToTry = BuildCoachingModelFallbackOrder();
                for (int attemptIdx = 0; attemptIdx < modelsToTry.Count; attemptIdx++)
                {
                    string modelName = modelsToTry[attemptIdx];
                    try
                    {
                        // 종합 코칭은 추론 품질이 중요하므로 gemini-helium/3.6-flash는 thinkingLevel="low"(maxOutputTokens=4096),
                        // flash-lite 폴백 시에는 thinkingLevel="minimal"로 빠른 응답 보장
                        string thinkingLevel = modelName.IndexOf("flash-lite", StringComparison.OrdinalIgnoreCase) >= 0 ? "minimal" : "low";
                        string requestBody = BuildGenerationRequestBody(promptText, modelName, thinkingLevel, 4096);

                        string apiUrl = $"https://generativelanguage.googleapis.com/v1beta/models/{modelName}:generateContent?key={apiKey}";
                        using (var content = new StringContent(requestBody, Encoding.UTF8, "application/json"))
                        using (var response = await _httpClient.PostAsync(apiUrl, content).ConfigureAwait(false))
                        {
                            if (!response.IsSuccessStatusCode) continue;
                            string resJson = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            var resObj = JObject.Parse(resJson);
                            string rawText = resObj["candidates"]?[0]?["content"]?["parts"]?[0]?["text"]?.ToString() ?? string.Empty;
                            if (string.IsNullOrWhiteSpace(rawText)) continue;

                            int sIdx = rawText.IndexOf('{');
                            int eIdx = rawText.LastIndexOf('}');
                            if (sIdx >= 0 && eIdx > sIdx)
                            {
                                var parsed = JObject.Parse(rawText.Substring(sIdx, eIdx - sIdx + 1));
                                result.CashStanceAdvice = parsed["cash_stance"]?.ToString()?.Trim();
                                result.UrgentTrimAdvice = parsed["urgent_trim"]?.ToString()?.Trim();
                                result.SectorOpportunityAdvice = parsed["sector_opportunity"]?.ToString()?.Trim();
                                result.SentimentContrarianAdvice = parsed["sentiment_contrarian"]?.ToString()?.Trim();
                                result.TodayActionPlan = parsed["today_action"]?.ToString()?.Trim();

                                if (!string.IsNullOrWhiteSpace(result.CashStanceAdvice) && !string.IsNullOrWhiteSpace(result.TodayActionPlan))
                                {
                                    string actualModel = ResolveActualModelName(resObj, modelName);
                                    bool isFallbackModel = (attemptIdx > 0);
                                    result.IsGeminiUsed = true;
                                    result.SourceEngine = FormatEngineLabel(actualModel, isFallbackModel);
                                    return result;
                                }
                            }
                        }
                    }
                    catch { continue; }
                }
            }

            // Gemini 키 미설정/오류 시 100% 정량 룰 기반 다각도 코칭 폴백
            // (폴백 권고 수치는 실전 표본으로 검증된 숫자가 아닌 일반 참고 구간임을 명시)
            result.IsGeminiUsed = false;
            result.SourceEngine = "자체 정량 코칭 폴백 (※아래 비중 구간은 미검증 일반 참고치)";

            bool isFear = StockVerdictHelper.IsFearDefenseMode;
            if (cashPct >= 60m && !isFear)
            {
                result.CashStanceAdvice = $"• [참고용 정량 폴백] 현재 예수금 비중이 {cashPct:F1}%로 방어력이 높고 다소 보수적인 구간입니다.\n• 매수추천 6점↑ 우량 눌림목 확인 시 단계적 분할 투입을 검토해 볼 수 있습니다. (※ 60% 기준은 일반 참고치이며 표본 검증 수치가 아님)";
            }
            else if (cashPct < 20m)
            {
                result.CashStanceAdvice = $"• [참고용 정량 폴백] 현재 예수금 비중이 {cashPct:F1}%로 주식 비중이 매우 높은 구간입니다.\n• 급락장 방어 여력 확보를 위해 추격 매수를 자제하고 수익 종목 일부 분할 익절을 검토하세요. (※ 20% 기준은 일반 참고치이며 표본 검증 수치가 아님)";
            }
            else
            {
                result.CashStanceAdvice = $"• [참고용 정량 폴백] 현재 예수금 비중 {cashPct:F1}% / 주식 {100m - cashPct:F1}% 상태입니다.\n• 시장 체온({thermoText})을 참고해 손익비 좋은 타점에만 선별 대응하세요. (※ 비중 구간은 일반 참고치이며 표본 검증 수치가 아님)";
            }

            result.UrgentTrimAdvice = trimCandidates.Count > 0
                ? $"• 우선 점검·정리 검토 대상 ({trimCandidates.Count}종목):\n  - {string.Join("\n  - ", trimCandidates.Take(4))}\n• 점수 약화·손절 근접 종목은 반등 구간 비중 축소 또는 원칙 손절을 검토하세요."
                : "• 현재 보유 종목 중 즉각 정리해야 할 위험·지뢰 종목이 감지되지 않았습니다.\n• 각 종목의 손절 방어선과 목표가 설정만 유지하며 추세를 지켜보세요.";

            string sectorLine = topSectors.Count > 0 ? string.Join(", ", topSectors.Take(4)) : "보유 섹터 없음";
            string pickLine = buyPicks.Count > 0 ? string.Join("\n  - ", buyPicks.Take(3)) : "현재 즉시 매수추천 후보 없음";
            result.SectorOpportunityAdvice =
                $"• 현재 섹터 분포 [※종목명 키워드 기반 참고용 추정 — 실제 업종과 다를 수 있음]: {sectorLine}\n" +
                $"• 관심종목 매수추천 후보를 우선 검토하세요:\n  - {pickLine}";

            string antAdvice = antScore >= 70
                ? $"개미 심리지수가 {antScore}점({antStatus})으로 개인 과열 구간입니다. 역발상 관점에서 추격 매수를 자제하고 익절에 무게를 두세요."
                : (antScore <= 35
                    ? $"개미 심리지수가 {antScore}점({antStatus})으로 개인 투매·공포 구간입니다. 우량주 분할 매집 기회를 노려볼 시점입니다."
                    : $"개미 심리지수 {antScore}점({antStatus}), {fgText}, {vixText}로 중립권입니다. 지수보다 개별 수급과 차트 타점에 집중하세요.");
            result.SentimentContrarianAdvice = $"• {antAdvice}";

            result.TodayActionPlan = trimCandidates.Count > 0
                ? $"1순위: 위험·약세 보유 종목({trimCandidates.Count}건) 손절선·비중 축소 점검 후, 현금 여력({cashPct:F1}%) 범위에서 우량 매수추천 종목 분할 대응."
                : (buyPicks.Count > 0
                    ? $"1순위: 보유 종목 방어 상태 양호! 현금 비중({cashPct:F1}%)을 활용해 관심 매수추천 후보({buyPicks.Count}건) 중 최상위 1~2종목 분할 진입 검토."
                    : $"1순위: 무리한 신규 진입 없이 현금({cashPct:F1}%)과 기존 보유 종목의 목표가·손절가 원칙을 유지하며 관망.");

            return result;
        }

        private static string ClassifySectorSimple(string stockName, MarketRegion market)
        {
            string n = (stockName ?? string.Empty).ToUpperInvariant();
            if (n.Contains("ETF") || n.Contains("KODEX") || n.Contains("TIGER") || n.Contains("ACE ") || n.Contains("SOL ") || n.Contains("QQQ") || n.Contains("SPY") || n.Contains("SCHD"))
                return "ETF·지수";
            if (n.Contains("삼성전자") || n.Contains("하이닉스") || n.Contains("반도체") || n.Contains("NVDA") || n.Contains("AMD") || n.Contains("AVGO") || n.Contains("TSM") || n.Contains("MU"))
                return "반도체·AI";
            if (n.Contains("현대차") || n.Contains("기아") || n.Contains("모비스") || n.Contains("TSLA"))
                return "자동차·모빌리티";
            if (n.Contains("바이오") || n.Contains("셀트리온") || n.Contains("제약") || n.Contains("휴젤") || n.Contains("LLY") || n.Contains("UNH"))
                return "바이오·헬스";
            if (n.Contains("중공업") || n.Contains("에어로") || n.Contains("항공") || n.Contains("로템") || n.Contains("LIG") || n.Contains("두산"))
                return "방산·조선·인프라";
            if (n.Contains("금융") || n.Contains("은행") || n.Contains("지주") || n.Contains("증권") || n.Contains("보험") || n.Contains("JPM"))
                return "금융";
            if (n.Contains("NAVER") || n.Contains("카카오") || n.Contains("크래프톤") || n.Contains("MSFT") || n.Contains("AAPL") || n.Contains("GOOG") || n.Contains("META") || n.Contains("AMZN"))
                return "빅테크·플랫폼";
            if (n.Contains("통신") || n.Contains("텔레콤") || n.Contains("유플러스") || n.Contains("KT") || n.Contains("오리온") || n.Contains("아모레"))
                return "통신·소비재";
            return market == MarketRegion.US ? "미국 일반" : "기타 업종";
        }
    }

    public class PortfolioCoachingResult
    {
        public bool IsGeminiUsed { get; set; } = false;
        public string SourceEngine { get; set; } = "자체 정량 코칭 엔진";
        public DateTime GeneratedAt { get; set; } = DateTime.Now;
        public string MetricsSummaryText { get; set; } = string.Empty;
        public string CashStanceAdvice { get; set; } = string.Empty;
        public string UrgentTrimAdvice { get; set; } = string.Empty;
        public string SectorOpportunityAdvice { get; set; } = string.Empty;
        public string SentimentContrarianAdvice { get; set; } = string.Empty;
        public string TodayActionPlan { get; set; } = string.Empty;

        public string ToPlainText()
        {
            return $"[AI 포트폴리오 다각도 종합 코칭] ({SourceEngine} / {GeneratedAt:yyyy-MM-dd HH:mm})\n" +
                   $"{MetricsSummaryText}\n\n" +
                   $"1. 현금 비중 & 투자 공격성 시각\n{CashStanceAdvice}\n\n" +
                   $"2. 리스크 & 우선 정리·축소 시각\n{UrgentTrimAdvice}\n\n" +
                   $"3. 섹터 균형 & 매수 기회 포착 시각\n{SectorOpportunityAdvice}\n\n" +
                   $"4. 시장 심리 & 역발상 거시 시각\n{SentimentContrarianAdvice}\n\n" +
                   $"⚡ 오늘의 1순위 행동 지침\n{TodayActionPlan}";
        }
    }
}
