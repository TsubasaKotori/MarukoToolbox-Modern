using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace MarukoToolbox.Core;

/// <summary>ffmpeg command builders. Coordinate with the original tool's recipes (see 帮助).</summary>
public static class Cmd
{
    private const string Inv = "0.###";

    public static readonly string[] Presets =
    {
        "ultrafast", "superfast", "veryfast", "faster", "fast", "medium", "slow", "slower", "veryslow", "placebo"
    };

    public static readonly string[] VideoEncoders = { "x264 (H.264)", "x265 (HEVC)" };
    public static readonly string[] AudioEncoders = { "AAC", "MP3", "FLAC", "ALAC", "WAV", "自定义" };
    public static readonly string[] AudioModes = { "复制音频流", "压制音频 (AAC)", "无音频流" };
    public static readonly string[] Containers = { "mp4", "mkv", "flv", "ts", "mov" };

    public static string SubtitlesFilter(string path)
    {
        var p = path.Replace("\\", "/").Replace(":", "\\:").Replace("'", "\\'");
        return "subtitles=filename='" + p + "'";
    }

    public sealed class VideoJob
    {
        public string Input = "";
        public string Output = "";
        public string? Subtitle;
        public string Encoder = "x264";
        public string Mode = "crf"; // crf | custom | 2pass
        public double Crf = 24;
        public int Bitrate = 800;
        public string Preset = "veryslow";
        public string CustomParams = "";
        public int Width;
        public int Height;
        public bool KeepResolution = true;
        public int StartFrame;
        public int FrameCount;
        public double Fps;
        public int AudioMode;
        public int AudioBitrate = 128;
        public int Threads;
        public string? PassLogFile;
    }

