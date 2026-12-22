using System;
using System.Runtime.InteropServices;

namespace MarukoToolbox.Core;

public enum TaskbarProgressState
{
    NoProgress = 0,
    Indeterminate = 1,
    Normal = 2,
    Error = 4,
    Paused = 8,
}

/// <summary>Updates the Windows taskbar icon progress overlay via COM ITaskbarList3.</summary>
public static class TaskbarProgress
{
    private static ITaskbarList3? _instance;
    private static bool _initFailed;

    public static void SetState(IntPtr hwnd, TaskbarProgressState state)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            Get()?.SetProgressState(hwnd, (TbpFlag)state);
        }
        catch { }
    }

    public static void SetValue(IntPtr hwnd, double fraction)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var clamped = Math.Clamp(fraction, 0, 1);
            Get()?.SetProgressValue(hwnd, (ulong)Math.Round(clamped * 1000), 1000);
        }
        catch { }
    }

    private static ITaskbarList3? Get()
    {
        if (_instance != null) return _instance;
        if (_initFailed) return null;
        try
        {
            var obj = new CTaskbarList();
            var list = (ITaskbarList3)obj;
            list.HrInit();
            _instance = list;
            return _instance;
        }
        catch
        {
            _initFailed = true;
            return null;
        }
    }

    private enum TbpFlag
    {
        NoProgress = 0,
        Indeterminate = 1,
        Normal = 2,
        Error = 4,
        Paused = 8,
    }

    [ComImport]
    [Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
    [ClassInterface(ClassInterfaceType.None)]
    private class CTaskbarList { }

    [ComImport]
    [Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        [PreserveSig] void HrInit();
        [PreserveSig] void AddTab(IntPtr hwnd);
        [PreserveSig] void DeleteTab(IntPtr hwnd);
        [PreserveSig] void ActivateTab(IntPtr hwnd);
        [PreserveSig] void SetActiveAlt(IntPtr hwnd);
        [PreserveSig] void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);
        [PreserveSig] void SetProgressValue(IntPtr hwnd, ulong ullCompleted, ulong ullTotal);
        [PreserveSig] void SetProgressState(IntPtr hwnd, TbpFlag tbpFlags);
    }
}
