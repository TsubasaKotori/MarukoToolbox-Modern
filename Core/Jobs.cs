using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MarukoToolbox.Core;

public enum JobStatus
{
    Pending,
    Running,
    Paused,
    Completed,
    Failed,
    Cancelled,
}

public readonly record struct JobRunResult(JobStatus Status, string? ErrorMessage = null, string? LogPath = null)
{
    public bool Succeeded => Status == JobStatus.Completed;
    public bool WasCancelled => Status == JobStatus.Cancelled;
}

/// <summary>Fine-grained progress: fraction, fps, encoding speed multiplier, frames, ETA, and estimated output size.</summary>
public readonly record struct JobProgress(
    double Fraction,
    double Fps = 0,
    double FramesDone = 0,
    double FramesTotal = 0,
    TimeSpan Eta = default,
    double Speed = 0,
    long EstimatedOutputBytes = 0);

/// <summary>Per-job execution context handed to every task body.</summary>
public sealed class JobContext
{
    private readonly List<string> _recent = new();
    private readonly object _gate = new();

    public Action<string> Log = _ => { };
    public Action<double> Progress = _ => { };
    public Action<JobProgress> Detailed = _ => { };
    public Action<string> Title = _ => { };
    public Action<string> OutputPathChanged = _ => { };
    public Action<string> CommandPreviewChanged = _ => { };
    public CancellationToken Token { get; internal set; }
    internal ProcessController Controller { get; } = new();

    public double ExpectedSeconds { get; set; }
    public double ExpectedFrames { get; set; }
    public double ProgressTimeOffsetSeconds { get; set; }
    public double StageOffset { get; set; }
    public double StageScale { get; set; } = 1.0;

