using System;
using System.IO;
using System.Runtime.InteropServices;

namespace MarukoToolbox.Core;

/// <summary>
/// Lightweight native Win32 system tray icon (Shell_NotifyIconW) with zero extra package dependencies.
/// Must be created and disposed on the UI thread so window messages run on the UI message pump.
/// Uses a hidden top-level window (not HWND_MESSAGE) so it receives Explorer's TaskbarCreated broadcast.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const uint WM_NULL = 0x0000;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_CANCELMODE = 0x001F;
    private const uint WM_CONTEXTMENU = 0x007B;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_DPICHANGED = 0x02E0;
    private const uint WM_APP = 0x8000;
    private const uint WM_TRAYICON = WM_APP + 1;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;

    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x00000010;
    private const int SM_CXSMICON = 49;
    private const int SM_CYSMICON = 50;
    private const int IDI_APPLICATION = 32512;

    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_NONOTIFY = 0x0080;
    private const uint TPM_RETURNCMD = 0x0100;

    private const uint MenuCmdShowMain = 1001;
    private const uint MenuCmdShowQueue = 1002;
    private const uint MenuCmdExit = 1003;
    private const int MaxTipChars = 127;

    private readonly string? _iconPath;
    private readonly Action _onShowMain;
    private readonly Action _onShowQueue;
    private readonly Action _onExit;
    private readonly WndProcDelegate _wndProc;
    private readonly string _className;
    private readonly IntPtr _hInstance;
    private readonly uint _taskbarCreatedMsg;

    private IntPtr _hwnd;
    private IntPtr _hIcon;
    private bool _ownsIcon;
    private bool _classRegistered;
    private bool _added;
    private bool _showRequested;
    private bool _menuOpen;
    private bool _pendingDestroy;
    private bool _disposed;
    private string _tooltip;

    public bool IsActive => !_disposed && _added && _hwnd != IntPtr.Zero;

    public TrayIcon(string? iconPath, string tooltip, Action onShowMain, Action onShowQueue, Action onExit)
    {
        _iconPath = iconPath;
        _onShowMain = onShowMain;
        _onShowQueue = onShowQueue;
        _onExit = onExit;
        _tooltip = TruncateTip(tooltip);
        _wndProc = WndProc;
        _className = $"MarukoToolbox_TrayHost_{Environment.ProcessId}_{Guid.NewGuid():N}";
        _hInstance = GetModuleHandleW(null);
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");

        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = _hInstance,
            lpszClassName = _className,
        };

        if (RegisterClassExW(ref wc) != 0)
            _classRegistered = true;

        if (_classRegistered)
        {
            _hwnd = CreateWindowExW(
                0,
                _className,
                string.Empty,
                0,
                0, 0, 0, 0,
                IntPtr.Zero,
                IntPtr.Zero,
                _hInstance,
                IntPtr.Zero);
        }

        _hIcon = LoadTrayIcon(iconPath, out _ownsIcon);
    }

    public void Show()
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;
        _showRequested = true;
        var nid = CreateNotifyData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
        if (Shell_NotifyIconW(_added ? NIM_MODIFY : NIM_ADD, ref nid))
            _added = true;
    }

    public void UpdateTooltip(string tooltip)
    {
        var truncated = TruncateTip(tooltip);
        if (string.Equals(_tooltip, truncated, StringComparison.Ordinal)) return;
        _tooltip = truncated;
        if (_disposed || !_added || _hwnd == IntPtr.Zero) return;
        var nid = CreateNotifyData(NIF_TIP);
        Shell_NotifyIconW(NIM_MODIFY, ref nid);
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    ~TrayIcon()
    {
        Dispose(disposing: false);
    }

    private void Dispose(bool disposing)
    {
        if (_disposed) return;
        _disposed = true;
        _showRequested = false;

        if (_added && _hwnd != IntPtr.Zero)
        {
            var nid = CreateNotifyData(0);
            Shell_NotifyIconW(NIM_DELETE, ref nid);
            _added = false;
        }

        if (disposing)
        {
            if (_menuOpen && _hwnd != IntPtr.Zero)
            {
                _pendingDestroy = true;
                PostMessageW(_hwnd, WM_CANCELMODE, IntPtr.Zero, IntPtr.Zero);
                return;
            }
            DestroyNativeResources();
        }
        else
        {
            if (_hwnd != IntPtr.Zero)
            {
                PostMessageW(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                _hwnd = IntPtr.Zero;
            }
            if (_ownsIcon && _hIcon != IntPtr.Zero)
            {
                DestroyIcon(_hIcon);
                _hIcon = IntPtr.Zero;
                _ownsIcon = false;
            }
        }
    }

    private void DestroyNativeResources()
    {
        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        if (_classRegistered)
        {
            UnregisterClassW(_className, _hInstance);
            _classRegistered = false;
        }

        if (_ownsIcon && _hIcon != IntPtr.Zero)
        {
            DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
            _ownsIcon = false;
        }
    }

    private NOTIFYICONDATAW CreateNotifyData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = WM_TRAYICON,
        hIcon = _hIcon,
        szTip = _tooltip,
    };

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (!_disposed)
        {
            if (msg == WM_TRAYICON)
            {
                int mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
                if (mouseMsg is (int)WM_LBUTTONUP or (int)WM_LBUTTONDBLCLK)
                {
                    if (!_menuOpen) _onShowMain();
                    return IntPtr.Zero;
                }
                if (mouseMsg is (int)WM_RBUTTONUP or (int)WM_CONTEXTMENU)
                {
                    ShowContextMenu();
                    return IntPtr.Zero;
                }
            }
            else if (msg == WM_DPICHANGED)
            {
                long wp = wParam.ToInt64();
                int dpiX = (int)(wp & 0xFFFF);
                int dpiY = (int)((wp >> 16) & 0xFFFF);
                ReloadIconForDpi(dpiX, dpiY);
                return IntPtr.Zero;
            }
            else if (_taskbarCreatedMsg != 0 && msg == _taskbarCreatedMsg && _showRequested)
            {
                var nid = CreateNotifyData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
                _added = Shell_NotifyIconW(NIM_ADD, ref nid);
                return IntPtr.Zero;
            }
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        if (_menuOpen || _disposed || _hwnd == IntPtr.Zero) return;
        _menuOpen = true;
        uint cmd = 0;
        try
        {
            var hMenu = CreatePopupMenu();
            if (hMenu == IntPtr.Zero) return;
            try
            {
                AppendMenuW(hMenu, MF_STRING, new UIntPtr(MenuCmdShowMain), L.T("显示主界面"));
                AppendMenuW(hMenu, MF_STRING, new UIntPtr(MenuCmdShowQueue), L.T("显示任务列表"));
                AppendMenuW(hMenu, MF_SEPARATOR, UIntPtr.Zero, null);
                AppendMenuW(hMenu, MF_STRING, new UIntPtr(MenuCmdExit), L.T("退出软件"));

                GetCursorPos(out var pt);
                // MSDN KB135788: foreground the owner window before TrackPopupMenuEx so clicking outside dismisses it.
                SetForegroundWindow(_hwnd);
                cmd = TrackPopupMenuEx(hMenu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, pt.X, pt.Y, _hwnd, IntPtr.Zero);
                PostMessageW(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            }
            finally
            {
                DestroyMenu(hMenu);
            }
        }
        finally
        {
            _menuOpen = false;
            if (_pendingDestroy)
            {
                _pendingDestroy = false;
                DestroyNativeResources();
            }
        }

        if (_disposed) return;
        switch (cmd)
        {
            case MenuCmdShowMain:
                _onShowMain();
                break;
            case MenuCmdShowQueue:
                _onShowQueue();
                break;
            case MenuCmdExit:
                _onExit();
                break;
        }
    }

    private void ReloadIconForDpi(int dpiX, int dpiY)
    {
        if (_disposed || string.IsNullOrWhiteSpace(_iconPath) || !File.Exists(_iconPath)) return;
        int cx = dpiX > 0 ? Math.Max(16, (int)Math.Round(16.0 * dpiX / 96.0)) : GetSystemMetrics(SM_CXSMICON);
        int cy = dpiY > 0 ? Math.Max(16, (int)Math.Round(16.0 * dpiY / 96.0)) : GetSystemMetrics(SM_CYSMICON);
        if (cx <= 0) cx = 16;
        if (cy <= 0) cy = 16;
        var newIcon = LoadImageW(IntPtr.Zero, _iconPath, IMAGE_ICON, cx, cy, LR_LOADFROMFILE);
        if (newIcon == IntPtr.Zero) return;

        var oldIcon = _hIcon;
        var oldOwned = _ownsIcon;
        _hIcon = newIcon;
        _ownsIcon = true;

        if (_added && _hwnd != IntPtr.Zero)
        {
            var nid = CreateNotifyData(NIF_ICON);
            Shell_NotifyIconW(NIM_MODIFY, ref nid);
        }

        if (oldOwned && oldIcon != IntPtr.Zero)
            DestroyIcon(oldIcon);
    }

    private static IntPtr LoadTrayIcon(string? iconPath, out bool ownsIcon)
    {
        if (!string.IsNullOrWhiteSpace(iconPath) && File.Exists(iconPath))
        {
            int cx = GetSystemMetrics(SM_CXSMICON);
            int cy = GetSystemMetrics(SM_CYSMICON);
            if (cx <= 0) cx = 16;
            if (cy <= 0) cy = 16;
            var hIcon = LoadImageW(IntPtr.Zero, iconPath, IMAGE_ICON, cx, cy, LR_LOADFROMFILE);
            if (hIcon != IntPtr.Zero)
            {
                ownsIcon = true;
                return hIcon;
            }
        }
        ownsIcon = false;
        return LoadIconW(IntPtr.Zero, new IntPtr(IDI_APPLICATION));
    }

    private static string TruncateTip(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text.Length > MaxTipChars ? text[..MaxTipChars] : text;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string? szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string? szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW([MarshalAs(UnmanagedType.LPWStr)] string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClassW([MarshalAs(UnmanagedType.LPWStr)] string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        [MarshalAs(UnmanagedType.LPWStr)] string lpClassName,
        [MarshalAs(UnmanagedType.LPWStr)] string lpWindowName,
        uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW([MarshalAs(UnmanagedType.LPWStr)] string lpString);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(
        IntPtr hInst,
        [MarshalAs(UnmanagedType.LPWStr)] string name,
        uint type,
        int cx, int cy,
        uint fuLoad);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, [MarshalAs(UnmanagedType.LPWStr)] string? lpNewItem);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hWnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
