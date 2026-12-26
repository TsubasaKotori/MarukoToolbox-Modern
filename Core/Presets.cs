using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace MarukoToolbox.Core;

/// <summary>Snapshot of current VideoPage encoding parameters used to match/invalidate presets accurately.</summary>
public readonly record struct PresetSnapshot(
    string Engine,
    string EncoderId,
    string Speed,
    string RateMode,
    double Quality,
    int Bitrate,
    double TargetSizeMb,
    string Container,
    bool KeepFps,
    string FpsText,
    bool KeepResolution,
    int Width,
    int Height,
    string AudioMode,
    int AudioBitrate,
    bool HdrToSdr,
    bool Deinterlace,
    string ExtraVideoParams = "");

public sealed class EncodingPreset
{
    public string Name { get; set; } = "";
    public string NameEn { get; set; } = "";
    public string Category { get; set; } = "自定义预设";
    public string Description { get; set; } = "";
    public string DescriptionEn { get; set; } = "";
    public string IconGlyph { get; set; } = "\uE734"; // Star
    public bool BuiltIn { get; set; }

    public string Engine { get; set; } = "ffmpeg"; // ffmpeg | handbrake
    public string EncoderId { get; set; } = "x264";
    public string Speed { get; set; } = "medium";
    public string RateMode { get; set; } = "quality"; // quality | bitrate | twopass | targetsize
    public double Quality { get; set; } = 22;
    public int Bitrate { get; set; } = 2500;
    public double TargetSizeMb { get; set; } = 25;
    public string Container { get; set; } = "mp4";

    public bool KeepFps { get; set; } = true;
    public string FpsText { get; set; } = "30";

    public bool KeepResolution { get; set; } = true;
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;

    public string AudioMode { get; set; } = "压制音频 (AAC)";
    public int AudioBitrate { get; set; } = 160;
    public bool HdrToSdr { get; set; }
    public bool Deinterlace { get; set; }
    public string ExtraVideoParams { get; set; } = "";

    public string DisplayName => L.IsEnglish && !string.IsNullOrWhiteSpace(NameEn) ? NameEn : Name;
    public string DisplayDescription => L.IsEnglish && !string.IsNullOrWhiteSpace(DescriptionEn) ? DescriptionEn : Description;

    /// <summary>Resolves virtual hardware IDs (auto_hw_*) to the best verified encoder on this machine.</summary>
    public VideoEncoderInfo ResolveEncoder() => EncoderId.ToLowerInvariant() switch
    {
        "auto_hw_h264" => Encoders.PreferredHardwareEncoder("h264") ?? Encoders.FindById("x264"),
        "auto_hw_hevc10" => Encoders.PreferredHardwareEncoder("hevc10") ?? Encoders.FindById("x265_10bit"),
        "auto_hw_av1" => Encoders.PreferredHardwareEncoder("av1") ?? Encoders.FindById("svt_av1_10bit"),
        "auto_hw" => Encoders.PreferredHardwareEncoder("any") ?? Encoders.FindById("x264"),
        _ => Encoders.Resolve(EncoderId),
    };

    /// <summary>Compact technical tags shown as badges in the preset card and flyout.</summary>
    public IReadOnlyList<string> SpecTags()
    {
        var tags = new List<string>(5);
        var enc = ResolveEncoder();
        tags.Add(ShortEncoderName(enc));

        tags.Add(RateMode switch
        {
            "bitrate" => $"{Bitrate}k",
            "twopass" => $"2Pass {Bitrate}k",
            "targetsize" => $"≤{TargetSizeMb:0.#}MB",
            _ => (enc.Hardware ? "CQ " : "CRF ") + Quality.ToString("0.#", CultureInfo.InvariantCulture),
        });

        if (!KeepResolution && Width > 0 && Height > 0)
            tags.Add(Height == 1080 && Width == 1920 ? "1080p" : Height == 720 && Width == 1280 ? "720p" : $"{Width}×{Height}");

        if (!KeepFps && !string.IsNullOrWhiteSpace(FpsText))
            tags.Add(FpsText + "fps");

        if (HdrToSdr) tags.Add("HDR→SDR");
        if (Deinterlace) tags.Add("Deint");

        tags.Add(Container.ToUpperInvariant());

        var am = Cmd.VideoJob.NormalizeAudioMode(AudioMode);
        tags.Add(am switch
        {
            "copy" => L.T("原音轨"),
            "none" => L.T("静音"),
            "flac" => "FLAC",
            "opus" => $"Opus {AudioBitrate}k",
            _ => $"AAC {AudioBitrate}k",
        });

        return tags;
    }

