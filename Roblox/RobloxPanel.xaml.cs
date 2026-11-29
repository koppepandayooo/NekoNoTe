using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wpf.Ui.Controls;
using WpfButton = System.Windows.Controls.Button;
using WpfTextBlock = System.Windows.Controls.TextBlock;
using WpfOrientation = System.Windows.Controls.Orientation;
using WpfColor = System.Windows.Media.Color;
using WpfImage = System.Windows.Controls.Image;
using WpfMenuItem = System.Windows.Controls.MenuItem;

namespace NekoNoTe.Roblox;

/// <summary>Roblox タブの設定(多重起動・最後に入れたゲーム)</summary>
public sealed class RobloxSettings
{
    public bool MultiInstance { get; set; }
    public string Place { get; set; } = "";
    public string Job { get; set; } = "";

    private static string PathOf => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NekoNoTe", "roblox.json");

    public static RobloxSettings Load()
    {
        try { if (File.Exists(PathOf)) return JsonSerializer.Deserialize<RobloxSettings>(File.ReadAllText(PathOf)) ?? new(); } catch { }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathOf)!);
            File.WriteAllText(PathOf, JsonSerializer.Serialize(this));
        }
        catch { }
    }
}

public partial class RobloxPanel : System.Windows.Controls.UserControl
{
    private readonly RobloxSettings _settings = RobloxSettings.Load();
    private static readonly Dictionary<string, BitmapImage> Headshots = new();
    private readonly System.Windows.Threading.DispatcherTimer _messageTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private bool _loading = true;

    public RobloxPanel()
    {
        InitializeComponent();
        PlaceBox.Text = _settings.Place;
        JobBox.Text = _settings.Job;
        MultiSwitch.IsChecked = RobloxMultiInstance.Enabled || RobloxMultiInstance.Pending;
        _loading = false;
        UpdateMultiText();
        RobloxMultiInstance.Changed += () => Dispatcher.BeginInvoke(() =>
        {
            MultiSwitch.IsChecked = RobloxMultiInstance.Enabled || RobloxMultiInstance.Pending;
            UpdateMultiText();
        });
        UpdatePlaceInfo();
        RobloxAccounts.Changed += () => Dispatcher.BeginInvoke(Render);
        _messageTimer.Tick += (_, _) => { _messageTimer.Stop(); MessageBar.Visibility = Visibility.Collapsed; };
        Loaded += async (_, _) => { Render(); await RefreshNamesAsync(); await LoadHeadshotsAsync(); };
    }

    /// <summary>アプリの起動時に、前回オンにしていたら多重起動をオンにする</summary>
    public static void ApplyStartupSettings()
    {
        // Roblox が先に起動していたら、閉じた時にオンにする
        if (RobloxSettings.Load().MultiInstance && !RobloxMultiInstance.Enable()) RobloxMultiInstance.EnableWhenRobloxCloses();
    }

    // ---------- 一覧 ----------

