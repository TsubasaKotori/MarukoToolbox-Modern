using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace MarukoToolbox.Core;

/// <summary>
/// In-memory first-frame timing baseline: process start → window activated → first page frame,
/// plus per page-switch construct / first-frame samples. Samples are bounded and also forwarded
/// to the trace sink so performance changes can be compared against numbers, not only memory.
/// </summary>
public static class PerfTrace
{
    private const int Capacity = 16;
    private static readonly DateTime ProcessStartLocal = GetProcessStart();
    private static readonly object Gate = new();
    private static readonly List<Sample> Samples = new();

    /// <summary>Optional trace sink; the app wires this to App.Trace so Core stays unit-testable.</summary>
    public static Action<string>? TraceSink { get; set; }

    public sealed record Sample(string Key, double ConstructMs, double FirstFrameMs, DateTime AtUtc);

    /// <summary>Milliseconds from process start until the main window was activated.</summary>
    public static double? StartupToWindowActiveMs { get; private set; }

    /// <summary>Milliseconds from process start until the first page reported its first frame.</summary>
    public static double? StartupToFirstPageMs { get; private set; }

    public static double SinceProcessStartMs() => Math.Max(0, (DateTime.Now - ProcessStartLocal).TotalMilliseconds);

    public static void MarkWindowActive()
    {
        StartupToWindowActiveMs ??= SinceProcessStartMs();
        TraceSink?.Invoke($"perf: window active at {StartupToWindowActiveMs:0} ms since process start");
    }

    /// <summary>
    /// Records one page switch. <paramref name="constructMs"/> is the time spent building the page
    /// (0 when the current instance was reused); <paramref name="firstFrameMs"/> is the latency
    /// from the start of the switch to the first rendering tick after the page was attached.
    /// </summary>
    public static void RecordPageSwitch(string key, double constructMs, double firstFrameMs)
    {
        lock (Gate)
        {
            Samples.Add(new Sample(key, constructMs, firstFrameMs, DateTime.Now));
            if (Samples.Count > Capacity) Samples.RemoveAt(0);
        }
        if (StartupToFirstPageMs is null)
        {
            StartupToFirstPageMs = SinceProcessStartMs();
            TraceSink?.Invoke($"perf: first page '{key}' frame at {StartupToFirstPageMs:0} ms since process start (build {constructMs:0} ms, switch→frame {firstFrameMs:0} ms)");
        }
        else
        {
            TraceSink?.Invoke($"perf: page '{key}' build {constructMs:0} ms, switch→frame {firstFrameMs:0} ms");
        }
    }

    /// <summary>One-line summary for the diagnostics card; empty when nothing was measured yet.</summary>
    public static string Describe()
    {
        var parts = new List<string>();
        if (StartupToWindowActiveMs is { } active)
            parts.Add($"{(L.IsEnglish ? "startup→window active" : "启动→窗口激活")} {active:0} ms");
        if (StartupToFirstPageMs is { } first)
            parts.Add($"{(L.IsEnglish ? "startup→first frame" : "启动→首帧")} {first:0} ms");
        Sample? last;
        lock (Gate) last = Samples.Count == 0 ? null : Samples[^1];
        if (last != null)
            parts.Add($"{(L.IsEnglish ? "last switch" : "最近切页")} {last.Key}: {(L.IsEnglish ? "build" : "构建")} {last.ConstructMs:0} ms / {(L.IsEnglish ? "first frame" : "首帧")} {last.FirstFrameMs:0} ms");
        return parts.Count == 0 ? "" : string.Join(L.IsEnglish ? "; " : "；", parts);
    }

    private static DateTime GetProcessStart()
    {
        try { return Process.GetCurrentProcess().StartTime; }
        catch { return DateTime.Now; }
    }
}
