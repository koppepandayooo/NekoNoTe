using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using MediaColor = System.Windows.Media.Color;

namespace NekoNoTe.Overlay;

/// <summary>
/// オーバーレイの部品 1 つを出す窓。見た目は通知(NotificationWindow)と同じカード:
/// 角丸・暗いグラデーション・細い枠・影、左上に種類の色をうっすら敷く。
/// いつも手前に出て、クリックは下のゲームにそのまま通す。フォーカスも取らない。
/// </summary>
public sealed class OverlayWidgetWindow : Window
{
    private readonly ScaleTransform _scale = new(1, 1);
    // 出る時・消える時のアニメーション(中身の濃さと、少しすべる動き)
    private readonly Grid _root;
    private readonly TranslateTransform _slide = new();
    private double _slideFrom = 12;   // 下の方に置いた部品は下から、上の方は上からすべって出る
    private static readonly Duration FadeInTime = TimeSpan.FromMilliseconds(260);
    private static readonly Duration FadeOutTime = TimeSpan.FromMilliseconds(220);

    /// <summary>消えるアニメーションの途中(終わると隠れる)</summary>
    public bool IsHiding { get; private set; }
    private readonly Border _card;
    private readonly TextBlock _editHint;
    private readonly MediaColor _accent;
    private System.Windows.Forms.Screen? _screen;
    private bool _editing;

    /// <summary>位置を編集している時に、ドラッグで動かし終わった(新しい横・縦の位置 0〜1)</summary>
    public event Action<double, double>? Moved;


    /// <param name="width">カードの幅。double.NaN なら中身に合わせる(minWidth〜maxWidth)</param>
    public OverlayWidgetWindow(string label, Wpf.Ui.Controls.SymbolRegular icon, MediaColor accent, UIElement content, double width,
        double minWidth = 0, double maxWidth = double.PositiveInfinity)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -4000;
        Top = -4000;
        FontFamily = new System.Windows.Media.FontFamily("Yu Gothic UI");
        Foreground = System.Windows.Media.Brushes.White;

