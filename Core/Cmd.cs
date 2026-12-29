using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace MarukoToolbox.Core;

public sealed record MuxTrackInput(
    string FilePath,
    string Kind, // "video" | "audio" | "subtitle" | "attachment"
    int StreamIndex = 0,
    string? Language = null,
    string? Title = null,
    bool IsDefault = false,
    double DelaySeconds = 0,
    int? ContainerTrackId = null);

public sealed record CompatibilityCheck(bool Ok, string? Warning = null, string? SuggestedContainer = null, string? SuggestedAudioMode = null);

/// <summary>Unified, pure-testable FFmpeg / MKVToolNix command builder for all toolbox workflows.</summary>
public static class Cmd
{
    private const string Inv = "0.###";

    public static readonly string[] Speeds =
    {
        "ultrafast", "superfast", "veryfast", "faster", "fast",
        "medium", "slow", "slower", "veryslow", "placebo"
    };

    public static readonly string[] Containers = { "mp4", "mkv", "webm", "mov" };
    public static readonly string[] RemuxContainers = { "mp4", "mkv", "mov", "webm", "ts", "flv" };

    public static readonly string[] AudioEncoders = { "AAC", "Opus", "MP3", "FLAC", "ALAC", "WAV", "自定义" };

    public static readonly string[] VideoAudioModes =
    {
        "复制音频流",
        "压制音频 (AAC)",
        "压制音频 (Opus)",
        "无损音频 (FLAC)",
        "无音频流",
    };

    public static readonly string[] SubtitleModes = { "不内嵌", "软字幕（可选轨）", "烧录进画面" };

    public static readonly string[] CommonFps =
    {
        "23.976", "24", "25", "29.97", "30", "48", "50", "59.94", "60", "72", "90", "120", "144", "240"
    };

    /// <summary>
    /// Escapes a subtitle path for FFmpeg's libass/subtitles filter.
    /// Applies level-2 (subtitles option parser) escaping first, then level-1 (filtergraph single-quoted token)
    /// escaping so paths with apostrophes, colons, brackets, commas, or semicolons cannot break or inject filters.
    /// </summary>
    public static string SubtitlesFilter(string path, int? streamIndex = null)
    {
        var p = path.Replace("\r", "")
                    .Replace("\n", "")
                    .Replace("\\", "/")
                    .Replace(":", "\\:")
                    .Replace("'", "\\'");
        // Inside FFmpeg filtergraph single quotes, literal '\'' closes/escapes/reopens the quote.
        p = p.Replace("'", "'\\''");
        return streamIndex is >= 0
            ? $"subtitles=filename='{p}':si={streamIndex.Value}"
            : $"subtitles=filename='{p}'";
    }

    /// <summary>Normalizes FPS strings ("23.976", "24000/1001", "60") into exact FFmpeg rational/numeric expressions.</summary>
    public static string? NormalizeFpsExpr(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        if (t is "保持原帧率" or "auto" or "Keep source") return null;

        var slash = t.IndexOf('/');
        if (slash > 0 &&
            int.TryParse(t[..slash], NumberStyles.Integer, CultureInfo.InvariantCulture, out var a) &&
            int.TryParse(t[(slash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) &&
            a > 0 && b > 0)
            return $"{a}/{b}";

        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v <= 0)
            return null;

        if (Math.Abs(v - 23.976) < 0.01) return "24000/1001";
        if (Math.Abs(v - 29.97) < 0.01) return "30000/1001";
        if (Math.Abs(v - 59.94) < 0.01) return "60000/1001";
        return v.ToString(Inv, CultureInfo.InvariantCulture);
    }

    /// <summary>Calculates target video bitrate (kbps) to fit inside <paramref name="targetMb"/> with container overhead margin.</summary>
    public static int ComputeBitrateForTargetSize(double targetMb, double durationSeconds, int audioKbps, bool noAudio)
    {
        if (targetMb <= 0 || durationSeconds <= 0.1) return 1500;
        // Reserve ~3% container/muxing overhead so output stays under the cap.
        double totalKbits = targetMb * 8192.0 * 0.97;
        double totalKbps = totalKbits / durationSeconds;
        double audio = noAudio ? 0 : Math.Max(0, audioKbps);
        int videoKbps = (int)Math.Floor(totalKbps - audio);
        return Math.Clamp(videoKbps, 100, 150_000);
    }

    private static readonly HashSet<string> KnownContainers = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp4", "m4v", "mkv", "webm", "mov", "ts", "flv", "avi",
    };

    /// <summary>Normalizes a file extension or container token into a canonical muxer container key, or null if unknown.</summary>
    public static string? TryNormalizeKnownContainer(string? extOrContainer)
    {
        if (string.IsNullOrWhiteSpace(extOrContainer)) return null;
        var s = extOrContainer.Trim().TrimStart('.').ToLowerInvariant();
        if (!KnownContainers.Contains(s)) return null;
        return s == "m4v" ? "mp4" : s;
    }

