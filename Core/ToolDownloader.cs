using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MarukoToolbox.Core;

public sealed record FfmpegDownloadSource(string Key, string Name, string Url, string Note);

/// <summary>
/// Downloads official Windows x64 builds of external components (FFmpeg, MKVToolNix, MediaInfo, HandBrakeCLI)
/// into the user's local app data tools folder so first-time users can get started in one click
/// without manually hunting for binaries. Also exposes the official download sites / mirrors so
/// users can install components themselves.
/// </summary>
public static class ToolDownloader
{
    // ---- FFmpeg ----
    public const string FfmpegSourceGyan = "gyan";
    public const string FfmpegSourceBtbN = "btbn";
    public const string FfmpegSourceCustom = "custom";

    // Official Gyan.dev essentials release zip (stable redirect URL for latest Windows x64 FFmpeg).
    public const string FfmpegEssentialsUrl = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";
    public const string FfmpegEssentialsSha256Url = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip.sha256";
    // BtbN/FFmpeg-Builds GPL "latest" build (full codec set, mirrors GitHub Releases).
    public const string FfmpegBtbNUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";
    public const string FfmpegBtbNSha256Url = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/checksums.sha256";

    private const long MaxDownloadBytes = 2L * 1024 * 1024 * 1024; // 2 GiB
    private const long MaxExtractedTotalBytes = 1536L * 1024 * 1024; // 1.5 GiB
    private const long MaxExtractedEntryBytes = 512L * 1024 * 1024; // 512 MiB
    private static int _downloadBusy;
    private static readonly object ActiveDlCtsGate = new();
    private static CancellationTokenSource? _activeLinkedCts;

    /// <summary>True while any component download/install is currently running in this process.</summary>
    public static bool IsDownloading => Volatile.Read(ref _downloadBusy) != 0;

    /// <summary>Cancels any in-flight component download (called during application shutdown).</summary>
    public static void CancelActiveDownload()
    {
        lock (ActiveDlCtsGate)
        {
            try { _activeLinkedCts?.Cancel(); } catch { }
        }
    }

    private static CancellationToken AcquireDownloadSlot(CancellationToken callerCt, out CancellationTokenSource linkedCts)
    {
        if (Interlocked.CompareExchange(ref _downloadBusy, 1, 0) != 0)
            throw new InvalidOperationException(L.T("已有组件正在下载，请等待当前下载完成后再试。"));
        linkedCts = CancellationTokenSource.CreateLinkedTokenSource(callerCt);
        lock (ActiveDlCtsGate) _activeLinkedCts = linkedCts;
        return linkedCts.Token;
    }

    private static void ReleaseDownloadSlot(CancellationTokenSource? linkedCts)
    {
        lock (ActiveDlCtsGate)
        {
            if (ReferenceEquals(_activeLinkedCts, linkedCts))
                _activeLinkedCts = null;
        }
        linkedCts?.Dispose();
        Interlocked.Exchange(ref _downloadBusy, 0);
    }

    public const string FfmpegOfficialSite = "https://ffmpeg.org/download.html";
    public const string FfmpegGyanSite = "https://www.gyan.dev/ffmpeg/builds/";
    public const string FfmpegBtbNSite = "https://github.com/BtbN/FFmpeg-Builds/releases";

    public static readonly IReadOnlyList<FfmpegDownloadSource> FfmpegSources = new FfmpegDownloadSource[]
    {
        new(FfmpegSourceGyan, "gyan.dev · release essentials", FfmpegEssentialsUrl, "Windows x64 稳定版，体积小，含 ffmpeg / ffprobe / ffplay。"),
        new(FfmpegSourceBtbN, "BtbN · GPL 全功能构建", FfmpegBtbNUrl, "GitHub Releases 上的 GPL 全功能 master 构建，编码器更全。"),
    };

    // ---- MKVToolNix ----
    public const string MkvToolNixSite = "https://mkvtoolnix.download/downloads.html";
    public const string MkvToolNixOlderSite = "https://mkvtoolnix.download/windows/";
    public const string MkvToolNixSourceSite = "https://codeberg.org/mbunkus/mkvtoolnix";
    private const string MkvToolNixFallbackVersion = "104.0";
    private const string MkvToolNixReleaseBase = "https://mkvtoolnix.download/windows/releases/";