    public string SpecSummary() => string.Join(" · ", SpecTags());

    /// <summary>Compact 3-token specification readout for the flyout right column (no redundancy with title).</summary>
    public string FlyoutSpecText() => string.Join(" · ", SpecTags().Take(3));

    /// <summary>True only when every encoding parameter in <paramref name="snap"/> matches this preset exactly.</summary>
    public bool Matches(PresetSnapshot snap)
    {
        if (!string.Equals(snap.Engine, Engine, StringComparison.OrdinalIgnoreCase)) return false;

        var expectedEnc = ResolveEncoder();
        var actualEnc = Encoders.Resolve(snap.EncoderId);
        if (!string.Equals(actualEnc.Id, expectedEnc.Id, StringComparison.OrdinalIgnoreCase)) return false;

        if (!string.Equals(snap.Speed, Speed, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(snap.Container, Container, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(snap.RateMode, RateMode, StringComparison.OrdinalIgnoreCase)) return false;

        switch ((RateMode ?? "quality").Trim().ToLowerInvariant())
        {
            case "quality":
                if (Math.Abs(snap.Quality - Quality) > 0.01) return false;
                break;
            case "bitrate":
            case "twopass":
                if (snap.Bitrate != Bitrate) return false;
                break;
            case "targetsize":
                if (Math.Abs(snap.TargetSizeMb - TargetSizeMb) > 0.01) return false;
                break;
        }

        if (snap.KeepFps != KeepFps) return false;
        if (!KeepFps)
        {
            var a = Cmd.NormalizeFpsExpr(snap.FpsText);
            var b = Cmd.NormalizeFpsExpr(FpsText);
            if (!string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return false;
        }

        if (snap.KeepResolution != KeepResolution) return false;
        if (!KeepResolution && (snap.Width != Width || snap.Height != Height)) return false;

        var amExpected = Cmd.VideoJob.NormalizeAudioMode(AudioMode);
        var amActual = Cmd.VideoJob.NormalizeAudioMode(snap.AudioMode);
        if (!string.Equals(amActual, amExpected, StringComparison.OrdinalIgnoreCase)) return false;
        if (amExpected is "aac" or "opus" && snap.AudioBitrate != AudioBitrate) return false;

        if (snap.HdrToSdr != HdrToSdr) return false;
        if (snap.Deinterlace != Deinterlace) return false;
        if (!string.Equals((snap.ExtraVideoParams ?? "").Trim(), (ExtraVideoParams ?? "").Trim(), StringComparison.Ordinal))
            return false;

        return true;
    }

    private static string ShortEncoderName(VideoEncoderInfo enc) => enc.Id switch
    {
        "x264" => "x264",
        "x264_10bit" => "x264 10bit",
        "x265" => "x265",
        "x265_10bit" => "x265 10bit",
        "x265_12bit" => "x265 12bit",
        "svt_av1" => "SVT-AV1",
        "svt_av1_10bit" => "SVT-AV1 10bit",
        "vp9" => "VP9",
        "vp9_10bit" => "VP9 10bit",
        "nvenc_h264" => "NVENC H.264",
        "nvenc_h265" => "NVENC HEVC",
        "nvenc_h265_10bit" => "NVENC HEVC 10bit",
        "nvenc_av1" => "NVENC AV1",
        "nvenc_av1_10bit" => "NVENC AV1 10bit",
        "qsv_h264" => "QSV H.264",
        "qsv_h265" => "QSV HEVC",
        "qsv_h265_10bit" => "QSV HEVC 10bit",
        "qsv_av1" => "QSV AV1",
        "qsv_av1_10bit" => "QSV AV1 10bit",
        "amf_h264" => "AMF H.264",
        "amf_h265" => "AMF HEVC",
        "amf_h265_10bit" => "AMF HEVC 10bit",
        "amf_av1" => "AMF AV1",
        "amf_av1_10bit" => "AMF AV1 10bit",
        _ => enc.Id,
    };
}

/// <summary>Built-in categorized MarukoToolbox presets + user custom preset persistence.</summary>
public static class Presets
{
    public static readonly string[] CategoryOrder = { "常用", "硬件加速", "专项", "自定义预设" };

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static string CustomPresetsPath => Path.Combine(AppPaths.DataDir, "presets.json");

    public static IReadOnlyList<EncodingPreset> BuiltIns { get; } = new List<EncodingPreset>
    {
        // ---- 常用 ----
        new()
        {
            Name = "日常通用",
            NameEn = "General Balanced",
            Category = "常用",
            Description = "兼顾画质、体积与播放器兼容性",
            DescriptionEn = "Balanced quality, size, and playback compatibility",
            IconGlyph = "\uE714", // Video
            BuiltIn = true,
            EncoderId = "x264",
            Speed = "medium",
            RateMode = "quality",
            Quality = 22,
            Container = "mp4",
            AudioMode = "压制音频 (AAC)",
            AudioBitrate = 160,
        },
        new()
        {
            Name = "高画质投稿",
            NameEn = "High-Quality Upload",
            Category = "常用",
            Description = "高码率投稿，减少暗部色带",
            DescriptionEn = "High-bitrate upload with reduced dark banding",
            IconGlyph = "\uE734", // FavoriteStar
            BuiltIn = true,
            EncoderId = "x265_10bit",
            Speed = "slow",
            RateMode = "quality",
            Quality = 20,
            Container = "mp4",
            AudioMode = "压制音频 (AAC)",
            AudioBitrate = 192,
        },
        new()
        {
            Name = "省体积归档",
            NameEn = "Compact Archive",
            Category = "常用",
            Description = "高压缩比，适合本地长期存档",
            DescriptionEn = "High compression ratio for long-term storage",
            IconGlyph = "\uE7B8", // Package
            BuiltIn = true,
            EncoderId = "svt_av1_10bit",
            Speed = "medium",
            RateMode = "quality",
            Quality = 28,
            Container = "mkv",
            AudioMode = "压制音频 (Opus)",
            AudioBitrate = 128,
        },
        new()
        {
            Name = "统一缩放输出",
            NameEn = "Standard Downscale",
            Category = "常用",
            Description = "高分片源统一缩放至全高清",
            DescriptionEn = "Downscales high-res footage to Full HD",
            IconGlyph = "\uE7F4", // TVMonitor
            BuiltIn = true,
            EncoderId = "x264",
            Speed = "medium",
            RateMode = "quality",
            Quality = 21,
            Container = "mp4",
            KeepResolution = false,
            Width = 1920,
            Height = 1080,
            AudioMode = "压制音频 (AAC)",
            AudioBitrate = 192,
        },

        // ---- 硬件加速 ----
        new()
        {
            Name = "显卡快速压制",
            NameEn = "Hardware Fast",
            Category = "硬件加速",
            Description = "自动选用本机可用硬件编码器",
            DescriptionEn = "Uses available local GPU encoder",
            IconGlyph = "\uE945", // LightningBolt
            BuiltIn = true,
            EncoderId = "auto_hw_h264",
            Speed = "fast",
            RateMode = "quality",
            Quality = 23,
            Container = "mp4",
            AudioMode = "复制音频流",
            AudioBitrate = 160,
        },
        new()
        {
            Name = "显卡高画质",
            NameEn = "Hardware Quality",
            Category = "硬件加速",
            Description = "高分辨率游戏录像与快速导出",
            DescriptionEn = "High-res capture and fast export",
            IconGlyph = "\uE950", // Component / Chip
            BuiltIn = true,
            EncoderId = "auto_hw_hevc10",
            Speed = "slow",
            RateMode = "quality",
            Quality = 21,
            Container = "mp4",
            AudioMode = "压制音频 (AAC)",
            AudioBitrate = 192,
        },

        // ---- 专项 ----
        new()
        {
            Name = "经典动漫参数",
            NameEn = "Classic Anime",
            Category = "专项",
            Description = "沿用原版小丸线条与暗场调校",
            DescriptionEn = "Classic linework and dark-scene tuning",
            IconGlyph = "\uE790", // Palette
            BuiltIn = true,
            EncoderId = "x264",
            Speed = "slow",
            RateMode = "quality",
            Quality = 23.5,
            Container = "mp4",
            AudioMode = "压制音频 (AAC)",
            AudioBitrate = 128,
            ExtraVideoParams = Encoders.ClassicAnimeX264Params,
        },
        new()
        {
            Name = "体积上限控制",
            NameEn = "File Size Limit",
            Category = "专项",
            Description = "按片长自动算码率，便于聊天发送",
            DescriptionEn = "Auto bitrate from duration for chat sharing",
            IconGlyph = "\uE72D", // Share
            BuiltIn = true,
            EncoderId = "x264",
            Speed = "medium",
            RateMode = "targetsize",
            TargetSizeMb = 25,
            Container = "mp4",
            AudioMode = "压制音频 (AAC)",
            AudioBitrate = 96,
        },
        new()
        {
            Name = "色调映射",
            NameEn = "Tone-Map",
            Category = "专项",
            Description = "手机 HDR 转 BT.709，修正发灰过曝",
            DescriptionEn = "BT.709 tone-mapping for mobile HDR footage",
            IconGlyph = "\uE706", // Brightness
            BuiltIn = true,
            EncoderId = "x264",
            Speed = "medium",
            RateMode = "quality",
            Quality = 21,
            Container = "mp4",
            AudioMode = "压制音频 (AAC)",
            AudioBitrate = 160,
            HdrToSdr = true,
        },
    };

    public static List<EncodingPreset> LoadAll()
    {
        var list = new List<EncodingPreset>(BuiltIns);
        list.AddRange(LoadCustom());
        return list;
    }

    /// <summary>Finds a preset whose parameters exactly match <paramref name="snap"/>, preferring <paramref name="preferredName"/>.</summary>
    public static EncodingPreset? FindMatch(IReadOnlyList<EncodingPreset> presets, PresetSnapshot snap, string? preferredName = null)
    {
        if (!string.IsNullOrWhiteSpace(preferredName))
        {
            var pref = presets.FirstOrDefault(p => string.Equals(p.Name, preferredName, StringComparison.OrdinalIgnoreCase));
            if (pref != null && pref.Matches(snap)) return pref;
        }
        return presets.FirstOrDefault(p => p.Matches(snap));
    }

    public static List<EncodingPreset> LoadCustom()
    {
        try
        {
            if (File.Exists(CustomPresetsPath))
            {
                var json = File.ReadAllText(CustomPresetsPath);
                var items = JsonSerializer.Deserialize<List<EncodingPreset>>(json, JsonOpts);
                if (items != null)
                {
                    foreach (var p in items)
                    {
                        p.BuiltIn = false;
                        p.Category = "自定义预设";
                        if (string.IsNullOrWhiteSpace(p.IconGlyph)) p.IconGlyph = "\uE728"; // Bookmark
                    }
                    return items;
                }
            }
        }
        catch { }
        return new List<EncodingPreset>();
    }

    public static void SaveCustom(EncodingPreset preset)
    {
        var custom = LoadCustom();
        preset.BuiltIn = false;
        preset.Category = "自定义预设";
        if (string.IsNullOrWhiteSpace(preset.IconGlyph)) preset.IconGlyph = "\uE728";
        var idx = custom.FindIndex(p => string.Equals(p.Name, preset.Name, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) custom[idx] = preset;
        else custom.Add(preset);
        SaveCustomList(custom);
    }

    public static bool DeleteCustom(string name)
    {
        var custom = LoadCustom();
        var removed = custom.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed) SaveCustomList(custom);
        return removed;
    }

    private static readonly object SaveGate = new();

    private static void SaveCustomList(List<EncodingPreset> list)
    {
        string? tmpPath = null;
        try
        {
            lock (SaveGate)
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                var payload = JsonSerializer.Serialize(list, JsonOpts);
                tmpPath = $"{CustomPresetsPath}.{Environment.ProcessId}.{Guid.NewGuid().ToString("N")[..6]}.tmp";
                var bytes = System.Text.Encoding.UTF8.GetBytes(payload);
                using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(flushToDisk: true);
                }
                File.Move(tmpPath, CustomPresetsPath, overwrite: true);
                tmpPath = null;
            }
        }
        catch
        {
            if (tmpPath != null)
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
        }
    }
}
