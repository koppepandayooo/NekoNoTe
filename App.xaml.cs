using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Windows;
using NekoNoTe.Models;
using NekoNoTe.Overlay;
using NekoNoTe.Roblox;
using NekoNoTe.Services;
using NekoNoTe.Settings;
using Forms = System.Windows.Forms;

namespace NekoNoTe;

public partial class App : System.Windows.Application
{
    public const string BackgroundArgument = "--background";

    private Mutex? _single;
    private MainWindow _mainWindow = null!;
    private Forms.NotifyIcon? _tray;
    private AlertHistoryStore _history = null!;
    private AlertStateStore _stateStore = null!;
    private NotificationManager _notifications = null!;
    private P2pQuakeService _quake = null!;
    private WolfxEewService _wolfx = null!;
    private readonly HashSet<DateTimeOffset> _notifiedEarthquakeTimes = new();

    /// <summary>本当に終わる時(トレイに隠さない)</summary>
    public bool IsExiting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 画面の見た目だけを確かめるテスト用。別のプログラムが App と画面を自分で作るので、
        // ここでは何も始めない(通信・トレイ・二重起動の確認をしない)
        if (Environment.GetCommandLineArgs().Contains("--ui-test")) return;
        _single = new Mutex(true, "NekoNoTe.SingleInstance", out var first);
        if (!first)
        {
            System.Windows.MessageBox.Show("NekoNoTe はもう起動しています。", "NekoNoTe");
            Shutdown();
            return;
        }
        NekoNoTe.Behaviors.Motion.Init();

