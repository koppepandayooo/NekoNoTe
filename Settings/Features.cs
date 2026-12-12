using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CheckBox = System.Windows.Controls.CheckBox;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Orientation = System.Windows.Controls.Orientation;

namespace NekoNoTe.Settings;

/// <summary>
/// 使う機能(サイドバーのタブ)。初めて起動した時に選んでもらい、選ばなかった機能はタブを出さず、
/// 裏の仕事(地震の受信・LAN 共有・録音など)もしない。設定の «使う機能» でいつでも戻せる。
/// ホーム・アップデート・オーバーレイ・設定はいつも出す(オーバーレイは部品ごとにオン・オフする)。
/// </summary>
public static class Features
{
    public const string Earthquake = "Earthquake";
    public const string Roblox = "Roblox";
    public const string Recorder = "Recorder";
    public const string LanShare = "LanShare";
    public const string Convert = "Convert";

    public sealed record Info(string Key, string Name, string Description, Wpf.Ui.Controls.SymbolRegular Icon);

    public static readonly Info[] All =
    {
        new(Earthquake, "地震・緊急地震速報", "緊急地震速報・地震情報・津波を受け取って、画面の角に知らせます(P2P地震情報・Wolfx Project)", Wpf.Ui.Controls.SymbolRegular.Pulse24),
        new(Roblox, "Roblox", "Roblox のアカウントを切り替えて起動します。多重起動もできます", Wpf.Ui.Controls.SymbolRegular.Cube24),
        new(Recorder, "録音", "ゲームの音や通話を録って、切り抜いて保存します。キーで直前の数秒も保存できます", Wpf.Ui.Controls.SymbolRegular.Record24),
        new(LanShare, "LAN 共有", "同じネットワークの PC とファイルを送り合います", Wpf.Ui.Controls.SymbolRegular.Share24),
        new(Convert, "ファイル変換", "動画・音声・画像の形式を変えます(動画から音だけ取り出す、なども)。ffmpeg を使います", Wpf.Ui.Controls.SymbolRegular.ArrowSwap24),
    };

    /// <summary>0.5.0 で足した機能。KnownFeatures が無い頃(0.5.0 まで)の設定を読む時だけ使う</summary>
    private static readonly string[] AddedIn050 = { Convert };

    public static string CurrentVersion => NekoNoTe.Updates.UpdateService.CurrentVersion.ToString(3);

    /// <summary>使う機能の窓で、もう見せたことのある機能</summary>
    private static List<string> Known()
    {
        var s = AppSettings.Current;
        if (s.KnownFeatures is { } known) return known;
        if (s.EnabledFeatures is null) return new();
        // 0.5.0 までの設定: 前からある機能と、0.5.0 で一度オンにして見せた物(SeenFeatures)
        var seen = s.SeenFeatures ?? new();
        return All.Select(f => f.Key).Where(k => !AddedIn050.Contains(k) || seen.Contains(k)).ToList();
    }

    /// <summary>使う機能を選んだあとで、アップデートした(前に起動した時とバージョンが違う)</summary>
    public static bool Updated => !NotChosenYet && AppSettings.Current.LastRunVersion != CurrentVersion;

    /// <summary>使う機能の窓を出す(初めての起動か、アップデートしたあと)</summary>
    public static bool ShouldAsk => NotChosenYet || Updated;

    /// <summary>アップデートで増えた機能(まだ使う機能の窓で見せていない物)。初めての起動では無し</summary>
    public static List<string> AddedSinceLastRun()
    {
        if (NotChosenYet) return new();
        var known = Known();
        return All.Select(f => f.Key).Where(k => !known.Contains(k)).ToList();
    }

