using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MarukoToolbox.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace MarukoToolbox.Pages;

/// <summary>
/// Video transcoding page: FFmpeg primary engine (with real HW detection for NVENC/QSV/AMF)
/// + optional out-of-process HandBrakeCLI engine (downloaded on demand from the component center), categorized presets with auto-custom tracking,
/// multi-track selection, target-size rate control, HDR->SDR, cropdetect, command preview, and batching.
/// </summary>
public sealed class VideoPage : UserControl
{
    // ---- Fluent Preset Selector ----
    private readonly DropDownButton _presetBtn = new()
    {
        Height = 34,
        MinHeight = 34,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Left,
        Padding = new Thickness(10, 0, 10, 0),
    };
    private readonly FontIcon _presetGlyph = new()
    {
        Glyph = "\uE70F",
        FontFamily = new FontFamily("Segoe Fluent Icons"),
        FontSize = 13,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _presetTitleText = new()
    {
        FontFamily = S.UiFont,
        FontSize = S.FontSize,
        FontWeight = FontWeights.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _presetDescText = Ui.Hint("");
    private readonly Button _delPresetBtn = Ui.Btn("删除预设", double.NaN);
    private readonly Flyout _presetFlyout = new()
    {
        Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
    };
    private readonly ScrollViewer _presetFlyoutScroll = new()
    {
        MaxHeight = 460,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };
    private readonly StackPanel _presetFlyoutList = new() { Spacing = 2, Width = 468 };

    private readonly ComboBox _engine = Ui.Combo("FFmpeg（默认）", "HandBrake（可选）");

    private readonly PathRow _in = new("视频");
    private readonly PathRow _out = new("输出");
    private readonly PathRow _sub = new("字幕");
    private readonly StackPanel _infoBadgeRow = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly TextBlock _info = Ui.Hint("");

    private readonly ComboBox _encoder = MakeCompatCombo(Array.Empty<string>());
    private readonly ComboBox _speed = Ui.Combo(Cmd.Speeds);
    private readonly ComboBox _container = MakeCompatCombo(Cmd.Containers);
    private readonly ComboBox _fpsMode = Ui.Combo("常用帧率", "整数帧率", "分数帧率");
    private readonly ComboBox _fps = Ui.Combo(Cmd.CommonFps);
    private readonly NumBox _fpsNum = Ui.Num(30, 1, 480, 1, 140);
    private readonly NumBox _fpsNumA = Ui.Num(24000, 1, 100000, 1, 76);
    private readonly NumBox _fpsNumB = Ui.Num(1001, 1, 10001, 1, 68);
    private readonly CheckBox _keepFps = Ui.Chk("保持原帧率");
    private FrameworkElement? _fracPanel;
    private readonly record struct VideoLayout(
        double LabelW,
        double PrimaryCtlW,
        double SecondaryCtlW,
        double RangeCtlW,
        double FpsModeW,
        double BatchColW);
    private VideoLayout _layout;

    private readonly ComboBox _rateMode = Ui.Combo("CRF / 质量", "平均码率（kbps）", "2Pass 双遍", "目标大小");
    private readonly TextBlock _rateLabel = Ui.Label("CRF");
    private readonly NumBox _quality = Ui.Num(23, 0, 63, 0.5, 140);
    private readonly NumBox _bitrate = Ui.Num(2500, 100, 200_000, 100, 140);
    private readonly NumBox _targetMb = Ui.Num(25, 1, 100_000, 1, 140);
    private readonly TextBlock _targetHint = Ui.Hint("");
    private readonly TextBlock _targetUnit = Ui.Label("(MB)");
    // The value box, its unit suffix and the estimate hint are a single adaptive-row cell so that
    // the hint always sits directly right of the target-size box and wraps together with it.
    private readonly StackPanel _rateValueHost = new() { Orientation = Orientation.Horizontal };

    private readonly NumBox _width = Ui.Num(1920, 2, 20_000, 2, 120);
    private readonly NumBox _height = Ui.Num(1080, 2, 20_000, 2, 120);
    private readonly CheckBox _keep = Ui.Chk("保持原分辨率", true);
    private readonly CheckBox _lockRatio = Ui.Chk("保持比例", true);

    private readonly ComboBox _audioMode = Ui.Combo(Cmd.VideoAudioModes);
    private readonly ComboBox _audioBitrate = Ui.Combo("64", "96", "128", "160", "192", "256", "320");
    private readonly ComboBox _audioTrack = Ui.Combo("保留全部音轨");

    private readonly ComboBox _rangeMode = Ui.Combo("帧号范围", "时间范围");
    private readonly NumBox _startFrame = Ui.Num(0, 0, 10_000_000, 1, 106);
    private readonly NumBox _frameCount = Ui.Num(0, 0, 100_000_000, 1, 106);
    private readonly TextBox _startTime = Ui.Text("00:00:00");
    private readonly TextBox _endTime = Ui.Text("00:00:00");

    private readonly ComboBox _subMode = Ui.Combo(Cmd.SubtitleModes);
    private readonly ComboBox _subTrack = Ui.Combo("默认字幕轨");

    private readonly CheckBox _hdrToSdr = Ui.Chk("HDR 转 SDR 色调映射");
    private readonly CheckBox _deinterlace = Ui.Chk("去交错 (bwdif)");
    private readonly TextBox _cropBox = Ui.Text();
    private readonly TextBox _extraFilterBox = Ui.Text();

    private readonly TextBlock _summary = Ui.Hint("");
    private readonly TextBox _cmdPreviewBox = Ui.MultiText(76);
    private Border? _cmdPreviewCard;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _persistTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _cmdPreviewTimer;
    private StackPanel? _deferredCardsHost;
    private UIElement? _frameRangePanel;
    private UIElement? _timeRangePanel;
    private Grid? _rangeHost;
    private bool _deferredCardsBuilt;

    private readonly ObservableCollection<string> _batch = AppState.Current.VideoBatch;
    private readonly ScrollViewer _batchScroll = new()
    {
        Height = 136,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollMode = ScrollMode.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalScrollMode = ScrollMode.Disabled,
        Padding = new Thickness(0, 2, 0, 14),
    };
    private readonly ItemsRepeater _batchRows = new() { Layout = new StackLayout { Spacing = 2 } };
    private readonly CheckBox _batchSub = Ui.Chk("内嵌字幕", true);
    private readonly PathRow _batchOut = new("输出目录");
    private TextBlock? _batchHint;
    private bool _isBatchMode;
    private ToggleButton? _singleModeBtn;
    private ToggleButton? _batchModeBtn;
    private UIElement? _singleFilePanel;
    private UIElement? _batchFilePanel;
    private Grid? _fileHost;
    private Button? _clearBtn;
    private Button? _encodeBtn;

    private List<EncodingPreset> _presets = new();
    private EncodingPreset? _activePreset;
    private EncodingPreset? _lastAppliedPreset;
    private MediaInfo? _mediaInfo;
    private double _srcRatio;
    private double _lockedRatio;
    private bool _syncResolution;
    private bool _suppressEvents;
    private bool _syncCompat;
    private ComboBoxItem? _lastValidEncoder;
    private ComboBoxItem? _lastValidContainer;
    private CancellationTokenSource? _probeCts;

    private string CurrentEngine => _engine.SelectedIndex == 1 ? "handbrake" : "ffmpeg";
    private string SelectedEncoderLabel => (_encoder.SelectedItem as ComboBoxItem)?.Tag as string ?? Encoders.Catalog[0].Label;
    private string SelectedContainer => (_container.SelectedItem as ComboBoxItem)?.Tag as string ?? "mp4";

    private bool _subscribed;
    private bool _unloaded;
    private bool _isDirty;
    private bool _suppressBatchEvents;
    private CancellationTokenSource? _cropCts;
    private readonly Stack<VideoBatchRow> _batchRowPool = new();

    public VideoPage()
    {
        Build();
        SubscribeEvents();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        // Only the current page stays cached while navigating, so parameter changes are written
        // back to App.Settings with a debounce. The command preview is also debounced (150 ms)
        // instead of being rebuilt synchronously on every change.
        EnsureTimers();
    }

    private void EnsureTimers()
    {
        if (_persistTimer == null)
        {
            _persistTimer = DispatcherQueue.CreateTimer();
            _persistTimer.Interval = TimeSpan.FromMilliseconds(400);
            _persistTimer.IsRepeating = false;
            _persistTimer.Tick += OnPersistTimerTick;
        }
        if (_cmdPreviewTimer == null)
        {
            _cmdPreviewTimer = DispatcherQueue.CreateTimer();
            _cmdPreviewTimer.Interval = TimeSpan.FromMilliseconds(150);
            _cmdPreviewTimer.IsRepeating = false;
            _cmdPreviewTimer.Tick += OnCmdPreviewTimerTick;
        }
    }

    private void OnPersistTimerTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args) => Persist();

    private void OnCmdPreviewTimerTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (_cmdPreviewCard?.Visibility == Visibility.Visible) UpdateCommandPreview();
    }

    /// <summary>
    /// Stops the debounce timers and detaches their Tick handlers. A DispatcherQueueTimer can
    /// stay registered with the dispatcher after Stop(), so a Tick lambda capturing this page
    /// would keep the page (and its native XAML tree) alive after navigation.
    /// </summary>
    private void ReleaseTimers()
    {
        if (_persistTimer != null)
        {
            _persistTimer.Stop();
            _persistTimer.Tick -= OnPersistTimerTick;
            _persistTimer = null;
        }
        if (_cmdPreviewTimer != null)
        {
            _cmdPreviewTimer.Stop();
            _cmdPreviewTimer.Tick -= OnCmdPreviewTimerTick;
            _cmdPreviewTimer = null;
        }
    }

    private void SubscribeEvents()
    {
        if (_subscribed) return;
        _subscribed = true;
        Encoders.CapabilitiesUpdated += OnCapabilitiesUpdated;
        AppState.Current.VideoInputRequested += OnExternalVideoInput;
        AppState.Current.VideoBatchRequested += OnExternalVideoBatch;
        AppState.Current.VideoFilterRequested += OnExternalVideoFilter;
        _batch.CollectionChanged += OnBatchCollectionChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _unloaded = false;
        EnsureTimers();
        // The repeater subscribes to the AppState-owned ObservableCollection through ItemsSource;
        // detach it on Unloaded so a discarded page is not kept alive by the shared list.
        _batchRows.ItemsSource = _batch;
        QueueDeferredCards();
        SubscribeEvents();
        var st = AppState.Current;
        if (!string.Equals(_extraFilterBox.Text, st.VideoExtraFilter, StringComparison.Ordinal))
        {
            _extraFilterBox.Text = st.VideoExtraFilter;
            if (!string.IsNullOrWhiteSpace(st.VideoExtraFilter)) MarkCustomMode();
        }
        if (!string.IsNullOrWhiteSpace(st.VideoInput) &&
            !string.Equals(_in.Text, st.VideoInput, StringComparison.OrdinalIgnoreCase))
        {
            if (_isBatchMode) SetMode(false, save: false);
            SetInput(st.VideoInput);
        }
        RefreshEncoderList(keepCurrent: true);
        EnsureValidCompatibilityAndRefresh();
        UpdateBatchUi();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _unloaded = true;
        // Detach the repeater from the AppState-owned collection; otherwise its CollectionChanged
        // subscription keeps this page (and its native XAML tree) alive after navigation.
        _batchRows.ItemsSource = null;
        _batchRowPool.Clear();
        if (_subscribed)
        {
            _subscribed = false;
            Encoders.CapabilitiesUpdated -= OnCapabilitiesUpdated;
            AppState.Current.VideoInputRequested -= OnExternalVideoInput;
            AppState.Current.VideoBatchRequested -= OnExternalVideoBatch;
            AppState.Current.VideoFilterRequested -= OnExternalVideoFilter;
            _batch.CollectionChanged -= OnBatchCollectionChanged;
        }
        ReleaseTimers();
        // Flush unsaved encoding parameters only when something actually changed on this page.
        if (_isDirty)
        {
            try { Persist(); } catch { }
        }
        _probeCts?.Cancel();
        _probeCts?.Dispose();
        _probeCts = null;
        CancelCropDetect();
    }

    private void CancelCropDetect()
    {
        var cts = _cropCts;
        _cropCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
    }

