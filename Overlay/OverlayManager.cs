using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using NekoNoTe.Models;
using NekoNoTe.Services;
using NekoNoTe.Settings;
using MediaColor = System.Windows.Media.Color;
using ShapePath = System.Windows.Shapes.Path;
using Symbol = Wpf.Ui.Controls.SymbolRegular;

namespace NekoNoTe.Overlay;

/// <summary>
/// オーバーレイの部品を出したり消したりして、中身を更新する。
/// 部品: パフォーマンス・時計 と、地震の 5 つ(緊急地震速報のライブ表示・直近の地震・震度分布の地図・津波の帯・受信状態)。
/// 設定は AppSettings.Overlay。出すモニターは通知と同じ。UI スレッドで使うこと。
/// </summary>
public sealed partial class OverlayManager
{
    // 最初に使う時に作る。クラスが読み込まれた時に作ると、下にある色などの決まりがまだ入っていない
    // (部品の見出しの色が透明になってしまう)
    private static OverlayManager? _instance;
    public static OverlayManager Instance => _instance ??= new OverlayManager();

    public static readonly (string Key, string Label)[] PerformanceItemChoices =
    {
        ("Cpu", "CPU"), ("Gpu", "GPU"), ("Vram", "VRAM"), ("Memory", "メモリ"), ("Disk", "ディスク"), ("Network", "ネットワーク"),
    };

