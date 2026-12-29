using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MarukoToolbox.Core;

public sealed class StreamInfo
{
    public int Index { get; set; }
    /// <summary>Zero-based index within streams of the same codec_type (e.g. 0:a:0, 0:a:1).</summary>
    public int TypeIndex { get; set; }
    public string Type { get; set; } = "";
    public string Codec { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    public string? FpsRaw { get; set; }
    public long Frames { get; set; }
    public int Channels { get; set; }
    public string? ChannelLayout { get; set; }
    public int SampleRate { get; set; }
    public long BitRate { get; set; }
    public string? Language { get; set; }
    public string? Title { get; set; }
    public string? Profile { get; set; }
    public int BitDepth { get; set; }
    public string? PixelFormat { get; set; }
    public string? CodecLong { get; set; }
    public string? CodecTag { get; set; }
    public string? ColorSpace { get; set; }
    public string? ColorTransfer { get; set; }
    public string? ColorPrimaries { get; set; }
    public string? ColorRange { get; set; }
    public bool IsHdr { get; set; }
    public string HdrLabel { get; set; } = "SDR";
    public string? PixelAspect { get; set; }
    public string? DisplayAspect { get; set; }
    public string? EncodedDate { get; set; }
    public string? HandlerName { get; set; }
    public double StreamDuration { get; set; }
    public long StreamSize { get; set; }
    public int BitsPerSample { get; set; }
    public int Level { get; set; }
    public bool IsDefault { get; set; }
    public bool IsForced { get; set; }
    public bool IsAttachedPic { get; set; }
    public string? AttachmentFileName { get; set; }
    public string? AttachmentMimeType { get; set; }

    public int EffectiveBitDepth
    {
        get
        {
            if (BitDepth > 0) return BitDepth;
            if (BitsPerSample > 0) return BitsPerSample;
            var p = (PixelFormat ?? "").ToLowerInvariant();
            if (p.Length == 0) return 0;
            if (p.Contains("16le", StringComparison.Ordinal) || p.Contains("16be", StringComparison.Ordinal) ||
                p.Contains("p16", StringComparison.Ordinal) || p.Contains("16b", StringComparison.Ordinal)) return 16;
            if (p.Contains("12le", StringComparison.Ordinal) || p.Contains("12be", StringComparison.Ordinal) ||
                p.Contains("p12", StringComparison.Ordinal) || p.Contains("12b", StringComparison.Ordinal)) return 12;
            if (p.Contains("10le", StringComparison.Ordinal) || p.Contains("10be", StringComparison.Ordinal) ||
                p.Contains("p010", StringComparison.Ordinal) || p.Contains("p210", StringComparison.Ordinal) ||
                p.Contains("p410", StringComparison.Ordinal) || p.Contains("10b", StringComparison.Ordinal)) return 10;
            return 8;
        }
    }

    public string ShortLabel
    {
        get
        {
            var lang = !string.IsNullOrEmpty(Language) && Language != "und" ? Language : "";
            var title = !string.IsNullOrEmpty(Title) ? $"「{Title}」" : "";
            return Type switch
            {
                "video" => $"#{Index} {Codec.ToUpperInvariant()} {Width}x{Height} {(Fps > 0 ? $"{Fps:0.##}fps" : "")} {(IsHdr ? HdrLabel : "")}".Trim(),
                "audio" => $"#{Index} {Codec.ToUpperInvariant()} {(Channels > 0 ? $"{Channels}ch" : "")} {(SampleRate > 0 ? $"{SampleRate / 1000.0:0.#}kHz" : "")} {(BitRate > 0 ? $"{BitRate / 1000}kbps" : "")} {lang} {title}".Trim(),
                "subtitle" => $"#{Index} {Codec.ToUpperInvariant()} {lang} {title}".Trim(),
                "attachment" => $"#{Index} {AttachmentFileName ?? "attachment"} ({AttachmentMimeType ?? Codec})".Trim(),
                _ => $"#{Index} {Type} {Codec} {lang} {title}".Trim(),
            };
        }
    }
}

public sealed class ChapterInfo
{
    public int Id { get; set; }
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }
    public string Title { get; set; } = "";
}

public sealed class MediaInfo
{
    public string Path { get; set; } = "";
    public string FileName => System.IO.Path.GetFileName(Path);
    public double Duration { get; set; }
    public long Size { get; set; }
    public string Format { get; set; } = "";
    public string FormatShort { get; set; } = "";
    public long BitRate { get; set; }
    public string? Encoder { get; set; }
    public string? CreationTime { get; set; }
    public string? MediaInfoRawText { get; set; }
    public List<StreamInfo> Streams { get; } = new();
    public List<ChapterInfo> Chapters { get; } = new();

    public StreamInfo? Video => Streams.Find(s => s.Type == "video" && !s.IsAttachedPic);
    public List<StreamInfo> Videos => Streams.FindAll(s => s.Type == "video" && !s.IsAttachedPic);
    public List<StreamInfo> Audios => Streams.FindAll(s => s.Type == "audio");
    public List<StreamInfo> Subs => Streams.FindAll(s => s.Type == "subtitle");
    public List<StreamInfo> Attachments => Streams.FindAll(s => s.Type == "attachment" || s.IsAttachedPic);

    public string DurationText
    {
        get
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, Duration));
            return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        }
    }

    public string SizeText => Size > 0 ? $"{Size / 1024.0 / 1024.0:0.00} MB" : "-";
    public string BitRateText => BitRate > 0 ? $"{BitRate / 1000} kbps" : "-";

    /// <summary>Compact single-line summary shown in VideoPage / CommonPage headers.</summary>
    public string CompactSummary
    {
        get
        {
            var parts = new List<string>();
            if (Video is { } v)
            {
                var codec = v.Codec.ToUpperInvariant();
                var depth = v.EffectiveBitDepth > 8 ? $" {v.EffectiveBitDepth}bit" : "";
                var hdr = v.IsHdr ? $" {v.HdrLabel}" : "";
                parts.Add($"{codec}{depth}{hdr}");
                if (v.Width > 0 && v.Height > 0) parts.Add($"{v.Width}×{v.Height}");
                if (v.Fps > 0) parts.Add($"{v.Fps:0.###}fps");
            }
            if (Duration > 0) parts.Add(DurationText);
            if (Size > 0) parts.Add(SizeText);
            parts.Add(L.F("音轨 {0}", "Audio {0}", Audios.Count));
            if (Subs.Count > 0) parts.Add(L.F("字幕 {0}", "Subs {0}", Subs.Count));
            return string.Join(" · ", parts);
        }
    }

    public string Describe()
    {
        var sb = new StringBuilder();
        sb.AppendLine(FileName);
        sb.AppendLine("容器：" + Format);
        sb.AppendLine("总码率：" + BitRateText);
        sb.AppendLine("大小：" + SizeText);
        sb.AppendLine("时长：" + DurationText);
        var v = Video;
        if (v != null)
        {
            sb.AppendLine();
            sb.AppendLine($"视频({v.Index})：{v.Codec}");
            sb.AppendLine($"分辨率：{v.Width}x{v.Height}");
            sb.AppendLine($"帧率：{v.Fps:0.###}");
            sb.AppendLine("Profile：" + (v.Profile ?? "-"));
            sb.AppendLine("像素格式：" + (v.PixelFormat ?? "-"));
            sb.AppendLine("动态范围：" + v.HdrLabel);
            sb.AppendLine("位深度：" + (v.EffectiveBitDepth > 0 ? v.EffectiveBitDepth.ToString() : "-"));
            sb.AppendLine("码率：" + (v.BitRate > 0 ? $"{v.BitRate / 1000} kbps" : "-"));
            if (v.Frames > 0) sb.AppendLine("总帧数：" + v.Frames);
        }
        foreach (var a in Audios)
        {
            sb.AppendLine();
            sb.AppendLine($"音频({a.Index})：{a.Codec}");
            sb.AppendLine("码率：" + (a.BitRate > 0 ? $"{a.BitRate / 1000} kbps" : "-"));
            sb.AppendLine("采样率：" + (a.SampleRate > 0 ? a.SampleRate + " Hz" : "-"));
            sb.AppendLine("声道数：" + (a.Channels > 0 ? a.Channels.ToString() : "-"));
            if (!string.IsNullOrEmpty(a.Language)) sb.AppendLine("语言：" + a.Language);
        }
        foreach (var s in Subs)
        {
            sb.AppendLine();
            sb.AppendLine($"字幕({s.Index})：{s.Codec}");
            if (!string.IsNullOrEmpty(s.Language)) sb.AppendLine("语言：" + s.Language);
        }
        return sb.ToString();
    }
}