    private static readonly Regex HandBrakeProgressRx = new(
        @"Encoding:\s+task\s+(\d+)\s+of\s+(\d+),\s+(\d+(?:\.\d+)?)\s*%(?:.*?\((\d+(?:\.\d+)?)\s*fps)?(?:.*?ETA\s+(\d+)h(\d+)m(\d+)s)?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex MkvMergeProgressRx = new(
        @"^Progress:\s*(\d+)%",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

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

    public string Tail(int lines = 4)
    {
        var src = RecentLines.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        var tail = src.Skip(Math.Max(0, src.Count - lines)).Select(l => l.Trim()).ToArray();
        var text = string.Join(" | ", tail);
        return text.Length <= 600 ? text : text[^600..];
    }

    /// <summary>
    /// Runs an FFmpeg command using structured `-progress pipe:1 -nostats` so stdout reports exact metrics
    /// (real wall-clock ETA, fps, speed, estimated size) while stderr carries clean diagnostic logs.
    /// </summary>
    public async Task RunFfmpegAsync(IReadOnlyList<string> args)
    {
        if (!Tools.HasFfmpeg)
            throw new InvalidOperationException(L.T("未找到 ffmpeg，请在设置 → 组件中心下载或指定路径。"));

        var withProgress = Cmd.WithProgressPipe(args);
        Log("$ " + Runner.FormatCommandLine(Tools.Ffmpeg, args));

        var parser = new FfmpegProgressParser();
        var sw = Stopwatch.StartNew();
        var prio = Runner.ParsePriority(TaskQueue.SettingsProvider?.Invoke().ProcessPriority);

        int code = await Runner.RunSeparatedAsync(
            Tools.Ffmpeg,
            withProgress,
            onStdout: line =>
            {
                if (!parser.Feed(line, out var s)) return;
                double effectiveOutSec = Math.Max(0, s.OutTimeSeconds - ProgressTimeOffsetSeconds);
                double rawFrac = 0;
                if (s.IsEnd) rawFrac = 1;
                else if (ExpectedSeconds > 0 && effectiveOutSec > 0)
                    rawFrac = Math.Clamp(effectiveOutSec / ExpectedSeconds, 0, 0.999);
                else if (ExpectedFrames > 0 && s.Frame > 0)
                    rawFrac = Math.Clamp(s.Frame / ExpectedFrames, 0, 0.999);

                var frac = Math.Clamp(StageOffset + rawFrac * StageScale, 0, 1);

                TimeSpan eta = default;
                if (rawFrac > 0.005 && rawFrac < 1)
                {
                    if (s.Speed > 0.01 && ExpectedSeconds > 0 && effectiveOutSec >= 0)
                    {
                        var remMedia = Math.Max(0, ExpectedSeconds - effectiveOutSec);
                        var remSec = remMedia / s.Speed;
                        if (remSec > 0 && remSec < 86400 * 7) eta = TimeSpan.FromSeconds(remSec);
                    }
                    else
                    {
                        var remWall = sw.Elapsed.TotalSeconds * (1 - rawFrac) / rawFrac;
                        if (remWall > 0 && remWall < 86400 * 7) eta = TimeSpan.FromSeconds(remWall);
                    }
                }

                long estBytes = (rawFrac > 0.02 && s.TotalSizeBytes > 0)
                    ? (long)(s.TotalSizeBytes / rawFrac)
                    : s.TotalSizeBytes;

                var doneFrames = s.Frame > 0 ? s.Frame : (ExpectedFrames > 0 ? rawFrac * ExpectedFrames : 0);
                Detailed(new JobProgress(frac, s.Fps, doneFrames, ExpectedFrames, eta, s.Speed, estBytes));
            },
            onStderr: line =>
            {
                Remember(line);
                Log(line);
            },
            ct: Token,
            priority: prio,
            controller: Controller).ConfigureAwait(false);

        if (code != 0)
        {
            throw new InvalidOperationException(
                code == -13 || Tail().Contains("Permission denied", StringComparison.OrdinalIgnoreCase)
                    ? L.T("输出文件无法写入（权限不足）。请换一个可写目录，或直接用资源管理器双击运行本程序后再压制。")
                    : L.F("FFmpeg 返回错误（退出码 {0}）：{1}", "FFmpeg failed (exit code {0}): {1}", code, Tail(2)));
        }
    }

    /// <summary>Backward-compatible alias delegating to <see cref="RunFfmpegAsync"/>.</summary>
    public Task RunAsync(IReadOnlyList<string> args) => RunFfmpegAsync(args);

    /// <summary>Runs a generic external executable (e.g. mkvmerge, HandBrakeCLI) with structured progress parsing.</summary>
    public async Task RunExternalAsync(string exe, IReadOnlyList<string> args)
    {
        Log("$ " + Runner.FormatCommandLine(exe, args));
        var prio = Runner.ParsePriority(TaskQueue.SettingsProvider?.Invoke().ProcessPriority);
        int code = await Runner.RunAsync(exe, args, line =>
        {
            if (TryParseExternalProgress(line, out var jp))
            {
                Detailed(jp);
                return;
            }
            Remember(line);
            Log(line);
        }, Token, priority: prio, controller: Controller).ConfigureAwait(false);

        if (code != 0)
            throw new InvalidOperationException(L.F("外部程序返回错误（退出码 {0}）：{1}", "External tool failed (exit code {0}): {1}", code, Tail(2)));
    }

    internal static bool TryParseExternalProgress(string line, out JobProgress progress)
    {
        progress = default;
        if (string.IsNullOrWhiteSpace(line)) return false;

        var hb = HandBrakeProgressRx.Match(line);
        if (hb.Success && double.TryParse(hb.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
        {
            int.TryParse(hb.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var taskIdx);
            int.TryParse(hb.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var totalTasks);
            double frac = totalTasks > 1
                ? Math.Clamp(((Math.Clamp(taskIdx, 1, totalTasks) - 1) + Math.Clamp(pct / 100.0, 0, 1)) / totalTasks, 0, 1)
                : Math.Clamp(pct / 100.0, 0, 1);

            double fps = 0;
            if (hb.Groups[4].Success)
                double.TryParse(hb.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out fps);
            TimeSpan eta = default;
            if (hb.Groups[5].Success &&
                int.TryParse(hb.Groups[5].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hh) &&
                int.TryParse(hb.Groups[6].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mm) &&
                int.TryParse(hb.Groups[7].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ss))
            {
                eta = new TimeSpan(hh, mm, ss);
            }
            progress = new JobProgress(frac, Fps: fps, Eta: eta);
            return true;
        }

        var mkv = MkvMergeProgressRx.Match(line.Trim());
        if (mkv.Success && int.TryParse(mkv.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mp))
        {
            progress = new JobProgress(Math.Clamp(mp / 100.0, 0, 1));
            return true;
        }

        return false;
    }

    /// <summary>Runs a multi-stage FFmpeg video job with combined progress across passes.</summary>
    public async Task RunVideoJobAsync(Cmd.VideoJob job)
    {
        string? ownedPassLog = null;
        if (string.IsNullOrEmpty(job.PassLogFile))
        {
            ownedPassLog = AppPaths.NewTempFile("passlog", ".log");
            job.PassLogFile = ownedPassLog;
        }
        double seekOffset = 0;
        if (job.SubtitleMode == "burn")
        {
            if (job.StartSeconds > 0) seekOffset = job.StartSeconds;
            else if (job.StartFrame > 0 && job.SourceFps > 0) seekOffset = job.StartFrame / job.SourceFps;
        }
        ProgressTimeOffsetSeconds = seekOffset;
        try
        {
            var stages = Cmd.VideoStages(job);
            if (stages.Count > 0)
                CommandPreviewChanged(Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", stages[0]));

            for (int i = 0; i < stages.Count; i++)
            {
                StageOffset = (double)i / stages.Count;
                StageScale = 1.0 / stages.Count;
                if (stages.Count > 1)
                    Log(L.F("=== 阶段 {0}/{1} ===", "=== Pass {0}/{1} ===", i + 1, stages.Count));
                await RunFfmpegAsync(stages[i]).ConfigureAwait(false);
            }
            StageOffset = 0;
            StageScale = 1.0;

            if (!File.Exists(job.Output) || new FileInfo(job.Output).Length == 0)
                throw new InvalidOperationException(L.T("没有生成输出文件。"));
        }
        finally
        {
            ProgressTimeOffsetSeconds = 0;
            StageOffset = 0;
            StageScale = 1.0;
            if (ownedPassLog != null)
            {
                job.PassLogFile = null;
                CleanupPassLogs(ownedPassLog);
            }
        }
    }

    private static void CleanupPassLogs(string passLogPrefix)
    {
        try
        {
            var dir = Path.GetDirectoryName(passLogPrefix);
            var name = Path.GetFileName(passLogPrefix);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name) || !Directory.Exists(dir)) return;
            foreach (var f in Directory.GetFiles(dir, name + "*"))
            {
                try { File.Delete(f); } catch { }
            }
        }
        catch { }
    }

    /// <summary>
    /// Runs an encode via the optional HandBrake engine:
    /// - Hardware encoders ALWAYS route to FFmpeg (architectural red line: driver failures must never crash UI).
    /// - Uses the out-of-process HandBrakeCLI.exe downloaded on demand from the component center (no libhb / hb.dll).
    /// - Automatically falls back to FFmpeg on non-cancellation engine failure.
    /// </summary>
    public async Task RunHandBrakeAsync(HbSpec spec)
    {
        var encInfo = Encoders.Resolve(spec.Encoder);
        bool requiresFfmpeg = HbCore.RequiresFfmpegFallback(spec);
        bool forceFfmpeg = encInfo.Hardware || HbCatalog.EncoderByName(spec.Encoder)?.Hardware == true || requiresFfmpeg;
        Exception? engineError = null;

        if (requiresFfmpeg)
            Log(L.T("检测到 HDR 转 SDR / 裁剪 / 自定义滤镜，将由 FFmpeg 引擎完整执行。"));

        if (!forceFfmpeg)
        {
            if (Tools.HasHandBrakeCli)
            {
                try
                {
                    var cliArgs = HbCore.BuildCliArgs(spec);
                    CommandPreviewChanged(Runner.FormatCommandLine(Tools.HandBrakeCli, cliArgs));
                    Log(L.T("使用独立进程 HandBrakeCLI 编码…"));
                    await RunExternalAsync(Tools.HandBrakeCli, cliArgs).ConfigureAwait(false);
                    if (File.Exists(spec.Output) && new FileInfo(spec.Output).Length > 0) return;
                    throw new InvalidOperationException(L.T("没有生成输出文件。"));
                }
                catch (OperationCanceledException) when (Token.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    engineError = ex;
                    Log(L.F("HandBrakeCLI 未能完成（{0}），尝试回退…", "HandBrakeCLI failed ({0}), falling back…", Short(ex.Message)));
                }
            }
            else
            {
                Log(L.T("未找到 HandBrakeCLI，将改用 FFmpeg 引擎。"));
            }
        }

        try
        {
            var job = ToVideoJob(spec);
            await RunVideoJobAsync(job).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (Token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            throw new InvalidOperationException(DescribeFailure(ex, engineError), ex);
        }
    }

    /// <summary>Converts an <see cref="HbSpec"/> cleanly into a unified <see cref="Cmd.VideoJob"/> without losing rate/FPS/filter/subtitle semantics.</summary>
    public static Cmd.VideoJob ToVideoJob(HbSpec spec)
    {
        var enc = Encoders.Resolve(spec.Encoder);
        var rateMode = !string.IsNullOrWhiteSpace(spec.RateMode)
            ? spec.RateMode
            : spec.MultiPass ? "twopass" : spec.Bitrate > 0 ? "bitrate" : "quality";
        return new Cmd.VideoJob
        {
            Input = spec.Input,
            Output = spec.Output,
            Container = spec.Container,
            Encoder = enc.Id,
            RateMode = rateMode,
            Quality = spec.Quality > 0 ? spec.Quality : 23,
            Bitrate = spec.Bitrate > 0 ? spec.Bitrate : 2500,
            TargetSizeMb = spec.TargetSizeMb > 0 ? spec.TargetSizeMb : 25,
            SourceDuration = spec.SourceDuration,
            SourceFps = spec.SourceFps,
            Speed = string.IsNullOrWhiteSpace(spec.Speed) ? "medium" : spec.Speed,
            HardwareDecode = string.IsNullOrWhiteSpace(spec.HardwareDecode)
                ? (TaskQueue.SettingsProvider?.Invoke().HardwareDecode ?? "auto")
                : spec.HardwareDecode,
            KeepResolution = spec.KeepResolution,
            Width = spec.Width,
            Height = spec.Height,
            TargetFps = spec.FpsText,
            Crop = spec.Crop,
            HdrToSdr = spec.HdrToSdr,
            ExtraFilter = spec.ExtraFilter,
            ExtraVideoParams = spec.ExtraVideoParams ?? "",
            AudioMode = spec.AudioMode switch
            {
                0 => "copy",
                2 => "none",
                3 => "opus",
                4 => "flac",
                _ => "aac",
            },
            AudioBitrate = spec.AudioBitrate > 0 ? spec.AudioBitrate : 160,
            AudioTrackIndex = spec.AudioTrackIndex,
            SubtitleMode = spec.SubtitleMode,
            SubtitleFile = spec.SubtitleFile,
            SubtitleTrackIndex = spec.SubtitleTrackIndex,
            StartSeconds = spec.StartSeconds,
            EndSeconds = spec.EndSeconds,
            StartFrame = spec.StartFrame,
            FrameCount = spec.FrameCount,
            Deinterlace = spec.Deinterlace,
            Threads = TaskQueue.SettingsProvider?.Invoke().Threads ?? 0,
            CustomFfmpegArgs = TaskQueue.SettingsProvider?.Invoke().CustomFfmpegArgs ?? "",
        };
    }

    private static string Short(string message)
    {
        var line = message.Split('\n').FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? message;
        return line.Length <= 100 ? line : line[..100];
    }

    private static string DescribeFailure(Exception fallbackError, Exception? engineError)
    {
        var reason = Short(fallbackError.Message);
        if (reason.Contains("Permission denied", StringComparison.OrdinalIgnoreCase) || reason.Contains("权限", StringComparison.Ordinal))
            return L.T("输出文件无法写入（权限不足）。请换一个可写目录，或直接用资源管理器双击运行本程序后再压制。");
        if (reason.Contains("No such file", StringComparison.Ordinal) || reason.Contains("Invalid data", StringComparison.Ordinal))
            return L.T("源文件无法读取，请确认文件没有被其它程序占用。");
        var suffix = engineError is null ? "" : $" (HandBrake: {Short(engineError.Message)})";
        return reason + suffix;
    }
}

/// <summary>One observable item inside the unified <see cref="TaskQueue"/>.</summary>
public sealed class QueueItem : ObservableObject
{
    private const int MaxLogLines = 300;
    private const int MaxLineChars = 8000;

    private readonly object _logGate = new();
    private readonly string[] _logBuffer = new string[MaxLogLines];
    private int _logHead;
    private int _logCount;
    private JobStatus _status = JobStatus.Pending;
    private double _progress;
    private string _statsText = "";
    private string _statusText = "";
    private string _errorMessage = "";
    private string _title = "";
    private string _commandPreview = "";

    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];
    public string Title { get => _title; set => SetProperty(ref _title, value); }
    public string FileName { get; init; } = "";
    public string OutputPath { get; set; } = "";
    public string EngineTag { get; init; } = "FFmpeg";
    public string CommandPreview { get => _commandPreview; set => SetProperty(ref _commandPreview, value); }
    public string LogPath { get; internal set; } = "";
    public int MaxRetries { get; init; }
    public DateTime CreatedAt { get; } = DateTime.Now;
    public DateTime? StartedAt { get; internal set; }
    public DateTime? FinishedAt { get; internal set; }

    public JobStatus Status
    {
        get => _status;
        internal set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(IsActive));
                OnPropertyChanged(nameof(IsRunning));
                OnPropertyChanged(nameof(IsPaused));
                OnPropertyChanged(nameof(CanCancel));
                OnPropertyChanged(nameof(CanPauseResume));
                OnPropertyChanged(nameof(CanRetry));
                OnPropertyChanged(nameof(CanOpenOutput));
                OnPropertyChanged(nameof(StatusBadge));
            }
        }
    }

    public double Progress { get => _progress; internal set => SetProperty(ref _progress, value); }
    public string StatsText { get => _statsText; internal set => SetProperty(ref _statsText, value); }
    public string StatusText { get => _statusText; internal set => SetProperty(ref _statusText, value); }
    public string ErrorMessage { get => _errorMessage; internal set => SetProperty(ref _errorMessage, value); }

    public bool IsActive => Status is JobStatus.Pending or JobStatus.Running or JobStatus.Paused;
    public bool IsRunning => Status == JobStatus.Running;
    public bool IsPaused => Status == JobStatus.Paused;
    public bool CanCancel => IsActive;
    public bool CanPauseResume => Status is JobStatus.Running or JobStatus.Paused;
    public bool CanRetry => Status is JobStatus.Failed or JobStatus.Cancelled;
    public bool CanOpenOutput => Status == JobStatus.Completed && !string.IsNullOrEmpty(OutputPath);

    public string StatusBadge => Status switch
    {
        JobStatus.Pending => L.T("等待中"),
        JobStatus.Running => L.T("运行中"),
        JobStatus.Paused => L.T("已暂停"),
        JobStatus.Completed => L.T("已完成"),
        JobStatus.Failed => L.T("已失败"),
        JobStatus.Cancelled => L.T("已取消"),
        _ => "",
    };

    internal Func<JobContext, Task> Body { get; init; } = _ => Task.CompletedTask;
    internal TaskCompletionSource<JobRunResult> Completion { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal CancellationTokenSource? Cts { get; set; }
    internal ProcessController? Controller { get; set; }
    internal volatile bool CancelRequested;
    internal bool RetryPending;
    internal bool Finalizing;
    internal HashSet<string> CreatedOutputs { get; } = new(StringComparer.OrdinalIgnoreCase);

    public event Action<string>? LogAppended;

    internal void AppendLogLine(string line)
    {
        var safe = line.Length > MaxLineChars ? line[..MaxLineChars] : line;
        lock (_logGate)
        {
            int writeIdx = (_logHead + _logCount) % MaxLogLines;
            _logBuffer[writeIdx] = safe;
            if (_logCount < MaxLogLines) _logCount++;
            else _logHead = (_logHead + 1) % MaxLogLines;
        }
        LogAppended?.Invoke(safe);
    }

    public IReadOnlyList<string> SnapshotLogs()
    {
        lock (_logGate)
        {
            if (_logCount == 0) return Array.Empty<string>();
            var copy = new string[_logCount];
            for (int i = 0; i < _logCount; i++)
                copy[i] = _logBuffer[(_logHead + i) % MaxLogLines];
            return copy;
        }
    }

    internal void ClearLogs()
    {
        lock (_logGate)
        {
            Array.Clear(_logBuffer, 0, _logBuffer.Length);
            _logHead = 0;
            _logCount = 0;
        }
    }

    internal JobProgress? LastProgress { get; set; }
    internal Func<string>? TitleFactory { get; init; }

    internal static string FormatProgressStats(JobProgress info)
    {
        var parts = new List<string>();
        if (info.FramesTotal > 0 && info.FramesDone > 0)
            parts.Add(L.F("{0:0}/{1:0} 帧", "{0:0}/{1:0} f", info.FramesDone, info.FramesTotal));
        if (info.Fps > 0.1)
            parts.Add($"{info.Fps:0.0} fps");
        if (info.Speed > 0.01)
            parts.Add($"{info.Speed:0.00}x");
        if (info.Eta > TimeSpan.Zero && info.Eta < TimeSpan.FromDays(2))
            parts.Add(L.F("剩余 {0}", "ETA {0}", TaskQueue.FormatDuration(info.Eta)));
        if (info.EstimatedOutputBytes > 0)
            parts.Add($"≈{info.EstimatedOutputBytes / 1024.0 / 1024.0:0.0} MB");
        return string.Join(" · ", parts);
    }

    internal void RefreshLanguage()
    {
        if (TitleFactory != null)
            Title = TitleFactory();
        if (LastProgress is { } lp && !string.IsNullOrEmpty(StatsText))
            StatsText = FormatProgressStats(lp);

        var elapsed = (FinishedAt ?? DateTime.Now) - (StartedAt ?? DateTime.Now);
        StatusText = Status switch
        {
            JobStatus.Pending => L.T("等待中"),
            JobStatus.Paused => L.T("已暂停"),
            JobStatus.Completed => FinishedAt.HasValue
                ? L.F("完成 · {0}", "Done · {0}", TaskQueue.FormatDuration(elapsed))
                : L.T("已完成"),
            JobStatus.Cancelled => FinishedAt.HasValue
                ? L.F("已取消 · {0}", "Cancelled · {0}", TaskQueue.FormatDuration(elapsed))
                : L.T("已取消"),
            JobStatus.Failed => L.F("失败：{0}", "Failed: {0}",
                string.IsNullOrEmpty(ErrorMessage) ? L.T("未知错误") : ErrorMessage.Split('\n').FirstOrDefault()?.Trim() ?? ErrorMessage),
            _ => StatusText,
        };
        OnPropertyChanged(nameof(StatusBadge));
    }
}

