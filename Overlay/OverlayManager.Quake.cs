using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NekoNoTe.Models;
using NekoNoTe.Services;
using NekoNoTe.Settings;
using MediaColor = System.Windows.Media.Color;
using ShapePath = System.Windows.Shapes.Path;

namespace NekoNoTe.Overlay;

/// <summary>地震のオーバーレイ(緊急地震速報のライブ表示・直近の地震・震度分布の地図・津波の帯・受信状態)</summary>
public sealed partial class OverlayManager
{
    // ---------- 今の状態 ----------

    private AlertHistoryStore? _history;
    private EewLive? _eew;
    private DateTime _eewHideAt;
    private AlertInfo? _mapAlert;
    private DateTime _mapUntil;
    private AlertInfo? _tsunami;
    private bool _quakeConnected = true;
    private DateTime? _disconnectedAt;
    private string? _latestId;
    private DateTime _latestHighlightUntil;
    private DateTime _sampleStart, _sampleUntil;

    /// <summary>見本を流している間か(«見本を出す» を押してから 20 秒)</summary>
    private bool Sampling => DateTime.Now < _sampleUntil;

    private static readonly TimeSpan EewKeep = TimeSpan.FromSeconds(90);          // 最後の報からこれだけ出しておく
    private static readonly TimeSpan EewKeepAfterArrival = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan MapShow = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LatestHighlight = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DisconnectedGrace = TimeSpan.FromSeconds(15); // 一瞬の切れ目では出さない

    private static readonly IReadOnlyDictionary<string, int> MinScaleSetting = new Dictionary<string, int>
    {
        ["1"] = 10, ["2"] = 20, ["3"] = 30, ["4"] = 40, ["5-"] = 45, ["5+"] = 50, ["6-"] = 55, ["6+"] = 60, ["7"] = 70,
    };

    private static string ScaleLabel(int scale) => scale switch
    {
        10 => "1", 20 => "2", 30 => "3", 40 => "4", 45 => "5弱", 50 => "5強", 55 => "6弱", 60 => "6強", 70 => "7", _ => "不明",
    };

    /// <summary>震度の色(地震タブの地図と同じ)</summary>
    private static MediaColor ScaleColor(int scale) => scale switch
    {
        >= 70 => MediaColor.FromRgb(0x7C, 0x3A, 0xED),
        >= 60 => MediaColor.FromRgb(0xB9, 0x1C, 0x1C),
        >= 55 => MediaColor.FromRgb(0xDC, 0x26, 0x26),
        >= 50 => MediaColor.FromRgb(0xEF, 0x44, 0x44),
        >= 45 => MediaColor.FromRgb(0xF9, 0x73, 0x16),
        >= 40 => MediaColor.FromRgb(0xEA, 0xB3, 0x08),
        >= 30 => MediaColor.FromRgb(0x84, 0xCC, 0x16),
        >= 20 => MediaColor.FromRgb(0x22, 0xC5, 0x5E),
        >= 10 => MediaColor.FromRgb(0x3B, 0x82, 0xF6),
        _ => MediaColor.FromRgb(0x55, 0x5B, 0x66),
    };

    // ---------- 外から知らせる ----------

    /// <summary>地震の履歴(直近の地震の表示に使う)</summary>
    public void AttachHistory(AlertHistoryStore history)
    {
        _history = history;
        _latestId = LatestQuake()?.Id;
        history.Items.CollectionChanged += (_, _) =>
        {
            var id = LatestQuake()?.Id;
            if (id is not null && id != _latestId) _latestHighlightUntil = DateTime.Now + LatestHighlight;   // 新しい地震はしばらく目立たせる
            _latestId = id;
            Refresh();
        };
    }

    private AlertInfo? LatestQuake() => _history?.Items.FirstOrDefault(a => a.Kind == AlertKind.Earthquake && !a.IsCancelled);

