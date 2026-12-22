using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using MarukoToolbox.Core;

namespace MarukoToolbox.Pages;

public sealed class MediaInfoPage : UserControl
{
    private readonly PathRow _fileRow = new("选择视频", 96);
    private readonly StackPanel _sections = new() { Spacing = 4 };
    private readonly ScrollViewer _scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollMode = ScrollMode.Auto,
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
    };
    private readonly TextBlock _empty = new()
    {
        Text = "",
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
    };
    private readonly Button _copyBtn = Ui.Btn("复制信息", 96);
    private readonly Button _playBtn = Ui.Btn("播放视频", 96);
    private string _current = "";
    private string _plain = "";

    public MediaInfoPage()
    {
        _empty.Foreground = S.Hint;
        _empty.FontSize = S.FontSize;
        _scroll.Content = _sections;

        _fileRow.Box.PlaceholderText = Core.L.T("选择或拖入媒体文件");
        _fileRow.Button.Click += async (_, _) =>
        {
            var f = await Pick.FileAsync(Pick.AllFilters);
            if (f != null) await ShowAsync(f);
        };
        _fileRow.Box.TextChanged += (_, _) =>
        {
            var t = _fileRow.Text.Trim();
            if (t.Length > 0 && File.Exists(t)) _ = ShowAsync(t);
        };

        _copyBtn.Click += (_, _) => Copy();
        _playBtn.Click += (_, _) => Play();

        var root = new Grid
        {
            Padding = new Thickness(12, 8, 12, 10),
            RowSpacing = 8,
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var fileGroup = Ui.Group("文件", _fileRow);

        // 信息卡片：自绘可拉伸分组（Ui.Group 内部是 StackPanel，不会纵向拉伸）。
        var infoHeader = new StackPanel { Spacing = 6 };
        infoHeader.Children.Add(Ui.Label("文件信息", 0, true));

        var bodyHost = new Grid();
        var buttons = Ui.HStack(10, _copyBtn, _playBtn);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Margin = new Thickness(0, 6, 0, 0);

        var infoBody = new Grid { RowSpacing = 6 };
        infoBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        infoBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(bodyHost, 0);
        Grid.SetRow(buttons, 1);
        infoBody.Children.Add(bodyHost);
        infoBody.Children.Add(buttons);

        var infoStack = new Grid();
        infoStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        infoStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(infoHeader, 0);
        Grid.SetRow(infoBody, 1);
        infoStack.Children.Add(infoHeader);
        infoStack.Children.Add(infoBody);

        var infoCard = new Border
        {
            Background = S.GroupBg,
            BorderBrush = S.GroupBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 10, 8),
            Margin = new Thickness(0, 6, 0, 0),
            Child = infoStack,
        };

        var treeHost = new Grid();
        treeHost.Children.Add(_scroll);
        treeHost.Children.Add(_empty);
        bodyHost.Children.Add(treeHost);

        Grid.SetRow(fileGroup, 0);
        Grid.SetRow(infoCard, 1);
        root.Children.Add(fileGroup);
        root.Children.Add(infoCard);

        Content = root;
        ShowEmpty();

        AddHandler(DragOverEvent, new DragEventHandler((_, e) =>
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.Handled = true;
        }), true);
        AddHandler(DropEvent, new DragEventHandler(async (_, e) =>
        {
            e.Handled = true;
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var items = await e.DataView.GetStorageItemsAsync();
            foreach (var it in items)
            {
                if (it is StorageFile sf && File.Exists(sf.Path))
                {
                    await ShowAsync(sf.Path);
                    return;
                }
            }
        }), true);

    }

    private void ShowEmpty()
    {
        _scroll.Visibility = Visibility.Collapsed;
        _empty.Visibility = Visibility.Visible;
        _empty.Text = Core.L.T("把视频 / 音频文件拖进这个页面，或点右侧「选择视频」");
        _copyBtn.IsEnabled = false;
        _playBtn.IsEnabled = false;
    }

    private void ShowTree()
    {
        _scroll.Visibility = Visibility.Visible;
        _empty.Visibility = Visibility.Collapsed;
        _copyBtn.IsEnabled = true;
        _playBtn.IsEnabled = true;
    }

    private void ClearTree()
    {
        _sections.Children.Clear();
        _plain = "";
    }

    public async Task ShowAsync(string file)
    {
        _current = file;
        _fileRow.Text = file;
        ClearTree();
        _empty.Text = Core.L.T("正在读取媒体信息…");
        ShowEmpty();

        var mi = await Ff.ProbeAsync(file);
        if (mi == null)
        {
            _empty.Text = Core.L.T("无法读取媒体信息（不是媒体文件，或 ffprobe 不可用）。");
            ShowEmpty();
            return;
        }

        var text = new StringBuilder();
        var videos = mi.Streams.FindAll(s => s.Type == "video");
        var audios = mi.Streams.FindAll(s => s.Type == "audio");
        var subs = mi.Streams.FindAll(s => s.Type == "subtitle");

        AddSection("General #1", new List<(string, string)>
        {
            ("容器", mi.Format),
            ("总码率", BitrateText(mi.BitRate)),
            ("大小", $"{(mi.Size / 1024.0 / 1024.0):0.0#} MiB"),
            ("时长", ClockText(mi.Duration)),
        }, text);

        foreach (var v in videos)
        {
            var size = StreamSize(mi, v);
            var rows = new List<(string, string)>
            {
                ("Profile", ProfileText(v)),
                ("码率", BitrateText(v.BitRate)),
                ("文件大小", size > 0 ? $"{size / 1024.0 / 1024.0:0.0#} MiB ({size * 100.0 / Math.Max(1, mi.Size):0}%)" : "-"),
                ("分辨率", $"{v.Width}x{v.Height}"),
                ("画面比例", AspectText(v.Width, v.Height, v.DisplayAspect)),
                ("像素宽高比", PixelAspectText(v.PixelAspect)),
                ("帧率", v.Fps > 0 ? $"{v.Fps:0.000} FPS" : "-"),
                ("色彩空间", ColorSpaceText(v.PixelFormat)),
                ("色度抽样", ChromaText(v.PixelFormat)),
                ("位深度", BitDepthText(v)),
                ("编码时间", EncodedDateText(v.EncodedDate ?? mi.CreationTime)),
            };
            if (v.Frames > 0) rows.Add(("总帧数", v.Frames.ToString()));
            AddSection($"Video #{v.Index}", rows, text);
        }

        foreach (var a in audios)
        {
            var size = StreamSize(mi, a);
            var rows = new List<(string, string)>
            {
                ("大小", size > 0 ? $"{size / 1024.0 / 1024.0:0.0#} MiB ({size * 100.0 / Math.Max(1, mi.Size):0}%)" : "-"),
                ("码率", BitrateText(a.BitRate)),
                ("采样率", a.SampleRate > 0 ? $"{a.SampleRate / 1000.0:0.0#} kHz" : "-"),
                ("声道数", a.Channels > 0 ? a.Channels.ToString() : "-"),
            };
            if (BitDepthText(a) != "-") rows.Add(("位深度", BitDepthText(a)));
            if (!string.IsNullOrEmpty(a.Language) && a.Language != "und") rows.Add(("语言", a.Language!));
            AddSection($"Audio #{a.Index}", rows, text);
        }

        foreach (var s in subs)
        {
            var rows = new List<(string, string)>();
            if (!string.IsNullOrEmpty(s.Language) && s.Language != "und") rows.Add(("语言", s.Language!));
            if (!string.IsNullOrEmpty(s.Title)) rows.Add(("标题", s.Title!));
            if (rows.Count == 0) rows.Add(("编解码", s.Codec));
            AddSection($"Text #{s.Index}", rows, text);
        }

        AddSection("详细信息", DetailRows(mi), text);

        _plain = text.ToString();
        ShowTree();
        // 先让布局跑完再归零，否则 ChangeView 会被随后到来的重排覆盖，页面停在中间。
        _sections.UpdateLayout();
        _scroll.ChangeView(null, 0, null, true);
        DispatcherQueue.TryEnqueue(() => _scroll.ChangeView(null, 0, null, true));
    }

    private void AddSection(string title, List<(string Key, string Value)> rows, StringBuilder text)
    {
        var left = new StackPanel { Spacing = 4 };
        var right = new StackPanel { Spacing = 4 };
        var half = (rows.Count + 1) / 2;
        for (int i = 0; i < rows.Count; i++)
        {
            var target = i < half ? left : right;
            target.Children.Add(Row(rows[i].Key, rows[i].Value));
            text.AppendLine($"  {rows[i].Key} : {rows[i].Value}");
        }

        var grid = new Grid { ColumnSpacing = 28 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);

        var content = new StackPanel { Spacing = 4, Margin = new Thickness(4, 2, 4, 6) };
        content.Children.Add(grid);

        var expander = new Expander
        {
            Header = new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
            Content = content,
            IsExpanded = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinHeight = 0,
        };
        _sections.Children.Add(expander);
    }

    private static Grid Row(string key, string value)
    {
        var g = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 1, 0, 1) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var k = new TextBlock
        {
            Text = Core.L.T(key),
            Foreground = S.Hint,
            FontFamily = S.UiFont,
            FontSize = S.FontSize,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Top,
        };
        var v = new TextBlock
        {
            Text = value,
            FontFamily = S.UiFont,
            FontSize = S.FontSize,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetColumn(k, 0);
        Grid.SetColumn(v, 1);
        g.Children.Add(k);
        g.Children.Add(v);
        return g;
    }

    private static List<(string, string)> DetailRows(MediaInfo mi)
    {
        var rows = new List<(string, string)>();
        foreach (var s in mi.Streams)
        {
            rows.Add(("ID", s.Index.ToString()));
            rows.Add(("Format", string.IsNullOrEmpty(s.CodecLong) ? s.Codec : s.CodecLong!));
            if (!string.IsNullOrEmpty(s.Profile)) rows.Add(("Format profile", ProfileText(s)));
            if (!string.IsNullOrEmpty(s.CodecTag) && s.CodecTag != "none") rows.Add(("Codec ID", s.CodecTag!));
            var dur = s.StreamDuration > 0 ? s.StreamDuration : (s.Frames > 0 && s.Fps > 0 ? s.Frames / s.Fps : 0);
            if (dur > 0) rows.Add(("Duration", ClockText(dur)));
            if (s.BitRate > 0) rows.Add(("Bit rate", BitrateText(s.BitRate)));
            if (s.Width > 0) rows.Add(("Width", s.Width.ToString()));
            if (s.Height > 0) rows.Add(("Height", s.Height.ToString()));
            if (!string.IsNullOrEmpty(s.DisplayAspect)) rows.Add(("Display aspect ratio", s.DisplayAspect!));
            if (s.Fps > 0) rows.Add(("Frame rate", $"{s.Fps:0.000} FPS"));
            if (!string.IsNullOrEmpty(s.ColorSpace)) rows.Add(("Color space", s.ColorSpace!));
            if (!string.IsNullOrEmpty(s.ColorRange)) rows.Add(("Color range", s.ColorRange!));
            if (!string.IsNullOrEmpty(s.PixelAspect)) rows.Add(("Pixel aspect ratio", s.PixelAspect!));
            if (!string.IsNullOrEmpty(s.PixelFormat)) rows.Add(("Pixel format", s.PixelFormat!));
            if (BitDepthText(s) != "-") rows.Add(("Bit depth", BitDepthText(s)));
            if (s.SampleRate > 0) rows.Add(("Sampling rate", $"{s.SampleRate / 1000.0:0.0#} kHz"));
            if (s.Channels > 0) rows.Add(("Channel(s)", s.Channels.ToString()));
            if (!string.IsNullOrEmpty(s.Title)) rows.Add(("Title", s.Title!));
            if (!string.IsNullOrEmpty(s.HandlerName)) rows.Add(("Handler name", s.HandlerName!));
            if (!string.IsNullOrEmpty(s.EncodedDate)) rows.Add(("Encoded date", EncodedDateText(s.EncodedDate)));
        }
        return rows;
    }

    private static long StreamSize(MediaInfo mi, StreamInfo s)
    {
        if (s.StreamSize > 0) return s.StreamSize;
        var dur = s.StreamDuration > 0 ? s.StreamDuration : mi.Duration;
        if (s.BitRate > 0 && dur > 0) return (long)(s.BitRate * dur / 8.0);
        return 0;
    }

    private static string BitrateText(long bps)
    {
        if (bps <= 0) return "-";
        if (bps >= 1_000_000) return $"{bps / 1_000_000.0:0.0##} Mb/s";
        return $"{bps / 1000.0:0###} kb/s";
    }

    private static string ClockText(double seconds)
    {
        if (seconds <= 0) return "-";
        var t = TimeSpan.FromSeconds(seconds);
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds:000}";
        return $"{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds:000}";
    }

    private static string ProfileText(StreamInfo s)
    {
        var profile = s.Profile ?? "";
        if (string.IsNullOrEmpty(profile) || s.Level <= 0) return profile;
        var codec = s.Codec.ToLowerInvariant();
        var lv = codec == "hevc" ? s.Level / 30.0 : s.Level / 10.0;
        var lvText = lv.ToString("0.#", CultureInfo.InvariantCulture);
        return $"{profile}@L{lvText}@{profile}";
    }

    private static string AspectText(int w, int h, string? dar)
    {
        if (w <= 0 || h <= 0) return "-";
        var ratio = (double)w / h;
        var gcd = Gcd(w, h);
        var simple = gcd > 0 ? $"{w / gcd}:{h / gcd}" : $"{ratio:0.###}:1";
        return $"{simple}({ratio:0.###})";
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0)
        {
            var t = a % b;
            a = b;
            b = t;
        }
        return a;
    }

    private static string PixelAspectText(string? sar)
    {
        if (string.IsNullOrEmpty(sar) || sar == "0:1" || sar == "N/A") return "1.000";
        var parts = sar.Split(':');
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0)
            return (n / d).ToString("0.000", CultureInfo.InvariantCulture);
        return "1.000";
    }

    private static string ColorSpaceText(string? pixFmt)
    {
        if (string.IsNullOrEmpty(pixFmt)) return "-";
        if (pixFmt.StartsWith("yuv", StringComparison.OrdinalIgnoreCase) ||
            pixFmt.StartsWith("nv", StringComparison.OrdinalIgnoreCase)) return "YUV";
        if (pixFmt.StartsWith("gbr", StringComparison.OrdinalIgnoreCase) ||
            pixFmt.StartsWith("rgb", StringComparison.OrdinalIgnoreCase)) return "RGB";
        if (pixFmt.StartsWith("gray", StringComparison.OrdinalIgnoreCase)) return "Gray";
        return "-";
    }

    private static string ChromaText(string? pixFmt)
    {
        if (string.IsNullOrEmpty(pixFmt)) return "-";
        var p = pixFmt.ToLowerInvariant();
        if (p.Contains("420")) return "4:2:0";
        if (p.Contains("422")) return "4:2:2";
        if (p.Contains("444")) return "4:4:4";
        if (p.Contains("411")) return "4:1:1";
        return "-";
    }

    private static string BitDepthText(StreamInfo s)
    {
        if (s.BitsPerSample > 0) return s.BitsPerSample + " bits";
        if (s.BitDepth > 0) return s.BitDepth + " bits";
        var p = s.PixelFormat ?? "";
        foreach (var suffix in new[] { "10le", "10be", "12le", "12be", "16le", "16be" })
        {
            if (p.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return suffix[..2] + " bits";
        }
        if (p.Length > 0) return "8 bits";
        return "-";
    }

    private static string EncodedDateText(string? iso)
    {
        if (string.IsNullOrEmpty(iso)) return "-";
        if (DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
            return "UTC " + dto.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        return iso;
    }

    private void Copy()
    {
        if (string.IsNullOrEmpty(_plain)) return;
        try
        {
            var dp = new DataPackage();
            dp.SetText(_plain);
            Clipboard.SetContent(dp);
        }
        catch { }
    }

    private void Play()
    {
        if (string.IsNullOrEmpty(_current) || !File.Exists(_current)) return;
        try
        {
            if (!string.IsNullOrEmpty(Tools.Player) && File.Exists(Tools.Player))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Tools.Player, _current) { UseShellExecute = false });
            else
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_current) { UseShellExecute = true });
        }
        catch { }
    }
}