/// <summary>Immutable descriptor for one queue item; lets a whole batch be enqueued in one UI dispatch.</summary>
public sealed record QueueJobSpec(
    string Title,
    Func<JobContext, Task> Body,
    string? FileName = null,
    string? OutputPath = null,
    string EngineTag = "FFmpeg",
    string CommandPreview = "",
    int MaxRetries = 0);

/// <summary>
/// Unified, concurrency-controlled background task queue replacing the old "pop a new window per file" UX.
/// Streams logs directly to disk, drives Windows Taskbar progress, and triggers post-queue completion actions.
/// </summary>
public sealed class TaskQueue : ObservableObject
{
    public static TaskQueue Current { get; } = new();
    public static Func<AppSettings>? SettingsProvider { get; set; }
    public static Action<Action>? UiDispatcher { get; set; }

    private readonly object _gate = new();
    private readonly List<QueueItem> _running = new();
    private readonly List<QueueItem> _allItems = new();
    private QueueItem? _selected;
    private bool _prunedLogs;

    public ObservableCollection<QueueItem> Items { get; } = new();

    public QueueItem? SelectedItem
    {
        get => _selected;
        set => SetProperty(ref _selected, value);
    }

    public event Action? SummaryChanged;
    public event Action<QueueItem>? QueueOpenedRequested;
    public event Action<string, string?>? AllJobsCompleted; // (postAction, lastOutputPath)

