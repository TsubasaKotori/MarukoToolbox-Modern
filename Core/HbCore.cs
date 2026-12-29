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
    /// <summary>True when the spec requests FFmpeg-only filters (HDR tone-map, custom filtergraph, crop) that HandBrakeCLI cannot execute faithfully.</summary>
    public static bool RequiresFfmpegFallback(HbSpec spec) =>
        spec.HdrToSdr ||
        !string.IsNullOrWhiteSpace(spec.ExtraFilter) ||
        !string.IsNullOrWhiteSpace(spec.Crop) ||
        (string.Equals(spec.RateMode, "targetsize", StringComparison.OrdinalIgnoreCase) && spec.Bitrate <= 0);

    /// <summary>Converts an FPS expression (including FFmpeg rationals like "24000/1001") into HandBrakeCLI's decimal rate format.</summary>
    public static string? FormatCliFps(string? fpsText)
    {
        var expr = Cmd.NormalizeFpsExpr(fpsText);
        if (string.IsNullOrEmpty(expr)) return null;
        if (expr == "24000/1001") return "23.976";
        if (expr == "30000/1001") return "29.97";
        if (expr == "60000/1001") return "59.94";
        var slash = expr.IndexOf('/');
        if (slash > 0 &&
            double.TryParse(expr[..slash], NumberStyles.Float, CultureInfo.InvariantCulture, out var a) &&
            double.TryParse(expr[(slash + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var b) &&
            b > 0)
        {
            var val = Math.Clamp(a / b, 1, 1000);
            return val.ToString("0.###", CultureInfo.InvariantCulture);
        }
        if (double.TryParse(expr, NumberStyles.Float, CultureInfo.InvariantCulture, out var num) && num > 0)
            return Math.Clamp(num, 1, 1000).ToString("0.###", CultureInfo.InvariantCulture);
        return null;
    }

    /// <summary>Builds HandBrakeCLI.exe arguments for a spec.</summary>
    public static List<string> BuildCliArgs(HbSpec spec)
    {
        var container = (spec.Container ?? "mp4").Trim().ToLowerInvariant();
        var encInfo = Encoders.Resolve(spec.Encoder);
        var a = new List<string>
        {
            "-i", spec.Input,
            "-o", spec.Output,
            "-f", container switch { "mkv" => "av_mkv", "webm" => "av_webm", _ => "av_mp4" },
            "-e", spec.Encoder,
        };

        // Map generic speed presets cleanly to each HandBrake encoder's valid preset vocabulary.
        if (encInfo.Codec == "libsvtav1")
        {
            a.AddRange(new[] { "--encoder-preset", Encoders.MapSpeed(encInfo, spec.Speed) });
        }
        else if (encInfo.Codec != "libvpx-vp9" && !string.IsNullOrWhiteSpace(spec.Speed))
        {
            a.AddRange(new[] { "--encoder-preset", spec.Speed });
        }

        var mode = (spec.RateMode ?? "quality").Trim().ToLowerInvariant();
        if (mode is "bitrate" or "twopass" or "targetsize" && spec.Bitrate > 0)
        {
            a.AddRange(new[] { "-b", spec.Bitrate.ToString(CultureInfo.InvariantCulture) });
            if (spec.MultiPass || mode == "twopass") a.Add("--multi-pass");
        }
        else
        {
            var maxQ = encInfo.IsAv1 || encInfo.IsVp9 ? 63.0 : 51.0;
            a.AddRange(new[] { "-q", Math.Clamp(Math.Round(spec.Quality, 2), 0, maxQ).ToString("0.##", CultureInfo.InvariantCulture) });
        }

        if (!string.IsNullOrWhiteSpace(spec.ExtraVideoParams))
            a.AddRange(new[] { "-x", spec.ExtraVideoParams.Trim() });

        if (!spec.KeepResolution && spec.Width > 0 && spec.Height > 0)
            a.AddRange(new[] { "-w", spec.Width.ToString(CultureInfo.InvariantCulture), "-l", spec.Height.ToString(CultureInfo.InvariantCulture), "--non-anamorphic" });

        var hbFps = FormatCliFps(spec.FpsText);
        if (!string.IsNullOrEmpty(hbFps))
            a.AddRange(new[] { "-r", hbFps, "--cfr" });

        if (spec.EndSeconds > spec.StartSeconds && spec.EndSeconds > 0)
        {
            var start = Math.Max(0, spec.StartSeconds);
            var dur = spec.EndSeconds - start;
            if (start > 0)
                a.AddRange(new[] { "--start-at", "seconds:" + start.ToString("0.###", CultureInfo.InvariantCulture) });
            a.AddRange(new[] { "--stop-at", "seconds:" + dur.ToString("0.###", CultureInfo.InvariantCulture) });
        }
        else if (spec.FrameCount > 0)
        {
            if (spec.StartFrame > 0)
                a.AddRange(new[] { "--start-at", "frames:" + spec.StartFrame.ToString(CultureInfo.InvariantCulture) });
            a.AddRange(new[] { "--stop-at", "frames:" + spec.FrameCount.ToString(CultureInfo.InvariantCulture) });
        }

        if (spec.AudioMode == 2)
        {
            a.AddRange(new[] { "-a", "none" });
        }
        else
        {
            var enc = spec.AudioMode switch
            {
                0 => "copy",
                3 => "opus",
                4 => "flac16",
                _ => "av_aac",
            };
            if (spec.AudioTrackIndex < 0)
                a.Add("--all-audio");
            else
                a.AddRange(new[] { "-a", (spec.AudioTrackIndex + 1).ToString(CultureInfo.InvariantCulture) });
            a.AddRange(new[] { "-E", enc });
            if (enc is "av_aac" or "opus")
                a.AddRange(new[] { "-B", (spec.AudioBitrate > 0 ? spec.AudioBitrate : 160).ToString(CultureInfo.InvariantCulture) });
        }

        if (spec.SubtitleMode != "none")
        {
            if (!string.IsNullOrWhiteSpace(spec.SubtitleFile) && File.Exists(spec.SubtitleFile))
            {
                var ext = Path.GetExtension(spec.SubtitleFile).ToLowerInvariant();
                if (ext is ".ass" or ".ssa")
                {
                    a.AddRange(new[] { "--ssa-file", spec.SubtitleFile });
                    if (spec.SubtitleMode == "burn") a.Add("--ssa-burn=1");
                }
                else
                {
                    a.AddRange(new[] { "--srt-file", spec.SubtitleFile, "--srt-codeset", "UTF-8" });
                    if (spec.SubtitleMode == "burn") a.Add("--srt-burn=1");
                }
            }
            else if (spec.SubtitleTrackIndex >= 0)
            {
                a.AddRange(new[] { "-s", (spec.SubtitleTrackIndex + 1).ToString(CultureInfo.InvariantCulture) });
                if (spec.SubtitleMode == "burn") a.Add("--subtitle-burned=1");
            }
        }

        if (spec.Deinterlace) a.Add("--decomb");
        if (container is "mp4" or "m4v") a.Add("--optimize");
        return a;
    }
}
