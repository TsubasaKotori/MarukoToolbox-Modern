using System;
using System.IO;

namespace MarukoToolbox.Core;

/// <summary>
/// Resolves writable application data, logs, tools, and session temp directories
/// without depending on WinUI types so core modules remain unit-testable.
/// </summary>
public static class AppPaths
{
    private static string? _dataDir;
    private static string? _sessionTempDir;

    /// <summary>
    /// First writable candidate: %LOCALAPPDATA%\MarukoToolbox, then %TEMP%\MarukoToolbox,
    /// then the app base directory.
    /// </summary>
    public static string DataDir
    {
        get
        {
            if (_dataDir != null) return _dataDir;

            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MarukoToolbox"),
                Path.Combine(Path.GetTempPath(), "MarukoToolbox"),
                AppContext.BaseDirectory,
            };

            foreach (var dir in candidates)
            {
                try
                {
                    Directory.CreateDirectory(dir);
                    var probe = Path.Combine(dir, ".writable");
                    File.WriteAllText(probe, "1");
                    File.Delete(probe);
                    _dataDir = dir;
                    return dir;
                }
                catch { }
            }

            _dataDir = Path.GetTempPath();
            return _dataDir;
        }
    }

    public static string LogsDir
    {
        get
        {
            var dir = Path.Combine(DataDir, "logs");
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }
    }

    public static string ManagedToolsDir
    {
        get
        {
            var dir = Path.Combine(DataDir, "tools");
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }
    }

    /// <summary>Per-process isolated temporary folder so multiple instances never overwrite each other.</summary>
    public static string SessionTempDir
    {
        get
        {
            if (_sessionTempDir != null) return _sessionTempDir;
            var dir = Path.Combine(Path.GetTempPath(), "MarukoToolbox", $"session-{Environment.ProcessId}-{Guid.NewGuid():N}"[..24]);
            try { Directory.CreateDirectory(dir); } catch { }
            _sessionTempDir = dir;
            return dir;
        }
    }

    /// <summary>Creates a unique temporary file path inside the per-process session temp folder.</summary>
    public static string NewTempFile(string prefix, string ext)
    {
        if (!ext.StartsWith('.')) ext = "." + ext;
        try { Directory.CreateDirectory(SessionTempDir); } catch { }
        return Path.Combine(SessionTempDir, $"{prefix}-{Guid.NewGuid():N}"[..Math.Min(prefix.Length + 9, 40)] + ext);
    }

    /// <summary>Deletes all files created in this process's session temp directory.</summary>
    public static void CleanupSessionTemp()
    {
        if (string.IsNullOrEmpty(_sessionTempDir)) return;
        try
        {
            if (Directory.Exists(_sessionTempDir))
                Directory.Delete(_sessionTempDir, true);
        }
        catch { }
    }
}
