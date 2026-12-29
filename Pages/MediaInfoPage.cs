using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MarukoToolbox.Pages;

/// <summary>
/// Modern MediaInfo page: cancellation/version-guarded async probing (no race or re-entry),
/// top spec badges (codec/bit-depth/HDR/resolution/fps), optional MediaInfo.dll native detail,
/// fixed Profile & DAR display, properly sectioned plain & Markdown export, and cross-page handoff.
/// </summary>
public sealed class MediaInfoPage : UserControl
{
    private readonly PathRow _fileRow = new("选择媒体", 96);
    private readonly StackPanel _badgeRow = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly ScrollViewer _badgeScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalScrollMode = ScrollMode.Auto,
        VerticalScrollMode = ScrollMode.Disabled,
    };
    private readonly StackPanel _sections = new() { Spacing = 6 };
    private readonly ScrollViewer _scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollMode = ScrollMode.Auto,
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
    };
    private readonly TextBlock _empty = Ui.Hint("把视频 / 音频文件拖进这个页面，或点右侧「选择视频」");
    private Grid? _treeHost;

    private readonly Button _sendVideoBtn = Ui.Btn("发送到压制", 98);
    private readonly Button _sendExtractBtn = Ui.Btn("发送到抽取", 98);
    private readonly Button _sendClipBtn = Ui.Btn("发送到截取", 98);
    private readonly Button _copyBtn = Ui.Btn("复制信息", 90);
    private readonly Button _copyMdBtn = Ui.Btn("复制 Markdown", 116);
    private readonly Button _playBtn = Ui.PrimaryBtn("播放视频", 92);

    private string _current = "";
    private string _plain = "";
    private string _markdown = "";
    private bool _settingText;
    private int _requestVersion;
    private int _textCheckVersion;
    private CancellationTokenSource? _probeCts;

    public MediaInfoPage()
    {
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        _empty.TextAlignment = TextAlignment.Center;
        _scroll.Content = _sections;

        _fileRow.Box.PlaceholderText = L.T("选择或拖入媒体文件");
        _fileRow.Button.Click += async (_, _) =>
        {
            var f = await Pick.FileAsync(Pick.AllFilters);
            if (f != null) await ShowAsync(f);
        };
        _fileRow.Box.TextChanged += async (_, _) =>
        {
            if (_settingText || _unloaded) return;
            var t = Cmd.NormalizePath(_fileRow.Text);
            if (t.Length == 0 || string.Equals(t, _current, StringComparison.OrdinalIgnoreCase)) return;
            var checkVer = Interlocked.Increment(ref _textCheckVersion);
            await Task.Delay(180);
            if (_unloaded || checkVer != _textCheckVersion) return;
            bool exists = await Task.Run(() =>
            {
                try { return File.Exists(t); } catch { return false; }
            });
            if (_unloaded || checkVer != _textCheckVersion || !exists) return;
            if (!string.Equals(t, _current, StringComparison.OrdinalIgnoreCase))
                await ShowAsync(t);
        };

        _sendVideoBtn.Click += (_, _) => { if (!string.IsNullOrEmpty(_current)) { App.Settings.VideoBatchMode = false; App.Settings.Save(); AppState.Current.SendToVideo(_current); App.Window?.SelectTab("video"); } };
        _sendExtractBtn.Click += (_, _) => { if (!string.IsNullOrEmpty(_current)) { AppState.Current.SendToExtract(_current); App.Window?.SelectTab("extract"); } };
        _sendClipBtn.Click += (_, _) => { if (!string.IsNullOrEmpty(_current)) { AppState.Current.SendToClip(_current); App.Window?.SelectTab("common"); } };
        _copyBtn.Click += (_, _) => { Ui.CopyToClipboard(_plain); Ui.FlashButtonText(_copyBtn, "已复制"); };
        _copyMdBtn.Click += (_, _) => { Ui.CopyToClipboard(_markdown); Ui.FlashButtonText(_copyMdBtn, "已复制"); };
        _playBtn.Click += (_, _) => Play();

        Ui.AttachPathRowFileDrop(_fileRow, files => { if (files.Count > 0) _ = ShowAsync(files[0]); }, "拖放媒体文件");

        var clearBtn = Ui.ClearBtn();
        clearBtn.Click += (_, _) =>
        {
            Interlocked.Increment(ref _textCheckVersion);
            CancelProbe();
            _current = "";
            _plain = "";
            _markdown = "";
            AppState.Current.MediaInfoPath = "";
            AppState.Current.MediaInfoData = null;
            _settingText = true;
            _fileRow.Text = "";
            _settingText = false;
            _sections.Children.Clear();
            ShowEmpty();
        };

        var root = new Grid { Padding = new Thickness(20, 14, 20, 20), RowSpacing = 12 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = Ui.Star() });

        _badgeScroll.Content = _badgeRow;
        var fileGroup = Ui.Group("文件", Ui.VStack(6, _fileRow, _badgeScroll), null, clearBtn);

        var treeHost = Ui.EntranceChildren(new Grid(), 10);
        treeHost.Children.Add(_empty);
        _treeHost = treeHost;

        var bottomBar = Ui.VStack(6,
            Ui.HStack(6, _sendVideoBtn, _sendExtractBtn, _sendClipBtn),
            Ui.Row(8,
                (Ui.Auto(), Ui.HStack(6, _copyBtn, _copyMdBtn)),
                (Ui.Star(), new Border()),
                (Ui.Auto(), _playBtn)));
        bottomBar.Margin = new Thickness(0, 6, 0, 0);

        var infoBody = new Grid { RowSpacing = 6 };
        infoBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        infoBody.RowDefinitions.Add(new RowDefinition { Height = Ui.Star() });
        infoBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var hdr = Ui.Label("文件信息", 0, true);
        Grid.SetRow(hdr, 0);
        Grid.SetRow(treeHost, 1);
        Grid.SetRow(bottomBar, 2);
        infoBody.Children.Add(hdr);
        infoBody.Children.Add(treeHost);
        infoBody.Children.Add(bottomBar);

        var infoCard = new Border
        {
            Style = S.AppStyle("CardBorderStyle"),
            Margin = new Thickness(0),
            Child = infoBody,
        };

        Grid.SetRow(fileGroup, 0);
        Grid.SetRow(infoCard, 1);
        root.Children.Add(fileGroup);
        root.Children.Add(infoCard);

        Content = root;
        Ui.AttachFileDrop(this, files => { if (files.Count > 0) _ = ShowAsync(files[0]); });
        SubscribeEvents();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        if (AppState.Current.MediaInfoData is { } cached &&
            (string.IsNullOrWhiteSpace(AppState.Current.MediaInfoPath) ||
             string.Equals(cached.Path, AppState.Current.MediaInfoPath, StringComparison.OrdinalIgnoreCase)))
        {
            _current = cached.Path;
            _settingText = true;
            _fileRow.Text = cached.Path;
            _settingText = false;
            RenderMediaInfo(cached);
        }
        else
        {
            ShowEmpty();
        }
    }

    private bool _subscribed;
    private bool _unloaded;

    private void SubscribeEvents()
    {
        if (_subscribed) return;
        _subscribed = true;
        AppState.Current.MediaInfoRequested += OnExternalMediaInfo;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _unloaded = false;
        SubscribeEvents();
        var pending = AppState.Current.MediaInfoPath;
        if (!string.IsNullOrWhiteSpace(pending) &&
            !string.Equals(_current, pending, StringComparison.OrdinalIgnoreCase))
        {
            bool exists = await Task.Run(() => { try { return File.Exists(pending); } catch { return false; } });
            if (!_unloaded && exists && string.Equals(AppState.Current.MediaInfoPath, pending, StringComparison.OrdinalIgnoreCase))
                await ShowAsync(pending);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _unloaded = true;
        Interlocked.Increment(ref _textCheckVersion);
        if (_subscribed)
        {
            _subscribed = false;
            AppState.Current.MediaInfoRequested -= OnExternalMediaInfo;
        }
        CancelProbe();
    }

    private void OnExternalMediaInfo(string path) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_unloaded && _subscribed) _ = ShowAsync(path);
    });

    private void SetButtonsEnabled(bool enabled)
    {
        _sendVideoBtn.IsEnabled = enabled;
        _sendExtractBtn.IsEnabled = enabled;
        _sendClipBtn.IsEnabled = enabled;
        _copyBtn.IsEnabled = enabled;
        _copyMdBtn.IsEnabled = enabled;
        _playBtn.IsEnabled = enabled;
    }

    private void ShowEmpty(string? text = null)
    {
        _scroll.Visibility = Visibility.Collapsed;
        _empty.Visibility = Visibility.Visible;
        _empty.Text = text ?? L.T("把视频 / 音频文件拖进这个页面，或点右侧「选择视频」");
        ShowTreeChild(_empty);
        _badgeRow.Children.Clear();
        SetButtonsEnabled(false);
    }

    /// <summary>
    /// EntranceThemeTransition only plays when a child enters the live tree, so swap the visible
    /// pane instead of just toggling Visibility (a collapsed element stays in the tree).
    /// </summary>
    private void ShowTreeChild(FrameworkElement child)
    {
        if (_treeHost == null) return;
        if (_treeHost.Children.Count == 1 && ReferenceEquals(_treeHost.Children[0], child)) return;
        _treeHost.Children.Clear();
        _treeHost.Children.Add(child);
    }

    private void CancelProbe()
    {
        var cts = _probeCts;
        _probeCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
    }

    public async Task ShowAsync(string file)
    {
        var ver = Interlocked.Increment(ref _requestVersion);
        CancelProbe();
        _probeCts = new CancellationTokenSource();
        var ct = _probeCts.Token;

        _current = file;
        AppState.Current.MediaInfoPath = file;
        _settingText = true;
        _fileRow.Text = file;
        _settingText = false;

        _sections.Children.Clear();
        _plain = "";
        _markdown = "";
        ShowEmpty(L.T("正在读取媒体信息…"));

        var mi = await Ff.ProbeAsync(file, ct, includeMediaInfoDll: true);
        if (ver != _requestVersion || ct.IsCancellationRequested) return;

        if (mi == null)
        {
            AppState.Current.MediaInfoData = null;
            ShowEmpty(L.T("无法读取媒体信息（不是媒体文件，或 ffprobe 不可用）。"));
            return;
        }
        AppState.Current.MediaInfoData = mi;
        RenderMediaInfo(mi);
    }

    private void RenderMediaInfo(MediaInfo mi)
    {
        _sections.Children.Clear();
        _badgeRow.Children.Clear();

        if (mi.Video is { } v0)
        {
            _badgeRow.Children.Add(Ui.Badge(v0.Codec.ToUpperInvariant()));
            if (v0.Width > 0 && v0.Height > 0) _badgeRow.Children.Add(Ui.Badge($"{v0.Width}×{v0.Height}"));
            if (v0.Fps > 0) _badgeRow.Children.Add(Ui.Badge($"{v0.Fps:0.###} fps"));
            if (v0.EffectiveBitDepth > 0) _badgeRow.Children.Add(Ui.Badge($"{v0.EffectiveBitDepth}bit"));
            _badgeRow.Children.Add(Ui.Badge(v0.HdrLabel, accent: v0.IsHdr));
        }
        if (mi.Audios.Count > 0)
            _badgeRow.Children.Add(Ui.Badge($"{mi.Audios[0].Codec.ToUpperInvariant()} {mi.Audios[0].Channels}ch"));
        if (mi.Subs.Count > 0)
            _badgeRow.Children.Add(Ui.Badge(L.IsEnglish ? $"Sub ×{mi.Subs.Count}" : $"字幕 ×{mi.Subs.Count}"));

        var plain = new StringBuilder();
        var md = new StringBuilder();
        md.AppendLine($"### {mi.FileName}");
        md.AppendLine();

        double keyColW = Ui.UniformLabelWidth(98, 168, UiMetrics.HintFontSize, false,
            "完整名称", "容器", "文件大小", "时长", "总码率", "流数量",
            "编解码", "Profile", "码率", "大小", "分辨率", "显示宽高比", "像素宽高比",
            "帧率", "动态范围", "像素格式", "位深", "色彩空间", "总帧数",
            "采样率", "声道数", "语言", "标题");

        AddSection("General", new List<(string, string)>
        {
            ("完整名称", mi.FileName),
            ("容器", mi.Format),
            ("文件大小", $"{mi.Size / 1024.0 / 1024.0:0.00} MiB"),
            ("时长", ClockText(mi.Duration)),
            ("总码率", BitrateText(mi.BitRate)),
            ("流数量", mi.Streams.Count.ToString()),
        }, keyColW, plain, md);

        foreach (var v in mi.Videos)
        {
            var size = StreamSize(mi, v);
            var rows = new List<(string, string)>
            {
                ("编解码", string.IsNullOrEmpty(v.CodecLong) ? v.Codec : $"{v.Codec} ({v.CodecLong})"),
                ("Profile", ProfileText(v)),
                ("码率", BitrateText(v.BitRate)),
                ("大小", size > 0 ? $"{size / 1024.0 / 1024.0:0.00} MiB ({size * 100.0 / Math.Max(1, mi.Size):0}%)" : "-"),
                ("分辨率", $"{v.Width}×{v.Height}"),
                ("显示宽高比", AspectText(v.Width, v.Height, v.DisplayAspect)),
                ("像素宽高比", PixelAspectText(v.PixelAspect)),
                ("帧率", v.Fps > 0 ? $"{v.Fps:0.000} FPS" : "-"),
                ("动态范围", v.HdrLabel),
                ("像素格式", v.PixelFormat ?? "-"),
                ("位深", v.EffectiveBitDepth > 0 ? v.EffectiveBitDepth + " bits" : "-"),
                ("色彩空间", string.Join(" / ", new[] { v.ColorPrimaries, v.ColorTransfer, v.ColorSpace }.Where(x => !string.IsNullOrEmpty(x))) is { Length: > 0 } cs ? cs : "-"),
            };
            if (v.Frames > 0) rows.Add(("总帧数", v.Frames.ToString()));
            AddSection($"Video #{v.Index}", rows, keyColW, plain, md);
        }

        foreach (var a in mi.Audios)
        {
            var size = StreamSize(mi, a);
            var rows = new List<(string, string)>
            {
                ("编解码", string.IsNullOrEmpty(a.CodecLong) ? a.Codec : $"{a.Codec} ({a.CodecLong})"),
                ("码率", BitrateText(a.BitRate)),
                ("采样率", a.SampleRate > 0 ? $"{a.SampleRate / 1000.0:0.0#} kHz" : "-"),
                ("声道数", a.Channels > 0 ? (string.IsNullOrEmpty(a.ChannelLayout) ? a.Channels.ToString() : $"{a.Channels} ({a.ChannelLayout})") : "-"),
                ("大小", size > 0 ? $"{size / 1024.0 / 1024.0:0.00} MiB ({size * 100.0 / Math.Max(1, mi.Size):0}%)" : "-"),
            };
            if (!string.IsNullOrEmpty(a.Language) && a.Language != "und") rows.Add(("语言", a.Language!));
            if (!string.IsNullOrEmpty(a.Title)) rows.Add(("标题", a.Title!));
            AddSection($"Audio #{a.Index}", rows, keyColW, plain, md);
        }

        foreach (var s in mi.Subs)
        {
            var rows = new List<(string, string)> { ("编解码", s.Codec) };
            if (!string.IsNullOrEmpty(s.Language) && s.Language != "und") rows.Add(("语言", s.Language!));
            if (!string.IsNullOrEmpty(s.Title)) rows.Add(("标题", s.Title!));
            AddSection($"Subtitle #{s.Index}", rows, keyColW, plain, md);
        }

        if (!string.IsNullOrWhiteSpace(mi.MediaInfoRawText))
        {
            var rawBox = Ui.MultiText(240);
            rawBox.IsReadOnly = true;
            rawBox.Text = mi.MediaInfoRawText;
            var exp = new Expander
            {
                Header = new TextBlock { Text = "MediaInfo.dll Full Report", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                Content = rawBox,
                IsExpanded = false,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            _sections.Children.Add(exp);
        }

        _plain = plain.ToString().TrimEnd();
        _markdown = md.ToString().TrimEnd();
        _scroll.Visibility = Visibility.Visible;
        _empty.Visibility = Visibility.Collapsed;
        ShowTreeChild(_scroll);
        SetButtonsEnabled(true);
        _scroll.ChangeView(null, 0, null, true);
    }

    private void AddSection(string title, List<(string Key, string Value)> rows, double keyColW, StringBuilder plain, StringBuilder md)
    {
        plain.AppendLine($"[{title}]");
        md.AppendLine($"#### {title}");
        md.AppendLine("| Field | Value |");
        md.AppendLine("|---|---|");

        var left = new StackPanel { Spacing = 4 };
        var right = new StackPanel { Spacing = 4 };
        var half = (rows.Count + 1) / 2;
        for (int i = 0; i < rows.Count; i++)
        {
            var (k, v) = rows[i];
            (i < half ? left : right).Children.Add(Row(k, v, keyColW));
            plain.AppendLine($"  {L.T(k)} : {v}");
            md.AppendLine($"| {L.T(k)} | {v.Replace("|", "\\|")} |");
        }
        plain.AppendLine();
        md.AppendLine();

        var grid = new Grid { ColumnSpacing = 24 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);

        var exp = new Expander
        {
            Header = new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
            Content = grid,
            IsExpanded = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        _sections.Children.Add(exp);
    }

    private static Grid Row(string key, string value, double keyColW)
    {
        var g = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 1, 0, 1) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(keyColW) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        var k = Ui.Hint(key);
        k.TextWrapping = TextWrapping.NoWrap;
        k.TextTrimming = TextTrimming.CharacterEllipsis;
        var v = Ui.Tabular(new TextBlock
        {
            Text = string.IsNullOrEmpty(value) ? "-" : value,
            FontFamily = S.UiFont,
            FontSize = S.FontSize,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        });
        Grid.SetColumn(k, 0);
        Grid.SetColumn(v, 1);
        g.Children.Add(k);
        g.Children.Add(v);
        return g;
    }

    private static long StreamSize(MediaInfo mi, StreamInfo s)
    {
        if (s.StreamSize > 0) return s.StreamSize;
        var dur = s.StreamDuration > 0 ? s.StreamDuration : mi.Duration;
        return s.BitRate > 0 && dur > 0 ? (long)(s.BitRate * dur / 8.0) : 0;
    }

    private static string BitrateText(long bps)
    {
        if (bps <= 0) return "-";
        if (bps >= 1_000_000) return $"{bps / 1_000_000.0:0.00} Mb/s";
        return $"{bps / 1000.0:0} kb/s";
    }

    private static string ClockText(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds <= 0 || seconds > 86400 * 365) return "-";
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds:000}"
            : $"{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds:000}";
    }

    /// <summary>Formats Profile@Level cleanly without duplicating the profile name.</summary>
    public static string ProfileText(StreamInfo s)
    {
        var profile = s.Profile ?? "";
        if (string.IsNullOrEmpty(profile)) return "-";
        if (s.Level <= 0) return profile;
        var codec = (s.Codec ?? "").ToLowerInvariant();
        if (codec == "av1")
        {
            int major = 2 + (s.Level >> 2);
            int minor = s.Level & 3;
            return $"{profile}@L{major}.{minor}";
        }
        var lv = codec == "hevc" ? s.Level / 30.0 : s.Level / 10.0;
        return $"{profile}@L{lv.ToString("0.#", CultureInfo.InvariantCulture)}";
    }

    /// <summary>Uses container/stream DAR when available; falls back to W/H pixel ratio.</summary>
    public static string AspectText(int w, int h, string? dar)
    {
        if (!string.IsNullOrWhiteSpace(dar) && dar != "0:1" && dar != "N/A")
        {
            var parts = dar.Split(':');
            if (parts.Length == 2 &&
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var a) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var b) && b > 0)
                return $"{dar} ({a / b:0.###})";
            return dar;
        }
        if (w <= 0 || h <= 0) return "-";
        int gcd = Gcd(w, h);
        return $"{w / gcd}:{h / gcd} ({(double)w / h:0.###})";
    }

    private static int Gcd(int a, int b) { while (b != 0) { var t = a % b; a = b; b = t; } return Math.Max(1, a); }

    private static string PixelAspectText(string? sar)
    {
        if (string.IsNullOrEmpty(sar) || sar == "0:1" || sar == "N/A") return "1.000";
        var parts = sar.Split(':');
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0)
            return (n / d).ToString("0.000", CultureInfo.InvariantCulture);
        return "1.000";
    }

    private void Play()
    {
        if (string.IsNullOrEmpty(_current) || !File.Exists(_current)) return;
        try
        {
            if (!string.IsNullOrEmpty(Tools.Player) && File.Exists(Tools.Player))
                Runner.LaunchExternal(Tools.Player, _current);
            else
                Runner.OpenWithShell(_current);
        }
        catch (Exception ex) { Ui.ShowError(ex.Message); }
    }
}