    // ---- MediaInfo ----
    public const string MediaInfoSite = "https://mediaarea.net/en/MediaInfo";
    public const string MediaInfoDownloadPage = "https://mediaarea.net/en/MediaInfo/Download/Windows";
    public const string MediaInfoSourceSite = "https://github.com/MediaArea/MediaInfo";
    private const string MediaInfoFallbackVersion = "26.12";
    private const string MediaInfoZipBase = "https://mediaarea.net/download/binary/libmediainfo0/";

    // ---- HandBrake (optional CLI engine, out-of-process only — never libhb / hb.dll) ----
    public const string HandBrakeSite = "https://handbrake.fr/";
    public const string HandBrakeReleaseSite = "https://github.com/HandBrake/HandBrake/releases";
    public const string HandBrakeSourceSite = "https://github.com/HandBrake/HandBrake";
    private const string HandBrakeFallbackVersion = "1.12.0";
    private const string HandBrakeLatestApi = "https://api.github.com/repos/HandBrake/HandBrake/releases/latest";

    // ---- Preview player links ----
    public const string MpvSite = "https://mpv.io/";
    public const string MpvWindowsSite = "https://github.com/shinchiro/mpv-winbuild-cmake/releases";
    public const string PotPlayerSite = "https://potplayer.daum.net/";
    public const string VlcSite = "https://www.videolan.org/vlc/";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("MarukoToolboxModern/0.3");
        return c;
    }

    // ---- Managed tool folders ----

    /// <summary>Folder that receives the copies installed by the integrated downloader (under the user data directory).</summary>
    public static string FfmpegManagedDir => Path.Combine(AppPaths.ManagedToolsDir, "ffmpeg");
    public static string FfmpegManagedBinDir => Path.Combine(FfmpegManagedDir, "bin");
    public static string MkvToolNixManagedDir => Path.Combine(AppPaths.ManagedToolsDir, "mkvtoolnix");
    public static string MediaInfoManagedDir => Path.Combine(AppPaths.ManagedToolsDir, "mediainfo");
    public static string HandBrakeManagedDir => Path.Combine(AppPaths.ManagedToolsDir, "handbrake");

    /// <summary>
    /// True when <paramref name="path"/> points to a strict descendant of <paramref name="folder"/>
    /// (both normalized to full paths, compared case-insensitively).
    /// </summary>
    public static bool IsPathInside(string? folder, string? path)
    {
        if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (root.Length == 0 || full.Length == 0) return false;
            var prefix = root + Path.DirectorySeparatorChar;
            return full.Length > prefix.Length && full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// Deletes a component folder created by the integrated downloader. Refuses anything outside the
    /// managed tools root, so a stale or hand-edited settings path can never wipe other user data.
    /// </summary>
    public static void DeleteManagedFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) || !IsPathInside(AppPaths.ManagedToolsDir, folder))
            throw new InvalidOperationException(L.T("只能删除应用数据目录中由集成下载安装的组件。"));
        var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (Directory.Exists(full)) Directory.Delete(full, recursive: true);
    }

    public readonly record struct DownloadProgress(double Fraction, long BytesReceived, long? TotalBytes, string Stage);

    public static bool IsHttpsUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps;

    /// <summary>Validates remote download URLs (HTTPS required to prevent MITM tampering).</summary>
    public static bool IsHttpUrl(string? url) => IsHttpsUrl(url);

    /// <summary>Resolves the FFmpeg download URL for the chosen source (or a validated HTTPS custom mirror URL).</summary>
    public static string ResolveFfmpegUrl(string? source, string? customUrl)
    {
        var key = string.IsNullOrWhiteSpace(source) ? FfmpegSourceGyan : source.Trim().ToLowerInvariant();
        if (key == FfmpegSourceCustom)
        {
            var url = (customUrl ?? "").Trim();
            if (!IsHttpsUrl(url))
                throw new InvalidOperationException(L.T("下载地址无效（自定义镜像仅支持 https）。"));
            return url;
        }
        if (key == FfmpegSourceBtbN) return FfmpegBtbNUrl;
        return FfmpegEssentialsUrl;
    }

    /// <summary>Returns the official SHA-256 checksum URL for built-in FFmpeg sources, or null for custom mirrors.</summary>
    public static string? ResolveFfmpegSha256Url(string? source)
    {
        var key = string.IsNullOrWhiteSpace(source) ? FfmpegSourceGyan : source.Trim().ToLowerInvariant();
        return key switch
        {
            FfmpegSourceCustom => null,
            FfmpegSourceBtbN => FfmpegBtbNSha256Url,
            _ => FfmpegEssentialsSha256Url,
        };
    }

    /// <summary>
    /// Parses a single hex SHA-256 digest from either a bare hash file (gyan.dev .sha256)
    /// or a multi-line checksum manifest (BtbN checksums.sha256).
    /// </summary>
    public static string? ParseSha256ForFile(string checksumText, string expectedFileName)
    {
        if (string.IsNullOrWhiteSpace(checksumText)) return null;
        var lines = checksumText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines)
        {
            if (line.Length == 64 && line.All(Uri.IsHexDigit))
                return line.ToLowerInvariant();
            var m = Regex.Match(line, @"^([0-9a-fA-F]{64})\s+\*?(.+)$");
            if (!m.Success) continue;
            var file = m.Groups[2].Value.Trim();
            var fileName = Path.GetFileName(file.Replace('\\', '/'));
            if (string.Equals(fileName, expectedFileName, StringComparison.OrdinalIgnoreCase))
                return m.Groups[1].Value.ToLowerInvariant();
        }
        return null;
    }

    /// <summary>
    /// Downloads and extracts ffmpeg.exe, ffprobe.exe (and ffplay.exe if present) into
    /// %LOCALAPPDATA%\MarukoToolbox\tools\ffmpeg\bin and returns the resolved ffmpeg.exe path.
    /// </summary>
    public static async Task<string> DownloadFfmpegAsync(
        Action<DownloadProgress>? onProgress,
        CancellationToken ct,
        string? source = null,
        string? customUrl = null)
    {
        var url = ResolveFfmpegUrl(source, customUrl);
        var shaUrl = ResolveFfmpegSha256Url(source);
        ct = AcquireDownloadSlot(ct, out var linkedCts);
        var tempZip = AppPaths.NewTempFile("ffmpeg-dl", ".zip");
        var targetBin = FfmpegManagedBinDir;
        Directory.CreateDirectory(targetBin);

        try
        {
            onProgress?.Invoke(new DownloadProgress(0, 0, null, L.T("正在连接官方 FFmpeg 发布源…")));
            await DownloadToFileAsync(url, tempZip, L.T("正在下载 FFmpeg…"), 0, 0.80, onProgress, ct).ConfigureAwait(false);

            if (shaUrl != null)
            {
                onProgress?.Invoke(new DownloadProgress(0.83, 0, null, L.T("正在校验 FFmpeg SHA-256…")));
                var checksumText = await GetStringAsync(shaUrl, ct).ConfigureAwait(false);
                var expectedName = Path.GetFileName(new Uri(url).AbsolutePath);
                var expectedHash = ParseSha256ForFile(checksumText, expectedName)
                    ?? throw new InvalidOperationException(L.T("无法从官方校验文件解析 SHA-256 摘要，已取消安装。"));
                await VerifySha256Async(tempZip, expectedHash, ct).ConfigureAwait(false);
            }

            onProgress?.Invoke(new DownloadProgress(0.88, 0, null, L.T("正在解压 ffmpeg / ffprobe…")));
            using (var zip = ZipFile.OpenRead(tempZip))
            {
                var wanted = new[] { "ffmpeg.exe", "ffprobe.exe", "ffplay.exe" };
                int extracted = 0;
                long totalExtracted = 0;
                foreach (var entry in zip.Entries)
                {
                    if (IsZipSymlink(entry))
                        throw new InvalidOperationException(L.T("压缩包中包含符号链接，已停止解压：") + entry.FullName);
                    var name = Path.GetFileName(entry.FullName);
                    if (!wanted.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                    var outPath = Path.Combine(targetBin, name);
                    if (!IsPathInside(targetBin, outPath))
                        throw new InvalidOperationException(L.T("压缩包中包含不安全的路径，已停止解压：") + entry.FullName);
                    var tmpOut = outPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                    try
                    {
                        ExtractZipEntrySafely(entry, tmpOut, ref totalExtracted, ct);
                        File.Move(tmpOut, outPath, overwrite: true);
                        extracted++;
                    }
                    finally
                    {
                        try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { }
                    }
                }
                if (extracted == 0)
                    throw new InvalidOperationException(L.T("下载包中未找到 ffmpeg.exe。"));
            }

            var ffmpegExe = Path.Combine(targetBin, "ffmpeg.exe");
            if (!File.Exists(ffmpegExe))
                throw new InvalidOperationException(L.T("解压完成后未找到 ffmpeg.exe。"));

            onProgress?.Invoke(new DownloadProgress(1, 0, null, L.T("FFmpeg 安装完成")));
            return ffmpegExe;
        }
        finally
        {
            ReleaseDownloadSlot(linkedCts);
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
        }
    }

    // ---- MKVToolNix ----

    public static string MkvToolNixUrl(string version) =>
        $"{MkvToolNixReleaseBase}{version}/mkvtoolnix-64-bit-{version}.7z";

    /// <summary>Scrapes the official MKVToolNix downloads page for the latest 64-bit portable version, falling back to a pinned one.</summary>
    public static async Task<string> ResolveLatestMkvToolNixVersionAsync(CancellationToken ct)
    {
        try
        {
            var html = await GetStringAsync(MkvToolNixSite, ct).ConfigureAwait(false);
            var m = Regex.Match(html, @"mkvtoolnix-64-bit-(\d+(?:\.\d+)+)\.7z", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value;
        }
        catch (OperationCanceledException) { throw; }
        catch { /* offline or layout changed: fall back to the pinned version */ }
        return MkvToolNixFallbackVersion;
    }

    /// <summary>
    /// Downloads the MKVToolNix 64-bit portable 7z archive, extracts it with the system tar.exe and copies
    /// mkvmerge.exe / mkvextract.exe / mkvinfo.exe / mkvpropedit.exe into %LOCALAPPDATA%\MarukoToolbox\tools\mkvtoolnix.
    /// Returns the resolved mkvmerge.exe path.
    /// </summary>
    public static async Task<string> DownloadMkvToolNixAsync(Action<DownloadProgress>? onProgress, CancellationToken ct)
    {
        ct = AcquireDownloadSlot(ct, out var linkedCts);
        var archive = AppPaths.NewTempFile("mkvtoolnix-dl", ".7z");
        var extractDir = Path.Combine(AppPaths.SessionTempDir, "mkvtoolnix-extract-" + Guid.NewGuid().ToString("N")[..8]);
        var target = MkvToolNixManagedDir;
        Directory.CreateDirectory(target);

        try
        {
            onProgress?.Invoke(new DownloadProgress(0, 0, null, L.T("正在获取 MKVToolNix 最新版本…")));
            var version = await ResolveLatestMkvToolNixVersionAsync(ct).ConfigureAwait(false);
            var url = MkvToolNixUrl(version);
            await DownloadToFileAsync(url, archive, L.T("正在下载 MKVToolNix…"), 0, 0.75, onProgress, ct).ConfigureAwait(false);
            onProgress?.Invoke(new DownloadProgress(0.8, 0, null, L.T("正在解压 MKVToolNix…")));
            Directory.CreateDirectory(extractDir);
            await Task.Run(() => Extract7z(archive, extractDir, ct), ct).ConfigureAwait(false);

            ValidateExtractedDirectory(extractDir);

            var wanted = new[] { "mkvmerge.exe", "mkvextract.exe", "mkvinfo.exe", "mkvpropedit.exe" };
            int copied = 0;
            foreach (var exe in wanted)
            {
                var found = Directory.EnumerateFiles(extractDir, exe, SearchOption.AllDirectories).FirstOrDefault();
                if (found == null) continue;
                if (!IsPathInside(extractDir, found))
                    throw new InvalidOperationException(L.T("压缩包中包含不安全的路径，已停止解压：") + exe);
                File.Copy(found, Path.Combine(target, exe), overwrite: true);
                copied++;
            }

            var mkvmerge = Path.Combine(target, "mkvmerge.exe");
            if (copied == 0 || !File.Exists(mkvmerge))
                throw new InvalidOperationException(L.T("下载包中未找到 mkvmerge.exe。"));

            onProgress?.Invoke(new DownloadProgress(1, 0, null, L.T("MKVToolNix 安装完成")));
            return mkvmerge;
        }
        finally
        {
            ReleaseDownloadSlot(linkedCts);
            try { if (File.Exists(archive)) File.Delete(archive); } catch { }
            try { if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true); } catch { }
        }
    }

    // ---- MediaInfo ----

    public static string MediaInfoZipUrl(string version) =>
        $"{MediaInfoZipBase}{version}/MediaInfo_DLL_{version}_Windows_x64_WithoutInstaller.zip";

    /// <summary>Scrapes the MediaInfo download page for the latest Windows x64 DLL (without installer) version.</summary>
    public static async Task<string> ResolveLatestMediaInfoVersionAsync(CancellationToken ct)
    {
        try
        {
            var html = await GetStringAsync(MediaInfoDownloadPage, ct).ConfigureAwait(false);
            var m = Regex.Match(html, @"MediaInfo_DLL_(\d+(?:\.\d+)+)_Windows_x64_WithoutInstaller\.zip", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value;
        }
        catch (OperationCanceledException) { throw; }
        catch { /* offline or layout changed: fall back to the pinned version */ }
        return MediaInfoFallbackVersion;
    }

    /// <summary>
    /// Downloads the official MediaInfo x64 DLL zip and extracts MediaInfo.dll into
    /// %LOCALAPPDATA%\MarukoToolbox\tools\mediainfo, returning the resolved DLL path.
    /// </summary>
    public static async Task<string> DownloadMediaInfoAsync(Action<DownloadProgress>? onProgress, CancellationToken ct)
    {
        ct = AcquireDownloadSlot(ct, out var linkedCts);
        var tempZip = AppPaths.NewTempFile("mediainfo-dl", ".zip");
        var target = MediaInfoManagedDir;
        Directory.CreateDirectory(target);

        try
        {
            onProgress?.Invoke(new DownloadProgress(0, 0, null, L.T("正在获取 MediaInfo 最新版本…")));
            var version = await ResolveLatestMediaInfoVersionAsync(ct).ConfigureAwait(false);
            var url = MediaInfoZipUrl(version);
            await DownloadToFileAsync(url, tempZip, L.T("正在下载 MediaInfo…"), 0, 0.85, onProgress, ct).ConfigureAwait(false);
            onProgress?.Invoke(new DownloadProgress(0.9, 0, null, L.T("正在解压 MediaInfo…")));
            using (var zip = ZipFile.OpenRead(tempZip))
            {
                ZipArchiveEntry? dll = null;
                foreach (var entry in zip.Entries)
                {
                    if (IsZipSymlink(entry))
                        throw new InvalidOperationException(L.T("压缩包中包含符号链接，已停止解压：") + entry.FullName);
                    if (!string.Equals(Path.GetFileName(entry.FullName), "MediaInfo.dll", StringComparison.OrdinalIgnoreCase)) continue;
                    // Prefer an x64 path if the archive ever ships several architectures side by side.
                    if (dll == null || entry.FullName.Contains("x64", StringComparison.OrdinalIgnoreCase)) dll = entry;
                }
                if (dll == null)
                    throw new InvalidOperationException(L.T("下载包中未找到 MediaInfo.dll。"));
                var outPath = Path.Combine(target, "MediaInfo.dll");
                var tmpOut = outPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                try
                {
                    long totalExtracted = 0;
                    ExtractZipEntrySafely(dll, tmpOut, ref totalExtracted, ct);
                    // A previous read may have loaded this DLL into the process; release it so the replace succeeds.
                    MediaInfoNative.Unload();
                    File.Move(tmpOut, outPath, overwrite: true);
                }
                finally
                {
                    try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { }
                }
            }

            var dllPath = Path.Combine(target, "MediaInfo.dll");
            if (!File.Exists(dllPath))
                throw new InvalidOperationException(L.T("解压完成后未找到 MediaInfo.dll。"));

            onProgress?.Invoke(new DownloadProgress(1, 0, null, L.T("MediaInfo 安装完成")));
            return dllPath;
        }
        finally
        {
            ReleaseDownloadSlot(linkedCts);
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
        }
    }

    // ---- HandBrake ----

    /// <summary>Official GitHub release asset URL of the Windows x64 HandBrakeCLI zip for a given version.</summary>
    public static string HandBrakeZipUrl(string version) =>
        $"https://github.com/HandBrake/HandBrake/releases/download/{version}/HandBrakeCLI-{version}-win-x86_64.zip";

    /// <summary>Reads the latest HandBrake release tag from the GitHub API; falls back to the pinned version offline.</summary>
    public static async Task<string> ResolveLatestHandBrakeVersionAsync(CancellationToken ct)
    {
        try
        {
            var json = await GetStringAsync(HandBrakeLatestApi, ct).ConfigureAwait(false);
            var m = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\"");
            if (m.Success) return m.Groups[1].Value;
        }
        catch (OperationCanceledException) { throw; }
        catch { /* offline or rate limited: fall back to the pinned version */ }
        return HandBrakeFallbackVersion;
    }

    /// <summary>
    /// Downloads the official HandBrakeCLI Windows x64 zip and extracts HandBrakeCLI.exe into
    /// %LOCALAPPDATA%\MarukoToolbox\tools\handbrake, returning the resolved executable path.
    /// Only the single CLI executable is extracted; no installer and no libhb DLL is bundled.
    /// </summary>
    public static async Task<string> DownloadHandBrakeAsync(Action<DownloadProgress>? onProgress, CancellationToken ct)
    {
        ct = AcquireDownloadSlot(ct, out var linkedCts);
        var tempZip = AppPaths.NewTempFile("handbrake-dl", ".zip");
        var target = HandBrakeManagedDir;
        Directory.CreateDirectory(target);

        try
        {
            onProgress?.Invoke(new DownloadProgress(0, 0, null, L.T("正在获取 HandBrake 最新版本…")));
            var version = await ResolveLatestHandBrakeVersionAsync(ct).ConfigureAwait(false);
            var url = HandBrakeZipUrl(version);
            await DownloadToFileAsync(url, tempZip, L.T("正在下载 HandBrakeCLI…"), 0, 0.85, onProgress, ct).ConfigureAwait(false);
            onProgress?.Invoke(new DownloadProgress(0.9, 0, null, L.T("正在解压 HandBrakeCLI…")));
            using (var zip = ZipFile.OpenRead(tempZip))
            {
                ZipArchiveEntry? exe = null;
                foreach (var entry in zip.Entries)
                {
                    if (IsZipSymlink(entry))
                        throw new InvalidOperationException(L.T("压缩包中包含符号链接，已停止解压：") + entry.FullName);
                    if (!string.Equals(Path.GetFileName(entry.FullName), "HandBrakeCLI.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    // Prefer an x86_64 path if the archive ever ships several architectures side by side.
                    if (exe == null || entry.FullName.Contains("x86_64", StringComparison.OrdinalIgnoreCase) || entry.FullName.Contains("x64", StringComparison.OrdinalIgnoreCase))
                        exe = entry;
                }
                if (exe == null)
                    throw new InvalidOperationException(L.T("下载包中未找到 HandBrakeCLI.exe。"));
                var outPath = Path.Combine(target, "HandBrakeCLI.exe");
                var tmpOut = outPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                try
                {
                    long totalExtracted = 0;
                    ExtractZipEntrySafely(exe, tmpOut, ref totalExtracted, ct);
                    File.Move(tmpOut, outPath, overwrite: true);
                }
                finally
                {
                    try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { }
                }
            }

            var exePath = Path.Combine(target, "HandBrakeCLI.exe");
            if (!File.Exists(exePath))
                throw new InvalidOperationException(L.T("解压完成后未找到 HandBrakeCLI.exe。"));

            onProgress?.Invoke(new DownloadProgress(1, 0, null, L.T("HandBrake 安装完成")));
            return exePath;
        }
        finally
        {
            ReleaseDownloadSlot(linkedCts);
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
        }
    }

    // ---- Shared helpers ----

    private static async Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        if (resp.RequestMessage?.RequestUri is { } finalUri && finalUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException(L.T("下载连接被重定向至不安全的 HTTP 地址，已中止。"));
        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private static async Task VerifySha256Async(string filePath, string expectedHex, CancellationToken ct)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        var hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        var actualHex = Convert.ToHexString(hash).ToLowerInvariant();
        if (!string.Equals(actualHex, expectedHex, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(L.F("SHA-256 校验失败（预期 {0}，实际 {1}），已删除下载文件。",
                "SHA-256 verification failed (expected {0}, got {1}).", expectedHex[..Math.Min(12, expectedHex.Length)], actualHex[..Math.Min(12, actualHex.Length)]));
    }

    private static bool IsZipSymlink(ZipArchiveEntry entry)
    {
        var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
        return unixMode == 0xA000;
    }

    private static void ExtractZipEntrySafely(ZipArchiveEntry entry, string destPath, ref long totalExtracted, CancellationToken ct)
    {
        if (entry.Length > MaxExtractedEntryBytes)
            throw new InvalidOperationException(L.T("压缩包内单个文件超出大小限制，已停止解压：") + entry.FullName);

        using var src = entry.Open();
        using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920);
        var buf = new byte[81920];
        long entryBytes = 0;
        int read;
        while ((read = src.Read(buf, 0, buf.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            entryBytes += read;
            totalExtracted += read;
            if (entryBytes > MaxExtractedEntryBytes || totalExtracted > MaxExtractedTotalBytes)
                throw new InvalidOperationException(L.T("解压总大小超出安全限制，已停止解压。"));
            dst.Write(buf, 0, read);
        }
    }

    private static async Task DownloadToFileAsync(
        string url,
        string dest,
        string stage,
        double from,
        double to,
        Action<DownloadProgress>? onProgress,
        CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException(L.F("下载失败（HTTP {0}）：{1}", "Download failed (HTTP {0}): {1}", (int)resp.StatusCode, url));
        if (resp.RequestMessage?.RequestUri is { } finalUri && finalUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException(L.T("下载连接被重定向至不安全的 HTTP 地址，已中止。"));

        var total = resp.Content.Headers.ContentLength;
        if (total is > MaxDownloadBytes)
            throw new InvalidOperationException(L.T("下载文件超出大小限制，已中止。"));
        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
        var buf = new byte[81920];
        long done = 0;
        int read;
        while ((read = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            done += read;
            if (done > MaxDownloadBytes)
                throw new InvalidOperationException(L.T("下载文件超出大小限制，已中止。"));
            await dst.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
            var frac = total is > 0 ? Math.Clamp(from + (to - from) * ((double)done / total.Value), 0, to) : from;
            onProgress?.Invoke(new DownloadProgress(frac, done, total, stage));
        }

        if (done == 0)
            throw new InvalidOperationException(L.T("下载内容为空。"));
    }

    /// <summary>Validates a plain `tar -tf` path listing (locale-independent, one entry path per line).</summary>
    public static void ValidateTarPathListing(string listOut)
    {
        foreach (var raw in listOut.Split('\n'))
        {
            var entry = raw.TrimEnd('\r').Trim();
            if (entry.Length == 0) continue;
            ValidateTarEntryPath(entry);
        }
    }

    /// <summary>
    /// Validates a `tar -tvf` verbose listing for link/special entries and total extracted size without
    /// assuming how many whitespace tokens the OS locale uses to format timestamps.
    /// </summary>
    public static void ValidateTarVerboseListing(string listOut, long maxTotalBytes = MaxExtractedTotalBytes)
    {
        long totalBytes = 0;
        foreach (var raw in listOut.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line)) continue;

            var typeChar = line[0];
            if (typeChar is 'l' or 'h' or 'b' or 'c' or 'p' or 's')
                throw new InvalidOperationException(L.T("压缩包中包含链接或特殊文件条目，已停止解压：") + line);

            if (line.Contains(" -> ", StringComparison.Ordinal) || line.Contains(" link to ", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(L.T("压缩包中包含链接条目，已停止解压：") + line);

            // Fixed leading columns of bsdtar -tvf: "<mode> <nlink> <user> <group> <size> <locale-date...> <path>"
            var head = Regex.Match(line, @"^[-d][rwxstST-]{9}\s+\d+\s+\S+\s+\S+\s+(\d+)\s+(.+)$");
            if (!head.Success)
            {
                ValidateTarEntryPath(line.Trim());
                continue;
            }

            if (long.TryParse(head.Groups[1].Value, out var entrySize) && entrySize > 0)
            {
                if (entrySize > MaxExtractedEntryBytes)
                    throw new InvalidOperationException(L.T("压缩包内单个文件超出大小限制，已停止解压：") + line);
                totalBytes += entrySize;
                if (totalBytes > maxTotalBytes)
                    throw new InvalidOperationException(L.T("解压总大小超出安全限制，已停止解压。"));
            }

            // Also catch traversal if ValidateTarVerboseListing is called standalone (without -tf) on standard 3-token dates.
            var standardTail = Regex.Match(head.Groups[2].Value, @"^\S+\s+\S+\s+\S+\s+(.+)$");
            if (standardTail.Success)
            {
                var candidatePath = standardTail.Groups[1].Value.Trim();
                if (!candidatePath.Contains(':'))
                {
                    var norm = candidatePath.Replace('\\', '/');
                    if (norm.StartsWith('/') || norm.Split('/').Any(s => s == ".."))
                        throw new InvalidOperationException(L.T("压缩包中包含不安全的路径，已停止解压：") + candidatePath);
                }
                else if (Regex.IsMatch(candidatePath, @"^[A-Za-z]:"))
                {
                    throw new InvalidOperationException(L.T("压缩包中包含不安全的路径，已停止解压：") + candidatePath);
                }
            }
        }
    }

    private static void ValidateExtractedDirectory(string rootDir)
    {
        var rootInfo = new DirectoryInfo(rootDir);
        if ((rootInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException(L.T("压缩包中包含符号链接，已停止解压：") + rootDir);

        foreach (var dir in rootInfo.EnumerateDirectories("*", SearchOption.AllDirectories))
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException(L.T("压缩包中包含符号链接，已停止解压：") + dir.Name);
        }

        long totalDiskBytes = 0;
        foreach (var file in rootInfo.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException(L.T("压缩包中包含符号链接，已停止解压：") + file.Name);
            if (file.Length > MaxExtractedEntryBytes)
                throw new InvalidOperationException(L.T("压缩包内单个文件超出大小限制，已停止解压：") + file.Name);
            totalDiskBytes += file.Length;
            if (totalDiskBytes > MaxExtractedTotalBytes)
                throw new InvalidOperationException(L.T("解压总大小超出安全限制，已停止解压。"));
        }
    }

    private static void ValidateTarEntryPath(string entry)
    {
        if (entry.Length == 0) return;
        var normalized = entry.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Contains(':') || normalized.Split('/').Any(s => s == ".."))
            throw new InvalidOperationException(L.T("压缩包中包含不安全的路径，已停止解压：") + entry);
    }

    /// <summary>Extracts a .7z archive with the built-in Windows tar.exe (bsdtar / libarchive).</summary>
    private static void Extract7z(string archive, string destDir, CancellationToken ct)
    {
        var tar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
        if (!File.Exists(tar))
            throw new InvalidOperationException(L.T("未找到系统 tar.exe，无法解压 7z 压缩包；请从官网手动下载并指定路径。"));

        // 1) Plain -tf listing checks exact entry paths cleanly regardless of locale timestamp formatting.
        var (tfCode, tfOut, tfErr) = RunTar(tar, ct, "-tf", archive);
        if (tfCode != 0)
            throw new InvalidOperationException(L.T("解压失败：") + tfErr.Trim());
        ValidateTarPathListing(tfOut);

        // 2) Verbose -tvf listing checks link/special entries and uncompressed byte sizes before writing anything.
        var (listCode, listOut, listErr) = RunTar(tar, ct, "-tvf", archive);
        if (listCode != 0)
            throw new InvalidOperationException(L.T("解压失败：") + listErr.Trim());
        ValidateTarVerboseListing(listOut);

        var (code, _, err) = RunTar(tar, ct, "-xf", archive, "-C", destDir);
        if (code != 0)
            throw new InvalidOperationException(L.T("解压失败：") + err.Trim());
    }

    private static (int ExitCode, string StdOut, string StdErr) RunTar(string tar, CancellationToken ct, params string[] args)
    {
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo
        {
            FileName = tar,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException(L.T("解压失败：") + " tar.exe");
        Runner.RegisterProcess(p);
        using var reg = ct.Register(() =>
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
        });
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        try
        {
            p.WaitForExitAsync(ct).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        finally
        {
            Runner.UnregisterProcess(p);
        }
        return (p.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }
}
