using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Wpf.Ui.Controls;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfButton = System.Windows.Controls.Button;
using WpfTextBlock = System.Windows.Controls.TextBlock;

namespace NekoNoTe.Converter;

/// <summary>変換リストの1行</summary>
public sealed class ConvertItem : INotifyPropertyChanged
{
    private static WpfBrush B(byte a, byte r, byte g, byte b) { var x = new SolidColorBrush(WpfColor.FromArgb(a, r, g, b)); x.Freeze(); return x; }
    private static readonly WpfBrush Sub = B(0xC5, 0xFF, 0xFF, 0xFF);
    private static readonly WpfBrush Ok = B(0xFF, 0x4C, 0xD9, 0x64);
    private static readonly WpfBrush Bad = B(0xFF, 0xFF, 0x8A, 0x6C);
    private static readonly WpfBrush Accent = B(0xFF, 0x60, 0xCD, 0xFF);

    public string Path { get; }
    public string Name => System.IO.Path.GetFileName(Path);
    public string? Output { get; set; }
    public SymbolRegular Icon { get; }
    public WpfBrush IconFore { get; }
    public WpfBrush IconBack { get; }

    private string _status;
    private WpfBrush _statusBrush = Sub;
    private double _progress;
    private bool _indeterminate, _running, _done;

    public ConvertItem(string path)
    {
        Path = path;
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        (Icon, IconFore, IconBack) = ext switch
        {
            ".mp3" or ".wav" or ".m4a" or ".flac" or ".ogg" or ".aac" or ".opus" or ".wma" => (SymbolRegular.MusicNote224, B(0xFF, 0x1D, 0xB9, 0x54), B(0x2E, 0x1D, 0xB9, 0x54)),
            ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".ico" or ".tif" or ".tiff" => (SymbolRegular.Image24, B(0xFF, 0xC8, 0xA7, 0xFF), B(0x2E, 0xC8, 0xA7, 0xFF)),
            ".gif" => (SymbolRegular.Gif24, B(0xFF, 0xFF, 0xB0, 0x5C), B(0x2E, 0xFF, 0xB0, 0x5C)),
            _ => (SymbolRegular.Video24, Accent, B(0x2E, 0x60, 0xCD, 0xFF)),
        };
        long size = 0;
        try { size = new FileInfo(path).Length; } catch { }
        _status = size >= 1024 * 1024 ? $"{size / 1024.0 / 1024.0:0.0} MB" : $"{size / 1024.0:0} KB";
    }

    public string Status { get => _status; private set { _status = value; On(); } }
    public WpfBrush StatusBrush { get => _statusBrush; private set { _statusBrush = value; On(); } }
    public double Progress { get => _progress; private set { _progress = value; On(); } }
    public bool Indeterminate { get => _indeterminate; private set { _indeterminate = value; On(); } }
    public Visibility ProgressVisibility => _running ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DoneVisibility => _done ? Visibility.Visible : Visibility.Collapsed;
    public bool CanRemove => !_running;
    public bool Done => _done;

    public void SetRunning()
    {
        _running = true; _done = false;
        Status = "変換中…"; StatusBrush = Accent; Progress = 0; Indeterminate = false;
        On(nameof(ProgressVisibility)); On(nameof(CanRemove)); On(nameof(DoneVisibility));
    }

    public void SetProgress(double p)
    {
        if (p < 0) { Indeterminate = true; return; }
        Indeterminate = false;
        Progress = p;
        Status = $"変換中… {p * 100:0}%";
    }

    public void SetDone(string output)
    {
        _running = false; _done = true; Output = output;
        long size = 0;
        try { size = new FileInfo(output).Length; } catch { }
        Status = $"できました → {System.IO.Path.GetFileName(output)}({(size >= 1024 * 1024 ? $"{size / 1024.0 / 1024.0:0.0} MB" : $"{size / 1024.0:0} KB")})";
        StatusBrush = Ok;
        On(nameof(ProgressVisibility)); On(nameof(CanRemove)); On(nameof(DoneVisibility));
    }

