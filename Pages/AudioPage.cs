using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace MarukoToolbox.Pages;

/// <summary>Audio transcode & merge page: AAC / Opus / MP3 / FLAC / ALAC / WAV, loudnorm, auto extensions, smart merge.</summary>
public sealed class AudioPage : UserControl
{
    private readonly PathRow _in = new("输入");
    private readonly PathRow _out = new("输出");
    private readonly PathRow _batchOut = new("输出目录", 96);
    private readonly PathRow _mergeOut = new("输出文件", 96);
    private readonly CheckBox _batchMerge = Ui.Chk("合并音频");
    private readonly ComboBox _encoder = Ui.Combo(Cmd.AudioEncoders);
    private readonly ComboBox _bitrate = Ui.Combo("64", "96", "128", "160", "192", "256", "320");
    private readonly ComboBox _sampleRate = Ui.Combo("原样", "44100", "48000", "96000");
    private readonly ComboBox _channels = Ui.Combo("原样", "单声道 (1)", "立体声 (2)");
    private readonly CheckBox _loudnorm = Ui.Chk("响度标准化 (EBU R128)");
    private readonly TextBox _custom = Ui.Text();
    private readonly TextBlock _summary = Ui.Hint("");
    private readonly TextBox _cmdPreviewBox = Ui.MultiText(76);
    private Border? _cmdPreviewCard;
    private readonly ObservableCollection<string> _batch = AppState.Current.AudioBatch;
    private readonly ScrollViewer _batchScroll = new()
    {
        Height = 160,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollMode = ScrollMode.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalScrollMode = ScrollMode.Disabled,
        Padding = new Thickness(0, 2, 0, 14),
    };
    private readonly ItemsRepeater _batchRows = new() { Layout = new StackLayout { Spacing = 2 } };

    private bool _suppressEvents;
    private bool _suppressBatchEvents;
    private bool _isBatchMode;
    private bool _unloaded;
    private bool _defaultsDirty;
    private ToggleButton? _singleModeBtn;
    private ToggleButton? _batchModeBtn;
    private Button? _clearBtn;
    private UIElement? _singleFilePanel;
    private UIElement? _batchFilePanel;
    private Grid? _fileHost;
    private TextBlock? _batchHint;
    private UIElement? _batchDirRow;
    private UIElement? _mergeFileRow;
    private TextBlock? _batchNote;
    private Button? _encodeBtn;
    private string _statusNote = "";
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _cmdPreviewTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _persistTimer;
    private readonly Stack<AudioBatchRow> _batchRowPool = new();

    private bool _subscribed;

