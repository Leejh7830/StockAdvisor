using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;
using GateHelper.StockAdvisor.Services;

namespace GateHelper.StockAdvisor
{
    /// <summary>
    /// 프로그램 정량 매수추천의 날짜별 기록 및 사후 5·20거래일 성과를 읽기 전용으로 확인하는 성적표 다이얼로그.
    /// (실전 매매일지 TradeJournalDialog와 완전 분리 · 파일 수정/네트워크 호출/상시 타이머 0%)
    /// </summary>
    public class RecommendationScorecardDialog : Form
    {
        private Label _lblSummary5d;
        private Label _lblSummary20d;
        private Label _lblSampleWarning;
        private ComboBox _cboPeriod;
        private ComboBox _cboMarket;
        private Label _lblEmptyRec;
        private Label _lblEmptyRej;
        private Label _lblRejSummary;
        private ListView _lvRec;
        private ListView _lvRej;
        private ListView _lvPickle;
        private Label _lblEmptyPickle;

        private static readonly Font TitleFont = new Font("Malgun Gothic", 11f, FontStyle.Bold);
        private static readonly Font BoldFont = new Font("Malgun Gothic", 9f, FontStyle.Bold);
        private static readonly Font RegularFont = new Font("Malgun Gothic", 8.8f);

        public RecommendationScorecardDialog()
        {
            this.Text = "📊 프로그램 추천 성적표 (정량 추천 성과 전용 · 읽기 전용)";
            this.Size = new Size(1220, 680);
            this.MinimumSize = new Size(980, 520);
            this.StartPosition = FormStartPosition.CenterParent;
            this.BackColor = Color.FromArgb(16, 20, 28);
            this.ForeColor = Color.White;
            this.Font = RegularFont;
            this.ShowIcon = false;

            InitializeCustomUi();
            LoadAndBindData();
        }

        private void InitializeCustomUi()
        {
            // 1. 상단 요약 패널
            var pnlHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = 112,
                BackColor = Color.FromArgb(22, 27, 38),
                Padding = new Padding(16, 10, 16, 8)
            };

            var lblTitle = new Label
            {
                Text = "📊 프로그램 추천 성적표 — 정량 매수추천 사후 성과 검증 (실제 체결·매매일지와 분리 · 읽기 전용)",
                Font = TitleFont,
                ForeColor = Color.FromArgb(0, 230, 255),
                Dock = DockStyle.Top,
                Height = 24,
                UseMnemonic = false
            };

            _lblSummary5d = new Label
            {
                Font = BoldFont,
                ForeColor = Color.White,
                Dock = DockStyle.Top,
                Height = 22,
                UseMnemonic = false
            };

            _lblSummary20d = new Label
            {
                Font = BoldFont,
                ForeColor = Color.FromArgb(190, 220, 250),
                Dock = DockStyle.Top,
                Height = 22,
                UseMnemonic = false
            };

            _lblSampleWarning = new Label
            {
                Font = RegularFont,
                ForeColor = Color.FromArgb(255, 205, 90),
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false
            };

            pnlHeader.Controls.Add(_lblSampleWarning);
            pnlHeader.Controls.Add(_lblSummary20d);
            pnlHeader.Controls.Add(_lblSummary5d);
            pnlHeader.Controls.Add(lblTitle);

            // 2. 필터 툴바
            var pnlToolbar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 42,
                BackColor = Color.FromArgb(18, 22, 32),
                Padding = new Padding(16, 6, 16, 6)
            };

            var lblPeriod = new Label { Text = "조회 기간:", ForeColor = Color.FromArgb(170, 185, 205), Location = new Point(16, 11), AutoSize = true };
            _cboPeriod = new ComboBox
            {
                Location = new Point(82, 8),
                Width = 110,
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(24, 30, 42),
                ForeColor = Color.White
            };
            _cboPeriod.Items.AddRange(new object[] { "최근 30일", "최근 90일", "전체 기간" });
            _cboPeriod.SelectedIndex = 0;
            _cboPeriod.SelectedIndexChanged += (s, e) => LoadAndBindData();

            var lblMarket = new Label { Text = "시장:", ForeColor = Color.FromArgb(170, 185, 205), Location = new Point(210, 11), AutoSize = true };
            _cboMarket = new ComboBox
            {
                Location = new Point(250, 8),
                Width = 90,
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(24, 30, 42),
                ForeColor = Color.White
            };
            _cboMarket.Items.AddRange(new object[] { "전체", "KR", "US" });
            _cboMarket.SelectedIndex = 0;
            _cboMarket.SelectedIndexChanged += (s, e) => LoadAndBindData();

