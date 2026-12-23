using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace MarukoToolbox.Pages;

/// <summary>
/// Classic MarukoToolbox Utilities page modernized:
/// 1) OnePic (Image + Audio) with real duration cap & aspect-safe fit
/// 2) Visual Quick Trim with timeline sliders, frame previews, and Lossless vs Re-encode switch
/// 3) Rotate & Flip with 0-second lossless metadata rotation default
/// 4) Animated GIF / WebP exporter (palette-optimized)
/// 5) Quick Shrink to target MB
/// </summary>
public sealed class CommonPage : UserControl
{
    // ---- OnePic ----
    private readonly PathRow _pic = new("图片");
    private readonly PathRow _picAudio = new("音频");
    private readonly PathRow _picOut = new("输出");
    private readonly NumBox _picKbps = Ui.Num(160, 32, 512, 16, 92);
    private readonly NumBox _picFps = Ui.Num(1, 1, 60, 1, 76);
    private readonly NumBox _picCrf = Ui.Num(23, 0, 51, 0.5, 84);
    private readonly NumBox _picSeconds = Ui.Num(0, 0, 100000, 1, 92);
    private readonly ComboBox _picFit = Ui.Combo("原图尺寸", "1920×1080 (黑边适配)", "1280×720 (黑边适配)");
    private readonly CheckBox _picCopyAudio = Ui.Chk("复制音频");
    private readonly TextBlock _picInfo = Ui.Hint("");

