using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NekoNoTe.Converter;

namespace NekoNoTe.Overlay;

/// <summary>
/// 通知音に選んだファイルの用意。wav や mp3 はそのまま使う。
/// そのままでは鳴らせない形式(ogg など)と動画は、最初の 30 秒の音だけを wav にしてアプリのフォルダに置く
/// (通知のたびに大きな動画を開かなくていいし、元のファイルを動かしても鳴る)。
/// </summary>
public static class SoundFileImporter
{
    public const string DialogFilter =
        "音声・動画ファイル|*.wav;*.mp3;*.m4a;*.aac;*.wma;*.flac;*.ogg;*.oga;*.opus;*.mp4;*.m4v;*.mov;*.mkv;*.webm;*.avi;*.wmv|すべてのファイル|*.*";

    private static readonly string[] PlainExtensions = { ".wav", ".mp3", ".m4a", ".aac", ".wma", ".flac" };

    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NekoNoTe", "sounds");

    /// <summary>取り出した音なら元のファイルの名前(«movie.mp4»)、そのまま使うファイルならその名前</summary>
    public static string DisplayName(string path) =>
        IsImported(path) ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path);

    private static bool IsImported(string path) => path.StartsWith(Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>通知音の設定に入れる値を返す。読めない・音が入っていない時は null</summary>
    /// <param name="inUse">今使っている音。これ以外の、前に取り出した音は片付ける</param>
    public static Task<string?> ImportAsync(string source, params string?[] inUse) => Task.Run(() =>
    {
        var plain = NotificationSoundPlayer.FileKey(source);
        if (PlainExtensions.Contains(Path.GetExtension(source).ToLowerInvariant()) && NotificationSoundPlayer.Length(plain) > TimeSpan.Zero)
            return plain;

        string? output = null;
        try
        {
            // 同じ名前の別のファイルや、中身を変えたファイルと混ざらないように、フォルダを分ける
            var info = new FileInfo(source);
            var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}")))[..12];
            output = Path.Combine(Folder, id, info.Name + ".wav");
            var key = NotificationSoundPlayer.FileKey(output);
            if (NotificationSoundPlayer.Length(key) > TimeSpan.Zero) return key;   // 前に取り出してある

            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            var ok = Extract(() => new VorbisWaveReader(source), output, Path.GetExtension(source).ToLowerInvariant() is ".ogg" or ".oga")
                     || Extract(() => new MediaFoundationReader(source), output)
                     || ExtractWithFfmpeg(source, output);
            CleanUp(inUse.Append(ok ? key : null));
            return ok ? key : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    });

    private static bool Extract(Func<WaveStream> open, string output, bool tryIt = true)
    {
        if (!tryIt) return false;
        try
        {
            using var reader = open();
            ISampleProvider sound = reader.ToSampleProvider();
            if (sound.WaveFormat.Channels > 2) sound = new StereoMix(sound);
            WaveFileWriter.CreateWaveFile16(output, new OffsetSampleProvider(sound) { Take = NotificationSoundPlayer.MaxFileLength });
            return HasSound(output);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)   // 読めない形式、音の入っていない動画、壊れたファイル
        {
            return false;
        }
    }

    /// <summary>Windows が読めない形式は、ffmpeg があれば任せる</summary>
    private static bool ExtractWithFfmpeg(string source, string output)
    {
        if (FfmpegConverter.FindFfmpeg() is not { } ffmpeg) return false;
        try
        {
            var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[] { "-hide_banner", "-loglevel", "quiet", "-nostdin", "-y", "-t", "30", "-i", source, "-vn", "-ac", "2", "-ar", "48000", "-c:a", "pcm_s16le", output })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            if (!process.WaitForExit(30000))
            {
                process.Kill(true);
                process.WaitForExit(2000);
                return false;
            }
            return process.ExitCode == 0 && HasSound(output);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool HasSound(string path) => NotificationSoundPlayer.Length(NotificationSoundPlayer.FileKey(path)) > TimeSpan.FromMilliseconds(20);

    private static void CleanUp(IEnumerable<string?> keep)
    {
        var folders = keep.Select(k => k is null ? null : NotificationSoundPlayer.FilePath(k)).OfType<string>()
            .Select(p => Path.GetDirectoryName(p)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in Directory.GetDirectories(Folder))
        {
            if (folders.Contains(dir)) continue;
            try { Directory.Delete(dir, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // 鳴らしている途中。次の時に消える
        }
    }

    /// <summary>5.1ch などの動画をステレオにする(左右 + 真ん中のセリフ)</summary>
    private sealed class StereoMix(ISampleProvider source) : ISampleProvider
    {
        private readonly int _channels = source.WaveFormat.Channels;
        private float[] _buffer = Array.Empty<float>();

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);

        public int Read(float[] buffer, int offset, int count)
        {
            var want = count / 2 * _channels;
            if (_buffer.Length < want) _buffer = new float[want];
            var frames = source.Read(_buffer, 0, want) / _channels;
            for (var i = 0; i < frames; i++)
            {
                var center = _buffer[i * _channels + 2] * 0.707f;
                buffer[offset + i * 2] = (_buffer[i * _channels] + center) / 1.707f;
                buffer[offset + i * 2 + 1] = (_buffer[i * _channels + 1] + center) / 1.707f;
            }
            return frames * 2;
        }
    }
}