    /// <summary>Checks whether an output file extension matches the selected format/container (or audio encoder).</summary>
    public static bool IsExtensionMatchingFormat(string selectedFormat, string? outputFilePath, bool isAudioEncoder = false)
    {
        if (string.IsNullOrWhiteSpace(selectedFormat) || string.IsNullOrWhiteSpace(outputFilePath)) return true;
        var rawExt = Path.GetExtension(outputFilePath);
        if (string.IsNullOrWhiteSpace(rawExt)) return true;
        var ext = rawExt.TrimStart('.').ToLowerInvariant();
        var fmt = selectedFormat.Trim();

        if (isAudioEncoder)
        {
            var upper = fmt.ToUpperInvariant();
            if (upper == "自定义") return true;
            return upper switch
            {
                "AAC" => ext is "m4a" or "aac" or "mp4",
                "ALAC" => ext is "m4a" or "mov" or "caf",
                "OPUS" => ext is "opus" or "ogg" or "webm" or "mka",
                "MP3" => ext == "mp3",
                "FLAC" => ext is "flac" or "ogg" or "mka",
                "WAV" => ext == "wav",
                _ => true,
            };
        }

        var normFmt = fmt.TrimStart('.').ToLowerInvariant();
        if (normFmt == "mp4" && ext is "mp4" or "m4v") return true;
        return string.Equals(normFmt, ext, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Maps a file extension (e.g. ".mkv" or "mp3") to a supported option in <paramref name="supportedOptions"/>, or null.</summary>
    public static string? MatchFormatOptionForExtension(string? fileExt, IEnumerable<string> supportedOptions, bool isAudioEncoder = false)
    {
        if (string.IsNullOrWhiteSpace(fileExt)) return null;
        var ext = fileExt.Trim().TrimStart('.').ToLowerInvariant();
        if (ext.Length == 0) return null;

        if (isAudioEncoder)
        {
            string? target = ext switch
            {
                "m4a" or "aac" => "AAC",
                "opus" or "ogg" => "Opus",
                "mp3" => "MP3",
                "flac" => "FLAC",
                "wav" => "WAV",
                _ => null,
            };
            return target == null ? null : supportedOptions.FirstOrDefault(o => string.Equals(o, target, StringComparison.OrdinalIgnoreCase));
        }

        var canonical = ext == "m4v" ? "mp4" : ext;
        return supportedOptions.FirstOrDefault(o => string.Equals(o.Trim().TrimStart('.'), canonical, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsBitmapSubtitleCodec(string? codec)
    {
        if (string.IsNullOrWhiteSpace(codec)) return false;
        return codec.Trim().ToLowerInvariant() is
            "hdmv_pgs_subtitle" or "pgssub" or
            "dvd_subtitle" or "dvdsub" or
            "dvb_subtitle" or "dvbsub" or
            "xsub";
    }

    public static bool IsRawVideoExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        return Path.GetExtension(path).ToLowerInvariant() is
            ".h264" or ".264" or ".avc" or
            ".hevc" or ".265" or ".h265" or
            ".ivf" or ".av1" or ".vp9" or
            ".m2v" or ".m4v";
    }

    /// <summary>Validates encoder/container/audio/subtitle compatibility and suggests clean fixes.</summary>
    public static CompatibilityCheck ValidateCompatibility(
        string encoderKey,
        string container,
        string audioMode,
        string subtitleMode,
        string? externalSubtitlePath = null,
        string engine = "ffmpeg",
        string? internalSubtitleCodec = null)
    {
        var enc = Encoders.Resolve(encoderKey);
        var c = (container ?? "mp4").Trim().ToLowerInvariant();

        if (c == "webm")
        {
            if (!enc.IsVp9 && !enc.IsAv1)
                return new CompatibilityCheck(false,
                    L.T("WebM 容器仅支持 VP9 或 AV1 视频编码，已建议切换为 MKV 容器。"),
                    SuggestedContainer: "mkv");

            if (audioMode.Contains("AAC", StringComparison.OrdinalIgnoreCase) ||
                audioMode.Contains("FLAC", StringComparison.OrdinalIgnoreCase))
                return new CompatibilityCheck(false,
                    L.T("WebM 容器不支持 AAC/FLAC 音频，建议改为 Opus 音频或切换 MKV 容器。"),
                    SuggestedAudioMode: "压制音频 (Opus)");
        }

        if (Encoders.GetCompatibility(enc.Id, c, engine) == EncoderCompatibility.Unsupported)
        {
            var suggested = Encoders.PreferredContainerFor(enc.Id, engine);
            var tip = Encoders.CompatibilityTip(enc.Id, c, forContainerOption: true, engine: engine)
                      ?? L.T("当前容器与编码器不兼容，已建议切换为受支持的容器。");
            return new CompatibilityCheck(false, tip, SuggestedContainer: suggested);
        }

        if (subtitleMode == "soft")
        {
            if (c is "ts" or "flv" or "avi")
                return new CompatibilityCheck(false,
                    L.T("当前容器不支持软字幕封装，请改用 MKV 容器或切换为烧录字幕。"),
                    SuggestedContainer: "mkv");

            if (string.IsNullOrWhiteSpace(externalSubtitlePath) &&
                c is "mp4" or "mov" or "webm" &&
                IsBitmapSubtitleCodec(internalSubtitleCodec))
                return new CompatibilityCheck(false,
                    L.T("位图字幕（PGS/DVD）无法转为文本软字幕封装到当前容器，请改用 MKV 容器或烧录进画面。"),
                    SuggestedContainer: "mkv");
        }

        if (subtitleMode == "soft" && c == "mp4")
        {
            var isAss = !string.IsNullOrWhiteSpace(externalSubtitlePath) &&
                        (externalSubtitlePath.EndsWith(".ass", StringComparison.OrdinalIgnoreCase) ||
                         externalSubtitlePath.EndsWith(".ssa", StringComparison.OrdinalIgnoreCase));
            if (isAss)
                return new CompatibilityCheck(true,
                    L.T("MP4 软字幕会转为 mov_text 并丢失 ASS 特效；如需保留 ASS 样式，请选用 MKV 容器。"),
                    SuggestedContainer: "mkv");
        }

        return new CompatibilityCheck(true);
    }

    public sealed class VideoJob
    {
        public string Input { get; set; } = "";
        public string Output { get; set; } = "";
        public string Container { get; set; } = "mp4";
        public string Encoder { get; set; } = "x264";
        /// <summary>quality | bitrate | twopass | targetsize</summary>
        public string RateMode { get; set; } = "quality";
        public double Quality { get; set; } = 23;
        public int Bitrate { get; set; } = 2500;
        public double TargetSizeMb { get; set; } = 25;
        public double SourceDuration { get; set; }
        public double SourceFps { get; set; }
        public string Speed { get; set; } = "medium";
        public string HardwareDecode { get; set; } = "auto";
        public string ExtraVideoParams { get; set; } = "";
        public string CustomFfmpegArgs { get; set; } = "";

        public bool KeepResolution { get; set; } = true;
        public int Width { get; set; }
        public int Height { get; set; }
        public string? TargetFps { get; set; }
        public string? Crop { get; set; }
        public bool HdrToSdr { get; set; }
        public bool Deinterlace { get; set; }
        public string? ExtraFilter { get; set; }

        /// <summary>copy | aac | opus | flac | none</summary>
        public string AudioMode { get; set; } = "copy";
        public int AudioBitrate { get; set; } = 160;
        /// <summary>Known source audio bitrate (kbps) used for target-size math when AudioMode is "copy".</summary>
        public int SourceAudioBitrateKbps { get; set; }
        /// <summary>-1 = all audio streams, 0..N = specific audio stream index.</summary>
        public int AudioTrackIndex { get; set; } = 0;

        /// <summary>none | soft | burn</summary>
        public string SubtitleMode { get; set; } = "none";
        public string? SubtitleFile { get; set; }
        /// <summary>Internal source subtitle track index (0..N), or -1 for all/none.</summary>
        public int SubtitleTrackIndex { get; set; } = 0;

        // Range: either time-based (EndSeconds > StartSeconds) or frame-based
        public double StartSeconds { get; set; }
        public double EndSeconds { get; set; }
        public int StartFrame { get; set; }
        public int FrameCount { get; set; }

        public int Threads { get; set; }
        public string? PassLogFile { get; set; }

        public static string NormalizeAudioMode(string? labelOrKey)
        {
            if (string.IsNullOrWhiteSpace(labelOrKey)) return "copy";
            var s = labelOrKey.Trim().ToLowerInvariant();
            if (s is "none" or "无音频流" or "no audio") return "none";
            if (s.Contains("opus")) return "opus";
            if (s.Contains("flac")) return "flac";
            if (s.Contains("aac") || s == "1") return "aac";
            if (s == "2") return "none";
            return "copy";
        }
    }

    private static readonly string[] ProgressPipeArgs = { "-progress", "pipe:1", "-nostats" };

    /// <summary>Injects `-progress pipe:1 -nostats` into an FFmpeg argument list for structured progress reading.</summary>
    public static List<string> WithProgressPipe(IReadOnlyList<string> args)
    {
        var list = new List<string>(args.Count + ProgressPipeArgs.Length);
        int insertAt = 0;
        for (int i = 0; i < args.Count; i++)
        {
            list.Add(args[i]);
            if (args[i] == "-nostdin") insertAt = i + 1;
        }
        list.InsertRange(insertAt, ProgressPipeArgs);
        return list;
    }

    public static List<List<string>> VideoStages(VideoJob j)
        => BuildVideoStages(j, firstStageOnly: false);

    /// <summary>
    /// Builds only the command line of the first pass (used for the queue item's preview string).
    /// Avoids building/allocating later passes and never touches the pass-log file on disk.
    /// </summary>
    public static List<string> VideoFirstStage(VideoJob j)
        => BuildVideoStages(j, firstStageOnly: true)[0];

    private static List<List<string>> BuildVideoStages(VideoJob j, bool firstStageOnly)
    {
        var enc = Encoders.Resolve(j.Encoder);
        // Derive actual container from the output file extension when it is a known container format.
        var knownFromOut = TryNormalizeKnownContainer(Path.GetExtension(j.Output));
        var container = knownFromOut
            ?? (!string.IsNullOrWhiteSpace(j.Container) ? (TryNormalizeKnownContainer(j.Container) ?? j.Container.Trim().ToLowerInvariant()) : "mp4");

        var audioMode = VideoJob.NormalizeAudioMode(j.AudioMode);
        bool hasExternalSub = j.SubtitleMode != "none" && !string.IsNullOrWhiteSpace(j.SubtitleFile);
        bool softExternalSub = j.SubtitleMode == "soft" && hasExternalSub;

        // Effective target bitrate when in targetsize mode
        int effectiveBitrate = j.Bitrate > 0 ? j.Bitrate : 2500;
        string effectiveRateMode = (j.RateMode ?? "quality").Trim().ToLowerInvariant();
        if (effectiveRateMode == "targetsize")
        {
            double dur = j.EndSeconds > j.StartSeconds
                ? j.EndSeconds - j.StartSeconds
                : j.FrameCount > 0 && j.SourceFps > 0 ? j.FrameCount / j.SourceFps : j.SourceDuration;
            int audioKbpsForBudget = audioMode switch
            {
                "none" => 0,
                "flac" => 900,
                "copy" => j.SourceAudioBitrateKbps > 0 ? j.SourceAudioBitrateKbps : j.AudioBitrate,
                _ => j.AudioBitrate,
            };
            effectiveBitrate = ComputeBitrateForTargetSize(j.TargetSizeMb, dur, audioKbpsForBudget, audioMode == "none");
            effectiveRateMode = enc.Hardware ? "bitrate" : "twopass";
        }

        // ---- Input section (options before -i) ----
        var inputArgs = new List<string> { "-y", "-hide_banner", "-nostdin" };

        var hwdec = (j.HardwareDecode ?? "auto").Trim().ToLowerInvariant();
        if (hwdec is "d3d11va" or "cuda" or "qsv")
        {
            inputArgs.AddRange(new[] { "-hwaccel", hwdec });
        }
        else if (hwdec == "auto" && enc.Hardware)
        {
            inputArgs.AddRange(new[] { "-hwaccel", "auto" });
        }

        // Seek time: when burning subtitles, combine fast input keyframe seek (-ss <t> -copyts before -i)
        // with accurate output trim (-ss <t> after -i) so subtitle timestamps stay aligned without decoding from 0s.
        double seekSec = 0;
        if (j.StartSeconds > 0)
            seekSec = j.StartSeconds;
        else if (j.StartFrame > 0 && j.SourceFps > 0)
            seekSec = j.StartFrame / j.SourceFps;

        bool accurateSeekForBurnSub = seekSec > 0 && j.SubtitleMode == "burn";
        if (seekSec > 0)
        {
            inputArgs.AddRange(new[] { "-ss", seekSec.ToString(Inv, CultureInfo.InvariantCulture) });
            if (accurateSeekForBurnSub)
                inputArgs.Add("-copyts");
        }

        inputArgs.AddRange(new[] { "-i", j.Input });

        if (softExternalSub)
        {
            // Keep external soft subtitle timestamps aligned with a seeked video input.
            if (seekSec > 0)
                inputArgs.AddRange(new[] { "-ss", seekSec.ToString(Inv, CultureInfo.InvariantCulture) });
            inputArgs.AddRange(new[] { "-i", j.SubtitleFile! });
        }

        // ---- Output duration / frame count (ALWAYS after -i!) ----
        var outputRangeArgs = new List<string>();
        if (accurateSeekForBurnSub)
        {
            outputRangeArgs.AddRange(new[] { "-ss", seekSec.ToString(Inv, CultureInfo.InvariantCulture) });
            outputRangeArgs.AddRange(new[] { "-avoid_negative_ts", "make_zero" });
        }
        if (j.EndSeconds > j.StartSeconds && j.EndSeconds > 0)
        {
            var dur = j.EndSeconds - Math.Max(0, j.StartSeconds);
            outputRangeArgs.AddRange(new[] { "-t", dur.ToString(Inv, CultureInfo.InvariantCulture) });
        }
        else if (j.FrameCount > 0)
        {
            outputRangeArgs.AddRange(new[] { "-frames:v", j.FrameCount.ToString(CultureInfo.InvariantCulture) });
        }

        // ---- Stream mapping ----
        // Use uppercase V (0:V:0) so attached cover art (mjpeg/png attached_pic) is never selected as the video stream.
        var mapArgs = new List<string> { "-map", "0:V:0" };
        if (audioMode != "none")
        {
            mapArgs.Add("-map");
            mapArgs.Add(j.AudioTrackIndex < 0 ? "0:a?" : $"0:a:{j.AudioTrackIndex}?");
        }

        var subArgs = new List<string>();
        if (j.SubtitleMode == "soft" && container is not ("ts" or "flv" or "avi"))
        {
            if (softExternalSub)
            {
                mapArgs.AddRange(new[] { "-map", "1:0" });
            }
            else if (j.SubtitleTrackIndex < 0)
            {
                mapArgs.AddRange(new[] { "-map", "0:s?" });
            }
            else
            {
                mapArgs.AddRange(new[] { "-map", $"0:s:{j.SubtitleTrackIndex}?" });
            }

            subArgs.Add("-c:s");
            subArgs.Add(container switch
            {
                "mp4" or "mov" => "mov_text",
                "webm" => "webvtt",
                _ => "copy",
            });
        }
        else
        {
            subArgs.Add("-sn");
        }

        // ---- Video filtergraph (-vf) ----
        var filters = new List<string>();
        if (j.Deinterlace)
            filters.Add("bwdif=mode=send_frame:parity=auto:deint=all");
        if (!string.IsNullOrWhiteSpace(j.Crop))
            filters.Add("crop=" + j.Crop.Trim());
        if (j.HdrToSdr)
            filters.Add("zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv");
        if (!j.KeepResolution && j.Width > 0 && j.Height > 0)
        {
            int w = Math.Max(2, (j.Width / 2) * 2);
            int h = Math.Max(2, (j.Height / 2) * 2);
            filters.Add($"scale={w}:{h}:flags=lanczos");
        }
        var fpsExpr = NormalizeFpsExpr(j.TargetFps);
        if (!string.IsNullOrEmpty(fpsExpr))
            filters.Add("fps=" + fpsExpr);
        if (!string.IsNullOrWhiteSpace(j.ExtraFilter))
            filters.Add(j.ExtraFilter.Trim());
        if (j.SubtitleMode == "burn")
        {
            if (hasExternalSub)
                filters.Add(SubtitlesFilter(j.SubtitleFile!));
            else if (j.SubtitleTrackIndex >= 0)
                filters.Add(SubtitlesFilter(j.Input, j.SubtitleTrackIndex));
        }

        var vfArgs = new List<string>();
        if (filters.Count > 0)
            vfArgs.AddRange(new[] { "-vf", string.Join(",", filters) });

        // ---- Video codec & rate control ----
        var codecArgs = new List<string> { "-c:v", enc.Codec };
        if (!string.IsNullOrEmpty(enc.PixelFormat))
            codecArgs.AddRange(new[] { "-pix_fmt", enc.PixelFormat });

        bool supportsFileTwoPass = enc.Codec is "libx264" or "libx265" or "libvpx-vp9";
        bool runFileTwoPass = effectiveRateMode == "twopass" && supportsFileTwoPass;

        codecArgs.AddRange(BuildRateControlArgs(enc, j.Speed, effectiveRateMode, j.Quality, effectiveBitrate));

        if (!string.IsNullOrWhiteSpace(j.ExtraVideoParams))
        {
            if (enc.Codec == "libx264")
                codecArgs.AddRange(new[] { "-x264-params", j.ExtraVideoParams.Trim() });
            else if (enc.Codec == "libx265" && !runFileTwoPass)
                codecArgs.AddRange(new[] { "-x265-params", j.ExtraVideoParams.Trim() });
            else if (enc.Codec == "libsvtav1")
                codecArgs.AddRange(new[] { "-svtav1-params", j.ExtraVideoParams.Trim() });
        }

        if (j.Threads > 0)
            codecArgs.AddRange(new[] { "-threads", j.Threads.ToString(CultureInfo.InvariantCulture) });

        if (j.HdrToSdr)
            codecArgs.AddRange(new[] { "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709" });

        if ((enc.Codec == "libx265" || enc.Codec is "hevc_nvenc" or "hevc_qsv" or "hevc_amf") &&
            container is "mp4" or "mov")
            codecArgs.AddRange(new[] { "-tag:v", "hvc1" });

        if (!string.IsNullOrWhiteSpace(j.CustomFfmpegArgs))
            codecArgs.AddRange(Runner.SplitArgs(j.CustomFfmpegArgs));

        // ---- Audio codec ----
        var audioArgs = new List<string>();
        int ab = j.AudioBitrate > 0 ? j.AudioBitrate : 160;
        switch (audioMode)
        {
            case "aac": audioArgs.AddRange(new[] { "-c:a", "aac", "-b:a", ab + "k" }); break;
            case "opus": audioArgs.AddRange(new[] { "-c:a", "libopus", "-b:a", ab + "k" }); break;
            case "flac": audioArgs.AddRange(new[] { "-c:a", "flac" }); break;
            case "none": audioArgs.Add("-an"); break;
            default: audioArgs.AddRange(new[] { "-c:a", "copy" }); break;
        }

        // ---- Container flags ----
        var tailArgs = new List<string>();
        if (container is "mp4" or "mov")
            tailArgs.AddRange(new[] { "-movflags", "+faststart" });

        var stages = new List<List<string>>();
        if (runFileTwoPass)
        {
            // A first-stage-only build is a preview: use a placeholder path instead of allocating a real pass log.
            var log = j.PassLogFile ?? (firstStageOnly
                ? Path.Combine(AppPaths.SessionTempDir, "passlog.log")
                : AppPaths.NewTempFile("passlog", ".log"));
            var logDir = Path.GetDirectoryName(log);
            if (!firstStageOnly && !string.IsNullOrEmpty(logDir))
            {
                try { Directory.CreateDirectory(logDir); } catch { }
            }

            string BuildX265TwoPassParams(int pass)
            {
                // libx265 ignores FFmpeg's -passlogfile and reads pass/stats strictly via -x265-params.
                var escapedStats = log.Replace("\\", "/").Replace(":", "\\:").Replace("'", "\\'").Replace("=", "\\=");
                var passPart = $"pass={pass}:stats={escapedStats}";
                return string.IsNullOrWhiteSpace(j.ExtraVideoParams)
                    ? passPart
                    : j.ExtraVideoParams.Trim().TrimEnd(':') + ":" + passPart;
            }

            var p1 = new List<string>();
            p1.AddRange(inputArgs);
            p1.AddRange(outputRangeArgs);
            p1.AddRange(new[] { "-map", "0:V:0" });
            p1.AddRange(vfArgs);
            p1.AddRange(codecArgs);
            if (enc.Codec == "libx265")
                p1.AddRange(new[] { "-x265-params", BuildX265TwoPassParams(1), "-an", "-sn", "-f", "null", "NUL" });
            else
                p1.AddRange(new[] { "-pass", "1", "-passlogfile", log, "-an", "-sn", "-f", "null", "NUL" });
            stages.Add(p1);
            if (firstStageOnly) return stages;

            var p2 = new List<string>();
            p2.AddRange(inputArgs);
            p2.AddRange(outputRangeArgs);
            p2.AddRange(mapArgs);
            p2.AddRange(vfArgs);
            p2.AddRange(codecArgs);
            if (enc.Codec == "libx265")
                p2.AddRange(new[] { "-x265-params", BuildX265TwoPassParams(2) });
            else
                p2.AddRange(new[] { "-pass", "2", "-passlogfile", log });
            p2.AddRange(audioArgs);
            p2.AddRange(subArgs);
            p2.AddRange(tailArgs);
            p2.Add(j.Output);

            stages.Add(p2);
        }
        else
        {
            var single = new List<string>();
            single.AddRange(inputArgs);
            single.AddRange(outputRangeArgs);
            single.AddRange(mapArgs);
            single.AddRange(vfArgs);
            single.AddRange(codecArgs);
            single.AddRange(audioArgs);
            single.AddRange(subArgs);
            single.AddRange(tailArgs);
            single.Add(j.Output);
            stages.Add(single);
        }

        return stages;
    }

    internal static List<string> BuildRateControlArgs(
        VideoEncoderInfo enc,
        string speed,
        string rateMode,
        double quality,
        int bitrateKbps)
    {
        var list = new List<string>();
        var mappedSpeed = Encoders.MapSpeed(enc, speed);
        var q51 = Math.Clamp(quality, 0, 51).ToString(Inv, CultureInfo.InvariantCulture);
        var q51Int = Math.Clamp((int)Math.Round(quality), 0, 51).ToString(CultureInfo.InvariantCulture);
        var q63Int = Math.Clamp((int)Math.Round(quality), 0, 63).ToString(CultureInfo.InvariantCulture);
        var br = Math.Max(100, bitrateKbps);
        bool useBitrate = rateMode is "bitrate" or "twopass";

        switch (enc.Codec)
        {
            case "libx264":
            case "libx265":
                list.AddRange(new[] { "-preset", mappedSpeed });
                if (useBitrate) list.AddRange(new[] { "-b:v", br + "k" });
                else list.AddRange(new[] { "-crf", q51 });
                break;

            case "libsvtav1":
                list.AddRange(new[] { "-preset", mappedSpeed });
                if (useBitrate) list.AddRange(new[] { "-b:v", br + "k" });
                else list.AddRange(new[] { "-crf", q63Int });
                break;

            case "libvpx-vp9":
                list.AddRange(new[] { "-deadline", "good", "-cpu-used", mappedSpeed, "-row-mt", "1" });
                if (useBitrate) list.AddRange(new[] { "-b:v", br + "k" });
                else list.AddRange(new[] { "-crf", q63Int, "-b:v", "0" });
                break;

            case "h264_nvenc":
            case "hevc_nvenc":
            case "av1_nvenc":
                list.AddRange(new[] { "-preset", mappedSpeed, "-tune", "hq", "-rc", "vbr" });
                if (rateMode == "twopass")
                    list.AddRange(new[] { "-multipass", "fullres" });
                if (useBitrate)
                    list.AddRange(new[] { "-b:v", br + "k", "-maxrate", (int)(br * 1.5) + "k", "-bufsize", (br * 2) + "k" });
                else
                    list.AddRange(new[] { "-cq", q51, "-b:v", "0" });
                break;

            case "h264_qsv":
            case "hevc_qsv":
            case "av1_qsv":
                list.AddRange(new[] { "-preset", mappedSpeed });
                if (useBitrate) list.AddRange(new[] { "-b:v", br + "k", "-maxrate", (int)(br * 1.5) + "k" });
                else list.AddRange(new[] { "-global_quality", q51Int });
                break;

            case "h264_amf":
                list.AddRange(new[] { "-quality", mappedSpeed });
                if (useBitrate)
                    list.AddRange(new[] { "-rc", "vbr_peak", "-b:v", br + "k", "-maxrate", (int)(br * 1.5) + "k" });
                else
                    list.AddRange(new[] { "-rc", "cqp", "-qp_i", q51Int, "-qp_p", q51Int, "-qp_b", q51Int });
                break;

            case "hevc_amf":
                // hevc_amf only exposes -qp_i and -qp_p (passing -qp_b fails immediately).
                list.AddRange(new[] { "-quality", mappedSpeed });
                if (useBitrate)
                    list.AddRange(new[] { "-rc", "vbr_peak", "-b:v", br + "k", "-maxrate", (int)(br * 1.5) + "k" });
                else
                    list.AddRange(new[] { "-rc", "cqp", "-qp_i", q51Int, "-qp_p", q51Int });
                break;

            case "av1_amf":
                // av1_amf omits -qp_b and uses AV1 Q-index range 1..255.
                list.AddRange(new[] { "-quality", mappedSpeed });
                if (useBitrate)
                    list.AddRange(new[] { "-rc", "vbr_peak", "-b:v", br + "k", "-maxrate", (int)(br * 1.5) + "k" });
                else
                {
                    var qAv1 = Math.Clamp((int)Math.Round(quality), 1, 255).ToString(CultureInfo.InvariantCulture);
                    list.AddRange(new[] { "-rc", "cqp", "-qp_i", qAv1, "-qp_p", qAv1 });
                }
                break;

            default:
                list.AddRange(new[] { "-preset", mappedSpeed });
                if (useBitrate) list.AddRange(new[] { "-b:v", br + "k" });
                else list.AddRange(new[] { "-crf", q51 });
                break;
        }
        return list;
    }

    // =========================================================================
    // Audio commands
    // =========================================================================

    public const string AudioMergeSuffix = "_合并音频";

    public static string AudioExtensionFor(string encoder) => (encoder ?? "AAC").Trim().ToUpperInvariant() switch
    {
        "MP3" => ".mp3",
        "OPUS" => ".opus",
        "FLAC" => ".flac",
        "ALAC" => ".m4a",
        "WAV" => ".wav",
        "AAC" => ".m4a",
        _ => ".m4a",
    };

    /// <summary>Determines the default output extension for merged audio: source extension when uniform, otherwise encoder extension.</summary>
    public static string DefaultAudioMergeExtension(IReadOnlyList<string> files, string encoder)
    {
        var encExt = AudioExtensionFor(encoder);
        if (files == null || files.Count == 0) return encExt;
        var firstExt = Path.GetExtension(files[0]);
        if (string.IsNullOrEmpty(firstExt)) return encExt;
        for (int i = 1; i < files.Count; i++)
        {
            var ext = Path.GetExtension(files[i]);
            if (!string.Equals(firstExt, ext, StringComparison.OrdinalIgnoreCase))
                return encExt;
        }
        return firstExt;
    }

    /// <summary>Builds the default merged audio output path (<first file>_合并音频 + ext).</summary>
    public static string DefaultAudioMergePath(IReadOnlyList<string> files, string encoder, string outputDir)
    {
        if (files == null || files.Count == 0 || string.IsNullOrWhiteSpace(files[0])) return "";
        return OutputIn(files[0], AudioMergeSuffix, DefaultAudioMergeExtension(files, encoder), outputDir);
    }

    /// <summary>Resolves lossless and re-encoded output paths for audio merge based on optional user override.</summary>
    public static (string LosslessPath, string ReencodePath) ResolveAudioMergeOutputs(
        string firstInput,
        string encoder,
        string outputDir,
        string? customOutput)
    {
        var encExt = AudioExtensionFor(encoder);
        var firstExt = Path.GetExtension(firstInput);
        var losslessExt = string.IsNullOrEmpty(firstExt) ? encExt : firstExt;

        if (string.IsNullOrWhiteSpace(customOutput))
            return (OutputIn(firstInput, AudioMergeSuffix, losslessExt, outputDir),
                    OutputIn(firstInput, AudioMergeSuffix, encExt, outputDir));

        var trimmed = customOutput.Trim();
        if (trimmed.EndsWith('\\') || trimmed.EndsWith('/') || Directory.Exists(trimmed))
            return (OutputIn(firstInput, AudioMergeSuffix, losslessExt, trimmed),
                    OutputIn(firstInput, AudioMergeSuffix, encExt, trimmed));

        var dirName = Path.GetDirectoryName(trimmed);
        string resolved;
        if (string.IsNullOrEmpty(dirName))
        {
            var baseDir = !string.IsNullOrWhiteSpace(outputDir) && Directory.Exists(outputDir)
                ? outputDir
                : Path.GetDirectoryName(firstInput) ?? ".";
            resolved = Path.Combine(baseDir, trimmed);
        }
        else
        {
            resolved = trimmed;
        }

        var userExt = Path.GetExtension(resolved);
        string losslessPath = string.IsNullOrEmpty(userExt)
            ? resolved + losslessExt
            : string.Equals(userExt, losslessExt, StringComparison.OrdinalIgnoreCase)
                ? resolved
                : ChangeExt(resolved, losslessExt);

        string reencodePath = string.IsNullOrEmpty(userExt)
            ? resolved + encExt
            : encoder == "自定义" || string.Equals(userExt, encExt, StringComparison.OrdinalIgnoreCase)
                ? resolved
                : ChangeExt(resolved, encExt);

        return (losslessPath, reencodePath);
    }

    /// <summary>
    /// Validates and resolves lossless & re-encoded output paths for audio merge without creating missing directories.
    /// </summary>
    public static OutputPathResolution ResolveAudioMergeOutputPair(
        string firstInput,
        string encoder,
        string? outputDir,
        string? customOutput,
        IEnumerable<string> allInputs,
        out string losslessPath,
        out string reencodePath,
        ISet<string>? reserved = null)
    {
        losslessPath = "";
        reencodePath = "";

        var normFirst = NormalizePath(firstInput);
        if (string.IsNullOrEmpty(normFirst))
            return new OutputPathResolution("", OutputPathError.Empty);

        string fullFirst;
        try { fullFirst = Path.GetFullPath(normFirst); }
        catch { return new OutputPathResolution("", OutputPathError.InvalidPath, normFirst); }

        var avoidSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawInput in allInputs)
        {
            var normInput = NormalizePath(rawInput);
            if (string.IsNullOrEmpty(normInput)) continue;
            try { avoidSet.Add(Path.GetFullPath(normInput)); }
            catch { }
        }

        HashSet<string>? NewWorkingSet()
        {
            if (reserved == null && avoidSet.Count == 0) return null;
            var set = reserved != null
                ? new HashSet<string>(reserved, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in avoidSet) set.Add(a);
            return set;
        }

        var encExt = AudioExtensionFor(encoder);
        var firstExt = Path.GetExtension(fullFirst);
        var losslessExt = string.IsNullOrEmpty(firstExt) ? encExt : firstExt;

        var trimmedOut = NormalizePath(customOutput);
        var trimmedDir = NormalizePath(outputDir);
        bool isExplicitFile = false;

        if (string.IsNullOrEmpty(trimmedOut))
        {
            string? baseDir = null;
            if (!string.IsNullOrEmpty(trimmedDir))
            {
                var dirRes = ValidateOutputDirectory(trimmedDir);
                if (!dirRes.Ok) return dirRes;
                baseDir = dirRes.Path;
            }
            else
            {
                baseDir = Path.GetDirectoryName(fullFirst);
                if (string.IsNullOrEmpty(baseDir) || !Directory.Exists(baseDir))
                    return new OutputPathResolution("", OutputPathError.DirectoryNotFound, baseDir ?? fullFirst);
            }

            losslessPath = OutputIn(fullFirst, AudioMergeSuffix, losslessExt, baseDir, NewWorkingSet());
            reencodePath = OutputIn(fullFirst, AudioMergeSuffix, encExt, baseDir, NewWorkingSet());
        }
        else if (trimmedOut.EndsWith('\\') || trimmedOut.EndsWith('/') || Directory.Exists(trimmedOut))
        {
            var dirRes = ValidateOutputDirectory(trimmedOut);
            if (!dirRes.Ok) return dirRes;
            losslessPath = OutputIn(fullFirst, AudioMergeSuffix, losslessExt, dirRes.Path, NewWorkingSet());
            reencodePath = OutputIn(fullFirst, AudioMergeSuffix, encExt, dirRes.Path, NewWorkingSet());
        }
        else
        {
            isExplicitFile = true;
            if (trimmedOut.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                return new OutputPathResolution("", OutputPathError.InvalidPath, trimmedOut);

            var dirName = Path.GetDirectoryName(trimmedOut);
            string resolved;
            if (string.IsNullOrEmpty(dirName) && !trimmedOut.Contains(':'))
            {
                string? baseDir;
                if (!string.IsNullOrEmpty(trimmedDir))
                {
                    var dirRes = ValidateOutputDirectory(trimmedDir);
                    if (!dirRes.Ok) return dirRes;
                    baseDir = dirRes.Path;
                }
                else
                {
                    baseDir = Path.GetDirectoryName(fullFirst);
                    if (string.IsNullOrEmpty(baseDir) || !Directory.Exists(baseDir))
                        return new OutputPathResolution("", OutputPathError.DirectoryNotFound, baseDir ?? fullFirst);
                }
                resolved = Path.Combine(baseDir, trimmedOut);
            }
            else
            {
                resolved = trimmedOut;
            }

            string fullResolved;
            try { fullResolved = Path.GetFullPath(resolved); }
            catch { return new OutputPathResolution("", OutputPathError.InvalidPath, resolved); }

            var fileName = Path.GetFileName(fullResolved);
            if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return new OutputPathResolution("", OutputPathError.InvalidPath, fullResolved);

            var parentDir = Path.GetDirectoryName(fullResolved);
            if (string.IsNullOrEmpty(parentDir) || !Directory.Exists(parentDir))
                return new OutputPathResolution("", OutputPathError.DirectoryNotFound, parentDir ?? fullResolved);

            var userExt = Path.GetExtension(fullResolved);
            losslessPath = string.IsNullOrEmpty(userExt)
                ? fullResolved + losslessExt
                : string.Equals(userExt, losslessExt, StringComparison.OrdinalIgnoreCase)
                    ? fullResolved
                    : ChangeExt(fullResolved, losslessExt);

            reencodePath = string.IsNullOrEmpty(userExt)
                ? fullResolved + encExt
                : encoder == "自定义" || string.Equals(userExt, encExt, StringComparison.OrdinalIgnoreCase)
                    ? fullResolved
                    : ChangeExt(fullResolved, encExt);
        }

        var fullLossless = Path.GetFullPath(losslessPath);
        var fullReencode = Path.GetFullPath(reencodePath);
        if (avoidSet.Contains(fullLossless) || avoidSet.Contains(fullReencode))
        {
            losslessPath = "";
            reencodePath = "";
            return new OutputPathResolution("", OutputPathError.SameAsInput, fullLossless);
        }

        if (reserved != null)
        {
            if (isExplicitFile && reserved.Contains(fullLossless))
                fullLossless = UniquePath(fullLossless, NewWorkingSet());
            if (isExplicitFile && reserved.Contains(fullReencode))
                fullReencode = UniquePath(fullReencode, NewWorkingSet());
            losslessPath = fullLossless;
            reencodePath = fullReencode;
            reserved.Add(fullLossless);
            reserved.Add(fullReencode);
        }

        return new OutputPathResolution(fullLossless);
    }

    public static bool AudioEncoderUsesBitrate(string encoder) => (encoder ?? "AAC").Trim().ToUpperInvariant() switch
    {
        "FLAC" or "ALAC" or "WAV" or "自定义" => false,
        _ => true,
    };

    public static List<string> AudioCodec(string encoder, int kbps, string custom)
    {
        var a = new List<string>();
        switch ((encoder ?? "AAC").Trim().ToUpperInvariant())
        {
            case "AAC": a.AddRange(new[] { "-c:a", "aac", "-b:a", kbps + "k" }); break;
            case "OPUS": a.AddRange(new[] { "-c:a", "libopus", "-b:a", kbps + "k" }); break;
            case "MP3": a.AddRange(new[] { "-c:a", "libmp3lame", "-b:a", kbps + "k" }); break;
            case "FLAC": a.AddRange(new[] { "-c:a", "flac" }); break;
            case "ALAC": a.AddRange(new[] { "-c:a", "alac" }); break;
            case "WAV": a.AddRange(new[] { "-c:a", "pcm_s16le" }); break;
            default: a.AddRange(Runner.SplitArgs(custom)); break;
        }
        return a;
    }

    public static List<string> AudioEncode(
        string input,
        string output,
        string encoder,
        int kbps,
        string custom = "",
        bool loudnorm = false,
        int sampleRate = 0,
        int channels = 0,
        double targetLufs = -16)
    {
        var a = new List<string> { "-y", "-hide_banner", "-nostdin", "-i", input, "-vn" };
        if (loudnorm)
        {
            a.AddRange(new[] { "-af", $"loudnorm=I={targetLufs.ToString("0.#", CultureInfo.InvariantCulture)}:TP=-1.5:LRA=11" });
            // loudnorm internally upsamples to 192 kHz; pin to 48 kHz when the user kept sample rate automatic
            // so lossless outputs (WAV/FLAC/ALAC) do not silently bloat 4x.
            if (sampleRate <= 0)
                a.AddRange(new[] { "-ar", "48000" });
        }
        if (sampleRate > 0)
            a.AddRange(new[] { "-ar", sampleRate.ToString(CultureInfo.InvariantCulture) });
        if (channels > 0)
            a.AddRange(new[] { "-ac", channels.ToString(CultureInfo.InvariantCulture) });
        a.AddRange(AudioCodec(encoder, kbps, custom));
        a.Add(output);
        return a;
    }

    /// <summary>Re-encoding concat fallback when merging audio files with differing codecs, sample rates, or filters.</summary>
    public static List<string> AudioConcatReencode(
        IReadOnlyList<string> files,
        string output,
        string encoder,
        int kbps,
        string custom = "",
        bool loudnorm = false,
        int sampleRate = 0,
        int channels = 0,
        double targetLufs = -16)
    {
        var a = new List<string> { "-y", "-hide_banner", "-nostdin" };
        for (int i = 0; i < files.Count; i++)
            a.AddRange(new[] { "-i", files[i] });

        var inputs = string.Concat(Enumerable.Range(0, files.Count).Select(i => $"[{i}:a:0]"));
        var fc = loudnorm
            ? $"{inputs}concat=n={files.Count}:v=0:a=1,loudnorm=I={targetLufs.ToString("0.#", CultureInfo.InvariantCulture)}:TP=-1.5:LRA=11[aout]"
            : $"{inputs}concat=n={files.Count}:v=0:a=1[aout]";
        a.AddRange(new[] { "-filter_complex", fc, "-map", "[aout]" });
        if (sampleRate > 0)
            a.AddRange(new[] { "-ar", sampleRate.ToString(CultureInfo.InvariantCulture) });
        else if (loudnorm)
            a.AddRange(new[] { "-ar", "48000" });
        if (channels > 0)
            a.AddRange(new[] { "-ac", channels.ToString(CultureInfo.InvariantCulture) });
        a.AddRange(AudioCodec(encoder, kbps, custom));
        a.Add(output);
        return a;
    }

    // =========================================================================
    // Mux / Remux commands (multi-track safe, never hardcodes input indices!)
    // =========================================================================

    /// <summary>Legacy convenience wrapper delegating to index-safe <see cref="MuxTracks"/>.</summary>
    public static List<string> Mux(string video, string? audio, string? sub, string output, string fps, string dar)
    {
        var tracks = new List<MuxTrackInput> { new(video, "video", 0) };
        if (!string.IsNullOrWhiteSpace(audio)) tracks.Add(new(audio, "audio", 0));
        if (!string.IsNullOrWhiteSpace(sub)) tracks.Add(new(sub, "subtitle", 0));
        var container = Path.GetExtension(output).TrimStart('.').ToLowerInvariant();
        return MuxTracks(tracks, output, string.IsNullOrEmpty(container) ? "mp4" : container, fps, dar);
    }

    /// <summary>Builds an index-safe multi-track mux command (handles audio-less MKV + subs, multi-audio, delays, language/title).</summary>
    public static List<string> MuxTracks(
        IReadOnlyList<MuxTrackInput> tracks,
        string output,
        string container,
        string? fps = null,
        string? dar = null)
    {
        var c = TryNormalizeKnownContainer(Path.GetExtension(output))
                ?? (container ?? "mp4").Trim().ToLowerInvariant();
        var a = new List<string> { "-y", "-hide_banner", "-nostdin" };

        var attachArgs = new List<string>();
        int tOut = 0;
        var mediaTracks = new List<MuxTrackInput>(tracks.Count);
        foreach (var t in tracks)
        {
            if (t.Kind.Equals("attachment", StringComparison.OrdinalIgnoreCase))
                attachArgs.AddRange(new[] { "-attach", t.FilePath, $"-metadata:s:t:{tOut++}", "mimetype=" + GuessAttachmentMimeType(t.FilePath) });
            else
                mediaTracks.Add(t);
        }

        // Each track entry maps to its own input index so per-track -itsoffset works cleanly.
        var fpsExpr = NormalizeFpsExpr(fps);
        for (int i = 0; i < mediaTracks.Count; i++)
        {
            var t = mediaTracks[i];
            if (Math.Abs(t.DelaySeconds) > 0.0005)
                a.AddRange(new[] { "-itsoffset", t.DelaySeconds.ToString(Inv, CultureInfo.InvariantCulture) });
            if (!string.IsNullOrEmpty(fpsExpr) &&
                t.Kind.Equals("video", StringComparison.OrdinalIgnoreCase) &&
                IsRawVideoExtension(t.FilePath))
            {
                a.AddRange(new[] { "-r", fpsExpr });
            }
            a.AddRange(new[] { "-i", t.FilePath });
        }

        int vOut = 0, aOut = 0, sOut = 0;
        var metaArgs = new List<string>();
        bool hasSub = false;
        bool hasDefaultVideo = mediaTracks.Any(t => t.IsDefault && t.Kind.Equals("video", StringComparison.OrdinalIgnoreCase));
        bool hasDefaultAudio = mediaTracks.Any(t => t.IsDefault && t.Kind.Equals("audio", StringComparison.OrdinalIgnoreCase));
        bool hasDefaultSub = mediaTracks.Any(t => t.IsDefault && t.Kind.Equals("subtitle", StringComparison.OrdinalIgnoreCase));

        for (int i = 0; i < mediaTracks.Count; i++)
        {
            var t = mediaTracks[i];
            string spec;
            string outSel;
            bool kindHasDefault = false;
            switch (t.Kind.ToLowerInvariant())
            {
                case "video":
                    spec = $"{i}:v:{t.StreamIndex}";
                    outSel = $"v:{vOut++}";
                    kindHasDefault = hasDefaultVideo;
                    break;
                case "audio":
                    spec = $"{i}:a:{t.StreamIndex}";
                    outSel = $"a:{aOut++}";
                    kindHasDefault = hasDefaultAudio;
                    break;
                case "subtitle":
                    // Works for both standalone .srt/.ass files and multi-stream MKV containers
                    spec = $"{i}:s:{t.StreamIndex}?";
                    outSel = $"s:{sOut++}";
                    hasSub = true;
                    kindHasDefault = hasDefaultSub;
                    break;
                default:
                    spec = $"{i}:0";
                    outSel = $"{i}";
                    break;
            }
            a.AddRange(new[] { "-map", spec });

            if (!string.IsNullOrWhiteSpace(t.Language))
                metaArgs.AddRange(new[] { $"-metadata:s:{outSel}", "language=" + t.Language.Trim() });
            if (!string.IsNullOrWhiteSpace(t.Title))
                metaArgs.AddRange(new[] { $"-metadata:s:{outSel}", "title=" + t.Title.Trim() });
            if (t.IsDefault)
                metaArgs.AddRange(new[] { $"-disposition:{outSel}", "default" });
            else if (kindHasDefault)
                metaArgs.AddRange(new[] { $"-disposition:{outSel}", "0" });
        }

        a.AddRange(new[] { "-c", "copy" });
        if (hasSub && c is "mp4" or "mov")
            a.AddRange(new[] { "-c:s", "mov_text" });
        else if (hasSub && c == "webm")
            a.AddRange(new[] { "-c:s", "webvtt" });

        a.AddRange(metaArgs);
        if (c == "mkv" && attachArgs.Count > 0)
            a.AddRange(attachArgs);

        if (!string.IsNullOrWhiteSpace(dar) && dar is not ("原样" or "auto" or "Keep"))
            a.AddRange(new[] { "-aspect", dar.Trim() });
        if (c is "mp4" or "mov")
            a.AddRange(new[] { "-movflags", "+faststart" });

        a.Add(output);
        return a;
    }

    private static string GuessAttachmentMimeType(string? filePath) =>
        Path.GetExtension(filePath ?? "").ToLowerInvariant() switch
        {
            ".ttf" => "font/ttf",
            ".otf" => "font/otf",
            ".ttc" => "font/collection",
            ".woff" => "font/woff",
            ".woff2" => "font/woff2",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".txt" => "text/plain",
            ".xml" => "application/xml",
            ".json" => "application/json",
            _ => "application/octet-stream",
        };

    /// <summary>Builds a mkvmerge command when MKVToolNix is installed and target is MKV.</summary>
    public static List<string> MkvMergeTracks(
        IReadOnlyList<MuxTrackInput> tracks,
        string output,
        string? fps = null,
        string? dar = null)
    {
        var a = new List<string> { "-o", output };
        var fpsExpr = NormalizeFpsExpr(fps);
        var validDar = !string.IsNullOrWhiteSpace(dar) && dar is not ("原样" or "auto" or "Keep") ? dar.Trim() : null;
        bool hasDefaultVideo = tracks.Any(t => t.IsDefault && t.Kind.Equals("video", StringComparison.OrdinalIgnoreCase));
        bool hasDefaultAudio = tracks.Any(t => t.IsDefault && t.Kind.Equals("audio", StringComparison.OrdinalIgnoreCase));
        bool hasDefaultSub = tracks.Any(t => t.IsDefault && t.Kind.Equals("subtitle", StringComparison.OrdinalIgnoreCase));

        foreach (var t in tracks)
        {
            var kind = t.Kind.ToLowerInvariant();
            if (kind == "attachment")
            {
                a.AddRange(new[] { "--attach-file", t.FilePath });
                continue;
            }
            bool kindHasDefault = false;
            bool hasExplicitTrack = t.ContainerTrackId is >= 0;
            string selector = hasExplicitTrack ? t.ContainerTrackId!.Value.ToString(CultureInfo.InvariantCulture) : "-1";
            switch (kind)
            {
                case "video":
                    a.AddRange(new[] { "--no-audio", "--no-subtitles", "--no-attachments" });
                    if (hasExplicitTrack) a.AddRange(new[] { "--video-tracks", selector });
                    if (!string.IsNullOrEmpty(fpsExpr))
                        a.AddRange(new[] { "--default-duration", $"{selector}:{fpsExpr}p" });
                    if (!string.IsNullOrEmpty(validDar))
                        a.AddRange(new[] { "--aspect-ratio", $"{selector}:{validDar}" });
                    kindHasDefault = hasDefaultVideo;
                    break;
                case "audio":
                    a.AddRange(new[] { "--no-video", "--no-subtitles", "--no-attachments" });
                    if (hasExplicitTrack) a.AddRange(new[] { "--audio-tracks", selector });
                    kindHasDefault = hasDefaultAudio;
                    break;
                case "subtitle":
                    a.AddRange(new[] { "--no-video", "--no-audio", "--no-attachments" });
                    if (hasExplicitTrack) a.AddRange(new[] { "--subtitle-tracks", selector });
                    kindHasDefault = hasDefaultSub;
                    break;
            }
            if (!string.IsNullOrWhiteSpace(t.Language))
                a.AddRange(new[] { "--language", $"{selector}:{t.Language.Trim()}" });
            if (!string.IsNullOrWhiteSpace(t.Title))
                a.AddRange(new[] { "--track-name", $"{selector}:{t.Title.Trim()}" });
            if (Math.Abs(t.DelaySeconds) > 0.0005)
                a.AddRange(new[] { "--sync", $"{selector}:{(int)Math.Round(t.DelaySeconds * 1000)}" });
            if (t.IsDefault)
                a.AddRange(new[] { "--default-track-flag", $"{selector}:yes" });
            else if (kindHasDefault)
                a.AddRange(new[] { "--default-track-flag", $"{selector}:no" });
            a.Add(t.FilePath);
        }
        return a;
    }

    /// <summary>Joins several media files with the concat demuxer (same codec/params).</summary>
    public static List<string> Concat(string listFile, string output) => new()
    {
        "-y", "-hide_banner", "-nostdin", "-f", "concat", "-safe", "0", "-i", listFile, "-c", "copy", output
    };

    public static string WriteConcatList(IEnumerable<string> files, string listPath)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var f in files)
            sb.AppendLine("file '" + f.Replace("'", "'\\''") + "'");
        File.WriteAllText(listPath, sb.ToString(), new System.Text.UTF8Encoding(false));
        return listPath;
    }

    // =========================================================================
    // Extract commands
    // =========================================================================

    public static string ExtractExtensionFor(StreamInfo s)
    {
        var codec = (s.Codec ?? "").ToLowerInvariant();
        if (s.Type == "audio")
        {
            return codec switch
            {
                "aac" => ".aac",
                "mp3" => ".mp3",
                "flac" => ".flac",
                "alac" => ".m4a",
                "ac3" => ".ac3",
                "eac3" => ".eac3",
                "dts" => ".dts",
                "truehd" => ".thd",
                "opus" => ".opus",
                "vorbis" => ".ogg",
                var c when c.StartsWith("pcm_", StringComparison.Ordinal) => ".wav",
                _ => ".mka",
            };
        }
        if (s.Type == "subtitle")
        {
            return codec switch
            {
                "ass" or "ssa" => ".ass",
                "subrip" or "srt" or "mov_text" => ".srt",
                "webvtt" => ".vtt",
                "hdmv_pgs_subtitle" => ".sup",
                _ => ".mks",
            };
        }
        if (s.Type == "attachment")
        {
            var safe = SanitizeAttachmentFileName(s.AttachmentFileName, "attachment.bin");
            var ext = Path.GetExtension(safe);
            return string.IsNullOrEmpty(ext) ? ".bin" : ext;
        }
        if (s.IsAttachedPic)
        {
            return codec switch
            {
                "png" => ".png",
                "webp" => ".webp",
                "bmp" => ".bmp",
                _ => ".jpg",
            };
        }
        // Video stream wrapped cleanly in container
        return codec is "vp8" or "vp9" or "av1" ? ".mkv" : ".mp4";
    }

    public static List<string> Extract(string input, char kind, int index, string output)
    {
        var a = new List<string> { "-y", "-hide_banner", "-nostdin", "-i", input };
        switch (kind)
        {
            case 'a': a.AddRange(new[] { "-vn", "-sn", "-map", $"0:a:{index}", "-c:a", "copy" }); break;
            case 'v': a.AddRange(new[] { "-an", "-sn", "-map", $"0:v:{index}", "-c:v", "copy" }); break;
            case 's': a.AddRange(new[] { "-vn", "-an", "-map", $"0:s:{index}", "-c:s", "copy" }); break;
            default: a.AddRange(new[] { "-map", $"0:{index}", "-c", "copy" }); break;
        }
        a.Add(output);
        return a;
    }

    /// <summary>Extracts any detected <see cref="StreamInfo"/> losslessly (including subtitles and attachments).</summary>
    public static List<string> ExtractStream(string input, StreamInfo stream, string output)
    {
        if (stream.Type == "attachment")
        {
            // -t 0 -c copy prevents FFmpeg from software-decoding the entire video/audio just to dump an attachment.
            return new List<string>
            {
                "-y", "-hide_banner", "-nostdin",
                $"-dump_attachment:{stream.Index}", output,
                "-i", input,
                "-t", "0", "-c", "copy",
                "-f", "null", "NUL"
            };
        }
        if (stream.IsAttachedPic)
        {
            return new List<string>
            {
                "-y", "-hide_banner", "-nostdin", "-i", input,
                "-map", $"0:{stream.Index}", "-frames:v", "1", "-update", "1", "-c:v", "copy", output
            };
        }
        if (stream.Type == "subtitle")
        {
            var outExt = Path.GetExtension(output).ToLowerInvariant();
            var subCodec = stream.Codec == "mov_text" && outExt == ".srt" ? "srt" : "copy";
            return new List<string>
            {
                "-y", "-hide_banner", "-nostdin", "-i", input,
                "-vn", "-an", "-map", $"0:{stream.Index}", "-c:s", subCodec, output
            };
        }
        if (stream.Type == "audio")
        {
            var codec = (stream.Codec ?? "").ToLowerInvariant();
            // WAV RIFF containers cannot stream-copy big-endian or Blu-ray/DVD PCM directly; convert cleanly to little-endian PCM.
            string audioCodec = output.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) &&
                                (codec.EndsWith("be", StringComparison.Ordinal) || codec is "pcm_bluray" or "pcm_dvd")
                ? (codec.Contains("24", StringComparison.Ordinal) ? "pcm_s24le" : "pcm_s16le")
                : "copy";
            return new List<string> { "-y", "-hide_banner", "-nostdin", "-i", input, "-vn", "-sn", "-map", $"0:{stream.Index}", "-c:a", audioCodec, output };
        }

        return new List<string> { "-y", "-hide_banner", "-nostdin", "-i", input, "-an", "-sn", "-map", $"0:{stream.Index}", "-c:v", "copy", output };
    }

    // =========================================================================
    // Common utilities: OnePic, Clip, Rotate, GIF/WebP, Remux Convert
    // =========================================================================

    internal static bool IsMp4FamilyOutput(string? output) =>
        !string.IsNullOrEmpty(output) &&
        (output.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
         output.EndsWith(".m4v", StringComparison.OrdinalIgnoreCase) ||
         output.EndsWith(".mov", StringComparison.OrdinalIgnoreCase));

    internal static bool IsWebmOutput(string? output) =>
        !string.IsNullOrEmpty(output) &&
        output.EndsWith(".webm", StringComparison.OrdinalIgnoreCase);

    public static List<string> OnePic(
        string image,
        string audio,
        string output,
        int fps,
        double crf,
        int kbps,
        bool copyAudio,
        double maxSeconds = 0,
        string encoderKey = "x264",
        int fitWidth = 0,
        int fitHeight = 0)
    {
        bool isWebm = IsWebmOutput(output);
        var enc = Encoders.Resolve(encoderKey);
        if (isWebm && !enc.IsVp9 && !enc.IsAv1)
            enc = Encoders.Resolve("vp9");

        var a = new List<string>
        {
            "-y", "-hide_banner", "-nostdin",
            "-loop", "1", "-framerate", Math.Max(1, fps).ToString(CultureInfo.InvariantCulture), "-i", image,
            "-i", audio,
            "-map", "0:v:0", "-map", "1:a:0",
        };

        string vf = fitWidth > 0 && fitHeight > 0
            ? $"scale={fitWidth}:{fitHeight}:force_original_aspect_ratio=decrease,pad={fitWidth}:{fitHeight}:(ow-iw)/2:(oh-ih)/2:black,scale=trunc(iw/2)*2:trunc(ih/2)*2"
            : "scale=trunc(iw/2)*2:trunc(ih/2)*2";

        a.AddRange(new[] { "-vf", vf, "-c:v", enc.Codec, "-pix_fmt", enc.PixelFormat });
        a.AddRange(BuildRateControlArgs(enc, "medium", "quality", crf, 2500));
        if (enc.Codec == "libx264") a.AddRange(new[] { "-tune", "stillimage" });

        if (maxSeconds > 0)
            a.AddRange(new[] { "-t", maxSeconds.ToString(Inv, CultureInfo.InvariantCulture) });
        else
            a.Add("-shortest");

        bool isMp4Family = IsMp4FamilyOutput(output);
        if (copyAudio && (!isWebm || CanCopyAudioIntoWebm(audio)) && (!isMp4Family || CanCopyAudioIntoMp4(audio)))
            a.AddRange(new[] { "-c:a", "copy" });
        else if (isWebm)
            a.AddRange(new[] { "-c:a", "libopus", "-b:a", Math.Max(32, kbps) + "k" });
        else
            a.AddRange(new[] { "-c:a", "aac", "-b:a", Math.Max(32, kbps) + "k" });

        if (isMp4Family)
            a.AddRange(new[] { "-movflags", "+faststart" });
        a.Add(output);
        return a;
    }

    public static List<string> Clip(
        string input,
        string output,
        string start,
        string end,
        bool reencode,
        double crf = 22,
        int kbps = 160,
        string encoderKey = "x264")
    {
        var startSec = Runner.ParseHms(start);
        var endSec = Runner.ParseHms(end);
        if (startSec < 0) startSec = double.TryParse(start?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var sRaw) ? sRaw : 0;
        if (endSec < 0) endSec = double.TryParse(end?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var eRaw) ? eRaw : 0;
        startSec = Math.Max(0, startSec);
        endSec = Math.Max(0, endSec);
        var durSec = endSec - startSec;

        var a = new List<string>
        {
            "-y", "-hide_banner", "-nostdin",
            "-ss", startSec.ToString(Inv, CultureInfo.InvariantCulture),
            "-i", input,
        };
        if (durSec > 0)
            a.AddRange(new[] { "-t", durSec.ToString(Inv, CultureInfo.InvariantCulture) });

        if (reencode)
        {
            bool isWebm = IsWebmOutput(output);
            var enc = Encoders.Resolve(encoderKey);
            if (isWebm && !enc.IsVp9 && !enc.IsAv1)
                enc = Encoders.Resolve("vp9");
            a.AddRange(new[] { "-c:v", enc.Codec, "-pix_fmt", enc.PixelFormat });
            a.AddRange(BuildRateControlArgs(enc, "medium", "quality", crf, 2500));
            a.AddRange(isWebm
                ? new[] { "-c:a", "libopus", "-b:a", Math.Max(64, kbps) + "k" }
                : new[] { "-c:a", "aac", "-b:a", Math.Max(64, kbps) + "k" });
        }
        else
        {
            a.AddRange(new[] { "-c", "copy", "-avoid_negative_ts", "make_zero" });
        }

        if (IsMp4FamilyOutput(output))
            a.AddRange(new[] { "-movflags", "+faststart" });

        a.Add(output);
        return a;
    }

    /// <summary>
    /// Rotates or flips a video. Supports 0-second lossless rotation via container display_rotation metadata
    /// for 90°/180°/270° turns, and pixel re-encoding for flips or forced bake-in.
    /// </summary>
    public static List<string> Rotate(
        string input,
        string output,
        string mode,
        double crf = 22,
        int threads = 0,
        bool losslessMetadata = false,
        string encoderKey = "x264")
    {
        bool isFlip = mode is "水平翻转" or "垂直翻转";
        if (losslessMetadata && !isFlip)
        {
            // FFmpeg -display_rotation takes counter-clockwise degrees applied before -i
            string angle = mode switch
            {
                "顺时针90度" => "270",
                "逆时针90度" => "90",
                "180度" => "180",
                _ => "270",
            };
            var fast = new List<string>
            {
                "-y", "-hide_banner", "-nostdin",
                "-display_rotation", angle,
                "-i", input,
                "-c", "copy",
            };
            if (IsMp4FamilyOutput(output))
                fast.AddRange(new[] { "-movflags", "+faststart" });
            fast.Add(output);
            return fast;
        }

        string filter = mode switch
        {
            "逆时针90度" => "transpose=2",
            "180度" => "transpose=1,transpose=1",
            "水平翻转" => "hflip",
            "垂直翻转" => "vflip",
            _ => "transpose=1",
        };
        bool isWebm = IsWebmOutput(output);
        var enc = Encoders.Resolve(encoderKey);
        if (isWebm && !enc.IsVp9 && !enc.IsAv1)
            enc = Encoders.Resolve("vp9");
        var a = new List<string> { "-y", "-hide_banner", "-nostdin", "-i", input, "-vf", filter };
        a.AddRange(new[] { "-c:v", enc.Codec, "-pix_fmt", enc.PixelFormat });
        a.AddRange(BuildRateControlArgs(enc, "medium", "quality", crf, 2500));
        if (isWebm && !IsWebmOutput(input))
            a.AddRange(new[] { "-c:a", "libopus", "-b:a", "160k" });
        else
            a.AddRange(new[] { "-c:a", "copy" });
        if (threads > 0) a.AddRange(new[] { "-threads", threads.ToString(CultureInfo.InvariantCulture) });
        if (IsMp4FamilyOutput(output))
            a.AddRange(new[] { "-movflags", "+faststart" });
        a.Add(output);
        return a;
    }

    /// <summary>Returns true when the audio file extension is reliably stream-copyable into MP4.</summary>
    public static bool CanCopyAudioIntoMp4(string? audioPath)
    {
        if (string.IsNullOrWhiteSpace(audioPath)) return true;
        var ext = Path.GetExtension(audioPath).ToLowerInvariant();
        return ext is ".aac" or ".m4a" or ".mp3" or ".mp4" or ".m4v" or ".ac3" or ".eac3";
    }

    /// <summary>Returns true when the audio file extension is reliably stream-copyable into WebM.</summary>
    public static bool CanCopyAudioIntoWebm(string? audioPath)
    {
        if (string.IsNullOrWhiteSpace(audioPath)) return true;
        var ext = Path.GetExtension(audioPath).ToLowerInvariant();
        return ext is ".opus" or ".ogg" or ".webm";
    }

    /// <summary>Converts a video (or time segment) into high-quality palette-optimized GIF or Animated WebP.</summary>
    public static List<string> ToAnimatedImage(
        string input,
        string output,
        string format, // "gif" | "webp"
        int fps = 12,
        int width = 480,
        double startSeconds = 0,
        double durationSeconds = 0,
        int webpQuality = 75)
    {
        var a = new List<string> { "-y", "-hide_banner", "-nostdin" };
        if (startSeconds > 0)
            a.AddRange(new[] { "-ss", startSeconds.ToString(Inv, CultureInfo.InvariantCulture) });
        a.AddRange(new[] { "-i", input });
        if (durationSeconds > 0)
            a.AddRange(new[] { "-t", durationSeconds.ToString(Inv, CultureInfo.InvariantCulture) });

        int safeFps = Math.Clamp(fps, 1, 60);
        string scaleExpr = width > 0 ? $"scale={width}:-1:flags=lanczos" : "scale=iw:ih:flags=lanczos";

        if (string.Equals(format, "webp", StringComparison.OrdinalIgnoreCase))
        {
            a.AddRange(new[]
            {
                "-vf", $"fps={safeFps},{scaleExpr}",
                "-c:v", "libwebp",
                "-lossless", "0",
                "-compression_level", "4",
                "-q:v", Math.Clamp(webpQuality, 10, 100).ToString(CultureInfo.InvariantCulture),
                "-loop", "0",
                "-an",
                output
            });
        }
        else
        {
            a.AddRange(new[]
            {
                "-filter_complex",
                $"fps={safeFps},{scaleExpr},split[s0][s1];[s0]palettegen=stats_mode=diff[p];[s1][p]paletteuse=dither=bayer:bayer_scale=3",
                "-loop", "0",
                "-an",
                output
            });
        }
        return a;
    }

    public static List<string> Convert(string input, string output, string format, bool aacAudio, int kbps, int threads)
    {
        var fmt = (format ?? "").Trim().ToLowerInvariant();
        var a = new List<string> { "-y", "-hide_banner", "-nostdin", "-i", input, "-c:v", "copy" };
        if (aacAudio)
        {
            a.AddRange(fmt == "webm"
                ? new[] { "-c:a", "libopus", "-b:a", kbps + "k" }
                : new[] { "-c:a", "aac", "-b:a", kbps + "k" });
        }
        else
        {
            a.AddRange(new[] { "-c:a", "copy" });
        }
        // Strip incompatible subtitle codecs (e.g. ASS/PGS in MKV) when remuxing into containers that reject them.
        if (fmt is "ts" or "flv" or "webm" or "mp4" or "mov")
            a.Add("-sn");
        if (threads > 0) a.AddRange(new[] { "-threads", threads.ToString(CultureInfo.InvariantCulture) });
        var muxer = fmt switch
        {
            "mkv" => "matroska",
            "ts" => "mpegts",
            "" => null,
            _ => fmt,
        };
        if (fmt is "mp4" or "mov") a.AddRange(new[] { "-movflags", "+faststart" });
        if (muxer != null) a.AddRange(new[] { "-f", muxer });
        a.Add(output);
        return a;
    }

    // =========================================================================
    // Path helpers
    // =========================================================================

    public static string ChangeExt(string path, string ext)
    {
        if (!ext.StartsWith('.')) ext = "." + ext;
        var dir = Path.GetDirectoryName(path);
        var name = Path.GetFileNameWithoutExtension(path) + ext;
        return string.IsNullOrEmpty(dir) ? name : Path.Combine(dir, name);
    }

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "COM\u00B9", "COM\u00B2", "COM\u00B3",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "LPT\u00B9", "LPT\u00B2", "LPT\u00B3",
    };

    /// <summary>
    /// Returns true when <paramref name="path"/> resolves to a strict descendant of <paramref name="dir"/>.
    /// </summary>
    public static bool IsPathInside(string? dir, string? path)
    {
        if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (root.Length == 0 || full.Length == 0) return false;
            var prefix = root + Path.DirectorySeparatorChar;
            return full.Length > prefix.Length && full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// Sanitizes an untrusted attachment filename from media metadata to a safe single-segment filename.
    /// Strips directory traversal components, drive prefixes, control/invalid characters, and Windows reserved names.
    /// </summary>
    public static string SanitizeAttachmentFileName(string? rawName, string fallbackName)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return fallbackName;

        // Split on both Windows and POSIX separators and keep only the final non-empty segment.
        var s = rawName.Replace('\\', '/');
        var lastSlash = s.LastIndexOf('/');
        if (lastSlash >= 0) s = s[(lastSlash + 1)..];

        // Reject NTFS Alternate Data Streams / drive qualifiers.
        if (s.Contains(':')) return fallbackName;

        var invalid = Path.GetInvalidFileNameChars();
        if (s.IndexOfAny(invalid) >= 0) return fallbackName;
        foreach (var ch in s)
        {
            if (char.IsControl(ch)) return fallbackName;
        }

        s = s.Trim().TrimEnd('.', ' ');
        if (s.Length == 0 || s is "." or "..") return fallbackName;

        // Win32 treats the prefix before the FIRST dot (e.g. "CON.foo.ttf") as a DOS device name.
        var firstDot = s.IndexOf('.');
        var devPrefix = (firstDot >= 0 ? s[..firstDot] : s).TrimEnd(' ');
        if (ReservedDeviceNames.Contains(devPrefix)) return fallbackName;

        return s;
    }

    /// <summary>Combines <paramref name="dir"/> and a sanitized filename, verifying the final path stays inside <paramref name="dir"/>.</summary>
    public static string ResolveSafeAttachmentPath(string dir, string? rawName, string fallbackName)
    {
        var safeName = SanitizeAttachmentFileName(rawName, fallbackName);
        var root = Path.GetFullPath(string.IsNullOrWhiteSpace(dir) ? "." : dir);
        var combined = Path.GetFullPath(Path.Combine(root, safeName));
        if (!IsPathInside(root, combined))
        {
            combined = Path.GetFullPath(Path.Combine(root, SanitizeAttachmentFileName(fallbackName, "attachment.bin")));
            if (!IsPathInside(root, combined))
                throw new InvalidOperationException(L.T("附件输出路径不安全，已阻止写入。"));
        }
        return combined;
    }

    private static string NormalizeForReserve(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return path; }
    }

    public static string UniquePath(string path) => UniquePath(path, reserved: null);

    public static string UniquePath(string path, ISet<string>? reserved)
    {
        bool IsTaken(string candidate)
        {
            if (File.Exists(candidate) || Directory.Exists(candidate)) return true;
            if (reserved != null && reserved.Contains(NormalizeForReserve(candidate))) return true;
            return false;
        }

        if (!IsTaken(path))
        {
            reserved?.Add(NormalizeForReserve(path));
            return path;
        }
        var dir = Path.GetDirectoryName(path) ?? ".";
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 1; i < 10_000; i++)
        {
            var candidate = Path.Combine(dir, $"{name}_{i}{ext}");
            if (!IsTaken(candidate))
            {
                reserved?.Add(NormalizeForReserve(candidate));
                return candidate;
            }
        }
        var fallback = Path.Combine(dir, $"{name}_{Guid.NewGuid().ToString("N")[..6]}{ext}");
        reserved?.Add(NormalizeForReserve(fallback));
        return fallback;
    }

