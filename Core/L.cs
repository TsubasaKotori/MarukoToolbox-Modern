using System;
using System.Collections.Generic;

namespace MarukoToolbox.Core;

/// <summary>
/// Tiny runtime localiser. The UI is authored in Chinese; every user-visible string goes
/// through <see cref="T(string)"/> which swaps it for the English entry when the UI language
/// is English. Unknown strings fall back to Chinese, so adding a translation never breaks a page.
/// </summary>
public static class L
{
    public const string Chinese = "简体中文";
    public const string English = "English";

    public static bool IsEnglish { get; private set; }

    public static void SetLanguage(string? language) => IsEnglish = language == English;

    public static string T(string zh) =>
        !IsEnglish ? zh : Map.TryGetValue(zh, out var en) ? en : zh;

    public static string T(string zh, string en) => IsEnglish ? en : zh;

    private static readonly Dictionary<string, string> Map = new()
    {
        // ---- window / navigation ----
        ["小丸工具箱 Modern"] = "Maruko Toolbox Modern",
        ["视频"] = "Video",
        ["音频"] = "Audio",
        ["常用"] = "Utilities",
        ["封装"] = "Mux",
        ["抽取"] = "Extract",
        ["AVS"] = "AVS",
        ["MediaInfo"] = "MediaInfo",
        ["设置"] = "Settings",
        ["帮助"] = "Help",

        // ---- shared ----
        ["文件"] = "File",
        ["文件信息"] = "File info",
        ["输入"] = "Input",
        ["输出"] = "Output",
        ["字幕"] = "Subtitle",
        ["图片"] = "Image",
        ["选择视频"] = "Choose",
        ["选择视频文件（也可以直接拖进窗口）"] = "Pick a video file (or drop it here)",
        ["留空则输出到源文件同目录"] = "Leave empty to write next to the source",
        ["可选：外挂字幕 .ass / .srt / .ssa"] = "Optional external subtitle .ass / .srt / .ssa",
        ["浏览"] = "Browse",
        ["添加"] = "Add",
        ["删除"] = "Remove",
        ["清空"] = "Clear",
        ["取消"] = "Cancel",
        ["关闭"] = "Close",
        ["确定"] = "OK",
        ["保存设置"] = "Save settings",
        ["还原默认设置"] = "Restore defaults",
        ["查看日志"] = "View log",
        ["删除日志"] = "Delete log",
        ["打开日志"] = "Open log",
        ["复制信息"] = "Copy info",
        ["播放视频"] = "Play",
        ["请选择"] = "Please choose",
        ["提示"] = "Notice",
        ["警告"] = "Warning",
        ["失败"] = "Failed",
        ["成功"] = "Done",
        ["未找到"] = "Not found",
        ["无法"] = "Cannot",
        ["忽略"] = "Ignored",
        ["次"] = "times",
        ["秒"] = "s",

        // ---- video page ----
        ["视频编码"] = "Video encoding",
        ["编码器"] = "Encoder",
        ["速度"] = "Speed",
        ["容器"] = "Container",
        ["帧率"] = "Frame rate",
        ["常用帧率"] = "Common rates",
        ["整数帧率"] = "Integer",
        ["分数帧率"] = "Fraction",
        ["保持原帧率"] = "Keep source",
        ["分辨率"] = "Resolution",
        ["宽度"] = "Width",
        ["高度"] = "Height",
        ["保持比例"] = "Lock ratio",
        ["保持原分辨率"] = "Keep size",
        ["码率控制"] = "Rate control",
        ["CRF"] = "CRF",
        ["目标码率"] = "Target bitrate",
        ["平均码率（kbps）"] = "Average bitrate (kbps)",
        ["2Pass 双遍"] = "2-pass",
        ["自定义"] = "Custom",
        ["音频处理"] = "Audio handling",
        ["复制音频流"] = "Copy audio",
        ["压制音频 (AAC)"] = "Encode audio (AAC)",
        ["无音频流"] = "No audio",
        ["音频参数"] = "Audio settings",
        ["音频码率"] = "Audio bitrate",
        ["范围与字幕"] = "Range & subtitle",
        ["起始帧"] = "Start frame",
        ["结束帧"] = "End frame",
        ["编码帧数"] = "Frame count",
        ["不内嵌"] = "None",
        ["软字幕（可选轨）"] = "Soft subtitle (track)",
        ["烧录进画面"] = "Burn into video",
        ["开始压制"] = "Start",
        ["批量压制"] = "Batch encode",
        ["单文件"] = "Single file",
        ["批量处理"] = "Batch",
        ["批量模式"] = "Batch mode",
        ["输出目录"] = "Output dir",
        ["内嵌字幕"] = "Embed subtitles",
        ["把视频拖到这里即可加入列表"] = "Drop videos here to add them",
        ["把视频拖到这里即可加入列表，或点击右侧「添加」"] = "Drop videos here, or click “Add” on the right",
        ["选择要压制的视频；可切换「单文件」或「批量处理」模式。"] = "Choose videos to encode; switch between Single file and Batch mode.",
        ["批量压制时自动匹配与视频同名的 .ass / .srt / .ssa 字幕（嵌入方式跟随下方「范围与字幕 → 字幕」设置）。"] =
            "Automatically match .ass / .srt / .ssa subtitles with the same filename in batch mode (uses the Subtitle setting below).",
        ["单文件模式下外挂字幕在「文件 → 字幕」选择；批量模式下勾选「内嵌字幕」会自动使用同名外挂字幕；软字幕需要 mkv 容器。"] =
            "In single-file mode pick a subtitle under File → Subtitle; in batch mode check “Embed subtitles” to match same-name subtitles; soft subtitles require mkv.",
        ["把文件拖进列表即可（也支持整页拖放）；字幕与视频同名时自动使用。"] =
            "Drop files into the list (or anywhere on the page); matching subtitles are picked up automatically.",
        ["批量列表是空的：先把视频拖进列表，或点「添加」。"] =
            "The batch list is empty — drop videos in, or pick them with “Browse”.",
        ["列表里的文件都不存在或已被移动。"] = "None of the listed files exist any more.",
        ["上下拖动调整列表高度"] = "Drag to resize the list",
        ["只有选择「压制音频 (AAC)」时才重新编码；编码码率在「音频」页设置。"] =
            "Audio is re-encoded only with “Encode audio (AAC)”; the bitrate is set on the Audio page.",
        ["起始帧 0 表示从片头开始；编码帧数 0 表示一直编到结尾。"] =
            "Start frame 0 means from the beginning; frame count 0 means until the end.",
        ["外挂字幕在「文件 → 字幕」里选择；软字幕需要 mkv 容器。"] =
            "Pick an external subtitle under File → Subtitle; soft subtitles need an mkv container.",
        ["速度越慢压缩率越高，NVENC 显卡可走硬件编码更快。\nCRF：数值越小越清晰（x264/x265 常用 18–28，AV1 常用 20–35）。"] =
            "Slower presets compress better; NVENC runs on the GPU.\nCRF: lower is better quality (18–28 for x264/x265, 20–35 for AV1).",
        ["码率控制三选一：CRF 恒定质量 / 平均码率按体积 / 2Pass 双遍更准。"] =
            "Pick one: CRF for constant quality, average bitrate for a target size, 2-pass for accuracy.",
        ["还没有选择视频"] = "No video selected",
        ["读取媒体信息…"] = "Reading media info…",
        ["正在准备…"] = "Preparing…",
        ["正在抽取…"] = "Extracting…",
        ["正在停止…"] = "Stopping…",
        ["正在取消…"] = "Cancelling…",
        ["已取消"] = "Cancelled",
        ["压制完成："] = "Finished: ",
        ["批量压制："] = "Batch: ",
        ["完成："] = "Done: ",
        ["失败："] = "Failed: ",
        ["剩余 "] = "left ",
        ["帧"] = "frames",
        ["正在渲染 "] = "Encoding ",

        // ---- audio page ----
        ["音频压制"] = "Audio conversion",
        ["音频编码器"] = "Audio encoder",
        ["码率"] = "Bitrate",
        ["自定义编码参数，例如 -c:a libopus -b:a 96k"] =
            "Custom arguments, e.g. -c:a libopus -b:a 96k",
        ["合并音频"] = "Concat",
        ["压制"] = "Encode",
        ["请至少添加两个文件（列表顺序即拼接顺序）"] =
            "Add at least two files (list order is the concatenation order)",

        // ---- utilities page ----
        ["一图流"] = "One image + audio",
        ["一图流压制"] = "Render one-image video",
        ["时间"] = "Duration",
        ["复制音频"] = "Copy audio",
        ["其他"] = "Others",
        ["截取"] = "Clip",
        ["起始时刻"] = "Start time",
        ["结束时刻"] = "End time",
        ["旋转"] = "Rotate",
        ["顺时针90度"] = "90° clockwise",
        ["逆时针90度"] = "90° counter-clockwise",
        ["180度"] = "180°",
        ["水平翻转"] = "Flip horizontal",
        ["垂直翻转"] = "Flip vertical",
        ["时间格式应为 00:00:00，且结束时刻大于起始时刻"] =
            "Use hh:mm:ss, and the end must be after the start",
        ["输出文件无法写入（权限不足）。请换一个可写目录，或直接用资源管理器双击运行本程序后再压制。"] =
            "Cannot write the output file (permission denied). Choose a writable folder, or launch the app by double-clicking it in File Explorer.",
        ["输出文件不能与输入文件相同"] = "Output must differ from input",

        // ---- mux page ----
        ["合并为MP4"] = "Mux to MP4",
        ["合并为MKV"] = "Mux to MKV",
        ["封装转换"] = "Container conversion",
        ["合并"] = "Mux",
        ["替换音频"] = "Replace",
        ["输出格式"] = "Format",
        ["AAC编码器"] = "AAC",
        ["无损复制"] = "Copy (lossless)",
        ["封装转换：转换为 flv 时源视频须为 H.264，音频须为 AAC/MP3。输出到原文件目录。"] =
            "FLV output requires H.264 video and AAC/MP3 audio. Files are written next to the source.",

        // ---- extract page ----
        ["所有格式"] = "Any format",
        ["抽取音频1"] = "Audio 1",
        ["抽取音频2"] = "Audio 2",
        ["抽取音频3"] = "Audio 3",
        ["抽取视频"] = "Video track",
        ["抽取音频"] = "Audio track",
        ["抽取轨道0"] = "Track 0",
        ["抽取轨道1"] = "Track 1",
        ["抽取轨道2"] = "Track 2",
        ["抽取轨道3"] = "Track 3",
        ["抽取轨道4"] = "Track 4",
        ["使用第三方工具抽取"] = "Extract with external tool",
        ["抽取的视频或音频在原视频目录下。"] = "Extracted files are written next to the source video.",
        ["第三方 MKV 抽取需要 mkvextract（MKVToolNix）。新版工具箱直接使用 ffmpeg 完成抽取，请用右侧轨道按钮。"] =
            "External MKV extraction needs mkvextract (MKVToolNix). This build uses ffmpeg — use the track buttons instead.",

        // ---- AVS page ----
        ["AVS 滤镜"] = "AVS filters",
        ["脚本"] = "Script",
        ["可直接把 AviSynth 脚本粘贴到这里。"] = "You can paste an AviSynth script here.",
        ["保存AVS"] = "Save .avs",
        ["预览"] = "Preview",
        ["压制音频"] = "Mux audio",
        ["AVS 压制"] = "Encode",
        ["AVS 压制音频"] = "Encode with audio",
        ["外置滤镜"] = "External filter",
        ["插入"] = "Insert",
        ["Tweak"] = "Tweak",
        ["色度"] = "Hue",
        ["饱和度"] = "Saturation",
        ["亮度"] = "Brightness",
        ["对比度"] = "Contrast",
        ["Levels 亮度"] = "Levels",
        ["Sharpen 锐化"] = "Sharpen",
        ["Crop 裁剪"] = "Crop",
        ["AddBorders 黑边"] = "Add borders",
        ["Trim 截取"] = "Trim",
        ["Undot 降噪"] = "Undot",
        ["Undot() 减少色带"] = "Undot() — reduces banding",
        ["左"] = "Left",
        ["右"] = "Right",
        ["上"] = "Top",
        ["下"] = "Bottom",
        ["脚本为空"] = "The script is empty",
        ["失败（需要系统安装 AviSynth 才能读取 .avs）"] =
            "Failed (AviSynth must be installed to read .avs)",
        ["未找到预览播放器，请在设置页指定（需要能播放 .avs 的播放器，如 mpv / PotPlayer）。"] =
            "No preview player configured. Set one in Settings (mpv / PotPlayer can play .avs).",

        // ---- MediaInfo page ----
        ["把视频 / 音频文件拖进这个页面，或用右下角「选择视频」"] =
            "Drop a media file here, or use “Choose video”",
        ["正在读取媒体信息…"] = "Reading media info…",
        ["无法读取媒体信息（不是媒体文件，或 ffprobe 不可用）。"] =
            "Cannot read media info (not a media file, or ffprobe is unavailable).",
        ["已复制到剪贴板"] = "Copied to clipboard",
        ["请先选择一个文件"] = "Pick a file first",
        ["常规"] = "General",
        ["完整名称"] = "Complete name",
        ["封装格式"] = "Format",
        ["文件大小"] = "File size",
        ["时长"] = "Duration",
        ["总码率"] = "Overall bitrate",
        ["流数量"] = "Streams",
        ["编解码"] = "Codec",
        ["位率"] = "Bitrate",
        ["显示宽高比"] = "Display aspect ratio",
        ["像素格式"] = "Pixel format",
        ["位深"] = "Bit depth",
        ["总帧数"] = "Frame count",
        ["采样率"] = "Sample rate",
        ["声道数"] = "Channels",
        ["语言"] = "Language",
        ["标题"] = "Title",
        ["文件路径："] = "Path: ",

        // ---- settings page ----
        ["界面设置"] = "Interface",
        ["界面语言"] = "Language",
        ["外观"] = "Theme",
        ["跟随系统"] = "System",
        ["浅色"] = "Light",
        ["深色"] = "Dark",
        ["切换后立即生效"] = "Applies immediately",
        ["预览播放器"] = "Preview player",
        ["跟随系统设置自动切换浅色/深色"] = "Follow the Windows light/dark setting",
        ["显示启动画面"] = "Show splash screen",
        ["托盘模式"] = "Tray mode",
        ["x264设置"] = "x264",
        ["x264优先级"] = "Priority",
        ["x264线程"] = "Threads",
        ["0 为自动"] = "0 = auto",
        ["普通"] = "Normal",
        ["低"] = "Low",
        ["高"] = "High",
        ["实时"] = "Realtime",
        ["功能设置"] = "Features",
        ["退出程序时删除所有临时文件"] = "Delete temp files on exit",
        ["检查更新"] = "Check for updates",
        ["启用x265"] = "Enable x265",
        ["压制完成自动关机"] = "Shut down when done",
        ["批量压制失败重试"] = "Retry failed batch items",
        ["0 = 不重试，直接跳过该文件继续下一个"] = "0 = skip the file and continue",
        ["自定义命令行参数会覆盖内置参数，但界面上设置的参数依然生效。"] =
            "Custom arguments override the built-in ones; the UI settings still apply.",
        ["已保存。ffmpeg："] = "Saved. ffmpeg: ",
        ["已还原默认设置"] = "Defaults restored",
        ["日志已删除"] = "Log deleted",
        ["暂无日志"] = "No log yet",
        ["当前使用："] = "In use: ",
        ["未找到 ffmpeg，请在设置页指定路径。"] = "ffmpeg not found — set the path in Settings.",
        ["未找到播放器，可在设置页指定 ffplay 或 mpv 路径"] =
            "No player found. Set ffplay or mpv in Settings.",

        // ---- help page ----
        ["反馈与帮助请参考原版小丸工具箱文档。"] = "See the original Maruko Toolbox docs for more help.",
        ["发布日期"] = "Release date",
        ["软件主页"] = "Homepage",
        ["关于"] = "About",
        ["当前为本地构建版本，无自动更新。"] = "Local build — no automatic updates.",
        ["新文件生成在源文件目录"] = "Output goes next to the source file",

        // ---- job window ----
        ["渲染完成 · 用时 "] = "Finished in ",
        ["已取消（用时 "] = "Cancelled (",
        ["任务失败："] = "Task failed: ",
        ["日志文件："] = "Log: ",
        ["异常详情："] = "Details: ",
        ["输出文件无法写入（权限不足）"] = "Cannot write the output file (permission denied)",
        ["源文件无法读取，请确认文件没有被其它程序占用。"] =
            "The source file cannot be read — make sure no other program is using it.",
        ["没有生成输出文件。"] = "No output file was produced.",
        ["（没有错误描述）"] = " (no description)",
        ["未知错误"] = "Unknown error",
        ["权限"] = "Permission",
        ["取消任务"] = "Cancel",
        ["文件不可读"] = "File unreadable",
        ["退出"] = "Exit",
    };
}
