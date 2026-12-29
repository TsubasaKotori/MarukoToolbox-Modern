using System;
using System.IO;

namespace MarukoToolbox.Core;

/// <summary>
/// Resolves writable application data, logs, tools, and session temp directories
/// without depending on WinUI types so core modules remain unit-testable.
/// </summary>
public static class AppPaths
{
    private static readonly object PathGate = new();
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
            lock (PathGate)
            {
                if (_dataDir != null) return _dataDir;

                var candidates = new System.Collections.Generic.List<string>(3);
                var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(localAppData))
                    candidates.Add(Path.Combine(localAppData, "MarukoToolbox"));
                candidates.Add(Path.Combine(Path.GetTempPath(), "MarukoToolbox"));
                candidates.Add(Path.Combine(AppContext.BaseDirectory, "data"));

                foreach (var dir in candidates)
                {
                    try
                    {
                        Directory.CreateDirectory(dir);
                        var probe = Path.Combine(dir, $".writable-{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..8]}");
                        File.WriteAllText(probe, "1");
                        File.Delete(probe);
                        _dataDir = dir;
                        return dir;
                    }
                    catch { }
                }

                _dataDir = Path.Combine(Path.GetTempPath(), "MarukoToolbox");
                return _dataDir;
            }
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
            lock (PathGate)
            {
                if (_sessionTempDir != null) return _sessionTempDir;
                var dir = Path.Combine(Path.GetTempPath(), "MarukoToolbox", $"session-{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..8]}");
                try { Directory.CreateDirectory(dir); } catch { }
                _sessionTempDir = dir;
                return dir;
            }
        }
    }

    /// <summary>Creates a unique temporary file path inside the per-process session temp folder.</summary>
    public static string NewTempFile(string prefix, string ext)
    {
        if (!ext.StartsWith('.')) ext = "." + ext;
        try { Directory.CreateDirectory(SessionTempDir); } catch { }
        var safePrefix = string.IsNullOrWhiteSpace(prefix) ? "tmp" : prefix.Trim();
        if (safePrefix.Length > 24) safePrefix = safePrefix[..24];
        return Path.Combine(SessionTempDir, $"{safePrefix}-{Guid.NewGuid().ToString("N")[..8]}{ext}");
    }

    /// <summary>Deletes all files created in this process's session temp directory.</summary>
    public static void CleanupSessionTemp()
    {
        string? dir;
        lock (PathGate) dir = _sessionTempDir;
        if (string.IsNullOrEmpty(dir)) return;
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
        catch { }
    }

    /// <summary>Keeps at most <paramref name="maxFiles"/> newest job log files in <see cref="LogsDir"/>.</summary>
    public static void PruneOldLogs(int maxFiles = 100) => PruneOldLogs(LogsDir, maxFiles);

    /// <summary>Keeps at most <paramref name="maxFiles"/> newest job-*.log files in <paramref name="dir"/>.</summary>
    public static void PruneOldLogs(string dir, int maxFiles = 100)
    {
        if (maxFiles < 1 || string.IsNullOrEmpty(dir)) return;
        try
        {
            if (!Directory.Exists(dir)) return;
            var files = new DirectoryInfo(dir).GetFiles("job-*.log");
            if (files.Length <= maxFiles) return;
            Array.Sort(files, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
            for (int i = maxFiles; i < files.Length; i++)
            {
                try { files[i].Delete(); } catch { }
            }
        }
        catch { }
    }
}