    // ---- Visual Trim & Rotate ----
    private readonly PathRow _clipIn = new("视频");
    private readonly PathRow _clipOut = new("输出");
    private readonly TextBox _clipStart = Ui.Tabular(Ui.Text("00:00:00"));
    private readonly TextBox _clipEnd = Ui.Tabular(Ui.Text("00:00:20"));
    private readonly Slider _startSlider = new() { Minimum = 0, Maximum = 100, Value = 0 };
    private readonly Slider _endSlider = new() { Minimum = 0, Maximum = 100, Value = 20 };
    private readonly ComboBox _clipMode = Ui.Combo("无损快剪（按关键帧）", "帧精确重编码");
    private readonly Image _previewStartImg = new() { Height = 96, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
    private readonly Image _previewEndImg = new() { Height = 96, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
    private readonly Grid _previewGrid = new() { ColumnSpacing = 12, Visibility = Visibility.Collapsed };

    private readonly ComboBox _rotateMode = Ui.Combo("顺时针90度", "逆时针90度", "180度", "水平翻转", "垂直翻转");
    private readonly CheckBox _rotateLossless = Ui.Chk("无损改元数据（仅旋转有效）", true);
    private readonly TextBlock _clipInfo = Ui.Hint("");

    // ---- GIF / WebP ----
    private readonly PathRow _gifIn = new("视频");
    private readonly PathRow _gifOut = new("输出");
    private readonly ComboBox _gifFmt = Ui.Combo("GIF", "WebP");
    private readonly NumBox _gifFps = Ui.Num(12, 1, 30, 1, 76);
    private readonly NumBox _gifWidth = Ui.Num(480, 120, 1920, 16, 88);
    private readonly TextBox _gifStart = Ui.Tabular(Ui.Text("00:00:00"));
    private readonly NumBox _gifDur = Ui.Num(5, 0, 120, 1, 76);
    private readonly TextBlock _gifInfo = Ui.Hint("");

    // ---- Quick Shrink ----
    private readonly PathRow _shrinkIn = new("视频");
    private readonly PathRow _shrinkOut = new("输出");
    private readonly NumBox _shrinkMb = Ui.Num(25, 1, 4096, 1, 92);
    private readonly TextBlock _shrinkInfo = Ui.Hint("");

    private bool _syncSliders;

    public CommonPage()
    {
        var st = AppState.Current;
        _pic.Text = st.PicImage;
        _pic.Box.PlaceholderText = L.T("选择或拖入图片文件");
        _picAudio.Text = st.PicAudio;
        _picAudio.Box.PlaceholderText = L.T("选择或拖入音频文件");
        _picOut.Text = st.PicOutput;
        _clipIn.Text = st.ClipInput;
        _clipIn.Box.PlaceholderText = L.T("选择或拖入视频文件");
        _clipOut.Text = st.ClipOutput;
        _clipStart.Text = st.ClipStart;
        _clipEnd.Text = st.ClipEnd;
        _gifIn.Text = st.GifInput;
        _gifIn.Box.PlaceholderText = L.T("选择或拖入视频文件");
        _gifOut.Text = st.GifOutput;
        _shrinkIn.Text = st.ShrinkInput;
        _shrinkIn.Box.PlaceholderText = L.T("选择或拖入视频文件");
        _shrinkOut.Text = st.ShrinkOutput;

        // ---- OnePic events ----
        _pic.Box.TextChanged += (_, _) => st.PicImage = _pic.Text;
        _picAudio.Box.TextChanged += (_, _) => st.PicAudio = _picAudio.Text;
        _picOut.Box.TextChanged += (_, _) => st.PicOutput = _picOut.Text;
        _pic.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.ImageFilters);
            if (p != null) { _pic.Text = p; _picInfo.Text = ""; SuggestPicOut(); }
        };
        _picAudio.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.AudioFilters);
            if (p != null) { _picAudio.Text = p; _picInfo.Text = ""; SuggestPicOut(); }
        };
        _picOut.Button.Click += async (_, _) =>
        {
            var name = string.IsNullOrWhiteSpace(_picAudio.Text) ? "onepic" : Path.GetFileNameWithoutExtension(_picAudio.Text);
            var p = await Pick.SaveAsync(name, ".mp4");
            if (p != null) _picOut.Text = p;
        };
        var picGo = Ui.PrimaryBtn("压制", 104);
        picGo.Click += OnOnePic;

        var picPanel = Ui.VStack(5,
            _pic, _picAudio, _picOut,
            Ui.Row(6,
                (Ui.Px(68), Ui.Label("音频码率")), (Ui.Px(94), _picKbps), (Ui.Px(38), Ui.Label("kbps")),
                (Ui.Px(34), Ui.Label("FPS")), (Ui.Px(80), _picFps),
                (Ui.Px(34), Ui.Label("CRF")), (Ui.Px(88), _picCrf),
                (Ui.Star(), Ui.Label(""))),
            Ui.Row(6,
                (Ui.Px(68), Ui.Label("时长限制")), (Ui.Px(94), _picSeconds), (Ui.Auto(), Ui.Hint("0 = 跟随音频")),
                (Ui.Px(64), Ui.Label("画面适配")), (Ui.Px(170), _picFit),
                (Ui.Auto(), _picCopyAudio),
                (Ui.Star(), Ui.Label("")),
                (Ui.Auto(), picGo)),
            _picInfo);

        // ---- Clip & Rotate events ----
        _clipIn.Box.TextChanged += (_, _) => st.ClipInput = _clipIn.Text;
        _clipOut.Box.TextChanged += (_, _) => st.ClipOutput = _clipOut.Text;
        _clipStart.TextChanged += (_, _) =>
        {
            st.ClipStart = _clipStart.Text;
            if (!_syncSliders && Runner.ParseHms(_clipStart.Text) is >= 0 and var sec)
            {
                _syncSliders = true;
                _startSlider.Value = Math.Clamp(sec, _startSlider.Minimum, _startSlider.Maximum);
                _syncSliders = false;
            }
        };
        _clipEnd.TextChanged += (_, _) =>
        {
            st.ClipEnd = _clipEnd.Text;
            if (!_syncSliders && Runner.ParseHms(_clipEnd.Text) is >= 0 and var sec)
            {
                _syncSliders = true;
                _endSlider.Value = Math.Clamp(sec, _endSlider.Minimum, _endSlider.Maximum);
                _syncSliders = false;
            }
        };
        _startSlider.ValueChanged += (_, e) =>
        {
            if (_syncSliders) return;
            _syncSliders = true;
            _clipStart.Text = FormatClock(e.NewValue);
            _syncSliders = false;
        };
        _endSlider.ValueChanged += (_, e) =>
        {
            if (_syncSliders) return;
            _syncSliders = true;
            _clipEnd.Text = FormatClock(e.NewValue);
            _syncSliders = false;
        };

        _clipIn.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.MediaFilters);
            if (p != null) await LoadClipInputAsync(p);
        };
        _clipOut.Button.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_clipIn.Text)) { Ui.ShowError("请先选择视频"); return; }
            var ext = Path.GetExtension(_clipIn.Text);
            var p = await Pick.SaveAsync(Path.GetFileNameWithoutExtension(_clipIn.Text) + "_clip", string.IsNullOrEmpty(ext) ? ".mp4" : ext);
            if (p != null) _clipOut.Text = p;
        };

        _rotateMode.SelectionChanged += (_, _) =>
        {
            var mode = _rotateMode.SelectedItem as string ?? "";
            bool isFlip = mode is "水平翻转" or "垂直翻转";
            _rotateLossless.IsEnabled = !isFlip;
            if (isFlip) _rotateLossless.IsChecked = false;
        };

        var loadPreviewBtn = Ui.Btn("加载预览帧", 104);
        loadPreviewBtn.Click += OnLoadClipPreview;
        var clipGo = Ui.PrimaryBtn("截取", 96);
        clipGo.Click += OnClip;
        var rotGo = Ui.Btn("旋转", 96);
        rotGo.Click += OnRotate;

        _previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        _previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        var pLeft = new Border { Style = S.AppStyle("ListSurfaceBorderStyle"), Padding = new Thickness(12, 10, 12, 10), Child = Ui.VStack(6, Ui.Hint("起始时刻"), _previewStartImg) };
        var pRight = new Border { Style = S.AppStyle("ListSurfaceBorderStyle"), Padding = new Thickness(12, 10, 12, 10), Child = Ui.VStack(6, Ui.Hint("结束时刻"), _previewEndImg) };
        Grid.SetColumn(pLeft, 0); Grid.SetColumn(pRight, 1);
        _previewGrid.Children.Add(pLeft); _previewGrid.Children.Add(pRight);

        var clipPanel = Ui.VStack(5,
            _clipIn, _clipOut,
            Ui.Row(8,
                (Ui.Px(68), Ui.Label("起始时刻")), (Ui.Px(106), _clipStart), (Ui.Star(), _startSlider)),
            Ui.Row(8,
                (Ui.Px(68), Ui.Label("结束时刻")), (Ui.Px(106), _clipEnd), (Ui.Star(), _endSlider)),
            Ui.Row(8,
                (Ui.Px(220), _clipMode), (Ui.Auto(), loadPreviewBtn), (Ui.Star(), Ui.Label("")), (Ui.Auto(), clipGo)),
            _previewGrid,
            Ui.Row(8,
                (Ui.Px(68), Ui.Label("旋转与翻转")), (Ui.Px(136), _rotateMode), (Ui.Star(), _rotateLossless), (Ui.Auto(), rotGo)),
            _clipInfo);

        // ---- GIF / WebP events ----
        _gifIn.Box.TextChanged += (_, _) => st.GifInput = _gifIn.Text;
        _gifOut.Box.TextChanged += (_, _) => st.GifOutput = _gifOut.Text;
        _gifIn.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.MediaFilters);
            if (p != null) SetGifInput(p);
        };
        _gifOut.Button.Click += async (_, _) =>
        {
            var ext = _gifFmt.SelectedIndex == 1 ? ".webp" : ".gif";
            var name = string.IsNullOrWhiteSpace(_gifIn.Text) ? "anim" : Path.GetFileNameWithoutExtension(_gifIn.Text);
            var p = await Pick.SaveAsync(name, ext);
            if (p != null) _gifOut.Text = p;
        };
        _gifFmt.SelectionChanged += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_gifOut.Text))
                _gifOut.Text = Cmd.ChangeExt(_gifOut.Text, _gifFmt.SelectedIndex == 1 ? ".webp" : ".gif");
        };
        _gifStart.Width = 96;
        var gifGo = Ui.PrimaryBtn("生成动图", 104);
        gifGo.Click += OnExportGif;

        var gifPanel = Ui.VStack(5,
            _gifIn, _gifOut,
            Ui.Row(6,
                (Ui.Px(50), Ui.Label("格式")), (Ui.Px(92), _gifFmt),
                (Ui.Px(34), Ui.Label("FPS")), (Ui.Px(80), _gifFps),
                (Ui.Px(64), Ui.Label("宽度(px)")), (Ui.Px(92), _gifWidth),
                (Ui.Px(56), Ui.Label("起始时刻")), (Ui.Px(98), _gifStart),
                (Ui.Px(40), Ui.Label("时长")), (Ui.Px(78), _gifDur),
                (Ui.Star(), Ui.Label("")),
                (Ui.Auto(), gifGo)),
            _gifInfo);

        // ---- Quick Shrink ----
        _shrinkIn.Box.TextChanged += (_, _) => st.ShrinkInput = _shrinkIn.Text;
        _shrinkOut.Box.TextChanged += (_, _) => st.ShrinkOutput = _shrinkOut.Text;
        _shrinkIn.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.MediaFilters);
            if (p != null) SetShrinkInput(p);
        };
        _shrinkOut.Button.Click += async (_, _) =>
        {
            var name = string.IsNullOrWhiteSpace(_shrinkIn.Text) ? "shrink" : Path.GetFileNameWithoutExtension(_shrinkIn.Text) + "_small";
            var p = await Pick.SaveAsync(name, ".mp4");
            if (p != null) _shrinkOut.Text = p;
        };
        Button MbChip(int mb)
        {
            var b = Ui.Btn(mb + " MB", 64);
            b.Click += (_, _) => _shrinkMb.Value = mb;
            return b;
        }
        var shrinkGo = Ui.PrimaryBtn("开始压缩", 104);
        shrinkGo.Click += OnShrink;

        var shrinkPanel = Ui.VStack(5,
            _shrinkIn, _shrinkOut,
            Ui.Row(8,
                (Ui.Px(98), Ui.Label("目标大小 (MB)")), (Ui.Px(96), _shrinkMb),
                (Ui.Auto(), Ui.HStack(4, MbChip(10), MbChip(25), MbChip(50), MbChip(100))),
                (Ui.Star(), Ui.Label("")),
                (Ui.Auto(), shrinkGo)),
            _shrinkInfo);

        var picGroup = Ui.Group("一图流", picPanel, "图片与音频合并为视频，支持时长上限与黑边等比适配。");
        var clipGroup = Ui.Group("快速截取", clipPanel, "支持时间滑块、起止帧预览、关键帧快剪与无损元数据旋转。");
        var gifGroup = Ui.Group("动图转换 (GIF / WebP)", gifPanel, "使用双遍调色板优化（palettegen / paletteuse）导出 GIF 或动态 WebP。");
        var shrinkGroup = Ui.Group("压缩至目标体积", shrinkPanel, "按目标 MB 自动计算码率并两遍编码。");

        // Type-checked drag-and-drop onto each input row (including inside TextBox) and enclosing card
        Ui.AttachPathRowFileDrop(_pic, files =>
        {
            var img = files.FirstOrDefault(Pick.IsImageFile);
            if (img == null)
            {
                _picInfo.Text = L.T("请将图片文件拖入图片输入框（支持 .jpg / .png / .bmp / .gif / .webp）");
                return;
            }
            _pic.Text = img;
            if (files.Count > 1 && files.FirstOrDefault(Pick.IsAudioFile) is { } aud)
                _picAudio.Text = aud;
            _picInfo.Text = "";
            SuggestPicOut();
        }, "拖放图片文件");

        Ui.AttachPathRowFileDrop(_picAudio, files =>
        {
            var aud = files.FirstOrDefault(Pick.IsAudioFile);
            if (aud == null)
            {
                _picInfo.Text = L.T("请将音频文件拖入音频输入框");
                return;
            }
            _picAudio.Text = aud;
            if (files.Count > 1 && files.FirstOrDefault(Pick.IsImageFile) is { } img)
                _pic.Text = img;
            _picInfo.Text = "";
            SuggestPicOut();
        }, "拖放音频文件");

        Ui.AttachFileDrop(picGroup, files =>
        {
            var img = files.FirstOrDefault(Pick.IsImageFile);
            var aud = files.FirstOrDefault(Pick.IsAudioFile);
            if (img == null && aud == null)
            {
                _picInfo.Text = L.T("请拖入图片或音频文件");
                return;
            }
            if (img != null) _pic.Text = img;
            if (aud != null) _picAudio.Text = aud;
            _picInfo.Text = "";
            SuggestPicOut();
        }, "拖放图片或音频文件");

        void HandleClipDrop(System.Collections.Generic.IReadOnlyList<string> files)
        {
            var video = files.FirstOrDefault(Pick.IsMediaFile);
            if (video == null)
            {
                _clipInfo.Text = L.T("请拖入支持的视频文件");
                return;
            }
            _clipInfo.Text = "";
            _ = LoadClipInputAsync(video);
        }
        Ui.AttachPathRowFileDrop(_clipIn, HandleClipDrop, "拖放视频文件");
        Ui.AttachFileDrop(clipGroup, HandleClipDrop, "拖放视频文件");

        void HandleGifDrop(System.Collections.Generic.IReadOnlyList<string> files)
        {
            var video = files.FirstOrDefault(Pick.IsMediaFile);
            if (video == null)
            {
                _gifInfo.Text = L.T("请拖入支持的视频文件");
                return;
            }
            SetGifInput(video);
        }
        Ui.AttachPathRowFileDrop(_gifIn, HandleGifDrop, "拖放视频文件");
        Ui.AttachFileDrop(gifGroup, HandleGifDrop, "拖放视频文件");

        void HandleShrinkDrop(System.Collections.Generic.IReadOnlyList<string> files)
        {
            var video = files.FirstOrDefault(Pick.IsMediaFile);
            if (video == null)
            {
                _shrinkInfo.Text = L.T("请拖入支持的视频文件");
                return;
            }
            SetShrinkInput(video);
        }
        Ui.AttachPathRowFileDrop(_shrinkIn, HandleShrinkDrop, "拖放视频文件");
        Ui.AttachFileDrop(shrinkGroup, HandleShrinkDrop, "拖放视频文件");

        Content = Ui.Page(picGroup, clipGroup, gifGroup, shrinkGroup);

        AppState.Current.ClipInputRequested += OnExternalClipInput;
        Unloaded += (_, _) => AppState.Current.ClipInputRequested -= OnExternalClipInput;

        if (st.ClipMediaInfo != null) ApplyClipDuration(st.ClipMediaInfo.Duration);
    }

    private void OnExternalClipInput(string path) => DispatcherQueue.TryEnqueue(() => _ = LoadClipInputAsync(path));

    private async Task LoadClipInputAsync(string path)
    {
        _clipIn.Text = path;
        var ext = Path.GetExtension(path);
        _clipOut.Text = Cmd.OutputIn(path, "_clip", string.IsNullOrEmpty(ext) ? ".mp4" : ext, "");
        var mi = await Ff.ProbeAsync(path);
        AppState.Current.ClipMediaInfo = mi;
        if (mi != null && mi.Duration > 0)
        {
            ApplyClipDuration(mi.Duration);
            _clipInfo.Text = mi.CompactSummary;
        }
    }

    private void ApplyClipDuration(double dur)
    {
        if (dur <= 0) return;
        _syncSliders = true;
        _startSlider.Maximum = dur;
        _endSlider.Maximum = dur;
        _startSlider.Value = 0;
        _endSlider.Value = dur;
        _clipStart.Text = FormatClock(0);
        _clipEnd.Text = FormatClock(dur);
        _syncSliders = false;
    }

    private static string FormatClock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }

    private void SetGifInput(string path)
    {
        _gifIn.Text = path;
        var ext = _gifFmt.SelectedIndex == 1 ? ".webp" : ".gif";
        _gifOut.Text = Cmd.OutputIn(path, "_anim", ext, "");
        _gifInfo.Text = "";
    }

    private void SetShrinkInput(string path)
    {
        _shrinkIn.Text = path;
        _shrinkOut.Text = Cmd.OutputIn(path, $"_{Ui.IVal(_shrinkMb)}MB", ".mp4", "");
        _shrinkInfo.Text = "";
    }

    private void SuggestPicOut()
    {
        if (string.IsNullOrWhiteSpace(_picAudio.Text)) return;
        _picOut.Text = Cmd.OutputIn(_picAudio.Text, "_onepic", ".mp4", "");
    }

    private void OnOnePic(object sender, RoutedEventArgs e)
    {
        if (Ui.WarnIfInvalid(_pic.Text, "图片")) return;
        if (Ui.WarnIfInvalid(_picAudio.Text, "音频")) return;
        if (Ui.WarnIfInvalid(_picOut.Text, "输出")) return;

        var (fitW, fitH) = _picFit.SelectedIndex switch
        {
            1 => (1920, 1080),
            2 => (1280, 720),
            _ => (0, 0),
        };
        var maxSec = Ui.Val(_picSeconds);
        var args = Cmd.OnePic(_pic.Text, _picAudio.Text, _picOut.Text, Ui.IVal(_picFps), Ui.Val(_picCrf),
            Ui.IVal(_picKbps), _picCopyAudio.IsChecked == true, maxSec, "x264", fitW, fitH);
        var output = _picOut.Text;
        var audio = _picAudio.Text;

        TaskQueue.Current.Enqueue(
            L.T("一图流") + " · " + Path.GetFileName(output),
            async ctx =>
            {
                var mi = await Ff.ProbeAsync(audio, ctx.Token).ConfigureAwait(false);
                ctx.ExpectedSeconds = maxSec > 0 ? Math.Min(maxSec, mi?.Duration ?? maxSec) : (mi?.Duration ?? 0);
                await ctx.RunFfmpegAsync(args).ConfigureAwait(false);
            },
            outputPath: output,
            commandPreview: Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args),
            openWindow: true);
        _picInfo.Text = L.T("已加入任务队列");
    }

    private async void OnLoadClipPreview(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_clipIn.Text) || !File.Exists(_clipIn.Text))
        {
            Ui.ShowError("请先选择视频");
            return;
        }
        if (sender is Button b) b.IsEnabled = false;
        try
        {
            var sSec = Math.Max(0, Runner.ParseHms(_clipStart.Text));
            var eSec = Math.Max(sSec, Runner.ParseHms(_clipEnd.Text));
            var p1 = await Ff.ExtractFrameAsync(_clipIn.Text, sSec, 360);
            var p2 = await Ff.ExtractFrameAsync(_clipIn.Text, Math.Max(0, eSec - 0.1), 360);
            if (p1 != null) _previewStartImg.Source = new BitmapImage(new Uri(p1));
            if (p2 != null) _previewEndImg.Source = new BitmapImage(new Uri(p2));
            _previewGrid.Visibility = (p1 != null || p2 != null) ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            if (sender is Button b2) b2.IsEnabled = true;
        }
    }

    private void OnClip(object sender, RoutedEventArgs e)
    {
        if (Ui.WarnIfInvalid(_clipIn.Text, "视频")) return;
        if (Ui.WarnIfInvalid(_clipOut.Text, "输出")) return;
        var sSec = Runner.ParseHms(_clipStart.Text);
        var eSec = Runner.ParseHms(_clipEnd.Text);
        if (sSec < 0 || eSec <= sSec)
        {
            Ui.ShowError("时间格式应为 00:00:00，且结束时刻大于起始时刻");
            return;
        }

        bool reencode = _clipMode.SelectedIndex == 1;
        var args = Cmd.Clip(_clipIn.Text, _clipOut.Text, _clipStart.Text, _clipEnd.Text, reencode, 22, 160);
        var output = _clipOut.Text;
        TaskQueue.Current.Enqueue(
            L.T("截取") + " · " + Path.GetFileName(_clipIn.Text),
            async ctx =>
            {
                ctx.ExpectedSeconds = eSec - sSec;
                await ctx.RunFfmpegAsync(args).ConfigureAwait(false);
            },
            outputPath: output,
            commandPreview: Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args),
            openWindow: true);
        _clipInfo.Text = L.F("已加入队列（{0}）", "Queued ({0})", reencode ? L.T("帧精确重编码") : L.T("无损快剪（按关键帧，秒出）"));
    }

    private void OnRotate(object sender, RoutedEventArgs e)
    {
        if (Ui.WarnIfInvalid(_clipIn.Text, "视频")) return;
        if (Ui.WarnIfInvalid(_clipOut.Text, "输出")) return;
        var mode = _rotateMode.SelectedItem as string ?? "顺时针90度";
        var lossless = _rotateLossless.IsChecked == true;
        var args = Cmd.Rotate(_clipIn.Text, _clipOut.Text, mode, 22, App.Settings.Threads, lossless);
        var input = _clipIn.Text;
        var output = _clipOut.Text;
        TaskQueue.Current.Enqueue(
            L.T("旋转") + " · " + Path.GetFileName(input),
            async ctx =>
            {
                var mi = await Ff.ProbeAsync(input, ctx.Token).ConfigureAwait(false);
                ctx.ExpectedSeconds = mi?.Duration ?? 0;
                await ctx.RunFfmpegAsync(args).ConfigureAwait(false);
            },
            outputPath: output,
            commandPreview: Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args),
            openWindow: true);
        _clipInfo.Text = L.T("已加入任务队列");
    }

    private void OnExportGif(object sender, RoutedEventArgs e)
    {
        if (Ui.WarnIfInvalid(_gifIn.Text, "视频")) return;
        if (Ui.WarnIfInvalid(_gifOut.Text, "输出")) return;
        var fmt = _gifFmt.SelectedIndex == 1 ? "webp" : "gif";
        var startSec = Math.Max(0, Runner.ParseHms(_gifStart.Text));
        var dur = Ui.Val(_gifDur);
        var args = Cmd.ToAnimatedImage(_gifIn.Text, _gifOut.Text, fmt, Ui.IVal(_gifFps), Ui.IVal(_gifWidth), startSec, dur);
        var input = _gifIn.Text;
        var output = _gifOut.Text;

        TaskQueue.Current.Enqueue(
            $"{fmt.ToUpperInvariant()} · {Path.GetFileName(input)}",
            async ctx =>
            {
                var mi = await Ff.ProbeAsync(input, ctx.Token).ConfigureAwait(false);
                ctx.ExpectedSeconds = dur > 0 ? dur : Math.Max(0, (mi?.Duration ?? 0) - startSec);
                await ctx.RunFfmpegAsync(args).ConfigureAwait(false);
            },
            outputPath: output,
            commandPreview: Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args),
            openWindow: true);
        _gifInfo.Text = L.T("已加入任务队列");
    }

    private void OnShrink(object sender, RoutedEventArgs e)
    {
        if (Ui.WarnIfInvalid(_shrinkIn.Text, "视频")) return;
        if (Ui.WarnIfInvalid(_shrinkOut.Text, "输出")) return;
        var input = _shrinkIn.Text;
        var output = _shrinkOut.Text;
        var targetMb = Ui.Val(_shrinkMb);

        TaskQueue.Current.Enqueue(
            L.F("压缩至 {0:0.#} MB · {1}", "Shrink to {0:0.#} MB · {1}", targetMb, Path.GetFileName(input)),
            async ctx =>
            {
                var mi = await Ff.ProbeAsync(input, ctx.Token).ConfigureAwait(false);
                var dur = mi?.Duration ?? 0;
                if (dur <= 0) throw new InvalidOperationException(L.T("无法读取视频时长，请确认 ffprobe 可用。"));
                var job = new Cmd.VideoJob
                {
                    Input = input,
                    Output = output,
                    Container = "mp4",
                    Encoder = "x264",
                    RateMode = "targetsize",
                    TargetSizeMb = targetMb,
                    SourceDuration = dur,
                    Speed = "medium",
                    AudioMode = "aac",
                    AudioBitrate = targetMb <= 15 ? 96 : 128,
                    Threads = App.Settings.Threads,
                };
                ctx.ExpectedSeconds = dur;
                ctx.ExpectedFrames = mi?.Video is { Fps: > 0 } v ? dur * v.Fps : 0;
                await ctx.RunVideoJobAsync(job).ConfigureAwait(false);
            },
            outputPath: output,
            openWindow: true);
        _shrinkInfo.Text = L.T("已加入任务队列");
    }
}
