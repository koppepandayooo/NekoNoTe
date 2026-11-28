using System.IO;
using System.Security.Cryptography;
using System.Text;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NekoNoTe.Models;

namespace NekoNoTe.Services;

/// <summary>読み上げの声</summary>
public enum VoiceMode
{
    Off,
    /// <summary>ずんだもん(VOICEVOX で前もって作った声の部品を、アプリに同梱。VOICEVOX は使う人の PC にいらない)</summary>
    Zundamon,
    /// <summary>PC の声(Windows に入っている読み上げの声で、その場で作る)</summary>
    Windows,
}

/// <summary>
/// 通知が来た時に、通知音のあとで内容を読み上げる。
///
/// ・ずんだもん: 声は «部品» ごとに前もって作ってアプリに同梱してある(Resources\Voice\zundamon\*.mp3)。
///   通知が来たら部品をつないで鳴らす(例: «緊急地震速報なのだ！» + «宮城県沖で» + «地震なのだ。» + …)。
///   部品のない言葉(一覧にない震源の名前など)は飛ばしてしゃべる。
///   声は VOICEVOX:ずんだもん。VOICEVOX とずんだもんの音声の利用規約に従って配っている(README と «このアプリについて» に書いてある)
/// ・PC の声: Windows の読み上げ(SAPI)で、その場で 1 つの文にして作る(«〜なのだ» は «〜です» などに直す)
/// ・大事な通知(緊急地震速報)は、しゃべっている途中でも止めて先にしゃべる。たまった時は 3 件まで、あふれた分は «ほかにも○件»
/// </summary>
public sealed class VoiceAnnouncer
{
    public static VoiceAnnouncer Instance { get; } = new();

    private const int Speaker = 3;   // VOICEVOX のずんだもん(ノーマル)。部品のファイル名に使う
    private const int MaxQueued = 3;
    public static readonly string ClipDir = Path.Combine(AppContext.BaseDirectory, "Resources", "Voice", "zundamon");

    private readonly object _gate = new();
    private readonly LinkedList<Utterance> _queue = new();
    private readonly Dictionary<string, byte[]?> _clips = new();
    private WaveOutEvent? _playing;
    private Utterance? _current;
    private int _overflow;
    private bool _working;

    public VoiceMode Mode { get; private set; }
    public bool Enabled => Mode != VoiceMode.Off;
    public string? WindowsVoice { get; set; }
    public Func<double> Volume { get; set; } = () => 0.5;

    private sealed class Utterance
    {
        public required bool Urgent { get; init; }
        public required DateTime NotBefore { get; init; }
        public required Task<byte[]?> Audio { get; init; }
    }

    public void SetMode(VoiceMode mode)
    {
        Mode = mode;
        lock (_gate)
        {
            _queue.Clear();
            _overflow = 0;
            StopPlaying();
        }
    }

    /// <summary>同梱のずんだもんの声の部品があるか(インストールに入っているか)</summary>
    public static bool HasZundamonClips => Directory.Exists(ClipDir) && Directory.EnumerateFiles(ClipDir, "*.mp3").Any();

    /// <summary>通知 1 件を読み上げる(通知音が鳴り終わるくらいまで待ってから)</summary>
    public void SpeakFor(AlertInfo alert, TimeSpan afterChime)
    {
        if (!Enabled) return;
        var parts = VoiceText.Parts(alert);
        if (parts.Count == 0) return;
        var urgent = alert.Kind == AlertKind.EewWarning && alert.CancelsAlertId is null && !alert.IsCancelled;
        Enqueue(parts, urgent, afterChime);
    }

    /// <summary>好きな文を読み上げる(試す時)。ずんだもんの時は部品の文だけ</summary>
    public void Speak(params string[] parts) => Enqueue(parts.ToList(), urgent: false, TimeSpan.Zero);

