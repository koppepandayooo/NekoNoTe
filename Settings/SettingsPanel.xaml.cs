using System.Diagnostics;
using System.IO;
using System.Windows;
using NekoNoTe.Services;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NekoNoTe.Converter;
using NekoNoTe.Overlay;
using NekoNoTe.Updates;

namespace NekoNoTe.Settings;

public partial class SettingsPanel : System.Windows.Controls.UserControl
{
    private const string RepositoryUrl = "https://github.com/koppepandayooo/NekoNoTe";

    public sealed record MonitorItem(string Label, string DeviceName)
    {
        public override string ToString() => Label;   // 閉じている時の表示に使われる
    }
    public sealed record OptionItem(string Name, string Key)
    {
        public override string ToString() => Name;
    }

    private static readonly OptionItem[] Intensities =
    {
        new("震度1以上", "1"), new("震度2以上", "2"), new("震度3以上", "3"), new("震度4以上", "4"),
        new("震度5弱以上", "5-"), new("震度5強以上", "5+"), new("震度6弱以上", "6-"), new("震度6強以上", "6+"), new("震度7", "7"),
        // 地震情報と緊急地震速報の予報は通知しない(緊急地震速報の警報だけ通知する)
        new("通知しない(緊急地震速報の警報だけ)", "none"),
    };

    private static readonly OptionItem[] Corners =
    {
        new("右上", "TopRight"), new("左上", "TopLeft"), new("右下", "BottomRight"), new("左下", "BottomLeft"),
    };

    private static readonly OptionItem[] Sounds =
    {
        new("なし", "None"), new("チャイム(3音)", "Chime"), new("ポップ(短い2音)", "Beep"), new("ベル(きれいめ)", "Bell"),
        new("ソフト(やわらかい)", "Soft"), new("アラート(目立つ)", "Alert"), new("緊急(強い・すぐ気づく)", "Quake"),
    };

    private static readonly string[] Prefectures =
    {
        "北海道", "青森県", "岩手県", "宮城県", "秋田県", "山形県", "福島県", "茨城県", "栃木県", "群馬県", "埼玉県", "千葉県", "東京都", "神奈川県",
        "新潟県", "富山県", "石川県", "福井県", "山梨県", "長野県", "岐阜県", "静岡県", "愛知県", "三重県", "滋賀県", "京都府", "大阪府", "兵庫県",
        "奈良県", "和歌山県", "鳥取県", "島根県", "岡山県", "広島県", "山口県", "徳島県", "香川県", "愛媛県", "高知県", "福岡県", "佐賀県", "長崎県",
        "熊本県", "大分県", "宮崎県", "鹿児島県", "沖縄県",
    };

    private readonly DispatcherTimer _autoSave = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly bool _ready;

    /// <summary>背景の画像・ぼかし・暗さが変わった時</summary>
    public event Action? BackgroundChanged;

    private static AppSettings S => AppSettings.Current;
    private static App CurrentApp => (App)System.Windows.Application.Current;

