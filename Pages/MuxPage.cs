using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarukoToolbox.Pages;

/// <summary>
/// Unified multi-track muxer (MP4 / MKV / MOV / WebM) + batch lossless remuxer.
/// Dynamically computes stream indices (fixing audio-less MKV + sub), supports per-track language/title/delay/default,
/// corrects DAR vs PAR, and optionally delegates MKV muxing to mkvmerge when MKVToolNix is installed.
/// </summary>
public sealed class MuxPage : UserControl
{
    private readonly ObservableCollection<MuxTrackItemState> _tracks = AppState.Current.MuxTracks;
    private readonly ListView _trackList = Ui.List(170);

    private readonly TextBox _langBox = Ui.Text();
    private readonly TextBox _titleBox = Ui.Text();
    private readonly NumBox _delayBox = Ui.Num(0, -3600, 3600, 0.1, 88);
    private readonly CheckBox _defaultChk = Ui.Chk("设为默认轨");

    private readonly PathRow _outRow = new("输出");
    private readonly ComboBox _container = Ui.Combo("mp4", "mkv", "mov", "webm");
    private readonly ComboBox _fps = Ui.Combo("原样", "23.976", "24", "25", "29.97", "30", "50", "59.94", "60");
    private readonly ComboBox _dar = Ui.Combo("原样", "16:9", "4:3", "21:9", "1:1");
    private readonly CheckBox _preferMkvMerge = Ui.Chk("优先使用 MKVToolNix (mkvmerge)", true);

    private readonly ObservableCollection<string> _batch = AppState.Current.MuxBatch;
    private readonly ListView _batchList = Ui.List(190);
    private readonly ComboBox _audioPolicy = Ui.Combo("复制音频流", "转为 AAC");
    private readonly ComboBox _batchFormat = Ui.Combo(Cmd.RemuxContainers);
    private readonly TextBlock _info = Ui.Hint("");

    private bool _syncTrackEditor;

