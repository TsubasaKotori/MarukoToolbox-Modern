using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MarukoToolbox.Core;

public enum EncoderVendor
{
    Software,
    Nvidia,
    Intel,
    Amd,
}

/// <summary>Compatibility level between a video encoder and an output container format.</summary>
public enum EncoderCompatibility
{
    Supported,
    Warning,
    Unsupported,
}

/// <summary>Unified modern video encoder definition shared across FFmpeg primary engine and optional HandBrake.</summary>
public sealed record VideoEncoderInfo(
    string Id,
    string Label,
    string Codec,
    string PixelFormat,
    EncoderVendor Vendor,
    int BitDepth = 8,
    bool IsAv1 = false,
    bool IsVp9 = false,
    string? HandBrakeName = null)
{
    public bool Hardware => Vendor != EncoderVendor.Software;
}

public static class Encoders
{
    /// <summary>Classic MarukoToolbox 7mod x264 anime tuning string (used ONLY when user selects the classic anime preset).</summary>
    public const string ClassicAnimeX264Params =
        "ref=3:bframes=3:me=umh:min-keyint=1:scenecut=60:deblock=1,1:qcomp=0.5:psy-rd=0.3,0:aq-mode=2:aq-strength=0.8";

    public static readonly IReadOnlyList<VideoEncoderInfo> Catalog = new List<VideoEncoderInfo>
    {
        // ---- Software ----
        new("x264",         "x264 (H.264) 8bit",     "libx264",    "yuv420p",     EncoderVendor.Software, 8,  false, false, "x264"),
        new("x264_10bit",   "x264 (H.264) 10bit",    "libx264",    "yuv420p10le", EncoderVendor.Software, 10, false, false, "x264_10bit"),
        new("x265",         "x265 (HEVC) 8bit",      "libx265",    "yuv420p",     EncoderVendor.Software, 8,  false, false, "x265"),
        new("x265_10bit",   "x265 (HEVC) 10bit",     "libx265",    "yuv420p10le", EncoderVendor.Software, 10, false, false, "x265_10bit"),
        new("x265_12bit",   "x265 (HEVC) 12bit",     "libx265",    "yuv420p12le", EncoderVendor.Software, 12, false, false, "x265_12bit"),
        new("svt_av1",      "SVT-AV1 8bit",          "libsvtav1",  "yuv420p",     EncoderVendor.Software, 8,  true,  false, "svt_av1"),
        new("svt_av1_10bit","SVT-AV1 10bit",         "libsvtav1",  "yuv420p10le", EncoderVendor.Software, 10, true,  false, "svt_av1_10bit"),
        new("vp9",          "VP9 8bit",              "libvpx-vp9", "yuv420p",     EncoderVendor.Software, 8,  false, true,  "VP9"),
        new("vp9_10bit",    "VP9 10bit",             "libvpx-vp9", "yuv420p10le", EncoderVendor.Software, 10, false, true,  "VP9_10bit"),

        // ---- NVIDIA NVENC ----
        new("nvenc_h264",       "NVENC H.264",       "h264_nvenc", "yuv420p",     EncoderVendor.Nvidia, 8,  false, false, "nvenc_h264"),
        new("nvenc_h265",       "NVENC HEVC 8bit",   "hevc_nvenc", "yuv420p",     EncoderVendor.Nvidia, 8,  false, false, "nvenc_h265"),
        new("nvenc_h265_10bit", "NVENC HEVC 10bit",  "hevc_nvenc", "p010le",      EncoderVendor.Nvidia, 10, false, false, "nvenc_h265_10bit"),
        new("nvenc_av1",        "NVENC AV1 8bit",    "av1_nvenc",  "yuv420p",     EncoderVendor.Nvidia, 8,  true,  false, "nvenc_av1"),
        new("nvenc_av1_10bit",  "NVENC AV1 10bit",   "av1_nvenc",  "p010le",      EncoderVendor.Nvidia, 10, true,  false, null),

        // ---- Intel QSV ----
        new("qsv_h264",         "QSV H.264",         "h264_qsv",   "nv12",        EncoderVendor.Intel,  8,  false, false, null),
        new("qsv_h265",         "QSV HEVC 8bit",     "hevc_qsv",   "nv12",        EncoderVendor.Intel,  8,  false, false, null),
        new("qsv_h265_10bit",   "QSV HEVC 10bit",    "hevc_qsv",   "p010le",      EncoderVendor.Intel,  10, false, false, null),
        new("qsv_av1",          "QSV AV1 8bit",      "av1_qsv",    "nv12",        EncoderVendor.Intel,  8,  true,  false, null),
        new("qsv_av1_10bit",    "QSV AV1 10bit",     "av1_qsv",    "p010le",      EncoderVendor.Intel,  10, true,  false, null),

        // ---- AMD AMF ----
        new("amf_h264",         "AMF H.264",         "h264_amf",   "nv12",        EncoderVendor.Amd,    8,  false, false, null),
        new("amf_h265",         "AMF HEVC 8bit",     "hevc_amf",   "nv12",        EncoderVendor.Amd,    8,  false, false, null),
        new("amf_h265_10bit",   "AMF HEVC 10bit",    "hevc_amf",   "p010le",      EncoderVendor.Amd,    10, false, false, null),
        new("amf_av1",          "AMF AV1 8bit",      "av1_amf",    "nv12",        EncoderVendor.Amd,    8,  true,  false, null),
        new("amf_av1_10bit",    "AMF AV1 10bit",     "av1_amf",    "p010le",      EncoderVendor.Amd,    10, true,  false, null),
    };

