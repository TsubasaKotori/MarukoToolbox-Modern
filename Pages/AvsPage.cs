using System;
using System.Globalization;
using System.IO;
using System.Text;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarukoToolbox.Pages;

public sealed class AvsPage : UserControl
{
    private readonly PathRow _video = new("视频");
    private readonly PathRow _sub = new("字幕");
    private readonly PathRow _out = new("输出");

    private readonly CheckBox _tweak = Ui.Chk("Tweak", true);
    private readonly NumBox _chroma = Ui.Num(0.0, -10, 10, 0.1);
    private readonly NumBox _saturation = Ui.Num(1.0, 0, 10, 0.1);
    private readonly NumBox _brightness = Ui.Num(0.0, -255, 255, 1);
    private readonly NumBox _contrast = Ui.Num(1.0, 0, 10, 0.1);

    private readonly CheckBox _resize = Ui.Chk("LanczosResize", true);
    private readonly NumBox _width = Ui.Num(1280, 16, 20000, 2);
    private readonly NumBox _height = Ui.Num(720, 16, 20000, 2);

    private readonly CheckBox _borders = Ui.Chk("AddBorders 黑边", true);
    private readonly NumBox _left = Ui.Num(0, 0, 2000);
    private readonly NumBox _top = Ui.Num(0, 0, 2000);
    private readonly NumBox _right = Ui.Num(0, 0, 2000);
    private readonly NumBox _bottom = Ui.Num(0, 0, 2000);

    private readonly CheckBox _crop = Ui.Chk("Crop 裁剪");
    private readonly TextBox _cropText = Ui.Text("8,0,-8,0");

    private readonly CheckBox _trim = Ui.Chk("Trim 截取");
    private readonly NumBox _trimStart = Ui.Num(0, 0, 10000000);
    private readonly NumBox _trimEnd = Ui.Num(1440, 0, 10000000);

    private readonly CheckBox _levels = Ui.Chk("Levels 亮度");
    private readonly NumBox _levelValue = Ui.Num(1.2, 0.1, 3.0, 0.1);

    private readonly CheckBox _sharpen = Ui.Chk("Sharpen 锐化");
    private readonly NumBox _sharpenValue = Ui.Num(0.2, 0, 1.0, 0.05);

    private readonly CheckBox _undot = Ui.Chk("Undot 降噪");

    private readonly ComboBox _external = Ui.Combo("VSFilter", "UnDot", "nnedi3", "FluxSmooth", "MSharpen");
    private readonly TextBox _script = Ui.MultiText(190);
    private readonly TextBlock _info = Ui.Hint("可直接把 AviSynth 脚本粘贴到这里。");