    public SettingsPanel()
    {
        InitializeComponent();
        _autoSave.Tick += (_, _) => { _autoSave.Stop(); SaveAll(); };

        var monitors = System.Windows.Forms.Screen.AllScreens
            .Select((s, i) => new MonitorItem($"モニター{i + 1}: {s.Bounds.Width}x{s.Bounds.Height}{(s.Primary ? "(メイン)" : "")}", s.DeviceName))
            .ToList();
        MonitorCombo.ItemsSource = monitors;
        MonitorCombo.SelectedIndex = Math.Max(0, monitors.FindIndex(m => m.DeviceName == S.MonitorDeviceName));
        CornerCombo.ItemsSource = Corners;
        CornerCombo.SelectedItem = Corners.FirstOrDefault(o => o.Key == S.NotificationCorner) ?? Corners[0];
        DurationSlider.Value = S.NotificationDurationSeconds;
        SetSound(SoundCombo, S.NotificationSound, "Chime");
        SetSound(EewSoundCombo, S.EewSound, "Quake");
        VolumeSlider.Value = S.NotificationVolume * 100;

        StartupToggle.IsChecked = StartupRegistration.IsEnabled;
        CloseToTrayToggle.IsChecked = S.CloseToTray;
        UpdateCheckToggle.IsChecked = S.CheckUpdatesOnStartup;

        BlurSlider.Value = Math.Clamp(S.BackgroundBlur, 0, 100);
        DimSlider.Value = Math.Clamp(S.BackgroundDim, 0, 100);
        UpdateBackgroundPathText();

        SourceCombo.SelectedIndex = S.QuakeSource switch { "Direct" => 1, "Off" => 2, _ => 0 };
        WolfxToggle.IsChecked = S.UseWolfxEew;
        IntensityCombo.ItemsSource = Intensities;
        IntensityCombo.SelectedItem = Intensities.FirstOrDefault(o => o.Key == S.MinEarthquakeIntensity) ?? Intensities[2];
        AreaCombo.Items.Add("(設定しない)");
        foreach (var p in Prefectures) AreaCombo.Items.Add(p);
        AreaCombo.SelectedIndex = Math.Max(0, Array.IndexOf(Prefectures, S.AreaName) + 1);

        SilentToggle.IsChecked = S.Silent;
        SilentEewCheck.IsChecked = S.SilentAllowEewWarning;
        SilentEewCheck.IsEnabled = S.Silent;
        CurrentApp.SilentChanged += () => Dispatcher.BeginInvoke(() =>
        {
            SilentToggle.IsChecked = S.Silent;
            SilentEewCheck.IsEnabled = S.Silent;
        });
        BuildFeatureList();

        // 通知の読み上げ
        VoiceModeCombo.SelectedItem = VoiceModeCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == S.VoiceMode) ?? VoiceModeCombo.Items[0];
        var windowsVoices = WindowsTts.Voices();
        WindowsVoiceCombo.ItemsSource = windowsVoices;
        WindowsVoiceCombo.SelectedItem = windowsVoices.FirstOrDefault(v => v == S.WindowsVoiceName) ?? windowsVoices.FirstOrDefault(v => v.Contains("Haruka")) ?? windowsVoices.FirstOrDefault();
        UpdateVoiceUi();

        DataPathText.Text = AppSettings.DataDir;
        VersionText.Text = "NekoNoTe v" + UpdateService.CurrentVersion.ToString(3);