    public AudioPage()
    {
        Build();
        SubscribeEvents();
        EnsureTimers();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void EnsureTimers()
    {
        if (_cmdPreviewTimer == null)
        {
            _cmdPreviewTimer = DispatcherQueue.CreateTimer();
            _cmdPreviewTimer.Interval = TimeSpan.FromMilliseconds(150);
            _cmdPreviewTimer.IsRepeating = false;
            _cmdPreviewTimer.Tick += OnCmdPreviewTick;
        }
        if (_persistTimer == null)
        {
            _persistTimer = DispatcherQueue.CreateTimer();
            _persistTimer.Interval = TimeSpan.FromMilliseconds(400);
            _persistTimer.IsRepeating = false;
            _persistTimer.Tick += OnPersistTick;
        }
    }

    private void OnCmdPreviewTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!_unloaded && _cmdPreviewCard?.Visibility == Visibility.Visible)
            UpdateCommandPreview();
    }

    private void OnPersistTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args) => FlushDefaults();

    private void ScheduleCommandPreview()
    {
        if (_cmdPreviewCard?.Visibility != Visibility.Visible) return;
        EnsureTimers();
        _cmdPreviewTimer!.Stop();
        _cmdPreviewTimer.Start();
    }

    private void SchedulePersistDefaults()
    {
        _defaultsDirty = true;
        EnsureTimers();
        _persistTimer!.Stop();
        _persistTimer.Start();
    }

    private void SubscribeEvents()
    {
        if (_subscribed) return;
        _subscribed = true;
        _batch.CollectionChanged += OnBatchCollectionChanged;
        AppState.Current.AudioInputRequested += OnExternalAudioInput;
        AppState.Current.AudioBatchRequested += OnExternalAudioBatch;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _unloaded = false;
        EnsureTimers();
        // The repeater subscribes to the AppState-owned ObservableCollection through ItemsSource;
        // re-attach it on load and detach it on Unloaded so a discarded page is not kept alive.
        _batchRows.ItemsSource = _batch;
        SubscribeEvents();
        var pending = AppState.Current.AudioInput;
        if (!string.IsNullOrWhiteSpace(pending) &&
            !string.Equals(_in.Text, pending, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(pending))
        {
            if (_isBatchMode) SetMode(false, save: false);
            SetInput(pending);
        }
        UpdateBatchUi();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _unloaded = true;
        if (_cmdPreviewTimer != null)
        {
            _cmdPreviewTimer.Stop();
            _cmdPreviewTimer.Tick -= OnCmdPreviewTick;
            _cmdPreviewTimer = null;
        }
        if (_persistTimer != null)
        {
            _persistTimer.Stop();
            _persistTimer.Tick -= OnPersistTick;
            _persistTimer = null;
        }
        if (!string.Equals(_batchOut.Text.Trim(), App.Settings.AudioOutputDir, StringComparison.Ordinal))
            _defaultsDirty = true;
        FlushDefaults();
        _batchRows.ItemsSource = null;
        _batchRowPool.Clear();
        if (!_subscribed) return;
        _subscribed = false;
        _batch.CollectionChanged -= OnBatchCollectionChanged;
        AppState.Current.AudioInputRequested -= OnExternalAudioInput;
        AppState.Current.AudioBatchRequested -= OnExternalAudioBatch;
    }

    private void OnExternalAudioInput(string path) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_unloaded || !_subscribed) return;
        if (_isBatchMode) SetMode(false, save: false);
        SetInput(path);
    });

    private void OnExternalAudioBatch(IReadOnlyList<string> files) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_unloaded || !_subscribed) return;
        if (!_isBatchMode) SetMode(true, save: false);
        SyncMergeOutputDefault();
        UpdateBatchUi();
    });

    private void OnBatchCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_suppressBatchEvents) return;
        SyncMergeOutputDefault();
        UpdateBatchUi();
    }

    private void Build()
    {
        var s = App.Settings;
        var st = AppState.Current;
        _suppressEvents = true;

        _in.Text = st.AudioInput;
        _in.Box.PlaceholderText = L.T("选择音频或视频文件（也可以直接拖进窗口）");
        _out.Text = st.AudioOutput;
        _out.Box.PlaceholderText = L.T("自动生成在源文件同目录，也可点击右侧「输出」修改");
        _custom.Text = st.AudioCustomArgs;
        _custom.PlaceholderText = L.T("自定义编码参数，例如 -c:a libopus -b:a 96k");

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

        UpdateEncoderUi();

        _encoder.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _statusNote = "";
            UpdateEncoderUi();
            SyncOutputExtension();
            SyncMergeOutputDefault();
            PersistDefaults();
            UpdateSummary();
        };
        _bitrate.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _statusNote = "";
            PersistDefaults();
            UpdateSummary();
        };
        _sampleRate.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _statusNote = "";
            PersistDefaults();
            UpdateSummary();
        };
        _channels.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _statusNote = "";
            PersistDefaults();
            UpdateSummary();
        };
        _loudnorm.Checked += (_, _) =>
        {
            if (_suppressEvents) return;
            _statusNote = "";
            PersistDefaults();
            UpdateSummary();
        };
        _loudnorm.Unchecked += (_, _) =>
        {
            if (_suppressEvents) return;
            _statusNote = "";
            PersistDefaults();
            UpdateSummary();
        };
        _in.Box.TextChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            st.AudioInput = _in.Text;
            _statusNote = "";
            UpdateSummary();
        };
        _out.Box.TextChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            st.AudioOutput = _out.Text;
            _statusNote = "";
            UpdateSummary();
        };
        _custom.TextChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            st.AudioCustomArgs = _custom.Text;
            _statusNote = "";
            UpdateSummary();
        };

        _in.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.AllFilters);
            if (p != null) SetInput(p);
        };
        _out.Button.Click += async (_, _) =>
        {
            var rawIn = Cmd.NormalizePath(_in.Text);
            if (string.IsNullOrWhiteSpace(rawIn)) { Ui.ShowError("请先选择输入文件"); return; }
            var ext = Cmd.AudioExtensionFor(Encoder);
            var p = await Pick.SaveAsync(Path.GetFileNameWithoutExtension(rawIn) + "_audio", ext);
            if (p != null) _out.Text = p;
        };

        // ---- File card (Single / Batch segmented switch + Clear button, matching VideoPage) ----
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

        double lbl = Ui.UniformLabelWidth(78, 128, "输入", "输出", "输出目录", "输出文件名", "编码器", "采样率");
        double subLbl = Ui.UniformLabelWidth(56, 108, "码率", "声道");
        double col1Ctl = Ui.UniformComboWidth(140, 200, _encoder, _sampleRate);
        double bitrateW = Ui.UniformComboWidth(96, 136, _bitrate);
        double channelsW = Ui.UniformComboWidth(120, 180, _channels);
        var singleRows = new StackPanel { Spacing = 6 };
        singleRows.Children.Add(Ui.Row(8, (Ui.Px(lbl), Ui.Label("输入")), (Ui.Star(), _in)));
        singleRows.Children.Add(Ui.Row(8, (Ui.Px(lbl), Ui.Label("输出")), (Ui.Star(), _out)));
        _singleFilePanel = singleRows;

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
        }, "拖放音频或视频文件");

        // ---- Batch file panel (merged into top File card, virtualized ItemsRepeater + resizable grip) ----
        _batchScroll.Content = _batchRows;
        _batchRows.ItemsSource = _batch;
        _batchRows.ItemTemplate = new BatchRowFactory(this);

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
            SetInput(files[0]);
        });

        var listHint = Ui.Hint("把音频或视频拖到这里即可加入列表，或点击右侧「添加」");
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

        double batchColW = Math.Max(
            Ui.UniformCheckBoxWidth(136, 200, "合并音频"),
            Ui.UniformButtonWidth(136, 200, "添加"));
        var addBatchBtn = Ui.Btn("添加", double.NaN);
        addBatchBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        addBatchBtn.Click += async (_, _) => AddBatchFiles(await Pick.FilesAsync(Pick.AllFilters));

        _batchMerge.Height = Ui.CtlH;
        _batchMerge.VerticalAlignment = VerticalAlignment.Center;
        _batchMerge.IsChecked = s.AudioMergeMode;
        Ui.SetTip(_batchMerge, "勾选后将列表中的音频按顺序合并为一个文件；编码一致时无损拼接，不一致时自动转码拼接。");
        _batchMerge.Checked += (_, _) =>
        {
            if (_suppressEvents) return;
            _statusNote = "";
            PersistDefaults();
            if (!st.AudioMergeOutputManual || string.IsNullOrWhiteSpace(_mergeOut.Text))
                SyncMergeOutputDefault(force: true);
            UpdateMergeUi();
            UpdateBatchUi();
        };
        _batchMerge.Unchecked += (_, _) =>
        {
            if (_suppressEvents) return;
            _statusNote = "";
            PersistDefaults();
            UpdateMergeUi();
            UpdateBatchUi();
        };

        var batchCol = new StackPanel { Spacing = 6, Width = batchColW, VerticalAlignment = VerticalAlignment.Top };
        batchCol.Children.Add(addBatchBtn);
        batchCol.Children.Add(_batchMerge);

        var batchGrid = Ui.Row(10, (Ui.Star(), listWithGrip), (Ui.Px(batchColW), batchCol));
        double outBtnW = Ui.UniformButtonWidth(96, 148, "输出目录", "输出文件");
        _batchOut.Button.Width = outBtnW;
        _batchOut.Text = s.AudioOutputDir;
        _batchOut.Box.PlaceholderText = L.T("留空则输出到源文件同目录");
        _batchOut.Button.Click += async (_, _) =>
        {
            var dir = await Pick.FolderAsync();
            if (dir != null)
            {
                _batchOut.Text = dir;
                PersistDefaults();
                SyncMergeOutputDefault();
                UpdateSummary();
            }
        };
        _batchOut.Box.TextChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _defaultsDirty = true;
            UpdateSummary();
        };
        _batchOut.Box.LostFocus += (_, _) =>
        {
            if (!string.Equals(_batchOut.Text.Trim(), App.Settings.AudioOutputDir, StringComparison.Ordinal))
            {
                PersistDefaults();
                SyncMergeOutputDefault();
                UpdateSummary();
            }
        };

        _mergeOut.Button.Width = outBtnW;
        _mergeOut.Box.PlaceholderText = L.T("默认为首个文件名+_合并音频，也可点击右侧「输出文件」修改");
        _mergeOut.Box.TextChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            st.AudioMergeOutput = _mergeOut.Text;
            st.AudioMergeOutputManual = !string.IsNullOrWhiteSpace(_mergeOut.Text);
            _statusNote = "";
            UpdateSummary();
        };
        _mergeOut.Button.Click += async (_, _) =>
        {
            var suggestedExt = Cmd.DefaultAudioMergeExtension(_batch, Encoder);
            var suggestedName = !string.IsNullOrWhiteSpace(_mergeOut.Text)
                ? Path.GetFileNameWithoutExtension(_mergeOut.Text)
                : _batch.Count > 0
                    ? Path.GetFileNameWithoutExtension(_batch[0]) + Cmd.AudioMergeSuffix
                    : L.T("合并音频");
            if (string.IsNullOrWhiteSpace(suggestedName)) suggestedName = L.T("合并音频");
            var p = await Pick.SaveAsync(suggestedName, suggestedExt);
            if (p != null)
            {
                _suppressEvents = true;
                try { _mergeOut.Text = p; }
                finally { _suppressEvents = false; }
                st.AudioMergeOutput = p;
                st.AudioMergeOutputManual = true;
                _statusNote = "";
                UpdateSummary();
            }
        };

        _batchDirRow = Ui.Row(8, (Ui.Px(lbl), Ui.Label("输出目录")), (Ui.Star(), _batchOut));
        _mergeFileRow = Ui.Row(8, (Ui.Px(lbl), Ui.Label("输出文件名")), (Ui.Star(), _mergeOut));
        _batchNote = Ui.Hint("新文件生成在指定输出目录或源文件目录。");
        _batchFilePanel = Ui.VStack(6, batchGrid, _batchDirRow, _mergeFileRow, _batchNote);

        var fileHost = Ui.EntranceChildren(new Grid(), 14);
        fileHost.Children.Add(_singleFilePanel);
        _fileHost = fileHost;

        var fileGroup = Ui.Group(
            "文件",
            fileHost,
            "选择要处理的音频或视频；可切换「单文件」或「批量处理」模式。",
        Ui.HStack(8, _clearBtn, modeSwitch));

        // ---- Audio encoding params card ----
        var paramsPanel = new StackPanel { Spacing = 8 };
        paramsPanel.Children.Add(Ui.Row(8,
            (Ui.Px(lbl), Ui.Label("编码器")), (Ui.Px(col1Ctl), _encoder),
            (Ui.Px(subLbl), Ui.Label("码率")), (Ui.Px(bitrateW), _bitrate),
            (Ui.Auto(), Ui.Label("kbps")),
            (Ui.Star(), new Border())));
        paramsPanel.Children.Add(Ui.Row(8,
            (Ui.Px(lbl), Ui.Label("采样率")), (Ui.Px(col1Ctl), _sampleRate),
            (Ui.Px(subLbl), Ui.Label("声道")), (Ui.Px(channelsW), _channels),
            (Ui.Star(), _loudnorm)));
        paramsPanel.Children.Add(_custom);

        var audioGroup = Ui.Group(
            "音频压制",
            paramsPanel,
            "支持 AAC / Opus / MP3 / FLAC / ALAC / WAV，自动匹配输出扩展名；可选 EBU R128 响度标准化。");

        // ---- Sticky bottom footer bar + Collapsible Command Preview ----
        var cmdToggleBtn = Ui.Btn("查看命令", 96);
        var copyCmdBtn = Ui.Btn("复制命令", 96);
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
            UpdateCommandPreview();
        };
        copyCmdBtn.Click += (_, _) =>
        {
            UpdateCommandPreview();
            Ui.CopyToClipboard(_cmdPreviewBox.Text);
            Ui.FlashButtonText(copyCmdBtn, "已复制");
        };

        var encodeBtn = Ui.AccentBtn("开始压制", double.NaN);
        encodeBtn.MinWidth = 132;
        encodeBtn.Padding = new Thickness(16, 4, 16, 4);
        encodeBtn.HorizontalAlignment = HorizontalAlignment.Right;
        encodeBtn.Click += OnStartAction;
        _encodeBtn = encodeBtn;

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

        var scroll = Ui.Page(fileGroup, audioGroup);

        var root = new Grid { Background = S.PageBg };
        root.RowDefinitions.Add(new RowDefinition { Height = Ui.Star() });
        root.RowDefinitions.Add(new RowDefinition { Height = Ui.Auto() });
        Grid.SetRow(scroll, 0);
        Grid.SetRow(footerBar, 1);
        root.Children.Add(scroll);
        root.Children.Add(footerBar);

        Content = root;

        if (st.AudioMergeOutputManual && !string.IsNullOrWhiteSpace(st.AudioMergeOutput))
            _mergeOut.Text = st.AudioMergeOutput;
        else
            SyncMergeOutputDefault(force: true);

        _suppressEvents = false;
        UpdateMergeUi();
        SetMode(s.AudioBatchMode, save: false);
        UpdateSummary();
    }

    private int Bitrate => int.TryParse(_bitrate.SelectedItem as string, out var v) ? v : 160;
    private string Encoder => _encoder.SelectedItem as string ?? "AAC";
    private int SampleRate => int.TryParse(_sampleRate.SelectedItem as string, out var v) ? v : 0;
    private int Channels => _channels.SelectedIndex switch { 1 => 1, 2 => 2, _ => 0 };
    private bool Loudnorm => _loudnorm.IsChecked == true;
    private bool IsMergeMode => _isBatchMode && _batchMerge.IsChecked == true;

    private void UpdateMergeUi()
    {
        bool merge = _batchMerge.IsChecked == true;
        if (_batchDirRow != null)
            _batchDirRow.Visibility = merge ? Visibility.Collapsed : Visibility.Visible;
        if (_mergeFileRow != null)
            _mergeFileRow.Visibility = merge ? Visibility.Visible : Visibility.Collapsed;
        if (_batchNote != null)
            _batchNote.Text = merge
                ? L.T("默认保存至指定输出目录或首个文件所在目录；编码一致时无损合并，不一致时自动转码拼接。")
                : L.T("新文件生成在指定输出目录或源文件目录。");
    }

    private void SyncMergeOutputDefault(bool force = false)
    {
        var st = AppState.Current;
        if (_batch.Count == 0)
        {
            st.AudioMergeOutput = "";
            st.AudioMergeOutputManual = false;
            if (!string.IsNullOrEmpty(_mergeOut.Text))
            {
                bool prev = _suppressEvents;
                _suppressEvents = true;
                try { _mergeOut.Text = ""; }
                finally { _suppressEvents = prev; }
            }
            return;
        }

        if (!force && st.AudioMergeOutputManual) return;

        var next = Cmd.DefaultAudioMergePath(_batch, Encoder, _batchOut.Text.Trim());
        st.AudioMergeOutput = next;
        if (!string.Equals(_mergeOut.Text, next, StringComparison.Ordinal))
        {
            bool prev = _suppressEvents;
            _suppressEvents = true;
            try { _mergeOut.Text = next; }
            finally { _suppressEvents = prev; }
        }
    }

    private void SetMode(bool batch, bool save = false)
    {
        bool changed = _isBatchMode != batch;
        _isBatchMode = batch;
        if (_singleModeBtn != null) _singleModeBtn.IsChecked = !batch;
        if (_batchModeBtn != null) _batchModeBtn.IsChecked = batch;
        if (changed && _fileHost != null)
        {
            // EntranceThemeTransition only runs when a child enters the live tree; a Collapsed
            // panel stays in the tree, so swap the active panel instead of toggling Visibility.
            _fileHost.Children.Clear();
            if ((batch ? _batchFilePanel : _singleFilePanel) is { } panel) _fileHost.Children.Add(panel);
        }
        UpdateClearTip();
        UpdateMergeUi();
        UpdateBatchUi();
        if (save)
        {
            App.Settings.AudioBatchMode = batch;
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
            else if (IsMergeMode)
            {
                _encodeBtn.Content = _batch.Count > 0
                    ? (L.IsEnglish ? $"Merge audio ({_batch.Count})" : $"合并音频 ({_batch.Count})")
                    : L.T("合并音频");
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

    private void SetInput(string path)
    {
        _in.Text = path;
        var dir = Path.GetDirectoryName(path) ?? "";
        var name = Path.GetFileNameWithoutExtension(path);
        _out.Text = Cmd.UniquePath(
            Path.Combine(dir, name + "_audio" + Cmd.AudioExtensionFor(Encoder)),
            TaskQueue.Current.GetReservedOutputPaths());
        _statusNote = "";
        UpdateSummary();
    }

    private void ClearSingleFiles()
    {
        _in.Text = "";
        _out.Text = "";
        AppState.Current.AudioInput = "";
        AppState.Current.AudioOutput = "";
        _statusNote = "";
        UpdateSummary();
    }

    /// <summary>Header clear action: clears the inputs belonging to the mode that is currently shown.</summary>
    private void ClearCurrentFiles()
    {
        if (_isBatchMode)
        {
            _statusNote = "";
            AppState.Current.AudioMergeOutput = "";
            AppState.Current.AudioMergeOutputManual = false;
            _batch.Clear();
            SyncMergeOutputDefault();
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
            : L.T("清空已填入的输入与输出路径", "Clear the input and output paths"));
    }

    private void AddBatchFiles(IEnumerable<string> files)
    {
        var list = files.Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        var filtered = list.Where(f => Pick.IsAudioFile(f) || Pick.IsMediaFile(f)).ToList();
        var candidates = filtered.Count > 0 ? filtered : list;
        var seen = new HashSet<string>(_batch, StringComparer.OrdinalIgnoreCase);
        bool added = false;
        _suppressBatchEvents = true;
        try
        {
            foreach (var f in candidates)
            {
                if (seen.Add(f))
                {
                    _batch.Add(f);
                    added = true;
                }
            }
        }
        finally { _suppressBatchEvents = false; }
        if (added)
        {
            _statusNote = "";
            SyncMergeOutputDefault();
        }
        UpdateBatchUi();
    }

    private AudioBatchRow AcquireBatchRow(string path)
    {
        var row = _batchRowPool.Count > 0 ? _batchRowPool.Pop() : new AudioBatchRow(this);
        row.Bind(path);
        return row;
    }

    private void ReleaseBatchRow(AudioBatchRow row)
    {
        row.Unbind();
        if (_batchRowPool.Count < 48) _batchRowPool.Push(row);
    }

    private sealed class AudioBatchRow : Grid
    {
        private readonly TextBlock _name;
        private string _path = "";

        public AudioBatchRow(AudioPage page)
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
        private readonly WeakReference<AudioPage> _owner;
        public BatchRowFactory(AudioPage owner) => _owner = new WeakReference<AudioPage>(owner);
        public UIElement GetElement(ElementFactoryGetArgs args) =>
            _owner.TryGetTarget(out var owner) ? owner.AcquireBatchRow(args.Data as string ?? "") : new Border();
        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            if (args.Element is AudioBatchRow row && _owner.TryGetTarget(out var owner))
                owner.ReleaseBatchRow(row);
        }
    }

    private void UpdateEncoderUi()
    {
        _custom.Visibility = Encoder == "自定义" ? Visibility.Visible : Visibility.Collapsed;
        bool usesBr = Cmd.AudioEncoderUsesBitrate(Encoder);
        _bitrate.IsEnabled = usesBr;
        _bitrate.Opacity = usesBr ? 1 : 0.45;
    }

    private void SyncOutputExtension()
    {
        var raw = Cmd.NormalizePath(_out.Text);
        if (string.IsNullOrEmpty(raw) || raw.EndsWith('\\') || raw.EndsWith('/') || Directory.Exists(raw) || Encoder == "自定义") return;
        _out.Text = Cmd.ChangeExt(raw, Cmd.AudioExtensionFor(Encoder));
    }

    private void UpdateSummary()
    {
        if (!string.IsNullOrEmpty(_statusNote))
        {
            _summary.Text = _statusNote;
            return;
        }

        var parts = new List<string>();
        if (IsMergeMode) parts.Add(L.T("合并音频"));
        parts.Add(L.T(Encoder));
        if (Cmd.AudioEncoderUsesBitrate(Encoder))
            parts.Add($"{Bitrate} kbps");
        if (SampleRate > 0)
            parts.Add($"{SampleRate} Hz");
        if (Channels == 1)
            parts.Add(L.T("单声道 (1)"));
        else if (Channels == 2)
            parts.Add(L.T("立体声 (2)"));
        if (Loudnorm)
            parts.Add("EBU R128");

        if (_isBatchMode)
            parts.Add(L.F("{0} 个文件", "{0} files", _batch.Count));
        else if (!string.IsNullOrWhiteSpace(_in.Text))
            parts.Add(Path.GetFileName(_in.Text));

        _summary.Text = string.Join(" · ", parts);
        if (_cmdPreviewCard?.Visibility == Visibility.Visible) ScheduleCommandPreview();
    }

    private void UpdateCommandPreview()
    {
        try
        {
            if (IsMergeMode)
            {
                var previewFiles = _batch.Count >= 2 ? _batch.ToArray() : new[] { "input1.mp3", "input2.mp3" };
                var (outputLossless, outputReencode) = Cmd.ResolveAudioMergeOutputs(
                    previewFiles[0], Encoder, "", _mergeOut.Text);
                var firstExt = Path.GetExtension(previewFiles[0]);
                bool sameExt = !string.IsNullOrEmpty(firstExt) &&
                               previewFiles.All(f => string.Equals(Path.GetExtension(f), firstExt, StringComparison.OrdinalIgnoreCase));
                bool forceReencode = Loudnorm || SampleRate > 0 || Channels > 0 || !sameExt;
                var mergeArgs = !forceReencode
                    ? Cmd.Concat("concat_list.txt", outputLossless)
                    : Cmd.AudioConcatReencode(previewFiles, outputReencode, Encoder, Bitrate, _custom.Text, Loudnorm, SampleRate, Channels);
                _cmdPreviewBox.Text = Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", mergeArgs);
                return;
            }

            var ext = Cmd.AudioExtensionFor(Encoder);
            var rawIn = Cmd.NormalizePath(_in.Text);
            var rawOut = Cmd.NormalizePath(_out.Text);
            string inp = _isBatchMode ? (_batch.FirstOrDefault() ?? "input.mp4") : (string.IsNullOrWhiteSpace(rawIn) ? "input.mp4" : rawIn);
            string outp = _isBatchMode
                ? Cmd.OutputIn(inp, "_audio", ext, _batchOut.Text.Trim())
                : !string.IsNullOrWhiteSpace(rawOut)
                    ? rawOut
                    : !string.IsNullOrWhiteSpace(rawIn)
                        ? Cmd.OutputIn(rawIn, "_audio", ext, "")
                        : "output" + ext;
            var args = Cmd.AudioEncode(inp, outp, Encoder, Bitrate, _custom.Text, Loudnorm, SampleRate, Channels);
            _cmdPreviewBox.Text = Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args);
        }
        catch (Exception ex) { _cmdPreviewBox.Text = ex.Message; }
    }

    private void PersistDefaults() => SchedulePersistDefaults();

    private void FlushDefaults()
    {
        if (!_defaultsDirty) return;
        _defaultsDirty = false;
        var s = App.Settings;
        s.AudioEncoder = Encoder;
        s.AudioBitrateDefault = Bitrate;
        s.AudioLoudnorm = Loudnorm;
        s.AudioSampleRate = SampleRate;
        s.AudioChannels = Channels;
        s.AudioMergeMode = _batchMerge.IsChecked == true;
        s.AudioOutputDir = _batchOut.Text.Trim();
        s.Save();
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
            if (!_isBatchMode)
                await OnEncodeAsync();
            else if (IsMergeMode)
                OnMerge(sender, e);
            else
                OnBatchEncode(sender, e);
        }
        finally
        {
            if (btn != null) btn.IsEnabled = true;
        }
    }

    private async Task OnEncodeAsync()
    {
        bool outWasBlank = string.IsNullOrWhiteSpace(_out.Text);
        bool explicitFileOut = Ui.IsExplicitFileOutputText(_out.Text);
        var expectedExt = Cmd.AudioExtensionFor(Encoder);
        if (!Ui.TryResolveAndValidateIoPaths(_in.Text, _out.Text, "_audio", expectedExt, out var input, out var output, "输入", "输出")) return;
        if (!Ui.CheckFfmpegAvailable()) return;
        if (explicitFileOut && !string.Equals(Cmd.NormalizePath(_out.Text), output, StringComparison.OrdinalIgnoreCase))
            _out.Text = output;

        if (!outWasBlank && Encoder != "自定义")
        {
            var supported = new[] { "AAC", "Opus", "MP3", "FLAC", "ALAC", "WAV" };
            var curEnc = Encoder;
            var (proceed, chosenEnc, chosenOut) = await Ui.ResolveFormatExtensionMismatchAsync(
                curEnc, expectedExt, output, supported, input, "_audio", new[] { input }, isAudioEncoder: true);
            if (!proceed) return;
            if (!string.Equals(chosenEnc, curEnc, StringComparison.OrdinalIgnoreCase))
            {
                for (int idx = 0; idx < _encoder.Items.Count; idx++)
                {
                    if (string.Equals(_encoder.Items[idx] as string, chosenEnc, StringComparison.OrdinalIgnoreCase))
                    {
                        _encoder.SelectedIndex = idx;
                        break;
                    }
                }
                _out.Text = chosenOut;
            }
            else if (!string.Equals(chosenOut, output, StringComparison.Ordinal))
            {
                output = chosenOut;
                _out.Text = chosenOut;
            }
        }
        PersistDefaults();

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
        _statusNote = L.F("已加入任务队列：{0}", "Queued: {0}", Path.GetFileName(output));
        UpdateSummary();
    }

    private void OnBatchEncode(object sender, RoutedEventArgs e)
    {
        if (_batch.Count == 0) { Ui.ShowError("列表为空"); return; }
        if (!Ui.CheckFfmpegAvailable()) return;

        var files = _batch.Where(File.Exists).ToArray();
        if (files.Length == 0) { Ui.ShowError("列表中没有有效文件"); return; }

        if (!Ui.ValidateOutputDirectory(_batchOut.Text, out var outDir)) return;
        PersistDefaults();

        var ext = Cmd.AudioExtensionFor(Encoder);
        var enc = Encoder;
        var br = Bitrate;
        var custom = _custom.Text;
        var ln = Loudnorm;
        var sr = SampleRate;
        var ch = Channels;

        var reserved = TaskQueue.Current.GetReservedOutputPaths();
        var specs = new List<QueueJobSpec>(files.Length);
        for (int i = 0; i < files.Length; i++)
        {
            var file = files[i];
            var output = Cmd.OutputIn(file, "_audio", ext, outDir, reserved);
            var args = Cmd.AudioEncode(file, output, enc, br, custom, ln, sr, ch);
            var cmdStr = Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args);
            specs.Add(new QueueJobSpec(
                $"{Path.GetFileName(file)} ({i + 1}/{files.Length})",
                async ctx =>
                {
                    var mi = await Ff.ProbeAsync(file, ctx.Token).ConfigureAwait(false);
                    ctx.ExpectedSeconds = mi?.Duration ?? 0;
                    await ctx.RunFfmpegAsync(args).ConfigureAwait(false);
                },
                FileName: Path.GetFileName(file),
                OutputPath: output,
                EngineTag: "FFmpeg",
                CommandPreview: cmdStr));
        }
        TaskQueue.Current.EnqueueRange(specs, openWindow: true);
        _statusNote = L.F("已加入批量队列：{0} 个文件", "Queued {0} audio files", files.Length);
        UpdateSummary();
    }

    private void OnMerge(object sender, RoutedEventArgs e)
    {
        var files = _batch.Where(File.Exists).ToArray();
        if (files.Length < 2) { Ui.ShowError("请至少添加两个文件（列表顺序即拼接顺序）"); return; }
        if (!Ui.CheckFfmpegAvailable()) return;

        var first = files[0];
        var enc = Encoder;
        var br = Bitrate;
        var custom = _custom.Text;
        var ln = Loudnorm;
        var sr = SampleRate;
        var ch = Channels;
        // Merge mode hides _batchDirRow; resolve relative merge paths against the first input's folder, never a hidden stale dir.
        var res = Cmd.ResolveAudioMergeOutputPair(first, enc, "", _mergeOut.Text, files, out var outputLossless, out var outputReencode,
            TaskQueue.Current.GetReservedOutputPaths());
        if (!res.Ok)
        {
            Ui.ShowOutputPathError(res, "输出文件");
            return;
        }
        _defaultsDirty = true;
        FlushDefaults();

        bool forceReencode = ln || sr > 0 || ch > 0;
        var firstExt = Path.GetExtension(first);
        bool sameExt = !string.IsNullOrEmpty(firstExt) &&
                       files.All(f => string.Equals(Path.GetExtension(f), firstExt, StringComparison.OrdinalIgnoreCase));
        var initialOutput = (forceReencode || !sameExt) ? outputReencode : outputLossless;

        TaskQueue.Current.Enqueue(
            L.T("合并音频") + $" ({files.Length})",
            async ctx =>
            {
                // Probe codecs & sample rates: lossless concat only when containers, codecs, sample rates, and channels all match and no filters are active.
                string? refCodec = null;
                int refRate = 0, refCh = 0;
                bool homogeneous = !forceReencode && sameExt;
                double totalDur = 0;

                foreach (var f in files)
                {
                    var mi = await Ff.ProbeAsync(f, ctx.Token).ConfigureAwait(false);
                    totalDur += mi?.Duration ?? 0;
                    if (!homogeneous) continue;
                    var a = mi?.Audios.FirstOrDefault();
                    if (a == null) { homogeneous = false; continue; }
                    if (refCodec == null) { refCodec = a.Codec; refRate = a.SampleRate; refCh = a.Channels; }
                    else if (!string.Equals(refCodec, a.Codec, StringComparison.OrdinalIgnoreCase) || refRate != a.SampleRate || refCh != a.Channels)
                        homogeneous = false;
                }
                ctx.ExpectedSeconds = totalDur;

                if (homogeneous)
                {
                    ctx.OutputPathChanged(outputLossless);
                    ctx.Log(L.T("编码参数一致，使用无损拼接…"));
                    var listFile = AppPaths.NewTempFile("concat", ".txt");
                    Cmd.WriteConcatList(files, listFile);
                    var args = Cmd.Concat(listFile, outputLossless);
                    ctx.CommandPreviewChanged(Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args));
                    try { await ctx.RunFfmpegAsync(args).ConfigureAwait(false); }
                    finally { try { File.Delete(listFile); } catch { } }
                }
                else
                {
                    ctx.OutputPathChanged(outputReencode);
                    ctx.Log(L.T("检测到不同音频格式或采样率，自动转码无缝拼接…"));
                    var args = Cmd.AudioConcatReencode(files, outputReencode, enc, br, custom, ln, sr, ch);
                    ctx.CommandPreviewChanged(Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args));
                    await ctx.RunFfmpegAsync(args).ConfigureAwait(false);
                }
            },
            fileName: Path.GetFileName(initialOutput),
            outputPath: initialOutput,
            engineTag: "FFmpeg",
            openWindow: true);
        _statusNote = L.T("合并任务已加入队列");
        UpdateSummary();
    }
}