    /// <summary>緊急地震速報の報が届いた(Wolfx。続報・最終報・取消を含む)</summary>
    public void OnEewLive(EewLive live)
    {
        if (_config is null) return;
        var same = _eew is not null && _eew.EventId == live.EventId;

        if (live.IsCancelled)
        {
            if (!same) return;
            _eew = _eew! with { IsCancelled = true, Serial = live.Serial };
            _eewHideAt = DateTime.Now.AddSeconds(12);
            Refresh();
            return;
        }

        // 予報は «地震を通知する最小震度» 以上の時だけ出す(いったん出した地震は、下がっても続報を出す)。警報はいつも出す
        if (!live.IsWarning && !same)
        {
            var setting = _config.MinEarthquakeIntensity;
            var min = setting == "none" ? int.MaxValue : MinScaleSetting.GetValueOrDefault(setting, 30);
            if (live.MaxScale < min) return;
        }

        // 到達予想は P2P地震情報から来るので、同じ地震なら引き継ぐ
        _eew = same && live.ArrivalTime is null ? live with { ArrivalTime = _eew!.ArrivalTime } : live;
        SetEewHideTime();
        Refresh();
    }

    /// <summary>緊急地震速報の通知が出た(P2P地震情報の警報、または Wolfx の最初の報)。到達予想があれば足す</summary>
    public void OnEewAlert(AlertInfo alert)
    {
        if (_config is null || alert.Kind != AlertKind.EewWarning || alert.Detail is not { } detail) return;
        var isWarning = alert.Id.StartsWith("eew:", StringComparison.Ordinal);
        var eventId = alert.Id[(alert.Id.IndexOf(':') + 1)..];

        if (_eew is not null && _eew.EventId == eventId)
        {
            // もう Wolfx の報で出している。到達予想だけ足す
            if (detail.ArrivalTime is { } arrival) _eew = _eew with { ArrivalTime = arrival, IsWarning = _eew.IsWarning || isWarning };
        }
        else
        {
            var maxScale = detail.Points.Count > 0 ? detail.Points.Max(p => p.Scale) : -1;
            _eew = new EewLive
            {
                EventId = eventId,
                IsWarning = isWarning,
                Hypocenter = detail.HypocenterName ?? "不明",
                Magnitude = detail.Magnitude,
                Depth = detail.Depth,
                MaxScale = maxScale,
                MaxScaleLabel = maxScale >= 0 ? ScaleLabel(maxScale) : "不明",
                AnnouncedAt = alert.ReportedAt,
                OriginTime = detail.OriginTime,
                ArrivalTime = detail.ArrivalTime,
                Areas = detail.Points.Select(p => new EewLiveArea(p.Prefecture + p.Address, p.Scale, p.ScaleLabel, isWarning)).ToList(),
            };
        }
        SetEewHideTime();
        Refresh();
    }

    /// <summary>緊急地震速報が取り消された(P2P地震情報の取消報)</summary>
    public void CancelEew(string eventId)
    {
        if (_eew is null || _eew.EventId != eventId) return;
        _eew = _eew with { IsCancelled = true };
        _eewHideAt = DateTime.Now.AddSeconds(12);
        Refresh();
    }

    private void SetEewHideTime()
    {
        var hide = DateTime.Now + EewKeep;
        if (_eew?.ArrivalTime is { } arrival && arrival.LocalDateTime + EewKeepAfterArrival > hide) hide = arrival.LocalDateTime + EewKeepAfterArrival;
        _eewHideAt = hide;
    }

    /// <summary>地震情報が届いた。震度分布の地図を 30 秒出す</summary>
    public void ShowQuakeMap(AlertInfo alert)
    {
        if (alert.Detail is null) return;
        _mapAlert = alert;
        _mapUntil = DateTime.Now + MapShow;
        Refresh();
    }

    /// <summary>津波予報が出た。解除されるまで出し続ける</summary>
    public void SetTsunami(AlertInfo alert)
    {
        _tsunami = alert;
        Refresh();
    }

    public void ClearTsunami()
    {
        _tsunami = null;
        Refresh();
    }

    /// <summary>地震情報(P2P地震情報)につながっているか</summary>
    public void SetQuakeConnected(bool connected)
    {
        if (connected == _quakeConnected) return;
        _quakeConnected = connected;
        _disconnectedAt = connected ? null : DateTime.Now;
        Refresh();
    }

    /// <summary>地震のオーバーレイの見本を 20 秒流す(予報 → 警報とカウントダウン → 最終報、地図、津波、受信状態)</summary>
    public void RunSample()
    {
        _sampleStart = DateTime.Now;
        _sampleUntil = _sampleStart.AddSeconds(20);
        _latestHighlightUntil = _sampleUntil;
        Refresh();
    }

    // ---------- 出すかどうか ----------

    private bool EewVisible() => _eew is not null && DateTime.Now < _eewHideAt;
    private void ForgetQuake()
    {
        _eew = null;
        _mapAlert = null;
        _tsunami = null;
    }

