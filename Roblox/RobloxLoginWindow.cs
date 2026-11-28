using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace NekoNoTe.Roblox;

/// <summary>
/// Roblox のログイン画面を出し、ログインできたら Cookie(.ROBLOSECURITY)を受け取って閉じる。
/// 毎回まっさらな保存場所を使うので、前にログインしたアカウントが残らない(別のアカウントを足せる)。
/// まとめて追加する時は、ユーザー名とパスワードを Roblox のログイン画面の入力欄に入れてログインを押す
/// (ロボット確認や 2 段階認証は自分で済ませてもらう)。パスワードはどこにも保存しない。
/// </summary>
public sealed class RobloxLoginWindow : Window
{
    private readonly WebView2 _web = new();
    private readonly string _profile = Path.Combine(Path.GetTempPath(), "NekoNoTe-RobloxLogin-" + Guid.NewGuid().ToString("N"));
    private bool _done;

    private readonly string? _username, _password;
    private bool _filled;

    public string? Cookie { get; private set; }
    /// <summary>まとめて追加の «残りをやめる» が押された</summary>
    public bool StopAll { get; private set; }

    /// <param name="username">まとめて追加の時のユーザー名(null なら自分で入力してもらう)</param>
    /// <param name="progress">«2 / 5» のような進み具合</param>
    public RobloxLoginWindow(string? username = null, string? password = null, string? progress = null)
    {
        _username = username;
        _password = password;
        Title = "Roblox にログイン - NekoNoTe";
        Width = 520;
        Height = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Style = (Style)System.Windows.Application.Current.FindResource(typeof(Window));
        var hint = new TextBlock
        {
            Text = username == null
                ? "ログインすると自動で閉じます。パスワードは Roblox の画面に直接入力され、NekoNoTe には保存されません。"
                : $"{progress}  «{username}» でログインしています。ロボット確認や 2 段階認証が出たら済ませてください。閉じるとこのアカウントは飛ばします。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(14, 10, 14, 10),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var top = new DockPanel();
        if (username != null)
        {
            var stop = new System.Windows.Controls.Button { Content = "残りをやめる", Height = 30, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            stop.Click += (_, _) => { StopAll = true; Close(); };
            DockPanel.SetDock(stop, Dock.Right);
            top.Children.Add(stop);
        }
        top.Children.Add(hint);
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(_web);
        Content = root;
        Loaded += async (_, _) => await StartAsync();
        Closed += (_, _) =>
        {
            try { _web.Dispose(); } catch { }
            // ブラウザが終わってから、使い捨ての保存場所を消す
            _ = Task.Run(async () =>
            {
                for (int i = 0; i < 10; i++)
                {
                    try { if (Directory.Exists(_profile)) Directory.Delete(_profile, true); return; }
                    catch { await Task.Delay(500); }
                }
            });
        };
    }

    private async Task StartAsync()
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, _profile);
            await _web.EnsureCoreWebView2Async(env);
            _web.CoreWebView2.NavigationCompleted += async (_, _) =>
            {
                await CheckCookieAsync();
                await FillLoginAsync();
            };
            _web.CoreWebView2.SourceChanged += async (_, _) => await CheckCookieAsync();
            _web.CoreWebView2.Navigate("https://www.roblox.com/login");
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, "ログイン画面を開けませんでした。\n" + ex.Message, "Roblox", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }

    /// <summary>ログイン画面の入力欄にユーザー名とパスワードを入れて、ログインを押す(1 回だけ)</summary>
    private async Task FillLoginAsync()
    {
        if (_filled || _done || _username == null || _password == null || _web.CoreWebView2 == null) return;
        // Roblox 本物のログイン画面の時だけ入れる(他のページにパスワードを渡さない)
        if (!Uri.TryCreate(_web.CoreWebView2.Source, UriKind.Absolute, out var uri)
            || uri.Scheme != "https" || uri.Host != "www.roblox.com"
            // 言語によって /ja/login のようになる
            || !System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath, @"^/([a-z]{2}(-[a-z]{2,4})?/)?login", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return;
        _filled = true;
        var user = System.Text.Json.JsonSerializer.Serialize(_username);
        var pass = System.Text.Json.JsonSerializer.Serialize(_password);
        // 画面は React なので、値を直接入れたあと input イベントを出して、入力したことにする
        var script = "(function(u,p){var n=0;var t=setInterval(function(){" +
                     "var a=document.getElementById('login-username'),b=document.getElementById('login-password');" +
                     "if(a&&b){var set=Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set;" +
                     "set.call(a,u);a.dispatchEvent(new Event('input',{bubbles:true}));" +
                     "set.call(b,p);b.dispatchEvent(new Event('input',{bubbles:true}));clearInterval(t);" +
                     "setTimeout(function(){var c=document.getElementById('login-button')||(b.form&&b.form.querySelector('button[type=submit]'));if(c)c.click();},400);}" +
                     "if(++n>60)clearInterval(t);},250);})(" + user + "," + pass + ");";
        try { await _web.CoreWebView2.ExecuteScriptAsync(script); }
        catch { }
    }

    private async Task CheckCookieAsync()
    {
        if (_done || _web.CoreWebView2 == null) return;
        try
        {
            var cookies = await _web.CoreWebView2.CookieManager.GetCookiesAsync("https://www.roblox.com");
            var c = cookies.FirstOrDefault(x => x.Name == ".ROBLOSECURITY" && !string.IsNullOrEmpty(x.Value));
            if (c == null) return;
            _done = true;
            Cookie = c.Value;
            DialogResult = true;
        }
        catch { }
    }
}