    private void Enqueue(List<string> parts, bool urgent, TimeSpan after)
    {
        if (!Enabled) return;
        var u = new Utterance { Urgent = urgent, NotBefore = DateTime.UtcNow + after, Audio = PrepareAsync(parts) };
        lock (_gate)
        {
            if (urgent)
            {
                _queue.Clear();
                _overflow = 0;
                if (_current is { Urgent: false }) StopPlaying();
                _queue.AddFirst(u);
            }
            else if (_queue.Count >= MaxQueued)
            {
                _overflow++;
            }
            else
            {
                _queue.AddLast(u);
            }
            if (_working) return;
            _working = true;
        }
        _ = Task.Run(WorkAsync);
    }

    private async Task WorkAsync()
    {
        while (true)
        {
            Utterance u;
            lock (_gate)
            {
                if (_queue.Count == 0)
                {
                    if (_overflow > 0)
                    {
                        var n = _overflow;
                        _overflow = 0;
                        _queue.AddLast(new Utterance { Urgent = false, NotBefore = DateTime.UtcNow, Audio = PrepareAsync(new() { VoiceText.Overflow(n) }) });
                    }
                    else
                    {
                        _working = false;
                        _current = null;
                        return;
                    }
                }
                u = _queue.First!.Value;
                _queue.RemoveFirst();
                _current = u;
            }

            var audio = await u.Audio.ConfigureAwait(false);
            var wait = u.NotBefore - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait).ConfigureAwait(false);
            if (audio is null) continue;
            lock (_gate)
            {
                if (!u.Urgent && _queue.First?.Value is { Urgent: true }) continue;
            }
            await PlayAsync(audio).ConfigureAwait(false);
        }
    }

    private async Task<byte[]?> PrepareAsync(List<string> parts)
    {
        if (Mode == VoiceMode.Windows)
        {
            var text = VoiceText.Speakable(VoiceText.Polite(string.Concat(parts)));
            var voice = WindowsVoice;
            return await Task.Run(() => WindowsTts.Synthesize(text, voice)).ConfigureAwait(false);
        }
        return await Task.Run(() =>
        {
            // ずんだもん: 部品をつなぐ。ない部品は飛ばす
            var clips = parts.Select(LoadClip).Where(c => c is not null).Cast<byte[]>().ToList();
            return clips.Count == 0 ? null : Join(clips);
        }).ConfigureAwait(false);
    }

    /// <summary>部品のファイル名(読みを直した文で決める)。作る時と同じ決め方</summary>
    public static string ClipFileName(string text) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes($"{Speaker}:{VoiceText.Speakable(text)}"))) + ".mp3";

    /// <summary>部品の声を PCM(WAV)で。なければ null</summary>
    private byte[]? LoadClip(string text)
    {
        lock (_clips)
            if (_clips.TryGetValue(text, out var hit)) return hit;
        byte[]? wav = null;
        try
        {
            var path = Path.Combine(ClipDir, ClipFileName(text));
            if (File.Exists(path))
            {
                using var reader = new MediaFoundationReader(path);
                using var pcm = new MemoryStream();
                using (var writer = new WaveFileWriter(new IgnoreDisposeStream(pcm), reader.WaveFormat)) reader.CopyTo(writer);
                wav = pcm.ToArray();
            }
        }
        catch (Exception ex) when (ex is IOException or System.Runtime.InteropServices.COMException or InvalidDataException) { }
        lock (_clips) _clips[text] = wav;
        return wav;
    }

    private static byte[]? Join(List<byte[]> clips)
    {
        WaveFormat? format = null;
        using var pcm = new MemoryStream();
        foreach (var clip in clips)
        {
            using var reader = new WaveFileReader(new MemoryStream(clip));
            format ??= reader.WaveFormat;
            if (!reader.WaveFormat.Equals(format)) continue;
            reader.CopyTo(pcm);
        }
        if (format is null) return null;
        using var wav = new MemoryStream();
        using (var writer = new WaveFileWriter(new IgnoreDisposeStream(wav), format)) writer.Write(pcm.GetBuffer(), 0, (int)pcm.Length);
        return wav.ToArray();
    }

    private async Task PlayAsync(byte[] wav)
    {
        var done = new TaskCompletionSource();
        try
        {
            var reader = new WaveFileReader(new MemoryStream(wav));
            var volume = new VolumeSampleProvider(reader.ToSampleProvider()) { Volume = (float)Math.Clamp(Volume(), 0, 1) };
            var output = new WaveOutEvent { DesiredLatency = 120 };
            output.Init(volume);
            output.PlaybackStopped += (_, _) =>
            {
                output.Dispose();
                reader.Dispose();
                done.TrySetResult();
            };
            lock (_gate) _playing = output;
            output.Play();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            done.TrySetResult();
        }
        await done.Task.ConfigureAwait(false);
        lock (_gate) _playing = null;
    }

    private void StopPlaying()
    {
        try { _playing?.Stop(); } catch { }
    }

    /// <summary>WaveFileWriter が閉じた時に、中の MemoryStream まで閉じないように</summary>
    private sealed class IgnoreDisposeStream : Stream
    {
        private readonly Stream _inner;
        public IgnoreDisposeStream(Stream inner) => _inner = inner;
        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => _inner.CanWrite;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override void Flush() => _inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => _inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
        protected override void Dispose(bool disposing) => Flush();
    }
}

