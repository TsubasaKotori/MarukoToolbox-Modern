using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarukoToolbox.Pages;

public sealed class CommonPage : UserControl
{
    private readonly PathRow _pic = new("图片");
    private readonly PathRow _picAudio = new("音频");
    private readonly PathRow _picOut = new("输出");
    private readonly NumBox _picKbps = Ui.Num(139, 8, 512, 1);
    private readonly NumBox _picFps = Ui.Num(1, 1, 60, 1);
    private readonly NumBox _picCrf = Ui.Num(24, 0, 51, 0.5);
    private readonly NumBox _picSeconds = Ui.Num(120, 1, 100000, 1);
    private readonly CheckBox _picCopyAudio = Ui.Chk("复制音频");
    private readonly TextBlock _picInfo = Ui.Hint("");

    private readonly PathRow _clipIn = new("视频");
    private readonly PathRow _clipOut = new("输出");
    private readonly TextBox _clipStart = Ui.Text("00:00:00");
    private readonly TextBox _clipEnd = Ui.Text("00:00:20");
    private readonly ComboBox _rotateMode = Ui.Combo("顺时针90度", "逆时针90度", "180度", "水平翻转", "垂直翻转");
    private readonly TextBlock _clipInfo = Ui.Hint("");

    public CommonPage()
    {
        _pic.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(new[] { ".jpg", ".png", ".bmp", ".gif", ".webp" });
            if (p != null) { _pic.Text = p; SuggestPicOut(); }
        };
        _picAudio.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.AudioFilters);
            if (p != null) { _picAudio.Text = p; SuggestPicOut(); }
        };
        _picOut.Button.Click += async (_, _) =>
        {
            var name = string.IsNullOrWhiteSpace(_picAudio.Text) ? "onepic" : Path.GetFileNameWithoutExtension(_picAudio.Text);
            var p = await Pick.SaveAsync(name, ".mp4");
            if (p != null) _picOut.Text = p;
        };
        var picGo = Ui.Btn("压制", 96);
        picGo.Click += OnOnePic;

        var picPanel = new StackPanel { Spacing = 3 };
        picPanel.Children.Add(Ui.Row(6,
            (Ui.Px(70), Ui.Label("音频码率")), (Ui.Px(110), _picKbps), (Ui.Px(40), Ui.Label("Kbps")),
            (Ui.Px(40), Ui.Label("FPS")), (Ui.Px(90), _picFps),
            (Ui.Px(40), Ui.Label("CRF")), (Ui.Px(110), _picCrf),
            (Ui.Star(), Ui.Label(""))));
        picPanel.Children.Add(Ui.Row(6,
            (Ui.Px(70), Ui.Label("时间")), (Ui.Px(110), _picSeconds), (Ui.Px(40), Ui.Label("秒")),
            (Ui.Auto(), Ui.HStack(12, _picCopyAudio, picGo)),
            (Ui.Star(), Ui.Label(""))));
        picPanel.Children.Add(_picInfo);

        _clipIn.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.MediaFilters);
            if (p != null)
            {
                _clipIn.Text = p;
                var dir = Path.GetDirectoryName(p) ?? "";
                _clipOut.Text = Cmd.UniquePath(Path.Combine(dir, Path.GetFileNameWithoutExtension(p) + "_clip.mp4"));
            }
        };
        _clipOut.Button.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_clipIn.Text)) { Ui.ShowError("请先选择视频"); return; }
            var p = await Pick.SaveAsync(Path.GetFileNameWithoutExtension(_clipIn.Text) + "_clip", ".mp4");
            if (p != null) _clipOut.Text = p;
        };
        var clipGo = Ui.Btn("截取", 96);
        clipGo.Click += OnClip;
        var rotGo = Ui.Btn("旋转", 96);
        rotGo.Click += OnRotate;

        var otherPanel = new StackPanel { Spacing = 3 };
        otherPanel.Children.Add(Ui.Row(6, (Ui.Px(70), Ui.Label("起始时刻")), (Ui.Px(130), _clipStart),
            (Ui.Px(70), Ui.Label("结束时刻")), (Ui.Px(130), _clipEnd), (Ui.Auto(), clipGo)));
        otherPanel.Children.Add(Ui.Row(6, (Ui.Px(70), Ui.Label("Transpose")), (Ui.Px(150), _rotateMode), (Ui.Auto(), rotGo)));
        otherPanel.Children.Add(_clipInfo);

        Content = Ui.Page(_pic, _picAudio, _picOut,
            Ui.Group("一图流", picPanel),
            Ui.Group("其他", new StackPanel
            {
                Spacing = 3,
                Children = { _clipIn, _clipOut, otherPanel }
            }));
    }

    private void SuggestPicOut()
    {
        if (string.IsNullOrWhiteSpace(_picAudio.Text)) return;
        var dir = Path.GetDirectoryName(_picAudio.Text) ?? "";
        _picOut.Text = Cmd.UniquePath(Path.Combine(dir, Path.GetFileNameWithoutExtension(_picAudio.Text) + "_onepic.mp4"));
    }

    private async void OnOnePic(object sender, RoutedEventArgs e)
    {
        if (Ui.WarnIfInvalid(_pic.Text, "图片")) return;
        if (Ui.WarnIfInvalid(_picAudio.Text, "音频")) return;
        if (Ui.WarnIfInvalid(_picOut.Text, "输出文件")) return;

        var mi = await Ff.ProbeAsync(_picAudio.Text);
        var args = Cmd.OnePic(_pic.Text, _picAudio.Text, _picOut.Text, Ui.IVal(_picFps), Ui.Val(_picCrf),
            Ui.IVal(_picKbps), _picCopyAudio.IsChecked == true);
        var ok = await Job.RunAsync("一图流压制", async ctx =>
        {
            ctx.ExpectedSeconds = mi?.Duration ?? 0;
            await ctx.RunAsync(args);
        });
        if (ok) _picInfo.Text = "完成：" + _picOut.Text;
    }

    private async void OnClip(object sender, RoutedEventArgs e)
    {
        if (Ui.WarnIfInvalid(_clipIn.Text, "视频")) return;
        if (Ui.WarnIfInvalid(_clipOut.Text, "输出文件")) return;
        if (!TimeSpan.TryParse(_clipStart.Text, out var start) || !TimeSpan.TryParse(_clipEnd.Text, out var end) || end <= start)
        {
            Ui.ShowError("时间格式应为 00:00:00，且结束时刻大于起始时刻");
            return;
        }
        var mi = await Ff.ProbeAsync(_clipIn.Text);
        var reencode = !(_clipIn.Text.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) &&
                         _clipOut.Text.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase));
        // ffmpeg -ss/-t removes the reference problem; stream copy is lossless when possible
        var args = Cmd.Clip(_clipIn.Text, _clipOut.Text, _clipStart.Text, _clipEnd.Text, false, 24, 128);
        var ok = await Job.RunAsync("截取视频", async ctx =>
        {
            ctx.ExpectedSeconds = (end - start).TotalSeconds;
            await ctx.RunAsync(args);
        });
        if (ok) _clipInfo.Text = $"截取完成（{(reencode ? "重新编码" : "无损复制")}）：" + _clipOut.Text;
    }

    private async void OnRotate(object sender, RoutedEventArgs e)
    {
        if (Ui.WarnIfInvalid(_clipIn.Text, "视频")) return;
        if (Ui.WarnIfInvalid(_clipOut.Text, "输出文件")) return;
        var mi = await Ff.ProbeAsync(_clipIn.Text);
        var args = Cmd.Rotate(_clipIn.Text, _clipOut.Text, _rotateMode.SelectedItem as string ?? "顺时针90度",
            24, App.Settings.Threads);
        var ok = await Job.RunAsync("旋转视频", async ctx =>
        {
            ctx.ExpectedSeconds = mi?.Duration ?? 0;
            await ctx.RunAsync(args);
        });
        if (ok) _clipInfo.Text = "旋转完成：" + _clipOut.Text;
    }
}
