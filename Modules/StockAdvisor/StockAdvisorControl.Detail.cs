using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;
using GateHelper.StockAdvisor.Services;

namespace GateHelper.StockAdvisor
{
    public partial class StockAdvisorControl
    {
        private void UpdateUi()
        {
            if (this.InvokeRequired)
            {
                this.BeginInvoke(new Action(UpdateUi));
                return;
            }

            // 1. 상단 시장 상태 신호등 갱신 (KR/US 공통 전역 설정, OFF 시 회색 처리)
            var briefing = _portfolio.LastBriefing ?? new MarketBriefing();
            bool marketNewsEnabled = _enableMarketNews;

            if (marketNewsEnabled)
            {
                _lblTrafficLight.BackColor = Color.FromArgb(28, 36, 50);
                switch (briefing.RiskLevel)
                {
                    case OverallRiskLevel.Safe:
                        _lblTrafficLight.Text = "● 시장안전 (뉴스)";
                        _lblTrafficLight.ForeColor = Color.FromArgb(70, 220, 140);
                        break;
                    case OverallRiskLevel.Caution:
                        _lblTrafficLight.Text = "▲ 시장주의 (뉴스)";
                        _lblTrafficLight.ForeColor = Color.FromArgb(240, 200, 60);
                        break;
                    case OverallRiskLevel.Panic:
                        _lblTrafficLight.Text = "■ 시장비상 (뉴스)";
                        _lblTrafficLight.ForeColor = Color.FromArgb(255, 80, 80);
                        break;
                }
            }
            else
            {
                _lblTrafficLight.Text = "○ 시장뉴스 OFF";
                _lblTrafficLight.ForeColor = Color.FromArgb(120, 132, 150);
                _lblTrafficLight.BackColor = Color.FromArgb(22, 26, 36);
            }

            // 2. 비중 계산 및 관심/보유 종목 집계
            int totalCount = _portfolio.Items.Count;
            int holdingCount = 0;
            int watchlistCount = 0;
            decimal totalEval = 0m;
            decimal totalBuy = 0m;

            int orderSetCount = 0;
            int buyRecCount = 0;
            int reservedBuyCount = 0;
            int brokerUnsetCount = 0;
            int plungeCount = 0;
            foreach (var item in _portfolio.Items)
            {
                if (!item.IsWatchlist && item.IsBrokerOrderSet) orderSetCount++;
                if (item.IsReservedBuyOrderSet) reservedBuyCount++;
                if (item.IsWatchlist)
                {
                    watchlistCount++;
                }
                else
                {
                    holdingCount++;
                    if (!item.IsBrokerOrderSet) brokerUnsetCount++;
                    totalEval += item.TotalEvalAmount;
                    totalBuy += item.TotalBuyAmount;
                }
                if (!item.IsLongTermEtf && !MarketLeaderRadarService.IsEtfStock(item.StockName) && StockVerdictHelper.Evaluate(item).CanBuy) buyRecCount++;
                if (item.IsPriceScrapeSuccess && item.ChangeRate <= StockVerdictHelper.PlungeThresholdPercent) plungeCount++;
            }
            foreach (var item in _portfolio.Items)
            {
                item.WeightPercent = (!item.IsWatchlist && totalEval > 0) ? (item.TotalEvalAmount / totalEval * 100m) : 0m;
            }

            // 필터 버튼 텍스트 및 요약 갱신
            if (_btnFilterAll != null) _btnFilterAll.Text = $"전체 ({totalCount})";
            if (_btnFilterHolding != null) _btnFilterHolding.Text = $"보유 ({holdingCount})";
            if (_btnFilterWatchlist != null) _btnFilterWatchlist.Text = $"★ 관심 ({watchlistCount})";
            if (_btnFilterBuyOnly != null) _btnFilterBuyOnly.Text = $"🟢 매수추천 ({buyRecCount})";
            if (_btnFilterReservedBuy != null) _btnFilterReservedBuy.Text = $"📌 예약매수 ({reservedBuyCount})";
            if (_btnFilterUnsetOnly != null) _btnFilterUnsetOnly.Text = $"⚠ 앱미설정 ({brokerUnsetCount})";
            if (_btnFilterPlungeOnly != null) _btnFilterPlungeOnly.Text = $"🔻 급락 ({plungeCount})";
            if (_lblFilterSummary != null) _lblFilterSummary.Text = $"보유 {holdingCount}종목 | 관심 {watchlistCount}종목 | 앱 주문설정 {orderSetCount}건";
            UpdateFilterButtonStyles();

            // 3. 리스트뷰 갱신 (기존 사용자가 직접 선택한 종목 및 스크롤 위치[BT] 복원)
            string prevSelectedCode = null;
            if (_lvStocks.SelectedItems.Count > 0 && _lvStocks.SelectedItems[0].Tag is StockHoldingItem prevItem)
            {
                prevSelectedCode = prevItem.StockCode;
            }
            string prevTopCode = (_lvStocks.TopItem?.Tag as StockHoldingItem)?.StockCode;

            // [Muse BN] 매수추천(CanBuy) 자동 우선순위 순번·근거 산출 (표시·정렬 전용, 판정 불변)
            var buyRanks = BuyPriorityRankService.RankCandidates(_portfolio.Items);

            try
            {
                _lvStocks.BeginUpdate();
                _lvStocks.ListViewItemSorter = null; // 대량 추가 시 정렬기 간섭 방지
                _lvStocks.Items.Clear();

                foreach (var item in _portfolio.Items)
                {
                    // 필터 모드 적용
                    if (_filterMode == StockFilterMode.HoldingOnly && item.IsWatchlist) continue;
                    if (_filterMode == StockFilterMode.WatchlistOnly && !item.IsWatchlist) continue;
                    if (_filterMode == StockFilterMode.ReservedBuyOnly && !item.IsReservedBuyOrderSet) continue;
                    if (_filterMode == StockFilterMode.BrokerUnsetOnly && (item.IsWatchlist || item.IsBrokerOrderSet)) continue;
                    if (_filterMode == StockFilterMode.PlungeOnly && (!item.IsPriceScrapeSuccess || item.ChangeRate > StockVerdictHelper.PlungeThresholdPercent)) continue;

                    // AI 참모 최종 결론 및 행동 판정 평가
                    StockVerdictInfo verdict = StockVerdictHelper.Evaluate(item);
                    if (_filterMode == StockFilterMode.BuyRecommendedOnly && (!verdict.CanBuy || item.IsLongTermEtf || MarketLeaderRadarService.IsEtfStock(item.StockName))) continue;

                    string rsiText = item.Rsi > 0 ? $"{item.Rsi:F1}" : "-";
                    string volText = item.VolumeRatio > 0 ? $"{item.VolumeRatio:F0}%" : "-";
                    string finalScoreText = item.FinalScore > 0 ? $"{item.FinalScore}점" : "-";

                    string gradeText = item.Grade.ToString();
                    var supplyInfo = SupplyHelper.GetSupplyInfo(item);
                    var landmineInfo = LandmineHelper.GetSimplifiedBadge(item);

                    string overTag = (_activeMarket == MarketRegion.US && item.IsOverMarketSession) ? " [외]" : string.Empty;
                    string priceDisplay = item.IsPriceScrapeSuccess
                        ? $"{MarketFormatHelper.FormatPriceValue(item.CurrentPrice, _activeMarket)}{overTag}"
                        : $"{MarketFormatHelper.FormatPriceValue(item.CurrentPrice, _activeMarket)} [오류]";
                    string changeDisplay = item.IsPriceScrapeSuccess ? $"{item.ChangeRate:+0.00;-0.00;0.00}%" : "[수집실패]";

                    string buyPriceDisplay = item.IsWatchlist ? "- " : MarketFormatHelper.FormatPriceValue(item.BuyPrice, _activeMarket);
                    string qtyDisplay = item.IsWatchlist ? "[관심]" : $"{item.Quantity:N0}";
                    string profitAmtDisplay = item.IsWatchlist ? "- " : MarketFormatHelper.FormatSignedAmountValue(item.ProfitAmount, _activeMarket);
                    string profitRateDisplay = item.IsWatchlist ? "- " : $"{item.ProfitRate:+0.00;-0.00;0.00}%";
                    string purchaseAmtDisplay = FormatPurchaseAmountDisplay(item, _activeMarket);

                    string actionDisplay = verdict.BadgeText;
                    BuyPriorityRankInfo rankInfo = null;
                    if (verdict.CanBuy)
                    {
                        string tbRaw = item.TimingBadge ?? string.Empty;
                        if (tbRaw.Contains("골든") || tbRaw.Contains("눌림목")) actionDisplay = "매수추천(눌림목)";
                        else if (tbRaw.Contains("과매도")) actionDisplay = "매수추천(과매도)";

                        buyRanks.TryGetValue(BuyPriorityRankService.NormalizeCode(item.StockCode), out rankInfo);
                    }

                    var lvi = new ListViewItem(new[]
                    {
                        item.StockName,                                      // 0: 종목명 (체크박스 탑재)
                        priceDisplay,                                        // 1: 현재가
                        changeDisplay,                                       // 2: 전일대비
                        buyPriceDisplay,                                     // 3: 평단
                        qtyDisplay,                                          // 4: 보유수량
                        profitAmtDisplay,                                    // 5: 손익금(원)
                        profitRateDisplay,                                   // 6: 수익률
                        finalScoreText,                                      // 7: 종합점수 (0~10점 단일화)
                        supplyInfo.Text,                                     // 8: 수급(외인·기관)
                        landmineInfo.Text,                                   // 9: 지뢰검증 (우수/안전/주의/위험)
                        rsiText,                                             // 10: 14일 RSI
                        volText,                                             // 11: 5일 거래량 (표시 13)
                        actionDisplay,                                       // 12: 최종 액션 (표시 8)
                        purchaseAmtDisplay                                   // 13: 매입금액 (표시 12 -> 매입금액 → 거래량 순)
                    });

                    lvi.Tag = item;

                    string orderTip = item.IsWatchlist
                        ? (item.IsReservedBuyOrderSet ? "[HTS 예약매수 주문 걸림]" : "[HTS 예약매수 미설정]")
                        : ((item.IsBrokerOrderSet ? "[HTS 자동청산 설정 완료]" : "[HTS 자동청산 미설정]") +
                           (item.IsReservedBuyOrderSet ? " · [추가매수 예약 걸림]" : ""));

                    var usEarnAlert = (_enableEarningsRadar && _activeMarket == MarketRegion.US)
                        ? EarningsRadarService.GetUpcomingUsEarnings(item.StockCode, 3)
                        : null;
                    string earnTag = usEarnAlert != null
                        ? (usEarnAlert.DaysRemaining == 0 ? " [어닝D-Day]" : $" [어닝D-{usEarnAlert.DaysRemaining}]")
                        : string.Empty;
                    string earnTip = usEarnAlert != null
                        ? $"\n📅 [어닝 임박 {usEarnAlert.DDayBadge}] {usEarnAlert.EarningsDate:yyyy-MM-dd} 실적 발표 예정 (장 마감 후 ±10~20% 변동성 주의)"
                        : string.Empty;
                    if (rankInfo != null)
                    {
                        earnTip += $"\n🏆 우선순위: {rankInfo.ReasonSummary}";
                    }

                    // 급한 종목 및 HTS 예약매수 걸림(신규/추가매수 취소 검토 포함) 시각적 하이라이트
                    bool isReservedBuy = item.IsReservedBuyOrderSet;
                    bool isReservedCancelWarn = isReservedBuy && !verdict.CanBuy;
                    if (verdict.IsEmergency)
                    {
                        lvi.BackColor = Color.FromArgb(44, 18, 24); // 부드러운 다크 와인 틴트
                        lvi.SubItems[0].Text = isReservedBuy ? $"{item.StockName}{earnTag} [예약취소!] ⚠️" : $"{item.StockName}{earnTag} ⚠️";
                        lvi.SubItems[0].ForeColor = Color.FromArgb(255, 140, 150);
                        lvi.ToolTipText = $"⚠️ [위급 경보 종목] {verdict.EmergencyReason}\n{item.StockName} ({item.StockCode}) · {orderTip}{earnTip}";
                    }
                    else if (isReservedCancelWarn)
                    {
                        lvi.BackColor = Color.FromArgb(42, 30, 18); // 주황 경고 틴트 (예약매수 취소 검토)
                        lvi.SubItems[0].Text = $"{item.StockName}{earnTag} [예약취소?]";
                        lvi.SubItems[0].ForeColor = Color.FromArgb(255, 185, 85);
                        lvi.ToolTipText = $"⚠️ [HTS 예약매수 취소 검토] 매수추천 탈락({verdict.BadgeText}) 상태입니다.\n{item.StockName} ({item.StockCode}) · {orderTip}{earnTip}";
                    }
                    else if (isReservedBuy)
                    {
                        lvi.SubItems[0].Text = $"{item.StockName}{earnTag} [예약]";
                        lvi.SubItems[0].ForeColor = Color.FromArgb(0, 225, 255);
                        lvi.ToolTipText = $"📌 [HTS 예약매수 주문 걸림] {item.StockName} ({item.StockCode}) · {orderTip}{earnTip}";
                    }
                    else
                    {
                        lvi.SubItems[0].Text = $"{item.StockName}{earnTag}";
                        lvi.SubItems[0].ForeColor = usEarnAlert != null ? Color.FromArgb(255, 210, 95) : Color.FromArgb(235, 240, 255);
                        lvi.ToolTipText = $"{item.StockName} ({item.StockCode}) · {orderTip}{earnTip}";
                    }

                    // 1: 현재가 (화이트 또는 수집실패 주황색 경고)
                    lvi.SubItems[1].ForeColor = item.IsPriceScrapeSuccess ? Color.White : Color.FromArgb(255, 150, 80);

                    // 2: 전일대비 상승퍼센트 (또는 수집실패 적색)
                    if (!item.IsPriceScrapeSuccess) lvi.SubItems[2].ForeColor = Color.FromArgb(255, 110, 110);
                    else if (item.ChangeRate > 0) lvi.SubItems[2].ForeColor = Color.FromArgb(255, 95, 95);
                    else if (item.ChangeRate < 0) lvi.SubItems[2].ForeColor = Color.FromArgb(85, 160, 255);
                    else lvi.SubItems[2].ForeColor = Color.FromArgb(180, 190, 205);

                    // 3: 평단 (부드러운 실버)
                    lvi.SubItems[3].ForeColor = Color.FromArgb(215, 220, 230);

                    // 4: 보유수량 (청록 실버 또는 관심종목 네온 사이언)
                    lvi.SubItems[4].ForeColor = item.IsWatchlist ? Color.FromArgb(0, 220, 255) : Color.FromArgb(190, 215, 235);
                    if (item.IsWatchlist) lvi.SubItems[4].Font = SubItemBoldFont;

                    // 5: 손익금(원) (수익 빨강 / 손실 파랑)
                    if (item.ProfitAmount > 0) lvi.SubItems[5].ForeColor = Color.FromArgb(255, 95, 95);
                    else if (item.ProfitAmount < 0) lvi.SubItems[5].ForeColor = Color.FromArgb(85, 160, 255);
                    else lvi.SubItems[5].ForeColor = Color.FromArgb(180, 190, 205);

                    // 6: 수익률 (수익 빨강 / 손실 파랑)
                    if (item.ProfitRate > 0) lvi.SubItems[6].ForeColor = Color.FromArgb(255, 95, 95);
                    else if (item.ProfitRate < 0) lvi.SubItems[6].ForeColor = Color.FromArgb(85, 160, 255);
                    else lvi.SubItems[6].ForeColor = Color.FromArgb(180, 190, 205);

                    // 7: 종합점수 (8~10점 매수추천 에메랄드, 6~7점 노랑, 4~5점 주황, 0~3점 빨강)
                    if (item.FinalScore >= 8) lvi.SubItems[7].ForeColor = Color.FromArgb(0, 230, 118);
                    else if (item.FinalScore >= 6) lvi.SubItems[7].ForeColor = Color.FromArgb(255, 215, 70);
                    else if (item.FinalScore >= 4) lvi.SubItems[7].ForeColor = Color.FromArgb(255, 160, 65);
                    else lvi.SubItems[7].ForeColor = Color.FromArgb(255, 95, 95);
                    lvi.SubItems[7].Font = SubItemBoldFont;

                    bool isDangerAction = verdict.BadgeText.Contains("급락") || verdict.BadgeText.Contains("매수금지") || verdict.BadgeText.Contains("비중축소");

                    // 8: 수급 (외인·기관) - 메이저 매수(연초록), 외인/기관(하늘색), 수급공방(노란색), 개미홀로(주황색), 메이저 매도(빨간색)
                    // 만약 최종 액션이 위험(급락/매수금지/비중축소)이면 양호한 매수 수급만 톤다운(메이저 매도 빨간 경고는 유지!)
                    if (isDangerAction && supplyInfo.Text.Contains("매수") && !supplyInfo.Text.Contains("개미"))
                    {
                        lvi.SubItems[8].ForeColor = Color.FromArgb(120, 150, 175);
                    }
                    else
                    {
                        lvi.SubItems[8].ForeColor = supplyInfo.Color;
                    }
                    if (supplyInfo.IsBold && !isDangerAction) lvi.SubItems[8].Font = SubItemBoldFont;

                    // 9: 지뢰검증 (간결 4단계: 우수/안전 -> 연초록, 주의 -> 주황, 위험 -> 빨강)
                    lvi.SubItems[9].ForeColor = landmineInfo.Color;
                    if (landmineInfo.IsBold) lvi.SubItems[9].Font = SubItemBoldFont;

                    // 10: 14일 RSI (위험 상태일 경우 과매도 반등 톤다운)
                    if (item.Rsi >= 68.0m) lvi.SubItems[10].ForeColor = Color.FromArgb(255, 80, 80);
                    else if (item.Rsi <= 36.5m && item.Rsi > 0)
                    {
                        lvi.SubItems[10].ForeColor = isDangerAction ? Color.FromArgb(120, 160, 190) : Color.FromArgb(80, 180, 255);
                    }
                    else lvi.SubItems[10].ForeColor = isDangerAction ? Color.FromArgb(140, 160, 170) : Color.FromArgb(120, 230, 150);

                    // 11: 5일 거래량
                    if (item.VolumeRatio >= 140m) lvi.SubItems[11].ForeColor = Color.FromArgb(0, 230, 200);
                    else lvi.SubItems[11].ForeColor = Color.FromArgb(200, 215, 235);

                    // 12: 최종 액션 (신호등 뱃지 + 매수 전략 통합)
                    lvi.SubItems[12].ForeColor = verdict.ListBadgeColor;
                    lvi.SubItems[12].Font = SubItemBoldFont;

                    // 13: 매입금액 (보유종목: 평단×수량 실버 화이트 / 관심종목: '-' 뮤트)
                    lvi.SubItems[13].ForeColor = item.IsWatchlist ? Color.FromArgb(130, 145, 165) : Color.FromArgb(215, 225, 240);

                    lvi.UseItemStyleForSubItems = false;
                    _lvStocks.Items.Add(lvi);
                }
                _lvStocks.EndUpdate();
            }
            catch { }

            // 기존 정렬 상태 유지
            if (_sortColumn >= 0 && _sortOrder != SortOrder.None)
            {
                UpdateColumnHeaderSortArrows();
                _lvStocks.ListViewItemSorter = new StockListViewComparer(_sortColumn, _sortOrder, buyRanks);
                _lvStocks.Sort();
            }
            UpdateColumnHeaderSortArrows();

            // 4. 하단 요약바 갱신 (전체 계좌금액 = 총 평가 + 예수금 통합 표시)
            decimal depositCash = _portfolio?.DepositCash ?? 0m;
            decimal totalAccount = totalEval + depositCash;
            decimal totalProfit = totalEval - totalBuy;
            decimal totalRate = (totalBuy > 0) ? (totalProfit / totalBuy * 100m) : 0m;
            if (_activeMarket == MarketRegion.US)
            {
                _lblAccountSummary.Text = $"[US] 총 자산: {MarketFormatHelper.FormatPrice(totalAccount, _activeMarket)} ({MarketFormatHelper.FormatKrwApprox(totalAccount)}) [평가 {MarketFormatHelper.FormatPrice(totalEval, _activeMarket)} + 예수금 {MarketFormatHelper.FormatPrice(depositCash, _activeMarket)}]  |  손익: {MarketFormatHelper.FormatSignedAmount(totalProfit, _activeMarket)} ({MarketFormatHelper.FormatSignedKrwApprox(totalProfit)}, {totalRate:+0.00;-0.00}%)  |  환율 {MarketFormatHelper.UsdKrwRate:N0}원";
            }
            else
            {
                _lblAccountSummary.Text = $"[KR] 총 자산: {MarketFormatHelper.FormatPrice(totalAccount, _activeMarket)} (평가 {MarketFormatHelper.FormatPrice(totalEval, _activeMarket)} + 예수금 {MarketFormatHelper.FormatPrice(depositCash, _activeMarket)})  |  매수: {MarketFormatHelper.FormatPrice(totalBuy, _activeMarket)}  |  손익: {MarketFormatHelper.FormatSignedAmount(totalProfit, _activeMarket)} ({totalRate:+0.00;-0.00}%)";
            }
            _lblAccountSummary.ForeColor = totalProfit >= 0 ? Color.FromArgb(255, 110, 110) : Color.FromArgb(100, 175, 255);

            // [BT] 자동 갱신·토글 전 보던 스크롤 위치(TopItem 종목코드 기준) 복원
            if (!string.IsNullOrEmpty(prevTopCode) && _lvStocks.Items.Count > 0)
            {
                string normTop = prevTopCode.TrimStart('0');
                foreach (ListViewItem lvi in _lvStocks.Items)
                {
                    if (lvi.Tag is StockHoldingItem itm && itm.StockCode.TrimStart('0').Equals(normTop, StringComparison.OrdinalIgnoreCase))
                    {
                        try { _lvStocks.TopItem = lvi; } catch { }
                        break;
                    }
                }
            }

            // 사용자가 기존에 선택했던 종목이 있으면 선택 유지, 없으면 첫 행 자동 클릭/포커스 없이 깔끔한 미선택 상태 유지
            ListViewItem restoredLvi = null;
            if (!string.IsNullOrEmpty(prevSelectedCode))
            {
                string normPrev = prevSelectedCode.TrimStart('0');
                foreach (ListViewItem lvi in _lvStocks.Items)
                {
                    if (lvi.Tag is StockHoldingItem itm && itm.StockCode.TrimStart('0').Equals(normPrev, StringComparison.OrdinalIgnoreCase))
                    {
                        restoredLvi = lvi;
                        break;
                    }
                }
            }

            if (restoredLvi != null)
            {
                restoredLvi.Selected = true;
                UpdateDetailPanel(restoredLvi.Tag as StockHoldingItem);
            }
            else
            {
                _lvStocks.SelectedItems.Clear();
                if (_lvStocks.FocusedItem != null) _lvStocks.FocusedItem.Focused = false;
                UpdateDetailPanel(null);
            }

            // 5. 미등록 매수추천 종목 탐색 시 [일괄관리] 버튼 1회 점멸 알림 갱신 (3분 캐시·단일비행)
            _ = RefreshBulkManageBlinkAsync();
        }

