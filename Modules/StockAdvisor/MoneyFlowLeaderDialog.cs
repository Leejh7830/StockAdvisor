using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Services;

namespace GateHelper.StockAdvisor
{
    public class MoneyFlowLeaderDialog : Form
    {
        private readonly HashSet<string> _existingCodes;
        private readonly Action<string, string, decimal> _onAddWatchlist;
        private readonly Func<string, Form, bool> _onEvaluateStock;
        private readonly Action<bool> _onToggleEnabled;
        private bool _isFeatureEnabled;

        private List<MoneyFlowGroupItem> _allGroups = new List<MoneyFlowGroupItem>();

        private Label _lblStatus;
        private ProgressBar _pbScan;
        private Button _btnToggleFeature;
        private Panel _pnlBar;
        private SplitContainer _splitMain;
        private Label _lblOffPlaceholder;
        private Label _lblSummaryBar;
        private CheckBox _chkShowAll;
        private ListView _lvGroups;
        private Label _lblMembersHeader;
        private ListView _lvMembers;
        private Label _lblGuide;
        private Button _btnRefresh;

        private static readonly Font BoldFont = new Font("Segoe UI", 9.0f, FontStyle.Bold);

        public MoneyFlowLeaderDialog(
            HashSet<string> existingCodes,
            Action<string, string, decimal> onAddWatchlist,
            Func<string, Form, bool> onEvaluateStock = null,
            bool isFeatureEnabled = true,
            Action<bool> onToggleEnabled = null)
        {
            _existingCodes = existingCodes != null
                ? new HashSet<string>(existingCodes.Select(x => x.TrimStart('0')), StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _onAddWatchlist = onAddWatchlist;
            _onEvaluateStock = onEvaluateStock;
            _isFeatureEnabled = isFeatureEnabled;
            _onToggleEnabled = onToggleEnabled;

            this.Text = "🔥 오늘의 핵심 자금 흐름 & 대장주 TOP 8 (Money Flow)";
            this.Size = new Size(1180, 680);
            this.MinimumSize = new Size(980, 560);
            this.StartPosition = FormStartPosition.CenterParent;
            this.BackColor = Color.FromArgb(18, 22, 32);
            this.ForeColor = Color.White;
            this.Font = new Font("Malgun Gothic", 9f);
            this.KeyPreview = true;
            this.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) this.Close(); };

            InitializeCustomUi();
            ApplyFeatureEnabledUi();
            this.Shown += async (s, e) =>
            {
                if (_isFeatureEnabled)
                {
                    AutoFitGroupColumns();
                    AutoFitMemberColumns();
                    await LoadDataAsync(false);
                }
            };
        }

        private void InitializeCustomUi()
        {
            // 1. 상단 헤더
            var pnlHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = 80,
                BackColor = Color.FromArgb(24, 28, 40),
                Padding = new Padding(16, 8, 16, 6)
            };

            var lblTitle = new Label
            {
                Text = "🔥 오늘의 핵심 자금 흐름 & 대장주 보드 (TOP 8 자동 압축)",
                Font = new Font("Malgun Gothic", 12f, FontStyle.Bold),
                ForeColor = Color.FromArgb(255, 175, 65),
                Dock = DockStyle.Top,
                Height = 26
            };

            var lblSub = new Label
            {
                Text = "500억 미만 소형 잡주 테마를 자동 제외하고, 실제 큰돈(거래대금)과 동반 상승이 몰린 핵심 주도 섹터와 👑 대장주만 압축해 보여줍니다.",
                Font = new Font("Malgun Gothic", 8.8f),
                ForeColor = Color.FromArgb(175, 195, 225),
                Dock = DockStyle.Top,
                Height = 22
            };

            _lblStatus = new Label
            {
                Text = "실시간 핵심 자금 흐름 스캔 준비 중...",
                Font = new Font("Malgun Gothic", 8.5f),
                ForeColor = Color.FromArgb(0, 220, 255),
                Dock = DockStyle.Bottom,
                Height = 20
            };

