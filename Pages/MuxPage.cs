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

/// <summary>
/// Unified multi-track muxer (MP4 / MKV / MOV / WebM) + batch lossless remuxer.
/// Aligned with VideoPage / AudioPage UX: segmented Multi-track vs Batch switch, empty-state hints,
/// track reordering, virtualized batch list with resize grip, narrow-safe 2-row controls, and sticky footer bar.
/// </summary>
public sealed class MuxPage : UserControl
{
    private readonly ObservableCollection<MuxTrackItemState> _tracks = AppState.Current.MuxTracks;
    private readonly ListView _trackList = Ui.List(180);
    private TextBlock? _trackHint;

    private readonly TextBox _langBox = Ui.Text();
    private readonly TextBox _titleBox = Ui.Text();
    private readonly NumBox _delayBox = Ui.Num(0, -3600, 3600, 0.1, 96);
    private readonly CheckBox _defaultChk = Ui.Chk("设为默认轨");
    private UIElement? _trackMetaPanel;

    private readonly PathRow _outRow = new("输出");
    private readonly ComboBox _container = Ui.Combo("mp4", "mkv", "mov", "webm");
    private readonly ComboBox _fps = Ui.Combo("原样", "23.976", "24", "25", "29.97", "30", "50", "59.94", "60");
    private readonly ComboBox _dar = Ui.Combo("原样", "16:9", "4:3", "21:9", "1:1");
    private readonly CheckBox _preferMkvMerge = Ui.Chk("优先使用 MKVToolNix (mkvmerge)", true);

    private readonly ObservableCollection<string> _batch = AppState.Current.MuxBatch;
    private readonly ScrollViewer _batchScroll = new()
    {
        Height = 170,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollMode = ScrollMode.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalScrollMode = ScrollMode.Disabled,
        Padding = new Thickness(0, 2, 0, 14),
    };
    private readonly ItemsRepeater _batchRows = new() { Layout = new StackLayout { Spacing = 2 } };
    private TextBlock? _batchHint;

    private readonly ComboBox _audioPolicy = Ui.Combo("复制音频流", "转为 AAC");
    private readonly ComboBox _batchFormat = Ui.Combo(Cmd.RemuxContainers);
    private readonly PathRow _batchOut = new("输出目录", 96);

    private readonly TextBlock _summary = Ui.Hint("");
    private readonly TextBox _cmdPreviewBox = Ui.MultiText(76);
    private Border? _cmdPreviewCard;

    private bool _syncTrackEditor;
    private bool _isBatchMode;
    private string _statusNote = "";
    private ToggleButton? _muxModeBtn;
    private ToggleButton? _batchModeBtn;
    private Button? _clearBtn;
    private UIElement? _muxFilePanel;
    private UIElement? _batchFilePanel;
    private UIElement? _muxOptionsCard;
    private UIElement? _batchOptionsCard;
    private Grid? _fileHost;
    private Grid? _optionsHost;
    private Button? _startBtn;
    private bool _subscribed;

