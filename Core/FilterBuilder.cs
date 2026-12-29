using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MarukoToolbox.Core;

/// <summary>
/// Parameters for the visual Filter / Script Workshop.
/// Compiles directly into zero-dependency FFmpeg filtergraphs (default),
/// or modern VapourSynth (.vpy) / AviSynth+ (.avs with LSMASHVideoSource) scripts.
/// </summary>
public sealed class FilterSpec
{
    public string VideoPath { get; set; } = "";
    public string SubtitlePath { get; set; } = "";
    public string WatermarkPath { get; set; } = "";
    public string WatermarkPosition { get; set; } = "右下"; // 左上 | 右上 | 左下 | 右下

    public bool EnableColor { get; set; }
    public double Brightness { get; set; } = 0.0;   // -1.0 .. 1.0 (eq)
    public double Contrast { get; set; } = 1.0;     // 0.0 .. 2.0
    public double Saturation { get; set; } = 1.0;   // 0.0 .. 3.0
    public double Gamma { get; set; } = 1.0;        // 0.1 .. 3.0

    public bool EnableResize { get; set; }
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;

    public bool EnableCrop { get; set; }
    /// <summary>FFmpeg crop expression "w:h:x:y" or AVS style "left,top,-right,-bottom".</summary>
    public string CropExpr { get; set; } = "";

    public bool EnablePad { get; set; }
    public int PadLeft { get; set; }
    public int PadTop { get; set; }
    public int PadRight { get; set; }
    public int PadBottom { get; set; }

    public bool EnableDeinterlace { get; set; }
    public bool EnableDenoise { get; set; }
    public double DenoiseStrength { get; set; } = 4.0;
    public bool EnableDeband { get; set; }
    public bool EnableSharpen { get; set; }
    public double SharpenStrength { get; set; } = 0.6;
    public bool EnableHdrToSdr { get; set; }

    public bool EnableTrim { get; set; }
    public int TrimStartFrame { get; set; }
    public int TrimEndFrame { get; set; } = 1440;
}

public static class FilterBuilder
{
    private const string Inv = "0.###";