        // ファイアウォールの確認は、地震のカードが見えた時に(カードは «通知・オーバーレイ» のタブにある)
        QuakeSettingsCard.IsVisibleChanged += async (_, _) =>
        {
            if (!IsVisible) return;
            var blocked = await Task.Run(FirewallCheck.IsBlocked);
            FirewallText.Visibility = blocked ? Visibility.Visible : Visibility.Collapsed;
        };
        _ready = true;
    }

    private void ScheduleSave()
    {
        if (!_ready) return;
        _autoSave.Stop();
        _autoSave.Start();
    }

    private void SaveAll()
    {
        S.MonitorDeviceName = (MonitorCombo.SelectedItem as MonitorItem)?.DeviceName;
        S.NotificationCorner = (CornerCombo.SelectedItem as OptionItem)?.Key ?? S.NotificationCorner;
        S.NotificationDurationSeconds = (int)DurationSlider.Value;
        S.NotificationSound = (SoundCombo.SelectedItem as OptionItem)?.Key ?? S.NotificationSound;
        S.EewSound = (EewSoundCombo.SelectedItem as OptionItem)?.Key ?? S.EewSound;
        S.NotificationVolume = VolumeSlider.Value / 100;
        S.CloseToTray = CloseToTrayToggle.IsChecked == true;
        S.CheckUpdatesOnStartup = UpdateCheckToggle.IsChecked == true;
        S.MinEarthquakeIntensity = (IntensityCombo.SelectedItem as OptionItem)?.Key ?? S.MinEarthquakeIntensity;
        S.AreaName = AreaCombo.SelectedIndex > 0 ? Prefectures[AreaCombo.SelectedIndex - 1] : "";
        S.Save();
        ShowSavedFeedback();
        NekoNoTe.Overlay.OverlayManager.Instance.Place();   // 出すモニターが変わったかもしれない
    }

    private void ShowSavedFeedback()
    {
        SavedText.Visibility = Visibility.Visible;
        SavedText.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(300));
            fadeOut.Completed += (_, _) => SavedText.Visibility = Visibility.Collapsed;
            SavedText.BeginAnimation(OpacityProperty, fadeOut);
        };
        timer.Start();
    }

    private void Setting_SelectionChanged(object sender, SelectionChangedEventArgs e) => ScheduleSave();
    private void Setting_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => ScheduleSave();
    private void Option_Click(object sender, RoutedEventArgs e) => ScheduleSave();

    private void SoundCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ScheduleSave();
        // 選んだ音を鳴らしてみる(通知音・警報音のどちらでも)
        if (!_ready || sender is not System.Windows.Controls.ComboBox { SelectedItem: OptionItem sound }) return;
        NotificationSoundPlayer.StopFile();   // 長いファイルを試している途中で、ほかの音を選んだ
        NotificationSoundPlayer.Play(sound.Key, VolumeSlider.Value / 100);
    }

    /// <summary>音の一覧を入れて、key の音を選ぶ。自分で選んだファイルなら、一覧の最後に足す</summary>
    private static void SetSound(System.Windows.Controls.ComboBox combo, string key, string defaultKey)
    {
        var items = Sounds.ToList();
        if (NotificationSoundPlayer.FilePath(key) is { } path)
            items.Add(new OptionItem($"{(File.Exists(path) ? "ファイル" : "見つかりません")}: {SoundFileImporter.DisplayName(path)}", key));
        combo.ItemsSource = items;
        combo.SelectedItem = items.FirstOrDefault(o => o.Key == key) ?? items.First(o => o.Key == defaultKey);
    }

    private async void ChooseSound_Click(object sender, RoutedEventArgs e)
    {
        var eew = ReferenceEquals(sender, ChooseEewSoundButton);
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = eew ? "緊急地震速報・津波の音を選択" : "通知音を選択",
            Filter = SoundFileImporter.DialogFilter,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        // 動画から音を取り出すのは少しかかるので、終わるまでボタンを押せないようにする
        ChooseSoundButton.IsEnabled = ChooseEewSoundButton.IsEnabled = false;
        string? key;
        try
        {
            key = await SoundFileImporter.ImportAsync(dialog.FileName,
                (SoundCombo.SelectedItem as OptionItem)?.Key, (EewSoundCombo.SelectedItem as OptionItem)?.Key);
        }
        finally
        {
            ChooseSoundButton.IsEnabled = ChooseEewSoundButton.IsEnabled = true;
        }
        if (key is null)
        {
            var hint = FfmpegConverter.FindFfmpeg() is null ? "\nWindows だけでは読めない形式かもしれません。ファイル変換に使う ffmpeg を入れると、読める形式が増えます。" : "";
            System.Windows.MessageBox.Show(Window.GetWindow(this)!, "このファイルから音を読み込めませんでした。音が入っているか確かめてください。" + hint, "NekoNoTe");
            return;
        }
        SetSound(eew ? EewSoundCombo : SoundCombo, key, eew ? "Quake" : "Chime");   // 選ぶと、鳴らして保存もする
    }

    private void Source_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        S.QuakeSource = (SourceCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "Auto";
        S.Save();
        ShowSavedFeedback();
        CurrentApp.RestartQuakeService();
    }

    private void Silent_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        S.SilentAllowEewWarning = SilentEewCheck.IsChecked == true;
        SilentEewCheck.IsEnabled = SilentToggle.IsChecked == true;
        CurrentApp.SetSilent(SilentToggle.IsChecked == true);   // 保存もする
        ShowSavedFeedback();
    }

    /// <summary>使う機能のスイッチ(初めての起動で選んだ物を、ここで変えられる)</summary>
    internal void BuildFeatureList()
    {
        FeatureList.Children.Clear();
        foreach (var f in Features.All)
        {
            var toggle = new Wpf.Ui.Controls.ToggleSwitch { IsChecked = Features.IsOn(f.Key), VerticalAlignment = VerticalAlignment.Center };
            var key = f.Key;
            toggle.Click += (_, _) =>
            {
                Features.Set(key, toggle.IsChecked == true);
                CurrentApp.ApplyFeatures();
                ShowSavedFeedback();
            };
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = f.Name, FontSize = 13.5 });
            text.Children.Add(new TextBlock { Text = f.Description, Style = (Style)FindResource("NoteTextStyle"), Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            DockPanel.SetDock(toggle, Dock.Right);
            row.Children.Add(toggle);
            var icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = f.Icon, FontSize = 16, Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);
            row.Children.Add(text);
            FeatureList.Children.Add(row);
        }
    }

    private void UpdateVoiceUi()
    {
        var mode = VoiceAnnouncer.Instance.Mode;
        WindowsVoiceCombo.Visibility = mode == VoiceMode.Windows ? Visibility.Visible : Visibility.Collapsed;
        VoiceTestButton.IsEnabled = mode != VoiceMode.Off;
        VoiceNoteText.Text = mode switch
        {
            VoiceMode.Zundamon => VoiceAnnouncer.HasZundamonClips
                ? "通知音のあとに内容をしゃべります(音量は上の «音量»)。声: VOICEVOX:ずんだもん(前もって作った声をつないでいます。一覧にない震源の名前は飛ばします)"
                : "ずんだもんの声のファイルが見つかりません(インストールし直してください)",
            VoiceMode.Windows => "通知音のあとに内容をしゃべります(音量は上の «音量»)。Windows に入っている声を使います",
            _ => "通知の内容はしゃべりません",
        };
    }

    private void VoiceMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || VoiceModeCombo.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        S.VoiceMode = tag;
        S.Save();
        VoiceAnnouncer.Instance.WindowsVoice = WindowsVoiceCombo.SelectedItem as string;
        VoiceAnnouncer.Instance.SetMode(Enum.TryParse<VoiceMode>(tag, out var mode) ? mode : VoiceMode.Off);
        UpdateVoiceUi();
        ShowSavedFeedback();
    }

    private void WindowsVoice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || WindowsVoiceCombo.SelectedItem is not string name) return;
        S.WindowsVoiceName = name;
        S.Save();
        VoiceAnnouncer.Instance.WindowsVoice = name;
        ShowSavedFeedback();
    }

    private void VoiceTest_Click(object sender, RoutedEventArgs e) => VoiceAnnouncer.Instance.Speak(VoiceText.Test);

    private void Wolfx_Click(object sender, RoutedEventArgs e)
    {
        S.UseWolfxEew = WolfxToggle.IsChecked == true;
        S.Save();
        ShowSavedFeedback();
        CurrentApp.ApplyWolfxSetting();
    }

    private void Startup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            StartupRegistration.Set(StartupToggle.IsChecked == true);
            ErrorText.Visibility = Visibility.Collapsed;
            ShowSavedFeedback();
        }
        catch (Exception ex)
        {
            StartupToggle.IsChecked = StartupRegistration.IsEnabled;
            ErrorText.Text = "変更できませんでした: " + ex.Message;
            ErrorText.Visibility = Visibility.Visible;
        }
    }

    // ---------- テスト ----------

    /// <summary>まだ保存されていない変更も反映して試す</summary>
    private void SaveBeforeTest()
    {
        _autoSave.Stop();
        SaveAll();
    }

    private void TestNotification_Click(object sender, RoutedEventArgs e)
    {
        SaveBeforeTest();
        CurrentApp.ShowTestNotification();
    }

    private void TestEew_Click(object sender, RoutedEventArgs e)
    {
        SaveBeforeTest();
        CurrentApp.ShowTestEew();
    }

    // ---------- 背景 ----------

    private void UpdateBackgroundPathText() =>
        BackgroundPathText.Text = string.IsNullOrEmpty(S.BackgroundImagePath) ? "未設定" : Path.GetFileName(S.BackgroundImagePath);

    private void Background_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        S.BackgroundBlur = BlurSlider.Value;
        S.BackgroundDim = DimSlider.Value;
        BackgroundChanged?.Invoke();
        ScheduleSave();
    }

    private void ChooseBackground_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "背景画像を選択",
            Filter = "画像ファイル|*.png;*.jpg;*.jpeg;*.bmp;*.webp|すべてのファイル|*.*",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        SetBackground(dialog.FileName);
    }

    private void ClearBackground_Click(object sender, RoutedEventArgs e) => SetBackground(null);

    private void SetBackground(string? path)
    {
        S.BackgroundImagePath = path;
        UpdateBackgroundPathText();
        BackgroundChanged?.Invoke();
        S.Save();
        ShowSavedFeedback();
    }

    // ---------- データ・このアプリについて ----------

    private void OpenData_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppSettings.DataDir);
        Open(AppSettings.DataDir);
    }

    private void GitHub_Click(object sender, RoutedEventArgs e) => Open(RepositoryUrl);
    private void License_Click(object sender, RoutedEventArgs e) => Open(RepositoryUrl + "/blob/main/LICENSE");

    private static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
    }
}
