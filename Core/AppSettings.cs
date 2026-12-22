using System;
using System.IO;
using System.Text.Json;

namespace MarukoToolbox.Core;

public sealed class AppSettings
{
    // 工具
    public string? FfmpegPath { get; set; }
    public string? FfprobePath { get; set; }
    public string? PlayerPath { get; set; }
    public string? HandBrakePath { get; set; }

    // 视频页（HandBrake 后端）
    public string HbPreset { get; set; } = "Fast 1080p30";
    public string HbEncoder { get; set; } = "x264 (H.264) 8bit";
    public string HbSpeed { get; set; } = "medium";
    public string HbMode { get; set; } = "quality";
    public double HbQuality { get; set; } = 24;
    public int HbBitrate { get; set; } = 2500;
    public string HbContainer { get; set; } = "mp4";
    public string HbFps { get; set; } = "保持原帧率";
    public string HbFpsMode { get; set; } = "常用帧率";
    public string HbAudioMode { get; set; } = "复制音频流";
    public int HbAudioBitrate { get; set; } = 160;
    public string HbSubtitleMode { get; set; } = "不内嵌";

    // 视频页
    /// <summary>外观：跟随系统 / 浅色 / 深色。</summary>
    public string Theme { get; set; } = "跟随系统";

    /// <summary>界面语言：简体中文 / English。</summary>
    public string Language { get; set; } = "简体中文";

    // 窗口记忆（宽/高存逻辑像素，坐标存虚拟屏幕物理像素）
    public int? WindowWidth { get; set; }
    public int? WindowHeight { get; set; }
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public bool WindowMaximized { get; set; }

    public string Encoder { get; set; } = "x264";
    public double Crf { get; set; } = 24;
    public string Preset { get; set; } = "veryslow";
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1200;
    public bool KeepResolution { get; set; } = true;
    public bool LockAspect { get; set; } = true;
    public int StartFrame { get; set; }
    public int FrameCount { get; set; }
    public int AudioMode { get; set; }
    public int AudioBitrate { get; set; } = 128;
    public int Threads { get; set; }
    public bool ShutdownWhenDone { get; set; }

    /// <summary>批量压制时单个文件失败后的重试次数（0 = 不重试，直接跳过）。</summary>
    public int BatchRetryCount { get; set; } = 0;

    // 音频页
    public string AudioEncoder { get; set; } = "AAC";
    public int AudioBitrateDefault { get; set; } = 128;

    // 批量
    public bool VideoBatchMode { get; set; }
    public string OutputDir { get; set; } = "";
    public bool EmbedSubBatch { get; set; } = true;
    public string BatchSubLang { get; set; } = "none";
    public string BatchFormat { get; set; } = "mp4";

    public static string Dir => App.DataDir;

    public static string FilePath => Path.Combine(Dir, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var s = JsonSerializer.Deserialize<AppSettings>(json);
                if (s != null) return s;
            }
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