    public MuxPage()
    {
        var st = AppState.Current;
        _outRow.Text = st.MuxOutput;
        var cIdx = Array.IndexOf(new[] { "mp4", "mkv", "mov", "webm" }, st.MuxContainer);
        if (cIdx >= 0) _container.SelectedIndex = cIdx;

        _trackList.SelectionMode = ListViewSelectionMode.Single;
        _trackList.SelectionChanged += (_, _) => LoadSelectedTrackMeta();
        Ui.AttachFileDrop(_trackList, files =>
        {
            foreach (var f in files) AddTrackByPath(f);
        });

        _langBox.PlaceholderText = "chi / eng / jpn";
        _langBox.Width = 104;
        _titleBox.PlaceholderText = L.T("轨道标题");
        _titleBox.Width = 150;

        _langBox.TextChanged += (_, _) => ApplySelectedTrackMeta();
        _titleBox.TextChanged += (_, _) => ApplySelectedTrackMeta();
        _delayBox.ValueChanged += (_, _) => ApplySelectedTrackMeta();
        _defaultChk.Checked += (_, _) => ApplySelectedTrackMeta();
        _defaultChk.Unchecked += (_, _) => ApplySelectedTrackMeta();

        var addVid = Ui.Btn("添加视频", 92);
        var addAud = Ui.Btn("添加音频", 92);
        var addSub = Ui.Btn("添加字幕", 92);
        var delTrack = Ui.Btn("删除", 72);
        var clrTrack = Ui.Btn("清空", 72);

        addVid.Click += async (_, _) => { foreach (var f in await Pick.FilesAsync(Pick.MediaFilters)) AddTrack(f, "video"); };
        addAud.Click += async (_, _) => { foreach (var f in await Pick.FilesAsync(Pick.AudioFilters)) AddTrack(f, "audio"); };
        addSub.Click += async (_, _) => { foreach (var f in await Pick.FilesAsync(Pick.SubFilters)) AddTrack(f, "subtitle"); };
        delTrack.Click += (_, _) =>
        {
            if (_trackList.SelectedIndex >= 0 && _trackList.SelectedIndex < _tracks.Count)
            {
                _tracks.RemoveAt(_trackList.SelectedIndex);
                RefreshTrackListUi();
            }
        };
        clrTrack.Click += (_, _) => { _tracks.Clear(); RefreshTrackListUi(); };

        _outRow.Box.TextChanged += (_, _) => st.MuxOutput = _outRow.Text;
        _outRow.Button.Click += async (_, _) =>
        {
            var ext = "." + (_container.SelectedItem as string ?? "mp4");
            var first = _tracks.FirstOrDefault()?.FilePath;
            var name = string.IsNullOrWhiteSpace(first) ? "muxed" : Path.GetFileNameWithoutExtension(first) + "_mux";
            var p = await Pick.SaveAsync(name, ext);
            if (p != null) _outRow.Text = p;
        };
        _container.SelectionChanged += (_, _) =>
        {
            var fmt = _container.SelectedItem as string ?? "mp4";
            st.MuxContainer = fmt;
            if (!string.IsNullOrWhiteSpace(_outRow.Text))
                _outRow.Text = Cmd.ChangeExt(_outRow.Text, "." + fmt);
            UpdateMkvMergeState();
        };

        var muxGo = Ui.AccentBtn("开始封装", double.NaN);
        muxGo.MinWidth = 112;
        muxGo.Padding = new Thickness(16, 4, 16, 4);
        muxGo.HorizontalAlignment = HorizontalAlignment.Right;
        muxGo.Click += OnMux;

        var trackMetaRow = Ui.HStack(8,
            Ui.Label("语言代码"), _langBox,
            Ui.Label("轨道标题"), _titleBox,
            Ui.Label("延迟(秒)"), _delayBox,
            _defaultChk);

        var muxPanel = Ui.VStack(6,
            Ui.HStack(6, addVid, addAud, addSub, delTrack, clrTrack),
            _trackList,
            trackMetaRow,
            _outRow,
            Ui.Row(8,
                (Ui.Px(68), Ui.Label("输出格式")), (Ui.Px(92), _container),
                (Ui.Px(34), Ui.Label("FPS")), (Ui.Px(96), _fps),
                (Ui.Px(68), Ui.Label("显示比例")), (Ui.Px(92), _dar),
                (Ui.Star(), _preferMkvMerge),
                (Ui.Auto(), muxGo)));

        // ---- Batch remux ----
        _batchList.ItemsSource = _batch;
        _batchList.SelectionMode = ListViewSelectionMode.Extended;
        Ui.AttachFileDrop(_batchList, files =>
        {
            foreach (var f in files)
                if (!_batch.Contains(f, StringComparer.OrdinalIgnoreCase)) _batch.Add(f);
        });

        var bAdd = Ui.Btn("添加", 104);
        var bDel = Ui.Btn("删除", 104);
        var bClr = Ui.Btn("清空", 104);
        var bGo = Ui.AccentBtn("开始批量封装", double.NaN);
        bGo.MinWidth = 116;
        bGo.Padding = new Thickness(16, 4, 16, 4);
        bGo.HorizontalAlignment = HorizontalAlignment.Right;
        bAdd.Click += async (_, _) =>
        {
            foreach (var f in await Pick.FilesAsync(Pick.MediaFilters))
                if (!_batch.Contains(f, StringComparer.OrdinalIgnoreCase)) _batch.Add(f);
        };
        bDel.Click += (_, _) =>
        {
            foreach (var item in _batchList.SelectedItems.Cast<string>().ToList()) _batch.Remove(item);
        };
        bClr.Click += (_, _) => _batch.Clear();
        bGo.Click += OnBatchRemux;

        var batchBtns = Ui.VStack(6, bAdd, bDel, bClr);
        var batchPanel = Ui.VStack(6,
            Ui.Row(8, (Ui.Star(), _batchList), (Ui.Auto(), batchBtns)),
            Ui.Row(8,
                (Ui.Px(68), Ui.Label("音频策略")), (Ui.Px(130), _audioPolicy),
                (Ui.Px(68), Ui.Label("输出格式")), (Ui.Px(96), _batchFormat),
                (Ui.Star(), _info),
                (Ui.Auto(), bGo)));

        Content = Ui.Page(
            Ui.Group("多轨混流 / 封装", muxPanel, "拖入任意视频、多条音轨或字幕轨即可混流；支持无音频纯视频+字幕封装、语言标签与时间偏移。"),
            Ui.Group("批量封装转换", batchPanel, "批量无损转换容器格式（MP4/MKV/MOV/WebM/TS/FLV）；可选将不兼容音频转为 AAC。"));

        RefreshTrackListUi();
        UpdateMkvMergeState();
    }

    private void UpdateMkvMergeState()
    {
        var isMkv = (_container.SelectedItem as string) == "mkv";
        _preferMkvMerge.IsEnabled = isMkv && Tools.HasMkvMerge;
        if (!Tools.HasMkvMerge) _preferMkvMerge.IsChecked = false;
    }

    private void AddTrackByPath(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (Pick.SubFilters.Contains(ext)) AddTrack(path, "subtitle");
        else if (Pick.AudioFilters.Contains(ext)) AddTrack(path, "audio");
        else AddTrack(path, "video");
    }

    private void AddTrack(string path, string kind)
    {
        _tracks.Add(new MuxTrackItemState
        {
            FilePath = path,
            Kind = kind,
            IsDefault = _tracks.All(t => t.Kind != kind),
        });
        if (string.IsNullOrWhiteSpace(_outRow.Text))
        {
            var fmt = _container.SelectedItem as string ?? "mp4";
            _outRow.Text = Cmd.OutputIn(path, "_mux", "." + fmt, "");
        }
        RefreshTrackListUi();
        _trackList.SelectedIndex = _tracks.Count - 1;
    }