    // Aggregate counters are recalculated in a single pass by NotifySummary() (UI thread); the getters
    // stay O(1) so the queue window, taskbar and header never walk the whole item list per property read.
    private int _activeCount;
    private int _runningCount;
    private int _pausedCount;
    private int _pendingCount;
    private int _failedCount;
    private int _completedCount;
    private int _cancelledCount;
    private double _overallProgress;
    private QueueItem? _runningSnapshot;

    public int ActiveCount => _activeCount;
    public int RunningCount => _runningCount;
    public int PausedCount => _pausedCount;
    public int PendingCount => _pendingCount;
    public int FailedCount => _failedCount;
    public int CompletedCount => _completedCount;
    public int CancelledCount => _cancelledCount;
    public int FinishedCount => _failedCount + _completedCount + _cancelledCount;
    public double OverallProgress => _overallProgress;

    public string SummaryText
    {
        get
        {
            var running = _runningSnapshot;
            if (running != null)
            {
                var pct = (int)Math.Round(running.Progress * 100);
                var extra = _pendingCount > 0 ? $" (+{_pendingCount})" : "";
                var stats = string.IsNullOrEmpty(running.StatsText) ? "" : " · " + running.StatsText;
                return $"{running.Title} · {pct}%{stats}{extra}";
            }
            if (_failedCount > 0)
                return L.F("队列空闲 · 完成 {0} · 失败 {1}", "Idle · {0} done · {1} failed", _completedCount, _failedCount);
            if (_completedCount > 0)
                return L.F("全部完成（{0} 项）", "All done ({0})", _completedCount);
            return L.T("空闲");
        }
    }

