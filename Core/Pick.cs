using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Windows.Storage.Pickers;

namespace MarukoToolbox.Core;

/// <summary>File/folder pickers wired to the main window handle (unpackaged WinUI 3).</summary>
public static class Pick
{
    private static T Init<T>(T picker) where T : class
    {
        if (App.Window is null) throw new InvalidOperationException("窗口尚未创建");
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.Window);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        return picker;
    }

    public static readonly string[] MediaFilters =
    {
        ".mp4", ".mkv", ".flv", ".ts", ".mov", ".avi", ".wmv", ".rmvb", ".m4v", ".webm", ".m2ts", ".mpg", ".vob"
    };

    public static readonly string[] AudioFilters =
    {
        ".aac", ".m4a", ".mp3", ".flac", ".wav", ".wma", ".ac3", ".dts", ".ogg", ".opus", ".ape", ".tak"
    };

    public static readonly string[] SubFilters = { ".ass", ".ssa", ".srt", ".idx", ".sub" };

    public static readonly string[] ImageFilters =
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp"
    };

    public static readonly string[] AllFilters =
    {
        ".mp4", ".mkv", ".flv", ".ts", ".mov", ".avi", ".wmv", ".rmvb", ".m4v", ".webm", ".m2ts", ".mpg", ".vob",
        ".aac", ".m4a", ".mp3", ".flac", ".wav", ".wma", ".ac3", ".dts", ".ogg", ".opus", ".ass", ".ssa", ".srt",
        ".idx", ".sub", ".jpg", ".png", ".bmp", ".gif"
    };

    public static bool MatchesExtension(string? path, IEnumerable<string> extensions)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var ext = Path.GetExtension(path);
        if (string.IsNullOrEmpty(ext)) return false;
        foreach (var candidate in extensions)
            if (string.Equals(ext, candidate, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public static bool IsImageFile(string? path) => MatchesExtension(path, ImageFilters);
    public static bool IsAudioFile(string? path) => MatchesExtension(path, AudioFilters);
    public static bool IsMediaFile(string? path) => MatchesExtension(path, MediaFilters);

    public static async Task<string?> FileAsync(IEnumerable<string> filters)
    {
        var p = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.VideosLibrary,
            ViewMode = PickerViewMode.List,
        };
        Init(p);
        foreach (var f in filters) p.FileTypeFilter.Add(f);
        if (p.FileTypeFilter.Count == 0) p.FileTypeFilter.Add("*");
        var file = await p.PickSingleFileAsync();
        return file?.Path;
    }

    public static async Task<List<string>> FilesAsync(IEnumerable<string> filters)
    {
        var p = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.VideosLibrary,
            ViewMode = PickerViewMode.List,
        };
        Init(p);
        foreach (var f in filters) p.FileTypeFilter.Add(f);
        if (p.FileTypeFilter.Count == 0) p.FileTypeFilter.Add("*");
        var files = await p.PickMultipleFilesAsync();
        var list = new List<string>();
        if (files != null)
            foreach (var f in files)
                if (f?.Path is { Length: > 0 } path) list.Add(path);
        return list;
    }

    public static async Task<string?> SaveAsync(string suggestedName, string extension)
    {
        if (!extension.StartsWith('.')) extension = "." + extension;
        var p = new FileSavePicker { SuggestedFileName = suggestedName };
        Init(p);
        p.FileTypeChoices.Add(extension.TrimStart('.').ToUpperInvariant() + " 文件", new List<string> { extension });
        var f = await p.PickSaveFileAsync();
        return f?.Path;
    }

    public static async Task<string?> FolderAsync()
    {
        var p = new FolderPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        Init(p);
        p.FileTypeFilter.Add("*");
        var f = await p.PickSingleFolderAsync();
        return f?.Path;
    }
}
