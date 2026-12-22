using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarukoToolbox.Pages;

public sealed class MuxPage : UserControl
{
    private readonly PathRow _mp4Video = new("视频");
    private readonly PathRow _mp4Audio = new("音频");
    private readonly PathRow _mp4Out = new("输出");
    private readonly ComboBox _fps = Ui.Combo("auto", "23.976", "24", "25", "29.97", "30", "50", "59.94", "60");
    private readonly ComboBox _par = Ui.Combo("1:1", "4:3", "16:9");

    private readonly PathRow _mkvVideo = new("视频");
    private readonly PathRow _mkvAudio = new("音频");
    private readonly PathRow _mkvSub = new("字幕");
    private readonly PathRow _mkvOut = new("输出");

    private readonly ObservableCollection<string> _batch = new();
    private readonly ListView _batchList = Ui.List(220);
    private readonly ComboBox _aacEncoder = Ui.Combo("aac", "复制音频流");
    private readonly ComboBox _outFormat = Ui.Combo("mp4", "flv", "mkv", "ts", "mov");
    private readonly TextBlock _batchInfo = Ui.Hint("封装转换：转换为 flv 时源视频须为 H.264，音频须为 AAC/MP3。输出到原文件目录。");

    public MuxPage()
    {
        _mp4Video.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.MediaFilters);
            if (p != null) { _mp4Video.Text = p; SuggestMp4Out(); }
        };
        _mp4Audio.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.AudioFilters);
            if (p != null) { _mp4Audio.Text = p; SuggestMp4Out(); }
        };
        _mp4Out.Button.Click += async (_, _) =>
        {
            var p = await Pick.SaveAsync(BaseName(_mp4Video.Text) + "_mux", ".mp4");
            if (p != null) _mp4Out.Text = p;
        };

        var muxGo = Ui.AccentBtn("封装", 96);
        muxGo.HorizontalAlignment = HorizontalAlignment.Right;
        muxGo.Click += (_, _) => OnMux(false);
        var replaceAudio = Ui.Btn("替换音频", 96);
        replaceAudio.Click += (_, _) => OnReplaceAudio();

        var mp4Panel = new StackPanel { Spacing = 3 };
        mp4Panel.Children.Add(Ui.Row(6,
            (Ui.Px(40), Ui.Label("FPS")), (Ui.Px(110), _fps),
            (Ui.Px(40), Ui.Label("PAR")), (Ui.Px(100), _par),
            (Ui.Auto(), replaceAudio),
            (Ui.Star(), new Border()),
            (Ui.Auto(), muxGo)));

        var mkvPanel = new StackPanel { Spacing = 3 };
        var mkvGo = Ui.AccentBtn("封装", 96);
        mkvGo.HorizontalAlignment = HorizontalAlignment.Right;
        mkvGo.Click += (_, _) => OnMux(true);
        mkvPanel.Children.Add(Ui.Row(6, (Ui.Star(), new Border()), (Ui.Auto(), mkvGo)));

        _mkvVideo.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.MediaFilters);
            if (p != null) { _mkvVideo.Text = p; SuggestMkvOut(); }
        };
        _mkvAudio.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.AudioFilters);
            if (p != null) { _mkvAudio.Text = p; SuggestMkvOut(); }
        };
        _mkvSub.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.SubFilters);
            if (p != null) _mkvSub.Text = p;
        };
        _mkvOut.Button.Click += async (_, _) =>
        {
            var p = await Pick.SaveAsync(BaseName(_mkvVideo.Text) + "_mux", ".mkv");
            if (p != null) _mkvOut.Text = p;
        };

        _batchList.ItemsSource = _batch;
        _batchList.SelectionMode = ListViewSelectionMode.Extended;
        Ui.AttachFileDrop(_batchList, files => { foreach (var f in files) _batch.Add(f); });

        var batchButtons = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Top };
        var addBtn = Ui.Btn("添加");
        var delBtn = Ui.Btn("删除");
        var clearBtn = Ui.Btn("清空");
        var batchGo = Ui.AccentBtn("封装", 96);
        batchGo.HorizontalAlignment = HorizontalAlignment.Right;
        addBtn.Click += async (_, _) =>
        {
            var files = await Pick.FilesAsync(Pick.MediaFilters);
            foreach (var f in files) _batch.Add(f);
        };
        delBtn.Click += (_, _) =>
        {
            foreach (var item in _batchList.SelectedItems.Cast<string>().ToList()) _batch.Remove(item);
        };
        clearBtn.Click += (_, _) => _batch.Clear();
        batchGo.Click += OnBatch;
        batchButtons.Children.Add(addBtn);
        batchButtons.Children.Add(delBtn);
        batchButtons.Children.Add(clearBtn);

        var batchGrid = new Grid { ColumnSpacing = 8 };
        batchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        batchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_batchList, 0);
        Grid.SetColumn(batchButtons, 1);
        batchGrid.Children.Add(_batchList);
        batchGrid.Children.Add(batchButtons);

        var batchPanel = new StackPanel { Spacing = 4 };
        batchPanel.Children.Add(batchGrid);
        batchPanel.Children.Add(Ui.Row(6,
            (Ui.Px(70), Ui.Label("AAC编码器")), (Ui.Px(120), _aacEncoder),
            (Ui.Px(70), Ui.Label("输出格式")), (Ui.Px(100), _outFormat),
            (Ui.Star(), _batchInfo),
            (Ui.Auto(), batchGo)));

        Content = Ui.Page(
            Ui.Group("合并为MP4", new StackPanel { Spacing = 3, Children = { _mp4Video, _mp4Audio, _mp4Out, mp4Panel } }),
            Ui.Group("合并为MKV", new StackPanel { Spacing = 3, Children = { _mkvVideo, _mkvAudio, _mkvSub, _mkvOut, mkvPanel } }),
            Ui.Group("封装转换", batchPanel));
    }

    private static string BaseName(string path) =>
        string.IsNullOrWhiteSpace(path) ? "output" : Path.GetFileNameWithoutExtension(path);

    private void SuggestMp4Out()
    {
        if (string.IsNullOrWhiteSpace(_mp4Video.Text)) return;
        var dir = Path.GetDirectoryName(_mp4Video.Text) ?? "";
        _mp4Out.Text = Cmd.UniquePath(Path.Combine(dir, BaseName(_mp4Video.Text) + "_mux.mp4"));
    }

    private void SuggestMkvOut()
    {
        if (string.IsNullOrWhiteSpace(_mkvVideo.Text)) return;
        var dir = Path.GetDirectoryName(_mkvVideo.Text) ?? "";
        _mkvOut.Text = Cmd.UniquePath(Path.Combine(dir, BaseName(_mkvVideo.Text) + "_mux.mkv"));
    }

    private async void OnMux(bool mkv)
    {
        var video = mkv ? _mkvVideo.Text : _mp4Video.Text;
        var audio = mkv ? _mkvAudio.Text : _mp4Audio.Text;
        var sub = mkv ? _mkvSub.Text : null;
        var output = mkv ? _mkvOut.Text : _mp4Out.Text;
        if (Ui.WarnIfInvalid(video, "视频")) return;
        if (Ui.WarnIfInvalid(output, "输出文件")) return;

        var fps = mkv ? "auto" : _fps.SelectedItem as string ?? "auto";
        var par = mkv ? "1:1" : _par.SelectedItem as string ?? "1:1";
        var args = Cmd.Mux(video, string.IsNullOrWhiteSpace(audio) ? null : audio,
            string.IsNullOrWhiteSpace(sub) ? null : sub, output, fps, par);
        var ok = await Job.RunAsync("封装", async ctx => await ctx.RunAsync(args));
        if (ok) _batchInfo.Text = "封装完成：" + output;
    }

    private async void OnReplaceAudio()
    {
        if (Ui.WarnIfInvalid(_mp4Video.Text, "视频")) return;
        if (Ui.WarnIfInvalid(_mp4Audio.Text, "音频")) return;
        if (Ui.WarnIfInvalid(_mp4Out.Text, "输出文件")) return;
        var args = Cmd.Mux(_mp4Video.Text, _mp4Audio.Text, null, _mp4Out.Text, "auto", "1:1");
        var ok = await Job.RunAsync("替换音频", async ctx => await ctx.RunAsync(args));
        if (ok) _batchInfo.Text = "替换完成：" + _mp4Out.Text;
    }

    private async void OnBatch(object sender, RoutedEventArgs e)
    {
        if (_batch.Count == 0) { Ui.ShowError("列表为空"); return; }
        var format = _outFormat.SelectedItem as string ?? "mp4";
        var aac = _aacEncoder.SelectedIndex == 0;
        int done = 0;
        foreach (var file in _batch.ToArray())
        {
            if (!File.Exists(file)) continue;
            var output = Cmd.OutputIn(file, "_" + format, "." + format, "");
            var args = Cmd.Convert(file, output, format, aac, 128, App.Settings.Threads);
            var ok = await Job.RunAsync("封装转换：" + Path.GetFileName(file), async ctx => await ctx.RunAsync(args));
            if (!ok) { _batchInfo.Text = $"已处理 {done} / {_batch.Count}"; return; }
            done++;
        }
        _batchInfo.Text = $"封装转换完成：{done} 个文件";
    }
}
