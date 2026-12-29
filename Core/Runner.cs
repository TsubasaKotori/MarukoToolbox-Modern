using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MarukoToolbox.Core;

/// <summary>Structured progress emitted by FFmpeg's -progress pipe:1 stream.</summary>
public readonly record struct FfmpegProgressSample(
    long Frame,
    double Fps,
    double OutTimeSeconds,
    double Speed,
    long TotalSizeBytes,
    string BitrateText,
    bool IsEnd);

/// <summary>Stateful line parser for FFmpeg `-progress pipe:1` output.</summary>
public sealed class FfmpegProgressParser
{
    private long _frame;
    private double _fps;
    private double _outTimeSec;
    private double _speed;
    private long _totalSize;
    private string _bitrate = "";

    public bool Feed(string line, out FfmpegProgressSample sample)
    {
        sample = default;
        var eq = line.IndexOf('=');
        if (eq <= 0) return false;
        var key = line[..eq].Trim();
        var val = line[(eq + 1)..].Trim();

        switch (key)
        {
            case "frame":
                if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var f)) _frame = f;
                return false;
            case "fps":
                if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var fps)) _fps = fps;
                return false;
            case "bitrate":
                _bitrate = val == "N/A" ? "" : val;
                return false;
            case "total_size":
                if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sz)) _totalSize = sz;
                return false;
            case "out_time_us":
            case "out_time_ms":
                // FFmpeg reports both out_time_us and out_time_ms in microseconds.
                if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) && us >= 0)
                    _outTimeSec = us / 1_000_000.0;
                return false;
            case "out_time":
                var parsed = Runner.ParseHms(val);
                if (parsed >= 0) _outTimeSec = parsed;
                return false;
            case "speed":
                var s = val.TrimEnd('x', 'X', ' ');
                if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var spd) && spd >= 0)
                    _speed = spd;
                return false;
            case "progress":
                var isEnd = string.Equals(val, "end", StringComparison.OrdinalIgnoreCase);
                sample = new FfmpegProgressSample(_frame, _fps, _outTimeSec, _speed, _totalSize, _bitrate, isEnd);
                return true;
            default:
                return false;
        }
    }
}

/// <summary>Handle returned to callers so a running external child process can be safely paused/resumed.</summary>
public sealed class ProcessController
{
    private readonly object _gate = new();
    private Process? _process;
    private bool _paused;

    internal void Attach(Process p)
    {
        lock (_gate)
        {
            _process = p;
            if (_paused) TrySuspendNoThrow(p);
        }
    }

    internal void Detach()
    {
        lock (_gate)
        {
            if (_paused && _process != null) TryResumeNoThrow(_process);
            _process = null;
        }
    }

    public bool IsPaused { get { lock (_gate) return _paused; } }

    public bool Pause()
    {
        lock (_gate)
        {
            if (_paused) return true;
            if (_process != null && !TrySuspendNoThrow(_process)) return false;
            _paused = true;
            return true;
        }
    }

    public bool Resume()
    {
        lock (_gate)
        {
            if (!_paused) return true;
            if (_process != null && !TryResumeNoThrow(_process)) return false;
            _paused = false;
            return true;
        }
    }

    private static bool TrySuspendNoThrow(Process p)
    {
        try { return !p.HasExited && NtSuspendProcess(p.Handle) == 0; }
        catch { return false; }
    }

    private static bool TryResumeNoThrow(Process p)
    {
        try { return !p.HasExited && NtResumeProcess(p.Handle) == 0; }
        catch { return false; }
    }

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr processHandle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr processHandle);
}

public static class Runner
{
    private static readonly object ActiveGate = new();
    private static readonly HashSet<Process> ActiveProcesses = new();

    internal static void RegisterProcess(Process p)
    {
        lock (ActiveGate) ActiveProcesses.Add(p);
    }

    internal static void UnregisterProcess(Process p)
    {
        lock (ActiveGate) ActiveProcesses.Remove(p);
    }

    /// <summary>Kills all currently tracked child processes and waits up to <paramref name="timeout"/> for exit.</summary>
    public static Task KillAndWaitAllAsync(TimeSpan timeout)
    {
        return Task.Run(() => KillAllSync((int)Math.Clamp(timeout.TotalMilliseconds, 0, 60_000)));
    }