        // 初めての起動(か、この機能ができる前から使っていた)か、アップデートで機能が増えたあとなら、使う機能を選んでもらう。
        // Windows の起動時に裏で立ち上がった時は聞かない(次に画面を出した時に聞く)
        var background = e.Args.Contains(BackgroundArgument);
        if (Features.ShouldAsk && !background)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            new FeaturePickerWindow().ShowDialog();
        }

        if (Features.IsOn(Features.Roblox)) RobloxPanel.ApplyStartupSettings();
        if (Features.IsOn(Features.LanShare)) NekoNoTe.LanShare.LanSharePanel.ApplyStartupSettings();

        _history = new AlertHistoryStore();
        _stateStore = new AlertStateStore();
        var voice = VoiceAnnouncer.Instance;
        voice.Volume = () => AppSettings.Current.NotificationVolume;
        voice.WindowsVoice = AppSettings.Current.WindowsVoiceName;
        voice.SetMode(Enum.TryParse<VoiceMode>(AppSettings.Current.VoiceMode, out var mode) ? mode : VoiceMode.Off);
        _notifications = new NotificationManager(
            () => Forms.Screen.AllScreens.FirstOrDefault(x => x.DeviceName == AppSettings.Current.MonitorDeviceName) ?? Forms.Screen.PrimaryScreen!,
            () => AppSettings.Current.NotificationDurationSeconds,
            () => Enum.TryParse<NotificationCorner>(AppSettings.Current.NotificationCorner, out var corner) ? corner : NotificationCorner.TopRight,
            () => AppSettings.Current.NotificationSound, () => AppSettings.Current.NotificationVolume, () => AppSettings.Current.EewSound);

        _mainWindow = new MainWindow(_history);
        CreateTray();

        // 作業中に Windows の確認が出ないよう、受信を始める前に初回の確認を済ませる
        _quake = new P2pQuakeService(AppSettings.Current);
        _quake.AlertReceived += alert => Dispatcher.Invoke(() => HandleNewAlert(alert, notify: true));
        _quake.EewRevised += alert => Dispatcher.Invoke(() => ReviseEew(alert));
        _quake.StatusChanged += (connected, text) => Dispatcher.Invoke(() =>
        {
            _mainWindow.SetQuakeStatus(connected, text);
            OverlayManager.Instance.SetQuakeConnected(connected);
        });
        _quake.TsunamiCleared += () => Dispatcher.Invoke(() => OverlayManager.Instance.ClearTsunami());
        _wolfx = new WolfxEewService(AppSettings.Current);
        _wolfx.AlertReceived += alert => Dispatcher.Invoke(() => HandleNewAlert(alert, notify: true));
        _wolfx.EewRevised += alert => Dispatcher.Invoke(() => ReviseEew(alert));
        // 続報をすべて、オーバーレイのライブ表示に渡す
        _wolfx.LiveUpdated += live => Dispatcher.Invoke(() => OverlayManager.Instance.OnEewLive(live));
        if (Features.IsOn(Features.Earthquake))
        {
            _quake.Start();
            ApplyWolfxSetting();
            _ = CatchUpSinceLastRunAsync();
        }
        _mainWindow.ApplyFeatures();

        if (!background)
        {
            _mainWindow.Show();
            if (Features.IsOn(Features.Earthquake)) _ = PrimeNetworkAsync();
        }
    }

    /// <summary>
    /// 使う機能を変えた時(設定の «使う機能»)。タブを出す・隠すのと、裏の仕事を始める・止める
    /// </summary>
    public void ApplyFeatures()
    {
        _mainWindow.ApplyFeatures();
        if (Features.IsOn(Features.Earthquake))
        {
            _quake.Stop();
            _quake.Start();
            ApplyWolfxSetting();
        }
        else
        {
            _quake.Stop();
            _wolfx.Stop();
        }
        var lan = NekoNoTe.LanShare.LanShareService.Instance;
        if (!Features.IsOn(Features.LanShare) && lan.Enabled)
        {
            // 止めるが、LAN 共有の «オン» の設定は残す(機能を戻した時に、またオンで始まる)
            lan.SetEnabled(false);
            lan.Settings.Enabled = true;
            lan.Settings.Save();
        }
        else if (Features.IsOn(Features.LanShare)) NekoNoTe.LanShare.LanSharePanel.ApplyStartupSettings();
        if (!Features.IsOn(Features.Recorder)) NekoNoTe.Recorder.RecorderService.Instance?.Dispose();   // キーの受け取りも止める
    }

    /// <summary>通知を出さないモード(タスクトレイのメニューと設定から)</summary>
    public void SetSilent(bool silent)
    {
        AppSettings.Current.Silent = silent;
        AppSettings.Current.Save();
        UpdateTrayText();
        SilentChanged?.Invoke();
    }

    public event Action? SilentChanged;

    /// <summary>通知を出さないモードで、この通知を止めるか</summary>
    private static bool Muted(AlertInfo alert)
    {
        var s = AppSettings.Current;
        if (!s.Silent) return false;
        var isEewWarning = alert.Kind == AlertKind.EewWarning && !alert.IsEewForecast && alert.CancelsAlertId is null;
        return !(s.SilentAllowEewWarning && isEewWarning);
    }

    /// <summary>
    /// Windows のファイアウォールの確認は、初めて待ち受けた時に出る。
    /// 親を途中で引き継いだ時(作業中やゲーム中)に出ないよう、初回の起動で一度だけ待ち受けて済ませておく
    /// </summary>
    private async Task PrimeNetworkAsync()
    {
        var settings = AppSettings.Current;
        if (settings.NetworkPrimed) return;
        System.Windows.MessageBox.Show(_mainWindow,
            "地震情報を同じネットワークの PC と共有するために、このあと Windows の確認が出ることがあります。\n«プライベート ネットワーク» にチェックを入れて許可してください。",
            "NekoNoTe", MessageBoxButton.OK, MessageBoxImage.Information);
        var relay = QuakeLanRelay.Instance;
        var alreadyOn = relay.Enabled;
        if (alreadyOn || relay.SetEnabled(true))
        {
            settings.NetworkPrimed = true;
            settings.Save();
            if (!alreadyOn)
            {
                await Task.Delay(TimeSpan.FromSeconds(3));
                // この間に親になっていたら止めない
                if (!_quake.IsHosting) relay.SetEnabled(false);
            }
        }
    }

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("開く", null, (_, _) => ShowMainWindow());
        // ゲーム中などに、すぐ通知を止められるように
        _silentItem = new Forms.ToolStripMenuItem("通知を出さない") { CheckOnClick = true, Checked = AppSettings.Current.Silent };
        _silentItem.Click += (_, _) => SetSilent(_silentItem.Checked);
        menu.Items.Add(_silentItem);
        menu.Items.Add("終了", null, (_, _) => ExitApplication());
        _tray = new Forms.NotifyIcon
        {
            Icon = Environment.ProcessPath is { } exe ? Icon.ExtractAssociatedIcon(exe) : SystemIcons.Application,
            Text = "NekoNoTe",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.MouseDoubleClick += (_, _) => ShowMainWindow();
        UpdateTrayText();
    }

    private Forms.ToolStripMenuItem? _silentItem;

    private void UpdateTrayText()
    {
        if (_tray == null) return;
        var silent = AppSettings.Current.Silent;
        _tray.Text = silent ? "NekoNoTe(通知を出さない)" : "NekoNoTe";
        if (_silentItem != null) _silentItem.Checked = silent;
    }

    private bool _pickingFeatures;

    private void ShowMainWindow()
    {
        if (_pickingFeatures) return;   // 使う機能の窓を出している間に、またトレイから開かれた
        // Windows の起動時に裏で立ち上がって、まだ使う機能を選んでいない(かアップデートで機能が増えた)なら、ここで聞く
        if (Features.ShouldAsk)
        {
            _pickingFeatures = true;
            try { new FeaturePickerWindow().ShowDialog(); }
            finally { _pickingFeatures = false; }
            ApplyFeatures();
            _mainWindow.SettingsPanel.BuildFeatureList();   // 設定のスイッチも、選んだ内容に合わせる
        }
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized) _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }

    public void ExitApplication()
    {
        IsExiting = true;
        _quake?.Stop();
        _wolfx?.Stop();
        NekoNoTe.Recorder.RecorderService.Instance?.Dispose();   // 録音中のファイルを閉じて、キーフックを外す
        NekoNoTe.Converter.FfmpegConverter.KillRunning();   // 変換中の ffmpeg を止める
        OverlayManager.Instance.CloseAll();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }
        Shutdown();
    }

    /// <summary>受信方法を変えた時に、つなぎ直す</summary>
    public void RestartQuakeService()
    {
        _quake.Stop();
        _quake.Start();
        ApplyWolfxSetting();
    }

    /// <summary>Wolfx への接続を設定に合わせる(«受信しない» の時はつながない)。PC ごとに 1 本だけ直接つなぐ</summary>
    public void ApplyWolfxSetting()
    {
        var s = AppSettings.Current;
        if (s.UseWolfxEew && s.QuakeSource != "Off") _wolfx.Start();
        else _wolfx.Stop();
    }

    public void ShowTestNotification()
    {
        _notifications.Show(new AlertInfo
        {
            Id = "test:" + Guid.NewGuid(),
            Kind = AlertKind.Earthquake,
            Title = "通知のテスト",
            Body = "地震が起きると、ここにお知らせが出ます。",
            ReportedAt = DateTimeOffset.Now,
        });
    }

    /// <summary>緊急地震速報の見え方を試す(履歴には入れない)</summary>
    public void ShowTestEew()
    {
        var alert = TestAlertFactory.CreateGreatEastJapanEew(arrivalSeconds: 15);
        _notifications.Show(alert);
        _mainWindow.ShowTestAlert(alert);
    }

    /// <summary>
    /// もう一覧にある緊急地震速報を、続報(2 報目以降)や別の受信元の報の内容にする。通知や音は出し直さない。
    /// P2P地震情報の方にだけある主要動の到達時刻は、表示中のポップアップとオーバーレイにも足す
    /// </summary>
    private void ReviseEew(AlertInfo alert)
    {
        var revised = _history.Update(alert.Id, a => a.RevisedBy(alert));
        if (revised is not { } r || r.Old.Detail?.ArrivalTime is not null || alert.Detail?.ArrivalTime is not { } arrival) return;
        _notifications.UpdateArrival(alert.Id, arrival);
        OverlayManager.Instance.OnEewAlert(alert);
    }

    private void HandleNewAlert(AlertInfo alert, bool notify)
    {
        if (!_stateStore.IsNew(alert.Id))
        {
            // 同じ緊急地震速報が Wolfx と P2P地震情報の両方から届く。先に出した方を、新しい内容にする
            if (alert.Kind == AlertKind.EewWarning && alert.CancelsAlertId is null)
            {
                ReviseEew(alert);
                if (alert.Detail?.ArrivalTime is not null) OverlayManager.Instance.OnEewAlert(alert);   // オーバーレイのライブ表示にも到達予想を足す
            }
            return;
        }
        _stateStore.MarkSeen(alert.Id);

        // 取消報は別件として積まず、元の緊急地震速報を «取消» に置き換える。予報だけ出ていた時は予報を取り消す
        if (alert.CancelsAlertId is { } cancelledId)
        {
            var cancelled = _history.MarkCancelled(cancelledId);
            if (cancelled is null && cancelledId.StartsWith("eew:", StringComparison.Ordinal))
                cancelled = _history.MarkCancelled("eew-forecast:" + cancelledId["eew:".Length..]);
            if (cancelled is not null && notify && !Muted(alert)) _notifications.Show(alert);
            if (cancelledId.StartsWith("eew:", StringComparison.Ordinal)) OverlayManager.Instance.CancelEew(cancelledId["eew:".Length..]);
            return;
        }

        // 警報が出たら、同じ地震の予報は一覧から外す(警報に置き換わる)
        if (alert.Id.StartsWith("eew:", StringComparison.Ordinal))
            _history.Remove("eew-forecast:" + alert.Id["eew:".Length..]);

        // 地震情報が届いたら、同じ地震の予報は一覧から外す(揺れた後の確かな情報に置き換わる)
        _history.RemoveForecastsFor(alert);

        _history.Add(alert);

        // 同じ地震の 2 回目以降の更新や、起動していなかった間の分は、一覧にだけ入れる
        var alreadyNotified = alert.Kind == AlertKind.Earthquake && _notifiedEarthquakeTimes.Contains(alert.ReportedAt);
        // 同じ地震の続報(震度速報 → 震源・震度情報)は鳴らし直さないが、通知がまだ出ていれば中身を新しくする
        if (notify && alreadyNotified && alert.ShouldNotify) _notifications.UpdateIfShown(alert);
        // 地震のオーバーレイ(緊急地震速報のライブ表示・震度分布の地図・津波の帯)。オンにした部品だけ出る
        if (notify && alert.ShouldNotify && !alreadyNotified)
        {
            if (alert.Kind == AlertKind.EewWarning) OverlayManager.Instance.OnEewAlert(alert);
            else if (alert.Kind == AlertKind.Earthquake) OverlayManager.Instance.ShowQuakeMap(alert);
            else if (alert.Kind == AlertKind.Tsunami) OverlayManager.Instance.SetTsunami(alert);
        }

        // 通知を出さないモードの時は、地震の一覧に入れるだけ(音も鳴らさず、タブも切り替えない)
        if (notify && alert.ShouldNotify && !alreadyNotified && Muted(alert))
        {
            if (alert.Kind == AlertKind.Earthquake) _notifiedEarthquakeTimes.Add(alert.ReportedAt);
            return;
        }
        if (notify && alert.ShouldNotify && !alreadyNotified)
        {
            if (alert.Kind is AlertKind.Earthquake or AlertKind.EewWarning) _mainWindow.ShowRealtimeAlert(alert);
            _notifications.Show(alert);
            if (alert.Kind == AlertKind.Earthquake) _notifiedEarthquakeTimes.Add(alert.ReportedAt);
        }
    }

    private async Task CatchUpSinceLastRunAsync()
    {
        var since = _history.Items
            .Where(a => a.Kind is AlertKind.Earthquake or AlertKind.EewWarning or AlertKind.Tsunami)
            .Select(a => a.ReportedAt)
            .DefaultIfEmpty(DateTimeOffset.Now.AddDays(-7))
            .Max();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            foreach (var alert in await _quake.FetchMissedSinceStartupAsync(since, cts.Token))
                HandleNewAlert(alert, notify: false);
        }
        catch (OperationCanceledException) { }   // 次の起動の時に取り直す
    }

    /// <summary>インストーラーを裏で動かして自分は終わる(入れ終わるとインストーラーが NekoNoTe を起動する)</summary>
    public void RunInstallerAndExit(string installer)
    {
        Process.Start(new ProcessStartInfo(installer, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /FORCECLOSEAPPLICATIONS") { UseShellExecute = true });
        ExitApplication();
    }
}