/// <summary>
/// 通知を、しゃべる部品に分ける(ずんだもんの言い方)。PC の声の時は Polite でふつうの言い方に直す。
/// 部品の一覧(LibraryTexts)を変えたら、声の部品を作り直して同梱する(tools の手順は HANDOFF)
/// </summary>
public static class VoiceText
{
    private static readonly string[] Scales = { "1", "2", "3", "4", "5弱", "5強", "6弱", "6強", "7" };

    private static string ScaleLabel(int scale) => scale switch
    {
        10 => "1", 20 => "2", 30 => "3", 40 => "4", 45 => "5弱", 50 => "5強", 55 => "6弱", 60 => "6強", 70 => "7", _ => "",
    };

    private const string EewWarning = "緊急地震速報なのだ！";
    private const string EewForecast = "緊急地震速報の予報なのだ。";
    private const string EewCancel = "さっきの緊急地震速報は、取り消されたのだ。";
    private const string EewSomewhere = "地震が発生したのだ。";
    private const string EewQuake = "地震なのだ。";
    private const string EewBeCareful = "強い揺れに警戒するのだ！";
    private const string QuakeInfo = "地震情報なのだ。";
    private const string QuakeObserved = "揺れを観測したのだ。";
    private const string QuakeObservedTail = "の揺れを観測したのだ。";
    private const string QuakeSearching = "震源は調べているところなのだ。";
    private const string QuakeEarthquake = "地震";
    private const string Nanoda = "なのだ。";
    private const string TsunamiRun = "海や川から離れるのだ！";
    public const string Test = "ずんだもんなのだ。地震の通知が来たら、ボクが読み上げるのだ。";

    private static readonly IReadOnlyDictionary<string, string> TsunamiLines = new Dictionary<string, string>
    {
        ["None"] = "この地震による津波の心配はないのだ。",
        ["NonEffective"] = "若干の海面変動があるかもしれないけど、被害の心配はないのだ。",
        ["Watch"] = "津波注意報が出ているのだ。海から離れるのだ！",
        ["Warning"] = "津波警報が出ているのだ！すぐに高い所へ逃げるのだ！",
        ["Checking"] = "津波があるかは調べているところなのだ。",
    };

    private static readonly string[] TsunamiGrades = { "大津波警報", "津波警報", "津波注意報", "津波予報" };

    public static string Place(string name) => name + "で";
    private static string EewScale(string label) => $"最大震度{label}の予想なのだ。";
    private static string MaxScale(string label) => $"最大震度{label}";
    private static string Magnitude(double m) => $"、マグニチュード{m:0.0}";
    private static string TsunamiGrade(string grade) => $"{grade}が出ているのだ！";
    public static string Overflow(int n) => $"ほかにも、お知らせが{Math.Min(n, 9)}件{(n > 9 ? "以上" : "")}あるのだ。";

