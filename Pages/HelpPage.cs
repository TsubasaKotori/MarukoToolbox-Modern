using System;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarukoToolbox.Pages;

/// <summary>Structured bilingual Help, live System & Hardware Diagnostics, and original MarukoToolbox credits.</summary>
public sealed class HelpPage : UserControl
{
    private readonly TextBlock _diagText = new()
    {
        FontFamily = S.MonoFont,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
    };

    public HelpPage()
    {
        var guideText = L.IsEnglish
            ? "• Video: Full FFmpeg primary core (x264/x265/SVT-AV1/VP9 + NVENC/QSV/AMF auto-probed) with optional HandBrake engine (HandBrakeCLI or lazy libhb). Supports presets, target file size, multi-track audio/subtitle, HDR→SDR, auto-crop, and unified queue batching.\n" +
              "• Audio: AAC / Opus / MP3 / FLAC / ALAC / WAV with automatic output extension, EBU R128 loudness normalization, and smart merge.\n" +
              "• Utilities: Image+Audio (OnePic), Visual Trim with preview frames (lossless or frame-accurate), 0-second Lossless Metadata Rotate, palette-optimized GIF/WebP export, and Quick Shrink to MB.\n" +
              "• Mux: Unified multi-track MP4/MKV/MOV/WebM muxer (language, title, delay, default track, optional MKVToolNix) + batch container remux.\n" +
              "• Extract: Drop any media file to inspect every video, audio, subtitle, attachment, and chapter track and extract losslessly.\n" +
              "• Filters: Zero-dependency FFmpeg Filtergraph workshop with live Before/After frame preview, plus VapourSynth (.vpy) and AviSynth+ (.avs) script generators.\n" +
              "• MediaInfo: Spec badges, full stream details, optional MediaInfo.dll native report, plain/Markdown export, and one-click send to Video/Extract/Trim."
            : "• 视频：默认采用全功能 FFmpeg 进程隔离核心（x264 / x265 / SVT-AV1 / VP9 及真机探活的 NVENC / QSV / AMF 硬件编码），同时保留可选 HandBrake 引擎（HandBrakeCLI 或按需懒加载 libhb）。支持方案预设、目标体积自动算码率、多音轨/字幕选择、HDR→SDR 色调映射、黑边自动检测与统一队列批处理。\n" +
              "• 音频：支持 AAC / Opus / MP3 / FLAC / ALAC / WAV，自动匹配扩展名，内置 EBU R128 响度标准化与智能合并（同编码无损拼接、混格式自动转码拼接）。\n" +
              "• 常用：经典一图流（支持时长上限与等比适配）、可视化滑块快剪（起止帧预览 + 无损/重编码双模式）、0 秒无损元数据旋转、高画质 GIF/WebP 动图与一键压体积。\n" +
              "• 封装：统一多轨混流工作台（支持多音轨、多字幕、语言/标题/偏移/默认轨及可选 MKVToolNix）+ 批量无损换封装。\n" +
              "• 抽取：拖入即自动列出所有视频/音频/字幕/字体附件/章节轨道，勾选一键无损直出。\n" +
              "• 滤镜/脚本：默认零依赖 FFmpeg 可视化滤镜工坊（内置原图/滤镜后单帧对比预览、一键发送到视频页），并兼容 VapourSynth (.vpy) 与现代 AviSynth+ (.avs)。\n" +
              "• MediaInfo：顶部规格徽章、完整流详情、可选原生 MediaInfo.dll 报告、纯文本/Markdown 复制与跨页一键发送。";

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
            await Encoders.ScanAsync(force: true);
            RefreshDiagnostics();
            rescanBtn.IsEnabled = true;
        };

        var creditsText = L.IsEnglish
            ? "MarukoToolbox Modern is an independent WinUI 3 community remake inspired by the classic 小丸工具箱.\n" +
              "Special thanks to original author Maruko (小丸) and original developers LuneSeeker (月儿) & free077go (小⑦).\n" +
              "Licensed under GPLv2 (includes optional HandBrake 1.11.2 libhb; see LICENSE and CREDITS.md for full attributions)."
            : "小丸工具箱 Modern 是独立的 WinUI 3 社区重制版，保留经典小丸工具箱的多标签轻量工作流模式。\n" +
              "衷心感谢小丸工具箱原版作者 Maruko（小丸）与原版团队 LuneSeeker（月儿）、free077go（小⑦）以及 FFmpeg / HandBrake / MKVToolNix / MediaInfo 开源社区。\n" +
              "仓库随附可选 HandBrake 1.11.2 libhb 组件，整体按 GPLv2 分发；完整致谢与第三方许可见根目录 CREDITS.md 与 LICENSE。";

        var creditsTb = new TextBlock
        {
            Text = creditsText,
            FontFamily = S.UiFont,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 21,
            IsTextSelectionEnabled = true,
        };

        var homeBtn = Ui.Btn("原版官网", 100);
        homeBtn.Click += (_, _) => { try { Runner.OpenWithShell("https://maruko.appinn.me/"); } catch { } };
        var openDataBtn = Ui.Btn("打开数据目录", 116);
        openDataBtn.Click += (_, _) => { try { Runner.OpenWithShell(AppPaths.DataDir); } catch { } };

        Content = Ui.Page(
            Ui.Group("快速上手", guideTb),
            Ui.Group("本机组件与硬件能力", Ui.VStack(8, _diagText, rescanBtn)),
            Ui.Group("致谢与开源许可", Ui.VStack(8, creditsTb, Ui.HStack(8, homeBtn, openDataBtn))));

        RefreshDiagnostics();
        Encoders.CapabilitiesUpdated += OnCapsUpdated;
        Unloaded += (_, _) => Encoders.CapabilitiesUpdated -= OnCapsUpdated;
    }

    private void OnCapsUpdated(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(RefreshDiagnostics);

    private void RefreshDiagnostics()
    {
        string Flag(bool ok, string path) => ok ? $"OK  ({path})" : L.T("未安装");
        _diagText.Text =
            $"FFmpeg       : {(Tools.HasFfmpeg ? (string.IsNullOrEmpty(Encoders.FfmpegVersion) ? Tools.Ffmpeg : Encoders.FfmpegVersion) : L.T("未安装"))}\n" +
            $"FFprobe      : {Flag(Tools.HasFfprobe, Tools.Ffprobe)}\n" +
            $"Player       : {Flag(!string.IsNullOrEmpty(Tools.Player), Tools.Player)}\n" +
            $"MKVToolNix   : {Flag(Tools.HasMkvMerge, Tools.MkvMerge)}\n" +
            $"HandBrakeCLI : {Flag(Tools.HasHandBrakeCli, Tools.HandBrakeCli)}\n" +
            $"HandBrake DLL: {(HbCore.Available ? (HbCore.IsLoaded ? "Loaded (lazy)" : "Available (not loaded — 0 MB RAM)") : "Absent")}\n" +
            $"MediaInfo.dll: {Flag(Tools.HasMediaInfoDll, Tools.MediaInfoDll)}\n" +
            $"GPU Encoders : {Encoders.HardwareSummary()}";
    }
}
