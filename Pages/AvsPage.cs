using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace MarukoToolbox.Pages;

/// <summary>
/// Modernized Filter / Script Workshop (replaces 2013 DirectShowSource-only AVS tab).
/// Generates zero-dependency FFmpeg filtergraphs by default with live Before/After frame preview
/// and direct handoff to VideoPage, while still supporting VapourSynth (.vpy) and AviSynth+ (.avs).
/// </summary>
public sealed class AvsPage : UserControl
{
    private readonly PathRow _video = new("视频");
    private readonly PathRow _sub = new("字幕");
    private readonly PathRow _watermark = new("水印图片");
    private readonly ComboBox _wmPos = Ui.Combo("右下", "右上", "左下", "左上");
    private readonly PathRow _out = new("输出");

    private readonly CheckBox _color = Ui.Chk("色彩调节 (eq)");
    private readonly NumBox _bright = Ui.Num(0.0, -1.0, 1.0, 0.05, 78);
    private readonly NumBox _contrast = Ui.Num(1.0, 0.0, 2.0, 0.05, 78);
    private readonly NumBox _sat = Ui.Num(1.0, 0.0, 3.0, 0.1, 78);
    private readonly NumBox _gamma = Ui.Num(1.0, 0.1, 3.0, 0.1, 78);

    private readonly CheckBox _resize = Ui.Chk("缩放 (Lanczos)");
    private readonly NumBox _width = Ui.Num(1280, 16, 20000, 2, 92);
    private readonly NumBox _height = Ui.Num(720, 16, 20000, 2, 92);

    private readonly CheckBox _crop = Ui.Chk("裁剪 (Crop)");
    private readonly TextBox _cropText = Ui.Text();

    private readonly CheckBox _pad = Ui.Chk("黑边填充 (Pad)");
    private readonly NumBox _padL = Ui.Num(0, 0, 2000, 2, 68);
    private readonly NumBox _padT = Ui.Num(0, 0, 2000, 2, 68);
    private readonly NumBox _padR = Ui.Num(0, 0, 2000, 2, 68);
    private readonly NumBox _padB = Ui.Num(0, 0, 2000, 2, 68);

    private readonly CheckBox _deinterlace = Ui.Chk("去交错 (bwdif)");
    private readonly CheckBox _denoise = Ui.Chk("降噪 (hqdn3d)");
    private readonly NumBox _denoiseVal = Ui.Num(4.0, 0.5, 20.0, 0.5, 72);
    private readonly CheckBox _deband = Ui.Chk("去色带 (gradfun)");
    private readonly CheckBox _sharpen = Ui.Chk("锐化 (unsharp)");
    private readonly NumBox _sharpenVal = Ui.Num(0.6, 0.1, 2.5, 0.1, 72);
    private readonly CheckBox _hdrToSdr = Ui.Chk("HDR 转 SDR 色调映射");

    private readonly CheckBox _trim = Ui.Chk("截取帧段 (Trim)");
    private readonly NumBox _trimStart = Ui.Num(0, 0, 10_000_000, 1, 96);
    private readonly NumBox _trimEnd = Ui.Num(1440, 0, 10_000_000, 1, 96);

    private readonly ComboBox _modeBox = Ui.Combo("FFmpeg 滤镜链", "VapourSynth (.vpy)", "AviSynth+ (.avs)");
    private readonly TextBox _script = Ui.MultiText(150);
    private readonly TextBlock _info = Ui.Hint("无需 AviSynth，可直接预览或压制。");

