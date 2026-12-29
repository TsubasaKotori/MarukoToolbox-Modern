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

    private bool _syncSliders;
    private bool _savedRotateLossless = true;
    private bool _unloaded;
    private string? _lastStartPng;
    private string? _lastEndPng;
    private CancellationTokenSource? _clipProbeCts;

    public CommonPage()
    {
        var st = AppState.Current;
        _pic.Text = st.PicImage;
        _pic.Box.PlaceholderText = L.T("选择或拖入图片文件");
        _picAudio.Text = st.PicAudio;
        _picAudio.Box.PlaceholderText = L.T("选择或拖入音频文件");
        _picOut.Text = st.PicOutput;
        _picOut.Box.PlaceholderText = L.T("留空则输出到源文件同目录");

        _clipIn.Text = st.ClipInput;
        _clipIn.Box.PlaceholderText = L.T("选择或拖入视频文件");
        _clipOut.Text = st.ClipOutput;
        _clipOut.Box.PlaceholderText = L.T("留空则输出到源文件同目录");
        _clipStart.Text = st.ClipStart;
        _clipEnd.Text = st.ClipEnd;

        _rotIn.Text = st.RotateInput;
        _rotIn.Box.PlaceholderText = L.T("选择或拖入视频文件");
        _rotOut.Text = st.RotateOutput;
        _rotOut.Box.PlaceholderText = L.T("留空则输出到源文件同目录");

        _gifIn.Text = st.GifInput;
        _gifIn.Box.PlaceholderText = L.T("选择或拖入视频文件");
        _gifOut.Text = st.GifOutput;
        _gifOut.Box.PlaceholderText = L.T("留空则输出到源文件同目录");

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
            var b = Ui.ClearBtn();
            b.Click += (_, _) => onClear();
            return b;
        }

        double lbl = Ui.UniformLabelWidth(68, 124, "音频码率", "时长限制", "起始时刻", "结束时刻", "旋转与翻转", "格式");
        double fitLbl = Ui.UniformLabelWidth(68, 112, "画面适配");
        double picFitW = Ui.UniformComboWidth(170, 240, _picFit);
        double clipModeW = Ui.UniformComboWidth(220, 280, _clipMode);
        double rotModeW = Ui.UniformComboWidth(140, 200, _rotateMode);
        double gifMidLbl = Ui.UniformLabelWidth(40, 96, "FPS", "时长");
        double gifWidthLbl = Ui.UniformLabelWidth(68, 108, "宽度(px)");
        double gifFmtW = Ui.UniformComboWidth(104, 148, _gifFmt);

        // ---- 1. OnePic ----
        _pic.Box.TextChanged += (_, _) => st.PicImage = _pic.Text;
        _picAudio.Box.TextChanged += (_, _) => st.PicAudio = _picAudio.Text;
        _picOut.Box.TextChanged += (_, _) => st.PicOutput = _picOut.Text;
        void UpdatePicCopyAudioUi()
        {
            bool copy = _picCopyAudio.IsChecked == true;
            _picKbps.IsEnabled = !copy;
            _picKbps.Opacity = copy ? 0.45 : 1;
        }
        _picCopyAudio.Checked += (_, _) => UpdatePicCopyAudioUi();
        _picCopyAudio.Unchecked += (_, _) => UpdatePicCopyAudioUi();
        UpdatePicCopyAudioUi();

        _pic.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.ImageFilters);
            if (p != null) { _pic.Text = p; _picInfo.Text = ""; if (string.IsNullOrWhiteSpace(_picOut.Text)) SuggestPicOut(); }
        };
        _picAudio.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.AudioFilters);
            if (p != null) { _picAudio.Text = p; _picInfo.Text = ""; SuggestPicOut(); }
        };
        _picOut.Button.Click += async (_, _) =>
        {
            var rawAudio = Cmd.NormalizePath(_picAudio.Text);
            var name = string.IsNullOrWhiteSpace(rawAudio) ? "onepic" : Path.GetFileNameWithoutExtension(rawAudio) + "_onepic";
            var p = await Pick.SaveAsync(name, ".mp4");
            if (p != null) _picOut.Text = p;
        };
        var picGo = MakeActionBtn("压制");
        picGo.Click += OnOnePic;

        var picPanel = Ui.VStack(6,
            _pic, _picAudio, _picOut,
            Ui.Row(8,
                (Ui.Px(lbl), Ui.Label("音频码率")), (Ui.Px(94), _picKbps), (Ui.Auto(), Ui.Label("kbps")),
                (Ui.Px(12), new Border()),
                (Ui.Px(34), Ui.Label("FPS")), (Ui.Px(80), _picFps),
                (Ui.Px(12), new Border()),
                (Ui.Px(34), Ui.Label("CRF")), (Ui.Px(88), _picCrf),
                (Ui.Star(), new Border())),
            Ui.Row(8,
                (Ui.Px(lbl), Ui.Label("时长限制")), (Ui.Px(94), _picSeconds), (Ui.Auto(), Ui.Hint("0 = 跟随音频")),
                (Ui.Px(12), new Border()),
                (Ui.Px(fitLbl), Ui.Label("画面适配")), (Ui.Px(picFitW), _picFit),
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
                if (sec > _startSlider.Maximum)
                {
                    _startSlider.Maximum = sec;
                    _endSlider.Maximum = Math.Max(_endSlider.Maximum, sec);
                }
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
                if (sec > _endSlider.Maximum)
                {
                    _endSlider.Maximum = sec;
                    _startSlider.Maximum = Math.Max(_startSlider.Maximum, sec);
                }
                _endSlider.Value = Math.Clamp(sec, _endSlider.Minimum, _endSlider.Maximum);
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
            var rawIn = Cmd.NormalizePath(_clipIn.Text);
            var ext = string.IsNullOrWhiteSpace(rawIn) ? ".mp4" : Path.GetExtension(rawIn);
            var p = await Pick.SaveAsync(string.IsNullOrWhiteSpace(rawIn) ? "clip" : Path.GetFileNameWithoutExtension(rawIn) + "_clip", string.IsNullOrEmpty(ext) ? ".mp4" : ext);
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
                (Ui.Px(lbl), Ui.Label("起始时刻")), (Ui.Px(106), _clipStart), (Ui.Star(), _startSlider)),
            Ui.Row(8,
                (Ui.Px(lbl), Ui.Label("结束时刻")), (Ui.Px(106), _clipEnd), (Ui.Star(), _endSlider)),
            Ui.Row(8,
                (Ui.Px(clipModeW), _clipMode), (Ui.Auto(), loadPreviewBtn), (Ui.Star(), new Border()), (Ui.Auto(), clipGo)),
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
            var rawIn = Cmd.NormalizePath(_rotIn.Text);
            var ext = string.IsNullOrWhiteSpace(rawIn) ? ".mp4" : Path.GetExtension(rawIn);
            var p = await Pick.SaveAsync(string.IsNullOrWhiteSpace(rawIn) ? "rotated" : Path.GetFileNameWithoutExtension(rawIn) + "_rot", string.IsNullOrEmpty(ext) ? ".mp4" : ext);
            if (p != null) _rotOut.Text = p;
        };
        var rotGo = MakeActionBtn("旋转", 96);
        rotGo.Click += OnRotate;
        _savedRotateLossless = st.RotateLossless;
        void UpdateRotateModeUi()
        {
            var mode = _rotateMode.SelectedItem as string ?? "";
            bool isFlip = mode is "水平翻转" or "垂直翻转";
            _rotateLossless.IsEnabled = !isFlip;
            _rotateLossless.Opacity = isFlip ? 0.45 : 1;
            if (isFlip)
            {
                _rotateLossless.IsChecked = false;
            }
            else
            {
                _rotateLossless.IsChecked = _savedRotateLossless;
            }
            rotGo.Content = L.T(isFlip ? "翻转" : "旋转");
        }
        _rotateLossless.Checked += (_, _) => { if (_rotateLossless.IsEnabled) _savedRotateLossless = true; };
        _rotateLossless.Unchecked += (_, _) => { if (_rotateLossless.IsEnabled) _savedRotateLossless = false; };
        _rotateMode.SelectionChanged += (_, _) => UpdateRotateModeUi();
        UpdateRotateModeUi();

        var rotPanel = Ui.VStack(6,
            _rotIn, _rotOut,
            Ui.Row(8,
                (Ui.Px(lbl), Ui.Label("旋转与翻转")), (Ui.Px(rotModeW), _rotateMode),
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
            var rawIn = Cmd.NormalizePath(_gifIn.Text);
            var name = string.IsNullOrWhiteSpace(rawIn) ? "anim" : Path.GetFileNameWithoutExtension(rawIn);
            var p = await Pick.SaveAsync(name, ext);
            if (p != null) _gifOut.Text = p;
        };
        _gifFmt.SelectionChanged += (_, _) =>
        {
            var rawOut = Cmd.NormalizePath(_gifOut.Text);
            if (!string.IsNullOrEmpty(rawOut) && !rawOut.EndsWith('\\') && !rawOut.EndsWith('/') && !Directory.Exists(rawOut))
                _gifOut.Text = Cmd.ChangeExt(rawOut, _gifFmt.SelectedIndex == 1 ? ".webp" : ".gif");
        };
        _gifStart.Width = gifFmtW;
        var gifGo = MakeActionBtn("生成动图");
        gifGo.Click += OnExportGif;

        var gifPanel = Ui.VStack(6,
            _gifIn, _gifOut,
            Ui.Row(8,
                (Ui.Px(lbl), Ui.Label("格式")), (Ui.Px(gifFmtW), _gifFmt),
                (Ui.Px(12), new Border()),
                (Ui.Px(gifMidLbl), Ui.Label("FPS")), (Ui.Px(84), _gifFps),
                (Ui.Px(12), new Border()),
                (Ui.Px(gifWidthLbl), Ui.Label("宽度(px)")), (Ui.Px(92), _gifWidth),
                (Ui.Star(), new Border())),
            Ui.Row(8,
                (Ui.Px(lbl), Ui.Label("起始时刻")), (Ui.Px(gifFmtW), _gifStart),
                (Ui.Px(12), new Border()),
                (Ui.Px(gifMidLbl), Ui.Label("时长")), (Ui.Px(84), _gifDur), (Ui.Auto(), Ui.Hint("秒（0 = 全片）")),
                (Ui.Star(), new Border()),
                (Ui.Auto(), gifGo)),
            _gifInfo);

        var picGroup = Ui.Group("一图流", picPanel, "图片与音频合并为视频，支持时长上限与黑边等比适配。",
            MakeClearBtn(() => { _pic.Text = ""; _picAudio.Text = ""; _picOut.Text = ""; _picInfo.Text = ""; }));
        var clipGroup = Ui.Group("快速截取", clipPanel, "支持时间滑块、起止帧预览与关键帧快剪 / 重编码。",
            MakeClearBtn(() =>
            {
                CancelClipProbe();
                CancelPreview();
                ClearClipPreviewImages();
                _clipIn.Text = ""; _clipOut.Text = ""; _clipInfo.Text = "";
                AppState.Current.ClipMediaInfo = null;
            }));
        var rotGroup = Ui.Group("旋转与翻转", rotPanel, "无损改元数据或重编码旋转 / 翻转视频。",
            MakeClearBtn(() => { _rotIn.Text = ""; _rotOut.Text = ""; _rotInfo.Text = ""; }));
        var gifGroup = Ui.Group("动图转换 (GIF / WebP)", gifPanel, "使用双遍调色板优化（palettegen / paletteuse）导出 GIF 或动态 WebP。",
            MakeClearBtn(() => { _gifIn.Text = ""; _gifOut.Text = ""; _gifInfo.Text = ""; }));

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
            if (string.IsNullOrWhiteSpace(_picOut.Text)) SuggestPicOut();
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

        Content = Ui.Page(picGroup, clipGroup, rotGroup, gifGroup);

        SubscribeEvents();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        if (st.ClipMediaInfo != null &&
            (string.IsNullOrWhiteSpace(st.ClipInput) ||
             string.Equals(st.ClipMediaInfo.Path, st.ClipInput, StringComparison.OrdinalIgnoreCase)))
        {
            ApplyClipDuration(st.ClipMediaInfo.Duration, resetSelection: false);
            _clipInfo.Text = st.ClipMediaInfo.CompactSummary;
        }
        else if (!string.IsNullOrWhiteSpace(st.ClipInput) && File.Exists(st.ClipInput))
        {
            _ = LoadClipInputAsync(st.ClipInput, preserveExistingOutput: true);
        }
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
        _unloaded = false;
        SubscribeEvents();
        var pending = AppState.Current.ClipInput;
        if (!string.IsNullOrWhiteSpace(pending) &&
            !string.Equals(AppState.Current.ClipMediaInfo?.Path, pending, StringComparison.OrdinalIgnoreCase) &&
            _clipProbeCts == null &&
            File.Exists(pending))
        {
            _ = LoadClipInputAsync(pending, preserveExistingOutput: true);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _unloaded = true;
        CaptureOptions();
        if (_subscribed)
        {
            _subscribed = false;
            AppState.Current.ClipInputRequested -= OnExternalClipInput;
        }
        CancelClipProbe();
        CancelPreview();
        ClearClipPreviewImages();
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
        st.RotateLossless = _savedRotateLossless;
        st.GifFormatIndex = _gifFmt.SelectedIndex;
        st.GifFps = _gifFps.Value;
        st.GifWidth = _gifWidth.Value;
        st.GifStart = _gifStart.Text;
        st.GifDuration = _gifDur.Value;
    }

    private static void TryDeleteTemp(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private void ClearClipPreviewImages()
    {
        _previewStartImg.Source = null;
        _previewEndImg.Source = null;
        _previewGrid.Visibility = Visibility.Collapsed;
        TryDeleteTemp(_lastStartPng);
        TryDeleteTemp(_lastEndPng);
        _lastStartPng = null;
        _lastEndPng = null;
    }

    private void CancelClipProbe()
    {
        var cts = _clipProbeCts;
        _clipProbeCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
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

    private void OnExternalClipInput(string path) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_unloaded && _subscribed) _ = LoadClipInputAsync(path);
    });

    private async Task LoadClipInputAsync(string path, bool preserveExistingOutput = false)
    {
        CancelClipProbe();
        CancelPreview();
        ClearClipPreviewImages();
        _clipProbeCts = new CancellationTokenSource();
        var ct = _clipProbeCts.Token;

        _clipIn.Text = path;
        if (!preserveExistingOutput || string.IsNullOrWhiteSpace(_clipOut.Text))
        {
            var ext = Path.GetExtension(path);
            _clipOut.Text = Cmd.OutputIn(path, "_clip", string.IsNullOrEmpty(ext) ? ".mp4" : ext, "", TaskQueue.Current.GetReservedOutputPaths());
        }
        _clipInfo.Text = L.T("正在读取媒体信息…");
        var mi = await Ff.ProbeAsync(path, ct);
        if (_unloaded || ct.IsCancellationRequested) return;
        AppState.Current.ClipMediaInfo = mi;
        if (mi != null && mi.Duration > 0)
        {
            ApplyClipDuration(mi.Duration, resetSelection: true);
            _clipInfo.Text = mi.CompactSummary;
        }
        else
        {
            _clipInfo.Text = L.T("无法读取媒体信息（请确认 ffprobe 可用）");
        }
    }

    private void ApplyClipDuration(double dur, bool resetSelection = true)
    {
        if (dur <= 0) return;
        _syncSliders = true;
        _startSlider.Maximum = dur;
        _endSlider.Maximum = dur;
        if (resetSelection)
        {
            _startSlider.Value = 0;
            _endSlider.Value = dur;
            _clipStart.Text = FormatClock(0);
            _clipEnd.Text = FormatClock(dur);
        }
        else
        {
            var curStart = Runner.ParseHms(_clipStart.Text);
            var curEnd = Runner.ParseHms(_clipEnd.Text);
            _startSlider.Value = curStart >= 0 ? Math.Clamp(curStart, 0, dur) : 0;
            _endSlider.Value = curEnd > 0 ? Math.Clamp(curEnd, _startSlider.Value, dur) : dur;
        }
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
        _rotOut.Text = Cmd.OutputIn(path, "_rot", string.IsNullOrEmpty(ext) ? ".mp4" : ext, "", TaskQueue.Current.GetReservedOutputPaths());
        _rotInfo.Text = "";
    }

    private void SetGifInput(string path)
    {
        _gifIn.Text = path;
        var ext = _gifFmt.SelectedIndex == 1 ? ".webp" : ".gif";
        _gifOut.Text = Cmd.OutputIn(path, "_anim", ext, "", TaskQueue.Current.GetReservedOutputPaths());
        _gifInfo.Text = "";
    }

    private void SuggestPicOut()
    {
        if (string.IsNullOrWhiteSpace(_picAudio.Text)) return;
        _picOut.Text = Cmd.OutputIn(_picAudio.Text, "_onepic", ".mp4", "", TaskQueue.Current.GetReservedOutputPaths());
    }

    private void OnOnePic(object sender, RoutedEventArgs e)
    {
        var image = Cmd.NormalizePath(_pic.Text);
        var audio = Cmd.NormalizePath(_picAudio.Text);
        if (Ui.WarnIfInvalid(image, "图片")) return;
        if (!File.Exists(image))
        {
            Ui.ShowError(L.F("文件不存在：{0}", "File not found: {0}", image));
            return;
        }
        if (Ui.WarnIfInvalid(audio, "音频")) return;
        if (!File.Exists(audio))
        {
            Ui.ShowError(L.F("文件不存在：{0}", "File not found: {0}", audio));
            return;
        }
        bool explicitFileOut = Ui.IsExplicitFileOutputText(_picOut.Text);
        var outRes = Cmd.ResolveOutputFile(_picOut.Text, audio, "_onepic", ".mp4", new[] { image, audio },
            TaskQueue.Current.GetReservedOutputPaths());
        if (!outRes.Ok)
        {
            Ui.ShowOutputPathError(outRes, "输出");
            return;
        }
        if (!Ui.CheckFfmpegAvailable()) return;

        var output = outRes.Path;
        if (explicitFileOut && !string.Equals(Cmd.NormalizePath(_picOut.Text), output, StringComparison.OrdinalIgnoreCase))
            _picOut.Text = output;
        var (fitW, fitH) = _picFit.SelectedIndex switch
        {
            1 => (1920, 1080),
            2 => (1280, 720),
            _ => (0, 0),
        };
        var maxSec = Ui.Val(_picSeconds);
        bool copyAudio = _picCopyAudio.IsChecked == true;
        bool forcedTranscode = false;
        bool forcedWebmOpus = false;
        if (copyAudio && Cmd.IsMp4FamilyOutput(output) && !Cmd.CanCopyAudioIntoMp4(audio))
        {
            copyAudio = false;
            forcedTranscode = true;
        }
        else if (copyAudio && Cmd.IsWebmOutput(output) && !Cmd.CanCopyAudioIntoWebm(audio))
        {
            copyAudio = false;
            forcedTranscode = true;
            forcedWebmOpus = true;
        }
        var args = Cmd.OnePic(image, audio, output, Ui.IVal(_picFps), Ui.Val(_picCrf),
            Ui.IVal(_picKbps), copyAudio, maxSec, "x264", fitW, fitH);

        TaskQueue.Current.Enqueue(
            L.T("一图流") + " · " + Path.GetFileName(output),
            async ctx =>
            {
                var mi = await Ff.ProbeAsync(audio, ctx.Token).ConfigureAwait(false);
                ctx.ExpectedSeconds = maxSec > 0 ? Math.Min(maxSec, mi?.Duration ?? maxSec) : (mi?.Duration ?? 0);
                await ctx.RunFfmpegAsync(args).ConfigureAwait(false);
            },
            fileName: Path.GetFileName(output),
            outputPath: output,
            commandPreview: Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args),
            openWindow: true);
        _picInfo.Text = forcedWebmOpus
            ? L.T("所选音频格式不支持直接封装进 WebM，已自动转为 Opus 并加入队列")
            : forcedTranscode
                ? L.T("所选音频格式不支持直接封装进 MP4，已自动转为 AAC 并加入队列")
                : L.T("已加入任务队列");
    }

    private static BitmapImage CreatePreviewBitmap(string path) => new()
    {
        CreateOptions = BitmapCreateOptions.IgnoreImageCache,
        DecodePixelHeight = 192,
        UriSource = new Uri(path),
    };

    private async void OnLoadClipPreview(object sender, RoutedEventArgs e)
    {
        var clipPath = Cmd.NormalizePath(_clipIn.Text);
        if (string.IsNullOrWhiteSpace(clipPath) || !File.Exists(clipPath))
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
            var t1 = Ff.ExtractFrameAsync(clipPath, sSec, 360, ct: ct);
            var t2 = Ff.ExtractFrameAsync(clipPath, Math.Max(0, eSec - 0.1), 360, ct: ct);
            var results = await Task.WhenAll(t1, t2);
            var p1 = results[0];
            var p2 = results[1];
            if (_unloaded || ct.IsCancellationRequested)
            {
                TryDeleteTemp(p1);
                TryDeleteTemp(p2);
                return;
            }
            var old1 = _lastStartPng;
            var old2 = _lastEndPng;
            _lastStartPng = p1;
            _lastEndPng = p2;
            _previewStartImg.Source = p1 != null ? CreatePreviewBitmap(p1) : null;
            _previewEndImg.Source = p2 != null ? CreatePreviewBitmap(p2) : null;
            TryDeleteTemp(old1);
            TryDeleteTemp(old2);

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
        var rawIn = Cmd.NormalizePath(_clipIn.Text);
        var ext = Path.GetExtension(rawIn);
        if (string.IsNullOrEmpty(ext)) ext = ".mp4";
        bool explicitFileOut = Ui.IsExplicitFileOutputText(_clipOut.Text);
        if (!Ui.TryResolveAndValidateIoPaths(rawIn, _clipOut.Text, "_clip", ext, out var input, out var output, "视频", "输出")) return;
        if (!Ui.CheckFfmpegAvailable()) return;

        var sSec = Runner.ParseHms(_clipStart.Text);
        var eSec = Runner.ParseHms(_clipEnd.Text);
        if (sSec < 0 || eSec <= sSec)
        {
            Ui.ShowError("时间格式应为 00:00:00，且结束时刻大于起始时刻");
            return;
        }
        if (explicitFileOut && !string.Equals(Cmd.NormalizePath(_clipOut.Text), output, StringComparison.OrdinalIgnoreCase))
            _clipOut.Text = output;

        bool reencode = _clipMode.SelectedIndex == 1;
        var args = Cmd.Clip(input, output, _clipStart.Text, _clipEnd.Text, reencode, 22, 160);
        TaskQueue.Current.Enqueue(
            L.T("截取") + " · " + Path.GetFileName(input),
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
        var rawIn = Cmd.NormalizePath(_rotIn.Text);
        var ext = Path.GetExtension(rawIn);
        if (string.IsNullOrEmpty(ext)) ext = ".mp4";
        bool explicitFileOut = Ui.IsExplicitFileOutputText(_rotOut.Text);
        if (!Ui.TryResolveAndValidateIoPaths(rawIn, _rotOut.Text, "_rot", ext, out var input, out var output, "视频", "输出")) return;
        if (!Ui.CheckFfmpegAvailable()) return;
        if (explicitFileOut && !string.Equals(Cmd.NormalizePath(_rotOut.Text), output, StringComparison.OrdinalIgnoreCase))
            _rotOut.Text = output;

        var mode = _rotateMode.SelectedItem as string ?? "顺时针90度";
        bool isFlip = mode is "水平翻转" or "垂直翻转";
        var lossless = _rotateLossless.IsChecked == true;
        var args = Cmd.Rotate(input, output, mode, 22, App.Settings.Threads, lossless);
        TaskQueue.Current.Enqueue(
            L.T(isFlip ? "翻转" : "旋转") + " · " + Path.GetFileName(input),
            async ctx =>
            {
                var mi = await Ff.ProbeAsync(input, ctx.Token).ConfigureAwait(false);
                ctx.ExpectedSeconds = mi?.Duration ?? 0;
                await ctx.RunFfmpegAsync(args).ConfigureAwait(false);
            },
            fileName: Path.GetFileName(input),
            outputPath: output,
            commandPreview: Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args),
            openWindow: true);
        var outExt = Path.GetExtension(output).ToLowerInvariant();
        _rotInfo.Text = lossless && !isFlip && outExt is not (".mp4" or ".mov")
            ? L.T("已加入任务队列（非 MP4/MOV 容器的无损旋转标记因播放器兼容性而异）")
            : L.T("已加入任务队列");
    }

    private async void OnExportGif(object sender, RoutedEventArgs e)
    {
        var btn = sender as Button;
        if (btn != null)
        {
            if (!btn.IsEnabled) return;
            btn.IsEnabled = false;
        }
        try
        {
            var fmt = _gifFmt.SelectedIndex == 1 ? "webp" : "gif";
            bool outWasBlank = string.IsNullOrWhiteSpace(_gifOut.Text);
            bool explicitFileOut = Ui.IsExplicitFileOutputText(_gifOut.Text);
            if (!Ui.TryResolveAndValidateIoPaths(_gifIn.Text, _gifOut.Text, "_anim", "." + fmt, out var input, out var output, "视频", "输出")) return;
            if (!Ui.CheckFfmpegAvailable()) return;
            if (explicitFileOut && !string.Equals(Cmd.NormalizePath(_gifOut.Text), output, StringComparison.OrdinalIgnoreCase))
                _gifOut.Text = output;

            if (!outWasBlank)
            {
                var (proceed, chosenFmt, chosenOut) = await Ui.ResolveFormatExtensionMismatchAsync(
                    fmt, "." + fmt, output, new[] { "gif", "webp" }, input, "_anim", new[] { input });
                if (!proceed) return;
                if (!string.Equals(chosenFmt, fmt, StringComparison.OrdinalIgnoreCase))
                {
                    fmt = chosenFmt.ToLowerInvariant();
                    _gifFmt.SelectedIndex = fmt == "webp" ? 1 : 0;
                    _gifOut.Text = chosenOut;
                }
                else if (!string.Equals(chosenOut, output, StringComparison.Ordinal))
                {
                    output = chosenOut;
                    _gifOut.Text = chosenOut;
                }
            }

            var rawStart = (_gifStart.Text ?? "").Trim();
            double startSec = 0;
            if (!string.IsNullOrEmpty(rawStart))
            {
                startSec = Runner.ParseHms(rawStart);
                if (startSec < 0)
                {
                    Ui.ShowError("时间格式应为 00:00:00，且结束时刻大于起始时刻");
                    return;
                }
            }
            var dur = Ui.Val(_gifDur);
            var args = Cmd.ToAnimatedImage(input, output, fmt, Ui.IVal(_gifFps), Ui.IVal(_gifWidth), startSec, dur);

            TaskQueue.Current.Enqueue(
                $"{fmt.ToUpperInvariant()} · {Path.GetFileName(input)}",
                async ctx =>
                {
                    var mi = await Ff.ProbeAsync(input, ctx.Token).ConfigureAwait(false);
                    ctx.ExpectedSeconds = dur > 0 ? dur : Math.Max(0, (mi?.Duration ?? 0) - startSec);
                    await ctx.RunFfmpegAsync(args).ConfigureAwait(false);
                },
                fileName: Path.GetFileName(input),
                outputPath: output,
                commandPreview: Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args),
                openWindow: true);
            _gifInfo.Text = L.T("已加入任务队列");
        }
        finally
        {
            if (btn != null) btn.IsEnabled = true;
        }
    }
}
