using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;

namespace MarukoToolbox.Core;

/// <summary>Fine-grained progress: used to show frames / fps / ETA next to the bar.</summary>
public readonly record struct JobProgress(
    double Fraction,
    double Fps = 0,
    double FramesDone = 0,
    double FramesTotal = 0,
    TimeSpan Eta = default);

/// <summary>Per-job state handed to the body of <see cref="Job.RunAsync"/>.</summary>
public sealed class JobContext
{
    private readonly List<string> _recent = new();
    private readonly object _gate = new();

    public Action<string> Log = _ => { };
    public Action<double> Progress = _ => { };
    /// <summary>Optional richer progress callback (frames / fps / ETA).</summary>
    public Action<JobProgress> Detailed = _ => { };
    /// <summary>Lets the batch loop update the window title while it walks the queue.</summary>
    public Action<string> Title = _ => { };
    public CancellationToken Token { get; internal set; }

    /// <summary>Media duration in seconds; drives the progress bar when &gt; 0.</summary>
    public double ExpectedSeconds { get; set; }

    /// <summary>Frame count of the current source, used for the "frame x / y" readout.</summary>
    public double ExpectedFrames { get; set; }

    public IReadOnlyList<string> RecentLines
    {
        get { lock (_gate) return _recent.ToArray(); }
    }

    internal void Remember(string line)
    {
        lock (_gate)
        {
            _recent.Add(line);
            if (_recent.Count > 400) _recent.RemoveRange(0, 200);
        }
    }

    /// <summary>Last few non-empty lines, used as the short error summary.</summary>
    public string Tail(int lines = 4)
    {
        var src = RecentLines.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        var tail = src.Skip(Math.Max(0, src.Count - lines))
                      .Select(l => l.Trim())
                      .ToArray();
        var text = string.Join(" | ", tail);
        return text.Length <= 600 ? text : text[^600..];
    }

    public async Task RunAsync(IReadOnlyList<string> args)
    {
        if (string.IsNullOrEmpty(Tools.Ffmpeg)) throw new InvalidOperationException("未找到 ffmpeg，请在设置页指定路径。");
        int code = await Runner.RunAsync(Tools.Ffmpeg, args, line =>
        {
            Remember(line);
            Log(line);
            var t = Runner.ParseTime(line);
            if (t >= 0 && ExpectedSeconds > 0)
            {
                var frac = Math.Clamp(t / ExpectedSeconds, 0, 1);
                Detailed(new JobProgress(
                    frac,
                    0,
                    ExpectedFrames > 0 ? frac * ExpectedFrames : 0,
                    ExpectedFrames,
                    ExpectedSeconds > 0 ? TimeSpan.FromSeconds(Math.Max(0, ExpectedSeconds - t)) : default));
            }
        }, Token).ConfigureAwait(false);
        if (code != 0)
        {
            throw new InvalidOperationException(code == -13 || Tail().Contains("Permission denied", StringComparison.OrdinalIgnoreCase)
                ? "输出文件无法写入（权限不足）。请换一个可写目录，或直接用资源管理器双击运行本程序后再压制。"
                : "编码器返回错误（退出码 " + code + "）。");
        }
    }

    /// <summary>Runs an encode in-process through the bundled engine, falling back to ffmpeg on failure.</summary>
    public async Task RunHandBrakeAsync(HbSpec spec)
    {
        Exception? engineError = null;

        // Hardware encoders (NVENC/AMF/QSV) can take the whole process down inside libhb when the
        // driver rejects the session, so those always go through ffmpeg where a failure is catchable.
        bool forceFfmpeg = HbCatalog.EncoderByName(spec.Encoder)?.Hardware == true;

        if (HbCore.Available && !forceFfmpeg)
        {
            try { if (File.Exists(spec.Output)) File.Delete(spec.Output); } catch { }
            try
            {
                await HbCore.EncodeAsync(spec, info =>
                {
                    Progress(info.Fraction);
                    Detailed(info);
                }, line =>
                {
                    Remember(line);
                    Log(line);
                }, Token).ConfigureAwait(false);

                if (!File.Exists(spec.Output) || new FileInfo(spec.Output).Length == 0)
                    throw new InvalidOperationException("没有生成输出文件。");
                return;
            }
            catch (OperationCanceledException) when (Token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                engineError = ex;
                Remember("engine: " + ex.Message);
                Log("引擎未能完成本次编码（" + Short(ex.Message) + "），已自动改用 ffmpeg 重试…");
            }
        }

        try
        {
            await RunFfmpegFallbackAsync(spec).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(DescribeFailure(ex, engineError), ex);
        }
    }