    private static void OnUi(Action action)
    {
        if (UiDispatcher != null) UiDispatcher(action);
        else action();
    }

    public QueueItem Enqueue(
        string title,
        Func<JobContext, Task> body,
        string? fileName = null,
        string? outputPath = null,
        string engineTag = "FFmpeg",
        string commandPreview = "",
        int maxRetries = 0,
        bool openWindow = true)
    {
        var item = CreateItem(title, body, fileName, outputPath, engineTag, commandPreview, maxRetries);
        lock (_gate) _allItems.Add(item);

        OnUi(() =>
        {
            Items.Add(item);
            SelectedItem ??= item;
            NotifySummary();
            if (openWindow) QueueOpenedRequested?.Invoke(item);
            Pump();
        });

        return item;
    }

    /// <summary>
    /// Enqueues a whole batch with a single UI dispatch, a single aggregate recalculation and a
    /// single pump request. Enqueuing items one by one would repeat all three per item.
    /// </summary>
    public IReadOnlyList<QueueItem> EnqueueRange(IEnumerable<QueueJobSpec> specs, bool openWindow = true)
    {
        var items = new List<QueueItem>();
        foreach (var spec in specs)
        {
            items.Add(CreateItem(spec.Title, spec.Body, spec.FileName, spec.OutputPath,
                spec.EngineTag, spec.CommandPreview, spec.MaxRetries));
        }
        if (items.Count == 0) return items;
        lock (_gate) _allItems.AddRange(items);

        OnUi(() =>
        {
            foreach (var item in items)
            {
                Items.Add(item);
                SelectedItem ??= item;
            }
            NotifySummary();
            if (openWindow) QueueOpenedRequested?.Invoke(items[0]);
            Pump();
        });

        return items;
    }

    private static QueueItem CreateItem(
        string title,
        Func<JobContext, Task> body,
        string? fileName,
        string? outputPath,
        string engineTag,
        string commandPreview,
        int maxRetries)
    {
        return new QueueItem
        {
            Title = title,
            FileName = fileName ?? "",
            OutputPath = outputPath ?? "",
            EngineTag = engineTag,
            CommandPreview = commandPreview,
            MaxRetries = Math.Max(0, maxRetries),
            Body = body,
            StatusText = L.T("等待中"),
        };
    }

    public void CancelItem(QueueItem item)
    {
        if (!item.IsActive) return;
        bool alreadyClaimed;
        bool isPending;
        CancellationTokenSource? cts;
        ProcessController? ctrl;
        TaskCompletionSource<JobRunResult> completion;
        lock (_gate)
        {
            if (item.Finalizing) return;
            alreadyClaimed = _running.Contains(item);
            isPending = !alreadyClaimed && item.Status == JobStatus.Pending && !item.RetryPending;
            item.CancelRequested = true;
            if (isPending) item.Finalizing = true;
            cts = item.Cts;
            ctrl = item.Controller;
            completion = item.Completion;
        }

        if (isPending)
        {
            int uiRan = 0;
            OnUi(() =>
            {
                Interlocked.Exchange(ref uiRan, 1);
                try
                {
                    if (item.Status == JobStatus.Pending)
                    {
                        item.Status = JobStatus.Cancelled;
                        item.StatusText = L.T("已取消");
                        item.FinishedAt = DateTime.Now;
                        NotifySummary();
                    }
                }
                finally
                {
                    lock (_gate) item.Finalizing = false;
                    completion.TrySetResult(new JobRunResult(JobStatus.Cancelled, null, item.LogPath));
                }
            });
            if (UiDispatcher == null && Interlocked.CompareExchange(ref uiRan, 1, 0) == 0)
            {
                lock (_gate) item.Finalizing = false;
                completion.TrySetResult(new JobRunResult(JobStatus.Cancelled, null, item.LogPath));
            }
            else if (UiDispatcher != null && Volatile.Read(ref uiRan) == 0)
            {
                _ = Task.Delay(500).ContinueWith(_ =>
                {
                    if (Volatile.Read(ref uiRan) == 0)
                    {
                        lock (_gate) item.Finalizing = false;
                        completion.TrySetResult(new JobRunResult(JobStatus.Cancelled, null, item.LogPath));
                    }
                }, TaskScheduler.Default);
            }
            return;
        }
        OnUi(() =>
        {
            bool finishing;
            lock (_gate) finishing = item.Finalizing;
            if (!finishing && item.IsActive) item.StatusText = L.T("正在取消…");
        });
        try { ctrl?.Resume(); } catch { }
        try { cts?.Cancel(); } catch { }
    }

