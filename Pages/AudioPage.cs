using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarukoToolbox.Pages;

/// <summary>Audio transcode & merge page: AAC / Opus / MP3 / FLAC / ALAC / WAV, loudnorm, auto extensions, smart merge.</summary>
public sealed class AudioPage : UserControl
{
    private readonly PathRow _in = new("输入");
    private readonly PathRow _out = new("输出");
    private readonly ComboBox _encoder = Ui.Combo(Cmd.AudioEncoders);
    private readonly ComboBox _bitrate = Ui.Combo("64", "96", "128", "160", "192", "256", "320");
    private readonly ComboBox _sampleRate = Ui.Combo("原样", "44100", "48000", "96000");
    private readonly ComboBox _channels = Ui.Combo("原样", "单声道 (1)", "立体声 (2)");
    private readonly CheckBox _loudnorm = Ui.Chk("响度标准化 (EBU R128)");
    private readonly TextBox _custom = Ui.Text();
    private readonly TextBlock _info = Ui.Hint("");
    private readonly ObservableCollection<string> _batch = AppState.Current.AudioBatch;
    private readonly ListView _batchList = Ui.List(230);

    public AudioPage()
    {
        var s = App.Settings;
        var st = AppState.Current;

        _in.Text = st.AudioInput;
        _out.Text = st.AudioOutput;
        _custom.Text = st.AudioCustomArgs;

        _encoder.SelectedIndex = Math.Max(0, Array.IndexOf(Cmd.AudioEncoders, s.AudioEncoder));
        _bitrate.SelectedIndex = Math.Max(0, Array.IndexOf(new[] { "64", "96", "128", "160", "192", "256", "320" },
            s.AudioBitrateDefault.ToString()));
        _loudnorm.IsChecked = s.AudioLoudnorm;
        if (s.AudioSampleRate > 0)
        {
            var idx = Array.IndexOf(new[] { "原样", "44100", "48000", "96000" }, s.AudioSampleRate.ToString());
            if (idx > 0) _sampleRate.SelectedIndex = idx;
        }
        if (s.AudioChannels is 1 or 2) _channels.SelectedIndex = s.AudioChannels;

        _custom.PlaceholderText = L.T("自定义编码参数，例如 -c:a libopus -b:a 96k");
        UpdateEncoderUi();

        _encoder.SelectionChanged += (_, _) =>
        {
            UpdateEncoderUi();
            SyncOutputExtension();
            PersistDefaults();
        };
        _bitrate.SelectionChanged += (_, _) => PersistDefaults();
        _in.Box.TextChanged += (_, _) => st.AudioInput = _in.Text;
        _out.Box.TextChanged += (_, _) => st.AudioOutput = _out.Text;
        _custom.TextChanged += (_, _) => st.AudioCustomArgs = _custom.Text;

        _in.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.AllFilters);
            if (p == null) return;
            _in.Text = p;
            var dir = Path.GetDirectoryName(p) ?? "";
            var name = Path.GetFileNameWithoutExtension(p);
            _out.Text = Cmd.UniquePath(Path.Combine(dir, name + "_audio" + Cmd.AudioExtensionFor(Encoder)));
        };
        _out.Button.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_in.Text)) { Ui.ShowError("请先选择输入文件"); return; }
            var ext = Cmd.AudioExtensionFor(Encoder);
            var p = await Pick.SaveAsync(Path.GetFileNameWithoutExtension(_in.Text) + "_audio", ext);
            if (p != null) _out.Text = p;
        };

        _batchList.ItemsSource = _batch;
        _batchList.SelectionMode = ListViewSelectionMode.Extended;
        Ui.AttachFileDrop(_batchList, files =>
        {
            foreach (var f in files)
                if (!_batch.Contains(f, StringComparer.OrdinalIgnoreCase)) _batch.Add(f);
        });

        var encode = Ui.PrimaryBtn("压制", 112);
        encode.Click += OnEncode;

        var paramsPanel = new StackPanel { Spacing = 6 };
        paramsPanel.Children.Add(Ui.Row(8,
            (Ui.Px(68), Ui.Label("编码器")), (Ui.Px(140), _encoder),
            (Ui.Px(56), Ui.Label("码率")), (Ui.Px(96), _bitrate),
            (Ui.Auto(), Ui.Label("kbps")),
            (Ui.Star(), Ui.Label("")),
            (Ui.Auto(), encode)));
        paramsPanel.Children.Add(Ui.Row(8,
            (Ui.Px(68), Ui.Label("采样率")), (Ui.Px(140), _sampleRate),
            (Ui.Px(56), Ui.Label("声道")), (Ui.Px(120), _channels),
            (Ui.Star(), _loudnorm)));
        paramsPanel.Children.Add(_custom);
        paramsPanel.Children.Add(_info);

        var batchButtons = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Top };
        var addBtn = Ui.Btn("添加", 104);
        var delBtn = Ui.Btn("删除", 104);
        var clearBtn = Ui.Btn("清空", 104);
        var mergeBtn = Ui.Btn("合并音频", 104);
        var batchGo = Ui.AccentBtn("批量压制", 112);

        addBtn.Click += async (_, _) =>
        {
            foreach (var f in await Pick.FilesAsync(Pick.AllFilters))
                if (!_batch.Contains(f, StringComparer.OrdinalIgnoreCase)) _batch.Add(f);
        };
        delBtn.Click += (_, _) =>
        {
            foreach (var item in _batchList.SelectedItems.Cast<string>().ToList()) _batch.Remove(item);
        };
        clearBtn.Click += (_, _) => _batch.Clear();
        mergeBtn.Click += OnMerge;
        batchGo.Click += OnBatchEncode;

        batchButtons.Children.Add(addBtn);
        batchButtons.Children.Add(delBtn);
        batchButtons.Children.Add(clearBtn);

        var batchGrid = Ui.Row(8, (Ui.Star(), _batchList), (Ui.Auto(), batchButtons));
        var batchFooter = Ui.Row(8,
            (Ui.Star(), Ui.Hint("新文件生成在源文件目录；编码一致时无损合并，不一致时自动转码拼接。")),
            (Ui.Auto(), mergeBtn),
            (Ui.Auto(), batchGo));

        Content = Ui.Page(
            Ui.Group("文件", Ui.VStack(6, _in, _out)),
            Ui.Group("音频压制", paramsPanel, "支持 AAC / Opus / MP3 / FLAC / ALAC / WAV，自动匹配输出扩展名；可选 EBU R128 响度标准化。"),
            Ui.Group("批量压制", Ui.VStack(8, batchGrid, batchFooter)));
    }

    private int Bitrate => int.TryParse(_bitrate.SelectedItem as string, out var v) ? v : 160;
    private string Encoder => _encoder.SelectedItem as string ?? "AAC";
    private int SampleRate => int.TryParse(_sampleRate.SelectedItem as string, out var v) ? v : 0;
    private int Channels => _channels.SelectedIndex switch { 1 => 1, 2 => 2, _ => 0 };
    private bool Loudnorm => _loudnorm.IsChecked == true;

    private void UpdateEncoderUi()
    {
        _custom.Visibility = Encoder == "自定义" ? Visibility.Visible : Visibility.Collapsed;
        bool usesBr = Cmd.AudioEncoderUsesBitrate(Encoder);
        _bitrate.IsEnabled = usesBr;
        _bitrate.Opacity = usesBr ? 1 : 0.45;
    }

    private void SyncOutputExtension()
    {
        if (string.IsNullOrWhiteSpace(_out.Text) || Encoder == "自定义") return;
        _out.Text = Cmd.ChangeExt(_out.Text, Cmd.AudioExtensionFor(Encoder));
    }

    private void PersistDefaults()
    {
        var s = App.Settings;
        s.AudioEncoder = Encoder;
        s.AudioBitrateDefault = Bitrate;
        s.AudioLoudnorm = Loudnorm;
        s.AudioSampleRate = SampleRate;
        s.AudioChannels = Channels;
        s.Save();
    }

    private void OnEncode(object sender, RoutedEventArgs e)
    {
        if (Ui.WarnIfInvalid(_in.Text, "输入")) return;
        if (!File.Exists(_in.Text)) { Ui.ShowError(L.T("找不到程序：") + _in.Text); return; }
        if (Ui.WarnIfInvalid(_out.Text, "输出")) return;
        PersistDefaults();

        var input = _in.Text;
        var output = _out.Text;
        var args = Cmd.AudioEncode(input, output, Encoder, Bitrate, _custom.Text, Loudnorm, SampleRate, Channels);
        var cmdStr = Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args);

        TaskQueue.Current.Enqueue(
            L.T("音频压制") + " · " + Path.GetFileName(input),
            async ctx =>
            {
                var mi = await Ff.ProbeAsync(input, ctx.Token).ConfigureAwait(false);
                ctx.ExpectedSeconds = mi?.Duration ?? 0;
                await ctx.RunFfmpegAsync(args).ConfigureAwait(false);
            },
            fileName: Path.GetFileName(input),
            outputPath: output,
            engineTag: "FFmpeg",
            commandPreview: cmdStr,
            openWindow: true);
        _info.Text = L.F("已加入任务队列：{0}", "Queued: {0}", Path.GetFileName(output));
    }

    private void OnBatchEncode(object sender, RoutedEventArgs e)
    {
        if (_batch.Count == 0) { Ui.ShowError("列表为空"); return; }
        PersistDefaults();

        var files = _batch.Where(File.Exists).ToArray();
        var ext = Cmd.AudioExtensionFor(Encoder);
        var enc = Encoder;
        var br = Bitrate;
        var custom = _custom.Text;
        var ln = Loudnorm;
        var sr = SampleRate;
        var ch = Channels;

        for (int i = 0; i < files.Length; i++)
        {
            var file = files[i];
            var output = Cmd.OutputIn(file, "_audio", ext, "");
            var args = Cmd.AudioEncode(file, output, enc, br, custom, ln, sr, ch);
            var cmdStr = Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args);
            TaskQueue.Current.Enqueue(
                $"{Path.GetFileName(file)} ({i + 1}/{files.Length})",
                async ctx =>
                {
                    var mi = await Ff.ProbeAsync(file, ctx.Token).ConfigureAwait(false);
                    ctx.ExpectedSeconds = mi?.Duration ?? 0;
                    await ctx.RunFfmpegAsync(args).ConfigureAwait(false);
                },
                fileName: Path.GetFileName(file),
                outputPath: output,
                engineTag: "FFmpeg",
                commandPreview: cmdStr,
                openWindow: i == 0);
        }
        _info.Text = L.F("已加入批量队列：{0} 个文件", "Queued {0} audio files", files.Length);
    }

    private void OnMerge(object sender, RoutedEventArgs e)
    {
        var files = _batch.Where(File.Exists).ToArray();
        if (files.Length < 2) { Ui.ShowError("请至少添加两个文件（列表顺序即拼接顺序）"); return; }

        var first = files[0];
        var enc = Encoder;
        var br = Bitrate;
        var custom = _custom.Text;
        var ext = Cmd.AudioExtensionFor(enc);
        var firstExt = Path.GetExtension(first);
        var outputLossless = Cmd.OutputIn(first, "_merged", string.IsNullOrEmpty(firstExt) ? ext : firstExt, "");
        var outputReencode = Cmd.OutputIn(first, "_merged", ext, "");

        TaskQueue.Current.Enqueue(
            L.T("合并音频") + $" ({files.Length})",
            async ctx =>
            {
                // Probe codecs & sample rates: lossless concat when homogeneous, automatic re-encode when mixed
                string? refCodec = null;
                int refRate = 0, refCh = 0;
                bool homogeneous = true;
                double totalDur = 0;

                foreach (var f in files)
                {
                    var mi = await Ff.ProbeAsync(f, ctx.Token).ConfigureAwait(false);
                    totalDur += mi?.Duration ?? 0;
                    var a = mi?.Audios.FirstOrDefault();
                    if (a == null) { homogeneous = false; continue; }
                    if (refCodec == null) { refCodec = a.Codec; refRate = a.SampleRate; refCh = a.Channels; }
                    else if (!string.Equals(refCodec, a.Codec, StringComparison.OrdinalIgnoreCase) || refRate != a.SampleRate || refCh != a.Channels)
                        homogeneous = false;
                }
                ctx.ExpectedSeconds = totalDur;

                if (homogeneous)
                {
                    ctx.Log(L.T("编码参数一致，使用无损拼接…"));
                    var listFile = AppPaths.NewTempFile("concat", ".txt");
                    Cmd.WriteConcatList(files, listFile);
                    try { await ctx.RunFfmpegAsync(Cmd.Concat(listFile, outputLossless)).ConfigureAwait(false); }
                    finally { try { File.Delete(listFile); } catch { } }
                }
                else
                {
                    ctx.Log(L.T("检测到不同音频格式或采样率，自动转码无缝拼接…"));
                    await ctx.RunFfmpegAsync(Cmd.AudioConcatReencode(files, outputReencode, enc, br, custom)).ConfigureAwait(false);
                }
            },
            outputPath: outputLossless,
            engineTag: "FFmpeg",
            openWindow: true);
        _info.Text = L.T("合并任务已加入队列");
    }
}