    /// <summary>Same job expressed as an ffmpeg command line — used for hardware encoders and as fallback.</summary>
    private async Task RunFfmpegFallbackAsync(HbSpec spec)
    {
        try { if (File.Exists(spec.Output)) File.Delete(spec.Output); } catch { }

        var enc = HbCatalog.EncoderByName(spec.Encoder)?.Name ?? "x264";
        var job = new Cmd.VideoJob
        {
            Input = spec.Input,
            Output = spec.Output,
            Encoder = FfmpegEncoderFor(enc),
            Mode = spec.MultiPass ? "2pass" : spec.Bitrate > 0 ? "custom" : "crf",
            Crf = spec.Quality > 0 ? spec.Quality : 24,
            Bitrate = spec.Bitrate > 0 ? spec.Bitrate : 2500,
            Preset = string.IsNullOrWhiteSpace(spec.Speed) ? "medium" : spec.Speed,
            Width = spec.Width,
            Height = spec.Height,
            KeepResolution = spec.KeepResolution,
            StartFrame = spec.StartFrame,
            FrameCount = spec.FrameCount,
            Fps = ParseFps(spec.FpsText),
            AudioMode = spec.AudioMode,
            AudioBitrate = spec.AudioBitrate > 0 ? spec.AudioBitrate : 160,
            Subtitle = spec.SubtitleMode != "none" && !string.IsNullOrWhiteSpace(spec.SubtitleFile) ? spec.SubtitleFile : null,
            PassLogFile = Path.Combine(Path.GetTempPath(), "maruko2pass"),
        };

        foreach (var stage in Cmd.VideoStages(job))
            await RunAsync(stage).ConfigureAwait(false);

        if (!File.Exists(spec.Output) || new FileInfo(spec.Output).Length == 0)
            throw new InvalidOperationException("没有生成输出文件。");
    }

    /// <summary>Maps an engine encoder short name to the ffmpeg encoder label used by <see cref="Cmd"/>.</summary>
    private static string FfmpegEncoderFor(string name) => name.ToLowerInvariant() switch
    {
        "nvenc_h264" => "H.264 NVENC (N卡硬件)",
        "nvenc_h265" or "nvenc_h265_10bit" => "HEVC NVENC (N卡硬件)",
        "nvenc_av1" => "AV1 NVENC (N卡硬件)",
        "x264_10bit" => "x264 (H.264) 10bit",
        "x265" => "x265 (HEVC) 8bit",
        "x265_10bit" => "x265 (HEVC) 10bit",
        "x265_12bit" => "x265 (HEVC) 12bit",
        _ => "x264 (H.264) 8bit",
    };

    private static double ParseFps(string? text) => text switch
    {
        "23.976" => 24000.0 / 1001.0,
        "29.97" => 30000.0 / 1001.0,
        "59.94" => 60000.0 / 1001.0,
        _ => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0,
    };

    private static string Short(string message)
    {
        var line = message.Split('\n').FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? message;
        line = line.Trim();
        return line.Length <= 80 ? line : line[..80];
    }

    private static string DescribeFailure(Exception fallbackError, Exception? engineError)
    {
        var reason = Short(fallbackError.Message);
        if (reason.Contains("Permission denied", StringComparison.OrdinalIgnoreCase) || reason.Contains("权限", StringComparison.Ordinal))
            return "输出文件无法写入（权限不足）。请换一个可写目录，或直接用资源管理器双击运行本程序后再压制。";
        if (reason.Contains("No such file", StringComparison.Ordinal) || reason.Contains("Invalid data", StringComparison.Ordinal))
            return "源文件无法读取，请确认文件没有被其它程序占用。";
        var suffix = engineError is null ? "" : "（内置引擎：" + Short(engineError.Message) + "）";
        return "编码失败：" + reason + suffix;
    }
}

