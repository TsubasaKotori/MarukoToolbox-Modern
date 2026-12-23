using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MarukoToolbox.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace MarukoToolbox.Pages;

/// <summary>
/// Classic MarukoToolbox Utilities page modernized:
/// 1) OnePic (Image + Audio) with real duration cap & aspect-safe fit
/// 2) Visual Quick Trim with constrained timeline sliders, frame previews, and Lossless vs Re-encode switch
/// 3) Dedicated Rotate & Flip card with lossless metadata rotation default
/// 4) Animated GIF / WebP exporter (palette-optimized, narrow-safe 2-row controls)
/// 5) Shrink to Target Size (MB) with auto-synced output naming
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

    // ---- Visual Trim ----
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
    private readonly TextBlock _clipInfo = Ui.Hint("");

    // ---- Rotate & Flip (dedicated card) ----
    private readonly PathRow _rotIn = new("视频");
    private readonly PathRow _rotOut = new("输出");
    private readonly ComboBox _rotateMode = Ui.Combo("顺时针90度", "逆时针90度", "180度", "水平翻转", "垂直翻转");
    private readonly CheckBox _rotateLossless = Ui.Chk("无损改元数据（仅旋转有效）", true);
    private readonly TextBlock _rotInfo = Ui.Hint("");

    // ---- GIF / WebP ----
    private readonly PathRow _gifIn = new("视频");
    private readonly PathRow _gifOut = new("输出");
    private readonly ComboBox _gifFmt = Ui.Combo("GIF", "WebP");
    private readonly NumBox _gifFps = Ui.Num(12, 1, 30, 1, 80);
    private readonly NumBox _gifWidth = Ui.Num(480, 120, 1920, 16, 88);
    private readonly TextBox _gifStart = Ui.Tabular(Ui.Text("00:00:00"));
    private readonly NumBox _gifDur = Ui.Num(5, 0, 120, 1, 80);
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

        _rotIn.Text = st.RotateInput;
        _rotIn.Box.PlaceholderText = L.T("选择或拖入视频文件");
        _rotOut.Text = st.RotateOutput;

        _gifIn.Text = st.GifInput;
        _gifIn.Box.PlaceholderText = L.T("选择或拖入视频文件");
        _gifOut.Text = st.GifOutput;

        _shrinkIn.Text = st.ShrinkInput;
        _shrinkIn.Box.PlaceholderText = L.T("选择或拖入视频文件");
        _shrinkOut.Text = st.ShrinkOutput;

        // Restore option controls from AppState (the page is rebuilt when navigating back).
        _picKbps.Value = st.PicKbps;
        _picFps.Value = st.PicFps;
        _picCrf.Value = st.PicCrf;
        _picSeconds.Value = st.PicSeconds;
        if (st.PicFitIndex >= 0 && st.PicFitIndex < _picFit.Items.Count) _picFit.SelectedIndex = st.PicFitIndex;
        _picCopyAudio.IsChecked = st.PicCopyAudio;
        if (st.ClipModeIndex >= 0 && st.ClipModeIndex < _clipMode.Items.Count) _clipMode.SelectedIndex = st.ClipModeIndex;
        if (st.RotateModeIndex >= 0 && st.RotateModeIndex < _rotateMode.Items.Count) _rotateMode.SelectedIndex = st.RotateModeIndex;
        _rotateLossless.IsChecked = st.RotateLossless;
        if (st.GifFormatIndex >= 0 && st.GifFormatIndex < _gifFmt.Items.Count) _gifFmt.SelectedIndex = st.GifFormatIndex;
        _gifFps.Value = st.GifFps;
        _gifWidth.Value = st.GifWidth;
        _gifStart.Text = st.GifStart;
        _gifDur.Value = st.GifDuration;
        _shrinkMb.Value = st.ShrinkMb;
        var restoredRotateMode = _rotateMode.SelectedItem as string ?? "";
        var restoredFlip = restoredRotateMode is "水平翻转" or "垂直翻转";
        _rotateLossless.IsEnabled = !restoredFlip;
        _rotateLossless.Opacity = restoredFlip ? 0.45 : 1;

        Button MakeActionBtn(string text, double minW = 104)
        {
            var b = Ui.Btn(text, double.NaN);
            b.MinWidth = minW;
            b.Padding = new Thickness(16, 4, 16, 4);
            b.FontWeight = FontWeights.SemiBold;
            b.HorizontalAlignment = HorizontalAlignment.Right;
            return b;
        }

        Button MakeClearBtn(Action onClear)
        {
            var b = Ui.Btn("清空", double.NaN);
            b.MinWidth = 0;
            b.Height = 28;
            b.MinHeight = 28;
            b.Padding = new Thickness(10, 0, 10, 0);
            b.CornerRadius = new CornerRadius(5);
            b.Click += (_, _) => onClear();
            return b;
        }

        // ---- 1. OnePic ----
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
            var name = string.IsNullOrWhiteSpace(_picAudio.Text) ? "onepic" : Path.GetFileNameWithoutExtension(_picAudio.Text) + "_onepic";
            var p = await Pick.SaveAsync(name, ".mp4");
            if (p != null) _picOut.Text = p;
        };
        var picGo = MakeActionBtn("压制");
        picGo.Click += OnOnePic;

        var picPanel = Ui.VStack(6,
            _pic, _picAudio, _picOut,
            Ui.Row(8,
                (Ui.Px(68), Ui.Label("音频码率")), (Ui.Px(94), _picKbps), (Ui.Auto(), Ui.Label("kbps")),
                (Ui.Px(12), new Border()),
                (Ui.Px(34), Ui.Label("FPS")), (Ui.Px(80), _picFps),
                (Ui.Px(12), new Border()),
                (Ui.Px(34), Ui.Label("CRF")), (Ui.Px(88), _picCrf),
                (Ui.Star(), new Border())),
            Ui.Row(8,
                (Ui.Px(68), Ui.Label("时长限制")), (Ui.Px(94), _picSeconds), (Ui.Auto(), Ui.Hint("0 = 跟随音频")),
                (Ui.Px(12), new Border()),
                (Ui.Px(68), Ui.Label("画面适配")), (Ui.Px(170), _picFit),
                (Ui.Star(), new Border())),
            Ui.Row(8,
                (Ui.Star(), _picCopyAudio),
                (Ui.Auto(), picGo)),
            _picInfo);

        // ---- 2. Visual Quick Trim ----
        _clipIn.Box.TextChanged += (_, _) => st.ClipInput = _clipIn.Text;
        _clipOut.Box.TextChanged += (_, _) => st.ClipOutput = _clipOut.Text;
        _clipStart.TextChanged += (_, _) =>
        {
            st.ClipStart = _clipStart.Text;
            if (!_syncSliders && Runner.ParseHms(_clipStart.Text) is >= 0 and var sec)
            {
                _syncSliders = true;
                _startSlider.Value = Math.Clamp(sec, _startSlider.Minimum, _startSlider.Maximum);
                if (_startSlider.Value > _endSlider.Value)
                {
                    _endSlider.Value = _startSlider.Value;
                    _clipEnd.Text = FormatClock(_endSlider.Value);
                }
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
                if (_endSlider.Value < _startSlider.Value)
                {
                    _startSlider.Value = _endSlider.Value;
                    _clipStart.Text = FormatClock(_startSlider.Value);
                }
                _syncSliders = false;
            }
        };
        _startSlider.ValueChanged += (_, e) =>
        {
            if (_syncSliders) return;
            _syncSliders = true;
            _clipStart.Text = FormatClock(e.NewValue);
            if (e.NewValue > _endSlider.Value)
            {
                _endSlider.Value = e.NewValue;
                _clipEnd.Text = FormatClock(e.NewValue);
            }
            _syncSliders = false;
        };
        _endSlider.ValueChanged += (_, e) =>
        {
            if (_syncSliders) return;
            _syncSliders = true;
            _clipEnd.Text = FormatClock(e.NewValue);
            if (e.NewValue < _startSlider.Value)
            {
                _startSlider.Value = e.NewValue;
                _clipStart.Text = FormatClock(e.NewValue);
            }
            _syncSliders = false;
        };

        _clipIn.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.MediaFilters);
            if (p != null) await LoadClipInputAsync(p);
        };
        _clipOut.Button.Click += async (_, _) =>
        {
            var ext = string.IsNullOrWhiteSpace(_clipIn.Text) ? ".mp4" : Path.GetExtension(_clipIn.Text);
            var p = await Pick.SaveAsync(string.IsNullOrWhiteSpace(_clipIn.Text) ? "clip" : Path.GetFileNameWithoutExtension(_clipIn.Text) + "_clip", string.IsNullOrEmpty(ext) ? ".mp4" : ext);
            if (p != null) _clipOut.Text = p;
        };

        var loadPreviewBtn = Ui.Btn("加载预览帧", 104);
        loadPreviewBtn.Click += OnLoadClipPreview;
        var clipGo = MakeActionBtn("截取", 96);
        clipGo.Click += OnClip;

        _previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        _previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        var pLeft = new Border { Style = S.AppStyle("ListSurfaceBorderStyle"), Padding = new Thickness(12, 10, 12, 10), Child = Ui.VStack(6, Ui.Hint("起始时刻"), _previewStartImg) };
        var pRight = new Border { Style = S.AppStyle("ListSurfaceBorderStyle"), Padding = new Thickness(12, 10, 12, 10), Child = Ui.VStack(6, Ui.Hint("结束时刻"), _previewEndImg) };
        Grid.SetColumn(pLeft, 0); Grid.SetColumn(pRight, 1);
        _previewGrid.Children.Add(pLeft); _previewGrid.Children.Add(pRight);

        var clipPanel = Ui.VStack(6,
            _clipIn, _clipOut,
            Ui.Row(8,
                (Ui.Px(68), Ui.Label("起始时刻")), (Ui.Px(106), _clipStart), (Ui.Star(), _startSlider)),
            Ui.Row(8,
                (Ui.Px(68), Ui.Label("结束时刻")), (Ui.Px(106), _clipEnd), (Ui.Star(), _endSlider)),
            Ui.Row(8,
                (Ui.Px(220), _clipMode), (Ui.Auto(), loadPreviewBtn), (Ui.Star(), new Border()), (Ui.Auto(), clipGo)),
            _previewGrid,
            _clipInfo);

        // ---- 3. Dedicated Rotate & Flip ----
        _rotIn.Box.TextChanged += (_, _) => st.RotateInput = _rotIn.Text;
        _rotOut.Box.TextChanged += (_, _) => st.RotateOutput = _rotOut.Text;
        _rotIn.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.MediaFilters);
            if (p != null) SetRotateInput(p);
        };
        _rotOut.Button.Click += async (_, _) =>
        {
            var ext = string.IsNullOrWhiteSpace(_rotIn.Text) ? ".mp4" : Path.GetExtension(_rotIn.Text);
            var p = await Pick.SaveAsync(string.IsNullOrWhiteSpace(_rotIn.Text) ? "rotated" : Path.GetFileNameWithoutExtension(_rotIn.Text) + "_rot", string.IsNullOrEmpty(ext) ? ".mp4" : ext);
            if (p != null) _rotOut.Text = p;
        };
        _rotateMode.SelectionChanged += (_, _) =>
        {
            var mode = _rotateMode.SelectedItem as string ?? "";
            bool isFlip = mode is "水平翻转" or "垂直翻转";
            _rotateLossless.IsEnabled = !isFlip;
            _rotateLossless.Opacity = isFlip ? 0.45 : 1;
            if (isFlip) _rotateLossless.IsChecked = false;
        };
        var rotGo = MakeActionBtn("旋转", 96);
        rotGo.Click += OnRotate;

        var rotPanel = Ui.VStack(6,
            _rotIn, _rotOut,
            Ui.Row(8,
                (Ui.Px(68), Ui.Label("旋转与翻转")), (Ui.Px(140), _rotateMode),
                (Ui.Star(), _rotateLossless),
                (Ui.Auto(), rotGo)),
            _rotInfo);

        // ---- 4. GIF / WebP (narrow-safe 2-row controls) ----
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
        _gifStart.Width = 104;
        var gifGo = MakeActionBtn("生成动图");
        gifGo.Click += OnExportGif;

        var gifPanel = Ui.VStack(6,
            _gifIn, _gifOut,
            Ui.Row(8,
                (Ui.Px(68), Ui.Label("格式")), (Ui.Px(104), _gifFmt),
                (Ui.Px(12), new Border()),
                (Ui.Px(34), Ui.Label("FPS")), (Ui.Px(84), _gifFps),
                (Ui.Px(12), new Border()),
                (Ui.Px(68), Ui.Label("宽度(px)")), (Ui.Px(92), _gifWidth),
                (Ui.Star(), new Border())),
            Ui.Row(8,
                (Ui.Px(68), Ui.Label("起始时刻")), (Ui.Px(104), _gifStart),
                (Ui.Px(12), new Border()),
                (Ui.Px(40), Ui.Label("时长")), (Ui.Px(84), _gifDur),
                (Ui.Star(), new Border()),
                (Ui.Auto(), gifGo)),
            _gifInfo);

        // ---- 5. Shrink to Target Size ----
        _shrinkIn.Box.TextChanged += (_, _) => st.ShrinkInput = _shrinkIn.Text;
        _shrinkOut.Box.TextChanged += (_, _) => st.ShrinkOutput = _shrinkOut.Text;
        _shrinkIn.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.MediaFilters);
            if (p != null) SetShrinkInput(p);
        };
        _shrinkOut.Button.Click += async (_, _) =>
        {
            var name = string.IsNullOrWhiteSpace(_shrinkIn.Text) ? "shrink" : Path.GetFileNameWithoutExtension(_shrinkIn.Text) + $"_{Ui.IVal(_shrinkMb)}MB";
            var p = await Pick.SaveAsync(name, ".mp4");
            if (p != null) _shrinkOut.Text = p;
        };
        _shrinkMb.ValueChanged += (_, _) => SyncShrinkOutputName();
        Button MbChip(int mb)
        {
            var b = Ui.Btn(mb + " MB", 64);
            b.Click += (_, _) => { _shrinkMb.Value = mb; SyncShrinkOutputName(); };
            return b;
        }
        var shrinkGo = MakeActionBtn("开始压缩");
        shrinkGo.Click += OnShrink;

        var shrinkPanel = Ui.VStack(6,
            _shrinkIn, _shrinkOut,
            Ui.Row(8,
                (Ui.Px(98), Ui.Label("目标大小 (MB)")), (Ui.Px(96), _shrinkMb),
                (Ui.Auto(), Ui.HStack(4, MbChip(10), MbChip(25), MbChip(50), MbChip(100))),
                (Ui.Star(), new Border()),
                (Ui.Auto(), shrinkGo)),
            _shrinkInfo);

        var picGroup = Ui.Group("一图流", picPanel, "图片与音频合并为视频，支持时长上限与黑边等比适配。",
            MakeClearBtn(() => { _pic.Text = ""; _picAudio.Text = ""; _picOut.Text = ""; _picInfo.Text = ""; }));
        var clipGroup = Ui.Group("快速截取", clipPanel, "支持时间滑块、起止帧预览与关键帧快剪 / 重编码。",
            MakeClearBtn(() =>
            {
                _clipIn.Text = ""; _clipOut.Text = ""; _clipInfo.Text = "";
                AppState.Current.ClipMediaInfo = null;
                _previewStartImg.Source = null; _previewEndImg.Source = null;
                _previewGrid.Visibility = Visibility.Collapsed;
            }));
        var rotGroup = Ui.Group("旋转与翻转", rotPanel, "无损改元数据或重编码旋转 / 翻转视频。",
            MakeClearBtn(() => { _rotIn.Text = ""; _rotOut.Text = ""; _rotInfo.Text = ""; }));
        var gifGroup = Ui.Group("动图转换 (GIF / WebP)", gifPanel, "使用双遍调色板优化（palettegen / paletteuse）导出 GIF 或动态 WebP。",
            MakeClearBtn(() => { _gifIn.Text = ""; _gifOut.Text = ""; _gifInfo.Text = ""; }));
        var shrinkGroup = Ui.Group("压缩至目标体积", shrinkPanel, "按目标 MB 自动计算码率并两遍编码。",
            MakeClearBtn(() => { _shrinkIn.Text = ""; _shrinkOut.Text = ""; _shrinkInfo.Text = ""; }));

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
            if (video == null) { _clipInfo.Text = L.T("请拖入支持的视频文件"); return; }
            _clipInfo.Text = "";
            _ = LoadClipInputAsync(video);
        }
        Ui.AttachPathRowFileDrop(_clipIn, HandleClipDrop, "拖放视频文件");
        Ui.AttachFileDrop(clipGroup, HandleClipDrop, "拖放视频文件");

        void HandleRotDrop(System.Collections.Generic.IReadOnlyList<string> files)
        {
            var video = files.FirstOrDefault(Pick.IsMediaFile);
            if (video == null) { _rotInfo.Text = L.T("请拖入支持的视频文件"); return; }
            SetRotateInput(video);
        }
        Ui.AttachPathRowFileDrop(_rotIn, HandleRotDrop, "拖放视频文件");
        Ui.AttachFileDrop(rotGroup, HandleRotDrop, "拖放视频文件");

        void HandleGifDrop(System.Collections.Generic.IReadOnlyList<string> files)
        {
            var video = files.FirstOrDefault(Pick.IsMediaFile);
            if (video == null) { _gifInfo.Text = L.T("请拖入支持的视频文件"); return; }
            SetGifInput(video);
        }
        Ui.AttachPathRowFileDrop(_gifIn, HandleGifDrop, "拖放视频文件");
        Ui.AttachFileDrop(gifGroup, HandleGifDrop, "拖放视频文件");

        void HandleShrinkDrop(System.Collections.Generic.IReadOnlyList<string> files)
        {
            var video = files.FirstOrDefault(Pick.IsMediaFile);
            if (video == null) { _shrinkInfo.Text = L.T("请拖入支持的视频文件"); return; }
            SetShrinkInput(video);
        }
        Ui.AttachPathRowFileDrop(_shrinkIn, HandleShrinkDrop, "拖放视频文件");
        Ui.AttachFileDrop(shrinkGroup, HandleShrinkDrop, "拖放视频文件");

        Content = Ui.Page(picGroup, clipGroup, rotGroup, gifGroup, shrinkGroup);

        SubscribeEvents();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        if (st.ClipMediaInfo != null) ApplyClipDuration(st.ClipMediaInfo.Duration);
    }

    private bool _subscribed;
    private CancellationTokenSource? _previewCts;

    private void SubscribeEvents()
    {
        if (_subscribed) return;
        _subscribed = true;
        AppState.Current.ClipInputRequested += OnExternalClipInput;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SubscribeEvents();
        var pending = AppState.Current.ClipInput;
        if (!string.IsNullOrWhiteSpace(pending) &&
            !string.Equals(_clipIn.Text, pending, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(pending))
        {
            _ = LoadClipInputAsync(pending);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CaptureOptions();
        if (_subscribed)
        {
            _subscribed = false;
            AppState.Current.ClipInputRequested -= OnExternalClipInput;
        }
        CancelPreview();
    }

    private void CaptureOptions()
    {
        var st = AppState.Current;
        st.PicKbps = _picKbps.Value;
        st.PicFps = _picFps.Value;
        st.PicCrf = _picCrf.Value;
        st.PicSeconds = _picSeconds.Value;
        st.PicFitIndex = _picFit.SelectedIndex;
        st.PicCopyAudio = _picCopyAudio.IsChecked == true;
        st.ClipModeIndex = _clipMode.SelectedIndex;
        st.RotateModeIndex = _rotateMode.SelectedIndex;
        st.RotateLossless = _rotateLossless.IsChecked == true;
        st.GifFormatIndex = _gifFmt.SelectedIndex;
        st.GifFps = _gifFps.Value;
        st.GifWidth = _gifWidth.Value;
        st.GifStart = _gifStart.Text;
        st.GifDuration = _gifDur.Value;
        st.ShrinkMb = _shrinkMb.Value;
    }

    private void CancelPreview()
    {
        var cts = _previewCts;
        _previewCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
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

    private void SetRotateInput(string path)
    {
        _rotIn.Text = path;
        var ext = Path.GetExtension(path);
        _rotOut.Text = Cmd.OutputIn(path, "_rot", string.IsNullOrEmpty(ext) ? ".mp4" : ext, "");
        _rotInfo.Text = "";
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

    private void SyncShrinkOutputName()
    {
        if (string.IsNullOrWhiteSpace(_shrinkIn.Text)) return;
        var baseName = Path.GetFileNameWithoutExtension(_shrinkIn.Text);
        var curName = Path.GetFileNameWithoutExtension(_shrinkOut.Text ?? "");
        if (string.IsNullOrWhiteSpace(curName) || curName.StartsWith(baseName + "_", StringComparison.OrdinalIgnoreCase))
            _shrinkOut.Text = Cmd.OutputIn(_shrinkIn.Text, $"_{Ui.IVal(_shrinkMb)}MB", ".mp4", "");
    }

    private void SuggestPicOut()
    {
        if (string.IsNullOrWhiteSpace(_picAudio.Text)) return;
        _picOut.Text = Cmd.OutputIn(_picAudio.Text, "_onepic", ".mp4", "");
    }

    private void OnOnePic(object sender, RoutedEventArgs e)
    {
        if (!Ui.ValidateIoPaths(_pic.Text, _picOut.Text, "图片", "输出")) return;
        if (!Ui.ValidateIoPaths(_picAudio.Text, _picOut.Text, "音频", "输出")) return;
        if (!Ui.CheckFfmpegAvailable()) return;

        var (fitW, fitH) = _picFit.SelectedIndex switch
        {
            1 => (1920, 1080),
            2 => (1280, 720),
            _ => (0, 0),
        };
        var maxSec = Ui.Val(_picSeconds);
        bool copyAudio = _picCopyAudio.IsChecked == true;
        bool forcedTranscode = false;
        if (copyAudio && _picOut.Text.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) && !Cmd.CanCopyAudioIntoMp4(_picAudio.Text))
        {
            copyAudio = false;
            forcedTranscode = true;
        }
        var args = Cmd.OnePic(_pic.Text, _picAudio.Text, _picOut.Text, Ui.IVal(_picFps), Ui.Val(_picCrf),
            Ui.IVal(_picKbps), copyAudio, maxSec, "x264", fitW, fitH);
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
        _picInfo.Text = forcedTranscode
            ? L.T("所选音频格式不支持直接封装进 MP4，已自动转为 AAC 并加入队列")
            : L.T("已加入任务队列");
    }

    private async void OnLoadClipPreview(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_clipIn.Text) || !File.Exists(_clipIn.Text))
        {
            Ui.ShowError("请先选择视频");
            return;
        }
        if (!Ui.CheckFfmpegAvailable()) return;

        CancelPreview();
        _previewCts = new CancellationTokenSource();
        var ct = _previewCts.Token;

        if (sender is Button b) b.IsEnabled = false;
        _clipInfo.Text = L.T("正在提取预览帧…");
        try
        {
            var sSec = Math.Max(0, Runner.ParseHms(_clipStart.Text));
            var eSec = Math.Max(sSec, Runner.ParseHms(_clipEnd.Text));
            var t1 = Ff.ExtractFrameAsync(_clipIn.Text, sSec, 360, ct: ct);
            var t2 = Ff.ExtractFrameAsync(_clipIn.Text, Math.Max(0, eSec - 0.1), 360, ct: ct);
            var results = await Task.WhenAll(t1, t2);
            if (ct.IsCancellationRequested) return;
            var p1 = results[0];
            var p2 = results[1];
            if (p1 != null) _previewStartImg.Source = new BitmapImage(new Uri(p1));
            if (p2 != null) _previewEndImg.Source = new BitmapImage(new Uri(p2));
            bool ok = p1 != null || p2 != null;
            _previewGrid.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
            _clipInfo.Text = ok
                ? L.T("预览已更新")
                : L.T("预览帧提取失败，请确认视频可读且 ffmpeg 可用");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _clipInfo.Text = L.T("失败") + ": " + ex.Message; }
        finally
        {
            if (sender is Button b2) b2.IsEnabled = true;
        }
    }

    private void OnClip(object sender, RoutedEventArgs e)
    {
        if (!Ui.ValidateIoPaths(_clipIn.Text, _clipOut.Text, "视频", "输出")) return;
        if (!Ui.CheckFfmpegAvailable()) return;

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
        _clipInfo.Text = L.F("已加入队列（{0}）", "Queued ({0})", reencode ? L.T("帧精确重编码") : L.T("无损快剪（按关键帧）"));
    }

    private void OnRotate(object sender, RoutedEventArgs e)
    {
        if (!Ui.ValidateIoPaths(_rotIn.Text, _rotOut.Text, "视频", "输出")) return;
        if (!Ui.CheckFfmpegAvailable()) return;

        var mode = _rotateMode.SelectedItem as string ?? "顺时针90度";
        var lossless = _rotateLossless.IsChecked == true;
        var args = Cmd.Rotate(_rotIn.Text, _rotOut.Text, mode, 22, App.Settings.Threads, lossless);
        var input = _rotIn.Text;
        var output = _rotOut.Text;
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
        var outExt = Path.GetExtension(output).ToLowerInvariant();
        bool isFlip = mode is "水平翻转" or "垂直翻转";
        _rotInfo.Text = lossless && !isFlip && outExt is not (".mp4" or ".mov")
            ? L.T("已加入任务队列（非 MP4/MOV 容器的无损旋转标记因播放器兼容性而异）")
            : L.T("已加入任务队列");
    }

    private void OnExportGif(object sender, RoutedEventArgs e)
    {
        if (!Ui.ValidateIoPaths(_gifIn.Text, _gifOut.Text, "视频", "输出")) return;
        if (!Ui.CheckFfmpegAvailable()) return;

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
        if (!Ui.ValidateIoPaths(_shrinkIn.Text, _shrinkOut.Text, "视频", "输出")) return;
        if (!Ui.CheckFfmpegAvailable()) return;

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
                bool hasAudio = mi?.Audios.Count > 0;
                int audioKbps = targetMb <= 15 ? 96 : 128;
                double rawTotalKbps = targetMb * 8192.0 * 0.97 / dur;
                double rawVideoKbps = rawTotalKbps - (hasAudio ? audioKbps : 0);
                if (rawVideoKbps < 100)
                {
                    ctx.Log(L.F("提示：视频较长或目标体积过小（估算码率 {0:0} kbps），已按最低 100 kbps 压制，成品可能略大于目标体积。",
                        "Notice: video is too long for target size (estimated {0:0} kbps); clamped to 100 kbps minimum so output may exceed target.",
                        Math.Max(0, rawVideoKbps)));
                }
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
                    AudioMode = hasAudio ? "aac" : "none",
                    AudioBitrate = audioKbps,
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
