using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;

namespace MarukoToolbox;

public partial class App : Application
{
    public static MainWindow? Window { get; private set; }
    public static AppSettings Settings { get; private set; } = new();
    public static bool IsMultiInstance { get; private set; }
    private static SingleInstance? _singleInstance;

    public static string DataDir => AppPaths.DataDir;

    public static void ReleaseSingleInstance()
    {
        var inst = Interlocked.Exchange(ref _singleInstance, null);
        inst?.Dispose();
    }

    public static void ResetSettings()
    {
        Settings = new AppSettings();
        Settings.Normalize();
    }

    private static readonly object TraceGate = new();
    private static readonly Queue<string> TraceQueue = new();
    private static bool _traceWorkerRunning;
    private static bool _traceRotated;
    private const long MaxStartupLogBytes = 512 * 1024;

    public static void Trace(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {message}\r\n";
        lock (TraceGate)
        {
            if (TraceQueue.Count > 2000) TraceQueue.Dequeue();
            TraceQueue.Enqueue(line);
            if (!_traceWorkerRunning)
            {
                _traceWorkerRunning = true;
                _ = Task.Run(DrainTraceQueue);
            }
        }
    }

    private static void DrainTraceQueue()
    {
        var sb = new StringBuilder();
        try
        {
            while (true)
            {
                sb.Clear();
                lock (TraceGate)
                {
                    if (TraceQueue.Count == 0)
                    {
                        _traceWorkerRunning = false;
                        return;
                    }
                    while (TraceQueue.Count > 0) sb.Append(TraceQueue.Dequeue());
                }
                try
                {
                    var logPath = Path.Combine(DataDir, "startup.log");
                    if (!_traceRotated)
                    {
                        _traceRotated = true;
                        if (File.Exists(logPath) && new FileInfo(logPath).Length > MaxStartupLogBytes)
                        {
                            var bak = logPath + ".1";
                            try { File.Move(logPath, bak, overwrite: true); } catch { }
                        }
                    }
                    File.AppendAllText(logPath, sb.ToString());
                }
                catch { }
            }
        }
        catch
        {
            lock (TraceGate) { _traceWorkerRunning = false; }
        }
    }

    public App()
    {
        Trace("ctor: start");
        InitializeComponent();

        AppSettings.DiagnosticsLogger = Trace;
        Settings = AppSettings.Load();
        Tools.SettingsProvider = () => Settings;
        TaskQueue.SettingsProvider = () => Settings;
        ToolDownloader.ComponentInstalledCommit = (component, installedPath) =>
        {
            switch (component)
            {
                case "ffmpeg":
                    Settings.FfmpegPath = installedPath;
                    Settings.FfprobePath = null;
                    break;
                case "mkvtoolnix":
                    Settings.MkvMergePath = installedPath;
                    Settings.MkvExtractPath = null;
                    break;
                case "mediainfo":
                    Settings.MediaInfoPath = installedPath;
                    break;
                case "handbrake":
                    Settings.HandBrakePath = installedPath;
                    break;
                default:
                    return;
            }
            Settings.Save();
            Tools.Refresh(Settings);
            if (component == "ffmpeg")
                _ = Encoders.ScanAsync(force: true);
        };

        Core.L.SetLanguage(Settings.Language);
        // Fast filesystem-only tool lookup; ZERO child processes on startup!
        Tools.Refresh(Settings);
        Trace($"ctor: tools ok ffmpeg={Tools.HasFfmpeg} ffprobe={Tools.HasFfprobe} handbrakeCli={Tools.HasHandBrakeCli}");

        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash(e.ExceptionObject as Exception);
        UnhandledException += (_, e) => { LogCrash(e.Exception); };
        Trace("ctor: done");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Trace("OnLaunched: start");
        var argv = Environment.GetCommandLineArgs();
        var flags = argv.Skip(1).Where(a => a.StartsWith("--", StringComparison.Ordinal))
            .Select(a => a.Split('=')[0]).Distinct();
        Trace($"OnLaunched: argc={argv.Length - 1} flags=[{string.Join(" | ", flags)}]");

        if (Array.IndexOf(argv, "--selftest") >= 0)
        {
            _ = RunSelfTestAsync();
            return;
        }

        IsMultiInstance = SingleInstance.HasMultiFlag(argv);
        if (!SingleInstance.ShouldBypassSingleInstance(argv))
        {
            var acquire = SingleInstance.TryAcquireDetailed();
            if (acquire.Status == SingleInstanceAcquireStatus.AlreadyRunning)
            {
                bool signaled = SingleInstance.SignalPrimaryInstance();
                Trace($"OnLaunched: secondary instance blocked (signaled={signaled}); exiting");
                AppPaths.CleanupSessionTemp();
                Environment.Exit(0);
                return;
            }
            if (acquire.Status == SingleInstanceAcquireStatus.Failed)
            {
                Trace($"OnLaunched: single-instance guard failed ({acquire.ErrorMessage}); continuing degraded");
            }
            else
            {
                _singleInstance = acquire.Instance;
            }
        }
        else if (IsMultiInstance)
        {
            Trace("OnLaunched: --multi specified; running independent instance");
        }

        PerfTrace.TraceSink = Trace;
        Window = new MainWindow();
        Window.Activate();
        if (_singleInstance is not null)
        {
            _singleInstance.StartListening(() =>
            {
                var win = Window;
                if (win is null) return;
                win.DispatcherQueue.TryEnqueue(() => win.RestoreFromTray());
            });
        }
        PerfTrace.MarkWindowActive();

        // Defer the encoder & real GPU hardware probe until the dispatcher is idle after the first frame,
        // so the probe wave does not compete with initial layout/rendering.
        Window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _ = Encoders.ScanAsync());