    /// <summary>Synchronously terminates all tracked child processes with a bounded wait.</summary>
    public static void KillAllSync(int timeoutMs = 2000)
    {
        Process[] snapshot;
        lock (ActiveGate)
        {
            if (ActiveProcesses.Count == 0) return;
            snapshot = new Process[ActiveProcesses.Count];
            ActiveProcesses.CopyTo(snapshot);
        }

        foreach (var p in snapshot)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
        }

        var deadline = Environment.TickCount64 + Math.Max(0, timeoutMs);
        foreach (var p in snapshot)
        {
            var rem = (int)Math.Max(0, deadline - Environment.TickCount64);
            try { if (!p.HasExited) p.WaitForExit(rem); } catch { }
        }
    }

    public static ProcessPriorityClass ParsePriority(string? setting) => setting switch
    {
        "low" or "低" => ProcessPriorityClass.BelowNormal,
        "above_normal" or "high" or "高" => ProcessPriorityClass.AboveNormal,
        _ => ProcessPriorityClass.Normal,
    };

    /// <summary>
    /// Runs a process without a console window, keeping stdout and stderr strictly separated
    /// so JSON / structured progress streams on stdout are never corrupted by stderr logs.
    /// </summary>
    public static async Task<int> RunSeparatedAsync(
        string exe,
        IReadOnlyList<string> args,
        Action<string>? onStdout,
        Action<string>? onStderr,
        CancellationToken ct,
        string? workDir = null,
        ProcessPriorityClass? priority = null,
        ProcessController? controller = null)
    {
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            throw new FileNotFoundException(L.T("找不到程序：") + exe, exe);

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (!string.IsNullOrEmpty(workDir)) psi.WorkingDirectory = workDir;

        ct.ThrowIfCancellationRequested();

        using var p = new Process { StartInfo = psi };
        if (!p.Start()) throw new InvalidOperationException(L.T("无法启动进程：") + exe);

        RegisterProcess(p);
        if (priority is { } prio && prio != ProcessPriorityClass.Normal)
        {
            try { p.PriorityClass = prio; } catch { }
        }

        controller?.Attach(p);

        var errTask = Pump(p.StandardError, onStderr);
        var outTask = Pump(p.StandardOutput, onStdout);
        try
        {
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            controller?.Resume();
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            try { await p.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
            try { await Task.WhenAll(errTask, outTask).WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); } catch { }
            throw;
        }
        finally
        {
            controller?.Detach();
            UnregisterProcess(p);
        }
        await Task.WhenAll(errTask, outTask).ConfigureAwait(false);
        return p.ExitCode;
    }

    /// <summary>
    /// Runs a process streaming both stderr and stdout to a single callback, serialized through a lock
    /// so callers do not race on shared buffers.
    /// </summary>
    public static Task<int> RunAsync(
        string exe,
        IReadOnlyList<string> args,
        Action<string>? onLine,
        CancellationToken ct,
        string? workDir = null,
        ProcessPriorityClass? priority = null,
        ProcessController? controller = null)
    {
        if (onLine is null)
            return RunSeparatedAsync(exe, args, null, null, ct, workDir, priority, controller);

        var gate = new object();
        void SafeEmit(string line) { lock (gate) onLine(line); }
        return RunSeparatedAsync(exe, args, SafeEmit, SafeEmit, ct, workDir, priority, controller);
    }

    /// <summary>Runs a short command and captures stdout cleanly (stderr ignored/optional).</summary>
    public static async Task<(int ExitCode, string Stdout, string Stderr)> CaptureAsync(
        string exe,
        IReadOnlyList<string> args,
        CancellationToken ct = default,
        int timeoutMs = 10_000)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeoutMs > 0) cts.CancelAfter(timeoutMs);

        var outSb = new StringBuilder();
        var errSb = new StringBuilder();
        var code = await RunSeparatedAsync(
            exe,
            args,
            l => outSb.AppendLine(l),
            l => errSb.AppendLine(l),
            cts.Token).ConfigureAwait(false);
        return (code, outSb.ToString(), errSb.ToString());
    }

    private static async Task Pump(StreamReader reader, Action<string>? onLine)
    {
        try
        {
            string? line;
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                if (onLine == null) continue;
                try { onLine(line); }
                catch { /* never stop draining stdout/stderr or the child pipe will deadlock */ }
            }
        }
        catch { }
    }

    /// <summary>Parses "HH:MM:SS.sss" to seconds or returns -1.</summary>
    public static double ParseHms(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.StartsWith("N/A", StringComparison.OrdinalIgnoreCase))
            return -1;
        var trimmed = text.Trim();
        if (trimmed.StartsWith('-')) return -1;
        var hms = trimmed.Split(':');
        if (hms.Length != 3) return -1;
        if (double.TryParse(hms[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var h) &&
            double.TryParse(hms[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var m) &&
            double.TryParse(hms[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var sec) &&
            h >= 0 && m >= 0 && sec >= 0)
            return h * 3600 + m * 60 + sec;
        return -1;
    }

    /// <summary>Parses ffmpeg's "time=HH:MM:SS.ss" progress marker; returns seconds or -1.</summary>
    public static double ParseTime(string line)
    {
        var i = line.IndexOf("time=", StringComparison.Ordinal);
        if (i < 0) return -1;
        var rest = line[(i + 5)..].TrimStart();
        if (rest.StartsWith("N/A", StringComparison.Ordinal)) return -1;
        var space = rest.IndexOf(' ');
        var token = space > 0 ? rest[..space] : rest;
        return ParseHms(token);
    }

    /// <summary>Parses fps= and speed= from classic ffmpeg status lines (fallback when -progress is absent).</summary>
    public static (double Fps, double Speed) ParseStatusMetrics(string line)
    {
        double fps = 0, speed = 0;
        var fi = line.IndexOf("fps=", StringComparison.Ordinal);
        if (fi >= 0)
        {
            var rest = line[(fi + 4)..].TrimStart();
            var sp = rest.IndexOf(' ');
            var tok = sp > 0 ? rest[..sp] : rest;
            double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out fps);
        }
        var si = line.IndexOf("speed=", StringComparison.Ordinal);
        if (si >= 0)
        {
            var rest = line[(si + 6)..].TrimStart();
            var sp = rest.IndexOf(' ');
            var tok = (sp > 0 ? rest[..sp] : rest).TrimEnd('x', 'X');
            double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out speed);
        }
        return (fps, speed);
    }

    /// <summary>Splits a user supplied parameter string respecting double/single quotes, \" escapes, and explicit empty quoted args.</summary>
    public static List<string> SplitArgs(string text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        var sb = new StringBuilder();
        bool inDouble = false;
        bool inSingle = false;
        bool hasToken = false;

        for (int i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inDouble)
            {
                if (ch == '\\' && i + 1 < text.Length && (text[i + 1] == '"' || text[i + 1] == '\\'))
                {
                    sb.Append(text[++i]);
                    continue;
                }
                if (ch == '"') { inDouble = false; continue; }
                sb.Append(ch);
                continue;
            }
            if (inSingle)
            {
                if (ch == '\'') { inSingle = false; continue; }
                sb.Append(ch);
                continue;
            }
            if (ch == '"') { inDouble = true; hasToken = true; continue; }
            if (ch == '\'') { inSingle = true; hasToken = true; continue; }
            if (char.IsWhiteSpace(ch))
            {
                if (hasToken) { result.Add(sb.ToString()); sb.Clear(); hasToken = false; }
                continue;
            }
            sb.Append(ch);
            hasToken = true;
        }
        if (hasToken) result.Add(sb.ToString());
        return result;
    }

    /// <summary>Formats an executable + argument list into a Windows cmd/PowerShell-safer command line.</summary>
    public static string FormatCommandLine(string exe, IReadOnlyList<string> args)
    {
        static string Q(string s)
        {
            if (string.IsNullOrEmpty(s)) return "\"\"";
            if (s.IndexOfAny(new[] { ' ', '\t', '"', '&', '|', '<', '>', ';', '^', '(', ')', '%', '!', '$', '`', '{', '}', ',', '\'', '@', '#' }) < 0)
                return s;

            // Escape embedded quotes and any backslashes immediately preceding them (or at the end)
            // so Windows CommandLineToArgvW / cmd / PowerShell keep quoting balanced.
            var escaped = new StringBuilder(s.Length + 4);
            int backslashes = 0;
            foreach (var ch in s)
            {
                if (ch == '\\')
                {
                    backslashes++;
                }
                else if (ch == '"')
                {
                    escaped.Append('\\', backslashes * 2);
                    backslashes = 0;
                    escaped.Append("\"\"");
                }
                else
                {
                    if (backslashes > 0) { escaped.Append('\\', backslashes); backslashes = 0; }
                    escaped.Append(ch);
                }
            }
            if (backslashes > 0) escaped.Append('\\', backslashes * 2);
            return "\"" + escaped + "\"";
        }

        var sb = new StringBuilder();
        sb.Append(Q(string.IsNullOrWhiteSpace(exe) ? "ffmpeg" : Path.GetFileName(exe)));
        foreach (var a in args)
        {
            sb.Append(' ');
            sb.Append(Q(a));
        }
        return sb.ToString();
    }

    /// <summary>Launches an external program safely using ArgumentList (never breaks on paths containing spaces).</summary>
    public static void LaunchExternal(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo { FileName = exe, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var _ = Process.Start(psi);
    }

    /// <summary>Optional UI callback invoked when Explorer / shell open fails (e.g. Low Integrity Level sandbox).</summary>
    public static Action<string>? ShellErrorHandler { get; set; }

    private static bool? _isLowIntegrity;

    /// <summary>
    /// Returns true when the current process runs below Medium Integrity Level (e.g. launched from a directory
    /// tagged with NTFS Low Mandatory Level), where Windows MIC/UIPI blocks opening Medium-IL Explorer windows.
    /// </summary>
    public static bool IsLowIntegrityProcess()
    {
        if (_isLowIntegrity.HasValue) return _isLowIntegrity.Value;
        bool low = false;
        if (OperatingSystem.IsWindows())
        {
            IntPtr hTok = IntPtr.Zero;
            IntPtr buf = IntPtr.Zero;
            try
            {
                if (OpenProcessToken(GetCurrentProcess(), 0x0008, out hTok))
                {
                    GetTokenInformation(hTok, 25, IntPtr.Zero, 0, out int len);
                    if (len > 0)
                    {
                        buf = Marshal.AllocHGlobal(len);
                        if (GetTokenInformation(hTok, 25, buf, len, out _))
                        {
                            IntPtr sid = Marshal.ReadIntPtr(buf);
                            byte count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                            if (count > 0)
                            {
                                uint rid = (uint)Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
                                low = rid < 0x2000;
                            }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                if (hTok != IntPtr.Zero) CloseHandle(hTok);
            }
        }
        _isLowIntegrity = low;
        return low;
    }

    private static string ExplorerExePath()
    {
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var full = string.IsNullOrEmpty(winDir) ? "explorer.exe" : Path.Combine(winDir, "explorer.exe");
        return File.Exists(full) ? full : "explorer.exe";
    }

    private static void ReportLowIntegrity(string targetPath)
    {
        ShellErrorHandler?.Invoke(L.F(
            "当前程序运行在低完整性（Low Integrity）目录中，Windows 安全机制会阻止直接打开资源管理器。\n\n请将程序目录复制到常规位置（如桌面或其它普通文件夹）后再运行。\n目标路径：{0}",
            "This app is running at Low Integrity Level (e.g. inside a sandboxed folder), so Windows blocks launching File Explorer.\n\nCopy the app folder to a normal directory (e.g. Desktop) and launch again.\nTarget path: {0}",
            targetPath));
    }

    /// <summary>Normalizes a directory path for explorer.exe (trims trailing backslash except drive roots).</summary>
    public static string NormalizeExplorerFolder(string folderPath) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));

    /// <summary>Formats the exact Win32 command-line arguments for explorer.exe to highlight a file.</summary>
    public static string FormatExplorerSelectArguments(string fullFilePath) =>
        $"/select,\"{Path.GetFullPath(fullFilePath)}\"";

    /// <summary>
    /// Opens a directory in Windows Explorer via direct CreateProcess (explorer.exe) so it never blocks
    /// the WinUI 3 UI thread and never gets dropped by Windows 11 async ShellExecuteEx COM teardown.
    /// </summary>
    public static void OpenFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return;
        string full;
        try { full = NormalizeExplorerFolder(folderPath); }
        catch { return; }

        if (IsLowIntegrityProcess())
        {
            ReportLowIntegrity(full);
            return;
        }

        Task.Run(() =>
        {
            if (Directory.Exists(full))
                LaunchExplorerFolder(full);
            else if (File.Exists(full))
                LaunchExplorerSelect(full);
            else
                ShellErrorHandler?.Invoke(L.F("目录不存在：{0}", "Folder not found: {0}", full));
        });
    }

    /// <summary>Opens a file, folder, or URL asynchronously via the Windows shell (never blocks the UI thread).</summary>
    public static void OpenWithShell(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return;
        if (IsLowIntegrityProcess())
        {
            ReportLowIntegrity(target);
            return;
        }
        Task.Run(() =>
        {
            try
            {
                if (Directory.Exists(target))
                {
                    LaunchExplorerFolder(target);
                    return;
                }
                using var _ = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShellErrorHandler?.Invoke(L.F("无法打开：{0}\n{1}", "Failed to open: {0}\n{1}", target, ex.Message));
            }
        });
    }

    /// <summary>
    /// Reveals a file (highlighted via explorer.exe /select,"path") or opens a directory in Explorer
    /// on a background thread so the UI never freezes and Explorer always opens a visible foreground window.
    /// </summary>
    public static void RevealInExplorer(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        string full;
        try { full = Path.GetFullPath(filePath); }
        catch { return; }

        if (IsLowIntegrityProcess())
        {
            ReportLowIntegrity(full);
            return;
        }

        Task.Run(() =>
        {
            try
            {
                if (File.Exists(full))
                {
                    LaunchExplorerSelect(full);
                }
                else if (Directory.Exists(full))
                {
                    LaunchExplorerFolder(full);
                }
                else
                {
                    var dir = Path.GetDirectoryName(full);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                        LaunchExplorerFolder(dir);
                    else
                        ShellErrorHandler?.Invoke(L.F("目录不存在：{0}", "Folder not found: {0}", full));
                }
            }
            catch (Exception ex)
            {
                ShellErrorHandler?.Invoke(L.F("无法打开目录：{0}\n{1}", "Failed to open folder: {0}\n{1}", full, ex.Message));
            }
        });
    }

    private static void LaunchExplorerFolder(string fullDir)
    {
        var normalized = NormalizeExplorerFolder(fullDir);
        try
        {
            var psi = new ProcessStartInfo { FileName = ExplorerExePath(), UseShellExecute = false };
            psi.ArgumentList.Add(normalized);
            using var _ = Process.Start(psi);
            return;
        }
        catch { }

        try
        {
            using var _ = Process.Start(new ProcessStartInfo(normalized) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShellErrorHandler?.Invoke(L.F("无法打开目录：{0}\n{1}", "Failed to open folder: {0}\n{1}", normalized, ex.Message));
        }
    }

    private static void LaunchExplorerSelect(string fullFilePath)
    {
        try
        {
            // Use exact explorer.exe /select,"path" quoting (ArgumentList quotes the entire switch and breaks paths with spaces)
            using var _ = Process.Start(new ProcessStartInfo
            {
                FileName = ExplorerExePath(),
                Arguments = FormatExplorerSelectArguments(fullFilePath),
                UseShellExecute = false,
            });
            return;
        }
        catch { }

        var dir = Path.GetDirectoryName(fullFilePath);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            LaunchExplorerFolder(dir);
        else
            ShellErrorHandler?.Invoke(L.F("无法打开目录：{0}", "Failed to open folder: {0}", fullFilePath));
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass, IntPtr tokenInformation, int tokenInformationLength, out int returnLength);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthorityCount(IntPtr pSid);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthority(IntPtr pSid, uint nSubAuthority);
}
