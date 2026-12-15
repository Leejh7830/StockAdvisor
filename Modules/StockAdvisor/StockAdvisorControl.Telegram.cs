using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;
using GateHelper.StockAdvisor.Services;

namespace GateHelper.StockAdvisor
{
    public partial class StockAdvisorControl
    {
        #region [Telegram Two-Way Remote Query Bot]

        private bool _isPollingTelegram = false;

        private void SetupTelegramPollTimer()
        {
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
                    await MobilePushAlertService.PollAndHandleTelegramCommandsAsync(_portfolio, HandleTelegramCommand);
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

        private string HandleTelegramCommand(string rawText)
        {
            string cmd = (rawText ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(cmd)) return string.Empty;

            if (cmd.Equals("/help", StringComparison.OrdinalIgnoreCase) ||
                cmd.Equals("/start", StringComparison.OrdinalIgnoreCase) ||
                cmd == "/도움" || cmd == "도움" || cmd == "?")
            {
                return "🤖 [StockAdvisor 주식 참모 원격 명령어 안내]\n" +
                       "• /잔고 : 내 보유 계좌 평가손익 및 종목별 현황\n" +
                       "• /추천 : 지금 [매수추천] 종목 (현재가·매수가·목표가·손절가)\n" +
                       "• /체온 : 현재 시장 체온 및 증시 온도계\n" +
                       "• 종목명 (예: LG전자) : 해당 종목 실시간 시세·AI타점·링크 조회";
            }

            // 자동 전환 옵션이 켜져 있으면 현재 개장 중인 시장(KR/US)으로 자동 전환 후 조회
            try
            {
                if (this.IsHandleCreated && !this.IsDisposed)
                {
                    if (this.InvokeRequired) this.Invoke(new Action(() => TryAutoSwitchToOpenMarket()));
                    else TryAutoSwitchToOpenMarket();
                }
            }
            catch { }

            var snapshot = CapturePortfolioSnapshotSafe();
            var itemsSnapshot = snapshot.Items;
            string syncStamp = snapshot.SyncTimeText;
            string mktTag = _activeMarket == MarketRegion.US ? "[US]" : "[KR]";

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
                var picks = itemsSnapshot
                    .Where(x => !x.IsLongTermEtf && !MarketLeaderRadarService.IsEtfStock(x.StockName))
                    .Select(x => new { Item = x, Verdict = StockVerdictHelper.Evaluate(x) })
                    .Where(x => x.Verdict.CanBuy)
                    .OrderByDescending(x => x.Item.FinalScore)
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
                    string holdTag = itm.IsWatchlist ? "관심" : "보유";

                    lines.Add($"{idx}. {itm.StockName} ({itm.StockCode}) [{itm.FinalScore}점/{holdTag}]");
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
