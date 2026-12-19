using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using GateHelper.StockAdvisor.Models;
using GateHelper.StockAdvisor.Services;

/// <summary>
/// StockAdvisor 핵심 안전장치 · 데이터 실패 주입 · 감사 로그 · 공시 필터 · 사후 성과 검증 자동화 테스트 스위트
/// (실행: powershell -ExecutionPolicy Bypass -File Tests\run_tests.ps1)
/// </summary>
class StockAdvisorVerificationTests
{
    static int _passed = 0;
    static int _failed = 0;

    static void AssertTrue(bool condition, string name)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine("[PASS] " + name);
        }
        else
        {
            _failed++;
            Console.WriteLine("[FAIL] " + name);
        }
    }

    static JObject ParseJsonRawDates(string json)
    {
        using (var sr = new StringReader(json))
        using (var jr = new JsonTextReader(sr) { DateParseHandling = DateParseHandling.None })
        {
            return JObject.Load(jr);
        }
    }

    static StockHoldingItem CreateHealthyBuyCandidate()
    {
        return new StockHoldingItem
        {
            StockCode = "005930",
            StockName = "테스트우량주",
            CurrentPrice = 70000m,
            ChangeRate = -0.8m,
            Quantity = 0,
            ChartScore = 8,
            SupplyFinanceScore = 8,
            NewsScore = 7,
            RiskScore = 8,
            FinalScore = 8,
            Rsi = 45.0m,
            VolumeRatio = 120m,
            SupportPrice = 69000m,
            ResistancePrice = 77000m,
            RecommendedBuyPrice = 69500m,
            RecommendedTargetPrice = 77000m,
            TargetStopPrice = 67000m,
            DownsideRiskPercent = 1.4m,
            TimingBadge = "골든 눌림목",
            MajorSupplyBadge = "쌍끌이매수",
            LandmineBadge = "클린안전",
            HasCriticalLandmine = false,
            DebtRatio = 45.2m,
            ConsecutiveLossYears = 0,
            IsPriceScrapeSuccess = true,
            IsSupplyDataValid = true,
            IsFinanceDataValid = true,
            IsDisclosureDataValid = true
        };
    }

    static int Main(string[] args)
    {
        Console.WriteLine("=== StockAdvisor Automated Verification Tests ===");
        DateTime refNow = new DateTime(2026, 12, 18, 10, 0, 0);
        DateTime fakeUtcNow = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
        StockVerdictHelper.UtcNowProvider = () => fakeUtcNow;

        try
        {
            // ============================================================
            // [Suite 1] 수급·재무·공시 조회 실패 주입 -> 안전 간주 차단
            // ============================================================
            var dtoFailFin = new SupplyAndLandmineDto { StockCode = "005930" };
            StockIntelligenceService.ApplyLandmineClassification(
                dtoFailFin, false, true, false, null, null, false, null, false, null);
            AssertTrue(dtoFailFin.LandmineBadge == "데이터없음", "S1.1 Finance fail -> LandmineBadge='데이터없음'");

            var dtoFailDisc = new SupplyAndLandmineDto { StockCode = "005930" };
            StockIntelligenceService.ApplyLandmineClassification(
                dtoFailDisc, true, false, false, null, null, false, null, false, null);
            AssertTrue(dtoFailDisc.LandmineBadge == "데이터없음", "S1.2 Disclosure fail -> LandmineBadge='데이터없음'");

            StockVerdictHelper.ApplyMarketTemperatureResult(true, 36.5m);

            var finFailItem = CreateHealthyBuyCandidate();
            finFailItem.IsFinanceDataValid = false;
            finFailItem.LandmineBadge = "데이터없음";
            AssertTrue(LandmineHelper.GetSimplifiedBadge(finFailItem).Text == "미확인",
                "S1.3 LandmineHelper returns '미확인' on finance fail");
            AssertTrue(!StockVerdictHelper.Evaluate(finFailItem).CanBuy,
                "S1.4 Finance fail -> CanBuy=false (buy held)");

            var discFailItem = CreateHealthyBuyCandidate();
            discFailItem.IsDisclosureDataValid = false;
            AssertTrue(!StockVerdictHelper.Evaluate(discFailItem).CanBuy,
                "S1.5 Disclosure fail -> CanBuy=false (buy held)");

            var supplyFailItem = CreateHealthyBuyCandidate();
            supplyFailItem.IsSupplyDataValid = false;
            AssertTrue(!StockVerdictHelper.Evaluate(supplyFailItem).CanBuy,
                "S1.6 Supply fail -> CanBuy=false (buy held)");

            var healthyItem = CreateHealthyBuyCandidate();
            AssertTrue(StockVerdictHelper.Evaluate(healthyItem).CanBuy,
                "S1.7 Control: Healthy item with all valid data -> CanBuy=true");

            // ============================================================
            // [Suite 2] 시장 체온 실패 및 TTL(30분) 만료 주입 -> 보수 모드 전환
            // ============================================================
            StockVerdictHelper.ApplyMarketTemperatureResult(false, 36.5m);
            AssertTrue(!StockVerdictHelper.IsMarketTemperatureValid && !StockVerdictHelper.Evaluate(healthyItem).CanBuy,
                "S2.1 Initial/fetch fail even with fallback 36.5C -> conservative mode (CanBuy=false)");

            StockVerdictHelper.ApplyMarketTemperatureResult(true, 36.5m);
            AssertTrue(StockVerdictHelper.IsMarketTemperatureValid && StockVerdictHelper.Evaluate(healthyItem).CanBuy,
                "S2.2 Valid 36.5C -> CanBuy=true");

            // 직전 36.5C 정상 수신 후 조회 실패 시 이전 값 무효화
            StockVerdictHelper.ApplyMarketTemperatureResult(false, 36.5m);
            AssertTrue(!StockVerdictHelper.IsMarketTemperatureValid && !StockVerdictHelper.Evaluate(healthyItem).CanBuy,
                "S2.3 Fetch fail AFTER prior 36.5C -> invalidates stale value (CanBuy=false)");

            // 정상 수신 후 31분 경과(TTL 30분 초과) 시 자동 만료
            StockVerdictHelper.ApplyMarketTemperatureResult(true, 36.5m);
            fakeUtcNow = fakeUtcNow.AddMinutes(31);
            AssertTrue(!StockVerdictHelper.IsMarketTemperatureValid && !StockVerdictHelper.Evaluate(healthyItem).CanBuy,
                "S2.4 Market temperature TTL (>30min without refresh) -> auto-expires to conservative mode");

            // 재수신 복구
            StockVerdictHelper.ApplyMarketTemperatureResult(true, 36.5m);
            AssertTrue(StockVerdictHelper.IsMarketTemperatureValid && StockVerdictHelper.Evaluate(healthyItem).CanBuy,
                "S2.5 Market temperature recovery -> CanBuy=true restored");

            // ============================================================
            // [Suite 3] 공시 날짜 필터 + 빈 배열 vs 파싱 실패 구분
            // ============================================================
            var emptyDiscArr = JArray.Parse("[]");
            var resEmptyDisc = StockIntelligenceService.ParseDisclosures(emptyDiscArr, refNow);
            AssertTrue(resEmptyDisc.IsSuccess && !resEmptyDisc.HasCriticalLandmine && string.IsNullOrEmpty(resEmptyDisc.RecentSummary),
                "S3.1 Empty disclosure array [] -> IsSuccess=true ('공시 없음', not over-blocked)");

            var badDateArr = JArray.Parse(@"[
                { ""title"": ""전환사채(CB) 발행 결정"", ""datetime"": ""INVALID_DATE"", ""author"": ""KOSCOM"" }
            ]");
            var resBadDate = StockIntelligenceService.ParseDisclosures(badDateArr, refNow);
            AssertTrue(!resBadDate.IsSuccess,
                "S3.2 Disclosures present but 0 dates parseable -> IsSuccess=false (fail closed)");

            var oldCbArr = JArray.Parse(@"[
                { ""title"": ""전환사채(CB) 발행 결정"", ""datetime"": ""2025-01-10T09:00:00"", ""author"": ""KOSCOM"" }
            ]");
            var resOldCb = StockIntelligenceService.ParseDisclosures(oldCbArr, refNow);
            AssertTrue(resOldCb.IsSuccess && !resOldCb.HasCriticalLandmine && string.IsNullOrEmpty(resOldCb.RecentSummary),
                "S3.3 Old CB disclosure (>180d) ignored for landmine & >90d excluded from RecentSummary");

            var recentCbArr = JArray.Parse(@"[
                { ""title"": ""전환사채(CB) 발행 결정"", ""datetime"": ""2026-11-01T09:00:00"", ""author"": ""KOSCOM"" }
            ]");
            var resRecentCb = StockIntelligenceService.ParseDisclosures(recentCbArr, refNow);
            AssertTrue(resRecentCb.IsSuccess && resRecentCb.HasCriticalLandmine && resRecentCb.CriticalBadge == "CB/BW발행",
                "S3.4 Recent CB disclosure (<=180d) flagged as critical landmine");

            var oldShareArr = JArray.Parse(@"[
                { ""title"": ""자기주식 취득 결정"", ""datetime"": ""2026-06-01T09:00:00"", ""author"": ""KOSCOM"" }
            ]");
            AssertTrue(!StockIntelligenceService.ParseDisclosures(oldShareArr, refNow).HasShareholderFriendly,
                "S3.5 Old shareholder-friendly disclosure (>90d) ignored");

            var recentShareArr = JArray.Parse(@"[
                { ""title"": ""자기주식 취득 결정"", ""datetime"": ""2026-11-15T09:00:00"", ""author"": ""KOSCOM"" }
            ]");
            AssertTrue(StockIntelligenceService.ParseDisclosures(recentShareArr, refNow).HasShareholderFriendly,
                "S3.6 Recent shareholder-friendly disclosure (<=90d) applied");

            var oldOverheatArr = JArray.Parse(@"[
                { ""title"": ""단기과열종목 지정 예고"", ""datetime"": ""2026-10-01T09:00:00"", ""author"": ""KRX"" }
            ]");
            AssertTrue(!StockIntelligenceService.ParseDisclosures(oldOverheatArr, refNow).HasOverheatWarning,
                "S3.7 Old overheat warning (>30d) ignored");

            var recentOverheatArr = JArray.Parse(@"[
                { ""title"": ""단기과열종목 지정 예고"", ""datetime"": ""2026-12-05T09:00:00"", ""author"": ""KRX"" }
            ]");
            AssertTrue(StockIntelligenceService.ParseDisclosures(recentOverheatArr, refNow).HasOverheatWarning,
                "S3.8 Recent overheat warning (<=30d) applied");

            // ============================================================
            // [Suite 4] Gemini 뉴스 점수 근거화 (자료 없음 시 강제 차단)
            // ============================================================
            var noNewsItem = CreateHealthyBuyCandidate();
            noNewsItem.FinalScore = 7;
            noNewsItem.RecentDisclosuresSummary = string.Empty;

            string promptNoNews = GeminiRiskAdvisorService.BuildBatchPrompt(
                new List<StockHoldingItem> { noNewsItem }, null, MarketRegion.KR, includeBriefing: false);
            AssertTrue(promptNoNews.Contains("없음(근거자료 미제공)") && promptNoNews.Contains("반드시 null"),
                "S4.1 Prompt marks missing disclosure and instructs null newsScore");

            var hallucinatedToken = JObject.Parse(@"{
                ""stockCode"": ""005930"", ""newsScore"": 9, ""reliability"": 4, ""policyImpact"": 2,
                ""group"": ""GroupB"", ""action"": ""관망 유지"", ""targetCutPrice"": 65000, ""reason"": ""테스트""
            }");
            var diagNoNews = GeminiRiskAdvisorService.ParseSingleDiagnosisToken(hallucinatedToken, noNewsItem, "gemini-2.5-flash");
            AssertTrue(!diagNoNews.HasNewsEvidence && diagNoNews.GroundedNewsScore == null && diagNoNews.NewsScore == 0 && diagNoNews.FinalScore == 7,
                "S4.2 No disclosure -> hallucinated newsScore=9 blocked (null/0) and FinalScore unchanged");

            var withNewsItem = CreateHealthyBuyCandidate();
            withNewsItem.FinalScore = 7;
            withNewsItem.RecentDisclosuresSummary = "[2026-12-09|KOSCOM] 현금 배당 결정";
            var diagWithNews = GeminiRiskAdvisorService.ParseSingleDiagnosisToken(hallucinatedToken, withNewsItem, "gemini-2.5-flash");
            AssertTrue(diagWithNews.HasNewsEvidence && diagWithNews.GroundedNewsScore == 9 && diagWithNews.FinalScore == 7,
                "S4.3 With real disclosure -> GroundedNewsScore accepted while FinalScore unchanged");

            // ============================================================
            // [Suite 5] recommendations.jsonl 기록 · 중복 차단 · 재진입
            // ============================================================
            string tempRec = Path.Combine(Path.GetTempPath(), "stockadvisor_test_rec_" + Guid.NewGuid().ToString("N") + ".jsonl");
            string tempOut = Path.Combine(Path.GetTempPath(), "stockadvisor_test_out_" + Guid.NewGuid().ToString("N") + ".jsonl");
            try
            {
                RecommendationLogService.LogFilePathOverride = tempRec;
                RecommendationLogService.ResetStateForTesting();

                var buyVerdict = StockVerdictHelper.Evaluate(healthyItem);
                AssertTrue(RecommendationLogService.RecordIfBuyTransition(healthyItem, buyVerdict, MarketRegion.KR),
                    "S5.1 First buy transition recorded");
                AssertTrue(!RecommendationLogService.RecordIfBuyTransition(healthyItem, buyVerdict, MarketRegion.KR) &&
                           File.ReadAllLines(tempRec).Length == 1,
                    "S5.2 Repeat identical buy signal NOT duplicated (1 line)");

                var recObj = ParseJsonRawDates(File.ReadAllLines(tempRec)[0]);
                string rawTs = recObj["ts"]?.ToString() ?? string.Empty;
                AssertTrue(rawTs.Contains("T") && (rawTs.Contains("+") || rawTs.Contains("-") || rawTs.EndsWith("Z")),
                    "S5.3 ISO 8601 timestamp with timezone preserved");
                AssertTrue(recObj["scores"]?["total"] != null && recObj["indicators"]?["rsi"] != null &&
                           recObj["data_ok"]?["supply_ok"]?.Value<bool>() == true,
                    "S5.4 Required schema fields (scores, indicators, data_ok) present");

                healthyItem.Rsi = 75.0m;
                RecommendationLogService.RecordIfBuyTransition(healthyItem, StockVerdictHelper.Evaluate(healthyItem), MarketRegion.KR);
                healthyItem.Rsi = 45.0m;
                AssertTrue(RecommendationLogService.RecordIfBuyTransition(healthyItem, StockVerdictHelper.Evaluate(healthyItem), MarketRegion.KR) &&
                           File.ReadAllLines(tempRec).Length == 2,
                    "S5.5 Re-entry after non-buy transition records 2nd line");

                // ============================================================
                // [Suite 6] outcomes.jsonl 5d/20d 성과 추적 · 비용 구분 · ticker+ts 연결
                // ============================================================
                string krTs = "2026-11-01T10:00:00+09:00";
                string usTs = "2026-11-01T10:00:00-05:00";
                File.WriteAllLines(tempRec, new[]
                {
                    @"{""ts"":""" + krTs + @""",""ticker"":""005930"",""name"":""삼성전자"",""market"":""KR"",""action"":""매수추천(눌림목)"",""price_at_signal"":100000,""stop_loss"":95000,""target"":110000,""strategy_version"":""080f09d""}",
                    @"{""ts"":""" + usTs + @""",""ticker"":""NVDA"",""name"":""NVIDIA"",""market"":""US"",""action"":""매수추천(눌림목)"",""price_at_signal"":100.00,""stop_loss"":93.00,""target"":115.00,""strategy_version"":""080f09d""}"
                });

                OutcomeTrackingService.RecommendationsPathOverride = tempRec;
                OutcomeTrackingService.OutcomesPathOverride = tempOut;

                Func<string, DateTime, Task<(bool Found, DateTime PriceDate, decimal ClosePrice)>> mockResolver = (ticker, targetDate) =>
                {
                    bool is20d = targetDate >= new DateTime(2026, 11, 20);
                    if (ticker == "005930") return Task.FromResult((true, targetDate, is20d ? 112000m : 105000m));
                    if (ticker == "NVDA") return Task.FromResult((true, targetDate, is20d ? 120.00m : 110.00m));
                    return Task.FromResult((false, DateTime.MinValue, 0m));
                };

                int addedDay7 = OutcomeTrackingService.EvaluatePendingOutcomesAsync(
                    new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.FromHours(9)), mockResolver).GetAwaiter().GetResult();
                AssertTrue(addedDay7 == 2, "S6.1 Day 7 records 5d outcomes only (2 rows)");

                var rows1 = File.ReadAllLines(tempOut).Select(ParseJsonRawDates).ToList();
                var kr5 = rows1.First(x => x["ticker"]?.ToString() == "005930" && x["horizon_days"]?.Value<int>() == 5);
                var us5 = rows1.First(x => x["ticker"]?.ToString() == "NVDA" && x["horizon_days"]?.Value<int>() == 5);
                AssertTrue(kr5["ts"]?.ToString() == krTs && kr5["gross_return_pct"]?.Value<decimal>() == 5.00m && kr5["net_return_pct"]?.Value<decimal>() == 4.69m,
                    "S6.2 KR 5d exact ticker+ts join, gross +5.00% vs net +4.69%");
                AssertTrue(us5["ts"]?.ToString() == usTs && us5["gross_return_pct"]?.Value<decimal>() == 10.00m && us5["net_return_pct"]?.Value<decimal>() == 9.39m,
                    "S6.3 US 5d exact ticker+ts join, gross +10.00% vs net +9.39%");

                int addedDup = OutcomeTrackingService.EvaluatePendingOutcomesAsync(
                    new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.FromHours(9)), mockResolver).GetAwaiter().GetResult();
                AssertTrue(addedDup == 0 && File.ReadAllLines(tempOut).Length == 2,
                    "S6.4 Repeat evaluation writes 0 duplicates");

                int addedDay24 = OutcomeTrackingService.EvaluatePendingOutcomesAsync(
                    new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.FromHours(9)), mockResolver).GetAwaiter().GetResult();
                AssertTrue(addedDay24 == 2 && File.ReadAllLines(tempOut).Length == 4,
                    "S6.5 Day 24 records 20d outcomes (total 4 rows)");
            }
            finally
            {
                RecommendationLogService.LogFilePathOverride = null;
                RecommendationLogService.ResetStateForTesting();
                OutcomeTrackingService.RecommendationsPathOverride = null;
                OutcomeTrackingService.OutcomesPathOverride = null;
                if (File.Exists(tempRec)) File.Delete(tempRec);
                if (File.Exists(tempOut)) File.Delete(tempOut);
            }
        }
        finally
        {
            StockVerdictHelper.UtcNowProvider = () => DateTime.UtcNow;
        }

        Console.WriteLine("=== Summary: " + _passed + " PASSED, " + _failed + " FAILED ===");
        return _failed == 0 ? 0 : 1;
    }
}
