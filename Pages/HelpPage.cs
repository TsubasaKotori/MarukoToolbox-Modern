using System;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarukoToolbox.Pages;

/// <summary>Structured bilingual Help, live System & Hardware Diagnostics, and original MarukoToolbox credits.</summary>
public sealed class HelpPage : UserControl
{
    private readonly TextBlock _diagText = Ui.Tabular(new TextBlock
    {
        FontFamily = S.MonoFont,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
    });

    public HelpPage()
    {
        var guideText = L.IsEnglish
            ? "• Video: isolated FFmpeg core (x264/x265/SVT-AV1/VP9 + auto-probed NVENC/QSV/AMF), plus an optional out-of-process HandBrakeCLI engine downloaded on demand in Settings → Components. Supports presets, target file size, multi-track audio/subtitle, HDR→SDR, auto-crop, and batch mode.\n" +
              "• Audio: AAC / Opus / MP3 / FLAC / ALAC / WAV with automatic output extension, EBU R128 loudness normalization, and merge.\n" +
              "• Utilities: Image + Audio, Visual Trim with frame previews, Lossless Metadata Rotate, palette-optimized GIF/WebP export.\n" +
              "• Mux: Multi-track MP4/MKV/MOV/WebM muxer (language, title, delay, default track, optional MKVToolNix) and batch remux.\n" +
              "• Extract: Drop any media file to inspect and losslessly extract video, audio, subtitle, attachment, and chapter streams.\n" +
              "• Filters: FFmpeg filtergraph editor with Before/After frame preview, plus VapourSynth (.vpy) and AviSynth+ (.avs) script output.\n" +
              "• MediaInfo: Stream summary, detailed track tables, optional MediaInfo.dll report, plain/Markdown export, and cross-page handoff."
            : "• 视频：默认采用 FFmpeg 独立进程核心（x264 / x265 / SVT-AV1 / VP9 及本机可用 NVENC / QSV / AMF 硬件编码）；也可在设置 → 组件中心按需下载 HandBrakeCLI，并在视频页把「压制引擎」切换为 HandBrake 使用可选引擎。支持预设方案、目标大小算码率、多音轨/字幕、HDR→SDR、黑边检测与单文件/批量模式切换。\n" +
              "• 音频：支持 AAC / Opus / MP3 / FLAC / ALAC / WAV，自动匹配扩展名，提供 EBU R128 响度标准化与音频合并。\n" +
              "• 常用：一图流、带起止帧预览的快速截取、无损元数据旋转、调色板优化 GIF/WebP 导出。\n" +
              "• 封装：多轨混流（支持语言、标题、延迟、默认轨及可选 MKVToolNix）与批量无损换封装。\n" +
              "• 抽取：拖入媒体文件后列出全部视频、音频、字幕、附件与章节轨道，勾选即可无损抽取。\n" +
              "• 滤镜/脚本：默认生成 FFmpeg 滤镜链，支持原图/滤镜后单帧对比预览与发送至视频页，同时支持 VapourSynth (.vpy) 与 AviSynth+ (.avs)。\n" +
              "• MediaInfo：顶部规格摘要、分流参数表、可选原生 MediaInfo.dll 报告、纯文本/Markdown 导出与跨页发送。";

        var guideTb = new TextBlock
        {
            Text = guideText,
            FontFamily = S.UiFont,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 22,
            IsTextSelectionEnabled = true,
        };

        var rescanBtn = Ui.Btn("重新检测硬件", 116);
        rescanBtn.Click += async (_, _) =>
        {
            rescanBtn.IsEnabled = false;
            try
            {
                await Encoders.ScanAsync(force: true);
                RefreshDiagnostics();
            }
            catch { }
            finally { rescanBtn.IsEnabled = true; }
        };

        var creditsText = L.IsEnglish
            ? "MarukoToolbox Modern is an independent WinUI 3 community remake inspired by the classic 小丸工具箱.\n" +
              "Special thanks to original author Maruko (小丸) and original developers LuneSeeker (月儿) & free077go (小⑦); optional component sources include HandBrakeCLI (HandBrake, GPLv2-or-later) and MKVToolNix.\n" +
              "Licensed under GNU GPL v3.0 (see LICENSE and CREDITS.md for full attributions and third-party licenses)."
            : "小丸工具箱 Modern 是独立的 WinUI 3 社区重制版，保留经典小丸工具箱的多标签轻量工作流模式。\n" +
              "衷心感谢小丸工具箱原版作者 Maruko（小丸）与原版团队 LuneSeeker（月儿）、free077go（小⑦）以及 FFmpeg / MKVToolNix / MediaInfo / HandBrake 开源社区。\n" +
              "本项目整体按 GNU GPL v3.0 分发；完整致谢与第三方许可见根目录 CREDITS.md 与 LICENSE。";

        var creditsTb = new TextBlock
        {
            Text = creditsText,
            FontFamily = S.UiFont,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 21,
            IsTextSelectionEnabled = true,
        };

        var devIntroTb = new TextBlock
        {
            Text = L.T("小丸工具箱 Modern 由以下两位开发者共同开发与维护："),
            FontFamily = S.UiFont,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 21,
            IsTextSelectionEnabled = true,
        };

        Button GitHubBtn(string handle, double width)
        {
            var btn = Ui.Btn("GitHub · " + handle, width);
            btn.Click += (_, _) => { try { Runner.OpenWithShell("https://github.com/" + handle); } catch { } };
            return btn;
        }

        var devRow = Ui.HStack(8, GitHubBtn("TsubasaKotori", 190), GitHubBtn("bisshadow", 190));

        var homeBtn = Ui.Btn("原版官网", 100);
        homeBtn.Click += (_, _) => { try { Runner.OpenWithShell("https://maruko.appinn.me/"); } catch { } };
        var openDataBtn = Ui.Btn("打开数据目录", 116);
        openDataBtn.Click += (_, _) => { try { Runner.OpenFolder(AppPaths.DataDir); } catch { } };

        Content = Ui.Page(
            Ui.Group("快速上手", guideTb),
            Ui.Group("本机组件与硬件能力", Ui.VStack(8, _diagText, rescanBtn)),
            Ui.Group("开发者", Ui.VStack(8, devIntroTb, devRow)),
            Ui.Group("致谢与开源许可", Ui.VStack(8, creditsTb, Ui.HStack(8, homeBtn, openDataBtn))));

        RefreshDiagnostics();
        SubscribeEvents();
        Loaded += (_, _) => { SubscribeEvents(); RefreshDiagnostics(); };
        Unloaded += (_, _) => UnsubscribeEvents();
    }