    public void CancelAll()
    {
        List<QueueItem> active;
        lock (_gate) active = _allItems.Where(i => i.IsActive).ToList();
        foreach (var item in active)
            CancelItem(item);
    }

    /// <summary>Cancels all active items and waits for their child processes to terminate (force-killing on timeout).</summary>
    public async Task CancelAllAndWaitAsync(TimeSpan timeout)
    {
        List<QueueItem> active;
        lock (_gate) active = _allItems.Where(i => i.IsActive).ToList();
        if (active.Count == 0)
        {
            await Runner.KillAndWaitAllAsync(timeout).ConfigureAwait(false);
            return;
        }

        var completions = active.Select(i => i.Completion.Task).ToArray();
        foreach (var item in active)
            CancelItem(item);

        var allDone = Task.WhenAll(completions);
        var finished = await Task.WhenAny(allDone, Task.Delay(timeout)).ConfigureAwait(false);
        if (finished != allDone)
            await Runner.KillAndWaitAllAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
    }

    public void TogglePause(QueueItem item)
    {
        ProcessController? ctrl;
        JobStatus status;
        lock (_gate)
        {
            if (item.Finalizing) return;
            ctrl = item.Controller;
            status = item.Status;
        }
        if (status == JobStatus.Running && ctrl != null)
        {
            if (ctrl.Pause())
            {
                OnUi(() =>
                {
                    if (item.Status == JobStatus.Running)
                    {
                        item.Status = JobStatus.Paused;
                        item.StatusText = L.T("已暂停");
                        NotifySummary();
                    }
                });
            }
        }
        else if (status == JobStatus.Paused && ctrl != null)
        {
            if (ctrl.Resume())
            {
                OnUi(() =>
                {
                    if (item.Status == JobStatus.Paused)
                    {
                        item.Status = JobStatus.Running;
                        item.StatusText = L.T("运行中");
                        NotifySummary();
                    }
                });
            }
        }
    }

    public void RetryItem(QueueItem item)
    {
        lock (_gate)
        {
            if (item.Status is not (JobStatus.Failed or JobStatus.Cancelled) ||
                _running.Contains(item) ||
                item.RetryPending ||
                item.Finalizing)
            {
                return;
            }
            item.RetryPending = true;
            item.CancelRequested = false;
            item.Completion = new TaskCompletionSource<JobRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        OnUi(() =>
        {
            item.ClearLogs();
            item.StartedAt = null;
            item.FinishedAt = null;
            item.LastProgress = null;
            item.Status = JobStatus.Pending;
            item.Progress = 0;
            item.StatsText = "";
            item.ErrorMessage = "";
            item.StatusText = L.T("等待中");
            lock (_gate) item.RetryPending = false;
            SelectedItem = item;
            NotifySummary();
            Pump();
        });
    }

    public void RemoveItem(QueueItem item)
    {
        if (item.IsActive) CancelItem(item);
        lock (_gate) _allItems.Remove(item);
        OnUi(() =>
        {
            Items.Remove(item);
            if (SelectedItem == item) SelectedItem = Items.FirstOrDefault();
            NotifySummary();
        });
    }

    public void ClearFinished()
    {
        OnUi(() =>
        {
            var finished = Items.Where(i => !i.IsActive).ToList();
            lock (_gate)
            {
                foreach (var item in finished) _allItems.Remove(item);
            }
            foreach (var item in finished)
                Items.Remove(item);
            if (SelectedItem != null && !Items.Contains(SelectedItem))
                SelectedItem = Items.FirstOrDefault();
            NotifySummary();
        });
    }

    /// <summary>Clears completed and cancelled items while retaining failed ones so users keep error details and retry actions.</summary>
    public void ClearCompletedKeepFailed()
    {
        OnUi(() =>
        {
            var done = Items.Where(i => i.Status is JobStatus.Completed or JobStatus.Cancelled).ToList();
            lock (_gate)
            {
                foreach (var item in done) _allItems.Remove(item);
            }
            foreach (var item in done)
                Items.Remove(item);
            if (SelectedItem != null && !Items.Contains(SelectedItem))
                SelectedItem = Items.FirstOrDefault();
            NotifySummary();
        });
    }

    /// <summary>
    /// Returns normalized full output paths currently reserved by active (Pending / Running / Paused) queue items
    /// so subsequent batches or auto-named jobs never collide with in-flight outputs not yet written to disk.
    /// </summary>
    public HashSet<string> GetReservedOutputPaths()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<QueueItem> snapshot;
        lock (_gate) snapshot = new List<QueueItem>(_allItems);
        foreach (var item in snapshot)
        {
            if (!item.IsActive || string.IsNullOrWhiteSpace(item.OutputPath)) continue;
            try { set.Add(Path.GetFullPath(item.OutputPath)); }
            catch { set.Add(item.OutputPath); }
        }
        return set;
    }

    /// <summary>Re-localizes cached status labels on existing queue items after a runtime language switch.</summary>
    public void RefreshLanguage()
    {
        OnUi(() =>
        {
            foreach (var item in Items)
                item.RefreshLanguage();
            NotifySummary();
        });
    }

    public void Pump()
    {
        int maxConcurrent = Math.Clamp(SettingsProvider?.Invoke().MaxConcurrentJobs ?? 1, 1, 4);
        List<QueueItem> toStart = new();

        lock (_gate)
        {
            if (_running.Count >= maxConcurrent) return;
            var pending = _allItems.Where(i => i.Status == JobStatus.Pending && !i.CancelRequested && !i.RetryPending && !i.Finalizing && !_running.Contains(i)).ToList();
            foreach (var item in pending)
            {
                if (_running.Count >= maxConcurrent) break;
                _running.Add(item);
                toStart.Add(item);
            }
        }

        foreach (var item in toStart)
            _ = ExecuteItemAsync(item);
    }