    private void OnCapabilitiesUpdated(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_unloaded || !_subscribed) return;
            RefreshEncoderList(keepCurrent: true);
            EnsureValidCompatibilityAndRefresh();
            UpdatePresetBarVisuals();
        });
    }

    private void OnExternalVideoInput(string path)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_unloaded || !_subscribed) return;
            if (_isBatchMode) SetMode(false, save: false);
            SetInput(path);
        });
    }

    private void OnExternalVideoBatch(IReadOnlyList<string> files)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_unloaded || !_subscribed) return;
            if (!_isBatchMode) SetMode(true, save: false);
            UpdateBatchUi();
        });
    }

    private void OnExternalVideoFilter(string filter)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_unloaded || !_subscribed) return;
            _extraFilterBox.Text = filter;
            if (!string.IsNullOrWhiteSpace(AppState.Current.VideoInput) && _in.Text != AppState.Current.VideoInput)
            {
                if (_isBatchMode) SetMode(false, save: false);
                SetInput(AppState.Current.VideoInput);
            }
            if (!string.IsNullOrWhiteSpace(filter)) MarkCustomMode();
            UpdateSummary();
        });
    }

    private void OnBatchCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_suppressBatchEvents) return;
        UpdateBatchUi();
    }

    private void Build()
    {
        var s = App.Settings;
        var st = AppState.Current;
        _suppressEvents = true;

        _engine.SelectedIndex = s.VideoEngine == "handbrake" ? 1 : 0;
        RefreshEncoderList(keepCurrent: false, preferredLabel: s.HbEncoder);

        SelectItem(_speed, Cmd.Speeds, s.HbSpeed);
        SelectCompatItem(_container, s.HbContainer);
        EnsureValidCompatibilityAndRefresh();
        SelectItem(_fpsMode, new[] { "常用帧率", "整数帧率", "分数帧率" }, s.HbFpsMode);
        _fpsNumA.Value = s.FpsNumA;
        _fpsNumB.Value = s.FpsNumB;
        if (s.HbFps.Contains('/'))
        {
            var p = s.HbFps.Split('/');
            if (p.Length == 2 && int.TryParse(p[0], out var a) && int.TryParse(p[1], out var b))
            {
                _fpsNumA.Value = a;
                _fpsNumB.Value = b;
            }
        }
        else if (double.TryParse(s.HbFps, NumberStyles.Float, CultureInfo.InvariantCulture, out var savedFps))
        {
            _fpsNum.Value = savedFps;
            SelectItem(_fps, Cmd.CommonFps, savedFps.ToString("0.###", CultureInfo.InvariantCulture));
        }
        _keepFps.IsChecked = s.HbFps == "保持原帧率";

        _rateMode.SelectedIndex = s.HbMode switch
        {
            "bitrate" => 1,
            "twopass" => 2,
            "targetsize" => 3,
            _ => 0,
        };
        _quality.Value = s.HbQuality;
        _bitrate.Value = s.HbBitrate;
        _targetMb.Value = s.TargetSizeMb;

        _width.Value = s.Width;
        _height.Value = s.Height;
        _keep.IsChecked = s.KeepResolution;
        _lockRatio.IsChecked = s.LockAspect;

        SelectItem(_audioMode, Cmd.VideoAudioModes, s.HbAudioMode);
        SelectItem(_audioBitrate, new[] { "64", "96", "128", "160", "192", "256", "320" }, s.HbAudioBitrate.ToString(CultureInfo.InvariantCulture));
        SelectItem(_subMode, Cmd.SubtitleModes, s.HbSubtitleMode);

        _startFrame.Value = s.StartFrame;
        _frameCount.Value = s.FrameCount;
        _rangeMode.SelectedIndex = st.VideoUseTimeRange ? 1 : 0;
        _startTime.Text = st.VideoStartTime;
        _endTime.Text = st.VideoEndTime;
        _startTime.Width = 106;
        _endTime.Width = 106;
        Ui.Tabular(_startTime);
        Ui.Tabular(_endTime);

        _hdrToSdr.IsChecked = s.HdrToSdr;
        _deinterlace.IsChecked = s.Deinterlace;
        _cropBox.Text = st.VideoCrop;
        _cropBox.PlaceholderText = "w:h:x:y";
        _cropBox.HorizontalAlignment = HorizontalAlignment.Stretch;
        _extraFilterBox.Text = st.VideoExtraFilter;
        _extraFilterBox.PlaceholderText = L.T("可选：附加 FFmpeg -vf 滤镜链");

        _in.Text = st.VideoInput;
        _in.Box.PlaceholderText = L.T("选择视频文件（也可以直接拖进窗口）");
        _out.Text = st.VideoOutput;
        _out.Box.PlaceholderText = L.T("留空则输出到源文件同目录");
        _sub.Text = st.VideoSubtitle;
        _sub.Box.PlaceholderText = L.T("可选：外挂字幕 .ass / .srt / .ssa");
        _batchOut.Text = s.OutputDir;
        _batchOut.Box.PlaceholderText = L.T("留空则输出到源文件同目录");
        _batchSub.IsChecked = s.EmbedSubBatch;

        _rateValueHost.Children.Add(_quality);
        _rateValueHost.Children.Add(_bitrate);
        _rateValueHost.Children.Add(_targetMb);
        _targetUnit.Margin = new Thickness(6, 0, 0, 0);
        _rateValueHost.Children.Add(_targetUnit);
        _targetHint.Margin = new Thickness(8, 0, 0, 0);
        _rateValueHost.Children.Add(_targetHint);

        _suppressEvents = false;

        // ---- Wire interactive events (every encoding tweak auto-switches preset to Custom!) ----
        _engine.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            App.Settings.VideoEngine = CurrentEngine;
            RefreshEncoderList(keepCurrent: true);
            EnsureValidCompatibilityAndRefresh();
            UpdateOutputExtension();
            OnEncodingParamChanged();
        };
        _encoder.SelectionChanged += OnEncoderSelectionChanged;
        _speed.SelectionChanged += (_, _) => OnEncodingParamChanged();
        _container.SelectionChanged += OnContainerSelectionChanged;
        _rateMode.SelectionChanged += (_, _) => { UpdateRateMode(); OnEncodingParamChanged(); };
        _quality.ValueChanged += (_, _) => OnEncodingParamChanged();
        _bitrate.ValueChanged += (_, _) => OnEncodingParamChanged();
        _targetMb.ValueChanged += (_, _) => OnEncodingParamChanged();
        _audioMode.SelectionChanged += (_, _) => { UpdateAudioControls(); OnEncodingParamChanged(); };
        _audioBitrate.SelectionChanged += (_, _) => OnEncodingParamChanged();
        _audioTrack.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            st.VideoAudioTrackIndex = _audioTrack.SelectedIndex == 0 ? -1 : _audioTrack.SelectedIndex - 1;
            UpdateSummary();
        };
        _subMode.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            UpdateSummary();
            SchedulePersist();
        };
        _rangeMode.SelectionChanged += (_, _) => ApplyRangeMode();
        _subTrack.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            st.VideoSubtitleTrackIndex = Math.Max(0, _subTrack.SelectedIndex);
            UpdateSummary();
        };

        _width.ValueChanged += (_, _) =>
        {
            if (_syncResolution) return;
            SyncResolution(true);
            if (_lockRatio.IsChecked != true) UpdateLockLabel();
            OnEncodingParamChanged();
        };
        _height.ValueChanged += (_, _) =>
        {
            if (_syncResolution) return;
            SyncResolution(false);
            if (_lockRatio.IsChecked != true) UpdateLockLabel();
            OnEncodingParamChanged();
        };
        _lockRatio.Checked += (_, _) =>
        {
            _lockedRatio = EffectiveRatio();
            App.Settings.LockAspect = true;
            UpdateLockLabel();
            if (!_suppressEvents) SchedulePersist();
        };
        _lockRatio.Unchecked += (_, _) =>
        {
            App.Settings.LockAspect = false;
            UpdateLockLabel();
            if (!_suppressEvents) SchedulePersist();
        };
        _keep.Checked += (_, _) => { UpdateKeepResolution(); OnEncodingParamChanged(); };
        _keep.Unchecked += (_, _) => { UpdateKeepResolution(); OnEncodingParamChanged(); };

        _hdrToSdr.Checked += (_, _) => OnEncodingParamChanged();
        _hdrToSdr.Unchecked += (_, _) => OnEncodingParamChanged();
        _deinterlace.Checked += (_, _) => OnEncodingParamChanged();
        _deinterlace.Unchecked += (_, _) => OnEncodingParamChanged();
        _cropBox.TextChanged += (_, _) =>
        {
            st.VideoCrop = _cropBox.Text;
            if (!_suppressEvents && !string.IsNullOrWhiteSpace(_cropBox.Text)) MarkCustomMode();
            UpdateSummary();
        };
        _extraFilterBox.TextChanged += (_, _) =>
        {
            st.VideoExtraFilter = _extraFilterBox.Text;
            if (!_suppressEvents && !string.IsNullOrWhiteSpace(_extraFilterBox.Text)) MarkCustomMode();
            UpdateSummary();
        };
        _in.Box.TextChanged += (_, _) => { st.VideoInput = _in.Text; UpdateSummary(); };
        _out.Box.TextChanged += (_, _) => { st.VideoOutput = _out.Text; UpdateSummary(); };
        _sub.Box.TextChanged += (_, _) => { st.VideoSubtitle = _sub.Text; UpdateSummary(); };
        _startTime.TextChanged += (_, _) => { st.VideoStartTime = _startTime.Text; UpdateSummary(); };
        _endTime.TextChanged += (_, _) => { st.VideoEndTime = _endTime.Text; UpdateSummary(); };
        _startFrame.ValueChanged += (_, _) => { if (!_suppressEvents) { UpdateSummary(); SchedulePersist(); } };
        _frameCount.ValueChanged += (_, _) => { if (!_suppressEvents) { UpdateSummary(); SchedulePersist(); } };

        _in.Button.Click += OnPickVideo;
        _out.Button.Click += OnPickOut;
        _sub.Button.Click += OnPickSub;
        _batchOut.Button.Click += async (_, _) =>
        {
            var dir = await Pick.FolderAsync();
            if (dir != null) { _batchOut.Text = dir; SchedulePersist(); }
        };
        _batchOut.Box.TextChanged += (_, _) => { if (!_suppressEvents) { UpdateSummary(); SchedulePersist(); } };
        _batchSub.Checked += (_, _) => { if (!_suppressEvents) { UpdateSummary(); SchedulePersist(); } };
        _batchSub.Unchecked += (_, _) => { if (!_suppressEvents) { UpdateSummary(); SchedulePersist(); } };

        // ---- Preset Bar (clean single card, borderless tabular specs, categorized flyout) ----
        _layout = ComputeVideoLayout();
        double lbl = _layout.LabelW;
        double ctl = _layout.PrimaryCtlW;
        double secCtl = _layout.SecondaryCtlW;
        const double colGap = 20;
        double subLbl = lbl; // same column as the main label so a wrapped unit's control lines up with the controls above
        _quality.Width = secCtl;
        _bitrate.Width = secCtl;
        _targetMb.Width = secCtl;

        _presetGlyph.Opacity = 0.82;
        _presetBtn.Content = Ui.HStack(8, _presetGlyph, _presetTitleText);
        _presetDescText.TextTrimming = TextTrimming.CharacterEllipsis;
        _presetDescText.Opacity = 0.85;

        _presetFlyoutScroll.Content = _presetFlyoutList;
        _presetFlyout.Content = _presetFlyoutScroll;
        if (S.AppStyle("PresetFlyoutPresenterStyle") is { } flyoutStyle)
            _presetFlyout.FlyoutPresenterStyle = flyoutStyle;
        _presetFlyout.Opening += (_, _) => PopulatePresetFlyout();
        _presetBtn.Flyout = _presetFlyout;

        var savePresetBtn = Ui.Btn("保存预设", double.NaN);
        savePresetBtn.Padding = new Thickness(12, 0, 12, 0);
        savePresetBtn.Click += OnSavePreset;

        _delPresetBtn.Padding = new Thickness(10, 0, 10, 0);
        _delPresetBtn.Visibility = Visibility.Collapsed;
        _delPresetBtn.Click += OnDeletePreset;

        var presetTopRow = Ui.Row(8,
            (Ui.Px(lbl), Ui.Label("压制方案", 0, true)),
            (Ui.Star(), _presetBtn),
            (Ui.Auto(), savePresetBtn),
            (Ui.Auto(), _delPresetBtn));

        _presetDescText.Margin = new Thickness(lbl + 8, 6, 0, 0);

        var presetCard = new Border
        {
            Style = S.AppStyle("CardBorderStyle"),
            Padding = new Thickness(16, 12, 16, 12),
            Child = Ui.VStack(0, presetTopRow, _presetDescText),
        };

        // ---- File card (Single / Batch segmented switch + Clear button, from PR #3) ----
        ToggleButton MakeModeBtn(string text) => new()
        {
            Content = L.T(text),
            FontSize = S.FontSize,
            FontFamily = S.UiFont,
            Height = 26,
            MinHeight = 26,
            Padding = new Thickness(12, 0, 12, 0),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Center,
        };

        _singleModeBtn = MakeModeBtn("单文件");
        _batchModeBtn = MakeModeBtn("批量处理");
        _singleModeBtn.Click += (_, _) => SetMode(false, save: true);
        _batchModeBtn.Click += (_, _) => SetMode(true, save: true);

        var modeGrid = new Grid { ColumnSpacing = 2 };
        modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Auto() });
        modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Auto() });
        Grid.SetColumn(_singleModeBtn, 0);
        Grid.SetColumn(_batchModeBtn, 1);
        modeGrid.Children.Add(_singleModeBtn);
        modeGrid.Children.Add(_batchModeBtn);

        var modeSwitch = new Border
        {
            Style = S.AppStyle("ModeSwitchBorderStyle"),
            Child = modeGrid,
        };

        _clearBtn = Ui.ClearBtn();
        _clearBtn.Click += (_, _) => ClearCurrentFiles();

        var fileRows = new StackPanel { Spacing = 5 };
        fileRows.Children.Add(Ui.Row(8, (Ui.Px(lbl), Ui.Label("视频")), (Ui.Star(), _in)));
        fileRows.Children.Add(Ui.Row(8, (Ui.Px(lbl), Ui.Label("输出")), (Ui.Star(), _out)));
        fileRows.Children.Add(Ui.Row(8, (Ui.Px(lbl), Ui.Label("字幕")), (Ui.Star(), _sub)));
        fileRows.Children.Add(Ui.HStack(8, _infoBadgeRow, _info));
        _singleFilePanel = fileRows;

        // ---- Batch file panel (merged into top File card, virtualized ItemsRepeater + resizable grip) ----
        _batchScroll.Content = _batchRows;
        _batchRows.ItemsSource = _batch;
        _batchRows.ItemTemplate = new BatchRowFactory(this);

        Ui.AttachPathRowFileDrop(_in, files =>
        {
            if (files.Count == 0) return;
            if (files.Count > 1)
            {
                SetMode(true, save: true);
                AddBatchFiles(files);
                return;
            }
            SetInput(files[0]);
        }, "拖放视频文件");
        Ui.AttachPathRowFileDrop(_sub, files =>
        {
            var sub = files.FirstOrDefault(f => Pick.MatchesExtension(f, Pick.SubFilters));
            if (sub != null) _sub.Text = sub;
        }, "拖放字幕文件");

        var listFrame = new Border
        {
            Style = S.AppStyle("ListSurfaceBorderStyle"),
            Child = _batchScroll,
        };
        Ui.AttachFileDrop(listFrame, AddBatchFiles);
        Ui.AttachFileDrop(this, files =>
        {
            if (files.Count == 0) return;
            if (_isBatchMode)
            {
                AddBatchFiles(files);
                return;
            }
            if (files.Count > 1)
            {
                SetMode(true, save: true);
                AddBatchFiles(files);
                return;
            }
            var ext = Path.GetExtension(files[0]);
            if (Pick.SubFilters.Any(sf => string.Equals(sf, ext, StringComparison.OrdinalIgnoreCase)))
                _sub.Text = files[0];
            else
                SetInput(files[0]);
        });

        var listHint = Ui.Hint("把视频拖到这里即可加入列表，或点击右侧「添加」");
        listHint.Margin = new Thickness(14, 12, 14, 0);
        listHint.VerticalAlignment = VerticalAlignment.Top;
        listHint.IsHitTestVisible = false;
        _batchHint = listHint;

        var gripBar = new Border { Style = S.AppStyle("GripBarBorderStyle") };
        var grip = new Border
        {
            Height = 14,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = gripBar,
        };
        Ui.SetTip(grip, "上下拖动调整列表高度");
        double dragStartY = 0, dragStartH = 0;
        bool dragging = false;
        grip.PointerPressed += (_, e) =>
        {
            dragging = true;
            dragStartY = e.GetCurrentPoint(this).Position.Y;
            dragStartH = _batchScroll.Height;
            grip.CapturePointer(e.Pointer);
            e.Handled = true;
        };
        grip.PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            var dy = e.GetCurrentPoint(this).Position.Y - dragStartY;
            _batchScroll.Height = Math.Clamp(dragStartH + dy, 126, 620);
        };
        grip.PointerReleased += (_, e) => { dragging = false; grip.ReleasePointerCapture(e.Pointer); };
        grip.PointerCaptureLost += (_, _) => dragging = false;

        var listHost = new Grid();
        listHost.Children.Add(listFrame);
        listHost.Children.Add(listHint);

        var listWithGrip = new StackPanel { Spacing = 0 };
        listWithGrip.Children.Add(listHost);
        listWithGrip.Children.Add(grip);

        double batchColW = _layout.BatchColW;
        var addBatchBtn = Ui.Btn("添加", double.NaN);
        addBatchBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        addBatchBtn.Click += async (_, _) => AddBatchFiles(await Pick.FilesAsync(Pick.MediaFilters));
        _batchSub.Height = Ui.CtlH;
        _batchSub.VerticalAlignment = VerticalAlignment.Center;
        Ui.SetTip(_batchSub, "批量压制时自动匹配与视频同名的 .ass / .srt / .ssa 字幕；嵌入方式跟随下方「范围与字幕 → 字幕」设置（下方选「不内嵌」且找到同名字幕时默认烧录进画面）。");

        var batchCol = new StackPanel { Spacing = 6, Width = batchColW, VerticalAlignment = VerticalAlignment.Top };
        batchCol.Children.Add(addBatchBtn);
        batchCol.Children.Add(_batchSub);

        var batchGrid = Ui.Row(10, (Ui.Star(), listWithGrip), (Ui.Px(batchColW), batchCol));
        _batchOut.ColumnSpacing = 10;
        _batchOut.Margin = new Thickness(0, 4, 0, 0);
        _batchOut.Button.Width = batchColW;

        var batchPanel = Ui.VStack(0, batchGrid, _batchOut);
        _batchFilePanel = batchPanel;

        var fileHost = Ui.EntranceChildren(new Grid(), 14);
        fileHost.Children.Add(_singleFilePanel);
        _fileHost = fileHost;

        var fileGroup = Ui.Group(
            "文件",
            fileHost,
            "选择要压制的视频；可切换「单文件」或「批量处理」模式。",
        Ui.HStack(8, _clearBtn, modeSwitch));

        // ---- Video encoding card ----
        var fpsRowHost = MakeFpsHost(_layout.FpsModeW);

        _fpsMode.SelectionChanged += (_, _) => { UpdateFpsControls(); OnEncodingParamChanged(); };
        _fps.SelectionChanged += (_, _) => OnEncodingParamChanged();
        _fpsNum.ValueChanged += (_, _) => OnEncodingParamChanged();
        _fpsNumA.ValueChanged += (_, _) => OnEncodingParamChanged();
        _fpsNumB.ValueChanged += (_, _) => OnEncodingParamChanged();
        _keepFps.Checked += (_, _) => { UpdateFpsControls(); OnEncodingParamChanged(); };
        _keepFps.Unchecked += (_, _) => { UpdateFpsControls(); OnEncodingParamChanged(); };

        var videoRows = new StackPanel { Spacing = 8 };
        videoRows.Children.Add(Ui.Row(8,
            (Ui.Px(lbl), Ui.Label("压制引擎")), (Ui.Px(ctl), _engine),
            (Ui.Px(colGap), new Border()),
            (Ui.Px(subLbl), Ui.Label("容器")), (Ui.Px(secCtl), _container),
            (Ui.Star(), new Border())));

        videoRows.Children.Add(Ui.Row(8,
            (Ui.Px(lbl), Ui.Label("编码器")), (Ui.Px(ctl), _encoder),
            (Ui.Px(colGap), new Border()),
            (Ui.Px(subLbl), Ui.Label("速度")), (Ui.Px(secCtl), _speed),
            (Ui.Star(), new Border())));

        videoRows.Children.Add(Ui.Row(8,
            (Ui.Px(lbl), Ui.Label("码率控制")), (Ui.Px(ctl), _rateMode),
            (Ui.Px(colGap), new Border()),
            (Ui.Px(subLbl), _rateLabel), (Ui.Auto(), _rateValueHost),
            (Ui.Star(), new Border())));

        videoRows.Children.Add(Ui.Row(8,
            (Ui.Px(lbl), Ui.Label("帧率")), (Ui.Px(ctl), fpsRowHost),
            (Ui.Px(colGap), new Border()),
            (Ui.Star(), _keepFps)));

        videoRows.Children.Add(Ui.Row(8,
            (Ui.Px(lbl), Ui.Label("分辨率")), (Ui.Px(ctl), MakeResolutionHost()),
            (Ui.Px(colGap), new Border()),
            (Ui.Star(), Ui.HStack(12, _lockRatio, _keep))));

        // The audio and range/subtitle/filter cards are secondary: they are built after the first
        // frame (BuildDeferredCards) and dropped into this placeholder, which keeps startup and
        // page-switch latency down.
        _deferredCardsHost = Ui.EntranceChildren(new StackPanel { Spacing = 12 }, 16);

        // ---- Sticky Bottom Footer Bar + Collapsible Command Preview (from PR #3) ----
        var cmdToggleBtn = Ui.Btn("查看命令", 96);
        var copyCmdBtn = Ui.Btn("复制命令", 96);
        var encodeBtn = Ui.AccentBtn("开始压制", double.NaN);
        encodeBtn.MinWidth = 132;
        encodeBtn.Padding = new Thickness(16, 4, 16, 4);
        encodeBtn.HorizontalAlignment = HorizontalAlignment.Right;
        encodeBtn.Click += OnStartAction;
        _encodeBtn = encodeBtn;

        _cmdPreviewBox.IsReadOnly = true;
        _cmdPreviewCard = new Border
        {
            Style = S.AppStyle("ListSurfaceBorderStyle"),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 0, 8),
            Visibility = Visibility.Collapsed,
            Child = Ui.VStack(6, _cmdPreviewBox, Ui.HStack(8, copyCmdBtn)),
        };
        cmdToggleBtn.Click += (_, _) =>
        {
            _cmdPreviewCard.Visibility = _cmdPreviewCard.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
            if (_cmdPreviewCard.Visibility == Visibility.Visible) UpdateCommandPreview();
        };
        copyCmdBtn.Click += (_, _) =>
        {
            UpdateCommandPreview();
            Ui.CopyToClipboard(_cmdPreviewBox.Text);
            Ui.FlashButtonText(copyCmdBtn, "已复制");
        };

        _summary.VerticalAlignment = VerticalAlignment.Center;
        _summary.TextTrimming = TextTrimming.CharacterEllipsis;
        _summary.HorizontalAlignment = HorizontalAlignment.Left;

        var actionRow = Ui.Row(10,
            (Ui.Star(), _summary),
            (Ui.Auto(), cmdToggleBtn),
            (Ui.Auto(), encodeBtn));
        actionRow.Margin = new Thickness(0);

        var footerBar = new Border
        {
            Style = S.AppStyle("FooterBarBorderStyle"),
            Child = Ui.VStack(0, _cmdPreviewCard, actionRow),
        };

        var scroll = Ui.Page(
            presetCard,
            fileGroup,
            Ui.Group("视频编码", videoRows,
                "FFmpeg 默认提供全平台硬件编码（NVENC/QSV/AMF）与完整滤镜能力；HandBrake 为可选引擎，需先在设置 → 组件中心下载 HandBrakeCLI（或手动指定路径）后切换使用。\n" +
                "不兼容的编码器与容器会自动变灰并阻止误选，悬停可查看兼容提示；目标大小模式会自动根据片长反推精确视频码率。"),
            _deferredCardsHost);

        var root = new Grid { Background = S.PageBg };
        root.RowDefinitions.Add(new RowDefinition { Height = Ui.Star() });
        root.RowDefinitions.Add(new RowDefinition { Height = Ui.Auto() });
        Grid.SetRow(scroll, 0);
        Grid.SetRow(footerBar, 1);
        root.Children.Add(scroll);
        root.Children.Add(footerBar);

        Content = root;

        UpdateFpsControls();
        ApplyRangeMode();
        UpdateRateMode();
        UpdateKeepResolution();
        UpdateAudioControls();
        if (_lockRatio.IsChecked == true) _lockedRatio = EffectiveRatio();
        UpdateLockLabel();
        SetMode(s.VideoBatchMode, save: false);

        // Load presets and only mark one active if restored controls actually match it (and no custom crop/filter is set)
        _presets = Presets.LoadAll();
        bool hasActiveCustomFilter = !string.IsNullOrWhiteSpace(_cropBox.Text) || !string.IsNullOrWhiteSpace(_extraFilterBox.Text);
        _activePreset = hasActiveCustomFilter ? null : Presets.FindMatch(_presets, CapturePresetSnapshot(), s.LastPresetName);
        _lastAppliedPreset = _activePreset;
        UpdatePresetBarVisuals();

        if (st.VideoMediaInfo != null &&
            (string.IsNullOrWhiteSpace(st.VideoInput) ||
             string.Equals(st.VideoMediaInfo.Path, st.VideoInput, StringComparison.OrdinalIgnoreCase)))
        {
            ApplyMediaInfo(st.VideoMediaInfo);
        }
        else if (!string.IsNullOrWhiteSpace(st.VideoInput) && File.Exists(st.VideoInput))
        {
            _ = LoadInfoAsync(st.VideoInput);
        }

        UpdateSummary();
    }

    private void ApplyRangeMode()
    {
        bool useTime = _rangeMode.SelectedIndex == 1;
        AppState.Current.VideoUseTimeRange = useTime;
        if (_frameRangePanel != null)
            _frameRangePanel.Visibility = useTime ? Visibility.Collapsed : Visibility.Visible;
        if (_timeRangePanel != null)
            _timeRangePanel.Visibility = useTime ? Visibility.Visible : Visibility.Collapsed;
        if (_rangeHost != null)
        {
            var active = useTime ? _timeRangePanel : _frameRangePanel;
            if (active != null && !(_rangeHost.Children.Count == 1 && ReferenceEquals(_rangeHost.Children[0], active)))
            {
                _rangeHost.Children.Clear();
                _rangeHost.Children.Add(active);
            }
        }
        UpdateSummary();
    }

    private void QueueDeferredCards()
    {
        if (_deferredCardsBuilt) return;
        // Low priority runs after the layout/render pass that shows the first frame.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_deferredCardsBuilt || !IsLoaded) return;
            BuildDeferredCards();
        });
    }

    private VideoLayout ComputeVideoLayout()
    {
        double lbl = Ui.UniformLabelWidth(78, 132, S.FontSize, false,
            "压制方案", "视频", "输出", "字幕", "压制引擎", "容器", "编码器", "速度",
            "码率控制", "CRF", "目标码率", "目标大小", "帧率", "分辨率",
            "音频模式", "音频码率", "范围", "画质与滤镜", "裁剪", "-vf 滤镜");
        double fpsModeW = Ui.UniformComboWidth(112, 180, _fpsMode);
        double fpsValMinW = Math.Max(124, Ui.UniformComboWidth(104, 152, _fps));
        double primaryComboW = Ui.UniformComboWidth(264, 320,
            new[] { _engine, _encoder, _rateMode, _audioMode },
            new[] { "x264 (H.264) 10bit (" + L.T("不推荐") + ")" });
        double ctl = UiMetrics.SnapAndClamp(Math.Max(primaryComboW, fpsModeW + 6 + fpsValMinW), 264, 320);
        double secCtl = Ui.UniformComboWidth(140, 184,
            new[] { _container, _speed },
            Cmd.Containers.Select(c => $"{c} ({L.T("不推荐")})"));
        double rangeCtl = Ui.UniformComboWidth(180, 240, _rangeMode, _subMode);
        double batchColW = Math.Max(
            Ui.UniformCheckBoxWidth(136, 200, "内嵌字幕"),
            Ui.UniformButtonWidth(136, 200, "添加", "输出目录"));
        return new VideoLayout(lbl, ctl, secCtl, rangeCtl, fpsModeW, batchColW);
    }

    private FrameworkElement MakeFpsHost(double fpsModeW)
    {
        var fracGrid = new Grid { ColumnSpacing = 4 };
        fracGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        fracGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        fracGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        _fpsNumA.Width = double.NaN;
        _fpsNumB.Width = double.NaN;
        _fpsNumA.HorizontalAlignment = HorizontalAlignment.Stretch;
        _fpsNumB.HorizontalAlignment = HorizontalAlignment.Stretch;
        var slash = Ui.Label("/");
        Grid.SetColumn(_fpsNumA, 0);
        Grid.SetColumn(slash, 1);
        Grid.SetColumn(_fpsNumB, 2);
        fracGrid.Children.Add(_fpsNumA);
        fracGrid.Children.Add(slash);
        fracGrid.Children.Add(_fpsNumB);
        _fracPanel = fracGrid;

        _fpsMode.Width = double.NaN;
        _fpsMode.HorizontalAlignment = HorizontalAlignment.Stretch;
        _fps.Width = double.NaN;
        _fps.HorizontalAlignment = HorizontalAlignment.Stretch;
        _fpsNum.Width = double.NaN;
        _fpsNum.HorizontalAlignment = HorizontalAlignment.Stretch;

        var valHost = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        valHost.Children.Add(_fps);
        valHost.Children.Add(_fpsNum);
        valHost.Children.Add(_fracPanel);

        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Px(fpsModeW) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        Grid.SetColumn(_fpsMode, 0);
        Grid.SetColumn(valHost, 1);
        row.Children.Add(_fpsMode);
        row.Children.Add(valHost);
        return row;
    }

    private void BuildDeferredCards()
    {
        if (_deferredCardsBuilt || _deferredCardsHost == null) return;
        _deferredCardsBuilt = true;
        double lbl = _layout.LabelW;
        double ctl = _layout.PrimaryCtlW;
        double rangeCtl = _layout.RangeCtlW;
        const double colGap = 20;
        double subLbl = lbl; // same column as the main label so a wrapped unit's control lines up with the controls above

        // ---- Audio card ----
        var audioRows = new StackPanel { Spacing = 8 };
        audioRows.Children.Add(Ui.Row(8,
            (Ui.Px(lbl), Ui.Label("音频模式")), (Ui.Px(ctl), _audioMode),
            (Ui.Px(colGap), new Border()),
            (Ui.Px(subLbl), Ui.Label("音频码率")), (Ui.Px(88), _audioBitrate),
            (Ui.Auto(), Ui.Label("kbps")),
            (Ui.Px(16), new Border()),
            (Ui.Auto(), Ui.Label("音轨")), (Ui.Star(), _audioTrack)));
        _deferredCardsHost.Children.Add(Ui.Group("音频处理", audioRows));

        // ---- Range, Subtitles & Enhancements card ----
        var frameCountLabel = Ui.Label("编码帧数");
        frameCountLabel.Margin = new Thickness(8, 0, 0, 0);
        var endTimeLabel = Ui.Label("结束时刻");
        endTimeLabel.Margin = new Thickness(8, 0, 0, 0);
        var frameRangePanel = Ui.HStack(6, Ui.Label("起始帧"), _startFrame, frameCountLabel, _frameCount);
        var timeRangePanel = Ui.HStack(6, Ui.Label("起始时刻"), _startTime, endTimeLabel, _endTime);
        _frameRangePanel = frameRangePanel;
        _timeRangePanel = timeRangePanel;
        _rangeHost = Ui.EntranceChildren(new Grid(), 10);
        var rangeHost = _rangeHost;

        var detectCropBtn = Ui.Btn("自动检测黑边", 112);
        detectCropBtn.Click += OnDetectCrop;

        var rangeRows = new StackPanel { Spacing = 8 };
        rangeRows.Children.Add(Ui.Row(8,
            (Ui.Px(lbl), Ui.Label("范围")), (Ui.Px(rangeCtl), _rangeMode), (Ui.Star(), rangeHost)));
        rangeRows.Children.Add(Ui.Row(8,
            (Ui.Px(lbl), Ui.Label("字幕")), (Ui.Px(rangeCtl), _subMode),
            (Ui.Px(22), Ui.Info("单文件模式下外挂字幕在「文件 → 字幕」选择；批量模式下勾选「内嵌字幕」会自动使用同名外挂字幕；软字幕建议 mkv 容器。")),
            (Ui.Auto(), Ui.Label("字幕轨")), (Ui.Star(), _subTrack)));
        rangeRows.Children.Add(Ui.Row(8,
            (Ui.Px(lbl), Ui.Label("画质与滤镜")),
            (Ui.Star(), Ui.HStack(14, _hdrToSdr, _deinterlace))));
        rangeRows.Children.Add(Ui.Row(8,
            (Ui.Px(lbl), Ui.Label("裁剪")),
            (Ui.Px(rangeCtl), _cropBox),
            (Ui.Auto(), detectCropBtn),
            (Ui.Star(), new Border())));
        rangeRows.Children.Add(Ui.Row(8,
            (Ui.Px(lbl), Ui.Label("-vf 滤镜")),
            (Ui.Star(), _extraFilterBox)));
        _deferredCardsHost.Children.Add(Ui.Group("范围与字幕", rangeRows));

        ApplyRangeMode();
    }

    // =========================================================================
    // Single / Batch Mode Switching, Clear & Encoder/Container Compatibility
    // =========================================================================

    private void SetMode(bool batch, bool save = false)
    {
        bool changed = _isBatchMode != batch;
        _isBatchMode = batch;
        if (_singleModeBtn != null) _singleModeBtn.IsChecked = !batch;
        if (_batchModeBtn != null) _batchModeBtn.IsChecked = batch;
        if (changed && _fileHost != null)
        {
            // EntranceThemeTransition only plays when a child enters the live tree, so swap the
            // active panel instead of only toggling Visibility.
            _fileHost.Children.Clear();
            if ((batch ? _batchFilePanel : _singleFilePanel) is { } panel) _fileHost.Children.Add(panel);
        }
        UpdateClearTip();
        UpdateBatchUi();
        if (save)
        {
            App.Settings.VideoBatchMode = batch;
            App.Settings.Save();
        }
    }

    private void UpdateBatchUi()
    {
        if (_batchHint != null) _batchHint.Visibility = _batch.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_batchModeBtn != null)
        {
            _batchModeBtn.Content = _batch.Count > 0
                ? (L.IsEnglish ? $"Batch ({_batch.Count})" : $"批量处理 ({_batch.Count})")
                : L.T("批量处理");
        }
        if (_encodeBtn != null)
        {
            if (!_isBatchMode)
            {
                _encodeBtn.Content = L.T("开始压制");
            }
            else
            {
                _encodeBtn.Content = _batch.Count > 0
                    ? (L.IsEnglish ? $"Batch encode ({_batch.Count})" : $"批量压制 ({_batch.Count})")
                    : L.T("批量压制");
            }
        }
        UpdateSummary();
    }

    private void ClearSingleFiles()
    {
        _probeCts?.Cancel();
        _probeCts?.Dispose();
        _probeCts = null;

        _in.Text = "";
        _out.Text = "";
        _sub.Text = "";
        _mediaInfo = null;
        AppState.Current.VideoMediaInfo = null;
        _infoBadgeRow.Children.Clear();
        _info.Text = "";
        _srcRatio = 0;

        _audioTrack.Items.Clear();
        _audioTrack.Items.Add(L.T("保留全部音轨"));
        _audioTrack.SelectedIndex = 0;

        _subTrack.Items.Clear();
        _subTrack.Items.Add(L.T("默认字幕轨"));
        _subTrack.SelectedIndex = 0;

        if (_lockRatio.IsChecked == true) _lockedRatio = EffectiveRatio();
        UpdateLockLabel();
        UpdateSummary();
    }

    /// <summary>Header clear action: clears the inputs belonging to the mode that is currently shown.</summary>
    private void ClearCurrentFiles()
    {
        if (_isBatchMode)
        {
            _batch.Clear();
            UpdateBatchUi();
            return;
        }
        ClearSingleFiles();
    }

    private void UpdateClearTip()
    {
        if (_clearBtn == null) return;
        ToolTipService.SetToolTip(_clearBtn, _isBatchMode
            ? L.T("清空批量列表", "Clear the batch list")
            : L.T("清空已填入的视频、输出与字幕路径", "Clear the video, output, and subtitle paths"));
    }

    private static ComboBox MakeCompatCombo(IReadOnlyList<string> values)
    {
        var cb = Ui.CreateCombo();
        foreach (var v in values)
        {
            cb.Items.Add(new ComboBoxItem
            {
                Tag = v,
                Content = L.T(v),
                FontSize = S.FontSize,
                FontFamily = S.UiFont,
            });
        }
        if (cb.Items.Count > 0) cb.SelectedIndex = 0;
        return cb;
    }

    private static void SelectCompatItem(ComboBox box, string? value)
    {
        var idx = 0;
        for (int i = 0; i < box.Items.Count; i++)
        {
            if (box.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag as string, value, StringComparison.OrdinalIgnoreCase))
            {
                idx = i;
                break;
            }
        }
        box.SelectedIndex = Math.Min(idx, Math.Max(0, box.Items.Count - 1));
    }

    private void OnEncoderSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || _syncCompat) return;
        if (_encoder.SelectedItem is ComboBoxItem item &&
            item.Tag is string encLabel &&
            Encoders.GetCompatibility(encLabel, SelectedContainer, CurrentEngine) == EncoderCompatibility.Unsupported)
        {
            _syncCompat = true;
            try { _encoder.SelectedItem = _lastValidEncoder; }
            finally { _syncCompat = false; }
            return;
        }
        _lastValidEncoder = _encoder.SelectedItem as ComboBoxItem;
        RefreshCompatibility();
        OnEncodingParamChanged();
    }

    private void OnContainerSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || _syncCompat) return;
        if (_container.SelectedItem is ComboBoxItem item &&
            item.Tag is string container &&
            Encoders.GetCompatibility(SelectedEncoderLabel, container, CurrentEngine) == EncoderCompatibility.Unsupported)
        {
            _syncCompat = true;
            try { _container.SelectedItem = _lastValidContainer; }
            finally { _syncCompat = false; }
            return;
        }
        _lastValidContainer = _container.SelectedItem as ComboBoxItem;
        RefreshCompatibility();
        UpdateOutputExtension();
        OnEncodingParamChanged();
    }

    private void EnsureValidCompatibilityAndRefresh()
    {
        var prevSync = _syncCompat;
        _syncCompat = true;
        try
        {
            if (Encoders.GetCompatibility(SelectedEncoderLabel, SelectedContainer, CurrentEngine) == EncoderCompatibility.Unsupported)
            {
                SelectCompatItem(_container, Encoders.PreferredContainerFor(SelectedEncoderLabel, CurrentEngine));
            }
        }
        finally { _syncCompat = prevSync; }
        RefreshCompatibility();
    }

    private void RefreshCompatibility()
    {
        var prevSync = _syncCompat;
        _syncCompat = true;
        try
        {
            var engine = CurrentEngine;
            var curEnc = SelectedEncoderLabel;
            var curContainer = SelectedContainer;

            foreach (var obj in _encoder.Items)
            {
                if (obj is not ComboBoxItem item || item.Tag is not string encLabel) continue;
                var level = Encoders.GetCompatibility(encLabel, curContainer, engine);
                var tip = Encoders.CompatibilityTip(encLabel, curContainer, forContainerOption: false, engine);
                ApplyCompatItemState(_encoder, item, encLabel, level, tip);
            }

            foreach (var obj in _container.Items)
            {
                if (obj is not ComboBoxItem item || item.Tag is not string container) continue;
                var level = Encoders.GetCompatibility(curEnc, container, engine);
                var tip = Encoders.CompatibilityTip(curEnc, container, forContainerOption: true, engine);
                ApplyCompatItemState(_container, item, container, level, tip);
            }

            if (Encoders.GetCompatibility(curEnc, curContainer, engine) == EncoderCompatibility.Warning)
            {
                var activeTip = Encoders.CompatibilityTip(curEnc, curContainer, forContainerOption: false, engine);
                ToolTipService.SetToolTip(_encoder, activeTip);
                ToolTipService.SetToolTip(_container, activeTip);
            }
            else
            {
                ToolTipService.SetToolTip(_encoder, null);
                ToolTipService.SetToolTip(_container, null);
            }

            _lastValidEncoder = _encoder.SelectedItem as ComboBoxItem;
            _lastValidContainer = _container.SelectedItem as ComboBoxItem;
        }
        finally { _syncCompat = prevSync; }
    }

    private static void ApplyCompatItemState(ComboBox owner, ComboBoxItem item, string rawLabel, EncoderCompatibility level, string? tooltip)
    {
        // Keep IsEnabled = true so WinUI 3 continues raising hover ToolTips; selection is blocked in SelectionChanged.
        item.IsEnabled = true;
        item.Opacity = level == EncoderCompatibility.Unsupported ? 0.45 : 1.0;

        var displayText = level == EncoderCompatibility.Warning ? $"{L.T(rawLabel)} ({L.T("不推荐")})" : L.T(rawLabel);
        if (!Equals(item.Content, displayText))
        {
            item.Content = displayText;
            if (ReferenceEquals(owner.SelectedItem, item))
            {
                var idx = owner.SelectedIndex;
                owner.SelectedIndex = -1;
                owner.SelectedIndex = idx;
            }
        }

        ToolTipService.SetToolTip(item, tooltip);
    }

    // =========================================================================
    // Categorized Fluent Preset Picker & Auto-Custom Tracking
    // =========================================================================

    private void UpdateFpsControls()
    {
        var keep = _keepFps.IsChecked == true;
        var mode = _fpsMode.SelectedItem as string ?? "常用帧率";
        _fps.Visibility = mode == "常用帧率" ? Visibility.Visible : Visibility.Collapsed;
        _fpsNum.Visibility = mode == "整数帧率" ? Visibility.Visible : Visibility.Collapsed;
        if (_fracPanel != null)
            _fracPanel.Visibility = mode == "分数帧率" ? Visibility.Visible : Visibility.Collapsed;
        _fpsMode.IsEnabled = !keep;
        _fpsMode.Opacity = keep ? 0.45 : 1;
        foreach (var c in new Control[] { _fps, _fpsNum, _fpsNumA, _fpsNumB })
        {
            c.IsEnabled = !keep;
            c.Opacity = keep ? 0.45 : 1;
        }
    }

    private PresetSnapshot CapturePresetSnapshot()
    {
        var enc = Encoders.Resolve(SelectedEncoderLabel);
        return new PresetSnapshot(
            Engine: CurrentEngine,
            EncoderId: enc.Id,
            Speed: _speed.SelectedItem as string ?? "medium",
            RateMode: ModeName,
            Quality: Ui.Val(_quality),
            Bitrate: Ui.IVal(_bitrate),
            TargetSizeMb: Ui.Val(_targetMb),
            Container: SelectedContainer,
            KeepFps: _keepFps.IsChecked == true,
            FpsText: CurrentFpsText(),
            KeepResolution: _keep.IsChecked == true,
            Width: Ui.IVal(_width),
            Height: Ui.IVal(_height),
            AudioMode: _audioMode.SelectedItem as string ?? Cmd.VideoAudioModes[0],
            AudioBitrate: SelectedAudioBitrate,
            HdrToSdr: _hdrToSdr.IsChecked == true,
            Deinterlace: _deinterlace.IsChecked == true,
            ExtraVideoParams: AppState.Current.VideoExtraCodecParams);
    }

    private void OnEncodingParamChanged()
    {
        if (_suppressEvents) return;
        var snap = CapturePresetSnapshot();
        var hasCustomFilter = !string.IsNullOrWhiteSpace(_cropBox.Text) || !string.IsNullOrWhiteSpace(_extraFilterBox.Text);

        if (_activePreset != null)
        {
            if (hasCustomFilter || !_activePreset.Matches(snap))
            {
                _activePreset = null;
                App.Settings.LastPresetName = "";
                // Clear classic x264 extra params if user switched away from x264
                if (!snap.EncoderId.StartsWith("x264", StringComparison.OrdinalIgnoreCase))
                    AppState.Current.VideoExtraCodecParams = "";
                UpdatePresetBarVisuals();
            }
        }
        else if (!hasCustomFilter && _lastAppliedPreset != null &&
                 _lastAppliedPreset.Matches(snap with { ExtraVideoParams = _lastAppliedPreset.ExtraVideoParams ?? "" }))
        {
            // User reverted their edit back to the previously applied preset
            _activePreset = _lastAppliedPreset;
            AppState.Current.VideoExtraCodecParams = _activePreset.ExtraVideoParams ?? "";
            App.Settings.LastPresetName = _activePreset.Name;
            UpdatePresetBarVisuals();
        }
        else
        {
            // Stay in Custom mode, keep live spec pills fresh
            UpdatePresetBarVisuals();
        }

        UpdateSummary();
        SchedulePersist();
    }

    private void SchedulePersist()
    {
        _isDirty = true;
        var timer = _persistTimer;
        if (timer == null) return;
        timer.Stop();
        timer.Start();
    }

    private void ScheduleCommandPreview()
    {
        var timer = _cmdPreviewTimer;
        if (timer == null) return;
        timer.Stop();
        timer.Start();
    }

    private void MarkCustomMode(bool clearLastApplied = false)
    {
        if (clearLastApplied)
        {
            _lastAppliedPreset = null;
            AppState.Current.VideoExtraCodecParams = "";
        }
        if (_activePreset != null)
        {
            _activePreset = null;
            App.Settings.LastPresetName = "";
            _isDirty = true;
        }
        UpdatePresetBarVisuals();
    }

    private void UpdatePresetBarVisuals()
    {
        if (_activePreset is { } p)
        {
            _presetGlyph.Glyph = string.IsNullOrWhiteSpace(p.IconGlyph) ? "\uE734" : p.IconGlyph;
            _presetTitleText.Text = p.DisplayName;
            _delPresetBtn.Visibility = p.BuiltIn ? Visibility.Collapsed : Visibility.Visible;
            var desc = p.DisplayDescription;
            _presetDescText.Text = desc;
            _presetDescText.Visibility = string.IsNullOrWhiteSpace(desc) ? Visibility.Collapsed : Visibility.Visible;
        }
        else
        {
            _presetGlyph.Glyph = "\uE70F"; // Edit
            _presetTitleText.Text = L.T("自定义");
            _delPresetBtn.Visibility = Visibility.Collapsed;
            _presetDescText.Text = "";
            _presetDescText.Visibility = Visibility.Collapsed;
        }
    }

    private static EncodingPreset SnapshotToPreviewPreset(PresetSnapshot s) => new()
    {
        Engine = s.Engine,
        EncoderId = s.EncoderId,
        Speed = s.Speed,
        RateMode = s.RateMode,
        Quality = s.Quality,
        Bitrate = s.Bitrate,
        TargetSizeMb = s.TargetSizeMb,
        Container = s.Container,
        KeepFps = s.KeepFps,
        FpsText = s.FpsText,
        KeepResolution = s.KeepResolution,
        Width = s.Width,
        Height = s.Height,
        AudioMode = s.AudioMode,
        AudioBitrate = s.AudioBitrate,
        HdrToSdr = s.HdrToSdr,
        Deinterlace = s.Deinterlace,
    };

    private void PopulatePresetFlyout()
    {
        _presets = Presets.LoadAll();
        _presetFlyoutList.Children.Clear();
        _presetFlyoutScroll.RequestedTheme = ActualTheme;

        // ---- Top item: Custom mode ----
        bool isCustom = _activePreset == null;
        _presetFlyoutList.Children.Add(BuildFlyoutPresetItem(
            glyph: "\uE70F",
            title: L.T("自定义"),
            description: L.T("自由调整下方编码参数"),
            specText: "",
            isSelected: isCustom,
            onClick: () =>
            {
                MarkCustomMode(clearLastApplied: true);
                _presetFlyout.Hide();
            }));

        _presetFlyoutList.Children.Add(new Border { Style = S.AppStyle("DividerBorderStyle") });

        // ---- Categorized built-in & user presets ----
        foreach (var cat in Presets.CategoryOrder)
        {
            var group = _presets.Where(p => string.Equals(p.Category, cat, StringComparison.OrdinalIgnoreCase)).ToList();
            if (group.Count == 0) continue;

            var catHeader = new TextBlock
            {
                Text = L.T(cat),
                FontFamily = S.UiFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Style = S.AppStyle("HintTextStyle"),
                Margin = new Thickness(12, 8, 8, 3),
            };
            _presetFlyoutList.Children.Add(catHeader);

            foreach (var preset in group)
            {
                var p = preset;
                bool selected = _activePreset != null && string.Equals(_activePreset.Name, p.Name, StringComparison.OrdinalIgnoreCase);
                var rowBtn = BuildFlyoutPresetItem(
                    glyph: string.IsNullOrWhiteSpace(p.IconGlyph) ? "\uE734" : p.IconGlyph,
                    title: p.DisplayName,
                    description: p.DisplayDescription,
                    specText: p.FlyoutSpecText(),
                    isSelected: selected,
                    onClick: () =>
                    {
                        ApplyPreset(p);
                        _presetFlyout.Hide();
                    });

                if (!p.BuiltIn)
                {
                    var delBtn = Ui.IconBtn("\uE74D", "删除预设", 28, 12);
                    delBtn.Click += async (_, _) =>
                    {
                        _presetFlyout.Hide();
                        if (!await Ui.ShowConfirmAsync("删除预设", L.F("确定删除自定义预设「{0}」吗？", "Delete custom preset “{0}”?", p.Name), "删除", "取消"))
                            return;
                        if (Presets.DeleteCustom(p.Name))
                        {
                            _presets = Presets.LoadAll();
                            if (selected) MarkCustomMode(clearLastApplied: true);
                        }
                    };
                    var wrap = new Grid { ColumnSpacing = 4 };
                    wrap.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
                    wrap.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    Grid.SetColumn(rowBtn, 0);
                    Grid.SetColumn(delBtn, 1);
                    wrap.Children.Add(rowBtn);
                    wrap.Children.Add(delBtn);
                    _presetFlyoutList.Children.Add(wrap);
                }
                else
                {
                    _presetFlyoutList.Children.Add(rowBtn);
                }
            }
        }
    }

    private static Button BuildFlyoutPresetItem(
        string glyph,
        string title,
        string description,
        string specText,
        bool isSelected,
        Action onClick)
    {
        var pill = new Border
        {
            Style = S.AppStyle("PresetAccentPillStyle"),
            Opacity = isSelected ? 1 : 0,
            Margin = new Thickness(0, 0, 2, 0),
        };
        var icon = Ui.Icon(glyph, 13, isSelected ? 0.95 : 0.72);
        icon.Margin = new Thickness(2, 0, 4, 0);

        var titleTb = new TextBlock
        {
            Text = title,
            FontFamily = S.UiFont,
            FontSize = 13,
            FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var descTb = new TextBlock
        {
            Text = description,
            FontFamily = S.UiFont,
            FontSize = 11.5,
            Style = S.AppStyle("HintTextStyle"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };

        var topLine = new Grid { ColumnSpacing = 12 };
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(titleTb, 0);
        topLine.Children.Add(titleTb);
        if (!string.IsNullOrWhiteSpace(specText))
        {
            var specTb = Ui.SpecText(specText);
            specTb.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(specTb, 1);
            topLine.Children.Add(specTb);
        }

        var textCol = new StackPanel { Spacing = 2 };
        textCol.Children.Add(topLine);
        if (!string.IsNullOrWhiteSpace(description))
            textCol.Children.Add(descTb);

        var grid = new Grid { ColumnSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        Grid.SetColumn(pill, 0);
        Grid.SetColumn(icon, 1);
        Grid.SetColumn(textCol, 2);
        grid.Children.Add(pill);
        grid.Children.Add(icon);
        grid.Children.Add(textCol);

        var btn = new Button
        {
            Style = S.AppStyle(isSelected ? "SelectedPresetItemButtonStyle" : "PresetItemButtonStyle"),
            Content = grid,
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void ApplyPreset(EncodingPreset p)
    {
        _suppressEvents = true;
        _syncCompat = true;
        try
        {
            _engine.SelectedIndex = p.Engine == "handbrake" ? 1 : 0;
            var enc = p.ResolveEncoder();
            RefreshEncoderList(keepCurrent: false, preferredLabel: enc.Label);
            SelectItem(_speed, Cmd.Speeds, p.Speed);
            SelectCompatItem(_container, p.Container);
            _rateMode.SelectedIndex = p.RateMode switch
            {
                "bitrate" => 1,
                "twopass" => 2,
                "targetsize" => 3,
                _ => 0,
            };
            _quality.Value = p.Quality;
            _bitrate.Value = p.Bitrate;
            _targetMb.Value = p.TargetSizeMb;

            // FPS
            _keepFps.IsChecked = p.KeepFps;
            if (!p.KeepFps && !string.IsNullOrWhiteSpace(p.FpsText))
            {
                if (p.FpsText.Contains('/'))
                {
                    SelectItem(_fpsMode, new[] { "常用帧率", "整数帧率", "分数帧率" }, "分数帧率");
                    var parts = p.FpsText.Split('/');
                    if (parts.Length == 2 && int.TryParse(parts[0], out var a) && int.TryParse(parts[1], out var b))
                    {
                        _fpsNumA.Value = a;
                        _fpsNumB.Value = b;
                    }
                }
                else if (Cmd.CommonFps.Any(f => string.Equals(f, p.FpsText, StringComparison.OrdinalIgnoreCase)))
                {
                    SelectItem(_fpsMode, new[] { "常用帧率", "整数帧率", "分数帧率" }, "常用帧率");
                    SelectItem(_fps, Cmd.CommonFps, p.FpsText);
                }
                else if (double.TryParse(p.FpsText, NumberStyles.Float, CultureInfo.InvariantCulture, out var numFps))
                {
                    SelectItem(_fpsMode, new[] { "常用帧率", "整数帧率", "分数帧率" }, "整数帧率");
                    _fpsNum.Value = numFps;
                }
            }

            // Resolution
            _syncResolution = true;
            try
            {
                _keep.IsChecked = p.KeepResolution;
                if (!p.KeepResolution && p.Width > 0 && p.Height > 0)
                {
                    _width.Value = p.Width;
                    _height.Value = p.Height;
                }
            }
            finally { _syncResolution = false; }

            SelectItem(_audioMode, Cmd.VideoAudioModes, p.AudioMode);
            SelectItem(_audioBitrate, new[] { "64", "96", "128", "160", "192", "256", "320" }, p.AudioBitrate.ToString(CultureInfo.InvariantCulture));
            _hdrToSdr.IsChecked = p.HdrToSdr;
            _deinterlace.IsChecked = p.Deinterlace;
            _cropBox.Text = "";
            _extraFilterBox.Text = "";
            AppState.Current.VideoCrop = "";
            AppState.Current.VideoExtraFilter = "";
            AppState.Current.VideoExtraCodecParams = p.ExtraVideoParams;
            App.Settings.LastPresetName = p.Name;

            _activePreset = p;
            _lastAppliedPreset = p;
        }
        finally
        {
            _syncCompat = false;
            _suppressEvents = false;
        }

        EnsureValidCompatibilityAndRefresh();
        UpdateFpsControls();
        UpdateRateMode();
        UpdateKeepResolution();
        UpdateAudioControls();
        UpdateOutputExtension();
        UpdatePresetBarVisuals();
        UpdateSummary();
        SchedulePersist();
    }

    private async void OnSavePreset(object sender, RoutedEventArgs e)
    {
        if (App.Window?.Content is not FrameworkElement root || root.XamlRoot is null) return;

        var snap = CapturePresetSnapshot();
        var previewSpec = SnapshotToPreviewPreset(snap).SpecSummary();

        var nameBox = Ui.Text(_activePreset is { BuiltIn: false } cur ? cur.Name : "");
        nameBox.PlaceholderText = L.T("例如：4K 收藏预设");
        var descBox = Ui.Text(_activePreset is { BuiltIn: false } cur2 ? cur2.Description : "");
        descBox.PlaceholderText = L.T("可选：用途备注");

        var content = new StackPanel
        {
            Spacing = 8,
            MinWidth = 360,
            Children =
            {
                Ui.Label("方案名称", 0, true),
                nameBox,
                Ui.Label("备注说明", 0, true),
                descBox,
                Ui.Hint(previewSpec),
            },
        };

        var dlg = new ContentDialog
        {
            Title = L.T("保存当前方案"),
            Content = content,
            PrimaryButtonText = L.T("保存"),
            CloseButtonText = L.T("取消"),
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = root.RequestedTheme,
            XamlRoot = root.XamlRoot,
        };

        var res = await Ui.ShowCustomDialogAsync(dlg);
        var name = nameBox.Text.Trim();
        if (res != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(name)) return;

        var saved = new EncodingPreset
        {
            Name = name,
            Category = "自定义预设",
            Description = descBox.Text.Trim(),
            IconGlyph = "\uE728",
            BuiltIn = false,
            Engine = snap.Engine,
            EncoderId = snap.EncoderId,
            Speed = snap.Speed,
            RateMode = snap.RateMode,
            Quality = snap.Quality,
            Bitrate = snap.Bitrate,
            TargetSizeMb = snap.TargetSizeMb,
            Container = snap.Container,
            KeepFps = snap.KeepFps,
            FpsText = snap.KeepFps ? "30" : snap.FpsText,
            KeepResolution = snap.KeepResolution,
            Width = snap.Width,
            Height = snap.Height,
            AudioMode = snap.AudioMode,
            AudioBitrate = snap.AudioBitrate,
            HdrToSdr = snap.HdrToSdr,
            Deinterlace = snap.Deinterlace,
            ExtraVideoParams = AppState.Current.VideoExtraCodecParams,
        };

        Presets.SaveCustom(saved);
        _presets = Presets.LoadAll();
        _activePreset = _presets.FirstOrDefault(p => !p.BuiltIn && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) ?? saved;
        _lastAppliedPreset = _activePreset;
        App.Settings.LastPresetName = _activePreset.Name;
        UpdatePresetBarVisuals();
        SchedulePersist();
    }

    private async void OnDeletePreset(object sender, RoutedEventArgs e)
    {
        if (_activePreset is not { BuiltIn: false } p) return;
        if (!await Ui.ShowConfirmAsync("删除预设", L.F("确定删除自定义预设「{0}」吗？", "Delete custom preset “{0}”?", p.Name), "删除", "取消"))
            return;
        if (Presets.DeleteCustom(p.Name))
        {
            _presets = Presets.LoadAll();
            MarkCustomMode(clearLastApplied: true);
        }
    }

    private void RefreshEncoderList(bool keepCurrent, string? preferredLabel = null)
    {
        var current = keepCurrent ? (_encoder.SelectedItem as ComboBoxItem)?.Tag as string : preferredLabel;
        var labels = _engine.SelectedIndex == 1
            ? HbCatalog.Encoders.Where(e => !e.Hardware).Select(e => e.Label).ToArray()
            : Encoders.Labels.ToArray();

        // Capability refreshes and engine switches can arrive back to back with the same label
        // set; clearing and recreating every ComboBoxItem would throw away the popup content for
        // nothing. Skip the rebuild when nothing visible changed.
        if (keepCurrent && EncoderItemsMatch(labels))
            return;

        var prevSuppress = _suppressEvents;
        var prevSync = _syncCompat;
        _suppressEvents = true;
        _syncCompat = true;
        try
        {
            _encoder.Items.Clear();
            foreach (var l in labels)
            {
                _encoder.Items.Add(new ComboBoxItem
                {
                    Tag = l,
                    Content = L.T(l),
                    FontSize = S.FontSize,
                    FontFamily = S.UiFont,
                });
            }
            if (labels.Length > 0)
            {
                var resolved = Encoders.Resolve(current);
                int idx = Array.FindIndex(labels, l => string.Equals(l, current, StringComparison.OrdinalIgnoreCase) ||
                                                       string.Equals(l, resolved.Label, StringComparison.OrdinalIgnoreCase));
                _encoder.SelectedIndex = idx >= 0 ? idx : 0;
            }
        }
        finally
        {
            _syncCompat = prevSync;
            _suppressEvents = prevSuppress;
        }
    }

    private bool EncoderItemsMatch(string[] labels)
    {
        if (_encoder.Items.Count != labels.Length) return false;
        for (int i = 0; i < labels.Length; i++)
        {
            if (_encoder.Items[i] is not ComboBoxItem item ||
                !string.Equals(item.Tag as string, labels[i], StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private string ModeName => _rateMode.SelectedIndex switch
    {
        1 => "bitrate",
        2 => "twopass",
        3 => "targetsize",
        _ => "quality",
    };

    private int SelectedAudioBitrate =>
        int.TryParse(_audioBitrate.SelectedItem as string, out var v) ? v : 160;

    private string CurrentFpsText()
    {
        if (_keepFps.IsChecked == true) return "保持原帧率";
        return (_fpsMode.SelectedItem as string) switch
        {
            "整数帧率" => _fpsNum.Value.ToString("0.###", CultureInfo.InvariantCulture),
            "分数帧率" => $"{Math.Max(1, Ui.IVal(_fpsNumA))}/{Math.Max(1, Ui.IVal(_fpsNumB))}",
            _ => _fps.SelectedItem as string ?? "30",
        };
    }

    private void UpdateRateMode()
    {
        var mode = ModeName;
        _quality.Visibility = mode == "quality" ? Visibility.Visible : Visibility.Collapsed;
        _bitrate.Visibility = mode is "bitrate" or "twopass" ? Visibility.Visible : Visibility.Collapsed;
        _targetMb.Visibility = mode == "targetsize" ? Visibility.Visible : Visibility.Collapsed;
        _targetUnit.Visibility = mode == "targetsize" ? Visibility.Visible : Visibility.Collapsed;
        _rateLabel.Text = mode switch
        {
            "bitrate" or "twopass" => L.T("目标码率"),
            "targetsize" => L.T("目标大小"),
            _ => L.T("CRF"),
        };
        UpdateSummary();
    }

    private void UpdateAudioControls()
    {
        var mode = Cmd.VideoJob.NormalizeAudioMode(_audioMode.SelectedItem as string);
        bool usesBitrate = mode is "aac" or "opus";
        _audioBitrate.IsEnabled = usesBitrate;
        _audioBitrate.Opacity = usesBitrate ? 1 : 0.45;
        _audioTrack.IsEnabled = mode != "none";
        _audioTrack.Opacity = mode != "none" ? 1 : 0.45;
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        if (_suppressEvents) return;
        var enc = SelectedEncoderLabel;
        var container = SelectedContainer;
        var audio = _audioMode.SelectedItem as string ?? Cmd.VideoAudioModes[0];
        var engineTag = _engine.SelectedIndex == 1 ? "HandBrake" : "FFmpeg";

        string rateDesc;
        if (ModeName == "targetsize")
        {
            double dur = EstimateEffectiveDuration(_mediaInfo);
            var audioMode = Cmd.VideoJob.NormalizeAudioMode(audio);
            int audioKbps = EstimateAudioBudgetKbps(audioMode, _mediaInfo, _audioTrack.SelectedIndex == 0 ? -1 : _audioTrack.SelectedIndex - 1);
            if (dur > 0.1)
            {
                var calc = Cmd.ComputeBitrateForTargetSize(Ui.Val(_targetMb), dur, audioKbps, audioMode == "none");
                _targetHint.Text = $"≈ {calc} kbps";
                rateDesc = $"{Ui.Val(_targetMb):0.#} MB (≈{calc}k)";
            }
            else
            {
                _targetHint.Text = L.T("选文件后自动估算码率");
                rateDesc = $"{Ui.Val(_targetMb):0.#} MB";
            }
        }
        else
        {
            _targetHint.Text = "";
            rateDesc = ModeName == "quality"
                ? $"CRF {Ui.Val(_quality):0.#}"
                : $"{Ui.IVal(_bitrate)} kbps" + (ModeName == "twopass" ? " (2Pass)" : "");
        }

        var prefix = _isBatchMode
            ? (_batch.Count > 0
                ? (L.IsEnglish ? $"Batch: {_batch.Count} files · " : $"批量 {_batch.Count} 个文件 · ")
                : (L.IsEnglish ? "Batch mode · " : "批量模式 · "))
            : "";

        _summary.Text = $"{prefix}[{engineTag}] {enc} · {rateDesc} · {container} · {L.T(audio)}";
        if (_cmdPreviewCard?.Visibility == Visibility.Visible) ScheduleCommandPreview();
    }

    private double EstimateEffectiveDuration(MediaInfo? mi)
    {
        if (_rangeMode.SelectedIndex == 1)
        {
            var s = Runner.ParseHms(_startTime.Text);
            var e = Runner.ParseHms(_endTime.Text);
            if (s >= 0 && e > s) return e - s;
        }
        else
        {
            var fc = Ui.IVal(_frameCount);
            var fps = mi?.Video?.Fps ?? 0;
            if (fc > 0 && fps > 0) return fc / fps;
        }
        return mi?.Duration ?? 0;
    }

    private int EstimateAudioBudgetKbps(string audioMode, MediaInfo? mi, int audioTrackIndex)
    {
        if (audioMode == "none") return 0;
        if (audioMode == "flac") return 900;
        if (audioMode == "copy")
        {
            var srcKbps = ExtractSourceAudioBitrateKbps(mi, audioTrackIndex);
            if (srcKbps > 0) return srcKbps;
        }
        return SelectedAudioBitrate;
    }

    private static int ExtractSourceAudioBitrateKbps(MediaInfo? mi, int audioTrackIndex)
    {
        if (mi == null || mi.Audios.Count == 0) return 0;
        if (audioTrackIndex < 0)
        {
            long sumBps = mi.Audios.Where(a => a.BitRate > 0).Sum(a => a.BitRate);
            return sumBps > 0 ? (int)Math.Round(sumBps / 1000.0) : 0;
        }
        if (audioTrackIndex < mi.Audios.Count && mi.Audios[audioTrackIndex].BitRate > 0)
            return (int)Math.Round(mi.Audios[audioTrackIndex].BitRate / 1000.0);
        return 0;
    }

    private void UpdateCommandPreview()
    {
        try
        {
            string inp, outp;
            string? sub;
            bool? batchSubOverride = null;
            if (_isBatchMode)
            {
                inp = _batch.FirstOrDefault() ?? "input.mp4";
                outp = Cmd.OutputIn(inp, "_out", "." + SelectedContainer, _batchOut.Text.Trim());
                bool embedSub = _batchSub.IsChecked == true;
                sub = embedSub && File.Exists(inp) ? FindSidecarSubtitle(inp) : null;
                batchSubOverride = embedSub;
            }
            else
            {
                var rawIn = Cmd.NormalizePath(_in.Text);
                inp = string.IsNullOrWhiteSpace(rawIn) ? "input.mp4" : rawIn;
                var rawOut = Cmd.NormalizePath(_out.Text);
                outp = !string.IsNullOrWhiteSpace(rawOut)
                    ? rawOut
                    : !string.IsNullOrWhiteSpace(rawIn)
                        ? Cmd.OutputIn(rawIn, "_out", "." + SelectedContainer, "")
                        : "output." + SelectedContainer;
                sub = _sub.Text;
            }
            var job = BuildVideoJob(inp, outp, sub, _isBatchMode ? null : _mediaInfo, batchSubOverride, isBatch: _isBatchMode);
            if (_engine.SelectedIndex == 1)
            {
                var hbSpec = BuildHandBrakeSpec(job);
                if (!HbCore.RequiresFfmpegFallback(hbSpec))
                {
                    var hbArgs = HbCore.BuildCliArgs(hbSpec);
                    _cmdPreviewBox.Text = Runner.FormatCommandLine(Tools.HasHandBrakeCli ? Tools.HandBrakeCli : "HandBrakeCLI", hbArgs);
                    return;
                }
            }
            // Supply a deterministic placeholder passlog path so 2-pass command preview never touches disk.
            job.PassLogFile = Path.Combine(AppPaths.SessionTempDir, "passlog.log");
            var stages = Cmd.VideoStages(job);
            _cmdPreviewBox.Text = string.Join(Environment.NewLine + Environment.NewLine,
                stages.Select(a => Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", a)));
        }
        catch (Exception ex) { _cmdPreviewBox.Text = ex.Message; }
    }

    private void UpdateOutputExtension()
    {
        var raw = Cmd.NormalizePath(_out.Text);
        if (string.IsNullOrEmpty(raw) || raw.EndsWith('\\') || raw.EndsWith('/') || Directory.Exists(raw)) return;
        var ext = "." + SelectedContainer;
        _out.Text = Cmd.ChangeExt(raw, ext);
    }

    private FrameworkElement MakeResolutionHost()
    {
        var g = new Grid { ColumnSpacing = 6 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        _width.Width = double.NaN;
        _height.Width = double.NaN;
        _width.HorizontalAlignment = HorizontalAlignment.Stretch;
        _height.HorizontalAlignment = HorizontalAlignment.Stretch;
        var times = Ui.Label("×");
        Grid.SetColumn(_width, 0);
        Grid.SetColumn(times, 1);
        Grid.SetColumn(_height, 2);
        g.Children.Add(_width);
        g.Children.Add(times);
        g.Children.Add(_height);
        return g;
    }

    private void SyncResolution(bool fromWidth)
    {
        if (_syncResolution || _lockRatio.IsChecked != true) return;
        if (_lockedRatio <= 0.01) _lockedRatio = EffectiveRatio();
        var ratio = _lockedRatio > 0.01 ? _lockedRatio : 16.0 / 9;
        _syncResolution = true;
        try
        {
            static double Even(double v) => Math.Max(2, Math.Round(v / 2) * 2);
            if (fromWidth) _height.Value = Even(Ui.Val(_width) / ratio);
            else _width.Value = Even(Ui.Val(_height) * ratio);
        }
        finally { _syncResolution = false; }
    }

    private double EffectiveRatio()
    {
        if (_srcRatio > 0.01) return _srcRatio;
        var w = Ui.Val(_width);
        var h = Ui.Val(_height);
        return w > 0 && h > 0 ? w / h : 16.0 / 9;
    }

    private void UpdateLockLabel()
    {
        var ratio = _lockRatio.IsChecked == true && _lockedRatio > 0.01 ? _lockedRatio : EffectiveRatio();
        _lockRatio.Content = L.IsEnglish ? $"Lock ratio ({RatioText(ratio)})" : $"保持比例（{RatioText(ratio)}）";
    }

    private static string RatioText(double ratio)
    {
        if (ratio <= 0.01) return "—";
        for (int h = 1; h <= 60; h++)
        {
            var w = ratio * h;
            var wi = (int)Math.Round(w);
            if (wi >= 1 && wi <= 200 && Math.Abs(w - wi) < 0.02) return $"{wi}:{h}";
        }
        return $"{ratio:0.00}:1";
    }

    private void UpdateKeepResolution()
    {
        var keep = _keep.IsChecked == true;
        _width.IsEnabled = !keep;
        _height.IsEnabled = !keep;
        _lockRatio.IsEnabled = !keep;
        _width.Opacity = keep ? 0.45 : 1;
        _height.Opacity = keep ? 0.45 : 1;
        _lockRatio.Opacity = keep ? 0.45 : 1;
    }

    private async void OnPickVideo(object sender, RoutedEventArgs e)
    {
        var p = await Pick.FileAsync(Pick.MediaFilters);
        if (p != null) SetInput(p);
    }

    private async void OnPickOut(object sender, RoutedEventArgs e)
    {
        var rawIn = Cmd.NormalizePath(_in.Text);
        if (string.IsNullOrWhiteSpace(rawIn)) { Ui.ShowError("请先选择视频"); return; }
        var ext = "." + SelectedContainer;
        var p = await Pick.SaveAsync(Path.GetFileNameWithoutExtension(rawIn) + "_out", ext);
        if (p != null) _out.Text = p;
    }

    private async void OnPickSub(object sender, RoutedEventArgs e)
    {
        var p = await Pick.FileAsync(Pick.SubFilters);
        if (p != null) _sub.Text = p;
    }

    private void SetInput(string path)
    {
        bool changedFile = !string.Equals(Cmd.NormalizePath(_in.Text), Cmd.NormalizePath(path), StringComparison.OrdinalIgnoreCase);
        if (changedFile)
        {
            AppState.Current.VideoAudioTrackIndex = null;
            AppState.Current.VideoSubtitleTrackIndex = null;
        }
        _in.Text = path;
        var dir = Path.GetDirectoryName(path) ?? "";
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = "." + SelectedContainer;
        _out.Text = Cmd.UniquePath(Path.Combine(dir, name + "_out" + ext), TaskQueue.Current.GetReservedOutputPaths());

        // Auto-match sidecar subtitle if empty
        if (string.IsNullOrWhiteSpace(_sub.Text))
        {
            var found = FindSidecarSubtitle(path);
            if (found != null) _sub.Text = found;
        }
        _ = LoadInfoAsync(path);
    }

    private static string? FindSidecarSubtitle(string videoPath)
    {
        var dir = Path.GetDirectoryName(videoPath) ?? "";
        var baseName = Path.GetFileNameWithoutExtension(videoPath);
        foreach (var ext in new[] { ".ass", ".srt", ".ssa" })
        {
            var c = Path.Combine(dir, baseName + ext);
            if (File.Exists(c)) return c;
        }
        return null;
    }

    private async Task LoadInfoAsync(string path)
    {
        _probeCts?.Cancel();
        _probeCts?.Dispose();
        _probeCts = new CancellationTokenSource();
        var ct = _probeCts.Token;

        _infoBadgeRow.Children.Clear();
        _info.Text = L.T("正在读取媒体信息…");
        try
        {
            var mi = await Ff.ProbeAsync(path, ct);
            if (ct.IsCancellationRequested) return;
            _mediaInfo = mi;
            AppState.Current.VideoMediaInfo = mi;
            if (mi == null)
            {
                _info.Text = L.T("无法读取媒体信息（请确认 ffprobe 可用）");
                return;
            }
            ApplyMediaInfo(mi);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _info.Text = ex.Message; }
    }

    private void ApplyMediaInfo(MediaInfo mi)
    {
        _mediaInfo = mi;
        _infoBadgeRow.Children.Clear();
        if (mi.Video is { } v)
        {
            _infoBadgeRow.Children.Add(Ui.Badge(v.Codec.ToUpperInvariant()));
            if (v.EffectiveBitDepth > 8) _infoBadgeRow.Children.Add(Ui.Badge($"{v.EffectiveBitDepth}bit"));
            if (v.IsHdr) _infoBadgeRow.Children.Add(Ui.Badge(v.HdrLabel, accent: true));

            _srcRatio = v.Height > 0 ? (double)v.Width / v.Height : 0;
            if (v.Width > 0 && v.Height > 0)
            {
                // Only populate width/height from source video when "Keep resolution" is enabled;
                // never silently overwrite a user's explicit target size (e.g. 1080p downscale preset).
                if (_keep.IsChecked == true)
                {
                    _syncResolution = true;
                    _width.Value = v.Width;
                    _height.Value = v.Height;
                    _syncResolution = false;
                }
                if (_lockRatio.IsChecked == true) _lockedRatio = _srcRatio;
                UpdateLockLabel();
            }
        }
        _info.Text = mi.CompactSummary;

        // Preserve the user's explicit audio/subtitle track choice across re-probes and page switches;
        // when null (freshly loaded video), fall back to smart defaults (all audio tracks for multi-audio).
        var savedAudio = AppState.Current.VideoAudioTrackIndex;
        var savedSub = AppState.Current.VideoSubtitleTrackIndex;
        bool prevSuppress = _suppressEvents;
        _suppressEvents = true;
        try
        {
            // Populate audio track dropdown
            _audioTrack.Items.Clear();
            _audioTrack.Items.Add(L.T("保留全部音轨"));
            foreach (var a in mi.Audios) _audioTrack.Items.Add(a.ShortLabel);
            int defaultAudioIdx = mi.Audios.Count == 1 ? 1 : 0;
            int targetAudioIdx = savedAudio switch
            {
                null => defaultAudioIdx,
                -1 => 0,
                int idx when idx >= 0 && idx < mi.Audios.Count => idx + 1,
                _ => defaultAudioIdx,
            };
            _audioTrack.SelectedIndex = targetAudioIdx;

            // Populate subtitle track dropdown
            _subTrack.Items.Clear();
            if (mi.Subs.Count == 0) _subTrack.Items.Add(L.T("无内嵌字幕轨"));
            else foreach (var sub in mi.Subs) _subTrack.Items.Add(sub.ShortLabel);
            int targetSubIdx = savedSub is int sIdx && mi.Subs.Count > 0 && sIdx >= 0 && sIdx < mi.Subs.Count ? sIdx : 0;
            _subTrack.SelectedIndex = targetSubIdx;
        }
        finally
        {
            _suppressEvents = prevSuppress;
        }

        UpdateSummary();
    }

    private async void OnDetectCrop(object sender, RoutedEventArgs e)
    {
        var rawIn = Cmd.NormalizePath(_in.Text);
        if (string.IsNullOrWhiteSpace(rawIn) || !File.Exists(rawIn))
        {
            Ui.ShowError("请先选择视频");
            return;
        }
        if (!Ui.CheckFfmpegAvailable()) return;
        CancelCropDetect();
        _cropCts = new CancellationTokenSource();
        var ct = _cropCts.Token;

        if (sender is Button b) b.IsEnabled = false;
        try
        {
            _info.Text = L.T("正在检测黑边…");
            var crop = await Ff.DetectCropAsync(rawIn, _mediaInfo?.Duration ?? 0, ct);
            if (ct.IsCancellationRequested) return;
            if (!string.IsNullOrEmpty(crop))
            {
                _cropBox.Text = crop;
                _info.Text = L.F("已检测到裁剪区域：{0}", "Detected crop: {0}", crop);
            }
            else
            {
                _info.Text = L.T("未检测到明显黑边");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _info.Text = L.T("失败") + ": " + ex.Message; }
        finally
        {
            if (sender is Button b2) b2.IsEnabled = true;
        }
    }

    private static string ResolveBatchSubtitleMode(bool embedSub, int subModeSelectedIndex, string? sidecar)
    {
        if (!embedSub) return "none";
        var mode = subModeSelectedIndex switch
        {
            1 => "soft",
            2 => "burn",
            _ => "none",
        };
        if (mode == "none" && !string.IsNullOrWhiteSpace(sidecar))
            return "burn";
        return mode;
    }

    private Cmd.VideoJob BuildVideoJob(string input, string output, string? subtitle, MediaInfo? mi, bool? overrideBatchSub = null, bool isBatch = false)
    {
        var enc = Encoders.Resolve(SelectedEncoderLabel);
        var container = Cmd.TryNormalizeKnownContainer(Path.GetExtension(output)) ?? SelectedContainer;
        string subMode = _subMode.SelectedIndex switch
        {
            1 => "soft",
            2 => "burn",
            _ => "none",
        };
        string? effectiveSubFile = string.IsNullOrWhiteSpace(subtitle) ? null : subtitle;

        // Batch override: unchecking "内嵌字幕" MUST disable subtitle embedding independently of single-file UI!
        if (overrideBatchSub.HasValue)
        {
            if (!overrideBatchSub.Value)
            {
                subMode = "none";
                effectiveSubFile = null;
            }
            else
            {
                subMode = ResolveBatchSubtitleMode(true, _subMode.SelectedIndex, effectiveSubFile);
            }
        }

        double startSec = 0, endSec = 0;
        int startFrame = 0, frameCount = 0;
        if (_rangeMode.SelectedIndex == 1)
        {
            startSec = Math.Max(0, Runner.ParseHms(_startTime.Text));
            endSec = Math.Max(0, Runner.ParseHms(_endTime.Text));
        }
        else
        {
            startFrame = Ui.IVal(_startFrame);
            frameCount = Ui.IVal(_frameCount);
        }

        // Batch encodes must never inherit the single-file page's hidden audio track index (which can mute multi/single-track files).
        int audioTrackIdx = isBatch ? -1 : (_audioTrack.SelectedIndex == 0 ? -1 : _audioTrack.SelectedIndex - 1);
        int srcAudioKbps = ExtractSourceAudioBitrateKbps(mi, audioTrackIdx);

        return new Cmd.VideoJob
        {
            Input = input,
            Output = output,
            Container = container,
            Encoder = enc.Id,
            RateMode = ModeName,
            Quality = Ui.Val(_quality),
            Bitrate = Ui.IVal(_bitrate),
            TargetSizeMb = Ui.Val(_targetMb),
            SourceDuration = mi?.Duration ?? 0,
            SourceFps = mi?.Video?.Fps ?? 0,
            Speed = _speed.SelectedItem as string ?? "medium",
            HardwareDecode = App.Settings.HardwareDecode,
            ExtraVideoParams = AppState.Current.VideoExtraCodecParams,
            CustomFfmpegArgs = App.Settings.CustomFfmpegArgs,
            KeepResolution = _keep.IsChecked == true,
            Width = Ui.IVal(_width),
            Height = Ui.IVal(_height),
            TargetFps = CurrentFpsText(),
            Crop = string.IsNullOrWhiteSpace(_cropBox.Text) ? null : _cropBox.Text.Trim(),
            HdrToSdr = _hdrToSdr.IsChecked == true,
            Deinterlace = _deinterlace.IsChecked == true,
            ExtraFilter = string.IsNullOrWhiteSpace(_extraFilterBox.Text) ? null : _extraFilterBox.Text.Trim(),
            AudioMode = Cmd.VideoJob.NormalizeAudioMode(_audioMode.SelectedItem as string),
            AudioBitrate = SelectedAudioBitrate,
            SourceAudioBitrateKbps = srcAudioKbps,
            AudioTrackIndex = audioTrackIdx,
            SubtitleMode = subMode,
            SubtitleFile = effectiveSubFile,
            SubtitleTrackIndex = mi is { Subs.Count: > 0 } ? Math.Max(0, _subTrack.SelectedIndex) : -1,
            StartSeconds = startSec,
            EndSeconds = endSec,
            StartFrame = startFrame,
            FrameCount = frameCount,
            Threads = App.Settings.Threads,
        };
    }

    private static int ComputeTargetBitrateForJob(Cmd.VideoJob job)
    {
        double dur = job.EndSeconds > job.StartSeconds
            ? job.EndSeconds - job.StartSeconds
            : job.FrameCount > 0 && job.SourceFps > 0 ? job.FrameCount / job.SourceFps : job.SourceDuration;
        int audioKbps = job.AudioMode switch
        {
            "none" => 0,
            "flac" => 900,
            "copy" => job.SourceAudioBitrateKbps > 0 ? job.SourceAudioBitrateKbps : job.AudioBitrate,
            _ => job.AudioBitrate,
        };
        return dur > 0.1
            ? Cmd.ComputeBitrateForTargetSize(job.TargetSizeMb, dur, audioKbps, job.AudioMode == "none")
            : 0;
    }

    private HbSpec BuildHandBrakeSpec(Cmd.VideoJob job)
    {
        var hbEnc = HbCatalog.EncoderByName(job.Encoder);
        int effectiveBitrate = job.RateMode switch
        {
            "bitrate" or "twopass" => job.Bitrate,
            "targetsize" => ComputeTargetBitrateForJob(job),
            _ => 0,
        };
        bool multiPass = job.RateMode == "twopass" || (job.RateMode == "targetsize" && effectiveBitrate > 0 && !hbEnc.Hardware);
        return new HbSpec
        {
            Input = job.Input,
            Output = job.Output,
            Encoder = hbEnc.Name,
            Speed = job.Speed,
            Quality = job.Quality,
            Bitrate = effectiveBitrate,
            MultiPass = multiPass,
            Container = job.Container is "mkv" or "webm" ? job.Container : "mp4",
            KeepResolution = job.KeepResolution,
            Width = job.Width,
            Height = job.Height,
            FpsText = job.TargetFps ?? "保持原帧率",
            AudioMode = job.AudioMode switch
            {
                "copy" => 0,
                "none" => 2,
                "opus" => 3,
                "flac" => 4,
                _ => 1,
            },
            AudioBitrate = job.AudioBitrate,
            AudioTrackIndex = job.AudioTrackIndex,
            SubtitleMode = job.SubtitleMode,
            SubtitleFile = job.SubtitleFile,
            SubtitleTrackIndex = job.SubtitleTrackIndex,
            StartFrame = job.StartFrame,
            FrameCount = job.FrameCount,
            Deinterlace = job.Deinterlace,
            RateMode = job.RateMode,
            TargetSizeMb = job.TargetSizeMb,
            SourceDuration = job.SourceDuration,
            SourceFps = job.SourceFps,
            HardwareDecode = job.HardwareDecode,
            Crop = job.Crop,
            HdrToSdr = job.HdrToSdr,
            ExtraFilter = job.ExtraFilter,
            ExtraVideoParams = job.ExtraVideoParams,
            StartSeconds = job.StartSeconds,
            EndSeconds = job.EndSeconds,
        };
    }

    private async void OnStartAction(object sender, RoutedEventArgs e)
    {
        var btn = sender as Button ?? _encodeBtn;
        if (btn != null)
        {
            if (!btn.IsEnabled) return;
            btn.IsEnabled = false;
        }
        try
        {
            if (_isBatchMode)
                await OnBatchEncodeAsync();
            else
                await OnEncodeAsync();
        }
        finally
        {
            if (btn != null) btn.IsEnabled = true;
        }
    }

    private bool ValidateTimeRangeInputs()
    {
        if (_rangeMode.SelectedIndex != 1) return true;
        var rawS = (_startTime.Text ?? "").Trim();
        var rawE = (_endTime.Text ?? "").Trim();
        bool hasS = !string.IsNullOrEmpty(rawS) && rawS != "00:00:00";
        bool hasE = !string.IsNullOrEmpty(rawE) && rawE != "00:00:00";
        if (!hasS && !hasE) return true;

        var sSec = string.IsNullOrEmpty(rawS) ? 0 : Runner.ParseHms(rawS);
        var eSec = string.IsNullOrEmpty(rawE) ? 0 : Runner.ParseHms(rawE);
        if (sSec < 0 || eSec < 0 || (hasE && eSec <= sSec))
        {
            Ui.ShowError(L.T("时间范围格式应为 00:00:00，且结束时刻大于起始时刻"));
            return false;
        }
        return true;
    }

    private async Task OnEncodeAsync()
    {
        bool outWasBlank = string.IsNullOrWhiteSpace(_out.Text);
        bool explicitFileOut = Ui.IsExplicitFileOutputText(_out.Text);
        if (!Ui.TryResolveAndValidateIoPaths(_in.Text, _out.Text, "_out", "." + SelectedContainer, out var input, out var output, "视频", "输出")) return;
        if (!ValidateTimeRangeInputs()) return;

        bool useHandBrake = _engine.SelectedIndex == 1;
        if (useHandBrake && !Tools.HasHandBrakeCli)
        {
            Ui.ShowError(L.T("未找到 HandBrakeCLI，请在设置 → 组件中心下载或指定路径。"));
            return;
        }
        if (!useHandBrake && !Ui.CheckFfmpegAvailable()) return;

        if (explicitFileOut && !string.Equals(Cmd.NormalizePath(_out.Text), output, StringComparison.OrdinalIgnoreCase))
            _out.Text = output;

        if (!outWasBlank)
        {
            var supportedContainers = Encoders.SupportedContainersFor(SelectedEncoderLabel, CurrentEngine);
            var curContainer = SelectedContainer;
            var (proceed, chosenFmt, chosenOut) = await Ui.ResolveFormatExtensionMismatchAsync(
                curContainer, "." + curContainer, output, supportedContainers, input, "_out", new[] { input });
            if (!proceed) return;
            if (!string.Equals(chosenFmt, curContainer, StringComparison.OrdinalIgnoreCase))
            {
                bool prevSupp = _suppressEvents;
                _suppressEvents = true;
                try { SelectCompatItem(_container, chosenFmt); }
                finally { _suppressEvents = prevSupp; }
                RefreshCompatibility();
                OnEncodingParamChanged();
            }
            if (!string.Equals(chosenOut, output, StringComparison.Ordinal))
            {
                output = chosenOut;
                _out.Text = chosenOut;
            }
        }

        var miForJob = _mediaInfo != null && string.Equals(Cmd.NormalizePath(_mediaInfo.Path), input, StringComparison.OrdinalIgnoreCase)
            ? _mediaInfo
            : null;
        var job = BuildVideoJob(input, output, Cmd.NormalizePath(_sub.Text), miForJob);
        string? internalSubCodec = null;
        if (string.IsNullOrWhiteSpace(job.SubtitleFile) && miForJob != null && miForJob.Subs.Count > 0)
        {
            internalSubCodec = job.SubtitleTrackIndex >= 0 && job.SubtitleTrackIndex < miForJob.Subs.Count
                ? miForJob.Subs[job.SubtitleTrackIndex].Codec
                : miForJob.Subs.FirstOrDefault(s => Cmd.IsBitmapSubtitleCodec(s.Codec))?.Codec;
        }
        var check = Cmd.ValidateCompatibility(
            job.Encoder, job.Container, _audioMode.SelectedItem as string ?? "",
            job.SubtitleMode, job.SubtitleFile, CurrentEngine, internalSubCodec);
        if (!check.Ok)
        {
            if (check.SuggestedContainer != null)
            {
                var reserved = TaskQueue.Current.GetReservedOutputPaths();
                reserved.Add(Path.GetFullPath(input));
                SelectCompatItem(_container, check.SuggestedContainer);
                RefreshCompatibility();
                job.Container = check.SuggestedContainer;
                job.Output = outWasBlank
                    ? Cmd.OutputIn(input, "_out", "." + check.SuggestedContainer, "", reserved)
                    : Cmd.ChangeExt(job.Output, "." + check.SuggestedContainer);
                var fullJobOut = Path.GetFullPath(job.Output);
                if (reserved.Contains(fullJobOut))
                    job.Output = Cmd.UniquePath(fullJobOut, reserved);
                if (!outWasBlank) _out.Text = job.Output;
            }
            if (check.SuggestedAudioMode != null)
            {
                SelectItem(_audioMode, Cmd.VideoAudioModes, check.SuggestedAudioMode);
                job.AudioMode = Cmd.VideoJob.NormalizeAudioMode(check.SuggestedAudioMode);
            }
            if (!string.IsNullOrEmpty(check.Warning))
                await Ui.ShowDialog("提示", check.Warning);
        }
        else if (!string.IsNullOrEmpty(check.Warning))
        {
            await Ui.ShowDialog("提示", check.Warning);
        }

        Persist();
        var expectedSec = job.EndSeconds > job.StartSeconds ? job.EndSeconds - job.StartSeconds : job.SourceDuration;
        var expectedFrames = job.FrameCount > 0 ? job.FrameCount : (expectedSec > 0 && job.SourceFps > 0 ? expectedSec * job.SourceFps : 0);

        if (useHandBrake)
        {
            var hbSpec = BuildHandBrakeSpec(job);
            var cmdStr = !HbCore.RequiresFfmpegFallback(hbSpec)
                ? Runner.FormatCommandLine(Tools.HasHandBrakeCli ? Tools.HandBrakeCli : "HandBrakeCLI", HbCore.BuildCliArgs(hbSpec))
                : Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", Cmd.VideoFirstStage(job));
            TaskQueue.Current.Enqueue(
                Path.GetFileName(job.Input),
                async ctx =>
                {
                    if (job.SourceDuration <= 0 || (job.RateMode == "targetsize" && hbSpec.Bitrate <= 0))
                    {
                        var mi = await Ff.ProbeAsync(job.Input, ctx.Token).ConfigureAwait(false);
                        if (mi != null && mi.Duration > 0)
                        {
                            job.SourceDuration = mi.Duration;
                            job.SourceFps = mi.Video?.Fps ?? 0;
                            job.SourceAudioBitrateKbps = ExtractSourceAudioBitrateKbps(mi, job.AudioTrackIndex);
                            hbSpec.SourceDuration = job.SourceDuration;
                            hbSpec.SourceFps = job.SourceFps;
                            if (job.RateMode == "targetsize")
                            {
                                hbSpec.Bitrate = ComputeTargetBitrateForJob(job);
                                hbSpec.MultiPass = hbSpec.Bitrate > 0 && !Encoders.Resolve(hbSpec.Encoder).Hardware;
                            }
                            expectedSec = job.EndSeconds > job.StartSeconds ? job.EndSeconds - job.StartSeconds : job.SourceDuration;
                            expectedFrames = job.FrameCount > 0 ? job.FrameCount : (expectedSec > 0 && job.SourceFps > 0 ? expectedSec * job.SourceFps : 0);
                        }
                    }
                    ctx.ExpectedSeconds = expectedSec;
                    ctx.ExpectedFrames = expectedFrames;
                    await ctx.RunHandBrakeAsync(hbSpec).ConfigureAwait(false);
                },
                fileName: Path.GetFileName(job.Input),
                outputPath: job.Output,
                engineTag: "HandBrake",
                commandPreview: cmdStr,
                openWindow: true);
        }
        else
        {
            var cmdStr = Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", Cmd.VideoFirstStage(job));
            TaskQueue.Current.Enqueue(
                Path.GetFileName(job.Input),
                async ctx =>
                {
                    // Probe input inside the job if the user started encoding before async probe finished (or typed the path manually).
                    if (job.SourceDuration <= 0)
                    {
                        var mi = await Ff.ProbeAsync(job.Input, ctx.Token).ConfigureAwait(false);
                        if (mi != null && mi.Duration > 0)
                        {
                            job.SourceDuration = mi.Duration;
                            job.SourceFps = mi.Video?.Fps ?? 0;
                            job.SourceAudioBitrateKbps = ExtractSourceAudioBitrateKbps(mi, job.AudioTrackIndex);
                            expectedSec = job.EndSeconds > job.StartSeconds ? job.EndSeconds - job.StartSeconds : job.SourceDuration;
                            expectedFrames = job.FrameCount > 0 ? job.FrameCount : (expectedSec > 0 && job.SourceFps > 0 ? expectedSec * job.SourceFps : 0);
                        }
                    }
                    ctx.ExpectedSeconds = expectedSec;
                    ctx.ExpectedFrames = expectedFrames;
                    await ctx.RunVideoJobAsync(job).ConfigureAwait(false);
                },
                fileName: Path.GetFileName(job.Input),
                outputPath: job.Output,
                engineTag: "FFmpeg",
                commandPreview: cmdStr,
                openWindow: true);
        }
    }

    private async Task OnBatchEncodeAsync()
    {
        if (_batch.Count == 0) { Ui.ShowError("批量列表是空的：先把视频拖进列表，或点「添加」。"); return; }
        if (!ValidateTimeRangeInputs()) return;

        bool useHandBrake = _engine.SelectedIndex == 1;
        if (useHandBrake && !Tools.HasHandBrakeCli)
        {
            Ui.ShowError(L.T("未找到 HandBrakeCLI，请在设置 → 组件中心下载或指定路径。"));
            return;
        }
        if (!useHandBrake && !Ui.CheckFfmpegAvailable()) return;

        var rawBatch = _batch.ToArray();
        var embedSub = _batchSub.IsChecked == true;
        var scanned = rawBatch.Length > 20
            ? await Task.Run(() => rawBatch.Where(File.Exists).Select(f => (File: f, Sidecar: embedSub ? FindSidecarSubtitle(f) : null)).ToArray())
            : rawBatch.Where(File.Exists).Select(f => (File: f, Sidecar: embedSub ? FindSidecarSubtitle(f) : null)).ToArray();
        if (scanned.Length == 0) { Ui.ShowError("列表里的文件都不存在或已被移动。"); return; }

        if (!Ui.ValidateOutputDirectory(_batchOut.Text, out var outDir)) return;

        var enc = Encoders.Resolve(SelectedEncoderLabel);
        var format = SelectedContainer;
        var firstSidecar = scanned.Select(x => x.Sidecar).FirstOrDefault(s => !string.IsNullOrEmpty(s));
        string subMode = ResolveBatchSubtitleMode(embedSub, _subMode.SelectedIndex, firstSidecar);
        var check = Cmd.ValidateCompatibility(enc.Id, format, _audioMode.SelectedItem as string ?? "", subMode, firstSidecar, engine: CurrentEngine);
        if (!check.Ok)
        {
            if (check.SuggestedContainer != null)
            {
                SelectCompatItem(_container, check.SuggestedContainer);
                RefreshCompatibility();
                format = check.SuggestedContainer;
            }
            if (check.SuggestedAudioMode != null)
                SelectItem(_audioMode, Cmd.VideoAudioModes, check.SuggestedAudioMode);
            if (!string.IsNullOrEmpty(check.Warning))
                await Ui.ShowDialog("提示", check.Warning);
        }
        else if (!string.IsNullOrEmpty(check.Warning))
        {
            await Ui.ShowDialog("提示", check.Warning);
        }

        Persist();
        var retries = App.Settings.BatchRetryCount;

        // Snapshot UI parameters once on UI thread, then hand the whole batch to the queue in one go.
        // Seed reserved paths with in-flight queue items so consecutive batches never collide either.
        var reserved = TaskQueue.Current.GetReservedOutputPaths();
        var specs = new List<QueueJobSpec>(scanned.Length);
        for (int i = 0; i < scanned.Length; i++)
        {
            var file = scanned[i].File;
            var sidecar = scanned[i].Sidecar;
            var output = Cmd.OutputIn(file, "_out", "." + format, outDir, reserved);
            var job = BuildVideoJob(file, output, sidecar, null, overrideBatchSub: embedSub, isBatch: true);
            job.Container = format;

            var title = $"{Path.GetFileName(file)} ({i + 1}/{scanned.Length})";

            if (useHandBrake)
            {
                var hbSpec = BuildHandBrakeSpec(job);
                var cmdStr = !HbCore.RequiresFfmpegFallback(hbSpec)
                    ? Runner.FormatCommandLine(Tools.HasHandBrakeCli ? Tools.HandBrakeCli : "HandBrakeCLI", HbCore.BuildCliArgs(hbSpec))
                    : Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", Cmd.VideoFirstStage(job));
                specs.Add(new QueueJobSpec(
                    title,
                    async ctx =>
                    {
                        var mi = await Ff.ProbeAsync(file, ctx.Token).ConfigureAwait(false);
                        job.SourceDuration = mi?.Duration ?? 0;
                        job.SourceFps = mi?.Video?.Fps ?? 0;
                        job.SourceAudioBitrateKbps = ExtractSourceAudioBitrateKbps(mi, job.AudioTrackIndex);
                        hbSpec.SourceDuration = job.SourceDuration;
                        hbSpec.SourceFps = job.SourceFps;
                        if (embedSub && string.IsNullOrEmpty(hbSpec.SubtitleFile) && mi is { Subs.Count: > 0 })
                            hbSpec.SubtitleTrackIndex = 0;
                        if (job.RateMode == "targetsize" && job.SourceDuration > 0)
                        {
                            hbSpec.Bitrate = ComputeTargetBitrateForJob(job);
                            hbSpec.MultiPass = hbSpec.Bitrate > 0 && !Encoders.Resolve(hbSpec.Encoder).Hardware;
                        }
                        var expSec = job.EndSeconds > job.StartSeconds ? job.EndSeconds - job.StartSeconds : job.SourceDuration;
                        ctx.ExpectedSeconds = expSec;
                        ctx.ExpectedFrames = job.FrameCount > 0 ? job.FrameCount : (expSec > 0 && job.SourceFps > 0 ? expSec * job.SourceFps : 0);
                        await ctx.RunHandBrakeAsync(hbSpec).ConfigureAwait(false);
                    },
                    FileName: Path.GetFileName(file),
                    OutputPath: output,
                    EngineTag: "HandBrake",
                    CommandPreview: cmdStr,
                    MaxRetries: retries));
            }
            else
            {
                var cmdStr = Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", Cmd.VideoFirstStage(job));
                specs.Add(new QueueJobSpec(
                    title,
                    async ctx =>
                    {
                        var mi = await Ff.ProbeAsync(file, ctx.Token).ConfigureAwait(false);
                        job.SourceDuration = mi?.Duration ?? 0;
                        job.SourceFps = mi?.Video?.Fps ?? 0;
                        job.SourceAudioBitrateKbps = ExtractSourceAudioBitrateKbps(mi, job.AudioTrackIndex);
                        if (embedSub && string.IsNullOrEmpty(job.SubtitleFile) && mi is { Subs.Count: > 0 })
                            job.SubtitleTrackIndex = 0;
                        var expSec = job.EndSeconds > job.StartSeconds ? job.EndSeconds - job.StartSeconds : job.SourceDuration;
                        ctx.ExpectedSeconds = expSec;
                        ctx.ExpectedFrames = job.FrameCount > 0 ? job.FrameCount : (expSec > 0 && job.SourceFps > 0 ? expSec * job.SourceFps : 0);
                        await ctx.RunVideoJobAsync(job).ConfigureAwait(false);
                    },
                    FileName: Path.GetFileName(file),
                    OutputPath: output,
                    EngineTag: "FFmpeg",
                    CommandPreview: cmdStr,
                    MaxRetries: retries));
            }
        }
        TaskQueue.Current.EnqueueRange(specs, openWindow: true);
    }

    private void AddBatchFiles(IEnumerable<string> files)
    {
        var list = files.Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        var mediaOnly = list.Where(Pick.IsMediaFile).ToList();
        var candidates = mediaOnly.Count > 0 ? mediaOnly : list;
        if (candidates.Count == 0) return;
        // Hash-based dedupe + batched CollectionChanged suppression: adding 500 files updates UI once.
        var seen = new HashSet<string>(_batch, StringComparer.OrdinalIgnoreCase);
        _suppressBatchEvents = true;
        try
        {
            foreach (var f in candidates)
            {
                if (seen.Add(f)) _batch.Add(f);
            }
        }
        finally { _suppressBatchEvents = false; }
        UpdateBatchUi();
    }

    private VideoBatchRow AcquireBatchRow(string path)
    {
        var row = _batchRowPool.Count > 0 ? _batchRowPool.Pop() : new VideoBatchRow(this);
        row.Bind(path);
        return row;
    }

    private void ReleaseBatchRow(VideoBatchRow row)
    {
        row.Unbind();
        if (_batchRowPool.Count < 48) _batchRowPool.Push(row);
    }

    private sealed class VideoBatchRow : Grid
    {
        private readonly TextBlock _name;
        private string _path = "";

        public VideoBatchRow(VideoPage page)
        {
            ColumnSpacing = 6;
            Height = 34;
            Padding = new Thickness(12, 0, 8, 0);
            ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _name = new TextBlock
            {
                FontFamily = S.UiFont,
                FontSize = S.FontSize,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var up = Ui.IconBtn("\uE74A", "上移", 24, 10);
            up.Click += (_, _) => { if (_path.Length > 0) page.MoveBatchItem(_path, -1); };
            var down = Ui.IconBtn("\uE74B", "下移", 24, 10);
            down.Click += (_, _) => { if (_path.Length > 0) page.MoveBatchItem(_path, +1); };
            var del = Ui.IconBtn("\uE711", "移除", 24, 10);
            del.Click += (_, _) => { if (_path.Length > 0) page._batch.Remove(_path); };

            var actions = Ui.HStack(2, up, down, del);
            SetColumn(_name, 0);
            SetColumn(actions, 1);
            Children.Add(_name);
            Children.Add(actions);
        }

        public void Bind(string path)
        {
            _path = path;
            _name.Text = Path.GetFileName(path);
            ToolTipService.SetToolTip(_name, path);
        }

        public void Unbind() => _path = "";
    }

    private void MoveBatchItem(string path, int delta)
    {
        var idx = _batch.IndexOf(path);
        var target = idx + delta;
        if (idx < 0 || target < 0 || target >= _batch.Count) return;
        _batch.Move(idx, target);
    }

    private sealed class BatchRowFactory : IElementFactory
    {
        // Hold the page weakly: the repeater can outlive the page through its ItemTemplate,
        // and a strong owner reference would keep the page and its native tree alive.
        private readonly WeakReference<VideoPage> _owner;
        public BatchRowFactory(VideoPage owner) => _owner = new WeakReference<VideoPage>(owner);
        public UIElement GetElement(ElementFactoryGetArgs args) =>
            _owner.TryGetTarget(out var owner) ? owner.AcquireBatchRow(args.Data as string ?? "") : new Border();
        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            if (args.Element is VideoBatchRow row && _owner.TryGetTarget(out var owner))
                owner.ReleaseBatchRow(row);
        }
    }

    private static void SelectItem(ComboBox box, IReadOnlyList<string> items, string? value)
    {
        var idx = 0;
        for (int i = 0; i < items.Count; i++)
            if (string.Equals(items[i], value, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
        box.SelectedIndex = Math.Min(idx, Math.Max(0, box.Items.Count - 1));
    }

    private void Persist()
    {
        _isDirty = false;
        var s = App.Settings;
        s.LastPresetName = _activePreset?.Name ?? "";
        s.VideoEngine = CurrentEngine;
        s.HbEncoder = SelectedEncoderLabel;
        s.HbSpeed = _speed.SelectedItem as string ?? "medium";
        s.HbMode = ModeName;
        s.HbQuality = Ui.Val(_quality);
        s.HbBitrate = Ui.IVal(_bitrate);
        s.TargetSizeMb = Ui.Val(_targetMb);
        s.HbContainer = SelectedContainer;
        s.HbFpsMode = _fpsMode.SelectedItem as string ?? "常用帧率";
        s.HbFps = CurrentFpsText();
        s.FpsNumA = Math.Max(1, Ui.IVal(_fpsNumA));
        s.FpsNumB = Math.Max(1, Ui.IVal(_fpsNumB));
        s.HbAudioMode = _audioMode.SelectedItem as string ?? Cmd.VideoAudioModes[0];
        s.HbAudioBitrate = SelectedAudioBitrate;
        s.HbSubtitleMode = _subMode.SelectedItem as string ?? Cmd.SubtitleModes[0];
        s.HdrToSdr = _hdrToSdr.IsChecked == true;
        s.Deinterlace = _deinterlace.IsChecked == true;
        s.Width = Ui.IVal(_width);
        s.Height = Ui.IVal(_height);
        s.KeepResolution = _keep.IsChecked == true;
        s.LockAspect = _lockRatio.IsChecked == true;
        s.StartFrame = Ui.IVal(_startFrame);
        s.FrameCount = Ui.IVal(_frameCount);
        s.VideoBatchMode = _isBatchMode;
        s.OutputDir = _batchOut.Text.Trim();
        s.EmbedSubBatch = _batchSub.IsChecked == true;
        s.BatchFormat = SelectedContainer;
        s.Save();
    }
}
