using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace MarukoToolbox.Pages;

public sealed class AudioPage : UserControl
{
    private readonly PathRow _in = new("输入");
    private readonly PathRow _out = new("输出");
    private readonly ComboBox _encoder = Ui.Combo(Cmd.AudioEncoders);
    private readonly ComboBox _bitrate = Ui.Combo("64", "96", "128", "160", "192", "256", "320");
    private readonly TextBox _custom = Ui.Text();
    private readonly TextBlock _info = Ui.Hint("");
    private readonly ObservableCollection<string> _batch = new();
    private readonly ListView _batchList = Ui.List(240);

    public AudioPage()
    {
        var s = App.Settings;
        _encoder.SelectedIndex = Math.Max(0, Array.IndexOf(Cmd.AudioEncoders, s.AudioEncoder));
        _bitrate.SelectedIndex = Math.Max(0, Array.IndexOf(new[] { "64", "96", "128", "160", "192", "256", "320" },
            s.AudioBitrateDefault.ToString()));
        _custom.Text = "";
        _custom.PlaceholderText = "自定义编码参数，例如 -c:a libopus -b:a 96k";
        _custom.Visibility = Visibility.Collapsed;
        _encoder.SelectionChanged += (_, _) =>
        {
            _custom.Visibility = _encoder.SelectedItem as string == "自定义" ? Visibility.Visible : Visibility.Collapsed;
        };

        _in.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.AllFilters);
            if (p == null) return;
            _in.Text = p;
            var dir = Path.GetDirectoryName(p) ?? "";
            var name = Path.GetFileNameWithoutExtension(p);
            _out.Text = Cmd.UniquePath(Path.Combine(dir, name + "_audio.m4a"));
        };
        _out.Button.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_in.Text)) { Ui.ShowError("请先选择输入文件"); return; }
            var name = Path.GetFileNameWithoutExtension(_in.Text) + "_audio";
            var p = await Pick.SaveAsync(name, ".m4a");
            if (p != null) _out.Text = p;
        };
        _batchList.ItemsSource = _batch;
        _batchList.SelectionMode = ListViewSelectionMode.Extended;
        Ui.AttachFileDrop(_batchList, files => { foreach (var f in files) _batch.Add(f); });

        var encode = Ui.Btn("压制", 104);
        encode.Click += OnEncode;

        var paramsPanel = new StackPanel { Spacing = 3 };
        paramsPanel.Children.Add(Ui.Row(6, (Ui.Px(70), Ui.Label("编码器")), (Ui.Px(150), _encoder),
            (Ui.Px(70), Ui.Label("码率")), (Ui.Px(120), _bitrate),
            (Ui.Auto(), Ui.Label("kbps")), (Ui.Star(), Ui.HStack(10, encode))));
        paramsPanel.Children.Add(_custom);
        paramsPanel.Children.Add(_info);

        var batchButtons = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Top };
        var addBtn = Ui.Btn("添加");
        var delBtn = Ui.Btn("删除");
        var clearBtn = Ui.Btn("清空");
        var mergeBtn = Ui.Btn("合并音频", 104);
        var batchGo = Ui.Btn("批量压制", 104);
        addBtn.Click += async (_, _) =>
        {
            var files = await Pick.FilesAsync(Pick.AllFilters);
            foreach (var f in files) _batch.Add(f);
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
        batchButtons.Children.Add(mergeBtn);
        batchButtons.Children.Add(batchGo);

        var batchGrid = new Grid { ColumnSpacing = 8 };
        batchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        batchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_batchList, 0);
        Grid.SetColumn(batchButtons, 1);
        batchGrid.Children.Add(_batchList);
        batchGrid.Children.Add(batchButtons);

        Content = Ui.Page(_in, _out,
            Ui.Group("音频压制", paramsPanel),
            Ui.Group("批量压制", new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    Ui.Hint("新文件生成在源文件目录"),
                    batchGrid,
                }
            }));
    }

    private int Bitrate => int.TryParse(_bitrate.SelectedItem as string, out var v) ? v : 128;

    private string Encoder => _encoder.SelectedItem as string ?? "AAC";

    private async void OnEncode(object sender, RoutedEventArgs e)
    {
        if (Ui.WarnIfInvalid(_in.Text, "输入文件")) return;
        if (!File.Exists(_in.Text)) { Ui.ShowError("找不到文件：" + _in.Text); return; }
        if (Ui.WarnIfInvalid(_out.Text, "输出文件")) return;

        var args = Cmd.AudioEncode(_in.Text, _out.Text, Encoder, Bitrate, _custom.Text);
        var mi = await Ff.ProbeAsync(_in.Text);
        var ok = await Job.RunAsync("压制音频", async ctx =>
        {
            ctx.ExpectedSeconds = mi?.Duration ?? 0;
            await ctx.RunAsync(args);
        });
        if (ok) _info.Text = "压制完成：" + _out.Text;
    }

    private async void OnBatchEncode(object sender, RoutedEventArgs e)
    {
        if (_batch.Count == 0) { Ui.ShowError("列表为空"); return; }
        int done = 0;
        foreach (var file in _batch.ToArray())
        {
            if (!File.Exists(file)) continue;
            var mi = await Ff.ProbeAsync(file);
            var output = Cmd.OutputIn(file, "_audio", ".m4a", "");
            var args = Cmd.AudioEncode(file, output, Encoder, Bitrate, _custom.Text);
            var ok = await Job.RunAsync("批量压制：" + Path.GetFileName(file), async ctx =>
            {
                ctx.ExpectedSeconds = mi?.Duration ?? 0;
                await ctx.RunAsync(args);
            });
            if (!ok) { _info.Text = $"已处理 {done} / {_batch.Count}"; return; }
            done++;
        }
        _info.Text = $"批量压制完成：{done} 个文件";
    }

    private async void OnMerge(object sender, RoutedEventArgs e)
    {
        var files = _batch.ToArray();
        if (files.Length < 2) { Ui.ShowError("请至少添加两个文件（列表顺序即拼接顺序）"); return; }
        var first = files[0];
        var ext = Path.GetExtension(first);
        var output = Cmd.OutputIn(first, "_merged", string.IsNullOrEmpty(ext) ? ".m4a" : ext, "");

        var ok = await Job.RunAsync("合并音频", async ctx =>
        {
            var list = Path.Combine(Path.GetTempPath(), "maruko_concat.txt");
            Cmd.WriteConcatList(files, list);
            await ctx.RunAsync(Cmd.Concat(list, output));
        });
        if (ok) _info.Text = "合并完成：" + output;
    }
}
