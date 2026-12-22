using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace MarukoToolbox.Core;

/// <summary>
/// One selectable video encoder. The list keeps the labels of the original 小丸工具箱
/// (x264_64-8bit.exe ...) next to modern ffmpeg encoders, and maps every label onto an
/// ffmpeg encoder + pixel format so the whole app only needs ffmpeg installed.
/// </summary>
public sealed class VideoEncoderInfo
{
    public string Label = "";
    public string Codec = "libx264";
    /// <summary>Pixel format; null means "leave ffmpeg's default".</summary>
    public string? PixelFormat = "yuv420p";
    /// <summary>x264 / x265 style private parameter option, if the encoder understands one.</summary>
    public string? ParamsOption;
    public string Params = "";
    /// <summary>Arguments used instead of -preset/-crf for encoders with a different rate control.</summary>
    public string[] CustomRateArgs = Array.Empty<string>();
    public bool Hardware;
    public bool IsAv1;
}

public static class Encoders
{
    /// <summary>The x264 option string of the original toolbox (7mod build defaults).</summary>
    public const string X264Params =
        "ref=3:bframes=3:me=umh:min-keyint=1:scenecut=60:deblock=1,1:qcomp=0.5:psy-rd=0.3,0:aq-mode=2:aq-strength=0.8";

    public const string X265Params =
        "ref=3:bframes=3:me=umh:min-keyint=1:scenecut=60:deblock=1,1:qcomp=0.5:psy-rd=0.3,0:aq-mode=2:aq-strength=0.8";

    private static readonly List<VideoEncoderInfo> All = new()
    {
        // ---- modern ffmpeg encoders -------------------------------------------------
        new VideoEncoderInfo { Label = "x264 (H.264) 8bit", Codec = "libx264", PixelFormat = "yuv420p", ParamsOption = "-x264-params", Params = X264Params },
        new VideoEncoderInfo { Label = "x264 (H.264) 10bit", Codec = "libx264", PixelFormat = "yuv420p10le", ParamsOption = "-x264-params", Params = X264Params },
        new VideoEncoderInfo { Label = "x265 (HEVC) 8bit", Codec = "libx265", PixelFormat = "yuv420p", ParamsOption = "-x265-params", Params = X265Params },
        new VideoEncoderInfo { Label = "x265 (HEVC) 10bit", Codec = "libx265", PixelFormat = "yuv420p10le", ParamsOption = "-x265-params", Params = X265Params },
        new VideoEncoderInfo { Label = "x265 (HEVC) 12bit", Codec = "libx265", PixelFormat = "yuv420p12le", ParamsOption = "-x265-params", Params = X265Params },
        new VideoEncoderInfo { Label = "SVT-AV1 (AV1)", Codec = "libsvtav1", PixelFormat = "yuv420p", IsAv1 = true },
        new VideoEncoderInfo { Label = "AOM AV1", Codec = "libaom-av1", PixelFormat = "yuv420p", IsAv1 = true },
        new VideoEncoderInfo { Label = "VP9 (libvpx)", Codec = "libvpx-vp9", PixelFormat = "yuv420p" },
        new VideoEncoderInfo { Label = "H.264 NVENC (N卡硬件)", Codec = "h264_nvenc", PixelFormat = "yuv420p", Hardware = true },
        new VideoEncoderInfo { Label = "HEVC NVENC (N卡硬件)", Codec = "hevc_nvenc", PixelFormat = "yuv420p", Hardware = true },
        new VideoEncoderInfo { Label = "AV1 NVENC (N卡硬件)", Codec = "av1_nvenc", PixelFormat = "yuv420p", Hardware = true, IsAv1 = true },

        // ---- original toolbox labels (kept for familiarity) ------------------------
        new VideoEncoderInfo { Label = "x264_64-8bit.exe", Codec = "libx264", PixelFormat = "yuv420p", ParamsOption = "-x264-params", Params = X264Params },
        new VideoEncoderInfo { Label = "x264_32-8bit.exe", Codec = "libx264", PixelFormat = "yuv420p", ParamsOption = "-x264-params", Params = X264Params },
        new VideoEncoderInfo { Label = "x264_64-10bit.exe", Codec = "libx264", PixelFormat = "yuv420p10le", ParamsOption = "-x264-params", Params = X264Params },
        new VideoEncoderInfo { Label = "x264_32-10bit.exe", Codec = "libx264", PixelFormat = "yuv420p10le", ParamsOption = "-x264-params", Params = X264Params },
        new VideoEncoderInfo { Label = "x265_64-8bit[gcc].exe", Codec = "libx265", PixelFormat = "yuv420p", ParamsOption = "-x265-params", Params = X265Params },
        new VideoEncoderInfo { Label = "x265-8bit[gcc].exe", Codec = "libx265", PixelFormat = "yuv420p", ParamsOption = "-x265-params", Params = X265Params },
        new VideoEncoderInfo { Label = "x265_64-10bit[gcc].exe", Codec = "libx265", PixelFormat = "yuv420p10le", ParamsOption = "-x265-params", Params = X265Params },
        new VideoEncoderInfo { Label = "x265_64-12bit[gcc].exe", Codec = "libx265", PixelFormat = "yuv420p12le", ParamsOption = "-x265-params", Params = X265Params },
    };

