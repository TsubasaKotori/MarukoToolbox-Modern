using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace MarukoToolbox.Core;

/// <summary>One selectable HandBrake video encoder.</summary>
public sealed record HbEncoder(string Label, string Name, bool Hardware = false, bool IsAv1 = false);

public static class HbCatalog
{
    public static string Exe { get; private set; } = "";

    public static bool Available => !string.IsNullOrEmpty(Exe) && File.Exists(Exe);

    public const string ExeName = "HandBrakeCLI.exe";

    /// <summary>Encoders exposed by the UI (HandBrake 1.11 names).</summary>
    public static readonly HbEncoder[] Encoders =
    {
        new("x264 (H.264) 8bit", "x264"),
        new("x264 (H.264) 10bit", "x264_10bit"),
        new("x265 (HEVC) 8bit", "x265"),
        new("x265 (HEVC) 10bit", "x265_10bit"),
        new("x265 (HEVC) 12bit", "x265_12bit"),
        new("SVT-AV1 8bit", "svt_av1", false, true),
        new("SVT-AV1 10bit", "svt_av1_10bit", false, true),
        new("NVENC H.264", "nvenc_h264", true),
        new("NVENC HEVC", "nvenc_h265", true),
        new("NVENC HEVC 10bit", "nvenc_h265_10bit", true),
        new("NVENC AV1", "nvenc_av1", true, true),
        new("VP9 8bit (webm/mkv)", "VP9"),
        new("VP9 10bit (webm/mkv)", "VP9_10bit"),
    };

    public static string[] EncoderLabels => Encoders.Select(e => e.Label).ToArray();

    /// <summary>HandBrake built-in presets that are useful here (stable across versions).</summary>
    public static readonly string[] Presets =
    {
        "",
        "Very Fast 1080p30",
        "Fast 1080p30",
        "HQ 1080p30 Surround",
        "Super HQ 1080p30 Surround",
        "Very Fast 720p30",
        "Fast 720p30",
        "HQ 720p30 Surround",
        "Very Fast 2160p60 4K HEVC",
        "Fast 2160p60 4K HEVC",
        "HQ 2160p60 4K HEVC Surround",
        "Very Fast 2160p60 4K AV1",
        "Fast 2160p60 4K AV1",
        "H.264 MKV 1080p30",
        "H.265 MKV 1080p30",
        "H.265 MKV 2160p60 4K",
        "VP9 MKV 1080p30",
        "AV1 MKV 2160p60 4K",
        "Creator 1080p60",
        "H.265 NVENC 1080p",
        "CLI Default",
    };

    public static string PresetLabel(string value) => string.IsNullOrEmpty(value) ? "（不套用预设，按下面参数）" : value;

    public static readonly string[] Speeds =
    {
        "ultrafast", "superfast", "veryfast", "faster", "fast",
        "medium", "slow", "slower", "veryslow", "placebo",
    };

    public static readonly string[] Containers = { "mp4", "mkv", "webm" };

    public static readonly string[] AudioModes = { "复制音频流", "压制音频 (AAC)", "无音频流" };

    public static readonly string[] SubtitleModes = { "不内嵌", "软字幕（可选轨）", "烧录进画面" };

    // "保持原帧率" is a separate checkbox on the page, so it is not part of this list.
    public static readonly string[] FpsModes = { "23.976", "24", "25", "29.97", "30", "48", "50", "59.94", "60", "72", "90", "100", "120", "144", "165", "240" };

    public static void Refresh()
    {
        Exe = Resolve() ?? "";
    }

    private static string? Resolve()
    {
        var explicitPath = App.Settings.HandBrakePath;
        var candidates = new List<string?>
        {
            explicitPath,
            Path.Combine(AppContext.BaseDirectory, "tools", "handbrake", ExeName),
            Path.Combine(AppContext.BaseDirectory, "tools", ExeName),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "HandBrake", ExeName),
            FindOnPath(ExeName),
        };
        return candidates.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p));
    }

    private static string? FindOnPath(string exe)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim('"'), exe);
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }

    public static HbEncoder EncoderByName(string? label)
        => Encoders.FirstOrDefault(e => e.Label == label)
           ?? Encoders.FirstOrDefault(e => string.Equals(e.Name, label, StringComparison.OrdinalIgnoreCase))
           ?? Encoders[0];


}
