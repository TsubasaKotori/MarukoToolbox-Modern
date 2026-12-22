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
    bool Deinterlace);

public sealed class EncodingPreset
{
    public string Name { get; set; } = "";
    public string NameEn { get; set; } = "";
    public string Category { get; set; } = "我的预设";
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

        switch (RateMode)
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
        "amf_h264" => "AMF H.264",
        "amf_h265" => "AMF HEVC",
        "amf_av1" => "AMF AV1",
        _ => enc.Id,
    };
}

/// <summary>Built-in categorized MarukoToolbox presets + user custom preset persistence.</summary>
public static class Presets
{
    public static readonly string[] CategoryOrder = { "通用与投稿", "硬件极速", "动漫与专项", "我的预设" };

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static string CustomPresetsPath => Path.Combine(AppPaths.DataDir, "presets.json");

    public static IReadOnlyList<EncodingPreset> BuiltIns { get; } = new List<EncodingPreset>
    {
        // ---- 通用与投稿 ----
        new()
        {
            Name = "通用兼容 · H.264",
            NameEn = "Universal Balanced · H.264",
            Category = "通用与投稿",
            Description = "全平台/浏览器/播放器零兼容问题，画质与体积均衡",
            DescriptionEn = "Plays everywhere with balanced visual quality and file size",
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
            Name = "B站 / YouTube 高画质 · HEVC 10bit",
            NameEn = "High-Quality Upload · HEVC 10bit",
            Category = "通用与投稿",
            Description = "10bit 抑制暗部色带，适合高码率投稿与画质收藏",
            DescriptionEn = "10-bit reduces banding; ideal for Bilibili/YouTube upload & archiving",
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
            Name = "极致省体积归档 · SVT-AV1 10bit",
            NameEn = "Ultra-Compact Archive · SVT-AV1 10bit",
            Category = "通用与投稿",
            Description = "新一代高压缩率，适合本地收藏与网盘长期存储",
            DescriptionEn = "Next-gen compression ratio for long-term local or cloud storage",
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
            Name = "1080p 统一规格 · H.264",
            NameEn = "Standard 1080p · H.264",
            Category = "通用与投稿",
            Description = "将 2K/4K 录屏统一缩放到 1920×1080，兼顾清晰度与上传速度",
            DescriptionEn = "Downscales 2K/4K captures cleanly to 1920×1080 for fast sharing",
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

        // ---- 硬件极速 ----
        new()
        {
            Name = "GPU 极速压制 · H.264",
            NameEn = "GPU Fast Encode · H.264",
            Category = "硬件极速",
            Description = "自动调用本机 NVENC / QSV / AMF 显卡加速，秒级出片",
            DescriptionEn = "Auto-selects verified NVENC / QSV / AMF for rapid turnaround",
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
            Name = "GPU 高画质 · HEVC 10bit",
            NameEn = "GPU Quality · HEVC 10bit",
            Category = "硬件极速",
            Description = "优先调用显卡 HEVC 10bit 硬编，兼顾 2K/4K 游戏录像画质与速度",
            DescriptionEn = "Uses GPU HEVC 10-bit when available for fast high-res gameplay exports",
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

        // ---- 动漫与专项 ----
        new()
        {
            Name = "经典小丸动漫 · x264 7mod",
            NameEn = "Classic Maruko Anime · x264 7mod",
            Category = "动漫与专项",
            Description = "致敬原版小丸动漫压制调校参数，保线条锐度与暗场细节",
            DescriptionEn = "Tribute to classic MarukoToolbox anime tuning for crisp linework",
            IconGlyph = "\uE790", // Color / Palette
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
            Name = "聊天发送限额 · ≤ 25 MB",
            NameEn = "Chat Share · ≤ 25 MB",
            Category = "动漫与专项",
            Description = "按视频时长自动反推码率压至 25 MB 内，适配微信 / QQ / Discord",
            DescriptionEn = "Calculates target bitrate automatically to fit under 25 MB chat limits",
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
            Name = "手机 HDR 转 SDR 通用",
            NameEn = "HDR to SDR Tone-Map",
            Category = "动漫与专项",
            Description = "iPhone / 安卓 HDR 视频自动 BT.709 色调映射，彻底解决发灰过曝",
            DescriptionEn = "Tone-maps mobile HDR footage to BT.709 SDR to prevent washed-out colors",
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
                        p.Category = "我的预设";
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
        preset.Category = "我的预设";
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

    private static void SaveCustomList(List<EncodingPreset> list)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(CustomPresetsPath, JsonSerializer.Serialize(list, JsonOpts));
        }
        catch { }
    }
}
