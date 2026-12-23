using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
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
    public double StageOffset { get; set; }
    public double StageScale { get; set; } = 1.0;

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
            throw new InvalidOperationException(L.T("未找到 ffmpeg，请在设置页一键下载或指定路径。"));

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
                double rawFrac = 0;
                if (s.IsEnd) rawFrac = 1;
                else if (ExpectedSeconds > 0 && s.OutTimeSeconds > 0)
                    rawFrac = Math.Clamp(s.OutTimeSeconds / ExpectedSeconds, 0, 0.999);
                else if (ExpectedFrames > 0 && s.Frame > 0)
                    rawFrac = Math.Clamp(s.Frame / ExpectedFrames, 0, 0.999);

                var frac = Math.Clamp(StageOffset + rawFrac * StageScale, 0, 1);

                TimeSpan eta = default;
                if (rawFrac > 0.005 && rawFrac < 1)
                {
                    if (s.Speed > 0.01 && ExpectedSeconds > 0 && s.OutTimeSeconds >= 0)
                    {
                        var remMedia = Math.Max(0, ExpectedSeconds - s.OutTimeSeconds);
                        eta = TimeSpan.FromSeconds(remMedia / s.Speed);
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

    /// <summary>Runs a generic external executable (e.g. mkvmerge, HandBrakeCLI).</summary>
    public async Task RunExternalAsync(string exe, IReadOnlyList<string> args)
    {
        Log("$ " + Runner.FormatCommandLine(exe, args));
        var prio = Runner.ParsePriority(TaskQueue.SettingsProvider?.Invoke().ProcessPriority);
        int code = await Runner.RunAsync(exe, args, line =>
        {
            Remember(line);
            Log(line);
        }, Token, priority: prio, controller: Controller).ConfigureAwait(false);

        if (code != 0)
            throw new InvalidOperationException(L.F("外部程序返回错误（退出码 {0}）：{1}", "External tool failed (exit code {0}): {1}", code, Tail(2)));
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
    /// - Prefers out-of-process HandBrakeCLI.exe when installed; otherwise lazily invokes in-process libhb.
    /// - Automatically falls back to FFmpeg on non-cancellation engine failure.
    /// </summary>
    public async Task RunHandBrakeAsync(HbSpec spec)
    {
        var encInfo = Encoders.Resolve(spec.Encoder);
        bool forceFfmpeg = encInfo.Hardware || HbCatalog.EncoderByName(spec.Encoder)?.Hardware == true;
        Exception? engineError = null;

        if (!forceFfmpeg)
        {
            if (Tools.HasHandBrakeCli)
            {
                try
                {
                    if (File.Exists(spec.Output)) File.Delete(spec.Output);
                    Log(L.T("使用独立进程 HandBrakeCLI 编码…"));
                    await RunExternalAsync(Tools.HandBrakeCli, HbCore.BuildCliArgs(spec)).ConfigureAwait(false);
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

            if (HbCore.Available)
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
                        throw new InvalidOperationException(L.T("没有生成输出文件。"));
                    return;
                }
                catch (OperationCanceledException) when (Token.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    engineError = ex;
                    Remember("libhb: " + ex.Message);
                    Log(L.F("HandBrake 引擎未能完成（{0}），已自动改用 FFmpeg 重试…",
                        "HandBrake failed ({0}), retrying with FFmpeg…", Short(ex.Message)));
                }
            }
        }

        try
        {
            var job = ToVideoJob(spec);
            await RunVideoJobAsync(job).ConfigureAwait(false);
        }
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
    private readonly List<string> _logBuffer = new();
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

    public event Action<string>? LogAppended;

    internal void AppendLogLine(string line)
    {
        var safe = line.Length > MaxLineChars ? line[..MaxLineChars] : line;
        lock (_logGate)
        {
            _logBuffer.Add(safe);
            if (_logBuffer.Count > MaxLogLines) _logBuffer.RemoveAt(0);
        }
        LogAppended?.Invoke(safe);
    }

    public IReadOnlyList<string> SnapshotLogs()
    {
        lock (_logGate) return _logBuffer.ToArray();
    }

    internal void ClearLogs()
    {
        lock (_logGate) _logBuffer.Clear();
    }
}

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

    public int ActiveCount => Items.Count(i => i.IsActive);
    public int RunningCount => Items.Count(i => i.Status is JobStatus.Running or JobStatus.Paused);
    public int PendingCount => Items.Count(i => i.Status == JobStatus.Pending);
    public int FailedCount => Items.Count(i => i.Status == JobStatus.Failed);
    public int CompletedCount => Items.Count(i => i.Status == JobStatus.Completed);

    public double OverallProgress
    {
        get
        {
            var tracked = Items.Where(i => i.Status != JobStatus.Cancelled).ToList();
            if (tracked.Count == 0) return 0;
            return tracked.Average(i => i.Status is JobStatus.Completed or JobStatus.Failed ? 1.0 : i.Progress);
        }
    }

    public string SummaryText
    {
        get
        {
            var running = Items.FirstOrDefault(i => i.Status is JobStatus.Running or JobStatus.Paused);
            if (running != null)
            {
                var pct = (int)Math.Round(running.Progress * 100);
                var extra = PendingCount > 0 ? $" (+{PendingCount})" : "";
                var stats = string.IsNullOrEmpty(running.StatsText) ? "" : " · " + running.StatsText;
                return $"{running.Title} · {pct}%{stats}{extra}";
            }
            if (FailedCount > 0)
                return L.F("队列空闲 · 完成 {0} · 失败 {1}", "Idle · {0} done · {1} failed", CompletedCount, FailedCount);
            if (CompletedCount > 0)
                return L.F("全部完成（{0} 项）", "All done ({0})", CompletedCount);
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
        var item = new QueueItem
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

    public void CancelItem(QueueItem item)
    {
        if (!item.IsActive) return;
        if (item.Status == JobStatus.Pending)
        {
            OnUi(() =>
            {
                item.Status = JobStatus.Cancelled;
                item.StatusText = L.T("已取消");
                item.FinishedAt = DateTime.Now;
                NotifySummary();
            });
            item.Completion.TrySetResult(new JobRunResult(JobStatus.Cancelled, null, item.LogPath));
            return;
        }
        OnUi(() => item.StatusText = L.T("正在取消…"));
        try { item.Controller?.Resume(); } catch { }
        try { item.Cts?.Cancel(); } catch { }
    }

    public void CancelAll()
    {
        foreach (var item in Items.Where(i => i.IsActive).ToList())
            CancelItem(item);
    }

    public void TogglePause(QueueItem item)
    {
        if (item.Status == JobStatus.Running && item.Controller != null)
        {
            if (item.Controller.Pause())
            {
                OnUi(() =>
                {
                    item.Status = JobStatus.Paused;
                    item.StatusText = L.T("已暂停");
                    NotifySummary();
                });
            }
        }
        else if (item.Status == JobStatus.Paused && item.Controller != null)
        {
            if (item.Controller.Resume())
            {
                OnUi(() =>
                {
                    item.Status = JobStatus.Running;
                    item.StatusText = L.T("运行中");
                    NotifySummary();
                });
            }
        }
    }

    public void RetryItem(QueueItem item)
    {
        if (!item.CanRetry) return;
        item.ClearLogs();
        item.Completion = new TaskCompletionSource<JobRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        OnUi(() =>
        {
            item.Status = JobStatus.Pending;
            item.Progress = 0;
            item.StatsText = "";
            item.ErrorMessage = "";
            item.StatusText = L.T("等待中");
            SelectedItem = item;
            NotifySummary();
            Pump();
        });
    }

    public void RemoveItem(QueueItem item)
    {
        if (item.IsActive) CancelItem(item);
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
            foreach (var item in Items.Where(i => !i.IsActive).ToList())
                Items.Remove(item);
            if (SelectedItem != null && !Items.Contains(SelectedItem))
                SelectedItem = Items.FirstOrDefault();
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
            var pending = Items.Where(i => i.Status == JobStatus.Pending && !_running.Contains(i)).ToList();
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

        var cts = new CancellationTokenSource();
        item.Cts = cts;
        var ctx = new JobContext { Token = cts.Token };
        item.Controller = ctx.Controller;

        string trackedOutputPath = item.OutputPath;
        bool outputExistedBefore = !string.IsNullOrEmpty(trackedOutputPath) && File.Exists(trackedOutputPath);

        var logPath = Path.Combine(AppPaths.LogsDir, $"job-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{item.Id}.log");
        item.LogPath = logPath;

        StreamWriter? writer = null;
        var writeGate = new object();
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDir);
            writer = new StreamWriter(new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.Read),
                new UTF8Encoding(false)) { AutoFlush = true };
        }
        catch { }

        void WriteLog(string line)
        {
            lock (writeGate)
            {
                try { writer?.WriteLine(line); } catch { }
            }
            item.AppendLogLine(line);
        }

        ctx.Log = WriteLog;
        ctx.Title = t => OnUi(() => { item.Title = t; NotifySummary(); });
        ctx.OutputPathChanged = p =>
        {
            trackedOutputPath = p ?? "";
            outputExistedBefore = !string.IsNullOrEmpty(trackedOutputPath) && File.Exists(trackedOutputPath);
            OnUi(() => { item.OutputPath = trackedOutputPath; NotifySummary(); });
        };
        ctx.CommandPreviewChanged = cmd => OnUi(() => { item.CommandPreview = cmd ?? ""; NotifySummary(); });

        var lastUiTick = Environment.TickCount64;
        void ReportProgress(JobProgress info)
        {
            var now = Environment.TickCount64;
            if (now - lastUiTick < 140 && info.Fraction < 1) return;
            lastUiTick = now;

            var parts = new List<string>();
            if (info.FramesTotal > 0 && info.FramesDone > 0)
                parts.Add(L.F("{0:0}/{1:0} 帧", "{0:0}/{1:0} f", info.FramesDone, info.FramesTotal));
            if (info.Fps > 0.1)
                parts.Add($"{info.Fps:0.0} fps");
            if (info.Speed > 0.01)
                parts.Add($"{info.Speed:0.00}x");
            if (info.Eta > TimeSpan.Zero && info.Eta < TimeSpan.FromDays(2))
                parts.Add(L.F("剩余 {0}", "ETA {0}", FormatDuration(info.Eta)));
            if (info.EstimatedOutputBytes > 0)
                parts.Add($"≈{info.EstimatedOutputBytes / 1024.0 / 1024.0:0.0} MB");

            var statsStr = string.Join(" · ", parts);
            var frac = Math.Clamp(info.Fraction, 0, 1);

            OnUi(() =>
            {
                if (item.Status is JobStatus.Running or JobStatus.Paused)
                {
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
                    await Task.Run(() => item.Body(ctx), cts.Token).ConfigureAwait(false);
                    finalStatus = JobStatus.Completed;
                    break;
                }
                catch (OperationCanceledException)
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

            if (finalStatus == JobStatus.Cancelled && !outputExistedBefore &&
                !string.IsNullOrEmpty(trackedOutputPath) && File.Exists(trackedOutputPath))
            {
                try
                {
                    File.Delete(trackedOutputPath);
                    WriteLog(L.F("已清理未完成的输出文件：{0}", "Removed incomplete output file: {0}", trackedOutputPath));
                }
                catch { }
            }

            lock (writeGate)
            {
                try { writer?.Dispose(); } catch { }
                writer = null;
            }
            cts.Dispose();
            item.Cts = null;
            item.Controller = null;

            lock (_gate) _running.Remove(item);

            item.Completion.TrySetResult(new JobRunResult(finalStatus, errMsg, logPath));

            OnUi(() =>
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

                bool allDone;
                lock (_gate) allDone = _running.Count == 0 && Items.All(i => !i.IsActive);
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
        }
    }

    private void NotifySummary()
    {
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(RunningCount));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(FailedCount));
        OnPropertyChanged(nameof(CompletedCount));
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
