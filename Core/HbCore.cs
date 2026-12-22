using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using HandBrake.Interop.Interop;
using HandBrake.Interop.Interop.HbLib;

namespace MarukoToolbox.Core;

/// <summary>Audio track as reported by libhb when scanning a source.</summary>
public sealed class HbAudioInfo
{
    public int TrackNumber { get; set; }
    public string Codec { get; set; } = "";
    public int Channels { get; set; }
    public int Bitrate { get; set; }
    public string Language { get; set; } = "";
    public string Describe() =>
        $"{Language} {Codec} {Channels}ch {(Bitrate > 0 ? Bitrate / 1000 + "kbps" : "")}".Trim();
}

/// <summary>Subtitle track as reported by libhb when scanning a source.</summary>
public sealed class HbSubInfo
{
    public int TrackNumber { get; set; }
    public string Language { get; set; } = "";
    public string Format { get; set; } = "";
    public string Describe() => $"{Language} {Format}".Trim();
}

/// <summary>One title of a scanned source.</summary>
public sealed class HbTitle
{
    public int Index { get; set; }
    public string VideoCodec { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    public double Seconds { get; set; }
    public List<HbAudioInfo> Audios { get; } = new();
    public List<HbSubInfo> Subs { get; } = new();

    public string Summary =>
        $"{Width}x{Height} · {Fps:0.###}fps · {TimeSpan.FromSeconds(Seconds):hh\\:mm\\:ss} · 音轨 {Audios.Count} · 字幕轨 {Subs.Count}";
}

/// <summary>Options handed to libhb for one encode.</summary>
public sealed class HbSpec
{
    public string Input { get; set; } = "";
    public string Output { get; set; } = "";
    public int TitleIndex { get; set; } = 1;
    public string Encoder { get; set; } = "x264";
    public string Speed { get; set; } = "medium";
    public double Quality { get; set; } = 24;
    public int Bitrate { get; set; }
    public bool MultiPass { get; set; }
    public bool Turbo { get; set; }
    public string Container { get; set; } = "mp4";

    public bool KeepResolution { get; set; } = true;
    public int Width { get; set; }
    public int Height { get; set; }

    /// <summary>"保持原帧率" (keep source) or a frame rate like "25" / "120".</summary>
    public string FpsText { get; set; } = "保持原帧率";

    /// <summary>0 = copy, 1 = re-encode to AAC, 2 = drop audio.</summary>
    public int AudioMode { get; set; }
    public int AudioBitrate { get; set; } = 160;

    /// <summary>none / soft / burn.</summary>
    public string SubtitleMode { get; set; } = "none";
    public string? SubtitleFile { get; set; }
    public List<HbSubInfo> SourceSubs { get; } = new();

    public int StartFrame { get; set; }
    public int FrameCount { get; set; }
}

/// <summary>In-process HandBrake engine (libhb via hb.dll). No child process, no CLI.</summary>
public static class HbCore
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static string? _unavailableReason;

    public static string DllPath => System.IO.Path.Combine(AppContext.BaseDirectory, "hb.dll");

    public static bool Available => File.Exists(DllPath);

    public static string UnavailableReason
    {
        get
        {
            if (_unavailableReason != null) return _unavailableReason;
            return Available ? "" : "缺少 hb.dll（HandBrake libhb 引擎），请放在程序目录下。";
        }
    }

    /// <summary>Loads hb.dll once so the UI can report a clear error before an encode starts.</summary>
    public static bool TryLoad(out string error)
    {
        error = "";
        try
        {
            var hb = new HandBrakeInstance();
            hb.Initialize(1, false);
            _ = hb.Version;
            hb.Dispose();
            _unavailableReason = null;
            return true;
        }
        catch (Exception ex)
        {
            _unavailableReason = "无法加载 hb.dll：" + ex.Message;
            error = _unavailableReason;
            return false;
        }
    }

