using System.IO;

namespace NekoNoTe.Services;

/// <summary>
/// Windows に最初から入っている読み上げの声(Haruka・Ayumi・Sayaka・Ichiro など)で WAV を作る。
/// SAPI(COM)を使う。新しい «OneCore» の声も SAPI から使えるように、声の一覧はそちらの場所から読む。
/// お金もクレジットもいらない(Windows の機能を呼ぶだけで、声のファイルは配らない)。
/// COM なので、専用の STA スレッドで動かす
/// </summary>
public static class WindowsTts
{
    private const string OneCoreVoices = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech_OneCore\Voices";
    private const string DesktopVoices = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech\Voices";
    private const int Saft24kHz16BitMono = 22;   // SAPI の SpeechAudioFormatType

    /// <summary>使える声の名前(日本語の声を先に)</summary>
    public static IReadOnlyList<string> Voices() => RunSta(() =>
    {
        var names = new List<string>();
        foreach (var category in new[] { OneCoreVoices, DesktopVoices })
        {
            try
            {
                dynamic cat = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpObjectTokenCategory")!)!;
                cat.SetId(category, false);
                dynamic tokens = cat.EnumerateTokens();
                for (var i = 0; i < (int)tokens.Count; i++)
                {
                    string name = tokens.Item(i).GetDescription();
                    if (!names.Contains(name)) names.Add(name);
                }
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
        }
        return (IReadOnlyList<string>)names.OrderBy(n => n.Contains("Japanese") || n.Contains("Haruka") || n.Contains("Ayumi") || n.Contains("Ichiro") || n.Contains("Sayaka") ? 0 : 1).ToList();
    }) ?? Array.Empty<string>();

    /// <summary>文を読み上げた WAV(24kHz・16bit・モノラル)。作れなかったら null</summary>
    public static byte[]? Synthesize(string text, string? voiceName, int rate = 1) => RunSta(() =>
    {
        var path = Path.Combine(Path.GetTempPath(), $"nekonote-tts-{Guid.NewGuid():N}.wav");
        try
        {
            dynamic voice = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice")!)!;
            if (FindToken(voiceName) is { } token) voice.Voice = token;
            voice.Rate = Math.Clamp(rate, -10, 10);
            dynamic format = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpAudioFormat")!)!;
            format.Type = Saft24kHz16BitMono;
            dynamic stream = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpFileStream")!)!;
            stream.Format = format;
            stream.Open(path, 3 /* SSFMCreateForWrite */, false);
            voice.AudioOutputStream = stream;
            voice.Speak(text, 0);
            stream.Close();
            return File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or ArgumentException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return null;
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    });

    private static object? FindToken(string? voiceName)
    {
        if (string.IsNullOrEmpty(voiceName)) return null;
        foreach (var category in new[] { OneCoreVoices, DesktopVoices })
        {
            try
            {
                dynamic cat = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpObjectTokenCategory")!)!;
                cat.SetId(category, false);
                dynamic tokens = cat.EnumerateTokens();
                for (var i = 0; i < (int)tokens.Count; i++)
                {
                    dynamic token = tokens.Item(i);
                    if ((string)token.GetDescription() == voiceName) return token;
                }
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
        }
        return null;
    }

    private static T? RunSta<T>(Func<T> work)
    {
        T? result = default;
        var thread = new Thread(() => result = work()) { IsBackground = true, Name = "NekoNoTe Windows TTS" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }
}
