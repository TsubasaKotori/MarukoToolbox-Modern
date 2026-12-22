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
            _paused = false;
        }
    }

    public bool IsPaused { get { lock (_gate) return _paused; } }

    public bool Pause()
    {
        lock (_gate)
        {
            if (_paused) return true;
            _paused = true;
            return _process == null || TrySuspendNoThrow(_process);
        }
    }

    public bool Resume()
    {
        lock (_gate)
        {
            if (!_paused) return true;
            _paused = false;
            return _process == null || TryResumeNoThrow(_process);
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

        using var p = new Process { StartInfo = psi };
        if (!p.Start()) throw new InvalidOperationException(L.T("无法启动进程：") + exe);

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
            try { p.Kill(true); } catch { }
            throw;
        }
        finally
        {
            controller?.Detach();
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
        string? line;
        while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
            onLine?.Invoke(line);
    }

    /// <summary>Parses "HH:MM:SS.sss" to seconds or returns -1.</summary>
    public static double ParseHms(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.StartsWith("N/A", StringComparison.OrdinalIgnoreCase))
            return -1;
        var hms = text.Trim().Split(':');
        if (hms.Length != 3) return -1;
        if (double.TryParse(hms[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var h) &&
            double.TryParse(hms[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var m) &&
            double.TryParse(hms[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var sec))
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

    /// <summary>Splits a user supplied parameter string respecting double quotes.</summary>
    public static List<string> SplitArgs(string text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        var sb = new StringBuilder();
        bool inQuotes = false;
        foreach (var ch in text)
        {
            if (ch == '"') { inQuotes = !inQuotes; continue; }
            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (sb.Length > 0) { result.Add(sb.ToString()); sb.Clear(); }
                continue;
            }
            sb.Append(ch);
        }
        if (sb.Length > 0) result.Add(sb.ToString());
        return result;
    }

    /// <summary>Formats an executable + argument list into a copyable shell command line.</summary>
    public static string FormatCommandLine(string exe, IReadOnlyList<string> args)
    {
        static string Q(string s) =>
            string.IsNullOrEmpty(s) ? "\"\"" :
            s.IndexOfAny(new[] { ' ', '\t', '"', '&', '|', '<', '>', ';', '^' }) >= 0
                ? "\"" + s.Replace("\"", "\\\"") + "\""
                : s;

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
        Process.Start(psi);
    }

    /// <summary>Opens a file or URL using the Windows shell.</summary>
    public static void OpenWithShell(string target)
    {
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    /// <summary>Reveals a file in Windows Explorer.</summary>
    public static void RevealInExplorer(string filePath)
    {
        if (File.Exists(filePath))
            LaunchExternal("explorer.exe", "/select," + filePath);
        else if (Directory.Exists(filePath))
            OpenWithShell(filePath);
        else
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                OpenWithShell(dir);
        }
    }
}
