using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NekoNoTe.Models;

namespace NekoNoTe.Overlay;

public partial class NotificationWindow : Window
{
    // ウィンドウ自体が影用に14pxの余白を持つので、見た目で画面端から約16px離れる値
    private const int EdgeMargin = 2;
    // ネイティブウィンドウでも十分な描画フレーム数を確保し、横方向へ滑らかに抜ける時間。
    private static readonly TimeSpan MoveAnimationDuration = TimeSpan.FromMilliseconds(250);

    private enum MoveEasing
    {
        Enter,
        Reflow,
        Exit,
    }

    private readonly DispatcherTimer _dismissTimer;
    private readonly TimeSpan _displayDuration;
    /// <summary>残り時間のバーが減りきるまでの長さ(カウントダウン中は到達まで延びる)</summary>
    private TimeSpan _remainingDuration;
    // 窓を動かす処理(画面の書き換えに合わせて毎フレーム呼ぶ)。
    // 前は 15ms のタイマーで動かしていたが、Windows のタイマーは 15.6ms 刻みなので、
    // 1 回おきに動かないフレームができてカクついていた
    private EventHandler? _moveFrame;
    private int _currentStackOffset;
    private System.Windows.Forms.Screen? _currentScreen;
    private NotificationCorner _currentCorner;
    private bool _isClosing;

    public int PhysicalHeight { get; private set; }

    /// <summary>表示中の通知の元になった AlertInfo.Id(到達時刻があとから分かった時に探すのに使う)</summary>
    public string AlertId { get; private set; }

    /// <summary>同じ出来事の続報で差し替えるための鍵(NotificationManager.GroupKey)</summary>
    public string GroupKey { get; init; } = "";

    /// <summary>大事な通知か(出しすぎた時に後回しで消す)</summary>
    public bool IsCritical { get; private set; }

    /// <summary>消える途中か(並びの数に入れない)</summary>
    public bool IsLeaving => _isClosing;

    public NotificationCorner Corner => _currentCorner;
    public string? ScreenName => _currentScreen?.DeviceName;

    /// <summary>消え始めた(まわりの通知を詰めるのに使う)</summary>
    public event Action? LeavingStarted;

    // 到達してからもしばらくは出したままにする
    private static readonly TimeSpan KeepAfterArrival = TimeSpan.FromSeconds(10);
    // 到達予想がこれより前なら(古い報など)カウントダウンは出さない
    private static readonly TimeSpan CountdownStale = TimeSpan.FromSeconds(30);
    // カウントダウンで出しておく長さの上限
    private static readonly TimeSpan MaxCountdownDisplay = TimeSpan.FromMinutes(3);
    private DispatcherTimer? _countdownTimer;
    private DateTimeOffset? _arrival;

    public NotificationWindow(AlertInfo alert, int durationSeconds)
    {
        InitializeComponent();
        AlertId = alert.Id;
        SetContent(alert);

        _displayDuration = TimeSpan.FromSeconds(Math.Max(2, durationSeconds));
        _remainingDuration = _displayDuration;
        _dismissTimer = new DispatcherTimer
        {
            Interval = _displayDuration,
        };
        _dismissTimer.Tick += (_, _) =>
        {
            _dismissTimer.Stop();
            SlideOutAndClose();
        };

        if (alert.Kind == AlertKind.EewWarning && !IsCancel(alert) && alert.Detail?.ArrivalTime is { } arrival)
        {
            StartCountdown(arrival);
        }
    }

    /// <summary>取り消しの報(元の報を取り消し済みにした物と、取消報そのもの)</summary>
    private static bool IsCancel(AlertInfo alert) => alert.IsCancelled || alert.CancelsAlertId is not null;

    private void SetContent(AlertInfo alert)
    {
        IsCritical = alert.IsCritical && !IsCancel(alert);
        TitleText.Text = alert.Title;
        BodyText.Text = alert.Body;
        BodyText.Visibility = string.IsNullOrWhiteSpace(alert.Body) ? Visibility.Collapsed : Visibility.Visible;
        TimeText.Text = alert.ReportedAt.ToLocalTime().ToString("HH:mm");
        ApplyKindStyle(alert);
    }