    private static readonly MediaColor PerfAccent = MediaColor.FromRgb(0x60, 0xCD, 0xFF);
    private static readonly MediaColor ClockAccent = MediaColor.FromRgb(0xB9, 0xA4, 0xFF);
    private static readonly MediaColor PlayAccent = MediaColor.FromRgb(0x4C, 0xD9, 0x64);
    private static readonly MediaColor QuakeAccent = MediaColor.FromRgb(0xFF, 0x7A, 0x6B);
    private static readonly MediaColor TsunamiAccent = MediaColor.FromRgb(0x5C, 0x9D, 0xFF);
    private static readonly System.Windows.Media.Brush Dim = Frozen(MediaColor.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));
    private static readonly System.Windows.Media.Brush Track = Frozen(MediaColor.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
    private static readonly System.Windows.Media.FontFamily NumberFont = new("Segoe UI Variable Display, Segoe UI");

    private static SolidColorBrush Frozen(MediaColor c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>
    /// 色が同じなら何もしない。毎回新しいブラシを入れると、見た目が同じでも窓がまるごと描き直される
    /// (オーバーレイは透明な窓+影なので、描き直しが重い)
    /// </summary>
    private static void SetBackground(Border border, MediaColor color)
    {
        if (border.Background is SolidColorBrush current && current.Color == color) return;
        border.Background = Frozen(color);
    }

    /// <summary>部品 1 つ分の決まりごと</summary>
    private sealed class Widget
    {
        public required string Key { get; init; }
        public required string Label { get; init; }
        public required Symbol Icon { get; init; }
        public required MediaColor Accent { get; init; }
        public required double Width { get; init; }
        /// <summary>幅を中身に合わせる時の最小・最大(Width が NaN の時)</summary>
        public double MinWidth { get; init; }
        public double MaxWidth { get; init; } = double.PositiveInfinity;

        public required Func<OverlayConfig, OverlayWidgetConfig> Config { get; init; }
        public required Func<UIElement> Build { get; init; }
        /// <summary>オンの時に、今出すべきか(いつも出す部品は true)</summary>
        public required Func<bool> ShouldShow { get; init; }
        /// <summary>地震の部品(«使う機能» で地震をオフにしたら、作らない・出さない)</summary>
        public bool Quake { get; init; }
        public OverlayWidgetWindow? Window;
        /// <summary>最後に置いた時の位置・大きさ・画面(同じなら置き直さない)</summary>
        public (double H, double V, double Scale, string Screen) Placed;
        public double PlacedHeight;

    }

    private readonly List<Widget> _widgets;
    private AppSettings? _config;
    private Func<System.Windows.Forms.Screen>? _screen;
    private PerformanceMetricsSnapshot? _lastSnapshot;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private string _perfItemsBuilt = "";
    private readonly Dictionary<string, (TextBlock Value, Border? Bar)> _perfRows = new();
    private TextBlock? _clockTime, _clockSeconds, _clockDate;

    /// <summary>オーバーレイタブを開いている間は、プレイしていなくても «プレイ時間» を見本として出す</summary>
    public bool Preview { get; set; }

    /// <summary>位置を編集中か(編集中は、オンの部品を全部出して、マウスでつかんで動かせる)</summary>
    public bool Editing { get; private set; }

    /// <summary>どれか 1 つでも出す設定になっているか(サイドバーの印用)</summary>
    /// <summary>パフォーマンスの部品を出す設定か(出さないなら、画面を見ていない間は使用率を測らなくてよい)</summary>
    public bool PerformanceEnabled => _config?.GetOverlay() is { } o && o.Performance.Enabled;
    public bool AnyEnabled =>_config?.GetOverlay() is { } o && _widgets.Any(w => IsOn(w, o));

    private static bool QuakeFeatureOn => Features.IsOn(Features.Earthquake);

    /// <summary>その部品を出す設定か(地震の部品は、地震の機能がオンの時だけ)</summary>
    private static bool IsOn(Widget w, OverlayConfig o) => w.Config(o).Enabled && (!w.Quake || QuakeFeatureOn);

    public event Action? Changed;

    private OverlayManager()
    {
        _widgets = new List<Widget>
        {
            new() { Key = "perf", Label = "パフォーマンス", Icon = Symbol.Gauge24, Accent = PerfAccent, Width = 210, Config = o => o.Performance, Build = BuildPerformance, ShouldShow = () => true },
            new() { Key = "clock", Label = "時計", Icon = Symbol.Clock24, Accent = ClockAccent, Width = 170, Config = o => o.Clock, Build = BuildClock, ShouldShow = () => true },
            new() { Key = "latest", Quake = true, Label = "直近の地震", Icon = Symbol.Pulse24, Accent = QuakeAccent, Width = double.NaN, MinWidth = 250, MaxWidth = 460, Config = o => o.LatestQuake, Build = BuildLatest, ShouldShow = () => LatestQuake() is not null },
            new() { Key = "eew", Quake = true, Label = "緊急地震速報", Icon = Symbol.Alert24, Accent = QuakeAccent, Width = 300, Config = o => o.Eew, Build = BuildEew, ShouldShow = EewVisible },
            new() { Key = "tsunami", Quake = true, Label = "津波", Icon = Symbol.Water24, Accent = TsunamiAccent, Width = 300, Config = o => o.Tsunami, Build = BuildTsunami, ShouldShow = () => _tsunami is not null },
            new() { Key = "map", Quake = true, Label = "震度分布", Icon = Symbol.Map24, Accent = QuakeAccent, Width = 300, Config = o => o.QuakeMap, Build = BuildMap, ShouldShow = MapVisible },
            new() { Key = "status", Quake = true, Label = "地震情報の受信", Icon = Symbol.PlugDisconnected24, Accent = QuakeAccent, Width = 300, Config = o => o.QuakeStatus, Build = BuildStatus, ShouldShow = StatusVisible },
        };
        _tick.Tick += (_, _) => Refresh();
    }

    public OverlayConfig Settings => _config!.GetOverlay();

    public void Init(AppSettings config, Func<System.Windows.Forms.Screen> screen)
    {
        _config = config;
        _screen = screen;
    }

    public void Save()
    {
        try { _config?.Save(); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
    }

    /// <summary>位置の編集を始める・終える。終える時に設定を保存する</summary>
    public void SetEditing(bool editing)
    {
        Editing = editing;
        Apply();
        if (!editing) Save();
    }

    /// <summary>設定に合わせて、窓を作る・消す・動かす</summary>
    public void Apply()
    {
        if (_config is null || _screen is null) return;
        var o = Settings;

        var items = string.Join(",", o.PerformanceItems);
        foreach (var w in _widgets)
        {
            var enabled = IsOn(w, o);
            // パフォーマンスは、出す項目が変わったら作り直す
            if (!enabled || (w.Key == "perf" && items != _perfItemsBuilt)) Close(w);
            if (enabled && w.Window is null)
            {
                var widget = w;
                w.Window = new OverlayWidgetWindow(w.Label, w.Icon, w.Accent, w.Build(), w.Width, w.MinWidth, w.MaxWidth);
                w.Window.Moved += (h, v) => OnMoved(widget.Config(Settings), h, v);
                if (w.Key == "perf") _perfItemsBuilt = items;
            }
        }

        // 地震の機能をオフにした時は、届いていた速報・津波・地図も忘れる(あとでオンにした時に古いものを出さない)
        if (!QuakeFeatureOn) ForgetQuake();

        // 時間で変わる物(カウントダウン・消す時刻)があるので、何か出す設定の間だけ細かく見る
        if (AnyEnabled) _tick.Start(); else _tick.Stop();

        Refresh();
        foreach (var w in _widgets) w.Window?.SetEditMode(Editing);
        Changed?.Invoke();
    }

    /// <summary>位置・濃さ・大きさを反映する。今出すべきでない部品は隠す</summary>
    public void Place()
    {
        if (_config is null || _screen is null) return;
        var o = Settings;
        var screen = _screen();
        foreach (var w in _widgets)
        {
            if (w.Window is null) continue;
            if (Editing || Sampling || w.ShouldShow())
            {
                var cfg = w.Config(o);
                w.Window.SetAppearance(o.Opacity, o.Scale);
                // 動かすのは、隠れていた時と、位置・大きさ・画面が変わった時だけ。
                // (何度も置き直すと、編集中にマウスでつかんでいる部品が元の場所へ戻ってしまう)
                var placed = (cfg.Horizontal, cfg.Vertical, o.Scale, screen.DeviceName);
                // 中身が変わって高さが変わった時も置き直す(下の端に置いた部品が、画面からはみ出さないように)
                var heightChanged = !Editing && Math.Abs(w.Window.ActualHeight - w.PlacedHeight) > 0.5;
                if (!w.Window.IsVisible || w.Window.IsHiding || w.Placed != placed || heightChanged)
                {
                    w.Window.MoveTo(screen, cfg.Horizontal, cfg.Vertical);   // 隠れていたら出す
                    w.Placed = placed;
                    w.PlacedHeight = w.Window.ActualHeight;
                }
            }
            else if (w.Window.IsVisible)
            {
                w.Window.FadeOutAndHide();
            }
        }
    }

    public void CloseAll()
    {
        _tick.Stop();
        foreach (var w in _widgets) Close(w);
    }

    private static void Close(Widget w)
    {
        w.Window?.Close();
        w.Window = null;
        w.Placed = default;
    }

    private void OnMoved(OverlayWidgetConfig widget, double horizontal, double vertical)
    {
        widget.Horizontal = horizontal;
        widget.Vertical = vertical;
        // 窓はもうその場所にあるので、置き直さないように覚えておく
        if (_screen is not null && _widgets.FirstOrDefault(w => ReferenceEquals(w.Config(Settings), widget)) is { } moved)
            moved.Placed = (horizontal, vertical, Settings.Scale, _screen().DeviceName);
        Save();
        Changed?.Invoke();
    }

    /// <summary>MainWindow が 1 秒ごとに呼ぶ(測った値がまだない時は null)</summary>
    public void Update(PerformanceMetricsSnapshot? snapshot)
    {
        if (snapshot is not null) _lastSnapshot = snapshot;
        if (!_tick.IsEnabled) Refresh();
    }

    /// <summary>中身を今の状態に合わせて、出す・隠すを決める</summary>
    private void Refresh()
    {
        if (_config is null) return;
        // カウントダウンが動く時(速報・見本・位置の編集)だけ細かく回す。ほかは 1 秒ごとで足りる
        var interval = TimeSpan.FromMilliseconds(EewVisible() || Sampling || Editing ? 250 : 1000);
        if (_tick.Interval != interval) _tick.Interval = interval;
        UpdatePerformance();
        UpdateClock();
        UpdateQuakeWidgets();
        Place();
    }

    private Widget Get(string key) => _widgets.First(w => w.Key == key);

    // ---------- パフォーマンス・時計・プレイ時間 ----------

    private UIElement BuildPerformance()
    {
        var o = Settings;
        _perfRows.Clear();
        var panel = new StackPanel();
        foreach (var (key, label) in PerformanceItemChoices.Where(c => o.PerformanceItems.Contains(c.Key)))
        {
            var hasBar = key is "Cpu" or "Gpu" or "Memory" or "Disk";
            var row = new DockPanel { Margin = new Thickness(0, panel.Children.Count == 0 ? 0 : 6, 0, 0) };
            var value = new TextBlock { Text = "--", FontSize = 13.5, FontWeight = FontWeights.SemiBold, FontFamily = NumberFont };
            DockPanel.SetDock(value, Dock.Right);
            row.Children.Add(value);
            row.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(row);

            Border? bar = null;
            if (hasBar)
            {
                bar = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Frozen(PerfAccent), HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Width = 0 };
                panel.Children.Add(new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Track, Margin = new Thickness(0, 3, 0, 0), Child = bar });
            }
            _perfRows[key] = (value, bar);
        }
        if (panel.Children.Count == 0)
            panel.Children.Add(new TextBlock { Text = "出す項目が選ばれていません", FontSize = 12, Foreground = Dim });
        return panel;
    }

    private void UpdatePerformance()
    {
        if (Get("perf").Window is null || _lastSnapshot is not { } s) return;
        const double BarWidth = 183;   // カードの幅 210 から左右の余白を引いた長さ
        void Set(string key, string text, double? percent)
        {
            if (!_perfRows.TryGetValue(key, out var row)) return;
            row.Value.Text = text;
            if (row.Bar is not null) row.Bar.Width = BarWidth * Math.Clamp(percent ?? 0, 0, 100) / 100;
        }
        Set("Cpu", $"{s.CpuPercent:0}%", s.CpuPercent);
        Set("Gpu", s.GpuPercent is { } gpu ? $"{gpu:0}%" : "--", s.GpuPercent);
        Set("Vram", s.VramUsedBytes is { } vram ? $"{vram / 1024d / 1024 / 1024:0.0} GB" : "--", null);
        Set("Memory", $"{s.MemoryPercent:0}%", s.MemoryPercent);
        Set("Disk", s.DiskPercent is { } disk ? $"{disk:0}%" : "--", s.DiskPercent);
        Set("Network", s.NetworkReceiveMbps is { } down && s.NetworkSendMbps is { } up ? $"↓{Mbps(down)} ↑{Mbps(up)}" : "--", null);
    }

    private static string Mbps(double mbps) => mbps >= 10 ? $"{mbps:0}M" : mbps >= 1 ? $"{mbps:0.0}M" : $"{mbps * 1000:0}k";

    private UIElement BuildClock()
    {
        _clockTime = new TextBlock { FontSize = 30, FontWeight = FontWeights.SemiBold, FontFamily = NumberFont };
        _clockSeconds = new TextBlock { FontSize = 15, Foreground = Dim, Margin = new Thickness(4, 0, 0, 5), VerticalAlignment = VerticalAlignment.Bottom, FontFamily = NumberFont };
        _clockDate = new TextBlock { FontSize = 12, Foreground = Dim, Margin = new Thickness(1, -2, 0, 0) };
        return new StackPanel
        {
            Children =
            {
                new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Children = { _clockTime, _clockSeconds } },
                _clockDate,
            },
        };
    }

    private void UpdateClock()
    {
        if (Get("clock").Window is null || _clockTime is null) return;
        var o = Settings;
        var now = DateTime.Now;
        _clockTime.Text = now.ToString("HH:mm");
        _clockSeconds!.Text = o.ClockShowSeconds ? now.ToString("ss") : "";
        _clockDate!.Text = now.ToString("M月d日(ddd)");
        _clockDate.Visibility = o.ClockShowDate ? Visibility.Visible : Visibility.Collapsed;
    }

}