    public void SetFailed(string message)
    {
        _running = false;
        Status = message;
        StatusBrush = Bad;
        On(nameof(ProgressVisibility)); On(nameof(CanRemove));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void On([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public partial class ConvertPanel : System.Windows.Controls.UserControl
{
    private readonly ObservableCollection<ConvertItem> _items = new();
    private readonly List<ToggleButton> _formatChips = new();
    private ConvertFormat _format = FfmpegConverter.Formats[0];
    private string? _folder;
    private CancellationTokenSource? _cts;
    private bool _installing;
    /// <summary>変換を始めた・終わった時(サイドバーの表示用)</summary>
    public event Action<bool>? BusyChanged;

    public ConvertPanel()
    {
        InitializeComponent();
        FileList.ItemsSource = _items;
        _items.CollectionChanged += (_, _) => UpdateList();
        BuildFormats();
        UpdateList();
        Loaded += (_, _) => UpdateFfmpeg();
    }

    private void BuildFormats()
    {
        var order = new[] { "音声", "動画", "画像" };
        foreach (var group in FfmpegConverter.Formats.GroupBy(f => f.Group).OrderBy(g => Array.IndexOf(order, g.Key)))
        {
            var header = group.Key + "にする";
            FormatGroups.Children.Add(new WpfTextBlock { Text = header, Style = (Style)FindResource("FieldLabelStyle") });
            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            foreach (var f in group)
            {
                var chip = new ToggleButton
                {
                    Content = f.Label,
                    Style = (Style)FindResource("FilterChipStyle"),
                    Margin = new Thickness(0, 0, 6, 6),
                    IsChecked = ReferenceEquals(f, _format),
                    Tag = f,
                };
                chip.Click += (_, _) => SelectFormat(f);
                _formatChips.Add(chip);
                wrap.Children.Add(chip);
            }
            FormatGroups.Children.Add(wrap);
        }
        FormatHint.Text = _format.Hint;
    }

    private void SelectFormat(ConvertFormat f)
    {
        _format = f;
        foreach (var c in _formatChips) c.IsChecked = ReferenceEquals(c.Tag, f);
        FormatHint.Text = $"{f.Label}: {f.Hint}";
        UpdateFfmpeg();
    }

    private void UpdateFfmpeg()
    {
        if (_installing) return;
        var ff = FfmpegConverter.FindFfmpeg();
        FfmpegCard.Visibility = ff == null ? Visibility.Visible : Visibility.Collapsed;
        FfmpegText.Text = ff != null ? "ffmpeg を使って変換します。" : "先に ffmpeg を入れてください(右の «ffmpeg を入れる»)。";
        StartButton.IsEnabled = ff != null && _items.Count > 0 || _cts != null;
    }

    // ---------- ffmpeg を入れる ----------

    private async void InstallFfmpeg_Click(object sender, RoutedEventArgs e)
    {
        if (FfmpegConverter.FindWinget() == null)
        {
            InstallStatus.Text = "winget が見つかりませんでした。Microsoft Store で «アプリ インストーラー» を入れるか、ffmpeg.org から ffmpeg を入れてください。";
            InstallStatus.Visibility = Visibility.Visible;
            return;
        }
        _installing = true;
        InstallButton.IsEnabled = false;
        InstallText.Text = "入れています…";
        InstallProgress.Visibility = Visibility.Visible;
        InstallStatus.Visibility = Visibility.Collapsed;
        FfmpegText.Text = "ffmpeg を入れています(1〜2 分かかることがあります)…";
        try
        {
            await FfmpegConverter.InstallWithWingetAsync(CancellationToken.None);
            FfmpegText.Text = "ffmpeg を入れました。変換できます。";
        }
        catch (Exception ex)
        {
            InstallStatus.Text = "入れられませんでした: " + ex.Message;
            InstallStatus.Visibility = Visibility.Visible;
            FfmpegText.Text = "先に ffmpeg を入れてください(右の «ffmpeg を入れる»)。";
        }
        finally
        {
            _installing = false;
            InstallButton.IsEnabled = true;
            InstallText.Text = "ffmpeg を入れる";
            InstallProgress.Visibility = Visibility.Collapsed;
            var ok = FfmpegConverter.FindFfmpeg() != null;
            UpdateFfmpeg();
            if (ok) FfmpegText.Text = "ffmpeg を入れました。変換できます。";
        }
    }

    private void UpdateList()
    {
        var any = _items.Count > 0;
        DropHint.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        ListScroll.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = any ? $"{_items.Count} 個" : "";
        ClearButton.IsEnabled = any && _cts == null;
        UpdateFfmpeg();
    }

    // ---------- ファイルの出し入れ ----------

    private void Panel_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void Panel_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files) AddFiles(files);
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Filter = "すべてのファイル|*.*" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) AddFiles(dialog.FileNames);
    }

    public void AddFiles(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            if (Directory.Exists(p)) { AddFiles(Directory.EnumerateFiles(p)); continue; }
            if (File.Exists(p) && !_items.Any(i => string.Equals(i.Path, p, StringComparison.OrdinalIgnoreCase)))
                _items.Add(new ConvertItem(p));
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => _items.Clear();

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is ConvertItem item) _items.Remove(item);
    }