    public AvsPage()
    {
        _script.PlaceholderText = "LoadPlugin(...)\nvideo = DirectShowSource(\"...\")\nvideo = ConvertToYV12(video)\n...";

        _video.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.MediaFilters);
            if (p != null)
            {
                _video.Text = p;
                var dir = Path.GetDirectoryName(p) ?? "";
                _out.Text = Cmd.UniquePath(Path.Combine(dir, Path.GetFileNameWithoutExtension(p) + "_avs.mp4"));
            }
        };
        _sub.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.SubFilters);
            if (p != null) _sub.Text = p;
        };
        _out.Button.Click += async (_, _) =>
        {
            var p = await Pick.SaveAsync("output", ".mp4");
            if (p != null) _out.Text = p;
        };

        var tweakValues = Ui.HStack(8,
            Ui.Label("色度"), _chroma, Ui.Label("饱和度"), _saturation,
            Ui.Label("亮度"), _brightness, Ui.Label("对比度"), _contrast);
        var resizeValues = Ui.HStack(8, Ui.Label("宽度"), _width, Ui.Label("高度"), _height);
        var borderValues = Ui.HStack(8,
            Ui.Label("左"), _left, Ui.Label("上"), _top, Ui.Label("右"), _right, Ui.Label("下"), _bottom);
        var trimValues = Ui.HStack(8, Ui.Label("起始帧"), _trimStart, Ui.Label("结束帧"), _trimEnd);

        var filters = new StackPanel { Spacing = 3 };
        filters.Children.Add(Ui.Row(6, (Ui.Px(130), _tweak), (Ui.Star(), tweakValues)));
        filters.Children.Add(Ui.Row(6, (Ui.Px(130), _resize), (Ui.Star(), resizeValues)));
        filters.Children.Add(Ui.Row(6, (Ui.Px(130), _borders), (Ui.Star(), borderValues)));
        filters.Children.Add(Ui.Row(6, (Ui.Px(130), _crop), (Ui.Star(), _cropText)));
        filters.Children.Add(Ui.Row(6, (Ui.Px(130), _trim), (Ui.Star(), trimValues)));
        filters.Children.Add(Ui.Row(6, (Ui.Px(130), _levels), (Ui.Px(110), _levelValue), (Ui.Star(),
            Ui.Hint("Levels(0, 1.2, 255, 0, 255)"))));
        filters.Children.Add(Ui.Row(6, (Ui.Px(130), _sharpen), (Ui.Px(110), _sharpenValue), (Ui.Star(),
            Ui.Hint("Sharpen(0.2)"))));
        filters.Children.Add(Ui.Row(6, (Ui.Px(130), _undot), (Ui.Star(), Ui.Hint("Undot() 减少色带"))));

        var insert = Ui.Btn("插入", 84);
        insert.Click += (_, _) =>
        {
            if (_external.SelectedItem is string f)
                _script.Text = (_script.Text ?? "") + (_script.Text is { Length: > 0 } ? Environment.NewLine : "") + f + "()";
        };
        filters.Children.Add(Ui.Row(6, (Ui.Px(130), Ui.Label("外置滤镜", 90)), (Ui.Px(160), _external), (Ui.Auto(), insert)));

        var clear = Ui.Btn("清空");
        clear.Click += (_, _) => _script.Text = "";
        var save = Ui.Btn("保存AVS", 96);
        save.Click += OnSave;
        var preview = Ui.Btn("预览", 96);
        preview.Click += OnPreview;
        var encodeAudio = Ui.Btn("压制音频", 96);
        encodeAudio.Click += OnEncodeAudio;
        var encode = Ui.Btn("压制", 96);
        encode.Click += OnEncode;

        Content = Ui.Page(_video, _sub, _out,
            Ui.Group("AVS 滤镜", filters),
            Ui.Group("脚本", new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    _info,
                    _script,
                    Ui.HStack(10, clear, save, preview, encodeAudio, encode),
                }
            }));
    }

    private string GenerateScript()
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(_video.Text))
        {
            sb.AppendLine($"video = DirectShowSource(\"{_video.Text.Replace("\\", "/")}\")");
            sb.AppendLine("video = ConvertToYV12(video)");
        }
        if (_undot.IsChecked == true) sb.AppendLine("video = Undot(video)");
        if (_tweak.IsChecked == true)
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "video = Tweak(video, {0}, {1}, {2}, {3})",
                F(_chroma), F(_saturation), F(_brightness), F(_contrast)));
        if (_levels.IsChecked == true)
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "video = Levels(video, 0, {0}, 255, 0, 255)", F(_levelValue)));
        if (_resize.IsChecked == true)
            sb.AppendLine($"video = LanczosResize(video, {Ui.IVal(_width)}, {Ui.IVal(_height)})");
        if (_sharpen.IsChecked == true)
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "video = Sharpen(video, {0})", F(_sharpenValue)));
        if (_crop.IsChecked == true && !string.IsNullOrWhiteSpace(_cropText.Text))
            sb.AppendLine($"video = Crop(video, {_cropText.Text})");
        if (_borders.IsChecked == true)
            sb.AppendLine($"video = AddBorders(video, {Ui.IVal(_left)}, {Ui.IVal(_top)}, {Ui.IVal(_right)}, {Ui.IVal(_bottom)})");
        if (!string.IsNullOrWhiteSpace(_sub.Text))
        {
            if (_sub.Text.EndsWith(".idx", StringComparison.OrdinalIgnoreCase))
                sb.AppendLine($"video = VobSub(video, \"{_sub.Text.Replace("\\", "/")}\")");
            else
                sb.AppendLine($"video = TextSub(video, \"{_sub.Text.Replace("\\", "/")}\")");
        }
        if (_trim.IsChecked == true)
            sb.AppendLine($"video = Trim(video, {Ui.IVal(_trimStart)}, {Ui.IVal(_trimEnd)})");
        sb.AppendLine("return video");
        return sb.ToString();
    }

    private static string F(NumBox box) => Ui.Val(box).ToString("0.###", CultureInfo.InvariantCulture);

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        var script = string.IsNullOrWhiteSpace(_script.Text) ? GenerateScript() : _script.Text;
        var suggested = string.IsNullOrWhiteSpace(_video.Text) ? "script" : Path.GetFileNameWithoutExtension(_video.Text);
        var path = await Pick.SaveAsync(suggested, ".avs");
        if (path == null) return;
        try
        {
            File.WriteAllText(path, script, new UTF8Encoding(false));
            _info.Text = "已保存：" + path;
        }
        catch (Exception ex) { Ui.ShowError(ex.Message); }
    }

    private void OnPreview(object sender, RoutedEventArgs e)
    {
        var script = string.IsNullOrWhiteSpace(_script.Text) ? GenerateScript() : _script.Text;
        var path = Path.Combine(Path.GetTempPath(), "maruko_preview.avs");
        File.WriteAllText(path, script, new UTF8Encoding(false));
        if (string.IsNullOrEmpty(Tools.Player))
        {
            Ui.ShowError("未找到预览播放器，请在设置页指定（需要能播放 .avs 的播放器，如 mpv / PotPlayer）。");
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Tools.Player, script)
            {
                UseShellExecute = false,
            });
        }
        catch (Exception ex) { Ui.ShowError(ex.Message); }
    }

    private void OnEncode(object sender, RoutedEventArgs e)
    {
        if (Ui.WarnIfInvalid(_out.Text, "输出文件")) return;
        EncodeTo(_out.Text, false);
    }

    private void OnEncodeAudio(object sender, RoutedEventArgs e)
    {
        if (Ui.WarnIfInvalid(_out.Text, "输出文件")) return;
        EncodeTo(_out.Text, true);
    }

    private async void EncodeTo(string output, bool audioOnly)
    {
        var script = string.IsNullOrWhiteSpace(_script.Text) ? GenerateScript() : _script.Text;
        if (string.IsNullOrWhiteSpace(script)) { Ui.ShowError("脚本为空"); return; }
        var path = Path.Combine(Path.GetTempPath(), "maruko_encode.avs");
        File.WriteAllText(path, script, new UTF8Encoding(false));

        var args = new System.Collections.Generic.List<string> { "-y", "-hide_banner", "-nostdin", "-i", path };
        if (audioOnly) args.AddRange(new[] { "-vn", "-c:a", "aac", "-b:a", "128k" });
        else args.AddRange(new[] { "-c:v", "libx264", "-preset", "medium", "-crf", "24", "-c:a", "aac", "-b:a", "128k" });
        args.Add(output);

        var ok = await Job.RunAsync(audioOnly ? "AVS 压制音频" : "AVS 压制", async ctx => await ctx.RunAsync(args));
        _info.Text = ok ? "完成：" + output : "失败（需要系统安装 AviSynth 才能读取 .avs）";
    }
}
