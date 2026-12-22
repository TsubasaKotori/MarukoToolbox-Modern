using System;
using System.IO;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarukoToolbox.Pages;

public sealed class ExtractPage : UserControl
{
    private readonly PathRow _any = new("视频");
    private readonly PathRow _flv = new("视频");
    private readonly PathRow _mkv = new("视频");
    private readonly TextBlock _info = Ui.Hint("抽取的视频或音频在原视频目录下。");

    public ExtractPage()
    {
        _any.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.MediaFilters);
            if (p != null) _any.Text = p;
        };
        _flv.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(new[] { ".flv", ".mp4", ".mkv", ".ts" });
            if (p != null) _flv.Text = p;
        };
        _mkv.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(new[] { ".mkv", ".mp4", ".ts", ".mka" });
            if (p != null) _mkv.Text = p;
        };

        var anyButtons = Ui.VStack(4,
            Ui.HStack(6,
                Btn("抽取音频1", () => ExtractAudio(_any.Text, 0)),
                Btn("抽取音频2", () => ExtractAudio(_any.Text, 1)),
                Btn("抽取音频3", () => ExtractAudio(_any.Text, 2)),
                Btn("抽取视频", () => ExtractVideo(_any.Text, 0))),
            _info);

        var flvButtons = Ui.HStack(6,
            Btn("抽取音频", () => ExtractAudio(_flv.Text, 0)),
            Btn("抽取视频", () => ExtractVideo(_flv.Text, 0)));

        var thirdParty = Ui.Btn("使用第三方工具抽取", 190);
        thirdParty.Click += (_, _) => { _ = Ui.ShowDialog("提示",
            "第三方 MKV 抽取需要 mkvextract（MKVToolNix）。新版工具箱直接使用 ffmpeg 完成抽取，请用右侧轨道按钮。"); };

        var mkvButtons = Ui.VStack(4,
            Ui.HStack(6, thirdParty),
            Ui.HStack(6,
                Btn("抽取轨道1", () => ExtractTrack(_mkv.Text, 1)),
                Btn("抽取轨道2", () => ExtractTrack(_mkv.Text, 2)),
                Btn("抽取轨道3", () => ExtractTrack(_mkv.Text, 3)),
                Btn("抽取轨道4", () => ExtractTrack(_mkv.Text, 4)),
                Btn("抽取轨道0", () => ExtractTrack(_mkv.Text, 0))));

        Content = Ui.Page(
            Ui.Group("所有格式", new StackPanel { Spacing = 4, Children = { _any, anyButtons } }),
            Ui.Group("FLV", new StackPanel { Spacing = 4, Children = { _flv, flvButtons } }),
            Ui.Group("MKV", new StackPanel { Spacing = 4, Children = { _mkv, mkvButtons } }));
    }

    private static Button Btn(string text, Action onClick)
    {
        var b = Ui.Btn(text, 110);
        b.Click += (_, _) => onClick();
        return b;
    }

    private static string AudioExt(string codec) => codec switch
    {
        "aac" => ".aac",
        "mp3" => ".mp3",
        "flac" => ".flac",
        "alac" => ".m4a",
        "ac3" => ".ac3",
        "dts" => ".dts",
        "opus" => ".opus",
        "vorbis" => ".ogg",
        _ => ".aac",
    };

    private void ExtractAudio(string file, int index)
    {
        if (Ui.WarnIfInvalid(file, "视频")) return;
        var dir = Path.GetDirectoryName(file) ?? "";
        var name = Path.GetFileNameWithoutExtension(file);
        var ext = ".aac";
        var mi = Ff.ProbeAsync(file).GetAwaiter().GetResult();
        if (mi != null && mi.Audios.Count > index) ext = AudioExt(mi.Audios[index].Codec);
        var output = Cmd.UniquePath(Path.Combine(dir, $"{name}_audio_index{index}{ext}"));
        Run(Cmd.Extract(file, 'a', index, output), output);
    }

    private void ExtractVideo(string file, int index)
    {
        if (Ui.WarnIfInvalid(file, "视频")) return;
        var dir = Path.GetDirectoryName(file) ?? "";
        var name = Path.GetFileNameWithoutExtension(file);
        var ext = Path.GetExtension(file);
        if (string.IsNullOrEmpty(ext)) ext = ".mp4";
        var output = Cmd.UniquePath(Path.Combine(dir, $"{name}_video_index{index}{ext}"));
        Run(Cmd.Extract(file, 'v', index, output), output);
    }

    private void ExtractTrack(string file, int index)
    {
        if (Ui.WarnIfInvalid(file, "视频")) return;
        var dir = Path.GetDirectoryName(file) ?? "";
        var name = Path.GetFileNameWithoutExtension(file);
        var output = Cmd.UniquePath(Path.Combine(dir, $"{name}_抽取流Index{index}.mkv"));
        Run(Cmd.Extract(file, 't', index, output), output);
    }

    private async void Run(System.Collections.Generic.List<string> args, string output)
    {
        _info.Text = "正在抽取…";
        var ok = await Job.RunAsync("抽取", async ctx => await ctx.RunAsync(args));
        _info.Text = ok ? "抽取完成：" + output : "抽取失败";
    }
}