    private bool _subscribed;

    private void SubscribeEvents()
    {
        if (_subscribed) return;
        _subscribed = true;
        Encoders.CapabilitiesUpdated += OnCapsUpdated;
    }

    private void UnsubscribeEvents()
    {
        if (!_subscribed) return;
        _subscribed = false;
        Encoders.CapabilitiesUpdated -= OnCapsUpdated;
    }

    private void OnCapsUpdated(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(RefreshDiagnostics);

    private void RefreshDiagnostics()
    {
        string Flag(bool ok, string path) => ok ? $"OK  ({path})" : L.T("未安装");
        var text =
            $"FFmpeg       : {(Tools.HasFfmpeg ? (string.IsNullOrEmpty(Encoders.FfmpegVersion) ? Tools.Ffmpeg : Encoders.FfmpegVersion) : L.T("未安装"))}\n" +
            $"FFprobe      : {Flag(Tools.HasFfprobe, Tools.Ffprobe)}\n" +
            $"Player       : {Flag(Tools.HasPlayer, Tools.Player)}\n" +
            $"MKVToolNix   : {Flag(Tools.HasMkvMerge, Tools.MkvMerge)}\n" +
            $"HandBrakeCLI : {Flag(Tools.HasHandBrakeCli, Tools.HandBrakeCli)}\n" +
            $"MediaInfo.dll: {Flag(Tools.HasMediaInfoDll, Tools.MediaInfoDll)}\n" +
            $"GPU Encoders : {Encoders.HardwareSummary()}";
        var perf = PerfTrace.Describe();
        if (perf.Length > 0) text += $"\n{L.T("首帧基线")}    : {perf}";
        _diagText.Text = text;
    }
}
