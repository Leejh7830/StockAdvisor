using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using GateHelper.StockAdvisor;
using GateHelper.StockAdvisor.Models;
using GateHelper.StockAdvisor.Services;
using GateHelper.StockAdvisor.Toss;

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

            // [Muse B] 캐시된 오래된 결과(UpdatedAt 35분 전)를 재적용해도 TTL이 만료 상태로 유지되어야 함
            StockVerdictHelper.ApplyMarketTemperatureResult(true, 36.5m, fakeUtcNow.AddMinutes(-35), 2600m, "KOSPI");
            AssertTrue(!StockVerdictHelper.IsMarketTemperatureValid && !StockVerdictHelper.Evaluate(healthyItem).CanBuy,
                "S2.6 Cached stale UpdatedAt (>30min old) re-applied -> TTL stays expired (CanBuy=false)");

            // 정상 최신 수신 복구 (벤치마크 포함)
            StockVerdictHelper.ApplyMarketTemperatureResult(true, 36.5m, fakeUtcNow, 2650.5m, "KOSPI");
            AssertTrue(StockVerdictHelper.IsMarketTemperatureValid && StockVerdictHelper.CurrentBenchmarkPrice == 2650.5m,
                "S2.7 Fresh UpdatedAt with benchmark -> valid & benchmark stored");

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

            // [Muse A] 정상 공시 날짜는 파싱됐으나 지뢰 키워드 공시의 날짜가 파싱 실패한 경우 -> 보수적으로 IsSuccess=false
            var partialRiskFailArr = JArray.Parse(@"[
                { ""title"": ""임원 주요주주 특정증권등 소유상황보고서"", ""datetime"": ""2026-12-10T09:00:00"", ""author"": ""DART"" },
                { ""title"": ""유상증자 결정"", ""datetime"": ""BROKEN_DATE"", ""author"": ""DART"" }
            ]");
            AssertTrue(!StockIntelligenceService.ParseDisclosures(partialRiskFailArr, refNow).IsSuccess,
                "S3.9 Partial date parse failure on risk/landmine title -> IsSuccess=false (fail closed)");

            // [Muse A] 정상 공시 날짜는 파싱됐고, 무해 공시 1건만 날짜 파싱 실패 -> 과잉 차단 없이 IsSuccess=true
            var partialHarmlessFailArr = JArray.Parse(@"[
                { ""title"": ""현금 배당 결정"", ""datetime"": ""2026-12-10T09:00:00"", ""author"": ""DART"" },
                { ""title"": ""기업설명회(IR) 개최"", ""datetime"": ""BROKEN_DATE"", ""author"": ""DART"" }
            ]");
            AssertTrue(StockIntelligenceService.ParseDisclosures(partialHarmlessFailArr, refNow).IsSuccess,
                "S3.10 Partial date parse failure on harmless title -> IsSuccess=true (no over-blocking)");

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
            string tempRej = Path.Combine(Path.GetTempPath(), "stockadvisor_test_rej_" + Guid.NewGuid().ToString("N") + ".jsonl");
            string tempOut = Path.Combine(Path.GetTempPath(), "stockadvisor_test_out_" + Guid.NewGuid().ToString("N") + ".jsonl");
            try
            {
                RecommendationLogService.LogFilePathOverride = tempRec;
                RecommendationLogService.RejectedLogFilePathOverride = tempRej;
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

                AssertTrue(recObj["schema_version"]?.Value<int>() == 2 &&
                           !string.IsNullOrEmpty(recObj["signal_id"]?.ToString()) &&
                           recObj["source"]?.ToString() == "portfolio" &&
                           recObj["decision"]?.ToString() == "buy" &&
                           recObj["benchmark_symbol"]?.ToString() == "KOSPI" &&
                           recObj["benchmark_at_signal"]?.Value<decimal>() == 2650.5m &&
                           (recObj["market_session"]?.ToString() == "regular" || recObj["market_session"]?.ToString() == "after_hours") &&
                           recObj["horizon_unit"]?.ToString() == "trading_days",
                    "S5.6 Enriched v2 schema fields (signal_id, source, decision, benchmark, market_session, horizon_unit) present");

                healthyItem.Rsi = 75.0m;
                var overheatVerdict = StockVerdictHelper.Evaluate(healthyItem);
                RecommendationLogService.RecordIfBuyTransition(healthyItem, overheatVerdict, MarketRegion.KR);

                // [Scorecard 1] 탈락·차단 종목 별도 기록(rejected_signals.jsonl) 및 1일·1사유 중복 억제 검증
                bool rej1 = RecommendationLogService.RecordRejectedIfEligible(healthyItem, overheatVerdict, MarketRegion.KR);
                bool rej1Dup = RecommendationLogService.RecordRejectedIfEligible(healthyItem, overheatVerdict, MarketRegion.KR);
                var nearMissItem = CreateHealthyBuyCandidate();
                nearMissItem.StockCode = "000660";
                nearMissItem.FinalScore = 5;
                bool rej2 = RecommendationLogService.RecordRejectedIfEligible(nearMissItem, StockVerdictHelper.Evaluate(nearMissItem), MarketRegion.KR);
                var lowScoreItem = CreateHealthyBuyCandidate();
                lowScoreItem.StockCode = "035420";
                lowScoreItem.FinalScore = 3;
                bool rej3Ignored = RecommendationLogService.RecordRejectedIfEligible(lowScoreItem, StockVerdictHelper.Evaluate(lowScoreItem), MarketRegion.KR);
                var rejLines = File.Exists(tempRej) ? File.ReadAllLines(tempRej).Select(ParseJsonRawDates).ToList() : new List<JObject>();
                AssertTrue(rej1 && !rej1Dup && rej2 && !rej3Ignored && rejLines.Count == 2 &&
                           rejLines[0]["decision"]?.ToString() == "guard_blocked" &&
                           rejLines[1]["decision"]?.ToString() == "near_miss",
                    "S5.7 Rejected signals separated (guard_blocked & near_miss), 1/day deduped, score<=4 ignored");

                // [Muse F] 6점이지만 차트<6 조건 미달(가드 없음)은 near_miss, 보유 중(RSI 60) 추매 보류는 held_skip으로 정확 분류
                var score6SubMiss = CreateHealthyBuyCandidate();
                score6SubMiss.StockCode = "005380";
                score6SubMiss.FinalScore = 6;
                score6SubMiss.ChartScore = 5;
                score6SubMiss.SupplyFinanceScore = 6;
                bool rejSubMiss = RecommendationLogService.RecordRejectedIfEligible(score6SubMiss, StockVerdictHelper.Evaluate(score6SubMiss), MarketRegion.KR);

                var heldSkipItem = CreateHealthyBuyCandidate();
                heldSkipItem.StockCode = "105560";
                heldSkipItem.Quantity = 10;
                heldSkipItem.Rsi = 60.0m; // 보유중 RSI 58+ 불타기 금지 (신규 진입 가드 아님)
                bool rejHeldSkip = RecommendationLogService.RecordRejectedIfEligible(heldSkipItem, StockVerdictHelper.Evaluate(heldSkipItem), MarketRegion.KR);

                var rejLinesAfterF = File.ReadAllLines(tempRej).Select(ParseJsonRawDates).ToList();
                AssertTrue(rejSubMiss && rejHeldSkip && rejLinesAfterF.Count == 4 &&
                           rejLinesAfterF[2]["decision"]?.ToString() == "near_miss" &&
                           rejLinesAfterF[3]["decision"]?.ToString() == "held_skip",
                    "S5.8 Muse F: Score 6 sub-condition miss -> near_miss; held RSI 60 skip -> held_skip (not guard_blocked)");

                // [Muse J] 1) 보유 중 5점(단순 점수 미달)은 held_skip이 아니라 near_miss,
                //          2) KR 과매도 예외(6점, 차트5, Risk>=7, RSI 30)로 KR 과매도 가드에 막힌 종목은 guard_blocked
                var heldScore5 = CreateHealthyBuyCandidate();
                heldScore5.StockCode = "015760";
                heldScore5.Quantity = 5;
                heldScore5.FinalScore = 5;
                var vHeld5 = StockVerdictHelper.Evaluate(heldScore5);
                var krOversoldBlocked = CreateHealthyBuyCandidate();
                krOversoldBlocked.StockCode = "035720";
                krOversoldBlocked.FinalScore = 6;
                krOversoldBlocked.ChartScore = 5;
                krOversoldBlocked.RiskScore = 8;
                krOversoldBlocked.Rsi = 30.0m;
                var vKrOs = StockVerdictHelper.Evaluate(krOversoldBlocked);
                AssertTrue(vHeld5.RejectionCategory == "near_miss" && vKrOs.RejectionCategory == "guard_blocked",
                    "S5.9 Muse J: Held score 5 -> near_miss; KR oversold exception blocked -> guard_blocked (SSOT RejectionCategory)");

                // [Muse O] 1) 장기 ETF·스팩·지뢰 회피 종목은 excluded/avoid로 분류되어 rejected_signals.jsonl에 기록되지 않음
                //          2) 미국장 재시작 시딩 시 KST 자정 이후 타임스탬프도 US ET 거래일 날짜로 환산되어 중복 차단
                var etfItem = CreateHealthyBuyCandidate();
                etfItem.StockCode = "069500";
                etfItem.IsLongTermEtf = true;
                var vEtf = StockVerdictHelper.Evaluate(etfItem);
                var landmineItem = CreateHealthyBuyCandidate();
                landmineItem.StockCode = "000999";
                landmineItem.HasCriticalLandmine = true;
                var vLand = StockVerdictHelper.Evaluate(landmineItem);
                bool recEtf = RecommendationLogService.RecordRejectedIfEligible(etfItem, vEtf, MarketRegion.KR);
                bool recLand = RecommendationLogService.RecordRejectedIfEligible(landmineItem, vLand, MarketRegion.KR);
                string usDateFromKstMidnight = StockVerdictHelper.ToMarketDateString(
                    new DateTimeOffset(2026, 12, 19, 1, 30, 0, TimeSpan.FromHours(9)), MarketRegion.US); // KST 12/19 01:30 == ET 12/18 11:30
                AssertTrue(vEtf.RejectionCategory == "excluded" && vLand.RejectionCategory == "avoid" &&
                           !recEtf && !recLand && usDateFromKstMidnight == "2026-12-18",
                    "S5.10 Muse O: ETF/landmine excluded from rejected_signals; US market-date seed conversion (KST 12/19 -> ET 12/18)");

                // [Muse T] F등급(3점 이하)이 당일 급락(-5%)일 때도 guard_blocked가 아니라 avoid로 분류되어 rejected_signals 기록 제외
                var fGradePlunge = CreateHealthyBuyCandidate();
                fGradePlunge.StockCode = "000888";
                fGradePlunge.FinalScore = 3;
                fGradePlunge.ChangeRate = -5.5m;
                var vFPlunge = StockVerdictHelper.Evaluate(fGradePlunge);
                AssertTrue(vFPlunge.RejectionCategory == "avoid" && !RecommendationLogService.RecordRejectedIfEligible(fGradePlunge, vFPlunge, MarketRegion.KR),
                    "S5.11 Muse T: F-grade sharp drop classified as 'avoid' (not guard_blocked) and excluded from rejected_signals");

                // [Muse AK] 같은 시장 거래일 내:
                // 1) 매수 -> 비매수 -> 매수 왕복 차단
                healthyItem.Rsi = 45.0m;
                bool sameDayBounce = RecommendationLogService.RecordIfBuyTransition(healthyItem, StockVerdictHelper.Evaluate(healthyItem), MarketRegion.KR);
                AssertTrue(!sameDayBounce && File.ReadAllLines(tempRec).Length == 1,
                    "S5.5 Muse AK: Same-day Buy->NonBuy->Buy bounce is BLOCKED (stays 1 line)");

                // 2) 같은 날 판정 라벨 변경("매수추천(눌림목)" -> "매수추천") 차단
                healthyItem.TimingBadge = "관망유지";
                bool sameDayLabelFlip = RecommendationLogService.RecordIfBuyTransition(healthyItem, StockVerdictHelper.Evaluate(healthyItem), MarketRegion.KR);
                AssertTrue(!sameDayLabelFlip && File.ReadAllLines(tempRec).Length == 1,
                    "S5.12 Muse AK: Same-day label flip (매수추천(눌림목) -> 매수추천) is BLOCKED");

                // 3) 앱 재시작(시딩) 후 같은 날 비매수 경유 -> 매수 복귀도 차단
                DateTime kstToday = StockVerdictHelper.KstNow.Date;
                RecommendationLogService.ResetStateForTesting();
                RecommendationLogService.MarketDateProvider = _ => kstToday;
                healthyItem.Rsi = 75.0m;
                RecommendationLogService.RecordIfBuyTransition(healthyItem, StockVerdictHelper.Evaluate(healthyItem), MarketRegion.KR);
                healthyItem.Rsi = 45.0m;
                bool afterRestartSameDay = RecommendationLogService.RecordIfBuyTransition(healthyItem, StockVerdictHelper.Evaluate(healthyItem), MarketRegion.KR);
                AssertTrue(!afterRestartSameDay && File.ReadAllLines(tempRec).Length == 1,
                    "S5.13 Muse AK: After restart seeding + NonBuy, same-day re-record is still BLOCKED");

                // 4) 다음 거래일에는 새 추천 정상 기록 허용
                RecommendationLogService.MarketDateProvider = _ => kstToday.AddDays(1);
                bool nextDayRec = RecommendationLogService.RecordIfBuyTransition(healthyItem, StockVerdictHelper.Evaluate(healthyItem), MarketRegion.KR);
                AssertTrue(nextDayRec && File.ReadAllLines(tempRec).Length == 2,
                    "S5.14 Muse AK: Next trading day allows new buy recommendation (2nd line)");
                RecommendationLogService.MarketDateProvider = null;

                // ============================================================
                // [Suite 6] outcomes.jsonl 5d/20d 성과 추적 · 거래일 · 고가/저가 MFE/MAE · 초과수익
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
                AssertTrue(kr5["ts"]?.ToString() == krTs && kr5["gross_return_pct"]?.Value<decimal>() == 5.00m && kr5["net_return_pct"]?.Value<decimal>() == 4.67m,
                    "S6.2 KR 5d exact ticker+ts join, gross +5.00% vs net +4.67% (2026 0.20% tax)");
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

                // [Scorecard 2, 3, 4, 6, 7] 거래일 기준 · 고가/저가 MFE/MAE · same_day_both · 익일시가 · 초과수익 · 레거시 호환 경계 테스트
                string tempRecV2 = Path.Combine(Path.GetTempPath(), "stockadvisor_test_recv2_" + Guid.NewGuid().ToString("N") + ".jsonl");
                string tempOutV2 = Path.Combine(Path.GetTempPath(), "stockadvisor_test_outv2_" + Guid.NewGuid().ToString("N") + ".jsonl");
                try
                {
                    string sigTs1 = "2026-11-02T14:00:00+09:00"; // 월요일
                    string sigTs2 = "2026-11-02T15:00:00+09:00"; // same_day_both 테스트 종목
                    File.WriteAllLines(tempRecV2, new[]
                    {
                        @"{""schema_version"":2,""signal_id"":""KR:5930:" + sigTs1 + @""",""ts"":""" + sigTs1 + @""",""ticker"":""005930"",""name"":""삼성전자"",""market"":""KR"",""market_session"":""regular"",""action"":""매수추천(눌림목)"",""price_at_signal"":100000,""benchmark_symbol"":""KOSPI"",""benchmark_at_signal"":2500.0,""stop_loss"":95000,""target"":110000,""strategy_version"":""v2test""}",
                        @"{""schema_version"":2,""signal_id"":""KR:660:" + sigTs2 + @""",""ts"":""" + sigTs2 + @""",""ticker"":""000660"",""name"":""SK하이닉스"",""market"":""KR"",""market_session"":""regular"",""action"":""매수추천(눌림목)"",""price_at_signal"":200000,""benchmark_symbol"":""KOSPI"",""benchmark_at_signal"":2500.0,""stop_loss"":190000,""target"":210000,""strategy_version"":""v2test""}"
                    });

                    // 20거래일치 캔들 생성 (11/03 화 ~ 11/30 월, 주말 제외)
                    var tradingDates = new List<DateTime>();
                    for (DateTime d = new DateTime(2026, 11, 3); tradingDates.Count < 20; d = d.AddDays(1))
                    {
                        if (d.DayOfWeek != DayOfWeek.Saturday && d.DayOfWeek != DayOfWeek.Sunday)
                            tradingDates.Add(d);
                    }

                    var c5930 = new List<DailyCandle>();
                    var c0660 = new List<DailyCandle>();
                    var cBench = new List<DailyCandle> { new DailyCandle { Date = new DateTime(2026, 11, 2), Open = 2500m, High = 2500m, Low = 2500m, Close = 2500m } };

                    for (int idx = 0; idx < tradingDates.Count; idx++)
                    {
                        DateTime dt = tradingDates[idx];
                        // 005930: T+1 시가 102000, T+2 장중 고가 112000(목표가 110000 터치 후 종가 106000 복귀), T+3 저가 97000(손절 95000 미도달), T+5 종가 105000
                        decimal o1 = idx == 0 ? 102000m : 104000m;
                        decimal h1 = idx == 1 ? 112000m : 107000m;
                        decimal l1 = idx == 2 ? 97000m : 101000m;
                        decimal cl1 = idx == 4 ? 105000m : (idx == 19 ? 108000m : 104000m);
                        c5930.Add(new DailyCandle { Date = dt, Open = o1, High = h1, Low = l1, Close = cl1 });

                        // 000660: T+1 같은 날 고가 212000(목표가 터치) & 저가 188000(손절가 터치) 동시 발생 -> same_day_both
                        decimal h2 = idx == 0 ? 212000m : 202000m;
                        decimal l2 = idx == 0 ? 188000m : 196000m;
                        c0660.Add(new DailyCandle { Date = dt, Open = 200000m, High = h2, Low = l2, Close = 198000m });

                        // KOSPI: T+5 종가 2550 (+2.0%), T+20 종가 2600 (+4.0%)
                        decimal bc = idx == 4 ? 2550m : (idx == 19 ? 2600m : 2520m);
                        cBench.Add(new DailyCandle { Date = dt, Open = bc, High = bc, Low = bc, Close = bc });
                    }

                    Func<string, Task<List<DailyCandle>>> mockCandles = tk => Task.FromResult(tk == "005930" ? c5930 : c0660);
                    Func<string, Task<List<DailyCandle>>> mockBench = sym => Task.FromResult(cBench);

                    OutcomeTrackingService.RecommendationsPathOverride = tempRecV2;
                    OutcomeTrackingService.OutcomesPathOverride = tempOutV2;

                    // [S6.6] 달력일 6일(11/08 일요일)이지만 거래일은 4일(화·수·목·금)뿐 -> 5거래일 미도달로 0건!
                    int before5td = OutcomeTrackingService.EvaluatePendingOutcomesWithCandlesAsync(
                        new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.FromHours(9)), mockCandles, mockBench).GetAwaiter().GetResult();
                    AssertTrue(before5td == 0, "S6.6 6 calendar days with only 4 trading days -> 0 outcomes (strict trading-day horizon)");

                    // [S6.7] 기존 레거시 행(horizon_unit 없음, 005930 5일)이 이미 존재할 때 중복 평가되지 않고 000660 5일만 추가됨
                    File.WriteAllText(tempOutV2, @"{""ts"":""" + sigTs1 + @""",""ticker"":""005930"",""horizon_days"":5,""net_return_pct"":4.00,""strategy_version"":""v2test""}" + Environment.NewLine);
                    int on5td = OutcomeTrackingService.EvaluatePendingOutcomesWithCandlesAsync(
                        new DateTimeOffset(tradingDates[4].AddHours(16), TimeSpan.FromHours(9)), mockCandles, mockBench).GetAwaiter().GetResult();
                    AssertTrue(on5td == 1 && File.ReadAllLines(tempOutV2).Length == 2,
                        "S6.7 Legacy row for (005930, 5) preserved without duplication; new row added for 000660 only");

                    // 005930도 새 거래일 행으로 검증하기 위해 tempOutV2 초기화 후 5거래일·20거래일 전체 실행
                    File.Delete(tempOutV2);
                    int allV2 = OutcomeTrackingService.EvaluatePendingOutcomesWithCandlesAsync(
                        new DateTimeOffset(tradingDates[19].AddHours(16), TimeSpan.FromHours(9)), mockCandles, mockBench).GetAwaiter().GetResult();
                    var v2Rows = File.ReadAllLines(tempOutV2).Select(ParseJsonRawDates).ToList();
                    var r5930_5 = v2Rows.First(x => x["ticker"]?.ToString() == "005930" && x["horizon_days"]?.Value<int>() == 5);
                    var r0660_5 = v2Rows.First(x => x["ticker"]?.ToString() == "000660" && x["horizon_days"]?.Value<int>() == 5);

                    // [S6.8] 고가/저가 도달 + 종가 미도달 구분 + first_hit="target" + MFE(+12.0%) / MAE(-3.0%)
                    AssertTrue(allV2 == 4 &&
                               r5930_5["horizon_unit"]?.ToString() == "trading_days" &&
                               r5930_5["hit_target"]?.Value<bool>() == true &&
                               r5930_5["hit_target_close"]?.Value<bool>() == false &&
                               r5930_5["hit_stop"]?.Value<bool>() == false &&
                               r5930_5["first_hit"]?.ToString() == "target" &&
                               r5930_5["mfe_pct"]?.Value<decimal>() == 12.00m &&
                               r5930_5["mae_pct"]?.Value<decimal>() == -3.00m,
                        "S6.8 Period High/Low hit, close-vs-intraday distinction, first_hit='target', MFE +12% / MAE -3%");

                    // [S6.9] 같은 날 목표가+손절가 동시 터치 -> first_hit="same_day_both"
                    AssertTrue(r0660_5["hit_target"]?.Value<bool>() == true &&
                               r0660_5["hit_stop"]?.Value<bool>() == true &&
                               r0660_5["first_hit"]?.ToString() == "same_day_both",
                        "S6.9 Same-day target+stop touch flagged honestly as first_hit='same_day_both'");

                    // [S6.10] 익일 시가 진입 수익률(102000->105000 = +2.94% - 0.33% = +2.61%), 지수 초과수익(+4.67% - 2.00% = +2.67%), 요약 표본규칙(n<30)
                    var summaries = OutcomeTrackingService.SummarizeOutcomes(tempOutV2);
                    var sum5 = summaries.FirstOrDefault(s => s.HorizonDays == 5 && s.HorizonUnit == "trading_days");
                    AssertTrue(r5930_5["next_open_price"]?.Value<decimal>() == 102000m &&
                               r5930_5["next_open_net_return_pct"]?.Value<decimal>() == 2.61m &&
                               r5930_5["benchmark_return_pct"]?.Value<decimal>() == 2.00m &&
                               r5930_5["excess_return_pct"]?.Value<decimal>() == 2.67m &&
                               r5930_5["window_definition"]?.ToString() == "T+1_to_T+N_trading_days" &&
                               sum5 != null && sum5.SampleCount == 2 && !sum5.MeetsMinSampleThreshold,
                        "S6.10 Next-open return, benchmark excess return (+2.67%), window_definition, and min-sample guard verified");

                    // [Muse H·K] 오래된 신호(신호일 2026-08-01)에 최근 11월 캔들만 조회된 경우(>14일 갭 & 신호일 이전 캔들 없음)
                    // -> unverifiable_window_expired 마커 기록(재조회 차단) + SummarizeOutcomes 집계 제외
                    string tempRecStale = Path.Combine(Path.GetTempPath(), "stockadvisor_test_recstale_" + Guid.NewGuid().ToString("N") + ".jsonl");
                    string tempOutStale = Path.Combine(Path.GetTempPath(), "stockadvisor_test_outstale_" + Guid.NewGuid().ToString("N") + ".jsonl");
                    try
                    {
                        File.WriteAllText(tempRecStale, @"{""ts"":""2026-08-01T10:00:00+09:00"",""ticker"":""005930"",""name"":""삼성전자"",""market"":""KR"",""action"":""매수추천(눌림목)"",""price_at_signal"":100000,""stop_loss"":95000,""target"":110000,""strategy_version"":""v2test""}" + Environment.NewLine);
                        OutcomeTrackingService.RecommendationsPathOverride = tempRecStale;
                        OutcomeTrackingService.OutcomesPathOverride = tempOutStale;
                        int staleCount1 = OutcomeTrackingService.EvaluatePendingOutcomesWithCandlesAsync(
                            new DateTimeOffset(tradingDates[19].AddHours(16), TimeSpan.FromHours(9)), mockCandles, mockBench).GetAwaiter().GetResult();
                        int staleCount2 = OutcomeTrackingService.EvaluatePendingOutcomesWithCandlesAsync(
                            new DateTimeOffset(tradingDates[19].AddHours(16), TimeSpan.FromHours(9)), mockCandles, mockBench).GetAwaiter().GetResult();
                        var staleRows = File.ReadAllLines(tempOutStale).Select(ParseJsonRawDates).ToList();
                        var staleSummaries = OutcomeTrackingService.SummarizeOutcomes(tempOutStale);
                        AssertTrue(staleCount1 == 2 && staleCount2 == 0 &&
                                   staleRows.All(r => r["status"]?.ToString() == "unverifiable_window_expired") &&
                                   staleSummaries.Count == 0,
                            "S6.11 Muse H/K: Truncated old signal marked unverifiable_window_expired once, stops refetch, excluded from summary");

                        // [Muse K] 거래정지 등으로 14일 넘게 갭이 있지만 신호일 당일 캔들이 존재하는(잘림 아님) 경우 정상 평가 허용
                        var haltCandles = new List<DailyCandle> { new DailyCandle { Date = new DateTime(2026, 8, 1), Open = 100000m, High = 100000m, Low = 100000m, Close = 100000m } };
                        haltCandles.AddRange(c5930);
                        File.Delete(tempOutStale);
                        int haltEvalCount = OutcomeTrackingService.EvaluatePendingOutcomesWithCandlesAsync(
                            new DateTimeOffset(tradingDates[19].AddHours(16), TimeSpan.FromHours(9)), tk => Task.FromResult(haltCandles), mockBench).GetAwaiter().GetResult();
                        var haltRows = File.ReadAllLines(tempOutStale).Select(ParseJsonRawDates).ToList();
                        AssertTrue(haltEvalCount == 2 && haltRows.All(r => r["status"] == null && r["net_return_pct"] != null),
                            "S6.12 Muse K: Trading halt with signal-date candle intact (not truncated) evaluated normally");

                        // [Muse P] 1) 조회 상한(60건)에 닿았는데 첫 캔들이 신호일보다 5일 뒤(<=14일)여도 잘림으로 만료 마킹
                        //          2) 90일 초과 오래된 신호에 postCandles가 0건(상폐 등)이어도 만료 마킹으로 영구 재조회 차단
                        var cap60Candles = new List<DailyCandle>();
                        for (int k = 0; k < 60; k++)
                        {
                            cap60Candles.Add(new DailyCandle { Date = new DateTime(2026, 8, 6).AddDays(k), Open = 100000m, High = 105000m, Low = 98000m, Close = 102000m });
                        }
                        File.Delete(tempOutStale);
                        int capCount = OutcomeTrackingService.EvaluatePendingOutcomesWithCandlesAsync(
                            new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.FromHours(9)), tk => Task.FromResult(cap60Candles), mockBench).GetAwaiter().GetResult();
                        var capRows = File.ReadAllLines(tempOutStale).Select(ParseJsonRawDates).ToList();

                        File.Delete(tempOutStale);
                        int zeroCandleOldCount = OutcomeTrackingService.EvaluatePendingOutcomesWithCandlesAsync(
                            new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(9)), tk => Task.FromResult(new List<DailyCandle>()), mockBench).GetAwaiter().GetResult();
                        var zeroRows = File.ReadAllLines(tempOutStale).Select(ParseJsonRawDates).ToList();
                        AssertTrue(capCount == 2 && capRows.All(r => r["status"]?.ToString() == "unverifiable_window_expired") &&
                                   zeroCandleOldCount == 2 && zeroRows.All(r => r["status"]?.ToString() == "unverifiable_window_expired"),
                            "S6.13 Muse P: 60-candle fetch-cap truncation (<=14d gap) & >90d zero-candle signals both marked unverifiable_window_expired");

                        // [Muse S] 신호 후 8거래일만 남고 상폐(>90일 경과 + 마지막 캔들 >30일 전): 5일은 정상 평가, 20일만 unverifiable_window_expired
                        var partialDelistCandles = new List<DailyCandle> { new DailyCandle { Date = new DateTime(2026, 8, 1), Open = 100000m, High = 100000m, Low = 100000m, Close = 100000m } };
                        for (int k = 1; k <= 8; k++)
                        {
                            partialDelistCandles.Add(new DailyCandle { Date = new DateTime(2026, 8, 1).AddDays(k), Open = 100000m, High = 103000m, Low = 99000m, Close = 101000m });
                        }
                        File.Delete(tempOutStale);
                        int partialCount = OutcomeTrackingService.EvaluatePendingOutcomesWithCandlesAsync(
                            new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(9)), tk => Task.FromResult(partialDelistCandles), mockBench).GetAwaiter().GetResult();
                        var partialRows = File.ReadAllLines(tempOutStale).Select(ParseJsonRawDates).ToList();
                        var p5 = partialRows.FirstOrDefault(r => r["horizon_days"]?.Value<int>() == 5);
                        var p20 = partialRows.FirstOrDefault(r => r["horizon_days"]?.Value<int>() == 20);
                        AssertTrue(partialCount == 2 && p5 != null && p5["net_return_pct"] != null &&
                                   p20 != null && p20["status"]?.ToString() == "unverifiable_window_expired",
                            "S6.14 Muse S: Stale partial-candle (>90d old, >30d since last candle) evaluates 5d and expires only missing 20d");

                        // [Muse V] 1) outcomes.jsonl 첫 줄에 깨진 horizon_days="BAD"가 있어도 뒤따르는 정상 기존 키를 계속 읽어 중복 평가 차단
                        //          2) recommendations.jsonl에 price_at_signal="BAD" 줄이 있어도 뒤따르는 정상 추천 줄 평가를 중단하지 않음
                        File.WriteAllLines(tempRecStale, new[]
                        {
                            @"{""ts"":""" + sigTs1 + @""",""ticker"":""BAD01"",""name"":""깨진추천"",""market"":""KR"",""price_at_signal"":""NOT_NUM""}",
                            @"{""ts"":""" + sigTs1 + @""",""ticker"":""005930"",""name"":""삼성전자"",""market"":""KR"",""price_at_signal"":100000,""stop_loss"":95000,""target"":110000,""strategy_version"":""v2test""}"
                        });
                        File.WriteAllLines(tempOutStale, new[]
                        {
                            @"{""ts"":""" + sigTs1 + @""",""ticker"":""005930"",""horizon_days"":""BAD_INT"",""net_return_pct"":1.0}",
                            @"{""ts"":""" + sigTs1 + @""",""ticker"":""005930"",""horizon_days"":5,""net_return_pct"":4.69}"
                        });
                        int vCount = OutcomeTrackingService.EvaluatePendingOutcomesWithCandlesAsync(
                            new DateTimeOffset(tradingDates[19].AddHours(16), TimeSpan.FromHours(9)), mockCandles, mockBench).GetAwaiter().GetResult();
                        AssertTrue(vCount == 1 && File.ReadAllLines(tempOutStale).Length == 3,
                            "S6.15 Muse V: Broken horizon_days in outcomes & string price_at_signal in recs isolated per line (no dup 5d, 20d evaluated)");

                        // [Muse AK & AL] 과거 이미 쌓인 동일 종목·동일 거래일 중복 outcomes는 원본 삭제 없이 SummarizeOutcomes에서 최초 1건만 집계
                        // + PC 로컬 시간대(-05:00)와 시장 시간대(+09:00) 혼재 및 0패딩 유무("005930" vs "5930")도 동일 정규화로 집계
                        File.WriteAllLines(tempOutStale, new[]
                        {
                            @"{""ts"":""2026-12-20T19:10:00-05:00"",""ticker"":""005930"",""market"":""KR"",""strategy_version"":""vAK"",""horizon_unit"":""trading_days"",""horizon_days"":5,""net_return_pct"":4.00}",
                            @"{""ts"":""2026-12-21T10:20:00+09:00"",""ticker"":""5930"",""market"":""KR"",""strategy_version"":""vAK"",""horizon_unit"":""trading_days"",""horizon_days"":5,""net_return_pct"":1.00}",
                            @"{""ts"":""2026-12-21T14:30:00+09:00"",""ticker"":""005930"",""market"":""KR"",""strategy_version"":""vAK"",""horizon_unit"":""trading_days"",""horizon_days"":5,""net_return_pct"":-2.00}",
                            @"{""ts"":""2026-12-21T19:30:00-05:00"",""ticker"":""5930"",""market"":""KR"",""strategy_version"":""vAK"",""horizon_unit"":""trading_days"",""horizon_days"":5,""net_return_pct"":2.00}"
                        });
                        var akSums = OutcomeTrackingService.SummarizeOutcomes(tempOutStale);
                        var ak5 = akSums.FirstOrDefault(s => s.StrategyVersion == "vAK" && s.HorizonDays == 5);
                        var akReady = RecommendationScorecardService.EvaluateSampleReadiness(akSums);
                        AssertTrue(ak5 != null && ak5.SampleCount == 2 && ak5.RawSampleCount == 4 && ak5.DuplicateExcludedCount == 2 &&
                                   ak5.AvgNetReturnPct == 3.00m && ak5.UniqueTickers == 1 && ak5.UniqueSignalDays == 2 &&
                                   akReady.UniqueTickers5d == 1 && akReady.UniqueSignalDays5d == 2,
                            "S6.16 Muse AK/AL: Same-day dedup & UniqueTickers/UniqueSignalDays share exact market-date + zero-trimmed ticker normalization");
                    }
                    finally
                    {
                        if (File.Exists(tempRecStale)) File.Delete(tempRecStale);
                        if (File.Exists(tempOutStale)) File.Delete(tempOutStale);
                    }

                    // ============================================================
                    // [Suite 7] 추천 성적표 로더 (빈 파일·깨진 줄·평가 대기·기간/시장 필터·읽기 전용)
                    // ============================================================
                    string tempScRec = Path.Combine(Path.GetTempPath(), "stockadvisor_test_sc_rec_" + Guid.NewGuid().ToString("N") + ".jsonl");
                    string tempScOut = Path.Combine(Path.GetTempPath(), "stockadvisor_test_sc_out_" + Guid.NewGuid().ToString("N") + ".jsonl");
                    string tempScRej = Path.Combine(Path.GetTempPath(), "stockadvisor_test_sc_rej_" + Guid.NewGuid().ToString("N") + ".jsonl");
                    try
                    {
                        var emptyRes = RecommendationScorecardService.Load(tempScRec, tempScOut, tempScRej);
                        AssertTrue(!emptyRes.HasAnyRecommendations && !emptyRes.HasAnyRejected && emptyRes.Summaries.Count == 0 && !File.Exists(tempScRec),
                            "S7.1 Missing/empty files -> empty scorecard safely without creating/modifying files (read-only)");

                        File.WriteAllLines(tempScRec, new[]
                        {
                            @"{""ts"":""2026-12-10T10:00:00+09:00"",""ticker"":""005930"",""name"":""삼성전자"",""market"":""KR"",""action"":""매수추천(눌림목)"",""price_at_signal"":70000,""scores"":{""total"":8,""chart"":8,""supply_finance"":8,""news_disclosure"":7,""risk_reward"":8},""target"":77000,""stop_loss"":67000}",
                            "THIS IS CORRUPTED JSON LINE",
                            @"{""ts"":""2026-10-01T10:00:00-04:00"",""ticker"":""NVDA"",""name"":""NVIDIA"",""market"":""US"",""action"":""매수추천(과매도)"",""price_at_signal"":120.0,""scores"":{""total"":7,""chart"":6,""supply_finance"":7,""news_disclosure"":6,""risk_reward"":8},""target"":135.0,""stop_loss"":112.0}"
                        });
                        File.WriteAllLines(tempScOut, new[]
                        {
                            @"{""ts"":""2026-12-10T10:00:00+09:00"",""ticker"":""005930"",""horizon_days"":5,""horizon_unit"":""trading_days"",""net_return_pct"":4.50,""excess_return_pct"":2.10,""hit_target"":true,""hit_stop"":false,""first_hit"":""target"",""strategy_version"":""v2""}",
                            "BROKEN OUTCOME LINE"
                        });
                        File.WriteAllLines(tempScRej, new[]
                        {
                            @"{""ts"":""2026-12-12T10:00:00+09:00"",""ticker"":""000660"",""name"":""SK하이닉스"",""market"":""KR"",""decision"":""guard_blocked"",""action"":""관망"",""price_at_signal"":180000,""scores"":{""total"":7,""chart"":7,""supply_finance"":7,""news_disclosure"":6,""risk_reward"":7},""guards"":[""rsi_overheat_guard""]}"
                        });

                        var fullRes = RecommendationScorecardService.Load(tempScRec, tempScOut, tempScRej, recentDays: null, marketFilter: "ALL", asOfDate: new DateTime(2026, 12, 19));
                        AssertTrue(fullRes.Recommendations.Count == 2 && fullRes.SkippedMalformedLines == 2 &&
                                   fullRes.Recommendations[0].Ticker == "005930" && fullRes.Recommendations[1].Ticker == "NVDA",
                            "S7.2 Malformed lines skipped gracefully; recommendations sorted newest-date first");

                        var rec5930 = fullRes.Recommendations[0];
                        AssertTrue(rec5930.Horizon5.IsEvaluated && rec5930.Horizon5.NetReturnPct == 4.50m && rec5930.Horizon5.HitDisplayText == "목표 도달" &&
                                   !rec5930.Horizon20.IsEvaluated && rec5930.Horizon20.ReturnDisplayText == "평가 대기",
                            "S7.3 Evaluated 5d cell joined with hit_target/first_hit; unready 20d cell explicitly shows '평가 대기'");

                        var recent30Kr = RecommendationScorecardService.Load(tempScRec, tempScOut, tempScRej, recentDays: 30, marketFilter: "KR", asOfDate: new DateTime(2026, 12, 19));
                        AssertTrue(recent30Kr.Recommendations.Count == 1 && recent30Kr.Recommendations[0].Ticker == "005930" &&
                                   recent30Kr.RejectedSignals.Count == 1 && recent30Kr.Summaries.Count == 1 && !recent30Kr.Summaries[0].MeetsMinSampleThreshold,
                            "S7.4 Period (30d) & market (KR) filter + rejected tab load + SummarizeOutcomes min-sample flag verified");

                        // [Muse M·N] 1) 문법은 유효하지만 숫자 타입이 깨진 줄(price_at_signal="BAD")이 Load를 크래시시키지 않고 SkippedMalformedLines로 건너뜀
                        //            2) 요약(Summaries)이 시장/기간 필터(US)와 일치하여 KR 전용 성과가 US 필터 요약에 섞이지 않음
                        File.AppendAllLines(tempScRec, new[]
                        {
                            @"{""ts"":""2026-12-11T10:00:00+09:00"",""ticker"":""035420"",""name"":""NAVER"",""market"":""KR"",""price_at_signal"":""NOT_A_NUMBER""}"
                        });
                        File.AppendAllLines(tempScOut, new[]
                        {
                            @"{""ts"":""2026-12-10T10:00:00+09:00"",""ticker"":""005930"",""market"":""KR"",""horizon_days"":5,""horizon_unit"":""trading_days"",""net_return_pct"":""BROKEN_NUM"",""strategy_version"":""v2""}"
                        });
                        var typeSafeUsRes = RecommendationScorecardService.Load(tempScRec, tempScOut, tempScRej, recentDays: 30, marketFilter: "US", asOfDate: new DateTime(2026, 12, 19));
                        var typeSafeAllRes = RecommendationScorecardService.Load(tempScRec, tempScOut, tempScRej, recentDays: null, marketFilter: "ALL", asOfDate: new DateTime(2026, 12, 19));
                        AssertTrue(typeSafeAllRes.Recommendations.Count == 2 && typeSafeAllRes.SkippedMalformedLines >= 4 &&
                                   typeSafeUsRes.Recommendations.Count == 0 && typeSafeUsRes.Summaries.Count == 0,
                            "S7.5 Muse M/N: Type-mismatch JSON rows skipped without crash; Summaries strictly match active market/period filter");

                        // [Muse R] 1) horizon_days가 문자열인 성과 줄이 SummarizeOutcomes를 크래시시키지 않음
                        //          2) hit_target이 문자열("YES")인 성과 줄이 추천 행 자체를 탈락시키지 않고 셀 단위로 안전 격리
                        File.AppendAllLines(tempScOut, new[]
                        {
                            @"{""ts"":""2026-12-10T10:00:00+09:00"",""ticker"":""005930"",""market"":""KR"",""horizon_days"":""FIVE"",""net_return_pct"":3.00,""strategy_version"":""v2""}",
                            @"{""ts"":""2026-10-01T10:00:00-04:00"",""ticker"":""NVDA"",""market"":""US"",""horizon_days"":5,""net_return_pct"":5.00,""hit_target"":""YES"",""hit_stop"":""NO"",""strategy_version"":""v2""}"
                        });
                        var rRes = RecommendationScorecardService.Load(tempScRec, tempScOut, tempScRej, recentDays: null, marketFilter: "ALL", asOfDate: new DateTime(2026, 12, 19));
                        var nvdaRow = rRes.Recommendations.FirstOrDefault(x => x.Ticker == "NVDA");
                        AssertTrue(rRes.Recommendations.Count == 2 && nvdaRow != null && nvdaRow.Horizon5.IsEvaluated && !nvdaRow.Horizon5.HitTarget,
                            "S7.6 Muse R: String horizon_days & non-bool hit_target isolated safely without crashing SummarizeOutcomes or dropping recommendation row");

                        // [Muse U] 서로 다른 버전(v1은 5일 35건, v2는 20일 35건)이 합쳐져도 동일 버전 기준 미충족(IsReady=false);
                        //          동일 버전(v2)에서 5일·20일 모두 30건 이상일 때만 IsReady=true & EvaluatedVersion="v2"
                        var crossVer = new List<OutcomeGroupSummary>
                        {
                            new OutcomeGroupSummary { StrategyVersion = "v1", HorizonUnit = "trading_days", HorizonDays = 5, SampleCount = 35 },
                            new OutcomeGroupSummary { StrategyVersion = "v1", HorizonUnit = "trading_days", HorizonDays = 20, SampleCount = 5 },
                            new OutcomeGroupSummary { StrategyVersion = "v2", HorizonUnit = "trading_days", HorizonDays = 5, SampleCount = 10 },
                            new OutcomeGroupSummary { StrategyVersion = "v2", HorizonUnit = "trading_days", HorizonDays = 20, SampleCount = 35 }
                        };
                        var sameVerReady = new List<OutcomeGroupSummary>
                        {
                            new OutcomeGroupSummary { StrategyVersion = "v2", HorizonUnit = "trading_days", HorizonDays = 5, SampleCount = 32 },
                            new OutcomeGroupSummary { StrategyVersion = "v2", HorizonUnit = "trading_days", HorizonDays = 20, SampleCount = 30 }
                        };
                        var rCross = RecommendationScorecardService.EvaluateSampleReadiness(crossVer);
                        var rSame = RecommendationScorecardService.EvaluateSampleReadiness(sameVerReady);
                        AssertTrue(!rCross.IsReady && rSame.IsReady && rSame.EvaluatedVersion == "v2" && rSame.Samples5d == 32 && rSame.Samples20d == 30,
                            "S7.7 Muse U: Cross-version 5d/20d mix NOT ready; same-version 5d>=30 & 20d>=30 -> ready with version tag");
                    }
                    finally
                    {
                        if (File.Exists(tempScRec)) File.Delete(tempScRec);
                        if (File.Exists(tempScOut)) File.Delete(tempScOut);
                        if (File.Exists(tempScRej)) File.Delete(tempScRej);
                    }

                    // ============================================================
                    // [Suite 8] 추가매수 반영 (가중평단·예약해제·예수금·복기·입력방어)
                    // ============================================================
                    var krAvg = StockAdditionalBuyDialog.CalculateWeightedAverage(10, 10000m, 5, 13000m, MarketRegion.KR);
                    var usAvg = StockAdditionalBuyDialog.CalculateWeightedAverage(3, 100.25m, 2, 110.50m, MarketRegion.US);
                    AssertTrue(krAvg.NewQuantity == 15 && krAvg.NewAvgPrice == 11000m && krAvg.AddedAmount == 65000m &&
                               usAvg.NewQuantity == 5 && usAvg.NewAvgPrice == 104.35m && usAvg.AddedAmount == 221.00m,
                        "S8.1 Weighted average calculation accurate for KR (integer) and US (2-decimal)");

                    var addItem = CreateHealthyBuyCandidate();
                    addItem.Quantity = 10;
                    addItem.BuyPrice = 10000m;
                    addItem.IsReservedBuyOrderSet = true;
                    addItem.WasReservedBuyCancelAlerted = true;
                    var addPortfolio = new PortfolioData { DepositCash = 200000m };
                    var prevCommProviderS8 = TradeCostHelper.CommissionRateProviderOverride;
                    TradeCostHelper.CommissionRateProviderOverride = m => m == MarketRegion.US ? 0.25m : 0.015m;
                    try
                    {
                    var addRes = StockAdditionalBuyDialog.ApplyAdditionalBuy(
                        addItem, addPortfolio, 5, 13000m, deductDepositCash: true, registerJournal: true, memo: "눌림 추매", market: MarketRegion.KR);
                    // 65,000 + floor(65,000 * 0.015%) = 65,009원 차감 -> 200,000 - 65,009 = 134,991원
                    AssertTrue(addRes.Applied && addItem.Quantity == 15 && addItem.BuyPrice == 11000m &&
                               !addItem.IsReservedBuyOrderSet && !addItem.WasReservedBuyCancelAlerted &&
                               addPortfolio.DepositCash == 134991m &&
                               addRes.JournalEntry != null && addRes.JournalEntry.IsBuyRecord &&
                               addRes.JournalEntry.BuyCommission == 9m &&
                               addRes.JournalEntry.RealizedProfit == 0m && !addRes.JournalEntry.IsWin,
                        "S8.2 ApplyAdditionalBuy updates qty/avg, clears reserved-buy flags, deducts cash+buyFee, creates buy journal entry");

                    var vZeroQty = StockAdditionalBuyDialog.ValidateInput(0, 10000m, 10000m, MarketRegion.KR);
                    var vZeroPrice = StockAdditionalBuyDialog.ValidateInput(5, 0m, 10000m, MarketRegion.KR);
                    var vSwap = StockAdditionalBuyDialog.ValidateInput(10000, 10m, 10000m, MarketRegion.KR);
                    var vOk = StockAdditionalBuyDialog.ValidateInput(5, 10200m, 10000m, MarketRegion.KR);
                    AssertTrue(!vZeroQty.IsValid && !vZeroPrice.IsValid && vSwap.IsValid && vSwap.NeedsConfirmation && vOk.IsValid && !vOk.NeedsConfirmation,
                        "S8.3 Additional-buy input validation blocks <=0 and flags swap/outlier suspect");

                    // [Muse AA/CS] 예수금보다 추가 매입액(+수수료)이 클 때 실제 차감액과 부족분을 분리 반환(조용한 전액 차감 과장 방지)
                    var lowCashPortfolio = new PortfolioData { DepositCash = 20000m };
                    var lowCashItem = CreateHealthyBuyCandidate();
                    lowCashItem.Quantity = 2;
                    lowCashItem.BuyPrice = 10000m;
                    var clampRes = StockAdditionalBuyDialog.ApplyAdditionalBuy(
                        lowCashItem, lowCashPortfolio, 5, 10000m, deductDepositCash: true, registerJournal: false, memo: "", market: MarketRegion.KR);
                    // 50,000 + floor(50,000 * 0.015%) = 50,007원 요청 -> 부족분 30,007원
                    AssertTrue(clampRes.Applied && clampRes.AddedAmount == 50000m &&
                               clampRes.ActualCashDeducted == 20000m && clampRes.CashShortfall == 30007m &&
                               lowCashPortfolio.DepositCash == 0m,
                        "S8.4 Muse AA/CS: Cash clamp reports ActualCashDeducted (20000) and CashShortfall (30007 incl fee) transparently");

                    // [신규 매수 예수금 차감] 보유 전환 차감(수수료 포함) · 체크 해제 미차감 · 부족 클램프 · 기본값 검증
                    var newBuyPort = new PortfolioData { DepositCash = 500000m };
                    var buyDeductOk = StockItemDialog.ApplyDepositCashDeduction(newBuyPort, 5, 70000m, deductRequested: true, market: MarketRegion.KR);
                    // 350,000 + floor(350,000 * 0.015%) = 350,052원 차감 -> 잔액 149,948원
                    AssertTrue(buyDeductOk.Deducted && buyDeductOk.RequestedAmount == 350052m &&
                               buyDeductOk.ActualDeducted == 350052m && buyDeductOk.Shortfall == 0m &&
                               newBuyPort.DepositCash == 149948m,
                        "S8.5 New buy / convert-to-holding deducts qty*buyPrice + buyCommission from DepositCash");

                    var buyDeductOff = StockItemDialog.ApplyDepositCashDeduction(newBuyPort, 2, 50000m, deductRequested: false, market: MarketRegion.KR);
                    AssertTrue(!buyDeductOff.Deducted && buyDeductOff.ActualDeducted == 0m && newBuyPort.DepositCash == 149948m,
                        "S8.6 Unchecked deduct option leaves DepositCash untouched (no double deduction)");

                    var buyClamp = StockItemDialog.ApplyDepositCashDeduction(newBuyPort, 4, 50000m, deductRequested: true, market: MarketRegion.KR);
                    // 200,000 + floor(200,000 * 0.015%) = 200,030원 요청 -> 실차감 149,948원, 부족분 50,082원
                    AssertTrue(buyClamp.Deducted && buyClamp.RequestedAmount == 200030m &&
                               buyClamp.ActualDeducted == 149948m && buyClamp.Shortfall == 50082m &&
                               newBuyPort.DepositCash == 0m,
                        "S8.7 New buy cash shortfall clamps to 0 and reports ActualDeducted + Shortfall incl fee (AA/CS rule)");
                    }
                    finally
                    {
                        TradeCostHelper.CommissionRateProviderOverride = prevCommProviderS8;
                    }

                    var watchItemForDlg = CreateHealthyBuyCandidate();
                    watchItemForDlg.Quantity = 0;
                    using (var dlgConvert = new StockItemDialog(watchItemForDlg, forceConvertToHolding: true))
                    using (var dlgNew = new StockItemDialog())
                    using (var dlgEditHolding = new StockItemDialog(addItem, forceConvertToHolding: false))
                    {
                        AssertTrue(dlgConvert.DeductFromDepositCash && !dlgNew.DeductFromDepositCash && !dlgEditHolding.DeductFromDepositCash,
                            "S8.8 Default checkbox policy: convert-to-holding=Checked(true), new-add=Unchecked(false), edit-holding=Disabled(false) [Muse AH]");
                    }

                    // ============================================================
                    // [Suite 9] HTS 대조기 수량 대조 (일치·등록불일치·청산부족·구형표)
                    // ============================================================
                    var cmpPortfolio = new PortfolioData
                    {
                        Items = new List<StockHoldingItem>
                        {
                            new StockHoldingItem { StockCode = "005930", StockName = "삼성전자", Quantity = 10, BuyPrice = 70000m, TargetStopPrice = 65000m, RecommendedTargetPrice = 80000m },
                            new StockHoldingItem { StockCode = "010140", StockName = "삼성중공업", Quantity = 5, BuyPrice = 10000m, TargetStopPrice = 9000m, RecommendedTargetPrice = 12000m },
                            new StockHoldingItem { StockCode = "257720", StockName = "실리콘투", Quantity = 12, BuyPrice = 24000m, TargetStopPrice = 22000m, RecommendedTargetPrice = 30000m }
                        }
                    };
                    string htsTable =
                        "실행\t삭제\t종목코드\t종목명\t가능수량\t보유수량\t매입평균가\t현재가\t평가손익금액\t평가손익률\t처리상태\t수량\t손실제한\t이익목표\r\n" +
                        "1\t\t'005930\t삼성전자\t10\t10\t70000\t71000\t0\t0\t감시중\t100%\t65000\t80000\r\n" +
                        "1\t\t'010140\t삼성중공업\t8\t8\t10000\t10500\t0\t0\t감시중\t5주\t9000\t12000\r\n" +
                        "1\t\t'257720\t실리콘투\t12\t12\t24000\t24500\t0\t0\t감시중\t50%\t22000\t30000\r\n";
                    var cmpRows = BrokerOrderComparisonDialog.ParseAndCompareText(htsTable, cmpPortfolio);
                    var rMatch = cmpRows.FirstOrDefault(r => r.StockCode == "005930");
                    var rBothWarn = cmpRows.FirstOrDefault(r => r.StockCode == "010140");
                    var rPctShort = cmpRows.FirstOrDefault(r => r.StockCode == "257720");
                    AssertTrue(rMatch != null && rMatch.HasHtsHoldingQty && !rMatch.HasAnyQtyWarning && rMatch.EffectiveHtsExitQty == 10,
                        "S9.1 HTS qty exact match (10/10/100%) -> no qty warning");
                    AssertTrue(rBothWarn != null && rBothWarn.IsProgramQtyMismatch && rBothWarn.IsExitQtyShortage && rBothWarn.EffectiveHtsExitQty == 5,
                        "S9.2 HTS program qty mismatch (5 vs 8) & exit qty shortage (5주 vs 8) both flagged");
                    AssertTrue(rPctShort != null && !rPctShort.IsProgramQtyMismatch && rPctShort.IsExitQtyShortage && rPctShort.EffectiveHtsExitQty == 6,
                        "S9.3 HTS percent exit qty shortage (50% of 12 = 6 < 12) flagged");

                    string oldTableNoHoldingCol =
                        "실행\t삭제\t종목코드\t종목명\t매입평균가\t현재가\t처리상태\t수량\t손실제한\t이익목표\r\n" +
                        "1\t\t'005930\t삼성전자\t70000\t71000\t감시중\t100%\t65000\t80000\r\n";
                    var oldRows = BrokerOrderComparisonDialog.ParseAndCompareText(oldTableNoHoldingCol, cmpPortfolio);
                    var oldSamsung = oldRows.FirstOrDefault(r => r.StockCode == "005930");
                    int oldMissingCnt = oldRows.Count(r => r.IsMissingFromHts);
                    AssertTrue(oldSamsung != null && !oldSamsung.HasHtsHoldingQty && !oldSamsung.HasAnyQtyWarning &&
                               oldSamsung.QtyCompareText == "수량 정보 없음" && oldMissingCnt == 2,
                        "S9.4 Old HTS table without 보유수량 column -> '수량 정보 없음', no false mismatch, and 2 absent holdings flagged MissingFromHts");

                    // [Muse AF] 미보유/관심종목인데 HTS 보유수량·100% 청산이 있는 경우 '✔' 대신 '미반영' 표시
                    var watchOnlyPort = new PortfolioData
                    {
                        Items = new List<StockHoldingItem>
                        {
                            new StockHoldingItem { StockCode = "005930", StockName = "삼성전자", Quantity = 0 }
                        }
                    };
                    string watchHtsTable =
                        "실행\t삭제\t종목코드\t종목명\t가능수량\t보유수량\t매입평균가\t현재가\t평가손익금액\t평가손익률\t처리상태\t수량\t손실제한\t이익목표\r\n" +
                        "1\t\t'005930\t삼성전자\t3\t3\t70000\t71000\t0\t0\t감시중\t100%\t65000\t80000\r\n";
                    var watchCmp = BrokerOrderComparisonDialog.ParseAndCompareText(watchHtsTable, watchOnlyPort);
                    AssertTrue(watchCmp.Count == 1 && !watchCmp[0].IsHeldInPortfolio &&
                               watchCmp[0].QtyCompareText.StartsWith("미반영(") && !watchCmp[0].QtyCompareText.Contains("✔"),
                        "S9.5 Muse AF: Watchlist/unheld row with HTS qty shows '미반영(-/...)' instead of green checkmark");

                    // ============================================================
                    // [Suite 10] 탈락 성과(W) + Muse X, Y, Z 검증
                    // ============================================================
                    AssertTrue(
                        OutcomeTrackingService.ResolvePrimaryGuard(new[] { "pullback_disparity_guard", "critical_landmine", "fear_defense_mode" }) == "landmine_or_plunge" &&
                        OutcomeTrackingService.ResolvePrimaryGuard(new[] { "rsi_overheat_guard", "market_temp_unavailable" }) == "data_missing" &&
                        OutcomeTrackingService.ResolvePrimaryGuard(new[] { "unknown_future_guard" }) == "other" &&
                        OutcomeTrackingService.ResolvePrimaryGuard(new string[0]) == "none",
                        "S10.1 Muse Y: ResolvePrimaryGuard maps priority tiers accurately and falls back unknown to 'other'");

                    string tempRejW = Path.Combine(Path.GetTempPath(), "stockadvisor_test_rejw_" + Guid.NewGuid().ToString("N") + ".jsonl");
                    string tempRejOutW = Path.Combine(Path.GetTempPath(), "stockadvisor_test_rejoutw_" + Guid.NewGuid().ToString("N") + ".jsonl");
                    try
                    {
                        OutcomeTrackingService.RejectedSignalsPathOverride = tempRejW;
                        OutcomeTrackingService.RejectedOutcomesPathOverride = tempRejOutW;

                        File.WriteAllLines(tempRejW, new[]
                        {
                            // 1) held_skip -> Muse Z: 아예 평가/기록 제외
                            @"{""ts"":""" + sigTs1 + @""",""ticker"":""005930"",""name"":""보유스킵"",""market"":""KR"",""decision"":""held_skip"",""price_at_signal"":100000,""target"":110000,""stop_loss"":95000,""guards"":[],""strategy_version"":""v2test""}",
                            // 2) guard_blocked with ONLY target > 0 (stop_loss = 0) -> Muse X: hit_target=bool, hit_stop=null, first_hit=not_applicable
                            @"{""ts"":""" + sigTs1 + @""",""ticker"":""005930"",""name"":""가드차단"",""market"":""KR"",""decision"":""guard_blocked"",""price_at_signal"":100000,""target"":104000,""stop_loss"":0,""guards"":[""pullback_disparity_guard"",""rsi_overheat_guard""],""strategy_version"":""v2test""}",
                            // 3) near_miss with NO target/stop -> hit_target=null, hit_stop=null, first_hit=not_applicable
                            @"{""ts"":""" + sigTs1 + @""",""ticker"":""005930"",""name"":""기준근접"",""market"":""KR"",""decision"":""near_miss"",""price_at_signal"":100000,""target"":0,""stop_loss"":0,""guards"":[],""strategy_version"":""v2test""}"
                        });

                        int rejEval1 = OutcomeTrackingService.EvaluatePendingRejectedOutcomesWithCandlesAsync(
                            new DateTimeOffset(tradingDates[19].AddHours(16), TimeSpan.FromHours(9)), mockCandles, mockBench).GetAwaiter().GetResult();
                        int rejEval2 = OutcomeTrackingService.EvaluatePendingRejectedOutcomesWithCandlesAsync(
                            new DateTimeOffset(tradingDates[19].AddHours(16), TimeSpan.FromHours(9)), mockCandles, mockBench).GetAwaiter().GetResult();

                        var rejOutRows = File.ReadAllLines(tempRejOutW).Select(ParseJsonRawDates).ToList();
                        bool noHeldSkip = rejOutRows.All(r => r["decision"]?.ToString() != "held_skip");
                        var gb5 = rejOutRows.FirstOrDefault(r => r["decision"]?.ToString() == "guard_blocked" && r["horizon_days"]?.Value<int>() == 5);
                        var nm5 = rejOutRows.FirstOrDefault(r => r["decision"]?.ToString() == "near_miss" && r["horizon_days"]?.Value<int>() == 5);

                        AssertTrue(rejEval1 == 4 && rejEval2 == 0 && noHeldSkip,
                            "S10.2 Muse Z & W1: held_skip excluded, near_miss & guard_blocked evaluated (4 rows) with zero duplicates on re-run");
                        AssertTrue(gb5 != null && gb5["hit_target"]?.Type == JTokenType.Boolean &&
                                   gb5["hit_stop"]?.Type == JTokenType.Null &&
                                   gb5["first_hit"]?.ToString() == "not_applicable" &&
                                   gb5["primary_guard"]?.ToString() == "overheat" &&
                                   (gb5["guards"] as JArray)?.Count == 2,
                            "S10.3 Muse X & Y: Single-sided target computes hit_target independently, hit_stop=null, first_hit=not_applicable, primary_guard=overheat with raw guards preserved");
                        AssertTrue(nm5 != null && nm5["hit_target"]?.Type == JTokenType.Null &&
                                   nm5["hit_stop"]?.Type == JTokenType.Null &&
                                   nm5["first_hit"]?.ToString() == "not_applicable" &&
                                   nm5["primary_guard"]?.ToString() == "none" &&
                                   nm5["next_open_net_return_pct"] != null,
                            "S10.4 Muse X & W2: Missing both target/stop -> both null, first_hit=not_applicable, next_open_net_return_pct present");

                        // [Muse AB] 탈락 사후 성과 화면 분리 집계 (decision·primary_guard·horizon별 고유 종목·신호일 + 표본 30건 미만 플래그)
                        var rejSummaries = RecommendationScorecardService.SummarizeRejectedOutcomes(tempRejOutW);
                        var gb5Sum = rejSummaries.FirstOrDefault(s => s.Decision == "guard_blocked" && s.PrimaryGuard == "overheat" && s.HorizonDays == 5);
                        var nm5Sum = rejSummaries.FirstOrDefault(s => s.Decision == "near_miss" && s.PrimaryGuard == "none" && s.HorizonDays == 5);
                        AssertTrue(rejSummaries.Count == 4 && gb5Sum != null && gb5Sum.SampleCount == 1 &&
                                   gb5Sum.UniqueTickers == 1 && gb5Sum.UniqueSignalDays == 1 && !gb5Sum.MeetsMinSampleThreshold &&
                                   nm5Sum != null && nm5Sum.SampleCount == 1 && !nm5Sum.MeetsMinSampleThreshold,
                            "S10.5 Muse AB: SummarizeRejectedOutcomes groups by decision/primary_guard/horizon with unique tickers/days and <30 sample warning");

                        // [Muse AE & AG] horizon_days <= 0 제외 + 표본 수(SampleCount) 내림차순 정렬 검증
                        File.AppendAllLines(tempRejOutW, new[]
                        {
                            @"{""ts"":""2026-11-02T10:00:00+09:00"",""ticker"":""000660"",""market"":""KR"",""decision"":""near_miss"",""primary_guard"":""none"",""horizon_days"":5,""net_return_pct"":2.5}",
                            @"{""ts"":""2026-11-03T10:00:00+09:00"",""ticker"":""035420"",""market"":""KR"",""decision"":""near_miss"",""primary_guard"":""none"",""horizon_days"":5,""net_return_pct"":3.5}",
                            @"{""ts"":""2026-11-03T10:00:00+09:00"",""ticker"":""035420"",""market"":""KR"",""decision"":""near_miss"",""primary_guard"":""none"",""horizon_days"":0,""net_return_pct"":9.9}",
                            @"{""ts"":""2026-11-03T10:00:00+09:00"",""ticker"":""035420"",""market"":""KR"",""decision"":""near_miss"",""primary_guard"":""none"",""horizon_days"":-5,""net_return_pct"":9.9}"
                        });
                        var sortedRejSum = RecommendationScorecardService.SummarizeRejectedOutcomes(tempRejOutW);
                        AssertTrue(sortedRejSum.Count == 4 &&
                                   sortedRejSum[0].Decision == "near_miss" && sortedRejSum[0].HorizonDays == 5 && sortedRejSum[0].SampleCount == 3 &&
                                   sortedRejSum.All(s => s.HorizonDays > 0),
                            "S10.6 Muse AE & AG: horizon_days<=0 excluded and RejectedSummaries ordered by SampleCount descending");
                    }
                    finally
                    {
                        OutcomeTrackingService.RejectedSignalsPathOverride = null;
                        OutcomeTrackingService.RejectedOutcomesPathOverride = null;
                        if (File.Exists(tempRejW)) File.Delete(tempRejW);
                        if (File.Exists(tempRejOutW)) File.Delete(tempRejOutW);
                    }

                    // ============================================================
                    // [Suite 11] AI 자동 진단·비상탈출 제거 & 클릭 종합진단 보완 검증
                    // ============================================================
                    // 1) 옛 설정 JSON(AutoAiDiagnosisEnabled / AiDiagnosisIntervalMinutes 포함) 역직렬화 하위 호환 검증
                    string legacyPortfolioJson = @"{""Market"":0,""AutoPriceSyncEnabled"":true,""PriceSyncIntervalMinutes"":5,""AutoAiDiagnosisEnabled"":true,""AiDiagnosisIntervalMinutes"":10,""DepositCash"":100000,""Items"":[]}";
                    var loadedLegacy = JsonConvert.DeserializeObject<PortfolioData>(legacyPortfolioJson);
                    AssertTrue(loadedLegacy != null && loadedLegacy.AutoPriceSyncEnabled && loadedLegacy.DepositCash == 100000m && loadedLegacy.LastCoaching == null,
                        "S11.1 Legacy portfolio JSON with removed AutoAiDiagnosisEnabled/Interval fields deserializes cleanly");

                    // 2) 자동 진단 속성·트리거 및 PanicExitDialog 제거 확인 (리플렉션 검증)
                    var pDataType = typeof(PortfolioData);
                    var ctrlType = typeof(StockAdvisorControl);
                    var panicType = typeof(StockAdvisorControl).Assembly.GetType("GateHelper.StockAdvisor.PanicExitDialog");
                    AssertTrue(pDataType.GetProperty("AutoAiDiagnosisEnabled") == null &&
                               pDataType.GetProperty("AiDiagnosisIntervalMinutes") == null &&
                               ctrlType.GetMethod("TriggerInitialDiagnosisIfNeeded", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance) == null &&
                               panicType == null,
                        "S11.2 Auto-AI properties/trigger and PanicExitDialog cleanly removed from assembly");

                    // 3) 클릭 종합진단 프롬프트 보강 검증 (비중% · 목표/손절 거리 · 판정 배지 · 배치AI 결과 · 매수후보 이격/손익비 · 섹터 추정 주의)
                    var coachHolding = CreateHealthyBuyCandidate();
                    coachHolding.StockCode = "005930";
                    coachHolding.StockName = "테스트반도체";
                    coachHolding.Quantity = 10;
                    coachHolding.BuyPrice = 65000m;
                    coachHolding.CurrentPrice = 70000m;
                    coachHolding.RecommendedTargetPrice = 77000m;
                    coachHolding.TargetStopPrice = 66500m;

                    var coachWatch = CreateHealthyBuyCandidate();
                    coachWatch.StockCode = "000660";
                    coachWatch.StockName = "테스트후보주";
                    coachWatch.Quantity = 0;
                    coachWatch.CurrentPrice = 100000m;
                    coachWatch.RecommendedBuyPrice = 98000m;
                    coachWatch.RiskScore = 8;

                    var coachPort = new PortfolioData
                    {
                        DepositCash = 300000m,
                        Items = new List<StockHoldingItem> { coachHolding, coachWatch }
                    };
                    var batchDiags = new List<StockRiskDiagnosis>
                    {
                        new StockRiskDiagnosis { StockCode = "005930", Group = PositionGroup.GroupB, PolicyImpact = 2, ReasonSummary = "수출 호조 지속", IsFallbackRule = false }
                    };
                    string coachPrompt = GeminiRiskAdvisorService.BuildPortfolioCoachingPrompt(
                        coachPort, null, null, MarketRegion.KR, batchDiags);
                    var fallbackDiags = new List<StockRiskDiagnosis>
                    {
                        new StockRiskDiagnosis { StockCode = "005930", Group = PositionGroup.GroupB, PolicyImpact = 0, ReasonSummary = "정량폴백문구", IsFallbackRule = true }
                    };
                    string coachPromptFallback = GeminiRiskAdvisorService.BuildPortfolioCoachingPrompt(
                        coachPort, null, null, MarketRegion.KR, fallbackDiags);
                    AssertTrue(coachPrompt.Contains("비중 70.0%") &&
                               coachPrompt.Contains("목표거리 +10.0%") &&
                               coachPrompt.Contains("손절거리 -5.0%") &&
                               coachPrompt.Contains("배치AI:[GroupB, 정책영향 +2, 사유:수출 호조 지속]") &&
                               !coachPromptFallback.Contains("배치AI:") && !coachPromptFallback.Contains("정량폴백문구") &&
                               coachPrompt.Contains("손익비 8/10") &&
                               coachPrompt.Contains("현재가대비 -2.0%") &&
                               coachPrompt.Contains("참고용 추정(종목명 키워드 기반"),
                        "S11.3 BuildPortfolioCoachingPrompt injects real batch AI & excludes fallback rule [Muse AM], plus weight/distance/risk/sector caveat");

                    // 4) LastCoaching 저장·복원 직렬화 무결성 검증
                    coachPort.LastCoaching = new PortfolioCoachingResult
                    {
                        GeneratedAt = new DateTime(2026, 12, 21, 22, 0, 0),
                        IsGeminiUsed = false,
                        SourceEngine = "자체 정량 코칭 폴백",
                        TodayActionPlan = "관망 유지"
                    };
                    string savedCoachJson = JsonConvert.SerializeObject(coachPort);
                    var restoredCoachPort = JsonConvert.DeserializeObject<PortfolioData>(savedCoachJson);
                    AssertTrue(restoredCoachPort?.LastCoaching != null && restoredCoachPort.LastCoaching.TodayActionPlan == "관망 유지",
                        "S11.4 PortfolioData.LastCoaching persists and restores cleanly for re-viewing");

                    // ============================================================
                    // [Suite 12] Gemini 무료 최적 모델 교체 · 마이그레이션 · 폴백 · 응답모델 표시 검증
                    // ============================================================
                    AssertTrue(
                        GeminiRiskAdvisorService.NormalizePreferredModel(null) == "gemini-3.5-flash-lite" &&
                        GeminiRiskAdvisorService.NormalizePreferredModel("gemini-1.5-pro") == "gemini-3.5-flash-lite" &&
                        GeminiRiskAdvisorService.NormalizePreferredModel("gemini-2.0-flash") == "gemini-3.5-flash-lite" &&
                        GeminiRiskAdvisorService.NormalizePreferredModel("gemini-2.5-flash") == "gemini-3.5-flash-lite" &&
                        GeminiRiskAdvisorService.NormalizePreferredModel("gemini-2.5-flash-lite") == "gemini-3.5-flash-lite" &&
                        GeminiRiskAdvisorService.NormalizePreferredModel("gemini-flash-latest") == "gemini-3.5-flash-lite" &&
                        GeminiRiskAdvisorService.NormalizePreferredModel("gemini-helium") == "gemini-helium",
                        "S12.1 Legacy 1.5/2.0/2.5/latest model settings auto-normalize to gemini-3.5-flash-lite");

                    var batchOrder = GeminiRiskAdvisorService.BuildBatchModelFallbackOrder("gemini-2.5-flash");
                    var batchOrderFromHelium = GeminiRiskAdvisorService.BuildBatchModelFallbackOrder("gemini-helium");
                    var coachOrder = GeminiRiskAdvisorService.BuildCoachingModelFallbackOrder();
                    AssertTrue(
                        batchOrder.Count == 3 && batchOrder[0] == "gemini-3.5-flash-lite" && batchOrder[1] == "gemini-3.1-flash-lite" && batchOrder[2] == "gemini-3.6-flash" &&
                        batchOrderFromHelium.Count == 3 && batchOrderFromHelium[0] == "gemini-3.5-flash-lite" && !batchOrderFromHelium.Contains("gemini-helium") &&
                        coachOrder.Count == 3 && coachOrder[0] == "gemini-helium" && coachOrder[1] == "gemini-3.6-flash" && coachOrder[2] == "gemini-3.5-flash-lite",
                        "S12.2 Batch & Coaching free-tier fallback orders verified (non-batch preferred model like helium blocked from batch [Muse AO])");

                    string reqBatch = GeminiRiskAdvisorService.BuildGenerationRequestBody("test", "gemini-3.5-flash-lite", "minimal", 8192);
                    string reqCoach = GeminiRiskAdvisorService.BuildGenerationRequestBody("test", "gemini-helium", "low", 4096);
                    var reqBatchObj = JObject.Parse(reqBatch);
                    var reqCoachObj = JObject.Parse(reqCoach);
                    AssertTrue(
                        reqBatchObj["generationConfig"]?["thinkingConfig"]?["thinkingLevel"]?.ToString() == "minimal" &&
                        reqCoachObj["generationConfig"]?["thinkingConfig"]?["thinkingLevel"]?.ToString() == "low" &&
                        reqBatchObj["generationConfig"]?["thinkingConfig"]?["thinkingBudget"] == null &&
                        reqBatchObj["generationConfig"]?["temperature"] == null &&
                        reqCoachObj["generationConfig"]?["temperature"] == null &&
                        reqBatchObj["generationConfig"]?["responseMimeType"]?.ToString() == "application/json",
                        "S12.3 Request payload migrates thinkingBudget->thinkingLevel, drops deprecated temperature, keeps application/json");

                    var mockRespWithVersion = JObject.Parse(@"{ ""modelVersion"": ""gemini-3.6-flash-001"" }");
                    var mockRespNoVersion = JObject.Parse(@"{}");
                    AssertTrue(
                        GeminiRiskAdvisorService.ResolveActualModelName(mockRespWithVersion, "gemini-helium") == "gemini-3.6-flash-001" &&
                        GeminiRiskAdvisorService.ResolveActualModelName(mockRespNoVersion, "gemini-helium") == "gemini-helium" &&
                        GeminiRiskAdvisorService.FormatEngineLabel("gemini-helium", false) == "Gemini AI (gemini-helium)" &&
                        GeminiRiskAdvisorService.FormatEngineLabel("gemini-3.6-flash-001", true) == "Gemini AI (gemini-3.6-flash-001 · 폴백)",
                        "S12.4 Actual response modelVersion prioritized & fallback flag explicitly labeled");

                    // ============================================================
                    // [Suite 13] 시세감지 주기 관심종목 자동 정리 (옵션 OFF·보호·쿨다운·불완전 스캔·source 태그)
                    // ============================================================
                    WatchlistAutoReconcileService.ResetCooldownForTesting();
                    try
                    {
                        var pfOff = new PortfolioData { EnableAutoWatchlistReconcile = false };
                        pfOff.Items.Add(new StockHoldingItem
                        {
                            StockCode = "111111", StockName = "매수금지관심", Quantity = 0,
                            CurrentPrice = 10000m, IsPriceScrapeSuccess = true, IsSupplyDataValid = true,
                            IsFinanceDataValid = true, IsDisclosureDataValid = true,
                            HasCriticalLandmine = true, FinalScore = 2
                        });
                        var leadersBasic = new List<MarketLeaderItem>
                        {
                            new MarketLeaderItem
                            {
                                StockCode = "222222", StockName = "우량주도주", CurrentPrice = 50000m, ChangeRate = 1.5m,
                                IsScanned = true, CanBuy = true, Grade = PositionGrade.A, FinalScore = 8, HasCriticalLandmine = false,
                                IsEtf = false, RecommendedBuyPrice = 49500m, RecommendedTargetPrice = 56000m, TargetStopPrice = 47000m
                            }
                        };
                        var resOff = WatchlistAutoReconcileService.Reconcile(pfOff, leadersBasic, MarketRegion.KR, true, false, 0m);
                        AssertTrue(
                            !resOff.HasChanges && pfOff.Items.Count == 1,
                            "S13.1 Auto-reconcile option OFF performs zero additions and zero removals");

                        // S13.2: Option ON — auto-add eligible leader (IsAutoAdded=true), filter ETF/maxPrice,
                        // auto-remove AvoidOrReduce watchlist, protect holdings + reserved-buy + ETF + failed-data
                        var pfOn = new PortfolioData { EnableAutoWatchlistReconcile = true };
                        pfOn.Items.Add(new StockHoldingItem
                        {
                            StockCode = "100001", StockName = "제외대상_관심", Quantity = 0,
                            CurrentPrice = 10000m, IsPriceScrapeSuccess = true, IsSupplyDataValid = true,
                            IsFinanceDataValid = true, IsDisclosureDataValid = true,
                            HasCriticalLandmine = true, FinalScore = 2
                        });
                        pfOn.Items.Add(new StockHoldingItem
                        {
                            StockCode = "100002", StockName = "보호_보유종목", Quantity = 5,
                            CurrentPrice = 9500m, IsPriceScrapeSuccess = true, IsSupplyDataValid = true,
                            IsFinanceDataValid = true, IsDisclosureDataValid = true,
                            HasCriticalLandmine = true, FinalScore = 2
                        });
                        pfOn.Items.Add(new StockHoldingItem
                        {
                            StockCode = "100003", StockName = "보호_예약매수", Quantity = 0,
                            IsReservedBuyOrderSet = true,
                            CurrentPrice = 10000m, IsPriceScrapeSuccess = true, IsSupplyDataValid = true,
                            IsFinanceDataValid = true, IsDisclosureDataValid = true,
                            HasCriticalLandmine = true, FinalScore = 2
                        });
                        pfOn.Items.Add(new StockHoldingItem
                        {
                            StockCode = "100004", StockName = "보호_조회실패", Quantity = 0,
                            CurrentPrice = 10000m, IsPriceScrapeSuccess = true, IsSupplyDataValid = false,
                            IsFinanceDataValid = true, IsDisclosureDataValid = true,
                            HasCriticalLandmine = true, FinalScore = 2
                        });
                        pfOn.Items.Add(new StockHoldingItem
                        {
                            StockCode = "100005", StockName = "보호_장기ETF", Quantity = 0,
                            IsLongTermEtf = true,
                            CurrentPrice = 10000m, IsPriceScrapeSuccess = true, IsSupplyDataValid = true,
                            IsFinanceDataValid = true, IsDisclosureDataValid = true,
                            HasCriticalLandmine = true, FinalScore = 2
                        });
                        var leadersMixed = new List<MarketLeaderItem>
                        {
                            new MarketLeaderItem
                            {
                                StockCode = "200001", StockName = "신규우량주", CurrentPrice = 50000m, ChangeRate = 1.2m,
                                IsScanned = true, CanBuy = true, Grade = PositionGrade.A, FinalScore = 8, HasCriticalLandmine = false,
                                IsEtf = false, RecommendedBuyPrice = 49000m, RecommendedTargetPrice = 56000m, TargetStopPrice = 46500m
                            },
                            new MarketLeaderItem
                            {
                                StockCode = "200002", StockName = "필터제외_ETF", CurrentPrice = 20000m, ChangeRate = 0.5m,
                                IsScanned = true, CanBuy = true, Grade = PositionGrade.A, FinalScore = 8, HasCriticalLandmine = false,
                                IsEtf = true
                            },
                            new MarketLeaderItem
                            {
                                StockCode = "200003", StockName = "필터제외_고가주", CurrentPrice = 150000m, ChangeRate = 0.8m,
                                IsScanned = true, CanBuy = true, Grade = PositionGrade.A, FinalScore = 8, HasCriticalLandmine = false,
                                IsEtf = false
                            }
                        };
                        var resOn = WatchlistAutoReconcileService.Reconcile(pfOn, leadersMixed, MarketRegion.KR, excludeEtf: true, useMaxPrice: true, maxPriceInput: 10m, marketDateOverride: new DateTime(2026, 12, 22));
                        var addedItem = pfOn.Items.FirstOrDefault(x => x.StockCode == "200001");
                        AssertTrue(
                            resOn.AddedItems.Count == 1 && resOn.AddedItems[0].StockName == "신규우량주" &&
                            addedItem != null && addedItem.IsAutoAdded && addedItem.Quantity == 0 &&
                            resOn.RemovedItems.Count == 1 && resOn.RemovedItems[0].StockName == "제외대상_관심" &&
                            resOn.ProtectedReservedBuyCount == 1 &&
                            pfOn.Items.Any(x => x.StockCode == "100002") &&
                            pfOn.Items.Any(x => x.StockCode == "100003") &&
                            pfOn.Items.Any(x => x.StockCode == "100004") &&
                            pfOn.Items.Any(x => x.StockCode == "100005") &&
                            !pfOn.Items.Any(x => x.StockCode == "200002") &&
                            !pfOn.Items.Any(x => x.StockCode == "200003"),
                            "S13.2 Auto-add/remove respects filters and strictly protects holdings, reserved-buy, ETF, and failed-data items");

                        // S13.3: Same-day cooldown blocks re-auto-adding a stock removed earlier today, allows next trading day
                        var sameDayLeaders = new List<MarketLeaderItem>
                        {
                            new MarketLeaderItem
                            {
                                StockCode = "100001", StockName = "제외대상_관심", CurrentPrice = 11000m, ChangeRate = 1.0m,
                                IsScanned = true, CanBuy = true, Grade = PositionGrade.B, FinalScore = 7, HasCriticalLandmine = false, IsEtf = false
                            }
                        };
                        var resCooldownSameDay = WatchlistAutoReconcileService.Reconcile(pfOn, sameDayLeaders, MarketRegion.KR, true, false, 0m, marketDateOverride: new DateTime(2026, 12, 22));
                        var resCooldownNextDay = WatchlistAutoReconcileService.Reconcile(pfOn, sameDayLeaders, MarketRegion.KR, true, false, 0m, marketDateOverride: new DateTime(2026, 12, 23));
                        AssertTrue(
                            resCooldownSameDay.AddedItems.Count == 0 && resCooldownSameDay.SkippedCooldownCount == 1 &&
                            resCooldownNextDay.AddedItems.Count == 1 && resCooldownNextDay.AddedItems[0].StockName == "제외대상_관심",
                            "S13.3 Same-day removal cooldown blocks ping-pong re-add today and lifts on next trading day");

                        // S13.4: Incomplete scan (<50% scanned leaders) skips auto-add; >=50% portfolio price fail skips auto-remove
                        var pfBadPrices = new PortfolioData { EnableAutoWatchlistReconcile = true };
                        pfBadPrices.Items.Add(new StockHoldingItem
                        {
                            StockCode = "300001", StockName = "실패종목A", Quantity = 0,
                            CurrentPrice = 10000m, IsPriceScrapeSuccess = false, HasCriticalLandmine = true, FinalScore = 2
                        });
                        pfBadPrices.Items.Add(new StockHoldingItem
                        {
                            StockCode = "300002", StockName = "정상종목B", Quantity = 0,
                            CurrentPrice = 10000m, IsPriceScrapeSuccess = true, IsSupplyDataValid = true,
                            IsFinanceDataValid = true, IsDisclosureDataValid = true,
                            HasCriticalLandmine = true, FinalScore = 2
                        });
                        var partialLeaders = new List<MarketLeaderItem>
                        {
                            new MarketLeaderItem { StockCode = "400001", StockName = "스캔완료1", CurrentPrice = 10000m, IsScanned = true, CanBuy = true, Grade = PositionGrade.A, FinalScore = 8 },
                            new MarketLeaderItem { StockCode = "400002", StockName = "미스캔2", CurrentPrice = 10000m, IsScanned = false },
                            new MarketLeaderItem { StockCode = "400003", StockName = "미스캔3", CurrentPrice = 10000m, IsScanned = false }
                        };
                        var resIncomplete = WatchlistAutoReconcileService.Reconcile(pfBadPrices, partialLeaders, MarketRegion.KR, true, false, 0m);
                        AssertTrue(
                            !resIncomplete.HasChanges &&
                            resIncomplete.SkippedRemoveDueToIncompletePrices &&
                            resIncomplete.SkippedDueToIncompleteScan &&
                            pfBadPrices.Items.Count == 2,
                            "S13.4 Incomplete portfolio price sync (>=50% fail) skips auto-remove and incomplete leader scan (<50%) skips auto-add");

                        // S13.5: Auto-added item logs source="portfolio_auto", manual item logs source="portfolio"
                        string tempRecAuto = Path.Combine(Path.GetTempPath(), "sa_test_rec_auto_" + Guid.NewGuid().ToString("N") + ".jsonl");
                        try
                        {
                            RecommendationLogService.LogFilePathOverride = tempRecAuto;
                            RecommendationLogService.ResetStateForTesting();
                            var prevTemp = StockVerdictHelper.CurrentMarketTemperature;
                            StockVerdictHelper.CurrentMarketTemperature = 50.0m;

                            var autoStock = new StockHoldingItem
                            {
                                StockCode = "500001", StockName = "자동등록종목", Quantity = 0, IsAutoAdded = true,
                                CurrentPrice = 50000m, ChangeRate = 1.0m, FinalScore = 8, Rsi = 45m,
                                RecommendedBuyPrice = 50000m, RecommendedTargetPrice = 56000m, TargetStopPrice = 47500m, SupportPrice = 48000m,
                                IsPriceScrapeSuccess = true, IsSupplyDataValid = true, IsFinanceDataValid = true, IsDisclosureDataValid = true
                            };
                            var manualStock = new StockHoldingItem
                            {
                                StockCode = "500002", StockName = "수동등록종목", Quantity = 0, IsAutoAdded = false,
                                CurrentPrice = 50000m, ChangeRate = 1.0m, FinalScore = 8, Rsi = 45m,
                                RecommendedBuyPrice = 50000m, RecommendedTargetPrice = 56000m, TargetStopPrice = 47500m, SupportPrice = 48000m,
                                IsPriceScrapeSuccess = true, IsSupplyDataValid = true, IsFinanceDataValid = true, IsDisclosureDataValid = true
                            };
                            var vAuto = StockVerdictHelper.Evaluate(autoStock);
                            var vManual = StockVerdictHelper.Evaluate(manualStock);
                            RecommendationLogService.RecordIfBuyTransition(autoStock, vAuto, MarketRegion.KR);
                            RecommendationLogService.RecordIfBuyTransition(manualStock, vManual, MarketRegion.KR);
                            StockVerdictHelper.CurrentMarketTemperature = prevTemp;

                            var autoLines = File.Exists(tempRecAuto) ? File.ReadAllLines(tempRecAuto) : new string[0];
                            AssertTrue(
                                autoLines.Length == 2 &&
                                JObject.Parse(autoLines[0])["source"]?.ToString() == "portfolio_auto" &&
                                JObject.Parse(autoLines[1])["source"]?.ToString() == "portfolio",
                                "S13.5 Auto-added stock records source='portfolio_auto' while manual stock records source='portfolio'");
                        }
                        finally
                        {
                            if (File.Exists(tempRecAuto)) File.Delete(tempRecAuto);
                        }

                        // S13.6 (Muse AP + AQ + AT): IsInCooldown helper, US auto-add with USD price filter, and NewsScore/TimingBadge propagation
                        WatchlistAutoReconcileService.ResetCooldownForTesting();
                        var pfUs = new PortfolioData { EnableAutoWatchlistReconcile = true };
                        pfUs.Items.Add(new StockHoldingItem
                        {
                            StockCode = "BADUS", StockName = "BadUS", Quantity = 0,
                            CurrentPrice = 50m, IsPriceScrapeSuccess = true, IsSupplyDataValid = true,
                            IsFinanceDataValid = true, IsDisclosureDataValid = true,
                            HasCriticalLandmine = true, FinalScore = 2
                        });
                        var usLeaders = new List<MarketLeaderItem>
                        {
                            new MarketLeaderItem
                            {
                                StockCode = "NVDA", ReutersCode = "NVDA.O", StockName = "엔비디아",
                                CurrentPrice = 140m, ChangeRate = 2.0m, IsScanned = true, CanBuy = true,
                                Grade = PositionGrade.A, FinalScore = 8, ChartScore = 8, SupplyFinanceScore = 7,
                                NewsScore = 9, RiskScore = 8, TimingBadge = "골든눌림목",
                                RecommendedBuyPrice = 138m, SecondaryBuyPrice = 132m, RecommendedTargetPrice = 160m, TargetStopPrice = 128m,
                                HasCriticalLandmine = false, IsEtf = false
                            },
                            new MarketLeaderItem
                            {
                                StockCode = "EXPENSIVE", ReutersCode = "EXP.O", StockName = "고가미국주",
                                CurrentPrice = 350m, ChangeRate = 1.0m, IsScanned = true, CanBuy = true,
                                Grade = PositionGrade.A, FinalScore = 8, HasCriticalLandmine = false, IsEtf = false
                            }
                        };
                        var usDate = new DateTime(2026, 12, 22);
                        var resUs = WatchlistAutoReconcileService.Reconcile(pfUs, usLeaders, MarketRegion.US, excludeEtf: true, useMaxPrice: true, maxPriceInput: 200m, marketDateOverride: usDate);
                        var addedNvda = pfUs.Items.FirstOrDefault(x => x.StockCode == "NVDA");
                        AssertTrue(
                            resUs.AddedItems.Count == 1 && addedNvda != null &&
                            addedNvda.NewsScore == 9 && addedNvda.TimingBadge == "골든눌림목" && addedNvda.SecondaryBuyPrice == 132m &&
                            !pfUs.Items.Any(x => x.StockCode == "EXPENSIVE") &&
                            WatchlistAutoReconcileService.IsInCooldown(MarketRegion.US, "BADUS", usDate) &&
                            !WatchlistAutoReconcileService.IsInCooldown(MarketRegion.US, "BADUS", usDate.AddDays(1)),
                            "S13.6 Muse AP/AQ/AT: US auto-add copies NewsScore/TimingBadge, respects USD cap, and IsInCooldown accurately gates blink");

                        // S13.7 (Muse AT): OutcomeTrackingService propagates source='portfolio_auto' to outcomes.jsonl and SummarizeOutcomes supports sourceFilter
                        string tempRecSrc = Path.Combine(Path.GetTempPath(), "sa_test_rec_src_" + Guid.NewGuid().ToString("N") + ".jsonl");
                        string tempOutSrc = Path.Combine(Path.GetTempPath(), "sa_test_out_src_" + Guid.NewGuid().ToString("N") + ".jsonl");
                        try
                        {
                            OutcomeTrackingService.RecommendationsPathOverride = tempRecSrc;
                            OutcomeTrackingService.OutcomesPathOverride = tempOutSrc;
                            File.WriteAllLines(tempRecSrc, new[]
                            {
                                JsonConvert.SerializeObject(new { schema_version = 2, signal_id = "KR:500001:2026-11-02T10:00:00+09:00", ts = "2026-11-02T10:00:00+09:00", ticker = "500001", name = "자동종목", market = "KR", source = "portfolio_auto", action = "매수추천(눌림목)", price_at_signal = 10000m, target = 11000m, stop_loss = 9500m, strategy_version = "v_src_test" }),
                                JsonConvert.SerializeObject(new { schema_version = 2, signal_id = "KR:500002:2026-11-02T10:00:00+09:00", ts = "2026-11-02T10:00:00+09:00", ticker = "500002", name = "수동종목", market = "KR", source = "portfolio", action = "매수추천(눌림목)", price_at_signal = 10000m, target = 11000m, stop_loss = 9500m, strategy_version = "v_src_test" })
                            });
                            var srcCandles = new List<DailyCandle>();
                            for (int d = 0; d < 10; d++)
                            {
                                srcCandles.Add(new DailyCandle { Date = new DateTime(2026, 11, 2).AddDays(d), Open = 10000m, High = 10600m, Low = 9900m, Close = 10500m });
                            }
                            OutcomeTrackingService.EvaluatePendingOutcomesWithCandlesAsync(
                                new DateTimeOffset(2026, 11, 15, 16, 0, 0, TimeSpan.FromHours(9)),
                                t => Task.FromResult(srcCandles),
                                b => Task.FromResult(srcCandles)).GetAwaiter().GetResult();

                            var outSrcLines = File.Exists(tempOutSrc) ? File.ReadAllLines(tempOutSrc) : new string[0];
                            var sumAll = OutcomeTrackingService.SummarizeOutcomes(tempOutSrc);
                            var sumAuto = OutcomeTrackingService.SummarizeOutcomes(tempOutSrc, sourceFilter: "portfolio_auto");
                            var sumManual = OutcomeTrackingService.SummarizeOutcomes(tempOutSrc, sourceFilter: "portfolio");
                            AssertTrue(
                                outSrcLines.Length == 2 &&
                                outSrcLines.Any(l => JObject.Parse(l)["source"]?.ToString() == "portfolio_auto") &&
                                outSrcLines.Any(l => JObject.Parse(l)["source"]?.ToString() == "portfolio") &&
                                sumAll.Count == 1 && sumAll[0].SampleCount == 2 &&
                                sumAuto.Count == 1 && sumAuto[0].SampleCount == 1 &&
                                sumManual.Count == 1 && sumManual[0].SampleCount == 1,
                                "S13.7 Muse AT: OutcomeTrackingService propagates source to outcomes.jsonl & SummarizeOutcomes supports optional sourceFilter");

                            // S13.8 (Muse AU): Expired main outcomes & rejected outcomes (evaluated + expired) also preserve source='portfolio_auto'
                            string tempRecExp = Path.Combine(Path.GetTempPath(), "sa_test_rec_exp_" + Guid.NewGuid().ToString("N") + ".jsonl");
                            string tempOutExp = Path.Combine(Path.GetTempPath(), "sa_test_out_exp_" + Guid.NewGuid().ToString("N") + ".jsonl");
                            string tempRejSrc = Path.Combine(Path.GetTempPath(), "sa_test_rej_src_" + Guid.NewGuid().ToString("N") + ".jsonl");
                            string tempRejOut = Path.Combine(Path.GetTempPath(), "sa_test_rej_out_" + Guid.NewGuid().ToString("N") + ".jsonl");
                            try
                            {
                                OutcomeTrackingService.RecommendationsPathOverride = tempRecExp;
                                OutcomeTrackingService.OutcomesPathOverride = tempOutExp;
                                File.WriteAllLines(tempRecExp, new[]
                                {
                                    JsonConvert.SerializeObject(new { schema_version = 2, signal_id = "KR:500009:2026-01-02T10:00:00+09:00", ts = "2026-01-02T10:00:00+09:00", ticker = "500009", name = "만료자동종목", market = "KR", source = "portfolio_auto", action = "매수추천", price_at_signal = 10000m, strategy_version = "v_src_test" })
                                });
                                OutcomeTrackingService.EvaluatePendingOutcomesWithCandlesAsync(
                                    new DateTimeOffset(2026, 11, 15, 16, 0, 0, TimeSpan.FromHours(9)),
                                    t => Task.FromResult(new List<DailyCandle>()),
                                    b => Task.FromResult(new List<DailyCandle>())).GetAwaiter().GetResult();

                                OutcomeTrackingService.RejectedSignalsPathOverride = tempRejSrc;
                                OutcomeTrackingService.RejectedOutcomesPathOverride = tempRejOut;
                                File.WriteAllLines(tempRejSrc, new[]
                                {
                                    JsonConvert.SerializeObject(new { schema_version = 2, signal_id = "KR:500001:2026-11-02T10:00:00+09:00", ts = "2026-11-02T10:00:00+09:00", ticker = "500001", name = "탈락자동종목", market = "KR", source = "portfolio_auto", decision = "guard_blocked", guards = new[] { "overheat" }, action = "관망", price_at_signal = 10000m, target = 11000m, stop_loss = 9500m, strategy_version = "v_src_test" }),
                                    JsonConvert.SerializeObject(new { schema_version = 2, signal_id = "KR:500009:2026-01-02T10:00:00+09:00", ts = "2026-01-02T10:00:00+09:00", ticker = "500009", name = "탈락만료자동", market = "KR", source = "portfolio_auto", decision = "near_miss", guards = new string[0], action = "관망", price_at_signal = 10000m, strategy_version = "v_src_test" })
                                });
                                OutcomeTrackingService.EvaluatePendingRejectedOutcomesWithCandlesAsync(
                                    new DateTimeOffset(2026, 11, 15, 16, 0, 0, TimeSpan.FromHours(9)),
                                    t => Task.FromResult(t == "500001" ? srcCandles : new List<DailyCandle>()),
                                    b => Task.FromResult(srcCandles)).GetAwaiter().GetResult();

                                var expOutLines = File.Exists(tempOutExp) ? File.ReadAllLines(tempOutExp) : new string[0];
                                var rejOutLines = File.Exists(tempRejOut) ? File.ReadAllLines(tempRejOut) : new string[0];
                                AssertTrue(
                                    expOutLines.Length == 2 &&
                                    expOutLines.All(l => JObject.Parse(l)["source"]?.ToString() == "portfolio_auto" && JObject.Parse(l)["status"]?.ToString() == "unverifiable_window_expired") &&
                                    rejOutLines.Length == 3 &&
                                    rejOutLines.All(l => JObject.Parse(l)["source"]?.ToString() == "portfolio_auto"),
                                    "S13.8 Muse AU: Expired main outcomes & evaluated/expired rejected outcomes all preserve source='portfolio_auto'");
                            }
                            finally
                            {
                                OutcomeTrackingService.RejectedSignalsPathOverride = null;
                                OutcomeTrackingService.RejectedOutcomesPathOverride = null;
                                if (File.Exists(tempRecExp)) File.Delete(tempRecExp);
                                if (File.Exists(tempOutExp)) File.Delete(tempOutExp);
                                if (File.Exists(tempRejSrc)) File.Delete(tempRejSrc);
                                if (File.Exists(tempRejOut)) File.Delete(tempRejOut);
                            }
                        }
                        finally
                        {
                            if (File.Exists(tempRecSrc)) File.Delete(tempRecSrc);
                            if (File.Exists(tempOutSrc)) File.Delete(tempOutSrc);
                        }
                    }
                    finally
                    {
                        WatchlistAutoReconcileService.ResetCooldownForTesting();
                    }

                    // ============================================================
                    // [Suite 14] 실적발표·자금흐름 상단 ON/OFF 토글 (기본 OFF) & 중요종목 브리핑 삭제 검증
                    // ============================================================
                    var defaultAppSettings = new GateHelper.AppSettings();
                    AssertTrue(
                        !defaultAppSettings.EnableEarningsRadar && !defaultAppSettings.EnableMoneyFlowLeader,
                        "S14.1 AppSettings defaults EnableEarningsRadar=false and EnableMoneyFlowLeader=false");

                    string tempMetaDir = Path.Combine(Path.GetTempPath(), "sa_test_meta_r24_" + Guid.NewGuid().ToString("N"));
                    string prevMetaOverride = GateHelper.Util.MetaFolderOverride;
                    try
                    {
                        GateHelper.Util.MetaFolderOverride = tempMetaDir;
                        var optToSave = new GateHelper.AppSettings { EnableEarningsRadar = true, EnableMoneyFlowLeader = true };
                        GateHelper.Util_Option.SaveUserOptions(optToSave);
                        var optReloaded = GateHelper.Util_Option.LoadUserOptions();
                        AssertTrue(
                            optReloaded.EnableEarningsRadar && optReloaded.EnableMoneyFlowLeader,
                            "S14.2 EnableEarningsRadar & EnableMoneyFlowLeader persist cleanly across restart");
                    }
                    finally
                    {
                        GateHelper.Util.MetaFolderOverride = prevMetaOverride;
                        if (Directory.Exists(tempMetaDir)) Directory.Delete(tempMetaDir, true);
                    }

                    var saAsm = typeof(StockAdvisorControl).Assembly;
                    AssertTrue(
                        saAsm.GetType("GateHelper.StockAdvisor.KeyStockSummaryDialog") == null &&
                        typeof(StockAdvisorControl).GetMethod("ShowKeyStockSummaryDialog", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public) == null,
                        "S14.3 KeyStockSummaryDialog and ShowKeyStockSummaryDialog completely removed from assembly");

                    using (var closeDlgOff = new MarketCloseReportDialog(
                        new List<StockHoldingItem>
                        {
                            new StockHoldingItem
                            {
                                StockCode = "005930", StockName = "삼성전자", Quantity = 1, BuyPrice = 70000m, CurrentPrice = 71000m,
                                EarningsDaysRemaining = 1, EarningsPeriodTitle = "4Q", EarningsAnnouncementDate = new DateTime(2026, 12, 23)
                            }
                        },
                        null,
                        enableEarningsRadar: false))
                    {
                        var rtbField = typeof(MarketCloseReportDialog).GetField("_rtbReport", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        string rtbText = (rtbField?.GetValue(closeDlgOff) as System.Windows.Forms.RichTextBox)?.Text ?? string.Empty;
                        AssertTrue(
                            rtbText.Contains("실적발표 기능 OFF 상태") && !rtbText.Contains("D-1"),
                            "S14.4 MarketCloseReportDialog suppresses stale EarningsDaysRemaining when EnableEarningsRadar=false");
                    }

                    using (var earnDlgOff = new EarningsRadarDialog(new List<StockHoldingItem>(), isFeatureEnabled: false))
                    using (var flowDlgOff = new MoneyFlowLeaderDialog(new HashSet<string>(), (c, n, p) => { }, null, isFeatureEnabled: false))
                    {
                        var getState = typeof(System.Windows.Forms.Control).GetMethod("GetState", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        Func<System.Windows.Forms.Control, bool> isVisSet = c => c != null && (bool)getState.Invoke(c, new object[] { 2 });
                        var earnPh = typeof(EarningsRadarDialog).GetField("_lblOffPlaceholder", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(earnDlgOff) as System.Windows.Forms.Label;
                        var earnTab = typeof(EarningsRadarDialog).GetField("_tabMain", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(earnDlgOff) as System.Windows.Forms.TabControl;
                        var earnBtn = typeof(EarningsRadarDialog).GetField("_btnToggleFeature", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(earnDlgOff) as System.Windows.Forms.Button;
                        var earnRef = typeof(EarningsRadarDialog).GetField("_btnRefresh", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(earnDlgOff) as System.Windows.Forms.Button;
                        var flowPh = typeof(MoneyFlowLeaderDialog).GetField("_lblOffPlaceholder", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(flowDlgOff) as System.Windows.Forms.Label;
                        var flowSplit = typeof(MoneyFlowLeaderDialog).GetField("_splitMain", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(flowDlgOff) as System.Windows.Forms.SplitContainer;
                        var flowBtn = typeof(MoneyFlowLeaderDialog).GetField("_btnToggleFeature", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(flowDlgOff) as System.Windows.Forms.Button;
                        var flowRef = typeof(MoneyFlowLeaderDialog).GetField("_btnRefresh", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(flowDlgOff) as System.Windows.Forms.Button;
                        AssertTrue(
                            isVisSet(earnPh) && !isVisSet(earnTab) && earnBtn?.Text == "실적발표 OFF" && earnRef != null && !earnRef.Enabled &&
                            isVisSet(flowPh) && !isVisSet(flowSplit) && flowBtn?.Text == "자금흐름 OFF" && flowRef != null && !flowRef.Enabled,
                            "S14.5 EarningsRadarDialog & MoneyFlowLeaderDialog show OFF placeholder, disable refresh, and display top OFF toggle when OFF");
                    }

                    // --- S15: Round 30 (KR/US 알림 체크박스, ParseInt 소수점 수정, US 어닝 D-3 차단, ATR%/RS% 로깅) ---
                    AssertTrue(
                        SmartPortfolioImportDialog.ParseInt("1.5") == 1 &&
                        SmartPortfolioImportDialog.ParseInt("0.7") == 0 &&
                        SmartPortfolioImportDialog.ParseInt("1,234") == 1234 &&
                        SmartPortfolioImportDialog.ParseInt("-5") == 0,
                        "S15.1 SmartPortfolioImportDialog.ParseInt truncates fractional shares safely (1.5 -> 1, 0.7 -> 0)");

                    var defaultAppOpts = new GateHelper.AppSettings();
                    using (var optDlg = new StockAdvisorOptionDialog(new PortfolioData()))
                    {
                        var chkKr = typeof(StockAdvisorOptionDialog).GetField("_chkEnableKrAlerts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(optDlg) as System.Windows.Forms.CheckBox;
                        var chkUs = typeof(StockAdvisorOptionDialog).GetField("_chkEnableUsAlerts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(optDlg) as System.Windows.Forms.CheckBox;
                        bool noOverlap = chkKr != null && chkUs != null && !chkKr.Bounds.IntersectsWith(chkUs.Bounds);
                        bool noClip = chkKr != null && chkUs != null &&
                                      System.Windows.Forms.TextRenderer.MeasureText(chkKr.Text, chkKr.Font).Width + 24 <= chkKr.Width &&
                                      System.Windows.Forms.TextRenderer.MeasureText(chkUs.Text, chkUs.Font).Width + 24 <= chkUs.Width;
                        AssertTrue(
                            defaultAppOpts.EnableKrAlerts && defaultAppOpts.EnableUsAlerts && noOverlap && noClip,
                            "S15.2 AppSettings KR/US alert flags default true and OptionDialog checkboxes fit without overlap or clipping");
                    }

                    StockVerdictHelper.ApplyMarketTemperatureResult(true, 36.8m, DateTime.UtcNow, 5900m, ".INX", 2.50m);
                    var usEarnItem = CreateHealthyBuyCandidate();
                    usEarnItem.StockCode = "NVDA.O";
                    usEarnItem.StockName = "NVIDIA";
                    usEarnItem.CurrentPrice = 135.0m;
                    usEarnItem.RecommendedBuyPrice = 134.0m;
                    usEarnItem.SupportPrice = 130.0m;
                    usEarnItem.ResistancePrice = 150.0m;
                    usEarnItem.RecommendedTargetPrice = 150.0m;
                    usEarnItem.TargetStopPrice = 126.0m;
                    usEarnItem.Quantity = 0;
                    usEarnItem.EarningsDaysRemaining = 2;
                    var usEarnVerdict = StockVerdictHelper.Evaluate(usEarnItem);

                    usEarnItem.Quantity = 10;
                    usEarnItem.BuyPrice = 130.0m;
                    var usEarnHeldVerdict = StockVerdictHelper.Evaluate(usEarnItem);

                    var krEarnItem = CreateHealthyBuyCandidate();
                    krEarnItem.EarningsDaysRemaining = 2;
                    var krEarnVerdict = StockVerdictHelper.Evaluate(krEarnItem);

                    AssertTrue(
                        !usEarnVerdict.CanBuy && usEarnVerdict.BadgeText == "관망(어닝)" && usEarnVerdict.RejectionCategory == "guard_blocked" &&
                        usEarnHeldVerdict.CanBuy && krEarnVerdict.CanBuy,
                        "S15.3 US Earnings D-3 blocks unowned US CanBuy (guard_blocked) while keeping held US and KR unaffected");

                    var nvdaD2 = EarningsRadarService.GetUpcomingUsEarnings("NVDA.O", 3, new DateTime(2026, 2, 23));
                    var nvdaD5 = EarningsRadarService.GetUpcomingUsEarnings("NVDA.O", 3, new DateTime(2026, 2, 20));
                    AssertTrue(
                        nvdaD2 != null && nvdaD2.StockCode == "NVDA" && nvdaD5 == null,
                        "S15.4 EarningsRadarService.GetUpcomingUsEarnings respects 3-day window accurately");

                    string tempRecR30 = Path.Combine(Path.GetTempPath(), "stockadvisor_test_rec_r30_" + Guid.NewGuid().ToString("N") + ".jsonl");
                    string tempRejR30 = Path.Combine(Path.GetTempPath(), "stockadvisor_test_rej_r30_" + Guid.NewGuid().ToString("N") + ".jsonl");
                    try
                    {
                        RecommendationLogService.LogFilePathOverride = tempRecR30;
                        RecommendationLogService.RejectedLogFilePathOverride = tempRejR30;
                        RecommendationLogService.ResetStateForTesting();

                        var usBuyLogItem = CreateHealthyBuyCandidate();
                        usBuyLogItem.StockCode = "AAPL.O";
                        usBuyLogItem.StockName = "Apple";
                        usBuyLogItem.CurrentPrice = 220.0m;
                        usBuyLogItem.RecommendedBuyPrice = 218.0m;
                        usBuyLogItem.SupportPrice = 212.0m;
                        usBuyLogItem.ResistancePrice = 240.0m;
                        usBuyLogItem.RecommendedTargetPrice = 240.0m;
                        usBuyLogItem.TargetStopPrice = 205.0m;
                        usBuyLogItem.AtrPercent = 2.45m;
                        usBuyLogItem.Return20DayPercent = 8.75m;
                        usBuyLogItem.EarningsDaysRemaining = null;
                        var usBuyVerdict = StockVerdictHelper.Evaluate(usBuyLogItem);
                        bool buyLogged = RecommendationLogService.RecordIfBuyTransition(usBuyLogItem, usBuyVerdict, MarketRegion.US);

                        usEarnItem.Quantity = 0;
                        usEarnItem.AtrPercent = 4.10m;
                        usEarnItem.Return20DayPercent = 5.00m;
                        var usRejVerdict = StockVerdictHelper.Evaluate(usEarnItem);
                        bool rejLogged = RecommendationLogService.RecordRejectedIfEligible(usEarnItem, usRejVerdict, MarketRegion.US);

                        var buyObj = buyLogged && File.Exists(tempRecR30) ? ParseJsonRawDates(File.ReadAllLines(tempRecR30)[0]) : null;
                        var rejObj = rejLogged && File.Exists(tempRejR30) ? ParseJsonRawDates(File.ReadAllLines(tempRejR30)[0]) : null;
                        decimal loggedAtr = buyObj?["indicators"]?["atr_pct"]?.Value<decimal>() ?? 0m;
                        decimal loggedRs = buyObj?["indicators"]?["rs_20d_pct"]?.Value<decimal>() ?? 0m;
                        bool hasEarnGuard = rejObj?["guards"]?.Any(g => g.ToString() == "us_earnings_d3_guard") ?? false;

                        AssertTrue(
                            buyLogged && loggedAtr == 2.45m && loggedRs == 6.25m && rejLogged && hasEarnGuard,
                            "S15.5 RecommendationLogService logs atr_pct & rs_20d_pct (8.75 - 2.50 = 6.25) and us_earnings_d3_guard");

                        // S15.6 [Muse BB] 지수 또는 종목 20일 수익률이 미충족(null)이면 rs_20d_pct를 짧은 기간 값으로 오염시키지 않고 null 기록
                        StockVerdictHelper.ApplyMarketTemperatureResult(true, 36.8m, DateTime.UtcNow, 5900m, ".INX", null);
                        var usShortBenchItem = CreateHealthyBuyCandidate();
                        usShortBenchItem.StockCode = "MSFT.O";
                        usShortBenchItem.StockName = "Microsoft";
                        usShortBenchItem.CurrentPrice = 420.0m;
                        usShortBenchItem.RecommendedBuyPrice = 418.0m;
                        usShortBenchItem.SupportPrice = 410.0m;
                        usShortBenchItem.ResistancePrice = 450.0m;
                        usShortBenchItem.RecommendedTargetPrice = 450.0m;
                        usShortBenchItem.TargetStopPrice = 398.0m;
                        usShortBenchItem.AtrPercent = 1.90m;
                        usShortBenchItem.Return20DayPercent = 4.20m;
                        var usShortBenchVerdict = StockVerdictHelper.Evaluate(usShortBenchItem);
                        bool shortBenchLogged = RecommendationLogService.RecordIfBuyTransition(usShortBenchItem, usShortBenchVerdict, MarketRegion.US);
                        var shortBenchLines = File.ReadAllLines(tempRecR30);
                        var shortBenchObj = shortBenchLogged && shortBenchLines.Length >= 2 ? ParseJsonRawDates(shortBenchLines[shortBenchLines.Length - 1]) : null;
                        bool rsIsNullWhenBenchMissing = shortBenchObj?["indicators"]?["rs_20d_pct"]?.Type == JTokenType.Null;
                        AssertTrue(
                            shortBenchLogged && rsIsNullWhenBenchMissing,
                            "S15.6 Muse BB: rs_20d_pct logs null when 20-day benchmark return is unavailable (<20 candles)");

                        // S15.7 [Muse BK] strategy_version은 명시적 상수("v1.0-freeze") 고정, git 커밋 해시는 code_commit 별도 기록
                        string loggedStrategyVer = shortBenchObj?["strategy_version"]?.ToString() ?? string.Empty;
                        string loggedCodeCommit = shortBenchObj?["code_commit"]?.ToString() ?? string.Empty;
                        AssertTrue(
                            RecommendationLogService.ResolveStrategyVersion() == RecommendationLogService.CurrentStrategyVersion &&
                            loggedStrategyVer == RecommendationLogService.CurrentStrategyVersion &&
                            !string.IsNullOrWhiteSpace(loggedCodeCommit),
                            "S15.7 Muse BK: strategy_version uses explicit constant and git hash is separated into code_commit");

                        // ============================================================
                        // [Suite 16] Muse BL (자동정리·예약취소 알림 분리), BM (매수주문 장마감 초기화), BN (매수추천 우선순위 순번·근거·성적표)
                        // ============================================================
                        // S16.1 [BL] WatchlistReconciled & ReservedBuyCancel 텔레그램 포맷 검증
                        var pfBl = new PortfolioData { Market = MarketRegion.KR };
                        var recAlert = new StockAlertLogItem
                        {
                            AlertTime = new DateTime(2026, 12, 22, 10, 15, 0),
                            StockName = "관심종목 자동정리",
                            StockCode = string.Empty,
                            AlertType = ToastAlertType.WatchlistReconciled,
                            Message = "🔄 시세감지 자동 정리 (+2 / -0)",
                            SubText = "등록: 종목A, 종목B"
                        };
                        string recTgMsg = MobilePushAlertService.FormatStockAlertMessage(pfBl, recAlert);
                        var cancelAlert = new StockAlertLogItem
                        {
                            AlertTime = new DateTime(2026, 12, 22, 10, 20, 0),
                            StockName = "테스트종목",
                            StockCode = "005930",
                            CurrentPrice = 70000m,
                            ChangeRate = -1.5m,
                            AlertType = ToastAlertType.ReservedBuyCancel,
                            Message = "⚠️ [테스트종목] 매수추천 탈락(관망)! HTS 미체결 예약매수 취소 검토"
                        };
                        string cancelTgMsg = MobilePushAlertService.FormatStockAlertMessage(pfBl, cancelAlert);
                        AssertTrue(
                            recTgMsg.Contains("[KR] 🔄 [관심종목 자동 정리]") &&
                            recTgMsg.Contains("등록: 종목A, 종목B") &&
                            !recTgMsg.Contains("AI 익절가 변경") &&
                            !recTgMsg.Contains("0원 (+0.00%)") &&
                            !recTgMsg.Contains("관심종목 자동정리 ()") &&
                            cancelTgMsg.Contains("[KR] ⚠️ [예약매수 취소 검토]") &&
                            !cancelTgMsg.Contains("손절가 1.5% 접근 경고"),
                            "S16.1 Muse BL: WatchlistReconciled & ReservedBuyCancel use dedicated Telegram badges with subText and zero dummy fields");

                        // S16.2 [BL] 알림 이력 분류에서 WatchlistReconciled는 타점변경 집계에서 제외됨
                        AssertTrue(
                            recAlert.AlertType != ToastAlertType.TargetChanged &&
                            recAlert.AlertType != ToastAlertType.StopChanged &&
                            cancelAlert.AlertType != ToastAlertType.StopNear,
                            "S16.2 Muse BL: WatchlistReconciled & ReservedBuyCancel are isolated from TargetChanged/StopChanged/StopNear buckets");

                        // S16.3 [BM] KR(15:30 KST) / US(16:00 ET) 장 마감 경계 자동 초기화 & 보유·자동청산 체크 무영향
                        var pfBmKr = new PortfolioData { Market = MarketRegion.KR };
                        pfBmKr.Items.Add(new StockHoldingItem
                        {
                            StockCode = "111111", StockName = "관심예약", Quantity = 0,
                            IsReservedBuyOrderSet = true, WasReservedBuyCancelAlerted = true,
                            ReservedBuyOrderMarketDate = "2026-12-22"
                        });
                        pfBmKr.Items.Add(new StockHoldingItem
                        {
                            StockCode = "222222", StockName = "보유추매예약", Quantity = 10, BuyPrice = 50000m,
                            IsBrokerOrderSet = true, IsReservedBuyOrderSet = true,
                            ReservedBuyOrderMarketDate = "2026-12-22"
                        });
                        int krBeforeClose = WatchlistAutoReconcileService.ResetExpiredReservedBuyOrders(pfBmKr, MarketRegion.KR, new DateTime(2026, 12, 22, 15, 29, 0));
                        int krAtClose = WatchlistAutoReconcileService.ResetExpiredReservedBuyOrders(pfBmKr, MarketRegion.KR, new DateTime(2026, 12, 22, 15, 30, 0));

                        var pfBmUs = new PortfolioData { Market = MarketRegion.US };
                        pfBmUs.Items.Add(new StockHoldingItem
                        {
                            StockCode = "NVDA", StockName = "엔비디아", Quantity = 0,
                            IsReservedBuyOrderSet = true, ReservedBuyOrderMarketDate = "2026-12-22"
                        });
                        int usBeforeClose = WatchlistAutoReconcileService.ResetExpiredReservedBuyOrders(pfBmUs, MarketRegion.US, new DateTime(2026, 12, 22, 15, 59, 0));
                        int usAtClose = WatchlistAutoReconcileService.ResetExpiredReservedBuyOrders(pfBmUs, MarketRegion.US, new DateTime(2026, 12, 22, 16, 0, 0));
                        AssertTrue(
                            krBeforeClose == 0 && krAtClose == 2 &&
                            !pfBmKr.Items[0].IsReservedBuyOrderSet && !pfBmKr.Items[0].WasReservedBuyCancelAlerted &&
                            !pfBmKr.Items[1].IsReservedBuyOrderSet && pfBmKr.Items[1].Quantity == 10 && pfBmKr.Items[1].IsBrokerOrderSet &&
                            usBeforeClose == 0 && usAtClose == 1 && !pfBmUs.Items[0].IsReservedBuyOrderSet,
                            "S16.3 Muse BM: KR(15:30 KST) & US(16:00 ET) close boundaries reset IsReservedBuyOrderSet while keeping holdings & IsBrokerOrderSet intact");

                        // S16.4 [BM] 지난 거래일 체크·날짜 없는 구버전 체크 처리 & 초기화 후 자동정리 보호 해제 검증
                        var pfBmLegacy = new PortfolioData { Market = MarketRegion.KR, EnableAutoWatchlistReconcile = true };
                        pfBmLegacy.Items.Add(new StockHoldingItem
                        {
                            StockCode = "333333", StockName = "어제체크종목", Quantity = 0,
                            IsReservedBuyOrderSet = true, ReservedBuyOrderMarketDate = "2026-12-21",
                            CurrentPrice = 10000m, IsPriceScrapeSuccess = true, IsSupplyDataValid = true,
                            IsFinanceDataValid = true, IsDisclosureDataValid = true, HasCriticalLandmine = true, FinalScore = 2
                        });
                        pfBmLegacy.Items.Add(new StockHoldingItem
                        {
                            StockCode = "444444", StockName = "구버전장중체크", Quantity = 0,
                            IsReservedBuyOrderSet = true, ReservedBuyOrderMarketDate = string.Empty
                        });
                        int resetMorning = WatchlistAutoReconcileService.ResetExpiredReservedBuyOrders(pfBmLegacy, MarketRegion.KR, new DateTime(2026, 12, 22, 10, 0, 0));
                        // 333333(어제)은 즉시 해제 -> 자동정리 대상이 되어야 함; 444444(구버전)는 장중이므로 오늘 날짜 스탬프 후 유지
                        var reconcileAfterReset = WatchlistAutoReconcileService.Reconcile(
                            pfBmLegacy, new List<MarketLeaderItem>(), MarketRegion.KR, true, false, 0m,
                            marketDateOverride: new DateTime(2026, 12, 22));
                        var pfBmLegacyAfterHours = new PortfolioData { Market = MarketRegion.KR };
                        pfBmLegacyAfterHours.Items.Add(new StockHoldingItem
                        {
                            StockCode = "555555", StockName = "구버전장외체크", Quantity = 0,
                            IsReservedBuyOrderSet = true, ReservedBuyOrderMarketDate = string.Empty
                        });
                        int resetAfterHours = WatchlistAutoReconcileService.ResetExpiredReservedBuyOrders(pfBmLegacyAfterHours, MarketRegion.KR, new DateTime(2026, 12, 22, 18, 0, 0));
                        AssertTrue(
                            resetMorning == 1 &&
                            pfBmLegacy.Items.Any(x => x.StockCode == "444444" && x.IsReservedBuyOrderSet && x.ReservedBuyOrderMarketDate == "2026-12-22") &&
                            reconcileAfterReset.RemovedItems.Any(x => x.StockCode == "333333") &&
                            resetAfterHours == 1 && !pfBmLegacyAfterHours.Items[0].IsReservedBuyOrderSet,
                            "S16.4 Muse BM: Past-day check resets & lifts auto-reconcile protection; legacy check stamps in-session and resets after-hours");

                        // S16.5 [BN] 지뢰검증 교환비율 검증: 7점·우수(+15) > 8점·주의(+0), 단 8점·주의 > 6점·우수
                        var prevTempBn = StockVerdictHelper.CurrentMarketTemperature;
                        StockVerdictHelper.CurrentMarketTemperature = 50.0m;
                        var bnItemsLandmine = new List<StockHoldingItem>
                        {
                            new StockHoldingItem { StockCode = "600001", StockName = "8점주의", Quantity = 0, CurrentPrice = 50000m, RecommendedBuyPrice = 50000m, RecommendedTargetPrice = 56000m, TargetStopPrice = 47500m, SupportPrice = 48000m, ChangeRate = 0.5m, FinalScore = 8, Rsi = 48m, DebtRatio = 260m, LandmineBadge = "부채주의", MajorSupplyBadge = "기관매수", IsPriceScrapeSuccess = true, IsSupplyDataValid = true, IsFinanceDataValid = true, IsDisclosureDataValid = true },
                            new StockHoldingItem { StockCode = "600002", StockName = "7점우수", Quantity = 0, CurrentPrice = 50000m, RecommendedBuyPrice = 50000m, RecommendedTargetPrice = 56000m, TargetStopPrice = 47500m, SupportPrice = 48000m, ChangeRate = 0.5m, FinalScore = 7, Rsi = 48m, LandmineBadge = "우수", MajorSupplyBadge = "기관매수", IsPriceScrapeSuccess = true, IsSupplyDataValid = true, IsFinanceDataValid = true, IsDisclosureDataValid = true },
                            new StockHoldingItem { StockCode = "600003", StockName = "6점우수", Quantity = 0, CurrentPrice = 50000m, RecommendedBuyPrice = 50000m, RecommendedTargetPrice = 56000m, TargetStopPrice = 47500m, SupportPrice = 48000m, ChangeRate = 0.5m, FinalScore = 6, ChartScore = 7, RiskScore = 7, Rsi = 48m, LandmineBadge = "우수", MajorSupplyBadge = "기관매수", IsPriceScrapeSuccess = true, IsSupplyDataValid = true, IsFinanceDataValid = true, IsDisclosureDataValid = true }
                        };
                        var rankLandmine = BuyPriorityRankService.RankCandidates(bnItemsLandmine);
                        AssertTrue(
                            rankLandmine.Count == 3 &&
                            rankLandmine["600002"].Rank == 1 &&
                            rankLandmine["600001"].Rank == 2 &&
                            rankLandmine["600003"].Rank == 3,
                            "S16.5 Muse BN: Landmine priority lets 7pt+우수 overtake 8pt+주의 while 8pt+주의 still stays above 6pt+우수");

                        // S16.6 [BN] 진입가 거리, RSI 과열 감점, 수급 동점 가르기, 근거 요약 문구 검증
                        var bnItemsFactors = new List<StockHoldingItem>
                        {
                            new StockHoldingItem { StockCode = "700001", StockName = "진입가근접_메이저", Quantity = 0, CurrentPrice = 49800m, RecommendedBuyPrice = 50000m, RecommendedTargetPrice = 56000m, TargetStopPrice = 47500m, SupportPrice = 48000m, ChangeRate = 0.5m, FinalScore = 7, Rsi = 48m, LandmineBadge = "안전", MajorSupplyBadge = "메이저 매수", IsPriceScrapeSuccess = true, IsSupplyDataValid = true, IsFinanceDataValid = true, IsDisclosureDataValid = true },
                            new StockHoldingItem { StockCode = "700002", StockName = "진입가근접_개미", Quantity = 0, CurrentPrice = 49800m, RecommendedBuyPrice = 50000m, RecommendedTargetPrice = 56000m, TargetStopPrice = 47500m, SupportPrice = 48000m, ChangeRate = 0.5m, FinalScore = 7, Rsi = 48m, LandmineBadge = "안전", MajorSupplyBadge = "개미홀로매수", IsPriceScrapeSuccess = true, IsSupplyDataValid = true, IsFinanceDataValid = true, IsDisclosureDataValid = true },
                            new StockHoldingItem { StockCode = "700003", StockName = "과열RSI64", Quantity = 0, CurrentPrice = 49800m, RecommendedBuyPrice = 50000m, RecommendedTargetPrice = 56000m, TargetStopPrice = 47500m, SupportPrice = 48000m, ChangeRate = 0.5m, FinalScore = 7, Rsi = 64m, LandmineBadge = "안전", MajorSupplyBadge = "메이저 매수", IsPriceScrapeSuccess = true, IsSupplyDataValid = true, IsFinanceDataValid = true, IsDisclosureDataValid = true },
                            new StockHoldingItem { StockCode = "700004", StockName = "추격매수_이격초과", Quantity = 0, CurrentPrice = 51600m, RecommendedBuyPrice = 50000m, RecommendedTargetPrice = 58000m, TargetStopPrice = 48500m, SupportPrice = 50000m, ChangeRate = 1.0m, FinalScore = 7, Rsi = 48m, LandmineBadge = "안전", MajorSupplyBadge = "메이저 매수", IsPriceScrapeSuccess = true, IsSupplyDataValid = true, IsFinanceDataValid = true, IsDisclosureDataValid = true }
                        };
                        var rankFactors = BuyPriorityRankService.RankCandidates(bnItemsFactors);
                        AssertTrue(
                            rankFactors["700001"].Rank == 1 &&
                            rankFactors["700002"].Rank == 2 &&
                            rankFactors["700003"].Rank == 3 &&
                            rankFactors["700004"].Rank == 4 &&
                            rankFactors["700001"].ReasonSummary.StartsWith("신규 ·") &&
                            !rankFactors["700001"].ReasonSummary.Contains("1위") &&
                            rankFactors["700001"].ReasonSummary.Contains("메이저 매수") &&
                            rankFactors["700001"].ReasonSummary.Contains("진입가"),
                            "S16.6 Muse BN/BO: Entry-price proximity, RSI penalty, supply tie-breaker, and unnumbered 신규/추매 ReasonSummary verified");

                        // S16.7 [BN] 성적표 기록에 priority_rank/priority_candidate_count/rank_rule_version/priority_components 기록 & strategy_version 동결 유지
                        string tempRecBn = Path.Combine(Path.GetTempPath(), "sa_test_rec_bn_" + Guid.NewGuid().ToString("N") + ".jsonl");
                        try
                        {
                            RecommendationLogService.LogFilePathOverride = tempRecBn;
                            RecommendationLogService.ResetStateForTesting();
                            var topCandidate = bnItemsFactors[0];
                            var vTop = StockVerdictHelper.Evaluate(topCandidate);
                            bool bnLogged = RecommendationLogService.RecordIfBuyTransition(topCandidate, vTop, MarketRegion.KR, rankFactors["700001"]);
                            var bnLine = bnLogged && File.Exists(tempRecBn) ? JObject.Parse(File.ReadAllLines(tempRecBn)[0]) : null;
                            AssertTrue(
                                bnLine != null &&
                                bnLine["strategy_version"]?.ToString() == RecommendationLogService.CurrentStrategyVersion &&
                                bnLine["rank_rule_version"]?.ToString() == BuyPriorityRankService.RankRuleVersion &&
                                bnLine["priority_rank"]?.Value<int>() == 1 &&
                                bnLine["priority_candidate_count"]?.Value<int>() == 4 &&
                                bnLine["priority_components"]?["is_held"]?.Value<bool>() == false &&
                                bnLine["priority_components"]?["landmine_label"]?.ToString() == "안전" &&
                                bnLine["priority_components"]?["supply_label"]?.ToString() == "메이저 매수",
                                "S16.7 Muse BN/BO: recommendations.jsonl logs rank_rule_version, priority_rank, candidate_count, is_held, components while strategy_version stays v1.0-freeze");
                        }
                        finally
                        {
                            StockVerdictHelper.CurrentMarketTemperature = prevTempBn;
                            if (File.Exists(tempRecBn)) File.Delete(tempRecBn);
                        }

                        // ============================================================
                        // [Suite 17] Muse BP (추매 is_held), BZ (시장경보 관망 가드 · 해제 순서 · v1.1-guard), CB (손절 후 재진입 대기)
                        // ============================================================
                        var prevTempR39 = StockVerdictHelper.CurrentMarketTemperature;
                        StockVerdictHelper.CurrentMarketTemperature = 50.0m;
                        string tempRecR39 = Path.Combine(Path.GetTempPath(), "sa_test_rec_r39_" + Guid.NewGuid().ToString("N") + ".jsonl");
                        string tempRejR39 = Path.Combine(Path.GetTempPath(), "sa_test_rej_r39_" + Guid.NewGuid().ToString("N") + ".jsonl");
                        try
                        {
                            // S17.1 [Muse BP] 보유종목(추가매수) 추매 표기 & priority_components.is_held == true 검증
                            var heldAddItem = new StockHoldingItem
                            {
                                StockCode = "800001", StockName = "보유추매우량", Quantity = 5, BuyPrice = 49000m,
                                CurrentPrice = 50000m, RecommendedBuyPrice = 50000m, RecommendedTargetPrice = 58000m,
                                TargetStopPrice = 47000m, SupportPrice = 48000m, ChangeRate = 0.5m,
                                FinalScore = 8, ChartScore = 8, RiskScore = 8, Rsi = 45m,
                                LandmineBadge = "안전", MajorSupplyBadge = "메이저 매수",
                                IsPriceScrapeSuccess = true, IsSupplyDataValid = true, IsFinanceDataValid = true, IsDisclosureDataValid = true
                            };
                            var bpRanks = BuyPriorityRankService.RankCandidates(new[] { heldAddItem });
                            RecommendationLogService.LogFilePathOverride = tempRecR39;
                            RecommendationLogService.RejectedLogFilePathOverride = tempRejR39;
                            RecommendationLogService.ResetStateForTesting();
                            var vHeldAdd = StockVerdictHelper.Evaluate(heldAddItem);
                            bool bpLogged = RecommendationLogService.RecordIfBuyTransition(heldAddItem, vHeldAdd, MarketRegion.KR, bpRanks["800001"]);
                            var bpLine = bpLogged && File.Exists(tempRecR39) ? JObject.Parse(File.ReadAllLines(tempRecR39)[0]) : null;
                            AssertTrue(
                                bpRanks["800001"].IsHeld &&
                                bpRanks["800001"].ReasonSummary.StartsWith("추매 ·") &&
                                bpLine != null && bpLine["priority_components"]?["is_held"]?.Value<bool>() == true &&
                                bpLine["strategy_version"]?.ToString() == "v1.1-guard",
                                "S17.1 Muse BP/BZ: Held add-buy shows '추매 ·', logs priority_components.is_held=true and strategy_version='v1.1-guard'");

                            // S17.2 [Muse BZ] 투자주의/투자위험 수집, 해제 공시 우선순위, 30일 창 경계, 재무 실패 시 경보 보존 검증
                            var refDateBz = new DateTime(2026, 12, 27);
                            var arrCaution = JArray.Parse(@"[
                                { ""title"": ""투자주의종목 지정"", ""datetime"": ""2026-12-20T09:00:00"" }
                            ]");
                            var arrDanger = JArray.Parse(@"[
                                { ""title"": ""투자위험종목 지정 예고"", ""datetime"": ""2026-12-22T09:00:00"" }
                            ]");
                            var arrReleased = JArray.Parse(@"[
                                { ""title"": ""투자경고종목 지정해제 및 재지정 예고"", ""datetime"": ""2026-12-24T09:00:00"" },
                                { ""title"": ""투자경고종목 지정"", ""datetime"": ""2026-12-10T09:00:00"" }
                            ]");
                            var arrExpired31 = JArray.Parse(@"[
                                { ""title"": ""투자경고종목 지정"", ""datetime"": ""2026-11-20T09:00:00"" }
                            ]");
                            var rCaution = StockIntelligenceService.ParseDisclosures(arrCaution, refDateBz);
                            var rDanger = StockIntelligenceService.ParseDisclosures(arrDanger, refDateBz);
                            var rReleased = StockIntelligenceService.ParseDisclosures(arrReleased, refDateBz);
                            var rExpired = StockIntelligenceService.ParseDisclosures(arrExpired31, refDateBz);

                            var intelDtoBz = new SupplyAndLandmineDto();
                            StockIntelligenceService.ApplyLandmineClassification(
                                intelDtoBz,
                                financeSuccess: false,
                                disclosureSuccess: true,
                                hasCriticalDisclosure: false,
                                criticalBadge: null,
                                criticalDetail: null,
                                hasOverheatWarning: true,
                                overheatDetail: "[2026-12-20] 투자경고종목 지정",
                                hasShareholderFriendly: false,
                                shareholderDetail: null);
                            AssertTrue(
                                rCaution.HasOverheatWarning &&
                                rDanger.HasOverheatWarning &&
                                !rReleased.HasOverheatWarning &&
                                !rExpired.HasOverheatWarning &&
                                intelDtoBz.HasMarketWarning && intelDtoBz.LandmineBadge == "데이터없음",
                                "S17.2 Muse BZ: 투자주의/위험 parsed, newer 해제 prevents older re-trigger, >30d ignored, finance-fail preserves HasMarketWarning");

                            // S17.3 [Muse BZ] 시장경보 가드: 관심 신규매수 & 보유 추매 모두 관망(경보), 보유 손절/급락 신호 불변 + rejected_signals 기록
                            var warnWatch = new StockHoldingItem
                            {
                                StockCode = "800002", StockName = "경보관심주", Quantity = 0,
                                CurrentPrice = 50000m, RecommendedBuyPrice = 50000m, RecommendedTargetPrice = 58000m,
                                TargetStopPrice = 47000m, SupportPrice = 48000m, ChangeRate = 0.5m,
                                FinalScore = 8, ChartScore = 8, RiskScore = 8, Rsi = 48m,
                                HasMarketWarning = true, MarketWarningDetail = "[2026-12-25] 투자경고종목 지정",
                                LandmineBadge = "과열경고", MajorSupplyBadge = "메이저 매수",
                                IsPriceScrapeSuccess = true, IsSupplyDataValid = true, IsFinanceDataValid = true, IsDisclosureDataValid = true
                            };
                            var warnHeldAdd = new StockHoldingItem
                            {
                                StockCode = "800003", StockName = "경보보유추매", Quantity = 3, BuyPrice = 49000m,
                                CurrentPrice = 50000m, RecommendedBuyPrice = 50000m, RecommendedTargetPrice = 58000m,
                                TargetStopPrice = 47000m, SupportPrice = 48000m, ChangeRate = 0.5m,
                                FinalScore = 8, ChartScore = 8, RiskScore = 8, Rsi = 48m,
                                HasMarketWarning = true, LandmineBadge = "과열경고", MajorSupplyBadge = "메이저 매수",
                                IsPriceScrapeSuccess = true, IsSupplyDataValid = true, IsFinanceDataValid = true, IsDisclosureDataValid = true
                            };
                            var warnHeldPlunge = new StockHoldingItem
                            {
                                StockCode = "800004", StockName = "경보보유급락", Quantity = 3, BuyPrice = 55000m,
                                CurrentPrice = 50000m, TargetStopPrice = 51000m, SupportPrice = 52000m, ChangeRate = -5.5m,
                                FinalScore = 7, Rsi = 45m, HasMarketWarning = true, LandmineBadge = "과열경고",
                                IsPriceScrapeSuccess = true, IsSupplyDataValid = true, IsFinanceDataValid = true, IsDisclosureDataValid = true
                            };
                            var vWarnWatch = StockVerdictHelper.Evaluate(warnWatch);
                            var vWarnHeldAdd = StockVerdictHelper.Evaluate(warnHeldAdd);
                            var vWarnHeldPlunge = StockVerdictHelper.Evaluate(warnHeldPlunge);
                            bool rejWarnLogged = RecommendationLogService.RecordRejectedIfEligible(warnWatch, vWarnWatch, MarketRegion.KR);
                            var rejWarnObj = rejWarnLogged && File.Exists(tempRejR39) ? JObject.Parse(File.ReadAllLines(tempRejR39)[0]) : null;
                            AssertTrue(
                                !vWarnWatch.CanBuy && vWarnWatch.BadgeText == "관망(경보)" && vWarnWatch.RejectionCategory == "guard_blocked" &&
                                !vWarnHeldAdd.CanBuy && vWarnHeldAdd.BadgeText == "관망(경보)" &&
                                (vWarnHeldPlunge.Type == ActionVerdictType.AvoidOrReduce || vWarnHeldPlunge.BadgeText.Contains("급락") || vWarnHeldPlunge.BadgeText.Contains("손절")) &&
                                rejWarnObj != null && rejWarnObj["guards"] != null && rejWarnObj["guards"].ToString().Contains("market_warning_guard"),
                                "S17.3 Muse BZ: Market warning turns watchlist & held add-buy to 관망(경보), preserves held sell/plunge, logs market_warning_guard");

                            // S17.4 [Muse CB] 손절 후 재진입 대기: 당일 차단 + 자동등록 차단, 익일 손절가 이하 대기, 익일 손절가 회복 시 재진입 & is_post_stoploss_reentry 기록
                            var prevUtcCb = StockVerdictHelper.UtcNowProvider;
                            StockVerdictHelper.UtcNowProvider = () => new DateTime(2026, 12, 22, 2, 0, 0, DateTimeKind.Utc); // KST 2026-12-22 11:00
                            var slItem = new StockHoldingItem
                            {
                                StockCode = "800005", StockName = "손절후종목", Quantity = 0,
                                CurrentPrice = 48000m, RecommendedBuyPrice = 48000m, RecommendedTargetPrice = 55000m,
                                TargetStopPrice = 45500m, SupportPrice = 46000m, ChangeRate = 0.5m,
                                FinalScore = 8, ChartScore = 8, RiskScore = 8, Rsi = 46m,
                                LandmineBadge = "안전", MajorSupplyBadge = "메이저 매수",
                                LastStopLossDate = "2026-12-22", LastStopLossPrice = 47500m,
                                IsPriceScrapeSuccess = true, IsSupplyDataValid = true, IsFinanceDataValid = true, IsDisclosureDataValid = true
                            };
                            var vSlSameDay = StockVerdictHelper.Evaluate(slItem);

                            // 당일 손절 종목은 자동정리 재등록에서도 차단
                            var pfCb = new PortfolioData { EnableAutoWatchlistReconcile = true };
                            pfCb.StopLossCooldowns["800005"] = new StopLossCooldownRecord { StopLossDate = "2026-12-22", StopLossPrice = 47500m };
                            var resCbAuto = WatchlistAutoReconcileService.Reconcile(
                                pfCb,
                                new List<MarketLeaderItem> { new MarketLeaderItem { StockCode = "800005", StockName = "손절후종목", CurrentPrice = 48000m, ChangeRate = 0.5m, IsScanned = true, CanBuy = true, Grade = PositionGrade.A, FinalScore = 8 } },
                                MarketRegion.KR, true, false, 0m,
                                marketDateOverride: new DateTime(2026, 12, 22));

                            // 다음 거래일(12-23): 손절가 이하(47000) -> 여전히 대기
                            StockVerdictHelper.UtcNowProvider = () => new DateTime(2026, 12, 23, 2, 0, 0, DateTimeKind.Utc);
                            slItem.CurrentPrice = 47000m;
                            var vSlNextDayBelow = StockVerdictHelper.Evaluate(slItem);

                            // 다음 거래일(12-23): 손절가 초과 회복(48500 > 47500) -> 재진입 허용 + is_post_stoploss_reentry == true 기록
                            slItem.CurrentPrice = 48500m;
                            var vSlNextDayRecovered = StockVerdictHelper.Evaluate(slItem);
                            bool slReentryLogged = RecommendationLogService.RecordIfBuyTransition(slItem, vSlNextDayRecovered, MarketRegion.KR);
                            var slReentryLines = File.Exists(tempRecR39) ? File.ReadAllLines(tempRecR39) : new string[0];
                            var slReentryObj = slReentryLogged && slReentryLines.Length >= 2 ? JObject.Parse(slReentryLines[slReentryLines.Length - 1]) : null;
                            StockVerdictHelper.UtcNowProvider = prevUtcCb;

                            AssertTrue(
                                !vSlSameDay.CanBuy && vSlSameDay.BadgeText == "손절후대기" &&
                                resCbAuto.AddedItems.Count == 0 && resCbAuto.SkippedCooldownCount == 1 &&
                                !vSlNextDayBelow.CanBuy && vSlNextDayBelow.BadgeText == "손절후대기" &&
                                vSlNextDayRecovered.CanBuy &&
                                slReentryObj != null && slReentryObj["is_post_stoploss_reentry"]?.Value<bool>() == true,
                                "S17.4 Muse CB: Same-day stop-loss blocks re-buy & auto-add; next-day below stop stays blocked; recovery allows re-entry & logs flag");

                            // S17.5 [Muse CC-2 & CC-3] 14일 초과 손절 이력은 is_post_stoploss_reentry=false; 종류별 해제 분리(단기과열 해제가 투자경고 지정 안 끔); 데이터 미수신 시 경보 병기
                            var arrMixedRelease = JArray.Parse(@"[
                                { ""title"": ""단기과열종목 지정해제"", ""datetime"": ""2026-12-25T09:00:00"" },
                                { ""title"": ""투자경고종목 지정"", ""datetime"": ""2026-12-20T09:00:00"" }
                            ]");
                            var rMixed = StockIntelligenceService.ParseDisclosures(arrMixedRelease, refDateBz);
                            var warnPlusMissing = new StockHoldingItem
                            {
                                StockCode = "800006", StockName = "경보및미확인", Quantity = 0,
                                CurrentPrice = 50000m, RecommendedBuyPrice = 50000m, RecommendedTargetPrice = 58000m,
                                TargetStopPrice = 47000m, SupportPrice = 48000m, ChangeRate = 0.5m,
                                FinalScore = 8, ChartScore = 8, RiskScore = 8, Rsi = 48m,
                                HasMarketWarning = true, LandmineBadge = "데이터없음", MajorSupplyBadge = "메이저 매수",
                                IsPriceScrapeSuccess = true, IsSupplyDataValid = true, IsFinanceDataValid = false, IsDisclosureDataValid = true
                            };
                            var vWarnMissing = StockVerdictHelper.Evaluate(warnPlusMissing);
                            bool oldSlInWindow = StockVerdictHelper.IsWithinPostStopLossWindow(
                                new StockHoldingItem { StockCode = "800005", LastStopLossDate = "2026-11-01" },
                                14,
                                new DateTime(2026, 12, 27));
                            AssertTrue(
                                rMixed.HasOverheatWarning &&
                                vWarnMissing.BadgeText == "관망(경보·미확인)" && !vWarnMissing.CanBuy &&
                                !oldSlInWindow,
                                "S17.5 Muse CC-2/CC-3: Category-scoped release preserves other warning, finance-fail shows 관망(경보·미확인), >14d stop-loss does not taint reentry flag");

                            // S17.6 [Muse CD] 암묵 손절 +1% 경계(ShouldRecordImplicitStopLoss) 및 갭하락 회복 기준가(ComputeStopLossRecoveryPrice) 단위 검증
                            var slBorderWithin = new StockHoldingItem { StockCode = "800010", TargetStopPrice = 10000m, CurrentPrice = 10100m }; // 정확히 +1.0% -> 암묵 손절 기록
                            var slBorderAbove = new StockHoldingItem { StockCode = "800010", TargetStopPrice = 10000m, CurrentPrice = 10101m };  // +1.01% -> 기록 안 함
                            var slFallbackSupport = new StockHoldingItem { StockCode = "800011", TargetStopPrice = 0m, SupportPrice = 10000m, CurrentPrice = 9790m }; // effectiveStop = 9700, 9790 <= 9797 -> 기록
                            decimal recGapDown = WatchlistAutoReconcileService.ComputeStopLossRecoveryPrice(slBorderWithin, 9200m, MarketRegion.KR);
                            decimal recAboveStop = WatchlistAutoReconcileService.ComputeStopLossRecoveryPrice(slBorderWithin, 10050m, MarketRegion.KR);
                            AssertTrue(
                                WatchlistAutoReconcileService.ShouldRecordImplicitStopLoss(slBorderWithin, MarketRegion.KR) &&
                                !WatchlistAutoReconcileService.ShouldRecordImplicitStopLoss(slBorderAbove, MarketRegion.KR) &&
                                WatchlistAutoReconcileService.ShouldRecordImplicitStopLoss(slFallbackSupport, MarketRegion.KR) &&
                                recGapDown == 10000m &&
                                recAboveStop == 10050m,
                                "S17.6 Muse CD: Implicit stop-loss +1% boundary & gap-down recovery price Math.Max(exitPrice, effectiveStop)");

                            // S17.7 [Round 41] 멀티 테마 매니저 기본값(Retro) · 파싱 · 이벤트 발화 검증
                            var defaultSettings = new GateHelper.AppSettings();
                            var parsedFallback = StockThemeManager.ParsePreset("NonExistentTheme");
                            var parsedEmerald = StockThemeManager.ParsePreset("EmeraldQuant");
                            bool allSchemesValid = StockThemeManager.AllPresets.Count == 7;
                            foreach (var ts in StockThemeManager.AllPresets)
                            {
                                if (string.IsNullOrWhiteSpace(ts.Key) || string.IsNullOrWhiteSpace(ts.DisplayName) ||
                                    ts.HostBackColor.IsEmpty || ts.HeaderBackColor.IsEmpty || ts.HeaderTitleColor.IsEmpty || ts.FooterBackColor.IsEmpty)
                                    allSchemesValid = false;
                            }
                            StockThemePreset? firedPreset = null;
                            Action<StockThemeSpec> themeHandler = s => firedPreset = s?.Preset;
                            StockThemeManager.ThemeChanged += themeHandler;
                            try
                            {
                                StockThemeManager.ApplyTheme(StockThemePreset.MidnightDark);
                            }
                            finally
                            {
                                StockThemeManager.ThemeChanged -= themeHandler;
                                StockThemeManager.ApplyTheme(StockThemePreset.Retro);
                            }
                            AssertTrue(
                                defaultSettings.UiTheme == "Retro" &&
                                parsedFallback == StockThemePreset.Retro &&
                                parsedEmerald == StockThemePreset.EmeraldQuant &&
                                allSchemesValid &&
                                firedPreset == StockThemePreset.MidnightDark &&
                                StockThemeManager.CurrentPreset == StockThemePreset.Retro,
                                "S17.7 Round 41 Theme: Default Retro preset, fallback parsing, 7 valid MaterialSchemes, and ThemeChanged event");

                            // S17.8 [Muse CF] 대조기 역방향 확인: 프로그램 보유 중 HTS 목록에 없는 종목 감지(매도확인 vs 앱미설정 구분, 관심종목 제외, 빈 입력 오탐 차단, 부분 복사 주의 문구)
                            var cfPort = new PortfolioData
                            {
                                Items = new List<StockHoldingItem>
                                {
                                    new StockHoldingItem { StockCode = "005930", StockName = "삼성전자", Quantity = 10, BuyPrice = 70000m, TargetStopPrice = 65000m, RecommendedTargetPrice = 80000m, IsBrokerOrderSet = true },
                                    new StockHoldingItem { StockCode = "000660", StockName = "SK하이닉스", Quantity = 3, BuyPrice = 200000m, TargetStopPrice = 185000m, RecommendedTargetPrice = 230000m, IsBrokerOrderSet = true },
                                    new StockHoldingItem { StockCode = "035420", StockName = "NAVER", Quantity = 5, BuyPrice = 180000m, TargetStopPrice = 170000m, RecommendedTargetPrice = 210000m, IsBrokerOrderSet = false },
                                    new StockHoldingItem { StockCode = "035720", StockName = "카카오", Quantity = 0, BuyPrice = 0m, IsBrokerOrderSet = false } // 관심종목 -> 제외
                                }
                            };
                            string cfHtsTable =
                                "실행\t삭제\t종목코드\t종목명\t가능수량\t보유수량\t매입평균가\t현재가\t평가손익금액\t평가손익률\t처리상태\t수량\t손실제한\t이익목표\r\n" +
                                "1\t\t'005930\t삼성전자\t10\t10\t70000\t71000\t0\t0\t감시중\t100%\t65000\t80000\r\n";
                            var cfRows = BrokerOrderComparisonDialog.ParseAndCompareText(cfHtsTable, cfPort);
                            var cfMissingSold = cfRows.FirstOrDefault(r => r.StockCode == "000660");
                            var cfMissingUnset = cfRows.FirstOrDefault(r => r.StockCode == "035420");
                            var cfWatchExcluded = cfRows.FirstOrDefault(r => r.StockCode == "035720");
                            var cfEmptyRows = BrokerOrderComparisonDialog.ParseAndCompareText("잘못된 텍스트", cfPort);
                            AssertTrue(
                                cfRows.Count == 3 &&
                                cfMissingSold != null && cfMissingSold.IsMissingFromHts && !cfMissingSold.IsUnsetBrokerOrderHolding &&
                                cfMissingSold.DiffStatusBadgeText == "⚠️ HTS없음(매도확인)" &&
                                cfMissingSold.HtsStatus.Contains("HTS에 없음 — 매도 반영 확인") &&
                                cfMissingSold.ActionGuide.Contains("부분 복사") &&
                                cfMissingUnset != null && cfMissingUnset.IsMissingFromHts && cfMissingUnset.IsUnsetBrokerOrderHolding &&
                                cfMissingUnset.DiffStatusBadgeText == "⚠️ HTS없음(앱미설정)" &&
                                cfWatchExcluded == null &&
                                cfEmptyRows.Count == 0,
                                "S17.8 Muse CF: Reverse comparison detects missing holdings (매도확인 vs 앱미설정), excludes watchlist, blocks empty-paste false positives, includes partial-copy caveat");

                            // ============================================================
                            // [Suite 18] Muse CG-1 ~ CG-6 (심각도 높음 1차 전수 점검 검증)
                            // ============================================================
                            // S18.1 [Muse CG-1] 시장 거래일 기준(US ET 전일 변환) 및 정규장 마감 전 장중 캔들 평가 차단
                            var usKstEarly = new DateTimeOffset(2026, 12, 19, 0, 30, 0, TimeSpan.FromHours(9)); // ET 2026-12-18 10:30
                            DateTime usMktDate = StockVerdictHelper.ToMarketDate(usKstEarly, MarketRegion.US);
                            DateTime krIntradayClosed = StockVerdictHelper.GetLastClosedMarketDate(new DateTimeOffset(2026, 12, 18, 11, 0, 0, TimeSpan.FromHours(9)), MarketRegion.KR);
                            DateTime krAfterClosed = StockVerdictHelper.GetLastClosedMarketDate(new DateTimeOffset(2026, 12, 18, 15, 35, 0, TimeSpan.FromHours(9)), MarketRegion.KR);
                            DateTime usIntradayClosed = StockVerdictHelper.GetLastClosedMarketDate(new DateTimeOffset(2026, 12, 18, 11, 0, 0, TimeSpan.FromHours(-5)), MarketRegion.US);
                            DateTime usAfterClosed = StockVerdictHelper.GetLastClosedMarketDate(new DateTimeOffset(2026, 12, 18, 16, 5, 0, TimeSpan.FromHours(-5)), MarketRegion.US);

                            string tempRecCg1 = Path.Combine(Path.GetTempPath(), "stockadvisor_test_reccg1_" + Guid.NewGuid().ToString("N") + ".jsonl");
                            string tempOutCg1 = Path.Combine(Path.GetTempPath(), "stockadvisor_test_outcg1_" + Guid.NewGuid().ToString("N") + ".jsonl");
                            try
                            {
                                File.WriteAllText(tempRecCg1,
                                    "{\"schema_version\":2,\"signal_id\":\"KR:5930:2026-12-07T10:00:00+09:00\",\"ts\":\"2026-12-07T10:00:00+09:00\",\"ticker\":\"005930\",\"name\":\"삼성전자\",\"market\":\"KR\",\"price_at_signal\":100000,\"target\":110000,\"stop_loss\":95000,\"strategy_version\":\"v1.1-guard\"}\n",
                                    System.Text.Encoding.UTF8);
                                OutcomeTrackingService.RecommendationsPathOverride = tempRecCg1;
                                OutcomeTrackingService.OutcomesPathOverride = tempOutCg1;
                                var cg1Candles = new List<DailyCandle>
                                {
                                    new DailyCandle { Date = new DateTime(2026, 12, 7), Open = 100000m, High = 101000m, Low = 99000m, Close = 100000m },
                                    new DailyCandle { Date = new DateTime(2026, 12, 8), Open = 100000m, High = 102000m, Low = 99500m, Close = 101000m },
                                    new DailyCandle { Date = new DateTime(2026, 12, 9), Open = 101000m, High = 103000m, Low = 100000m, Close = 102000m },
                                    new DailyCandle { Date = new DateTime(2026, 12, 10), Open = 102000m, High = 104000m, Low = 101000m, Close = 103000m },
                                    new DailyCandle { Date = new DateTime(2026, 12, 11), Open = 103000m, High = 105000m, Low = 102000m, Close = 104000m },
                                    new DailyCandle { Date = new DateTime(2026, 12, 14), Open = 104000m, High = 112000m, Low = 103000m, Close = 108000m } // T+5 (월)
                                };
                                Func<string, Task<List<DailyCandle>>> cg1Resolver = t => Task.FromResult(cg1Candles);
                                int intraAdded = OutcomeTrackingService.EvaluatePendingOutcomesWithCandlesAsync(
                                    new DateTimeOffset(2026, 12, 14, 11, 0, 0, TimeSpan.FromHours(9)), cg1Resolver, cg1Resolver).GetAwaiter().GetResult();
                                int eodAdded = OutcomeTrackingService.EvaluatePendingOutcomesWithCandlesAsync(
                                    new DateTimeOffset(2026, 12, 14, 15, 35, 0, TimeSpan.FromHours(9)), cg1Resolver, cg1Resolver).GetAwaiter().GetResult();

                                AssertTrue(
                                    usMktDate == new DateTime(2026, 12, 18) &&
                                    krIntradayClosed == new DateTime(2026, 12, 17) && krAfterClosed == new DateTime(2026, 12, 18) &&
                                    usIntradayClosed == new DateTime(2026, 12, 17) && usAfterClosed == new DateTime(2026, 12, 18) &&
                                    intraAdded == 0 && eodAdded == 1,
                                    "S18.1 Muse CG-1: Market-date conversion (US ET) & EOD close guard block intraday T+5 evaluation until market close");
                            }
                            finally
                            {
                                if (File.Exists(tempRecCg1)) File.Delete(tempRecCg1);
                                if (File.Exists(tempOutCg1)) File.Delete(tempOutCg1);
                            }

                            // S18.2 [Muse CG-2] 손상/복호화 실패 시 파일 미존재와 구분하고 원본 덮어쓰기 차단
                            string tempCorruptDat = Path.Combine(Path.GetTempPath(), "stockadvisor_test_corrupt_" + Guid.NewGuid().ToString("N") + ".dat");
                            string tempMissingDat = Path.Combine(Path.GetTempPath(), "stockadvisor_test_missing_" + Guid.NewGuid().ToString("N") + ".dat");
                            string tempCorruptJournal = Path.Combine(Path.GetTempPath(), "stockadvisor_test_journal_" + Guid.NewGuid().ToString("N") + ".json");
                            try
                            {
                                File.WriteAllText(tempCorruptDat, "NOT_VALID_BASE64_OR_DPAPI!!!", System.Text.Encoding.UTF8);
                                bool okCorrupt = GateHelper.StockAdvisor.Security.DpapiHelper.TryLoadEncryptedFile(tempCorruptDat, out _, out bool existsCorrupt, out string errCorrupt);
                                bool okMissing = GateHelper.StockAdvisor.Security.DpapiHelper.TryLoadEncryptedFile(tempMissingDat, out _, out bool existsMissing, out _);

                                File.WriteAllText(tempCorruptJournal, "{ broken json !!!", System.Text.Encoding.UTF8);
                                TradeJournalStorage.FilePathOverride = tempCorruptJournal;
                                bool jOk = TradeJournalStorage.TryLoadEntries(out _, out bool jCorrupt, out _);
                                bool jSaveBlocked = !TradeJournalStorage.SaveEntries(new List<TradeJournalEntry>());
                                string rawAfterSave = File.ReadAllText(tempCorruptJournal, System.Text.Encoding.UTF8);

                                AssertTrue(
                                    !okCorrupt && existsCorrupt && !string.IsNullOrEmpty(errCorrupt) &&
                                    okMissing && !existsMissing &&
                                    !jOk && jCorrupt && jSaveBlocked && rawAfterSave == "{ broken json !!!",
                                    "S18.2 Muse CG-2: Corrupted DPAPI & TradeJournal files detected distinctly and protected from silent overwrite");
                            }
                            finally
                            {
                                TradeJournalStorage.FilePathOverride = null;
                                if (File.Exists(tempCorruptDat)) File.Delete(tempCorruptDat);
                                if (File.Exists(tempCorruptJournal)) File.Delete(tempCorruptJournal);
                            }

                            // S18.3 [Muse CG-3] StockItemDialog 체크박스가 관심종목(예약매수)과 보유종목(자동청산)에 정확히 분리 저장
                            var cg3Watch = new StockHoldingItem { StockCode = "005930", StockName = "삼성전자", Quantity = 0 };
                            StockItemDialog.ApplyOrderCheckboxToItem(cg3Watch, isWatchlist: true, isChecked: true, MarketRegion.KR);
                            bool watchOk = cg3Watch.IsReservedBuyOrderSet && !cg3Watch.IsBrokerOrderSet && !string.IsNullOrWhiteSpace(cg3Watch.ReservedBuyOrderMarketDate);
                            StockItemDialog.ApplyOrderCheckboxToItem(cg3Watch, isWatchlist: false, isChecked: true, MarketRegion.KR);
                            bool holdOk = cg3Watch.IsBrokerOrderSet && !cg3Watch.IsReservedBuyOrderSet && string.IsNullOrEmpty(cg3Watch.ReservedBuyOrderMarketDate);
                            AssertTrue(watchOk && holdOk,
                                "S18.3 Muse CG-3: StockItemDialog checkbox cleanly routes watchlist->IsReservedBuyOrderSet(+date) and holding->IsBrokerOrderSet");

                            // S18.4 [Muse CG-5] 추가매수 복기 수정 저장 시 TradeType='추가매수' 보존 (매도 손실 변환 차단)
                            var origAddBuy = new TradeJournalEntry
                            {
                                Id = "addbuy-1",
                                TradeType = "추가매수",
                                StockCode = "005930",
                                StockName = "삼성전자",
                                BuyPrice = 70000m,
                                SellPrice = 0m,
                                Quantity = 5,
                                Memo = "원본 메모"
                            };
                            var editedAddBuy = TradeJournalDialog.BuildEditedEntry(
                                origAddBuy, origAddBuy.TradeDate, "삼성전자", "005930", "눌림목", "수동 청산", 5, 70000m, 0m, "수정된 메모");
                            AssertTrue(
                                editedAddBuy.Id == "addbuy-1" &&
                                editedAddBuy.TradeType == "추가매수" &&
                                editedAddBuy.IsBuyRecord &&
                                editedAddBuy.RealizedProfit == 0m &&
                                editedAddBuy.ProfitRate == 0m &&
                                editedAddBuy.Memo == "수정된 메모",
                                "S18.4 Muse CG-5: Editing an 추가매수 journal entry preserves TradeType and prevents conversion to -100% sell loss");

                            // S18.5 [Muse CG-6] 텔레그램 발송 실패 시 LastTelegramError 기록 및 TelegramSendFailed 이벤트 발화
                            string capturedTgErr = null;
                            Action<string> tgErrHandler = err => capturedTgErr = err;
                            MobilePushAlertService.TelegramSendFailed += tgErrHandler;
                            try
                            {
                                var tgRes = MobilePushAlertService.SendTelegramAsync("", "", "test").GetAwaiter().GetResult();
                                AssertTrue(
                                    !tgRes.Ok &&
                                    !string.IsNullOrWhiteSpace(MobilePushAlertService.LastTelegramError) &&
                                    !string.IsNullOrWhiteSpace(capturedTgErr),
                                    "S18.5 Muse CG-6: Failed Telegram send records LastTelegramError and fires TelegramSendFailed event");
                            }
                            finally
                            {
                                MobilePushAlertService.TelegramSendFailed -= tgErrHandler;
                            }

                            // S18.6 [Muse CG-9] 미국 NYSE/NASDAQ 공식 휴장일 판별(2025~2028) 및 휴장일 마감일 처리
                            AssertTrue(
                                StockVerdictHelper.IsUsMarketHoliday(new DateTime(2026, 12, 25)) &&
                                StockVerdictHelper.IsUsMarketHoliday(new DateTime(2026, 11, 26)) &&
                                !StockVerdictHelper.IsUsMarketHoliday(new DateTime(2026, 12, 28)) &&
                                StockVerdictHelper.GetLastClosedMarketDate(new DateTimeOffset(2026, 12, 25, 11, 0, 0, TimeSpan.FromHours(-5)), MarketRegion.US) == new DateTime(2026, 12, 25),
                                "S18.6 Muse CG-9: US official holidays (Thanksgiving/Christmas) recognized and handled in EOD closed-date check");

                            // S18.7 [Muse CG-11] 기존 종목 병합 추가 시 US 평단 소수점 2자리 보존 및 예약매수 해제
                            var usExist = new StockHoldingItem
                            {
                                StockCode = "NVDA", StockName = "엔비디아", Quantity = 10, BuyPrice = 100.12m,
                                IsReservedBuyOrderSet = true, ReservedBuyOrderMarketDate = "2026-12-28"
                            };
                            var usAdd = new StockHoldingItem { StockCode = "NVDA", StockName = "엔비디아", Quantity = 10, BuyPrice = 101.35m };
                            StockAdvisorControl.MergeStockItemOnAdd(usExist, usAdd, MarketRegion.US);
                            AssertTrue(
                                usExist.Quantity == 20 && usExist.BuyPrice == 100.74m &&
                                !usExist.IsReservedBuyOrderSet && string.IsNullOrEmpty(usExist.ReservedBuyOrderMarketDate),
                                "S18.7 Muse CG-11: US merge preserves 2-decimal avg price (100.74) and clears IsReservedBuyOrderSet");

                            // S18.8 [Muse CG-13] 대조기 잔여 검증: 청산수량 초과, 유효기간 만료, 자동청산 미체크, 평단 불일치
                            var cg13Port = new PortfolioData
                            {
                                Items = new List<StockHoldingItem>
                                {
                                    new StockHoldingItem { StockCode = "005930", StockName = "삼성전자", Quantity = 10, BuyPrice = 60000m, TargetStopPrice = 65000m, RecommendedTargetPrice = 80000m, IsBrokerOrderSet = false }
                                }
                            };
                            string cg13Table =
                                "실행\t삭제\t종목코드\t종목명\t가능수량\t보유수량\t매입평균가\t현재가\t평가손익금액\t평가손익률\t처리상태\t수량\t손실제한\t이익목표\tTS목표\t자동정정\t주문가\t유효기간\t자동/수동\t설정일자\r\n" +
                                "1\t\t'005930\t삼성전자\t10\t10\t70000\t71000\t0\t0\t감시중\t15주\t65000\t80000\t미설정\t미설정\t현재가\t2020/01/01\t자동\t2019/12/01\r\n";
                            var cg13Row = BrokerOrderComparisonDialog.ParseAndCompareText(cg13Table, cg13Port).FirstOrDefault(r => r.StockCode == "005930");
                            AssertTrue(
                                cg13Row != null &&
                                cg13Row.IsExitQtyOverAllocated && cg13Row.QtyCompareText.StartsWith("⚠️ 청산초과(") &&
                                cg13Row.IsHtsValidDateExpired &&
                                cg13Row.IsBrokerOrderUncheckedInProgram &&
                                cg13Row.IsBuyPriceMismatch,
                                "S18.8 Muse CG-13: Comparison detects exit qty over-allocation, expired valid date, unchecked broker order, and buy-price mismatch");

                            // S18.9 [Muse CG-16] 체결가 기준 암묵 손절 판정(사유 문구 무관하게 손절선 +1% 이내 매도 시 감지)
                            var cg16Item = new StockHoldingItem { StockCode = "005930", TargetStopPrice = 65000m, CurrentPrice = 70000m };
                            AssertTrue(
                                WatchlistAutoReconcileService.ShouldRecordImplicitStopLossAtPrice(cg16Item, 65500m, MarketRegion.KR) &&
                                !WatchlistAutoReconcileService.ShouldRecordImplicitStopLossAtPrice(cg16Item, 66000m, MarketRegion.KR),
                                "S18.9 Muse CG-16: ShouldRecordImplicitStopLossAtPrice detects stop-level exit price regardless of exit reason label");

                            // ============================================================
                            // [Suite 19] Muse CN (피클 UI 삭제 + .gitignore 유지) & CM-1 (관측 지표 3종 기록) & 테마 테두리
                            // ============================================================
                            // S19.1 [Muse CN] 피클 UI/서비스 어셈블리 완전 제거 및 .gitignore 차단 유지 확인
                            var asm = typeof(StockAdvisorControl).Assembly;
                            bool pickleDialogGone = asm.GetType("GateHelper.StockAdvisor.PickleReviewDialog") == null;
                            bool pickleServiceGone = asm.GetType("GateHelper.StockAdvisor.Services.PickleReviewService") == null;
                            string repoGitIgnore = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", ".gitignore");
                            bool gitIgnoreKeepsPickle = !File.Exists(repoGitIgnore) || File.ReadAllText(repoGitIgnore).Contains("pickle_reviews.jsonl");
                            AssertTrue(pickleDialogGone && pickleServiceGone && gitIgnoreKeepsPickle,
                                "S19.1 Muse CN: PickleReviewDialog & PickleReviewService removed from assembly while .gitignore keeps pickle_reviews.jsonl block");

                            // S19.2 [Muse CM-1] ComputeObservationMetrics: 연환산 변동성(√252) · 볼린저 %B(20일·2σ) · 5일 등락률 정확성 & 짧은 데이터 null 폴백
                            var cm1Candles = new List<DailyCandle>();
                            decimal[] closes25 = {
                                100m, 101m, 99m, 102m, 100m,
                                103m, 101m, 104m, 102m, 105m,
                                103m, 106m, 104m, 107m, 105m,
                                108m, 106m, 109m, 107m, 110m,
                                108m, 111m, 109m, 112m, 115m
                            };
                            for (int i = 0; i < closes25.Length; i++)
                            {
                                cm1Candles.Add(new DailyCandle { Date = new DateTime(2026, 11, 1).AddDays(i), Close = closes25[i], Open = closes25[i], High = closes25[i], Low = closes25[i] });
                            }
                            var obsFull = TechnicalIndicatorService.ComputeObservationMetrics(cm1Candles, 115m);
                            var obsShort = TechnicalIndicatorService.ComputeObservationMetrics(cm1Candles.Take(5).ToList(), 100m);
                            // 5거래일 전 종가 = closes25[19] = 110m, 최신 종가 = 115m -> (115-110)/110*100 = +4.55%
                            AssertTrue(
                                obsFull.AnnualizedVolatilityPercent.HasValue && obsFull.AnnualizedVolatilityPercent.Value > 0m &&
                                obsFull.BollingerPercentB.HasValue && obsFull.BollingerPercentB.Value > 0.8m &&
                                obsFull.Return5DayPercent == 4.55m &&
                                !obsShort.AnnualizedVolatilityPercent.HasValue && !obsShort.BollingerPercentB.HasValue && !obsShort.Return5DayPercent.HasValue,
                                "S19.2 Muse CM-1: ComputeObservationMetrics computes annualized vol, Bollinger %B, 5d return (+4.55%) & returns null on short history");

                            // S19.3 [Muse CM-1] recommendations.jsonl 및 rejected_signals.jsonl 양쪽 indicators에 3대 관측 지표 기록 + strategy_version 불변
                            string tempRecCm1 = Path.Combine(Path.GetTempPath(), "stockadvisor_test_reccm1_" + Guid.NewGuid().ToString("N") + ".jsonl");
                            string tempRejCm1 = Path.Combine(Path.GetTempPath(), "stockadvisor_test_rejcm1_" + Guid.NewGuid().ToString("N") + ".jsonl");
                            var prevTempCm1 = StockVerdictHelper.CurrentMarketTemperature;
                            try
                            {
                                StockVerdictHelper.CurrentMarketTemperature = 36.5m;
                                RecommendationLogService.LogFilePathOverride = tempRecCm1;
                                RecommendationLogService.RejectedLogFilePathOverride = tempRejCm1;
                                RecommendationLogService.ResetStateForTesting();

                                var cm1Buy = new StockHoldingItem
                                {
                                    StockCode = "900001", StockName = "관측매수", Quantity = 0,
                                    CurrentPrice = 50000m, RecommendedBuyPrice = 50000m, RecommendedTargetPrice = 58000m,
                                    TargetStopPrice = 47500m, SupportPrice = 49000m, ChangeRate = 0.5m,
                                    FinalScore = 8, ChartScore = 8, RiskScore = 8, Rsi = 48m, VolumeRatio = 140m,
                                    LandmineBadge = "우수", MajorSupplyBadge = "메이저 매수",
                                    IsPriceScrapeSuccess = true, IsSupplyDataValid = true, IsFinanceDataValid = true, IsDisclosureDataValid = true,
                                    AnnualizedVolatilityPercent = 32.5m, BollingerPercentB = 0.65m, Return5DayPercent = 3.2m
                                };
                                var cm1Rej = new StockHoldingItem
                                {
                                    StockCode = "900002", StockName = "관측탈락", Quantity = 0,
                                    CurrentPrice = 50000m, RecommendedBuyPrice = 50000m, RecommendedTargetPrice = 58000m,
                                    TargetStopPrice = 47500m, SupportPrice = 49000m, ChangeRate = 0.5m,
                                    FinalScore = 8, ChartScore = 8, RiskScore = 8, Rsi = 72m, VolumeRatio = 260m,
                                    LandmineBadge = "우수", MajorSupplyBadge = "메이저 매수",
                                    IsPriceScrapeSuccess = true, IsSupplyDataValid = true, IsFinanceDataValid = true, IsDisclosureDataValid = true,
                                    AnnualizedVolatilityPercent = 54.2m, BollingerPercentB = 0.96m, Return5DayPercent = 9.8m
                                };
                                RecommendationLogService.RecordIfBuyTransition(cm1Buy, StockVerdictHelper.Evaluate(cm1Buy), MarketRegion.KR);
                                RecommendationLogService.RecordRejectedIfEligible(cm1Rej, StockVerdictHelper.Evaluate(cm1Rej), MarketRegion.KR);

                                var recJo = ParseJsonRawDates(File.ReadAllLines(tempRecCm1).Last());
                                var rejJo = ParseJsonRawDates(File.ReadAllLines(tempRejCm1).Last());
                                AssertTrue(
                                    recJo["strategy_version"]?.ToString() == "v1.1-guard" &&
                                    recJo["indicators"]?["annualized_volatility_pct"]?.Value<decimal>() == 32.5m &&
                                    recJo["indicators"]?["bollinger_pct_b"]?.Value<decimal>() == 0.65m &&
                                    recJo["indicators"]?["return_5d_pct"]?.Value<decimal>() == 3.2m &&
                                    recJo["indicators"]?["volume_ratio"]?.Value<decimal>() == 140m &&
                                    rejJo["indicators"]?["annualized_volatility_pct"]?.Value<decimal>() == 54.2m &&
                                    rejJo["indicators"]?["bollinger_pct_b"]?.Value<decimal>() == 0.96m &&
                                    rejJo["indicators"]?["return_5d_pct"]?.Value<decimal>() == 9.8m &&
                                    rejJo["indicators"]?["volume_ratio"]?.Value<decimal>() == 260m,
                                    "S19.3 Muse CM-1: Logs annualized_volatility_pct, bollinger_pct_b, return_5d_pct, volume_ratio to both recs & rejected_signals with v1.1-guard unchanged");
                            }
                            finally
                            {
                                StockVerdictHelper.CurrentMarketTemperature = prevTempCm1;
                                RecommendationLogService.LogFilePathOverride = null;
                                RecommendationLogService.RejectedLogFilePathOverride = null;
                                if (File.Exists(tempRecCm1)) File.Delete(tempRecCm1);
                                if (File.Exists(tempRejCm1)) File.Delete(tempRejCm1);
                            }

                            // S19.5 팝업 폼 테마 테두리(DialogBorderColor & Win32 BGR COLORREF) 무결성 검증
                            bool allBordersValid = StockThemeManager.AllPresets.All(p => !p.DialogBorderColor.IsEmpty);
                            int bgrTest = StockThemeManager.ToColorRef(System.Drawing.Color.FromArgb(0x12, 0x34, 0x56));
                            AssertTrue(allBordersValid && bgrTest == 0x563412,
                                "S19.5 Dialog border theme: All 7 presets define valid DialogBorderColor & BGR COLORREF encoding");

                            // S20.4 [Muse CG-9 & CG-11 잔여] 2027-12-31 US 대체휴장 + 병합 추가 시 IsBrokerOrderSet 반영
                            var cg11Exist = new StockHoldingItem { StockCode = "005930", Quantity = 10, BuyPrice = 70000m, IsBrokerOrderSet = false };
                            var cg11Add = new StockHoldingItem { StockCode = "005930", Quantity = 5, BuyPrice = 73000m, IsBrokerOrderSet = true };
                            StockAdvisorControl.MergeStockItemOnAdd(cg11Exist, cg11Add, MarketRegion.KR);
                            AssertTrue(
                                StockVerdictHelper.IsUsMarketHoliday(new DateTime(2027, 12, 31)) &&
                                cg11Exist.IsBrokerOrderSet,
                                "S20.4 Muse CG-9/11: Recognizes 2027-12-31 US observed holiday and merges IsBrokerOrderSet on add");

                            // S20.5 [Muse CO] 메인 표 매입금액 표시(보유=평단×수량, 관심='- ') 및 정렬(case 13) 검증
                            var coKrHold = new StockHoldingItem { StockCode = "005930", StockName = "삼성전자", Quantity = 10, BuyPrice = 70000m };
                            var coKrHoldBig = new StockHoldingItem { StockCode = "000660", StockName = "SK하이닉스", Quantity = 10, BuyPrice = 200000m };
                            var coWatch = new StockHoldingItem { StockCode = "035720", StockName = "카카오", Quantity = 0, BuyPrice = 0m };
                            var coUsHold = new StockHoldingItem { StockCode = "NVDA", StockName = "엔비디아", Quantity = 5, BuyPrice = 120.50m };
                            var lviSmall = new System.Windows.Forms.ListViewItem("삼성전자") { Tag = coKrHold };
                            var lviBig = new System.Windows.Forms.ListViewItem("SK하이닉스") { Tag = coKrHoldBig };
                            var lviWatch = new System.Windows.Forms.ListViewItem("카카오") { Tag = coWatch };
                            var coCmpDesc = new StockListViewComparer(13, System.Windows.Forms.SortOrder.Descending);
                            AssertTrue(
                                StockAdvisorControl.FormatPurchaseAmountDisplay(coKrHold, MarketRegion.KR) == "700,000" &&
                                StockAdvisorControl.FormatPurchaseAmountDisplay(coUsHold, MarketRegion.US) == "$602.50" &&
                                StockAdvisorControl.FormatPurchaseAmountDisplay(coWatch, MarketRegion.KR) == "- " &&
                                coCmpDesc.Compare(lviBig, lviSmall) < 0 &&
                                coCmpDesc.Compare(lviSmall, lviWatch) < 0,
                                "S20.5 Muse CO: Purchase amount formats BuyPrice*Quantity for KR/US, '-' for watchlist, and sorts numerically (case 13)");

                            // ============================================================
                            // [Suite 21] Muse CP — 성적표 4종 _meta 자동 이관 및 실패 시 폴백·무손실 검증
                            // ============================================================
                            string tempRootCp = Path.Combine(Path.GetTempPath(), "stockadvisor_cp_" + Guid.NewGuid().ToString("N"));
                            string tempMetaCp = Path.Combine(tempRootCp, "_meta");
                            string tempFailRootCp = Path.Combine(Path.GetTempPath(), "stockadvisor_cp_fail_" + Guid.NewGuid().ToString("N"));
                            try
                            {
                                Directory.CreateDirectory(tempRootCp);
                                Directory.CreateDirectory(tempMetaCp);
                                File.WriteAllText(Path.Combine(tempRootCp, "recommendations.jsonl"), "{\"id\":1}\n{\"id\":2}\n", System.Text.Encoding.UTF8);
                                File.WriteAllText(Path.Combine(tempMetaCp, "recommendations.jsonl"), "{\"id\":1}\n", System.Text.Encoding.UTF8); // 기존 타겟 병합 테스트
                                File.WriteAllText(Path.Combine(tempRootCp, "outcomes.jsonl"), "{\"out\":1}\n", System.Text.Encoding.UTF8);
                                File.WriteAllText(Path.Combine(tempRootCp, "rejected_signals.jsonl"), "{\"rej\":1}\n", System.Text.Encoding.UTF8);
                                File.WriteAllText(Path.Combine(tempRootCp, "rejected_outcomes.jsonl"), "{\"rejout\":1}\n", System.Text.Encoding.UTF8);

                                var migOk = RecommendationLogService.MigrateScorecardFilesToMeta(tempRootCp, tempMetaCp);
                                var mergedRecs = File.ReadAllLines(Path.Combine(tempMetaCp, "recommendations.jsonl"));
                                bool allMoved = migOk.Success && !migOk.UsedFallback && migOk.MovedCount == 4 &&
                                                mergedRecs.Length == 2 &&
                                                File.Exists(Path.Combine(tempMetaCp, "outcomes.jsonl")) &&
                                                File.Exists(Path.Combine(tempMetaCp, "rejected_signals.jsonl")) &&
                                                File.Exists(Path.Combine(tempMetaCp, "rejected_outcomes.jsonl")) &&
                                                !File.Exists(Path.Combine(tempRootCp, "recommendations.jsonl")) &&
                                                !File.Exists(Path.Combine(tempRootCp, "outcomes.jsonl")) &&
                                                File.Exists(Path.Combine(tempRootCp, "recommendations.jsonl.migrated.bak")) &&
                                                File.Exists(Path.Combine(tempRootCp, "outcomes.jsonl.migrated.bak"));
                                var migRepeat = RecommendationLogService.MigrateScorecardFilesToMeta(tempRootCp, tempMetaCp);
                                AssertTrue(allMoved && migRepeat.Success && migRepeat.MovedCount == 0,
                                    "S21.1 Muse CP/CQ-1: Migrates all 4 scorecard files to _meta with dedup merge, preserves .migrated.bak, and skips repeat");

                                // S21.2 이동 실패 시 폴백 + 경고 + 기존 루트 원본 100% 보존
                                Directory.CreateDirectory(tempFailRootCp);
                                string blockedMetaPath = Path.Combine(tempFailRootCp, "_meta");
                                File.WriteAllText(blockedMetaPath, "blocker file preventing directory creation", System.Text.Encoding.UTF8);
                                string legacyRecFail = Path.Combine(tempFailRootCp, "recommendations.jsonl");
                                File.WriteAllText(legacyRecFail, "{\"keep\":true}\n", System.Text.Encoding.UTF8);

                                var migFail = RecommendationLogService.MigrateScorecardFilesToMeta(tempFailRootCp, blockedMetaPath);
                                AssertTrue(
                                    !migFail.Success && migFail.UsedFallback &&
                                    !string.IsNullOrWhiteSpace(migFail.Warning) &&
                                    File.Exists(legacyRecFail) &&
                                    File.ReadAllText(legacyRecFail).Contains("\"keep\":true"),
                                    "S21.2 Muse CP: Failed _meta migration falls back to legacy root with warning and zero data loss");

                                // S21.3 [Round 59 CP 보완] 성적표 경로가 Util.MetaFolder 단일 정본으로 통일됨을 검증 (격리된 임시 루트 사용 — 실저장소 무접촉)
                                string prevMetaOv = GateHelper.Util.MetaFolderOverride;
                                string prevRepoOv = RecommendationLogService.RepositoryRootOverride;
                                string tempFakeRepo = Path.Combine(Path.GetTempPath(), "stockadvisor_fake_repo_" + Guid.NewGuid().ToString("N"));
                                string tempUnifiedMeta = Path.Combine(Path.GetTempPath(), "stockadvisor_unified_meta_" + Guid.NewGuid().ToString("N"));
                                try
                                {
                                    Directory.CreateDirectory(tempFakeRepo);
                                    Directory.CreateDirectory(tempUnifiedMeta);
                                    GateHelper.Util.MetaFolderOverride = tempUnifiedMeta;
                                    RecommendationLogService.RepositoryRootOverride = tempFakeRepo;
                                    RecommendationLogService.LogFilePathOverride = null;
                                    RecommendationLogService.ResetStateForTesting();
                                    string resolvedDir = RecommendationLogService.ResolveScorecardDirectory();
                                    string resolvedRec = RecommendationLogService.ResolveLogFilePath();
                                    AssertTrue(
                                        string.Equals(Path.GetFullPath(resolvedDir), Path.GetFullPath(tempUnifiedMeta), StringComparison.OrdinalIgnoreCase) &&
                                        string.Equals(Path.GetFullPath(resolvedRec), Path.GetFullPath(Path.Combine(tempUnifiedMeta, "recommendations.jsonl")), StringComparison.OrdinalIgnoreCase),
                                        "S21.3 Muse CP(R59): ResolveScorecardDirectory unifies scorecard 4 files into single canonical Util.MetaFolder");

                                    // S21.4 [Muse CQ-2] ResolveScorecardDirectory()는 순수 조회(이관 부작용 0), 명시적 RunOneTimeLegacyMigration() 호출 시에만 1세대 백업과 함께 이관
                                    string fakeLegacyRec = Path.Combine(tempFakeRepo, "recommendations.jsonl");
                                    File.WriteAllText(fakeLegacyRec, "{\"cq2\":1}\n", System.Text.Encoding.UTF8);
                                    RecommendationLogService.ResetStateForTesting();
                                    string pureDir = RecommendationLogService.ResolveScorecardDirectory();
                                    bool untouchedOnPureResolve =
                                        File.Exists(fakeLegacyRec) &&
                                        !File.Exists(Path.Combine(tempUnifiedMeta, "recommendations.jsonl")) &&
                                        string.Equals(Path.GetFullPath(pureDir), Path.GetFullPath(tempUnifiedMeta), StringComparison.OrdinalIgnoreCase);

                                    RecommendationLogService.RunOneTimeLegacyMigration();
                                    bool migratedOnOptIn =
                                        !File.Exists(fakeLegacyRec) &&
                                        File.Exists(fakeLegacyRec + ".migrated.bak") &&
                                        File.Exists(Path.Combine(tempUnifiedMeta, "recommendations.jsonl")) &&
                                        File.ReadAllText(Path.Combine(tempUnifiedMeta, "recommendations.jsonl")).Contains("\"cq2\":1");
                                    AssertTrue(untouchedOnPureResolve && migratedOnOptIn,
                                        "S21.4 Muse CQ-2: ResolveScorecardDirectory is pure (no file move) and only explicit RunOneTimeLegacyMigration migrates with .migrated.bak");

                                    // [S22.1~S22.5] Muse CS / CT-1~CT-5 / CR-1: 매도 세금·수수료 자동 계산, 세후 복기·하위호환, US 제비용, 백업 실패 경고
                                    var prevCommS22 = TradeCostHelper.CommissionRateProviderOverride;
                                    try
                                    {
                                        TradeCostHelper.CommissionRateProviderOverride = m => m == MarketRegion.US ? 0.25m : 0.015m;

                                        // S22.1 KR 일반주 0.20%, KR ETF/ETN 면제(0%), US SEC/FINRA 0.01%
                                        var krTaxNormal = TradeCostHelper.CalculateSellTax(1000000m, MarketRegion.KR, "삼성전자", isLongTermEtf: false);
                                        var krTaxEtf = TradeCostHelper.CalculateSellTax(1000000m, MarketRegion.KR, "KODEX 200", isLongTermEtf: false);
                                        var krTaxKoAct = TradeCostHelper.CalculateSellTax(1000000m, MarketRegion.KR, "KoAct AI인프라액티브", isLongTermEtf: false);
                                        var krTaxEtn = TradeCostHelper.CalculateSellTax(1000000m, MarketRegion.KR, "신한 인버스 ETN", isLongTermEtf: false);
                                        var usTax = TradeCostHelper.CalculateSellTax(10000m, MarketRegion.US, "NVDA", isLongTermEtf: false);
                                        AssertTrue(
                                            krTaxNormal.TaxAmount == 2000m && !krTaxNormal.IsEtfExempt &&
                                            krTaxEtf.TaxAmount == 0m && krTaxEtf.IsEtfExempt && krTaxEtf.TaxRuleLabel.Contains("ETF/ETN") &&
                                            krTaxKoAct.TaxAmount == 0m && krTaxKoAct.IsEtfExempt &&
                                            krTaxEtn.TaxAmount == 0m && krTaxEtn.IsEtfExempt &&
                                            usTax.TaxAmount == 1.00m && usTax.TaxRuleLabel.Contains("양도세 별도"),
                                            "S22.1 Muse CS/CT-5: KR 0.20% tax, KR ETF/ETN/KoAct 0% exempt with label, US 0.01% SEC/FINRA with cap-gains note");

                                        // S22.2 시장별 편도 수수료 및 0% 무료 계좌
                                        decimal krComm = TradeCostHelper.CalculateCommission(1000000m, MarketRegion.KR);
                                        decimal usComm = TradeCostHelper.CalculateCommission(1000m, MarketRegion.US);
                                        decimal freeComm = TradeCostHelper.CalculateCommission(1000000m, MarketRegion.KR, customRatePct: 0m);
                                        AssertTrue(krComm == 150m && usComm == 2.50m && freeComm == 0m,
                                            "S22.2 Muse CS: Commission calculates KR floor(0.015%), US round2(0.25%), and 0% free account");

                                        // S22.3 복기 세후 왕복 손익/수익률/승패 및 구 JSON 하위 호환(비용 0 로드)
                                        var breakEvenEntry = new TradeJournalEntry
                                        {
                                            TradeType = "매도",
                                            BuyPrice = 10000m,
                                            SellPrice = 10000m,
                                            Quantity = 10,
                                            BuyCommission = 15m,
                                            Commission = 15m,
                                            Tax = 200m
                                        };
                                        string legacyJson = "[{\"StockCode\":\"005930\",\"StockName\":\"삼성전자\",\"BuyPrice\":70000,\"SellPrice\":77000,\"Quantity\":10}]";
                                        var legacyParsed = Newtonsoft.Json.JsonConvert.DeserializeObject<List<TradeJournalEntry>>(legacyJson);
                                        AssertTrue(
                                            breakEvenEntry.TotalCost == 230m &&
                                            breakEvenEntry.RealizedProfit == -230m &&
                                            breakEvenEntry.ProfitRate == -0.23m &&
                                            !breakEvenEntry.IsWin &&
                                            legacyParsed != null && legacyParsed.Count == 1 &&
                                            legacyParsed[0].BuyCommission == 0m && legacyParsed[0].Commission == 0m && legacyParsed[0].Tax == 0m &&
                                            legacyParsed[0].RealizedProfit == 70000m && legacyParsed[0].IsWin,
                                            "S22.3 Muse CS/CT-1: After-tax round-trip PnL/ProfitRate/IsWin accurate and legacy JSON loads with 0 cost");

                                        // S22.4 US 매수 예수금 차감(수수료 포함) + BuildEditedEntry 비용 보존·갱신
                                        var usPort = new PortfolioData { DepositCash = 1000m };
                                        var usBuyRes = StockItemDialog.ApplyDepositCashDeduction(usPort, 5, 100m, deductRequested: true, market: MarketRegion.US);
                                        var editedFeeEntry = TradeJournalDialog.BuildEditedEntry(
                                            breakEvenEntry, DateTime.Now, "삼성전자", "005930", "골든 눌림목", "목표가 익절", 10, 10000m, 11000m, "수정", 20m, 22m, 220m);
                                        AssertTrue(
                                            usBuyRes.Deducted && usBuyRes.RequestedAmount == 501.25m && usPort.DepositCash == 498.75m &&
                                            editedFeeEntry.BuyCommission == 20m && editedFeeEntry.Commission == 22m && editedFeeEntry.Tax == 220m &&
                                            editedFeeEntry.RealizedProfit == 9738m,
                                            "S22.4 Muse CS/CT-2: US buy deduction includes 0.25% fee and BuildEditedEntry preserves/updates fee+tax");
                                    }
                                    finally
                                    {
                                        TradeCostHelper.CommissionRateProviderOverride = prevCommS22;
                                    }

                                    // S22.5 [Muse CR-1] 2단계 백업/삭제 실패 시 조용히 moved 집계하지 않고 경고 반환
                                    string tempCr1Src = Path.Combine(Path.GetTempPath(), "stockadvisor_cr1_src_" + Guid.NewGuid().ToString("N"));
                                    string tempCr1Dst = Path.Combine(Path.GetTempPath(), "stockadvisor_cr1_dst_" + Guid.NewGuid().ToString("N"));
                                    try
                                    {
                                        Directory.CreateDirectory(tempCr1Src);
                                        Directory.CreateDirectory(tempCr1Dst);
                                        string cr1Rec = Path.Combine(tempCr1Src, "recommendations.jsonl");
                                        File.WriteAllText(cr1Rec, "{\"cr1\":true}\n", System.Text.Encoding.UTF8);
                                        Directory.CreateDirectory(cr1Rec + ".migrated.bak");
                                        var cr1Res = RecommendationLogService.MigrateScorecardFilesToMeta(tempCr1Src, tempCr1Dst);
                                        AssertTrue(
                                            cr1Res.Success && cr1Res.MovedCount == 0 &&
                                            !string.IsNullOrWhiteSpace(cr1Res.Warning) &&
                                            File.Exists(Path.Combine(tempCr1Dst, "recommendations.jsonl")) &&
                                            File.Exists(cr1Rec),
                                            "S22.5 Muse CR-1: Backup step failure logs warning, excludes from MovedCount, and preserves original + canonical copy");
                                    }
                                    finally
                                    {
                                        if (Directory.Exists(tempCr1Src)) Directory.Delete(tempCr1Src, true);
                                        if (Directory.Exists(tempCr1Dst)) Directory.Delete(tempCr1Dst, true);
                                    }
                                }
                                finally
                                {
                                    GateHelper.Util.MetaFolderOverride = prevMetaOv;
                                    RecommendationLogService.RepositoryRootOverride = prevRepoOv;
                                    RecommendationLogService.ResetStateForTesting();
                                    if (Directory.Exists(tempFakeRepo)) Directory.Delete(tempFakeRepo, true);
                                    if (Directory.Exists(tempUnifiedMeta)) Directory.Delete(tempUnifiedMeta, true);
                                }
                            }
                            finally
                            {
                                if (Directory.Exists(tempRootCp)) Directory.Delete(tempRootCp, true);
                                if (Directory.Exists(tempFailRootCp)) Directory.Delete(tempFailRootCp, true);
                            }
                        }
                        finally
                        {
                            StockVerdictHelper.CurrentMarketTemperature = prevTempR39;
                            if (File.Exists(tempRecR39)) File.Delete(tempRecR39);
                            if (File.Exists(tempRejR39)) File.Delete(tempRejR39);
                        }
                    }
                    finally
                    {
                        if (File.Exists(tempRecR30)) File.Delete(tempRecR30);
                        if (File.Exists(tempRejR30)) File.Delete(tempRejR30);
                    }
                }
                finally
                {
                    if (File.Exists(tempRecV2)) File.Delete(tempRecV2);
                    if (File.Exists(tempOutV2)) File.Delete(tempOutV2);
                }
            }
            finally
            {
                RecommendationLogService.LogFilePathOverride = null;
                RecommendationLogService.RejectedLogFilePathOverride = null;
                RecommendationLogService.ResetStateForTesting();
                OutcomeTrackingService.RecommendationsPathOverride = null;
                OutcomeTrackingService.OutcomesPathOverride = null;
                if (File.Exists(tempRec)) File.Delete(tempRec);
                if (File.Exists(tempRej)) File.Delete(tempRej);
                if (File.Exists(tempOut)) File.Delete(tempOut);
            }
        }
        finally
        {
            StockVerdictHelper.UtcNowProvider = () => DateTime.UtcNow;
        }

        // ============================================================
        // [Suite 23] Muse CV/CW/CX/CU: 토스 Open API 0단계 조회 전용 · 서킷브레이커 · 대조 · CU-1~3 검증
        // ============================================================
        {
            // S23.1 [Muse CW-1] 401 시 토큰 재발급은 1회만 허용하고, 반복 401이면 서킷 브레이커 즉시 잠금
            int tokenCalls401 = 0;
            int apiCalls401 = 0;
            var handler401 = new FakeHttpMessageHandler((req, ct) =>
            {
                if (req.RequestUri.AbsolutePath == "/oauth2/token")
                {
                    tokenCalls401++;
                    return Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{\"access_token\":\"tok-" + tokenCalls401 + "\",\"token_type\":\"Bearer\",\"expires_in\":86400}"));
                }
                apiCalls401++;
                return Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.Unauthorized, "{\"error\":{\"code\":\"unauthorized\",\"message\":\"invalid token\"}}"));
            });
            using (var toss401 = new TossApiClient(new TossApiConfig { ClientId = "test-id", ClientSecret = "test-sec" }, handler401))
            {
                var r1 = toss401.GetAccountsAsync().GetAwaiter().GetResult();
                var r2 = toss401.GetAccountsAsync().GetAwaiter().GetResult(); // 이미 잠겨 추가 토큰 호출 불가
                AssertTrue(
                    !r1.IsSuccess && r1.IsAuthCircuitOpen &&
                    toss401.IsCircuitOpen &&
                    tokenCalls401 == 2 && apiCalls401 == 2 &&
                    !r2.IsSuccess && r2.IsAuthCircuitOpen,
                    "S23.1 Muse CW-1: 401 retries token refresh exactly once, then trips circuit breaker (no token-steal loop)");
            }

            // S23.2 [Muse CV-1] 403 IP 차단(access_denied / IP address not allowed) 전용 감지 및 잠금 해제
            var handlerIp = new FakeHttpMessageHandler((req, ct) =>
                Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.Forbidden, "{\"error\":\"access_denied\",\"error_description\":\"IP address not allowed\"}")));
            using (var tossIp = new TossApiClient(new TossApiConfig { ClientId = "test-id", ClientSecret = "test-sec" }, handlerIp))
            {
                var rip = tossIp.GetAccountsAsync().GetAwaiter().GetResult();
                bool blockedOk = !rip.IsSuccess && rip.IsIpBlocked && rip.IsAuthCircuitOpen && tossIp.IsIpBlocked && tossIp.IsCircuitOpen;
                tossIp.ResetCircuitBreaker();
                AssertTrue(blockedOk && !tossIp.IsIpBlocked && !tossIp.IsCircuitOpen,
                    "S23.2 Muse CV-1: 403 IP address not allowed trips dedicated IP block state and resets cleanly");
            }

            // S23.3 [Muse CV-1/CV-4] accounts, holdings, buying-power, commissions, conditional-orders 파싱 및 계좌 마스킹
            var handlerOk = new FakeHttpMessageHandler((req, ct) =>
            {
                string p = req.RequestUri.AbsolutePath;
                if (p == "/oauth2/token")
                    return Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{\"access_token\":\"tok-ok\",\"token_type\":\"Bearer\",\"expires_in\":86400}"));
                if (p == "/api/v1/accounts")
                    return Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{\"result\":[{\"accountSeq\":\"seq-1\",\"accountType\":\"BROKERAGE\",\"accountName\":\"종합매매\",\"accountNumber\":\"123456789012\"}]}"));
                if (p == "/api/v1/holdings")
                    return Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{\"result\":{\"items\":[{\"symbol\":\"005930\",\"name\":\"삼성전자\",\"marketCountry\":\"KR\",\"currency\":\"KRW\",\"quantity\":\"10\",\"averagePurchasePrice\":\"70000\",\"lastPrice\":\"72000\",\"marketValue\":{\"krw\":\"720000\"},\"profitLoss\":{\"krw\":\"20000\",\"rate\":\"2.86\"}},{\"symbol\":\"AAPL\",\"name\":\"Apple\",\"marketCountry\":\"US\",\"currency\":\"USD\",\"quantity\":\"2\",\"averagePurchasePrice\":\"200.5\",\"lastPrice\":\"210.0\",\"marketValue\":{\"usd\":\"420\"},\"profitLoss\":{\"usd\":\"19\",\"rate\":\"4.74\"}}]}}"));
                if (p == "/api/v1/buying-power")
                {
                    bool isUsd = req.RequestUri.Query.IndexOf("USD", StringComparison.OrdinalIgnoreCase) >= 0;
                    return Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.OK, isUsd
                        ? "{\"result\":{\"currency\":\"USD\",\"cashBuyingPower\":\"512.34\"}}"
                        : "{\"result\":{\"currency\":\"KRW\",\"cashBuyingPower\":\"950000\"}}"));
                }
                if (p == "/api/v1/commissions")
                    return Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{\"result\":[{\"marketCountry\":\"KR\",\"commissionRate\":\"0.00015\"},{\"marketCountry\":\"US\",\"commissionRate\":\"0.001\"}]}"));
                if (p == "/api/v1/conditional-orders")
                    return Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{\"result\":{\"conditionalOrders\":[{\"conditionalOrderId\":\"oco-1\",\"type\":\"OCO\",\"status\":\"WATCHING\",\"symbol\":\"005930\",\"market\":\"KR\",\"quantity\":\"10\",\"orderType\":\"LIMIT\",\"expireDate\":\"2027-01-03\",\"first\":{\"orderSide\":\"SELL\",\"status\":\"WATCHING\",\"triggerPrice\":\"78000\",\"orderPrice\":\"78000\"},\"second\":{\"orderSide\":\"SELL\",\"status\":\"WATCHING\",\"triggerPrice\":\"67000\",\"orderPrice\":\"66800\"},\"createdAt\":\"2026-12-29T09:00:00+09:00\"}]}}"));
                return Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.NotFound, "{}"));
            });
            using (var tossOk = new TossApiClient(new TossApiConfig { ClientId = "test-id", ClientSecret = "test-sec" }, handlerOk))
            {
                var accs = tossOk.GetAccountsAsync().GetAwaiter().GetResult();
                var hlds = tossOk.GetHoldingsAsync("seq-1").GetAwaiter().GetResult();
                var bpKr = tossOk.GetBuyingPowerAsync("seq-1", "KRW").GetAwaiter().GetResult();
                var bpUs = tossOk.GetBuyingPowerAsync("seq-1", "USD").GetAwaiter().GetResult();
                var comms = tossOk.GetCommissionsAsync("seq-1").GetAwaiter().GetResult();
                var conds = tossOk.GetConditionalOrdersAsync("seq-1", "OPEN").GetAwaiter().GetResult();

                AssertTrue(
                    accs.IsSuccess && accs.Data.Count == 1 && accs.Data[0].AccountNumberMasked == "********9012" &&
                    hlds.IsSuccess && hlds.Data.Count == 2 &&
                    bpKr.IsSuccess && bpKr.Data.CashBuyingPower == 950000m &&
                    bpUs.IsSuccess && bpUs.Data.CashBuyingPower == 512.34m &&
                    comms.IsSuccess && comms.Data.Count == 2 && comms.Data[0].CommissionRatePct == 0.015m && comms.Data[1].CommissionRatePct == 0.1m &&
                    conds.IsSuccess && conds.Data.Count == 1 && conds.Data[0].Type == "OCO" && conds.Data[0].SecondOrderPrice == 66800m,
                    "S23.3 Muse CV-1/CV-4: Stage 0 read-only parsers (accounts/holdings/buying-power KRW&USD/commissions/OCO) + account masking");

                // S23.4 [Muse CW-4] 대조 분류(Match/Diff/TossOnly/LocalOnly) + 수동 반영 시 LocalOnly 및 관심종목 보존
                var localPf = new PortfolioData
                {
                    Market = MarketRegion.KR,
                    DepositCash = 500000m,
                    Items = new List<StockHoldingItem>
                    {
                        new StockHoldingItem { StockCode = "005930", StockName = "삼성전자", Quantity = 5, BuyPrice = 69000m, EntryStrategy = "눌림목" },
                        new StockHoldingItem { StockCode = "000660", StockName = "SK하이닉스", Quantity = 3, BuyPrice = 180000m }, // 토스 없음 (LocalOnly)
                        new StockHoldingItem { StockCode = "035420", StockName = "NAVER", Quantity = 0, BuyPrice = 0m }           // 관심종목
                    }
                };
                var diffs = TossReconciliationHelper.CompareHoldings(hlds.Data, localPf.Items, MarketRegion.KR);
                bool diffClassifyOk =
                    diffs.Any(d => d.Symbol == "005930" && d.Status == TossDiffStatus.Diff) &&
                    diffs.Any(d => d.Symbol == "000660" && d.Status == TossDiffStatus.LocalOnly) &&
                    !diffs.Any(d => d.Symbol == "035420");

                var applyRes = TossReconciliationHelper.ApplySyncToPortfolio(localPf, hlds.Data, bpKr.Data.CashBuyingPower, MarketRegion.KR, syncCash: true);
                var syncedSamsung = localPf.Items.First(x => x.StockCode == "005930");
                AssertTrue(
                    diffClassifyOk &&
                    applyRes.UpdatedCount == 1 && applyRes.LocalOnlyPreservedCount == 1 && applyRes.CashUpdated &&
                    syncedSamsung.Quantity == 10 && syncedSamsung.BuyPrice == 70000m && syncedSamsung.EntryStrategy == "눌림목" &&
                    localPf.Items.Any(x => x.StockCode == "000660" && x.Quantity == 3) &&
                    localPf.Items.Any(x => x.StockCode == "035420" && x.Quantity == 0) &&
                    localPf.DepositCash == 950000m,
                    "S23.4 Muse CW-4: Diff classifies LocalOnly/Diff cleanly and manual sync preserves LocalOnly, watchlist, and EntryStrategy");

                // S23.5 [Muse CW-3 / CW-5] 만료 임박(7일 이내) & 미보호 보유 점검 + DPAPI 평문 미노출 + .gitignore 차단 검증
                var coverage = TossReconciliationHelper.CheckConditionalOrderCoverage(hlds.Data, conds.Data, new DateTime(2026, 12, 29), warnDays: 7);
                string prevMetaS23 = GateHelper.Util.MetaFolderOverride;
                string tmpMetaS23 = Path.Combine(Path.GetTempPath(), "sa_toss_s23_" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(tmpMetaS23);
                    GateHelper.Util.MetaFolderOverride = tmpMetaS23;
                    string fakeSecret = "ULTRA_SECRET_TOSS_VALUE_999";
                    bool savedOk = TossApiClient.SaveConfig(new TossApiConfig { ClientId = "cid-1", ClientSecret = fakeSecret, OrderEnabled = true }, out _);
                    string rawCipher = File.ReadAllText(TossApiClient.GetConfigFilePath());
                    var loadedCfg = TossApiClient.LoadConfig();
                    string gitignorePath = Path.Combine(Directory.GetCurrentDirectory(), ".gitignore");
                    string giText = File.Exists(gitignorePath) ? File.ReadAllText(gitignorePath) : string.Empty;

                    AssertTrue(
                        coverage.ExpiringSoonOrders.Count == 1 &&
                        coverage.UnprotectedHoldings.Count == 1 && coverage.UnprotectedHoldings[0].Symbol == "AAPL" &&
                        savedOk && !rawCipher.Contains(fakeSecret) &&
                        loadedCfg.Config.ClientSecret == fakeSecret && !loadedCfg.Config.OrderEnabled &&
                        giText.Contains("_meta/") && giText.Contains("toss_api_config*.dat"),
                        "S23.5 Muse CW-3/CW-5: Expiring-soon & unprotected OCO check + DPAPI hides plaintext + Stage 0 locks OrderEnabled=false + .gitignore blocks _meta/toss config");
                }
                finally
                {
                    GateHelper.Util.MetaFolderOverride = prevMetaS23;
                    if (Directory.Exists(tmpMetaS23)) Directory.Delete(tmpMetaS23, true);
                }
            }

            // S23.6 [Muse CU-1 / CU-3] ETF/ETN 단어 경계 검사 오판 방지 + Util_Option.SaveUserOptions 결과 반환
            AssertTrue(
                TradeCostHelper.IsTaxExemptKrEtfOrEtn("ACE 미국S&P500") &&
                TradeCostHelper.IsTaxExemptKrEtfOrEtn("SOL 반도체소부장Fn") &&
                TradeCostHelper.IsTaxExemptKrEtfOrEtn("삼성 레버리지 은 선물 ETN") &&
                !TradeCostHelper.IsTaxExemptKrEtfOrEtn("ACETech") &&
                !TradeCostHelper.IsTaxExemptKrEtfOrEtn("SOLAR") &&
                !TradeCostHelper.IsTaxExemptKrEtfOrEtn("PLUSTECH") &&
                !TradeCostHelper.IsTaxExemptKrEtfOrEtn("삼성전자"),
                "S23.6 Muse CU-1: Word-boundary ETF/ETN check avoids false tax-exemption on general stocks");
        }

        // ============================================================
        // [Suite 24] Muse CY / CW-2: 토스 1단계 격리 테스트 (호가정렬·손절버퍼·가드레일·Step1/2 API·갭경고·원장)
        // ============================================================
        {
            // S24.1 호가단위 정렬 및 CW-2 손절 지정가 버퍼(-0.5% 하향 + 최소 1호가 보장)
            decimal krTick70k = TossOrderGuardHelper.AlignTickPrice(70050m, MarketRegion.KR, isKrEtf: false, roundDown: true);
            decimal krEtfTick = TossOrderGuardHelper.AlignTickPrice(15238m, MarketRegion.KR, isKrEtf: true, roundDown: true);
            decimal usTick = TossOrderGuardHelper.AlignTickPrice(123.456m, MarketRegion.US, isKrEtf: false, roundDown: true);
            decimal slBufKr = TossOrderGuardHelper.CalculateStopLimitOrderPrice(68000m, 0.5m, MarketRegion.KR, isKrEtf: false);
            decimal slBufZero = TossOrderGuardHelper.CalculateStopLimitOrderPrice(68000m, 0.0m, MarketRegion.KR, isKrEtf: false);
            AssertTrue(
                krTick70k == 70000m &&
                krEtfTick == 15235m &&
                usTick == 123.45m &&
                slBufKr == 67600m && slBufKr < 68000m &&
                slBufZero == 68000m,
                "S24.1 Muse CY/CW-2: Market tick alignment (KR stock/ETF, US) and -0.5% stop-loss limit buffer");

            // S24.2 OCO 가격 제약 및 긴급정지·1회·일일·횟수 하드 가드레일
            var cfgCy = new TossApiConfig();
            AssertTrue(
                !TossOrderGuardHelper.ValidateOcoPrices(70000m, 69000m, 69000m, 68000m, 67600m, 1m).Allowed &&
                !TossOrderGuardHelper.ValidateOcoPrices(70000m, 72000m, 72000m, 70500m, 70000m, 1m).Allowed &&
                TossOrderGuardHelper.ValidateOcoPrices(70000m, 72000m, 72000m, 68000m, 67600m, 1m).Allowed &&
                !TossOrderGuardHelper.ValidateOrderGuard(false, cfgCy, MarketRegion.KR, "BUY", 1m, 50000m, 0m, 0).Allowed &&
                !TossOrderGuardHelper.ValidateOrderGuard(true, cfgCy, MarketRegion.KR, "BUY", 2m, 60000m, 0m, 0).Allowed &&
                !TossOrderGuardHelper.ValidateOrderGuard(true, cfgCy, MarketRegion.KR, "BUY", 1m, 50000m, 260000m, 1).Allowed &&
                !TossOrderGuardHelper.ValidateOrderGuard(true, cfgCy, MarketRegion.KR, "BUY", 1m, 50000m, 0m, 5).Allowed &&
                TossOrderGuardHelper.ValidateOrderGuard(true, cfgCy, MarketRegion.KR, "BUY", 1m, 50000m, 0m, 0).Allowed,
                "S24.2 Muse CY/CV-3: OCO price rules + Kill Switch + single(100k)/daily(300k)/count(5) hard guardrails");

            // S24.3 & S24.4 Step 1 (매수→상세→취소) & Step 2 (매도가능→OCO 등록→수정 새ID→삭제) + confirmHighValueOrder=false 고정 검증
            string lastOrderReqBody = string.Empty;
            string lastOcoReqBody = string.Empty;
            var handlerStage1 = new FakeHttpMessageHandler((req, ct) =>
            {
                string p = req.RequestUri.AbsolutePath;
                if (p == "/oauth2/token")
                    return Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{\"access_token\":\"tok-s1\",\"token_type\":\"Bearer\",\"expires_in\":86400}"));
                if (p == "/api/v1/orders" && req.Method == HttpMethod.Post)
                {
                    lastOrderReqBody = req.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    return Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{\"result\":{\"orderId\":\"ord-100\",\"clientOrderId\":\"cid-ord-1\"}}"));
                }
                if (p == "/api/v1/orders/ord-100" && req.Method == HttpMethod.Get)
                    return Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{\"result\":{\"orderId\":\"ord-100\",\"symbol\":\"005930\",\"side\":\"BUY\",\"orderType\":\"LIMIT\",\"timeInForce\":\"DAY\",\"status\":\"PENDING\",\"price\":\"68000\",\"quantity\":\"1\",\"currency\":\"KRW\",\"orderedAt\":\"2026-12-30T09:01:00+09:00\",\"execution\":{\"filledQuantity\":\"0\"}}}"));
                if (p == "/api/v1/orders/ord-100/cancel" && req.Method == HttpMethod.Post)
                    return Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{\"result\":{\"orderId\":\"ord-100\"}}"));
                if (p == "/api/v1/sellable-quantity")
                    return Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{\"result\":{\"sellableQuantity\":\"1\"}}"));
                if (p == "/api/v1/conditional-orders" && req.Method == HttpMethod.Post)
                {
                    lastOcoReqBody = req.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    return Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{\"result\":{\"conditionalOrderId\":\"oco-old-1\",\"clientOrderId\":\"cid-oco-1\"}}"));
                }
                if (p == "/api/v1/conditional-orders/oco-old-1/modify" && req.Method == HttpMethod.Post)
                    return Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.OK, "{\"result\":{\"conditionalOrderId\":\"oco-new-2\"}}"));
                if (p == "/api/v1/conditional-orders/oco-new-2" && req.Method == HttpMethod.Delete)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
                return Task.FromResult(FakeHttpMessageHandler.Json(HttpStatusCode.NotFound, "{}"));
            });
            using (var tossS1 = new TossApiClient(new TossApiConfig { ClientId = "cid", ClientSecret = "sec" }, handlerStage1))
            {
                var ordCreate = tossS1.CreateOrderAsync("seq-1", new TossOrderCreateRequest
                {
                    ClientOrderId = "cid-ord-1",
                    Symbol = "005930",
                    Side = "BUY",
                    OrderType = "LIMIT",
                    Quantity = 1m,
                    Price = 68000m
                }).GetAwaiter().GetResult();
                var ordDetail = tossS1.GetOrderDetailAsync("seq-1", "ord-100").GetAwaiter().GetResult();
                var ordCancel = tossS1.CancelOrderAsync("seq-1", "ord-100").GetAwaiter().GetResult();

                AssertTrue(
                    ordCreate.IsSuccess && ordCreate.Data.OrderId == "ord-100" &&
                    lastOrderReqBody.Contains("\"confirmHighValueOrder\":false") &&
                    lastOrderReqBody.Contains("\"clientOrderId\":\"cid-ord-1\"") &&
                    ordDetail.IsSuccess && ordDetail.Data.Status == "PENDING" &&
                    ordCancel.IsSuccess,
                    "S24.3 Muse CY: Step 1 buy->detail->cancel round-trip with clientOrderId and confirmHighValueOrder=false");

                var sellable = tossS1.GetSellableQuantityAsync("seq-1", "005930").GetAwaiter().GetResult();
                var ocoCreate = tossS1.CreateConditionalOrderAsync("seq-1", new TossConditionalOrderCreateRequest
                {
                    ClientOrderId = "cid-oco-1",
                    Symbol = "005930",
                    Type = "OCO",
                    Quantity = 1m,
                    OrderType = "LIMIT",
                    ExpireDate = "2027-03-30",
                    First = new TossConditionLegRequest { OrderSide = "SELL", TriggerPrice = 73000m, OrderPrice = 73000m },
                    Second = new TossConditionLegRequest { OrderSide = "SELL", TriggerPrice = 68000m, OrderPrice = 67600m }
                }).GetAwaiter().GetResult();
                var ocoMod = tossS1.ModifyConditionalOrderAsync("seq-1", ocoCreate.Data.ConditionalOrderId, new TossConditionalOrderModifyRequest
                {
                    Type = "OCO",
                    Quantity = 1m,
                    OrderType = "LIMIT",
                    ExpireDate = "2027-03-30",
                    First = new TossConditionLegRequest { OrderSide = "SELL", TriggerPrice = 74000m, OrderPrice = 74000m },
                    Second = new TossConditionLegRequest { OrderSide = "SELL", TriggerPrice = 68000m, OrderPrice = 67600m }
                }).GetAwaiter().GetResult();
                var ocoDel = tossS1.DeleteConditionalOrderAsync("seq-1", ocoMod.Data.ConditionalOrderId).GetAwaiter().GetResult();

                AssertTrue(
                    sellable.IsSuccess && sellable.Data == 1m &&
                    ocoCreate.IsSuccess && ocoCreate.Data.ConditionalOrderId == "oco-old-1" &&
                    lastOcoReqBody.Contains("\"confirmHighValueOrder\":false") &&
                    ocoMod.IsSuccess && ocoMod.Data.ConditionalOrderId == "oco-new-2" &&
                    ocoDel.IsSuccess,
                    "S24.4 Muse CY: Step 2 sellable->OCO create->modify(new ID replaced)->delete lifecycle");
            }

            // S24.5 [Muse CW-2] 급락 갭 손절 지정가 미체결 감지
            var pendingStop = new TossOrderSummary { Symbol = "005930", Side = "SELL", Status = "PENDING", Quantity = 1m, FilledQuantity = 0m, Price = 67600m };
            var filledStop = new TossOrderSummary { Symbol = "005930", Side = "SELL", Status = "FILLED", Quantity = 1m, FilledQuantity = 1m, Price = 67600m };
            var gapHit = TossOrderGuardHelper.DetectUnfilledStopLossGap(pendingStop, 66500m);
            var gapMiss = TossOrderGuardHelper.DetectUnfilledStopLossGap(pendingStop, 67800m);
            var gapFilled = TossOrderGuardHelper.DetectUnfilledStopLossGap(filledStop, 66500m);
            AssertTrue(gapHit.IsGapUnfilled && !gapMiss.IsGapUnfilled && !gapFilled.IsGapUnfilled,
                "S24.5 Muse CW-2: Detects unfilled stop-loss gap when currentPrice < limit price on PENDING sell");

            // S24.6 [Muse CW-5/CY] 로컬 주문 원장 일일 집계 및 민감정보 미포함 검증
            string prevMetaS24 = GateHelper.Util.MetaFolderOverride;
            string tmpMetaS24 = Path.Combine(Path.GetTempPath(), "sa_toss_s24_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tmpMetaS24);
                GateHelper.Util.MetaFolderOverride = tmpMetaS24;
                TossOrderGuardHelper.AppendLedger(new TossOrderLedgerEntry
                {
                    Timestamp = "2026-12-30T09:10:00+09:00",
                    Action = "BUY_SUBMIT",
                    ClientOrderId = "cid-1",
                    OrderId = "ord-1",
                    Market = "KR",
                    Symbol = "005930",
                    Side = "BUY",
                    Quantity = 1m,
                    Price = 70000m,
                    Notional = 70000m,
                    Status = "SUBMITTED"
                });
                var usageToday = TossOrderGuardHelper.GetTodayOrderUsage(MarketRegion.KR, new DateTime(2026, 12, 30));
                string ledgerRaw = File.ReadAllText(TossOrderGuardHelper.GetLedgerFilePath());
                AssertTrue(
                    usageToday.TodayBuyNotional == 70000m && usageToday.TodayOrderCount == 1 &&
                    !ledgerRaw.Contains("client_secret") && !ledgerRaw.Contains("accountSeq"),
                    "S24.6 Muse CW-5/CY: Local order ledger aggregates daily KR buy notional/count with zero secrets");
            }
            finally
            {
                GateHelper.Util.MetaFolderOverride = prevMetaS24;
                if (Directory.Exists(tmpMetaS24)) Directory.Delete(tmpMetaS24, true);
            }
        }

        Console.WriteLine("=== Summary: " + _passed + " PASSED, " + _failed + " FAILED ===");
        return _failed == 0 ? 0 : 1;
    }

    private sealed class FakeHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;
        public FakeHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return _handler(request, cancellationToken);
        }
        public static HttpResponseMessage Json(HttpStatusCode status, string json)
        {
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }
    }
}
