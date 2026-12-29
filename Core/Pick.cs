using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace MarukoToolbox.Core;

/// <summary>
/// Fast native Win32 Common Item Dialogs (IFileOpenDialog / IFileSaveDialog) owned by the main window.
/// Replaces the slow out-of-process UWP Windows.Storage.Pickers broker (RuntimeBroker/PickerHost)
/// so file and folder dialogs open instantaneously and also work when running elevated.
/// </summary>
public static class Pick
{
    private static readonly Guid ClientGuidOpenFile = new("7E9F4A21-2A11-4A1E-B734-1C94827C2C01");
    private static readonly Guid ClientGuidSaveFile = new("7E9F4A21-2A11-4A1E-B734-1C94827C2C02");
    private static readonly Guid ClientGuidFolder = new("7E9F4A21-2A11-4A1E-B734-1C94827C2C03");

    private const uint FOS_OVERWRITEPROMPT = 0x00000002;
    private const uint FOS_NOCHANGEDIR = 0x00000008;
    private const uint FOS_PICKFOLDERS = 0x00000020;
    private const uint FOS_FORCEFILESYSTEM = 0x00000040;
    private const uint FOS_ALLOWMULTISELECT = 0x00000200;
    private const uint FOS_PATHMUSTEXIST = 0x00000800;
    private const uint FOS_FILEMUSTEXIST = 0x00001000;
    private const uint SIGDN_FILESYSPATH = 0x80058000;
    private const int HRESULT_CANCELLED = unchecked((int)0x800704C7);

    private static bool _dialogOpen;

    public static readonly string[] MediaFilters =
    {
        ".mp4", ".mkv", ".flv", ".ts", ".mov", ".avi", ".wmv", ".rmvb", ".m4v", ".webm", ".m2ts", ".mpg", ".vob"
    };

    public static readonly string[] AudioFilters =
    {
        ".aac", ".m4a", ".mp3", ".flac", ".wav", ".wma", ".ac3", ".eac3", ".dts", ".thd", ".ogg", ".opus", ".ape", ".tak", ".mka"
    };

    public static readonly string[] SubFilters = { ".ass", ".ssa", ".srt", ".vtt", ".sup", ".idx", ".sub", ".mks" };