    public static List<List<string>> VideoStages(VideoJob j)
    {
        var stages = new List<List<string>>();

        var head = new List<string> { "-y", "-hide_banner", "-nostdin" };
        if (j.StartFrame > 0 && j.Fps > 0)
        {
            head.Add("-ss");
            head.Add((j.StartFrame / j.Fps).ToString(Inv, CultureInfo.InvariantCulture));
        }
        if (j.FrameCount > 0)
        {
            head.Add("-frames:v");
            head.Add(j.FrameCount.ToString());
        }
        head.Add("-i");
        head.Add(j.Input);

        var filters = new List<string>();
        if (!j.KeepResolution && j.Width > 0 && j.Height > 0)
            filters.Add($"scale={j.Width}:{j.Height}:flags=lanczos");
        if (!string.IsNullOrWhiteSpace(j.Subtitle))
            filters.Add(SubtitlesFilter(j.Subtitle!));
        if (filters.Count > 0)
        {
            head.Add("-vf");
            head.Add(string.Join(",", filters));
        }

        var enc = Encoders.Resolve(j.Encoder);

        var codec = new List<string> { "-c:v", enc.Codec };
        if (!string.IsNullOrEmpty(enc.PixelFormat)) codec.AddRange(new[] { "-pix_fmt", enc.PixelFormat });
        switch (j.Mode)
        {
            case "custom":
                codec.AddRange(Runner.SplitArgs(j.CustomParams));
                break;
            case "2pass":
                if (enc.Codec is "libx264" or "libx265")
                    codec.AddRange(new[] { "-preset", j.Preset, "-b:v", j.Bitrate + "k" });
                else
                    codec.AddRange(RateArgs(enc, j));
                break;
            default:
                codec.AddRange(RateArgs(enc, j));
                break;
        }
        if (j.Threads > 0) codec.AddRange(new[] { "-threads", j.Threads.ToString() });
        if (enc.Codec == "libx265" && j.Output.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            codec.AddRange(new[] { "-tag:v", "hvc1" });

        var audio = new List<string>();
        switch (j.AudioMode)
        {
            case 1: audio.AddRange(new[] { "-c:a", "aac", "-b:a", j.AudioBitrate + "k" }); break;
            case 2: audio.Add("-an"); break;
            default: audio.AddRange(new[] { "-c:a", "copy" }); break;
        }

        var tail = new List<string>();
        if (j.Output.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
            j.Output.EndsWith(".mov", StringComparison.OrdinalIgnoreCase))
            tail.AddRange(new[] { "-movflags", "+faststart" });

        if (j.Mode == "2pass")
        {
            var log = j.PassLogFile ?? Path.Combine(Path.GetTempPath(), "maruko_pass", "pass");
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            var pass1 = new List<string>(head);
            pass1.AddRange(codec);
            pass1.AddRange(new[] { "-pass", "1", "-passlogfile", log, "-an", "-f", "null", "NUL" });
            var pass2 = new List<string>(head);
            pass2.AddRange(codec);
            pass2.AddRange(new[] { "-pass", "2", "-passlogfile", log });
            pass2.AddRange(audio);
            pass2.AddRange(tail);
            pass2.Add(j.Output);
            stages.Add(pass1);
            stages.Add(pass2);
        }
        else
        {
            var one = new List<string>(head);
            one.AddRange(codec);
            one.AddRange(audio);
            one.AddRange(tail);
            one.Add(j.Output);
            stages.Add(one);
        }
        return stages;
    }

    public const string X264Params = Encoders.X264Params;

    /// <summary>Rate-control arguments for the selected encoder (CRF where supported, CQ for NVENC).</summary>
    private static List<string> RateArgs(VideoEncoderInfo enc, VideoJob j)
    {
        var list = new List<string>();
        var crf = j.Crf.ToString("0.###", CultureInfo.InvariantCulture);
        switch (enc.Codec)
        {
            case "libx264":
            case "libx265":
                list.AddRange(new[] { "-preset", j.Preset, "-crf", crf });
                if (!string.IsNullOrEmpty(enc.ParamsOption) && !string.IsNullOrEmpty(enc.Params))
                    list.AddRange(new[] { enc.ParamsOption!, enc.Params });
                break;
            case "libsvtav1":
                list.AddRange(new[] { "-preset", "6", "-crf", crf });
                break;
            case "libaom-av1":
                list.AddRange(new[] { "-crf", crf, "-b:v", "0", "-cpu-used", "4" });
                break;
            case "libvpx-vp9":
                list.AddRange(new[] { "-crf", crf, "-b:v", "0", "-row-mt", "1" });
                break;
            case "h264_nvenc":
            case "hevc_nvenc":
            case "av1_nvenc":
                list.AddRange(new[] { "-preset", "p5", "-rc", "vbr", "-cq", crf, "-b:v", "0" });
                break;
            default:
                list.AddRange(new[] { "-preset", j.Preset, "-crf", crf });
                break;
        }
        return list;
    }

    public static List<string> AudioCodec(string encoder, int kbps, string custom)
    {
        var a = new List<string>();
        switch (encoder)
        {
            case "AAC": a.AddRange(new[] { "-c:a", "aac", "-b:a", kbps + "k" }); break;
            case "MP3": a.AddRange(new[] { "-c:a", "libmp3lame", "-b:a", kbps + "k" }); break;
            case "FLAC": a.AddRange(new[] { "-c:a", "flac" }); break;
            case "ALAC": a.AddRange(new[] { "-c:a", "alac" }); break;
            case "WAV": a.AddRange(new[] { "-c:a", "pcm_s16le" }); break;
            default: a.AddRange(Runner.SplitArgs(custom)); break;
        }
        return a;
    }

    public static List<string> AudioEncode(string input, string output, string encoder, int kbps, string custom)
    {
        var a = new List<string> { "-y", "-hide_banner", "-nostdin", "-i", input, "-vn" };
        a.AddRange(AudioCodec(encoder, kbps, custom));
        a.Add(output);
        return a;
    }

    public static List<string> Mux(string video, string? audio, string? sub, string output, string fps, string par)
    {
        var a = new List<string> { "-y", "-hide_banner", "-nostdin", "-i", video };
        if (!string.IsNullOrEmpty(audio)) { a.Add("-i"); a.Add(audio); }
        if (!string.IsNullOrEmpty(sub)) { a.Add("-i"); a.Add(sub); }
        a.AddRange(new[] { "-map", "0:v:0" });
        if (!string.IsNullOrEmpty(audio)) a.AddRange(new[] { "-map", "1:a:0" });
        if (!string.IsNullOrEmpty(sub)) a.AddRange(new[] { "-map", "2:s:0" });
        a.AddRange(new[] { "-c", "copy" });
        if (!string.IsNullOrWhiteSpace(fps) && fps != "auto") a.AddRange(new[] { "-r", fps });
        if (!string.IsNullOrWhiteSpace(par) && par != "1:1") a.AddRange(new[] { "-aspect", par });
        a.Add(output);
        return a;
    }

    /// <summary>Remuxes an external subtitle file into the video (HandBrake cannot import sidecar subtitles).</summary>
    public static List<string> SubtitleRemux(string input, string subtitle, string output)
    {
        return new List<string>
        {
            "-y", "-hide_banner", "-nostdin",
            "-i", input,
            "-i", subtitle,
            "-map", "0:v:0", "-map", "0:a?", "-map", "1:0",
            "-c", "copy", "-c:s", "srt",
            "-metadata:s:s:0", "language=chi",
            "-f", "matroska", output
        };
    }

    /// <summary>Joins several media files with the concat demuxer (same codec/params).</summary>
    public static List<string> Concat(string listFile, string output)
    {
        return new List<string>
        {
            "-y", "-hide_banner", "-nostdin", "-f", "concat", "-safe", "0", "-i", listFile, "-c", "copy", output
        };
    }

    public static string WriteConcatList(IEnumerable<string> files, string listPath)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var f in files)
            sb.AppendLine("file '" + f.Replace("'", "'\\''") + "'");
        File.WriteAllText(listPath, sb.ToString(), new System.Text.UTF8Encoding(false));
        return listPath;
    }

    public static List<string> Extract(string input, char kind, int index, string output)
    {
        var a = new List<string> { "-y", "-hide_banner", "-nostdin", "-i", input };
        switch (kind)
        {
            case 'a': a.AddRange(new[] { "-vn", "-sn", "-map", $"0:a:{index}", "-c:a", "copy" }); break;
            case 'v': a.AddRange(new[] { "-an", "-sn", "-map", $"0:v:{index}", "-c:v", "copy" }); break;
            default: a.AddRange(new[] { "-map", $"0:{index}", "-c", "copy" }); break;
        }
        a.Add(output);
        return a;
    }

    public static List<string> OnePic(string image, string audio, string output, int fps, double crf, int kbps, bool copyAudio)
    {
        var a = new List<string>
        {
            "-y", "-hide_banner", "-nostdin",
            "-loop", "1", "-framerate", fps.ToString(), "-i", image,
            "-i", audio,
            "-map", "0:v:0", "-map", "1:a:0",
            "-c:v", "libx264", "-preset", "medium", "-crf", crf.ToString("0.###", CultureInfo.InvariantCulture),
            "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2", "-pix_fmt", "yuv420p", "-tune", "stillimage",
            "-shortest", "-movflags", "+faststart",
        };
        if (copyAudio) a.AddRange(new[] { "-c:a", "copy" });
        else a.AddRange(new[] { "-c:a", "aac", "-b:a", kbps + "k" });
        a.Add(output);
        return a;
    }

    public static List<string> Clip(string input, string output, string start, string end, bool reencode, double crf, int kbps)
    {
        var a = new List<string> { "-y", "-hide_banner", "-nostdin", "-ss", start };
        var duration = TimeSpan.Parse(end) - TimeSpan.Parse(start);
        if (duration > TimeSpan.Zero) a.AddRange(new[] { "-t", duration.ToString(@"hh\:mm\:ss\.ff") });
        a.AddRange(new[] { "-i", input });
        if (reencode)
        {
            a.AddRange(new[] { "-c:v", "libx264", "-preset", "medium", "-crf", crf.ToString("0.###", CultureInfo.InvariantCulture) });
            a.AddRange(new[] { "-c:a", "aac", "-b:a", kbps + "k" });
        }
        else a.AddRange(new[] { "-c", "copy" });
        a.AddRange(new[] { "-movflags", "+faststart" });
        a.Add(output);
        return a;
    }

    public static List<string> Rotate(string input, string output, string mode, double crf, int threads)
    {
        string filter = mode switch
        {
            "逆时针90度" => "transpose=2",
            "180度" => "transpose=1,transpose=1",
            "水平翻转" => "hflip",
            "垂直翻转" => "vflip",
            _ => "transpose=1",
        };
        var a = new List<string> { "-y", "-hide_banner", "-nostdin", "-i", input, "-vf", filter };
        a.AddRange(new[] { "-c:v", "libx264", "-preset", "medium", "-crf", crf.ToString("0.###", CultureInfo.InvariantCulture) });
        a.AddRange(new[] { "-c:a", "copy" });
        if (threads > 0) a.AddRange(new[] { "-threads", threads.ToString() });
        a.Add(output);
        return a;
    }

    public static List<string> Convert(string input, string output, string format, bool aacAudio, int kbps, int threads)
    {
        var a = new List<string> { "-y", "-hide_banner", "-nostdin", "-i", input, "-c:v", "copy" };
        a.AddRange(aacAudio ? new[] { "-c:a", "aac", "-b:a", kbps + "k" } : new[] { "-c:a", "copy" });
        var muxer = format switch
        {
            "mkv" => "matroska",
            "ts" => "mpegts",
            "" => null,
            _ => format,
        };
        if (muxer != null) a.AddRange(new[] { "-f", muxer });
        a.Add(output);
        return a;
    }

    /// <summary>Changes the extension, keeping the rest of the path.</summary>
    public static string ChangeExt(string path, string ext)
    {
        if (!ext.StartsWith('.')) ext = "." + ext;
        var dir = Path.GetDirectoryName(path);
        var name = Path.GetFileNameWithoutExtension(path) + ext;
        return string.IsNullOrEmpty(dir) ? name : Path.Combine(dir, name);
    }

    public static string UniquePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? ".";
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 1; i < 1000; i++)
        {
            var candidate = Path.Combine(dir, $"{name}_{i}{ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return path;
    }

    public static string OutputIn(string input, string suffix, string ext, string outputDir)
    {
        var dir = !string.IsNullOrWhiteSpace(outputDir) && Directory.Exists(outputDir)
            ? outputDir
            : Path.GetDirectoryName(input) ?? ".";
        var name = Path.GetFileNameWithoutExtension(input) + suffix;
        if (!ext.StartsWith('.')) ext = "." + ext;
        return UniquePath(Path.Combine(dir, name + ext));
    }
}