        /// <summary>
        /// [Muse CO] 메인 표 매입금액 열 표시 포맷터 (TotalBuyAmount = BuyPrice × Quantity 기준, 관심종목은 '- ')
        /// </summary>
        public static string FormatPurchaseAmountDisplay(StockHoldingItem item, MarketRegion market)
        {
            if (item == null || item.IsWatchlist || item.Quantity <= 0 || item.TotalBuyAmount <= 0m)
            {
                return "- ";
            }
            return MarketFormatHelper.FormatPriceValue(item.TotalBuyAmount, market);
        }

        public void SetFilterMode(StockFilterMode mode)
        {
            _filterMode = mode;
            UpdateFilterButtonStyles();
            UpdateUi();
        }

        private void UpdateFilterButtonStyles()
        {
            UpdateButtonTabStyle(_btnFilterAll, StockFilterMode.All);
            UpdateButtonTabStyle(_btnFilterHolding, StockFilterMode.HoldingOnly);
            UpdateButtonTabStyle(_btnFilterWatchlist, StockFilterMode.WatchlistOnly);
            UpdateButtonTabStyle(_btnFilterBuyOnly, StockFilterMode.BuyRecommendedOnly);
            UpdateButtonTabStyle(_btnFilterReservedBuy, StockFilterMode.ReservedBuyOnly);
            UpdateButtonTabStyle(_btnFilterUnsetOnly, StockFilterMode.BrokerUnsetOnly);
            UpdateButtonTabStyle(_btnFilterPlungeOnly, StockFilterMode.PlungeOnly);
        }