    private bool MapVisible() => _mapAlert is not null && DateTime.Now < _mapUntil;
    private bool StatusVisible() => !_quakeConnected && _disconnectedAt is { } since && DateTime.Now - since > DisconnectedGrace;

    // ---------- 見本 ----------

    private string MyPrefecture => _config?.AreaName ?? "";

    /// <summary>都道府県名から «都・府・県» を取った短い名前(地域の名前と前方一致で比べる)</summary>
    private string MyPrefectureShort
    {
        get
        {
            var p = MyPrefecture;
            return p.Length > 2 && p != "北海道" && (p.EndsWith('都') || p.EndsWith('府') || p.EndsWith('県')) ? p[..^1] : p;
        }
    }

    private EewLive SampleEew()
    {
        var t = Sampling ? (DateTime.Now - _sampleStart).TotalSeconds : 7;
        var my = MyPrefecture.Length > 0 ? MyPrefecture : "東京都";
        // 編集中は、数え続ける見本にする(15 秒を繰り返す)
        var arrival = Sampling ? _sampleStart.AddSeconds(17) : DateTime.Now.AddSeconds(15 - DateTime.Now.Second % 15);
        if (t < 5)
            return new EewLive
            {
                EventId = "sample", Serial = 1, IsWarning = false, Hypocenter = "(見本)茨城県沖", Magnitude = 5.8, Depth = 40,
                MaxScale = 40, MaxScaleLabel = "4", AnnouncedAt = DateTimeOffset.Now,
                Areas = new[] { new EewLiveArea("茨城県北部", 40, "4", false), new EewLiveArea(my + "(見本)", 30, "3", false) },
            };
        return new EewLive
        {
            EventId = "sample", Serial = t < 12 ? 3 : 6, IsWarning = true, IsFinal = t >= 12, Hypocenter = "(見本)茨城県沖", Magnitude = 6.4, Depth = 40,
            MaxScale = 50, MaxScaleLabel = "5強", AnnouncedAt = DateTimeOffset.Now, ArrivalTime = arrival,
            Areas = new[] { new EewLiveArea("茨城県北部", 50, "5強", true), new EewLiveArea("福島県浜通り", 45, "5弱", true), new EewLiveArea(my + "(見本)", 40, "4", false) },
        };
    }

    private static AlertInfo SampleQuake() => new()
    {
        Id = "sample-quake", Kind = AlertKind.Earthquake, Title = "地震情報: 最大震度5強", Body = "", ReportedAt = DateTimeOffset.Now,
        Detail = new EarthquakeDetail
        {
            HypocenterName = "(見本)茨城県沖", Magnitude = 6.4, Depth = 40, Latitude = 36.4, Longitude = 141.2,
            Points = new[]
            {
                new EarthquakeIntensityPoint("茨城県", "", 50, "5強"), new EarthquakeIntensityPoint("福島県", "", 45, "5弱"),
                new EarthquakeIntensityPoint("栃木県", "", 40, "4"), new EarthquakeIntensityPoint("千葉県", "", 40, "4"),
                new EarthquakeIntensityPoint("東京都", "", 30, "3"), new EarthquakeIntensityPoint("埼玉県", "", 30, "3"),
                new EarthquakeIntensityPoint("宮城県", "", 30, "3"), new EarthquakeIntensityPoint("神奈川県", "", 20, "2"),
                new EarthquakeIntensityPoint("群馬県", "", 30, "3"), new EarthquakeIntensityPoint("山形県", "", 20, "2"),
                new EarthquakeIntensityPoint("新潟県", "", 10, "1"), new EarthquakeIntensityPoint("静岡県", "", 10, "1"),
            },
        },
    };

    private static AlertInfo SampleTsunami() => new()
    {
        Id = "sample-tsunami", Kind = AlertKind.Tsunami, Title = "津波注意報", Body = "対象: (見本)茨城県、福島県", ReportedAt = DateTimeOffset.Now,
    };

    private bool ShowSamples => Sampling || Editing;

    // ---------- 緊急地震速報 ----------

    private Border? _eewKindChip, _eewCountBox;
    private TextBlock? _eewKindText, _eewSerial, _eewPlace, _eewInfo, _eewChange, _eewMyArea, _eewAreas, _eewCountNumber, _eewCountCaption;