public static class Ff
{
    // Probe results are reused by the UI (selection preview) and again by the queued job when it starts.
    // Keyed by the file path and validated against (size, mtime) so a replaced file is re-probed.
    private const int ProbeCacheCapacity = 64;
    private static readonly object ProbeCacheGate = new();
    private static readonly Dictionary<string, (string Signature, MediaInfo Info)> ProbeCache = new(StringComparer.OrdinalIgnoreCase);

    private static string ProbeSignature(string file)
    {
        try
        {
            var fi = new FileInfo(file);
            return fi.Exists ? $"{fi.Length}|{fi.LastWriteTimeUtc.Ticks}" : "";
        }
        catch { return ""; }
    }

    /// <summary>
    /// Probes a media file using ffprobe with strictly separated stdout/stderr so warnings never corrupt JSON.
    /// Also optionally queries MediaInfo.dll when available.
    /// </summary>
    public static async Task<MediaInfo?> ProbeAsync(string file, CancellationToken ct = default, bool includeMediaInfoDll = false)
    {
        if (string.IsNullOrEmpty(file) || !File.Exists(file)) return null;
        if (!Tools.HasFfprobe) return null;

        // The MediaInfo.dll variant enriches the result in place and is not cached.
        bool cacheable = !includeMediaInfoDll;
        var signature = cacheable ? ProbeSignature(file) : "";
        if (cacheable && signature.Length > 0)
        {
            lock (ProbeCacheGate)
            {
                if (ProbeCache.TryGetValue(file, out var hit) && hit.Signature == signature)
                    return hit.Info;
            }
        }

        var args = new List<string>
        {
            "-v", "error", "-print_format", "json",
            "-show_format", "-show_streams", "-show_chapters", file
        };

        string stdout;
        int code;
        try
        {
            var res = await Runner.CaptureAsync(Tools.Ffprobe, args, ct, 15_000).ConfigureAwait(false);
            code = res.ExitCode;
            stdout = res.Stdout;
        }
        catch { return null; }

        if (code != 0 || string.IsNullOrWhiteSpace(stdout)) return null;

        var mi = ParseFfprobeJson(stdout, file);
        if (mi != null && includeMediaInfoDll && Tools.HasMediaInfoDll && !ct.IsCancellationRequested)
        {
            mi.MediaInfoRawText = MediaInfoNative.TryReadInform(Tools.MediaInfoDll, file);
        }
        if (mi != null && cacheable && signature.Length > 0)
        {
            lock (ProbeCacheGate)
            {
                if (ProbeCache.Count >= ProbeCacheCapacity) ProbeCache.Clear();
                ProbeCache[file] = (signature, mi);
            }
        }
        return mi;
    }