        private void UpdateButtonTabStyle(Button btn, StockFilterMode mode)
        {
            if (btn == null) return;
            bool active = _filterMode == mode;
            if (mode == StockFilterMode.PlungeOnly && active)
            {
                btn.BackColor = Color.FromArgb(62, 22, 32);
                btn.ForeColor = Color.FromArgb(255, 110, 120);
                btn.FlatAppearance.BorderColor = Color.FromArgb(255, 95, 110);
                return;
            }
            btn.BackColor = active ? Color.FromArgb(18, 52, 74) : Color.FromArgb(24, 28, 38);
            btn.ForeColor = active ? Color.FromArgb(0, 216, 255) : Color.FromArgb(140, 160, 185);
            btn.FlatAppearance.BorderColor = active ? Color.FromArgb(0, 216, 255) : Color.FromArgb(42, 54, 72);
        }

        // Zero-Resource 정적 GDI+ 캐시 (OwnerDraw DrawSubItem 내 GC 할당 0B)
        private static readonly SolidBrush BrushLvBgNormal = new SolidBrush(Color.FromArgb(18, 20, 26));
        private static readonly SolidBrush BrushLvBgAlt = new SolidBrush(Color.FromArgb(24, 33, 48)); // 홀수 행 은은한 연파랑(다크 네이비) 교차 줄
        private static readonly SolidBrush BrushLvBgSelected = new SolidBrush(Color.FromArgb(26, 62, 102));
        private static readonly SolidBrush BrushLvBgEmergency = new SolidBrush(Color.FromArgb(44, 18, 24));
        private static readonly SolidBrush BrushLvBgWarn = new SolidBrush(Color.FromArgb(42, 30, 18));
        private static readonly SolidBrush BrushChkFillHold = new SolidBrush(Color.FromArgb(0, 185, 130));
        private static readonly SolidBrush BrushChkFillWatch = new SolidBrush(Color.FromArgb(0, 175, 225));
        private static readonly SolidBrush BrushChkBgUnchecked = new SolidBrush(Color.FromArgb(26, 32, 46));
        private static readonly Pen PenLvGrid = new Pen(Color.FromArgb(30, 36, 48), 1f);
        private static readonly Pen PenChkBorderHold = new Pen(Color.FromArgb(95, 130, 165), 1.2f);
        private static readonly Pen PenChkBorderWatch = new Pen(Color.FromArgb(70, 155, 185), 1.2f);
        private static readonly Pen PenChkMark = new Pen(Color.White, 1.8f);

