using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace MarukoToolbox.Core;

/// <summary>
/// Downloads official Windows x64 FFmpeg release builds into the user's local app data tools folder
/// so first-time users can get started in one click without manually hunting for binaries.
/// </summary>
public static class ToolDownloader
{
    // Official Gyan.dev essentials release zip (stable redirect URL for latest Windows x64 FFmpeg).
    public const string FfmpegEssentialsUrl = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("MarukoToolboxModern/0.2");
        return c;
    }

    public readonly record struct DownloadProgress(double Fraction, long BytesReceived, long? TotalBytes, string Stage);

    /// <summary>
    /// Downloads and extracts ffmpeg.exe, ffprobe.exe (and ffplay.exe if present) into
    /// %LOCALAPPDATA%\MarukoToolbox\tools\ffmpeg\bin and returns the resolved ffmpeg.exe path.
    /// </summary>
    public static async Task<string> DownloadFfmpegAsync(
        Action<DownloadProgress>? onProgress,
        CancellationToken ct)
    {
        var tempZip = AppPaths.NewTempFile("ffmpeg-dl", ".zip");
        var targetBin = Path.Combine(AppPaths.ManagedToolsDir, "ffmpeg", "bin");
        Directory.CreateDirectory(targetBin);

        try
        {
            onProgress?.Invoke(new DownloadProgress(0, 0, null, L.T("正在连接官方 FFmpeg 发布源…")));
            using var resp = await Http.GetAsync(FfmpegEssentialsUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            var total = resp.Content.Headers.ContentLength;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buf = new byte[81920];
                long done = 0;
                int read;
                while ((read = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
                    done += read;
                    var frac = total is > 0 ? Math.Clamp((double)done / total.Value * 0.85, 0, 0.85) : 0;
                    onProgress?.Invoke(new DownloadProgress(frac, done, total, L.T("正在下载 FFmpeg…")));
                }
            }

            onProgress?.Invoke(new DownloadProgress(0.88, 0, null, L.T("正在解压 ffmpeg / ffprobe…")));
            using (var zip = ZipFile.OpenRead(tempZip))
            {
                var wanted = new[] { "ffmpeg.exe", "ffprobe.exe", "ffplay.exe" };
                int extracted = 0;
                foreach (var entry in zip.Entries)
                {
                    var name = Path.GetFileName(entry.FullName);
                    if (!wanted.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                    var outPath = Path.Combine(targetBin, name);
                    var tmpOut = outPath + ".tmp";
                    entry.ExtractToFile(tmpOut, overwrite: true);
                    File.Move(tmpOut, outPath, overwrite: true);
                    extracted++;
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
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
        }
    }
}
