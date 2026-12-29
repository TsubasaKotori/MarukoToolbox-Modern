using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace MarukoToolbox.Core;

public enum SingleInstanceAcquireStatus
{
    Acquired,
    AlreadyRunning,
    Failed,
}

public readonly record struct SingleInstanceAcquireResult(
    SingleInstanceAcquireStatus Status,
    SingleInstance? Instance,
    string? ErrorMessage = null);

/// <summary>
/// Per-user single-instance guard with an auto-reset named event so re-launching the app
/// brings the existing (or tray-hidden) window to the front instead of spawning duplicate
/// tray icons. Pass <c>--multi</c> on the command line to run an independent extra instance.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    public const string DefaultMutexName = @"Local\MarukoToolboxModern_SingleInstance_v1";
    public const string DefaultActivateEventName = @"Local\MarukoToolboxModern_Activate_v1";
    public const string MultiFlag = "--multi";

    private const uint ASFW_ANY = unchecked((uint)-1);

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activateEvent;
    private RegisteredWaitHandle? _registeredWait;
    private bool _disposed;

    private SingleInstance(Mutex mutex, EventWaitHandle activateEvent)
    {
        _mutex = mutex;
        _activateEvent = activateEvent;
    }

    public static bool HasMultiFlag(IReadOnlyList<string> argv)
    {
        for (int i = 1; i < argv.Count; i++)
        {
            if (string.Equals(argv[i], MultiFlag, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static string FormatWindowTitle(string baseTitle, bool isMulti) =>
        isMulti ? $"{baseTitle} {MultiFlag}" : baseTitle;

    public static bool ShouldBypassSingleInstance(IReadOnlyList<string> argv)
    {
        for (int i = 1; i < argv.Count; i++)
        {
            if (string.Equals(argv[i], MultiFlag, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(argv[i], "--selftest", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Attempts to claim the single-instance mutex for the current Windows session.
    /// Returns <see langword="null"/> when another instance already owns the mutex or acquisition fails.
    /// </summary>
    public static SingleInstance? TryAcquire(
        string mutexName = DefaultMutexName,
        string activateEventName = DefaultActivateEventName) =>
        TryAcquireDetailed(mutexName, activateEventName).Instance;

    /// <summary>
    /// Attempts to claim the single-instance mutex for the current Windows session,
    /// distinguishing an active duplicate instance from unexpected OS/ACL failures.
    /// </summary>
    public static SingleInstanceAcquireResult TryAcquireDetailed(
        string mutexName = DefaultMutexName,
        string activateEventName = DefaultActivateEventName)
    {
        Mutex? mutex = null;
        bool ownsMutex = false;
        try
        {
            mutex = new Mutex(initiallyOwned: true, name: mutexName, out bool createdNew);
            if (createdNew)
            {
                ownsMutex = true;
            }
            else
            {
                try
                {
                    ownsMutex = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    ownsMutex = true;
                }
                if (!ownsMutex)
                {
                    mutex.Dispose();
                    return new SingleInstanceAcquireResult(SingleInstanceAcquireStatus.AlreadyRunning, null);
                }
            }

            var activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, activateEventName);
            return new SingleInstanceAcquireResult(SingleInstanceAcquireStatus.Acquired, new SingleInstance(mutex, activateEvent));
        }
        catch (Exception ex)
        {
            if (mutex != null)
            {
                if (ownsMutex)
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
                try { mutex.Dispose(); } catch { }
            }
            return new SingleInstanceAcquireResult(SingleInstanceAcquireStatus.Failed, null, ex.Message);
        }
    }

    /// <summary>
    /// Registers a thread-pool wait on the activation event so a secondary launch
    /// restores and focuses the primary window without polling or extra threads.
    /// </summary>
    public void StartListening(Action onActivate)
    {
        if (_disposed || _registeredWait != null) return;
        _registeredWait = ThreadPool.RegisterWaitForSingleObject(
            _activateEvent,
            (_, timedOut) =>
            {
                if (!timedOut && !_disposed)
                {
                    try { onActivate(); } catch { }
                }
            },
            state: null,
            millisecondsTimeOutInterval: Timeout.Infinite,
            executeOnlyOnce: false);
    }

    /// <summary>
    /// Signals the running primary instance to restore and focus its main window.
    /// Retries briefly in case the primary instance is still initializing its event handle.
    /// </summary>
    public static bool SignalPrimaryInstance(
        string activateEventName = DefaultActivateEventName,
        int retryMs = 300)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try { AllowSetForegroundWindow(ASFW_ANY); } catch { }

        var sw = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(activateEventName, out var ev))
                {
                    using (ev)
                    {
                        ev.Set();
                    }
                    return true;
                }
            }
            catch { }

            if (sw.ElapsedMilliseconds >= retryMs) return false;
            Thread.Sleep(40);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        var wait = Interlocked.Exchange(ref _registeredWait, null);
        try { wait?.Unregister(null); } catch { }
        try { _activateEvent.Dispose(); } catch { }
        try { _mutex.ReleaseMutex(); } catch { }
        try { _mutex.Dispose(); } catch { }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);
}