    /// <summary>Builds a zero-dependency FFmpeg `-vf` filtergraph string.</summary>
    public static string BuildFfmpegFilter(FilterSpec f)
    {
        var chain = new List<string>();

        if (f.EnableDeinterlace)
            chain.Add("bwdif=mode=send_frame:parity=auto:deint=all");

        if (f.EnableHdrToSdr)
            chain.Add("zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv");

        if (f.EnableCrop && !string.IsNullOrWhiteSpace(f.CropExpr))
        {
            var c = f.CropExpr.Trim();
            if (c.Contains(':'))
                chain.Add("crop=" + c);
            else
            {
                // Support AviSynth-style "left,top,-right,-bottom"
                var parts = c.Split(',', StringSplitOptions.TrimEntries);
                if (parts.Length == 4 &&
                    int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) &&
                    int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) &&
                    int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) &&
                    int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var b))
                {
                    int rw = Math.Abs(r), bh = Math.Abs(b);
                    chain.Add($"crop=iw-{l + rw}:ih-{t + bh}:{l}:{t}");
                }
            }
        }

        if (f.EnableResize && f.Width > 0 && f.Height > 0)
        {
            int w = Math.Max(2, (f.Width / 2) * 2);
            int h = Math.Max(2, (f.Height / 2) * 2);
            chain.Add($"scale={w}:{h}:flags=lanczos");
        }

        if (f.EnablePad && (f.PadLeft > 0 || f.PadTop > 0 || f.PadRight > 0 || f.PadBottom > 0))
            chain.Add($"pad=iw+{f.PadLeft + f.PadRight}:ih+{f.PadTop + f.PadBottom}:{f.PadLeft}:{f.PadTop}:black");

        if (f.EnableColor)
        {
            chain.Add(string.Format(CultureInfo.InvariantCulture,
                "eq=brightness={0}:contrast={1}:saturation={2}:gamma={3}",
                Math.Clamp(f.Brightness, -1, 1).ToString(Inv, CultureInfo.InvariantCulture),
                Math.Clamp(f.Contrast, 0, 2).ToString(Inv, CultureInfo.InvariantCulture),
                Math.Clamp(f.Saturation, 0, 3).ToString(Inv, CultureInfo.InvariantCulture),
                Math.Clamp(f.Gamma, 0.1, 3).ToString(Inv, CultureInfo.InvariantCulture)));
        }

        if (f.EnableDenoise)
        {
            var s = Math.Clamp(f.DenoiseStrength, 0.5, 20).ToString(Inv, CultureInfo.InvariantCulture);
            chain.Add($"hqdn3d={s}:{s}:6:6");
        }

        if (f.EnableDeband)
            chain.Add("gradfun=strength=1.5:radius=16");

        if (f.EnableSharpen)
        {
            var amt = Math.Clamp(f.SharpenStrength, 0.1, 2.5).ToString(Inv, CultureInfo.InvariantCulture);
            chain.Add($"unsharp=5:5:{amt}:5:5:0.0");
        }

        if (!string.IsNullOrWhiteSpace(f.SubtitlePath))
            chain.Add(Cmd.SubtitlesFilter(f.SubtitlePath));

        if (f.EnableTrim && f.TrimEndFrame > f.TrimStartFrame)
            chain.Add($"trim=start_frame={Math.Max(0, f.TrimStartFrame)}:end_frame={f.TrimEndFrame},setpts=PTS-STARTPTS");

        return string.Join(",", chain);
    }

    /// <summary>Builds a complete FFmpeg argument list for Filter Workshop (including optional image watermark overlay).</summary>
    public static List<string> BuildFfmpegEncodeArgs(
        FilterSpec f,
        string output,
        string? overrideFilter,
        string encoderKey = "x264",
        double crf = 22,
        bool audioOnly = false,
        double sourceFps = 0)
    {
        var args = new List<string> { "-y", "-hide_banner", "-nostdin", "-i", f.VideoPath };
        bool isWebm = Cmd.IsWebmOutput(output);
        bool hasTrim = f.EnableTrim && f.TrimEndFrame > f.TrimStartFrame;
        bool dropUnsyncedTrimAudio = hasTrim && f.TrimStartFrame > 0 && sourceFps <= 0.01;
        string? audioTrimFilter = null;
        if (hasTrim && sourceFps > 0.01)
        {
            var startSec = Math.Max(0, f.TrimStartFrame) / sourceFps;
            var endSec = f.TrimEndFrame / sourceFps;
            audioTrimFilter = $"atrim=start={startSec.ToString(Inv, CultureInfo.InvariantCulture)}:end={endSec.ToString(Inv, CultureInfo.InvariantCulture)},asetpts=PTS-STARTPTS";
        }

        if (audioOnly)
        {
            if (audioTrimFilter != null)
                args.AddRange(new[] { "-af", audioTrimFilter });
            var ext = System.IO.Path.GetExtension(output).ToLowerInvariant();
            string[] audioCodecArgs = ext switch
            {
                ".opus" or ".ogg" or ".webm" => new[] { "-c:a", "libopus", "-b:a", "160k" },
                ".mp3" => new[] { "-c:a", "libmp3lame", "-b:a", "192k" },
                ".flac" => new[] { "-c:a", "flac" },
                ".wav" => new[] { "-c:a", "pcm_s16le" },
                ".alac" => new[] { "-c:a", "alac" },
                _ => new[] { "-c:a", "aac", "-b:a", "160k" },
            };
            args.Add("-vn");
            args.AddRange(audioCodecArgs);
            args.Add(output);
            return args;
        }

        var vf = !string.IsNullOrWhiteSpace(overrideFilter) ? overrideFilter.Trim() : BuildFfmpegFilter(f);
        bool hasWatermark = !string.IsNullOrWhiteSpace(f.WatermarkPath);

        if (hasWatermark)
        {
            args.AddRange(new[] { "-i", f.WatermarkPath });
            var pos = f.WatermarkPosition switch
            {
                "左上" => "16:16",
                "右上" => "W-w-16:16",
                "左下" => "16:H-h-16",
                _ => "W-w-16:H-h-16",
            };
            var fc = string.IsNullOrEmpty(vf)
                ? $"[0:v][1:v]overlay={pos}[vout]"
                : $"[0:v]{vf}[vpre];[vpre][1:v]overlay={pos}[vout]";
            args.AddRange(dropUnsyncedTrimAudio
                ? new[] { "-filter_complex", fc, "-map", "[vout]" }
                : new[] { "-filter_complex", fc, "-map", "[vout]", "-map", "0:a?" });
        }
        else if (!string.IsNullOrEmpty(vf))
        {
            args.AddRange(new[] { "-vf", vf });
        }

        if (audioTrimFilter != null)
            args.AddRange(new[] { "-af", audioTrimFilter });

        var enc = Encoders.Resolve(encoderKey);
        if (isWebm && !enc.IsVp9 && !enc.IsAv1)
            enc = Encoders.Resolve("vp9");
        args.AddRange(new[] { "-c:v", enc.Codec, "-pix_fmt", enc.PixelFormat });
        args.AddRange(Cmd.BuildRateControlArgs(enc, "medium", "quality", crf, 2500));
        if (f.EnableHdrToSdr)
            args.AddRange(new[] { "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709" });
        if ((enc.Codec == "libx265" || enc.Codec is "hevc_nvenc" or "hevc_qsv" or "hevc_amf") && Cmd.IsMp4FamilyOutput(output))
            args.AddRange(new[] { "-tag:v", "hvc1" });
        if (dropUnsyncedTrimAudio)
            args.Add("-an");
        else
            args.AddRange(isWebm
                ? new[] { "-c:a", "libopus", "-b:a", "160k" }
                : new[] { "-c:a", "aac", "-b:a", "160k" });
        if (hasTrim && !dropUnsyncedTrimAudio)
            args.Add("-shortest");
        if (Cmd.IsMp4FamilyOutput(output))
            args.AddRange(new[] { "-movflags", "+faststart" });
        args.Add(output);
        return args;
    }

    /// <summary>Generates a modern VapourSynth (.vpy) Python script using lsmas.LWLibavSource.</summary>
    public static string BuildVapourSynthScript(FilterSpec f)
    {
        var sb = new StringBuilder();
        sb.AppendLine("import vapoursynth as vs");
        sb.AppendLine("core = vs.core");
        sb.AppendLine();
        var src = (f.VideoPath ?? "").Replace("\\", "/");
        sb.AppendLine($"clip = core.lsmas.LWLibavSource(r\"{src}\")");

        if (f.EnableDeinterlace)
            sb.AppendLine("clip = core.bwdif.Bwdif(clip, field=1)  # requires bwdif plugin; set field=0 for BFF");
        if (f.EnableCrop && !string.IsNullOrWhiteSpace(f.CropExpr))
            sb.AppendLine($"# Crop: {f.CropExpr}");
        if (f.EnableResize && f.Width > 0 && f.Height > 0)
            sb.AppendLine($"clip = core.resize.Lanczos(clip, width={f.Width}, height={f.Height})");
        if (f.EnablePad && (f.PadLeft + f.PadTop + f.PadRight + f.PadBottom > 0))
            sb.AppendLine($"clip = core.std.AddBorders(clip, left={f.PadLeft}, right={f.PadRight}, top={f.PadTop}, bottom={f.PadBottom})");
        if (f.EnableDeband)
            sb.AppendLine("clip = core.neo_f3kdb.Deband(clip)");
        if (!string.IsNullOrWhiteSpace(f.SubtitlePath))
        {
            var sub = f.SubtitlePath.Replace("\\", "/");
            sb.AppendLine($"clip = core.sub.TextFile(clip, file=r\"{sub}\")");
        }
        if (f.EnableTrim && f.TrimEndFrame > f.TrimStartFrame)
            sb.AppendLine($"clip = clip[{Math.Max(0, f.TrimStartFrame)}:{f.TrimEndFrame}]");

        sb.AppendLine("clip.set_output()");
        return sb.ToString();
    }

    /// <summary>Generates a modern AviSynth+ (.avs) script using LWLibavVideoSource (supports MKV/MP4/AVI/TS/WebM).</summary>
    public static string BuildAviSynthPlusScript(FilterSpec f)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# AviSynth+ modern template (LSMASHSource)");
        if (!string.IsNullOrWhiteSpace(f.VideoPath))
        {
            var src = f.VideoPath.Replace("\\", "/");
            // LSMASHVideoSource handles MP4/MOV/M4V natively without index files; LWLibavVideoSource handles MKV/TS/AVI/WebM.
            var ext = System.IO.Path.GetExtension(src).ToLowerInvariant();
            var loader = ext is ".mp4" or ".mov" or ".m4v" or ".3gp" ? "LSMASHVideoSource" : "LWLibavVideoSource";
            sb.AppendLine($"video = {loader}(\"{src}\")");
            sb.AppendLine("video = ConvertBits(video, 8)");
        }
        if (f.EnableDeinterlace)
            sb.AppendLine("video = QTGMC(video, Preset=\"Fast\")");
        if (f.EnableColor)
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "video = Tweak(video, hue=0.0, sat={0}, bright={1}, cont={2})",
                f.Saturation.ToString(Inv, CultureInfo.InvariantCulture),
                (f.Brightness * 255).ToString("0.#", CultureInfo.InvariantCulture),
                f.Contrast.ToString(Inv, CultureInfo.InvariantCulture)));
        if (f.EnableResize && f.Width > 0 && f.Height > 0)
            sb.AppendLine($"video = LanczosResize(video, {f.Width}, {f.Height})");
        if (f.EnableSharpen)
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "video = Sharpen(video, {0})", Math.Clamp(f.SharpenStrength, 0, 1).ToString(Inv, CultureInfo.InvariantCulture)));
        if (f.EnableCrop && !string.IsNullOrWhiteSpace(f.CropExpr))
        {
            var c = f.CropExpr.Trim();
            if (c.Contains(':'))
            {
                var p = c.Split(':', StringSplitOptions.TrimEntries);
                if (p.Length == 4 &&
                    int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var cw) &&
                    int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ch) &&
                    int.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var cx) &&
                    int.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var cy))
                    sb.AppendLine($"video = Crop(video, {cx}, {cy}, {cw}, {ch})");
                else
                    sb.AppendLine($"# Crop (FFmpeg syntax): {c}");
            }
            else
            {
                sb.AppendLine($"video = Crop(video, {c})");
            }
        }
        if (f.EnablePad && (f.PadLeft + f.PadTop + f.PadRight + f.PadBottom > 0))
            sb.AppendLine($"video = AddBorders(video, {f.PadLeft}, {f.PadTop}, {f.PadRight}, {f.PadBottom})");
        if (!string.IsNullOrWhiteSpace(f.SubtitlePath))
        {
            var sub = f.SubtitlePath.Replace("\\", "/");
            if (sub.EndsWith(".idx", StringComparison.OrdinalIgnoreCase))
                sb.AppendLine($"video = VobSub(video, \"{sub}\")");
            else
                sb.AppendLine($"video = TextSub(video, \"{sub}\")");
        }
        if (f.EnableTrim && f.TrimEndFrame > f.TrimStartFrame)
        {
            var startFrame = Math.Max(0, f.TrimStartFrame);
            var endInclusive = Math.Max(startFrame, f.TrimEndFrame - 1);
            sb.AppendLine($"video = Trim(video, {startFrame}, {endInclusive})");
        }
        sb.AppendLine("return video");
        return sb.ToString();
    }
}