    private static readonly object Gate = new();
    private static HashSet<string> _ffmpegCodecs = new(StringComparer.OrdinalIgnoreCase);
    private static HashSet<string> _verifiedHwIds = new(StringComparer.OrdinalIgnoreCase);
    private static bool _scanned;
    private static bool _hwProbed;
    private static string _ffmpegVersion = "";

    // Derived views (Usable / Labels) are read on every keystroke while building command previews;
    // cache them until the next scan publishes new capabilities.
    private static IReadOnlyList<VideoEncoderInfo>? _usableCache;
    private static IReadOnlyList<string>? _labelsCache;

    // Identity of the ffmpeg binary the last scan was run against (path + mtime + size).
    private static string _probeCacheKey = "";
    private static bool _probeCacheValid;

    private static readonly Dictionary<string, VideoEncoderInfo> ByName = BuildNameIndex();
    private static readonly Dictionary<string, VideoEncoderInfo> ById = BuildIdIndex();

    private static Dictionary<string, VideoEncoderInfo> BuildNameIndex()
    {
        var map = new Dictionary<string, VideoEncoderInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Catalog)
        {
            map.TryAdd(e.Id, e);
            map.TryAdd(e.Label, e);
            if (!string.IsNullOrEmpty(e.HandBrakeName)) map.TryAdd(e.HandBrakeName!, e);
        }
        return map;
    }

    private static Dictionary<string, VideoEncoderInfo> BuildIdIndex()
    {
        var map = new Dictionary<string, VideoEncoderInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Catalog) map.TryAdd(e.Id, e);
        return map;
    }

    private static void InvalidateDerivedLocked()
    {
        _usableCache = null;
        _labelsCache = null;
    }

    public static event EventHandler? CapabilitiesUpdated;

    public static bool IsScanned { get { lock (Gate) return _scanned; } }
    public static bool IsHardwareProbed { get { lock (Gate) return _hwProbed; } }
    public static string FfmpegVersion { get { lock (Gate) return _ffmpegVersion; } }

    /// <summary>
    /// Encoders usable right now: before async probe finishes, returns all software encoders so startup never blocks;
    /// once probed, returns available software encoders + hardware encoders verified on this GPU.
    /// </summary>
    public static IReadOnlyList<VideoEncoderInfo> Usable
    {
        get
        {
            lock (Gate)
            {
                if (_usableCache != null) return _usableCache;

                if (!_scanned)
                {
                    _usableCache = Catalog.Where(e => !e.Hardware).ToArray();
                    return _usableCache;
                }

                var list = new List<VideoEncoderInfo>();
                foreach (var e in Catalog)
                {
                    if (_ffmpegCodecs.Count > 0 && !_ffmpegCodecs.Contains(e.Codec))
                        continue;
                    if (e.Hardware && (!_hwProbed || !_verifiedHwIds.Contains(e.Id)))
                        continue;
                    list.Add(e);
                }
                if (list.Count == 0)
                    list.AddRange(Catalog.Where(e => !e.Hardware).Take(4));
                _usableCache = list.ToArray();
                return list;
            }
        }
    }

    public static IReadOnlyList<string> Labels
    {
        get
        {
            lock (Gate)
            {
                return _labelsCache ??= Usable.Select(e => e.Label).ToArray();
            }
        }
    }

    /// <summary>Returns the best verified hardware encoder for quick hardware presets, or null if none exist.</summary>
    public static VideoEncoderInfo? PreferredHardwareEncoder(string preference = "any")
    {
        var usable = Usable;
        string[] priority = preference.ToLowerInvariant() switch
        {
            "h264" => new[] { "nvenc_h264", "qsv_h264", "amf_h264", "nvenc_h265", "qsv_h265", "amf_h265" },
            "hevc10" => new[] { "nvenc_h265_10bit", "qsv_h265_10bit", "amf_h265_10bit", "nvenc_h265", "qsv_h265", "amf_h265", "nvenc_h264", "qsv_h264", "amf_h264" },
            "av1" => new[] { "nvenc_av1_10bit", "qsv_av1_10bit", "amf_av1_10bit", "nvenc_av1", "qsv_av1", "amf_av1", "nvenc_h265_10bit", "qsv_h265_10bit", "amf_h265_10bit", "amf_h265" },
            _ => new[] { "nvenc_h265", "qsv_h265", "amf_h265", "nvenc_h264", "qsv_h264", "amf_h264" },
        };
        foreach (var id in priority)
        {
            var hit = usable.FirstOrDefault(e => e.Id == id);
            if (hit != null) return hit;
        }
        return usable.FirstOrDefault(e => e.Hardware);
    }

    /// <summary>Resolves any current label, ID, HandBrake name, or legacy label into a <see cref="VideoEncoderInfo"/>.</summary>
    public static VideoEncoderInfo Resolve(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return Catalog[0];
        var k = key.Trim();

        // Exact Id, Label, Codec, or HandBrake name match
        if (ByName.TryGetValue(k, out var hit)) return hit;

        // Legacy labels from older builds
        var lower = k.ToLowerInvariant();
        if (lower.Contains("nvenc") && lower.Contains("av1")) return FindById(lower.Contains("10") ? "nvenc_av1_10bit" : "nvenc_av1");
        if (lower.Contains("nvenc") && (lower.Contains("hevc") || lower.Contains("265"))) return FindById(lower.Contains("10") ? "nvenc_h265_10bit" : "nvenc_h265");
        if (lower.Contains("nvenc")) return FindById("nvenc_h264");
        if (lower.Contains("qsv") && lower.Contains("av1")) return FindById(lower.Contains("10") ? "qsv_av1_10bit" : "qsv_av1");
        if (lower.Contains("qsv") && (lower.Contains("hevc") || lower.Contains("265"))) return FindById(lower.Contains("10") ? "qsv_h265_10bit" : "qsv_h265");
        if (lower.Contains("qsv")) return FindById("qsv_h264");
        if (lower.Contains("amf") && lower.Contains("av1")) return FindById(lower.Contains("10") ? "amf_av1_10bit" : "amf_av1");
        if (lower.Contains("amf") && (lower.Contains("hevc") || lower.Contains("265"))) return FindById(lower.Contains("10") ? "amf_h265_10bit" : "amf_h265");
        if (lower.Contains("amf")) return FindById("amf_h264");
        if (lower.Contains("svt") || lower.Contains("av1")) return FindById(lower.Contains("10") ? "svt_av1_10bit" : "svt_av1");
        if (lower.Contains("vp9") || lower.Contains("vpx")) return FindById(lower.Contains("10") ? "vp9_10bit" : "vp9");
        if (lower.Contains("265") || lower.Contains("hevc"))
        {
            if (lower.Contains("12")) return FindById("x265_12bit");
            if (lower.Contains("10")) return FindById("x265_10bit");
            return FindById("x265");
        }
        if (lower.Contains("10bit") || lower.Contains("10-bit")) return FindById("x264_10bit");
        return Catalog[0];
    }

    public static VideoEncoderInfo FindById(string id) =>
        ById.TryGetValue(id ?? "", out var hit) ? hit : Catalog[0];

    /// <summary>Parses `ffmpeg -hide_banner -encoders` output into video encoder codec names.</summary>
    public static HashSet<string> ParseEncoderList(string text)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(text)) return names;
        foreach (var raw in text.Split('\n'))
        {
            var t = raw.Trim();
            if (t.Length < 8 || t[0] != 'V') continue;
            // Format: " V..... libx264  description"
            var parts = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0].Length == 6)
                names.Add(parts[1]);
        }
        return names;
    }

    /// <summary>
    /// Non-blocking background scan: parses available codecs from ffmpeg and performs a fast 1-frame
    /// real smoke test for each candidate hardware encoder so only truly working GPU encoders appear.
    /// </summary>
    private static readonly SemaphoreSlim ScanGate = new(1, 1);

    public static async Task ScanAsync(bool force = false, CancellationToken ct = default)
    {
        // Single-flight: concurrent callers (startup probe, download refresh, page reload) wait for the
        // in-flight scan instead of spawning a second full ffmpeg probe wave.
        await ScanGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ScanCoreAsync(force, ct).ConfigureAwait(false);
        }
        finally
        {
            ScanGate.Release();
        }
    }

    private static async Task ScanCoreAsync(bool force, CancellationToken ct)
    {
        if (!Tools.HasFfmpeg)
        {
            lock (Gate)
            {
                _ffmpegCodecs.Clear();
                _verifiedHwIds.Clear();
                _ffmpegVersion = "";
                _scanned = true;
                _hwProbed = true;
                _probeCacheKey = "";
                _probeCacheValid = false;
                InvalidateDerivedLocked();
            }
            CapabilitiesUpdated?.Invoke(null, EventArgs.Empty);
            return;
        }

        var exe = Tools.Ffmpeg;
        var probeKey = FfmpegSignature(exe);
        lock (Gate)
        {
            // The cached result is only valid for the exact ffmpeg binary it was measured against;
            // swapping ffmpeg.exe at the same path invalidates it.
            if (_scanned && _hwProbed && _probeCacheValid && _probeCacheKey == probeKey && !force) return;
        }

        string versionLine = "";
        HashSet<string> codecs = new(StringComparer.OrdinalIgnoreCase);

        try
        {
            var (vCode, vOut, _) = await Runner.CaptureAsync(exe, new[] { "-hide_banner", "-version" }, ct, 4000).ConfigureAwait(false);
            if (vCode == 0)
                versionLine = vOut.Split('\n').FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? "";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }

        try
        {
            var (eCode, eOut, _) = await Runner.CaptureAsync(exe, new[] { "-hide_banner", "-encoders" }, ct, 5000).ConfigureAwait(false);
            if (eCode == 0) codecs = ParseEncoderList(eOut);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }

        // Publish software encoders right away before waiting on hardware probes
        lock (Gate)
        {
            _ffmpegVersion = versionLine;
            _ffmpegCodecs = codecs;
            _scanned = true;
            _hwProbed = false;
            InvalidateDerivedLocked();
        }

        // Hardware probes are the slow part of a scan: each one starts ffmpeg and initializes the GPU
        // driver. Gate every vendor on one H.264 probe (the baseline encoder all its GPUs support),
        // then only probe the remaining codecs/bit depths of vendors that actually came up. This
        // turns the old 15-candidate wave into at most 5-7 probes on a typical single-GPU machine.
        var candidates = Catalog.Where(e => e.Hardware && (codecs.Count == 0 || codecs.Contains(e.Codec))).ToList();
        var verified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (candidates.Count > 0)
        {
            using var sem = new SemaphoreSlim(2, 2);

            async Task<bool> ProbeAsync(VideoEncoderInfo enc, int timeoutMs = 2500)
            {
                await sem.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    var args = new List<string>
                    {
                        "-hide_banner", "-loglevel", "error", "-nostdin",
                        "-f", "lavfi", "-i", "color=c=black:s=256x144:d=0.04:r=25",
                        "-frames:v", "1",
                        "-c:v", enc.Codec,
                        "-pix_fmt", enc.PixelFormat,
                        "-f", "null", "-"
                    };
                    var (code, _, _) = await Runner.CaptureAsync(exe, args, ct, timeoutMs).ConfigureAwait(false);
                    return code == 0;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { return false; }
                finally { sem.Release(); }
            }

            var vendors = candidates
                .GroupBy(e => e.Vendor)
                .Select(g => new { Vendor = g.Key, Items = g.ToList() })
                .ToList();
            var gates = vendors.Select(v => new
            {
                v.Items,
                Gate = v.Items.FirstOrDefault(e => e.BitDepth == 8 && e.Codec.StartsWith("h264", StringComparison.OrdinalIgnoreCase)) ?? v.Items[0],
            }).ToList();
            // Give the first vendor gate probe a slightly wider budget to tolerate dGPU D3cold wake-up.
            var gateTasks = gates.Select(g => ProbeAsync(g.Gate, 3000)).ToList();
            await Task.WhenAll(gateTasks).ConfigureAwait(false);

            var rest = new List<VideoEncoderInfo>();
            for (int i = 0; i < gates.Count; i++)
            {
                if (!gateTasks[i].Result) continue;
                lock (verified) verified.Add(gates[i].Gate.Id);
                foreach (var e in gates[i].Items)
                {
                    if (!ReferenceEquals(e, gates[i].Gate)) rest.Add(e);
                }
            }
            await Task.WhenAll(rest.Select(async enc =>
            {
                if (await ProbeAsync(enc, 2000).ConfigureAwait(false))
                {
                    lock (verified) verified.Add(enc.Id);
                }
            })).ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();

        lock (Gate)
        {
            _verifiedHwIds = verified;
            _hwProbed = true;
            if (codecs.Count > 0)
            {
                _probeCacheKey = probeKey;
                _probeCacheValid = true;
            }
            else
            {
                _probeCacheKey = "";
                _probeCacheValid = false;
            }
            InvalidateDerivedLocked();
        }

        CapabilitiesUpdated?.Invoke(null, EventArgs.Empty);
    }

    private static string FfmpegSignature(string exe)
    {
        try
        {
            var info = new System.IO.FileInfo(exe);
            return info.Exists ? $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}" : exe;
        }
        catch
        {
            return exe;
        }
    }

    /// <summary>Maps generic speed preset ("ultrafast".."placebo") to the target encoder's native speed parameter.</summary>
    public static string MapSpeed(VideoEncoderInfo enc, string speed)
    {
        var s = (speed ?? "medium").Trim().ToLowerInvariant();
        return enc.Codec switch
        {
            "libsvtav1" => s switch
            {
                "ultrafast" => "12",
                "superfast" => "11",
                "veryfast" => "10",
                "faster" => "9",
                "fast" => "8",
                "medium" => "6",
                "slow" => "5",
                "slower" => "4",
                "veryslow" => "3",
                "placebo" => "2",
                _ => "6",
            },
            "libvpx-vp9" => s switch
            {
                "ultrafast" or "superfast" => "5",
                "veryfast" => "4",
                "faster" or "fast" => "3",
                "medium" => "2",
                "slow" or "slower" => "1",
                "veryslow" or "placebo" => "0",
                _ => "2",
            },
            "h264_nvenc" or "hevc_nvenc" or "av1_nvenc" => s switch
            {
                "ultrafast" => "p1",
                "superfast" => "p2",
                "veryfast" or "faster" => "p3",
                "fast" => "p4",
                "medium" => "p5",
                "slow" or "slower" => "p6",
                "veryslow" or "placebo" => "p7",
                _ => "p5",
            },
            "h264_qsv" or "hevc_qsv" or "av1_qsv" => s switch
            {
                "ultrafast" or "superfast" or "veryfast" => "veryfast",
                "faster" => "faster",
                "fast" => "fast",
                "medium" => "medium",
                "slow" => "slow",
                "slower" => "slower",
                "veryslow" or "placebo" => "veryslow",
                _ => "medium",
            },
            "h264_amf" or "hevc_amf" or "av1_amf" => s switch
            {
                "ultrafast" or "superfast" or "veryfast" or "faster" or "fast" => "speed",
                "slow" or "slower" or "veryslow" or "placebo" => "quality",
                _ => "balanced",
            },
            _ => s,
        };
    }

    /// <summary>Produces a short hardware capability summary string for Help/Diagnostics.</summary>
    public static string HardwareSummary()
    {
        var usable = Usable;
        var nv = usable.Where(e => e.Vendor == EncoderVendor.Nvidia).Select(e => e.Label).ToArray();
        var qsv = usable.Where(e => e.Vendor == EncoderVendor.Intel).Select(e => e.Label).ToArray();
        var amf = usable.Where(e => e.Vendor == EncoderVendor.Amd).Select(e => e.Label).ToArray();
        var parts = new List<string>();
        if (nv.Length > 0) parts.Add("NVIDIA: " + string.Join(", ", nv));
        if (qsv.Length > 0) parts.Add("Intel QSV: " + string.Join(", ", qsv));
        if (amf.Length > 0) parts.Add("AMD AMF: " + string.Join(", ", amf));
        if (parts.Count == 0)
            return IsHardwareProbed ? L.T("未检测到可用硬件编码器（将使用软件编码）") : L.T("正在后台探测硬件编码器…");
        return string.Join(" | ", parts);
    }

    /// <summary>Evaluates encoder/container compatibility for either FFmpeg or HandBrake.</summary>
    public static EncoderCompatibility GetCompatibility(string? encoderKey, string? container, string engine = "ffmpeg")
    {
        var enc = Resolve(encoderKey);
        var c = (container ?? "mp4").Trim().ToLowerInvariant();
        bool isHandBrake = string.Equals(engine, "handbrake", StringComparison.OrdinalIgnoreCase);

        if (isHandBrake && c == "mov")
            return EncoderCompatibility.Unsupported;

        return c switch
        {
            "mkv" => EncoderCompatibility.Supported,
            "webm" => enc.IsVp9 || enc.IsAv1
                ? EncoderCompatibility.Supported
                : EncoderCompatibility.Unsupported,
            "mp4" => enc.IsVp9
                ? EncoderCompatibility.Unsupported
                : enc.Id is "x264_10bit" or "x265_12bit"
                    ? EncoderCompatibility.Warning
                    : EncoderCompatibility.Supported,
            "mov" => enc.IsVp9 || enc.IsAv1
                ? EncoderCompatibility.Unsupported
                : enc.Id is "x264_10bit" or "x265_12bit"
                    ? EncoderCompatibility.Warning
                    : EncoderCompatibility.Supported,
            _ => EncoderCompatibility.Supported,
        };
    }

    public static string[] SupportedContainersFor(string? encoderKey, string engine = "ffmpeg")
    {
        var containers = string.Equals(engine, "handbrake", StringComparison.OrdinalIgnoreCase)
            ? HbCatalog.Containers
            : Cmd.Containers;
        return containers.Where(c => GetCompatibility(encoderKey, c, engine) != EncoderCompatibility.Unsupported).ToArray();
    }

    public static string PreferredContainerFor(string? encoderKey, string engine = "ffmpeg")
    {
        var enc = Resolve(encoderKey);
        if (GetCompatibility(enc.Id, "mp4", engine) == EncoderCompatibility.Supported) return "mp4";
        return "mkv";
    }

    public static string? CompatibilityTip(string? encoderKey, string? container, bool forContainerOption, string engine = "ffmpeg")
    {
        var enc = Resolve(encoderKey);
        var c = (container ?? "mp4").Trim().ToLowerInvariant();
        var level = GetCompatibility(enc.Id, c, engine);
        if (level == EncoderCompatibility.Supported) return null;

        bool isHandBrake = string.Equals(engine, "handbrake", StringComparison.OrdinalIgnoreCase);
        if (isHandBrake && c == "mov")
        {
            return L.IsEnglish
                ? "HandBrake engine does not support the mov container. Use mp4 / mkv / webm, or switch to FFmpeg."
                : "HandBrake 引擎不支持 mov 容器，可选 mp4 / mkv / webm，或切换为 FFmpeg 引擎。";
        }

        if (level == EncoderCompatibility.Warning)
        {
            return L.IsEnglish
                ? $"Container {c} with {enc.Label} is not recommended due to player or spec limitations. Consider using mkv."
                : $"容器 {c} 与编码器 {enc.Label} 视播放器/标准限制而不建议使用，推荐改用 mkv 容器。";
        }

        var supportedContainers = string.Join(" / ", SupportedContainersFor(enc.Id, engine));
        if (forContainerOption)
        {
            return L.IsEnglish
                ? $"Container {c} does not support the current encoder {enc.Label} (unsupported by spec or likely to fail). Supported containers: {supportedContainers}."
                : $"容器 {c} 与当前编码器 {enc.Label} 不支持（标准/常规不支持或极易报错）。当前编码器可选容器：{supportedContainers}。";
        }

        return L.IsEnglish
            ? $"Current container {c} does not support {enc.Label} (unsupported by spec or likely to fail). Supported containers for this encoder: {supportedContainers}."
            : $"当前容器 {c} 与编码器 {enc.Label} 不支持（标准/常规不支持或极易报错）。该编码器可选容器：{supportedContainers}。";
    }
}
