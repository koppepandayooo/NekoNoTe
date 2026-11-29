using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NekoNoTe.Settings;

namespace NekoNoTe.Overlay;

/// <summary>
/// オーバーレイタブ。部品ごとのオン・オフ、パフォーマンスに出す項目、全体の濃さと大きさを決める。
/// 位置は «位置を編集» を押して、画面に出ている部品をマウスでつかんで動かす。
/// </summary>
public partial class OverlayPanel : System.Windows.Controls.UserControl
{
    private static OverlayManager Manager => OverlayManager.Instance;

    /// <summary>地震のオーバーレイ(スイッチと説明を並べる)</summary>
    private static readonly (string Label, string Note, Func<OverlayConfig, OverlayWidgetConfig> Config)[] QuakeWidgets =
    {
        ("緊急地震速報のライブ表示", "速報が出ている間だけ出ます。震源・予想震度・自分の地域・カウントダウンを、続報のたびに更新します。予報は «地震を通知する最小震度» 以上の時だけ", o => o.Eew),
        ("直近の地震", "いちばん新しい地震を小さく出しておきます。新しい地震が入った直後の 5 分は «新しい» と出ます", o => o.LatestQuake),
        ("震度分布の地図", "地震情報が届いた時に、震度で色分けした日本地図を 30 秒出します", o => o.QuakeMap),
        ("津波の帯", "津波注意報・警報が出ている間、解除されるまで出し続けます", o => o.Tsunami),
        ("受信が切れた時の印", "地震情報を 15 秒以上受信できていない時だけ出ます", o => o.QuakeStatus),
    };
    private bool _quakeOn = true;
    private readonly List<(Wpf.Ui.Controls.ToggleSwitch Toggle, System.Windows.Controls.TextBlock Position, Border Chip, Func<OverlayConfig, OverlayWidgetConfig> Config)> _quakeRows = new();

