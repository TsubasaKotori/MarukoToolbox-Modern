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

    private static string? _dataDir;

    /// <summary>
    /// First writable candidate: %LOCALAPPDATA%\MarukoToolbox, then the temp folder,
    /// then the app folder. The app may run inside a restricted sandbox in development.
    /// </summary>
    public static string DataDir
    {
        get
        {
            if (_dataDir != null) return _dataDir;

            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MarukoToolbox"),
                Path.Combine(Path.GetTempPath(), "MarukoToolbox"),
                AppContext.BaseDirectory,
            };

            foreach (var dir in candidates)
            {
                try
                {
                    Directory.CreateDirectory(dir);
                    var probe = Path.Combine(dir, ".writable");
                    File.WriteAllText(probe, "1");
                    File.Delete(probe);
                    _dataDir = dir;
                    return dir;
                }
                catch { }
            }

            _dataDir = Path.GetTempPath();
            return _dataDir;
        }
    }

    public static void ResetSettings()
    {
        Settings = new AppSettings();
    }

    public static void Trace(string message)
    {
        try
        {
            File.AppendAllText(Path.Combine(DataDir, "startup.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {message}\r\n");
        }
        catch { }
    }

    public App()
    {
        Trace("ctor: start");
        InitializeComponent();
        Trace("ctor: InitializeComponent ok");

        Settings = AppSettings.Load();
        Core.L.SetLanguage(Settings.Language);
        Trace($"ctor: language={Core.L.IsEnglish}");
        Trace("ctor: settings ok");
        Tools.Refresh();
        Trace($"ctor: tools ok ffmpeg={!string.IsNullOrEmpty(Tools.Ffmpeg)} ffprobe={!string.IsNullOrEmpty(Tools.Ffprobe)}");
        try { Encoders.Scan(); } catch { }
        Trace($"ctor: encoders ok {Encoders.Labels.Count} usable");
        try
        {
            var loaded = HbCore.TryLoad(out _);
            Trace($"ctor: libhb loaded={loaded} dllFound={File.Exists(HbCore.DllPath)}");
        }
        catch (Exception ex) { Trace("libhb init failed: " + ex); }
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash(e.ExceptionObject as Exception);
        UnhandledException += (_, e) => { LogCrash(e.Exception); };
        Trace("ctor: done");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Trace("OnLaunched: start");

        var argv = Environment.GetCommandLineArgs();
        // Record switch names only: --enc and other arguments may contain private file paths.
        var flags = argv.Skip(1).Where(a => a.StartsWith("--", StringComparison.Ordinal))
            .Select(a => a.Split('=')[0]).Distinct();
        Trace($"OnLaunched: argc={argv.Length - 1} flags=[{string.Join(" | ", flags)}]");

        if (Array.IndexOf(argv, "--selftest") >= 0)
        {
            _ = RunSelfTestAsync();
            return;
        }

        Window = new MainWindow();
        Trace("OnLaunched: window created");
        Window.Activate();
        if (Array.IndexOf(argv, "--lang-en") >= 0)
        {
            // 验证“运行时切换语言”走的就是设置页那条路径。
            Core.L.SetLanguage(Core.L.English);
            Window.ApplyLanguage();
            Trace("lang: switched to English at runtime");
        }
        Trace("OnLaunched: activated");

        for (int i = 1; i < argv.Length; i++)
        {
            if (argv[i] == "--tab" && i + 1 < argv.Length && int.TryParse(argv[i + 1], out var idx))
            {
                Window.SelectTab(idx);
                Trace($"OnLaunched: selected tab {idx} -> now {Window.SelectedTabIndex}");
            }
        }

        Window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            Window.LogLayout();
        });

        if (Array.IndexOf(argv, "--switch-theme") >= 0)
        {
            _ = SwitchThemeAsync();
        }

        // Diagnostic hook: exercise the (independent) progress window without touching the UI.
        if (Array.IndexOf(argv, "--jobtest") >= 0 || Array.IndexOf(argv, "--jobfail") >= 0)
        {
            bool fail = Array.IndexOf(argv, "--jobfail") >= 0;
            _ = Job.RunAsync(fail ? "测试：失败任务" : "测试：压制任务", async ctx =>
            {
                var dir = Path.Combine(DataDir, "jobtest");
                Directory.CreateDirectory(dir);
                // A missing subdirectory makes ffmpeg fail without touching files outside app data.
                var target = fail
                    ? Path.Combine(dir, "missing-folder", "should_not_write.mp4")
                    : Path.Combine(dir, "out.mp4");
                ctx.Progress(0.1);
                await ctx.RunAsync(new[]
                {
                    "-y", "-hide_banner", "-nostdin",
                    "-f", "lavfi", "-i", "testsrc=size=640x360:rate=25",
                    "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=44100",
                    "-t", "12", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p",
                    "-c:a", "aac", target,
                }).ConfigureAwait(false);
                ctx.Progress(1);
            });
        }

        // Diagnostic hook: exercise the real libhb encode path (same code as the 压制 button).
        if (Array.IndexOf(argv, "--hbtest") >= 0)
        {
            _ = RunHbTestAsync();
        }

        // Diagnostic hook: encode a real file through exactly the same path as the 压制 button.
        var encIdx = Array.IndexOf(argv, "--enc");
        if (encIdx >= 0 && encIdx + 1 < argv.Length)
        {
            var outArg = encIdx + 2 < argv.Length ? argv[encIdx + 2] : null;
            _ = RunEncodeCliAsync(argv[encIdx + 1], outArg);
        }
    }

    private static async Task RunEncodeCliAsync(string input, string? output)
    {
        var dir = Path.Combine(DataDir, "enctest");
        Directory.CreateDirectory(dir);
        var dst = string.IsNullOrWhiteSpace(output) ? Path.Combine(dir, "out.mp4") : output;
        Trace($"enc: start inputExt={Path.GetExtension(input)} outputExt={Path.GetExtension(dst)}");
        bool ok = false;
        string err = "";
        try
        {
            ok = await Job.RunAsync("测试：真实文件压制", async ctx =>
            {
                var titles = await HbCore.ScanAsync(input, line => ctx.Log(line), ctx.Token).ConfigureAwait(false);
                var title = titles.OrderByDescending(t => t.Seconds).First();
                Trace($"enc: scanned title {title.Index} {title.Width}x{title.Height} {title.Seconds:F1}s");
                var s = App.Settings;
                var spec = new HbSpec
                {
                    Input = input,
                    Output = dst,
                    TitleIndex = title.Index,
                    Encoder = HbCatalog.EncoderByName(s.HbEncoder)?.Name ?? "x264",
                    Speed = s.HbSpeed,
                    Quality = s.HbQuality > 0 ? s.HbQuality : 24,
                    Container = Path.GetExtension(dst).TrimStart('.').ToLowerInvariant() is "mkv" ? "mkv" : "mp4",
                    KeepResolution = true,
                    AudioMode = 1,
                    AudioBitrate = 160,
                    SubtitleMode = "none",
                };
                ctx.ExpectedSeconds = title.Seconds;
                ctx.ExpectedFrames = Math.Round(title.Seconds * (title.Fps > 0 ? title.Fps : 25));
                await ctx.RunHandBrakeAsync(spec).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            err = ex.ToString();
            Trace("enc: exception " + ex.GetType().Name);
        }
        Trace($"enc: ok={ok} exists={File.Exists(dst)}");
        try { File.WriteAllText(Path.Combine(dir, "enc.log"), $"ok={ok} exists={File.Exists(dst)}\n{err}\n"); } catch { }
    }

    private static async Task SwitchThemeAsync()
    {
        // 模拟用户操作：先在视频页，再切到设置页改主题，最后回到视频页。
        await Task.Delay(1200);
        Window?.SelectTab(7);
        await Task.Delay(1800);
        var next = App.Settings.Theme == "浅色" ? "深色" : "浅色";
        App.Trace("switch-theme: " + App.Settings.Theme + " -> " + next);
        App.Settings.Theme = next;
        App.Settings.Save();
        Window?.ApplyTheme();
        await Task.Delay(2000);
        Window?.SelectTab(0);
        App.Trace("switch-theme: back to video tab");
    }

    private static async Task RunHbTestAsync()
    {
        var dir = Path.Combine(DataDir, "hbtest");
        Directory.CreateDirectory(dir);
        var src = Path.Combine(dir, "src.mp4");
        var dst = Path.Combine(dir, "out.mp4");
        try { if (File.Exists(src)) File.Delete(src); File.Delete(dst); } catch { }
        Trace("hbtest: making source");
        var mk = await Runner.RunAsync(Tools.Ffmpeg, new[]
        {
            "-y", "-hide_banner", "-nostdin",
            "-f", "lavfi", "-i", "testsrc=size=640x360:rate=25",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=44100",
            "-t", "8", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-shortest", src,
        }, null, CancellationToken.None);
        Trace($"hbtest: source exit {mk}");

        bool ok = await Job.RunAsync("测试：压制", async ctx =>
        {
            var spec = new HbSpec
            {
                Input = src,
                Output = dst,
                Encoder = "x264",
                Speed = "medium",
                Quality = 24,
                Container = "mp4",
                KeepResolution = true,
                AudioMode = 0,
                AudioBitrate = 160,
                SubtitleMode = "none",
            };
            await ctx.RunHandBrakeAsync(spec).ConfigureAwait(false);
        });
        Trace($"hbtest: job ok={ok}, exists={File.Exists(dst)}");
        try { File.WriteAllText(Path.Combine(dir, "hbtest.log"), $"ok={ok} exists={File.Exists(dst)}\n"); } catch { }
    }

    /// <summary>End-to-end pipeline check used while developing without a mouse (--selftest).</summary>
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
            Say($"[{name}] {string.Join(" ", args)}");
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
            Say($"selftest start, ffmpeg={Tools.Ffmpeg}");
            Say($"selftest start, ffprobe={Tools.Ffprobe}");
            if (string.IsNullOrEmpty(Tools.Ffmpeg) || !File.Exists(Tools.Ffmpeg))
            {
                Say("FAIL: ffmpeg not found");
                failed++;
            }
            else
            {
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
                Say("[probe] " + (mi == null ? "FAILED" : mi.Describe().Replace("\r\n", " | ")));
                if (mi == null) failed++;

                var job = new Cmd.VideoJob
                {
                    Input = src,
                    Output = Path.Combine(dir, "out_video.mp4"),
                    Encoder = "x264",
                    Mode = "crf",
                    Crf = 30,
                    Preset = "ultrafast",
                    KeepResolution = true,
                    Width = 0,
                    Height = 0,
                    AudioMode = 1,
                    AudioBitrate = 96,
                };
                var stages = Cmd.VideoStages(job);
                for (int i = 0; i < stages.Count; i++)
                    await Step($"video#{i}", stages[i], i == stages.Count - 1 ? job.Output : null);

                var aac = Path.Combine(dir, "out.aac");
                await Step("audio", Cmd.AudioEncode(src, aac, "AAC", 96, ""), aac);

                var mp3 = Path.Combine(dir, "out.mp3");
                await Step("audio-mp3", Cmd.AudioEncode(src, mp3, "MP3", 128, ""), mp3);

                var muxed = Path.Combine(dir, "out_mux.mp4");
                await Step("mux", Cmd.Mux(job.Output, aac, null, muxed, "auto", "1:1"), muxed);

                var extA = Path.Combine(dir, "a0.aac");
                await Step("extract-audio", Cmd.Extract(src, 'a', 0, extA), extA);

                var extV = Path.Combine(dir, "v0.mp4");
                await Step("extract-video", Cmd.Extract(src, 'v', 0, extV), extV);

                var clip = Path.Combine(dir, "out_clip.mp4");
                await Step("clip", Cmd.Clip(src, clip, "00:00:00", "00:00:01", true, 30, 96), clip);

                var rot = Path.Combine(dir, "out_rot.mp4");
                await Step("rotate", Cmd.Rotate(src, rot, "180度", 30, 0), rot);

                var conv = Path.Combine(dir, "out.mkv");
                await Step("convert", Cmd.Convert(src, conv, "mkv", true, 96, 0), conv);

                var onepic = Path.Combine(dir, "out_onepic.mp4");
                await Step("onepic", Cmd.OnePic(pic, src, onepic, 25, 30, 96, true), onepic);

                var twoPass = new Cmd.VideoJob
                {
                    Input = src,
                    Output = Path.Combine(dir, "out_2pass.mp4"),
                    Encoder = "x264",
                    Mode = "2pass",
                    Bitrate = 200,
                    Preset = "ultrafast",
                    KeepResolution = true,
                    AudioMode = 2,
                    PassLogFile = Path.Combine(dir, "pass.log"),
                };
                var tp = Cmd.VideoStages(twoPass);
                for (int i = 0; i < tp.Count; i++)
                    await Step($"2pass#{i}", tp[i], i == tp.Count - 1 ? twoPass.Output : null);

                var srt = Path.Combine(dir, "sub.srt");
                File.WriteAllText(srt, "1\r\n00:00:00,000 --> 00:00:01,500\r\n小丸工具箱 测试字幕\r\n", new UTF8Encoding(true));
                var subJob = new Cmd.VideoJob
                {
                    Input = src,
                    Output = Path.Combine(dir, "out_sub.mp4"),
                    Subtitle = srt,
                    Encoder = "x264",
                    Mode = "crf",
                    Crf = 30,
                    Preset = "ultrafast",
                    KeepResolution = false,
                    Width = 160,
                    Height = 120,
                    AudioMode = 1,
                    AudioBitrate = 96,
                };
                var subs = Cmd.VideoStages(subJob);
                for (int i = 0; i < subs.Count; i++)
                    await Step($"subtitle#{i}", subs[i], i == subs.Count - 1 ? subJob.Output : null);

                if (HbCore.Available)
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
                        var titles = await HbCore.ScanAsync(src, Say, CancellationToken.None);
                        Say($"hb scan: {titles.Count} title(s), first={titles.FirstOrDefault()?.Summary}");
                        hbSpec.TitleIndex = titles.OrderByDescending(t => t.Seconds).FirstOrDefault()?.Index ?? 1;
                        await HbCore.EncodeAsync(hbSpec, p => { }, Say, CancellationToken.None);
                        var size = new FileInfo(hbOut).Length;
                        Say($"handbrake: ok, {size} bytes");
                        if (size <= 0) { Say("FAIL: handbrake output empty"); failed++; }
                    }
                    catch (Exception ex)
                    {
                        Say("FAIL handbrake: " + ex.Message);
                        failed++;
                    }
                }
                else
                {
                    Say("FAIL: hb.dll not available - " + HbCore.UnavailableReason);
                    failed++;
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

        foreach (var w in new[] { MainWindowInstance }) { w?.Close(); }
        Environment.Exit(failed == 0 ? 0 : 1);
    }

    private static Window? MainWindowInstance => Window;    private static void LogCrash(Exception? ex)
    {
        try
        {
            File.AppendAllText(Path.Combine(DataDir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n\r\n", Encoding.UTF8);
        }
        catch { }
    }
}
