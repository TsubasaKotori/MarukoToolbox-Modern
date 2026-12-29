using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MarukoToolbox.Core;

namespace MarukoToolbox.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static void Test(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine($"  PASS  {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"  FAIL  {name}: {ex.Message}");
        }
    }

    private static void Assert(bool cond, string msg = "Assertion failed")
    {
        if (!cond) throw new Exception(msg);
    }

    private static void AssertEq<T>(T actual, T expected, string msg = "")
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
            throw new Exception($"{msg} expected={expected} actual={actual}");
    }

    private static int Main()
    {
        Console.WriteLine("MarukoToolbox Modern Unit Tests");
        Console.WriteLine("===============================");

        Test("Cmd.VideoStages: -frames:v MUST come after -i", () =>
        {
            var args = Cmd.VideoStages(new Cmd.VideoJob
            {
                Input = "in.mp4",
                Output = "out.mp4",
                FrameCount = 120,
                Encoder = "x264",
            })[0];
            int idxI = args.IndexOf("-i");
            int idxFrames = args.IndexOf("-frames:v");
            Assert(idxI >= 0 && idxFrames > idxI, $"-frames:v ({idxFrames}) must appear after -i ({idxI})");
            AssertEq(args[idxFrames + 1], "120");
        });

        Test("Cmd.VideoStages: Average bitrate works on NVENC/QSV/AMF/SVT-AV1/x264", () =>
        {
            foreach (var encId in new[] { "x264", "x265_10bit", "svt_av1_10bit", "nvenc_h265_10bit", "qsv_av1", "amf_h265" })
            {
                var args = Cmd.VideoStages(new Cmd.VideoJob
                {
                    Input = "in.mp4",
                    Output = "out.mp4",
                    Encoder = encId,
                    RateMode = "bitrate",
                    Bitrate = 3200,
                    Speed = "slow",
                })[0];
                int idxB = args.IndexOf("-b:v");
                Assert(idxB >= 0 && args[idxB + 1] == "3200k", $"Encoder {encId} missing -b:v 3200k: {string.Join(" ", args)}");
            }
        });

        Test("Cmd.VideoStages: NVENC HEVC 10bit uses p010le pixel format and hvc1 tag in mp4", () =>
        {
            var args = Cmd.VideoStages(new Cmd.VideoJob
            {
                Input = "in.mp4",
                Output = "out.mp4",
                Container = "mp4",
                Encoder = "nvenc_h265_10bit",
                RateMode = "quality",
                Quality = 22,
            })[0];
            int pix = args.IndexOf("-pix_fmt");
            Assert(pix >= 0 && args[pix + 1] == "p010le", "NVENC HEVC 10bit must use p010le");
            int tag = args.IndexOf("-tag:v");
            Assert(tag >= 0 && args[tag + 1] == "hvc1", "HEVC in MP4 must set -tag:v hvc1");
        });

        Test("Cmd.VideoStages: Fractional FPS passes exact rational into -vf", () =>
        {
            var args = Cmd.VideoStages(new Cmd.VideoJob
            {
                Input = "in.mp4",
                Output = "out.mp4",
                TargetFps = "24000/1001",
            })[0];
            int vf = args.IndexOf("-vf");
            Assert(vf >= 0 && args[vf + 1].Contains("fps=24000/1001"), "Expected fps=24000/1001 in -vf");
        });

        Test("Cmd.VideoStages: TargetSize computes accurate bitrate and 2-pass for software", () =>
        {
            var kbps = Cmd.ComputeBitrateForTargetSize(25, 100, 128, noAudio: false);
            Assert(kbps is > 1800 and < 2000, $"Unexpected target bitrate: {kbps}");

            var stages = Cmd.VideoStages(new Cmd.VideoJob
            {
                Input = "in.mp4",
                Output = "out.mp4",
                Encoder = "x264",
                RateMode = "targetsize",
                TargetSizeMb = 25,
                SourceDuration = 100,
                AudioMode = "aac",
                AudioBitrate = 128,
            });
            AssertEq(stages.Count, 2, "Software TargetSize should run 2-pass");
            Assert(stages[0].Contains("-pass") && stages[1].Contains("-pass"), "Both stages must contain -pass");
        });

        Test("Cmd.VideoStages: Soft subtitle vs Burn-in subtitle + Multi-track audio", () =>
        {
            var soft = Cmd.VideoStages(new Cmd.VideoJob
            {
                Input = "in.mkv",
                Output = "out.mkv",
                Container = "mkv",
                SubtitleMode = "soft",
                SubtitleFile = "sub.ass",
                AudioTrackIndex = -1,
            })[0];
            Assert(soft.Contains("sub.ass") && soft.Contains("-c:s") && !soft.Contains("-vf"), "Soft subtitle should remux, not burn");
            Assert(soft.Contains("0:a?"), "AudioTrackIndex=-1 should map all audio streams 0:a?");

            var burn = Cmd.VideoStages(new Cmd.VideoJob
            {
                Input = "in.mp4",
                Output = "out.mp4",
                Container = "mp4",
                SubtitleMode = "burn",
                SubtitleFile = "sub.ass",
            })[0];
            Assert(burn.Contains("-vf") && burn.Contains("-sn"), "Burn subtitle should use -vf and -sn");
        });

        Test("Cmd.ValidateCompatibility: Burn-in MP4 allowed; WebM + x264/AAC caught", () =>
        {
            Assert(Cmd.ValidateCompatibility("x264", "mp4", "压制音频 (AAC)", "burn", "a.ass").Ok, "Burn-in in MP4 must be allowed");
            var badWebm = Cmd.ValidateCompatibility("x264", "webm", "压制音频 (Opus)", "none");
            Assert(!badWebm.Ok && badWebm.SuggestedContainer == "mkv", "x264 in WebM must be flagged");
            var badAudio = Cmd.ValidateCompatibility("vp9", "webm", "压制音频 (AAC)", "none");
            Assert(!badAudio.Ok && badAudio.SuggestedAudioMode == "压制音频 (Opus)", "AAC in WebM must suggest Opus");
        });

        Test("Cmd.AudioExtensionFor & AudioEncode: Formats + Loudnorm + SampleRate/Channels", () =>
        {
            AssertEq(Cmd.AudioExtensionFor("AAC"), ".m4a");
            AssertEq(Cmd.AudioExtensionFor("Opus"), ".opus");
            AssertEq(Cmd.AudioExtensionFor("MP3"), ".mp3");
            AssertEq(Cmd.AudioExtensionFor("FLAC"), ".flac");
            AssertEq(Cmd.AudioExtensionFor("ALAC"), ".m4a");
            AssertEq(Cmd.AudioExtensionFor("WAV"), ".wav");

            var args = Cmd.AudioEncode("a.wav", "a.opus", "Opus", 128, "", loudnorm: true, sampleRate: 48000, channels: 2);
            Assert(args.Contains("libopus") && args.Contains("-af") && args.Contains("-ar") && args.Contains("-ac"),
                "AudioEncode should apply libopus, loudnorm, sample rate, and channels");
        });

        Test("Cmd.AudioMerge: DefaultAudioMergeExtension, DefaultAudioMergePath, ResolveAudioMergeOutputs", () =>
        {
            AssertEq(Cmd.AudioMergeSuffix, "_合并音频");
            AssertEq(Cmd.DefaultAudioMergeExtension(Array.Empty<string>(), "FLAC"), ".flac");
            AssertEq(Cmd.DefaultAudioMergeExtension(new[] { @"C:\a\one.mp3", @"C:\a\two.mp3" }, "FLAC"), ".mp3");
            AssertEq(Cmd.DefaultAudioMergeExtension(new[] { @"C:\a\one.mp3", @"C:\a\two.flac" }, "FLAC"), ".flac");
            AssertEq(Cmd.DefaultAudioMergePath(Array.Empty<string>(), "AAC", ""), "");

            var tempDir = Path.Combine(Path.GetTempPath(), "maruko-merge-test-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tempDir);
            try
            {
                var first = Path.Combine(tempDir, "song1.mp3");
                var second = Path.Combine(tempDir, "song2.mp3");
                var outDir = Path.Combine(tempDir, "out");
                Directory.CreateDirectory(outDir);

                var defaultPath = Cmd.DefaultAudioMergePath(new[] { first, second }, "FLAC", outDir);
                AssertEq(defaultPath, Path.Combine(outDir, "song1_合并音频.mp3"), "DefaultAudioMergePath should use outDir and _合并音频");

                // Fallback to source dir when outDir does not exist
                var fallbackPath = Cmd.DefaultAudioMergePath(new[] { first, second }, "FLAC", Path.Combine(tempDir, "missing"));
                AssertEq(fallbackPath, Path.Combine(tempDir, "song1_合并音频.mp3"), "Fallback to source dir expected");

                // Empty customOutput -> default lossless + reencode outputs
                var (defLossless, defReencode) = Cmd.ResolveAudioMergeOutputs(first, "FLAC", outDir, "");
                AssertEq(defLossless, Path.Combine(outDir, "song1_合并音频.mp3"));
                AssertEq(defReencode, Path.Combine(outDir, "song1_合并音频.flac"));

                // Bare filename without extension
                var (bareLossless, bareReencode) = Cmd.ResolveAudioMergeOutputs(first, "Opus", outDir, "mix_final");
                AssertEq(bareLossless, Path.Combine(outDir, "mix_final.mp3"));
                AssertEq(bareReencode, Path.Combine(outDir, "mix_final.opus"));

                // Bare filename with extension
                var (bareExtLossless, bareExtReencode) = Cmd.ResolveAudioMergeOutputs(first, "Opus", outDir, "mix_final.mp3");
                AssertEq(bareExtLossless, Path.Combine(outDir, "mix_final.mp3"));
                AssertEq(bareExtReencode, Path.Combine(outDir, "mix_final.opus"));

                // Directory path
                var (dirLossless, dirReencode) = Cmd.ResolveAudioMergeOutputs(first, "MP3", "", outDir + Path.DirectorySeparatorChar);
                AssertEq(dirLossless, Path.Combine(outDir, "song1_合并音频.mp3"));
                AssertEq(dirReencode, Path.Combine(outDir, "song1_合并音频.mp3"));

                // Full path + custom encoder keeps user extension on reencode
                var fullCustom = Path.Combine(outDir, "custom_out.mka");
                var (fullLossless, fullReencode) = Cmd.ResolveAudioMergeOutputs(first, "自定义", "", fullCustom);
                AssertEq(fullLossless, Path.Combine(outDir, "custom_out.mp3"));
                AssertEq(fullReencode, fullCustom);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        });

        Test("Cmd.OutputPathValidation: NormalizePath, ValidateOutputDirectory, ResolveOutputFile, ResolveAudioMergeOutputPair", () =>
        {
            // NormalizePath
            AssertEq(Cmd.NormalizePath(null), "");
            AssertEq(Cmd.NormalizePath("   "), "");
            AssertEq(Cmd.NormalizePath("  \"C:\\Media\\video.mp4\"  "), @"C:\Media\video.mp4");
            AssertEq(Cmd.NormalizePath(@"  C:\Media\video.mp4  "), @"C:\Media\video.mp4");

            var tempDir = Path.Combine(Path.GetTempPath(), "maruko-path-val-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tempDir);
            try
            {
                var srcDir = Path.Combine(tempDir, "src");
                var existingOutDir = Path.Combine(tempDir, "out");
                var missingDir = Path.Combine(tempDir, "missing_folder");
                Directory.CreateDirectory(srcDir);
                Directory.CreateDirectory(existingOutDir);

                var srcVideo = Path.Combine(srcDir, "demo.mp4");
                var srcAudio = Path.Combine(srcDir, "a1.mp3");
                var srcAudio2 = Path.Combine(srcDir, "a2.mp3");
                File.WriteAllText(srcVideo, "v");
                File.WriteAllText(srcAudio, "a1");
                File.WriteAllText(srcAudio2, "a2");

                // ValidateOutputDirectory
                AssertEq(Cmd.ValidateOutputDirectory("").Error, OutputPathError.Empty);
                AssertEq(Cmd.ValidateOutputDirectory("   ").Error, OutputPathError.Empty);
                var okDir = Cmd.ValidateOutputDirectory(existingOutDir);
                Assert(okDir.Ok && okDir.Path == Path.GetFullPath(existingOutDir), "Existing dir must succeed");
                var missDir = Cmd.ValidateOutputDirectory(missingDir);
                AssertEq(missDir.Error, OutputPathError.DirectoryNotFound);
                AssertEq(missDir.ErrorDetail, Path.GetFullPath(missingDir));
                var fileAsDir = Cmd.ValidateOutputDirectory(srcVideo);
                AssertEq(fileAsDir.Error, OutputPathError.DirectoryNotFound);

                // ResolveOutputFile: blank output with source defaults to <srcDir>/<stem>_out.mp4 and increments if taken
                var defOut = Cmd.ResolveOutputFile("", srcVideo, "_out", ".mp4");
                Assert(defOut.Ok && defOut.Path == Path.Combine(srcDir, "demo_out.mp4"), $"Expected demo_out.mp4, got {defOut.Path}");
                File.WriteAllText(defOut.Path, "taken");
                var defOut2 = Cmd.ResolveOutputFile("   ", srcVideo, "_out", ".mp4");
                Assert(defOut2.Ok && defOut2.Path == Path.Combine(srcDir, "demo_out_1.mp4"), $"Expected demo_out_1.mp4, got {defOut2.Path}");

                // Blank output with no source file returns Empty
                AssertEq(Cmd.ResolveOutputFile("", null, "_out", ".mp4").Error, OutputPathError.Empty);

                // Output inside existing directory succeeds
                var explicitOk = Cmd.ResolveOutputFile(Path.Combine(existingOutDir, "custom.mp4"), srcVideo, "_out", ".mp4");
                Assert(explicitOk.Ok && explicitOk.Path == Path.Combine(existingOutDir, "custom.mp4"));

                // Output inside missing directory returns DirectoryNotFound and never creates it
                var explicitMissing = Cmd.ResolveOutputFile(Path.Combine(missingDir, "custom.mp4"), srcVideo, "_out", ".mp4");
                AssertEq(explicitMissing.Error, OutputPathError.DirectoryNotFound);
                AssertEq(explicitMissing.ErrorDetail, Path.GetFullPath(missingDir));
                Assert(!Directory.Exists(missingDir), "ResolveOutputFile must not create missing directory");

                // Missing directory with trailing slash
                var trailingMissing = Cmd.ResolveOutputFile(missingDir + Path.DirectorySeparatorChar, srcVideo, "_out", ".mp4");
                AssertEq(trailingMissing.Error, OutputPathError.DirectoryNotFound);

                // Existing directory path resolves inside it
                var dirRes1 = Cmd.ResolveOutputFile(existingOutDir, srcVideo, "_out", ".mp4");
                var dirRes2 = Cmd.ResolveOutputFile(existingOutDir + Path.DirectorySeparatorChar, srcVideo, "_out", ".mp4");
                Assert(dirRes1.Ok && dirRes1.Path == Path.Combine(existingOutDir, "demo_out.mp4"));
                Assert(dirRes2.Ok && dirRes2.Path == Path.Combine(existingOutDir, "demo_out.mp4"));

                // Bare filename resolves inside source directory
                var bareRes = Cmd.ResolveOutputFile("custom.mp4", srcVideo, "_out", ".mp4");
                Assert(bareRes.Ok && bareRes.Path == Path.Combine(srcDir, "custom.mp4"));

                // Same as input rejected
                var sameRes = Cmd.ResolveOutputFile(srcVideo, srcVideo, "_out", ".mp4", new[] { srcVideo });
                AssertEq(sameRes.Error, OutputPathError.SameAsInput);

                // Invalid filename chars rejected
                var badNameRes = Cmd.ResolveOutputFile(Path.Combine(existingOutDir, "bad|out.mp4"), srcVideo, "_out", ".mp4");
                AssertEq(badNameRes.Error, OutputPathError.InvalidPath);

                // ResolveAudioMergeOutputPair: blank custom output -> <first>_合并音频
                var mergeDefault = Cmd.ResolveAudioMergeOutputPair(srcAudio, "FLAC", existingOutDir, "", new[] { srcAudio, srcAudio2 }, out var ml1, out var mr1);
                Assert(mergeDefault.Ok);
                AssertEq(ml1, Path.Combine(existingOutDir, "a1_合并音频.mp3"));
                AssertEq(mr1, Path.Combine(existingOutDir, "a1_合并音频.flac"));

                var mergeDefaultSrcDir = Cmd.ResolveAudioMergeOutputPair(srcAudio, "FLAC", "", "", new[] { srcAudio, srcAudio2 }, out var ml2, out var mr2);
                Assert(mergeDefaultSrcDir.Ok);
                AssertEq(ml2, Path.Combine(srcDir, "a1_合并音频.mp3"));
                AssertEq(mr2, Path.Combine(srcDir, "a1_合并音频.flac"));

                // Missing output parent dir rejected and NOT created
                var mergeMissingFile = Cmd.ResolveAudioMergeOutputPair(srcAudio, "FLAC", "", Path.Combine(missingDir, "merged.mp3"), new[] { srcAudio, srcAudio2 }, out _, out _);
                AssertEq(mergeMissingFile.Error, OutputPathError.DirectoryNotFound);
                Assert(!Directory.Exists(missingDir), "ResolveAudioMergeOutputPair must not create missing directory");

                // Missing directory with trailing slash rejected
                var mergeMissingDir = Cmd.ResolveAudioMergeOutputPair(srcAudio, "FLAC", "", missingDir + Path.DirectorySeparatorChar, new[] { srcAudio, srcAudio2 }, out _, out _);
                AssertEq(mergeMissingDir.Error, OutputPathError.DirectoryNotFound);

                // Same as any input rejected
                var mergeSame = Cmd.ResolveAudioMergeOutputPair(srcAudio, "FLAC", "", srcAudio2, new[] { srcAudio, srcAudio2 }, out var mlSame, out var mrSame);
                AssertEq(mergeSame.Error, OutputPathError.SameAsInput);
                AssertEq(mlSame, "");
                AssertEq(mrSame, "");

                // Existing directory custom output succeeds
                var mergeExisting = Cmd.ResolveAudioMergeOutputPair(srcAudio, "Opus", "", Path.Combine(existingOutDir, "mix.mp3"), new[] { srcAudio, srcAudio2 }, out var mlOk, out var mrOk);
                Assert(mergeExisting.Ok);
                AssertEq(mlOk, Path.Combine(existingOutDir, "mix.mp3"));
                AssertEq(mrOk, Path.Combine(existingOutDir, "mix.opus"));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        });

        Test("Cmd.MuxTracks: Audio-less MKV + Subtitle maps input index 1:s:0? (NOT 2:s:0 or 1:0!)", () =>
        {
            var args = Cmd.Mux("v.mp4", null, "s.ass", "out.mkv", "原样", "原样");
            Assert(args.Contains("0:v:0"), "Must map video 0:v:0");
            Assert(args.Contains("1:s:0?"), $"Audio-less subtitle must map 1:s:0?, got: {string.Join(" ", args)}");
            Assert(!args.Contains("2:s:0"), "Must NOT hardcode 2:s:0 when audio is absent");
        });

        Test("Cmd.MuxTracks: Multi-track delay, language, title, default & disposition reset", () =>
        {
            var args = Cmd.MuxTracks(new[]
            {
                new MuxTrackInput("v.mkv", "video", 0),
                new MuxTrackInput("a1.flac", "audio", 0, "jpn", "Japanese", false, 0),
                new MuxTrackInput("a2.m4a", "audio", 0, "chi", "Chinese", true, 0.25),
                new MuxTrackInput("s1.ass", "subtitle", 0, "chi", "简中", true, -0.5),
            }, "out.mkv", "mkv");
            Assert(args.Contains("-itsoffset") && args.Contains("0.25") && args.Contains("-0.5"), "Per-track delay expected");
            Assert(args.Contains("language=jpn") && args.Contains("language=chi"), "Track language metadata expected");
            Assert(args.Contains("-disposition:a:0") && args.Contains("0"), "Non-default audio track must clear default disposition");
            Assert(args.Contains("-disposition:a:1") && args.Contains("default"), "Default audio track must set default disposition");
        });

        Test("Cmd.MkvMergeTracks: Stream isolation, fps/dar, -1 selectors, and default flags", () =>
        {
            var args = Cmd.MkvMergeTracks(new[]
            {
                new MuxTrackInput("movie.mp4", "video", 0),
                new MuxTrackInput("a1.m4a", "audio", 0, "jpn", "JP", false, 0),
                new MuxTrackInput("a2.m4a", "audio", 0, "chi", "CN", true, 0.15),
                new MuxTrackInput("sub.ass", "subtitle", 0, "chi", "简中", true, 0),
            }, "out.mkv", fps: "23.976", dar: "16:9");
            var joined = string.Join(" ", args);
            Assert(args.Contains("--no-audio") && args.Contains("--no-subtitles"), $"Video track must exclude audio/subs: {joined}");
            Assert(args.Contains("--no-video"), $"Audio/sub tracks must exclude video: {joined}");
            Assert(args.Contains("--default-duration") && args.Contains("-1:24000/1001p"), $"Video FPS expected: {joined}");
            Assert(args.Contains("--aspect-ratio") && args.Contains("-1:16:9"), $"Video DAR expected: {joined}");
            Assert(args.Contains("--sync") && args.Contains("-1:150"), $"Audio sync ms expected: {joined}");
            Assert(args.Contains("-1:no") && args.Contains("-1:yes"), $"Default flag yes/no pair expected: {joined}");
        });

        Test("Cmd.OnePic / Clip / Rotate / GIF / WebP / Convert", () =>
        {
            var op = Cmd.OnePic("img.png", "a.mp3", "out.mp4", 1, 23, 160, false, maxSeconds: 30, fitWidth: 1920, fitHeight: 1080);
            Assert(op.Contains("-t") && op.Contains("30") && !op.Contains("-shortest"), "OnePic maxSeconds must use -t");

            var clipFast = Cmd.Clip("in.mp4", "out.mp4", "00:00:05", "00:00:15", reencode: false);
            Assert(clipFast.Contains("copy") && clipFast.Contains("make_zero"), "Lossless clip expected");

            var clipRe = Cmd.Clip("in.mp4", "out.mp4", "00:00:05", "00:00:15", reencode: true);
            Assert(clipRe.Contains("libx264") && !clipRe.Contains("copy"), "Reencode clip expected");

            var rotFast = Cmd.Rotate("in.mp4", "out.mp4", "顺时针90度", losslessMetadata: true);
            Assert(rotFast.Contains("-display_rotation") && rotFast.Contains("copy"), "Lossless rotate expected");

            var flip = Cmd.Rotate("in.mp4", "out.mov", "水平翻转", losslessMetadata: true);
            Assert(flip.Contains("hflip") && flip.Contains("libx264") && flip.Contains("+faststart"), "Flips must re-encode and keep +faststart for .mov");

            Assert(Cmd.CanCopyAudioIntoMp4("a.m4a") && Cmd.CanCopyAudioIntoMp4("a.mp3"), "m4a/mp3 copyable into MP4");
            Assert(!Cmd.CanCopyAudioIntoMp4("a.wav") && !Cmd.CanCopyAudioIntoMp4("a.ogg"), "wav/ogg should not stream-copy into MP4");

            var gif = Cmd.ToAnimatedImage("in.mp4", "out.gif", "gif", 12, 480, 1, 4);
            Assert(gif.Contains("-filter_complex") && gif.Any(x => x.Contains("palettegen")), "GIF must use palettegen");

            var webp = Cmd.ToAnimatedImage("in.mp4", "out.webp", "webp", 12, 480, 0, 3);
            Assert(webp.Contains("libwebp"), "WebP must use libwebp");

            var conv = Cmd.Convert("in.flv", "out.mp4", "mp4", false, 160, threads: 4);
            Assert(conv.Contains("-threads") && conv.Contains("4"), "Convert must respect threads");
        });

        Test("FilterBuilder: FFmpeg filtergraph + VapourSynth + modern AviSynth+ (no DirectShowSource)", () =>
        {
            var fs = new FilterSpec
            {
                VideoPath = "C:\\vid\\a.mp4",
                EnableColor = true,
                Brightness = 0.1,
                EnableResize = true,
                Width = 1280,
                Height = 720,
                EnableCrop = true,
                CropExpr = "8,0,-8,0",
                EnableDeinterlace = true,
                EnableDeband = true,
            };
            var vf = FilterBuilder.BuildFfmpegFilter(fs);
            Assert(vf.Contains("bwdif") && vf.Contains("crop=iw-16:ih-0:8:0") && vf.Contains("scale=1280:720") && vf.Contains("eq=") && vf.Contains("gradfun"),
                "Unexpected FFmpeg filtergraph: " + vf);

            var vpy = FilterBuilder.BuildVapourSynthScript(fs);
            Assert(vpy.Contains("LWLibavSource"), "VapourSynth should use LWLibavSource");

            var avs = FilterBuilder.BuildAviSynthPlusScript(fs);
            Assert(avs.Contains("LSMASHVideoSource") && !avs.Contains("DirectShowSource"), "AviSynth+ must replace DirectShowSource");
        });

        Test("Runner.FfmpegProgressParser parses structured -progress pipe:1 output", () =>
        {
            var p = new FfmpegProgressParser();
            Assert(!p.Feed("frame=125", out _), "frame should not flush");
            Assert(!p.Feed("fps=62.5", out _), "fps should not flush");
            Assert(!p.Feed("total_size=5242880", out _), "total_size should not flush");
            Assert(!p.Feed("out_time_us=5000000", out _), "out_time_us should not flush");
            Assert(!p.Feed("speed=2.50x", out _), "speed should not flush");
            Assert(p.Feed("progress=continue", out var s), "progress=continue should flush sample");
            AssertEq(s.Frame, 125L);
            Assert(Math.Abs(s.Fps - 62.5) < 0.01);
            Assert(Math.Abs(s.OutTimeSeconds - 5.0) < 0.001);
            Assert(Math.Abs(s.Speed - 2.5) < 0.01);
            AssertEq(s.TotalSizeBytes, 5242880L);
            Assert(!s.IsEnd);
        });

        Test("Encoders: ParseEncoderList, Resolve legacy IDs, MapSpeed", () =>
        {
            var parsed = Encoders.ParseEncoderList(" V..... libx264 H.264\n V....D hevc_nvenc NVENC\n A..... aac Audio\n");
            Assert(parsed.Contains("libx264") && parsed.Contains("hevc_nvenc") && !parsed.Contains("aac"), "Parser failed");

            AssertEq(Encoders.Resolve("x265_64-10bit[gcc].exe").Id, "x265_10bit");
            AssertEq(Encoders.Resolve("nvenc_h265_10bit").PixelFormat, "p010le");
            AssertEq(Encoders.MapSpeed(Encoders.FindById("svt_av1"), "medium"), "6");
            AssertEq(Encoders.MapSpeed(Encoders.FindById("nvenc_h264"), "slow"), "p6");
            AssertEq(Encoders.MapSpeed(Encoders.FindById("amf_h265"), "fast"), "speed");
        });

        Test("Ff.ParseFfprobeJson detects HDR10, chapters, attachments, stream TypeIndex", () =>
        {
            const string json = """
            {
              "format": { "format_long_name": "Matroska", "duration": "120.5", "size": "104857600", "bit_rate": "6961000" },
              "streams": [
                { "index": 0, "codec_type": "video", "codec_name": "hevc", "width": 3840, "height": 2160, "avg_frame_rate": "24000/1001", "pix_fmt": "yuv420p10le", "color_transfer": "smpte2084", "side_data_list": [{ "side_data_type": "Mastering display metadata" }] },
                { "index": 1, "codec_type": "audio", "codec_name": "flac", "channels": 2, "sample_rate": "48000", "tags": { "language": "jpn" } },
                { "index": 2, "codec_type": "subtitle", "codec_name": "ass", "tags": { "language": "chi" } },
                { "index": 3, "codec_type": "attachment", "codec_name": "ttf", "tags": { "filename": "font.ttf", "mimetype": "application/x-truetype-font" } }
              ],
              "chapters": [{ "start_time": "0.0", "end_time": "60.0", "tags": { "title": "OP" } }]
            }
            """;
            var mi = Ff.ParseFfprobeJson(json, "movie.mkv");
            Assert(mi != null, "Expected MediaInfo");
            Assert(mi!.Video!.IsHdr && mi.Video.HdrLabel == "HDR10", "Expected HDR10 detection");
            AssertEq(mi.Video.EffectiveBitDepth, 10);
            AssertEq(mi.Audios.Count, 1);
            AssertEq(mi.Subs.Count, 1);
            AssertEq(mi.Attachments.Count, 1);
            AssertEq(mi.Chapters.Count, 1);
            AssertEq(Cmd.ExtractExtensionFor(mi.Audios[0]), ".flac");
            AssertEq(Cmd.ExtractExtensionFor(mi.Subs[0]), ".ass");
            AssertEq(Cmd.ExtractExtensionFor(mi.Attachments[0]), ".ttf");
        });

        Test("Presets: Categorized built-ins, SpecTags, and auto-switch to Custom on ANY param change", () =>
        {
            Assert(Presets.BuiltIns.Count >= 8, "Expected rich built-in preset catalog");
            foreach (var p in Presets.BuiltIns)
            {
                Assert(!string.IsNullOrWhiteSpace(p.Name) && !string.IsNullOrWhiteSpace(p.Category), "Preset name/category required");
                Assert(p.SpecTags().Count >= 3, $"Preset {p.Name} should produce spec badges");
            }

            var hevc = Presets.BuiltIns.First(p => p.EncoderId == "x265_10bit");
            var exact = new PresetSnapshot(
                Engine: "ffmpeg",
                EncoderId: "x265_10bit",
                Speed: hevc.Speed,
                RateMode: hevc.RateMode,
                Quality: hevc.Quality,
                Bitrate: hevc.Bitrate,
                TargetSizeMb: hevc.TargetSizeMb,
                Container: hevc.Container,
                KeepFps: true,
                FpsText: "保持原帧率",
                KeepResolution: true,
                Width: 3840, // different source resolution must NOT break KeepResolution=true preset!
                Height: 2160,
                AudioMode: hevc.AudioMode,
                AudioBitrate: hevc.AudioBitrate,
                HdrToSdr: false,
                Deinterlace: false);

            Assert(hevc.Matches(exact), "Exact parameters (with arbitrary source width/height when KeepResolution=true) must match");
            Assert(!hevc.Matches(exact with { Quality = hevc.Quality - 1 }), "Changing CRF must invalidate preset -> Custom");
            Assert(!hevc.Matches(exact with { Speed = "fast" }), "Changing Speed must invalidate preset -> Custom");
            Assert(!hevc.Matches(exact with { Container = "mkv" }), "Changing Container must invalidate preset -> Custom");
            Assert(!hevc.Matches(exact with { EncoderId = "x264" }), "Changing Encoder must invalidate preset -> Custom");
            Assert(!hevc.Matches(exact with { Engine = "handbrake" }), "Changing Engine must invalidate preset -> Custom");
            Assert(!hevc.Matches(exact with { KeepResolution = false }), "Disabling KeepResolution must invalidate preset -> Custom");
            Assert(!hevc.Matches(exact with { KeepFps = false, FpsText = "60" }), "Changing FPS must invalidate preset -> Custom");
            Assert(!hevc.Matches(exact with { AudioBitrate = 320 }), "Changing AudioBitrate must invalidate preset -> Custom");
            Assert(!hevc.Matches(exact with { HdrToSdr = true }), "Enabling HDR->SDR must invalidate preset -> Custom");
            Assert(!hevc.Matches(exact with { Deinterlace = true }), "Enabling Deinterlace must invalidate preset -> Custom");

            var p1080 = Presets.BuiltIns.First(p => !p.KeepResolution && p.Width == 1920 && p.Height == 1080);
            var s1080 = new PresetSnapshot("ffmpeg", p1080.EncoderId, p1080.Speed, p1080.RateMode, p1080.Quality, p1080.Bitrate, p1080.TargetSizeMb, p1080.Container, true, "保持原帧率", false, 1920, 1080, p1080.AudioMode, p1080.AudioBitrate, false, false);
            Assert(p1080.Matches(s1080), "1080p preset must match 1920x1080");
            Assert(!p1080.Matches(s1080 with { Width = 1280, Height = 720 }), "Changing 1080p resolution to 720p must invalidate preset -> Custom");
        });

        Test("Encoders & HbCatalog: Container/encoder compatibility matrix (PR #3)", () =>
        {
            AssertEq(Encoders.GetCompatibility("x264", "mp4"), EncoderCompatibility.Supported);
            AssertEq(Encoders.GetCompatibility("x264", "mkv"), EncoderCompatibility.Supported);
            AssertEq(Encoders.GetCompatibility("x264", "webm"), EncoderCompatibility.Unsupported);
            AssertEq(Encoders.GetCompatibility("x264_10bit", "mp4"), EncoderCompatibility.Warning);
            AssertEq(Encoders.GetCompatibility("x265_12bit", "mp4"), EncoderCompatibility.Warning);
            AssertEq(Encoders.GetCompatibility("vp9", "mp4"), EncoderCompatibility.Unsupported);
            AssertEq(Encoders.GetCompatibility("vp9", "mkv"), EncoderCompatibility.Supported);
            AssertEq(Encoders.GetCompatibility("vp9", "webm"), EncoderCompatibility.Supported);
            AssertEq(Encoders.GetCompatibility("nvenc_av1", "webm"), EncoderCompatibility.Supported);
            AssertEq(Encoders.GetCompatibility("nvenc_av1", "mov"), EncoderCompatibility.Unsupported);
            AssertEq(Encoders.GetCompatibility("x264", "mov", "ffmpeg"), EncoderCompatibility.Supported);
            AssertEq(Encoders.GetCompatibility("x264", "mov", "handbrake"), EncoderCompatibility.Unsupported);

            AssertEq(Encoders.PreferredContainerFor("vp9"), "mkv");
            AssertEq(Encoders.PreferredContainerFor("x264"), "mp4");
            Assert(Encoders.CompatibilityTip("x264", "webm", forContainerOption: true) != null, "Unsupported pair must return tooltip");
            Assert(Encoders.CompatibilityTip("x264", "mp4", forContainerOption: true) == null, "Supported pair must return null tooltip");

            AssertEq(HbCatalog.GetCompatibility("x264_10bit", "mp4"), HbCompatibility.Warning);
            AssertEq(HbCatalog.GetCompatibility("VP9", "mp4"), HbCompatibility.Unsupported);
            AssertEq(HbCatalog.PreferredContainerFor("VP9"), "mkv");
        });

        Test("AppSettings: component download defaults & HandBrake engine fields round-trip", () =>
        {
            var s = new AppSettings();
            AssertEq(s.VideoEngine, "ffmpeg");
            AssertEq(s.FfmpegDownloadSource, "gyan");
            AssertEq(s.FfmpegMirrorUrl, "");
            AssertEq(s.HbEncoder, "x264 (H.264) 8bit");

            var json = System.Text.Json.JsonSerializer.Serialize(s);
            var r = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json)!;
            AssertEq(r.VideoEngine, "ffmpeg");
            AssertEq(r.FfmpegDownloadSource, "gyan");
            AssertEq(r.HbEncoder, "x264 (H.264) 8bit");
        });

        Test("ToolDownloader: FFmpeg source resolution & official component URLs", () =>
        {
            AssertEq(ToolDownloader.ResolveFfmpegUrl(null, null), ToolDownloader.FfmpegEssentialsUrl);
            AssertEq(ToolDownloader.ResolveFfmpegUrl("gyan", null), ToolDownloader.FfmpegEssentialsUrl);
            AssertEq(ToolDownloader.ResolveFfmpegUrl("BTBN", null), ToolDownloader.FfmpegBtbNUrl);
            AssertEq(ToolDownloader.ResolveFfmpegUrl("custom", " https://mirror.example.com/ffmpeg.zip "), "https://mirror.example.com/ffmpeg.zip");

            bool threw = false;
            try { ToolDownloader.ResolveFfmpegUrl("custom", "ftp://mirror.example.com/ffmpeg.zip"); }
            catch (InvalidOperationException) { threw = true; }
            Assert(threw, "Non-http(s) custom mirror URLs must be rejected");
            threw = false;
            try { ToolDownloader.ResolveFfmpegUrl("custom", ""); }
            catch (InvalidOperationException) { threw = true; }
            Assert(threw, "Empty custom mirror URL must be rejected");

            Assert(ToolDownloader.IsHttpUrl("https://a.example/x.zip"));
            Assert(!ToolDownloader.IsHttpUrl("file:///C:/x.zip"));
            Assert(!ToolDownloader.IsHttpUrl(null));

            AssertEq(ToolDownloader.MkvToolNixUrl("104.0"),
                "https://mkvtoolnix.download/windows/releases/104.0/mkvtoolnix-64-bit-104.0.7z");
            AssertEq(ToolDownloader.MediaInfoZipUrl("26.12"),
                "https://mediaarea.net/download/binary/libmediainfo0/26.12/MediaInfo_DLL_26.12_Windows_x64_WithoutInstaller.zip");
            AssertEq(ToolDownloader.HandBrakeZipUrl("1.12.0"),
                "https://github.com/HandBrake/HandBrake/releases/download/1.12.0/HandBrakeCLI-1.12.0-win-x86_64.zip");
            Assert(ToolDownloader.IsPathInside(ToolDownloader.HandBrakeManagedDir,
                Path.Combine(ToolDownloader.HandBrakeManagedDir, "HandBrakeCLI.exe")),
                "Downloaded HandBrakeCLI must live inside its managed folder");
        });

        Test("ToolDownloader: managed folder containment and delete guard", () =>
        {
            Assert(ToolDownloader.IsPathInside(@"C:\App\tools\ffmpeg", @"C:\App\tools\ffmpeg\bin\ffmpeg.exe"));
            Assert(ToolDownloader.IsPathInside(@"C:\App\tools\ffmpeg\", @"c:\app\tools\FFMPEG\bin\ffprobe.exe"));
            Assert(ToolDownloader.IsPathInside(@"C:\App\tools\ffmpeg", @"C:\App\tools\ffmpeg\..\ffmpeg\bin\ffmpeg.exe"));
            Assert(!ToolDownloader.IsPathInside(@"C:\App\tools\ffmpeg", @"C:\App\tools\ffmpeg2\bin\ffmpeg.exe"));
            Assert(!ToolDownloader.IsPathInside(@"C:\App\tools\ffmpeg", @"C:\App\tools\ffmpeg"));
            Assert(!ToolDownloader.IsPathInside(@"C:\App\tools\ffmpeg", @"C:\App\tools\ffmpeg\..\other\x.exe"));
            Assert(!ToolDownloader.IsPathInside(@"C:\App\tools\ffmpeg", null));
            Assert(!ToolDownloader.IsPathInside(@"C:\App\tools\ffmpeg", "   "));
            Assert(!ToolDownloader.IsPathInside(null, @"C:\App\tools\ffmpeg\ffmpeg.exe"));

            bool threw = false;
            try { ToolDownloader.DeleteManagedFolder(Path.Combine(Path.GetTempPath(), "maruko-not-managed-" + Guid.NewGuid().ToString("N"))); }
            catch (InvalidOperationException) { threw = true; }
            Assert(threw, "DeleteManagedFolder must refuse folders outside the managed tools directory");

            threw = false;
            try { ToolDownloader.DeleteManagedFolder(Path.GetDirectoryName(ToolDownloader.FfmpegManagedDir)!); }
            catch (InvalidOperationException) { threw = true; }
            Assert(threw, "DeleteManagedFolder must refuse the managed root itself");

            threw = false;
            try { ToolDownloader.DeleteManagedFolder("ffmpeg"); }
            catch (InvalidOperationException) { threw = true; }
            Assert(threw, "DeleteManagedFolder must reject relative paths");
        });

        Test("L: Bilingual T() and F() formatting", () =>
        {
            L.SetLanguage(L.English);
            AssertEq(L.T("任务队列"), "Task queue");
            AssertEq(L.T("停止任务并退出"), "Cancel tasks & exit");
            AssertEq(L.T("已复制"), "Copied");
            AssertEq(L.T("多轨混流"), "Multi-track");
            AssertEq(L.T("批量换封装"), "Batch remux");
            AssertEq(L.T("设置已自动保存"), "Settings saved automatically");
            AssertEq(L.T("输出文件不能与输入文件相同"), "Output path cannot be the same as the input file");
            AssertEq(L.T("输出文件名"), "Output file");
            AssertEq(L.T("输出文件"), "Output file");
            AssertEq(L.T("取消下载"), "Cancel download");
            AssertEq(L.T("打开所在目录"), "Open folder");
            AssertEq(L.T("未检测到（留空自动探测）"), "Not detected (leave empty to auto-detect)");
            AssertEq(L.T("队列中存在失败任务，已跳过自动关机/休眠。"), "Queue had failed task(s); skipped automatic shutdown/sleep.");
            AssertEq(L.F("音轨 {0}", "Audio {0}", 2), "Audio 2");
            L.SetLanguage(L.Chinese);
            AssertEq(L.T("任务队列"), "任务队列");
            AssertEq(L.F("音轨 {0}", "Audio {0}", 2), "音轨 2");
        });

        Test("AppSettings & AppState: MuxBatchMode, output dirs persistence and Rotate isolation", () =>
        {
            var settings = new AppSettings
            {
                MuxBatchMode = true,
                AudioBatchMode = true,
                AudioMergeMode = true,
                VideoBatchMode = false,
                AudioOutputDir = @"D:\AudioOut",
                MuxOutputDir = @"D:\MuxOut",
            };
            var json = System.Text.Json.JsonSerializer.Serialize(settings);
            var restored = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json)!;
            Assert(restored.MuxBatchMode, "MuxBatchMode must round-trip through JSON");
            Assert(restored.AudioBatchMode, "AudioBatchMode must round-trip through JSON");
            Assert(restored.AudioMergeMode, "AudioMergeMode must round-trip through JSON");
            Assert(!restored.VideoBatchMode, "VideoBatchMode must remain false");
            AssertEq(restored.AudioOutputDir, @"D:\AudioOut");
            AssertEq(restored.MuxOutputDir, @"D:\MuxOut");

            var state = new AppState
            {
                ClipInput = "clip.mp4",
                ClipOutput = "clip_clip.mp4",
                RotateInput = "rot.mp4",
                RotateOutput = "rot_rot.mp4",
            };
            AssertEq(state.ClipInput, "clip.mp4");
            AssertEq(state.RotateInput, "rot.mp4");
            Assert(state.ClipOutput != state.RotateOutput, "Rotate and Clip output paths must stay isolated");
        });

        Test("AppPaths.PruneOldLogs & AppState cross-page handoff events", () =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "maruko-log-prune-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            try
            {
                var baseTime = DateTime.UtcNow.AddMinutes(-10);
                for (int i = 0; i < 6; i++)
                {
                    var p = Path.Combine(dir, $"job-20260101-00000{i}-{i}.log");
                    File.WriteAllText(p, $"log {i}");
                    File.SetLastWriteTimeUtc(p, baseTime.AddMinutes(i));
                }
                AppPaths.PruneOldLogs(dir, maxFiles: 3);
                var left = Directory.GetFiles(dir, "job-*.log").Select(Path.GetFileName).OrderBy(n => n).ToArray();
                AssertEq(left.Length, 3);
                Assert(left.Contains("job-20260101-000003-3.log") && left.Contains("job-20260101-000005-5.log"),
                    "PruneOldLogs must retain newest 3 logs");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }

            var st = new AppState();
            string? gotAudio = null, gotMi = null;
            int gotMuxCount = 0;
            st.AudioInputRequested += p => gotAudio = p;
            st.MediaInfoRequested += p => gotMi = p;
            st.MuxFilesRequested += list => gotMuxCount = list.Count;
            st.SendToAudio("a.flac");
            st.SendToMediaInfo("m.mkv");
            st.SendToMux(new[] { "v.mp4", "a.m4a" });
            AssertEq(gotAudio, "a.flac");
            AssertEq(gotMi, "m.mkv");
            AssertEq(gotMuxCount, 2);
        });

        Test("Runner.NormalizeExplorerFolder & FormatExplorerSelectArguments", () =>
        {
            AssertEq(Runner.NormalizeExplorerFolder(@"C:\"), @"C:\");
            AssertEq(Runner.NormalizeExplorerFolder(@"C:\Tools\ffmpeg\bin\"), @"C:\Tools\ffmpeg\bin");
            AssertEq(
                Runner.FormatExplorerSelectArguments(@"C:\媒体工具\My Tools\ffprobe.exe"),
                @"/select,""C:\媒体工具\My Tools\ffprobe.exe""");
        });

        Test("TaskQueue cached aggregate stats match item states", () =>
        {
            var q = new TaskQueue();
            var running = new QueueItem { Title = "alpha" };
            var paused = new QueueItem { Title = "beta" };
            var completed = new QueueItem { Title = "gamma" };
            var failed = new QueueItem { Title = "delta" };
            q.Items.Add(running);
            q.Items.Add(paused);
            q.Items.Add(completed);
            q.Items.Add(failed);
            running.Status = JobStatus.Running;
            running.Progress = 0.5;
            paused.Status = JobStatus.Paused;
            paused.Progress = 0.2;
            completed.Status = JobStatus.Completed;
            failed.Status = JobStatus.Failed;
            q.RecalculateStats();

            AssertEq(q.ActiveCount, 2, "ActiveCount");
            AssertEq(q.RunningCount, 2, "RunningCount");
            AssertEq(q.PausedCount, 1, "PausedCount");
            AssertEq(q.PendingCount, 0, "PendingCount");
            AssertEq(q.CompletedCount, 1, "CompletedCount");
            AssertEq(q.FailedCount, 1, "FailedCount");
            AssertEq(q.FinishedCount, 2, "FinishedCount");
            var overall = (0.5 + 0.2 + 1.0 + 1.0) / 4;
            Assert(Math.Abs(q.OverallProgress - overall) < 1e-9, $"OverallProgress expected={overall} actual={q.OverallProgress}");
            Assert(q.SummaryText.StartsWith("alpha", StringComparison.Ordinal), "SummaryText should describe the running item: " + q.SummaryText);

            running.Status = JobStatus.Completed;
            paused.Status = JobStatus.Cancelled;
            q.RecalculateStats();
            AssertEq(q.ActiveCount, 0, "ActiveCount after finish");
            AssertEq(q.CancelledCount, 1, "CancelledCount");
            AssertEq(q.FinishedCount, 4, "FinishedCount after finish");
            Assert(Math.Abs(q.OverallProgress - 1.0) < 1e-9, "Cancelled items must be excluded from OverallProgress: " + q.OverallProgress);
            AssertEq(q.SummaryText.Contains("1") && q.SummaryText.Contains("2"), true, "SummaryText counts: " + q.SummaryText);
        });

        Test("AdaptiveRowLayout: wide rows keep the classic single-line grid", () =>
        {
            // 78 label + 264 combo | gap 20 | 72 label + 140 value | star text
            var cells = new[]
            {
                new AdaptiveCellSpec(AdaptiveCellKind.Pixel, 78, 0, 78),
                new AdaptiveCellSpec(AdaptiveCellKind.Pixel, 264, 0, 264),
                new AdaptiveCellSpec(AdaptiveCellKind.Pixel, 20, 0, 20, IsGap: true),
                new AdaptiveCellSpec(AdaptiveCellKind.Pixel, 72, 0, 72),
                new AdaptiveCellSpec(AdaptiveCellKind.Pixel, 140, 0, 140),
                new AdaptiveCellSpec(AdaptiveCellKind.Star, 1, 0, 0),
            };
            var tokens = new[]
            {
                new AdaptiveToken { Cells = new[] { 0, 1 } },
                new AdaptiveToken { IsGap = true, Cells = new[] { 2 } },
                new AdaptiveToken { Cells = new[] { 3, 4 } },
                new AdaptiveToken { Cells = new[] { 5 } },
            };

            var lines = AdaptiveRowLayout.Pack(cells, tokens, 8, 632);
            AssertEq(lines.Count, 1, "wide line count");
            AssertEq(string.Join(",", lines[0].Cells), "0,1,2,3,4,5", "wide cell order");
            AssertEq(lines[0].Widths[0], 78.0, "label width");
            AssertEq(lines[0].Widths[4], 140.0, "value width");
            var expectedStar = 632 - (78 + 264 + 20 + 72 + 140) - 8 * 5;
            Assert(Math.Abs(lines[0].Widths[5] - expectedStar) < 0.01, $"star width expected={expectedStar} actual={lines[0].Widths[5]}");
        });

        Test("AdaptiveRowLayout: narrow rows reflow whole units and drop edge gaps", () =>
        {
            var cells = new[]
            {
                new AdaptiveCellSpec(AdaptiveCellKind.Pixel, 78, 0, 78),
                new AdaptiveCellSpec(AdaptiveCellKind.Pixel, 264, 0, 264),
                new AdaptiveCellSpec(AdaptiveCellKind.Pixel, 20, 0, 20, IsGap: true),
                new AdaptiveCellSpec(AdaptiveCellKind.Pixel, 72, 0, 72),
                new AdaptiveCellSpec(AdaptiveCellKind.Pixel, 140, 0, 140),
                new AdaptiveCellSpec(AdaptiveCellKind.Star, 1, 0, 0),
            };
            var tokens = new[]
            {
                new AdaptiveToken { Cells = new[] { 0, 1 } },
                new AdaptiveToken { IsGap = true, Cells = new[] { 2 } },
                new AdaptiveToken { Cells = new[] { 3, 4 } },
                new AdaptiveToken { Cells = new[] { 5 } },
            };

            var lines = AdaptiveRowLayout.Pack(cells, tokens, 8, 560);
            AssertEq(lines.Count, 2, "narrow line count");
            AssertEq(string.Join(",", lines[0].Cells), "0,1", "line 1 should drop the trailing gap");
            AssertEq(string.Join(",", lines[1].Cells), "3,4,5", "line 2 should start with the whole second unit");
            AssertEq(lines[0].Widths[1], 264.0, "combo keeps its pixel width");
            var expectedStar = 560 - 72 - 140 - 8 * 2;
            Assert(Math.Abs(lines[1].Widths[2] - expectedStar) < 0.01, $"line 2 star expected={expectedStar} actual={lines[1].Widths[2]}");
        });

        Test("AdaptiveRowLayout: a label never separates from its control even when the unit exceeds the width", () =>
        {
            var cells = new[]
            {
                new AdaptiveCellSpec(AdaptiveCellKind.Pixel, 78, 0, 78),
                new AdaptiveCellSpec(AdaptiveCellKind.Star, 1, 264, 120),
            };
            var tokens = new[] { new AdaptiveToken { Cells = new[] { 0, 1 } } };
            var lines = AdaptiveRowLayout.Pack(cells, tokens, 8, 150);
            AssertEq(lines.Count, 1, "one unit stays on one line");
            AssertEq(string.Join(",", lines[0].Cells), "0,1", "unit cells");
            Assert(Math.Abs(lines[0].Widths[1] - Math.Max(0, 150 - 78 - 8)) < 0.01, "star control takes the remaining width");
        });

        Test("AdaptiveRowLayout: Auto cells use natural width, ellipsis star cells shrink and filler stars get the rest", () =>
        {
            // summary(star, shrinkable) + spacer(star) + button(auto 96) + button(auto 132)
            var cells = new[]
            {
                new AdaptiveCellSpec(AdaptiveCellKind.Star, 1, 300, 0),
                new AdaptiveCellSpec(AdaptiveCellKind.Star, 1, 0, 0, IsGap: true),
                new AdaptiveCellSpec(AdaptiveCellKind.Auto, 0, 96, 96),
                new AdaptiveCellSpec(AdaptiveCellKind.Auto, 0, 132, 132),
            };
            var tokens = new[]
            {
                new AdaptiveToken { Cells = new[] { 0 } },
                new AdaptiveToken { IsGap = true, Cells = new[] { 1 } },
                new AdaptiveToken { Cells = new[] { 2 } },
                new AdaptiveToken { Cells = new[] { 3 } },
            };
            var lines = AdaptiveRowLayout.Pack(cells, tokens, 10, 500);
            AssertEq(lines.Count, 1, "action row stays on one line");
            AssertEq(lines[0].Widths[2], 96.0, "auto width");
            AssertEq(lines[0].Widths[3], 132.0, "auto width 2");
            var starTotal = 500 - 96 - 132 - 10 * 3;
            Assert(Math.Abs(lines[0].Widths[0] - starTotal / 2) < 0.01, $"summary gets half of leftover: {lines[0].Widths[0]} vs {starTotal / 2}");
            Assert(Math.Abs(lines[0].Widths[1] - starTotal / 2) < 0.01, "spacer gets the other half");
        });

        Test("AdaptiveRowLayout: leading gaps are ignored and wrapped lines stay inside the width", () =>
        {
            var cells = new[]
            {
                new AdaptiveCellSpec(AdaptiveCellKind.Pixel, 16, 0, 16, IsGap: true),
                new AdaptiveCellSpec(AdaptiveCellKind.Pixel, 100, 0, 100),
                new AdaptiveCellSpec(AdaptiveCellKind.Pixel, 100, 0, 100),
                new AdaptiveCellSpec(AdaptiveCellKind.Pixel, 100, 0, 100),
                new AdaptiveCellSpec(AdaptiveCellKind.Pixel, 100, 0, 100, IsGap: true),
            };
            var tokens = new[]
            {
                new AdaptiveToken { IsGap = true, Cells = new[] { 0 } },
                new AdaptiveToken { Cells = new[] { 1 } },
                new AdaptiveToken { Cells = new[] { 2 } },
                new AdaptiveToken { Cells = new[] { 3 } },
                new AdaptiveToken { IsGap = true, Cells = new[] { 4 } },
            };
            var lines = AdaptiveRowLayout.Pack(cells, tokens, 10, 250);
            AssertEq(lines.Count, 2, "three 100px cells + 10px spacing fit two per line at 250");
            AssertEq(string.Join(",", lines[0].Cells), "1,2", "leading gap must not move to the start of line 1");
            AssertEq(string.Join(",", lines[1].Cells), "3", "third cell wraps and the trailing spacer gap is dropped");
        });

        Test("Security: attachment filename sanitization prevents path traversal", () =>
        {
            AssertEq(Cmd.SanitizeAttachmentFileName(@"..\..\Windows\System32\evil.dll", "fallback.bin"), "evil.dll");
            AssertEq(Cmd.SanitizeAttachmentFileName("/etc/passwd", "fallback.bin"), "passwd");
            AssertEq(Cmd.SanitizeAttachmentFileName(@"C:\evil\payload.exe", "fallback.bin"), "payload.exe");
            AssertEq(Cmd.SanitizeAttachmentFileName("normal:stream.txt", "fallback.bin"), "fallback.bin");
            AssertEq(Cmd.SanitizeAttachmentFileName("CON.txt", "fallback.bin"), "fallback.bin");
            AssertEq(Cmd.SanitizeAttachmentFileName("CON.foo.ttf", "fallback.bin"), "fallback.bin");
            AssertEq(Cmd.SanitizeAttachmentFileName("COM\u00B9.ttf", "fallback.bin"), "fallback.bin");
            AssertEq(Cmd.SanitizeAttachmentFileName("Font..Bold.ttf", "fallback.bin"), "Font..Bold.ttf");
            AssertEq(Cmd.SanitizeAttachmentFileName("..", "fallback.bin"), "fallback.bin");
            AssertEq(Cmd.SanitizeAttachmentFileName("font.ttf ", "fallback.bin"), "font.ttf");

            var baseDir = Path.Combine(Path.GetTempPath(), "maruko-attach-test-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(baseDir);
            try
            {
                var safe = Cmd.ResolveSafeAttachmentPath(baseDir, @"..\..\..\outside.txt", "safe_track1.bin");
                Assert(Cmd.IsPathInside(baseDir, safe), $"Expected path inside {baseDir}, got {safe}");
                AssertEq(Path.GetFileName(safe), "outside.txt");
            }
            finally { try { Directory.Delete(baseDir, true); } catch { } }
        });

        Test("Batch: UniquePath/OutputIn with reserved set prevents same-name overwrites", () =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "maruko-batch-uniq-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            try
            {
                var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var p1 = Cmd.OutputIn(@"C:\folderA\video.mp4", "_out", ".mp4", dir, reserved);
                var p2 = Cmd.OutputIn(@"C:\folderB\video.mp4", "_out", ".mp4", dir, reserved);
                var p3 = Cmd.OutputIn(@"C:\folderC\video.mp4", "_out", ".mp4", dir, reserved);
                Assert(p1 != p2 && p2 != p3 && p1 != p3, $"Batch paths collided: {p1} | {p2} | {p3}");
                AssertEq(Path.GetFileName(p1), "video_out.mp4");
                AssertEq(Path.GetFileName(p2), "video_out_1.mp4");
                AssertEq(Path.GetFileName(p3), "video_out_2.mp4");
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        });

        Test("ToolDownloader: HTTPS enforcement, SHA-256 parsing, and tar link/size guards", () =>
        {
            Assert(ToolDownloader.IsHttpsUrl("https://mirror.example.com/ffmpeg.zip"));
            Assert(!ToolDownloader.IsHttpsUrl("http://mirror.example.com/ffmpeg.zip"));
            Assert(!ToolDownloader.IsHttpUrl("http://mirror.example.com/ffmpeg.zip"));
            bool threw = false;
            try { ToolDownloader.ResolveFfmpegUrl("custom", "http://mirror.example.com/ffmpeg.zip"); }
            catch (InvalidOperationException) { threw = true; }
            Assert(threw, "Plain HTTP custom mirror URLs must be rejected");

            var hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
            AssertEq(ToolDownloader.ParseSha256ForFile(hash, "ffmpeg-release-essentials.zip"), hash);
            var manifest = $"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  other.zip\n{hash} *ffmpeg-master-latest-win64-gpl.zip\n";
            AssertEq(ToolDownloader.ParseSha256ForFile(manifest, "ffmpeg-master-latest-win64-gpl.zip"), hash);

            ToolDownloader.ValidateTarVerboseListing("-rw-r--r-- 0 0 0 1024 Jan 1 00:00 mkvtoolnix/mkvmerge.exe\n");
            // Locale timestamp variants (2-token ISO, Chinese month, 4-token German date) must NOT false-positive on the ':' in HH:mm.
            ToolDownloader.ValidateTarVerboseListing("-rw-rw-rw- 0 0 0 2048 2026-12-26 01:28 mkvtoolnix/mkvmerge.exe\n");
            ToolDownloader.ValidateTarVerboseListing("-rw-rw-rw- 0 0 0 2048 12月 26 01:28 mkvtoolnix/mkvmerge.exe\n");
            ToolDownloader.ValidateTarVerboseListing("-rw-rw-rw- 0 0 0 2048 26. Dez. 2026 01:28 mkvtoolnix/mkvmerge.exe\n");
            ToolDownloader.ValidateTarPathListing("mkvtoolnix/\nmkvtoolnix/mkvmerge.exe\n");
            foreach (var bad in new[]
            {
                "lrwxrwxrwx 0 0 0 0 Jan 1 00:00 link -> /etc/passwd",
                "hrw-r--r-- 0 0 0 0 Jan 1 00:00 hard link to other",
                "-rw-r--r-- 0 0 0 1024 Jan 1 00:00 ../escape.exe",
                "-rw-r--r-- 0 0 0 9999999999 Jan 1 00:00 huge.bin",
            })
            {
                bool rejected = false;
                try { ToolDownloader.ValidateTarVerboseListing(bad); }
                catch (InvalidOperationException) { rejected = true; }
                Assert(rejected, $"Tar guard must reject: {bad}");
            }
        });

        Test("Cmd: SubtitlesFilter escaping, burn-in seek placement, and container from extension", () =>
        {
            var filter = Cmd.SubtitlesFilter(@"C:\subs\it's [1],2.ass");
            Assert(filter.Contains("C\\:/subs/it\\'\\''s [1],2.ass"), $"Unexpected filter escaping: {filter}");

            var burnSeek = Cmd.VideoStages(new Cmd.VideoJob
            {
                Input = "in.mp4",
                Output = "out.mp4",
                StartSeconds = 12.5,
                EndSeconds = 20,
                SubtitleMode = "burn",
                SubtitleFile = @"C:\subs\test.ass",
            })[0];
            int idxI = burnSeek.IndexOf("-i");
            int idxCopyTs = burnSeek.IndexOf("-copyts");
            int idxFirstSs = burnSeek.IndexOf("-ss");
            int idxLastSs = burnSeek.LastIndexOf("-ss");
            Assert(idxI >= 0 && idxFirstSs >= 0 && idxFirstSs < idxI && idxCopyTs > idxFirstSs && idxCopyTs < idxI && idxLastSs > idxI,
                $"Burn-in subtitles must use fast -ss -copyts before -i AND accurate -ss after -i: {string.Join(" ", burnSeek)}");

            var mkvOverride = Cmd.VideoStages(new Cmd.VideoJob
            {
                Input = "in.mp4",
                Output = "out.mkv",
                Container = "mp4",
                Encoder = "x265",
            })[0];
            Assert(!mkvOverride.Contains("-movflags"), ".mkv output must not get -movflags +faststart even when Container='mp4'");
            Assert(!mkvOverride.Contains("hvc1"), ".mkv output must not get -tag:v hvc1");

            // Arbitrary dotted stem without known container ext falls back to j.Container; .m4v maps to mp4 family.
            var m4vOut = Cmd.VideoStages(new Cmd.VideoJob { Input = "in.mkv", Output = "out.m4v", Container = "mkv", Encoder = "x265" })[0];
            Assert(m4vOut.Contains("-movflags") && m4vOut.Contains("hvc1"), ".m4v must normalize to mp4 muxer flags");
            var dottedOut = Cmd.VideoStages(new Cmd.VideoJob { Input = "in.mkv", Output = "movie.cut1", Container = "mkv", Encoder = "x265" })[0];
            Assert(!dottedOut.Contains("-movflags"), "Unknown extension must fall back to j.Container ('mkv')");
        });

        Test("Format vs extension matching, full compatibility matrix, and AppState track defaults", () =>
        {
            Assert(Cmd.IsExtensionMatchingFormat("mp4", @"D:\a\out.mp4"));
            Assert(Cmd.IsExtensionMatchingFormat("MP4", @"D:\a\out.m4v"));
            Assert(!Cmd.IsExtensionMatchingFormat("mp4", @"D:\a\out.mkv"));
            AssertEq(Cmd.MatchFormatOptionForExtension(".mkv", Cmd.Containers), "mkv");
            AssertEq(Cmd.MatchFormatOptionForExtension("m4v", Cmd.Containers), "mp4");
            AssertEq(Cmd.MatchFormatOptionForExtension(".avi", Cmd.Containers), null);

            Assert(Cmd.IsExtensionMatchingFormat("AAC", @"D:\a\song.m4a", isAudioEncoder: true));
            Assert(Cmd.IsExtensionMatchingFormat("AAC", @"D:\a\song.aac", isAudioEncoder: true));
            Assert(!Cmd.IsExtensionMatchingFormat("AAC", @"D:\a\song.mp3", isAudioEncoder: true));
            Assert(Cmd.IsExtensionMatchingFormat("自定义", @"D:\a\song.anything", isAudioEncoder: true));
            AssertEq(Cmd.MatchFormatOptionForExtension(".mp3", Cmd.AudioEncoders, isAudioEncoder: true), "MP3");
            AssertEq(Cmd.MatchFormatOptionForExtension(".flac", Cmd.AudioEncoders, isAudioEncoder: true), "FLAC");

            var badVp9Mp4 = Cmd.ValidateCompatibility("vp9", "mp4", "压制音频 (Opus)", "none");
            Assert(!badVp9Mp4.Ok && badVp9Mp4.SuggestedContainer == "mkv", "VP9 in MP4 must be caught by ValidateCompatibility");
            var badHbMov = Cmd.ValidateCompatibility("x264", "mov", "压制音频 (AAC)", "none", engine: "handbrake");
            Assert(!badHbMov.Ok && badHbMov.SuggestedContainer == "mp4", "MOV under HandBrake must be caught");

            var st = new AppState();
            Assert(st.VideoAudioTrackIndex is null && st.VideoSubtitleTrackIndex is null, "Fresh AppState must default track selection to null");
            st.SendToVideo(@"C:\a\one.mkv");
            st.VideoAudioTrackIndex = 2;
            st.SendToVideo(@"C:\a\one.mkv");
            AssertEq(st.VideoAudioTrackIndex, 2, "Re-sending same video path must preserve explicit audio track");
            st.SendToVideo(@"C:\a\two.mkv");
            Assert(st.VideoAudioTrackIndex is null, "Switching to a different video path must reset audio track override");
        });

        Test("Runner.FormatCommandLine: Windows quoting handles spaces, quotes, &, %, and trailing backslash", () =>
        {
            var cmd = Runner.FormatCommandLine(@"C:\tools\ffmpeg.exe", new[] { "-i", @"C:\my dir\a&b%1""x\", "-y", "out.mp4" });
            Assert(cmd.Contains("\"C:\\my dir\\a&b%1\"\"x\\\\\""), $"Unexpected quoted arg: {cmd}");

            // PowerShell splits unquoted ',' into Object[] and strips unquoted ''' — space-free filters/params must be quoted.
            var psCmd = Runner.FormatCommandLine("ffmpeg", new[]
            {
                "-vf", "bwdif=mode=send_frame:parity=auto:deint=all,scale=1920:1080:flags=lanczos",
                "-x264-params", Encoders.ClassicAnimeX264Params,
                "-vf", Cmd.SubtitlesFilter(@"C:\subs\ep01.ass"),
                "@tag", "#note",
            });
            Assert(psCmd.Contains("\"bwdif=mode=send_frame:parity=auto:deint=all,scale=1920:1080:flags=lanczos\""),
                $"Comma filtergraph must be quoted for PowerShell: {psCmd}");
            Assert(psCmd.Contains($"\"{Encoders.ClassicAnimeX264Params}\""),
                $"Comma codec params must be quoted for PowerShell: {psCmd}");
            Assert(psCmd.Contains("\"subtitles=filename='C\\:/subs/ep01.ass'\""),
                $"Single-quoted subtitle filter must be wrapped in double quotes: {psCmd}");
            Assert(psCmd.Contains("\"@tag\"") && psCmd.Contains("\"#note\""),
                $"PowerShell @ and # tokens must be quoted: {psCmd}");
        });

        Test("Ff.BuildExtractFrameArgs: subtitle preview pairs fast -ss -copyts before -i with accurate -ss after -i", () =>
        {
            var subFilter = Cmd.SubtitlesFilter(@"C:\subs\line.ass");
            var argsNoWm = Ff.BuildExtractFrameArgs("movie.mkv", "frame.png", 3.5, 640, subFilter);
            int firstI = argsNoWm.IndexOf("-i");
            int copyTs = argsNoWm.IndexOf("-copyts");
            int firstSs = argsNoWm.IndexOf("-ss");
            int lastSs = argsNoWm.LastIndexOf("-ss");
            int framesIdx = argsNoWm.IndexOf("-frames:v");
            Assert(firstSs >= 0 && firstSs < firstI && copyTs > firstSs && copyTs < firstI,
                $"Expected -ss <t> -copyts before -i: {string.Join(" ", argsNoWm)}");
            Assert(lastSs > firstI && lastSs < framesIdx && argsNoWm[lastSs + 1] == "3.5",
                $"Expected output -ss 3.5 after -i and before -frames:v: {string.Join(" ", argsNoWm)}");

            var argsWm = Ff.BuildExtractFrameArgs("movie.mkv", "frame.png", 4.25, 640, subFilter, watermarkPath: "logo.png");
            int lastInputIdx = argsWm.LastIndexOf("-i");
            int wmLastSs = argsWm.LastIndexOf("-ss");
            Assert(wmLastSs > lastInputIdx && argsWm[wmLastSs + 1] == "4.25",
                $"Output -ss must appear after watermark -i as well: {string.Join(" ", argsWm)}");

            var plainArgs = Ff.BuildExtractFrameArgs("movie.mkv", "frame.png", 3.5, 640, "eq=brightness=0.1");
            Assert(!plainArgs.Contains("-copyts") && plainArgs.IndexOf("-ss") == plainArgs.LastIndexOf("-ss"),
                $"Non-subtitle preview should only emit a single input -ss: {string.Join(" ", plainArgs)}");
        });

        Test("Container mismatch options, WebM re-encode fallbacks, and active output reservation", () =>
        {
            // Encoder-aware container options prevent offering incompatible format buttons in mismatch dialog.
            AssertEq(Cmd.MatchFormatOptionForExtension(".mp4", Encoders.SupportedContainersFor("vp9", "ffmpeg")), null);
            AssertEq(Cmd.MatchFormatOptionForExtension(".webm", Encoders.SupportedContainersFor("x264", "ffmpeg")), null);
            AssertEq(Cmd.MatchFormatOptionForExtension(".mov", Encoders.SupportedContainersFor("x264", "handbrake")), null);
            AssertEq(Cmd.MatchFormatOptionForExtension(".mkv", Encoders.SupportedContainersFor("vp9", "ffmpeg")), "mkv");
            AssertEq(Cmd.MatchFormatOptionForExtension(".webm", Encoders.SupportedContainersFor("svt_av1", "ffmpeg")), "webm");

            // WebM re-encode in Clip / Rotate / OnePic / FilterBuilder automatically selects VP9 + Opus and omits +faststart.
            var webmClip = Cmd.Clip("in.webm", "out.webm", "00:00:01", "00:00:05", reencode: true);
            Assert(webmClip.Contains("libvpx-vp9") && webmClip.Contains("libopus") && !webmClip.Contains("-movflags"),
                $"WebM re-encoded clip must use libvpx-vp9 + libopus without +faststart: {string.Join(" ", webmClip)}");

            var webmFlip = Cmd.Rotate("in.mp4", "out.webm", "水平翻转", losslessMetadata: true);
            Assert(webmFlip.Contains("libvpx-vp9") && webmFlip.Contains("libopus") && !webmFlip.Contains("-movflags"),
                $"MP4->WebM flip must transcode to libvpx-vp9 + libopus: {string.Join(" ", webmFlip)}");

            var webmRot = Cmd.Rotate("in.webm", "out.webm", "顺时针90度", losslessMetadata: false);
            Assert(webmRot.Contains("libvpx-vp9") && webmRot.Contains("copy") && !webmRot.Contains("-movflags"),
                $"WebM->WebM re-encoded rotate must use libvpx-vp9 and copy WebM audio: {string.Join(" ", webmRot)}");

            var webmPic = Cmd.OnePic("cover.png", "song.mp3", "out.webm", 1, 24, 160, copyAudio: true, maxSeconds: 10);
            Assert(webmPic.Contains("libvpx-vp9") && webmPic.Contains("libopus") && !webmPic.Contains("-movflags"),
                $"WebM OnePic with MP3 must use libvpx-vp9 + libopus: {string.Join(" ", webmPic)}");

            var mkvPic = Cmd.OnePic("cover.png", "song.flac", "out.mkv", 1, 23, 160, copyAudio: true);
            Assert(!mkvPic.Contains("-movflags"), "MKV OnePic must not emit -movflags +faststart");

            var webmFilter = FilterBuilder.BuildFfmpegEncodeArgs(new FilterSpec { VideoPath = "in.mp4", EnableDeband = true }, "out.webm", null);
            Assert(webmFilter.Contains("libvpx-vp9") && webmFilter.Contains("libopus") && !webmFilter.Contains("-preset") && !webmFilter.Contains("-movflags"),
                $"FilterBuilder WebM output must use VP9 rate-control args and libopus: {string.Join(" ", webmFilter)}");

            // Explicit output file colliding with an ACTIVE reserved queue output auto-disambiguates,
            // while non-active completed files on disk still allow explicit overwrite and SameAsInput still fails.
            var tempDir = Path.Combine(Path.GetTempPath(), "maruko-active-res-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tempDir);
            try
            {
                var src = Path.Combine(tempDir, "clip.mp4");
                var activeOut = Path.Combine(tempDir, "clip_out.mp4");
                var finishedOnDisk = Path.Combine(tempDir, "finished.mp4");
                File.WriteAllText(src, "src");
                File.WriteAllText(finishedOnDisk, "done");

                var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(activeOut) };
                var disambiguated = Cmd.ResolveOutputFile(activeOut, src, "_out", ".mp4", new[] { src }, reserved);
                Assert(disambiguated.Ok && disambiguated.Path == Path.Combine(tempDir, "clip_out_1.mp4"),
                    $"Expected active collision to disambiguate to clip_out_1.mp4, got {disambiguated.Path}");
                Assert(reserved.Contains(Path.Combine(tempDir, "clip_out_1.mp4")), "Disambiguated path must be added to reserved");

                var overwriteDone = Cmd.ResolveOutputFile(finishedOnDisk, src, "_out", ".mp4", new[] { src }, reserved);
                Assert(overwriteDone.Ok && overwriteDone.Path == Path.GetFullPath(finishedOnDisk),
                    $"Completed non-active file on disk must allow explicit overwrite, got {overwriteDone.Path}");

                var sameAsIn = Cmd.ResolveOutputFile(src, src, "_out", ".mp4", new[] { src }, reserved);
                AssertEq(sameAsIn.Error, OutputPathError.SameAsInput, "Explicit SameAsInput must still be rejected");

                // EnqueueRange reserves all queued outputs atomically.
                var q = new TaskQueue();
                var gate = new System.Threading.Tasks.TaskCompletionSource();
                var batchOut1 = Path.Combine(tempDir, "track1.aac");
                var batchOut2 = Path.Combine(tempDir, "track2.ass");
                var items = q.EnqueueRange(new[]
                {
                    new QueueJobSpec("t1", _ => gate.Task, OutputPath: batchOut1),
                    new QueueJobSpec("t2", _ => gate.Task, OutputPath: batchOut2),
                }, openWindow: false);
                AssertEq(items.Count, 2);
                var qReserved = q.GetReservedOutputPaths();
                Assert(qReserved.Contains(Path.GetFullPath(batchOut1)) && qReserved.Contains(Path.GetFullPath(batchOut2)),
                    "EnqueueRange must reserve all pending/running outputs");
                gate.SetResult();
                System.Threading.Tasks.Task.WhenAll(items.Select(i => i.Completion.Task)).GetAwaiter().GetResult();
            }
            finally { try { Directory.Delete(tempDir, true); } catch { } }
        });

        Test("TaskQueue: ClearCompletedKeepFailed retains failed jobs and ring buffer bounds logs", () =>
        {
            var q = new TaskQueue();
            var okItem = q.Enqueue("ok", _ => System.Threading.Tasks.Task.CompletedTask, openWindow: false);
            var failItem = q.Enqueue("fail", _ => throw new Exception("boom"), openWindow: false);
            System.Threading.Tasks.Task.WhenAll(okItem.Completion.Task, failItem.Completion.Task).GetAwaiter().GetResult();

            for (int i = 0; i < 350; i++) failItem.AppendLogLine($"line-{i}");
            var snap = failItem.SnapshotLogs();
            AssertEq(snap.Count, 300, "QueueItem ring buffer must cap at 300");
            AssertEq(snap[0], "line-50", "Oldest retained line mismatch");
            AssertEq(snap[^1], "line-349", "Newest retained line mismatch");

            q.ClearCompletedKeepFailed();
            Assert(!q.Items.Contains(okItem), "Completed item should be cleared");
            Assert(q.Items.Contains(failItem), "Failed item must be preserved");

            L.SetLanguage(L.English);
            failItem.LastProgress = new JobProgress(0.5, Fps: 60, FramesDone: 120, FramesTotal: 240, Eta: TimeSpan.FromSeconds(5));
            failItem.StatsText = "120/240 帧 · 60.0 fps · 剩余 00:05";
            q.RefreshLanguage();
            Assert(failItem.StatusText.StartsWith("Failed:"), $"Expected English status after RefreshLanguage, got {failItem.StatusText}");
            Assert(failItem.StatsText.Contains("120/240 f") && failItem.StatsText.Contains("ETA 00:05"),
                $"Expected English stats after RefreshLanguage, got {failItem.StatsText}");
            L.SetLanguage(L.Chinese);

            // Active pending/running items reserve their OutputPath across subsequent submissions.
            var gateTcs = new System.Threading.Tasks.TaskCompletionSource();
            var inFlight = q.Enqueue("inflight", _ => gateTcs.Task, outputPath: @"D:\out\clip_out.mp4", openWindow: false);
            var activeReserved = q.GetReservedOutputPaths();
            Assert(activeReserved.Contains(Path.GetFullPath(@"D:\out\clip_out.mp4")), "Active queue item output must be reserved");
            gateTcs.SetResult();
            inFlight.Completion.Task.GetAwaiter().GetResult();
        });

        Test("Audit regressions: AppSettings shutdown disable, AMF/CRF ranges, libx265 2-pass, and seek sync", () =>
        {
            // Turning off auto-shutdown must NOT be reverted back to "shutdown" on Save().
            var s = new AppSettings { PostJobAction = "shutdown", ShutdownWhenDone = true };
            s.PostJobAction = "none";
            // Simulate Save() sequence (sync ShutdownWhenDone before Normalize).
            s.ShutdownWhenDone = s.PostJobAction == "shutdown";
            s.Normalize();
            AssertEq(s.PostJobAction, "none", "PostJobAction must stay 'none' when disabling shutdown");
            Assert(!s.ShutdownWhenDone, "ShutdownWhenDone must clear when disabling shutdown");

            // AMF hevc_amf & av1_amf must NEVER emit -qp_b; av1_amf clamps quality >= 1.
            var hevcAmf = Cmd.BuildRateControlArgs(Encoders.FindById("amf_h265"), "medium", "quality", 24, 2500);
            Assert(!hevcAmf.Contains("-qp_b") && hevcAmf.Contains("-qp_i") && hevcAmf.Contains("-qp_p"),
                "hevc_amf must omit -qp_b: " + string.Join(" ", hevcAmf));
            var av1Amf = Cmd.BuildRateControlArgs(Encoders.FindById("amf_av1"), "medium", "quality", 0, 2500);
            Assert(!av1Amf.Contains("-qp_b") && av1Amf[av1Amf.IndexOf("-qp_i") + 1] == "1",
                "av1_amf must omit -qp_b and clamp min QP to 1: " + string.Join(" ", av1Amf));
            var h264Amf = Cmd.BuildRateControlArgs(Encoders.FindById("amf_h264"), "medium", "quality", 22, 2500);
            Assert(h264Amf.Contains("-qp_b"), "h264_amf keeps -qp_b");

            // CRF clamping: x264 caps at 51, SVT-AV1/VP9 allow up to 63.
            var x264Max = Cmd.BuildRateControlArgs(Encoders.FindById("x264"), "medium", "quality", 60, 2500);
            AssertEq(x264Max[x264Max.IndexOf("-crf") + 1], "51", "libx264 CRF max must be 51");
            var svtMax = Cmd.BuildRateControlArgs(Encoders.FindById("svt_av1"), "medium", "quality", 60, 2500);
            AssertEq(svtMax[svtMax.IndexOf("-crf") + 1], "60", "libsvtav1 CRF up to 63 must be preserved");

            // libx265 2-pass passes stats via -x265-params (not ignored -passlogfile).
            var x265Stages = Cmd.VideoStages(new Cmd.VideoJob
            {
                Input = "in.mp4",
                Output = "out.mp4",
                Encoder = "x265",
                RateMode = "twopass",
                Bitrate = 2000,
                PassLogFile = @"C:\temp\p.log",
            });
            AssertEq(x265Stages.Count, 2);
            Assert(x265Stages[0].Contains("-x265-params") && !x265Stages[0].Contains("-passlogfile"),
                "libx265 pass 1 must use -x265-params stats: " + string.Join(" ", x265Stages[0]));
            var p1Param = x265Stages[0][x265Stages[0].IndexOf("-x265-params") + 1];
            Assert(p1Param.Contains("pass=1:stats=C\\:/temp/p.log"), "Unexpected libx265 pass 1 params: " + p1Param);

            // VideoStages maps 0:V:0 (skipping cover art) and seeks external soft subtitle input too.
            var softSeek = Cmd.VideoStages(new Cmd.VideoJob
            {
                Input = "in.mp4",
                Output = "out.mkv",
                StartSeconds = 30,
                EndSeconds = 45,
                SubtitleMode = "soft",
                SubtitleFile = "sub.srt",
            })[0];
            Assert(softSeek.Contains("0:V:0"), "VideoStages must map 0:V:0");
            int firstSs = softSeek.IndexOf("-ss");
            int secondSs = softSeek.LastIndexOf("-ss");
            int subInputIdx = softSeek.IndexOf("sub.srt");
            Assert(firstSs >= 0 && secondSs > firstSs && secondSs < subInputIdx,
                "External soft subtitle must also receive -ss before its -i: " + string.Join(" ", softSeek));
        });

        Test("Audit regressions: HbCore CLI args, external progress parsing, ExtractStream, AudioEncode/Convert", () =>
        {
            var tmpSrt = AppPaths.NewTempFile("sub-test", ".srt");
            var tmpAss = AppPaths.NewTempFile("sub-test", ".ass");
            File.WriteAllText(tmpSrt, "1\n00:00:00,000 --> 00:00:01,000\n你好\n");
            File.WriteAllText(tmpAss, "[Script Info]\n");
            try
            {
                var hbSvt = HbCore.BuildCliArgs(new HbSpec
                {
                    Input = "in.mkv",
                    Output = "out.mkv",
                    Encoder = "svt_av1",
                    Speed = "medium",
                    Container = "MKV",
                    FpsText = "23.976",
                    AudioMode = 2,
                    SubtitleMode = "burn",
                    SubtitleFile = tmpSrt,
                    StartSeconds = 10,
                    EndSeconds = 25,
                });
                AssertEq(hbSvt[hbSvt.IndexOf("-f") + 1], "av_mkv", "Case-insensitive container");
                AssertEq(hbSvt[hbSvt.IndexOf("--encoder-preset") + 1], "6", "SVT-AV1 numeric preset");
                AssertEq(hbSvt[hbSvt.IndexOf("-r") + 1], "23.976", "Decimal FPS for HandBrakeCLI");
                Assert(hbSvt.Contains("-a") && hbSvt[hbSvt.IndexOf("-a") + 1] == "none", "No-audio uses -a none");
                Assert(hbSvt.Contains("--srt-codeset") && hbSvt.Contains("UTF-8") && hbSvt.Contains("--srt-burn=1"),
                    "SRT burn must include UTF-8 codeset and single-token --srt-burn=1");
                Assert(!hbSvt.Contains("--optimize"), "MKV must omit --optimize");
                Assert(hbSvt.Contains("--start-at") && hbSvt.Contains("seconds:10") && hbSvt.Contains("seconds:15"),
                    "Time range must emit --start-at/--stop-at duration");

                var hbAss = HbCore.BuildCliArgs(new HbSpec
                {
                    Input = "in.mkv",
                    Output = "out.mp4",
                    Encoder = "VP9",
                    AudioMode = 1,
                    AudioTrackIndex = -1,
                    SubtitleMode = "burn",
                    SubtitleFile = tmpAss,
                });
                Assert(!hbAss.Contains("--encoder-preset"), "VP9 omits x264 --encoder-preset");
                Assert(hbAss.Contains("--all-audio"), "AudioTrackIndex -1 emits --all-audio");
                Assert(hbAss.Contains("--ssa-file") && hbAss.Contains("--ssa-burn=1"), "ASS subtitle uses --ssa-file/--ssa-burn=1");
            }
            finally
            {
                try { File.Delete(tmpSrt); } catch { }
                try { File.Delete(tmpAss); } catch { }
            }

            // HandBrakeCLI & mkvmerge progress parsing.
            Assert(JobContext.TryParseExternalProgress("Encoding: task 1 of 1, 45.23 % (120.45 fps, avg 115.20 fps, ETA 00h01m23s)", out var hbProg));
            Assert(Math.Abs(hbProg.Fraction - 0.4523) < 0.001 && Math.Abs(hbProg.Fps - 120.45) < 0.01 && hbProg.Eta == new TimeSpan(0, 1, 23));
            Assert(JobContext.TryParseExternalProgress("Progress: 76%", out var mkvProg) && Math.Abs(mkvProg.Fraction - 0.76) < 0.001);

            // Attachment extraction must NOT decode full movie; big-endian PCM transcodes for WAV.
            var attArgs = Cmd.ExtractStream("movie.mkv", new StreamInfo { Index = 4, Type = "attachment" }, "font.ttf");
            Assert(attArgs.Contains("-t") && attArgs.Contains("0") && attArgs.Contains("-c") && attArgs.Contains("copy"),
                "Attachment dump must pass -t 0 -c copy: " + string.Join(" ", attArgs));
            var pcmBeArgs = Cmd.ExtractStream("bd.m2ts", new StreamInfo { Index = 1, Type = "audio", Codec = "pcm_s24be" }, "track.wav");
            Assert(pcmBeArgs.Contains("pcm_s24le"), "Big-endian 24-bit PCM into WAV must convert to pcm_s24le");

            // Loudnorm with sampleRate=0 pins 48kHz; Convert to WebM with aacAudio uses libopus + -sn.
            var lnArgs = Cmd.AudioEncode("a.wav", "b.wav", "WAV", 160, loudnorm: true, sampleRate: 0);
            Assert(lnArgs.Contains("-ar") && lnArgs[lnArgs.IndexOf("-ar") + 1] == "48000", "Loudnorm auto rate must pin 48000 Hz");
            var webmRemux = Cmd.Convert("a.mkv", "b.webm", "webm", aacAudio: true, 160, 0);
            Assert(webmRemux.Contains("libopus") && !webmRemux.Contains("aac") && webmRemux.Contains("-sn"),
                "WebM batch remux with audio transcode must emit libopus and -sn");
            Assert(!Cmd.AudioEncoderUsesBitrate("自定义"), "Custom audio encoder should not claim bitrate selector usage");
        });

        Test("Audit regressions: Ff bit-depth, Runner.ParseHms negative, AppPaths GUID, AppState handoff, FilterBuilder, AdaptiveRowLayout", () =>
        {
            AssertEq(new StreamInfo { PixelFormat = "nv12" }.EffectiveBitDepth, 8, "nv12 is 8-bit");
            AssertEq(new StreamInfo { PixelFormat = "yuv410p" }.EffectiveBitDepth, 8, "yuv410p is 8-bit");
            AssertEq(new StreamInfo { PixelFormat = "yuv420p10le" }.EffectiveBitDepth, 10, "yuv420p10le is 10-bit");
            AssertEq(new StreamInfo { PixelFormat = "p010le" }.EffectiveBitDepth, 10, "p010le is 10-bit");
            AssertEq(new StreamInfo { PixelFormat = "yuv420p12le" }.EffectiveBitDepth, 12, "yuv420p12le is 12-bit");

            AssertEq(Runner.ParseHms("-00:01:30.000000"), -1.0, "Negative HMS must be rejected");
            Assert(Math.Abs(Runner.ParseHms("00:01:30.500") - 90.5) < 0.001);

            // Long prefix NewTempFile must always retain unique random GUID suffix.
            var longPrefix = new string('a', 60);
            var t1 = AppPaths.NewTempFile(longPrefix, ".tmp");
            var t2 = AppPaths.NewTempFile(longPrefix, ".tmp");
            Assert(t1 != t2, "Long prefix NewTempFile must still be unique");

            // Cross-page handoffs must invalidate stale MediaInfo.
            var st = new AppState
            {
                ExtractInput = "a.mkv",
                ExtractMediaInfo = new MediaInfo { Path = "a.mkv" },
                ClipInput = "a.mp4",
                ClipMediaInfo = new MediaInfo { Path = "a.mp4", Duration = 100 },
                MediaInfoPath = "a.mp4",
                MediaInfoData = new MediaInfo { Path = "a.mp4" },
                VideoInput = "a.mp4",
                VideoMediaInfo = new MediaInfo { Path = "a.mp4" },
            };
            st.SendToExtract("b.mkv");
            Assert(st.ExtractMediaInfo == null, "SendToExtract must clear stale ExtractMediaInfo");
            st.SendToClip("b.mp4");
            Assert(st.ClipMediaInfo == null, "SendToClip must clear stale ClipMediaInfo");
            st.SendToMediaInfo("b.mp4");
            Assert(st.MediaInfoData == null, "SendToMediaInfo must clear stale MediaInfoData");
            st.SendFilterToVideo("eq=brightness=0.1", "b.mp4");
            Assert(st.VideoMediaInfo == null, "SendFilterToVideo must clear stale VideoMediaInfo when source changes");

            // MuxTrackItemState notifies DisplayName and includes Title.
            var tr = new MuxTrackItemState { FilePath = "sub.ass", Kind = "subtitle" };
            bool displayChanged = false;
            tr.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MuxTrackItemState.DisplayName)) displayChanged = true; };
            tr.Title = "CHS";
            Assert(displayChanged && tr.DisplayName.Contains("CHS"), "MuxTrackItemState must include Title in DisplayName and raise notification");

            // FilterBuilder trim syncs audio + AviSynth+ chooses LWLibavVideoSource for MKV & converts colon crop.
            var fTrim = new FilterSpec { VideoPath = "a.mkv", EnableTrim = true, TrimStartFrame = 24, TrimEndFrame = 72, EnableCrop = true, CropExpr = "1920:800:0:140" };
            var fArgs = FilterBuilder.BuildFfmpegEncodeArgs(fTrim, "out.mp4", null, sourceFps: 24);
            Assert(fArgs.Contains("-af") && fArgs.Any(x => x.Contains("atrim=start=1:end=3")) && fArgs.Contains("-shortest"),
                "FilterBuilder trim must sync audio with atrim and -shortest: " + string.Join(" ", fArgs));
            var avsMkv = FilterBuilder.BuildAviSynthPlusScript(fTrim);
            Assert(avsMkv.Contains("LWLibavVideoSource") && avsMkv.Contains("Crop(video, 0, 140, 1920, 800)") && avsMkv.Contains("Trim(video, 24, 71)"),
                "AviSynth+ MKV script mismatch:\n" + avsMkv);

            // AdaptiveRowLayout skips collapsed cells and clamps overflowing Auto cells.
            var cells = new[]
            {
                new AdaptiveCellSpec(AdaptiveCellKind.Auto, 0, 100, 100),
                new AdaptiveCellSpec(AdaptiveCellKind.Auto, 0, 80, 80, IsCollapsed: true),
                new AdaptiveCellSpec(AdaptiveCellKind.Star, 1, 0, 0),
            };
            var tokens = new[]
            {
                new AdaptiveToken { Cells = new[] { 0 } },
                new AdaptiveToken { Cells = new[] { 1 } },
                new AdaptiveToken { Cells = new[] { 2 } },
            };
            var packed = AdaptiveRowLayout.Pack(cells, tokens, 8, 300);
            AssertEq(packed.Count, 1);
            AssertEq(string.Join(",", packed[0].Cells), "0,2", "Collapsed cell must be excluded");
            Assert(Math.Abs(packed[0].Widths[1] - (300 - 100 - 8)) < 0.01, "Star cell must get space without collapsed cell's spacing");

            // Tar guard accepts ACL mode suffix and rejects unparseable lines.
            ToolDownloader.ValidateTarVerboseListing("-rw-r--r--+ 0 0 0 1024 Jan 1 00:00 mkvtoolnix/mkvmerge.exe\n");
            bool tarRejected = false;
            try { ToolDownloader.ValidateTarVerboseListing("unexpected unparsed tar output line 9999999999\n"); }
            catch (InvalidOperationException) { tarRejected = true; }
            Assert(tarRejected, "Unparseable tar -tvf lines must be rejected instead of bypassed");

            // Verify new bilingual translations exist.
            L.SetLanguage(L.English);
            AssertEq(L.T("立即休眠"), "Sleep now");
            AssertEq(L.T("1920×1080 (黑边适配)"), "1920×1080 (letterbox)");
            L.SetLanguage(L.Chinese);
        });

        Test("AppSettings.CloseBehavior & tray/close localization", () =>
        {
            var defaults = new AppSettings();
            AssertEq(defaults.CloseBehavior, AppSettings.CloseBehaviorAsk, "Default CloseBehavior must be ask");

            defaults.CloseBehavior = AppSettings.CloseBehaviorMinimizeToTray;
            defaults.Normalize();
            AssertEq(defaults.CloseBehavior, AppSettings.CloseBehaviorMinimizeToTray);

            defaults.CloseBehavior = AppSettings.CloseBehaviorExit;
            defaults.Normalize();
            AssertEq(defaults.CloseBehavior, AppSettings.CloseBehaviorExit);

            defaults.CloseBehavior = "invalid_value";
            defaults.Normalize();
            AssertEq(defaults.CloseBehavior, AppSettings.CloseBehaviorAsk, "Invalid CloseBehavior must normalize to ask");

            defaults.CloseBehavior = "";
            defaults.Normalize();
            AssertEq(defaults.CloseBehavior, AppSettings.CloseBehaviorAsk, "Empty CloseBehavior must normalize to ask");

            var json = System.Text.Json.JsonSerializer.Serialize(new AppSettings
            {
                CloseBehavior = AppSettings.CloseBehaviorMinimizeToTray,
            });
            var roundTrip = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json);
            Assert(roundTrip != null, "Deserialized AppSettings must not be null");
            AssertEq(roundTrip!.CloseBehavior, AppSettings.CloseBehaviorMinimizeToTray, "JSON round-trip failed");

            var legacy = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"Theme\":\"深色\"}");
            Assert(legacy != null, "Legacy settings JSON must deserialize");
            legacy!.Normalize();
            AssertEq(legacy.CloseBehavior, AppSettings.CloseBehaviorAsk, "Legacy JSON without CloseBehavior must default to ask");

            var expected = new (string Zh, string En)[]
            {
                ("常规与外观", "General & appearance"),
                ("关闭主窗口时", "When closing main window"),
                ("点击右上角关闭按钮时的默认操作", "Default action when clicking the close button"),
                ("每次询问", "Ask every time"),
                ("最小化到托盘", "Minimize to tray"),
                ("直接退出", "Exit directly"),
                ("关闭主窗口", "Close window"),
                ("点击关闭按钮时，你希望如何处理？", "What would you like to do when closing the window?"),
                ("不再提示", "Don't ask again"),
                ("可在「设置 → 常规与外观」中随时更改此选项。", "You can change this anytime in Settings → General & appearance."),
                ("显示主界面", "Show main window"),
                ("显示任务列表", "Show task queue"),
                ("退出软件", "Exit"),
                ("确认", "Confirm"),
            };

            L.SetLanguage(L.English);
            try
            {
                foreach (var (zh, en) in expected)
                    AssertEq(L.T(zh), en, $"Missing or mismatched translation for '{zh}'");
            }
            finally
            {
                L.SetLanguage(L.Chinese);
            }
        });

        Test("P1 audit fixes: Cmd, FilterBuilder, TaskQueue, ToolDownloader, AppSettings, and MediaInfo i18n", () =>
        {
            // 1) AppSettings rapid concurrent Save() + FlushPendingSaves() (isolated temp path, never touches real user settings.json)
            var settingsTempDir = Path.Combine(Path.GetTempPath(), "maruko-settings-test-" + Guid.NewGuid().ToString("N")[..8]);
            var settingsTempFile = Path.Combine(settingsTempDir, "settings.json");
            var prevOverride = AppSettings.FilePathOverride;
            try
            {
                AppSettings.FilePathOverride = settingsTempFile;
                var lastSettings = new AppSettings
                {
                    CloseBehavior = AppSettings.CloseBehaviorMinimizeToTray,
                    MaxConcurrentJobs = 3,
                };
                System.Threading.Tasks.Parallel.For(0, 8, i =>
                {
                    var s = new AppSettings
                    {
                        CloseBehavior = i % 2 == 0 ? AppSettings.CloseBehaviorExit : AppSettings.CloseBehaviorMinimizeToTray,
                        MaxConcurrentJobs = (i % 4) + 1,
                    };
                    s.Save();
                });
                lastSettings.Save();
                AppSettings.FlushPendingSaves();
                Assert(File.Exists(settingsTempFile), "Isolated AppSettings file must exist after FlushPendingSaves");
                AssertEq(AppSettings.FilePath, settingsTempFile, "AppSettings.FilePath must honor FilePathOverride");
                var loaded = AppSettings.Load();
                AssertEq(loaded.CloseBehavior, AppSettings.CloseBehaviorMinimizeToTray, "Loaded CloseBehavior must match final save");
                AssertEq(loaded.MaxConcurrentJobs, 3, "Loaded MaxConcurrentJobs must match final save");
            }
            finally
            {
                AppSettings.FlushPendingSaves();
                AppSettings.FilePathOverride = prevOverride;
                try { if (Directory.Exists(settingsTempDir)) Directory.Delete(settingsTempDir, true); } catch { }
            }

            // 2) MkvMergeTracks explicit ContainerTrackId (including 0) vs default -1
            var mkvArgs = Cmd.MkvMergeTracks(new[]
            {
                new MuxTrackInput("multi.mkv", "video", 0, ContainerTrackId: 0),
                new MuxTrackInput("multi.mkv", "audio", 1, "jpn", "JP", true, 0.2, ContainerTrackId: 2),
                new MuxTrackInput("single.ass", "subtitle", 0, "chi", "CN", true, 0),
            }, "out.mkv", fps: "24", dar: "16:9");
            Assert(mkvArgs.Contains("--video-tracks") && mkvArgs[mkvArgs.IndexOf("--video-tracks") + 1] == "0",
                $"Explicit ContainerTrackId=0 must emit --video-tracks 0: {string.Join(" ", mkvArgs)}");
            Assert(mkvArgs.Contains("--audio-tracks") && mkvArgs[mkvArgs.IndexOf("--audio-tracks") + 1] == "2",
                $"Explicit ContainerTrackId=2 must emit --audio-tracks 2: {string.Join(" ", mkvArgs)}");
            Assert(mkvArgs.Contains("2:jpn") && mkvArgs.Contains("2:200") && mkvArgs.Contains("2:yes"),
                $"Audio track options must target container ID 2: {string.Join(" ", mkvArgs)}");
            Assert(mkvArgs.Contains("-1:chi") && !mkvArgs.Contains("--subtitle-tracks"),
                $"Single-track input without ContainerTrackId should stay -1: {string.Join(" ", mkvArgs)}");

            // 3) Convert strips subtitles for mp4/mov
            Assert(Cmd.Convert("in.mkv", "out.mp4", "mp4", false, 160, 0).Contains("-sn"), "Convert mp4 must pass -sn");
            Assert(Cmd.Convert("in.mkv", "out.mov", "mov", false, 160, 0).Contains("-sn"), "Convert mov must pass -sn");

            // 4) ValidateCompatibility bitmap subtitles & ts/flv/avi soft subtitles
            Assert(!Cmd.ValidateCompatibility("x264", "mp4", "复制音频流", "soft", internalSubtitleCodec: "hdmv_pgs_subtitle").Ok,
                "PGS bitmap subtitle soft-mux into MP4 must be flagged");
            Assert(!Cmd.ValidateCompatibility("x264", "webm", "压制音频 (Opus)", "soft", internalSubtitleCodec: "dvd_subtitle").Ok,
                "DVD bitmap subtitle soft-mux into WebM must be flagged");
            Assert(!Cmd.ValidateCompatibility("x264", "ts", "复制音频流", "soft").Ok,
                "Soft subtitle in TS must be flagged");
            var tsSoftArgs = Cmd.VideoStages(new Cmd.VideoJob
            {
                Input = "in.mkv",
                Output = "out.ts",
                Container = "ts",
                SubtitleMode = "soft",
                SubtitleTrackIndex = 0,
            })[0];
            Assert(tsSoftArgs.Contains("-sn") && !tsSoftArgs.Contains("-c:s"), "TS VideoStages must emit -sn for soft sub mode");

            // 5) HdrToSdr emits explicit BT.709 color tags
            var hdrArgs = Cmd.VideoStages(new Cmd.VideoJob
            {
                Input = "hdr.mkv",
                Output = "sdr.mp4",
                HdrToSdr = true,
            })[0];
            Assert(hdrArgs.Contains("-color_primaries") && hdrArgs.Contains("-color_trc") && hdrArgs.Contains("-colorspace"),
                $"HdrToSdr must emit BT.709 output color tags: {string.Join(" ", hdrArgs)}");

            // 6) MuxTracks applies -r before -i only for raw video, not after -c copy
            var muxContainer = Cmd.MuxTracks(new[] { new MuxTrackInput("in.mp4", "video", 0) }, "out.mkv", "mkv", fps: "24");
            Assert(!muxContainer.Contains("-r"), "Container stream-copy mux must not emit output -r");
            var muxRaw = Cmd.MuxTracks(new[] { new MuxTrackInput("raw.h264", "video", 0) }, "out.mkv", "mkv", fps: "24");
            int rawRIdx = muxRaw.IndexOf("-r");
            int rawIIdx = muxRaw.IndexOf("-i");
            Assert(rawRIdx >= 0 && rawRIdx < rawIIdx, "Raw video mux must place -r before -i");

            // 7) FilterBuilder audio-only codecs, HEVC hvc1 tag, HDR->SDR tags, and trim without FPS
            Assert(FilterBuilder.BuildFfmpegEncodeArgs(new FilterSpec { VideoPath = "a.mp4" }, "out.mp3", null, audioOnly: true).Contains("libmp3lame"));
            Assert(FilterBuilder.BuildFfmpegEncodeArgs(new FilterSpec { VideoPath = "a.mp4" }, "out.flac", null, audioOnly: true).Contains("flac"));
            Assert(FilterBuilder.BuildFfmpegEncodeArgs(new FilterSpec { VideoPath = "a.mp4" }, "out.wav", null, audioOnly: true).Contains("pcm_s16le"));
            var hevcFilter = FilterBuilder.BuildFfmpegEncodeArgs(new FilterSpec { VideoPath = "a.mp4", EnableHdrToSdr = true }, "out.mp4", null, encoderKey: "x265");
            Assert(hevcFilter.Contains("-tag:v") && hevcFilter.Contains("hvc1"), "HEVC MP4 filter encode must include -tag:v hvc1");
            Assert(hevcFilter.Contains("-color_primaries") && hevcFilter.Contains("bt709"), "FilterBuilder HDR->SDR must emit BT.709 color tags");
            var trimNoFps = FilterBuilder.BuildFfmpegEncodeArgs(new FilterSpec
            {
                VideoPath = "a.mp4",
                WatermarkPath = "logo.png",
                EnableTrim = true,
                TrimStartFrame = 10,
                TrimEndFrame = 50,
            }, "out.mp4", null, sourceFps: 0);
            Assert(trimNoFps.Contains("-an") && !trimNoFps.Contains("0:a?"), "Trim with StartFrame>0 and unknown FPS must drop audio to avoid desync");

            // 8) TaskQueue: Pending CancelItem updates status before Completion; RetryItem is idempotent; partial output cleanup survives retry
            var prevDispatcher = TaskQueue.UiDispatcher;
            try
            {
                TaskQueue.UiDispatcher = action => action();
                var q = new TaskQueue();
                var gate = new System.Threading.Tasks.TaskCompletionSource();
                var blocker = q.Enqueue("blocker", _ => gate.Task, openWindow: false);
                var pending = q.Enqueue("pending", _ => System.Threading.Tasks.Task.CompletedTask, openWindow: false);
                bool sawCancelledBeforeReturn = false;
                var cancelledCont = pending.Completion.Task.ContinueWith(_ =>
                {
                    sawCancelledBeforeReturn = pending.Status == JobStatus.Cancelled;
                }, System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously);
                q.CancelItem(pending);
                cancelledCont.GetAwaiter().GetResult();
                Assert(sawCancelledBeforeReturn, "Pending CancelItem must set Status=Cancelled before resolving Completion");

                // Double RetryItem must not overwrite TCS or double-reset
                q.RetryItem(pending);
                var firstRetryTcs = pending.Completion;
                q.RetryItem(pending);
                Assert(ReferenceEquals(firstRetryTcs, pending.Completion), "Concurrent/double RetryItem must be ignored");
                gate.SetResult();
                blocker.Completion.Task.GetAwaiter().GetResult();
                pending.Completion.Task.GetAwaiter().GetResult();

                // Partial output cleanup survives retry after OutputPathChanged
                var tempDir = Path.Combine(Path.GetTempPath(), "maruko-p1-cleanup-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(tempDir);
                try
                {
                    var partialOut = Path.Combine(tempDir, "partial.mp4");
                    int tries = 0;
                    var job = q.Enqueue("retry-cleanup", async ctx =>
                    {
                        tries++;
                        ctx.OutputPathChanged(partialOut);
                        File.WriteAllText(partialOut, "corrupt");
                        if (tries == 1) throw new Exception("transient");
                        await System.Threading.Tasks.Task.Delay(5000, ctx.Token);
                    }, outputPath: partialOut, maxRetries: 1, openWindow: false);
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    while (tries < 2 && sw.ElapsedMilliseconds < 2000) System.Threading.Thread.Sleep(10);
                    q.CancelItem(job);
                    job.Completion.Task.GetAwaiter().GetResult();
                    Assert(!File.Exists(partialOut), "Partial output created on attempt 1 must be deleted when cancelled on retry");
                }
                finally { try { Directory.Delete(tempDir, true); } catch { } }
            }
            finally { TaskQueue.UiDispatcher = prevDispatcher; }

            // 9) ToolDownloader: Int64 overflow, ADS ':', 2-token ISO traversal, and DeleteManagedFolder allowlist
            bool overflowRejected = false;
            try { ToolDownloader.ValidateTarVerboseListing("-rw-r--r-- 0 0 0 99999999999999999999 Jan 1 00:00 ok.exe\n"); }
            catch (InvalidOperationException) { overflowRejected = true; }
            Assert(overflowRejected, "Int64-overflow entry size in tar -tvf must be rejected");

            bool adsRejected = false;
            try { ToolDownloader.ValidateTarVerboseListing("-rw-r--r-- 0 0 0 10 Jan 1 00:00 ../evil:stream\n"); }
            catch (InvalidOperationException) { adsRejected = true; }
            Assert(adsRejected, "Path containing ':' in tar -tvf must be rejected");

            bool isoRejected = false;
            try { ToolDownloader.ValidateTarVerboseListing("-rw-r--r-- 0 0 0 10 2026-12-26 01:28 ../escape.exe\n"); }
            catch (InvalidOperationException) { isoRejected = true; }
            Assert(isoRejected, "2-token ISO date traversal in tar -tvf must be rejected");

            bool arbitrarySubdirRejected = false;
            try { ToolDownloader.DeleteManagedFolder(Path.Combine(AppPaths.ManagedToolsDir, "not-a-managed-component")); }
            catch (InvalidOperationException) { arbitrarySubdirRejected = true; }
            Assert(arbitrarySubdirRejected, "DeleteManagedFolder must reject non-allowlisted subdirectories");

            // 10) MediaInfo 16 keys + P1 error strings in English
            var p1I18n = new (string Zh, string En)[]
            {
                ("完整名称", "Complete name"),
                ("文件大小", "File size"),
                ("总码率", "Overall bit rate"),
                ("流数量", "Stream count"),
                ("编解码", "Codec"),
                ("大小", "Size"),
                ("显示宽高比", "Display aspect ratio"),
                ("像素宽高比", "Pixel aspect ratio"),
                ("动态范围", "Dynamic range"),
                ("像素格式", "Pixel format"),
                ("位深", "Bit depth"),
                ("色彩空间", "Color space"),
                ("总帧数", "Frame count"),
                ("声道数", "Channels"),
                ("语言", "Language"),
                ("标题", "Title"),
                ("当前容器不支持软字幕封装，请改用 MKV 容器或切换为烧录字幕。", "The selected container does not support soft subtitles; switch to MKV or burn them in."),
                ("位图字幕（PGS/DVD）无法转为文本软字幕封装到当前容器，请改用 MKV 容器或烧录进画面。", "Bitmap subtitles (PGS/DVD) cannot be muxed as text soft subtitles in this container; switch to MKV or burn them in."),
                ("无法读取视频帧率，无法按帧号截取音频。", "Unable to read video frame rate; cannot trim audio by frame range."),
                ("警告：无法读取视频帧率，已跳过音频以避免音画不同步。", "Warning: unable to read video frame rate; skipped audio to prevent A/V desync."),
                ("压缩包条目列表超出安全限制，已停止解压。", "Archive entry listing exceeded the safety limit; extraction aborted."),
                ("检测到符号链接或目录联接，已拒绝删除组件目录。", "Symlink or junction detected; refused to delete the component directory."),
            };
            L.SetLanguage(L.English);
            try
            {
                foreach (var (zh, en) in p1I18n)
                    AssertEq(L.T(zh), en, $"Missing or mismatched translation for '{zh}'");
            }
            finally
            {
                L.SetLanguage(L.Chinese);
            }
        });

        Test("SingleInstance: CLI flags, mutual exclusion, activation signal, and release", () =>
        {
            Assert(SingleInstance.HasMultiFlag(new[] { "MarukoToolbox.exe", "--multi" }));
            Assert(SingleInstance.HasMultiFlag(new[] { "MarukoToolbox.exe", "--tab", "2", "--MULTI" }));
            Assert(!SingleInstance.HasMultiFlag(new[] { "MarukoToolbox.exe" }));
            Assert(!SingleInstance.HasMultiFlag(new[] { "MarukoToolbox.exe", "--multiple" }));
            Assert(SingleInstance.ShouldBypassSingleInstance(new[] { "MarukoToolbox.exe", "--multi" }));
            Assert(SingleInstance.ShouldBypassSingleInstance(new[] { "MarukoToolbox.exe", "--selftest" }));
            Assert(!SingleInstance.ShouldBypassSingleInstance(new[] { "MarukoToolbox.exe", "--tab", "1" }));
            AssertEq(SingleInstance.FormatWindowTitle("小丸工具箱 Modern", false), "小丸工具箱 Modern");
            AssertEq(SingleInstance.FormatWindowTitle("小丸工具箱 Modern", true), "小丸工具箱 Modern --multi");

            var suffix = Guid.NewGuid().ToString("N");
            var mutexName = $"Local\\MarukoToolboxTest_Mutex_{suffix}";
            var eventName = $"Local\\MarukoToolboxTest_Evt_{suffix}";

            using (var first = SingleInstance.TryAcquire(mutexName, eventName))
            {
                Assert(first != null, "First instance must acquire mutex");
                // Win32 mutexes are re-entrant on the owning thread; probe from another thread to simulate a second process.
                var second = System.Threading.Tasks.Task.Run(() => SingleInstance.TryAcquire(mutexName, eventName)).GetAwaiter().GetResult();
                try
                {
                    Assert(second == null, "Second instance must be blocked while first holds mutex");
                }
                finally
                {
                    second?.Dispose();
                }

                using var activated = new System.Threading.ManualResetEventSlim(false);
                first!.StartListening(() => activated.Set());
                Assert(SingleInstance.SignalPrimaryInstance(eventName), "SignalPrimaryInstance must locate and signal event");
                Assert(activated.Wait(TimeSpan.FromSeconds(2)), "Primary listener callback must fire after signal");
            }

            using var reacquired = SingleInstance.TryAcquire(mutexName, eventName);
            Assert(reacquired != null, "Mutex must be re-acquirable after primary instance disposes");
        });

        Test("P1 audit phase 2: ReadBoundedAsync drain, DownloadFfmpegAsync invalid URL, TryAcquireDetailed, IsRawVideoExtension", () =>
        {
            // 1) ToolDownloader.ReadBoundedAsync drains reader to EOF when onOverflow == null
            var payload = new string('x', 10000);
            using (var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(payload)))
            using (var reader = new StreamReader(ms, System.Text.Encoding.UTF8))
            {
                var res = ToolDownloader.ReadBoundedAsync(reader, maxChars: 128, onOverflow: null).GetAwaiter().GetResult();
                Assert(res.Truncated, "ReadBoundedAsync must mark Truncated=true when output exceeds maxChars");
                AssertEq(res.Text.Length, 128, "ReadBoundedAsync must cap retained Text length at maxChars");
                AssertEq(res.Text, new string('x', 128), "ReadBoundedAsync retained prefix mismatch");
                AssertEq(reader.ReadToEnd(), "", "ReadBoundedAsync with onOverflow=null must drain stream to EOF");
            }

            // onOverflow != null invokes callback and stops early
            int overflowHits = 0;
            using (var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(payload)))
            using (var reader = new StreamReader(ms, System.Text.Encoding.UTF8))
            {
                var res = ToolDownloader.ReadBoundedAsync(reader, maxChars: 128, onOverflow: () => overflowHits++).GetAwaiter().GetResult();
                Assert(res.Truncated, "onOverflow path must mark Truncated=true");
                AssertEq(res.Text.Length, 128, "onOverflow path must cap retained Text length");
                AssertEq(overflowHits, 1, "onOverflow callback must fire once");
            }

            // 2) ToolDownloader.DownloadFfmpegAsync rejects plain http:// custom mirror, clears busy slot, raises DownloadFinished
            (string Component, bool Succeeded, bool Cancelled, string? Error)? finishedEvent = null;
            void OnFinished(string comp, bool ok, bool cancelled, string? err) => finishedEvent = (comp, ok, cancelled, err);
            ToolDownloader.DownloadFinished += OnFinished;
            try
            {
                bool threw = false;
                try
                {
                    ToolDownloader.DownloadFfmpegAsync(
                        onProgress: null,
                        ct: System.Threading.CancellationToken.None,
                        source: ToolDownloader.FfmpegSourceCustom,
                        customUrl: "http://mirror.example.com/ffmpeg.zip").GetAwaiter().GetResult();
                }
                catch (InvalidOperationException)
                {
                    threw = true;
                }
                Assert(threw, "DownloadFfmpegAsync must throw InvalidOperationException for http:// custom mirror");
                Assert(!ToolDownloader.IsDownloading, "DownloadFfmpegAsync must release busy slot after URL validation failure");
                Assert(finishedEvent.HasValue, "DownloadFfmpegAsync must raise DownloadFinished on URL validation failure");
                AssertEq(finishedEvent!.Value.Component, "ffmpeg", "DownloadFinished component");
                Assert(!finishedEvent.Value.Succeeded, "DownloadFinished succeeded must be false");
                Assert(!finishedEvent.Value.Cancelled, "DownloadFinished cancelled must be false");
                Assert(!string.IsNullOrWhiteSpace(finishedEvent.Value.Error), "DownloadFinished errorMessage must be non-empty");
            }
            finally
            {
                ToolDownloader.DownloadFinished -= OnFinished;
            }

            // 3) SingleInstance.TryAcquireDetailed distinguishes Acquired, AlreadyRunning, and Failed
            var suffix = Guid.NewGuid().ToString("N");
            var mutexName = $"Local\\MarukoToolboxTest_DetMutex_{suffix}";
            var eventName = $"Local\\MarukoToolboxTest_DetEvt_{suffix}";
            var firstRes = SingleInstance.TryAcquireDetailed(mutexName, eventName);
            try
            {
                AssertEq(firstRes.Status, SingleInstanceAcquireStatus.Acquired, "First TryAcquireDetailed must return Acquired");
                Assert(firstRes.Instance != null, "Acquired result must hold Instance");

                var secondRes = System.Threading.Tasks.Task.Run(() => SingleInstance.TryAcquireDetailed(mutexName, eventName)).GetAwaiter().GetResult();
                try
                {
                    AssertEq(secondRes.Status, SingleInstanceAcquireStatus.AlreadyRunning, "Second TryAcquireDetailed must return AlreadyRunning");
                    Assert(secondRes.Instance == null, "AlreadyRunning result must not hold Instance");
                }
                finally
                {
                    secondRes.Instance?.Dispose();
                }
            }
            finally
            {
                firstRes.Instance?.Dispose();
            }

            var badMutexName = $@"Local\maruko\invalid\mutex_{suffix}";
            var failedRes = SingleInstance.TryAcquireDetailed(badMutexName, eventName);
            try
            {
                AssertEq(failedRes.Status, SingleInstanceAcquireStatus.Failed, "Invalid mutex namespace path must return Failed");
                Assert(failedRes.Instance == null, "Failed result must not hold Instance");
                Assert(!string.IsNullOrWhiteSpace(failedRes.ErrorMessage), "Failed result must populate ErrorMessage");
            }
            finally
            {
                failedRes.Instance?.Dispose();
            }

            // EventWaitHandle failure after owning mutex must release mutex cleanly and return Failed
            var rollbackMutex = $"Local\\MarukoToolboxTest_RollbackMutex_{suffix}";
            var badEventName = $@"Local\maruko\invalid\event_{suffix}";
            var rollbackRes = SingleInstance.TryAcquireDetailed(rollbackMutex, badEventName);
            try
            {
                AssertEq(rollbackRes.Status, SingleInstanceAcquireStatus.Failed, "Invalid event namespace path after mutex acquire must return Failed");
                Assert(rollbackRes.Instance == null, "Rollback Failed result must not hold Instance");
                Assert(!string.IsNullOrWhiteSpace(rollbackRes.ErrorMessage), "Rollback Failed result must populate ErrorMessage");
            }
            finally
            {
                rollbackRes.Instance?.Dispose();
            }
            var afterRollback = System.Threading.Tasks.Task.Run(() => SingleInstance.TryAcquireDetailed(rollbackMutex, eventName)).GetAwaiter().GetResult();
            try
            {
                AssertEq(afterRollback.Status, SingleInstanceAcquireStatus.Acquired, "Mutex must be released cleanly when EventWaitHandle creation fails");
            }
            finally
            {
                afterRollback.Instance?.Dispose();
            }

            // 4) Cmd.IsRawVideoExtension positive and negative cases
            foreach (var raw in new[] { "a.h264", @"C:\v\track.264", "b.avc", "c.hevc", "d.265", "e.h265", "f.ivf", "g.av1", "h.vp9", "i.m2v", "j.m4v", "UPPER.H264" })
                Assert(Cmd.IsRawVideoExtension(raw), $"Expected raw video extension: {raw}");
            foreach (var nonRaw in new string?[] { "a.mp4", "b.mkv", "c.mov", "d.avi", "e.ts", "f.webm", "noext", "", "   ", null })
                Assert(!Cmd.IsRawVideoExtension(nonRaw), $"Expected non-raw video extension: '{nonRaw}'");
        });

        Test("P2 audit fixes: Cmd, HbCore, Runner, Jobs, Ff, ToolDownloader, AdaptiveRowLayout, Pick", () =>
        {
            // 1) Cmd.MuxTracks MKV attachment MIME metadata (.ttf + unknown fallback)
            var muxAtt = Cmd.MuxTracks(new[]
            {
                new MuxTrackInput("v.mkv", "video", 0),
                new MuxTrackInput("font.ttf", "attachment", 0),
                new MuxTrackInput("blob.xyz", "attachment", 0),
            }, "out.mkv", "mkv");
            int metaT0 = muxAtt.IndexOf("-metadata:s:t:0");
            int metaT1 = muxAtt.IndexOf("-metadata:s:t:1");
            Assert(metaT0 >= 0 && muxAtt[metaT0 + 1].StartsWith("mimetype=", StringComparison.Ordinal) && muxAtt[metaT0 + 1].Contains("font", StringComparison.OrdinalIgnoreCase),
                $"Expected font MIME metadata for t:0: {string.Join(" ", muxAtt)}");
            Assert(metaT1 >= 0 && muxAtt[metaT1 + 1] == "mimetype=application/octet-stream",
                $"Expected fallback octet-stream MIME for t:1: {string.Join(" ", muxAtt)}");

            // 2) Cmd.MkvMergeTracks adds --no-attachments on non-attachment tracks
            var mkvNoAtt = Cmd.MkvMergeTracks(new[]
            {
                new MuxTrackInput("m.mkv", "video", 0),
                new MuxTrackInput("m.mkv", "audio", 0),
                new MuxTrackInput("m.mkv", "subtitle", 0),
            }, "out.mkv");
            AssertEq(mkvNoAtt.Count(x => x == "--no-attachments"), 3,
                $"Expected --no-attachments on video/audio/subtitle inputs: {string.Join(" ", mkvNoAtt)}");

            // 3) Cmd.VideoStages libx265 2-Pass escapes ' and = in stats path
            var x265Esc = Cmd.VideoStages(new Cmd.VideoJob
            {
                Input = "in.mp4",
                Output = "out.mp4",
                Encoder = "x265",
                RateMode = "twopass",
                Bitrate = 2000,
                PassLogFile = @"C:\temp\a'b=c.log",
            })[0];
            var x265Params = x265Esc[x265Esc.IndexOf("-x265-params") + 1];
            Assert(x265Params.Contains(@"stats=C\:/temp/a\'b\=c.log"),
                $"Expected escaped ' and = in libx265 stats path, got: {x265Params}");

            // 4) Cmd.OnePic must not stream-copy incompatible audio into MP4/MOV
            foreach (var (aud, vid) in new[] { ("a.opus", "out.mp4"), ("a.ogg", "out.mp4"), ("a.wav", "out.mov") })
            {
                var opArgs = Cmd.OnePic("img.png", aud, vid, 1, 23, 160, copyAudio: true);
                int ca = opArgs.IndexOf("-c:a");
                Assert(ca >= 0 && opArgs[ca + 1] != "copy",
                    $"OnePic must not copy {aud} into {vid}: {string.Join(" ", opArgs)}");
            }

            // 5) HbCore: quality ignores stale Bitrate>0, twopass emits -b + --multi-pass, targetsize without bitrate falls back
            var hbQuality = HbCore.BuildCliArgs(new HbSpec
            {
                Input = "in.mp4",
                Output = "out.mp4",
                Encoder = "x264",
                RateMode = "quality",
                Quality = 20,
                Bitrate = 5000,
            });
            Assert(hbQuality.Contains("-q") && !hbQuality.Contains("-b"),
                $"HbCore quality mode must emit -q and ignore stale Bitrate: {string.Join(" ", hbQuality)}");
            var hbTwoPass = HbCore.BuildCliArgs(new HbSpec
            {
                Input = "in.mp4",
                Output = "out.mp4",
                Encoder = "x264",
                RateMode = "twopass",
                Bitrate = 3000,
            });
            Assert(hbTwoPass.Contains("-b") && hbTwoPass[hbTwoPass.IndexOf("-b") + 1] == "3000" && hbTwoPass.Contains("--multi-pass"),
                $"HbCore twopass must emit -b 3000 and --multi-pass: {string.Join(" ", hbTwoPass)}");
            Assert(HbCore.RequiresFfmpegFallback(new HbSpec { RateMode = "targetsize", Bitrate = 0 }),
                "HbCore targetsize with Bitrate==0 must fall back to FFmpeg");

            // 6) Runner.ProcessController keeps IsPaused==true across Detach()
            var pc = new ProcessController();
            Assert(pc.Pause(), "Pause without attached process should succeed");
            pc.Detach();
            Assert(pc.IsPaused, "ProcessController.Detach must preserve paused state for multi-stage handoff");
            Assert(pc.Resume() && !pc.IsPaused, "Resume should clear paused state");

            // 7) Runner.SplitArgs handles escaped quotes/backslashes, single quotes, and explicit empty tokens
            var split = Runner.SplitArgs("-vf \"drawtext=text=\\\"a\\\\b\\\"\" 'hello world' \"\" '' tail");
            AssertEq(split.Count, 6, $"Unexpected SplitArgs count: [{string.Join("|", split)}]");
            AssertEq(split[0], "-vf");
            AssertEq(split[1], "drawtext=text=\"a\\b\"");
            AssertEq(split[2], "hello world");
            AssertEq(split[3], "");
            AssertEq(split[4], "");
            AssertEq(split[5], "tail");

            // 8) HandBrakeCLI multi-task progress synthesis (task 1 of 2 / task 2 of 2)
            Assert(JobContext.TryParseExternalProgress("Encoding: task 1 of 2, 0.00 % (10.0 fps, avg 10.0 fps, ETA 00h01m00s)", out var hbT1Start));
            Assert(Math.Abs(hbT1Start.Fraction - 0.0) < 1e-4, $"task 1 of 2 0% mismatch: {hbT1Start.Fraction}");
            Assert(JobContext.TryParseExternalProgress("Encoding: task 1 of 2, 50.00 % (10.0 fps, avg 10.0 fps, ETA 00h00m30s)", out var hbT1Mid));
            Assert(Math.Abs(hbT1Mid.Fraction - 0.25) < 1e-4, $"task 1 of 2 50% mismatch: {hbT1Mid.Fraction}");
            Assert(JobContext.TryParseExternalProgress("Encoding: task 2 of 2, 50.00 % (20.0 fps, avg 15.0 fps, ETA 00h00m15s)", out var hbT2Mid));
            Assert(Math.Abs(hbT2Mid.Fraction - 0.75) < 1e-4, $"task 2 of 2 50% mismatch: {hbT2Mid.Fraction}");
            Assert(JobContext.TryParseExternalProgress("Encoding: task 2 of 2, 100.00 % (20.0 fps, avg 15.0 fps, ETA 00h00m00s)", out var hbT2End));
            Assert(Math.Abs(hbT2End.Fraction - 1.0) < 1e-4, $"task 2 of 2 100% mismatch: {hbT2End.Fraction}");

            // 9) Ff.BuildExtractFrameArgs with both trim= and subtitles= omits output -ss
            var trimSubArgs = Ff.BuildExtractFrameArgs("movie.mkv", "frame.png", 5.0, 640, $"trim=start=1:end=10,setpts=PTS-STARTPTS,{Cmd.SubtitlesFilter(@"C:\subs\a.ass")}");
            Assert(!trimSubArgs.Contains("-copyts") && trimSubArgs.IndexOf("-ss") == trimSubArgs.LastIndexOf("-ss"),
                $"trim= + subtitles= must not append output -ss: {string.Join(" ", trimSubArgs)}");

            // 10) ToolDownloader.AtomicReplaceFiles (success + rollback on failure), MkvToolNixSha256Url, ParseHandBrakeReleaseJson
            var atomicDir = Path.Combine(Path.GetTempPath(), "maruko-atomic-test-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(atomicDir);
            try
            {
                var t1 = Path.Combine(atomicDir, "a.exe");
                var t2 = Path.Combine(atomicDir, "b.exe");
                var s1 = Path.Combine(atomicDir, "a.tmp");
                var s2 = Path.Combine(atomicDir, "b.tmp");
                File.WriteAllText(t1, "old-a");
                File.WriteAllText(t2, "old-b");
                File.WriteAllText(s1, "new-a");
                File.WriteAllText(s2, "new-b");

                ToolDownloader.AtomicReplaceFiles(new[] { (s1, t1), (s2, t2) });
                AssertEq(File.ReadAllText(t1), "new-a");
                AssertEq(File.ReadAllText(t2), "new-b");
                Assert(!File.Exists(s1) && !File.Exists(s2), "Staged temp files must be moved");
                AssertEq(Directory.GetFiles(atomicDir, "*.bak").Length, 0, "Backup files must be cleaned after success");

                // Missing second staged file must abort without replacing first target
                var s1b = Path.Combine(atomicDir, "a2.tmp");
                File.WriteAllText(s1b, "newer-a");
                bool missingThrew = false;
                try { ToolDownloader.AtomicReplaceFiles(new[] { (s1b, t1), (Path.Combine(atomicDir, "missing.tmp"), t2) }); }
                catch (FileNotFoundException) { missingThrew = true; }
                Assert(missingThrew, "Missing staged file must throw FileNotFoundException");
                AssertEq(File.ReadAllText(t1), "new-a", "First target must remain unchanged when pre-check fails");

                // Replace failure on second target (existing directory blocks File.Move) must roll back first target
                var blockedTarget = Path.Combine(atomicDir, "blocked");
                Directory.CreateDirectory(blockedTarget);
                var s2b = Path.Combine(atomicDir, "b2.tmp");
                File.WriteAllText(s2b, "newer-b");
                bool moveThrew = false;
                try { ToolDownloader.AtomicReplaceFiles(new[] { (s1b, t1), (s2b, blockedTarget) }); }
                catch (Exception) { moveThrew = true; }
                Assert(moveThrew, "Moving staged file onto directory must fail");
                AssertEq(File.ReadAllText(t1), "new-a", "First target must be rolled back on second move failure");
                AssertEq(Directory.GetFiles(atomicDir, "*.bak").Length, 0, "Rollback must restore/clean backup files");
            }
            finally
            {
                try { Directory.Delete(atomicDir, true); } catch { }
            }

            AssertEq(ToolDownloader.MkvToolNixSha256Url("104.0"), "https://mkvtoolnix.download/windows/releases/104.0/sha256sums.txt");
            const string hbHash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
            var hbJsonDigest = $$"""
            {
              "tag_name": "1.12.0",
              "assets": [
                { "name": "HandBrakeCLI-1.12.0-win-x86_64.zip", "digest": "sha256:{{hbHash}}" }
              ]
            }
            """;
            var hbParsed = ToolDownloader.ParseHandBrakeReleaseJson(hbJsonDigest);
            Assert(hbParsed.HasValue && hbParsed.Value.Version == "1.12.0" && hbParsed.Value.ExpectedSha256 == hbHash && !hbParsed.Value.IsPinnedFallback,
                "ParseHandBrakeReleaseJson must extract version and asset sha256 digest");

            var hbJsonBody = $$"""
            {
              "tag_name": "1.12.1",
              "assets": [],
              "body": "{{hbHash.ToUpperInvariant()}} *HandBrakeCLI-1.12.1-win-x86_64.zip"
            }
            """;
            var hbParsedBody = ToolDownloader.ParseHandBrakeReleaseJson(hbJsonBody);
            Assert(hbParsedBody.HasValue && hbParsedBody.Value.Version == "1.12.1" && hbParsedBody.Value.ExpectedSha256 == hbHash,
                "ParseHandBrakeReleaseJson must fall back to release body SHA-256");

            // 11) AdaptiveRowLayout.Pack keeps Auto cell width > 0 on ultra-narrow rows
            var ultraCells = new[]
            {
                new AdaptiveCellSpec(AdaptiveCellKind.Pixel, 120, 0, 120),
                new AdaptiveCellSpec(AdaptiveCellKind.Auto, 0, 80, 80),
            };
            var ultraTokens = new[] { new AdaptiveToken { Cells = new[] { 0, 1 } } };
            var ultraLines = AdaptiveRowLayout.Pack(ultraCells, ultraTokens, 8, 100);
            AssertEq(ultraLines.Count, 1);
            Assert(ultraLines[0].Widths[1] > 0, $"Auto cell must not collapse to 0 on ultra-narrow row, got {ultraLines[0].Widths[1]}");

            // 12) Core/Pick.cs filter arrays include newly added media/audio/subtitle/image extensions
            // (Pick.cs references WinUI App.Window so it is not compiled into this pure Core test project; inspect source directly.)
            string? repoRoot = null;
            var probeDir = AppContext.BaseDirectory;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(probeDir); i++)
            {
                if (File.Exists(Path.Combine(probeDir, "Core", "Pick.cs")))
                {
                    repoRoot = probeDir;
                    break;
                }
                probeDir = Path.GetDirectoryName(probeDir);
            }
            Assert(repoRoot != null, "Could not locate repository Core/Pick.cs from test output directory");
            var pickSrc = File.ReadAllText(Path.Combine(repoRoot!, "Core", "Pick.cs"));
            static string ExtractArray(string src, string name)
            {
                var m = System.Text.RegularExpressions.Regex.Match(src, $@"public static readonly string\[\] {name}\s*=\s*\{{([^}}]+)\}}", System.Text.RegularExpressions.RegexOptions.Singleline);
                if (!m.Success) throw new Exception($"Could not find Pick.{name} in Core/Pick.cs");
                return m.Groups[1].Value;
            }
            var subArr = ExtractArray(pickSrc, "SubFilters");
            var audArr = ExtractArray(pickSrc, "AudioFilters");
            var allArr = ExtractArray(pickSrc, "AllFilters");
            foreach (var ext in new[] { ".vtt", ".sup", ".mks" })
                Assert(subArr.Contains($"\"{ext}\""), $"Pick.SubFilters missing {ext}");
            foreach (var ext in new[] { ".mka", ".eac3", ".thd" })
                Assert(audArr.Contains($"\"{ext}\""), $"Pick.AudioFilters missing {ext}");
            foreach (var ext in new[] { ".vtt", ".sup", ".mks", ".mka", ".eac3", ".thd", ".jpeg", ".webp", ".ape", ".tak" })
                Assert(allArr.Contains($"\"{ext}\""), $"Pick.AllFilters missing {ext}");
        });

        Test("UiMetrics: bilingual adaptive uniform column widths prevent English clipping while keeping Chinese baselines", () =>
        {
            static void AssertFitsAll(double width, IEnumerable<string> keys, double chrome, string groupName, double fontSize = UiMetrics.DefaultFontSize)
            {
                foreach (var k in keys)
                {
                    var text = L.T(k);
                    var need = UiMetrics.EstimateTextWidth(text, fontSize) + chrome;
                    Assert(width + 0.01 >= need, $"{groupName}: '{text}' needs {need:0.0}px but got {width:0.0}px");
                }
            }

            // SnapAndClamp preserves baseline when <= minWidth, snaps to 4px above minWidth, and caps at maxWidth.
            AssertEq(UiMetrics.SnapAndClamp(60, 78, 132), 78.0, "Below minWidth must return minWidth");
            AssertEq(UiMetrics.SnapAndClamp(78, 78, 132), 78.0, "Equal to minWidth must return minWidth");
            AssertEq(UiMetrics.SnapAndClamp(78.1, 78, 132), 80.0, "Above minWidth must snap up to 4px grid");
            AssertEq(UiMetrics.SnapAndClamp(95.0, 78, 132), 96.0, "Snap to next 4px multiple");
            AssertEq(UiMetrics.SnapAndClamp(150.0, 78, 132), 132.0, "Clamp to maxWidth");

            var videoLabels = new[]
            {
                "压制方案", "视频", "输出", "字幕", "压制引擎", "容器", "编码器", "速度",
                "码率控制", "CRF", "目标码率", "目标大小", "帧率", "分辨率",
                "音频模式", "音频码率", "范围", "画质与滤镜", "裁剪", "-vf 滤镜",
            };
            var fpsModes = new[] { "常用帧率", "整数帧率", "分数帧率" };
            var engines = new[] { "FFmpeg（默认）", "HandBrake（可选）" };
            var rateModes = new[] { "CRF / 质量", "平均码率（kbps）", "2Pass 双遍", "目标大小" };
            var rangeModes = new[] { "帧号范围", "时间范围" };
            var audioLabels = new[] { "输入", "输出", "输出目录", "输出文件名", "编码器", "采样率" };
            var audioSubLabels = new[] { "码率", "声道" };
            var audioChannels = new[] { "原样", "单声道 (1)", "立体声 (2)" };
            var commonLabels = new[] { "音频码率", "时长限制", "起始时刻", "结束时刻", "旋转与翻转", "格式" };
            var commonFit = new[] { "原图尺寸", "1920×1080 (黑边适配)", "1280×720 (黑边适配)" };
            var commonClip = new[] { "无损快剪（按关键帧）", "帧精确重编码" };
            var commonRot = new[] { "顺时针90度", "逆时针90度", "180度", "水平翻转", "垂直翻转" };
            var muxLabels = new[] { "语言代码", "轨道标题", "延迟(秒)", "输出", "输出格式", "显示比例", "音频策略", "输出目录" };
            var muxAudioPolicies = new[] { "复制音频流", "转为 AAC" };
            var avsChks = new[] { "色彩调节 (eq)", "缩放 (Lanczos)", "裁剪 (Crop)", "黑边填充 (Pad)", "截取帧段 (Trim)" };
            var avsWmPos = new[] { "右下", "右上", "左下", "左上" };
            var avsModes = new[] { "FFmpeg 滤镜链", "VapourSynth (.vpy)", "AviSynth+ (.avs)" };
            var settingsAppearance = new[] { L.Chinese, L.English, "跟随系统", "浅色", "深色", "每次询问", "最小化到托盘", "直接退出" };
            var settingsPerf = new[] { "auto", "none", "d3d11va", "cuda", "qsv", "低", "普通", "较高" };
            var settingsPost = new[] { "无动作", "打开输出目录", "播放提示音", "自动关机（30秒倒计时）", "系统休眠" };
            var mediaInfoKeys = new[]
            {
                "完整名称", "容器", "文件大小", "时长", "总码率", "流数量",
                "编解码", "Profile", "码率", "大小", "分辨率", "显示宽高比", "像素宽高比",
                "帧率", "动态范围", "像素格式", "位深", "色彩空间", "总帧数",
                "采样率", "声道数", "语言", "标题",
            };

            // 1) Verify Chinese mode preserves original baselines exactly.
            L.SetLanguage(L.Chinese);
            try
            {
                AssertEq(L.T("范围"), "范围");
                AssertEq(L.T("范围与字幕"), "范围与字幕");

                AssertEq(UiMetrics.LabelColumnWidth(videoLabels, 78, 132), 78.0, "ZH Video label baseline");
                AssertEq(UiMetrics.ComboColumnWidth(fpsModes, 112, 180), 112.0, "ZH FPS mode baseline");
                var zhPrimary = UiMetrics.ComboColumnWidth(engines.Concat(Encoders.Catalog.Select(e => e.Label)).Concat(rateModes).Concat(Cmd.VideoAudioModes), 264, 320);
                AssertEq(zhPrimary, 264.0, "ZH Video primary combo baseline");
                AssertEq(UiMetrics.ComboColumnWidth(rangeModes.Concat(Cmd.SubtitleModes), 180, 240), 180.0, "ZH Video range/sub baseline");

                AssertEq(UiMetrics.LabelColumnWidth(audioLabels, 78, 128), 78.0, "ZH Audio label baseline");
                AssertEq(UiMetrics.LabelColumnWidth(audioSubLabels, 56, 108), 56.0, "ZH Audio subLabel baseline");
                AssertEq(UiMetrics.ComboColumnWidth(Cmd.AudioEncoders.Concat(new[] { "原样", "44100", "48000", "96000" }), 140, 200), 140.0, "ZH Audio col1 baseline");
                AssertEq(UiMetrics.ComboColumnWidth(audioChannels, 120, 180), 120.0, "ZH Audio channels baseline");

                AssertEq(UiMetrics.ComboColumnWidth(settingsAppearance, 168, 232), 168.0, "ZH Settings appearance baseline");
                AssertEq(UiMetrics.ComboColumnWidth(settingsPerf, 136, 200), 136.0, "ZH Settings perf baseline");
                AssertEq(UiMetrics.ComboColumnWidth(settingsPost, 220, 280), 220.0, "ZH Settings post-action baseline");
            }
            finally
            {
                L.SetLanguage(L.Chinese);
            }

            // 2) Verify English mode prevents clipping across every group AND fits default 1020px window inner card width (788px).
            L.SetLanguage(L.English);
            try
            {
                AssertEq(L.T("范围"), "Range");
                AssertEq(L.T("范围与字幕"), "Range, subtitles & enhancements");

                double vLbl = UiMetrics.LabelColumnWidth(videoLabels, 78, 132);
                double vFpsMode = UiMetrics.ComboColumnWidth(fpsModes, 112, 180);
                double vFpsValMin = Math.Max(124, UiMetrics.ComboColumnWidth(Cmd.CommonFps, 104, 152));
                var vPrimaryItems = engines
                    .Concat(Encoders.Catalog.Select(e => e.Label))
                    .Concat(new[] { "x264 (H.264) 10bit (" + L.T("不推荐") + ")" })
                    .Concat(rateModes)
                    .Concat(Cmd.VideoAudioModes);
                double vPrimary = UiMetrics.SnapAndClamp(Math.Max(UiMetrics.ComboColumnWidth(vPrimaryItems, 264, 320), vFpsMode + 6 + vFpsValMin), 264, 320);
                double vSec = UiMetrics.ComboColumnWidth(Cmd.Containers.Concat(Cmd.Speeds).Concat(Cmd.Containers.Select(c => $"{c} ({L.T("不推荐")})")), 140, 184);
                double vRange = UiMetrics.ComboColumnWidth(rangeModes.Concat(Cmd.SubtitleModes), 180, 240);

                AssertFitsAll(vLbl, videoLabels, UiMetrics.LabelPadding, "EN Video labels");
                AssertFitsAll(vFpsMode, fpsModes, UiMetrics.ComboChrome, "EN Video fpsMode");
                AssertFitsAll(vPrimary, vPrimaryItems, UiMetrics.ComboChrome, "EN Video primary");
                AssertFitsAll(vSec, Cmd.Containers.Concat(Cmd.Speeds), UiMetrics.ComboChrome, "EN Video secondary");
                AssertFitsAll(vRange, rangeModes.Concat(Cmd.SubtitleModes), UiMetrics.ComboChrome, "EN Video range/sub");

                double vEncRowWidth = vLbl + 8 + vPrimary + 8 + 20 + 8 + vLbl + 8 + vSec;
                Assert(vEncRowWidth <= 788, $"EN Video encoding row ({vEncRowWidth}px) exceeds default 788px card width");
                double vRangeRowWidth = vLbl + 8 + vRange + 8 + 60 + 6 + 106 + 8 + 80 + 6 + 106;
                Assert(vRangeRowWidth <= 788, $"EN Video range row ({vRangeRowWidth}px) exceeds default 788px card width");

                double aLbl = UiMetrics.LabelColumnWidth(audioLabels, 78, 128);
                double aSubLbl = UiMetrics.LabelColumnWidth(audioSubLabels, 56, 108);
                double aCol1 = UiMetrics.ComboColumnWidth(Cmd.AudioEncoders.Concat(new[] { "原样", "44100", "48000", "96000" }), 140, 200);
                double aBr = UiMetrics.ComboColumnWidth(new[] { "64", "96", "128", "160", "192", "256", "320" }, 96, 136);
                double aCh = UiMetrics.ComboColumnWidth(audioChannels, 120, 180);
                AssertFitsAll(aLbl, audioLabels, UiMetrics.LabelPadding, "EN Audio labels");
                AssertFitsAll(aSubLbl, audioSubLabels, UiMetrics.LabelPadding, "EN Audio subLabels");
                AssertFitsAll(aCol1, Cmd.AudioEncoders.Concat(new[] { "原样", "44100", "48000", "96000" }), UiMetrics.ComboChrome, "EN Audio col1");
                AssertFitsAll(aCh, audioChannels, UiMetrics.ComboChrome, "EN Audio channels");
                double aParamsRow = aLbl + 8 + aCol1 + 8 + aSubLbl + 8 + aCh + 8 + 220;
                Assert(aParamsRow <= 788, $"EN Audio params row ({aParamsRow}px) exceeds default 788px card width");

                double cLbl = UiMetrics.LabelColumnWidth(commonLabels, 68, 124);
                double cFit = UiMetrics.ComboColumnWidth(commonFit, 170, 240);
                double cClip = UiMetrics.ComboColumnWidth(commonClip, 220, 280);
                double cRot = UiMetrics.ComboColumnWidth(commonRot, 140, 200);
                AssertFitsAll(cLbl, commonLabels, UiMetrics.LabelPadding, "EN Common labels");
                AssertFitsAll(cFit, commonFit, UiMetrics.ComboChrome, "EN Common picFit");
                AssertFitsAll(cClip, commonClip, UiMetrics.ComboChrome, "EN Common clipMode");
                AssertFitsAll(cRot, commonRot, UiMetrics.ComboChrome, "EN Common rotMode");

                double mLbl = UiMetrics.LabelColumnWidth(muxLabels, 68, 124);
                double mBatch = UiMetrics.ComboColumnWidth(muxAudioPolicies.Concat(Cmd.RemuxContainers), 148, 220);
                AssertFitsAll(mLbl, muxLabels, UiMetrics.LabelPadding, "EN Mux labels");
                AssertFitsAll(mBatch, muxAudioPolicies.Concat(Cmd.RemuxContainers), UiMetrics.ComboChrome, "EN Mux batch combos");
                double mBatchRow = mLbl + 8 + mBatch + 8 + 16 + 8 + mLbl + 8 + mBatch;
                Assert(mBatchRow <= 788, $"EN Mux batch row ({mBatchRow}px) exceeds default 788px card width");

                double avsChk = UiMetrics.CheckBoxColumnWidth(avsChks, 140, 220);
                double avsWm = UiMetrics.ComboColumnWidth(avsWmPos, 90, 176);
                double avsMode = UiMetrics.ComboColumnWidth(avsModes, 200, 260);
                AssertFitsAll(avsChk, avsChks, UiMetrics.CheckBoxChrome, "EN Avs checkboxes");
                AssertFitsAll(avsWm, avsWmPos, UiMetrics.ComboChrome, "EN Avs watermark position");
                AssertFitsAll(avsMode, avsModes, UiMetrics.ComboChrome, "EN Avs script mode");

                double sApp = UiMetrics.ComboColumnWidth(settingsAppearance, 168, 232);
                double sPerf = UiMetrics.ComboColumnWidth(settingsPerf, 136, 200);
                double sPost = UiMetrics.ComboColumnWidth(settingsPost, 220, 280);
                AssertFitsAll(sApp, settingsAppearance, UiMetrics.ComboChrome, "EN Settings appearance");
                AssertFitsAll(sPerf, settingsPerf, UiMetrics.ComboChrome, "EN Settings perf");
                AssertFitsAll(sPost, settingsPost, UiMetrics.ComboChrome, "EN Settings post-action");

                double miKey = UiMetrics.LabelColumnWidth(mediaInfoKeys, 98, 168, UiMetrics.HintFontSize);
                AssertFitsAll(miKey, mediaInfoKeys, UiMetrics.LabelPadding, "EN MediaInfo keys", UiMetrics.HintFontSize);
            }
            finally
            {
                L.SetLanguage(L.Chinese);
            }
        });

        Console.WriteLine($"-------------------------------");
        Console.WriteLine($"Total: {_passed + _failed}, Passed: {_passed}, Failed: {_failed}");
        return _failed == 0 ? 0 : 1;
    }
}