    private void Render()
    {
        AccountList.Children.Clear();
        // 並びは固定(追加した順。«…» のメニューで動かせる)。前は «最近起動した順» で、起動するたびにいちばん上へ動いていた
        var items = RobloxAccounts.Items.ToList();
        CountText.Text = items.Count > 0 ? $"{items.Count} 個" : "";
        EmptyState.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ListScroll.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var a in items) AccountList.Children.Add(Row(a));
    }

    private static BitmapImage Headshot(string url)
    {
        if (!Headshots.TryGetValue(url, out var image))
        {
            if (Headshots.Count > 200) Headshots.Clear();
            Headshots[url] = image = new BitmapImage(new Uri(url));
        }
        return image;
    }

    private FrameworkElement Row(RobloxAccount a)
    {
        var avatar = new Border
        {
            Width = 46, Height = 46, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 12, 0),
            Background = new SolidColorBrush(WpfColor.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)), ClipToBounds = true,
            Child = a.HeadshotUrl != null
                ? new WpfImage { Source = Headshot(a.HeadshotUrl), Stretch = System.Windows.Media.Stretch.UniformToFill }
                : new SymbolIcon { Symbol = SymbolRegular.Person24, FontSize = 20 },
        };

        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var top = new StackPanel { Orientation = WpfOrientation.Horizontal };
        top.Children.Add(new WpfTextBlock { Text = a.DisplayName != "" ? a.DisplayName : a.Name, FontSize = 14, FontWeight = FontWeights.SemiBold });
        if (a.Alias != "")
            top.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 0, 7, 1), Margin = new Thickness(8, 0, 0, 0),
                Background = new SolidColorBrush(WpfColor.FromArgb(0x26, 0x60, 0xCD, 0xFF)), VerticalAlignment = VerticalAlignment.Center,
                Child = new WpfTextBlock { Text = a.Alias, FontSize = 11, Foreground = (System.Windows.Media.Brush)FindResource("AccentBrush") },
            });
        names.Children.Add(top);
        names.Children.Add(new WpfTextBlock
        {
            Text = "@" + a.Name + (a.LastUsed > DateTime.MinValue ? $" · 最後に起動 {a.LastUsed:M/d HH:mm}" : ""),
            FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0),
            Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
        });

        var launch = new WpfButton
        {
            Height = 34, Padding = new Thickness(14, 0, 14, 0), Style = (Style)FindResource("AccentButtonStyle"),
            Content = new StackPanel
            {
                Orientation = WpfOrientation.Horizontal,
                Children = { new SymbolIcon { Symbol = SymbolRegular.Play24, FontSize = 14 }, new WpfTextBlock { Text = "起動", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center } },
            },
        };
        launch.Click += async (_, _) => await LaunchAsync(a, launch);

        var menu = new ContextMenu();
        var alias = new WpfMenuItem { Header = "メモを付ける…" };
        alias.Click += (_, _) => EditAlias(a);
        var remove = new WpfMenuItem { Header = "このアカウントを外す" };
        remove.Click += (_, _) =>
        {
            if (System.Windows.MessageBox.Show(Window.GetWindow(this), $"«{a.Name}» を一覧から外しますか？(Roblox のアカウント自体は消えません)", "Roblox",
                    System.Windows.MessageBoxButton.OKCancel, MessageBoxImage.Question) == System.Windows.MessageBoxResult.OK)
                RobloxAccounts.Remove(a);
        };
        // 並び替え(一覧の位置は、起動しても動かない)
        var index = RobloxAccounts.Items.ToList().IndexOf(a);
        var count = RobloxAccounts.Items.Count;
        var first = new WpfMenuItem { Header = "いちばん上へ", IsEnabled = index > 0 };
        first.Click += (_, _) => RobloxAccounts.MoveToEnd(a, top: true);
        var last = new WpfMenuItem { Header = "いちばん下へ", IsEnabled = index < count - 1 };
        last.Click += (_, _) => RobloxAccounts.MoveToEnd(a, top: false);
        menu.Items.Add(first);
        menu.Items.Add(last);
        menu.Items.Add(new Separator());
        menu.Items.Add(alias);
        menu.Items.Add(remove);
        var more = new WpfButton { Width = 34, Height = 34, Padding = new Thickness(0), Margin = new Thickness(6, 0, 0, 0), ContextMenu = menu,
            Content = new SymbolIcon { Symbol = SymbolRegular.MoreHorizontal24, FontSize = 15 } };
        more.Click += (_, _) => { menu.PlacementTarget = more; menu.IsOpen = true; };

        var right = new StackPanel { Orientation = WpfOrientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(launch);
        right.Children.Add(more);

        // 名前の左のつまみをドラッグして並べ替える(放した所の上・下に入る)
        var grip = new Border
        {
            Width = 22, Margin = new Thickness(0, 0, 6, 0), Background = System.Windows.Media.Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.SizeAll, ToolTip = "ドラッグして並べ替え",
            Child = new SymbolIcon { Symbol = SymbolRegular.ReOrderDotsVertical24, FontSize = 16, Opacity = 0.55, VerticalAlignment = VerticalAlignment.Center },
        };

        var dock = new DockPanel();
        DockPanel.SetDock(grip, Dock.Left);
        DockPanel.SetDock(avatar, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(grip);
        dock.Children.Add(avatar);
        dock.Children.Add(right);
        dock.Children.Add(names);
        var row = new Border
        {
            CornerRadius = new CornerRadius(12), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 8),
            Background = new SolidColorBrush(WpfColor.FromArgb(0x0F, 0xFF, 0xFF, 0xFF)), Child = dock, AllowDrop = true,
            BorderBrush = (System.Windows.Media.Brush)FindResource("AccentBrush"), BorderThickness = new Thickness(0),
        };
        AttachDrag(grip, row, a);
        return row;
    }

    // ---------- ドラッグで並べ替え ----------

    private const string DragFormat = "NekoRobloxAccount";

    private void AttachDrag(Border grip, Border row, RobloxAccount account)
    {
        System.Windows.Point? pressedAt = null;
        grip.PreviewMouseLeftButtonDown += (_, e) => pressedAt = e.GetPosition(this);
        grip.PreviewMouseLeftButtonUp += (_, _) => pressedAt = null;
        grip.PreviewMouseMove += (_, e) =>
        {
            if (pressedAt is not { } start || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) return;
            var now = e.GetPosition(this);
            if (Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance && Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance) return;
            pressedAt = null;
            row.Opacity = 0.45;   // つかんでいる行を薄く
            try { DragDrop.DoDragDrop(grip, new System.Windows.DataObject(DragFormat, account), System.Windows.DragDropEffects.Move); }
            finally { row.Opacity = 1; }
        };

        // 放す所: 行の上半分なら上に、下半分なら下に入る。入る所に線を出す
        bool After(System.Windows.DragEventArgs e) => e.GetPosition(row).Y > row.ActualHeight / 2;
        row.DragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DragFormat)) return;
            e.Effects = System.Windows.DragDropEffects.Move;
            row.BorderThickness = After(e) ? new Thickness(0, 0, 0, 2) : new Thickness(0, 2, 0, 0);
            e.Handled = true;
        };
        row.DragLeave += (_, _) => row.BorderThickness = new Thickness(0);
        row.Drop += (_, e) =>
        {
            row.BorderThickness = new Thickness(0);
            if (e.Data.GetData(DragFormat) is not RobloxAccount dragged || ReferenceEquals(dragged, account)) return;
            var list = RobloxAccounts.Items.ToList();
            var index = list.IndexOf(account) + (After(e) ? 1 : 0);
            if (list.IndexOf(dragged) < index) index--;   // 自分を抜いた後の位置
            RobloxAccounts.MoveTo(dragged, index);
        };
    }

    /// <summary>Roblox で名前を変えていたら、保存している名前を新しくする</summary>
    private async Task RefreshNamesAsync()
    {
        var items = RobloxAccounts.Items.ToList();
        if (items.Count == 0) return;
        var map = await RobloxApi.NamesAsync(items.Select(a => a.UserId));
        var changed = false;
        foreach (var a in items)
        {
            if (!map.TryGetValue(a.UserId, out var n)) continue;
            if (a.Name == n.Name && a.DisplayName == n.DisplayName) continue;
            a.Name = n.Name;
            a.DisplayName = n.DisplayName;
            changed = true;
        }
        if (changed) { RobloxAccounts.Save(); Render(); }
    }

    private async Task LoadHeadshotsAsync()
    {
        var need = RobloxAccounts.Items.Where(a => a.HeadshotUrl == null).ToList();
        if (need.Count == 0) return;
        var map = await RobloxApi.HeadshotsAsync(need.Select(a => a.UserId));
        foreach (var a in need) if (map.TryGetValue(a.UserId, out var u)) a.HeadshotUrl = u;
        Render();
    }

    private void EditAlias(RobloxAccount a)
    {
        var box = new System.Windows.Controls.TextBox { Text = a.Alias, Margin = new Thickness(0, 8, 0, 0), MaxLength = 30 };
        var ok = new WpfButton { Content = "保存", Width = 90, Height = 32, Style = (Style)FindResource("AccentButtonStyle"), IsDefault = true, Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        var win = new Window
        {
            Title = "メモ - " + a.Name, Width = 360, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Style = (Style)System.Windows.Application.Current.FindResource(typeof(Window)),
            Content = new StackPanel { Margin = new Thickness(18), Children = { new WpfTextBlock { Text = "メイン・サブ など、見分けるためのメモ" }, box, ok } },
        };
        ok.Click += (_, _) => { a.Alias = box.Text.Trim(); RobloxAccounts.Save(); win.Close(); };
        win.ShowDialog();
    }

    // ---------- 追加 ----------

    private async void AddLogin_Click(object sender, RoutedEventArgs e)
    {
        var win = new RobloxLoginWindow { Owner = Window.GetWindow(this) };
        if (win.ShowDialog() != true || win.Cookie == null) return;
        await AddCookieAsync(win.Cookie);
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        MoreMenu.PlacementTarget = (UIElement)sender;
        MoreMenu.IsOpen = true;
    }

    /// <summary>«ユーザー名:パスワード» を何行か貼ってもらい、1 つずつログイン画面を開いて追加する</summary>
    private async void AddBulk_Click(object sender, RoutedEventArgs e)
    {
        var box = new System.Windows.Controls.TextBox
        {
            Margin = new Thickness(0, 8, 0, 0), Height = 160, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
        };
        var ok = new WpfButton { Content = "ログインを始める", Height = 32, Padding = new Thickness(14, 0, 14, 0), Style = (Style)FindResource("AccentButtonStyle"), Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        var lines = new List<(string User, string Pass)>();
        var win = new Window
        {
            Title = "ユーザー名:パスワードでまとめて追加", Width = 480, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Style = (Style)System.Windows.Application.Current.FindResource(typeof(Window)),
            Content = new StackPanel
            {
                Margin = new Thickness(18),
                Children =
                {
                    new WpfTextBlock { Text = "1 行に 1 アカウントずつ «ユーザー名:パスワード» の形で貼り付けてください。", TextWrapping = TextWrapping.Wrap },
                    box,
                    new WpfTextBlock
                    {
                        Text = "1 つずつ Roblox のログイン画面が開いて、自動で入力します。ロボット確認や 2 段階認証は自分で済ませてください。パスワードは保存しません。一度にたくさんログインすると Roblox に止められることがあるので、数個ずつがおすすめです。",
                        TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Margin = new Thickness(0, 8, 0, 0),
                        Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                    },
                    ok,
                },
            },
        };
        ok.Click += (_, _) =>
        {
            foreach (var raw in box.Text.Split('\n'))
            {
                var line = raw.Trim();
                var colon = line.IndexOf(':');   // パスワードに «:» が入っていてもいいように、最初の «:» で分ける
                if (colon <= 0 || colon == line.Length - 1) continue;
                lines.Add((line[..colon].Trim(), line[(colon + 1)..]));
            }
            win.Close();
        };
        win.ShowDialog();
        box.Clear();
        if (lines.Count == 0) return;

        int added = 0, skipped = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            var (user, pass) = lines[i];
            var login = new RobloxLoginWindow(user, pass, $"{i + 1} / {lines.Count}") { Owner = Window.GetWindow(this) };
            var result = login.ShowDialog();
            if (result == true && login.Cookie != null)
            {
                try
                {
                    var acc = await RobloxApi.ValidateAsync(login.Cookie);
                    if (acc != null) { RobloxAccounts.AddOrUpdate(acc); added++; }
                    else skipped++;
                }
                catch { skipped++; }
            }
            else skipped++;
            if (login.StopAll) { skipped += lines.Count - i - 1; break; }
        }
        lines.Clear();
        ShowMessage($"{added} 個追加しました。" + (skipped > 0 ? $"{skipped} 個は追加していません(飛ばした・やめた・ログインできなかった)。" : ""), bad: added == 0);
        await LoadHeadshotsAsync();
    }

    private async void AddCookie_Click(object sender, RoutedEventArgs e)
    {
        var box = new System.Windows.Controls.PasswordBox { Margin = new Thickness(0, 8, 0, 0) };
        var ok = new WpfButton { Content = "追加", Width = 90, Height = 32, Style = (Style)FindResource("AccentButtonStyle"), IsDefault = true, Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        string? cookie = null;
        var win = new Window
        {
            Title = "Cookie で追加", Width = 440, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Style = (Style)System.Windows.Application.Current.FindResource(typeof(Window)),
            Content = new StackPanel
            {
                Margin = new Thickness(18),
                Children =
                {
                    new WpfTextBlock { Text = ".ROBLOSECURITY の値を貼り付けてください。", TextWrapping = TextWrapping.Wrap },
                    box, ok,
                },
            },
        };
        ok.Click += (_, _) => { cookie = box.Password; win.Close(); };
        win.ShowDialog();
        if (!string.IsNullOrWhiteSpace(cookie)) await AddCookieAsync(cookie);
    }

    private async Task AddCookieAsync(string cookie)
    {
        try
        {
            var acc = await RobloxApi.ValidateAsync(cookie);
            if (acc == null) { ShowMessage("ログインできませんでした。Cookie が古いか、間違っています。", bad: true); return; }
            RobloxAccounts.AddOrUpdate(acc);
            ShowMessage($"«{acc.Name}» を追加しました。");
            await LoadHeadshotsAsync();
        }
        catch (Exception ex) { ShowMessage("追加できませんでした: " + ex.Message, bad: true); }
    }

    private async void ImportRam_Click(object sender, RoutedEventArgs e)
    {
        var files = RobloxAccounts.FindAccountManagerFiles();
        string? path = files.OrderByDescending(f => File.GetLastWriteTime(f)).FirstOrDefault();
        if (path == null || files.Count > 1)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Roblox Account Manager の AccountData.json",
                Filter = "AccountData.json|AccountData.json|JSON|*.json",
                InitialDirectory = path != null ? System.IO.Path.GetDirectoryName(path) : null,
                FileName = "AccountData.json",
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            path = dialog.FileName;
        }
        try
        {
            var list = RobloxAccounts.ReadAccountManager(path);
            int ok = 0, expired = 0;
            foreach (var a in list)
            {
                // ログインが切れていないか確かめてから入れる(名前も新しくなる)
                var v = await RobloxApi.ValidateAsync(a.Cookie);
                if (v == null) { expired++; continue; }
                v.Alias = a.Alias;
                v.BrowserTrackerId = a.BrowserTrackerId;
                RobloxAccounts.AddOrUpdate(v);
                ok++;
            }
            ShowMessage($"{ok} 個読み込みました。" + (expired > 0 ? $"ログインが切れていた {expired} 個は読み込んでいません。" : ""), bad: ok == 0);
            await LoadHeadshotsAsync();
        }
        catch (Exception ex) { ShowMessage(ex.Message, bad: true); }
    }

    private async void CheckAll_Click(object sender, RoutedEventArgs e)
    {
        var bad = new List<string>();
        foreach (var a in RobloxAccounts.Items.ToList())
            if (await RobloxApi.ValidateAsync(a.Cookie) == null) bad.Add(a.Name);
        ShowMessage(bad.Count == 0 ? "全部ログインできています。" : $"ログインが切れています: {string.Join("、", bad)}(追加し直してください)", bad: bad.Count > 0);
    }

    // ---------- 起動 ----------

    private async Task LaunchAsync(RobloxAccount a, WpfButton button)
    {
        var place = RobloxApi.ParsePlaceId(PlaceBox.Text);
        if (PlaceBox.Text.Trim() != "" && place == 0) { ShowMessage("ゲームの URL かプレイス ID を読み取れませんでした。", bad: true); return; }
        var closesOld = RobloxMultiInstance.RobloxRunning() && !RobloxMultiInstance.Enabled;
        button.IsEnabled = false;
        try
        {
            await RobloxApi.LaunchAsync(a, place, JobBox.Text);
            ShowMessage($"«{a.Name}» で起動しています…" + (closesOld ? "(多重起動がオフなので、前の Roblox は閉じられます)" : ""));
        }
        catch (Exception ex) { ShowMessage(ex.Message, bad: true); }
        finally { button.IsEnabled = true; }
    }

    private void Place_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        _settings.Place = PlaceBox.Text;
        _settings.Job = JobBox.Text;
        _settings.Save();
        UpdatePlaceInfo();
    }

    private void UpdatePlaceInfo()
    {
        var id = RobloxApi.ParsePlaceId(PlaceBox.Text);
        PlaceInfoText.Text = PlaceBox.Text.Trim() == "" ? "空: ゲームを選ばずに開く"
            : id > 0 ? $"プレイス ID: {id}" : "読み取れません(https://www.roblox.com/games/… の URL か数字)";
    }

    // ---------- 多重起動 ----------

    private void Multi_Click(object sender, RoutedEventArgs e)
    {
        if (MultiSwitch.IsChecked == true)
        {
            if (!RobloxMultiInstance.Enable())
            {
                RobloxMultiInstance.EnableWhenRobloxCloses();
                ShowMessage("Roblox が起動しているので、今はまだオンにできません。Roblox を全部閉じたら自動でオンになります。");
            }
        }
        else RobloxMultiInstance.Disable();
        _settings.MultiInstance = RobloxMultiInstance.Enabled || RobloxMultiInstance.Pending;
        _settings.Save();
        UpdateMultiText();
    }

    private void UpdateMultiText()
    {
        MultiText.Text = RobloxMultiInstance.Enabled
            ? "オン: Roblox を何個でも同時に起動できます。NekoNoTe を閉じる(タスクトレイからも終了する)とオフに戻ります。"
            : RobloxMultiInstance.Pending
                ? "待っています: Roblox が起動しているので、全部閉じたら自動でオンになります。"
                : "オフ: Roblox は1個だけ。";
    }

    // ---------- メッセージ ----------

    private void ShowMessage(string msg, bool bad = false)
    {
        MessageText.Text = msg;
        MessageBar.Background = new SolidColorBrush(bad ? WpfColor.FromArgb(0x26, 0xFF, 0x8A, 0x5C) : WpfColor.FromArgb(0x1F, 0x60, 0xCD, 0xFF));
        MessageBar.BorderBrush = new SolidColorBrush(bad ? WpfColor.FromArgb(0x40, 0xFF, 0x8A, 0x5C) : WpfColor.FromArgb(0x33, 0x60, 0xCD, 0xFF));
        MessageBar.Visibility = Visibility.Visible;
        _messageTimer.Stop();
        if (!bad) _messageTimer.Start();
    }

    private void CloseMessage_Click(object sender, RoutedEventArgs e) => MessageBar.Visibility = Visibility.Collapsed;
}