    private async Task ExecuteItemAsync(QueueItem item)
    {
        if (!_prunedLogs)
        {
            _prunedLogs = true;
            _ = Task.Run(() => AppPaths.PruneOldLogs(100));
        }

        var completion = item.Completion;
        var cts = new CancellationTokenSource();
        var ctx = new JobContext { Token = cts.Token };
        lock (_gate)
        {
            item.Cts = cts;
            item.Controller = ctx.Controller;
            if (item.CancelRequested) cts.Cancel();
        }

        string trackedOutputPath = "";
        var preExistingByPath = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        void TrackOutputPath(string? path)
        {
            trackedOutputPath = path ?? "";
            if (string.IsNullOrEmpty(trackedOutputPath) || preExistingByPath.ContainsKey(trackedOutputPath))
                return;

            bool createdPreviouslyByThisJob;
            lock (_gate) createdPreviouslyByThisJob = item.CreatedOutputs.Contains(trackedOutputPath);
            bool existedBefore = !createdPreviouslyByThisJob && File.Exists(trackedOutputPath);
            preExistingByPath[trackedOutputPath] = existedBefore;
            if (!existedBefore)
            {
                lock (_gate) item.CreatedOutputs.Add(trackedOutputPath);
            }
        }

        TrackOutputPath(item.OutputPath);

        var logPath = Path.Combine(AppPaths.LogsDir, $"job-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{item.Id}.log");
        item.LogPath = logPath;

        StreamWriter? writer = null;
        var writeGate = new object();
        int unflushedChars = 0;
        System.Threading.Timer? flushTimer = null;

        void FlushLog()
        {
            lock (writeGate)
            {
                try { writer?.Flush(); } catch { }
                unflushedChars = 0;
            }
        }

        try
        {
            Directory.CreateDirectory(AppPaths.LogsDir);
            writer = new StreamWriter(new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.Read),
                new UTF8Encoding(false)) { AutoFlush = false };
        }
        catch { }
        if (writer != null)
        {
            // Batch the per-line writes: a background timer flushes every 200 ms (or sooner once the
            // buffer grows) so the log file still trails the job in near real time without paying a
            // write syscall for every line.
            flushTimer = new System.Threading.Timer(_ => FlushLog(), null, 200, 200);
        }

        void WriteLog(string line)
        {
            lock (writeGate)
            {
                try
                {
                    writer?.WriteLine(line);
                    unflushedChars += line.Length + 1;
                    if (unflushedChars >= 8192)
                    {
                        writer?.Flush();
                        unflushedChars = 0;
                    }
                }
                catch { }
            }
            item.AppendLogLine(line);
        }

        ctx.Log = WriteLog;
        ctx.Title = t => OnUi(() => { item.Title = t; NotifySummary(); });
        ctx.OutputPathChanged = p =>
        {
            TrackOutputPath(p);
            OnUi(() => { item.OutputPath = trackedOutputPath; NotifySummary(); });
        };
        ctx.CommandPreviewChanged = cmd => OnUi(() => { item.CommandPreview = cmd ?? ""; NotifySummary(); });

        var lastUiTick = Environment.TickCount64;
        void ReportProgress(JobProgress info)
        {
            var now = Environment.TickCount64;
            if (now - lastUiTick < 140 && info.Fraction < 1) return;
            lastUiTick = now;

            var statsStr = QueueItem.FormatProgressStats(info);
            var frac = Math.Clamp(info.Fraction, 0, 1);

            OnUi(() =>
            {
                if (item.Status is JobStatus.Running or JobStatus.Paused)
                {
                    item.LastProgress = info;
                    item.Progress = frac;
                    item.StatsText = statsStr;
                    item.StatusText = item.Status == JobStatus.Paused
                        ? L.T("已暂停")
                        : $"{(int)Math.Round(frac * 100)}%";
                    NotifySummary();
                }
            });
        }

        ctx.Detailed = ReportProgress;
        ctx.Progress = p => ReportProgress(new JobProgress(p));

        item.StartedAt = DateTime.Now;
        OnUi(() =>
        {
            item.Status = JobStatus.Running;
            item.Progress = 0;
            item.StatusText = L.T("正在准备…");
            SelectedItem = item;
            NotifySummary();
        });

        JobStatus finalStatus = JobStatus.Completed;
        string? errMsg = null;