    public static string OutputIn(string input, string suffix, string ext, string outputDir) =>
        OutputIn(input, suffix, ext, outputDir, reserved: null);

    public static string OutputIn(string input, string suffix, string ext, string outputDir, ISet<string>? reserved)
    {
        var dir = !string.IsNullOrWhiteSpace(outputDir) && Directory.Exists(outputDir)
            ? outputDir
            : Path.GetDirectoryName(input) ?? ".";
        var name = Path.GetFileNameWithoutExtension(input) + suffix;
        if (!ext.StartsWith('.')) ext = "." + ext;
        return UniquePath(Path.Combine(dir, name + ext), reserved);
    }

    /// <summary>Trims whitespace and removes a single matching pair of outer double quotes (e.g. Explorer "Copy as path").</summary>
    public static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var trimmed = path.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
            trimmed = trimmed[1..^1].Trim();
        return trimmed;
    }

    /// <summary>Validates that an output directory string is syntactically valid and already exists on disk.</summary>
    public static OutputPathResolution ValidateOutputDirectory(string? directoryPath)
    {
        var trimmed = NormalizePath(directoryPath);
        if (string.IsNullOrEmpty(trimmed))
            return new OutputPathResolution("", OutputPathError.Empty);

        if (trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return new OutputPathResolution("", OutputPathError.InvalidPath, trimmed);

        string full;
        try { full = Path.GetFullPath(trimmed); }
        catch { return new OutputPathResolution("", OutputPathError.InvalidPath, trimmed); }

        if (!Directory.Exists(full))
            return new OutputPathResolution("", OutputPathError.DirectoryNotFound, full);

        return new OutputPathResolution(full);
    }

    /// <summary>
    /// Resolves and validates an output file path. When <paramref name="outputPath"/> is empty and
    /// <paramref name="defaultSourceFile"/> is provided, defaults to <c>&lt;sourceDir&gt;/&lt;stem&gt;&lt;suffix&gt;&lt;ext&gt;</c>.
    /// Never creates missing directories; returns <see cref="OutputPathError.DirectoryNotFound"/> if the target folder does not exist.
    /// </summary>
    public static OutputPathResolution ResolveOutputFile(
        string? outputPath,
        string? defaultSourceFile,
        string defaultSuffix,
        string defaultExt,
        IEnumerable<string>? inputFilesToAvoid = null,
        ISet<string>? reserved = null)
    {
        var trimmedOut = NormalizePath(outputPath);
        var trimmedSrc = NormalizePath(defaultSourceFile);
        var avoidList = inputFilesToAvoid ?? (!string.IsNullOrEmpty(trimmedSrc) ? new[] { trimmedSrc } : Array.Empty<string>());
        var avoidSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in avoidList)
        {
            var norm = NormalizePath(raw);
            if (string.IsNullOrEmpty(norm)) continue;
            try { avoidSet.Add(Path.GetFullPath(norm)); }
            catch { }
        }

        HashSet<string>? BuildWorkingReserved()
        {
            if (reserved == null && avoidSet.Count == 0) return null;
            var set = reserved != null
                ? new HashSet<string>(reserved, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in avoidSet) set.Add(a);
            return set;
        }

        string candidate;
        bool isExplicitFile = false;

        if (string.IsNullOrEmpty(trimmedOut))
        {
            if (string.IsNullOrEmpty(trimmedSrc))
                return new OutputPathResolution("", OutputPathError.Empty);

            if (trimmedSrc.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                return new OutputPathResolution("", OutputPathError.InvalidPath, trimmedSrc);

            string fullSrc;
            try { fullSrc = Path.GetFullPath(trimmedSrc); }
            catch { return new OutputPathResolution("", OutputPathError.InvalidPath, trimmedSrc); }

            var srcDir = Path.GetDirectoryName(fullSrc);
            if (string.IsNullOrEmpty(srcDir) || !Directory.Exists(srcDir))
                return new OutputPathResolution("", OutputPathError.DirectoryNotFound, srcDir ?? trimmedSrc);

            candidate = OutputIn(fullSrc, defaultSuffix, defaultExt, srcDir, BuildWorkingReserved());
        }
        else if (trimmedOut.EndsWith('\\') || trimmedOut.EndsWith('/') || Directory.Exists(trimmedOut))
        {
            if (trimmedOut.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                return new OutputPathResolution("", OutputPathError.InvalidPath, trimmedOut);

            string fullDir;
            try { fullDir = Path.GetFullPath(trimmedOut); }
            catch { return new OutputPathResolution("", OutputPathError.InvalidPath, trimmedOut); }

            if (!Directory.Exists(fullDir))
                return new OutputPathResolution("", OutputPathError.DirectoryNotFound, fullDir);

            if (string.IsNullOrEmpty(trimmedSrc))
                return new OutputPathResolution("", OutputPathError.InvalidPath, trimmedOut);

            candidate = OutputIn(trimmedSrc, defaultSuffix, defaultExt, fullDir, BuildWorkingReserved());
        }
        else
        {
            isExplicitFile = true;
            if (trimmedOut.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                return new OutputPathResolution("", OutputPathError.InvalidPath, trimmedOut);

            var pathToResolve = trimmedOut;
            if (string.IsNullOrEmpty(Path.GetDirectoryName(trimmedOut)) && !trimmedOut.Contains(':'))
            {
                if (!string.IsNullOrEmpty(trimmedSrc))
                {
                    try
                    {
                        var srcDir = Path.GetDirectoryName(Path.GetFullPath(trimmedSrc));
                        if (!string.IsNullOrEmpty(srcDir))
                            pathToResolve = Path.Combine(srcDir, trimmedOut);
                    }
                    catch { }
                }
            }

            string fullOut;
            try { fullOut = Path.GetFullPath(pathToResolve); }
            catch { return new OutputPathResolution("", OutputPathError.InvalidPath, trimmedOut); }

            var fileName = Path.GetFileName(fullOut);
            if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return new OutputPathResolution("", OutputPathError.InvalidPath, fullOut);

            var parentDir = Path.GetDirectoryName(fullOut);
            if (string.IsNullOrEmpty(parentDir) || !Directory.Exists(parentDir))
                return new OutputPathResolution("", OutputPathError.DirectoryNotFound, parentDir ?? fullOut);

            candidate = fullOut;
        }

        string fullCandidate;
        try { fullCandidate = Path.GetFullPath(candidate); }
        catch { return new OutputPathResolution("", OutputPathError.InvalidPath, candidate); }

        if (avoidSet.Contains(fullCandidate))
            return new OutputPathResolution("", OutputPathError.SameAsInput, fullCandidate);

        if (reserved != null)
        {
            if (isExplicitFile && reserved.Contains(fullCandidate))
                fullCandidate = UniquePath(fullCandidate, BuildWorkingReserved());
            reserved.Add(fullCandidate);
        }

        return new OutputPathResolution(fullCandidate);
    }
}

public enum OutputPathError
{
    None,
    Empty,
    InvalidPath,
    DirectoryNotFound,
    SameAsInput,
}

public readonly record struct OutputPathResolution(
    string Path,
    OutputPathError Error = OutputPathError.None,
    string? ErrorDetail = null)
{
    public bool Ok => Error == OutputPathError.None;
}
