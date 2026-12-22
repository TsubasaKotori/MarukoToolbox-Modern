using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MarukoToolbox.Core;

/// <summary>Locates ffmpeg / ffprobe: explicit setting first, then bundled/common locations, then PATH.</summary>
public static class Tools
{
    public static string Ffmpeg { get; private set; } = "";
    public static string Ffprobe { get; private set; } = "";
    public static string Player { get; private set; } = "";

    public const string FfmpegName = "ffmpeg.exe";
    public const string FfprobeName = "ffprobe.exe";

    public static void Refresh()
    {
        var s = App.Settings;
        Ffmpeg = Resolve(s.FfmpegPath, FfmpegName) ?? "";
        Ffprobe = Resolve(s.FfprobePath, FfprobeName) ?? SiblingOf(Ffmpeg, FfprobeName) ?? "";
        Player = FirstExisting(s.PlayerPath,
            Path.Combine(AppContext.BaseDirectory, "tools", "ffplay.exe"),
            DirOf(Ffmpeg, "ffplay.exe")) ?? "";
    }

    private static string? Resolve(string? explicitPath, string exe)
    {
        return FirstExisting(
            explicitPath,
            Path.Combine(AppContext.BaseDirectory, "tools", exe),
            DirOf(Ffmpeg, exe),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "小丸工具箱", "_internal", "bin", exe),
            FindOnPath(exe));
    }

    private static string? SiblingOf(string path, string exe)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var dir = Path.GetDirectoryName(path);
        return dir == null ? null : Existing(Path.Combine(dir, exe));
    }

    private static string? DirOf(string path, string exe)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var dir = Path.GetDirectoryName(path);
        return dir == null ? null : Existing(Path.Combine(dir, exe));
    }

    private static string? Existing(string? p) => !string.IsNullOrEmpty(p) && File.Exists(p) ? p : null;

    private static string? FirstExisting(params string?[] paths) => paths.Select(Existing).FirstOrDefault(p => p != null);

    private static string? FindOnPath(string exe)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim('"'), exe);
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }
}
