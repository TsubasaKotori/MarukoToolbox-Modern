using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MarukoToolbox.Core;

/// <summary>
/// Locates external media tools (ffmpeg, ffprobe, player, MKVToolNix, optional HandBrakeCLI, MediaInfo.dll):
/// explicit setting first, then app/managed tools folders, sibling directories, and PATH.
/// Pure filesystem checks only — never spawns child processes.
/// </summary>
public static class Tools
{
    public static Func<AppSettings>? SettingsProvider { get; set; }

    public static string Ffmpeg { get; private set; } = "";
    public static string Ffprobe { get; private set; } = "";
    public static string Player { get; private set; } = "";
    public static string MkvMerge { get; private set; } = "";
    public static string MkvExtract { get; private set; } = "";
    public static string HandBrakeCli { get; private set; } = "";
    public static string MediaInfoDll { get; private set; } = "";

    public const string FfmpegName = "ffmpeg.exe";
    public const string FfprobeName = "ffprobe.exe";

    public static bool HasFfmpeg => !string.IsNullOrEmpty(Ffmpeg) && File.Exists(Ffmpeg);
    public static bool HasFfprobe => !string.IsNullOrEmpty(Ffprobe) && File.Exists(Ffprobe);
    public static bool HasPlayer => !string.IsNullOrEmpty(Player) && File.Exists(Player);
    public static bool HasMkvMerge => !string.IsNullOrEmpty(MkvMerge) && File.Exists(MkvMerge);
    public static bool HasMkvExtract => !string.IsNullOrEmpty(MkvExtract) && File.Exists(MkvExtract);
    public static bool HasHandBrakeCli => !string.IsNullOrEmpty(HandBrakeCli) && File.Exists(HandBrakeCli);
    public static bool HasMediaInfoDll => !string.IsNullOrEmpty(MediaInfoDll) && File.Exists(MediaInfoDll);

    public static void Refresh(AppSettings? explicitSettings = null)
    {
        var s = explicitSettings ?? SettingsProvider?.Invoke() ?? new AppSettings();
        var managedFfmpegBin = Path.Combine(AppPaths.ManagedToolsDir, "ffmpeg", "bin");
        var managedFfmpegRoot = Path.Combine(AppPaths.ManagedToolsDir, "ffmpeg");
        var appTools = Path.Combine(AppContext.BaseDirectory, "tools");

        Ffmpeg = FirstExisting(
            s.FfmpegPath,
            Path.Combine(appTools, FfmpegName),
            Path.Combine(appTools, "ffmpeg", FfmpegName),
            Path.Combine(managedFfmpegBin, FfmpegName),
            Path.Combine(managedFfmpegRoot, FfmpegName),
            FindOnPath(FfmpegName)) ?? "";

        Ffprobe = FirstExisting(
            s.FfprobePath,
            SiblingOf(Ffmpeg, FfprobeName),
            Path.Combine(appTools, FfprobeName),
            Path.Combine(managedFfmpegBin, FfprobeName),
            Path.Combine(managedFfmpegRoot, FfprobeName),
            FindOnPath(FfprobeName)) ?? "";

        Player = FirstExisting(
            s.PlayerPath,
            Path.Combine(appTools, "mpv.exe"),
            Path.Combine(appTools, "ffplay.exe"),
            SiblingOf(Ffmpeg, "ffplay.exe"),
            FindOnPath("mpv.exe"),
            FindOnPath("ffplay.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DAUM", "PotPlayer", "PotPlayerMini64.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VideoLAN", "VLC", "vlc.exe")) ?? "";

        var mkvDefaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MKVToolNix");
        MkvMerge = FirstExisting(
            s.MkvMergePath,
            Path.Combine(appTools, "mkvtoolnix", "mkvmerge.exe"),
            Path.Combine(AppPaths.ManagedToolsDir, "mkvtoolnix", "mkvmerge.exe"),
            Path.Combine(mkvDefaultDir, "mkvmerge.exe"),
            FindOnPath("mkvmerge.exe")) ?? "";

        MkvExtract = FirstExisting(
            s.MkvExtractPath,
            SiblingOf(MkvMerge, "mkvextract.exe"),
            Path.Combine(appTools, "mkvtoolnix", "mkvextract.exe"),
            Path.Combine(AppPaths.ManagedToolsDir, "mkvtoolnix", "mkvextract.exe"),
            Path.Combine(mkvDefaultDir, "mkvextract.exe"),
            FindOnPath("mkvextract.exe")) ?? "";

        HandBrakeCli = FirstExisting(
            s.HandBrakePath,
            Path.Combine(appTools, "handbrake", "HandBrakeCLI.exe"),
            Path.Combine(appTools, "HandBrakeCLI.exe"),
            Path.Combine(AppPaths.ManagedToolsDir, "handbrake", "HandBrakeCLI.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "HandBrake", "HandBrakeCLI.exe"),
            FindOnPath("HandBrakeCLI.exe")) ?? "";

        MediaInfoDll = FirstExisting(
            s.MediaInfoPath,
            Path.Combine(AppContext.BaseDirectory, "MediaInfo.dll"),
            Path.Combine(appTools, "MediaInfo.dll"),
            Path.Combine(AppPaths.ManagedToolsDir, "mediainfo", "MediaInfo.dll"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MediaInfo", "MediaInfo.dll")) ?? "";
    }

    /// <summary>Overrides tool paths directly (used by unit tests).</summary>
    internal static void SetForTest(string? ffmpeg, string? ffprobe)
    {
        Ffmpeg = ffmpeg ?? "";
        Ffprobe = ffprobe ?? "";
    }

    private static string? SiblingOf(string path, string exe)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var dir = Path.GetDirectoryName(path);
        return dir == null ? null : Existing(Path.Combine(dir, exe));
    }

    private static string? Existing(string? p) => !string.IsNullOrEmpty(p) && File.Exists(p) ? p : null;

    private static string? FirstExisting(params string?[] paths) => paths.Select(Existing).FirstOrDefault(p => p != null);

    public static string? FindOnPath(string exe)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim().Trim('"'), exe);
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }
}
