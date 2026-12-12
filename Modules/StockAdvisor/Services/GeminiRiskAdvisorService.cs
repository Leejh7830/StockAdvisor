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

        // 현행 가용 Gemini 모델 우선순위 (종료된 1.5 / 2.0 시리즈 완전 제거)
        private static readonly string[] ModelCandidates = new[]
        {
            "gemini-2.5-flash",
            "gemini-2.5-flash-lite",
            "gemini-flash-latest",
            "gemini-flash-lite-latest"
        };

        private static string _activeModel = "gemini-2.5-flash";

        public static string UserPreferredModel
        {
            get
            {
                try
                {
                    string m = Util_Option.LoadUserOptions()?.GeminiModel;
                    if (!string.IsNullOrWhiteSpace(m))
                    {
                        m = m.Trim();
                        // 구형 종료 모델(gemini-1.5-* / gemini-2.0-*)이 저장되어 있으면 최신 기본 모델로 자동 보정
                        if (m.StartsWith("gemini-1.5", StringComparison.OrdinalIgnoreCase) ||
                            m.StartsWith("gemini-2.0", StringComparison.OrdinalIgnoreCase))
                        {
                            return "gemini-2.5-flash";
                        }
                        return m;
                    }
                }
                catch { }
                return "gemini-2.5-flash";
            }
            set
            {
                try
                {
                    var opt = Util_Option.LoadUserOptions() ?? new AppSettings();
                    opt.GeminiModel = value;
                    Util_Option.SaveUserOptions(opt);
                    _activeModel = value;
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

        private static async Task<(bool Ok, string ModelUsed, string Error, MarketBriefing Briefing, List<StockRiskDiagnosis> Diagnoses)>
            DiagnoseBatchWithGeminiAsync(List<StockHoldingItem> batch, GlobalMarketSnapshot marketIntel, string apiKey, bool includeBriefing)
        {
            var sbPrompt = new StringBuilder();
            bool isUsBatch = (batch != null && batch.Count > 0 && MarketFormatHelper.IsUsTicker(batch[0].StockCode))
                             || MarketFormatHelper.ActiveMarket == MarketRegion.US;
            MarketRegion batchMarket = isUsBatch ? MarketRegion.US : MarketRegion.KR;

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
                sbPrompt.AppendLine($"- {item.StockName}({item.StockCode}) [{role}], 현재가:{MarketFormatHelper.FormatPrice(item.CurrentPrice, batchMarket)}, 등락:{item.ChangeRate:+0.0;-0.0}%, RSI:{item.Rsi:F1}, 거래량:{item.VolumeRatio:F0}%, 차트:{item.ChartScore}/10, 수급:{item.MajorSupplyBadge}, 재무지뢰:{mine}, 지지선:{MarketFormatHelper.FormatPrice(item.SupportPrice, batchMarket)}(위험:{item.DownsideRiskPercent:F1}%), 손익비:{item.RiskScore}/10");
            }

            sbPrompt.AppendLine();
            sbPrompt.AppendLine("반드시 순수한 JSON으로만 응답하세요(코드블록·마크다운 제외).");
            sbPrompt.AppendLine("※ 절대 원칙 1: 14일 RSI가 68 이상이면 '과열 주의: 추격매수 금지 및 눌림목 대기'를 권고하세요.");
            sbPrompt.AppendLine("※ 절대 원칙 2: 치명지뢰(3년적자·CB/BW·유상증자)가 있는 종목은 반드시 GroupA(매수금지/비중축소)로 분류하세요.");
            sbPrompt.AppendLine("※ 절대 원칙 3: 장기ETF는 단기 손절 대신 분할 적립·보유 관점으로 조언하세요.");
            sbPrompt.AppendLine($"※ 절대 원칙 4: 위 {batch.Count}개 종목을 단 하나도 누락하지 말고 모두 diagnoses 배열에 포함하세요. reason은 핵심 1문장으로 간결하게 작성하세요.");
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
            sbPrompt.AppendLine("      \"newsScore\": 1~10 (1=치명악재, 5=중립, 10=초대형호재),");
            sbPrompt.AppendLine("      \"reliability\": 1~5,");
            sbPrompt.AppendLine("      \"policyImpact\": -5~+5,");
            sbPrompt.AppendLine("      \"group\": \"GroupA\" | \"GroupB\" | \"GroupC\",");
            sbPrompt.AppendLine("      \"action\": \"구체적 실행 권고\",");
            sbPrompt.AppendLine("      \"targetCutPrice\": 손절가숫자,");
            sbPrompt.AppendLine("      \"reason\": \"핵심 근거 1문장\"");
            sbPrompt.AppendLine("    }");
            sbPrompt.AppendLine("  ]");
            sbPrompt.AppendLine("}");

            string promptText = sbPrompt.ToString();

            var preferred = UserPreferredModel;
            var modelsToTry = new List<string> { preferred };
            if (!modelsToTry.Contains(_activeModel)) modelsToTry.Add(_activeModel);
            foreach (var m in ModelCandidates)
            {
                if (!modelsToTry.Contains(m)) modelsToTry.Add(m);
            }

            string rawText = string.Empty;
            string succeededModel = string.Empty;
            var errorLogs = new List<string>();

            foreach (var modelName in modelsToTry)
            {
                try
                {
                    // Gemini 2.5 Flash/Flash-Lite는 기본 Thinking(장시간 추론)을 0으로 꺼서 3~5초 내 고속 JSON 응답 보장 (타임아웃 원천 차단)
                    bool disableThinking = modelName.IndexOf("2.5-flash", StringComparison.OrdinalIgnoreCase) >= 0;
                    string requestBody = disableThinking
                        ? JsonConvert.SerializeObject(new
                        {
                            contents = new[] { new { parts = new[] { new { text = promptText } } } },
                            generationConfig = new
                            {
                                temperature = 0.2,
                                maxOutputTokens = 8192,
                                responseMimeType = "application/json",
                                thinkingConfig = new { thinkingBudget = 0 }
                            }
                        })
                        : JsonConvert.SerializeObject(new
                        {
                            contents = new[] { new { parts = new[] { new { text = promptText } } } },
                            generationConfig = new
                            {
                                temperature = 0.2,
                                maxOutputTokens = 8192,
                                responseMimeType = "application/json"
                            }
                        });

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
                            succeededModel = modelName;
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

                        int nScore = Math.Max(1, Math.Min(10, SafeParseInt(token["newsScore"], 5)));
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

                        diags.Add(new StockRiskDiagnosis
                        {
                            StockCode = matchedItem.StockCode,
                            StockName = matchedItem.StockName,
                            SourceReliability = rel,
                            PolicyImpact = pol,
                            NewsScore = nScore,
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
                        });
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
                        diag.ReasonSummary = $"현재 RSI({item.Rsi:F1}) 과열 구간으로 추격 매수를 자제하세요. 20일 지지선({MarketFormatHelper.Fmt(item.RecommendedBuyPrice)}) 눌림목 조정 시 분할 진입이 유리합니다.";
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
    }
}