            _pbScan = new ProgressBar
            {
                Dock = DockStyle.Bottom,
                Height = 3,
                Style = ProgressBarStyle.Continuous,
                Visible = false
            };

            var pnlHeaderRight = new Panel
            {
                Dock = DockStyle.Right,
                Width = 132,
                BackColor = Color.Transparent,
                Padding = new Padding(8, 12, 0, 14)
            };

            _btnToggleFeature = new Button
            {
                Text = "자금흐름 OFF",
                Dock = DockStyle.Fill,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Malgun Gothic", 9.0f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnToggleFeature.Click += async (s, e) =>
            {
                _isFeatureEnabled = !_isFeatureEnabled;
                _onToggleEnabled?.Invoke(_isFeatureEnabled);
                ApplyFeatureEnabledUi();
                if (_isFeatureEnabled)
                {
                    AutoFitGroupColumns();
                    AutoFitMemberColumns();
                    await LoadDataAsync(false);
                }
            };
            pnlHeaderRight.Controls.Add(_btnToggleFeature);

            pnlHeader.Controls.Add(_lblStatus);
            pnlHeader.Controls.Add(_pbScan);
            pnlHeader.Controls.Add(lblSub);
            pnlHeader.Controls.Add(lblTitle);
            pnlHeader.Controls.Add(pnlHeaderRight);

            // 2. 슬림 요약 & 전체보기 토글 바 (복잡한 4가지 버튼 제거 → 단일 핵심 뷰)
            _pnlBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 36,
                BackColor = Color.FromArgb(16, 20, 28),
                Padding = new Padding(16, 6, 16, 6)
            };

            _lblSummaryBar = new Label
            {
                Text = "🏆 오늘 진짜 돈이 몰린 핵심 주도 섹터 TOP 8 (거래대금 × 상승확산 단일 순위)",
                Font = new Font("Malgun Gothic", 8.9f, FontStyle.Bold),
                ForeColor = Color.FromArgb(255, 210, 100),
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft
            };

            _chkShowAll = new CheckBox
            {
                Text = "전체 보기 (소형 테마 포함)",
                Font = new Font("Malgun Gothic", 8.6f),
                ForeColor = Color.FromArgb(180, 200, 230),
                Dock = DockStyle.Right,
                AutoSize = true,
                Checked = false,
                Cursor = Cursors.Hand,
                Padding = new Padding(0, 2, 0, 0)
            };
            _chkShowAll.CheckedChanged += (s, e) => RenderGroups();

            _pnlBar.Controls.Add(_lblSummaryBar);
            _pnlBar.Controls.Add(_chkShowAll);

