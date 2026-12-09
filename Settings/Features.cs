using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CheckBox = System.Windows.Controls.CheckBox;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;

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

    /// <summary>あとから足した機能。もう使う機能を選んだ人にも、一度だけオンにして見せる(裏で何もしない機能だけ)</summary>
    private static readonly string[] AddedLater = { Convert };

    /// <summary>起動した時に呼ぶ。前の版で使う機能を選んだ人に、あとから足した機能をオンにする</summary>
    public static void ShowAddedFeatures()
    {
        var s = AppSettings.Current;
        if (s.EnabledFeatures is not { } list) return;
        var seen = s.SeenFeatures ??= new List<string>();
        var added = AddedLater.Where(k => !seen.Contains(k)).ToList();
        if (added.Count == 0) return;
        foreach (var k in added)
        {
            seen.Add(k);
            if (!list.Contains(k)) list.Add(k);
        }
        s.Save();
    }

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

/// <summary>初めて起動した時に、使う機能を選んでもらう窓</summary>
public sealed class FeaturePickerWindow : Window
{
    private readonly List<(Features.Info Info, CheckBox Check)> _checks = new();

    public FeaturePickerWindow()
    {
        Title = "NekoNoTe へようこそ";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (System.Windows.Application.Current.TryFindResource(typeof(Window)) is Style style) Style = style;
        FontFamily = new FontFamily("Yu Gothic UI, Segoe UI Variable, Segoe UI");

        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 22) };
        root.Children.Add(new TextBlock { Text = "使う機能を選んでください", FontSize = 20, FontWeight = FontWeights.SemiBold });
        root.Children.Add(new TextBlock
        {
            Text = "選ばなかった機能はサイドバーに出さず、裏でも動かしません。あとから «設定» の «使う機能» でいつでも変えられます。",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 6, 0, 14),
        });

        foreach (var f in Features.All)
        {
            var check = new CheckBox { IsChecked = Features.IsOn(f.Key), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), MinWidth = 0 };
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = f.Name, FontSize = 14, FontWeight = FontWeights.SemiBold });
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

        var ok = new Button { Content = "はじめる", Height = 36, Padding = new Thickness(22, 0, 22, 0), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        if (System.Windows.Application.Current.TryFindResource("AccentButtonStyle") is Style accent) ok.Style = accent;
        ok.Click += (_, _) => { Save(); DialogResult = true; };
        root.Children.Add(ok);
        Content = root;

        // 選ばずに閉じた時も、今のチェックのまま決める(次の起動でまた聞かない)
        Closing += (_, _) => { if (AppSettings.Current.EnabledFeatures is null) Save(); };
    }

    private void Save()
    {
        AppSettings.Current.EnabledFeatures = _checks.Where(c => c.Check.IsChecked == true).Select(c => c.Info.Key).ToList();
        AppSettings.Current.Save();
    }
}