public static class Job
{
    private static readonly List<Window> Open = new();

    /// <summary>Queue counters so the progress window can show "done / total" in its title.</summary>
    public static int QueueTotal { get; private set; } = 1;
    public static int QueueDone { get; private set; }

    public static void BeginQueue(int total)
    {
        QueueTotal = Math.Max(1, total);
        QueueDone = 0;
    }

    private static void Track(Window w)
    {
        lock (Open) Open.Add(w);
        w.Closed += (_, _) => { lock (Open) Open.Remove(w); };
    }

    private static bool Dark()
    {
        var setting = App.Settings.Theme;
        if (setting == "深色") return true;
        if (setting == "浅色") return false;
        try
        {
            var bg = new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
            return bg.R < 128;
        }
        catch { return false; }
    }

    /// <summary>
    /// Runs <paramref name="body"/> in its own progress window. The window stays open when the job
    /// finishes (success or failure) so the result and the full log can be inspected.
    /// </summary>
    public static async Task<bool> RunAsync(string title, Func<JobContext, Task> body, string? fileName = null, bool autoCloseOnSuccess = false)
    {
        var owner = App.Window;
        if (owner is null) return false;

        bool dark = Dark();
        var textPrimary = new SolidColorBrush(dark ? Color.FromArgb(255, 0xE8, 0xE8, 0xE8) : Color.FromArgb(255, 0x20, 0x20, 0x20));
        var textSecond = new SolidColorBrush(dark ? Color.FromArgb(255, 0xA8, 0xA8, 0xA8) : Color.FromArgb(255, 0x5D, 0x5D, 0x5D));
        var errBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 0xFF, 0x99, 0xA4) : Color.FromArgb(255, 0xC4, 0x2B, 0x1C));
        var warnBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 0xF0, 0xC0, 0x6A) : Color.FromArgb(255, 0x9D, 0x5D, 0x00));
        var okBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 0x6C, 0xCB, 0x5A) : Color.FromArgb(255, 0x0F, 0x7B, 0x0F));
        var logBg = new SolidColorBrush(dark ? Color.FromArgb(255, 0x24, 0x24, 0x24) : Colors.White);
        var logBorder = new SolidColorBrush(dark ? Color.FromArgb(255, 0x3D, 0x3D, 0x3D) : Color.FromArgb(255, 0xE4, 0xE4, 0xE4));
        var pageBg = new SolidColorBrush(dark ? Color.FromArgb(255, 0x1F, 0x1F, 0x1F) : Color.FromArgb(255, 0xF3, 0xF3, 0xF3));

        // --- custom title bar so this window looks like the rest of the app ------------------
        var titleIcon = new Image { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app-44.png");
            if (File.Exists(iconPath)) titleIcon.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(iconPath));
        }
        catch { }

        var titleText = new TextBlock
        {
            Text = title,
            FontFamily = S.UiFont,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = textPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var titleBar = new Grid { Height = 32, Padding = new Thickness(12, 0, 0, 0), Background = new SolidColorBrush(Colors.Transparent) };
        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(titleIcon);
        titleStack.Children.Add(titleText);
        titleBar.Children.Add(titleStack);

        // --- status row: message on the left, counters on the right --------------------------
        var status = new TextBlock
        {
            Text = "正在准备…",
            FontFamily = S.UiFont,
            FontSize = S.FontSize,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = textPrimary,
        };
        var stats = new TextBlock
        {
            Text = "",
            FontFamily = S.UiFont,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Foreground = textSecond,
        };
        var statusRow = new Grid { ColumnSpacing = 12 };
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(status, 0);
        Grid.SetColumn(stats, 1);
        statusRow.Children.Add(status);
        statusRow.Children.Add(stats);

        // Keep the stock WinUI look (rounded track, native animation); only the margin is tuned.
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, IsIndeterminate = true };
        bar.Margin = new Thickness(0, 6, 0, 8);
        bar.Background = dark ? new SolidColorBrush(Color.FromArgb(255, 0x3A, 0x3A, 0x3A))
                              : new SolidColorBrush(Color.FromArgb(255, 0xE2, 0xE2, 0xE2));
        bar.Height = 8;

        var lines = new List<TextBlock>();
        var logList = new ListView
        {
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = false,
            Background = logBg,
            BorderBrush = logBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
        };
        var itemStyle = new Style(typeof(ListViewItem));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 1, 6, 1)));
        itemStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0.0));
        itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
        logList.ItemContainerStyle = itemStyle;

        var logHost = new Grid { MinHeight = 170 };
        logHost.Children.Add(logList);

        var cancelBtn = Ui.Btn("取消", 90);
        var openLogBtn = Ui.Btn("打开日志", 96);
        openLogBtn.IsEnabled = false;
        var closeBtn = Ui.Btn("关闭", 90);
        closeBtn.Visibility = Visibility.Collapsed;
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { openLogBtn, cancelBtn, closeBtn },
        };

        var content = new Grid { Padding = new Thickness(16, 6, 16, 16) };
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(statusRow, 0); content.Children.Add(statusRow);
        Grid.SetRow(bar, 1); bar.Margin = new Thickness(0, 8, 0, 10); content.Children.Add(bar);
        Grid.SetRow(logHost, 2); content.Children.Add(logHost);
        Grid.SetRow(buttons, 3); buttons.Margin = new Thickness(0, 10, 0, 0); content.Children.Add(buttons);

        var root = new Grid
        {
            Background = pageBg,
            // Make the built-in controls (buttons, list, scroll bars) follow our palette,
            // otherwise a light page can end up with dark-themed (white) text.
            RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light,
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(titleBar, 0); root.Children.Add(titleBar);
        Grid.SetRow(content, 1); root.Children.Add(content);

        var win = new Window { Title = title, Content = root };
        Track(win);
        // 任务窗是独立 Window，任务栏/预览缩略图用的是 AppWindow.Icon，必须单独设置。
        try
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(icoPath)) win.AppWindow.SetIcon(icoPath);
        }
        catch (Exception ex) { App.Trace("job icon failed: " + ex.Message); }
        var dq = win.DispatcherQueue;

        try
        {
            win.ExtendsContentIntoTitleBar = true;
            win.SetTitleBar(titleBar);
            var tb = win.AppWindow.TitleBar;
            tb.PreferredTheme = dark ? TitleBarTheme.Dark : TitleBarTheme.Light;
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
        }
        catch (Exception ex) { App.Trace("job titlebar failed: " + ex.Message); }

        var cts = new CancellationTokenSource();
        var ctx = new JobContext { Token = cts.Token };
        bool finished = false;
        bool closeRequested = false;
        bool closed = false;

        void SetTitle(string name)
        {
            // 批量压制时 body 跑在后台线程，直接改 UI 会抛 RPC_E_WRONG_THREAD (0x8001010E)。
            if (!win.DispatcherQueue.HasThreadAccess)
            {
                win.DispatcherQueue.TryEnqueue(() => SetTitle(name));
                return;
            }
            var suffix = QueueTotal > 1 ? $"（{Math.Min(QueueDone + 1, QueueTotal)}/{QueueTotal}）" : "";
            var full = name + suffix;
            if (!closed) titleText.Text = full;
            try { win.Title = full; } catch { }
        }

        // Closing while the job runs cancels it first; the window only disappears once the
        // encoder has actually stopped (closing mid-encode used to take the process down).
        win.AppWindow.Closing += (_, e) =>
        {
            if (finished) return;
            e.Cancel = true;
            closeRequested = true;
            status.Text = "正在停止…";
            cancelBtn.IsEnabled = false;
            try { cts.Cancel(); } catch { }
        };

        string logPath;
        try
        {
            var dir = Path.Combine(App.DataDir, "logs");
            Directory.CreateDirectory(dir);
            logPath = Path.Combine(dir, $"job-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        }
        catch
        {
            logPath = Path.Combine(Path.GetTempPath(), "maruko-job.log");
        }

        var sb = new StringBuilder();
        var pending = new List<string>();
        var pendingGate = new object();

        void Append(string line)
        {
            sb.AppendLine(line);
            lock (pendingGate) pending.Add(line);
        }

        void AddLine(string text, SolidColorBrush brush)
        {
            var tb = new TextBlock
            {
                Text = text.Length > 8000 ? text[..8000] : text,
                FontFamily = S.MonoFont,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Foreground = brush,
            };
            lines.Add(tb);
            if (lines.Count > 300)
            {
                lines.RemoveAt(0);
                logList.Items.RemoveAt(0);
            }
            logList.Items.Add(tb);
            logList.ScrollIntoView(tb);
        }

        void Flush()
        {
            if (closed) return;
            List<string> batch;
            lock (pendingGate)
            {
                if (pending.Count == 0) return;
                batch = new List<string>(pending);
                pending.Clear();
            }

            var grouped = new StringBuilder();
            SolidColorBrush? groupBrush = null;
            foreach (var line in batch)
            {
                var brush = ClassifyForDisplay(line, textPrimary, errBrush, warnBrush);
                if (groupBrush is null) { groupBrush = brush; grouped.Clear(); }
                else if (brush.Color != groupBrush.Color)
                {
                    AddLine(grouped.ToString(), groupBrush);
                    grouped.Clear();
                    groupBrush = brush;
                }
                grouped.AppendLine(line);
            }
            if (groupBrush is not null && grouped.Length > 0) AddLine(grouped.ToString(), groupBrush);
        }

        var flushTimer = dq.CreateTimer();
        flushTimer.Interval = TimeSpan.FromMilliseconds(120);
        flushTimer.Tick += (_, _) => Flush();
        flushTimer.Start();

        ctx.Log = Append;
        ctx.Title = SetTitle;

        var started = DateTime.Now;
        var lastShown = -1.0;
        void ShowProgress(JobProgress info)
        {
            if (Math.Abs(info.Fraction - lastShown) < 0.002 && info.Fraction < 1) return;
            lastShown = info.Fraction;
            dq.TryEnqueue(() =>
            {
                if (closed || finished) return;
                bar.IsIndeterminate = false;
                bar.Value = Math.Clamp(info.Fraction, 0, 1);
                status.Text = "正在渲染 " + (info.Fraction * 100).ToString("0") + "%";

                var total = info.FramesTotal > 0 ? info.FramesTotal : ctx.ExpectedFrames;
                var doneFrames = info.FramesTotal > 0 ? info.FramesDone : info.Fraction * total;
                var parts = new List<string>();
                if (total > 0)
                    parts.Add($"第 {doneFrames:0} / {total:0} 帧");
                else if (info.Fraction > 0)
                    parts.Add((info.Fraction * 100).ToString("0") + "%");
                if (info.Fps > 0) parts.Add(info.Fps.ToString("0.0") + " fps");
                if (info.Eta > TimeSpan.Zero && info.Eta < TimeSpan.FromDays(1))
                    parts.Add("剩余 " + FormatDuration(info.Eta));
                stats.Text = string.Join(" · ", parts);
            });
        }

        ctx.Detailed = ShowProgress;
        ctx.Progress = p => ctx.Detailed(new JobProgress(p));

        cancelBtn.Click += (_, _) =>
        {
            status.Text = "正在取消…";
            cancelBtn.IsEnabled = false;
            try { cts.Cancel(); } catch { }
        };
        closeBtn.Click += (_, _) => { try { win.Close(); } catch { } };
        openLogBtn.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("notepad.exe", "\"" + logPath + "\"") { UseShellExecute = true }); }
            catch { }
        };

        win.Activate();

        try
        {
            var scale = root.XamlRoot?.RasterizationScale ?? owner.Content?.XamlRoot?.RasterizationScale ?? 1.25;
            int w = (int)(760 * scale), h = (int)(500 * scale);
            win.AppWindow.Resize(new SizeInt32(w, h));
            var area = DisplayArea.GetFromWindowId(win.AppWindow.Id, DisplayAreaFallback.Primary);
            win.AppWindow.Move(new PointInt32(
                area.WorkArea.X + Math.Max(0, (area.WorkArea.Width - w) / 2),
                area.WorkArea.Y + Math.Max(0, (area.WorkArea.Height - h) / 2)));
        }
        catch (Exception ex) { App.Trace("job window sizing failed: " + ex.Message); }

        SetTitle(fileName ?? title);

        var completion = new TaskCompletionSource<(bool Cancelled, Exception? Error)>(TaskCreationOptions.RunContinuationsAsynchronously);

        _ = Task.Run(async () =>
        {
            bool cancelledRun = false;
            Exception? errorRun = null;
            try { await body(ctx).ConfigureAwait(false); }
            catch (OperationCanceledException) { cancelledRun = true; }
            catch (Exception ex) { errorRun = ex; }
            finally
            {
                try { File.WriteAllText(logPath, sb.ToString(), Encoding.UTF8); } catch { }
                completion.TrySetResult((cancelledRun, errorRun));

                dq.TryEnqueue(() =>
                {
                    finished = true;
                    flushTimer.Stop();
                    if (closed) return;

                    var elapsed = DateTime.Now - started;
                    cancelBtn.Visibility = Visibility.Collapsed;
                    closeBtn.Visibility = Visibility.Visible;
                    closeBtn.IsEnabled = true;
                    openLogBtn.IsEnabled = true;

                    if (errorRun != null)
                    {
                        bar.IsIndeterminate = false;
                        bar.Value = 0;
                        bar.Foreground = errBrush;
                        status.Foreground = errBrush;
                        var errText = CoreText(errorRun.Message);
                        if (string.IsNullOrWhiteSpace(errText)) errText = errorRun.GetType().Name + "（没有错误描述）";
                        Append("异常详情：" + errorRun);
                        status.Text = "任务失败：" + errText + "\n日志文件：" + logPath;
                        stats.Text = "";
                        Append("任务失败：" + CoreText(errorRun.Message));
                        Flush();
                        return;
                    }

                    if (cancelledRun)
                    {
                        status.Foreground = textSecond;
                        status.Text = "已取消（用时 " + FormatDuration(elapsed) + "）。";
                        bar.Value = 0;
                        stats.Text = "";
                        if (closeRequested) { try { win.Close(); } catch { } }
                        return;
                    }

                    bar.IsIndeterminate = false;
                    bar.Value = 1;
        bar.Foreground = okBrush;
        status.Foreground = textPrimary;
                    status.Text = "渲染完成 · 用时 " + FormatDuration(elapsed);
                    QueueDone++;
                    // 批量模式下：成功后自动关窗，让下一个文件开新窗口。
                    if (autoCloseOnSuccess) { var t = dq.CreateTimer(); t.Interval = TimeSpan.FromMilliseconds(900); t.IsRepeating = false; t.Tick += (_, _) => { try { t.Stop(); } catch { } try { if (!closed) win.Close(); } catch { } }; t.Start(); }
                    Append("渲染完成：" + (fileName ?? title));
                    Flush();
                });
            }
        });

        var result = await completion.Task;
        return result.Error is null && !result.Cancelled;
    }

    private static string FormatDuration(TimeSpan span)
    {
        if (span.TotalHours >= 1) return $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}";
        return $"{span.Minutes:00}:{span.Seconds:00}";
    }

    /// <summary>Only the essential sentence is shown in the red headline; the rest lives in the log.</summary>
    private static string CoreText(string message)
    {
        var text = message.Replace("HandBrake 编码失败：", "").Replace("HandBrake 没有生成输出文件。", "没有生成输出文件。");
        var line = text.Split('\n').FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? text;
        if (line.Length > 160) line = line[..160] + "…";
        return line;
    }

    private static readonly System.Text.RegularExpressions.Regex ZeroErrors =
        new(@"\b(0\s+(decoder\s+|encoder\s+)?errors?|errors?\s*[:=]\s*0)\b",
            System.Text.RegularExpressions.RegexOptions.Compiled);

    private static SolidColorBrush ClassifyForDisplay(string line, SolidColorBrush normal, SolidColorBrush err, SolidColorBrush warn)
    {
        var lower = line.ToLowerInvariant();
        // "0 decoder errors" / "errors: 0" 是成功汇报，不要刷成红色。
        if (ZeroErrors.IsMatch(lower)) return normal;
        if (lower.Contains("error") || lower.Contains("failed") || lower.Contains("失败") || lower.Contains("无法"))
            return err;
        if (lower.Contains("warning") || lower.Contains("deprecat") || lower.Contains("警告") || lower.Contains("忽略"))
            return warn;
        return normal;
    }
}