            // 3. 중앙 좌우 분할 (좌: 핵심 주도 섹터 TOP 8, 우: 대장주·구성종목)
            _splitMain = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                SplitterDistance = 650,
                BackColor = Color.FromArgb(30, 36, 50)
            };
            var split = _splitMain;

            // 좌측: 핵심 자금 흐름 목록
            _lvGroups = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                BackColor = Color.FromArgb(18, 20, 26),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.0f),
                BorderStyle = BorderStyle.None
            };
            _lvGroups.Columns.Add("순위", 40, HorizontalAlignment.Center);
            _lvGroups.Columns.Add("유형", 48, HorizontalAlignment.Center);
            _lvGroups.Columns.Add("핵심 주도 섹터 / 테마명", 190);
            _lvGroups.Columns.Add("등락률", 66, HorizontalAlignment.Right);
            _lvGroups.Columns.Add("상승비율", 78, HorizontalAlignment.Center);
            _lvGroups.Columns.Add("유입 거래대금", 94, HorizontalAlignment.Right);
            _lvGroups.Columns.Add("👑 대장주", 126);

            EnableDoubleBuffer(_lvGroups);
            _lvGroups.Resize += (s, e) => AutoFitGroupColumns();
            _lvGroups.SelectedIndexChanged += (s, e) =>
            {
                if (_lvGroups.SelectedItems.Count > 0 && _lvGroups.SelectedItems[0].Tag is MoneyFlowGroupItem grp)
                {
                    RenderMembers(grp);
                }
            };
            split.Panel1.Controls.Add(_lvGroups);

            // 우측: 선택 섹터의 대장주 & 구성종목
            var pnlRight = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(18, 20, 26)
            };

            _lblMembersHeader = new Label
            {
                Text = "좌측 핵심 섹터를 선택하면 대장주 및 구성 종목이 표시됩니다.",
                Font = new Font("Malgun Gothic", 9.0f, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 225, 255),
                BackColor = Color.FromArgb(24, 30, 44),
                Dock = DockStyle.Top,
                Height = 32,
                Padding = new Padding(10, 0, 10, 0),
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };

            _lvMembers = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                BackColor = Color.FromArgb(18, 20, 26),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.0f),
                BorderStyle = BorderStyle.None
            };
            _lvMembers.Columns.Add("구분", 76, HorizontalAlignment.Center);
            _lvMembers.Columns.Add("종목명", 128);
            _lvMembers.Columns.Add("현재가", 80, HorizontalAlignment.Right);
            _lvMembers.Columns.Add("등락률", 68, HorizontalAlignment.Right);
            _lvMembers.Columns.Add("거래대금", 86, HorizontalAlignment.Right);
            _lvMembers.Columns.Add("관심 등록", 76, HorizontalAlignment.Center);

            EnableDoubleBuffer(_lvMembers);
            _lvMembers.Resize += (s, e) => AutoFitMemberColumns();

            _lvMembers.DoubleClick += (s, e) =>
            {
                if (_lvMembers.SelectedItems.Count > 0 && _lvMembers.SelectedItems[0].Tag is MoneyFlowMemberStock mem)
                {
                    _onEvaluateStock?.Invoke(mem.StockCode, this);
                }
            };

            _lvMembers.MouseClick += (s, e) =>
            {
                var hit = _lvMembers.HitTest(e.Location);
                if (hit.Item != null && hit.SubItem != null)
                {
                    int colIdx = hit.Item.SubItems.IndexOf(hit.SubItem);
                    if (colIdx == 5 || hit.SubItem.Text == "+ 담기")
                    {
                        AddMemberToWatchlist(hit.Item);
                    }
                }
            };

            _lvMembers.MouseMove += (s, e) =>
            {
                var hit = _lvMembers.HitTest(e.Location);
                _lvMembers.Cursor = (hit.Item != null && hit.SubItem != null && hit.SubItem.Text == "+ 담기")
                    ? Cursors.Hand
                    : Cursors.Default;
            };

            pnlRight.Controls.Add(_lvMembers);
            pnlRight.Controls.Add(_lblMembersHeader);
            split.Panel2.Controls.Add(pnlRight);

            // 4. 하단 바
            var pnlFooter = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 46,
                BackColor = Color.FromArgb(24, 28, 40),
                Padding = new Padding(16, 7, 16, 7)
            };

            _lblGuide = new Label
            {
                Text = "[안내] 우측 대장주/종목을 더블클릭하면 [종목 평가]가 열리고, [+ 담기]를 클릭하면 관심종목에 즉시 등록됩니다.",
                Font = new Font("Malgun Gothic", 8.8f),
                ForeColor = Color.FromArgb(205, 225, 245),
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };

            var btnClose = new Button
            {
                Text = "닫기",
                Size = new Size(76, 32),
                Dock = DockStyle.Right,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(32, 38, 52),
                ForeColor = Color.FromArgb(200, 215, 230),
                Cursor = Cursors.Hand
            };
            btnClose.FlatAppearance.BorderColor = Color.FromArgb(60, 75, 100);
            btnClose.Click += (s, e) => this.Close();

            _btnRefresh = new Button
            {
                Text = "새로고침",
                Font = new Font("Malgun Gothic", 9f, FontStyle.Bold),
                Size = new Size(88, 32),
                Dock = DockStyle.Right,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(28, 42, 64),
                ForeColor = Color.FromArgb(100, 210, 255),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 8, 0)
            };
            _btnRefresh.FlatAppearance.BorderColor = Color.FromArgb(50, 130, 200);
            _btnRefresh.Click += async (s, e) => await LoadDataAsync(true);

            pnlFooter.Controls.Add(_lblGuide);
            pnlFooter.Controls.Add(_btnRefresh);
            pnlFooter.Controls.Add(btnClose);

            _lblOffPlaceholder = new Label
            {
                Text = "자금흐름 대장주 기능이 현재 OFF 상태입니다.\n\n우측 상단의 [자금흐름 OFF] 버튼을 눌러 ON으로 전환하면\n실시간 핵심 자금 흐름 및 섹터·테마 대장주 스캔이 가동됩니다.\n\n(OFF 상태에서는 스캔·HTTP 요청·백그라운드 리소스를 전혀 사용하지 않습니다.)",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Malgun Gothic", 10.2f, FontStyle.Bold),
                ForeColor = Color.FromArgb(145, 165, 195),
                BackColor = Color.FromArgb(16, 20, 28),
                Visible = false
            };

            this.Controls.Add(_lblOffPlaceholder);
            this.Controls.Add(_splitMain);
            this.Controls.Add(_pnlBar);
            this.Controls.Add(pnlHeader);
            this.Controls.Add(pnlFooter);
        }

        private void ApplyFeatureEnabledUi()
        {
            if (_btnToggleFeature != null && !_btnToggleFeature.IsDisposed)
            {
                if (_isFeatureEnabled)
                {
                    _btnToggleFeature.Text = "자금흐름 ON";
                    _btnToggleFeature.BackColor = Color.FromArgb(56, 36, 16);
                    _btnToggleFeature.ForeColor = Color.FromArgb(255, 195, 80);
                    _btnToggleFeature.FlatAppearance.BorderColor = Color.FromArgb(255, 165, 40);
                }
                else
                {
                    _btnToggleFeature.Text = "자금흐름 OFF";
                    _btnToggleFeature.BackColor = Color.FromArgb(26, 30, 42);
                    _btnToggleFeature.ForeColor = Color.FromArgb(145, 160, 185);
                    _btnToggleFeature.FlatAppearance.BorderColor = Color.FromArgb(72, 84, 108);
                }
            }

            if (_splitMain != null) _splitMain.Visible = _isFeatureEnabled;
            if (_pnlBar != null) _pnlBar.Visible = _isFeatureEnabled;
            if (_lblOffPlaceholder != null) _lblOffPlaceholder.Visible = !_isFeatureEnabled;
            if (_btnRefresh != null) _btnRefresh.Enabled = _isFeatureEnabled;

            if (!_isFeatureEnabled)
            {
                _allGroups.Clear();
                _lvGroups?.Items.Clear();
                _lvMembers?.Items.Clear();
                if (_pbScan != null) _pbScan.Visible = false;
                if (_lblStatus != null)
                {
                    _lblStatus.Text = "자금흐름 대장주 기능이 현재 OFF 상태입니다. (우측 상단 토글에서 ON 전환 가능 · HTTP 0건)";
                    _lblStatus.ForeColor = Color.FromArgb(150, 165, 190);
                }
            }
            else if (_lblStatus != null)
            {
                _lblStatus.Text = "실시간 핵심 자금 흐름 스캔 준비 중...";
                _lblStatus.ForeColor = Color.FromArgb(0, 220, 255);
            }
        }

        private void AutoFitGroupColumns()
        {
            if (_lvGroups == null || _lvGroups.Columns.Count < 7) return;
            try
            {
                int avail = _lvGroups.ClientSize.Width - 4;
                if (avail <= 340) return;

                int c0 = 40; // 순위
                int c1 = 48; // 유형
                int c3 = 66; // 등락률
                int c4 = 80; // 상승비율
                int c5 = 94; // 유입 거래대금
                int flex = Math.Max(220, avail - (c0 + c1 + c3 + c4 + c5));
                int c2 = (int)(flex * 0.56); // 섹터/테마명
                int c6 = flex - c2;          // 👑 대장주

                _lvGroups.Columns[0].Width = c0;
                _lvGroups.Columns[1].Width = c1;
                _lvGroups.Columns[2].Width = Math.Max(130, c2);
                _lvGroups.Columns[3].Width = c3;
                _lvGroups.Columns[4].Width = c4;
                _lvGroups.Columns[5].Width = c5;
                _lvGroups.Columns[6].Width = Math.Max(110, c6);
            }
            catch { }
        }

        private void AutoFitMemberColumns()
        {
            if (_lvMembers == null || _lvMembers.Columns.Count < 6) return;
            try
            {
                int avail = _lvMembers.ClientSize.Width - 4;
                if (avail <= 300) return;

                int c0 = 76; // 구분
                int c2 = 80; // 현재가
                int c3 = 68; // 등락률
                int c4 = 86; // 거래대금
                int c5 = 76; // 관심 등록
                int c1 = Math.Max(110, avail - (c0 + c2 + c3 + c4 + c5)); // 종목명

                _lvMembers.Columns[0].Width = c0;
                _lvMembers.Columns[1].Width = c1;
                _lvMembers.Columns[2].Width = c2;
                _lvMembers.Columns[3].Width = c3;
                _lvMembers.Columns[4].Width = c4;
                _lvMembers.Columns[5].Width = c5;
            }
            catch { }
        }

        private async Task LoadDataAsync(bool forceRefresh)
        {
            if (!_isFeatureEnabled) return;
            _btnRefresh.Enabled = false;
            _pbScan.Visible = true;
            _pbScan.Value = 15;
            _lblStatus.Text = "오늘 시장 전체 테마·업종 자금 흐름 및 대장주 핵심 압축 중...";

            var prog = new Progress<int>(pct =>
            {
                if (this.IsHandleCreated && !this.IsDisposed)
                {
                    this.BeginInvoke(new Action(() =>
                    {
                        if (this.IsDisposed || _pbScan == null || _pbScan.IsDisposed) return;
                        _pbScan.Value = Math.Min(100, Math.Max(15, pct));
                    }));
                }
            });

            try
            {
                _allGroups = await MoneyFlowLeaderService.FetchCoreMoneyFlowAsync(forceRefresh, prog);
                if (!_isFeatureEnabled || this.IsDisposed || this.Disposing) return;
                foreach (var grp in _allGroups)
                {
                    foreach (var m in grp.Members)
                    {
                        m.IsAlreadyInPortfolio = _existingCodes.Contains(m.StockCode.TrimStart('0'));
                    }
                }
                RenderGroups();

                int coreCount = _allGroups.Count(x => x.IsCoreLeader);
                var top1 = _allGroups.FirstOrDefault();
                string topInfo = top1 != null
                    ? $" | 오늘 1위: [{top1.GroupName}] ({top1.TotalTradingValueText}, 👑 {top1.LeaderStock?.StockName ?? "-"})"
                    : string.Empty;
                _lblStatus.Text = $"스캔 완료 ({DateTime.Now:HH:mm:ss}) · 핵심 주도 {coreCount}개 포착 (전체 {_allGroups.Count}개 중 압축){topInfo}";
            }
            catch (Exception ex)
            {
                if (_isFeatureEnabled && !this.IsDisposed && _lblStatus != null) _lblStatus.Text = $"수집 실패: {ex.Message}";
            }
            finally
            {
                if (!this.IsDisposed)
                {
                    if (_btnRefresh != null) _btnRefresh.Enabled = _isFeatureEnabled;
                    if (_pbScan != null) _pbScan.Visible = false;
                }
            }
        }

        private void RenderGroups()
        {
            _lvGroups.BeginUpdate();
            _lvGroups.Items.Clear();

            bool showAll = _chkShowAll != null && _chkShowAll.Checked;
            List<MoneyFlowGroupItem> targets;
            if (showAll)
            {
                targets = _allGroups;
                _lblSummaryBar.Text = $"📋 전체 테마·업종 {_allGroups.Count}개 표시 중 (자금유입 × 상승확산 순)";
            }
            else
            {
                var core = _allGroups.Where(x => x.IsCoreLeader).Take(8).ToList();
                if (core.Count < 5)
                {
                    core = _allGroups.Take(8).ToList();
                }
                targets = core;
                _lblSummaryBar.Text = $"🏆 오늘 진짜 돈이 몰린 핵심 주도 섹터 TOP {targets.Count} (500억 미만 잡주 자동 제외)";
            }

            int rank = 1;
            foreach (var grp in targets)
            {
                string typeStr = grp.GroupType == MoneyFlowGroupType.Theme ? "테마" : "업종";
                string leaderText = grp.LeaderStock != null
                    ? $"{grp.LeaderStock.StockName} ({grp.LeaderStock.ChangeRate:+0.0;-0.0}%)"
                    : "-";

                var lvi = new ListViewItem(new[]
                {
                    $"{rank++}",
                    typeStr,
                    grp.GroupName,
                    $"{grp.ChangeRate:+0.00;-0.00;0.00}%",
                    $"{grp.RiseCount}/{grp.TotalCount} ({grp.RiseRatio:F0}%)",
                    grp.TotalTradingValueText,
                    leaderText
                });
                lvi.Tag = grp;
                lvi.UseItemStyleForSubItems = false;

                lvi.SubItems[0].ForeColor = rank <= 4 ? Color.FromArgb(255, 215, 70) : Color.FromArgb(145, 165, 195);
                lvi.SubItems[0].Font = BoldFont;
                lvi.SubItems[1].ForeColor = grp.GroupType == MoneyFlowGroupType.Theme ? Color.FromArgb(255, 165, 95) : Color.FromArgb(95, 200, 255);
                lvi.SubItems[2].ForeColor = grp.IsCoreLeader ? Color.FromArgb(240, 248, 255) : Color.FromArgb(165, 180, 200);
                lvi.SubItems[2].Font = BoldFont;
                lvi.SubItems[3].ForeColor = grp.ChangeRate > 0 ? Color.FromArgb(255, 95, 95) : (grp.ChangeRate < 0 ? Color.FromArgb(85, 165, 255) : Color.Silver);
                lvi.SubItems[3].Font = BoldFont;
                lvi.SubItems[4].ForeColor = grp.RiseRatio >= 70m ? Color.FromArgb(80, 235, 155) : Color.FromArgb(190, 210, 235);
                lvi.SubItems[5].ForeColor = grp.TotalTradingValueRaw >= 500000000000L ? Color.FromArgb(255, 215, 70) : Color.FromArgb(210, 225, 245);
                lvi.SubItems[5].Font = BoldFont;
                lvi.SubItems[6].ForeColor = Color.FromArgb(255, 190, 80);
                lvi.SubItems[6].Font = BoldFont;

                _lvGroups.Items.Add(lvi);
            }

            _lvGroups.EndUpdate();
            AutoFitGroupColumns();

            if (_lvGroups.Items.Count > 0)
            {
                _lvGroups.Items[0].Selected = true;
            }
            else
            {
                _lvMembers.Items.Clear();
            }
        }

        private void RenderMembers(MoneyFlowGroupItem grp)
        {
            if (grp == null) return;

            _lblMembersHeader.Text = $"{grp.PowerBadge} [{grp.GroupName}] {grp.ChangeRate:+0.00;-0.00}% | 자금 {grp.TotalTradingValueText} | 👑 {grp.LeaderStock?.StockName ?? "-"}";

            _lvMembers.BeginUpdate();
            _lvMembers.Items.Clear();

            foreach (var m in grp.Members)
            {
                string regText = m.IsAlreadyInPortfolio ? "★ 등록됨" : "+ 담기";
                var lvi = new ListViewItem(new[]
                {
                    m.RoleBadge,
                    m.StockName,
                    $"{m.CurrentPrice:N0}",
                    $"{m.ChangeRate:+0.00;-0.00;0.00}%",
                    m.TradingValueText,
                    regText
                });
                lvi.Tag = m;
                lvi.UseItemStyleForSubItems = false;

                if (m.RoleBadge.Contains("대장주"))
                {
                    lvi.SubItems[0].ForeColor = Color.FromArgb(255, 215, 65);
                    lvi.SubItems[0].Font = BoldFont;
                }
                else if (m.RoleBadge.Contains("부대장"))
                {
                    lvi.SubItems[0].ForeColor = Color.FromArgb(170, 225, 255);
                    lvi.SubItems[0].Font = BoldFont;
                }
                else
                {
                    lvi.SubItems[0].ForeColor = Color.FromArgb(145, 165, 190);
                }

                lvi.SubItems[1].ForeColor = Color.FromArgb(235, 245, 255);
                lvi.SubItems[1].Font = BoldFont;
                lvi.SubItems[2].ForeColor = Color.FromArgb(215, 230, 245);
                lvi.SubItems[3].ForeColor = m.ChangeRate > 0 ? Color.FromArgb(255, 95, 95) : (m.ChangeRate < 0 ? Color.FromArgb(85, 165, 255) : Color.Silver);
                lvi.SubItems[3].Font = BoldFont;
                lvi.SubItems[4].ForeColor = m.TradingValueRaw >= 100000000000L ? Color.FromArgb(255, 215, 65) : Color.FromArgb(200, 220, 240);
                lvi.SubItems[5].ForeColor = m.IsAlreadyInPortfolio ? Color.FromArgb(0, 216, 255) : Color.FromArgb(255, 145, 210);
                lvi.SubItems[5].Font = BoldFont;

                _lvMembers.Items.Add(lvi);
            }

            _lvMembers.EndUpdate();
            AutoFitMemberColumns();
        }

        private void AddMemberToWatchlist(ListViewItem lvi)
        {
            if (!(lvi?.Tag is MoneyFlowMemberStock mem)) return;
            if (mem.IsAlreadyInPortfolio)
            {
                ToastNotification.Show($"[{mem.StockName}] 종목은 이미 포트폴리오/관심종목에 등록되어 있습니다.", "알림", ToastIcon.Info);
                return;
            }

            try
            {
                _onAddWatchlist?.Invoke(mem.StockCode, mem.StockName, mem.CurrentPrice);
                mem.IsAlreadyInPortfolio = true;
                _existingCodes.Add(mem.StockCode.TrimStart('0'));
                lvi.SubItems[5].Text = "★ 등록됨";
                lvi.SubItems[5].ForeColor = Color.FromArgb(0, 216, 255);
                _lblGuide.Text = $"[완료] [{mem.StockName}] 종목을 내 관심종목에 등록했습니다.";
                ToastNotification.Show($"[{mem.StockName}] 관심 종목에 등록되었습니다.", "관심 종목 등록 완료", ToastIcon.Success);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"등록 중 오류가 발생했습니다: {ex.Message}", "오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static void EnableDoubleBuffer(ListView lv)
        {
            typeof(ListView).InvokeMember("DoubleBuffered",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.SetProperty,
                null, lv, new object[] { true });
        }
    }
}
