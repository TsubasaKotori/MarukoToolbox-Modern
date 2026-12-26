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

    // Existence probes are cached until the next Refresh(): command previews read HasXxx on every
    // keystroke and each probe used to hit the filesystem.
    private static readonly object ExistsGate = new();
    private static readonly Dictionary<string, bool> ExistsCache = new(StringComparer.OrdinalIgnoreCase);

    private static bool ExistsCached(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        lock (ExistsGate)
        {
            if (!ExistsCache.TryGetValue(path, out var ok))
            {
                ok = File.Exists(path);
                ExistsCache[path] = ok;
            }
            return ok;
        }
    }

    private static void InvalidateExistsCache()
    {
        lock (ExistsGate) ExistsCache.Clear();
    }

    public static bool HasFfmpeg => !string.IsNullOrEmpty(Ffmpeg) && ExistsCached(Ffmpeg);
    public static bool HasFfprobe => !string.IsNullOrEmpty(Ffprobe) && ExistsCached(Ffprobe);
    public static bool HasPlayer => !string.IsNullOrEmpty(Player) && ExistsCached(Player);
    public static bool HasMkvMerge => !string.IsNullOrEmpty(MkvMerge) && ExistsCached(MkvMerge);
    public static bool HasMkvExtract => !string.IsNullOrEmpty(MkvExtract) && ExistsCached(MkvExtract);
    public static bool HasHandBrakeCli => !string.IsNullOrEmpty(HandBrakeCli) && ExistsCached(HandBrakeCli);
    public static bool HasMediaInfoDll => !string.IsNullOrEmpty(MediaInfoDll) && ExistsCached(MediaInfoDll);

    public static void Refresh(AppSettings? explicitSettings = null)
    {
        InvalidateExistsCache();
        string[]? pathDirs = null;
        string[] LazyPathDirs() => pathDirs ??= GetPathDirs();

        var s = explicitSettings ?? SettingsProvider?.Invoke() ?? new AppSettings();
        var managedFfmpegBin = Path.Combine(AppPaths.ManagedToolsDir, "ffmpeg", "bin");
        var managedFfmpegRoot = Path.Combine(AppPaths.ManagedToolsDir, "ffmpeg");
        var appTools = Path.Combine(AppContext.BaseDirectory, "tools");

        Ffmpeg = FirstExisting(
            () => CleanConfiguredPath(s.FfmpegPath),
            () => Path.Combine(appTools, FfmpegName),
            () => Path.Combine(appTools, "ffmpeg", FfmpegName),
            () => Path.Combine(managedFfmpegBin, FfmpegName),
            () => Path.Combine(managedFfmpegRoot, FfmpegName),
            () => FindOnPath(FfmpegName, LazyPathDirs())) ?? "";

        Ffprobe = FirstExisting(
            () => CleanConfiguredPath(s.FfprobePath),
            () => SiblingOf(Ffmpeg, FfprobeName),
            () => Path.Combine(appTools, FfprobeName),
            () => Path.Combine(managedFfmpegBin, FfprobeName),
            () => Path.Combine(managedFfmpegRoot, FfprobeName),
            () => FindOnPath(FfprobeName, LazyPathDirs())) ?? "";

        Player = FirstExisting(
            () => CleanConfiguredPath(s.PlayerPath),
            () => Path.Combine(appTools, "mpv.exe"),
            () => Path.Combine(appTools, "ffplay.exe"),
            () => SiblingOf(Ffmpeg, "ffplay.exe"),
            () => FindOnPath("mpv.exe", LazyPathDirs()),
            () => FindOnPath("ffplay.exe", LazyPathDirs()),
            () => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DAUM", "PotPlayer", "PotPlayerMini64.exe"),
            () => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VideoLAN", "VLC", "vlc.exe")) ?? "";

        var mkvDefaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MKVToolNix");
        MkvMerge = FirstExisting(
            () => CleanConfiguredPath(s.MkvMergePath),
            () => Path.Combine(appTools, "mkvtoolnix", "mkvmerge.exe"),
            () => Path.Combine(AppPaths.ManagedToolsDir, "mkvtoolnix", "mkvmerge.exe"),
            () => Path.Combine(mkvDefaultDir, "mkvmerge.exe"),
            () => FindOnPath("mkvmerge.exe", LazyPathDirs())) ?? "";

        MkvExtract = FirstExisting(
            () => CleanConfiguredPath(s.MkvExtractPath),
            () => SiblingOf(MkvMerge, "mkvextract.exe"),
            () => Path.Combine(appTools, "mkvtoolnix", "mkvextract.exe"),
            () => Path.Combine(AppPaths.ManagedToolsDir, "mkvtoolnix", "mkvextract.exe"),
            () => Path.Combine(mkvDefaultDir, "mkvextract.exe"),
            () => FindOnPath("mkvextract.exe", LazyPathDirs())) ?? "";

        HandBrakeCli = FirstExisting(
            () => CleanConfiguredPath(s.HandBrakePath),
            () => Path.Combine(appTools, "handbrake", "HandBrakeCLI.exe"),
            () => Path.Combine(appTools, "HandBrakeCLI.exe"),
            () => Path.Combine(AppPaths.ManagedToolsDir, "handbrake", "HandBrakeCLI.exe"),
            () => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "HandBrake", "HandBrakeCLI.exe"),
            () => FindOnPath("HandBrakeCLI.exe", LazyPathDirs())) ?? "";

        MediaInfoDll = FirstExisting(
            () => CleanConfiguredPath(s.MediaInfoPath),
            () => Path.Combine(AppContext.BaseDirectory, "MediaInfo.dll"),
            () => Path.Combine(appTools, "MediaInfo.dll"),
            () => Path.Combine(AppPaths.ManagedToolsDir, "mediainfo", "MediaInfo.dll"),
            () => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MediaInfo", "MediaInfo.dll")) ?? "";
    }

    /// <summary>Overrides tool paths directly (used by unit tests).</summary>
    internal static void SetForTest(string? ffmpeg, string? ffprobe)
    {
        InvalidateExistsCache();
        Ffmpeg = ffmpeg ?? "";
        Ffprobe = ffprobe ?? "";
    }

    private static string? CleanConfiguredPath(string? p)
    {
        var norm = Cmd.NormalizePath(p);
        return string.IsNullOrEmpty(norm) ? null : norm;
    }

    private static string? SiblingOf(string path, string exe)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var dir = Path.GetDirectoryName(path);
        return dir == null ? null : Existing(Path.Combine(dir, exe));
    }

    private static string? Existing(string? p) => ExistsCached(p) ? p : null;

    private static string? FirstExisting(params Func<string?>[] providers)
    {
        foreach (var provider in providers)
        {
            var candidate = Existing(provider());
            if (candidate != null) return candidate;
        }
        return null;
    }

    public static string? FindOnPath(string exe)
    {
        return FindOnPath(exe, GetPathDirs());
    }

    private static string[] GetPathDirs() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);

    private static string? FindOnPath(string exe, string[] pathDirs)
    {
        foreach (var dir in pathDirs)
        {
            try
            {
                var p = Path.Combine(dir.Trim().Trim('"'), exe);
                if (ExistsCached(p)) return p;
            }
            catch { }
        }
        return null;
    }
}
