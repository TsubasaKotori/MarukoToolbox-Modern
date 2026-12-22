using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MarukoToolbox.Core;

public sealed class StreamInfo
{
    public int Index { get; set; }
    public string Type { get; set; } = "";
    public string Codec { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    public long Frames { get; set; }
    public int Channels { get; set; }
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
    public string? ColorRange { get; set; }
    public string? Chroma { get; set; }
    public string? PixelAspect { get; set; }
    public string? DisplayAspect { get; set; }
    public string? EncodedDate { get; set; }
    public string? HandlerName { get; set; }
    public double StreamDuration { get; set; }
    public long StreamSize { get; set; }
    public int BitsPerSample { get; set; }
    public int Level { get; set; }
}

public sealed class MediaInfo
{
    public string Path { get; set; } = "";
    public string FileName => System.IO.Path.GetFileName(Path);
    public double Duration { get; set; }
    public long Size { get; set; }
    public string Format { get; set; } = "";
    public long BitRate { get; set; }
    public string? Encoder { get; set; }
    public string? CreationTime { get; set; }
    public List<StreamInfo> Streams { get; } = new();

    public StreamInfo? Video => Streams.Find(s => s.Type == "video");
    public List<StreamInfo> Audios => Streams.FindAll(s => s.Type == "audio");
    public List<StreamInfo> Subs => Streams.FindAll(s => s.Type == "subtitle");

    public string DurationText
    {
        get
        {
            var t = TimeSpan.FromSeconds(Duration);
            return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        }
    }

    public string SizeText => Size > 0 ? $"{Size / 1024.0 / 1024.0:0.00} MB" : "-";
    public string BitRateText => BitRate > 0 ? $"{BitRate / 1000} kbps" : "-";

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
            sb.AppendLine("位深度：" + (v.BitDepth > 0 ? v.BitDepth.ToString() : "-"));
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
    public static async Task<MediaInfo?> ProbeAsync(string file, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(file) || !File.Exists(file)) return null;
        if (string.IsNullOrEmpty(Tools.Ffprobe)) return null;

        var args = new List<string>
        {
            "-v", "error", "-print_format", "json", "-show_format", "-show_streams", file
        };
        var sb = new StringBuilder();
        int code;
        try
        {
            code = await Runner.RunAsync(Tools.Ffprobe, args, l => sb.AppendLine(l), ct).ConfigureAwait(false);
        }
        catch { return null; }
        if (code != 0) return null;

        try
        {
            using var doc = JsonDocument.Parse(sb.ToString());
            var root = doc.RootElement;
            var mi = new MediaInfo { Path = file };
            if (root.TryGetProperty("format", out var fmt))
            {
                mi.Format = Str(fmt, "format_long_name") ?? Str(fmt, "format_name") ?? "";
                mi.Duration = Dbl(fmt, "duration");
                mi.Size = Lng(fmt, "size");
                mi.BitRate = Lng(fmt, "bit_rate");
                if (fmt.TryGetProperty("tags", out var ftags))
                {
                    mi.Encoder = Str(ftags, "encoder");
                    mi.CreationTime = Str(ftags, "creation_time");
                }
            }
            if (root.TryGetProperty("streams", out var streams))
            {
                foreach (var st in streams.EnumerateArray())
                {
                    var si = new StreamInfo
                    {
                        Index = (int)Lng(st, "index"),
                        Type = Str(st, "codec_type") ?? "",
                        Codec = Str(st, "codec_name") ?? "",
                        Width = (int)Lng(st, "width"),
                        Height = (int)Lng(st, "height"),
                        Fps = ParseFps(Str(st, "avg_frame_rate") ?? Str(st, "r_frame_rate") ?? ""),
                        Frames = Lng(st, "nb_frames"),
                        Channels = (int)Lng(st, "channels"),
                        SampleRate = (int)Lng(st, "sample_rate"),
                        BitRate = Lng(st, "bit_rate"),
                        Profile = Str(st, "profile"),
                        BitDepth = (int)Lng(st, "bits_per_raw_sample"),
                        PixelFormat = Str(st, "pix_fmt"),
                        CodecLong = Str(st, "codec_long_name"),
                        CodecTag = Str(st, "codec_tag_string"),
                        ColorSpace = Str(st, "color_space"),
                        ColorRange = Str(st, "color_range"),
                        PixelAspect = Str(st, "sample_aspect_ratio"),
                        DisplayAspect = Str(st, "display_aspect_ratio"),
                        StreamDuration = Dbl(st, "duration"),
                        Level = (int)Lng(st, "level"),
                        BitsPerSample = (int)Lng(st, "bits_per_sample"),
                    };
                    if (st.TryGetProperty("tags", out var tags))
                    {
                        si.Language = Str(tags, "language");
                        si.Title = Str(tags, "title");
                        si.EncodedDate = Str(tags, "creation_time");
                        si.HandlerName = Str(tags, "handler_name");
                    }
                    mi.Streams.Add(si);
                }
            }
            if (mi.Duration <= 0 && mi.Video is { Frames: > 0, Fps: > 0 })
                mi.Duration = mi.Video.Frames / mi.Video.Fps;
            return mi;
        }
        catch { return null; }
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

    private static double ParseFps(string s)
    {
        if (string.IsNullOrEmpty(s) || s == "0/0") return 0;
        var parts = s.Split('/');
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d != 0)
            return n / d;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }
}