    /// <summary>
    /// 気象庁の震央地名(よく出る所)。この名前の部品を前もって作って同梱する。ない名前は飛ばしてしゃべる
    /// </summary>
    public static readonly string[] KnownPlaces =
    {
        "石狩地方北部", "石狩地方中部", "石狩地方南部", "石狩湾", "後志地方北部", "後志地方東部", "後志地方西部", "空知地方北部", "空知地方中部", "空知地方南部",
        "渡島地方北部", "渡島地方東部", "渡島地方西部", "檜山地方", "北海道北西沖", "北海道西方沖", "積丹半島北西沖", "積丹半島沖", "渡島半島南西沖", "内浦湾",
        "上川地方北部", "上川地方中部", "上川地方南部", "留萌地方中北部", "留萌地方南部", "宗谷地方北部", "宗谷地方南部", "宗谷海峡", "網走地方", "北見地方", "紋別地方",
        "オホーツク海南部", "北海道北東沖", "サハリン西方沖", "サハリン南部付近", "胆振地方西部", "胆振地方中東部", "日高地方西部", "日高地方中部", "日高地方東部", "浦河沖", "苫小牧沖",
        "十勝地方北部", "十勝地方中部", "十勝地方南部", "十勝沖", "釧路地方北部", "釧路地方中南部", "釧路沖", "根室地方北部", "根室地方中部", "根室地方南部", "根室半島南東沖",
        "択捉島付近", "択捉島南東沖", "国後島付近", "色丹島付近", "色丹島南東沖", "北海道南東沖", "千島列島",
        "青森県東方沖", "青森県西方沖", "青森県津軽北部", "青森県津軽南部", "青森県三八上北地方", "青森県下北地方", "陸奥湾", "津軽海峡",
        "岩手県沖", "岩手県沿岸北部", "岩手県沿岸南部", "岩手県内陸北部", "岩手県内陸南部", "三陸沖",
        "宮城県北部", "宮城県南部", "宮城県中部", "宮城県沖", "金華山沖",
        "秋田県沿岸北部", "秋田県沿岸南部", "秋田県内陸北部", "秋田県内陸南部", "秋田県沖",
        "山形県庄内地方", "山形県最上地方", "山形県村山地方", "山形県置賜地方", "山形県沖",
        "福島県中通り", "福島県浜通り", "福島県会津", "福島県沖",
        "茨城県北部", "茨城県南部", "茨城県沖", "鹿島灘", "栃木県北部", "栃木県南部", "群馬県北部", "群馬県南部", "埼玉県北部", "埼玉県南部", "埼玉県秩父地方",
        "千葉県北東部", "千葉県北西部", "千葉県南部", "千葉県東方沖", "千葉県南東沖", "九十九里浜付近", "房総半島南方沖", "東京湾",
        "東京都23区", "東京都多摩東部", "東京都多摩西部", "神奈川県東部", "神奈川県西部", "相模湾", "伊豆大島近海", "新島・神津島近海", "三宅島近海", "八丈島近海", "八丈島東方沖",
        "鳥島近海", "鳥島東方沖", "父島近海", "母島近海", "小笠原諸島西方沖", "硫黄島近海",
        "新潟県上越地方", "新潟県中越地方", "新潟県下越地方", "新潟県上中越沖", "新潟県下越沖", "佐渡付近", "富山県東部", "富山県西部", "富山湾",
        "石川県能登地方", "石川県加賀地方", "能登半島沖", "石川県西方沖", "福井県嶺北", "福井県嶺南", "福井県沖", "若狭湾",
        "山梨県東部・富士五湖", "山梨県中・西部", "長野県北部", "長野県中部", "長野県南部", "岐阜県飛騨地方", "岐阜県美濃東部", "岐阜県美濃中西部",
        "静岡県伊豆地方", "静岡県東部", "静岡県中部", "静岡県西部", "駿河湾", "駿河湾南方沖", "遠州灘", "愛知県東部", "愛知県西部", "三河湾", "伊勢湾",
        "三重県北部", "三重県中部", "三重県南部", "三重県南東沖", "東海道南方沖", "滋賀県北部", "滋賀県南部", "京都府北部", "京都府南部", "大阪府北部", "大阪府南部",
        "兵庫県北部", "兵庫県南東部", "兵庫県南西部", "淡路島付近", "播磨灘", "大阪湾", "奈良県", "和歌山県北部", "和歌山県南部", "紀伊水道", "和歌山県南方沖",
        "鳥取県東部", "鳥取県中部", "鳥取県西部", "島根県東部", "島根県西部", "島根県沖", "隠岐島近海", "岡山県北部", "岡山県南部", "広島県北部", "広島県南東部", "広島県南西部",
        "山口県北部", "山口県東部", "山口県中部", "山口県西部", "山口県北西沖", "安芸灘", "伊予灘", "周防灘", "響灘",
        "徳島県北部", "徳島県南部", "香川県東部", "香川県西部", "愛媛県東予", "愛媛県中予", "愛媛県南予", "高知県東部", "高知県中部", "高知県西部", "土佐湾", "四国沖", "豊後水道",
        "福岡県福岡地方", "福岡県北九州地方", "福岡県筑豊地方", "福岡県筑後地方", "佐賀県北部", "佐賀県南部", "長崎県北部", "長崎県南西部", "長崎県島原半島", "橘湾",
        "熊本県阿蘇地方", "熊本県熊本地方", "熊本県球磨地方", "熊本県天草・芦北地方", "有明海", "八代海", "大分県北部", "大分県中部", "大分県南部",
        "宮崎県北部平野部", "宮崎県北部山沿い", "宮崎県南部平野部", "宮崎県南部山沿い", "日向灘", "鹿児島県薩摩地方", "鹿児島県大隅地方", "鹿児島湾",
        "薩摩半島西方沖", "大隅半島東方沖", "種子島近海", "種子島南東沖", "屋久島近海", "トカラ列島近海", "奄美大島近海", "奄美大島北西沖", "奄美大島北東沖",
        "沖縄本島近海", "沖縄本島南方沖", "沖縄本島北西沖", "宮古島近海", "宮古島北西沖", "石垣島近海", "石垣島北西沖", "石垣島南方沖", "西表島付近", "与那国島近海", "台湾付近",
        "大東島近海", "朝鮮半島南部", "朝鮮半島北部", "日本海中部", "日本海北部", "東シナ海", "対馬海峡", "壱岐・対馬近海",
    };