            var btnRefresh = new Button
            {
                Text = "🔄 파일 다시 읽기",
                Location = new Point(360, 7),
                Size = new Size(120, 27),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(26, 46, 68),
                ForeColor = Color.FromArgb(130, 220, 255),
                Font = BoldFont,
                Cursor = Cursors.Hand
            };
            btnRefresh.FlatAppearance.BorderColor = Color.FromArgb(50, 130, 190);
            btnRefresh.Click += (s, e) => LoadAndBindData();

            var btnClose = new Button
            {
                Text = "닫기",
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(1110, 7),
                Size = new Size(80, 27),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(40, 46, 58),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            btnClose.FlatAppearance.BorderColor = Color.FromArgb(75, 85, 105);
            btnClose.Click += (s, e) => this.Close();

            pnlToolbar.Controls.Add(lblPeriod);
            pnlToolbar.Controls.Add(_cboPeriod);
            pnlToolbar.Controls.Add(lblMarket);
            pnlToolbar.Controls.Add(_cboMarket);
            pnlToolbar.Controls.Add(btnRefresh);
            pnlToolbar.Controls.Add(btnClose);

            // 3. 탭 컨트롤 (추천 성적표 / 탈락·차단 기록)
            var tabs = new TabControl
            {
                Dock = DockStyle.Fill,
                Font = BoldFont
            };

            var tabRec = new TabPage("📊 추천 성적표 (날짜별)")
            {
                BackColor = Color.FromArgb(16, 20, 28),
                ForeColor = Color.White,
                Padding = new Padding(8)
            };

            _lvRec = CreateStyledListView();
            _lvRec.Columns.Add("추천일", 92);
            _lvRec.Columns.Add("시장", 46);
            _lvRec.Columns.Add("종목", 145);
            _lvRec.Columns.Add("판정", 118);
            _lvRec.Columns.Add("추천가", 88, HorizontalAlignment.Right);
            _lvRec.Columns.Add("점수(차/수/뉴/손)", 122, HorizontalAlignment.Center);
            _lvRec.Columns.Add("목표 / 손절", 138, HorizontalAlignment.Right);
            _lvRec.Columns.Add("5일 순수익(초과)", 142, HorizontalAlignment.Right);
            _lvRec.Columns.Add("5일 도달", 98, HorizontalAlignment.Center);
            _lvRec.Columns.Add("20일 순수익(초과)", 142, HorizontalAlignment.Right);
            _lvRec.Columns.Add("20일 도달", 98, HorizontalAlignment.Center);

            _lblEmptyRec = new Label
            {
                Text = "아직 기록된 매수추천 성적표가 없습니다.\n정규장 시세 갱신 중 신규 [매수추천]이 발생하면 자동으로 누적됩니다.",
                ForeColor = Color.FromArgb(160, 175, 195),
                Font = BoldFont,
                TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Fill,
                Visible = false
            };

            tabRec.Controls.Add(_lvRec);
            tabRec.Controls.Add(_lblEmptyRec);

            var tabRej = new TabPage("🚧 탈락·차단 기록 (참고용)")
            {
                BackColor = Color.FromArgb(16, 20, 28),
                ForeColor = Color.White,
                Padding = new Padding(8)
            };

            _lblRejSummary = new Label
            {
                Text = "ℹ️ 탈락·차단 사후 성과(rejected_outcomes.jsonl): 아직 평가된 탈락 표본이 없습니다. (매수 추천 성적표와 완전 분리 집계)",
                ForeColor = Color.FromArgb(245, 200, 110),
                BackColor = Color.FromArgb(30, 26, 20),
                Dock = DockStyle.Top,
                Height = 58,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(10, 4, 10, 4),
                AutoEllipsis = true,
                UseMnemonic = false
            };

            _lvRej = CreateStyledListView();
            _lvRej.Columns.Add("기록일", 92);
            _lvRej.Columns.Add("시장", 46);
            _lvRej.Columns.Add("종목", 150);
            _lvRej.Columns.Add("분류", 110, HorizontalAlignment.Center);
            _lvRej.Columns.Add("최종액션", 88, HorizontalAlignment.Center);
            _lvRej.Columns.Add("당시가", 92, HorizontalAlignment.Right);
            _lvRej.Columns.Add("점수(차/수/뉴/손)", 126, HorizontalAlignment.Center);
            _lvRej.Columns.Add("적용 가드 사유", 420);

            _lblEmptyRej = new Label
            {
                Text = "아직 기록된 탈락·차단 내역이 없습니다.",
                ForeColor = Color.FromArgb(160, 175, 195),
                Font = BoldFont,
                TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Fill,
                Visible = false
            };

            tabRej.Controls.Add(_lvRej);
            tabRej.Controls.Add(_lblEmptyRej);
            tabRej.Controls.Add(_lblRejSummary);

            var tabPickle = new TabPage("🥒 피클 보조 검토 비교 (통과/보류/탈락)")
            {
                BackColor = Color.FromArgb(16, 20, 28),
                ForeColor = Color.White,
                Padding = new Padding(8)
            };

            var lblPickleGuide = new Label
            {
                Text = "ℹ️ 피클 의견(통과/보류/탈락)별 5·20거래일 분리 성과 비교입니다. (전체 기간 기준 · 시장 필터 적용 · 매수 게이트 미적용 · 표본 n≥30 확인)",
                ForeColor = Color.FromArgb(175, 205, 230),
                Font = RegularFont,
                Dock = DockStyle.Top,
                Height = 24
            };

            _lvPickle = CreateStyledListView();
            _lvPickle.Columns.Add("평가 기간", 88, HorizontalAlignment.Center);
            _lvPickle.Columns.Add("피클 판정", 90, HorizontalAlignment.Center);
            _lvPickle.Columns.Add("표본 수 (종목/신호일)", 160, HorizontalAlignment.Center);
            _lvPickle.Columns.Add("승률", 88, HorizontalAlignment.Right);
            _lvPickle.Columns.Add("평균 순수익률", 115, HorizontalAlignment.Right);
            _lvPickle.Columns.Add("목표 도달률", 100, HorizontalAlignment.Right);
            _lvPickle.Columns.Add("표본 충분성 (n≥30)", 180, HorizontalAlignment.Center);

            _lblEmptyPickle = new Label
            {
                Text = "아직 피클 검토의견과 연결된 평가 완료 표본이 없습니다.\n[부가 도구 → 피클 보조 검토 연동]에서 피클 CSV를 붙여넣어 저장하면 성과 평가 후 자동 집계됩니다.",
                ForeColor = Color.FromArgb(160, 175, 195),
                Font = BoldFont,
                TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Fill,
                Visible = false
            };

            tabPickle.Controls.Add(_lvPickle);
            tabPickle.Controls.Add(_lblEmptyPickle);
            tabPickle.Controls.Add(lblPickleGuide);

            tabs.TabPages.Add(tabRec);
            tabs.TabPages.Add(tabRej);
            tabs.TabPages.Add(tabPickle);

            this.Controls.Add(tabs);
            this.Controls.Add(pnlToolbar);
            this.Controls.Add(pnlHeader);
        }

