param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [Parameter(Mandatory = $true)][string]$Out,
    [int]$WaitMs = 2500,
    [int]$DelayMs = 0,
    [int]$Tab = -1,
    [string]$WindowTitle = "",
    [string]$ExtraArgs = ""
)

Add-Type -AssemblyName System.Drawing

# Minimal Win32 helpers for a PrintWindow screenshot of a top-level window.
if (-not ("WinShot" -as [type])) {
    Add-Type -ReferencedAssemblies System.Drawing @"
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public static class WinShot
{
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder text, int max);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr param);
    public delegate bool EnumProc(IntPtr hWnd, IntPtr param);

    public static IntPtr FindWindow(uint pid, string titlePart)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, p) =>
        {
            uint wpid; GetWindowThreadProcessId(h, out wpid);
            if (wpid != pid) return true;
            var sb = new System.Text.StringBuilder(512);
            GetWindowText(h, sb, 512);
            if (sb.Length > 0 && sb.ToString().Contains(titlePart)) { found = h; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static void MakeDpiAware() { SetProcessDPIAware(); }

    public static string Capture(IntPtr hwnd, string path)
    {
        RECT r;
        if (!GetWindowRect(hwnd, out r)) return "GetWindowRect failed";
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0) return "bad size " + w + "x" + h;

        using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                bool ok = PrintWindow(hwnd, hdc, 2); // PW_RENDERFULLCONTENT
                g.ReleaseHdc(hdc);
                if (!ok) return "PrintWindow failed";
            }
            bmp.Save(path, ImageFormat.Png);
        }
        return "ok " + w + "x" + h;
    }
}
"@
}

[WinShot]::MakeDpiAware()

$procName = [System.IO.Path]::GetFileNameWithoutExtension($Exe)

# Always start a fresh instance so that a --tab argument really selects that tab.
Get-Process -Name $procName -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 700

$psi = [System.Diagnostics.ProcessStartInfo]::new($Exe)
$psi.WorkingDirectory = Split-Path $Exe
# Redirect the child's stdio: with inherited pipes the calling shell keeps waiting on this
# command long after the screenshot was written.
$psi.UseShellExecute = $false
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$argParts = @()
if ($Tab -ge 0) { $argParts += "--tab $Tab" }
if ($ExtraArgs -ne "") { $argParts += $ExtraArgs }
$psi.Arguments = ($argParts -join " ")
[void][System.Diagnostics.Process]::Start($psi)

$deadline = (Get-Date).AddSeconds(40)
do {
    Start-Sleep -Milliseconds 400
    $proc = Get-Process -Name $procName -ErrorAction SilentlyContinue |
        Where-Object { $_.MainWindowHandle -ne 0 } |
        Select-Object -First 1
} while (-not $proc -and (Get-Date) -lt $deadline)

if (-not $proc) { "no window"; exit 1 }

$deadline = (Get-Date).AddSeconds(15)
while ($proc.MainWindowHandle -eq 0 -and (Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 250
    $proc.Refresh()
}

if ($proc.MainWindowHandle -eq 0) { "no window"; exit 1 }

$hwnd = $proc.MainWindowHandle
if ($WindowTitle -ne "") {
    $deadline = (Get-Date).AddSeconds(30)
    do {
        $hwnd = [WinShot]::FindWindow([uint32]$proc.Id, $WindowTitle)
        if ($hwnd -eq [IntPtr]::Zero) { Start-Sleep -Milliseconds 500 }
    } while ($hwnd -eq [IntPtr]::Zero -and (Get-Date) -lt $deadline)
    if ($hwnd -eq [IntPtr]::Zero) { "window not found: $WindowTitle"; Get-Process -Name $procName -ErrorAction SilentlyContinue | Stop-Process -Force; exit 1 }
}

[void][WinShot]::SetForegroundWindow($hwnd)
Start-Sleep -Milliseconds 800
if ($DelayMs -gt 0) { Start-Sleep -Milliseconds $DelayMs }
$result = [WinShot]::Capture($hwnd, $Out)
"$result -> $Out"

# Close the launched instance so that the calling shell does not keep its stdio pipe open.
Get-Process -Name $procName -ErrorAction SilentlyContinue | Stop-Process -Force