    private void ShowFile_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is ConvertItem { Output: { } o } && File.Exists(o))
            try { Process.Start("explorer.exe", $"/select,\"{o}\""); } catch { }
    }

    private void Folder_Checked(object sender, RoutedEventArgs e)
    {
        if (PickFolderText == null) return;
        if (ReferenceEquals(sender, PickFolderRadio))
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "保存先のフォルダ" };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            {
                _folder = dialog.FolderName;
                PickFolderText.Text = _folder;
            }
            else if (_folder == null)
            {
                SameFolderRadio.IsChecked = true;
            }
        }
    }

    // ---------- 変換 ----------

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null) { _cts.Cancel(); return; }   // 変換中なら中止
        var targets = _items.Where(i => !i.Done).ToList();
        if (targets.Count == 0) targets = _items.ToList();   // 全部終わっていたら、もう一度全部
        if (targets.Count == 0) return;

        _cts = new CancellationTokenSource();
        BusyChanged?.Invoke(true);
        var ct = _cts.Token;
        StartIcon.Symbol = SymbolRegular.Stop24;
        StartText.Text = "中止";
        ClearButton.IsEnabled = false;
        var format = _format;
        var folder = PickFolderRadio.IsChecked == true ? _folder : null;
        var overwrite = OverwriteSwitch.IsChecked == true;
        int ok = 0;
        try
        {
            foreach (var item in targets)
            {
                if (ct.IsCancellationRequested) break;
                item.SetRunning();
                var output = FfmpegConverter.OutputPath(item.Path, folder, format.Extension, overwrite);
                try
                {
                    var progress = new Progress<double>(item.SetProgress);
                    await FfmpegConverter.ConvertAsync(item.Path, output, format, progress, ct);
                    item.SetDone(output);
                    ok++;
                }
                catch (OperationCanceledException)
                {
                    item.SetFailed("中止しました");
                }
                catch (Exception ex)
                {
                    item.SetFailed("変換できませんでした: " + ex.Message);
                }
            }
        }
        finally
        {
            _cts = null;
            BusyChanged?.Invoke(false);
            StartIcon.Symbol = SymbolRegular.Play24;
            StartText.Text = "変換を始める";
            UpdateList();
            FfmpegText.Text = $"{ok} / {targets.Count} 個できました。";
        }
    }

    public void Shutdown() => _cts?.Cancel();
}
