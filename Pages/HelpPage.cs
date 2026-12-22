using System;
using System.Diagnostics;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarukoToolbox.Pages;

public sealed class HelpPage : UserControl
{
    public const string HelpText = """
        小丸工具箱 Modern（MarukoToolboxModern）
        ==========================

        本版本是独立的 WinUI 3 社区重制版；感谢原版小丸工具箱的作者与贡献者。
        软件视频编码由进程内的 HandBrake（hb.dll）完成，NVENC、回退与其他媒体功能使用 ffmpeg / ffprobe。

        ●视频压制
        1. 在“视频”页选择视频，可再选择字幕文件（.ass/.srt/.ssa）。
        2. 选择编码器与码率控制：质量 RF、目标码率或 2Pass；勾选“保持原分辨率”则不改分辨率。
        3. 音频模式：复制音频流（无损，要求源音频为 AAC 等容器支持的格式）、压制音频（重新编码为 AAC）、无音频流。
        4. 起始帧 / 编码帧数：起始帧是开始编码的第一帧；编码帧数为 0 表示编码全部帧。
        5. 点击“压制”。批量压制支持拖放文件、自动匹配字幕与输出目录设置。

        ●音频压制
        输入任意视频或音频，可转换为 AAC / MP3 / FLAC / ALAC / WAV。列表支持合并（无损拼接）与批量压制。

        ●常用
        一图流：图片 + 音频生成视频，建议图片为 16:9 或 4:3。
        其他：截取（起始时刻/结束时刻）与旋转（Transpose）。

        ●封装
        合并为 MP4：视频流 + 音频流（可替换音频），可选 FPS 与 PAR。
        合并为 MKV：支持加入字幕轨。
        封装转换：批量把 mp4/flv/mkv/ts 等容器无损转换（可将源音频转为 AAC）。

        ●抽取
        从视频中抽取音频流或视频流，默认输出到原视频目录；MKV 可按轨道号抽取任意流。

        ●AVS
        勾选滤镜后生成 AviSynth 脚本，可保存 .avs 或用外置播放器预览。压制 .avs 需要系统安装 AviSynth。

        ●MediaInfo
        把文件拖到页面即可查看容器、码率、分辨率、帧率、音频与字幕信息。

        ---------------------------
        新版本说明
        - 不再依赖 x264.exe / mp4box.exe / neroAacEnc；软件视频编码使用内置 libhb，其余功能使用 ffmpeg。
        - 视频页的软件编码与硬件编码会按实现自动选择引擎；NVENC 与回退需要 ffmpeg。
        - 界面使用 WinUI 3，高 DPI 下按系统缩放清晰渲染。

        原版帮助中的 x264 压制参数：
        x264 --crf 24 --preset 8 -r 6 -b 6 -I infinite -i 1 --scenecut 60 -f 1:1 --qcomp 0.5 --psy-rd 0.3:0 --aq-mode 2 --aq-strength 0.8 --vf resize:768,432,,,,lanczos

        反馈与帮助请参考原版小丸工具箱文档。
        """;

    public HelpPage()
    {
        var text = Ui.MultiText(520);
        text.Text = HelpText;
        text.IsReadOnly = true;
        text.TextWrapping = TextWrapping.Wrap;
        text.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Microsoft YaHei UI");
        text.FontSize = 12;

        var date = Ui.Btn("发布日期", 96);
        date.Click += (_, _) => _ = Ui.ShowDialog("发布日期", "2016-10-23（原版）；WinUI 3 重制版：当前版本");
        var update = Ui.Btn("检查更新", 96);
        update.Click += (_, _) => _ = Ui.ShowDialog("检查更新", "当前为本地构建版本，无自动更新。");
        var home = Ui.Btn("软件主页", 96);
        home.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("https://maruko.appinn.me/") { UseShellExecute = true }); }
            catch (Exception ex) { Ui.ShowError(ex.Message); }
        };
        var about = Ui.Btn("关于", 96);
        about.Click += (_, _) => _ = Ui.ShowDialog("关于", "小丸工具箱 Modern（MarukoToolboxModern）\nWinUI 3 重制版，视频压制使用 HandBrake 的 libhb 引擎，其余功能使用 ffmpeg。");

        Content = Ui.Page(text, Ui.HStack(10, date, update, home, about));
    }
}
