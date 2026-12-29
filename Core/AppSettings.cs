using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace MarukoToolbox.Core;

public sealed class AppSettings
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    // ---- 外部工具路径 ----
    public string? FfmpegPath { get; set; }
    public string? FfprobePath { get; set; }
    public string? PlayerPath { get; set; }
    public string? HandBrakePath { get; set; }
    public string? MkvMergePath { get; set; }
    public string? MkvExtractPath { get; set; }
    public string? MediaInfoPath { get; set; }

    // ---- 组件中心：FFmpeg 集成下载来源 ----
    /// <summary>FFmpeg 集成下载来源："gyan" | "btbn" | "custom"。</summary>
    public string FfmpegDownloadSource { get; set; } = "gyan";
    /// <summary>自定义 FFmpeg 下载镜像地址（http/https，zip）。</summary>
    public string FfmpegMirrorUrl { get; set; } = "";

    // ---- 引擎与性能 ----
    /// <summary>视频主引擎："ffmpeg"（默认）| "handbrake"（可选）。</summary>
    public string VideoEngine { get; set; } = "ffmpeg";

    /// <summary>硬件解码模式："auto" | "none" | "d3d11va" | "cuda" | "qsv"。</summary>
    public string HardwareDecode { get; set; } = "auto";

    /// <summary>任务并发数（1–4）。</summary>
    public int MaxConcurrentJobs { get; set; } = 1;

    /// <summary>外部编码进程优先级："low" | "normal" | "above_normal"。</summary>
    public string ProcessPriority { get; set; } = "normal";

    /// <summary>线程数（0 = 自动）。</summary>
    public int Threads { get; set; }

    /// <summary>全局附加 ffmpeg 编码参数（留空不附加）。</summary>
    public string CustomFfmpegArgs { get; set; } = "";

    /// <summary>队列全部完成后的动作："none" | "open_folder" | "sound" | "shutdown" | "sleep"。</summary>
    public string PostJobAction { get; set; } = "none";

    /// <summary>退出程序时清理本会话临时文件。</summary>
    public bool CleanupTempOnExit { get; set; } = true;

    /// <summary>批量压制单个文件失败后的重试次数（0 = 不重试）。</summary>
    public int BatchRetryCount { get; set; } = 0;

    // ---- 外观与语言 ----
    public const string CloseBehaviorAsk = "ask";
    public const string CloseBehaviorMinimizeToTray = "minimize_to_tray";
    public const string CloseBehaviorExit = "exit";

    /// <summary>外观：跟随系统 / 浅色 / 深色。</summary>
    public string Theme { get; set; } = "跟随系统";

    /// <summary>界面语言：简体中文 / English。</summary>
    public string Language { get; set; } = "简体中文";

    /// <summary>点击主窗口关闭按钮时的行为："ask"（每次询问）| "minimize_to_tray"（最小化到托盘）| "exit"（直接退出）。</summary>
    public string CloseBehavior { get; set; } = CloseBehaviorAsk;

    // ---- 窗口记忆（宽/高存逻辑像素，坐标存虚拟屏幕物理像素）----
    public int? WindowWidth { get; set; }
    public int? WindowHeight { get; set; }
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public bool WindowMaximized { get; set; }

    // ---- 视频页默认参数 ----
    public string HbEncoder { get; set; } = "x264 (H.264) 8bit";
    public string HbSpeed { get; set; } = "medium";
    /// <summary>quality | bitrate | twopass | targetsize</summary>
    public string HbMode { get; set; } = "quality";
    public double HbQuality { get; set; } = 23;
    public int HbBitrate { get; set; } = 2500;
    public double TargetSizeMb { get; set; } = 25;
    public string HbContainer { get; set; } = "mp4";
    public string HbFps { get; set; } = "保持原帧率";
    public string HbFpsMode { get; set; } = "常用帧率";
    public int FpsNumA { get; set; } = 24000;
    public int FpsNumB { get; set; } = 1001;
    /// <summary>复制音频流 | 压制音频 (AAC) | 压制音频 (Opus) | 无损音频 (FLAC) | 无音频流</summary>
    public string HbAudioMode { get; set; } = "复制音频流";
    public int HbAudioBitrate { get; set; } = 160;
    public string HbSubtitleMode { get; set; } = "不内嵌";
    public bool HdrToSdr { get; set; }
    public bool Deinterlace { get; set; }
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public bool KeepResolution { get; set; } = true;
    public bool LockAspect { get; set; } = true;
    public int StartFrame { get; set; }
    public int FrameCount { get; set; }
    public string LastPresetName { get; set; } = "";

    // ---- 音频页默认参数 ----
    public string AudioEncoder { get; set; } = "AAC";
    public int AudioBitrateDefault { get; set; } = 160;
    public bool AudioLoudnorm { get; set; }
    public int AudioSampleRate { get; set; }
    public int AudioChannels { get; set; }

    // ---- 批量默认 ----
    public bool VideoBatchMode { get; set; }
    public bool AudioBatchMode { get; set; }
    public bool AudioMergeMode { get; set; }
    public bool MuxBatchMode { get; set; }
    public string OutputDir { get; set; } = "";
    public string AudioOutputDir { get; set; } = "";
    public string MuxOutputDir { get; set; } = "";
    public bool EmbedSubBatch { get; set; } = true;
    public string BatchFormat { get; set; } = "mp4";

    // ---- 旧版配置兼容字段（仅做平滑迁移）----
    public bool ShutdownWhenDone { get; set; }

    public static string Dir => AppPaths.DataDir;
    public static string? FilePathOverride { get; set; }
    public static string FilePath =>
        string.IsNullOrWhiteSpace(FilePathOverride) ? Path.Combine(Dir, "settings.json") : FilePathOverride;
    public static Action<string>? DiagnosticsLogger { get; set; }

    private static readonly object SerializeGate = new();
    private static readonly object DiskWriteGate = new();
    private static readonly object PendingSaveGate = new();
    private static (string Payload, string TargetPath)? _pendingSave;
    private static Task _saveWorker = Task.CompletedTask;
    private static bool _saveWorkerRunning;

    public static AppSettings Load()
    {
        FlushPendingSaves();
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var s = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts);
                if (s != null)
                {
                    s.Normalize(migrateLegacy: true);
                    return s;
                }
                DiagnosticsLogger?.Invoke("AppSettings.Load: settings.json deserialized to null; using defaults.");
            }
        }
        catch (Exception ex)
        {
            DiagnosticsLogger?.Invoke($"AppSettings.Load: failed to read settings.json ({ex.Message}); backing up and using defaults.");
            try
            {
                if (File.Exists(FilePath))
                    File.Copy(FilePath, FilePath + ".corrupt.bak", overwrite: true);
            }
            catch { }
        }
        return new AppSettings();
    }

    public void Normalize() => Normalize(migrateLegacy: false);

    private void Normalize(bool migrateLegacy)
    {
        VideoEngine = VideoEngine is "handbrake" ? "handbrake" : "ffmpeg";
        CloseBehavior = CloseBehavior is CloseBehaviorMinimizeToTray or CloseBehaviorExit
            ? CloseBehavior
            : CloseBehaviorAsk;
        if (string.IsNullOrWhiteSpace(FfmpegDownloadSource)) FfmpegDownloadSource = "gyan";
        FfmpegMirrorUrl ??= "";
        MaxConcurrentJobs = Math.Clamp(MaxConcurrentJobs, 1, 4);
        BatchRetryCount = Math.Clamp(BatchRetryCount, 0, 10);
        Threads = Math.Clamp(Threads, 0, 256);
        if (HbAudioBitrate <= 0) HbAudioBitrate = 160;
        if (AudioBitrateDefault <= 0) AudioBitrateDefault = 160;
        if (TargetSizeMb <= 0) TargetSizeMb = 25;
        if (FpsNumA <= 0) FpsNumA = 24000;
        if (FpsNumB <= 0) FpsNumB = 1001;
        if (migrateLegacy && ShutdownWhenDone && PostJobAction == "none")
            PostJobAction = "shutdown";
    }

    /// <summary>
    /// Snapshots settings immediately in memory and queues an atomic write-through save on a background
    /// writer so UI interactions never block on disk flushes. Rapid consecutive saves coalesce cleanly.
    /// </summary>
    public void Save()
    {
        string payload;
        string targetPath;
        lock (SerializeGate)
        {
            ShutdownWhenDone = PostJobAction == "shutdown";
            Normalize(migrateLegacy: false);
            payload = JsonSerializer.Serialize(this, JsonOpts);
            targetPath = FilePath;
        }

        lock (PendingSaveGate)
        {
            _pendingSave = (payload, targetPath);
            if (!_saveWorkerRunning)
            {
                _saveWorkerRunning = true;
                _saveWorker = Task.Run(DrainPendingSaves);
            }
        }
    }

    /// <summary>Synchronously flushes any queued background settings writes (called on app exit and before Load).</summary>
    public static void FlushPendingSaves()
    {
        while (true)
        {
            Task worker;
            lock (PendingSaveGate)
            {
                if (!_saveWorkerRunning && _pendingSave == null)
                    return;
                if (!_saveWorkerRunning && _pendingSave != null)
                {
                    _saveWorkerRunning = true;
                    _saveWorker = Task.Run(DrainPendingSaves);
                }
                worker = _saveWorker;
            }
            try { worker.GetAwaiter().GetResult(); } catch { }
        }
    }

    private static void DrainPendingSaves()
    {
        try
        {
            while (true)
            {
                (string Payload, string TargetPath)? pending;
                lock (PendingSaveGate)
                {
                    pending = _pendingSave;
                    _pendingSave = null;
                    if (pending == null)
                    {
                        _saveWorkerRunning = false;
                        return;
                    }
                }
                WritePayloadAtomically(pending.Value.Payload, pending.Value.TargetPath);
            }
        }
        catch
        {
            lock (PendingSaveGate) { _saveWorkerRunning = false; }
            throw;
        }
    }

    private static void WritePayloadAtomically(string payload, string targetPath)
    {
        string? tmpPath = null;
        try
        {
            lock (DiskWriteGate)
            {
                var dir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                tmpPath = $"{targetPath}.{Environment.ProcessId}.{Guid.NewGuid().ToString("N")[..6]}.tmp";
                var bytes = System.Text.Encoding.UTF8.GetBytes(payload);
                using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(flushToDisk: true);
                }
                File.Move(tmpPath, targetPath, overwrite: true);
                tmpPath = null;
            }
        }
        catch (Exception ex)
        {
            DiagnosticsLogger?.Invoke($"AppSettings.Save: failed ({ex.Message}).");
            if (tmpPath != null)
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
        }
    }
}
