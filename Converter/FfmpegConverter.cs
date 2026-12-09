using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace NekoNoTe.Converter;

/// <summary>変換先の形式(ffmpeg に渡す引数つき)</summary>
public sealed record ConvertFormat(string Group, string Label, string Extension, string Args, string Hint);

/// <summary>
/// ffmpeg を呼んでファイルの形式を変える。
/// ffmpeg は同梱しない。PATH か winget の置き場所から探し、無ければ画面のボタンから winget で入れてもらう。
/// </summary>
public static class FfmpegConverter
{
    public static readonly IReadOnlyList<ConvertFormat> Formats = new[]
    {
        new ConvertFormat("音声", "MP3", ".mp3", "-vn -c:a libmp3lame -q:a 2", "いちばん使いやすい音声の形式"),
        new ConvertFormat("音声", "M4A (AAC)", ".m4a", "-vn -c:a aac -b:a 192k", "iPhone などでそのまま使える"),
        new ConvertFormat("音声", "WAV", ".wav", "-vn -c:a pcm_s16le", "圧縮しない。編集ソフト向き"),
        new ConvertFormat("音声", "FLAC", ".flac", "-vn -c:a flac", "音を落とさずに小さくする"),
        new ConvertFormat("音声", "OGG", ".ogg", "-vn -c:a libvorbis -q:a 5", "ゲームの効果音などに"),
        new ConvertFormat("動画", "MP4 (H.264)", ".mp4", "-c:v libx264 -preset veryfast -crf 20 -pix_fmt yuv420p -c:a aac -b:a 192k -movflags +faststart", "どこでも再生できる動画"),
        new ConvertFormat("動画", "MP4 (再エンコードなし)", ".mp4", "-c copy -movflags +faststart", "中身はそのまま入れ物だけ変える。一瞬で終わる"),
        new ConvertFormat("動画", "WebM", ".webm", "-c:v libvpx-vp9 -b:v 0 -crf 32 -row-mt 1 -c:a libopus -b:a 128k", "Web 向き。変換は遅め"),
        new ConvertFormat("動画", "MKV (再エンコードなし)", ".mkv", "-c copy", "中身はそのまま入れ物だけ変える"),
        new ConvertFormat("動画", "GIF", ".gif", "-vf \"fps=15,scale='min(480,iw)':-2:flags=lanczos,split[a][b];[a]palettegen[p];[b][p]paletteuse\" -loop 0", "幅 480・15fps の GIF アニメ"),
        new ConvertFormat("画像", "PNG", ".png", "-frames:v 1", "劣化しない画像"),
        new ConvertFormat("画像", "JPG", ".jpg", "-frames:v 1 -q:v 2", "写真向き。小さくなる"),
        new ConvertFormat("画像", "WebP", ".webp", "-frames:v 1 -quality 90", "Web 向き。小さくてきれい"),
        new ConvertFormat("画像", "BMP", ".bmp", "-frames:v 1", "古いソフト向き"),
        new ConvertFormat("画像", "ICO", ".ico", "-frames:v 1 -vf \"scale='min(256,iw)':'min(256,ih)':force_original_aspect_ratio=decrease\"", "アイコン(最大 256×256)"),
    };

    private static string? _ffmpeg;
    private static Process? _running;

    /// <summary>NekoNoTe を終了する時に、動いている ffmpeg をすぐ止める(待たない)</summary>
    public static void KillRunning()
    {
        try { _running?.Kill(true); } catch { }
    }

    /// <summary>ffmpeg.exe の場所。見つからなければ null。</summary>
    public static string? FindFfmpeg()
    {
        if (_ffmpeg != null && File.Exists(_ffmpeg)) return _ffmpeg;
        try
        {
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                var p = Path.Combine(dir.Trim(), "ffmpeg.exe");
                if (File.Exists(p)) return _ffmpeg = p;
            }
            // winget で入れた ffmpeg は、NekoNoTe が起動した後だと PATH に載っていない
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var link = Path.Combine(local, @"Microsoft\WinGet\Links\ffmpeg.exe");
            if (File.Exists(link)) return _ffmpeg = link;
            var winget = Path.Combine(local, @"Microsoft\WinGet\Packages");
            if (Directory.Exists(winget))
            {
                var found = Directory.EnumerateFiles(winget, "ffmpeg.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (found != null) return _ffmpeg = found;
            }
        }
        catch { }
        return null;
    }

