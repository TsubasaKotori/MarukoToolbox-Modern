using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MarukoToolbox.Core;

public static class Runner
{
    /// <summary>Runs a process without a console window, streaming stderr+stdout lines to <paramref name="onLine"/>.</summary>
    public static async Task<int> RunAsync(
        string exe,
        IReadOnlyList<string> args,
        Action<string>? onLine,
        CancellationToken ct,
        string? workDir = null)
    {
        if (!File.Exists(exe)) throw new FileNotFoundException("找不到程序：" + exe, exe);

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
        if (!p.Start()) throw new InvalidOperationException("无法启动进程：" + exe);

        var e1 = Pump(p.StandardError, onLine);
        var e2 = Pump(p.StandardOutput, onLine);
        try
        {
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            throw;
        }
        await Task.WhenAll(e1, e2).ConfigureAwait(false);
        return p.ExitCode;
    }

    private static async Task Pump(StreamReader reader, Action<string>? onLine)
    {
        string? line;
        while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
            onLine?.Invoke(line);
    }

    /// <summary>Parses ffmpeg's "time=HH:MM:SS.ss" progress marker; returns seconds or -1.</summary>
    public static double ParseTime(string line)
    {
        var i = line.IndexOf("time=", StringComparison.Ordinal);
        if (i < 0) return -1;
        var rest = line[(i + 5)..].TrimStart();
        if (rest.StartsWith("N/A")) return -1;
        var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return -1;
        var hms = parts[0].Split(':');
        if (hms.Length != 3) return -1;
        if (double.TryParse(hms[0], out var h) && double.TryParse(hms[1], out var m) &&
            double.TryParse(hms[2], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var sec))
            return h * 3600 + m * 60 + sec;
        return -1;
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
}
