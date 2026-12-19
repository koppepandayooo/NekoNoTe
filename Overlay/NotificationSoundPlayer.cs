using System.IO;
using System.Windows.Media;
using System.Windows.Threading;

namespace NekoNoTe.Overlay;

/// <summary>通知表示時に鳴らす効果音を再生する。</summary>
public static class NotificationSoundPlayer
{
    // MediaPlayerはGCされると再生が途切れるため、再生完了まで参照を保持しておく。
    private static readonly List<MediaPlayer> ActivePlayers = new();

    private static readonly string DebugLogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NekoNoTe", "debug.log");

    private static void DebugLog(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DebugLogPath)!);
            File.AppendAllText(DebugLogPath, $"{DateTimeOffset.Now:HH:mm:ss.fff} [sound] {message}\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>自分で選んだ音のファイルは «file:パス» の形で設定に入れる</summary>
    private const string FilePrefix = "file:";

    /// <summary>自分で選んだファイルは、長い曲でも鳴り続けないようにここで止める</summary>
    private static readonly TimeSpan MaxFileLength = TimeSpan.FromSeconds(30);

    /// <summary>今鳴らしている、自分で選んだファイル(同時に鳴らすのは 1 つだけ)</summary>
    private static MediaPlayer? _filePlayer;

    public static string FileKey(string path) => FilePrefix + path;

    /// <summary>自分で選んだファイルならそのパス。用意してある音なら null</summary>
    public static string? FilePath(string soundKey) =>
        soundKey.StartsWith(FilePrefix, StringComparison.Ordinal) ? soundKey[FilePrefix.Length..] : null;

    /// <summary>自分で選んだファイルが無くなっていたら、代わりの音にする(地震の通知が無音にならないように)</summary>
    public static string OrFallback(string soundKey, string fallbackKey) =>
        FilePath(soundKey) is { } path && !File.Exists(path) ? fallbackKey : soundKey;

    /// <summary>鳴っている «自分で選んだファイル» を止める</summary>
    public static void StopFile()
    {
        if (_filePlayer is { } player) Cleanup(player);
    }

    /// <summary>重要度の高い通知向けに、同じ音を短い間隔を空けて複数回鳴らす。自分で選んだファイルは重なるので 1 回だけ</summary>
    public static void PlayRepeated(string soundKey, double volume, int repeatCount, string? fallbackKey = null)
    {
        if (FilePath(soundKey) is not null)
        {
            Play(soundKey, volume, fallbackKey);
            return;
        }

        Play(soundKey, volume);
        var remaining = repeatCount - 1;
        if (remaining <= 0)
        {
            return;
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(850) };
        timer.Tick += (_, _) =>
        {
            Play(soundKey, volume);
            remaining--;
            if (remaining <= 0)
            {
                timer.Stop();
            }
        };
        timer.Start();
    }

    /// <param name="fallbackKey">自分で選んだファイルを再生できなかった時に、代わりに鳴らす音</param>
    public static void Play(string soundKey, double volume, string? fallbackKey = null)
    {
        var path = ResolvePath(soundKey);
        if (path is null)
        {
            DebugLog($"Play('{soundKey}') -> no sound selected or unknown key");
            return;
        }

        if (!File.Exists(path))
        {
            DebugLog($"Play('{soundKey}') -> FILE NOT FOUND: {path}");
            return;
        }

        var isFile = FilePath(soundKey) is not null;
        if (isFile) StopFile();
        var player = new MediaPlayer { Volume = Math.Clamp(volume, 0.0, 1.0) };
        ActivePlayers.Add(player);
        if (isFile)
        {
            _filePlayer = player;
            var limit = new DispatcherTimer { Interval = MaxFileLength };
            limit.Tick += (_, _) =>
            {
                limit.Stop();
                if (ActivePlayers.Contains(player)) Cleanup(player);
            };
            limit.Start();
        }
        player.MediaOpened += (_, _) => DebugLog($"MediaOpened: {path} (volume={player.Volume:0.00})");
        player.MediaEnded += (_, _) =>
        {
            DebugLog($"MediaEnded: {path}");
            Cleanup(player);
        };
        player.MediaFailed += (_, e) =>
        {
            DebugLog($"MediaFailed: {path} : {e.ErrorException?.GetType().Name}: {e.ErrorException?.Message}");
            Cleanup(player);
            if (isFile && fallbackKey is not null) Play(fallbackKey, volume);
        };

        try
        {
            DebugLog($"Play('{soundKey}') -> opening {path}");
            player.Open(new Uri(path, UriKind.Absolute));
            player.Play();
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException)
        {
            DebugLog($"Play('{soundKey}') -> exception: {ex.GetType().Name}: {ex.Message}");
            Cleanup(player);
        }
    }

    private static void Cleanup(MediaPlayer player)
    {
        ActivePlayers.Remove(player);
        if (ReferenceEquals(_filePlayer, player)) _filePlayer = null;
        player.Close();
    }

    /// <summary>音の長さ(読み上げを、音が鳴り終わるくらいまで待つのに使う)。音なしや分からない時は 0</summary>
    public static TimeSpan Length(string soundKey)
    {
        try
        {
            if (ResolvePath(soundKey) is not { } path || !File.Exists(path)) return TimeSpan.Zero;
            if (FilePath(soundKey) is not null)
            {
                using var media = new NAudio.Wave.MediaFoundationReader(path);
                return media.TotalTime;
            }
            using var reader = new NAudio.Wave.WaveFileReader(path);
            return reader.TotalTime;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)   // 壊れたファイルや、PC が読めない形式
        {
            return TimeSpan.Zero;
        }
    }

    private static string? ResolvePath(string soundKey)
    {
        if (FilePath(soundKey) is { } custom) return custom;
        var fileName = soundKey switch
        {
            "Chime" => "chime.wav",
            "Alert" => "alert.wav",
            "Beep" => "beep.wav",
            "Bell" => "bell.wav",
            "Soft" => "soft.wav",
            "Quake" => "quake.wav",
            _ => null,
        };

        return fileName is null ? null : Path.Combine(AppContext.BaseDirectory, "Resources", "Sounds", fileName);
    }
}