    /// <summary>Parses raw ffprobe JSON (exposed for unit tests).</summary>
    public static MediaInfo? ParseFfprobeJson(string json, string filePath)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var mi = new MediaInfo { Path = filePath };
            if (root.TryGetProperty("format", out var fmt))
            {
                mi.Format = Str(fmt, "format_long_name") ?? Str(fmt, "format_name") ?? "";
                mi.FormatShort = Str(fmt, "format_name") ?? "";
                mi.Duration = Dbl(fmt, "duration");
                mi.Size = Lng(fmt, "size");
                mi.BitRate = Lng(fmt, "bit_rate");
                if (fmt.TryGetProperty("tags", out var ftags))
                {
                    mi.Encoder = Str(ftags, "encoder");
                    mi.CreationTime = Str(ftags, "creation_time");
                }
            }

            if (mi.Size <= 0 && File.Exists(filePath))
            {
                try { mi.Size = new FileInfo(filePath).Length; } catch { }
            }

            var typeCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
            {
                foreach (var st in streams.EnumerateArray())
                {
                    var type = Str(st, "codec_type") ?? "";
                    typeCounts.TryGetValue(type, out var tIdx);
                    typeCounts[type] = tIdx + 1;

                    var avgRate = Str(st, "avg_frame_rate") ?? "";
                    var rRate = Str(st, "r_frame_rate") ?? "";
                    var fps = ParseFps(avgRate);
                    if (fps <= 0) fps = ParseFps(rRate);

                    var si = new StreamInfo
                    {
                        Index = (int)Lng(st, "index"),
                        TypeIndex = tIdx,
                        Type = type,
                        Codec = Str(st, "codec_name") ?? "",
                        Width = (int)Lng(st, "width"),
                        Height = (int)Lng(st, "height"),
                        Fps = fps,
                        FpsRaw = !string.IsNullOrEmpty(avgRate) && avgRate != "0/0" ? avgRate : rRate,
                        Frames = Lng(st, "nb_frames"),
                        Channels = (int)Lng(st, "channels"),
                        ChannelLayout = Str(st, "channel_layout"),
                        SampleRate = (int)Lng(st, "sample_rate"),
                        BitRate = Lng(st, "bit_rate"),
                        Profile = Str(st, "profile"),
                        BitDepth = (int)Lng(st, "bits_per_raw_sample"),
                        PixelFormat = Str(st, "pix_fmt"),
                        CodecLong = Str(st, "codec_long_name"),
                        CodecTag = Str(st, "codec_tag_string"),
                        ColorSpace = Str(st, "color_space"),
                        ColorTransfer = Str(st, "color_transfer"),
                        ColorPrimaries = Str(st, "color_primaries"),
                        ColorRange = Str(st, "color_range"),
                        PixelAspect = Str(st, "sample_aspect_ratio"),
                        DisplayAspect = Str(st, "display_aspect_ratio"),
                        StreamDuration = Dbl(st, "duration"),
                        Level = (int)Lng(st, "level"),
                        BitsPerSample = (int)Lng(st, "bits_per_sample"),
                    };

                    if (st.TryGetProperty("disposition", out var disp) && disp.ValueKind == JsonValueKind.Object)
                    {
                        si.IsDefault = Lng(disp, "default") != 0;
                        si.IsForced = Lng(disp, "forced") != 0;
                        si.IsAttachedPic = Lng(disp, "attached_pic") != 0;
                    }

                    if (st.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
                    {
                        si.Language = Str(tags, "language");
                        si.Title = Str(tags, "title");
                        si.EncodedDate = Str(tags, "creation_time");
                        si.HandlerName = Str(tags, "handler_name");
                        si.AttachmentFileName = Str(tags, "filename");
                        si.AttachmentMimeType = Str(tags, "mimetype");
                        if (si.StreamSize <= 0)
                        {
                            var numBytes = Lng(tags, "NUMBER_OF_BYTES") > 0 ? Lng(tags, "NUMBER_OF_BYTES") : Lng(tags, "NUMBER_OF_BYTES-eng");
                            if (numBytes > 0) si.StreamSize = numBytes;
                        }
                    }

                    // Detect HDR / Dolby Vision / HLG
                    DetectHdr(st, si);
                    mi.Streams.Add(si);
                }
            }

            if (root.TryGetProperty("chapters", out var chapters) && chapters.ValueKind == JsonValueKind.Array)
            {
                int idx = 0;
                foreach (var ch in chapters.EnumerateArray())
                {
                    var title = "";
                    if (ch.TryGetProperty("tags", out var ctags))
                        title = Str(ctags, "title") ?? "";
                    mi.Chapters.Add(new ChapterInfo
                    {
                        Id = idx++,
                        StartSeconds = Dbl(ch, "start_time"),
                        EndSeconds = Dbl(ch, "end_time"),
                        Title = string.IsNullOrWhiteSpace(title) ? $"Chapter {idx}" : title,
                    });
                }
            }

            if (mi.Duration <= 0 && mi.Video is { Frames: > 0, Fps: > 0 })
                mi.Duration = mi.Video.Frames / mi.Video.Fps;
            return mi;
        }
        catch { return null; }
    }

    private static void DetectHdr(JsonElement st, StreamInfo si)
    {
        if (si.Type != "video") return;
        bool hasDv = false;
        bool hasHdr10Meta = false;
        if (st.TryGetProperty("side_data_list", out var sdl) && sdl.ValueKind == JsonValueKind.Array)
        {
            foreach (var sd in sdl.EnumerateArray())
            {
                var sdType = Str(sd, "side_data_type") ?? "";
                if (sdType.Contains("DOVI", StringComparison.OrdinalIgnoreCase) ||
                    sdType.Contains("Dolby Vision", StringComparison.OrdinalIgnoreCase))
                    hasDv = true;
                if (sdType.Contains("Mastering display", StringComparison.OrdinalIgnoreCase) ||
                    sdType.Contains("Content light level", StringComparison.OrdinalIgnoreCase))
                    hasHdr10Meta = true;
            }
        }

        var trc = (si.ColorTransfer ?? "").ToLowerInvariant();
        if (hasDv) { si.IsHdr = true; si.HdrLabel = "Dolby Vision"; }
        else if (trc == "smpte2084") { si.IsHdr = true; si.HdrLabel = hasHdr10Meta ? "HDR10" : "HDR (PQ)"; }
        else if (trc == "arib-std-b67") { si.IsHdr = true; si.HdrLabel = "HLG"; }
        else { si.IsHdr = false; si.HdrLabel = "SDR"; }
    }

    /// <summary>Builds FFmpeg arguments for extracting a single preview frame (preserving subtitle timestamps accurately when needed).</summary>
    public static List<string> BuildExtractFrameArgs(
        string file,
        string outPng,
        double seconds,
        int maxWidth = 640,
        string? extraFilter = null,
        string? watermarkPath = null,
        string watermarkPosition = "右下")
    {
        var scaleExpr = $"scale='min({maxWidth},iw)':-2";
        var vf = !string.IsNullOrWhiteSpace(extraFilter) ? extraFilter + "," + scaleExpr : scaleExpr;

        bool hasFrameTrim = !string.IsNullOrWhiteSpace(extraFilter) &&
            extraFilter.Contains("trim=", StringComparison.OrdinalIgnoreCase);
        bool preserveTimestampsForSubs = !hasFrameTrim &&
            seconds > 0 &&
            !string.IsNullOrWhiteSpace(extraFilter) &&
            (extraFilter.Contains("subtitles=", StringComparison.OrdinalIgnoreCase) ||
             extraFilter.Contains("ass=", StringComparison.OrdinalIgnoreCase));

        var secText = Math.Max(0, seconds).ToString("0.###", CultureInfo.InvariantCulture);
        var args = new List<string>
        {
            "-y", "-hide_banner", "-loglevel", "error", "-nostdin",
        };
        if (!hasFrameTrim)
        {
            args.AddRange(new[] { "-ss", secText });
            if (preserveTimestampsForSubs)
                args.Add("-copyts");
        }
        args.AddRange(new[] { "-i", file });

        if (!string.IsNullOrWhiteSpace(watermarkPath))
        {
            args.AddRange(new[] { "-i", watermarkPath });
            var pos = watermarkPosition switch
            {
                "左上" => "16:16",
                "右上" => "W-w-16:16",
                "左下" => "16:H-h-16",
                _ => "W-w-16:H-h-16",
            };
            var pre = string.IsNullOrWhiteSpace(extraFilter)
                ? $"[0:v][1:v]overlay={pos},{scaleExpr}[vout]"
                : $"[0:v]{extraFilter}[vpre];[vpre][1:v]overlay={pos},{scaleExpr}[vout]";
            if (preserveTimestampsForSubs)
                args.AddRange(new[] { "-ss", secText });
            args.AddRange(new[] { "-filter_complex", pre, "-map", "[vout]", "-frames:v", "1", outPng });
        }
        else
        {
            if (preserveTimestampsForSubs)
                args.AddRange(new[] { "-ss", secText });
            args.AddRange(new[] { "-frames:v", "1", "-vf", vf, outPng });
        }

        return args;
    }

    /// <summary>Extracts a single preview frame as PNG for visual clip/filter preview.</summary>
    public static async Task<string?> ExtractFrameAsync(
        string file,
        double seconds,
        int maxWidth = 640,
        string? extraFilter = null,
        CancellationToken ct = default,
        string? watermarkPath = null,
        string watermarkPosition = "右下")
    {
        if (!Tools.HasFfmpeg || !File.Exists(file)) return null;
        var outPng = AppPaths.NewTempFile("preview", ".png");
        var validWatermark = !string.IsNullOrWhiteSpace(watermarkPath) && File.Exists(watermarkPath) ? watermarkPath : null;
        var args = BuildExtractFrameArgs(file, outPng, seconds, maxWidth, extraFilter, validWatermark, watermarkPosition);

        try
        {
            var (code, _, _) = await Runner.CaptureAsync(Tools.Ffmpeg, args, ct, 12_000).ConfigureAwait(false);
            if (code == 0 && File.Exists(outPng) && new FileInfo(outPng).Length > 0)
                return outPng;
            try { if (File.Exists(outPng)) File.Delete(outPng); } catch { }
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try { if (File.Exists(outPng)) File.Delete(outPng); } catch { }
            throw;
        }
        catch
        {
            try { if (File.Exists(outPng)) File.Delete(outPng); } catch { }
            return null;
        }
    }

    private static readonly Regex CropRegex = new(@"crop=(\d+:\d+:\d+:\d+)", RegexOptions.Compiled);

    /// <summary>Runs fast 3-point cropdetect to discover black letterbox/pillarbox bars.</summary>
    public static async Task<string?> DetectCropAsync(string file, double durationSeconds, CancellationToken ct = default)
    {
        if (!Tools.HasFfmpeg || !File.Exists(file)) return null;
        var points = durationSeconds > 10
            ? new[] { durationSeconds * 0.2, durationSeconds * 0.5, durationSeconds * 0.8 }
            : new[] { Math.Max(0, durationSeconds * 0.3) };

        var counts = new Dictionary<string, int>();
        foreach (var sec in points)
        {
            ct.ThrowIfCancellationRequested();
            var args = new List<string>
            {
                "-hide_banner", "-nostdin",
                "-ss", sec.ToString("0.###", CultureInfo.InvariantCulture),
                "-i", file,
                "-frames:v", "12",
                "-vf", "cropdetect=24:2:0",
                "-f", "null", "-"
            };
            try
            {
                var (_, _, stderr) = await Runner.CaptureAsync(Tools.Ffmpeg, args, ct, 8_000).ConfigureAwait(false);
                foreach (Match m in CropRegex.Matches(stderr))
                {
                    var val = m.Groups[1].Value;
                    counts[val] = counts.GetValueOrDefault(val) + 1;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { }
        }
        return counts.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault();
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double Dbl(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return d;
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var d2)) return d2;
        return 0;
    }

    private static long Lng(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l)) return l;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out var l2)) return l2;
        return 0;
    }

    public static double ParseFps(string s)
    {
        if (string.IsNullOrEmpty(s) || s == "0/0") return 0;
        var parts = s.Split('/');
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d != 0)
            return n / d;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }
}

