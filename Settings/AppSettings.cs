using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace NekoNoTe.Settings;

/// <summary>アプリの設定。%APPDATA%\NekoNoTe\settings.json</summary>
public sealed class AppSettings
{
    public static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NekoNoTe");
    private static readonly string FilePath = Path.Combine(DataDir, "settings.json");

    private static AppSettings? _current;
    public static AppSettings Current => _current ??= Load();

    public bool CheckUpdatesOnStartup { get; set; } = true;
    /// <summary>閉じてもタスクトレイに残る(緊急地震速報を受けるため)</summary>
    public bool CloseToTray { get; set; } = true;
    /// <summary>Auto = 同じネットワークの PC と自動で共有、Direct = このPCで直接受信、Off = 受信しない</summary>
    public string QuakeSource { get; set; } = "Auto";
    /// <summary>共有のためのネットワークの確認(ファイアウォール)を初回に済ませた</summary>
    public bool NetworkPrimed { get; set; }
    public string MinEarthquakeIntensity { get; set; } = "3";
    /// <summary>Wolfx Project からも緊急地震速報(予報を含む)を受け取る。PC ごとに直接つなぐ</summary>
    public bool UseWolfxEew { get; set; } = true;
    /// <summary>緊急地震速報のカウントダウンに使う地域(都道府県)</summary>
    public string AreaName { get; set; } = "";
    public double NotificationVolume { get; set; } = 0.5;
    public string? MonitorDeviceName { get; set; }
    public string NotificationCorner { get; set; } = "TopRight";
    public int NotificationDurationSeconds { get; set; } = 7;
    public string NotificationSound { get; set; } = "Chime";
    /// <summary>緊急地震速報(予報・警報)と津波の音。ほかの通知は NotificationSound</summary>
    public string EewSound { get; set; } = "Quake";
    public string? BackgroundImagePath { get; set; }
    public double BackgroundBlur { get; set; } = 30;
    public double BackgroundDim { get; set; } = 80;
    /// <summary>使う機能(Features の Key)。null = まだ選んでいない(全部使う。次に画面を出す時に聞く)</summary>
    public List<string>? EnabledFeatures { get; set; }
    /// <summary>0.5.0 で、あとから足した機能を一度オンにして見せた物。0.5.0 までの設定を読む時だけ使う(今は KnownFeatures)</summary>
    public List<string>? SeenFeatures { get; set; }
    /// <summary>前に起動した時のバージョン。違えばアップデートしたので、使う機能の窓をもう一度出す</summary>
    public string? LastRunVersion { get; set; }
    /// <summary>使う機能の窓で見せたことのある機能。ここに無い機能はアップデートで増えた物(«NEW» を付ける)</summary>
    public List<string>? KnownFeatures { get; set; }
    /// <summary>通知を出さない(ゲーム中など)。音も鳴らさず、地震タブにも切り替えない。地震の一覧には記録する</summary>
    public bool Silent { get; set; }
    /// <summary>通知を出さない間も、緊急地震速報(警報)だけは出す</summary>
    public bool SilentAllowEewWarning { get; set; }
    /// <summary>通知の読み上げ(Off / Zundamon / Windows)</summary>
    public string VoiceMode { get; set; } = "Off";
    /// <summary>PC の声の時に使う声の名前(null なら Windows の既定)</summary>
    public string? WindowsVoiceName { get; set; }
    /// <summary>オーバーレイ(ゲーム中も画面の手前に出す小さな表示)</summary>
    public OverlayConfig? Overlay { get; set; }

    public OverlayConfig GetOverlay() => Overlay ??= new OverlayConfig();

    private static AppSettings Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

/// <summary>Windows にサインインした時に NekoNoTe を起動するかどうか(今のユーザーだけ)</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "NekoNoTe";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) != null;
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled && Environment.ProcessPath is { } exe) key.SetValue(ValueName, $"\"{exe}\" {App.BackgroundArgument}");
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}

/// <summary>Windows ファイアウォールで、この exe の受信がブロックされているかを見る(読むだけ)</summary>
public static class FirewallCheck
{
    public static bool IsBlocked()
    {
        try
        {
            if (Environment.ProcessPath is not { } exe || Type.GetTypeFromProgID("HNetCfg.FwPolicy2") is not { } type) return false;
            dynamic policy = Activator.CreateInstance(type)!;
            bool blocked = false, allowed = false;
            foreach (dynamic rule in policy.Rules)
            {
                string? app = rule.ApplicationName;
                if (app == null || !string.Equals(app, exe, StringComparison.OrdinalIgnoreCase)) continue;
                if (!(bool)rule.Enabled || (int)rule.Direction != 1 || ((int)rule.Profiles & 2) == 0) continue;   // 受信・プライベート
                if ((int)rule.Action == 0) blocked = true; else allowed = true;
            }
            return blocked && !allowed;
        }
        catch { return false; }
    }
}