    public MuxPage()
    {
        Build();
        SubscribeEvents();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void SubscribeEvents()
    {
        if (_subscribed) return;
        _subscribed = true;
        _batch.CollectionChanged += OnBatchCollectionChanged;
        AppState.Current.MuxFilesRequested += OnExternalMuxFiles;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // The repeater subscribes to the AppState-owned ObservableCollection through ItemsSource;
        // re-attach it on load and detach it on Unloaded so a discarded page is not kept alive.
        _batchRows.ItemsSource = _batch;
        SubscribeEvents();
        UpdateMkvMergeState();
        UpdateBatchUi();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _batchRows.ItemsSource = null;
        if (!_subscribed) return;
        _subscribed = false;
        _batch.CollectionChanged -= OnBatchCollectionChanged;
        AppState.Current.MuxFilesRequested -= OnExternalMuxFiles;
    }

    private void OnExternalMuxFiles(IReadOnlyList<string> files) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_isBatchMode) AddBatchFiles(files);
        else foreach (var f in files) AddTrackByPath(f);
    });

    private void OnBatchCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateBatchUi();

    private void Build()
    {
        var st = AppState.Current;
        var s = App.Settings;

        _outRow.Text = st.MuxOutput;
        _outRow.Box.PlaceholderText = L.T("留空或自动生成在首个输入文件同目录");
        var cIdx = Array.IndexOf(new[] { "mp4", "mkv", "mov", "webm" }, st.MuxContainer);
        if (cIdx >= 0) _container.SelectedIndex = cIdx;
        // Options are restored from AppState because the page is released when navigating away.
        SelectIfPresent(_fps, st.MuxFps);
        SelectIfPresent(_dar, st.MuxDar);
        _preferMkvMerge.IsChecked = st.MuxPreferMkvMerge;
        SelectIfPresent(_audioPolicy, st.MuxBatchAudioPolicy);
        SelectIfPresent(_batchFormat, st.MuxBatchFormat);

        _trackList.SelectionMode = ListViewSelectionMode.Single;
        _trackList.SelectionChanged += (_, _) => LoadSelectedTrackMeta();

        _langBox.PlaceholderText = "chi / eng / jpn";
        _titleBox.PlaceholderText = L.T("轨道标题");

        _langBox.TextChanged += (_, _) => ApplySelectedTrackMeta();
        _titleBox.TextChanged += (_, _) => ApplySelectedTrackMeta();
        _delayBox.ValueChanged += (_, _) => ApplySelectedTrackMeta();
        _defaultChk.Checked += (_, _) => ApplySelectedTrackMeta();
        _defaultChk.Unchecked += (_, _) => ApplySelectedTrackMeta();

        // ---- Segmented Mode Switch + Clear button ----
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

        _muxModeBtn = MakeModeBtn("多轨混流");
        _batchModeBtn = MakeModeBtn("批量换封装");
        _muxModeBtn.Click += (_, _) => SetMode(false, save: true);
        _batchModeBtn.Click += (_, _) => SetMode(true, save: true);

        var modeGrid = new Grid { ColumnSpacing = 2 };
        modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Auto() });
        modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Auto() });
        Grid.SetColumn(_muxModeBtn, 0);
        Grid.SetColumn(_batchModeBtn, 1);
        modeGrid.Children.Add(_muxModeBtn);
        modeGrid.Children.Add(_batchModeBtn);

        var modeSwitch = new Border
        {
            Style = S.AppStyle("ModeSwitchBorderStyle"),
            Child = modeGrid,
        };

        _clearBtn = Ui.ClearBtn();
        _clearBtn.Click += (_, _) => ClearCurrentMode();

        // ---- Multi-track file & metadata panel ----
        var addVid = Ui.Btn("添加视频", double.NaN);
        var addAud = Ui.Btn("添加音频", double.NaN);
        var addSub = Ui.Btn("添加字幕", double.NaN);
        var upBtn = Ui.IconBtn("\uE74A", "上移", 30, 11);
        var downBtn = Ui.IconBtn("\uE74B", "下移", 30, 11);
        var delTrack = Ui.IconBtn("\uE711", "移除", 30, 11);

        addVid.Click += async (_, _) => { foreach (var f in await Pick.FilesAsync(Pick.MediaFilters)) AddTrack(f, "video"); };
        addAud.Click += async (_, _) => { foreach (var f in await Pick.FilesAsync(Pick.AudioFilters)) AddTrack(f, "audio"); };
        addSub.Click += async (_, _) => { foreach (var f in await Pick.FilesAsync(Pick.SubFilters)) AddTrack(f, "subtitle"); };
        upBtn.Click += (_, _) => MoveSelectedTrack(-1);
        downBtn.Click += (_, _) => MoveSelectedTrack(+1);
        delTrack.Click += (_, _) =>
        {
            if (_trackList.SelectedIndex >= 0 && _trackList.SelectedIndex < _tracks.Count)
            {
                _tracks.RemoveAt(_trackList.SelectedIndex);
                RefreshTrackListUi();
                UpdateSummary();
            }
        };

        var trackToolbar = Ui.Row(6,
            (Ui.Auto(), Ui.HStack(6, addVid, addAud, addSub)),
            (Ui.Star(), new Border()),
            (Ui.Auto(), Ui.HStack(2, upBtn, downBtn, delTrack)));

        var trackHint = Ui.Hint("拖入视频、音频或字幕文件，或点击上方按钮添加");
        trackHint.Margin = new Thickness(14, 12, 14, 0);
        trackHint.VerticalAlignment = VerticalAlignment.Top;
        trackHint.IsHitTestVisible = false;
        _trackHint = trackHint;

        var trackListHost = new Grid();
        trackListHost.Children.Add(_trackList);
        trackListHost.Children.Add(trackHint);
        Ui.AttachFileDrop(trackListHost, files =>
        {
            foreach (var f in files) AddTrackByPath(f);
        }, "拖放轨道文件");

        double lbl = L.IsEnglish ? 96 : 68;
        var trackMetaPanel = Ui.VStack(6,
            Ui.Row(8,
                (Ui.Px(lbl), Ui.Label("语言代码")), (Ui.Px(120), _langBox),
                (Ui.Px(12), new Border()),
                (Ui.Px(lbl), Ui.Label("轨道标题")), (Ui.Star(), _titleBox)),
            Ui.Row(8,
                (Ui.Px(lbl), Ui.Label("延迟(秒)")), (Ui.Px(120), _delayBox),
                (Ui.Px(12), new Border()),
                (Ui.Star(), _defaultChk)));
        _trackMetaPanel = trackMetaPanel;

        _muxFilePanel = Ui.VStack(8, trackToolbar, trackListHost, trackMetaPanel);

        // ---- Batch remux panel (virtualized ItemsRepeater + resize grip) ----
        _batchScroll.Content = _batchRows;
        _batchRows.ItemsSource = _batch;
        _batchRows.ItemTemplate = new BatchRowFactory(this);

        var listFrame = new Border
        {
            Style = S.AppStyle("ListSurfaceBorderStyle"),
            Child = _batchScroll,
        };
        Ui.AttachFileDrop(listFrame, AddBatchFiles, "拖放视频文件");

        var batchHint = Ui.Hint("把视频拖到这里即可加入列表，或点击右侧「添加」");
        batchHint.Margin = new Thickness(14, 12, 14, 0);
        batchHint.VerticalAlignment = VerticalAlignment.Top;
        batchHint.IsHitTestVisible = false;
        _batchHint = batchHint;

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

        var batchListHost = new Grid();
        batchListHost.Children.Add(listFrame);
        batchListHost.Children.Add(batchHint);
        var batchWithGrip = Ui.VStack(0, batchListHost, grip);

        double batchColW = L.IsEnglish ? 140 : 120;
        var bAdd = Ui.Btn("添加", double.NaN);
        bAdd.HorizontalAlignment = HorizontalAlignment.Stretch;
        bAdd.Click += async (_, _) => AddBatchFiles(await Pick.FilesAsync(Pick.MediaFilters));
        var batchCol = new StackPanel { Spacing = 6, Width = batchColW, VerticalAlignment = VerticalAlignment.Top };
        batchCol.Children.Add(bAdd);

        _batchFilePanel = Ui.Row(10, (Ui.Star(), batchWithGrip), (Ui.Px(batchColW), batchCol));

        var fileHost = Ui.EntranceChildren(new Grid(), 14);
        fileHost.Children.Add(_muxFilePanel);
        _fileHost = fileHost;

        var fileGroup = Ui.Group(
            "封装",
            fileHost,
            "可切换「多轨混流」或「批量换封装」模式；支持拖放文件。",
        Ui.HStack(8, _clearBtn, modeSwitch));

        // ---- Multi-track Output & Parameters Card (narrow-safe 2-row grid) ----
        _outRow.Box.TextChanged += (_, _) => { st.MuxOutput = _outRow.Text; _statusNote = ""; UpdateSummary(); };
        _outRow.Button.Click += async (_, _) =>
        {
            var ext = "." + (_container.SelectedItem as string ?? "mp4");
            var first = _tracks.FirstOrDefault()?.FilePath;
            var name = string.IsNullOrWhiteSpace(first) ? "muxed" : Path.GetFileNameWithoutExtension(first) + "_mux";
            var p = await Pick.SaveAsync(name, ext);
            if (p != null) _outRow.Text = p;
        };
        Ui.AttachPathRowFileDrop(_outRow, files =>
        {
            if (files.Count == 0) return;
            var target = files[0];
            _outRow.Text = target;
            var ext = Path.GetExtension(target).TrimStart('.').ToLowerInvariant();
            if (!string.IsNullOrEmpty(ext) && Cmd.RemuxContainers.Contains(ext, StringComparer.OrdinalIgnoreCase))
            {
                for (int idx = 0; idx < _container.Items.Count; idx++)
                {
                    if (string.Equals(_container.Items[idx] as string, ext, StringComparison.OrdinalIgnoreCase))
                    {
                        _container.SelectedIndex = idx;
                        break;
                    }
                }
            }
        }, "拖放输出文件");

        _container.SelectionChanged += (_, _) =>
        {
            var fmt = _container.SelectedItem as string ?? "mp4";
            st.MuxContainer = fmt;
            if (!string.IsNullOrWhiteSpace(_outRow.Text))
                _outRow.Text = Cmd.ChangeExt(_outRow.Text, "." + fmt);
            UpdateMkvMergeState();
            _statusNote = "";
            UpdateSummary();
        };
        _fps.SelectionChanged += (_, _) => { st.MuxFps = _fps.SelectedItem as string ?? "原样"; _statusNote = ""; UpdateSummary(); };
        _dar.SelectionChanged += (_, _) => { st.MuxDar = _dar.SelectedItem as string ?? "原样"; _statusNote = ""; UpdateSummary(); };
        _preferMkvMerge.Checked += (_, _) => { st.MuxPreferMkvMerge = true; _statusNote = ""; UpdateSummary(); };
        _preferMkvMerge.Unchecked += (_, _) =>
        {
            // UpdateMkvMergeState unchecks the box when mkvmerge is missing; keep the user's saved preference then.
            if (Tools.HasMkvMerge) st.MuxPreferMkvMerge = false;
            _statusNote = "";
            UpdateSummary();
        };

        var muxOptionsPanel = Ui.VStack(8,
            Ui.Row(8, (Ui.Px(lbl), Ui.Label("输出")), (Ui.Star(), _outRow)),
            Ui.Row(8,
                (Ui.Px(lbl), Ui.Label("输出格式")), (Ui.Px(110), _container),
                (Ui.Px(16), new Border()),
                (Ui.Px(36), Ui.Label("FPS")), (Ui.Px(104), _fps),
                (Ui.Px(16), new Border()),
                (Ui.Px(lbl), Ui.Label("显示比例")), (Ui.Px(104), _dar),
                (Ui.Star(), new Border())),
            Ui.Row(8, (Ui.Px(lbl), new Border()), (Ui.Star(), _preferMkvMerge)));
        _muxOptionsCard = Ui.Group("输出设置", muxOptionsPanel);

        // ---- Batch Remux Options Card ----
        _audioPolicy.SelectionChanged += (_, _) => { st.MuxBatchAudioPolicy = _audioPolicy.SelectedItem as string ?? "复制音频流"; _statusNote = ""; UpdateSummary(); };
        _batchFormat.SelectionChanged += (_, _) => { st.MuxBatchFormat = _batchFormat.SelectedItem as string ?? "mp4"; _statusNote = ""; UpdateSummary(); };
        _batchOut.Text = s.MuxOutputDir;
        _batchOut.Box.PlaceholderText = L.T("留空则输出到源文件同目录");
        _batchOut.Button.Click += async (_, _) =>
        {
            var dir = await Pick.FolderAsync();
            if (dir != null)
            {
                _batchOut.Text = dir;
                App.Settings.MuxOutputDir = dir;
                App.Settings.Save();
                UpdateSummary();
            }
        };
        _batchOut.Box.LostFocus += (_, _) =>
        {
            var v = _batchOut.Text.Trim();
            if (!string.Equals(v, App.Settings.MuxOutputDir, StringComparison.Ordinal))
            {
                App.Settings.MuxOutputDir = v;
                App.Settings.Save();
                UpdateSummary();
            }
        };
        var batchOptionsPanel = Ui.VStack(8,
            Ui.Row(8,
                (Ui.Px(lbl), Ui.Label("音频策略")), (Ui.Px(148), _audioPolicy),
                (Ui.Px(16), new Border()),
                (Ui.Px(lbl), Ui.Label("输出格式")), (Ui.Px(110), _batchFormat),
                (Ui.Star(), new Border())),
            Ui.Row(8, (Ui.Px(lbl), Ui.Label("输出目录")), (Ui.Star(), _batchOut)));
        _batchOptionsCard = Ui.Group("批量封装转换", batchOptionsPanel, "批量无损转换容器格式（MP4/MKV/MOV/WebM/TS/FLV）；可选将不兼容音频转为 AAC。");

        // ---- Whole-page drop ----
        Ui.AttachFileDrop(this, files =>
        {
            if (files.Count == 0) return;
            if (_isBatchMode) AddBatchFiles(files);
            else foreach (var f in files) AddTrackByPath(f);
        });

        // ---- Sticky Footer Bar + Collapsible Command Preview ----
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

        var startBtn = Ui.AccentBtn("开始封装", double.NaN);
        startBtn.MinWidth = 132;
        startBtn.Padding = new Thickness(16, 4, 16, 4);
        startBtn.HorizontalAlignment = HorizontalAlignment.Right;
        startBtn.Click += OnStartAction;
        _startBtn = startBtn;

        _summary.VerticalAlignment = VerticalAlignment.Center;
        _summary.TextTrimming = TextTrimming.CharacterEllipsis;
        _summary.HorizontalAlignment = HorizontalAlignment.Left;

        var actionRow = Ui.Row(10,
            (Ui.Star(), _summary),
            (Ui.Auto(), cmdToggleBtn),
            (Ui.Auto(), startBtn));
        actionRow.Margin = new Thickness(0);

        var footerBar = new Border
        {
            Style = S.AppStyle("FooterBarBorderStyle"),
            Child = Ui.VStack(0, _cmdPreviewCard, actionRow),
        };

        _optionsHost = Ui.EntranceChildren(new Grid(), 14);
        _optionsHost.Children.Add(_muxOptionsCard);
        var scroll = Ui.Page(fileGroup, _optionsHost);
        var root = new Grid { Background = S.PageBg };
        root.RowDefinitions.Add(new RowDefinition { Height = Ui.Star() });
        root.RowDefinitions.Add(new RowDefinition { Height = Ui.Auto() });
        Grid.SetRow(scroll, 0);
        Grid.SetRow(footerBar, 1);
        root.Children.Add(scroll);
        root.Children.Add(footerBar);

        Content = root;

        RefreshTrackListUi();
        UpdateMkvMergeState();
        SetMode(s.MuxBatchMode, save: false);
    }

    private void SetMode(bool batch, bool save = false)
    {
        bool changed = _isBatchMode != batch;
        _isBatchMode = batch;
        if (_muxModeBtn != null) _muxModeBtn.IsChecked = !batch;
        if (_batchModeBtn != null) _batchModeBtn.IsChecked = batch;
        if (changed)
        {
            // EntranceThemeTransition only plays when a child enters the live tree, so swap the
            // active mode panels instead of only toggling Visibility.
            if (_fileHost != null)
            {
                _fileHost.Children.Clear();
                if ((batch ? _batchFilePanel : _muxFilePanel) is { } panel) _fileHost.Children.Add(panel);
            }
            if (_optionsHost != null)
            {
                _optionsHost.Children.Clear();
                if ((batch ? _batchOptionsCard : _muxOptionsCard) is { } card) _optionsHost.Children.Add(card);
            }
        }
        UpdateClearTip();
        UpdateBatchUi();
        if (save)
        {
            App.Settings.MuxBatchMode = batch;
            App.Settings.Save();
        }
    }

    private void ClearCurrentMode()
    {
        _statusNote = "";
        if (_isBatchMode)
        {
            _batch.Clear();
            UpdateBatchUi();
        }
        else
        {
            _tracks.Clear();
            _outRow.Text = "";
            AppState.Current.MuxOutput = "";
            RefreshTrackListUi();
            UpdateSummary();
        }
    }

    private void UpdateClearTip()
    {
        if (_clearBtn == null) return;
        ToolTipService.SetToolTip(_clearBtn, _isBatchMode
            ? L.T("清空批量列表", "Clear the batch list")
            : L.T("清空已填入的轨道与输出", "Clear the tracks and output"));
    }

    private void UpdateBatchUi()
    {
        if (_batchHint != null) _batchHint.Visibility = _batch.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_batchModeBtn != null)
        {
            _batchModeBtn.Content = _batch.Count > 0
                ? (L.IsEnglish ? $"Batch remux ({_batch.Count})" : $"批量换封装 ({_batch.Count})")
                : L.T("批量换封装");
        }
        if (_startBtn != null)
        {
            if (!_isBatchMode)
            {
                _startBtn.Content = L.T("开始封装");
            }
            else
            {
                _startBtn.Content = _batch.Count > 0
                    ? (L.IsEnglish ? $"Batch remux ({_batch.Count})" : $"批量封装 ({_batch.Count})")
                    : L.T("开始批量封装");
            }
        }
        UpdateSummary();
    }

    private void UpdateMkvMergeState()
    {
        var isMkv = (_container.SelectedItem as string) == "mkv";
        _preferMkvMerge.IsEnabled = isMkv && Tools.HasMkvMerge;
        _preferMkvMerge.Opacity = _preferMkvMerge.IsEnabled ? 1 : 0.45;
        if (!Tools.HasMkvMerge) _preferMkvMerge.IsChecked = false;
    }

    private static void SelectIfPresent(ComboBox box, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        var idx = box.Items.IndexOf(value);
        if (idx >= 0) box.SelectedIndex = idx;
    }

    private void AddTrackByPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (Pick.SubFilters.Contains(ext)) AddTrack(path, "subtitle");
        else if (Pick.AudioFilters.Contains(ext)) AddTrack(path, "audio");
        else AddTrack(path, "video");
    }

    private void AddTrack(string path, string kind)
    {
        _tracks.Add(new MuxTrackItemState
        {
            FilePath = path,
            Kind = kind,
            IsDefault = _tracks.All(t => t.Kind != kind),
        });
        if (string.IsNullOrWhiteSpace(_outRow.Text))
        {
            var fmt = _container.SelectedItem as string ?? "mp4";
            _outRow.Text = Cmd.OutputIn(path, "_mux", "." + fmt, "", TaskQueue.Current.GetReservedOutputPaths());
        }
        _statusNote = "";
        RefreshTrackListUi();
        _trackList.SelectedIndex = _tracks.Count - 1;
        UpdateSummary();
    }

    private void MoveSelectedTrack(int delta)
    {
        var idx = _trackList.SelectedIndex;
        var target = idx + delta;
        if (idx < 0 || target < 0 || target >= _tracks.Count) return;
        _tracks.Move(idx, target);
        RefreshTrackListUi();
        _trackList.SelectedIndex = target;
        UpdateSummary();
    }

    private void RefreshTrackListUi()
    {
        var sel = _trackList.SelectedIndex;
        _trackList.Items.Clear();
        foreach (var t in _tracks)
            _trackList.Items.Add(t.DisplayName);
        if (sel >= 0 && sel < _trackList.Items.Count) _trackList.SelectedIndex = sel;
        if (_trackHint != null) _trackHint.Visibility = _tracks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LoadSelectedTrackMeta();
    }

    private void LoadSelectedTrackMeta()
    {
        bool hasSelection = _trackList.SelectedIndex >= 0 && _trackList.SelectedIndex < _tracks.Count;
        if (_trackMetaPanel != null) _trackMetaPanel.Opacity = hasSelection ? 1 : 0.45;
        _langBox.IsEnabled = hasSelection;
        _titleBox.IsEnabled = hasSelection;
        _delayBox.IsEnabled = hasSelection;
        _defaultChk.IsEnabled = hasSelection;

        _syncTrackEditor = true;
        if (hasSelection)
        {
            var t = _tracks[_trackList.SelectedIndex];
            _langBox.Text = t.Language;
            _titleBox.Text = t.Title;
            _delayBox.Value = t.DelaySeconds;
            _defaultChk.IsChecked = t.IsDefault;
        }
        else
        {
            _langBox.Text = "";
            _titleBox.Text = "";
            _delayBox.Value = 0;
            _defaultChk.IsChecked = false;
        }
        _syncTrackEditor = false;
    }

    private void ApplySelectedTrackMeta()
    {
        if (_syncTrackEditor || _trackList.SelectedIndex < 0 || _trackList.SelectedIndex >= _tracks.Count) return;
        var idx = _trackList.SelectedIndex;
        var t = _tracks[idx];
        t.Language = _langBox.Text.Trim();
        t.Title = _titleBox.Text.Trim();
        t.DelaySeconds = Ui.Val(_delayBox);
        t.IsDefault = _defaultChk.IsChecked == true;
        _trackList.Items[idx] = t.DisplayName;
        _trackList.SelectedIndex = idx;
        UpdateSummary();
    }

    private void AddBatchFiles(IEnumerable<string> files)
    {
        var list = files.Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        var mediaOnly = list.Where(Pick.IsMediaFile).ToList();
        var candidates = mediaOnly.Count > 0 ? mediaOnly : list;
        bool added = false;
        foreach (var f in candidates)
        {
            if (_batch.Any(b => string.Equals(b, f, StringComparison.OrdinalIgnoreCase))) continue;
            _batch.Add(f);
            added = true;
        }
        if (added) _statusNote = "";
        UpdateBatchUi();
    }

    private UIElement CreateBatchRow(string path)
    {
        var row = new Grid { ColumnSpacing = 8, Height = 34, Padding = new Thickness(12, 0, 8, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var name = Ui.Label(Path.GetFileName(path));
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(name, path);

        var del = Ui.IconBtn("\uE711", "移除", 24, 10);
        del.Click += (_, _) => _batch.Remove(path);

        Grid.SetColumn(name, 0);
        Grid.SetColumn(del, 1);
        row.Children.Add(name);
        row.Children.Add(del);
        return row;
    }

    private sealed class BatchRowFactory : IElementFactory
    {
        // Hold the page weakly: the repeater can outlive the page through its ItemTemplate,
        // and a strong owner reference would keep the page and its native tree alive.
        private readonly WeakReference<MuxPage> _owner;
        public BatchRowFactory(MuxPage owner) => _owner = new WeakReference<MuxPage>(owner);
        public UIElement GetElement(ElementFactoryGetArgs args) =>
            _owner.TryGetTarget(out var owner) ? owner.CreateBatchRow(args.Data as string ?? "") : new Border();
        public void RecycleElement(ElementFactoryRecycleArgs args) { }
    }

    private void UpdateSummary()
    {
        if (!string.IsNullOrEmpty(_statusNote))
        {
            _summary.Text = _statusNote;
            if (_cmdPreviewCard?.Visibility == Visibility.Visible) UpdateCommandPreview();
            return;
        }

        if (_isBatchMode)
        {
            var fmt = _batchFormat.SelectedItem as string ?? "mp4";
            var audio = L.T(_audioPolicy.SelectedItem as string ?? "复制音频流");
            _summary.Text = L.F("批量 {0} 个文件 · .{1} · {2}", "Batch: {0} files · .{1} · {2}", _batch.Count, fmt, audio);
        }
        else
        {
            var fmt = _container.SelectedItem as string ?? "mp4";
            bool useMkvMerge = fmt == "mkv" && _preferMkvMerge.IsChecked == true && Tools.HasMkvMerge;
            var engine = useMkvMerge ? "mkvmerge" : "FFmpeg";
            _summary.Text = L.F("[{0}] {1} 条轨道 · .{2}", "[{0}] {1} tracks · .{2}", engine, _tracks.Count, fmt);
        }
        if (_cmdPreviewCard?.Visibility == Visibility.Visible) UpdateCommandPreview();
    }

    private void UpdateCommandPreview()
    {
        try
        {
            if (_isBatchMode)
            {
                var file = _batch.FirstOrDefault() ?? "input.mkv";
                var fmt = _batchFormat.SelectedItem as string ?? "mp4";
                var outp = Cmd.OutputIn(file, "_" + fmt, "." + fmt, _batchOut.Text.Trim());
                var args = Cmd.Convert(file, outp, fmt, _audioPolicy.SelectedIndex == 1, 160, App.Settings.Threads);
                _cmdPreviewBox.Text = Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args);
            }
            else
            {
                var fmt = _container.SelectedItem as string ?? "mp4";
                var rawOut = Cmd.NormalizePath(_outRow.Text);
                var outp = !string.IsNullOrWhiteSpace(rawOut)
                    ? rawOut
                    : _tracks.Count > 0
                        ? Cmd.OutputIn(_tracks[0].FilePath, "_mux", "." + fmt, "")
                        : "output." + fmt;
                var inputs = _tracks.Count > 0
                    ? _tracks.Select(t => t.ToInput()).ToList()
                    : new List<MuxTrackInput> { new("video.mp4", "video"), new("audio.m4a", "audio") };
                bool useMkvMerge = fmt == "mkv" && _preferMkvMerge.IsChecked == true && Tools.HasMkvMerge;
                if (useMkvMerge)
                {
                    var args = Cmd.MkvMergeTracks(inputs, outp, _fps.SelectedItem as string, _dar.SelectedItem as string);
                    _cmdPreviewBox.Text = Runner.FormatCommandLine(Tools.MkvMerge, args);
                }
                else
                {
                    var args = Cmd.MuxTracks(inputs, outp, fmt, _fps.SelectedItem as string, _dar.SelectedItem as string);
                    _cmdPreviewBox.Text = Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args);
                }
            }
        }
        catch (Exception ex) { _cmdPreviewBox.Text = ex.Message; }
    }

    private async void OnStartAction(object sender, RoutedEventArgs e)
    {
        if (_isBatchMode) OnBatchRemux();
        else await OnMuxAsync();
    }

    private async Task OnMuxAsync()
    {
        if (_tracks.Count == 0) { Ui.ShowError("请至少添加一条视频或音频轨道"); return; }

        var container = _container.SelectedItem as string ?? "mp4";
        foreach (var tr in _tracks)
        {
            if (!File.Exists(tr.FilePath))
            {
                Ui.ShowError(L.F("文件不存在：{0}", "File not found: {0}", tr.FilePath));
                return;
            }
        }
        bool outWasBlank = string.IsNullOrWhiteSpace(_outRow.Text);
        bool explicitFileOut = Ui.IsExplicitFileOutputText(_outRow.Text);
        var avoidInputs = _tracks.Select(t => t.FilePath).ToArray();
        var outRes = Cmd.ResolveOutputFile(_outRow.Text, _tracks[0].FilePath, "_mux", "." + container, avoidInputs,
            TaskQueue.Current.GetReservedOutputPaths());
        if (!outRes.Ok)
        {
            Ui.ShowOutputPathError(outRes, "输出");
            return;
        }
        var output = outRes.Path;
        if (explicitFileOut && !string.Equals(Cmd.NormalizePath(_outRow.Text), output, StringComparison.OrdinalIgnoreCase))
            _outRow.Text = output;

        if (!outWasBlank)
        {
            var supported = new[] { "mp4", "mkv", "mov", "webm" };
            var (proceed, chosenFmt, chosenOut) = await Ui.ResolveFormatExtensionMismatchAsync(
                container, "." + container, output, supported, _tracks[0].FilePath, "_mux", avoidInputs);
            if (!proceed) return;
            if (!string.Equals(chosenFmt, container, StringComparison.OrdinalIgnoreCase))
            {
                container = chosenFmt;
                for (int idx = 0; idx < _container.Items.Count; idx++)
                {
                    if (string.Equals(_container.Items[idx] as string, chosenFmt, StringComparison.OrdinalIgnoreCase))
                    {
                        _container.SelectedIndex = idx;
                        break;
                    }
                }
                _outRow.Text = chosenOut;
            }
            else if (!string.Equals(chosenOut, output, StringComparison.Ordinal))
            {
                output = chosenOut;
                _outRow.Text = chosenOut;
            }
        }

        bool useMkvMerge = container == "mkv" && _preferMkvMerge.IsChecked == true && Tools.HasMkvMerge;
        if (!useMkvMerge && !Ui.CheckFfmpegAvailable()) return;

        var inputs = _tracks.Select(t => t.ToInput()).ToList();
        var fps = _fps.SelectedItem as string;
        var dar = _dar.SelectedItem as string;

        if (useMkvMerge)
        {
            var args = Cmd.MkvMergeTracks(inputs, output, fps, dar);
            TaskQueue.Current.Enqueue(
                L.T("封装") + " (mkvmerge) · " + Path.GetFileName(output),
                async ctx => await ctx.RunExternalAsync(Tools.MkvMerge, args).ConfigureAwait(false),
                outputPath: output,
                engineTag: "MKVToolNix",
                commandPreview: Runner.FormatCommandLine(Tools.MkvMerge, args),
                openWindow: true);
        }
        else
        {
            var args = Cmd.MuxTracks(inputs, output, container, fps, dar);
            TaskQueue.Current.Enqueue(
                L.T("封装") + " · " + Path.GetFileName(output),
                async ctx =>
                {
                    var first = inputs.FirstOrDefault(t => t.Kind == "video")?.FilePath ?? inputs[0].FilePath;
                    var mi = await Ff.ProbeAsync(first, ctx.Token).ConfigureAwait(false);
                    ctx.ExpectedSeconds = mi?.Duration ?? 0;
                    await ctx.RunFfmpegAsync(args).ConfigureAwait(false);
                },
                outputPath: output,
                engineTag: "FFmpeg",
                commandPreview: Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args),
                openWindow: true);
        }
        _statusNote = L.T("封装任务已加入队列");
        UpdateSummary();
    }

    private void OnBatchRemux()
    {
        if (_batch.Count == 0) { Ui.ShowError("列表为空"); return; }
        if (!Ui.CheckFfmpegAvailable()) return;

        var files = _batch.Where(File.Exists).ToArray();
        if (files.Length == 0) { Ui.ShowError("列表中没有有效文件"); return; }

        if (!Ui.ValidateOutputDirectory(_batchOut.Text, out var outDir)) return;

        var format = _batchFormat.SelectedItem as string ?? "mp4";
        var toAac = _audioPolicy.SelectedIndex == 1;
        App.Settings.MuxOutputDir = outDir;
        App.Settings.Save();

        var reserved = TaskQueue.Current.GetReservedOutputPaths();
        var specs = new List<QueueJobSpec>(files.Length);
        for (int i = 0; i < files.Length; i++)
        {
            var file = files[i];
            var output = Cmd.OutputIn(file, "_" + format, "." + format, outDir, reserved);
            var args = Cmd.Convert(file, output, format, toAac, 160, App.Settings.Threads);
            specs.Add(new QueueJobSpec(
                $"{Path.GetFileName(file)} → .{format} ({i + 1}/{files.Length})",
                async ctx =>
                {
                    var mi = await Ff.ProbeAsync(file, ctx.Token).ConfigureAwait(false);
                    ctx.ExpectedSeconds = mi?.Duration ?? 0;
                    await ctx.RunFfmpegAsync(args).ConfigureAwait(false);
                },
                OutputPath: output,
                EngineTag: "FFmpeg",
                CommandPreview: Runner.FormatCommandLine(Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg", args)));
        }
        TaskQueue.Current.EnqueueRange(specs, openWindow: true);
        _statusNote = L.F("已加入批量封装队列：{0} 个文件", "Queued {0} remux jobs", files.Length);
        UpdateSummary();
    }
}
