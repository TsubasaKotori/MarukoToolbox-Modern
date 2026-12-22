using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MarukoToolbox.Core;

/// <summary>One selectable HandBrake video encoder (optional engine metadata).</summary>
public sealed record HbEncoder(string Label, string Name, bool Hardware = false, bool IsAv1 = false);

/// <summary>Compatibility level between a video encoder and a container format.</summary>
public enum HbCompatibility { Supported, Warning, Unsupported }

public static class HbCatalog
{
    public const string ExeName = "HandBrakeCLI.exe";

    public static string Exe => Tools.HandBrakeCli;
    public static bool Available => Tools.HasHandBrakeCli;

    /// <summary>Encoders exposed by the optional HandBrake engine (HandBrake 1.11 names).</summary>
    public static readonly HbEncoder[] Encoders =
    {
        new("x264 (H.264) 8bit", "x264"),
        new("x264 (H.264) 10bit", "x264_10bit"),
        new("x265 (HEVC) 8bit", "x265"),
        new("x265 (HEVC) 10bit", "x265_10bit"),
        new("x265 (HEVC) 12bit", "x265_12bit"),
        new("SVT-AV1 8bit", "svt_av1", false, true),
        new("SVT-AV1 10bit", "svt_av1_10bit", false, true),
        new("NVENC H.264", "nvenc_h264", true),
        new("NVENC HEVC 8bit", "nvenc_h265", true),
        new("NVENC HEVC 10bit", "nvenc_h265_10bit", true),
        new("NVENC AV1 8bit", "nvenc_av1", true, true),
        new("VP9 8bit", "VP9"),
        new("VP9 10bit", "VP9_10bit"),
    };

    public static string[] EncoderLabels => Encoders.Select(e => e.Label).ToArray();
    public static readonly string[] Speeds = Cmd.Speeds;
    public static readonly string[] Containers = { "mp4", "mkv", "webm" };
    public static readonly string[] AudioModes = Cmd.VideoAudioModes;
    public static readonly string[] SubtitleModes = Cmd.SubtitleModes;
    public static readonly string[] FpsModes = Cmd.CommonFps;

    public static void Refresh() => Tools.Refresh();

    public static HbEncoder EncoderByName(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return Encoders[0];
        var hit = Encoders.FirstOrDefault(e => string.Equals(e.Label, label, StringComparison.OrdinalIgnoreCase))
               ?? Encoders.FirstOrDefault(e => string.Equals(e.Name, label, StringComparison.OrdinalIgnoreCase));
        if (hit != null) return hit;

        // Bridge from unified Encoders catalog
        var unified = Core.Encoders.Resolve(label);
        if (!string.IsNullOrEmpty(unified.HandBrakeName))
        {
            var hb = Encoders.FirstOrDefault(e => string.Equals(e.Name, unified.HandBrakeName, StringComparison.OrdinalIgnoreCase));
            if (hb != null) return hb;
        }
        return Encoders[0];
    }

    public static HbCompatibility GetCompatibility(string? encoderLabelOrName, string? container) =>
        (HbCompatibility)Core.Encoders.GetCompatibility(encoderLabelOrName, container, "handbrake");

    public static string[] SupportedContainersFor(string? encoderLabelOrName) =>
        Core.Encoders.SupportedContainersFor(encoderLabelOrName, "handbrake");

    public static string PreferredContainerFor(string? encoderLabelOrName) =>
        Core.Encoders.PreferredContainerFor(encoderLabelOrName, "handbrake");

    public static string? CompatibilityTip(string? encoderLabelOrName, string? container, bool forContainerOption) =>
        Core.Encoders.CompatibilityTip(encoderLabelOrName, container, forContainerOption, "handbrake");
}