        var accentBrush = new SolidColorBrush(accent);
        var header = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 7) };
        header.Children.Add(new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 8, 0),
            Background = new SolidColorBrush(MediaColor.FromArgb(0x2E, accent.R, accent.G, accent.B)),
            Child = new Wpf.Ui.Controls.SymbolIcon { Symbol = icon, FontSize = 13, Foreground = accentBrush },
        });
        header.Children.Add(new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = accentBrush, VerticalAlignment = VerticalAlignment.Center });

        _editHint = new TextBlock
        {
            Text = "つかんで動かせます", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = accentBrush,
            Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed,
        };
        _accent = accent;

        var body = new StackPanel();
        body.Children.Add(header);
        body.Children.Add(content);
        body.Children.Add(_editHint);

        _card = new Border
        {
            Width = width,
            MinWidth = minWidth,
            MaxWidth = maxWidth,
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(MediaColor.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)),
            Background = new LinearGradientBrush(MediaColor.FromArgb(0xF2, 0x26, 0x26, 0x30), MediaColor.FromArgb(0xF2, 0x1C, 0x1C, 0x22), new System.Windows.Point(0, 0), new System.Windows.Point(1, 1)),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.55, Color = Colors.Black },
            Child = new Grid
            {
                Children =
                {
                    // 種類の色をうっすら左上に敷く
                    new Border
                    {
                        CornerRadius = new CornerRadius(14), IsHitTestVisible = false,
                        Background = new RadialGradientBrush(MediaColor.FromArgb(0x30, accent.R, accent.G, accent.B), MediaColor.FromArgb(0x00, accent.R, accent.G, accent.B))
                        { Center = new System.Windows.Point(0, 0), GradientOrigin = new System.Windows.Point(0, 0), RadiusX = 0.9, RadiusY = 1.4 },
                    },
                    new Border { Padding = new Thickness(13, 10, 14, 12), Child = body },
                },
            },
        };

        // 影が切れないよう外側に余白を取る(通知と同じ 14px)
        _root = new Grid { Margin = new Thickness(14), LayoutTransform = _scale, RenderTransform = _slide, Children = { _card } };
        Content = _root;
    }

    /// <summary>ふわっと出す(隠れていた時・消える途中だった時)</summary>
    private void FadeIn()
    {
        var wasHiding = IsHiding;
        IsHiding = false;
        if (!wasHiding)
        {
            _root.Opacity = 0;
            _slide.Y = _slideFrom;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _root.BeginAnimation(OpacityProperty, new DoubleAnimation(1, FadeInTime) { EasingFunction = ease });
        _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, FadeInTime) { EasingFunction = ease });
    }

    /// <summary>ふわっと消してから隠す</summary>
    public void FadeOutAndHide()
    {
        if (!IsVisible || IsHiding) return;
        IsHiding = true;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(0, FadeOutTime) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (!IsHiding) return;   // 消える途中でまた出すことになった
            IsHiding = false;
            Hide();
        };
        _root.BeginAnimation(OpacityProperty, fade);
        _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(_slideFrom * 0.6, FadeOutTime) { EasingFunction = ease });
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        NativeMethods.SetClickThrough(new WindowInteropHelper(this).Handle, through: !_editing);
    }

    /// <summary>
    /// 位置の編集を始める・終える。編集中は枠を目立たせて、マウスでつかんで動かせるようにする。
    /// 終えると、またクリックが下のゲームへ通り抜けるようになる。
    /// </summary>
    public void SetEditMode(bool editing)
    {
        _editing = editing;
        _editHint.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        _card.BorderThickness = new Thickness(editing ? 2 : 1);
        _card.BorderBrush = new SolidColorBrush(editing ? _accent : MediaColor.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
        Cursor = editing ? System.Windows.Input.Cursors.SizeAll : null;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero) NativeMethods.SetClickThrough(handle, through: !editing);
    }

    protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!_editing) return;
        try { DragMove(); }   // ボタンを離すまで戻らない
        catch (InvalidOperationException) { return; }
        if (_screen is null) return;

        // 離した場所を、画面の中の位置(0〜1)に直す。画面の外に出ていたら中に戻す
        var area = WorkArea(_screen);
        var horizontal = EncodePosition(Left, ActualWidth, area.Left, area.Width);
        var vertical = EncodePosition(Top, ActualHeight, area.Top, area.Height);
        MoveTo(_screen, horizontal, vertical);
        Moved?.Invoke(horizontal, vertical);
    }

    /// <summary>
    /// 置いた場所を、画面の中の位置(0〜1)にする。近い方の画面の端を基準にして覚える:
    /// 左(上)の端に近ければ部品の左(上)の端、右(下)なら右(下)の端、どちらからも離れていれば真ん中の位置。
    /// こうしておくと、部品の大きさが変わっても(中身が増える・編集中だけの文字が消える)、
    /// 基準にした端は動かない。前は «動かせる範囲の何割» で覚えていたので、大きさが変わると場所がずれていた
    /// </summary>
    public static double EncodePosition(double start, double size, double areaStart, double areaSize)
    {
        if (areaSize <= 0) return 0;
        var near = start - areaStart;
        var far = areaStart + areaSize - (start + size);
        double edge;
        if (near <= far && near < areaSize / 3) edge = start;
        else if (far < near && far < areaSize / 3) edge = start + size;
        else edge = start + size / 2;
        return Math.Clamp((edge - areaStart) / areaSize, 0, 1);
    }

    /// <summary>
    /// 画面の中の位置(0〜1)から、部品の左(上)の端を出す。1/3 より小さければ左(上)の端、
    /// 2/3 より大きければ右(下)の端、その間なら真ん中が、その位置に来る。画面からはみ出さないようにする
    /// </summary>
    public static double DecodePosition(double fraction, double size, double areaStart, double areaSize)
    {
        fraction = Math.Clamp(fraction, 0, 1);
        var p = areaStart + areaSize * fraction;
        var start = fraction < 1 / 3.0 ? p : fraction > 2 / 3.0 ? p - size : p - size / 2;
        // 画面より大きい時は、基準にした端の側を見せる
        if (size > areaSize) return fraction > 2 / 3.0 ? areaStart + areaSize - size : fraction < 1 / 3.0 ? areaStart : areaStart + (areaSize - size) / 2;
        return Math.Clamp(start, areaStart, areaStart + areaSize - size);
    }

    /// <summary>画面の作業領域(タスクバーを除いた所)を、この窓の座標(DIP)で</summary>
    public Rect WorkArea(System.Windows.Forms.Screen screen)
    {
        var source = PresentationSource.FromVisual(this);
        var dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        var dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1;
        return new Rect(screen.WorkingArea.Left / dpiX, screen.WorkingArea.Top / dpiY, screen.WorkingArea.Width / dpiX, screen.WorkingArea.Height / dpiY);
    }

    /// <summary>濃さと大きさを変える</summary>
    public void SetAppearance(double opacity, double scale)
    {
        Opacity = Math.Clamp(opacity, 0.2, 1);
        _scale.ScaleX = _scale.ScaleY = Math.Clamp(scale, 0.5, 2);
    }

    /// <summary>画面の中の位置(0〜1)に合わせて動かす。作業領域(タスクバーを除いた所)の中に収める</summary>
    public void MoveTo(System.Windows.Forms.Screen screen, double horizontal, double vertical)
    {
        _slideFrom = vertical < 0.5 ? -12 : 12;
        if (!IsVisible) { Show(); FadeIn(); }
        else if (IsHiding) FadeIn();
        UpdateLayout();
        _screen = screen;
        var area = WorkArea(screen);
        Left = DecodePosition(horizontal, ActualWidth, area.Left, area.Width);
        Top = DecodePosition(vertical, ActualHeight, area.Top, area.Height);
    }
}