    private static HashSet<string> _available = new(StringComparer.OrdinalIgnoreCase);
    private static List<VideoEncoderInfo> _usable = new();
    private static bool _scanned;

    /// <summary>Labels that the installed ffmpeg can actually encode with.</summary>
    public static IReadOnlyList<VideoEncoderInfo> Usable
    {
        get
        {
            if (!_scanned) Scan();
            return _usable;
        }
    }

    public static IReadOnlyList<string> Labels =>
        Usable.Select(e => e.Label).ToArray();

    public static VideoEncoderInfo Resolve(string? label)
    {
        if (!_scanned) Scan();
        var hit = _usable.FirstOrDefault(e => e.Label == label);
        if (hit != null) return hit;
        // Labels saved by an older build ("x264" / "x265") still work.
        if (label != null && label.StartsWith("x265", StringComparison.OrdinalIgnoreCase))
            return _usable.FirstOrDefault(e => e.Codec == "libx265") ?? Fallback("libx265");
        return _usable.FirstOrDefault(e => e.Codec == "libx264") ?? Fallback("libx264");
    }

    private static VideoEncoderInfo Fallback(string codec) =>
        All.First(e => e.Codec == codec && e.PixelFormat == "yuv420p");

    /// <summary>Reads `ffmpeg -encoders` once and keeps only encoders that exist in this build.</summary>
    public static void Scan(bool force = false)
    {
        if (_scanned && !force) return;
        _scanned = true;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!string.IsNullOrEmpty(Tools.Ffmpeg) && System.IO.File.Exists(Tools.Ffmpeg))
            {
                var psi = new System.Diagnostics.ProcessStartInfo(Tools.Ffmpeg, "-hide_banner -encoders")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using var p = System.Diagnostics.Process.Start(psi);
                if (p != null)
                {
                    var text = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(4000);
                    foreach (var line in text.Split('\n'))
                    {
                        var t = line.Trim();
                        if (t.Length < 8 || t[0] != 'V') continue;
                        var parts = t.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 2) names.Add(parts[1]);
                    }
                }
            }
        }
        catch { }

        // Some builds hide hardware encoders from -encoders; probe them explicitly.
        foreach (var hw in new[] { "h264_nvenc", "hevc_nvenc", "av1_nvenc" })
            if (!names.Contains(hw)) names.Remove(hw);

        if (names.Count > 0) _available = names;

        var usable = new List<VideoEncoderInfo>();
        foreach (var e in All)
        {
            if (_available.Count == 0 || _available.Contains(e.Codec)) usable.Add(e);
        }
        // Always keep at least the two classic ones so the combo is never empty.
        if (usable.Count == 0) usable.AddRange(All.Take(2));
        _usable = usable;
    }
}