    /// <summary>Scans a file with libhb and returns all titles.</summary>
    public static async Task<List<HbTitle>> ScanAsync(string path, Action<string>? log, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        HandBrakeInstance? hb = null;
        try
        {
            var titles = new List<HbTitle>();
            var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            hb = new HandBrakeInstance();
            EventHandler<HandBrake.Interop.Interop.Interfaces.EventArgs.MessageLoggedEventArgs> logger =
                (_, e) => log?.Invoke(e.Message);
            HandBrakeUtils.MessageLogged += logger;
            try
            {
                hb.Initialize(1, false);
                hb.ScanCompleted += (_, _) =>
        {
            var json = hb.TitlesJson ?? "{}";
            try { System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hb-titles-raw.json"), json); } catch { }
            done.TrySetResult(json);
        };
                hb.StartScan(new List<string> { path }, 1, TimeSpan.Zero, TimeSpan.Zero, 0, null, 0, false);
                using var reg = ct.Register(() => done.TrySetCanceled(ct));
                var json = await done.Task.ConfigureAwait(false);
                titles.AddRange(ParseTitles(json));
            }
            finally
            {
                HandBrakeUtils.MessageLogged -= logger;
            }
            return titles;
        }
        finally
        {
            if (hb is not null)
            {
                // Same reasoning as in EncodeAsync: let libhb's own threads wind down first.
                await Task.Delay(200).ConfigureAwait(false);
                try { hb.Dispose(); } catch { }
            }
            Gate.Release();
        }
    }

    private static IEnumerable<HbTitle> ParseTitles(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch { yield break; }

        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("TitleList", out var list) ||
                list.ValueKind != JsonValueKind.Array)
            {
                yield break;
            }

            foreach (var t in list.EnumerateArray())
            {
                var title = new HbTitle
                {
                    Index = Int(t, "Index", 1),
                    VideoCodec = Str(t, "VideoCodec"),
                    Width = Int(t, "Geometry", "Width", 0),
                    Height = Int(t, "Geometry", "Height", 0),
                    Fps = Num(t, "FrameRate", "Num", 25) / Math.Max(1, Num(t, "FrameRate", "Den", 1)),
                    Seconds = DurationSeconds(t),
                };

                if (t.TryGetProperty("AudioList", out var audios) && audios.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in audios.EnumerateArray())
                    {
                        title.Audios.Add(new HbAudioInfo
                        {
                            TrackNumber = Int(a, "TrackNumber", title.Audios.Count + 1),
                            Codec = Str(a, "CodecName"),
                            Channels = Int(a, "ChannelCount", 0),
                            Bitrate = Int(a, "BitRate", 0),
                            Language = Str(a, "Language"),
                        });
                    }
                }

                if (t.TryGetProperty("SubtitleList", out var subs) && subs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var s in subs.EnumerateArray())
                    {
                        title.Subs.Add(new HbSubInfo
                        {
                            TrackNumber = Int(s, "TrackNumber", title.Subs.Count + 1),
                            Language = Str(s, "Language"),
                            Format = Str(s, "Format"),
                        });
                    }
                }