/// <summary>
/// Optional dynamic loader for MediaInfo.dll (BSD-2-Clause) if installed by the user.
/// Safely returns null if absent or incompatible; never crashes the UI process.
/// </summary>
public static class MediaInfoNative
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr MiNewDelegate();
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void MiDeleteDelegate(IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate IntPtr MiOpenDelegate(IntPtr handle, string fileName);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void MiCloseDelegate(IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr MiInformDelegate(IntPtr handle, IntPtr reserved);

    private static IntPtr _lib;
    private static string? _libPath;
    private static readonly object LoadGate = new();

    public static string? TryReadInform(string dllPath, string mediaFile)
    {
        if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath) || !File.Exists(mediaFile)) return null;
        try
        {
            lock (LoadGate)
            {
                if (!string.Equals(_libPath, dllPath, StringComparison.OrdinalIgnoreCase))
                {
                    ReleaseLocked();
                    if (!NativeLibrary.TryLoad(dllPath, out _lib))
                    {
                        _lib = IntPtr.Zero;
                        return null;
                    }
                    _libPath = dllPath;
                }

                if (!NativeLibrary.TryGetExport(_lib, "MediaInfo_New", out var pNew) ||
                    !NativeLibrary.TryGetExport(_lib, "MediaInfo_Delete", out var pDel) ||
                    !NativeLibrary.TryGetExport(_lib, "MediaInfo_Open", out var pOpen) ||
                    !NativeLibrary.TryGetExport(_lib, "MediaInfo_Close", out var pClose) ||
                    !NativeLibrary.TryGetExport(_lib, "MediaInfo_Inform", out var pInform))
                {
                    ReleaseLocked();
                    return null;
                }

                var miNew = Marshal.GetDelegateForFunctionPointer<MiNewDelegate>(pNew);
                var miDel = Marshal.GetDelegateForFunctionPointer<MiDeleteDelegate>(pDel);
                var miOpen = Marshal.GetDelegateForFunctionPointer<MiOpenDelegate>(pOpen);
                var miClose = Marshal.GetDelegateForFunctionPointer<MiCloseDelegate>(pClose);
                var miInform = Marshal.GetDelegateForFunctionPointer<MiInformDelegate>(pInform);

                var handle = miNew();
                if (handle == IntPtr.Zero) return null;
                try
                {
                    if (miOpen(handle, mediaFile) == IntPtr.Zero) return null;
                    var txtPtr = miInform(handle, IntPtr.Zero);
                    return txtPtr != IntPtr.Zero ? Marshal.PtrToStringUni(txtPtr) : null;
                }
                finally
                {
                    try { miClose(handle); } catch { }
                    try { miDel(handle); } catch { }
                }
            }
        }
        catch { return null; }
    }

    /// <summary>
    /// Releases the loaded MediaInfo.dll so the file can be replaced or deleted (the DLL stays locked
    /// for the lifetime of the process otherwise). The next TryReadInform call loads it again.
    /// </summary>
    public static void Unload()
    {
        lock (LoadGate)
        {
            ReleaseLocked();
            _libPath = null;
        }
    }

    /// <summary>
    /// Unloads MediaInfo.dll and executes <paramref name="action"/> while holding <see cref="LoadGate"/>
    /// so concurrent probes cannot reload and lock the DLL before replacement or deletion finishes.
    /// </summary>
    public static void RunWhileUnloaded(Action action)
    {
        lock (LoadGate)
        {
            ReleaseLocked();
            _libPath = null;
            action();
        }
    }

    private static void ReleaseLocked()
    {
        if (_lib != IntPtr.Zero)
        {
            try { NativeLibrary.Free(_lib); } catch { }
            _lib = IntPtr.Zero;
        }
        _libPath = null;
    }
}