        private void ToggleBrokerOrderSet(StockHoldingItem itm)
        {
            if (itm == null || itm.IsWatchlist) return;
            itm.IsBrokerOrderSet = !itm.IsBrokerOrderSet;
            SavePortfolio();
            UpdateUi();
            if (_lvStocks.SelectedItems.Count > 0 && _lvStocks.SelectedItems[0].Tag == itm)
            {
                UpdateDetailPanel(itm);
            }
        }

        private void ToggleReservedBuyOrderSet(StockHoldingItem itm)
        {
            if (itm == null) return;
            itm.IsReservedBuyOrderSet = !itm.IsReservedBuyOrderSet;
            if (itm.IsReservedBuyOrderSet)
            {
                DateTime mktNow = _activeMarket == MarketRegion.US ? StockVerdictHelper.UsNow : StockVerdictHelper.KstNow;
                itm.ReservedBuyOrderMarketDate = mktNow.ToString("yyyy-MM-dd");
            }
            else
            {
                itm.WasReservedBuyCancelAlerted = false;
                itm.ReservedBuyOrderMarketDate = string.Empty;
            }
            SavePortfolio();
            UpdateUi();
            if (_lvStocks.SelectedItems.Count > 0 && _lvStocks.SelectedItems[0].Tag == itm)
            {
                UpdateDetailPanel(itm);
            }
        }

        private void LvStocks_DrawSubItem(object sender, DrawListViewSubItemEventArgs e)
        {
            var item = e.Item?.Tag as StockHoldingItem;
            Rectangle bounds = e.Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) return;

            // 1. 셀 배경 (선택 > 위급 > 예약취소 경고 > 홀짝 교차 줄 색상)
            SolidBrush bgBrush = (e.ItemIndex % 2 == 1) ? BrushLvBgAlt : BrushLvBgNormal;
            if (e.Item.Selected)
            {
                bgBrush = BrushLvBgSelected;
            }
            else if (e.Item.BackColor.R == 44 && e.Item.BackColor.G == 18)
            {
                bgBrush = BrushLvBgEmergency;
            }
            else if (e.Item.BackColor.R == 42 && e.Item.BackColor.G == 30)
            {
                bgBrush = BrushLvBgWarn;
            }
            e.Graphics.FillRectangle(bgBrush, bounds);
            e.Graphics.DrawLine(PenLvGrid, bounds.Left, bounds.Bottom - 1, bounds.Right, bounds.Bottom - 1);
            e.Graphics.DrawLine(PenLvGrid, bounds.Right - 1, bounds.Top, bounds.Right - 1, bounds.Bottom);

            // 2. 분리 체크박스 렌더링 (0번 열: 보유종목 자동청산 전용 / 12번 열: 전체 종목 신규·추가매수 예약 공통 → 전 행 일자 정렬!)
            bool drawHoldCheckbox = (e.ColumnIndex == 0 && item != null && !item.IsWatchlist);
            bool drawReserveCheckbox = (e.ColumnIndex == 12 && item != null);

            Rectangle textRect = bounds;
            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;

            if (drawHoldCheckbox || drawReserveCheckbox)
            {
                int boxSize = 13;
                int boxX = bounds.Left + 4;
                int boxY = bounds.Top + (bounds.Height - boxSize) / 2;
                var boxRect = new Rectangle(boxX, boxY, boxSize, boxSize);

                bool isChecked = drawHoldCheckbox ? item.IsBrokerOrderSet : item.IsReservedBuyOrderSet;
                if (isChecked)
                {
                    e.Graphics.FillRectangle(drawHoldCheckbox ? BrushChkFillHold : BrushChkFillWatch, boxRect);
                    e.Graphics.DrawLine(PenChkMark, boxX + 3, boxY + 6, boxX + 5, boxY + 9);
                    e.Graphics.DrawLine(PenChkMark, boxX + 5, boxY + 9, boxX + 10, boxY + 3);
                }
                else
                {
                    e.Graphics.FillRectangle(BrushChkBgUnchecked, boxRect);
                    e.Graphics.DrawRectangle(drawHoldCheckbox ? PenChkBorderHold : PenChkBorderWatch, boxRect);
                }

                textRect = new Rectangle(bounds.Left + 20, bounds.Top, Math.Max(0, bounds.Width - 21), bounds.Height);
                flags |= TextFormatFlags.Left;
            }
            else
            {
                textRect = new Rectangle(bounds.Left + 2, bounds.Top, Math.Max(0, bounds.Width - 4), bounds.Height);
                if (e.Header.TextAlign == HorizontalAlignment.Right)
                {
                    flags |= TextFormatFlags.Right;
                }
                else if (e.Header.TextAlign == HorizontalAlignment.Center)
                {
                    flags |= TextFormatFlags.HorizontalCenter;
                }
                else
                {
                    flags |= TextFormatFlags.Left;
                }
            }