    private void RefreshTrackListUi()
    {
        var sel = _trackList.SelectedIndex;
        _trackList.Items.Clear();
        foreach (var t in _tracks)
            _trackList.Items.Add(t.DisplayName);
        if (sel >= 0 && sel < _trackList.Items.Count) _trackList.SelectedIndex = sel;
    }

    private void LoadSelectedTrackMeta()
    {
        if (_trackList.SelectedIndex < 0 || _trackList.SelectedIndex >= _tracks.Count) return;
        var t = _tracks[_trackList.SelectedIndex];
        _syncTrackEditor = true;
        _langBox.Text = t.Language;
        _titleBox.Text = t.Title;
        _delayBox.Value = t.DelaySeconds;
        _defaultChk.IsChecked = t.IsDefault;
        _syncTrackEditor = false;
    }

    private void ApplySelectedTrackMeta()
    {
        if (_syncTrackEditor || _trackList.SelectedIndex < 0 || _trackList.SelectedIndex >= _tracks.Count) return;
        var idx = _trackList.SelectedIndex;
        var t = _tracks[idx];
        t.Language = _langBox.Text.Trim();
        t.Title = _titleBox.Text.Trim();
        t.DelaySeconds = Ui.Val(_delayBox);
        t.IsDefault = _defaultChk.IsChecked == true;
        _trackList.Items[idx] = t.DisplayName;
        _trackList.SelectedIndex = idx;
    }

    private void OnMux(object sender, RoutedEventArgs e)
    {
        if (_tracks.Count == 0) { Ui.ShowError("请至少添加一条视频或音频轨道"); return; }
        if (Ui.WarnIfInvalid(_outRow.Text, "输出")) return;

        var container = _container.SelectedItem as string ?? "mp4";
        var output = _outRow.Text;
        var inputs = _tracks.Select(t => t.ToInput()).ToList();
        var fps = _fps.SelectedItem as string;
        var dar = _dar.SelectedItem as string;
        bool useMkvMerge = container == "mkv" && _preferMkvMerge.IsChecked == true && Tools.HasMkvMerge;

        if (useMkvMerge)
        {
            var args = Cmd.MkvMergeTracks(inputs, output);
            TaskQueue.Current.Enqueue(
                L.T("封装") + " (mkvmerge) · " + Path.GetFileName(output),
                async ctx => await ctx.RunExternalAsync(Tools.MkvMerge, args).ConfigureAwait(false),
                outputPath: output,
                engineTag: "MKVToolNix",
                commandPreview: Runner.FormatCommandLine(Tools.MkvMerge, args),
                openWindow: true);
        }
        else
        {
            var args = Cmd.MuxTracks(inputs, output, container, fps, dar);
            TaskQueue.Current.Enqueue(
                L.T("封装") + " · " + Path.GetFileName(output),
                async ctx =>
                {
                    var first = inputs.FirstOrDefault(t => t.Kind == "video")?.FilePath ?? inputs[0].FilePath;
                    var mi = await Ff.ProbeAsync(first, ctx.Token).ConfigureAwait(false);
                    ctx.ExpectedSeconds = mi?.Duration ?? 0;
                    await ctx.RunFfmpegAsync(args).ConfigureAwait(false);
                },
                outputPath: output,
                engineTag: "FFmpeg",
                commandPreview: Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args),
                openWindow: true);
        }
        _info.Text = L.T("封装任务已加入队列");
    }

    private void OnBatchRemux(object sender, RoutedEventArgs e)
    {
        if (_batch.Count == 0) { Ui.ShowError("列表为空"); return; }
        var files = _batch.Where(File.Exists).ToArray();
        var format = _batchFormat.SelectedItem as string ?? "mp4";
        var toAac = _audioPolicy.SelectedIndex == 1;

        for (int i = 0; i < files.Length; i++)
        {
            var file = files[i];
            var output = Cmd.OutputIn(file, "_" + format, "." + format, "");
            var args = Cmd.Convert(file, output, format, toAac, 160, App.Settings.Threads);
            TaskQueue.Current.Enqueue(
                $"{Path.GetFileName(file)} → .{format} ({i + 1}/{files.Length})",
                async ctx =>
                {
                    var mi = await Ff.ProbeAsync(file, ctx.Token).ConfigureAwait(false);
                    ctx.ExpectedSeconds = mi?.Duration ?? 0;
                    await ctx.RunFfmpegAsync(args).ConfigureAwait(false);
                },
                outputPath: output,
                engineTag: "FFmpeg",
                commandPreview: Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args),
                openWindow: i == 0);
        }
        _info.Text = L.F("已加入批量封装队列：{0} 个文件", "Queued {0} remux jobs", files.Length);
    }
}
