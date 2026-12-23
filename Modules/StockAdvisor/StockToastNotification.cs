using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using GateHelper.StockAdvisor.Models;

namespace GateHelper.StockAdvisor
{
    /// <summary>
    /// 보유 종목 목표가/손절가 또는 관심 종목 적정 매수가 도달 시 화면 우측 하단에 표시되는 다크 네온 토스트 알림
    /// (클릭·닫기[✕] 또는 10분 경과 시 자동 종료되어 화면 잔류 방지)
    /// </summary>
    public class StockToastNotification : Form
    {
        private const int HitAutoCloseDurationMs = 30 * 1000;   // 실제 도달(목표/손절/매수) 알림: 30초
        private const int InfoAutoCloseDurationMs = 15 * 1000;  // 임박·익절/손절가 변동 알림: 15초
        private static readonly List<StockToastNotification> _openToasts = new List<StockToastNotification>();
        public static event Action<StockAlertLogItem> AlertLogged;

        // 제로 리소스 정적 폰트 및 GDI+ 브러시/펜 캐시 (토스트 다중 생성 및 OnPaint 시 GC 0B, 핸들 누수 0)
        private static readonly Font TitleFont = new Font("Malgun Gothic", 9.8f, FontStyle.Bold);
        private static readonly Font BodyFont = new Font("Malgun Gothic", 8.4f);
        private static readonly Font ConfirmFont = new Font("Malgun Gothic", 8.2f, FontStyle.Bold);
        private static readonly Font CloseFont = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        private static readonly Pen PenTarget = new Pen(Color.FromArgb(0, 230, 118), 1.5f);
        private static readonly Pen PenBuy = new Pen(Color.FromArgb(0, 216, 255), 1.5f);
        private static readonly Pen PenStop = new Pen(Color.FromArgb(255, 75, 85), 1.5f);
        private static readonly Pen PenNear = new Pen(Color.FromArgb(255, 193, 7), 1.5f);
        private static readonly Pen PenChanged = new Pen(Color.FromArgb(180, 140, 255), 1.5f);

        private static readonly SolidBrush BrushTarget = new SolidBrush(Color.FromArgb(0, 230, 118));
        private static readonly SolidBrush BrushBuy = new SolidBrush(Color.FromArgb(0, 216, 255));
        private static readonly SolidBrush BrushStop = new SolidBrush(Color.FromArgb(255, 75, 85));
        private static readonly SolidBrush BrushNear = new SolidBrush(Color.FromArgb(255, 193, 7));
        private static readonly SolidBrush BrushChanged = new SolidBrush(Color.FromArgb(180, 140, 255));
        private static readonly SolidBrush BrushGaugeTrack = new SolidBrush(Color.FromArgb(30, 38, 54));

        private readonly Action _onClickAction;
        private readonly ToastAlertType _alertType;
        private readonly Timer _autoCloseTimer;
        private readonly DateTime _createdUtc;
        private readonly int _autoCloseDurationMs;
        private double _remainingRatio = 1.0;