    /// <summary>
    /// 同じ出来事の続報で中身を差し替える(予報 → 警報、警報 → 取り消し、震度速報 → 震源・震度情報)。
    /// 出しておく時間は最初から数え直す。到達予想があればカウントダウンを続け、取り消しなら消す。
    /// </summary>
    public void UpdateAlert(AlertInfo alert)
    {
        if (_isClosing) return;
        AlertId = alert.Id;
        SetContent(alert);

        var arrival = IsCancel(alert) || alert.Kind != AlertKind.EewWarning ? null : alert.Detail?.ArrivalTime ?? _arrival;
        if (arrival is { } a && DateTimeOffset.Now - a <= CountdownStale)
        {
            StartCountdown(a);   // 時間の数え直しと、並べ直しもここでする
            return;
        }

        _countdownTimer?.Stop();
        _arrival = null;
        CountdownBorder.Visibility = Visibility.Collapsed;
        _dismissTimer.Stop();
        _dismissTimer.Interval = _displayDuration;
        _remainingDuration = _displayDuration;
        _dismissTimer.Start();
        StartRemainingTimeAnimation();
        Relayout();
    }

    /// <summary>早めに消す(出しすぎた時)</summary>
    public void Dismiss()
    {
        _dismissTimer.Stop();
        SlideOutAndClose();
    }

    /// <summary>中身が変わって高さが変わった時に、測り直して並べ直す</summary>
    private void Relayout()
    {
        UpdateLayout();
        var (_, physicalHeight) = MeasurePhysicalSize();
        PhysicalHeight = physicalHeight;
        HeightChanged?.Invoke();
        MoveToCurrentSlot();
    }

    /// <summary>
    /// 主要動の到達予想をカウントダウンで出す。到達まで(＋少し)は通知を消さない。
    /// 表示中に呼ばれた時(Wolfx の報のあとに P2P地震情報の到達時刻が届いた時)は、その場で足して出し直す。
    /// </summary>
    public void StartCountdown(DateTimeOffset arrival)
    {
        if (_isClosing || DateTimeOffset.Now - arrival > CountdownStale)
        {
            return;
        }

        var wasShown = IsVisible;
        _arrival = arrival;
        CountdownBorder.Visibility = Visibility.Visible;
        CountdownAreaText.Text = $"到達予想 {arrival.ToLocalTime():HH:mm:ss}";
        UpdateCountdown();

        _countdownTimer?.Stop();
        _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _countdownTimer.Tick += (_, _) => UpdateCountdown();
        _countdownTimer.Start();

        // 到達して少したつまで出しておく(普段の表示時間より短くはしない)
        var untilGone = arrival + KeepAfterArrival - DateTimeOffset.Now;
        var display = untilGone > _displayDuration ? untilGone : _displayDuration;
        if (display > MaxCountdownDisplay) display = MaxCountdownDisplay;
        _dismissTimer.Stop();
        _dismissTimer.Interval = display;
        _remainingDuration = display;

        if (wasShown)
        {
            _dismissTimer.Start();
            StartRemainingTimeAnimation();
            Relayout();
        }
    }

    /// <summary>高さが変わった(カウントダウンが足された)時。まわりの通知を並べ直すのに使う</summary>
    public event Action? HeightChanged;

    private void UpdateCountdown()
    {
        if (_arrival is not { } arrival) return;
        var remaining = (arrival - DateTimeOffset.Now).TotalSeconds;
        if (remaining > 0)
        {
            CountdownNumberText.Text = Math.Ceiling(remaining).ToString("0");
            CountdownCaptionText.Text = "秒後に強い揺れ(推定)";
        }
        else
        {
            CountdownNumberText.Text = "0";
            CountdownCaptionText.Text = "まもなく、または既に到達(推定)";
            _countdownTimer?.Stop();
        }
    }

    /// <summary>高さが変わった時、今の段の正しい位置へ動かす(下の角では上へ伸ばす)</summary>
    private void MoveToCurrentSlot()
    {
        if (_currentScreen is null || _isClosing) return;
        var (width, height) = MeasurePhysicalSize();
        var (toX, toY) = ComputePosition(_currentScreen, _currentCorner, width, height, _currentStackOffset);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (NativeMethods.TryGetWindowPosition(hwnd, out var x, out var y))
        {
            AnimateWindowFollow(x, y, toX, toY);
        }
    }