    private UIElement BuildEew()
    {
        _eewKindText = new TextBlock { FontSize = 12, FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.White };
        _eewKindChip = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 2, 9, 3), Child = _eewKindText, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
        _eewSerial = new TextBlock { FontSize = 11.5, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center };
        var top = new DockPanel();
        DockPanel.SetDock(_eewSerial, Dock.Right);
        top.Children.Add(_eewSerial);
        top.Children.Add(_eewKindChip);

        _eewPlace = new TextBlock { FontSize = 17, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 7, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        _eewInfo = new TextBlock { FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0) };
        _eewChange = new TextBlock { FontSize = 11.5, Foreground = Dim, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        _eewMyArea = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        _eewAreas = new TextBlock { FontSize = 11.5, Foreground = Dim, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };

        _eewCountNumber = new TextBlock { FontSize = 30, FontWeight = FontWeights.Black, FontFamily = NumberFont, VerticalAlignment = VerticalAlignment.Center };
        _eewCountCaption = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), TextWrapping = TextWrapping.Wrap };
        _eewCountBox = new Border
        {
            Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(10, 3, 10, 5), CornerRadius = new CornerRadius(10),
            Background = Frozen(MediaColor.FromArgb(0x33, 0xDC, 0x26, 0x26)), BorderBrush = Frozen(MediaColor.FromArgb(0x99, 0xDC, 0x26, 0x26)), BorderThickness = new Thickness(1),
            Child = new DockPanel { Children = { _eewCountNumber, _eewCountCaption } },
        };
        return new StackPanel { Children = { top, _eewPlace, _eewInfo, _eewChange, _eewMyArea, _eewAreas, _eewCountBox } };
    }

    private void UpdateEew()
    {
        if (Get("eew").Window is null || _eewKindText is null) return;
        var e = Sampling ? SampleEew() : EewVisible() ? _eew : Editing ? SampleEew() : null;
        if (e is null) return;

        // 種類は色だけでなく文字でも出す
        var (kind, color) = e.IsCancelled ? ("取り消されました", MediaColor.FromRgb(0x6B, 0x72, 0x80))
            : e.IsWarning ? ("警報", MediaColor.FromRgb(0xDC, 0x26, 0x26))
            : ("予報", MediaColor.FromRgb(0xB4, 0x53, 0x09));
        _eewKindText.Text = kind;
        SetBackground(_eewKindChip!, color);
        _eewSerial!.Text = e.IsFinal ? "最終報" : e.Serial > 0 ? $"第 {e.Serial} 報" : "";

        _eewPlace!.Text = e.Hypocenter + (e.IsAssumption ? "(仮定)" : "");
        var parts = new List<string>();
        if (e.MaxScale >= 0) parts.Add($"最大震度 {e.MaxScaleLabel}");
        if (e.Magnitude is { } m) parts.Add($"M{m:0.0}");
        if (e.Depth is { } d) parts.Add($"深さ {d:0}km");
        _eewInfo!.Text = string.Join(" · ", parts);
        // 前の報から予想の最大震度が変わった時は、その理由も(«最大予測震度が 1.0 以上大きくなった(主としてＭが変化したため)»)
        var changed = e.MaxIntChange is { Length: > 0 } c && !c.Contains("変化なし");
        _eewChange!.Visibility = changed ? Visibility.Visible : Visibility.Collapsed;
        if (changed) _eewChange.Text = e.MaxIntChange + (e.MaxIntChangeReason is { Length: > 0 } r && !r.Contains("変化なし") ? $"({r})" : "");

        // 自分の地域(設定の «気象警報・注意報の地域» の都道府県)が入っていれば、その予想震度を出す
        var mine = MyPrefectureShort.Length > 0 ? e.Areas.Where(a => a.Name.StartsWith(MyPrefectureShort, StringComparison.Ordinal)).OrderByDescending(a => a.Scale).FirstOrDefault() : null;
        _eewMyArea!.Visibility = mine is not null ? Visibility.Visible : Visibility.Collapsed;
        if (mine is not null) _eewMyArea.Text = $"{MyPrefecture}: 予想震度 {mine.ScaleLabel}";
        var others = e.Areas.Where(a => !ReferenceEquals(a, mine)).Take(3).Select(a => $"{a.Name} {a.ScaleLabel}").ToList();
        _eewAreas!.Visibility = others.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _eewAreas.Text = string.Join(" / ", others) + (e.Areas.Count > others.Count + (mine is null ? 0 : 1) ? " ほか" : "");

        // 到達までのカウントダウン(P2P地震情報の警報にだけ到達予想がある)
        var showCount = e.ArrivalTime is not null && !e.IsCancelled;
        _eewCountBox!.Visibility = showCount ? Visibility.Visible : Visibility.Collapsed;
        if (showCount)
        {
            var remaining = (e.ArrivalTime!.Value - DateTimeOffset.Now).TotalSeconds;
            _eewCountNumber!.Text = remaining > 0 ? Math.Ceiling(remaining).ToString("0") : "0";
            _eewCountCaption!.Text = remaining > 0 ? "秒後に強い揺れ(推定)" : "まもなく、または既に到達(推定)";
        }
    }

    // ---------- 直近の地震 ----------

    private Border? _latestChip, _latestNew;
    private TextBlock? _latestChipText, _latestPlace, _latestInfo;

    private UIElement BuildLatest()
    {
        _latestChipText = new TextBlock { FontSize = 15, FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.White, HorizontalAlignment = System.Windows.HorizontalAlignment.Center };
        _latestChip = new Border { MinWidth = 44, CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 5, 7, 6), Child = _latestChipText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        // 震源の名前に合わせてカードが横に伸びる(長すぎる時だけ «…»)
        _latestPlace = new TextBlock { FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        _latestInfo = new TextBlock { FontSize = 11.5, Foreground = Dim, Margin = new Thickness(0, 1, 0, 0) };
        _latestNew = new Border
        {
            CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 0, 6, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top,
            Background = Frozen(QuakeAccent), Visibility = Visibility.Collapsed,
            Child = new TextBlock { Text = "新しい", FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.White },
        };
        var row = new DockPanel();
        row.Children.Add(_latestChip);
        DockPanel.SetDock(_latestNew, Dock.Right);
        row.Children.Add(_latestNew);
        row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _latestPlace, _latestInfo } });
        return row;
    }

    private void UpdateLatest()
    {
        if (Get("latest").Window is null || _latestChipText is null) return;
        var quake = LatestQuake() ?? (ShowSamples ? SampleQuake() : null);
        if (quake is null) return;
        var max = quake.Detail is { Points.Count: > 0 } d ? d.Points.Max(p => p.Scale) : -1;
        _latestChipText.Text = max >= 0 ? "震度" + ScaleLabel(max) : "震度 ?";
        SetBackground(_latestChip!, ScaleColor(max));
        _latestPlace!.Text = quake.Detail?.HypocenterName ?? "震源を調査中";
        var time = quake.ReportedAt.LocalDateTime;
        _latestInfo!.Text = (time.Date == DateTime.Today ? time.ToString("HH:mm") : time.ToString("M/d HH:mm"))
                            + (quake.Detail?.Magnitude is { } m ? $" · M{m:0.0}" : "");
        _latestNew!.Visibility = DateTime.Now < _latestHighlightUntil ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- 震度分布の地図 ----------

    private readonly Dictionary<string, ShapePath> _mapPaths = new();
    private Canvas? _mapMarker;
    private Canvas? _mapCanvas;
    // 地図の枠(この中に、揺れた所に寄せて拡大して描く)
    private const double MapFrameWidth = 270, MapFrameHeight = 226;
    private TextBlock? _mapTitle, _mapSub;
    private string? _mapShownId;
    private static readonly System.Windows.Media.Brush MapBase = Frozen(MediaColor.FromRgb(0x33, 0x38, 0x44));

    private UIElement BuildMap()
    {
        _mapPaths.Clear();
        _mapShownId = null;
        var canvas = new Canvas { Width = JapanMapData.ViewWidth, Height = JapanMapData.ViewHeight, ClipToBounds = true };
        var stroke = Frozen(MediaColor.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
        foreach (var (name, data) in JapanMapData.PrefecturePaths)
        {
            var path = new ShapePath { Data = Geometry.Parse(data), Fill = MapBase, Stroke = stroke, StrokeThickness = 0.8 };
            canvas.Children.Add(path);
            _mapPaths[name] = path;
        }
        // 震源の ×
        var red = Frozen(MediaColor.FromRgb(0xFF, 0x3B, 0x30));
        _mapMarker = new Canvas { Width = 44, Height = 44, Visibility = Visibility.Collapsed };
        // 赤い県(震度 5 以上)の上でも見えるように、白い縁を下に敷く
        var edge = Frozen(MediaColor.FromRgb(0xFF, 0xFF, 0xFF));
        _mapMarker.Children.Add(new System.Windows.Shapes.Line { X1 = 6, Y1 = 6, X2 = 38, Y2 = 38, Stroke = edge, StrokeThickness = 14, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        _mapMarker.Children.Add(new System.Windows.Shapes.Line { X1 = 38, Y1 = 6, X2 = 6, Y2 = 38, Stroke = edge, StrokeThickness = 14, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        _mapMarker.Children.Add(new System.Windows.Shapes.Line { X1 = 6, Y1 = 6, X2 = 38, Y2 = 38, Stroke = red, StrokeThickness = 9, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        _mapMarker.Children.Add(new System.Windows.Shapes.Line { X1 = 38, Y1 = 6, X2 = 6, Y2 = 38, Stroke = red, StrokeThickness = 9, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        canvas.Children.Add(_mapMarker);
        _mapCanvas = canvas;

        _mapTitle = new TextBlock { FontSize = 14, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
        _mapSub = new TextBlock { FontSize = 11.5, Foreground = Dim, Margin = new Thickness(0, 1, 0, 4) };

        // 色の見方(震度 1〜7)。数字も書いて、色だけに頼らない
        var legend = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var scale in new[] { 10, 20, 30, 40, 45, 50, 55, 60, 70 })
        {
            legend.Children.Add(new Border
            {
                Width = 21, Height = 15, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 1.6, 0), Background = Frozen(ScaleColor(scale)),
                Child = new TextBlock { Text = ScaleLabel(scale).Replace("弱", "-").Replace("強", "+"), FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.White, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
        }
        return new StackPanel { Children = { _mapTitle, _mapSub, new Border
        {
            // 地図は外側の Canvas に入れて、枠の大きさで切られないようにする(切るのは拡大した後、この枠で)
            Width = MapFrameWidth, Height = MapFrameHeight, ClipToBounds = true, HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            Child = new Canvas { Children = { canvas } },
        }, legend } };
    }

    private void UpdateMap()
    {
        if (Get("map").Window is null || _mapTitle is null) return;
        var quake = Sampling ? SampleQuake() : MapVisible() ? _mapAlert : Editing ? SampleQuake() : null;
        if (quake?.Detail is not { } detail || quake.Id == _mapShownId) return;   // 同じ地震は塗り直さない
        _mapShownId = quake.Id;

        var max = detail.Points.Count > 0 ? detail.Points.Max(p => p.Scale) : -1;
        _mapTitle.Text = detail.HypocenterName ?? "震源を調査中";
        _mapSub!.Text = (max >= 0 ? $"最大震度 {ScaleLabel(max)}" : "震度を調査中") + (detail.Magnitude is { } m ? $" · M{m:0.0}" : "") + $" · {quake.ReportedAt.LocalDateTime:HH:mm}";

        foreach (var path in _mapPaths.Values) path.Fill = MapBase;
        foreach (var group in detail.Points.GroupBy(p => p.Prefecture))
        {
            if (_mapPaths.TryGetValue(group.Key, out var path)) path.Fill = Frozen(ScaleColor(group.Max(p => p.Scale)));
        }

        // 揺れた都道府県と震源が入る範囲に寄せる。
        // 大きい地震は震度 1 が遠くまで広がって日本全体になってしまうので、震度 3 以上の所に寄せる
        Rect? focus = null;
        void Include(Rect r) => focus = focus is { } f ? Rect.Union(f, r) : r;
        var focusScale = max >= 30 ? 30 : 0;
        foreach (var name in detail.Points.Where(p => p.Scale >= focusScale).Select(p => p.Prefecture).Distinct())
        {
            if (_mapPaths.TryGetValue(name, out var path) && !path.Data.Bounds.IsEmpty) Include(path.Data.Bounds);
        }

        if (detail.Latitude is { } lat && detail.Longitude is { } lon)
        {
            // 地震タブの地図と同じ変換(JapanMapData の図に合わせてある)
            var x = 21.47 * lon + 4.91 * lat - 2790.0;
            var y = 1458.0 - 30.86 * lat;
            var inside = x >= 0 && x <= JapanMapData.ViewWidth && y >= 0 && y <= JapanMapData.ViewHeight;
            _mapMarker!.Visibility = inside ? Visibility.Visible : Visibility.Collapsed;
            Canvas.SetLeft(_mapMarker, x - _mapMarker.Width / 2);
            Canvas.SetTop(_mapMarker, y - _mapMarker.Height / 2);
            if (inside) Include(new Rect(x, y, 0, 0));
        }
        else
        {
            _mapMarker!.Visibility = Visibility.Collapsed;
        }
        ZoomMap(focus);
    }

    /// <summary>
    /// 地図を、指定の範囲(揺れた所)が枠いっぱいになるように拡大する。範囲がなければ日本全体。
    /// 寄りすぎると場所が分からなくなるので、周りの県が少し見えるくらいで止める。
    /// </summary>
    private void ZoomMap(Rect? focus)
    {
        if (_mapCanvas is null) return;
        const double W = JapanMapData.ViewWidth, H = JapanMapData.ViewHeight;
        const double MinSpan = 170;   // 枠の横幅に入れる最小の範囲(地図の座標で。日本全体の横は 620)
        var r = focus ?? new Rect(0, 0, W, H);
        if (focus is not null) r.Inflate(r.Width * 0.15 + 12, r.Height * 0.15 + 12);

        // 枠の縦横の比に合わせて広げる
        const double aspect = MapFrameWidth / MapFrameHeight;
        if (r.Width / r.Height < aspect) r.Inflate((r.Height * aspect - r.Width) / 2, 0);
        else r.Inflate(0, (r.Width / aspect - r.Height) / 2);
        if (r.Width < MinSpan)
        {
            var k = MinSpan / r.Width;
            r.Inflate(r.Width * (k - 1) / 2, r.Height * (k - 1) / 2);
        }
        // 地図の外(海ばかり)が映らないように、できるだけ中へ寄せる
        r.X = r.Width <= W ? Math.Clamp(r.X, 0, W - r.Width) : (W - r.Width) / 2;
        r.Y = r.Height <= H ? Math.Clamp(r.Y, 0, H - r.Height) : (H - r.Height) / 2;

        var zoom = MapFrameWidth / r.Width;
        _mapCanvas.RenderTransform = new MatrixTransform(zoom, 0, 0, zoom, -r.X * zoom, -r.Y * zoom);
        // 線の太さと × の大きさは、拡大しても画面の上で同じくらいにする
        foreach (var path in _mapPaths.Values) path.StrokeThickness = 0.9 / zoom;
        if (_mapMarker is not null)
        {
            var size = 20 / (_mapMarker.Width * zoom);
            _mapMarker.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
            _mapMarker.RenderTransform = new ScaleTransform(size, size);
        }
    }

    // ---------- 津波 ----------

    private TextBlock? _tsunamiTitle, _tsunamiBody;

    private UIElement BuildTsunami()
    {
        _tsunamiTitle = new TextBlock { FontSize = 17, FontWeight = FontWeights.Bold };
        _tsunamiBody = new TextBlock { FontSize = 12.5, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap };
        return new StackPanel
        {
            Children =
            {
                _tsunamiTitle, _tsunamiBody,
                new TextBlock { Text = "解除されるまで出しています · 海や川から離れてください", FontSize = 11, Foreground = Dim, Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap },
            },
        };
    }

    private void UpdateTsunami()
    {
        if (Get("tsunami").Window is null || _tsunamiTitle is null) return;
        var t = _tsunami ?? (ShowSamples ? SampleTsunami() : null);
        if (t is null) return;
        _tsunamiTitle.Text = t.Title;
        _tsunamiBody!.Text = t.Body + $"({t.ReportedAt.LocalDateTime:HH:mm} 発表)";
    }

    // ---------- 受信状態 ----------

    private TextBlock? _statusText, _statusSince;

    private UIElement BuildStatus()
    {
        _statusText = new TextBlock { Text = "地震情報を受信できていません", FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        _statusSince = new TextBlock { FontSize = 11.5, Foreground = Dim, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap };
        return new StackPanel { Children = { _statusText, _statusSince } };
    }

    private void UpdateStatus()
    {
        if (Get("status").Window is null || _statusSince is null) return;
        _statusSince.Text = _disconnectedAt is { } since && !_quakeConnected
            ? $"{since:HH:mm} から · つなぎ直しています"
            : "(見本)切れている時だけ出ます";
    }

    private void UpdateQuakeWidgets()
    {
        UpdateEew();
        UpdateLatest();
        UpdateMap();
        UpdateTsunami();
        UpdateStatus();
    }
}