        public StockToastNotification(
            string stockName,
            string stockCode,
            decimal currentPrice,
            decimal triggerPrice,
            decimal changeRate,
            ToastAlertType alertType,
            Action onClickAction = null,
            string customMessage = null,
            string customSubText = null)
        {
            _alertType = alertType;
            _onClickAction = onClickAction;

            this.FormBorderStyle = FormBorderStyle.None;
            this.ShowInTaskbar = false;
            this.TopMost = true;
            this.StartPosition = FormStartPosition.Manual;
            this.Size = new Size(390, 82);
            this.BackColor = Color.FromArgb(16, 20, 30);
            this.ForeColor = Color.White;
            this.DoubleBuffered = true;
            this.Cursor = Cursors.Hand;

            Color accentColor;
            string actionStatus;

            switch (alertType)
            {
                case ToastAlertType.TargetHit:
                    accentColor = Color.FromArgb(0, 230, 118);
                    actionStatus = "매도가 도달";
                    break;
                case ToastAlertType.BuyHit:
                    accentColor = Color.FromArgb(0, 216, 255);
                    actionStatus = "매수가 도달";
                    break;
                case ToastAlertType.StopHit:
                    accentColor = Color.FromArgb(255, 75, 85);
                    actionStatus = "손절가 도달";
                    break;
                case ToastAlertType.TargetNear:
                    accentColor = Color.FromArgb(255, 193, 7); // 골드 옐로우
                    actionStatus = "익절가 1.5% 도달임박";
                    break;
                case ToastAlertType.StopNear:
                    accentColor = Color.FromArgb(255, 140, 0); // 오렌지 경보
                    actionStatus = "손절가 1.5% 접근경고";
                    break;
                case ToastAlertType.BuyNear:
                    accentColor = Color.FromArgb(0, 220, 255); // 네온 사이언
                    actionStatus = "매수가 1.5% 접근임박";
                    break;
                case ToastAlertType.TargetChanged:
                    accentColor = Color.FromArgb(180, 140, 255); // 네온 퍼플
                    actionStatus = "AI 익절가 변동 알림";
                    break;
                case ToastAlertType.StopChanged:
                    accentColor = Color.FromArgb(255, 110, 160); // 핑크 로즈
                    actionStatus = "AI 손절가 변동 알림";
                    break;
                case ToastAlertType.WatchlistReconciled:
                    accentColor = Color.FromArgb(120, 195, 255); // 스카이 블루 (요약 알림)
                    actionStatus = "관심종목 자동 정리";
                    break;
                case ToastAlertType.ReservedBuyCancel:
                    accentColor = Color.FromArgb(255, 165, 50);  // 오렌지 (예약매수 취소 검토)
                    actionStatus = "예약매수 취소 검토";
                    break;
                default:
                    accentColor = Color.FromArgb(0, 216, 255);
                    actionStatus = "가격 알림";
                    break;
            }

            var itemMarket = MarketFormatHelper.DetectMarket(stockCode);
            string headline = !string.IsNullOrEmpty(customMessage)
                ? customMessage
                : $"[{stockName} {MarketFormatHelper.FormatPrice(triggerPrice, itemMarket)} {actionStatus}]";

            // 1. 헤더 (종목명 + 가격 + 도달여부)
            var lblTitle = new Label
            {
                Text = headline,
                Font = TitleFont,
                ForeColor = accentColor,
                Location = new Point(14, 11),
                Size = new Size(344, 24),
                BackColor = Color.Transparent,
                AutoEllipsis = true,
                UseMnemonic = false
            };
            lblTitle.Click += (s, e) => HandleClick();

            // 2. 서브 안내: 현재가 및 클릭 차트 이동 가이드 (요약 알림 시 customSubText 우선 표시)
            var lblBody = new Label
            {
                Text = !string.IsNullOrEmpty(customSubText)
                    ? customSubText
                    : $"현재가: {MarketFormatHelper.FormatPrice(currentPrice, itemMarket)} ({changeRate:+0.00;-0.00}%) · 클릭 시 차트 이동",
                Font = BodyFont,
                ForeColor = Color.FromArgb(170, 190, 215),
                Location = new Point(14, 42),
                Size = new Size(305, 20),
                BackColor = Color.Transparent,
                AutoEllipsis = true,
                UseMnemonic = false
            };
            lblBody.Click += (s, e) => HandleClick();

            // 3. 확인 버튼 (영구 대기 확인 후 닫기)
            var btnConfirm = new Button
            {
                Text = "확인",
                Font = ConfirmFont,
                ForeColor = accentColor,
                BackColor = Color.FromArgb(24, 32, 46),
                FlatStyle = FlatStyle.Flat,
                Size = new Size(50, 24),
                Location = new Point(this.Width - 60, 42),
                Cursor = Cursors.Hand
            };
            btnConfirm.FlatAppearance.BorderColor = accentColor;
            btnConfirm.Click += (s, e) => HandleClick();

            // 4. 닫기 버튼 (X)
            var btnClose = new Button
            {
                Text = "✕",
                Font = CloseFont,
                ForeColor = Color.FromArgb(140, 160, 185),
                BackColor = Color.Transparent,
                FlatStyle = FlatStyle.Flat,
                Size = new Size(22, 22),
                Location = new Point(this.Width - 26, 6),
                Cursor = Cursors.Hand
            };
            btnClose.FlatAppearance.BorderSize = 0;
            btnClose.FlatAppearance.MouseOverBackColor = Color.FromArgb(40, 50, 70);
            btnClose.Click += (s, e) => this.Close();

            this.Controls.Add(btnConfirm);
            this.Controls.Add(btnClose);
            this.Controls.Add(lblTitle);
            this.Controls.Add(lblBody);
            this.Click += (s, e) => HandleClick();

            // 5. 우측 하단 작업표시줄 위 배치 (동시 알림 시 위로 차곡차곡 스택, 확인 전까지 유지)
            Rectangle workArea = Screen.PrimaryScreen.WorkingArea;
            int offsetIndex = 0;
            lock (_openToasts)
            {
                _openToasts.RemoveAll(t => t.IsDisposed || !t.Visible);
                offsetIndex = Math.Min(_openToasts.Count, 4);
                _openToasts.Add(this);
            }

            int stackY = workArea.Bottom - this.Height - 16 - (offsetIndex * (this.Height + 8));
            int stackX = workArea.Right - this.Width - 16;
            this.Location = new Point(stackX, Math.Max(workArea.Top + 16, stackY));

            this.FormClosed += (s, e) =>
            {
                _autoCloseTimer?.Stop();
                lock (_openToasts)
                {
                    _openToasts.Remove(this);
                }
            };

            // 실제 도달(TargetHit/BuyHit/StopHit) 30초, 임박·단순 변경 알림 15초 자동 닫힘 + 하단 4px 게이지 갱신
            bool isDirectHit = alertType == ToastAlertType.TargetHit ||
                               alertType == ToastAlertType.BuyHit ||
                               alertType == ToastAlertType.StopHit;
            _autoCloseDurationMs = isDirectHit ? HitAutoCloseDurationMs : InfoAutoCloseDurationMs;
            _createdUtc = DateTime.UtcNow;
            _autoCloseTimer = new Timer { Interval = 100 };
            _autoCloseTimer.Tick += (s, e) =>
            {
                double elapsedMs = (DateTime.UtcNow - _createdUtc).TotalMilliseconds;
                _remainingRatio = Math.Max(0.0, Math.Min(1.0, 1.0 - (elapsedMs / _autoCloseDurationMs)));
                if (elapsedMs >= _autoCloseDurationMs)
                {
                    _autoCloseTimer.Stop();
                    if (!this.IsDisposed)
                    {
                        this.Close();
                    }
                    return;
                }
                if (!this.IsDisposed)
                {
                    this.Invalidate(new Rectangle(4, this.Height - 5, this.Width - 5, 4));
                }
            };
            _autoCloseTimer.Start();
        }