    /// <summary>種類ごとにアイコンと色を変える(アプリ本体のカードと同じ見た目)</summary>
    private void ApplyKindStyle(AlertInfo alert)
    {
        var (symbol, label, color) = alert.Kind switch
        {
            AlertKind.EewWarning => (Wpf.Ui.Controls.SymbolRegular.Alert24,
                alert.IsEewForecast ? "緊急地震速報(予報)" : "緊急地震速報(警報)",
System.Windows.Media.Color.FromRgb(0xFF, 0x5C, 0x5C)),
            AlertKind.Earthquake => (Wpf.Ui.Controls.SymbolRegular.Pulse24, "地震情報", System.Windows.Media.Color.FromRgb(0x60, 0xCD, 0xFF)),
            AlertKind.Tsunami => (Wpf.Ui.Controls.SymbolRegular.Water24, "津波情報", System.Windows.Media.Color.FromRgb(0x5C, 0x9D, 0xFF)),
            AlertKind.WarningAdvisory => (Wpf.Ui.Controls.SymbolRegular.Warning24, "気象警報・注意報", System.Windows.Media.Color.FromRgb(0xFF, 0xB0, 0x5C)),
            AlertKind.Schedule => (Wpf.Ui.Controls.SymbolRegular.CalendarLtr24, "予定", System.Windows.Media.Color.FromRgb(0x8A, 0xE0, 0x9A)),
            _ => (Wpf.Ui.Controls.SymbolRegular.Info24, "NekoNoTe", System.Windows.Media.Color.FromRgb(0x60, 0xCD, 0xFF)),
        };
        if (IsCancel(alert))
        {
            symbol = Wpf.Ui.Controls.SymbolRegular.DismissCircle24;
            label = alert.Kind == AlertKind.EewWarning ? "緊急地震速報(取り消し)" : label + "(取り消し)";
            color = System.Windows.Media.Color.FromRgb(0xB0, 0xB0, 0xB8);
        }
        else if (alert.IsCritical && alert.Kind != AlertKind.Schedule)
        {
            color = System.Windows.Media.Color.FromRgb(0xFF, 0x5C, 0x5C);
        }

        var brush = new SolidColorBrush(color);
        KindIcon.Symbol = symbol;
        KindIcon.Foreground = brush;
        KindText.Text = label;
        KindText.Foreground = brush;
        IconChip.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x2E, color.R, color.G, color.B));
        GlowStop.Color = System.Windows.Media.Color.FromArgb(0x38, color.R, color.G, color.B);
        RemainingTimeBar.Background = brush;
        Card.BorderBrush = new SolidColorBrush(IsCritical
            ? System.Windows.Media.Color.FromArgb(0x80, color.R, color.G, color.B)
            : System.Windows.Media.Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.MakeClickThrough(hwnd);
    }

    /// <summary>
    /// 指定モニターの指定コーナーを基準に表示する。画面端からわずかにスライドインしながら
    /// フェードインし、位置決めは物理ピクセルで行ってマルチモニターDPI差の影響を避ける。
    /// </summary>
    public void ShowOn(System.Windows.Forms.Screen screen, NotificationCorner corner, int stackOffsetPhysicalPixels)
    {
        // 先に出す画面の中へ置いてから測る(画面ごとに拡大率が違うと、別の画面で測った高さがずれて重なる)。
        // 置いている間は見えないようにしておく
        Opacity = 0;
        Show();
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST,
            screen.Bounds.Left + screen.Bounds.Width / 2, screen.Bounds.Top + screen.Bounds.Height / 2, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        UpdateLayout();

        var (physicalWidth, physicalHeight) = MeasurePhysicalSize();
        PhysicalHeight = physicalHeight;

        var (finalX, finalY) = ComputePosition(screen, corner, physicalWidth, physicalHeight, stackOffsetPhysicalPixels);
        _currentStackOffset = stackOffsetPhysicalPixels;
        _currentScreen = screen;
        _currentCorner = corner;

        var isRightAnchored = corner is NotificationCorner.TopRight or NotificationCorner.BottomRight;
        // 通知の一部が突然現れないよう、ウィンドウ全体を画面外から滑り込ませる。
        var startX = isRightAnchored ? screen.Bounds.Right + 8 : screen.Bounds.Left - physicalWidth - 8;

        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST,
            startX, finalY, 0, 0, NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        Opacity = 1;

        AnimateWindowMove(startX, finalY, finalX, finalY, MoveAnimationDuration, MoveEasing.Enter);

        StartRemainingTimeAnimation();
        _dismissTimer.Start();
    }

    private void StartRemainingTimeAnimation()
    {
        if (RemainingTimeBar.RenderTransform is not ScaleTransform scale)
        {
            return;
        }

        var pop = new System.Windows.Media.Animation.DoubleAnimation(0.6, 1, TimeSpan.FromMilliseconds(420))
        {
            BeginTime = TimeSpan.FromMilliseconds(120),
            EasingFunction = new System.Windows.Media.Animation.BackEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut, Amplitude = 0.6 },
        };
        IconScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        IconScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);

        var bar = new System.Windows.Media.Animation.DoubleAnimation(1, 0, _remainingDuration)
        {
            EasingFunction = null,
            FillBehavior = System.Windows.Media.Animation.FillBehavior.HoldEnd,
        };
        // 透明な窓+影は書き直しが重いので、ゆっくり減るだけのバーは 1 秒に 20 回で十分
        System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(bar, 20);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, bar);
    }

    /// <summary>他の通知が閉じて詰める際、フェードやタイマーは再始動せず現在位置から新しい位置へスライドさせる。</summary>
    public void Reposition(int stackOffsetPhysicalPixels)
    {
        if (_currentScreen is not { } screen) return;
        var corner = _currentCorner;
        // 退出アニメーションを並び替えで上書きすると、完了時のCloseまで失われて
        // タイマー停止済みの通知が画面に残るため、退出中は位置変更を受け付けない。
        if (_isClosing)
        {
            return;
        }

        if (stackOffsetPhysicalPixels == _currentStackOffset)
        {
            return;
        }

        var (physicalWidth, physicalHeight) = MeasurePhysicalSize();
        var (fromX, fromY) = ComputePosition(screen, corner, physicalWidth, physicalHeight, _currentStackOffset);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (NativeMethods.TryGetWindowPosition(hwnd, out var actualX, out var actualY))
        {
            fromX = actualX;
            fromY = actualY;
        }
        var (toX, toY) = ComputePosition(screen, corner, physicalWidth, physicalHeight, stackOffsetPhysicalPixels);
        _currentStackOffset = stackOffsetPhysicalPixels;

        AnimateWindowFollow(fromX, fromY, toX, toY);
    }

    /// <summary>
    /// KoppeSenseの currentY += (targetY - currentY) * 0.2 と同じ追従方式。
    /// 固定時間で始点から補間せず、現在位置から毎フレーム残り距離の20%を進むため、
    /// 通知が続けて消えて目標位置が変わっても、不自然に止まったり跳ねたりしない。
    /// </summary>
    private void AnimateWindowFollow(int fromX, int fromY, int toX, int toY)
    {
        StopMove();

        var hwnd = new WindowInteropHelper(this).Handle;
        var x = (double)fromX;
        var y = (double)fromY;
        var last = DateTime.UtcNow;
        StartMove(() =>
        {
            // 15ms ごとに残りの 20% 進む、を経った時間に合わせて計算する(フレームの間隔がずれても同じ速さ。止まっていた分は飛ばさない)
            var now = DateTime.UtcNow;
            var k = 1 - Math.Pow(0.8, Math.Clamp((now - last).TotalMilliseconds, 0, 34) / 15.0);
            last = now;
            x += (toX - x) * k;
            y += (toY - y) * k;

            var done = Math.Abs(toX - x) < 0.75 && Math.Abs(toY - y) < 0.75;
            if (done)
            {
                x = toX;
                y = toY;
            }

            NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST,
                (int)Math.Round(x), (int)Math.Round(y), 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            return done;
        });
    }

    /// <summary>毎フレーム step を呼ぶ。step が true を返したら終わり</summary>
    private void StartMove(Func<bool> step)
    {
        StopMove();
        _moveFrame = (_, _) =>
        {
            if (step()) StopMove();
        };
        System.Windows.Media.CompositionTarget.Rendering += _moveFrame;
    }

    private void StopMove()
    {
        if (_moveFrame is null) return;
        System.Windows.Media.CompositionTarget.Rendering -= _moveFrame;
        _moveFrame = null;
    }

    private void AnimateWindowMove(
        int fromX,
        int fromY,
        int toX,
        int toY,
        TimeSpan duration,
        MoveEasing easing,
        Action? completed = null)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        // 進み具合はフレームごとに足していく。1 フレームで進めるのは 34ms 分まで:
        // 出たばかりの窓は最初の描画に数百 ms かかることがあり、経った時間そのままで進めると
        // すべりを飛ばして一気に定位置へ跳んでしまう(カクつきに見えた)
        var elapsed = 0.0;
        DateTime? last = null;

        StartMove(() =>
        {
            var now = DateTime.UtcNow;
            if (last is { } prev) elapsed += Math.Min(34, (now - prev).TotalMilliseconds);
            last = now;
            var t = Math.Min(1.0, elapsed / duration.TotalMilliseconds);
            var eased = easing switch
            {
                // 入場はすばやく姿を見せて、所定位置へ柔らかく着地する。
                MoveEasing.Enter => 1 - Math.Pow(1 - t, 3),
                // KoppeSenseのcurrentY追従に近い、最初にしっかり動いて柔らかく止まる曲線。
                MoveEasing.Reflow => 1 - Math.Pow(1 - t, 3),
                // ネイティブウィンドウでは3次ease-inの最初の数フレームが1px未満になり、
                // 静止しているように見える。開始直後から動き、終端も滑らかなsmoothstepを使う。
                MoveEasing.Exit => t * t * (3 - 2 * t),
                _ => t,
            };
            var x = (int)Math.Round(fromX + (toX - fromX) * eased);
            var y = (int)Math.Round(fromY + (toY - fromY) * eased);

            NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, x, y, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);

            if (t >= 1.0)
            {
                // 終わりの処理(Close)の中から次の動きが始まることがあるので、先に止めてから呼ぶ
                StopMove();
                completed?.Invoke();
            }
            return false;
        });
    }

    private static (int x, int y) ComputePosition(
        System.Windows.Forms.Screen screen, NotificationCorner corner, int width, int height, int stackOffset)
    {
        var x = corner is NotificationCorner.TopRight or NotificationCorner.BottomRight
            ? screen.Bounds.Right - width - EdgeMargin
            : screen.Bounds.Left + EdgeMargin;

        // 上端基準のコーナーは下向きに積み上げ、下端基準のコーナーは上向きに積み上げる。
        var y = corner is NotificationCorner.TopRight or NotificationCorner.TopLeft
            ? screen.Bounds.Top + EdgeMargin + stackOffset
            : screen.Bounds.Bottom - height - EdgeMargin - stackOffset;

        return (x, y);
    }

    private (int width, int height) MeasurePhysicalSize()
    {
        var source = PresentationSource.FromVisual(this);
        var dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        var dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
        return ((int)Math.Ceiling(ActualWidth * dpiX), (int)Math.Ceiling(ActualHeight * dpiY));
    }

    private void SlideOutAndClose()
    {
        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        StopMove();
        LeavingStarted?.Invoke();
        if (_currentScreen is null)
        {
            Close();
            return;
        }

        var (width, height) = MeasurePhysicalSize();
        var (fromX, fromY) = ComputePosition(_currentScreen, _currentCorner, width, height, _currentStackOffset);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (NativeMethods.TryGetWindowPosition(hwnd, out var actualX, out var actualY))
        {
            fromX = actualX;
            fromY = actualY;
        }
        var exitsRight = _currentCorner is NotificationCorner.TopRight or NotificationCorner.BottomRight;
        var toX = exitsRight
            ? _currentScreen.Bounds.Right + 8
            : _currentScreen.Bounds.Left - width - 8;
        AnimateWindowMove(fromX, fromY, toX, fromY, MoveAnimationDuration, MoveEasing.Exit, Close);
    }

    protected override void OnClosed(EventArgs e)
    {
        _dismissTimer.Stop();
        StopMove();
        _countdownTimer?.Stop();
        base.OnClosed(e);
    }
}
