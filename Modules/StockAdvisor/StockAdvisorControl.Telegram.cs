using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;
using GateHelper.StockAdvisor.Services;

namespace GateHelper.StockAdvisor
{
    public partial class StockAdvisorControl
    {
        #region [Telegram Two-Way Remote Query Bot]

        private bool _isPollingTelegram = false;
        private DateTime _telegramManualMarketOverrideUntilUtc = DateTime.MinValue;

        private void SetupTelegramPollTimer()
        {
            // [Muse CG-10 후속] 시장 전환 재호출 시 기존 타이머가 누적되지 않도록 정리 후 재생성
            if (_telegramPollTimer != null)
            {
                _telegramPollTimer.Stop();
                _telegramPollTimer.Dispose();
                _telegramPollTimer = null;
            }

            _telegramPollTimer = new Timer { Interval = 5000 }; // 기본 5초 경량 폴링 (심야 자동 20초 절전)
            _telegramPollTimer.Tick += async (s, e) =>
            {
                if (_isPollingTelegram) return;
                if (_portfolio == null || !_portfolio.EnableMobilePushAlert) return;
                if (string.IsNullOrWhiteSpace(_portfolio.TelegramBotToken) || string.IsNullOrWhiteSpace(_portfolio.TelegramChatId)) return;

                // 활성 시장별 활동 시간대 5초 빠른 응답 / 심야 20초 절전 (KR: KST 07~21시, US: ET 08~19시)
                int activeHour = _activeMarket == MarketRegion.US
                    ? StockVerdictHelper.UsNow.Hour
                    : StockVerdictHelper.KstNow.Hour;
                bool isFastWindow = _activeMarket == MarketRegion.US
                    ? (activeHour >= 8 && activeHour < 20)
                    : (activeHour >= 7 && activeHour < 22);
                if (!isFastWindow && _portfolio.EnableAutoMarketSwitchForAlerts &&
                    (StockVerdictHelper.IsKrxRegularMarketHours() || StockVerdictHelper.IsUsRegularMarketHours()))
                {
                    isFastWindow = true;
                }
                int targetInterval = isFastWindow ? 5000 : 20000;
                if (_telegramPollTimer != null && _telegramPollTimer.Interval != targetInterval)
                {
                    _telegramPollTimer.Interval = targetInterval;
                }

                _isPollingTelegram = true;
                try
                {
                    await MobilePushAlertService.PollAndHandleTelegramCommandsAsync(_portfolio, HandleTelegramCommandAsync);
                }
                catch { }
                finally
                {
                    _isPollingTelegram = false;
                }
            };
            _telegramPollTimer.Start();
        }

        private (List<StockHoldingItem> Items, decimal DepositCash, string MarketThermo, string SyncTimeText) CapturePortfolioSnapshotSafe()
        {
            Func<(List<StockHoldingItem>, decimal, string, string)> capture = () =>
            {
                var items = _portfolio?.Items?.ToList() ?? new List<StockHoldingItem>();
                decimal cash = _portfolio?.DepositCash ?? 0m;
                string thermo = _marketTemperature?.BadgeText ?? "체온 정보 수집 대기 중";
                string syncText = !_lastPriceRefreshSuccessTime.HasValue
                    ? "미동기화"
                    : _lastPriceRefreshSuccessTime.Value.ToString("MM/dd HH:mm");
                return (items, cash, thermo, syncText);
            };

            try
            {
                if (this.IsHandleCreated && !this.IsDisposed && this.InvokeRequired)
                {
                    return ((List<StockHoldingItem>, decimal, string, string))this.Invoke(capture);
                }
                return capture();
            }
            catch
            {
                return (new List<StockHoldingItem>(), 0m, "조회 오류", "미동기화");
            }
        }