        private void HandleClick()
        {
            try
            {
                this.Close();
                _onClickAction?.Invoke();
            }
            catch { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            Pen borderPen;
            SolidBrush accentBrush;

            switch (_alertType)
            {
                case ToastAlertType.TargetHit:
                    borderPen = PenTarget;
                    accentBrush = BrushTarget;
                    break;
                case ToastAlertType.BuyHit:
                    borderPen = PenBuy;
                    accentBrush = BrushBuy;
                    break;
                case ToastAlertType.StopHit:
                    borderPen = PenStop;
                    accentBrush = BrushStop;
                    break;
                case ToastAlertType.TargetNear:
                case ToastAlertType.StopNear:
                case ToastAlertType.BuyNear:
                    borderPen = PenNear;
                    accentBrush = BrushNear;
                    break;
                case ToastAlertType.TargetChanged:
                case ToastAlertType.StopChanged:
                default:
                    borderPen = PenChanged;
                    accentBrush = BrushChanged;
                    break;
            }

            e.Graphics.DrawRectangle(borderPen, 0, 0, this.Width - 1, this.Height - 1);
            e.Graphics.FillRectangle(accentBrush, 0, 0, 4, this.Height);

            // 하단 자동 닫힘 잔여 시간 게이지 바 (4px)
            int gaugeX = 4;
            int gaugeY = this.Height - 5;
            int gaugeMaxW = this.Width - 5;
            e.Graphics.FillRectangle(BrushGaugeTrack, gaugeX, gaugeY, gaugeMaxW, 4);
            int fillW = (int)Math.Round(gaugeMaxW * _remainingRatio);
            if (fillW > 0)
            {
                e.Graphics.FillRectangle(accentBrush, gaugeX, gaugeY, fillW, 4);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _autoCloseTimer?.Stop();
                _autoCloseTimer?.Dispose();
                lock (_openToasts)
                {
                    _openToasts.Remove(this);
                }
            }
            base.Dispose(disposing);
        }

        /// <summary>
        /// 안전한 토스트 알림 팝업 호출 헬퍼 (확인 전까지 영구 유지 & 알림 기록 자동 누적)
        /// </summary>
        public static void ShowAlert(
            string stockName,
            string stockCode,
            decimal currentPrice,
            decimal triggerPrice,
            decimal changeRate,
            ToastAlertType alertType,
            Action onClickAction = null,
            string message = null,
            string subText = null)
        {
            try
            {
                var toast = new StockToastNotification(stockName, stockCode, currentPrice, triggerPrice, changeRate, alertType, onClickAction, message, subText);
                toast.Show();

                string defaultMsg;
                switch (alertType)
                {
                    case ToastAlertType.BuyHit:
                        defaultMsg = $"[{stockName} {MarketFormatHelper.Fmt(triggerPrice)} 매수가 도달]";
                        break;
                    case ToastAlertType.TargetHit:
                        defaultMsg = $"[{stockName} {MarketFormatHelper.Fmt(triggerPrice)} 매도가 도달]";
                        break;
                    case ToastAlertType.StopHit:
                        defaultMsg = $"[{stockName} {MarketFormatHelper.Fmt(triggerPrice)} 손절가 도달]";
                        break;
                    case ToastAlertType.TargetNear:
                        defaultMsg = $"[{stockName} 익절가 {MarketFormatHelper.Fmt(triggerPrice)} 도달임박(1.5%내)]";
                        break;
                    case ToastAlertType.StopNear:
                        defaultMsg = $"[{stockName} 손절가 {MarketFormatHelper.Fmt(triggerPrice)} 접근경고(1.5%내)]";
                        break;
                    case ToastAlertType.BuyNear:
                        defaultMsg = $"[{stockName} AI 매수가 {MarketFormatHelper.Fmt(triggerPrice)} 도달임박(1.5%내)]";
                        break;
                    case ToastAlertType.TargetChanged:
                        defaultMsg = $"[{stockName} AI 권고 익절가 {MarketFormatHelper.Fmt(triggerPrice)}으로 변동]";
                        break;
                    case ToastAlertType.StopChanged:
                        defaultMsg = $"[{stockName} AI 권고 손절가 {MarketFormatHelper.Fmt(triggerPrice)}으로 변동]";
                        break;
                    case ToastAlertType.WatchlistReconciled:
                        defaultMsg = "시세감지 관심종목 자동 정리 완료";
                        break;
                    case ToastAlertType.ReservedBuyCancel:
                        defaultMsg = $"[{stockName}] 매수추천 탈락 — HTS 예약매수 취소 검토";
                        break;
                    default:
                        defaultMsg = $"[{stockName} 가격 알림]";
                        break;
                }

                // 히스토리 이벤트 브로드캐스트
                AlertLogged?.Invoke(new StockAlertLogItem
                {
                    AlertTime = DateTime.Now,
                    StockCode = stockCode,
                    StockName = stockName,
                    AlertType = alertType,
                    CurrentPrice = currentPrice,
                    TriggerPrice = triggerPrice,
                    ChangeRate = changeRate,
                    Message = message ?? defaultMsg,
                    SubText = subText ?? string.Empty,
                    IsRead = false
                });
            }
            catch { }
        }
    }
}