    /// <summary>前もって作って同梱する部品(決まった言い回し・震度・マグニチュード・津波・震源の名前・試す文)</summary>
    public static IEnumerable<string> LibraryTexts()
    {
        foreach (var t in new[] { EewWarning, EewForecast, EewCancel, EewSomewhere, EewQuake, EewBeCareful, QuakeInfo, QuakeObserved, QuakeObservedTail, QuakeSearching, QuakeEarthquake, Nanoda, TsunamiRun, Test })
            yield return t;
        foreach (var s in Scales)
        {
            yield return EewScale(s);
            yield return MaxScale(s);
        }
        for (var m = 10; m <= 95; m++) yield return Magnitude(m / 10.0);
        foreach (var t in TsunamiLines.Values) yield return t;
        foreach (var g in TsunamiGrades) yield return TsunamiGrade(g);
        foreach (var p in KnownPlaces.Distinct()) yield return Place(p);
        for (var n = 1; n <= 10; n++) yield return Overflow(n);
    }

    /// <summary>通知 1 件をしゃべる部品に分ける</summary>
    public static List<string> Parts(AlertInfo a)
    {
        var d = a.Detail;
        var place = d?.HypocenterName is { Length: > 0 } h && h != "不明" ? h : null;
        var max = d is { Points.Count: > 0 } ? ScaleLabel(d.Points.Max(p => p.Scale)) : "";
        var list = new List<string>();
        void Add(string text) { if (!string.IsNullOrEmpty(text)) list.Add(text); }
        // 設定の «テスト通知»
        if (a.Id.StartsWith("test:", StringComparison.Ordinal)) { Add(Test); return list; }

        switch (a.Kind)
        {
            case AlertKind.EewWarning:
                if (a.IsCancelled || a.CancelsAlertId is not null) { Add(EewCancel); break; }
                var forecast = a.Id.StartsWith("eew-forecast:", StringComparison.Ordinal);
                Add(forecast ? EewForecast : EewWarning);
                if (place is null) Add(EewSomewhere);
                else { Add(Place(place)); Add(EewQuake); }
                if (max.Length > 0) Add(EewScale(max));
                if (!forecast) Add(EewBeCareful);
                break;

            case AlertKind.Earthquake:
                Add(QuakeInfo);
                if (place is null)
                {
                    if (max.Length > 0) { Add(MaxScale(max)); Add(QuakeObservedTail); Add(QuakeSearching); }
                    else Add(QuakeObserved);
                }
                else
                {
                    Add(Place(place));
                    Add(max.Length > 0 ? MaxScale(max) : QuakeEarthquake);
                    if (d?.Magnitude is { } m && m is >= 1 and < 9.95) Add(Magnitude(Math.Round(m, 1)));
                    Add(Nanoda);
                }
                if (d?.DomesticTsunami is { } tsunami && TsunamiLines.TryGetValue(tsunami, out var line)) Add(line);
                break;

            case AlertKind.Tsunami:
                Add(TsunamiGrade(TsunamiGrades.Contains(a.Title) ? a.Title : "津波予報"));
                Add(TsunamiRun);
                break;

            default:
                // 試す通知など(ずんだもんの時は部品がないので、しゃべらない)
                Add($"{a.Title}なのだ。");
                break;
        }
        return list;
    }