                yield return title;
            }
        }
    }

    private static int Int(JsonElement e, string name, int fallback) =>
        e.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : fallback;

    private static int Int(JsonElement e, string parent, string name, int fallback) =>
        e.TryGetProperty(parent, out var p) ? Int(p, name, fallback) : fallback;

    private static double Num(JsonElement e, string parent, string name, double fallback) =>
        e.TryGetProperty(parent, out var p) && p.TryGetProperty(name, out var v) && v.TryGetDouble(out var d) ? d : fallback;

    /// <summary>libhb 的 Duration 是 {Hours,Minutes,Seconds} 三段，必须相加才算总秒数。</summary>
    private static double DurationSeconds(JsonElement t)
    {
        if (!t.TryGetProperty("Duration", out var d) || d.ValueKind != JsonValueKind.Object) return 0;
        // libhb 的 Duration 以 90 kHz 为时基；Seconds 字段不含小数，必须用 Ticks 才对。
        var ticks = Num1(d, "Ticks");
        if (ticks > 0) return ticks / 90000.0;
        var h = Num1(d, "Hours");
        var m = Num1(d, "Minutes");
        var s = Num1(d, "Seconds");
        return h * 3600 + m * 60 + s;
    }

    private static double Num1(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.TryGetDouble(out var d) ? d : 0;

    private static double Num2(JsonElement e, string parent, string name) =>
        e.TryGetProperty(parent, out var p) && p.TryGetProperty(name, out var v) && v.TryGetDouble(out var d) ? d : 0;

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>Builds the libhb encode JSON for a spec (exposed for tests).</summary>
    public static string BuildJobJson(HbSpec spec)
    {
        var range = spec.StartFrame > 0 || spec.FrameCount > 0
            ? new JsonObject
            {
                ["Type"] = "frame",
                ["Start"] = spec.StartFrame,
                ["End"] = spec.FrameCount > 0 ? spec.StartFrame + spec.FrameCount : 0,
            }
            : null;

        var video = new JsonObject
        {
            ["Encoder"] = spec.Encoder,
            ["Preset"] = spec.Speed,
            ["MultiPass"] = spec.MultiPass,
            ["Turbo"] = spec.Turbo,
            ["HardwareDecode"] = 0,
        };
        if (spec.Bitrate > 0)
        {
            video["Bitrate"] = spec.Bitrate;
        }
        else
        {
            video["Quality"] = Math.Round(spec.Quality, 2);
        }

        var audioList = new JsonArray();
        if (spec.AudioMode != 2)
        {
            if (spec.AudioMode == 0)
            {
                audioList.Add(new JsonObject { ["Track"] = 0, ["Encoder"] = "copy", ["Mixdown"] = -1 });
            }
            else
            {
                audioList.Add(new JsonObject
                {
                    ["Track"] = 0,
                    ["Encoder"] = "av_aac",
                    ["Bitrate"] = spec.AudioBitrate,
                    ["Mixdown"] = -1,
                    ["Samplerate"] = 0,
                    ["NormalizeMixLevel"] = false,
                });
            }
        }

        var copyMask = spec.AudioMode == 0
            ? new JsonArray("aac", "mp3", "ac3", "eac3", "dts", "truehd", "flac", "opus")
            : new JsonArray();

        var subList = new JsonArray();
        if (spec.SubtitleMode != "none")
        {
            bool burn = spec.SubtitleMode == "burn";
            if (!string.IsNullOrWhiteSpace(spec.SubtitleFile) && File.Exists(spec.SubtitleFile))
            {
                var ext = System.IO.Path.GetExtension(spec.SubtitleFile).ToLowerInvariant();
                subList.Add(new JsonObject
                {
                    ["Track"] = -1,
                    ["Default"] = true,
                    ["Burn"] = burn,
                    ["Name"] = System.IO.Path.GetFileName(spec.SubtitleFile),
                    ["Import"] = new JsonObject
                    {
                        ["Format"] = ext is ".ass" or ".ssa" ? "SSA" : "SRT",
                        ["Filename"] = spec.SubtitleFile,
                        ["Codeset"] = "UTF-8",
                        ["Language"] = "chi",
                    },
                });
            }
            else
            {
                for (int i = 0; i < spec.SourceSubs.Count; i++)
                {
                    subList.Add(new JsonObject
                    {
                        ["Track"] = i,
                        ["ID"] = spec.SourceSubs[i].TrackNumber,
                        ["Default"] = i == 0,
                        ["Burn"] = burn,
                    });
                }
            }
        }

        var filters = new JsonArray();

        if (!spec.KeepResolution && spec.Width > 0 && spec.Height > 0)
        {
            filters.Add(new JsonObject
            {
                ["ID"] = (int)hb_filter_ids.HB_FILTER_CROP_SCALE,
                ["Settings"] = new JsonObject
                {
                    ["width"] = spec.Width.ToString(),
                    ["height"] = spec.Height.ToString(),
                    ["crop-top"] = "0",
                    ["crop-bottom"] = "0",
                    ["crop-left"] = "0",
                    ["crop-right"] = "0",
                },
            });
        }

        var (num, den) = ParseFps(spec.FpsText);
        if (num > 0)
        {
            filters.Add(new JsonObject
            {
                ["ID"] = (int)hb_filter_ids.HB_FILTER_VFR,
                ["Settings"] = new JsonObject
                {
                    ["mode"] = "1",
                    ["rate"] = $"{num}/{den}",
                },
            });
        }

        var job = new JsonObject
        {
            ["SequenceID"] = 0,
            ["Source"] = new JsonObject
            {
                ["Path"] = spec.Input,
                ["Title"] = spec.TitleIndex,
                ["Angle"] = 0,
                ["HWDecode"] = 0,
                ["KeepDuplicateTitles"] = false,
            },
            ["Destination"] = new JsonObject
            {
                ["File"] = spec.Output,
                ["Mux"] = spec.Container,
                ["ChapterMarkers"] = false,
                ["AlignAVStart"] = false,
                ["Options"] = new JsonObject { ["IpodAtom"] = false, ["Optimize"] = true },
                ["ChapterList"] = new JsonArray(),
            },
            ["Video"] = video,
            ["Audio"] = new JsonObject
            {
                ["CopyMask"] = copyMask,
                ["FallbackEncoder"] = "av_aac",
                ["AudioList"] = audioList,
            },
            ["Subtitle"] = new JsonObject
            {
                ["Search"] = new JsonObject { ["Enable"] = false, ["Default"] = false, ["Burn"] = false, ["Forced"] = false },
                ["SubtitleList"] = subList,
            },
            ["Filters"] = new JsonObject { ["FilterList"] = filters },
            ["PAR"] = new JsonObject { ["Num"] = 1, ["Den"] = 1 },
            ["Metadata"] = new JsonObject(),
            ["CoverArts"] = new JsonArray(),
        };

        if (range is not null) job["Source"]!.AsObject()["Range"] = range;

        return job.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static (int num, int den) ParseFps(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (0, 0);
        var t = text.Trim();

        // Explicit fraction ("24000/1001") is passed through untouched.
        var slash = t.IndexOf('/');
        if (slash > 0
            && int.TryParse(t[..slash], out var a)
            && int.TryParse(t[(slash + 1)..], out var b)
            && a > 0 && b > 0)
            return (a, b);

        if (!double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) || v <= 0)
            return (0, 0);

        // The familiar NTSC rates map to their exact rational form.
        return v switch
        {
            23.976 => (24000, 1001),
            29.97 => (30000, 1001),
            59.94 => (60000, 1001),
            _ => ((int)Math.Round(v), 1),
        };
    }

    /// <summary>Runs an encode entirely inside this process.</summary>
    public static async Task EncodeAsync(
        HbSpec spec,
        Action<JobProgress>? onProgress,
        Action<string>? log,
        CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        HandBrakeInstance? hb = null;
        try
        {
            if (System.IO.File.Exists(spec.Output)) System.IO.File.Delete(spec.Output);

            var json = BuildJobJson(spec);
            log?.Invoke("libhb job json: " + System.IO.Path.Combine(System.IO.Path.GetTempPath(), "maruko-hb-job.json"));
            try
            {
                var logPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "maruko-hb-job.json");
                System.IO.File.WriteAllText(logPath, json);
            }
            catch { }

            var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            hb = new HandBrakeInstance();

            EventHandler<HandBrake.Interop.Interop.Interfaces.EventArgs.MessageLoggedEventArgs> logger =
                (_, e) => log?.Invoke(e.Message);
            HandBrakeUtils.MessageLogged += logger;
            try
            {
                hb.Initialize(1, false);
                hb.EncodeProgress += (_, e) =>
                {
                    try
                    {
                        var frac = Math.Clamp(e.FractionComplete, 0, 1);
                        var fps = e.CurrentFrameRate;
                        var eta = e.EstimatedTimeLeft;
                        if (eta < TimeSpan.Zero || eta > TimeSpan.FromDays(1)) eta = TimeSpan.Zero;
                        onProgress?.Invoke(new JobProgress(frac, fps, 0, 0, eta));
                    }
                    catch { }
                };
                hb.EncodeCompleted += (_, e) => done.TrySetResult(e.Error);

                using var reg = ct.Register(() =>
                {
                    try { hb.StopEncode(); } catch { }
                    done.TrySetCanceled(ct);
                });

                hb.StartEncode(json);
                var error = await done.Task.ConfigureAwait(false);
                if (error != 0)
                {
                    throw new InvalidOperationException($"libhb 返回错误码 {error}（{DescribeError(error)}）");
                }
            }
            finally
            {
                HandBrakeUtils.MessageLogged -= logger;
            }
        }
        finally
        {
            if (hb is not null)
            {
                // libhb keeps its own worker threads alive for a moment after EncodeCompleted;
                // closing the handle immediately can take the whole process down.
                await Task.Delay(400).ConfigureAwait(false);
                try { hb.Dispose(); }
                catch (Exception ex) { log?.Invoke("libhb dispose failed: " + ex.Message); }
            }
            Gate.Release();
        }
    }

    private static string DescribeError(int code) => code switch
    {
        1 => "已取消",
        2 => "无有效输入",
        3 => "初始化失败",
        4 => "编码失败",
        _ => "未知错误",
    };
}