            Font drawFont = e.SubItem.Font ?? e.Item.Font ?? _lvStocks.Font;
            Color drawColor = e.SubItem.ForeColor.IsEmpty ? Color.White : e.SubItem.ForeColor;
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text ?? string.Empty, drawFont, textRect, drawColor, flags);
        }

        private void LvStocks_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_lvStocks.SelectedItems.Count > 0)
            {
                var item = _lvStocks.SelectedItems[0].Tag as StockHoldingItem;
                UpdateDetailPanel(item);
            }
            else
            {
                UpdateDetailPanel(null);
            }
        }

        private void UpdateDetailPanel(StockHoldingItem item)
        {
            if (item == null)
            {
                _lblDetailTitle.Text = "📊 포트폴리오 리스크 & 시장 요약 브리핑";

                // 매수추천 종목 및 리스크 통계 탐색 (핵심 매수추천은 우선순위 1위 종목으로 자동 지정)
                StockHoldingItem topPick = null;
                BuyPriorityRankInfo topPickRank = null;
                int dangerCount = 0;
                int buyCount = 0;
                int holdCount = 0;
                int watchCount = 0;

                if (_portfolio?.Items != null)
                {
                    var detailRanks = BuyPriorityRankService.RankCandidates(_portfolio.Items);
                    foreach (var p in _portfolio.Items)
                    {
                        if (p.Quantity > 0) holdCount++;
                        else watchCount++;

                        var v = StockVerdictHelper.Evaluate(p);
                        if (!p.IsLongTermEtf && !MarketLeaderRadarService.IsEtfStock(p.StockName) && v.CanBuy)
                        {
                            buyCount++;
                            if (detailRanks.TryGetValue(BuyPriorityRankService.NormalizeCode(p.StockCode), out var rInfo) && rInfo.Rank == 1)
                            {
                                topPick = p;
                                topPickRank = rInfo;
                            }
                            else if (topPick == null)
                            {
                                topPick = p;
                            }
                        }
                        else if (v.BadgeText.Contains("급락") || v.BadgeText.Contains("비중축소") || v.BadgeText.Contains("매수금지") ||
                                 (p.IsPriceScrapeSuccess && p.ChangeRate <= StockVerdictHelper.PlungeThresholdPercent))
                        {
                            dangerCount++;
                        }
                    }
                }

                if (_lblFinalVerdict != null)
                {
                    if (topPick != null)
                    {
                        string reasonLine = topPickRank != null
                            ? topPickRank.ReasonSummary
                            : "20일 눌림목 및 퀀트 통과 우량주 - 분할 진입 가이드 확인 권고";
                        _lblFinalVerdict.Text = $"【 오늘의 핵심 매수추천 】 : {topPick.StockName} ({MarketFormatHelper.FormatPrice(topPick.CurrentPrice, _activeMarket)})\n{reasonLine}";
                        _lblFinalVerdict.BackColor = Color.FromArgb(18, 48, 32);
                        _lblFinalVerdict.ForeColor = Color.FromArgb(100, 255, 180);
                    }
                    else
                    {
                        string thermoLabel = _marketTemperature?.BadgeText ?? "체온 수집 중...";
                        _lblFinalVerdict.Text = $"【 시장 리스크 관리 모드 】 : {thermoLabel}\n시장 체온과 20일 지지선을 확인하며 원칙 매매를 유지하세요";
                        _lblFinalVerdict.BackColor = Color.FromArgb(44, 32, 20);
                        _lblFinalVerdict.ForeColor = Color.FromArgb(255, 215, 100);
                    }
                }

                string thermoStr = _marketTemperature?.BadgeText ?? "체온 수집 중...";
                _lblDetailPriceTargets.Text = $"• 계좌 현황: 보유 {holdCount}종목 | 관심 {watchCount}종목\n• 시장 진단: {thermoStr} (보수적 대응 권고)";
                _lblDetailSummary.Text = $"• 매수 추천: {buyCount}종목  |  급락·위험 종목: {dangerCount}종목 감지\n• 항목 클릭 시 1초 만에 14대 지표 상세 리포트가 열람됩니다.";
                _miniChart?.SetData(null);
                RenderEmptyReport(topPick, holdCount, watchCount, dangerCount, buyCount);
                return;
            }

            // AI 참모 최종 투자 결론 및 행동 판정 산출
            StockVerdictInfo verdict = StockVerdictHelper.Evaluate(item);

            // 1. 종목명 및 현재가 (전일대비 등락률 표시 및 증권앱 주문설정 뱃지 연동 — [BS/CA-3] 보유=자동청산, 관심=예약매수 분리)
            string chgSign = item.ChangeRate > 0 ? "+" : "";
            string orderBadge;
            if (!item.IsWatchlist)
            {
                orderBadge = item.IsBrokerOrderSet ? "  [✓자동청산]" : "  [자동청산 미설정]";
                if (item.IsReservedBuyOrderSet) orderBadge += " [✓추매예약]";
            }
            else
            {
                orderBadge = item.IsReservedBuyOrderSet ? "  [✓예약매수]" : string.Empty;
            }
            string overDetailTag = (_activeMarket == MarketRegion.US && item.IsOverMarketSession) ? " [시간외]" : string.Empty;
            string krwDetailSub = _activeMarket == MarketRegion.US && item.CurrentPrice > 0m
                ? $" ({MarketFormatHelper.FormatKrwApprox(item.CurrentPrice)})"
                : string.Empty;
            var detailEarn = (_enableEarningsRadar && _activeMarket == MarketRegion.US)
                ? EarningsRadarService.GetUpcomingUsEarnings(item.StockCode, 3)
                : null;
            string detailEarnBadge = detailEarn != null
                ? (detailEarn.DaysRemaining == 0 ? "  [어닝 D-Day!]" : $"  [어닝 D-{detailEarn.DaysRemaining}]")
                : string.Empty;
            _lblDetailTitle.Text = $"{item.StockName} ({item.StockCode}) | {MarketFormatHelper.FormatPrice(item.CurrentPrice, _activeMarket)}{overDetailTag}{krwDetailSub} ({chgSign}{item.ChangeRate:F2}%){orderBadge}{detailEarnBadge}";

            // 2. AI 참모 최종 결론 바 (0.1초 직관 배지 + 우선순위 근거 + 1줄 행동 지침)
            if (_lblFinalVerdict != null)
            {
                string earnWarnPrefix = detailEarn != null
                    ? $"[어닝임박 {detailEarn.DDayBadge} · 실적발표 변동성 주의] "
                    : string.Empty;
                string rankPrefix = string.Empty;
                if (verdict.CanBuy && _portfolio?.Items != null)
                {
                    var itemRanks = BuyPriorityRankService.RankCandidates(_portfolio.Items);
                    if (itemRanks.TryGetValue(BuyPriorityRankService.NormalizeCode(item.StockCode), out var selRank))
                    {
                        rankPrefix = $"[{selRank.ReasonSummary}] ";
                    }
                }
                _lblFinalVerdict.Text = $"{verdict.TitleText}\n{rankPrefix}{earnWarnPrefix}{verdict.GuideText}";
                _lblFinalVerdict.BackColor = verdict.BackColor;
                _lblFinalVerdict.ForeColor = verdict.ForeColor;
            }

            // 3. 핵심 가격 타점 (목표가 / 손절가 / 권고 매수가 단일 3단 표시 — [CA-4] % 기준 명시)
            // 기준가: 보유 종목은 내 평단가, 미보유 관심종목은 권고 매수가(미산출 시 현재가) 기준으로 수익/손절률 산출
            string pctBaseLabel = (!item.IsWatchlist && item.BuyPrice > 0m)
                ? "평단 대비"
                : (item.RecommendedBuyPrice > 0m ? "진입가 대비" : "현재가 대비");
            decimal pctBasePrice = (!item.IsWatchlist && item.BuyPrice > 0m)
                ? item.BuyPrice
                : (item.RecommendedBuyPrice > 0m ? item.RecommendedBuyPrice : item.CurrentPrice);

            decimal targetPrice = item.RecommendedTargetPrice > 0 ? item.RecommendedTargetPrice : item.ResistancePrice;
            decimal targetUp = (pctBasePrice > 0 && targetPrice > 0)
                ? ((targetPrice - pctBasePrice) / pctBasePrice * 100m) : 0m;
            string targetStr = targetPrice > 0 ? $"{MarketFormatHelper.FormatPrice(targetPrice, _activeMarket)} ({targetUp:+0.0;-0.0;0.0}%)" : "-";

            // 손절가 단일화 (TechnicalIndicatorService에서 산출된 TargetStopPrice 기준 단일가)
            decimal stopPrice = item.TargetStopPrice > 0 ? item.TargetStopPrice : (item.SupportPrice > 0 ? item.SupportPrice * 0.97m : item.CurrentPrice * 0.93m);
            stopPrice = Math.Round(stopPrice, _activeMarket == MarketRegion.US ? 2 : 0);
            decimal stopDown = (pctBasePrice > 0 && stopPrice > 0)
                ? ((stopPrice - pctBasePrice) / pctBasePrice * 100m) : 0m;
            string stopStr = stopPrice > 0 ? $"{MarketFormatHelper.FormatPrice(stopPrice, _activeMarket)} ({stopDown:+0.0;-0.0;0.0}%)" : "-";

            // [CA-2] 보수적 권장 매수 수량 자동 계산 (매수추천 외 0주 사유를 실제 판정 상태와 일치시켜 표시)
            string sizingLine;
            if (verdict.CanBuy)
            {
                decimal totalEvalForSizing = 0m;
                if (_portfolio?.Items != null)
                {
                    foreach (var it in _portfolio.Items)
                    {
                        if (!it.IsWatchlist) totalEvalForSizing += it.TotalEvalAmount;
                    }
                }
                decimal depositForSizing = _portfolio?.DepositCash ?? 0m;
                decimal entryPriceForSizing = item.RecommendedBuyPrice > 0m ? item.RecommendedBuyPrice : item.CurrentPrice;
                var sizing = PositionSizingHelper.CalculateConservativeOrder(
                    entryPriceForSizing,
                    stopPrice,
                    totalEvalForSizing + depositForSizing,
                    depositForSizing,
                    _activeMarket);
                sizingLine = sizing.SummaryText;
            }
            else if (verdict.Type == ActionVerdictType.AvoidOrReduce)
            {
                sizingLine = "• 권장 수량: 0주 (매수 금지 종목)";
            }
            else if (verdict.Type == ActionVerdictType.TakeProfit)
            {
                sizingLine = "• 권장 수량: 0주 (익절·과열 구간)";
            }
            else if (item.IsLongTermEtf)
            {
                sizingLine = "• 권장 수량: 0주 (장기 ETF 모드)";
            }
            else
            {
                string watchReason = string.IsNullOrWhiteSpace(verdict.BadgeText) ? "관망" : verdict.BadgeText;
                sizingLine = $"• 권장 수량: 0주 ({watchReason} — 진입 조건 미충족)";
            }

            // 현재가 기준 남은 거리(%) 즉시 표시 (암산 없이 MTS 대응 시점 파악)
            string distanceLine;
            if (item.CurrentPrice > 0m)
            {
                if (!item.IsWatchlist)
                {
                    string toTarget = targetPrice > 0m
                        ? $"목표까지 {((targetPrice - item.CurrentPrice) / item.CurrentPrice * 100m):+0.0;-0.0;0.0}%"
                        : "목표 -";
                    string toStop = stopPrice > 0m
                        ? $"손절 여유 {((stopPrice - item.CurrentPrice) / item.CurrentPrice * 100m):+0.0;-0.0;0.0}%"
                        : "손절 -";
                    distanceLine = $"• 현재가 거리: {toTarget}   |   {toStop}";
                }
                else
                {
                    decimal refBuy = item.RecommendedBuyPrice > 0m ? item.RecommendedBuyPrice : item.SupportPrice;
                    string toBuy;
                    if (refBuy > 0m)
                    {
                        decimal buyGap = (refBuy - item.CurrentPrice) / item.CurrentPrice * 100m;
                        toBuy = buyGap >= 0m
                            ? $"1차 매수가 도달 ({buyGap:+0.0;0.0}%)"
                            : $"1차 매수가까지 {buyGap:0.0}% 남음";
                    }
                    else
                    {
                        toBuy = "매수가 산출 대기";
                    }

                    string toTarget = targetPrice > 0m
                        ? $"   |   목표까지 {((targetPrice - item.CurrentPrice) / item.CurrentPrice * 100m):+0.0;-0.0;0.0}%"
                        : string.Empty;
                    distanceLine = $"• 현재가 거리: {toBuy}{toTarget}";
                }
            }
            else
            {
                distanceLine = "• 현재가 거리: 시세 수신 대기";
            }

            _lblDetailPriceTargets.Text =
                $"{verdict.BuyPriceText}\n" +
                $"• 목표가: {targetStr}   |   손절가: {stopStr}   ({pctBaseLabel})\n" +
                $"{distanceLine}\n" +
                $"{sizingLine}";

            // [BX] 결론·타점 바 고정 높이 잘림 방지 (내용에 맞춰 동적 확장, 좁은 창 리포트 공간 보호 위해 상한 클램프)
            AdjustDetailBannerHeights();

            // 4. 진단 스펙 & 수급 지뢰 요약 (권고 액션은 상단 결론 바가 전담하므로 중복 제거)
            var supplyInfo = SupplyHelper.GetSupplyInfo(item);
            string supBadge = supplyInfo.Text;
            string rawMineBadge = TextCleanHelper.StripEmoji(!string.IsNullOrEmpty(item.LandmineBadge) ? item.LandmineBadge : "클린안전");
            var landmineInfo = LandmineHelper.GetSimplifiedBadge(item);
            string mineBadgeDisplay = $"[{landmineInfo.Text}] {rawMineBadge}";
            var diag = item.LastDiagnosis;

            string scoreTier = item.FinalScore >= 8 ? "최우량" : (item.FinalScore >= 6 ? "양호" : (item.FinalScore >= 4 ? "보통" : "위험"));
            _lblDetailSummary.Text =
                $"• 종합 점수: {item.FinalScore}점 / 10점 ({scoreTier})  |  세부: 차트{item.ChartScore}·수급{item.SupplyFinanceScore}·뉴스{item.NewsScore}·손익{item.RiskScore}\n" +
                $"• 수급: {supBadge}  |  지뢰: {mineBadgeDisplay}";

            // 5. 20일 일봉 & AI 타점 미니 차트 갱신
            _miniChart?.SetData(item);

            // 하단 심층 리포트 렌더링
            if (diag != null)
            {
                RenderRichDetailReport(item, diag);
            }
            else
            {
                RenderRichPreDiagnosisReport(item);
            }
        }

        private void AdjustDetailBannerHeights()
        {
            try
            {
                if (_lblFinalVerdict != null && !_lblFinalVerdict.IsDisposed)
                {
                    int w = Math.Max(220, _lblFinalVerdict.ClientSize.Width - _lblFinalVerdict.Padding.Horizontal - 4);
                    var sz = TextRenderer.MeasureText(_lblFinalVerdict.Text ?? string.Empty, _lblFinalVerdict.Font, new Size(w, 0), TextFormatFlags.WordBreak);
                    int targetH = Math.Max(64, Math.Min(110, sz.Height + _lblFinalVerdict.Padding.Vertical + 10));
                    if (_lblFinalVerdict.Height != targetH) _lblFinalVerdict.Height = targetH;
                }
                if (_lblDetailPriceTargets != null && !_lblDetailPriceTargets.IsDisposed)
                {
                    int w = Math.Max(220, _lblDetailPriceTargets.ClientSize.Width - _lblDetailPriceTargets.Padding.Horizontal - 4);
                    var sz = TextRenderer.MeasureText(_lblDetailPriceTargets.Text ?? string.Empty, _lblDetailPriceTargets.Font, new Size(w, 0), TextFormatFlags.WordBreak);
                    int targetH = Math.Max(82, Math.Min(116, sz.Height + _lblDetailPriceTargets.Padding.Vertical + 10));
                    if (_lblDetailPriceTargets.Height != targetH) _lblDetailPriceTargets.Height = targetH;
                }
            }
            catch { }
        }

        private void RenderEmptyReport(StockHoldingItem topPick, int holdCount, int watchCount, int dangerCount, int buyCount)
        {
            if (_rtbDetailReason == null) return;
            _rtbDetailReason.SuspendLayout();
            _rtbDetailReason.Clear();

            AppendText("【 AI 주식 리스크 참모 - 통합 종합 브리핑 】\n\n", RtbSectionFont, Color.FromArgb(0, 230, 255));

            AppendText("1. 시장 환경 및 대응 원칙\n", RtbSectionFont, Color.FromArgb(255, 215, 64));
            string tempLabel = _marketTemperature?.BadgeText ?? "체온 수집 중...";
            AppendText($"• 현재 시장 상태: {tempLabel}\n", RtbBodyFont, Color.FromArgb(220, 230, 245));
            AppendText("• 하락/공포장에서는 지표 1~2개만 보고 섣불리 물타기하면 위험합니다. 20일선 지지선과 퀀트 8대 필터를 엄격히 통과한 종목에만 분할 진입하십시오.\n\n", RtbBodyFont, Color.FromArgb(180, 195, 215));

            AppendText("2. 내 계좌 및 관심종목 상태\n", RtbSectionFont, Color.FromArgb(255, 215, 64));
            AppendText($"• 총 보유 {holdCount}종목 중 손절선 위협 및 급락주의 종목이 {dangerCount}건 감지되었습니다.\n", RtbBodyFont, dangerCount > 0 ? Color.FromArgb(255, 120, 120) : Color.FromArgb(100, 240, 160));
            AppendText($"• 엄격한 안전벨트 기준을 통과한 매수추천 종목은 총 {buyCount}건입니다.\n\n", RtbBodyFont, buyCount > 0 ? Color.FromArgb(100, 255, 180) : Color.FromArgb(180, 195, 215));

            if (topPick != null)
            {
                AppendText("3. 오늘의 핵심 관심 종목 (Top Pick)\n", RtbSectionFont, Color.FromArgb(0, 230, 255));
                AppendText($"• 종목명: {topPick.StockName} ({MarketFormatHelper.Fmt(topPick.CurrentPrice)}, {topPick.ChangeRate:+#0.00;-#0.00;0.00}%)\n", RtbBodyFont, Color.FromArgb(255, 230, 100));
                AppendText($"• AI 판정: {topPick.TimingBadge} | 종합점수 {topPick.FinalScore}점\n\n", RtbBodyFont, Color.FromArgb(180, 220, 245));
            }

            AppendText("💡 [조작 안내]\n", RtbSectionFont, Color.FromArgb(140, 200, 255));
            AppendText("좌측 종목 목록에서 원하는 종목을 클릭하시면, 해당 종목의 일봉 차트, 목표가/손절가 타점, 외인·기관 수급, DART 지뢰 공시 심층 분석 리포트가 즉시 표시됩니다.\n더블클릭 시 8대 정통 퀀트 전수 검증창이 열립니다.", RtbBodyFont, Color.FromArgb(160, 180, 205));

            _rtbDetailReason.ResumeLayout();
        }

        private void RenderRichPreDiagnosisReport(StockHoldingItem item)
        {
            if (_rtbDetailReason == null) return;
            _rtbDetailReason.SuspendLayout();
            _rtbDetailReason.Clear();

            // 네이버 시세 수집 실패 경고 박스
            if (!item.IsPriceScrapeSuccess)
            {
                AppendText("--------------------------------------------------------------------------------\n", RtbDividerFont, Color.FromArgb(255, 75, 75));
                AppendText("  [네이버 시세 실시간 수집 실패 경고]\n", RtbHeaderBoldFont, Color.FromArgb(255, 95, 95));
                AppendText($"  • 실패 사유 : {item.ScrapeErrorMessage}\n", RtbSubFont, Color.FromArgb(255, 170, 170));
                AppendText($"  • 주의 : 표시된 시세({MarketFormatHelper.Fmt(item.CurrentPrice)})는 실시간이 아닌 이전 캐시 데이터입니다.\n", RtbSubBoldFont, Color.FromArgb(255, 215, 100));
                AppendText("--------------------------------------------------------------------------------\n\n", RtbDividerFont, Color.FromArgb(255, 75, 75));
            }

            AppendText("--------------------------------------------------------------------------------\n", RtbDividerFont, Color.FromArgb(60, 75, 100));
            AppendText($"  [정량 기술 지표 진단 완료]  {DateTime.Now:yyyy-MM-dd HH:mm}\n", RtbHeaderBoldFont, Color.FromArgb(140, 190, 240));
            AppendText("--------------------------------------------------------------------------------\n\n", RtbDividerFont, Color.FromArgb(60, 75, 100));

            AppendText("【 정량 지표 분석 요약 】\n", RtbSectionFont, Color.FromArgb(100, 215, 255));
            string suppStr = item.SupportPrice > 0 ? $"{MarketFormatHelper.Fmt(item.SupportPrice)}" : "-";
            string resisStr = item.ResistancePrice > 0 ? $"{MarketFormatHelper.Fmt(item.ResistancePrice)}" : "-";
            AppendText($"  • 14일 RSI {item.Rsi:F1}, 5일 거래량 {item.VolumeRatio:F0}%, 20일 지지선 {suppStr}, 저항선 {resisStr}을 분석하여 상단 목표가 및 손절가가 도출되었습니다.\n\n", RtbBodyFont, Color.FromArgb(220, 225, 240));

            AppendText("【 안내 】\n", RtbSectionFont, Color.FromArgb(255, 215, 100));
            AppendText("  • 상단의 [AI 참모 진단] 버튼을 클릭하시면 실시간 외신 뉴스 및 공시를 결합한 심층 대응 리포트가 완성됩니다.\n\n", RtbBodyFont, Color.FromArgb(200, 225, 255));

            if (!string.IsNullOrWhiteSpace(item.Memo))
            {
                AppendText("【 사용자 투자 메모 】\n", RtbSectionFont, Color.FromArgb(240, 200, 140));
                AppendText($"  • {item.Memo}\n", RtbBodyFont, Color.FromArgb(225, 230, 240));
            }

            _rtbDetailReason.Select(0, 0);
            _rtbDetailReason.ScrollToCaret();
            _rtbDetailReason.ResumeLayout();
        }

        private void RenderRichDetailReport(StockHoldingItem item, StockRiskDiagnosis diag)
        {
            if (_rtbDetailReason == null) return;
            _rtbDetailReason.SuspendLayout();
            _rtbDetailReason.Clear();

            // 네이버 시세 수집 실패 경고 박스
            if (!item.IsPriceScrapeSuccess)
            {
                AppendText("--------------------------------------------------------------------------------\n", RtbDividerFont, Color.FromArgb(255, 75, 75));
                AppendText("  [네이버 시세 실시간 수집 실패 경고]\n", RtbHeaderBoldFont, Color.FromArgb(255, 95, 95));
                AppendText($"  • 실패 사유 : {item.ScrapeErrorMessage}\n", RtbSubFont, Color.FromArgb(255, 170, 170));
                AppendText($"  • 주의 : 표시된 시세({MarketFormatHelper.Fmt(item.CurrentPrice)})는 실시간이 아닌 이전 캐시 데이터입니다.\n", RtbSubBoldFont, Color.FromArgb(255, 215, 100));
                AppendText("--------------------------------------------------------------------------------\n\n", RtbDividerFont, Color.FromArgb(255, 75, 75));
            }

            AppendText("--------------------------------------------------------------------------------\n", RtbDividerFont, Color.FromArgb(60, 75, 100));
            string srcLabel = !string.IsNullOrWhiteSpace(diag.DiagnosisSource)
                ? diag.DiagnosisSource
                : (diag.IsFallbackRule ? "자체 정량 룰 엔진" : "AI 주식 참모 심층 진단");
            Color srcColor = diag.IsFallbackRule ? Color.FromArgb(255, 205, 100) : Color.FromArgb(140, 190, 240);
            AppendText($"  [{srcLabel}]  {diag.DiagnosedAt:yyyy-MM-dd HH:mm}  (현재 실시간 14일 RSI: {item.Rsi:F1})\n", RtbHeaderBoldFont, srcColor);
            AppendText("--------------------------------------------------------------------------------\n\n", RtbDividerFont, Color.FromArgb(60, 75, 100));

            // 1. 거시 지표 및 정보 신뢰도 (1~2줄 압축 요약)
            string stars = new string('★', diag.SourceReliability) + new string('☆', 5 - diag.SourceReliability);
            string impactDesc = diag.PolicyImpact > 0 ? "호재성 정책/실적 수혜" : (diag.PolicyImpact < 0 ? "악재성 규제/비용 충격" : "중립 영향");
            string newsEvidenceText = (diag.HasNewsEvidence && diag.GroundedNewsScore.HasValue)
                ? $"{diag.GroundedNewsScore.Value}/10점 (최근 공시 근거)"
                : "근거 없음 (최근 공시·뉴스 미제공)";
            AppendText($"• 정보 신뢰도 : {stars} ({diag.SourceReliability} / 5점)  |  정책 영향 : {(diag.PolicyImpact > 0 ? "+" : "")}{diag.PolicyImpact}점 ({impactDesc})\n", RtbHeaderBoldFont, Color.FromArgb(180, 215, 245));
            AppendText($"• AI 뉴스 평가 : {newsEvidenceText}\n\n", RtbHeaderBoldFont, diag.HasNewsEvidence ? Color.FromArgb(165, 230, 195) : Color.FromArgb(175, 185, 205));

            // 2. 심층 대응 논리 및 판단 근거 (본문 중심)
            AppendText("【 AI 참모 심층 대응 논리 및 판단 근거 】\n", RtbSectionFont, Color.FromArgb(0, 230, 255));
            string reasonText = diag.ReasonSummary ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(reasonText))
            {
                var sentences = reasonText.Split(new[] { ". ", ".\n", ".\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var s in sentences)
                {
                    string trimmed = s.Trim().TrimEnd('.');
                    if (!string.IsNullOrWhiteSpace(trimmed))
                    {
                        AppendText($"  • {trimmed}.\n\n", RtbBodyFont, Color.FromArgb(235, 240, 252));
                    }
                }
            }
            else
            {
                AppendText("  • 상세 대응 논리가 기록되지 않았습니다.\n\n", RtbBodyFont, Color.FromArgb(180, 190, 205));
            }

            // 3. 사용자 투자 메모
            if (!string.IsNullOrWhiteSpace(item.Memo))
            {
                AppendText("【 사용자 투자 메모 】\n", RtbSectionFont, Color.FromArgb(240, 200, 140));
                AppendText($"  • {item.Memo}\n\n", RtbBodyFont, Color.FromArgb(225, 230, 240));
            }

            _rtbDetailReason.Select(0, 0);
            _rtbDetailReason.ScrollToCaret();
            _rtbDetailReason.ResumeLayout();
        }

        private void AppendText(string text, Font font, Color color)
        {
            if (_rtbDetailReason == null) return;
            _rtbDetailReason.SelectionFont = font;
            _rtbDetailReason.SelectionColor = color;
            _rtbDetailReason.AppendText(text);
        }

        private void UpdateMacroTicker(GlobalMarketSnapshot intel)
        {
            if (intel == null) return;
            _macroSnapshot = intel;
        }

        #region Column Sorting Logic

        private void LvStocks_ColumnClick(object sender, ColumnClickEventArgs e)
        {
            if (e.Column == _sortColumn)
            {
                // 동일 컬럼 재클릭 시 오름차순 <-> 내림차순 토글
                _sortOrder = (_sortOrder == SortOrder.Ascending) ? SortOrder.Descending : SortOrder.Ascending;
            }
            else
            {
                _sortColumn = e.Column;
                // 금액/수익률/종합점수/지표 컬럼(1~7번, 10~11번) 및 최종 액션(12번: 매수추천 우선)은 내림차순 우선
                // 텍스트 컬럼(0:종목명, 8:수급, 9:지뢰)은 오름차순 우선
                _sortOrder = ((e.Column >= 1 && e.Column <= 7) || (e.Column >= 10 && e.Column <= 12)) ? SortOrder.Descending : SortOrder.Ascending;
            }

            UpdateColumnHeaderSortArrows();

            var clickRanks = _portfolio?.Items != null ? BuyPriorityRankService.RankCandidates(_portfolio.Items) : null;
            _lvStocks.ListViewItemSorter = new StockListViewComparer(_sortColumn, _sortOrder, clickRanks);
            _lvStocks.Sort();
        }

        private void UpdateColumnHeaderSortArrows()
        {
            if (_lvStocks == null) return;

            string[] colNames = _activeMarket == MarketRegion.US ? OriginalColumnNamesUs : OriginalColumnNames;
            for (int i = 0; i < _lvStocks.Columns.Count; i++)
            {
                string baseName = (i < colNames.Length) ? colNames[i] : _lvStocks.Columns[i].Text;
                if (i == _sortColumn && _sortOrder != SortOrder.None)
                {
                    _lvStocks.Columns[i].Text = baseName + (_sortOrder == SortOrder.Ascending ? " ▲" : " ▼");
                }
                else
                {
                    _lvStocks.Columns[i].Text = baseName;
                }
            }
        }

        #endregion
    }

    /// <summary>
    /// 주식 포트폴리오 리스트뷰 전용 수치/텍스트 정렬기
    /// </summary>
    public class StockListViewComparer : IComparer
    {
        public int ColumnIndex { get; set; } = -1;
        public SortOrder Order { get; set; } = SortOrder.None;
        private readonly Dictionary<string, BuyPriorityRankInfo> _buyRanks;

        public StockListViewComparer(int column, SortOrder order, Dictionary<string, BuyPriorityRankInfo> buyRanks = null)
        {
            ColumnIndex = column;
            Order = order;
            _buyRanks = buyRanks;
        }

        public int Compare(object x, object y)
        {
            if (Order == SortOrder.None || ColumnIndex < 0) return 0;

            var lviX = x as ListViewItem;
            var lviY = y as ListViewItem;
            if (lviX == null || lviY == null) return 0;

            var itemX = lviX.Tag as StockHoldingItem;
            var itemY = lviY.Tag as StockHoldingItem;
            if (itemX == null || itemY == null) return 0;

            int result = 0;
            switch (ColumnIndex)
            {
                case 0: // 종목명 (한글 가나다순)
                    result = string.Compare(itemX.StockName, itemY.StockName, StringComparison.CurrentCultureIgnoreCase);
                    break;
                case 1: // 현재가 (수치 정렬)
                    result = itemX.CurrentPrice.CompareTo(itemY.CurrentPrice);
                    break;
                case 2: // 전일대비 상승률 (수치 정렬)
                    result = itemX.ChangeRate.CompareTo(itemY.ChangeRate);
                    break;
                case 3: // 평단 (수치 정렬)
                    result = itemX.BuyPrice.CompareTo(itemY.BuyPrice);
                    break;
                case 4: // 보유수량 (수치 정렬)
                    result = itemX.Quantity.CompareTo(itemY.Quantity);
                    break;
                case 5: // 손익금(원) (수치 정렬)
                    result = itemX.ProfitAmount.CompareTo(itemY.ProfitAmount);
                    break;
                case 6: // 수익률 (수치 정렬)
                    result = itemX.ProfitRate.CompareTo(itemY.ProfitRate);
                    break;
                case 7: // 종합점수 (0~10점 수치 정렬)
                    result = itemX.FinalScore.CompareTo(itemY.FinalScore);
                    break;
                case 8: // 수급(외인·기관) (우선순위 정렬: 메이저 매수 > 외인/기관 연속 > 외인/기관 일반 > 수급공방 > 개미홀로 > 메이저 매도)
                    result = SupplyHelper.GetSupplyPriority(itemX).CompareTo(SupplyHelper.GetSupplyPriority(itemY));
                    break;
                case 9: // 지뢰검증 (간결 4단계 우선순위 정렬: 우수 > 안전 > 주의 > 위험)
                    result = LandmineHelper.GetLandminePriority(itemX).CompareTo(LandmineHelper.GetLandminePriority(itemY));
                    break;
                case 10: // 14일 RSI (수치 정렬)
                    result = itemX.Rsi.CompareTo(itemY.Rsi);
                    break;
                case 11: // 5일 거래량 (수치 정렬)
                    result = itemX.VolumeRatio.CompareTo(itemY.VolumeRatio);
                    break;
                case 12: // 권고 지침 / 최종 액션 (우선순위 정렬: 매수추천(#1->#2->#3) > 과열주의 > 관망 > 급락주의 > 비중축소/매수금지)
                    string actX = lviX.SubItems.Count > 12 ? lviX.SubItems[12].Text : string.Empty;
                    string actY = lviY.SubItems.Count > 12 ? lviY.SubItems[12].Text : string.Empty;
                    int prioX = StockVerdictHelper.GetActionPriority(actX);
                    int prioY = StockVerdictHelper.GetActionPriority(actY);
                    result = prioX.CompareTo(prioY);
                    if (result == 0 && _buyRanks != null &&
                        _buyRanks.TryGetValue(BuyPriorityRankService.NormalizeCode(itemX.StockCode), out var rx) &&
                        _buyRanks.TryGetValue(BuyPriorityRankService.NormalizeCode(itemY.StockCode), out var ry))
                    {
                        // Descending 기본 정렬에서 Rank 1이 최상단에 오도록 역순 비교 (Ascending 시 자연 반전)
                        result = ry.Rank.CompareTo(rx.Rank);
                    }
                    if (result == 0)
                    {
                        result = string.Compare(actX, actY, StringComparison.CurrentCultureIgnoreCase);
                    }
                    break;
                case 13: // [Muse CO] 매입금액 (수치 정렬, 관심종목은 보유종목 아래)
                    decimal buyAmtX = (itemX.IsWatchlist || itemX.Quantity <= 0) ? -1m : itemX.TotalBuyAmount;
                    decimal buyAmtY = (itemY.IsWatchlist || itemY.Quantity <= 0) ? -1m : itemY.TotalBuyAmount;
                    result = buyAmtX.CompareTo(buyAmtY);
                    break;
                default:
                    result = 0;
                    break;
            }

            if (result == 0 && ColumnIndex != 0)
            {
                // 동률 시 2차 정렬: 종합점수 내림차순 -> 종목명 가나다순 안정 정렬
                result = itemY.FinalScore.CompareTo(itemX.FinalScore);
                if (result == 0)
                {
                    result = string.Compare(itemX.StockName, itemY.StockName, StringComparison.CurrentCultureIgnoreCase);
                }
                return result;
            }

            return Order == SortOrder.Descending ? -result : result;
        }
    }
}
