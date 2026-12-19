using NekoNoTe.Models;

namespace NekoNoTe.Overlay;

/// <summary>
/// 通知オーバーレイを指定コーナーに縦積みで表示・管理する。
/// 決まりごと:
/// ・同じ地震の緊急地震速報(予報 → 警報 → 取り消し)は、別の通知を積まずに、出ている通知の中身を差し替える。
///   地震情報も、同じ地震の続報(震度速報 → 震源・震度情報)が出ている間に届いたら差し替える。
/// ・積むのは、同じ画面・同じ角に出ている通知だけで数える(テストの通知も同じ列に並ぶ)。
/// ・消える途中の通知は数えない(新しい通知が空いた所に入る)。
/// ・出せるのは <see cref="MaxVisible"/> 件まで。あふれたら、大事でない古い物から早めに消す。
/// </summary>
public sealed class NotificationManager
{
    private const int Gap = -16; // 通知ウィンドウは影のために外側へ余白(14px)を持つので、その分詰める
    private const int CriticalRepeatCount = 3;
    private const int MaxVisible = 4;

    private readonly List<NotificationWindow> _active = new();
    private readonly Func<System.Windows.Forms.Screen> _screenProvider;
    private readonly Func<int> _durationSecondsProvider;
    private readonly Func<NotificationCorner> _cornerProvider;
    private readonly Func<string> _soundProvider;
    private readonly Func<string>? _eewSoundProvider;
    private readonly Func<double> _volumeProvider;

    public NotificationManager(
        Func<System.Windows.Forms.Screen> screenProvider,
        Func<int> durationSecondsProvider,
        Func<NotificationCorner> cornerProvider,
        Func<string> soundProvider,
        Func<double> volumeProvider,
        Func<string>? eewSoundProvider = null)
    {
        _eewSoundProvider = eewSoundProvider;
        _screenProvider = screenProvider;
        _durationSecondsProvider = durationSecondsProvider;
        _cornerProvider = cornerProvider;
        _soundProvider = soundProvider;
        _volumeProvider = volumeProvider;
    }

    /// <summary>
    /// 同じ出来事かを見分ける鍵。緊急地震速報は予報・警報・取り消しを同じ地震(EventID)でまとめる。
    /// 地震情報は発生時刻(分まで)でまとめる。ほかは Id そのもの
    /// </summary>
    public static string GroupKey(AlertInfo alert)
    {
        var id = alert.Id;
        foreach (var prefix in new[] { "eew-forecast:", "eew-cancel:", "eew:" })
        {
            if (id.StartsWith(prefix, StringComparison.Ordinal)) return "eew:" + id[prefix.Length..];
        }
        if (alert.Kind == AlertKind.Earthquake && id.StartsWith("quake:", StringComparison.Ordinal)) return $"quake-at:{alert.ReportedAt.UtcDateTime:yyyyMMddHHmm}";
        return id;
    }

    /// <summary>通知を出す。同じ出来事の通知が出ていれば、それを差し替える</summary>
    public void Show(AlertInfo alert, System.Windows.Forms.Screen? screenOverride = null)
    {
        var voice = NekoNoTe.Services.VoiceAnnouncer.Instance;
        // 読み上げる時は、大事な通知でも通知音は 1 回にして、すぐしゃべる
        var repeatCount = alert.IsCritical && !alert.IsCancelled && !voice.Enabled ? CriticalRepeatCount : 1;
        if (!UpdateIfShown(alert))
        {
            var screen = screenOverride ?? _screenProvider();
            var corner = _cornerProvider();
            var window = new NotificationWindow(alert, _durationSecondsProvider()) { GroupKey = GroupKey(alert) };

            window.Closed += (_, _) =>
            {
                _active.Remove(window);
                Reflow();
            };
            window.HeightChanged += Reflow;
            window.LeavingStarted += Reflow;   // 消え始めたら、下の通知を詰める

            var offset = Column(screen, corner).Sum(w => w.PhysicalHeight + Gap);
            _active.Add(window);
            window.ShowOn(screen, corner, offset);
            TrimOverflow(screen, corner);
        }

        // 緊急地震速報(予報・警報)と津波は、ほかの通知と別の «警報級» の音(取り消しはいつもの音)
        var isEew = alert.Kind is AlertKind.EewWarning or AlertKind.Tsunami && !alert.IsCancelled && alert.CancelsAlertId is null;
        var useEewSound = isEew && _eewSoundProvider is not null;
        var fallback = useEewSound ? "Quake" : "Chime";   // 自分で選んだファイルが無い・鳴らせない時の音
        var sound = NotificationSoundPlayer.OrFallback(useEewSound ? _eewSoundProvider!() : _soundProvider(), fallback);
        NotificationSoundPlayer.PlayRepeated(sound, _volumeProvider(), repeatCount, fallback);
        // 通知音のあとに読み上げる(音の余韻の終わりは待たない。長い音でも 2 秒まで)
        var length = NotificationSoundPlayer.Length(sound);
        voice.SpeakFor(alert, length <= TimeSpan.Zero ? TimeSpan.Zero : TimeSpan.FromMilliseconds(Math.Clamp(length.TotalMilliseconds - 400, 300, 2000)));
    }

    /// <summary>同じ出来事の通知が出ていれば中身を差し替えて true(音は鳴らさない)。出ていなければ何もしないで false</summary>
    public bool UpdateIfShown(AlertInfo alert)
    {
        var key = GroupKey(alert);
        var shown = _active.LastOrDefault(w => w.GroupKey == key && !w.IsLeaving);
        if (shown is null) return false;
        shown.UpdateAlert(alert);
        return true;
    }

    /// <summary>表示中の緊急地震速報に、あとから分かった主要動の到達時刻を足してカウントダウンを出す</summary>
    public void UpdateArrival(string alertId, DateTimeOffset arrival)
    {
        foreach (var window in _active.Where(w => w.AlertId == alertId).ToList())
        {
            window.StartCountdown(arrival);
        }
    }

    /// <summary>同じ画面・同じ角に出ていて、消える途中でない通知(古い順)</summary>
    private IEnumerable<NotificationWindow> Column(System.Windows.Forms.Screen screen, NotificationCorner corner) =>
        _active.Where(w => !w.IsLeaving && w.Corner == corner && w.ScreenName == screen.DeviceName);

    /// <summary>出しすぎたら、大事でない古い物から消す(大事な物しかなければ、古い物から)</summary>
    private void TrimOverflow(System.Windows.Forms.Screen screen, NotificationCorner corner)
    {
        var column = Column(screen, corner).ToList();
        var excess = column.Count - MaxVisible;
        if (excess <= 0) return;
        foreach (var w in column.Where(w => !w.IsCritical).Concat(column.Where(w => w.IsCritical)).Take(excess).ToList())
        {
            w.Dismiss();
        }
    }

    private void Reflow()
    {
        foreach (var group in _active.Where(w => !w.IsLeaving && w.ScreenName is not null).GroupBy(w => (w.ScreenName, w.Corner)))
        {
            var offset = 0;
            foreach (var window in group)
            {
                window.Reposition(offset);
                offset += window.PhysicalHeight + Gap;
            }
        }
    }
}