    /// <summary>保存先のパス。同じ名前があれば «名前 (2)» のように番号を付ける。</summary>
    public static string OutputPath(string input, string? folder, string extension, bool overwrite)
    {
        var dir = folder ?? Path.GetDirectoryName(input)!;
        var name = Path.GetFileNameWithoutExtension(input);
        var path = Path.Combine(dir, name + extension);
        // 元のファイルと同じ名前になる時(同じ形式に変換)は上書きしない
        if (overwrite && !string.Equals(Path.GetFullPath(path), Path.GetFullPath(input), StringComparison.OrdinalIgnoreCase)) return path;
        for (int i = 2; File.Exists(path) || string.Equals(Path.GetFullPath(path), Path.GetFullPath(input), StringComparison.OrdinalIgnoreCase); i++)
            path = Path.Combine(dir, $"{name} ({i}){extension}");
        return path;
    }

    private static readonly Regex DurationRe = new(@"Duration: (\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);
    private static readonly Regex TimeRe = new(@"time=(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);

    private static double Seconds(Match m) =>
        int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);

    /// <summary>1つ変換する。progress は 0〜1(長さが分からない時は -1)。失敗したら例外。</summary>
    public static async Task ConvertAsync(string input, string output, ConvertFormat format, IProgress<double> progress, CancellationToken ct)
    {
        var ffmpeg = FindFfmpeg() ?? throw new InvalidOperationException("ffmpeg が見つかりません");
        var psi = new ProcessStartInfo(ffmpeg, $"-hide_banner -nostdin -y -i \"{input}\" {format.Args} \"{output}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        using var p = new Process { StartInfo = psi };
        _running = p;
        double duration = 0;
        var tail = new Queue<string>();
        p.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            lock (tail)
            {
                tail.Enqueue(e.Data);
                while (tail.Count > 6) tail.Dequeue();
            }
            var d = DurationRe.Match(e.Data);
            if (d.Success && duration == 0) duration = Seconds(d);
            var t = TimeRe.Match(e.Data);
            if (t.Success) progress.Report(duration > 0 ? Math.Clamp(Seconds(t) / duration, 0, 1) : -1);
        };
        p.Start();
        p.BeginErrorReadLine();
        p.BeginOutputReadLine();
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            try { if (File.Exists(output)) File.Delete(output); } catch { }   // 途中までのファイルは残さない
            throw;
        }
        finally
        {
            _running = null;
        }
        if (p.ExitCode != 0)
        {
            try { if (File.Exists(output)) File.Delete(output); } catch { }
            string last;
            lock (tail) last = tail.LastOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? "";
            throw new InvalidOperationException(last.Length > 0 ? last : $"ffmpeg が終了コード {p.ExitCode} で止まりました");
        }
        progress.Report(1);
    }

    /// <summary>winget(Windows の «アプリ インストーラー»)の場所。無ければ null</summary>
    public static string? FindWinget()
    {
        var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");
        return File.Exists(p) ? p : null;
    }

    /// <summary>
    /// winget で ffmpeg(Gyan.FFmpeg)を入れる。zip を広げるだけの入れ方なので、管理者の権限は要らない。
    /// 入ったら ffmpeg.exe の場所を返す。入らなければ例外
    /// </summary>
    public static async Task<string> InstallWithWingetAsync(CancellationToken ct)
    {
        var winget = FindWinget() ?? throw new InvalidOperationException("winget が見つかりません");
        var psi = new ProcessStartInfo(winget,
            "install --id Gyan.FFmpeg --exact --source winget --silent --accept-package-agreements --accept-source-agreements --disable-interactivity")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        using var p = new Process { StartInfo = psi };
        var tail = new Queue<string>();
        void Keep(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            lock (tail) { tail.Enqueue(line.Trim()); while (tail.Count > 4) tail.Dequeue(); }
        }
        p.OutputDataReceived += (_, e) => Keep(e.Data);
        p.ErrorDataReceived += (_, e) => Keep(e.Data);
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }

        _ffmpeg = null;
        if (FindFfmpeg() is { } found) return found;
        string last;
        lock (tail) last = tail.LastOrDefault() ?? "";
        throw new InvalidOperationException(last.Length > 0 ? last : $"winget が終了コード {p.ExitCode} で止まりました");
    }
}