    private bool _loading = true;
    private string _notificationCorner = "TopRight";
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    public OverlayPanel()
    {
        InitializeComponent();
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); Manager.Save(); };
        // 部品をつかんで動かした時に、見取り図と位置の文字を合わせる
        Manager.Changed += () => { if (IsVisible && !_loading) { UpdatePreview(); UpdatePositionTexts(); } };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) Load();
            else if (Manager.Editing) SetEditing(false);   // ほかのタブへ移ったら、編集は終わりにする
            // 開いている間は、プレイしていなくても «プレイ時間» の見本を出す
            Manager.Preview = IsVisible;
            if (!_loading) Manager.Apply();
        };
    }

    private void Load()
    {
        _loading = true;
        var o = Manager.Settings;
        OpacitySlider.Value = Math.Clamp(o.Opacity * 100, 40, 100);
        ScaleSlider.Value = Math.Clamp(o.Scale * 100, 80, 150);
        PerfToggle.IsChecked = o.Performance.Enabled;
        ClockToggle.IsChecked = o.Clock.Enabled;
        ClockSecondsCheck.IsChecked = o.ClockShowSeconds;
        ClockDateCheck.IsChecked = o.ClockShowDate;

        PerfItems.Children.Clear();
        foreach (var (key, label) in OverlayManager.PerformanceItemChoices)
        {
            var check = new System.Windows.Controls.CheckBox { Content = label, Tag = key, IsChecked = o.PerformanceItems.Contains(key), Margin = new Thickness(0, 0, 14, 4), MinWidth = 0 };
            check.Click += Widget_Changed;
            PerfItems.Children.Add(check);
        }
        BuildQuakeRows(o);
        _loading = false;
        UpdateTexts();
        UpdatePositionTexts();
        UpdatePreview();
        UpdateEditButton();
    }

    private void BuildQuakeRows(OverlayConfig o)
    {
        // 見取り図の印は 1 回だけ作る
        foreach (var row in _quakeRows) PreviewCanvas.Children.Remove(row.Chip);
        _quakeRows.Clear();
        QuakeList.Children.Clear();
        var accent = System.Windows.Media.Color.FromRgb(0xFF, 0x7A, 0x6B);
        foreach (var (label, note, config) in QuakeWidgets)
        {
            var toggle = new Wpf.Ui.Controls.ToggleSwitch { IsChecked = config(o).Enabled, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 2, 0, 0) };
            toggle.Click += Widget_Changed;
            var position = new System.Windows.Controls.TextBlock { Style = (Style)FindResource("NoteTextStyle"), FontSize = 11, Opacity = 0.8 };
            var text = new StackPanel
            {
                Children =
                {
                    new System.Windows.Controls.TextBlock { Text = label, FontSize = 13.5, FontWeight = FontWeights.SemiBold },
                    new System.Windows.Controls.TextBlock { Text = note, Style = (Style)FindResource("NoteTextStyle"), Margin = new Thickness(0, 2, 0, 2) },
                    position,
                },
            };
            var dock = new DockPanel();
            DockPanel.SetDock(toggle, Dock.Right);
            dock.Children.Add(toggle);
            dock.Children.Add(text);
            QuakeList.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 12, 10), Margin = new Thickness(0, 0, 8, 8),
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF)), Child = dock,
            });

            var chip = new Border
            {
                Width = 124, Height = 44, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1.5),
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0xE6, 0x26, 0x26, 0x2F)),
                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x99, accent.R, accent.G, accent.B)),
                Child = new System.Windows.Controls.TextBlock
                {
                    Text = label.Replace("のライブ表示", "").Replace("が切れた時の印", "の印"), FontSize = 13, Foreground = new System.Windows.Media.SolidColorBrush(accent),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            PreviewCanvas.Children.Add(chip);
            _quakeRows.Add((toggle, position, chip, config));
        }
        if (!_quakeOn) foreach (var row in _quakeRows) row.Chip.Visibility = Visibility.Collapsed;
    }

    private void Sample_Click(object sender, RoutedEventArgs e)
    {
        var o = Manager.Settings;
        if (!_quakeRows.Any(r => r.Config(o).Enabled))
        {
            EditHintText.Text = "見本を出すには、先に «地震» のスイッチをどれかオンにしてください。";
            return;
        }
        Manager.RunSample();
    }

    /// <summary>通知の設定のカード(SettingsPanel が持っている)を、このタブのいちばん下に置く(NekoApp と同じ)</summary>
    public void HostNotificationSettings(params UIElement[] cards)
    {
        NotificationHost.Children.Clear();
        foreach (var card in cards) NotificationHost.Children.Add(card);
    }

    /// <summary>出すモニターの名前を見出しの横に出す(MainWindow が教える)</summary>
    public void SetMonitorText(string text) => MonitorText.Text = text;

    /// <summary>通知を出す角(TopRight / TopLeft / BottomRight / BottomLeft)。見取り図の印の位置に使う</summary>
    public void SetNotificationCorner(string corner)
    {
        _notificationCorner = corner;
        UpdatePreview();
    }

    private void UpdateTexts()
    {
        OpacityText.Text = $"{OpacitySlider.Value:0}%";
        ScaleText.Text = $"{ScaleSlider.Value:0}%";
    }

    private static string Describe(OverlayWidgetConfig w)
    {
        static string Side(double v, string low, string mid, string high) => v < 1 / 3.0 ? low : v > 2 / 3.0 ? high : mid;
        var horizontal = Side(w.Horizontal, "左", "中央", "右");
        var vertical = Side(w.Vertical, "上", "中ほど", "下");
        return $"今の位置: {vertical}の{horizontal}(横 {w.Horizontal * 100:0}% · 縦 {w.Vertical * 100:0}%)";
    }

    private void UpdatePositionTexts()
    {
        var o = Manager.Settings;
        PerfPositionText.Text = Describe(o.Performance);
        ClockPositionText.Text = Describe(o.Clock);
        foreach (var row in _quakeRows) row.Position.Text = Describe(row.Config(o));
    }

    /// <summary>
    /// «使う機能» に合わせる。地震の機能がオフなら、地震のカード・通知の設定・見取り図の地震と通知の印を隠す
    /// (通知は地震のものしかないので、通知の設定も一緒に隠す)
    /// </summary>
    public void ApplyFeatures(bool quake)
    {
        _quakeOn = quake;
        var v = quake ? Visibility.Visible : Visibility.Collapsed;
        QuakeCard.Visibility = NotificationHost.Visibility = PreviewNotify.Visibility = v;
        foreach (var row in _quakeRows) row.Chip.Visibility = v;
        QuakeOffText.Visibility = quake ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>見取り図の中の印を、今の位置に合わせて動かす(オフの部品は薄くする)</summary>
    private void UpdatePreview()
    {
        if (PreviewCanvas == null) return;
        void Put(FrameworkElement chip, double h, double v, double opacity)
        {
            Canvas.SetLeft(chip, (PreviewCanvas.Width - chip.Width - 16) * h + 8);
            Canvas.SetTop(chip, (PreviewCanvas.Height - chip.Height - 16) * v + 8);
            chip.Opacity = opacity;
        }
        var o = Manager.Settings;
        Put(PreviewNotify, _notificationCorner.EndsWith("Right", StringComparison.Ordinal) ? 1 : 0, _notificationCorner.StartsWith("Bottom", StringComparison.Ordinal) ? 1 : 0, 0.75);
        Put(PreviewPerf, o.Performance.Horizontal, o.Performance.Vertical, o.Performance.Enabled ? 1 : 0.22);
        Put(PreviewClock, o.Clock.Horizontal, o.Clock.Vertical, o.Clock.Enabled ? 1 : 0.22);
        foreach (var row in _quakeRows)
        {
            var cfg = row.Config(o);
            row.Chip.Visibility = cfg.Enabled ? Visibility.Visible : Visibility.Collapsed;   // 地震の印は多いので、オンの物だけ出す
            Put(row.Chip, cfg.Horizontal, cfg.Vertical, 1);
        }
    }

    private void ReadIntoSettings()
    {
        var o = Manager.Settings;
        o.Opacity = OpacitySlider.Value / 100;
        o.Scale = ScaleSlider.Value / 100;
        o.Performance.Enabled = PerfToggle.IsChecked == true;
        o.PerformanceItems = PerfItems.Children.OfType<System.Windows.Controls.CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
        o.Clock.Enabled = ClockToggle.IsChecked == true;
        o.ClockShowSeconds = ClockSecondsCheck.IsChecked == true;
        o.ClockShowDate = ClockDateCheck.IsChecked == true;
        foreach (var row in _quakeRows) row.Config(o).Enabled = row.Toggle.IsChecked == true;
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>オン・オフや出す項目が変わった(窓を作り直すことがある)</summary>
    private void Widget_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        ReadIntoSettings();
        Manager.Apply();
        UpdatePreview();
        UpdateEditButton();
        ScheduleSave();
    }

    private void Appearance_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityText == null || ScaleText == null) return;
        UpdateTexts();
        if (_loading) return;
        ReadIntoSettings();
        Manager.Place();
        ScheduleSave();
    }

    // ---------- 位置を編集 ----------

    private void Edit_Click(object sender, RoutedEventArgs e) => SetEditing(!Manager.Editing);

    private void SetEditing(bool editing)
    {
        Manager.SetEditing(editing);
        UpdateEditButton();
    }

    private void UpdateEditButton()
    {
        var o = Manager.Settings;
        var any = Manager.AnyEnabled;
        EditButton.IsEnabled = any || Manager.Editing;
        EditText.Text = Manager.Editing ? "完了" : "位置を編集";
        EditIcon.Symbol = Manager.Editing ? Wpf.Ui.Controls.SymbolRegular.Checkmark24 : Wpf.Ui.Controls.SymbolRegular.ArrowMove24;
        EditHintText.Text = Manager.Editing
            ? "編集中です。画面に出ている部品(色の付いた枠)をマウスでつかんで、好きな場所へ動かしてください。終わったら «完了» を押します。"
            : any
                ? "«位置を編集» を押すと、画面に出ている部品をマウスでつかんで動かせます。終わったら «完了» を押してください。"
                : "下のスイッチで部品をオンにすると、位置を編集できます。";
    }
}