        private async Task<string> HandleTelegramCommandAsync(string rawText)
        {
            string cmd = (rawText ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(cmd)) return string.Empty;

            if (cmd.Equals("/help", StringComparison.OrdinalIgnoreCase) ||
                cmd.Equals("/start", StringComparison.OrdinalIgnoreCase) ||
                cmd == "/도움" || cmd == "도움" || cmd == "?")
            {
                return "🤖 [StockAdvisor 주식 참모 원격 명령어 안내]\n" +
                       "• /kr · /us : 국내(KR) / 미국(US) 시장 원격 전환 (30분 고정)\n" +
                       "• /자동 : 개장 시장 자동 전환 모드 복귀\n" +
                       "• /잔고 : 내 보유 계좌 평가손익 및 종목별 현황\n" +
                       "• /추천 : 내 보유·관심 종목 중 [매수추천] 조회\n" +
                       "• /전체추천 (또는 /주도주) : 시장 전체 주도주 스캔 → 신규 매수추천 자동 관심등록 + 브리핑\n" +
                       "• /금액설정 200 (또는 해제) : 가격 필터 설정 (KR: 만원 단위 / US: 달러 단위)\n" +
                       "• /체온 : 현재 시장 체온 및 증시 온도계\n" +
                       "• 종목명 (예: LG전자, NVDA) : 해당 종목 실시간 시세·AI타점·링크 조회";
            }

            // 원격 시장 수동 전환 명령어 (/kr, /us, /국내, /미국, /자동)
            bool reqKr = cmd.Equals("/kr", StringComparison.OrdinalIgnoreCase) || cmd.Equals("kr", StringComparison.OrdinalIgnoreCase) ||
                         cmd == "/국내" || cmd == "국내" || cmd == "/한국" || cmd == "한국";
            bool reqUs = cmd.Equals("/us", StringComparison.OrdinalIgnoreCase) || cmd.Equals("us", StringComparison.OrdinalIgnoreCase) ||
                         cmd == "/미국" || cmd == "미국";
            bool reqAuto = cmd.Equals("/auto", StringComparison.OrdinalIgnoreCase) || cmd == "/자동" || cmd == "자동";

            if (reqKr || reqUs)
            {
                if (_isAiDiagnosing || _isRefreshingPrice)
                {
                    return "⏳ 현재 시세/AI 진단이 진행 중입니다. 몇 초 뒤 다시 /kr 또는 /us 를 입력해 주세요.";
                }

                MarketRegion target = reqUs ? MarketRegion.US : MarketRegion.KR;
                try
                {
                    if (this.IsHandleCreated && !this.IsDisposed)
                    {
                        Action doSwitch = () =>
                        {
                            SwitchMarket(target);
                            if (_portfolio != null && _portfolio.EnableAutoMarketSwitchForAlerts == false)
                            {
                                // 수동 전환 시 기존 자동전환 설정은 건드리지 않고 30분 임시 고정만 적용
                            }
                        };
                        if (this.InvokeRequired) this.Invoke(doSwitch);
                        else doSwitch();
                    }
                    _telegramManualMarketOverrideUntilUtc = DateTime.UtcNow.AddMinutes(30);
                }
                catch (Exception ex)
                {
                    return $"❌ 시장 전환 실패: {ex.Message}";
                }

                var swSnap = CapturePortfolioSnapshotSafe();
                int hCnt = swSnap.Items.Count(x => !x.IsWatchlist && x.Quantity > 0);
                int wCnt = swSnap.Items.Count(x => x.IsWatchlist);
                string flag = target == MarketRegion.US ? "🇺🇸 미국 주식(US)" : "🇰🇷 국내 주식(KR)";
                return $"✅ [{flag} 모드로 전환 완료]\n" +
                       $"• 등록 종목: 보유 {hCnt}개 / 관심 {wCnt}개 (기준: {swSnap.SyncTimeText})\n" +
                       $"• 앞으로 30분간 {target} 모드로 고정되며, /잔고·/추천·/체온이 해당 시장 기준으로 조회됩니다.\n" +
                       $"• (자동 시장 전환 즉시 복귀: /자동)";
            }

            if (reqAuto)
            {
                _telegramManualMarketOverrideUntilUtc = DateTime.MinValue;
                try
                {
                    if (this.IsHandleCreated && !this.IsDisposed)
                    {
                        if (this.InvokeRequired) this.Invoke(new Action(() => TryAutoSwitchToOpenMarket()));
                        else TryAutoSwitchToOpenMarket();
                    }
                }
                catch { }
                string curFlag = _activeMarket == MarketRegion.US ? "🇺🇸 미국(US)" : "🇰🇷 국내(KR)";
                return $"🌐 [개장 시장 자동 전환 복귀 완료]\n• 현재 활성 시장: {curFlag}";
            }

            // 자동 전환 옵션이 켜져 있고 수동 고정 중이 아니면, 현재 개장 중인 시장(KR/US)으로 자동 전환 후 조회
            if (DateTime.UtcNow >= _telegramManualMarketOverrideUntilUtc)
            {
                try
                {
                    if (this.IsHandleCreated && !this.IsDisposed)
                    {
                        if (this.InvokeRequired) this.Invoke(new Action(() => TryAutoSwitchToOpenMarket()));
                        else TryAutoSwitchToOpenMarket();
                    }
                }
                catch { }
            }

            var snapshot = CapturePortfolioSnapshotSafe();
            var itemsSnapshot = snapshot.Items;
            string syncStamp = snapshot.SyncTimeText;
            MarketRegion activeMkt = _activeMarket;
            string mktTag = activeMkt == MarketRegion.US ? "[US]" : "[KR]";

            // 가격 필터 원격 설정 (/금액설정 200, /금액설정 해제, /금액설정)
            if (cmd.StartsWith("/금액설정", StringComparison.OrdinalIgnoreCase) || cmd.StartsWith("금액설정", StringComparison.OrdinalIgnoreCase))
            {
                string arg = cmd.TrimStart('/').Substring("금액설정".Length).Trim();
                bool isUsMkt = activeMkt == MarketRegion.US;
                string unitLabel = isUsMkt ? "달러($)" : "만원";

                if (string.IsNullOrEmpty(arg))
                {
                    string curState = MarketLeaderRadarDialog.SavedUseMaxPrice && !string.IsNullOrWhiteSpace(MarketLeaderRadarDialog.SavedMaxPriceManText)
                        ? (isUsMkt ? $"${MarketLeaderRadarDialog.SavedMaxPriceManText} 이하" : $"{MarketLeaderRadarDialog.SavedMaxPriceManText}만원 이하")
                        : "미설정 (전체 가격대)";
                    return $"💵 {mktTag} [현재 가격 필터 설정]\n" +
                           $"• 현재 설정: {curState}\n" +
                           $"• 변경 예시: /금액설정 {(isUsMkt ? "200" : "30")} ({unitLabel} 기준)\n" +
                           $"• 필터 해제: /금액설정 해제 (또는 /금액설정 0)";
                }

                bool clearFilter = arg == "0" || arg.Equals("해제", StringComparison.OrdinalIgnoreCase) ||
                                   arg.Equals("off", StringComparison.OrdinalIgnoreCase) || arg.Equals("전체", StringComparison.OrdinalIgnoreCase);

                if (clearFilter)
                {
                    Action clearAct = () =>
                    {
                        MarketLeaderRadarDialog.SavedUseMaxPrice = false;
                        if (_portfolio != null)
                        {
                            _portfolio.RadarUseMaxPrice = false;
                            SavePortfolio();
                        }
                    };
                    try
                    {
                        if (this.IsHandleCreated && !this.IsDisposed)
                        {
                            if (this.InvokeRequired) this.Invoke(clearAct);
                            else clearAct();
                        }
                    }
                    catch { }
                    return $"✅ {mktTag} [가격 필터 해제 완료]\n• 이제 /전체추천 시 전체 가격대에서 매수추천 종목을 탐색합니다.";
                }

                string numericOnly = arg.Replace(",", "").Replace("$", "").Replace("만원", "").Replace("원", "").Replace("달러", "").Trim();
                if (!decimal.TryParse(numericOnly, out decimal parsedVal) || parsedVal <= 0m)
                {
                    return $"❓ 올바른 금액을 입력해 주세요.\n• 예시: /금액설정 {(isUsMkt ? "200" : "30")} 또는 /금액설정 해제";
                }

                // KR에서 원 단위(예: 300000)로 입력한 경우 자동으로 만원 단위(30)로 보정
                if (!isUsMkt && parsedVal >= 10000m)
                {
                    parsedVal = Math.Round(parsedVal / 10000m, 0);
                }
                string normalizedText = ((long)Math.Round(parsedVal, 0)).ToString();

                Action setAct = () =>
                {
                    MarketLeaderRadarDialog.SavedUseMaxPrice = true;
                    MarketLeaderRadarDialog.SavedMaxPriceManText = normalizedText;
                    if (_portfolio != null)
                    {
                        _portfolio.RadarUseMaxPrice = true;
                        _portfolio.RadarMaxPriceMan = normalizedText;
                        SavePortfolio();
                    }
                };
                try
                {
                    if (this.IsHandleCreated && !this.IsDisposed)
                    {
                        if (this.InvokeRequired) this.Invoke(setAct);
                        else setAct();
                    }
                }
                catch { }

                string appliedText = isUsMkt ? $"${normalizedText} 이하" : $"{normalizedText}만원 이하";
                return $"✅ {mktTag} [가격 필터 설정 완료: {appliedText}]\n• 이제 /전체추천(또는 /주도주) 입력 시 {appliedText} 종목만 선별합니다.";
            }

            // 시장 전체 주도주 스캔 → 신규 매수추천 자동 관심등록 + 브리핑 (/전체추천, /주도주)
            if (cmd == "/전체추천" || cmd == "전체추천" || cmd == "/주도주" || cmd == "주도주")
            {
                bool isUsMkt = activeMkt == MarketRegion.US;
                bool excludeEtf = MarketLeaderRadarDialog.SavedExcludeEtf;
                bool useMaxPrice = MarketLeaderRadarDialog.SavedUseMaxPrice;
                decimal maxPriceVal = 0m;
                if (useMaxPrice)
                {
                    decimal.TryParse((MarketLeaderRadarDialog.SavedMaxPriceManText ?? string.Empty).Trim(), out maxPriceVal);
                }

                string filterLabel = (useMaxPrice && maxPriceVal > 0m)
                    ? (isUsMkt ? $"${maxPriceVal:N0} 이하" : $"{maxPriceVal:N0}만원 이하")
                    : "전체 가격대";

                List<MarketLeaderItem> leaders;
                try
                {
                    leaders = await MarketLeaderRadarService.ScanMarketLeadersAsync(forceRefresh: false).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    return $"❌ {mktTag} 시장 주도주 스캔 오류: {ex.Message}";
                }

                if (leaders == null || leaders.Count == 0)
                {
                    return $"⚠️ {mktTag} 시장 주도주 데이터를 불러오지 못했습니다. 잠시 후 다시 시도해 주세요.";
                }

                IEnumerable<MarketLeaderItem> q = leaders;
                if (excludeEtf) q = q.Where(x => !x.IsEtf);
                if (useMaxPrice && maxPriceVal > 0m)
                {
                    decimal maxLimit = isUsMkt ? maxPriceVal : (maxPriceVal * 10000m);
                    q = q.Where(x => x.CurrentPrice > 0m && x.CurrentPrice <= maxLimit);
                }

                var candidates = q.Where(x =>
                        x.IsScanned &&
                        !string.IsNullOrWhiteSpace(x.StockCode) &&
                        !x.HasCriticalLandmine &&
                        x.CanBuy &&
                        x.ChangeRate > StockVerdictHelper.PlungeThresholdPercent &&
                        (x.Grade == PositionGrade.A || x.Grade == PositionGrade.B))
                    .OrderByDescending(x => x.FinalScore)
                    .ThenBy(x => x.Rsi)
                    .ToList();

                if (candidates.Count == 0)
                {
                    return $"🔍 {mktTag} [전체 매수추천 스캔 결과] (필터: {filterLabel})\n현재 조건을 통과한 시장 매수추천 주도주가 없습니다.";
                }

                var existingCodes = new HashSet<string>(
                    itemsSnapshot.Select(x => (x.StockCode ?? string.Empty).Trim().TrimStart('0')),
                    StringComparer.OrdinalIgnoreCase);

                var newlyAddedCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                const int maxAutoRegister = 10; // 폭주 방지 안전 캡

                var toRegister = candidates
                    .Where(x => !existingCodes.Contains(x.StockCode.Trim().TrimStart('0')))
                    .Take(maxAutoRegister)
                    .ToList();

                if (toRegister.Count > 0 && this.IsHandleCreated && !this.IsDisposed)
                {
                    try
                    {
                        Action registerAct = () =>
                        {
                            foreach (var cand in toRegister)
                            {
                                AddStockToWatchlist(cand.StockCode, cand.StockName, cand.CurrentPrice);
                                newlyAddedCodes.Add(cand.StockCode.Trim().TrimStart('0'));
                            }
                        };
                        if (this.InvokeRequired) this.Invoke(registerAct);
                        else registerAct();
                    }
                    catch { }
                }

                var outLines = new List<string>
                {
                    $"🚀 {mktTag} [시장 전체 매수추천 ({candidates.Count}건)] (필터: {filterLabel})",
                    newlyAddedCodes.Count > 0
                        ? $"🆕 신규 {newlyAddedCodes.Count}종목 관심목록 자동 등록 완료!"
                        : "ℹ️ 포착된 종목은 이미 내 목록에 등록되어 있습니다.",
                    "────────────────────"
                };

                int rIdx = 1;
                foreach (var c in candidates.Take(10))
                {
                    string normCode = c.StockCode.Trim().TrimStart('0');
                    string statusTag = newlyAddedCodes.Contains(normCode) ? "🆕신규등록" : "기등록";
                    decimal buyP = c.RecommendedBuyPrice > 0m ? c.RecommendedBuyPrice : c.SupportPrice;
                    decimal tgtP = c.RecommendedTargetPrice;
                    decimal stpP = c.TargetStopPrice > 0m
                        ? c.TargetStopPrice
                        : (c.SupportPrice > 0m ? Math.Round(c.SupportPrice * 0.97m, isUsMkt ? 2 : 0) : 0m);
                    decimal baseP = buyP > 0m ? buyP : c.CurrentPrice;

                    string chgS = c.ChangeRate >= 0m ? "+" : "";
                    string buyS = buyP > 0m ? MarketFormatHelper.FormatPrice(buyP, activeMkt) : "미산출";
                    string tgtS = tgtP > 0m
                        ? (baseP > 0m ? $"{MarketFormatHelper.FormatPrice(tgtP, activeMkt)} ({(tgtP - baseP) / baseP * 100m:+0.0;-0.0}%)" : MarketFormatHelper.FormatPrice(tgtP, activeMkt))
                        : "미산출";
                    string stpS = stpP > 0m
                        ? (baseP > 0m ? $"{MarketFormatHelper.FormatPrice(stpP, activeMkt)} ({(stpP - baseP) / baseP * 100m:+0.0;-0.0}%)" : MarketFormatHelper.FormatPrice(stpP, activeMkt))
                        : "미산출";

                    outLines.Add($"{rIdx}. {c.StockName} ({c.StockCode}) [{c.FinalScore}점/{statusTag}]");
                    outLines.Add($"   • 현재가: {MarketFormatHelper.FormatPrice(c.CurrentPrice, activeMkt)} ({chgS}{c.ChangeRate:F2}%)");
                    outLines.Add($"   • 매수추천가: {buyS}");
                    outLines.Add($"   • 이익목표가: {tgtS}");
                    outLines.Add($"   • 손절가: {stpS}");
                    rIdx++;
                }

                if (candidates.Count > 10)
                {
                    outLines.Add($"... 외 {candidates.Count - 10}건 (가격 필터 축소: /금액설정)");
                }
                return string.Join("\n", outLines);
            }

            if (cmd == "/잔고" || cmd == "잔고")
            {
                var holdings = itemsSnapshot.Where(x => !x.IsWatchlist && x.Quantity > 0).ToList();
                decimal totalEval = holdings.Sum(x => x.TotalEvalAmount);
                decimal totalBuy = holdings.Sum(x => x.TotalBuyAmount);
                decimal totalPnl = totalEval - totalBuy;
                decimal totalRate = totalBuy > 0 ? Math.Round(totalPnl / totalBuy * 100m, 2) : 0m;
                decimal cash = snapshot.DepositCash;

                var lines = new List<string>
                {
                    $"💼 {mktTag} [내 계좌 실시간 잔고 브리핑] (기준: {syncStamp})",
                    $"• 총 자산: {MarketFormatHelper.Fmt((totalEval + cash))} (예수금: {MarketFormatHelper.Fmt(cash)})",
                    $"• 주식 평가: {MarketFormatHelper.Fmt(totalEval)}",
                    $"• 평가 손익: {MarketFormatHelper.FmtSigned(totalPnl)} ({totalRate:+0.00;-0.00}%)",
                    "────────────────────"
                };

                foreach (var h in holdings.OrderByDescending(x => x.TotalEvalAmount))
                {
                    string sign = h.ProfitRate >= 0 ? "+" : "";
                    lines.Add($"• {h.StockName} ({h.Quantity}주): {MarketFormatHelper.Fmt(h.CurrentPrice)} ({sign}{h.ProfitRate:F2}%)");
                }
                if (holdings.Count == 0) lines.Add("• 현재 보유 중인 주식이 없습니다.");
                return string.Join("\n", lines);
            }

            if (cmd == "/추천" || cmd == "추천")
            {
                // [Muse BZ] 메인 화면 우선순위(BuyPriorityRankService)와 100% 동일한 순서로 정렬
                var buyRanks = BuyPriorityRankService.RankCandidates(itemsSnapshot);
                var picks = itemsSnapshot
                    .Where(x => !x.IsLongTermEtf && !MarketLeaderRadarService.IsEtfStock(x.StockName))
                    .Select(x =>
                    {
                        var v = StockVerdictHelper.Evaluate(x);
                        buyRanks.TryGetValue(BuyPriorityRankService.NormalizeCode(x.StockCode), out var rInfo);
                        return new { Item = x, Verdict = v, RankInfo = rInfo };
                    })
                    .Where(x => x.Verdict.CanBuy)
                    .OrderBy(x => x.RankInfo != null ? x.RankInfo.Rank : int.MaxValue)
                    .ThenByDescending(x => x.Item.FinalScore)
                    .ThenBy(x => x.Item.Rsi)
                    .ToList();

                if (picks.Count == 0)
                {
                    return $"🟢 {mktTag} [매수추천 종목 현황] (기준: {syncStamp})\n현재 등록된 종목 중 즉시 매수추천 타점에 진입한 종목이 없습니다.";
                }

                var lines = new List<string>
                {
                    $"🟢 {mktTag} [현재 매수추천 종목 ({picks.Count}건)] (기준: {syncStamp})",
                    "────────────────────"
                };

                int idx = 1;
                foreach (var p in picks.Take(10))
                {
                    var itm = p.Item;
                    decimal buyPrice = itm.RecommendedBuyPrice > 0 ? itm.RecommendedBuyPrice : itm.SupportPrice;
                    decimal targetPrice = itm.RecommendedTargetPrice > 0 ? itm.RecommendedTargetPrice : itm.ResistancePrice;
                    decimal stopPrice = itm.TargetStopPrice > 0
                        ? itm.TargetStopPrice
                        : (itm.SupportPrice > 0 ? Math.Round(itm.SupportPrice * 0.97m, 0) : 0m);
                    decimal basePrice = buyPrice > 0 ? buyPrice : itm.CurrentPrice;

                    string pickChgSign = itm.ChangeRate >= 0 ? "+" : "";
                    string buyStr = buyPrice > 0 ? $"{MarketFormatHelper.Fmt(buyPrice)}" : "미산출";
                    string targetStr = targetPrice > 0
                        ? (basePrice > 0 ? $"{MarketFormatHelper.Fmt(targetPrice)} ({(targetPrice - basePrice) / basePrice * 100m:+0.0;-0.0}%)" : $"{MarketFormatHelper.Fmt(targetPrice)}")
                        : "미산출";
                    string stopStr = stopPrice > 0
                        ? (basePrice > 0 ? $"{MarketFormatHelper.Fmt(stopPrice)} ({(stopPrice - basePrice) / basePrice * 100m:+0.0;-0.0}%)" : $"{MarketFormatHelper.Fmt(stopPrice)}")
                        : "미산출";
                    string holdTag = itm.IsWatchlist ? "신규" : "추매";
                    string mineTag = LandmineHelper.GetSimplifiedBadge(itm).Text;
                    string warnTag = StockVerdictHelper.IsMarketWarningActive(itm) ? "/⚠경보" : string.Empty;

                    lines.Add($"{idx}. {itm.StockName} ({itm.StockCode}) [{itm.FinalScore}점/{holdTag}/{mineTag}{warnTag}]");
                    lines.Add($"   • 현재가: {MarketFormatHelper.Fmt(itm.CurrentPrice)} ({pickChgSign}{itm.ChangeRate:F2}%)");
                    lines.Add($"   • 매수추천가: {buyStr}");
                    lines.Add($"   • 이익목표가: {targetStr}");
                    lines.Add($"   • 손절가: {stopStr}");
                    idx++;
                }

                if (picks.Count > 10)
                {
                    lines.Add($"... 외 {picks.Count - 10}건 (종목명 입력 시 개별 상세 조회)");
                }
                return string.Join("\n", lines);
            }

            if (cmd == "/체온" || cmd == "체온" || cmd == "/시장" || cmd == "시장")
            {
                return $"🌡️ {mktTag} [실시간 시장 체온] (기준: {syncStamp})\n• 현재 상태: {snapshot.MarketThermo}\n• 등록 종목: 보유 {itemsSnapshot.Count(x => !x.IsWatchlist)}개 / 관심 {itemsSnapshot.Count(x => x.IsWatchlist)}개";
            }

            // 종목명 또는 종목코드 검색
            string query = cmd.TrimStart('/');
            var matched = itemsSnapshot.FirstOrDefault(x =>
                x.StockName.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                x.StockCode.TrimStart('0').Equals(query.TrimStart('0'), StringComparison.OrdinalIgnoreCase))
                ?? itemsSnapshot.FirstOrDefault(x => x.StockName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);

            if (matched == null)
            {
                return $"❓ 등록된 보유/관심 종목에서 '{query}'을(를) 찾지 못했습니다.\n(명령어: /잔고, /추천, /체온, /도움)";
            }

            var verdict = StockVerdictHelper.Evaluate(matched);
            string chgSign = matched.ChangeRate >= 0 ? "+" : "";
            decimal tgt = matched.RecommendedTargetPrice > 0 ? matched.RecommendedTargetPrice : matched.ResistancePrice;
            decimal stp = matched.TargetStopPrice > 0 ? matched.TargetStopPrice : (matched.SupportPrice > 0 ? matched.SupportPrice * 0.97m : 0m);
            string link = MobilePushAlertService.BuildNaverMobileUrl(matched.StockCode, matched.ReutersCode);

            return $"📊 {mktTag} [{matched.StockName} ({matched.StockCode})] (기준: {syncStamp})\n" +
                   $"• 현재가: {MarketFormatHelper.Fmt(matched.CurrentPrice)} ({chgSign}{matched.ChangeRate:F2}%)\n" +
                   $"• 종합 점수: {matched.FinalScore}점 / 10점 | 최종액션: [{verdict.BadgeText}]\n" +
                   $"• 권고 매수가: {MarketFormatHelper.Fmt(matched.RecommendedBuyPrice)}\n" +
                   $"• 목표가: {MarketFormatHelper.Fmt(tgt)} | 손절가: {MarketFormatHelper.Fmt(stp)}\n" +
                   $"• 14일 RSI: {matched.Rsi:F1} | 수급: {matched.MajorSupplyBadge}\n" +
                   $"👉 네이버 증권: {link}";
        }

        #endregion
    }
}