    /// <summary>ずんだもんの言い方を、ふつうのていねいな言い方に(PC の声で読む時)。言い回しを足したら、ここにも足す</summary>
    private static readonly (string From, string To)[] PoliteForms =
    {
        ("警戒するのだ！", "警戒してください。"),
        ("離れるのだ！", "離れてください。"),
        ("逃げるのだ！", "逃げてください。"),
        ("取り消されたのだ。", "取り消されました。"),
        ("観測したのだ。", "観測しました。"),
        ("出ているのだ！", "出ています。"),
        ("出ているのだ。", "出ています。"),
        ("心配はないのだ。", "心配はありません。"),
        ("あるのだ。", "あります。"),
        ("ボクが読み上げるのだ。", "読み上げます。"),
        ("ずんだもんなのだ。", "NekoNoTe の読み上げです。"),
        ("なのだ！", "です。"),
        ("なのだ。", "です。"),
        ("のだ！", "。"),
        ("のだ。", "。"),
    };

    public static string Polite(string text)
    {
        foreach (var (from, to) in PoliteForms)
            if (text.Contains(from, StringComparison.Ordinal)) text = text.Replace(from, to, StringComparison.Ordinal);
        return text;
    }

    /// <summary>VOICEVOX・Windows の声が読み間違える言葉を、ひらがなに直す(しゃべる時だけ)</summary>
    private static readonly (string Word, string Reading)[] Readings =
    {
        ("大津波", "おおつなみ"),
        ("高潮", "たかしお"),
        ("平野部", "へいや部"),      // ひらのぶ(«へいやぶ» と全部ひらがなにすると «ほくぶえいやぶ» になる)
        ("上中越", "じょうちゅうえつ"),   // «中越» より先に(新潟県上中越沖)
        ("下越", "かえつ"),
        ("中越", "ちゅうえつ"),
        ("渡島", "おしま"),
        ("後志", "しりべし"),
        ("苫小牧", "とまこまい"),
        ("山沿い", "やまぞい"),        // さんぞい(宮崎県北部山沿い)
        ("三八上北", "さんぱちかみきた"),  // さんじゅうはち…(青森県三八上北地方)
        ("西方沖", "せいほう沖"),      // にしほう(青森県西方沖・石川県西方沖)
    };

    public static string Speakable(string text)
    {
        foreach (var (word, reading) in Readings)
            if (text.Contains(word, StringComparison.Ordinal)) text = text.Replace(word, reading, StringComparison.Ordinal);
        return text;
    }
}
