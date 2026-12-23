using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace MarukoToolbox.Core;

/// <summary>Subtitle / audio track metadata (kept for the HandBrake CLI handoff).</summary>
public sealed class HbSubInfo
{
    public int TrackNumber { get; set; }
    public string Language { get; set; } = "";
    public string Format { get; set; } = "";
    public string Describe() => $"{Language} {Format}".Trim();
}

/// <summary>Options handed to the optional out-of-process HandBrakeCLI engine.</summary>
public sealed class HbSpec
{
    public string Input { get; set; } = "";
    public string Output { get; set; } = "";
    public int TitleIndex { get; set; } = 1;
    public string Encoder { get; set; } = "x264";
    public string Speed { get; set; } = "medium";
    public double Quality { get; set; } = 23;
    public int Bitrate { get; set; }
    public bool MultiPass { get; set; }
    public bool Turbo { get; set; }
    public string Container { get; set; } = "mp4";

    public bool KeepResolution { get; set; } = true;
    public int Width { get; set; }
    public int Height { get; set; }

    public string FpsText { get; set; } = "保持原帧率";

    /// <summary>0 = copy, 1 = AAC, 2 = none, 3 = Opus, 4 = FLAC.</summary>
    public int AudioMode { get; set; }
    public int AudioBitrate { get; set; } = 160;
    public int AudioTrackIndex { get; set; } = 0;

    /// <summary>none / soft / burn.</summary>
    public string SubtitleMode { get; set; } = "none";
    public string? SubtitleFile { get; set; }
    public int SubtitleTrackIndex { get; set; } = 0;
    public List<HbSubInfo> SourceSubs { get; } = new();

    public int StartFrame { get; set; }
    public int FrameCount { get; set; }
    public bool Deinterlace { get; set; }

    // Preserved for faithful FFmpeg fallback when HandBrakeCLI is unavailable or fails
    public string RateMode { get; set; } = "quality";
    public double TargetSizeMb { get; set; } = 25;
    public double SourceDuration { get; set; }
    public double SourceFps { get; set; }
    public string HardwareDecode { get; set; } = "auto";
    public string? Crop { get; set; }
    public bool HdrToSdr { get; set; }
    public string? ExtraFilter { get; set; }
    public string? ExtraVideoParams { get; set; }
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }
}

/// <summary>
/// HandBrake engine helpers.
/// The HandBrake engine is strictly an out-of-process HandBrakeCLI.exe that users download on demand
/// from the component center (or point to manually); this app does not bundle or load libhb / hb.dll.
/// </summary>
public static class HbCore
{
    /// <summary>Builds HandBrakeCLI.exe arguments for a spec.</summary>
    public static List<string> BuildCliArgs(HbSpec spec)
    {
        var a = new List<string>
        {
            "-i", spec.Input,
            "-o", spec.Output,
            "-f", spec.Container switch { "mkv" => "av_mkv", "webm" => "av_webm", _ => "av_mp4" },
            "-e", spec.Encoder,
            "--encoder-preset", spec.Speed,
        };
        if (spec.Bitrate > 0)
        {
            a.AddRange(new[] { "-b", spec.Bitrate.ToString(CultureInfo.InvariantCulture) });
            if (spec.MultiPass) a.Add("--multi-pass");
        }
        else
        {
            a.AddRange(new[] { "-q", Math.Round(spec.Quality, 2).ToString("0.##", CultureInfo.InvariantCulture) });
        }
        if (!spec.KeepResolution && spec.Width > 0 && spec.Height > 0)
            a.AddRange(new[] { "-w", spec.Width.ToString(CultureInfo.InvariantCulture), "-l", spec.Height.ToString(CultureInfo.InvariantCulture), "--non-anamorphic" });
        var fpsExpr = Cmd.NormalizeFpsExpr(spec.FpsText);
        if (!string.IsNullOrEmpty(fpsExpr))
            a.AddRange(new[] { "-r", fpsExpr, "--cfr" });
        if (spec.AudioMode == 2) a.Add("--audio-lang-list=none");
        else if (spec.AudioMode == 0) a.AddRange(new[] { "-E", "copy", "-a", (Math.Max(0, spec.AudioTrackIndex) + 1).ToString(CultureInfo.InvariantCulture) });
        else
        {
            var enc = spec.AudioMode == 3 ? "opus" : spec.AudioMode == 4 ? "flac16" : "av_aac";
            a.AddRange(new[] { "-E", enc, "-a", (Math.Max(0, spec.AudioTrackIndex) + 1).ToString(CultureInfo.InvariantCulture) });
            if (enc != "flac16") a.AddRange(new[] { "-B", (spec.AudioBitrate > 0 ? spec.AudioBitrate : 160).ToString(CultureInfo.InvariantCulture) });
        }
        if (spec.SubtitleMode != "none" && !string.IsNullOrWhiteSpace(spec.SubtitleFile) && File.Exists(spec.SubtitleFile))
        {
            a.AddRange(new[] { "--srt-file", spec.SubtitleFile });
            if (spec.SubtitleMode == "burn") a.AddRange(new[] { "--srt-burn", "1" });
        }
        if (spec.Deinterlace) a.Add("--decomb");
        a.Add("--optimize");
        return a;
    }
}