    /// <summary>使う機能の窓で、増えた機能の名前の横に付ける «NEW» の札</summary>
    public static Border NewBadge() => new()
    {
        CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 0, 6, 1), Margin = new Thickness(8, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xB9, 0x00)),
        Child = new TextBlock { Text = "NEW", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x1A, 0x14, 0x00)) },
    };

    /// <summary>その機能を使うか(まだ選んでいない時は全部使う)</summary>
    public static bool IsOn(string key) => AppSettings.Current.EnabledFeatures is not { } list || list.Contains(key);

    /// <summary>まだ使う機能を選んでいない(初めての起動か、この機能ができる前から使っていた)</summary>
    public static bool NotChosenYet => AppSettings.Current.EnabledFeatures is null;

    public static void Set(string key, bool on)
    {
        var list = AppSettings.Current.EnabledFeatures ?? All.Select(f => f.Key).ToList();
        list.Remove(key);
        if (on) list.Add(key);
        AppSettings.Current.EnabledFeatures = list;
        AppSettings.Current.Save();
    }
}

/// <summary>使う機能を選んでもらう窓。初めて起動した時と、アップデートしたあと(増えた機能に «NEW» を付ける)に出す</summary>
public sealed class FeaturePickerWindow : Window
{
    private readonly List<(Features.Info Info, CheckBox Check)> _checks = new();
    private readonly List<string> _added = Features.AddedSinceLastRun();
    private bool _saved;

    public FeaturePickerWindow()
    {
        var updated = Features.Updated;
        Title = updated ? "NekoNoTe をアップデートしました" : "NekoNoTe へようこそ";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (System.Windows.Application.Current.TryFindResource(typeof(Window)) is Style style) Style = style;
        FontFamily = new FontFamily("Yu Gothic UI, Segoe UI Variable, Segoe UI");

        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 22) };
        root.Children.Add(new TextBlock
        {
            Text = updated ? $"v{Features.CurrentVersion} になりました" : "使う機能を選んでください",
            FontSize = 20, FontWeight = FontWeights.SemiBold,
        });
        var lead = updated
            ? (_added.Count > 0 ? "«NEW» が付いているのが、今回増えた機能です。" : "") + "使う機能を確かめてください。"
            : "";
        root.Children.Add(new TextBlock
        {
            Text = lead + "選ばなかった機能はサイドバーに出さず、裏でも動かしません。あとから «設定» の «使う機能» でいつでも変えられます。",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 6, 0, 14),
        });

        foreach (var f in Features.All)
        {
            var isNew = _added.Contains(f.Key);
            // 増えた機能は、はじめからチェックしておく(要らなければ外してもらう)
            var check = new CheckBox { IsChecked = isNew || Features.IsOn(f.Key), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), MinWidth = 0 };
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var name = new StackPanel { Orientation = Orientation.Horizontal };
            name.Children.Add(new TextBlock { Text = f.Name, FontSize = 14, FontWeight = FontWeights.SemiBold });
            if (isNew) name.Children.Add(Features.NewBadge());
            text.Children.Add(name);
            text.Children.Add(new TextBlock { Text = f.Description, FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            var row = new DockPanel();
            DockPanel.SetDock(check, Dock.Left);
            row.Children.Add(check);
            var icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = f.Icon, FontSize = 18, Margin = new Thickness(4, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);
            row.Children.Add(text);
            var card = new Border
            {
                Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)), Child = row, Cursor = System.Windows.Input.Cursors.Hand,
            };
            // 行のどこを押しても切り替わる
            card.MouseLeftButtonUp += (_, e) => { if (!ReferenceEquals(e.OriginalSource, check)) check.IsChecked = check.IsChecked != true; };
            root.Children.Add(card);
            _checks.Add((f, check));
        }

        var ok = new Button { Content = updated ? "OK" : "はじめる", Height = 36, Padding = new Thickness(22, 0, 22, 0), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        if (System.Windows.Application.Current.TryFindResource("AccentButtonStyle") is Style accent) ok.Style = accent;
        ok.Click += (_, _) => { Save(); DialogResult = true; };
        root.Children.Add(ok);
        Content = root;

        // 選ばずに閉じた時も、今のチェックのまま決める(次の起動でまた聞かない)
        Closing += (_, _) => { if (!_saved) Save(); };
    }

    private void Save()
    {
        _saved = true;
        var s = AppSettings.Current;
        var on = _checks.Where(c => c.Check.IsChecked == true).Select(c => c.Info.Key).ToList();
        s.EnabledFeatures = on;
        s.KnownFeatures = Features.All.Select(f => f.Key).ToList();
        s.LastRunVersion = Features.CurrentVersion;
        s.Save();
    }
}