        try
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    cts.Token.ThrowIfCancellationRequested();
                    await Task.Run(() => item.Body(ctx), cts.Token).ConfigureAwait(false);
                    finalStatus = JobStatus.Completed;
                    break;
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    finalStatus = JobStatus.Cancelled;
                    break;
                }
                catch (Exception ex) when (attempt < item.MaxRetries && !cts.IsCancellationRequested)
                {
                    WriteLog(L.F("第 {0}/{1} 次重试：{2}", "Retry {0}/{1}: {2}", attempt + 1, item.MaxRetries, ex.Message));
                }
                catch (Exception ex)
                {
                    finalStatus = JobStatus.Failed;
                    errMsg = ex.Message;
                    WriteLog("ERROR: " + ex);
                    break;
                }
            }
        }
        finally
        {
            item.FinishedAt = DateTime.Now;
            var elapsed = item.FinishedAt.Value - (item.StartedAt ?? DateTime.Now);

            if (finalStatus == JobStatus.Cancelled &&
                !string.IsNullOrEmpty(trackedOutputPath) &&
                !preExistingByPath.GetValueOrDefault(trackedOutputPath, true) &&
                File.Exists(trackedOutputPath))
            {
                try
                {
                    File.Delete(trackedOutputPath);
                    WriteLog(L.F("已清理未完成的输出文件：{0}", "Removed incomplete output file: {0}", trackedOutputPath));
                }
                catch { }
            }
            if (finalStatus == JobStatus.Completed)
            {
                lock (_gate) item.CreatedOutputs.Clear();
            }

            flushTimer?.Dispose();
            flushTimer = null;
            lock (writeGate)
            {
                try { writer?.Flush(); writer?.Dispose(); } catch { }
                writer = null;
            }
            lock (_gate)
            {
                item.Finalizing = true;
                item.Cts = null;
                item.Controller = null;
                _running.Remove(item);
            }
            cts.Dispose();

            int uiRan = 0;
            OnUi(() =>
            {
                Interlocked.Exchange(ref uiRan, 1);
                try
                {
                    item.Status = finalStatus;
                    if (finalStatus == JobStatus.Completed)
                    {
                        item.Progress = 1;
                        item.StatusText = L.F("完成 · {0}", "Done · {0}", FormatDuration(elapsed));
                    }
                    else if (finalStatus == JobStatus.Cancelled)
                    {
                        item.StatusText = L.F("已取消 · {0}", "Cancelled · {0}", FormatDuration(elapsed));
                    }
                    else
                    {
                        item.ErrorMessage = errMsg ?? L.T("未知错误");
                        item.StatusText = L.F("失败：{0}", "Failed: {0}", ShortLine(item.ErrorMessage));
                    }
                    NotifySummary();
                    Pump();
                }
                finally
                {
                    lock (_gate) item.Finalizing = false;
                    completion.TrySetResult(new JobRunResult(finalStatus, errMsg, logPath));
                }

                bool allDone;
                lock (_gate) allDone = _running.Count == 0 && _allItems.All(i => !i.IsActive && !i.RetryPending);
                if (allDone && CompletedCount > 0 && finalStatus != JobStatus.Cancelled)
                {
                    var action = SettingsProvider?.Invoke().PostJobAction ?? "none";
                    if (action is "shutdown" or "sleep" && FailedCount > 0)
                    {
                        item.AppendLogLine(L.T("队列中存在失败任务，已跳过自动关机/休眠。"));
                    }
                    else if (action != "none")
                    {
                        var lastOkOutput = Items.LastOrDefault(i => i.Status == JobStatus.Completed && !string.IsNullOrEmpty(i.OutputPath))?.OutputPath ?? item.OutputPath;
                        AllJobsCompleted?.Invoke(action, lastOkOutput);
                    }
                }
            });

            // Fallback when UI DispatcherQueue is already torn down during window close: never leave awaiters hanging.
            // Uses locally captured `completion` so a retried run's new TCS can never be corrupted.
            if (Volatile.Read(ref uiRan) == 0 && UiDispatcher != null)
            {
                _ = Task.Delay(500).ContinueWith(_ =>
                {
                    if (Volatile.Read(ref uiRan) == 0)
                    {
                        lock (_gate) item.Finalizing = false;
                        completion.TrySetResult(new JobRunResult(finalStatus, errMsg, logPath));
                    }
                }, TaskScheduler.Default);
            }
        }
    }

    internal void RecalculateStats()
    {
        int active = 0, running = 0, paused = 0, pending = 0, failed = 0, completed = 0, cancelled = 0;
        double sum = 0;
        int tracked = 0;
        QueueItem? runningItem = null;
        foreach (var item in Items)
        {
            switch (item.Status)
            {
                case JobStatus.Pending:
                    pending++;
                    active++;
                    break;
                case JobStatus.Running:
                    running++;
                    active++;
                    break;
                case JobStatus.Paused:
                    running++;
                    paused++;
                    active++;
                    break;
                case JobStatus.Failed:
                    failed++;
                    break;
                case JobStatus.Completed:
                    completed++;
                    break;
                case JobStatus.Cancelled:
                    cancelled++;
                    break;
            }
            if (item.Status != JobStatus.Cancelled)
            {
                tracked++;
                sum += item.Status is JobStatus.Completed or JobStatus.Failed ? 1.0 : item.Progress;
            }
            if (runningItem == null && item.Status is JobStatus.Running or JobStatus.Paused)
                runningItem = item;
        }
        int detachedRunning;
        lock (_gate) detachedRunning = _running.Count(r => !Items.Contains(r));
        _activeCount = active + detachedRunning;
        _runningCount = running + detachedRunning;
        _pausedCount = paused;
        _pendingCount = pending;
        _failedCount = failed;
        _completedCount = completed;
        _cancelledCount = cancelled;
        _overallProgress = tracked == 0 ? 0 : sum / tracked;
        _runningSnapshot = runningItem;
    }

    private void NotifySummary()
    {
        RecalculateStats();
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(RunningCount));
        OnPropertyChanged(nameof(PausedCount));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(FailedCount));
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(CancelledCount));
        OnPropertyChanged(nameof(FinishedCount));
        OnPropertyChanged(nameof(OverallProgress));
        OnPropertyChanged(nameof(SummaryText));
        SummaryChanged?.Invoke();
    }

    public static string FormatDuration(TimeSpan span)
    {
        if (span.TotalHours >= 1) return $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}";
        return $"{span.Minutes:00}:{span.Seconds:00}";
    }

    private static string ShortLine(string text)
    {
        var line = text.Split('\n').FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? text;
        return line.Length <= 120 ? line : line[..120] + "…";
    }
}

/// <summary>Facade over <see cref="TaskQueue"/> preserving compatibility with diagnostic hooks (--jobtest/--hbtest/--enc).</summary>
public static class Job
{
    public static async Task<JobRunResult> RunDetailedAsync(
        string title,
        Func<JobContext, Task> body,
        string? fileName = null,
        string? outputPath = null,
        string engineTag = "FFmpeg",
        string commandPreview = "",
        int maxRetries = 0,
        bool openWindow = true)
    {
        var item = TaskQueue.Current.Enqueue(title, body, fileName, outputPath, engineTag, commandPreview, maxRetries, openWindow);
        return await item.Completion.Task.ConfigureAwait(false);
    }

    public static async Task<bool> RunAsync(
        string title,
        Func<JobContext, Task> body,
        string? fileName = null,
        bool autoCloseOnSuccess = false)
    {
        var res = await RunDetailedAsync(title, body, fileName, openWindow: true).ConfigureAwait(false);
        return res.Succeeded;
    }
}