        if (Array.IndexOf(argv, "--lang-en") >= 0)
        {
            Core.L.SetLanguage(Core.L.English);
            Window.ApplyLanguage();
            Trace("lang: switched to English at runtime");
        }

        for (int i = 1; i < argv.Length; i++)
        {
            if (argv[i] == "--tab" && i + 1 < argv.Length && int.TryParse(argv[i + 1], out var idx))
            {
                Window.SelectTab(idx);
                Trace($"OnLaunched: selected tab {idx} -> now {Window.SelectedTabIndex}");
            }
        }

        Window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Window.LogLayout());

        if (Array.IndexOf(argv, "--switch-theme") >= 0)
            _ = SwitchThemeAsync();

        // Diagnostic hook: exercise the unified TaskQueue progress/error handling
        if (Array.IndexOf(argv, "--jobtest") >= 0 || Array.IndexOf(argv, "--jobfail") >= 0)
        {
            bool fail = Array.IndexOf(argv, "--jobfail") >= 0;
            _ = Job.RunAsync(fail ? "测试：失败任务" : "测试：压制任务", async ctx =>
            {
                var dir = Path.Combine(DataDir, "jobtest");
                Directory.CreateDirectory(dir);
                var target = fail
                    ? Path.Combine(dir, "missing-folder", "should_not_write.mp4")
                    : Path.Combine(dir, "out.mp4");
                ctx.ExpectedSeconds = 6;
                await ctx.RunFfmpegAsync(new[]
                {
                    "-y", "-hide_banner", "-nostdin",
                    "-f", "lavfi", "-i", "testsrc=size=640x360:rate=25",
                    "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=44100",
                    "-t", "6", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p",
                    "-c:a", "aac", target,
                }).ConfigureAwait(false);
            });
        }

        // Diagnostic hook: exercise the optional out-of-process HandBrakeCLI encode path
        if (Array.IndexOf(argv, "--hbtest") >= 0)
            _ = RunHbTestAsync();

        // Diagnostic hook: encode a real file through the primary FFmpeg VideoJob path
        var encIdx = Array.IndexOf(argv, "--enc");
        if (encIdx >= 0 && encIdx + 1 < argv.Length)
        {
            var outArg = encIdx + 2 < argv.Length ? argv[encIdx + 2] : null;
            _ = RunEncodeCliAsync(argv[encIdx + 1], outArg);
        }
    }

    private static async Task SwitchThemeAsync()
    {
        await Task.Delay(1200);
        if (Window is null) return;
        Settings.Theme = Settings.Theme == "深色" ? "浅色" : "深色";
        Window.ApplyTheme();
        Trace("switch-theme: toggled to " + Settings.Theme);
    }

    private static async Task RunHbTestAsync()
    {
        var dir = Path.Combine(DataDir, "hbtest");
        Directory.CreateDirectory(dir);
        var src = Path.Combine(dir, "src.mp4");
        var dst = Path.Combine(dir, "out.mp4");
        await Job.RunAsync("测试：可选 HandBrake 编码", async ctx =>
        {
            if (Tools.HasFfmpeg && !File.Exists(src))
            {
                await ctx.RunFfmpegAsync(new[]
                {
                    "-y", "-hide_banner", "-nostdin",
                    "-f", "lavfi", "-i", "testsrc=size=320x240:rate=25",
                    "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=44100",
                    "-t", "2", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p",
                    "-c:a", "aac", "-shortest", src
                }).ConfigureAwait(false);
            }
            var spec = new HbSpec
            {
                Input = src,
                Output = dst,
                TitleIndex = 1,
                Encoder = "x264",
                Speed = "ultrafast",
                Quality = 28,
                Container = "mp4",
                KeepResolution = true,
                AudioMode = 1,
                AudioBitrate = 96,
            };
            ctx.ExpectedSeconds = 2;
            await ctx.RunHandBrakeAsync(spec).ConfigureAwait(false);
        });
    }

    private static async Task RunEncodeCliAsync(string input, string? output)
    {
        var dir = Path.Combine(DataDir, "enctest");
        Directory.CreateDirectory(dir);
        var dst = string.IsNullOrWhiteSpace(output) ? Path.Combine(dir, "out.mp4") : output;
        Trace($"enc: start inputExt={Path.GetExtension(input)} outputExt={Path.GetExtension(dst)}");
        try
        {
            await Job.RunAsync("测试：真实文件压制", async ctx =>
            {
                var mi = await Ff.ProbeAsync(input, ctx.Token).ConfigureAwait(false);
                var s = Settings;
                var job = new Cmd.VideoJob
                {
                    Input = input,
                    Output = dst,
                    Container = Path.GetExtension(dst).TrimStart('.').ToLowerInvariant() is { Length: > 0 } c ? c : "mp4",
                    Encoder = Encoders.Resolve(s.HbEncoder).Id,
                    Speed = s.HbSpeed,
                    RateMode = "quality",
                    Quality = s.HbQuality > 0 ? s.HbQuality : 23,
                    SourceDuration = mi?.Duration ?? 0,
                    SourceFps = mi?.Video?.Fps ?? 25,
                    KeepResolution = true,
                    AudioMode = "aac",
                    AudioBitrate = 160,
                };
                ctx.ExpectedSeconds = job.SourceDuration;
                await ctx.RunVideoJobAsync(job).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        catch (Exception ex) { Trace("enc: exception " + ex.GetType().Name); }
    }

    /// <summary>Comprehensive end-to-end pipeline self-test (--selftest) covering the unified FFmpeg core + optional HandBrakeCLI engine.</summary>
    private static async Task RunSelfTestAsync()
    {
        var dir = Path.Combine(DataDir, "selftest");
        Directory.CreateDirectory(dir);
        var outFile = Path.Combine(dir, "selftest.log");
        var lines = new List<string>();
        int failed = 0;

        void Say(string s) { lines.Add(s); Trace("selftest: " + s); }

        async Task<bool> Step(string name, List<string> args, string? expect = null, string? exe = null)
        {
            Say($"[{name}] {Runner.FormatCommandLine(exe ?? Tools.Ffmpeg, args)}");
            int code;
            try { code = await Runner.RunAsync(exe ?? Tools.Ffmpeg, args, null, CancellationToken.None); }
            catch (Exception ex) { Say($"[{name}] EXCEPTION {ex.Message}"); failed++; return false; }

            var ok = code == 0;
            if (ok && expect != null)
            {
                var fi = new FileInfo(expect);
                ok = fi.Exists && fi.Length > 0;
            }
            Say($"[{name}] exit={code} ok={ok}");
            if (!ok) failed++;
            return ok;
        }

        try
        {
            Say($"selftest start, ffmpeg={Tools.Ffmpeg}, ffprobe={Tools.Ffprobe}");
            if (!Tools.HasFfmpeg || !Tools.HasFfprobe)
            {
                Say("FAIL: ffmpeg/ffprobe not found");
                failed++;
            }
            else
            {
                await Encoders.ScanAsync(force: true);
                Say("hardware: " + Encoders.HardwareSummary());

                var src = Path.Combine(dir, "src.mp4");
                var pic = Path.Combine(dir, "pic.png");

                await Step("make-source", new List<string>
                {
                    "-y", "-hide_banner", "-nostdin",
                    "-f", "lavfi", "-i", "testsrc=size=320x240:rate=25",
                    "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=44100",
                    "-t", "2", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p",
                    "-c:a", "aac", "-shortest", src
                }, src);

                await Step("make-image", new List<string>
                {
                    "-y", "-hide_banner", "-nostdin", "-i", src, "-frames:v", "1", "-q:v", "2", pic
                }, pic);

                var mi = await Ff.ProbeAsync(src);
                Say("[probe] " + (mi == null ? "FAILED" : mi.CompactSummary));
                if (mi == null || mi.Video == null || mi.Audios.Count == 0) failed++;

                // 1) Video CRF + frame count (verifies -frames:v placed AFTER -i!)
                var jobCrf = new Cmd.VideoJob
                {
                    Input = src,
                    Output = Path.Combine(dir, "out_video_crf.mp4"),
                    Encoder = "x264",
                    RateMode = "quality",
                    Quality = 30,
                    Speed = "ultrafast",
                    KeepResolution = true,
                    FrameCount = 30,
                    AudioMode = "aac",
                    AudioBitrate = 96,
                };
                foreach (var stg in Cmd.VideoStages(jobCrf))
                    await Step("video-crf-frames", stg, jobCrf.Output);

                // 2) Video Average Bitrate
                var jobBr = new Cmd.VideoJob
                {
                    Input = src,
                    Output = Path.Combine(dir, "out_video_br.mp4"),
                    Encoder = "x264",
                    RateMode = "bitrate",
                    Bitrate = 300,
                    Speed = "ultrafast",
                    TargetFps = "24000/1001",
                    AudioMode = "copy",
                };
                foreach (var stg in Cmd.VideoStages(jobBr))
                    await Step("video-bitrate-fracfps", stg, jobBr.Output);

                // 3) Video 2Pass + TargetSize
                var jobSz = new Cmd.VideoJob
                {
                    Input = src,
                    Output = Path.Combine(dir, "out_2pass.mp4"),
                    Encoder = "x264",
                    RateMode = "targetsize",
                    TargetSizeMb = 0.5,
                    SourceDuration = mi?.Duration ?? 2,
                    Speed = "ultrafast",
                    AudioMode = "none",
                    PassLogFile = Path.Combine(dir, "pass.log"),
                };
                var tp = Cmd.VideoStages(jobSz);
                for (int i = 0; i < tp.Count; i++)
                    await Step($"video-targetsize#{i}", tp[i], i == tp.Count - 1 ? jobSz.Output : null);

                // 4) Subtitles: burn-in into MP4 + audio-less MKV soft mux
                var srt = Path.Combine(dir, "sub.srt");
                File.WriteAllText(srt, "1\r\n00:00:00,000 --> 00:00:01,500\r\n小丸工具箱 Modern 测试字幕\r\n", new UTF8Encoding(true));

                var subBurn = new Cmd.VideoJob
                {
                    Input = src,
                    Output = Path.Combine(dir, "out_sub_burn.mp4"),
                    Encoder = "x264",
                    RateMode = "quality",
                    Quality = 30,
                    Speed = "ultrafast",
                    KeepResolution = false,
                    Width = 160,
                    Height = 120,
                    AudioMode = "aac",
                    AudioBitrate = 96,
                    SubtitleMode = "burn",
                    SubtitleFile = srt,
                };
                await Step("subtitle-burn-mp4", Cmd.VideoStages(subBurn)[0], subBurn.Output);

                var mkvNoAudio = Path.Combine(dir, "out_noaudio_sub.mkv");
                await Step("mux-mkv-noaudio-sub", Cmd.Mux(src, null, srt, mkvNoAudio, "原样", "原样"), mkvNoAudio);

                // 5) Audio: AAC + Opus + MP3 + Loudnorm
                var aac = Path.Combine(dir, "out.m4a");
                await Step("audio-aac", Cmd.AudioEncode(src, aac, "AAC", 96), aac);

                var opus = Path.Combine(dir, "out.opus");
                await Step("audio-opus-loudnorm", Cmd.AudioEncode(src, opus, "Opus", 96, "", loudnorm: true), opus);

                var mp3 = Path.Combine(dir, "out.mp3");
                await Step("audio-mp3", Cmd.AudioEncode(src, mp3, "MP3", 128), mp3);

                // 6) Extract streams
                var extA = Path.Combine(dir, "a0.aac");
                await Step("extract-audio", Cmd.ExtractStream(src, mi!.Audios[0], extA), extA);

                var extV = Path.Combine(dir, "v0.mp4");
                await Step("extract-video", Cmd.ExtractStream(src, mi.Video!, extV), extV);

                // 7) Common: OnePic with duration cap, Lossless Clip, Reencode Clip, Lossless Rotate, Reencode Rotate, GIF & WebP
                var onepic = Path.Combine(dir, "out_onepic.mp4");
                await Step("onepic-cap", Cmd.OnePic(pic, src, onepic, 15, 30, 96, true, maxSeconds: 1.5, fitWidth: 320, fitHeight: 240), onepic);

                var clipFast = Path.Combine(dir, "out_clip_fast.mp4");
                await Step("clip-lossless", Cmd.Clip(src, clipFast, "00:00:00", "00:00:01", false), clipFast);

                var clipRe = Path.Combine(dir, "out_clip_re.mp4");
                await Step("clip-reencode", Cmd.Clip(src, clipRe, "00:00:00", "00:00:01", true, 30, 96), clipRe);

                var rotFast = Path.Combine(dir, "out_rot_lossless.mp4");
                await Step("rotate-lossless", Cmd.Rotate(src, rotFast, "顺时针90度", losslessMetadata: true), rotFast);

                var rotRe = Path.Combine(dir, "out_rot_re.mp4");
                await Step("rotate-reencode", Cmd.Rotate(src, rotRe, "180度", 30, 0, losslessMetadata: false), rotRe);

                var gifOut = Path.Combine(dir, "out.gif");
                await Step("export-gif", Cmd.ToAnimatedImage(src, gifOut, "gif", 8, 160, 0, 1), gifOut);

                var webpOut = Path.Combine(dir, "out.webp");
                await Step("export-webp", Cmd.ToAnimatedImage(src, webpOut, "webp", 8, 160, 0, 1), webpOut);

                // 8) Visual Filter Workshop (zero-dependency FFmpeg filtergraph)
                var fSpec = new FilterSpec
                {
                    VideoPath = src,
                    EnableColor = true,
                    Brightness = 0.05,
                    Contrast = 1.1,
                    Saturation = 1.1,
                    EnableResize = true,
                    Width = 240,
                    Height = 180,
                    EnableSharpen = true,
                };
                var filtOut = Path.Combine(dir, "out_filter.mp4");
                await Step("filter-workshop", FilterBuilder.BuildFfmpegEncodeArgs(fSpec, filtOut, null, "x264", 30), filtOut);

                // 9) Optional HandBrakeCLI engine check (only when the component was downloaded / configured)
                if (Tools.HasHandBrakeCli)
                {
                    var hbOut = Path.Combine(dir, "out_hb.mp4");
                    var hbSpec = new HbSpec
                    {
                        Input = src,
                        Output = hbOut,
                        Encoder = "x264",
                        Speed = "ultrafast",
                        Quality = 30,
                        Container = "mp4",
                        KeepResolution = true,
                        AudioMode = 1,
                        AudioBitrate = 96,
                    };
                    try
                    {
                        await Step("handbrake-cli", HbCore.BuildCliArgs(hbSpec), hbOut, Tools.HandBrakeCli);
                        var size = new FileInfo(hbOut).Length;
                        Say($"hb-optional encode: ok, {size} bytes");
                        if (size <= 0) { Say("FAIL: handbrake output empty"); failed++; }
                    }
                    catch (Exception ex)
                    {
                        Say("FAIL hb-optional: " + ex.Message);
                        failed++;
                    }
                }
                else
                {
                    Say("hb-optional: skipped (HandBrakeCLI not installed)");
                }
            }
        }
        catch (Exception ex)
        {
            Say("EXCEPTION " + ex);
            failed++;
        }

        Say(failed == 0 ? "SELFTEST: PASS" : $"SELFTEST: FAIL ({failed})");
        try { File.WriteAllLines(outFile, lines, new UTF8Encoding(false)); } catch { }
        AppPaths.CleanupSessionTemp();
        Environment.Exit(failed == 0 ? 0 : 1);
    }

    private static void LogCrash(Exception? ex)
    {
        try
        {
            File.AppendAllText(Path.Combine(DataDir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n\r\n", Encoding.UTF8);
        }
        catch { }
    }
}