    private readonly NumBox _previewSec = Ui.Num(3, 0, 36000, 1, 78);
    private readonly Image _beforeImg = new() { Height = 128, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
    private readonly Image _afterImg = new() { Height = 128, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
    private readonly Grid _previewGrid = new() { ColumnSpacing = 12, Visibility = Visibility.Collapsed };

    private bool _manualEdit;
    private bool _updatingScript;
    private bool _settingAutoOut;
    private string? _autoSuggestedOut;
    private string? _lastBeforePng;
    private string? _lastAfterPng;

    public AvsPage()
    {
        var st = AppState.Current;
        var fs = st.FilterSpec;

        _video.Text = fs.VideoPath;
        _sub.Text = fs.SubtitlePath;
        _watermark.Text = fs.WatermarkPath;
        if (!string.IsNullOrWhiteSpace(fs.WatermarkPosition))
        {
            var wmIdx = _wmPos.Items.IndexOf(fs.WatermarkPosition);
            if (wmIdx >= 0) _wmPos.SelectedIndex = wmIdx;
        }
        _out.Text = st.FilterOutput;
        _out.Box.PlaceholderText = L.T("留空则输出到源文件同目录");
        _cropText.PlaceholderText = "w:h:x:y  or  8,0,-8,0";
        _cropText.Text = fs.CropExpr;

        _color.IsChecked = fs.EnableColor;
        _bright.Value = fs.Brightness;
        _contrast.Value = fs.Contrast;
        _sat.Value = fs.Saturation;
        _gamma.Value = fs.Gamma;
        _resize.IsChecked = fs.EnableResize;
        _width.Value = fs.Width;
        _height.Value = fs.Height;
        _crop.IsChecked = fs.EnableCrop;
        _pad.IsChecked = fs.EnablePad;
        _padL.Value = fs.PadLeft; _padT.Value = fs.PadTop; _padR.Value = fs.PadRight; _padB.Value = fs.PadBottom;
        _deinterlace.IsChecked = fs.EnableDeinterlace;
        _denoise.IsChecked = fs.EnableDenoise; _denoiseVal.Value = fs.DenoiseStrength;
        _deband.IsChecked = fs.EnableDeband;
        _sharpen.IsChecked = fs.EnableSharpen; _sharpenVal.Value = fs.SharpenStrength;
        _hdrToSdr.IsChecked = fs.EnableHdrToSdr;
        _trim.IsChecked = fs.EnableTrim; _trimStart.Value = fs.TrimStartFrame; _trimEnd.Value = fs.TrimEndFrame;

        _modeBox.SelectedIndex = st.FilterScriptMode switch { "vs" => 1, "avs" => 2, _ => 0 };

        _video.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.MediaFilters);
            if (p != null)
            {
                _video.Text = p;
                SetAutoSuggestedOutput(Cmd.OutputIn(p, "_filtered", ".mp4", ""));
                RefreshGeneratedScript();
            }
        };
        _sub.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.SubFilters);
            if (p != null) { _sub.Text = p; RefreshGeneratedScript(); }
        };
        _watermark.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(new[] { ".png", ".jpg", ".webp" });
            if (p != null) { _watermark.Text = p; RefreshGeneratedScript(); }
        };
        _out.Button.Click += async (_, _) =>
        {
            var name = string.IsNullOrWhiteSpace(_video.Text) ? "filtered" : Path.GetFileNameWithoutExtension(_video.Text) + "_filtered";
            var p = await Pick.SaveAsync(name, ".mp4");
            if (p != null) _out.Text = p;
        };

        Ui.AttachPathRowFileDrop(_video, files =>
        {
            var vid = files.FirstOrDefault(Pick.IsMediaFile) ?? files.FirstOrDefault();
            if (vid != null)
            {
                _video.Text = vid;
                SetAutoSuggestedOutput(Cmd.OutputIn(vid, "_filtered", ".mp4", ""));
                RefreshGeneratedScript();
            }
        }, "拖放视频文件");
        Ui.AttachPathRowFileDrop(_sub, files =>
        {
            var sub = files.FirstOrDefault(f => Pick.MatchesExtension(f, Pick.SubFilters));
            if (sub != null) { _sub.Text = sub; RefreshGeneratedScript(); }
        }, "拖放字幕文件");
        Ui.AttachPathRowFileDrop(_watermark, files =>
        {
            var img = files.FirstOrDefault(Pick.IsImageFile);
            if (img != null) { _watermark.Text = img; RefreshGeneratedScript(); }
        }, "拖放图片文件");

        Ui.AttachFileDrop(this, files =>
        {
            if (files.Count == 0) return;
            var first = files[0];
            if (Pick.MatchesExtension(first, Pick.SubFilters)) _sub.Text = first;
            else if (Pick.IsImageFile(first)) _watermark.Text = first;
            else
            {
                _video.Text = first;
                SetAutoSuggestedOutput(Cmd.OutputIn(first, "_filtered", ".mp4", ""));
            }
            RefreshGeneratedScript();
        });

        // Auto-sync visual controls to generated script
        void HookChk(CheckBox c) { c.Checked += (_, _) => RefreshGeneratedScript(); c.Unchecked += (_, _) => RefreshGeneratedScript(); }
        void HookNum(NumBox n) { n.ValueChanged += (_, _) => RefreshGeneratedScript(); }

        foreach (var c in new[] { _color, _resize, _crop, _pad, _deinterlace, _denoise, _deband, _sharpen, _hdrToSdr, _trim }) HookChk(c);
        foreach (var n in new[] { _bright, _contrast, _sat, _gamma, _width, _height, _padL, _padT, _padR, _padB, _denoiseVal, _sharpenVal, _trimStart, _trimEnd }) HookNum(n);
        _cropText.TextChanged += (_, _) => RefreshGeneratedScript();
        _video.Box.TextChanged += (_, _) => { fs.VideoPath = _video.Text; RefreshGeneratedScript(); };
        _sub.Box.TextChanged += (_, _) => { fs.SubtitlePath = _sub.Text; RefreshGeneratedScript(); };
        _watermark.Box.TextChanged += (_, _) => { fs.WatermarkPath = _watermark.Text; RefreshGeneratedScript(); };
        _out.Box.TextChanged += (_, _) =>
        {
            if (!_settingAutoOut) _autoSuggestedOut = null;
            st.FilterOutput = _out.Text;
        };
        _wmPos.SelectionChanged += (_, _) => { fs.WatermarkPosition = _wmPos.SelectedItem as string ?? "右下"; RefreshGeneratedScript(); };
        _modeBox.SelectionChanged += (_, _) =>
        {
            st.FilterScriptMode = _modeBox.SelectedIndex switch { 1 => "vs", 2 => "avs", _ => "ffmpeg" };
            _manualEdit = false;
            st.FilterScriptManual = false;
            RefreshGeneratedScript();
        };
        _script.TextChanged += (_, _) =>
        {
            st.FilterCustomScript = _script.Text;
            if (!_updatingScript)
            {
                _manualEdit = true;
                st.FilterScriptManual = true;
            }
        };

        double filterChkW = Ui.UniformCheckBoxWidth(140, 220, "色彩调节 (eq)", "缩放 (Lanczos)", "裁剪 (Crop)", "黑边填充 (Pad)", "截取帧段 (Trim)");
        double wmPosW = Ui.UniformComboWidth(90, 176, _wmPos);
        double modeBoxW = Ui.UniformComboWidth(200, 260, _modeBox);

        var filters = new StackPanel { Spacing = 6 };
        filters.Children.Add(Ui.Row(6,
            (Ui.Px(filterChkW), _color),
            (Ui.Auto(), Ui.Label("亮度")), (Ui.Auto(), _bright),
            (Ui.Auto(), Ui.Label("对比度")), (Ui.Auto(), _contrast),
            (Ui.Auto(), Ui.Label("饱和度")), (Ui.Auto(), _sat),
            (Ui.Auto(), Ui.Label("伽马")), (Ui.Auto(), _gamma),
            (Ui.Star(), new Border())));
        filters.Children.Add(Ui.Row(6,
            (Ui.Px(filterChkW), _resize),
            (Ui.Auto(), Ui.Label("宽度")), (Ui.Auto(), _width),
            (Ui.Auto(), Ui.Label("高度")), (Ui.Auto(), _height),
            (Ui.Star(), new Border())));
        filters.Children.Add(Ui.Row(6, (Ui.Px(filterChkW), _crop), (Ui.Star(), _cropText)));
        filters.Children.Add(Ui.Row(6,
            (Ui.Px(filterChkW), _pad),
            (Ui.Auto(), Ui.Label("左")), (Ui.Auto(), _padL),
            (Ui.Auto(), Ui.Label("上")), (Ui.Auto(), _padT),
            (Ui.Auto(), Ui.Label("右")), (Ui.Auto(), _padR),
            (Ui.Auto(), Ui.Label("下")), (Ui.Auto(), _padB),
            (Ui.Star(), new Border())));
        filters.Children.Add(Ui.Row(6,
            (Ui.Px(filterChkW), _trim),
            (Ui.Auto(), Ui.Label("起始帧")), (Ui.Auto(), _trimStart),
            (Ui.Auto(), Ui.Label("结束帧")), (Ui.Auto(), _trimEnd),
            (Ui.Star(), new Border())));
        filters.Children.Add(Ui.Row(12,
            (Ui.Auto(), _deinterlace),
            (Ui.Auto(), _hdrToSdr),
            (Ui.Auto(), _deband),
            (Ui.Star(), new Border())));
        filters.Children.Add(Ui.Row(8,
            (Ui.Auto(), _denoise), (Ui.Auto(), _denoiseVal),
            (Ui.Px(10), new Border()),
            (Ui.Auto(), _sharpen), (Ui.Auto(), _sharpenVal),
            (Ui.Star(), new Border())));

        // ---- Preview section ----
        _previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        _previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        var beforeCard = new Border { Style = S.AppStyle("ListSurfaceBorderStyle"), Padding = new Thickness(12, 10, 12, 10), Child = Ui.VStack(6, Ui.Hint("原图"), _beforeImg) };
        var afterCard = new Border { Style = S.AppStyle("ListSurfaceBorderStyle"), Padding = new Thickness(12, 10, 12, 10), Child = Ui.VStack(6, Ui.Hint("滤镜后"), _afterImg) };
        Grid.SetColumn(beforeCard, 0); Grid.SetColumn(afterCard, 1);
        _previewGrid.Children.Add(beforeCard); _previewGrid.Children.Add(afterCard);

        var refreshPreviewBtn = Ui.Btn("刷新预览", 96);
        refreshPreviewBtn.Click += OnRefreshPreview;
        var extPreviewBtn = Ui.Btn("预览", 84);
        extPreviewBtn.Click += OnExternalPreview;

        var previewBar = Ui.Row(8,
            (Ui.Auto(), Ui.Label("时间点(秒)")), (Ui.Auto(), _previewSec),
            (Ui.Auto(), refreshPreviewBtn), (Ui.Auto(), extPreviewBtn),
            (Ui.Star(), new Border()));

        // ---- Output / Script actions ----
        var regenBtn = Ui.Btn("重新生成", 88);
        regenBtn.Click += (_, _) => { _manualEdit = false; st.FilterScriptManual = false; RefreshGeneratedScript(); };
        var saveBtn = Ui.Btn("保存脚本", 92);
        saveBtn.Click += OnSaveScript;
        var sendVideoBtn = Ui.Btn("发送到视频页", 112);
        sendVideoBtn.Click += OnSendToVideo;
        var encAudioBtn = Ui.Btn("压制音频", 92);
        encAudioBtn.Click += async (_, _) =>
        {
            if (!encAudioBtn.IsEnabled) return;
            encAudioBtn.IsEnabled = false;
            try { await StartEncodeAsync(audioOnly: true); }
            finally { encAudioBtn.IsEnabled = true; }
        };
        var encBtn = Ui.AccentBtn("压制", 104);
        encBtn.Click += async (_, _) =>
        {
            if (!encBtn.IsEnabled) return;
            encBtn.IsEnabled = false;
            try { await StartEncodeAsync(audioOnly: false); }
            finally { encBtn.IsEnabled = true; }
        };

        var clearFilesBtn = Ui.ClearBtn();
        clearFilesBtn.Click += (_, _) =>
        {
            CancelPreview();
            ClearPreviewImages();
            _video.Text = "";
            _sub.Text = "";
            _watermark.Text = "";
            _out.Text = "";
            _cropText.Text = "";
            _color.IsChecked = false;
            _resize.IsChecked = false;
            _crop.IsChecked = false;
            _pad.IsChecked = false;
            _deinterlace.IsChecked = false;
            _denoise.IsChecked = false;
            _deband.IsChecked = false;
            _sharpen.IsChecked = false;
            _hdrToSdr.IsChecked = false;
            _trim.IsChecked = false;
            _manualEdit = false;
            st.FilterScriptManual = false;
            st.FilterCustomScript = "";
            st.FilterOutput = "";
            RefreshGeneratedScript();
            _info.Text = L.T("已重置参数与文件路径");
        };

        var filesPanel = Ui.VStack(6,
            _video, _sub,
            Ui.Row(8, (Ui.Star(), _watermark), (Ui.Auto(), Ui.Label("水印位置")), (Ui.Px(wmPosW), _wmPos)),
            _out);

        var scriptActions = Ui.Row(8,
            (Ui.Auto(), Ui.HStack(6, saveBtn, sendVideoBtn, encAudioBtn)),
            (Ui.Star(), new Border()),
            (Ui.Auto(), encBtn));

        var scriptPanel = Ui.VStack(8,
            Ui.Row(8, (Ui.Px(modeBoxW), _modeBox), (Ui.Auto(), regenBtn), (Ui.Star(), _info)),
            _script,
            scriptActions);

        Content = Ui.Page(
            Ui.Group("文件", filesPanel, null, clearFilesBtn),
            Ui.Group("视频滤镜", filters, "勾选后自动生成 FFmpeg 滤镜链，可直接预览、发送到视频页或压制。"),
            Ui.Group("单帧效果预览", Ui.VStack(8, previewBar, _previewGrid)),
            Ui.Group("脚本与滤镜输出", scriptPanel));

        _manualEdit = st.FilterScriptManual;
        if (!string.IsNullOrWhiteSpace(st.FilterCustomScript) && st.FilterScriptManual)
        {
            _updatingScript = true;
            try { _script.Text = st.FilterCustomScript; }
            finally { _updatingScript = false; }
        }
        else
        {
            RefreshGeneratedScript();
        }

        Unloaded += (_, _) =>
        {
            CancelPreview();
            ClearPreviewImages();
        };
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private void ClearPreviewImages()
    {
        _beforeImg.Source = null;
        _afterImg.Source = null;
        _previewGrid.Visibility = Visibility.Collapsed;
        TryDeleteFile(_lastBeforePng);
        TryDeleteFile(_lastAfterPng);
        _lastBeforePng = null;
        _lastAfterPng = null;
    }

    private CancellationTokenSource? _previewCts;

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

    private FilterSpec CaptureSpec()
    {
        var fs = AppState.Current.FilterSpec;
        fs.VideoPath = _video.Text.Trim();
        fs.SubtitlePath = _sub.Text.Trim();
        fs.WatermarkPath = _watermark.Text.Trim();
        fs.WatermarkPosition = _wmPos.SelectedItem as string ?? "右下";
        fs.EnableColor = _color.IsChecked == true;
        fs.Brightness = Ui.Val(_bright);
        fs.Contrast = Ui.Val(_contrast);
        fs.Saturation = Ui.Val(_sat);
        fs.Gamma = Ui.Val(_gamma);
        fs.EnableResize = _resize.IsChecked == true;
        fs.Width = Ui.IVal(_width);
        fs.Height = Ui.IVal(_height);
        fs.EnableCrop = _crop.IsChecked == true;
        fs.CropExpr = _cropText.Text.Trim();
        fs.EnablePad = _pad.IsChecked == true;
        fs.PadLeft = Ui.IVal(_padL); fs.PadTop = Ui.IVal(_padT); fs.PadRight = Ui.IVal(_padR); fs.PadBottom = Ui.IVal(_padB);
        fs.EnableDeinterlace = _deinterlace.IsChecked == true;
        fs.EnableDenoise = _denoise.IsChecked == true;
        fs.DenoiseStrength = Ui.Val(_denoiseVal);
        fs.EnableDeband = _deband.IsChecked == true;
        fs.EnableSharpen = _sharpen.IsChecked == true;
        fs.SharpenStrength = Ui.Val(_sharpenVal);
        fs.EnableHdrToSdr = _hdrToSdr.IsChecked == true;
        fs.EnableTrim = _trim.IsChecked == true;
        fs.TrimStartFrame = Ui.IVal(_trimStart);
        fs.TrimEndFrame = Ui.IVal(_trimEnd);
        return fs;
    }

    private void RefreshGeneratedScript()
    {
        // Capture spec even while manually edited, so navigating away and rebuilding the page
        // restores the current control values from AppState.FilterSpec.
        var fs = CaptureSpec();
        if (_manualEdit) return;
        _updatingScript = true;
        try
        {
            _script.Text = _modeBox.SelectedIndex switch
            {
                1 => FilterBuilder.BuildVapourSynthScript(fs),
                2 => FilterBuilder.BuildAviSynthPlusScript(fs),
                _ => FilterBuilder.BuildFfmpegFilter(fs),
            };
        }
        finally { _updatingScript = false; }
    }

    private static BitmapImage CreatePreviewBitmap(string path) => new()
    {
        CreateOptions = BitmapCreateOptions.IgnoreImageCache,
        DecodePixelHeight = 256,
        UriSource = new Uri(path),
    };

    private async void OnRefreshPreview(object sender, RoutedEventArgs e)
    {
        var fs = CaptureSpec();
        if (string.IsNullOrWhiteSpace(fs.VideoPath) || !File.Exists(fs.VideoPath))
        {
            Ui.ShowError("请先选择视频");
            return;
        }
        if (!Ui.CheckFfmpegAvailable()) return;
        CancelPreview();
        _previewCts = new CancellationTokenSource();
        var ct = _previewCts.Token;

        if (sender is Button b) b.IsEnabled = false;
        _info.Text = L.T("正在生成预览…");
        try
        {
            var sec = Ui.Val(_previewSec);
            var vf = _modeBox.SelectedIndex == 0 && !string.IsNullOrWhiteSpace(_script.Text)
                ? _script.Text.Trim()
                : FilterBuilder.BuildFfmpegFilter(fs);

            var tBefore = Ff.ExtractFrameAsync(fs.VideoPath, sec, 420, ct: ct);
            var tAfter = Ff.ExtractFrameAsync(fs.VideoPath, sec, 420, vf, ct, fs.WatermarkPath, fs.WatermarkPosition);
            var results = await Task.WhenAll(tBefore, tAfter);
            var pBefore = results[0];
            var pAfter = results[1];
            if (ct.IsCancellationRequested)
            {
                TryDeleteFile(pBefore);
                TryDeleteFile(pAfter);
                return;
            }

            var oldBefore = _lastBeforePng;
            var oldAfter = _lastAfterPng;
            _lastBeforePng = pBefore;
            _lastAfterPng = pAfter;

            _beforeImg.Source = pBefore != null ? CreatePreviewBitmap(pBefore) : null;
            _afterImg.Source = pAfter != null ? CreatePreviewBitmap(pAfter) : null;
            TryDeleteFile(oldBefore);
            TryDeleteFile(oldAfter);

            _previewGrid.Visibility = (pBefore != null || pAfter != null) ? Visibility.Visible : Visibility.Collapsed;
            _info.Text = pAfter != null ? L.T("预览已更新") : L.T("预览生成失败，请检查滤镜语法");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _info.Text = L.T("失败") + ": " + ex.Message; }
        finally
        {
            if (sender is Button b2) b2.IsEnabled = true;
        }
    }

    private void OnExternalPreview(object sender, RoutedEventArgs e)
    {
        var fs = CaptureSpec();
        if (_modeBox.SelectedIndex == 0)
        {
            if (string.IsNullOrWhiteSpace(fs.VideoPath) || !File.Exists(fs.VideoPath)) { Ui.ShowError("请先选择视频"); return; }
            var ffDir = !string.IsNullOrEmpty(Tools.Ffmpeg) ? Path.GetDirectoryName(Tools.Ffmpeg) : null;
            var ffplay = !string.IsNullOrEmpty(ffDir) ? Path.Combine(ffDir, "ffplay.exe") : "";
            var player = !string.IsNullOrEmpty(ffplay) && File.Exists(ffplay) ? ffplay : (Tools.HasPlayer ? Tools.Player : "");
            if (string.IsNullOrEmpty(player)) { Ui.ShowError(L.T("未找到预览播放器，请在设置 → 组件中心指定 ffplay 或 mpv")); return; }
            var vf = !string.IsNullOrWhiteSpace(_script.Text) ? _script.Text.Trim() : FilterBuilder.BuildFfmpegFilter(fs);
            try
            {
                if (Path.GetFileName(player).Equals("ffplay.exe", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(vf))
                    Runner.LaunchExternal(player, "-vf", vf, fs.VideoPath);
                else
                    Runner.LaunchExternal(player, fs.VideoPath);
            }
            catch (Exception ex) { Ui.ShowError(ex.Message); }
            return;
        }

        // Script file preview (VapourSynth / AviSynth+): write isolated temp file & pass PATH (not raw text!)
        if (!Tools.HasPlayer)
        {
            Ui.ShowError(L.T("未找到预览播放器，请在设置 → 组件中心指定（如 mpv / PotPlayer）。"));
            return;
        }
        var ext = _modeBox.SelectedIndex == 1 ? ".vpy" : ".avs";
        var scriptText = string.IsNullOrWhiteSpace(_script.Text)
            ? (_modeBox.SelectedIndex == 1 ? FilterBuilder.BuildVapourSynthScript(fs) : FilterBuilder.BuildAviSynthPlusScript(fs))
            : _script.Text;
        var tempScript = AppPaths.NewTempFile("preview", ext);
        try
        {
            File.WriteAllText(tempScript, scriptText, new UTF8Encoding(false));
            Runner.LaunchExternal(Tools.Player, tempScript);
        }
        catch (Exception ex) { Ui.ShowError(ex.Message); }
    }

    private async void OnSaveScript(object sender, RoutedEventArgs e)
    {
        var ext = _modeBox.SelectedIndex switch { 1 => ".vpy", 2 => ".avs", _ => ".txt" };
        var suggested = string.IsNullOrWhiteSpace(_video.Text) ? "filter" : Path.GetFileNameWithoutExtension(_video.Text);
        var path = await Pick.SaveAsync(suggested, ext);
        if (path == null) return;
        try
        {
            File.WriteAllText(path, _script.Text ?? "", new UTF8Encoding(false));
            _info.Text = L.F("已保存：{0}", "Saved: {0}", path);
        }
        catch (Exception ex) { Ui.ShowError(ex.Message); }
    }

    private void OnSendToVideo(object sender, RoutedEventArgs e)
    {
        var fs = CaptureSpec();
        var vf = _modeBox.SelectedIndex == 0 && !string.IsNullOrWhiteSpace(_script.Text)
            ? _script.Text.Trim()
            : FilterBuilder.BuildFfmpegFilter(fs);
        AppState.Current.SendFilterToVideo(vf, fs.VideoPath);
        _info.Text = !string.IsNullOrWhiteSpace(fs.WatermarkPath)
            ? L.T("已发送滤镜链到视频页（图片水印需在滤镜页直接压制）")
            : L.T("已发送到视频页");
        App.Window?.SelectTab("video");
    }

    private void SetAutoSuggestedOutput(string path)
    {
        _autoSuggestedOut = path;
        _settingAutoOut = true;
        try { _out.Text = path; }
        finally { _settingAutoOut = false; }
    }

    private bool IsAutoVideoOutput(string? videoPath, string normalizedOut)
    {
        if (string.IsNullOrEmpty(normalizedOut)) return false;
        if (!string.IsNullOrEmpty(_autoSuggestedOut) &&
            string.Equals(normalizedOut, Cmd.NormalizePath(_autoSuggestedOut), StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.IsNullOrWhiteSpace(videoPath)) return false;
        try
        {
            var fullOut = Path.GetFullPath(normalizedOut);
            var defaultOut = Cmd.OutputIn(videoPath, "_filtered", ".mp4", "");
            if (string.Equals(fullOut, Path.GetFullPath(defaultOut), StringComparison.OrdinalIgnoreCase))
                return true;
            var baseDir = Path.GetDirectoryName(videoPath) ?? ".";
            var baseDefault = Path.Combine(baseDir, Path.GetFileNameWithoutExtension(videoPath) + "_filtered.mp4");
            if (string.Equals(fullOut, Path.GetFullPath(baseDefault), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        catch { }
        return false;
    }

    private static bool IsExplicitVideoContainerExtension(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".mkv" or ".mov" or ".avi" or ".flv" or ".ts";

    private async Task StartEncodeAsync(bool audioOnly)
    {
        var fs = CaptureSpec();
        if (!Ui.CheckFfmpegAvailable()) return;
        var defaultSuffix = audioOnly ? "_audio" : "_filtered";
        var defaultExt = audioOnly ? ".m4a" : ".mp4";
        var normOut = Cmd.NormalizePath(_out.Text);
        var normVideo = Cmd.NormalizePath(fs.VideoPath);
        bool isAutoVideoOut = IsAutoVideoOutput(normVideo, normOut);
        string rawOutForResolve = audioOnly && isAutoVideoOut ? "" : _out.Text;

        if (_modeBox.SelectedIndex == 0)
        {
            bool explicitFileOut = Ui.IsExplicitFileOutputText(rawOutForResolve);
            if (!Ui.TryResolveAndValidateIoPaths(fs.VideoPath, rawOutForResolve, defaultSuffix, defaultExt, out var videoPath, out var output, "视频", "输出")) return;
            if (audioOnly && !isAutoVideoOut && IsExplicitVideoContainerExtension(output))
            {
                var (proceed, _, chosenOut) = await Ui.ResolveFormatExtensionMismatchAsync(
                    "m4a", ".m4a", output, new[] { "m4a" }, videoPath, "_audio", new[] { videoPath }, isAudioEncoder: false);
                if (!proceed) return;
                output = chosenOut;
                _out.Text = chosenOut;
            }
            else if (explicitFileOut && !string.Equals(Cmd.NormalizePath(rawOutForResolve), output, StringComparison.OrdinalIgnoreCase))
            {
                _out.Text = output;
            }
            fs.VideoPath = videoPath;

            // Snapshot FilterSpec so modifying the page while this job is Pending never mutates the queued encode.
            var specSnap = new FilterSpec
            {
                VideoPath = videoPath,
                SubtitlePath = fs.SubtitlePath,
                WatermarkPath = fs.WatermarkPath,
                WatermarkPosition = fs.WatermarkPosition,
                EnableColor = fs.EnableColor,
                Brightness = fs.Brightness,
                Contrast = fs.Contrast,
                Saturation = fs.Saturation,
                Gamma = fs.Gamma,
                EnableResize = fs.EnableResize,
                Width = fs.Width,
                Height = fs.Height,
                EnableCrop = fs.EnableCrop,
                CropExpr = fs.CropExpr,
                EnablePad = fs.EnablePad,
                PadLeft = fs.PadLeft,
                PadTop = fs.PadTop,
                PadRight = fs.PadRight,
                PadBottom = fs.PadBottom,
                EnableDeinterlace = fs.EnableDeinterlace,
                EnableDenoise = fs.EnableDenoise,
                DenoiseStrength = fs.DenoiseStrength,
                EnableDeband = fs.EnableDeband,
                EnableSharpen = fs.EnableSharpen,
                SharpenStrength = fs.SharpenStrength,
                EnableHdrToSdr = fs.EnableHdrToSdr,
                EnableTrim = fs.EnableTrim,
                TrimStartFrame = fs.TrimStartFrame,
                TrimEndFrame = fs.TrimEndFrame,
            };
            var scriptSnap = _script.Text;
            var previewArgs = FilterBuilder.BuildFfmpegEncodeArgs(specSnap, output, scriptSnap, "x264", 22, audioOnly);
            TaskQueue.Current.Enqueue(
                L.T("视频滤镜") + " · " + Path.GetFileName(videoPath),
                async ctx =>
                {
                    var mi = await Ff.ProbeAsync(videoPath, ctx.Token).ConfigureAwait(false);
                    var fps = mi?.Video?.Fps ?? 0;
                    if (specSnap.EnableTrim && specSnap.TrimEndFrame > specSnap.TrimStartFrame && specSnap.TrimStartFrame > 0 && fps <= 0.01)
                    {
                        if (audioOnly)
                            throw new InvalidOperationException(L.T("无法读取视频帧率，无法按帧号截取音频。"));
                        ctx.Log(L.T("警告：无法读取视频帧率，已跳过音频以避免音画不同步。"));
                    }
                    var runArgs = FilterBuilder.BuildFfmpegEncodeArgs(specSnap, output, scriptSnap, "x264", 22, audioOnly, sourceFps: fps);
                    ctx.CommandPreviewChanged(Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", runArgs));
                    ctx.ExpectedSeconds = specSnap.EnableTrim && specSnap.TrimEndFrame > specSnap.TrimStartFrame && fps > 0.01
                        ? (specSnap.TrimEndFrame - Math.Max(0, specSnap.TrimStartFrame)) / fps
                        : (mi?.Duration ?? 0);
                    await ctx.RunFfmpegAsync(runArgs).ConfigureAwait(false);
                },
                fileName: Path.GetFileName(videoPath),
                outputPath: output,
                commandPreview: Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", previewArgs),
                openWindow: true);
            _info.Text = L.T("已加入任务队列");
            return;
        }

        if (_modeBox.SelectedIndex == 2)
        {
            bool explicitFileOut = Ui.IsExplicitFileOutputText(rawOutForResolve);
            var videoPath = normVideo;
            string? defaultSrc = !string.IsNullOrEmpty(videoPath) && File.Exists(videoPath) ? videoPath : null;
            var avoid = !string.IsNullOrEmpty(videoPath) ? new[] { videoPath } : Array.Empty<string>();
            var outRes = Cmd.ResolveOutputFile(rawOutForResolve, defaultSrc, defaultSuffix, defaultExt, avoid,
                TaskQueue.Current.GetReservedOutputPaths());
            if (!outRes.Ok)
            {
                Ui.ShowOutputPathError(outRes, "输出");
                return;
            }
            var output = outRes.Path;
            if (audioOnly && !isAutoVideoOut && IsExplicitVideoContainerExtension(output))
            {
                var (proceed, _, chosenOut) = await Ui.ResolveFormatExtensionMismatchAsync(
                    "m4a", ".m4a", output, new[] { "m4a" }, defaultSrc ?? output, "_audio", avoid, isAudioEncoder: false);
                if (!proceed) return;
                output = chosenOut;
                _out.Text = chosenOut;
            }
            else if (explicitFileOut && !string.Equals(Cmd.NormalizePath(rawOutForResolve), output, StringComparison.OrdinalIgnoreCase))
            {
                _out.Text = output;
            }
            var scriptText = string.IsNullOrWhiteSpace(_script.Text) ? FilterBuilder.BuildAviSynthPlusScript(fs) : _script.Text;
            bool isWebm = Cmd.IsWebmOutput(output);

            static System.Collections.Generic.List<string> BuildAvsFfmpegArgs(string avsPath, string outPath, bool audOnly, bool webm)
            {
                var a = new System.Collections.Generic.List<string> { "-y", "-hide_banner", "-nostdin", "-i", avsPath };
                if (audOnly)
                {
                    var ext = Path.GetExtension(outPath).ToLowerInvariant();
                    string[] audioCodecArgs = ext switch
                    {
                        ".opus" or ".ogg" or ".webm" => new[] { "-c:a", "libopus", "-b:a", "160k" },
                        ".mp3" => new[] { "-c:a", "libmp3lame", "-b:a", "192k" },
                        ".flac" => new[] { "-c:a", "flac" },
                        ".wav" => new[] { "-c:a", "pcm_s16le" },
                        ".alac" => new[] { "-c:a", "alac" },
                        _ => new[] { "-c:a", "aac", "-b:a", "160k" },
                    };
                    a.Add("-vn");
                    a.AddRange(audioCodecArgs);
                    a.Add(outPath);
                }
                else if (webm)
                {
                    a.AddRange(new[] { "-c:v", "libvpx-vp9", "-deadline", "good", "-cpu-used", "4", "-row-mt", "1", "-crf", "22", "-b:v", "0", "-pix_fmt", "yuv420p", "-c:a", "libopus", "-b:a", "160k", outPath });
                }
                else
                {
                    a.AddRange(new[] { "-c:v", "libx264", "-preset", "medium", "-crf", "22", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "160k" });
                    if (Cmd.IsMp4FamilyOutput(outPath))
                        a.AddRange(new[] { "-movflags", "+faststart" });
                    a.Add(outPath);
                }
                return a;
            }

            var previewCmd = Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg",
                BuildAvsFfmpegArgs("script.avs", output, audioOnly, isWebm));
            TaskQueue.Current.Enqueue(
                "AVS · " + Path.GetFileName(output),
                async ctx =>
                {
                    // Create and clean up temp .avs inside the job body so TaskQueue.RetryItem works
                    // and pending cancellations never leak temp scripts.
                    var tempAvs = AppPaths.NewTempFile("avs-encode", ".avs");
                    try
                    {
                        File.WriteAllText(tempAvs, scriptText, new UTF8Encoding(false));
                        if (!string.IsNullOrEmpty(defaultSrc))
                        {
                            var mi = await Ff.ProbeAsync(defaultSrc, ctx.Token).ConfigureAwait(false);
                            ctx.ExpectedSeconds = mi?.Duration ?? 0;
                        }
                        var runArgs = BuildAvsFfmpegArgs(tempAvs, output, audioOnly, isWebm);
                        ctx.CommandPreviewChanged(Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", runArgs));
                        await ctx.RunFfmpegAsync(runArgs).ConfigureAwait(false);
                    }
                    finally { TryDeleteFile(tempAvs); }
                },
                fileName: Path.GetFileName(output),
                outputPath: output,
                commandPreview: previewCmd,
                openWindow: true);
            _info.Text = L.T("已加入任务队列");
            return;
        }

        Ui.ShowError(L.T("滤镜页仅支持 FFmpeg / AviSynth+ 直接压制；VapourSynth (.vpy) 请先保存脚本。"));
    }
}