    public static readonly string[] ImageFilters =
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp"
    };

    public static readonly string[] AllFilters =
    {
        ".mp4", ".mkv", ".flv", ".ts", ".mov", ".avi", ".wmv", ".rmvb", ".m4v", ".webm", ".m2ts", ".mpg", ".vob",
        ".aac", ".m4a", ".mp3", ".flac", ".wav", ".wma", ".ac3", ".eac3", ".dts", ".thd", ".ogg", ".opus", ".ape", ".tak", ".mka",
        ".ass", ".ssa", ".srt", ".vtt", ".sup", ".idx", ".sub", ".mks",
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp"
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

    private static IntPtr GetOwnerHwnd()
    {
        if (App.Window is null) return IntPtr.Zero;
        return WinRT.Interop.WindowNative.GetWindowHandle(App.Window);
    }

    public static async Task<string?> FileAsync(IEnumerable<string> filters)
    {
        if (_dialogOpen) return null;
        _dialogOpen = true;
        try
        {
            await Task.Yield();
            var hwnd = GetOwnerHwnd();
            var dialog = (IFileOpenDialog)new FileOpenDialogClass();
            try
            {
                var guid = ClientGuidOpenFile;
                dialog.SetClientGuid(ref guid);
                dialog.GetOptions(out uint opts);
                dialog.SetOptions(opts | FOS_FORCEFILESYSTEM | FOS_NOCHANGEDIR | FOS_PATHMUSTEXIST | FOS_FILEMUSTEXIST);

                var specs = BuildOpenFilters(filters);
                dialog.SetFileTypes((uint)specs.Length, specs);
                dialog.SetFileTypeIndex(1);

                int hr = dialog.Show(hwnd);
                if (hr == HRESULT_CANCELLED || hr != 0) return null;

                if (dialog.GetResult(out var item) == 0 && item != null)
                {
                    try
                    {
                        if (item.GetDisplayName(SIGDN_FILESYSPATH, out var path) == 0 && !string.IsNullOrEmpty(path))
                            return path;
                    }
                    finally { Marshal.ReleaseComObject(item); }
                }
                return null;
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }
        catch { return null; }
        finally { _dialogOpen = false; }
    }

    public static async Task<List<string>> FilesAsync(IEnumerable<string> filters)
    {
        var list = new List<string>();
        if (_dialogOpen) return list;
        _dialogOpen = true;
        try
        {
            await Task.Yield();
            var hwnd = GetOwnerHwnd();
            var dialog = (IFileOpenDialog)new FileOpenDialogClass();
            try
            {
                var guid = ClientGuidOpenFile;
                dialog.SetClientGuid(ref guid);
                dialog.GetOptions(out uint opts);
                dialog.SetOptions(opts | FOS_FORCEFILESYSTEM | FOS_NOCHANGEDIR | FOS_PATHMUSTEXIST | FOS_FILEMUSTEXIST | FOS_ALLOWMULTISELECT);

                var specs = BuildOpenFilters(filters);
                dialog.SetFileTypes((uint)specs.Length, specs);
                dialog.SetFileTypeIndex(1);

                int hr = dialog.Show(hwnd);
                if (hr == HRESULT_CANCELLED || hr != 0) return list;

                if (dialog.GetResults(out var results) == 0 && results != null)
                {
                    try
                    {
                        if (results.GetCount(out uint count) == 0)
                        {
                            for (uint i = 0; i < count; i++)
                            {
                                if (results.GetItemAt(i, out var item) == 0 && item != null)
                                {
                                    try
                                    {
                                        if (item.GetDisplayName(SIGDN_FILESYSPATH, out var path) == 0 && !string.IsNullOrEmpty(path))
                                            list.Add(path);
                                    }
                                    finally { Marshal.ReleaseComObject(item); }
                                }
                            }
                        }
                    }
                    finally { Marshal.ReleaseComObject(results); }
                }
                return list;
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }
        catch { return list; }
        finally { _dialogOpen = false; }
    }

    public static async Task<string?> SaveAsync(string suggestedName, string extension)
    {
        if (_dialogOpen) return null;
        _dialogOpen = true;
        try
        {
            await Task.Yield();
            var hwnd = GetOwnerHwnd();
            var ext = string.IsNullOrWhiteSpace(extension) ? ".mp4" : (extension.StartsWith('.') ? extension : "." + extension);
            var rawExt = ext.TrimStart('.');
            var safeName = SanitizeFileName(suggestedName);
            if (!safeName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                safeName += ext;

            var dialog = (IFileSaveDialog)new FileSaveDialogClass();
            try
            {
                var guid = ClientGuidSaveFile;
                dialog.SetClientGuid(ref guid);
                dialog.GetOptions(out uint opts);
                dialog.SetOptions(opts | FOS_OVERWRITEPROMPT | FOS_FORCEFILESYSTEM | FOS_NOCHANGEDIR | FOS_PATHMUSTEXIST);

                var specs = new[]
                {
                    new COMDLG_FILTERSPEC { pszName = $"{rawExt.ToUpperInvariant()} {L.T("文件")} (*{ext})", pszSpec = "*" + ext },
                    new COMDLG_FILTERSPEC { pszName = L.T("所有文件 (*.*)"), pszSpec = "*.*" },
                };
                dialog.SetFileTypes((uint)specs.Length, specs);
                dialog.SetFileTypeIndex(1);
                dialog.SetDefaultExtension(rawExt);
                dialog.SetFileName(safeName);

                int hr = dialog.Show(hwnd);
                if (hr == HRESULT_CANCELLED || hr != 0) return null;

                if (dialog.GetResult(out var item) == 0 && item != null)
                {
                    try
                    {
                        if (item.GetDisplayName(SIGDN_FILESYSPATH, out var path) == 0 && !string.IsNullOrEmpty(path))
                            return path;
                    }
                    finally { Marshal.ReleaseComObject(item); }
                }
                return null;
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }
        catch { return null; }
        finally { _dialogOpen = false; }
    }

    public static async Task<string?> FolderAsync()
    {
        if (_dialogOpen) return null;
        _dialogOpen = true;
        try
        {
            await Task.Yield();
            var hwnd = GetOwnerHwnd();
            var dialog = (IFileOpenDialog)new FileOpenDialogClass();
            try
            {
                var guid = ClientGuidFolder;
                dialog.SetClientGuid(ref guid);
                dialog.GetOptions(out uint opts);
                dialog.SetOptions(opts | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_NOCHANGEDIR | FOS_PATHMUSTEXIST);

                int hr = dialog.Show(hwnd);
                if (hr == HRESULT_CANCELLED || hr != 0) return null;

                if (dialog.GetResult(out var item) == 0 && item != null)
                {
                    try
                    {
                        if (item.GetDisplayName(SIGDN_FILESYSPATH, out var path) == 0 && !string.IsNullOrEmpty(path))
                            return path;
                    }
                    finally { Marshal.ReleaseComObject(item); }
                }
                return null;
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }
        catch { return null; }
        finally { _dialogOpen = false; }
    }

    private static COMDLG_FILTERSPEC[] BuildOpenFilters(IEnumerable<string> filters)
    {
        var specs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (filters != null)
        {
            foreach (var raw in filters)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var t = raw.Trim();
                if (t is "*" or "*.*") continue;
                var pattern = t.StartsWith("*.", StringComparison.Ordinal) ? t
                    : t.StartsWith('.') ? "*" + t
                    : "*." + t;
                if (seen.Add(pattern)) specs.Add(pattern);
            }
        }

        if (specs.Count == 0)
            return new[] { new COMDLG_FILTERSPEC { pszName = L.T("所有文件 (*.*)"), pszSpec = "*.*" } };

        return new[]
        {
            new COMDLG_FILTERSPEC { pszName = L.T("支持的文件"), pszSpec = string.Join(";", specs) },
            new COMDLG_FILTERSPEC { pszName = L.T("所有文件 (*.*)"), pszSpec = "*.*" },
        };
    }

    private static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "output";
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Trim().Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray();
        var cleaned = new string(chars).Trim();
        return string.IsNullOrEmpty(cleaned) ? "output" : cleaned;
    }

    // =========================================================================
    // Native Win32 Common Item Dialog COM Interop
    // =========================================================================

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct COMDLG_FILTERSPEC
    {
        public string pszName;
        public string pszSpec;
    }

    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    private class FileOpenDialogClass { }

    [ComImport, Guid("C0B4E2F3-BA21-4773-8DBA-335EC946EB8B")]
    private class FileSaveDialogClass { }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IShellItem ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppvOut);
        [PreserveSig] int GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyDescriptionList(IntPtr keyType, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetAttributes(int dwAttribFlags, uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int GetCount(out uint pdwNumItems);
        [PreserveSig] int GetItemAt(uint dwIndex, out IShellItem ppsi);
        [PreserveSig] int EnumItems(out IntPtr ppenumShellItems);
    }

    [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOpenDialog
    {
        [PreserveSig] int Show(IntPtr hwndOwner);
        [PreserveSig] int SetFileTypes(uint cFileTypes, [MarshalAs(UnmanagedType.LPArray)] COMDLG_FILTERSPEC[] rgFilterSpec);
        [PreserveSig] int SetFileTypeIndex(uint iFileType);
        [PreserveSig] int GetFileTypeIndex(out uint piFileType);
        [PreserveSig] int Advise(IntPtr pfde, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOptions(uint fos);
        [PreserveSig] int GetOptions(out uint pfos);
        [PreserveSig] int SetDefaultFolder(IShellItem psi);
        [PreserveSig] int SetFolder(IShellItem psi);
        [PreserveSig] int GetFolder(out IShellItem ppsi);
        [PreserveSig] int GetCurrentSelection(out IShellItem ppsi);
        [PreserveSig] int SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        [PreserveSig] int GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        [PreserveSig] int SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        [PreserveSig] int SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        [PreserveSig] int SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        [PreserveSig] int GetResult(out IShellItem ppsi);
        [PreserveSig] int AddPlace(IShellItem psi, int fdap);
        [PreserveSig] int SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        [PreserveSig] int Close(int hr);
        [PreserveSig] int SetClientGuid(ref Guid guid);
        [PreserveSig] int ClearClientData();
        [PreserveSig] int SetFilter(IntPtr pFilter);
        [PreserveSig] int GetResults(out IShellItemArray ppenum);
        [PreserveSig] int GetSelectedItems(out IShellItemArray ppsai);
    }

    [ComImport, Guid("84bccd23-5fde-4cdb-aea4-af64b83d78ab"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileSaveDialog
    {
        [PreserveSig] int Show(IntPtr hwndOwner);
        [PreserveSig] int SetFileTypes(uint cFileTypes, [MarshalAs(UnmanagedType.LPArray)] COMDLG_FILTERSPEC[] rgFilterSpec);
        [PreserveSig] int SetFileTypeIndex(uint iFileType);
        [PreserveSig] int GetFileTypeIndex(out uint piFileType);
        [PreserveSig] int Advise(IntPtr pfde, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOptions(uint fos);
        [PreserveSig] int GetOptions(out uint pfos);
        [PreserveSig] int SetDefaultFolder(IShellItem psi);
        [PreserveSig] int SetFolder(IShellItem psi);
        [PreserveSig] int GetFolder(out IShellItem ppsi);
        [PreserveSig] int GetCurrentSelection(out IShellItem ppsi);
        [PreserveSig] int SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        [PreserveSig] int GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        [PreserveSig] int SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        [PreserveSig] int SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        [PreserveSig] int SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        [PreserveSig] int GetResult(out IShellItem ppsi);
        [PreserveSig] int AddPlace(IShellItem psi, int fdap);
        [PreserveSig] int SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        [PreserveSig] int Close(int hr);
        [PreserveSig] int SetClientGuid(ref Guid guid);
        [PreserveSig] int ClearClientData();
        [PreserveSig] int SetFilter(IntPtr pFilter);
    }
}