        private ListView CreateStyledListView()
        {
            var lv = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                BackColor = Color.FromArgb(18, 23, 32),
                ForeColor = Color.White,
                Font = RegularFont,
                BorderStyle = BorderStyle.FixedSingle
            };
            return lv;
        }

        private void LoadAndBindData()
        {
            int? recentDays = null;
            if (_cboPeriod.SelectedIndex == 0) recentDays = 30;
            else if (_cboPeriod.SelectedIndex == 1) recentDays = 90;

            string marketFilter = _cboMarket.SelectedIndex == 1 ? "KR" : (_cboMarket.SelectedIndex == 2 ? "US" : "ALL");

            var data = RecommendationScorecardService.Load(recentDays: recentDays, marketFilter: marketFilter);

            BindSummary(data);
            BindRecommendations(data);
            BindRejectedSignals(data);
            BindPickleComparison(marketFilter);
        }

        private void BindPickleComparison(string marketFilter)
        {
            if (_lvPickle == null) return;
            _lvPickle.BeginUpdate();
            _lvPickle.Items.Clear();

            string mkt = string.Equals(marketFilter, "ALL", StringComparison.OrdinalIgnoreCase) ? null : marketFilter;
            var rows = PickleReviewService.SummarizeByPickleVerdict(marketFilter: mkt);
            bool empty = rows.Count == 0;
            _lblEmptyPickle.Visible = empty;
            _lvPickle.Visible = !empty;

            foreach (var s in rows)
            {
                var lvi = new ListViewItem($"{s.HorizonDays}거래일") { UseItemStyleForSubItems = false };
                lvi.ForeColor = Color.FromArgb(190, 215, 240);
                lvi.Font = BoldFont;

                var subV = lvi.SubItems.Add(s.PickleVerdict);
                subV.Font = BoldFont;
                subV.ForeColor = s.PickleVerdict == "통과"
                    ? Color.FromArgb(80, 235, 145)
                    : (s.PickleVerdict == "탈락" ? Color.FromArgb(255, 105, 115) : (s.PickleVerdict == "보류" ? Color.FromArgb(255, 205, 90) : Color.FromArgb(160, 175, 195)));

                lvi.SubItems.Add($"n={s.SampleCount} ({s.UniqueTickers}종목/{s.UniqueSignalDays}일)").ForeColor = Color.White;
                lvi.SubItems.Add($"{s.WinRatePct:F1}%").ForeColor = Color.FromArgb(190, 225, 255);

                var subRet = lvi.SubItems.Add($"{s.AvgNetReturnPct:+0.00;-0.00;0.00}%");
                subRet.Font = BoldFont;
                subRet.ForeColor = s.AvgNetReturnPct >= 0m ? Color.FromArgb(255, 110, 120) : Color.FromArgb(100, 180, 255);

                lvi.SubItems.Add($"{s.TargetHitRatePct:F1}%").ForeColor = Color.FromArgb(160, 235, 195);

                var subReady = lvi.SubItems.Add(s.MeetsMinSampleThreshold ? "✅ 충족 (≥30)" : $"⚠️ 표본 부족 ({s.SampleCount}/30)");
                subReady.ForeColor = s.MeetsMinSampleThreshold ? Color.FromArgb(80, 235, 145) : Color.FromArgb(255, 205, 90);

                _lvPickle.Items.Add(lvi);
            }

            _lvPickle.EndUpdate();
        }

        private void BindSummary(ScorecardLoadResult data)
        {
            string filterTag = $"{_cboPeriod.SelectedItem}·{_cboMarket.SelectedItem}";
            var list5 = data.Summaries.Where(x => x.HorizonDays == 5).OrderByDescending(x => x.HorizonUnit == "trading_days").ThenByDescending(x => x.SampleCount).ToList();
            var list20 = data.Summaries.Where(x => x.HorizonDays == 20).OrderByDescending(x => x.HorizonUnit == "trading_days").ThenByDescending(x => x.SampleCount).ToList();

            _lblSummary5d.Text = FormatSummaryGroups($"5거래일({filterTag})", list5);
            _lblSummary20d.Text = FormatSummaryGroups($"20거래일({filterTag})", list20);

            var readiness = RecommendationScorecardService.EvaluateSampleReadiness(data.Summaries);
            int minRequired = OutcomeTrackingService.MinSampleSizeForTuning;
            string malformedNote = data.SkippedMalformedLines > 0 ? $" | 깨진 줄 {data.SkippedMalformedLines}건 건너뜀" : string.Empty;

            if (data.HasReadError)
            {
                _lblSampleWarning.Text = $"❌ 파일 읽기 오류: {string.Join(" / ", data.ReadErrors)}";
                _lblSampleWarning.ForeColor = Color.FromArgb(255, 110, 120);
            }
            else if (data.Summaries.Count == 0)
            {
                _lblSampleWarning.Text = $"ℹ️ [{filterTag}] 평가 완료 표본 없음 (추천 후 5·20거래일 경과 시 자동 누적){malformedNote}";
                _lblSampleWarning.ForeColor = Color.FromArgb(170, 195, 220);
            }
            else if (!readiness.IsReady)
            {
                string verLabel = string.IsNullOrEmpty(readiness.EvaluatedVersion) ? "거래일 기준" : $"버전 {readiness.EvaluatedVersion}";
                _lblSampleWarning.Text = $"⚠️ 표본 부족 ({verLabel} · 5일 n={readiness.Samples5d}[{readiness.UniqueTickers5d}종목/{readiness.UniqueSignalDays5d}일] · 20일 n={readiness.Samples20d}[{readiness.UniqueTickers20d}종목/{readiness.UniqueSignalDays20d}일] · 각 {minRequired}건 필요) — 해석 주의{malformedNote}";
                _lblSampleWarning.ForeColor = Color.FromArgb(255, 200, 85);
            }
            else
            {
                _lblSampleWarning.Text = $"✅ [버전 {readiness.EvaluatedVersion}] 5일 n={readiness.Samples5d}({readiness.UniqueTickers5d}종목/{readiness.UniqueSignalDays5d}일) · 20일 n={readiness.Samples20d}({readiness.UniqueTickers20d}종목/{readiness.UniqueSignalDays20d}일) 기준 충족 (≥{minRequired}){malformedNote}";
                _lblSampleWarning.ForeColor = Color.FromArgb(95, 235, 155);
            }
        }

        private static string FormatSummaryGroups(string label, System.Collections.Generic.List<OutcomeGroupSummary> groups)
        {
            if (groups == null || groups.Count == 0)
                return $"• {label}: 평가 완료 기록 없음 (대기 중)";

            return $"• {label}: " + string.Join("  ||  ", groups.Select(s =>
            {
                string excess = s.AvgExcessReturnPct.HasValue ? $" 초과{s.AvgExcessReturnPct.Value:+0.0;-0.0;0.0}%" : string.Empty;
                string dupNote = s.DuplicateExcludedCount > 0 ? $",중복{s.DuplicateExcludedCount}제외" : string.Empty;
                string unitTag = s.HorizonUnit == "trading_days" ? "거래일" : "달력일";
                return $"[{s.StrategyVersion}·{unitTag}] n={s.SampleCount}(종목{s.UniqueTickers}/일{s.UniqueSignalDays}{dupNote}) 승률{s.WinRatePct:F1}% 평균{s.AvgNetReturnPct:+0.00;-0.00;0.00}% 중앙{s.MedianNetReturnPct:+0.00;-0.00;0.00}% 최대손실{s.MaxLossPct:+0.0;-0.0;0.0}%{excess}";
            }));
        }

        private void BindRecommendations(ScorecardLoadResult data)
        {
            _lvRec.BeginUpdate();
            _lvRec.Items.Clear();

            bool empty = !data.HasAnyRecommendations;
            _lblEmptyRec.Text = data.HasReadError
                ? $"❌ 성적표 파일을 읽는 중 오류가 발생했습니다.\n{string.Join("\n", data.ReadErrors)}"
                : "아직 기록된 매수추천 성적표가 없습니다.\n정규장 시세 갱신 중 신규 [매수추천]이 발생하면 자동으로 누적됩니다.";
            _lblEmptyRec.Visible = empty;
            _lvRec.Visible = !empty;

            foreach (var r in data.Recommendations)
            {
                MarketRegion mkt = string.Equals(r.Market, "US", StringComparison.OrdinalIgnoreCase) ? MarketRegion.US : MarketRegion.KR;
                string px = r.PriceAtSignal > 0m ? MarketFormatHelper.FormatPrice(r.PriceAtSignal, mkt) : "-";
                string tg = r.TargetPrice > 0m ? MarketFormatHelper.FormatPrice(r.TargetPrice, mkt) : "-";
                string sl = r.StopLossPrice > 0m ? MarketFormatHelper.FormatPrice(r.StopLossPrice, mkt) : "-";
                string scoreDetail = $"{r.TotalScore}점 ({r.ChartScore}/{r.SupplyFinanceScore}/{r.NewsScore}/{r.RiskScore})";

                var lvi = new ListViewItem(r.SignalDateText) { UseItemStyleForSubItems = false };
                lvi.SubItems.Add(r.Market);
                lvi.SubItems.Add($"{r.Name} ({r.Ticker})");
                lvi.SubItems.Add(r.Action);
                lvi.SubItems.Add(px);
                lvi.SubItems.Add(scoreDetail);
                lvi.SubItems.Add($"{tg} / {sl}");

                var sub5Ret = lvi.SubItems.Add(r.Horizon5.ReturnDisplayText);
                sub5Ret.ForeColor = ResolveOutcomeColor(r.Horizon5);
                var sub5Hit = lvi.SubItems.Add(r.Horizon5.HitDisplayText);
                sub5Hit.ForeColor = ResolveHitColor(r.Horizon5);

                var sub20Ret = lvi.SubItems.Add(r.Horizon20.ReturnDisplayText);
                sub20Ret.ForeColor = ResolveOutcomeColor(r.Horizon20);
                var sub20Hit = lvi.SubItems.Add(r.Horizon20.HitDisplayText);
                sub20Hit.ForeColor = ResolveHitColor(r.Horizon20);

                _lvRec.Items.Add(lvi);
            }

            _lvRec.EndUpdate();
        }

        private void BindRejectedSignals(ScorecardLoadResult data)
        {
            if (_lblRejSummary != null)
            {
                if (data.RejectedSummaries != null && data.RejectedSummaries.Count > 0)
                {
                    var parts = data.RejectedSummaries.Take(4).Select(s =>
                    {
                        string tag = s.Decision == "guard_blocked" ? $"차단:{s.PrimaryGuard}" : "근접탈락";
                        string warn = s.MeetsMinSampleThreshold ? "" : "⚠표본부족";
                        return $"[{tag} {s.HorizonDays}d] 평균 {s.AvgNetReturnPct:+0.0;-0.0;0.0}% (중앙 {s.MedianNetReturnPct:+0.0;-0.0;0.0}% · n={s.SampleCount}, {s.UniqueTickers}종목/{s.UniqueSignalDays}일 {warn})";
                    });
                    int extraGroups = Math.Max(0, data.RejectedSummaries.Count - 4);
                    string moreNote = extraGroups > 0 ? $"  … 외 +{extraGroups}개 그룹" : "";
                    bool anyShort = data.RejectedSummaries.Any(s => !s.MeetsMinSampleThreshold);
                    string cautionHeader = anyShort
                        ? "⚠ 30건 미만 표본은 가드 효용·기회비용을 단정하지 마세요. (매수 추천 성적표와 완전 분리 집계)\n"
                        : "";
                    _lblRejSummary.Text = cautionHeader + "📊 탈락·차단 사후 성과 (표본순): " + string.Join("  |  ", parts) + moreNote;
                }
                else
                {
                    _lblRejSummary.Text = "ℹ️ 탈락·차단 사후 성과(rejected_outcomes.jsonl): 아직 5·20거래일 경과 평가 표본이 없습니다. (매수 추천 요약과 완전 분리 집계 · held_skip 제외)";
                }
            }

            _lvRej.BeginUpdate();
            _lvRej.Items.Clear();

            bool empty = !data.HasAnyRejected;
            _lblEmptyRej.Visible = empty;
            _lvRej.Visible = !empty;

            foreach (var r in data.RejectedSignals)
            {
                MarketRegion mkt = string.Equals(r.Market, "US", StringComparison.OrdinalIgnoreCase) ? MarketRegion.US : MarketRegion.KR;
                string px = r.PriceAtSignal > 0m ? MarketFormatHelper.FormatPrice(r.PriceAtSignal, mkt) : "-";
                string scoreDetail = $"{r.TotalScore}점 ({r.ChartScore}/{r.SupplyFinanceScore}/{r.NewsScore}/{r.RiskScore})";

                var lvi = new ListViewItem(r.SignalDateText) { UseItemStyleForSubItems = false };
                lvi.SubItems.Add(r.Market);
                lvi.SubItems.Add($"{r.Name} ({r.Ticker})");
                var subDec = lvi.SubItems.Add(r.Decision);
                subDec.ForeColor = r.Decision == "guard_blocked" ? Color.FromArgb(255, 165, 90)
                    : (r.Decision == "held_skip" ? Color.FromArgb(140, 200, 255) : Color.FromArgb(220, 205, 120));
                lvi.SubItems.Add(r.Action);
                lvi.SubItems.Add(px);
                lvi.SubItems.Add(scoreDetail);
                lvi.SubItems.Add(r.GuardsText);

                _lvRej.Items.Add(lvi);
            }

            _lvRej.EndUpdate();
        }

        private static Color ResolveOutcomeColor(ScorecardOutcomeCell cell)
        {
            if (cell.IsExpiredUnverifiable) return Color.FromArgb(140, 150, 165);
            if (!cell.IsEvaluated) return Color.FromArgb(220, 195, 110);
            if (cell.NetReturnPct > 0m) return Color.FromArgb(90, 255, 160);
            if (cell.NetReturnPct < 0m) return Color.FromArgb(255, 115, 125);
            return Color.LightGray;
        }

        private static Color ResolveHitColor(ScorecardOutcomeCell cell)
        {
            if (!cell.IsEvaluated || cell.IsExpiredUnverifiable) return Color.FromArgb(165, 175, 190);
            if (cell.FirstHit == "target") return Color.FromArgb(90, 240, 175);
            if (cell.FirstHit == "stop") return Color.FromArgb(255, 120, 130);
            if (cell.FirstHit == "same_day_both") return Color.FromArgb(255, 185, 90);
            return Color.FromArgb(185, 195, 210);
        }
    }
}
