using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace MarukoToolbox.Pages;

/// <summary>视频压制页：使用进程内 libhb（HandBrake 引擎），不启动任何外部程序。</summary>
public sealed class VideoPage : UserControl
{
    private readonly PathRow _in = new("视频");
    private readonly PathRow _out = new("输出");
    private readonly PathRow _sub = new("字幕");

    private readonly ComboBox _encoder = MakeCompatCombo(HbCatalog.EncoderLabels);
    private readonly ComboBox _speed = Ui.Combo(HbCatalog.Speeds);
    private readonly ComboBox _container = MakeCompatCombo(HbCatalog.Containers);
    private readonly ComboBox _fpsMode = Ui.Combo("常用帧率", "整数帧率", "分数帧率");
    private readonly ComboBox _fps = Ui.Combo(HbCatalog.FpsModes);
    private readonly Core.NumBox _fpsNum = Ui.Num(30, 1, 480, 1, 154);
    private readonly Core.NumBox _fpsNumA = Ui.Num(24000, 1, 100000, 1, 80);
    private readonly Core.NumBox _fpsNumB = Ui.Num(1001, 1, 10001, 1, 72);
    private readonly CheckBox _keepFps = Ui.Chk("保持原帧率");
    private readonly ComboBox _audioMode = Ui.Combo(HbCatalog.AudioModes);
    private readonly ComboBox _subMode = Ui.Combo(HbCatalog.SubtitleModes);

    // 码率控制：一个下拉决定“质量 / 平均码率 / 2Pass”，同一位置只显示一个数值输入框。
    private readonly ComboBox _rateMode = Ui.Combo("CRF", "平均码率（kbps）", "2Pass 双遍");
    private readonly TextBlock _rateLabel = Ui.Label("CRF");
    private readonly TextBlock _summary = Ui.Hint("");

    private readonly NumBox _quality = Ui.Num(24, 0, 63, 1);
    private readonly NumBox _bitrate = Ui.Num(2500, 100, 200_000, 100);
    private readonly Grid _rateValueHost = new();

    private readonly NumBox _width = Ui.Num(0, 2, 20_000, 2, 128);
    private readonly NumBox _height = Ui.Num(0, 2, 20_000, 2, 128);
    private readonly NumBox _start = Ui.Num(0, 0, 10_000_000);
    private readonly NumBox _frames = Ui.Num(0, 0, 100_000_000);
    private readonly CheckBox _keep = Ui.Chk("保持原分辨率", true);
    private readonly CheckBox _lockRatio = Ui.Chk("保持比例", true);

    private double _srcRatio;
    private double _lockedRatio;
    private bool _syncResolution;
    private bool _syncCompat;
    private ComboBoxItem? _lastValidEncoder;
    private ComboBoxItem? _lastValidContainer;
    private readonly TextBlock _info = Ui.Hint("");

    private string SelectedEncoderLabel => (_encoder.SelectedItem as ComboBoxItem)?.Tag as string ?? HbCatalog.EncoderLabels[0];
    private string SelectedContainer => (_container.SelectedItem as ComboBoxItem)?.Tag as string ?? "mp4";

    private readonly ObservableCollection<string> _batch = new();
    private readonly ScrollViewer _batchScroll = new()
    {
        Height = BatchH,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollMode = ScrollMode.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalScrollMode = ScrollMode.Disabled,
        Padding = new Thickness(0, 2, 0, 16),
    };

    // ItemsRepeater + StackLayout is virtualized: only visible rows are materialized,
    // so a long batch queue does not create one container per file.
    private const double BatchH = 126;
    private readonly ItemsRepeater _batchRows = new() { Layout = new StackLayout { Spacing = 2 } };
    private readonly CheckBox _batchSub = Ui.Chk("内嵌字幕", true);
    private readonly PathRow _batchOut = new("输出目录");
    private TextBlock? _batchHint;
    private string _batchOutDir = "";
    private bool _isBatchMode;
    private ToggleButton? _singleModeBtn;
    private ToggleButton? _batchModeBtn;
    private UIElement? _singleFilePanel;
    private UIElement? _batchFilePanel;
    private Button? _singleClearBtn;
    private Button? _encodeBtn;

    private HbTitle? _title;
    private int _scanVersion;

    public VideoPage()
    {
        try
        {
            Build();
        }
        catch (Exception ex)
        {
            App.Trace("VideoPage ctor failed: " + ex);
            throw;
        }
    }

    private void Build()
    {
        App.Trace("VideoPage: build start");
        var s = App.Settings;

        _quality.Value = Math.Round(s.HbQuality);
        _bitrate.Value = s.HbBitrate;
        _width.Value = s.Width;
        _height.Value = s.Height;
        _keep.IsChecked = s.KeepResolution;
        _lockRatio.IsChecked = s.LockAspect;
        _start.Value = s.StartFrame;
        _frames.Value = s.FrameCount;

        SelectCompatItem(_encoder, s.HbEncoder);
        SelectItem(_speed, HbCatalog.Speeds, s.HbSpeed);
        SelectCompatItem(_container, s.HbContainer);
        if (HbCatalog.GetCompatibility(SelectedEncoderLabel, SelectedContainer) == HbCompatibility.Unsupported)
        {
            SelectCompatItem(_container, HbCatalog.PreferredContainerFor(SelectedEncoderLabel));
        }
        RefreshCompatibility();
        SelectItem(_fpsMode, new[] { "常用帧率", "整数帧率", "分数帧率" }, s.HbFpsMode);
        if (double.TryParse(s.HbFps, out var savedFps))
        {
            _fpsNum.Value = savedFps;
            if (savedFps == Math.Floor(savedFps)) SelectItem(_fps, HbCatalog.FpsModes, savedFps.ToString("0"));
        }
        _keepFps.IsChecked = s.HbFps == "保持原帧率";
        SelectItem(_audioMode, HbCatalog.AudioModes, s.HbAudioMode);
        SelectItem(_subMode, HbCatalog.SubtitleModes, s.HbSubtitleMode);
        _rateMode.SelectedIndex = s.HbMode switch
        {
            "bitrate" => 1,
            "twopass" => 2,
            _ => 0,
        };

        _rateValueHost.Children.Add(_quality);
        _rateValueHost.Children.Add(_bitrate);
        _rateValueHost.Width = 120;
        _rateValueHost.HorizontalAlignment = HorizontalAlignment.Left;

        _rateMode.SelectionChanged += (_, _) => UpdateRateMode();
        _encoder.SelectionChanged += OnEncoderSelectionChanged;
        _container.SelectionChanged += OnContainerSelectionChanged;
        _quality.ValueChanged += (_, _) => UpdateSummary();
        _bitrate.ValueChanged += (_, _) => UpdateSummary();
        _audioMode.SelectionChanged += (_, _) => UpdateSummary();
        _width.ValueChanged += (_, _) => { SyncResolution(true); if (_lockRatio.IsChecked != true) UpdateLockLabel(); };
        _height.ValueChanged += (_, _) => { SyncResolution(false); if (_lockRatio.IsChecked != true) UpdateLockLabel(); };
        _lockRatio.Checked += (_, _) => { _lockedRatio = EffectiveRatio(); App.Settings.LockAspect = true; App.Settings.Save(); UpdateLockLabel(); };
        _lockRatio.Unchecked += (_, _) => { App.Settings.LockAspect = false; App.Settings.Save(); UpdateLockLabel(); };
        _keep.Checked += (_, _) => UpdateKeepResolution();
        _keep.Unchecked += (_, _) => UpdateKeepResolution();
        UpdateRateMode();
        UpdateKeepResolution();
        if (_lockRatio.IsChecked == true) _lockedRatio = EffectiveRatio();
        UpdateLockLabel();

        _in.Button.Click += OnPickVideo;
        _out.Button.Click += OnPickOut;
        _sub.Button.Click += OnPickSub;
        _sub.Box.PlaceholderText = Core.L.T("可选：外挂字幕 .ass / .srt / .ssa");
        _sub.Box.DoubleTapped += (_, _) => _sub.Text = "";
        _batchSub.IsChecked = s.EmbedSubBatch;
        _batchOut.Text = s.OutputDir ?? "";
        _batchOut.Box.PlaceholderText = Core.L.T("留空则输出到源文件同目录");
        _batchOut.Button.Click += async (_, _) =>
        {
            var dir = await Pick.FolderAsync();
            if (dir != null) _batchOut.Text = dir;
        };

        _batchScroll.Content = _batchRows;
        _batchRows.ItemsSource = _batch;
        _batchRows.ItemTemplate = new BatchRowFactory(this);
        _batch.CollectionChanged += (_, _) => UpdateBatchUi();
        var listFrame = new Border
        {
            Background = S.ListBg,
            BorderBrush = S.GroupBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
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

        // 所有行共用同一套列模板（88 + 232 + 20 + 56 + 剩余），因此每个标签/控件都落在同一条基线上。
        double Lbl = Core.L.IsEnglish ? 104 : 76;
        const double Ctl = 288, Gap = 20;
        double Sub = Core.L.IsEnglish ? 84 : 56;

        Grid RowAB(string? labelA, FrameworkElement ctlA, FrameworkElement? labelB, FrameworkElement? ctlB, FrameworkElement? tail)
        {
            var g = new Grid { ColumnSpacing = 8 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Px(Lbl) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Px(Ctl) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Px(Gap) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Px(Sub) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
            AddCell(g, 0, Ui.Label(labelA ?? ""));
            if (ctlA is NumBox) ctlA.HorizontalAlignment = HorizontalAlignment.Left;
            AddCell(g, 1, ctlA);
            if (labelB != null) AddCell(g, 3, labelB);
            if (ctlB != null)
            {
                // 右侧控件不要拉满整行：固定一个舒服的宽度并左对齐（提示文字不设宽，交给列）
                ctlB.HorizontalAlignment = HorizontalAlignment.Left;
                if (ctlB is not TextBlock && double.IsNaN(ctlB.Width)) ctlB.Width = 150;
                AddCell(g, 4, ctlB);
            }
            if (tail != null)
            {
                if (ctlB != null)
                {
                    // 值 + 提示并排：值固定 120，提示吃掉剩余宽度
                    g.ColumnDefinitions[4].Width = Ui.Px(160);
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
                    tail.Margin = new Thickness(12, 0, 0, 0);
                    AddCell(g, 5, tail);
                }
                else
                {
                    // 没有次级数值框时，提示直接落在次级标签那一列，和“速度 / 帧率”标签左对齐。
                    AddCell(g, 3, tail);
                    Grid.SetColumnSpan(tail, 2);
                }
            }
            return g;
        }

        var encode = Ui.Btn("开始压制", double.NaN);
        encode.MinWidth = 132;
        encode.Padding = new Thickness(16, 4, 16, 4);
        encode.HorizontalAlignment = HorizontalAlignment.Right;
        encode.Click += OnStartAction;
        _encodeBtn = encode;

        // ── 文件（单文件 / 批量处理模式切换） ─────────────────
        ToggleButton MakeModeBtn(string text) => new()
        {
            Content = Core.L.T(text),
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
        AddCell(modeGrid, 0, _singleModeBtn);
        AddCell(modeGrid, 1, _batchModeBtn);

        var modeSwitch = new Border
        {
            Background = S.PageBg,
            BorderBrush = S.GroupBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(2),
            Child = modeGrid,
        };

        _singleClearBtn = Ui.Btn("清空", double.NaN);
        _singleClearBtn.MinWidth = 0;
        _singleClearBtn.Height = 32;
        _singleClearBtn.MinHeight = 32;
        _singleClearBtn.Padding = new Thickness(12, 0, 12, 0);
        _singleClearBtn.CornerRadius = new CornerRadius(6);
        _singleClearBtn.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(_singleClearBtn, Core.L.T("清空已填入的视频、输出与字幕路径", "Clear the video, output, and subtitle paths"));
        _singleClearBtn.Click += (_, _) => ClearSingleFiles();

        var fileRows = new StackPanel { Spacing = 5 };
        fileRows.Children.Add(Ui.Row(8, (Ui.Px(Lbl), Ui.Label("视频")), (Ui.Star(), _in)));
        fileRows.Children.Add(Ui.Row(8, (Ui.Px(Lbl), Ui.Label("输出")), (Ui.Star(), _out)));
        fileRows.Children.Add(Ui.Row(8, (Ui.Px(Lbl), Ui.Label("字幕")), (Ui.Star(), _sub)));
        _singleFilePanel = fileRows;

        // ── 视频编码 ──────────────────────────────────────────
        var videoRows = new StackPanel { Spacing = 6 };
        videoRows.Children.Add(RowAB("编码器", _encoder, Ui.Label("速度"), _speed, null));
        var fracPanel = Ui.HStack(4, _fpsNumA, Ui.Label("/"), _fpsNumB);
        var fpsHost = new Grid();
        fpsHost.Children.Add(_fps);
        fpsHost.Children.Add(_fpsNum);
        fpsHost.Children.Add(fracPanel);
        void ApplyFpsMode()
        {
            var keep = _keepFps.IsChecked == true;
            var mode = _fpsMode.SelectedItem as string ?? "常用帧率";
            _fps.Visibility = mode == "常用帧率" ? Visibility.Visible : Visibility.Collapsed;
            _fpsNum.Visibility = mode == "整数帧率" ? Visibility.Visible : Visibility.Collapsed;
            fracPanel.Visibility = mode == "分数帧率" ? Visibility.Visible : Visibility.Collapsed;
            fpsHost.HorizontalAlignment = HorizontalAlignment.Left;

            _fpsMode.IsEnabled = !keep;
            _fpsMode.Opacity = keep ? 0.45 : 1;
            foreach (var valueControl in new Control[] { _fps, _fpsNum, _fpsNumA, _fpsNumB })
            {
                valueControl.IsEnabled = !keep;
                valueControl.Opacity = keep ? 0.45 : 1;
            }
        }
        _fpsMode.SelectionChanged += (_, _) => ApplyFpsMode();
        _keepFps.Checked += (_, _) => ApplyFpsMode();
        _keepFps.Unchecked += (_, _) => ApplyFpsMode();
        _fpsMode.Width = Core.L.IsEnglish ? 152 : 128;
        _fps.Width = Core.L.IsEnglish ? 130 : 154;
        ApplyFpsMode();

        videoRows.Children.Add(Ui.Row(8,
            (Ui.Px(Lbl), Ui.Label("容器")), (Ui.Px(Ctl), _container),
            (Ui.Star(), Ui.Label(""))));

        videoRows.Children.Add(RowAB("帧率", Ui.HStack(6, _fpsMode, fpsHost), null, null, Ui.HStack(0, _keepFps)));

        // 分辨率一行：宽 × 高 [保持比例] [保持原分辨率]，勾了“保持原分辨率”后三者一起变灰。
        // 两个勾选框落在“次级标签”列（与“速度 / 帧率”标签同一竖线），和大表单列对齐。
        videoRows.Children.Add(RowAB("分辨率", MakeResolutionHost(), null, null, Ui.HStack(14, _lockRatio, _keep)));
        videoRows.Children.Add(RowAB("码率控制", _rateMode, _rateLabel, _rateValueHost, null));

        // ── 音频 / 范围 / 字幕 ────────────────────────────────
        var audioRows = new StackPanel { Spacing = 6 };
        audioRows.Children.Add(RowAB("音频处理", _audioMode, null, null,
            Ui.HStack(10, Ui.Info("只有选择「压制音频 (AAC)」时才重新编码；编码码率在「音频」页设置。"),
                MakeAudioLink())));

        var rangeRows = new StackPanel { Spacing = 6 };
        rangeRows.Children.Add(RowAB("起始帧", _start, Ui.Label("编码帧数"),
            Ui.HStack(8, _frames, Ui.Info("起始帧 0 表示从片头开始；编码帧数 0 表示一直编到结尾。")), null));
        rangeRows.Children.Add(Ui.Row(8,
            (Ui.Px(Lbl), Ui.Label("字幕")), (Ui.Px(232), _subMode),
            (Ui.Px(24), Ui.Info("单文件模式下外挂字幕在「文件 → 字幕」选择；批量模式下勾选「内嵌字幕」会自动使用同名外挂字幕；软字幕需要 mkv 容器。")),
            (Ui.Star(), Ui.Label(""))));

        _summary.VerticalAlignment = VerticalAlignment.Center;
        _summary.TextTrimming = TextTrimming.CharacterEllipsis;
        _summary.HorizontalAlignment = HorizontalAlignment.Left;
        _info.VerticalAlignment = VerticalAlignment.Center;

        if (!HbCore.Available) _summary.Text = Core.L.T("缺少编码引擎文件 hb.dll，请把它放到程序目录后重新打开本程序。");

        var actionRow = new Grid { ColumnSpacing = 12 };
        actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Auto() });
        Grid.SetColumn(_summary, 0);
        Grid.SetColumn(encode, 1);
        actionRow.Children.Add(_summary);
        actionRow.Children.Add(encode);

        var footerBar = new Border
        {
            Background = S.GroupBg,
            BorderBrush = S.GroupBorder,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(22, 10, 22, 10),
            Child = actionRow,
        };

        // ── 批量文件列表（合并进顶部「文件」卡片） ────────────
        double batchColW = Core.L.IsEnglish ? 152 : 132;
        var batchCol = new StackPanel { Spacing = 6, Width = batchColW, VerticalAlignment = VerticalAlignment.Top };

        Button Pill(string text, double height = Ui.CtlH)
        {
            var b = Ui.Btn(text);
            b.Width = double.NaN;
            b.MinWidth = 0;
            b.Height = height;
            b.MinHeight = height;
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            return b;
        }

        var addBtn = Pill("添加");
        addBtn.Click += async (_, _) =>
        {
            var files = await Pick.FilesAsync(Pick.MediaFilters);
            AddBatchFiles(files);
        };

        var clearBtn = Pill("清空");
        clearBtn.Click += (_, _) => { _batch.Clear(); RebuildBatchItems(); };
        if (Environment.GetCommandLineArgs().Contains("--clickclear"))
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                await Task.Delay(1200);
                clearBtn.ClearValue(FrameworkElement.TagProperty);
                _batch.Clear(); RebuildBatchItems();
            });
        }

        batchCol.Children.Add(addBtn);
        batchCol.Children.Add(clearBtn);

        _batchSub.Height = Ui.CtlH;
        _batchSub.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(_batchSub, Core.L.T("批量压制时自动匹配与视频同名的 .ass / .srt / .ssa 字幕（嵌入方式跟随下方「范围与字幕 → 字幕」设置）。"));
        batchCol.Children.Add(_batchSub);

        // 列表为空时在框里显示一句提示，省得第一次用看不出这里能放东西。
        var listHost = new Grid();
        var listHint = Ui.Hint("把视频拖到这里即可加入列表，或点击右侧「添加」");
        listHint.Margin = new Thickness(14, 12, 14, 0);
        listHint.VerticalAlignment = VerticalAlignment.Top;
        listHint.IsHitTestVisible = false;
        _batchHint = listHint;
        listHost.Children.Add(listFrame);
        listHost.Children.Add(listHint);

        // A slim grip under the list: drag it to make the list taller/shorter (min 126).
        var gripBar = new Border { Height = 4, Width = 36, CornerRadius = new CornerRadius(2), Background = S.GroupBorder, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var grip = new Border { Height = 14, Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)), Child = gripBar };
        ToolTipService.SetToolTip(grip, Core.L.T("上下拖动调整列表高度"));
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

        // Grip overlays the bottom edge of the list, so it costs no extra vertical space
        // (a separate row made the whole page overflow and show a scrollbar at startup).
        grip.VerticalAlignment = VerticalAlignment.Bottom;
        grip.HorizontalAlignment = HorizontalAlignment.Stretch;
        grip.Margin = new Thickness(0, 0, 0, 2);
        listHost.Children.Add(grip);

        var batchGrid = new Grid { ColumnSpacing = 10 };
        batchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        batchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Px(batchColW) });
        Grid.SetColumn(listHost, 0);
        Grid.SetColumn(batchCol, 1);
        batchGrid.Children.Add(listHost);
        batchGrid.Children.Add(batchCol);

        _batchOut.ColumnSpacing = 10;
        _batchOut.Margin = new Thickness(0, 8, 0, 0);
        _batchOut.Button.Width = batchColW;

        var batchPanel = new StackPanel { Spacing = 0 };
        batchPanel.Children.Add(batchGrid);
        batchPanel.Children.Add(_batchOut);
        _batchFilePanel = batchPanel;

        var fileHost = new Grid();
        fileHost.Children.Add(_singleFilePanel);
        fileHost.Children.Add(_batchFilePanel);

        var fileGroup = Ui.Group("文件", fileHost, "选择要压制的视频；可切换「单文件」或「批量处理」模式。", Ui.HStack(8, _singleClearBtn, modeSwitch));
        var videoGroup = Ui.Group("视频编码", videoRows,
            "速度：越慢压缩率越高、体积越小；NVENC 显卡可走硬件编码，快很多。\n" +
            "码率控制三选一：\n" +
            "· CRF（恒定质量）：数值越小越清晰，x264/x265 常用 18–28，AV1 常用 20–35。\n" +
            "· 平均码率：按目标 kbps 编码，适合压到指定体积。\n" +
            "· 2Pass 双遍：先分析再编码两遍，码率更准，耗时约翻倍。");
        var audioGroup = Ui.Group("音频", audioRows);
        var rangeGroup = Ui.Group("范围与字幕", rangeRows);

        var scroll = Ui.Page(fileGroup, videoGroup, audioGroup, rangeGroup);
        var root = new Grid { Background = S.PageBg };
        root.RowDefinitions.Add(new RowDefinition { Height = Ui.Star() });
        root.RowDefinitions.Add(new RowDefinition { Height = Ui.Auto() });
        Grid.SetRow(scroll, 0);
        Grid.SetRow(footerBar, 1);
        root.Children.Add(scroll);
        root.Children.Add(footerBar);

        Content = root;
        SetMode(s.VideoBatchMode, save: false);
        UpdateBatchUi();
        App.Trace("VideoPage: content set");
    }

    private void SetMode(bool batch, bool save = false)
    {
        _isBatchMode = batch;
        if (_singleModeBtn != null) _singleModeBtn.IsChecked = !batch;
        if (_batchModeBtn != null) _batchModeBtn.IsChecked = batch;
        if (_singleFilePanel != null) _singleFilePanel.Visibility = batch ? Visibility.Collapsed : Visibility.Visible;
        if (_batchFilePanel != null) _batchFilePanel.Visibility = batch ? Visibility.Visible : Visibility.Collapsed;
        if (_singleClearBtn != null) _singleClearBtn.Visibility = batch ? Visibility.Collapsed : Visibility.Visible;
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
        UpdateBatchModeLabel();
        UpdateActionButtonLabel();
        UpdateSummary();
    }

    private void UpdateBatchModeLabel()
    {
        if (_batchModeBtn is null) return;
        _batchModeBtn.Content = _batch.Count > 0
            ? (Core.L.IsEnglish ? $"Batch ({_batch.Count})" : $"批量处理 ({_batch.Count})")
            : Core.L.T("批量处理");
    }

    private void UpdateActionButtonLabel()
    {
        if (_encodeBtn is null) return;
        if (!_isBatchMode)
        {
            _encodeBtn.Content = Core.L.T("开始压制");
            return;
        }
        _encodeBtn.Content = _batch.Count > 0
            ? (Core.L.IsEnglish ? $"Batch encode ({_batch.Count})" : $"批量压制 ({_batch.Count})")
            : Core.L.T("批量压制");
    }

    /// <summary>Batch rows carry their own ✕ button, so the list needs no selection work.</summary>
    /// <summary>Adds files to the batch list, skipping blanks and duplicates.</summary>
    private void AddBatchFiles(IEnumerable<string> files)
    {
        var changed = false;
        foreach (var f in files)
        {
            if (string.IsNullOrWhiteSpace(f)) continue;
            if (_batch.Any(b => string.Equals(b, f, StringComparison.OrdinalIgnoreCase))) continue;
            _batch.Add(f);
            changed = true;
        }
        if (changed) RebuildBatchItems();
    }

    private string FpsTextForSpec()
    {
        if (_keepFps.IsChecked == true) return "保持原帧率";
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        switch (_fpsMode.SelectedItem as string)
        {
            case "整数帧率": return _fpsNum.Value.ToString("0.###", culture);
            case "分数帧率": return $"{_fpsNumA.Value:0}/{_fpsNumB.Value:0}";
            default: return _fps.SelectedItem as string ?? "30";
        }
    }

    /// <summary>ItemsRepeater materializes rows itself, so this only refreshes batch UI state.</summary>
    private void RebuildBatchItems() => UpdateBatchUi();

    private void RemoveBatchItem(string path) => _batch.Remove(path);

    private UIElement CreateBatchRow(string path)
    {
        var row = new Grid { ColumnSpacing = 8, VerticalAlignment = VerticalAlignment.Center, Height = 36, Padding = new Thickness(16, 0, 12, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var name = Ui.Label(Path.GetFileName(path));
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(name, path);

        var del = Ui.Btn("✕", 28);
        del.MinWidth = 28;
        del.Height = 28;
        del.MinHeight = 28;
        del.Padding = new Thickness(0);
        del.Click += (_, _) => RemoveBatchItem(path);

        Grid.SetColumn(name, 0);
        Grid.SetColumn(del, 1);
        row.Children.Add(name);
        row.Children.Add(del);
        return row;
    }

    /// <summary>Virtualization hook: called per visible row instead of building every row up front.</summary>
    private sealed class BatchRowFactory : IElementFactory
    {
        private readonly VideoPage _owner;
        public BatchRowFactory(VideoPage owner) => _owner = owner;
        public UIElement GetElement(ElementFactoryGetArgs args) =>
            _owner.CreateBatchRow(args.Data as string ?? string.Empty);
        public void RecycleElement(ElementFactoryRecycleArgs args) { }
    }

    private static void AddCell(Grid grid, int column, FrameworkElement element)
    {
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private static ComboBox MakeCompatCombo(IReadOnlyList<string> values)
    {
        var cb = new ComboBox
        {
            FontSize = S.FontSize,
            FontFamily = S.UiFont,
            MinWidth = 0,
            Height = Ui.CtlH,
            MinHeight = Ui.CtlH,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var v in values)
        {
            cb.Items.Add(new ComboBoxItem
            {
                Tag = v,
                Content = Core.L.T(v),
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
        if (_syncCompat) return;
        if (_encoder.SelectedItem is ComboBoxItem item &&
            item.Tag is string encLabel &&
            HbCatalog.GetCompatibility(encLabel, SelectedContainer) == HbCompatibility.Unsupported)
        {
            _syncCompat = true;
            try { _encoder.SelectedItem = _lastValidEncoder; }
            finally { _syncCompat = false; }
            return;
        }
        _lastValidEncoder = _encoder.SelectedItem as ComboBoxItem;
        RefreshCompatibility();
        UpdateSummary();
    }

    private void OnContainerSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncCompat) return;
        if (_container.SelectedItem is ComboBoxItem item &&
            item.Tag is string container &&
            HbCatalog.GetCompatibility(SelectedEncoderLabel, container) == HbCompatibility.Unsupported)
        {
            _syncCompat = true;
            try { _container.SelectedItem = _lastValidContainer; }
            finally { _syncCompat = false; }
            return;
        }
        _lastValidContainer = _container.SelectedItem as ComboBoxItem;
        RefreshCompatibility();
        UpdateSummary();
    }

    private void RefreshCompatibility()
    {
        _syncCompat = true;
        try
        {
            var curEnc = SelectedEncoderLabel;
            var curContainer = SelectedContainer;

            foreach (var obj in _encoder.Items)
            {
                if (obj is not ComboBoxItem item || item.Tag is not string encLabel) continue;
                var level = HbCatalog.GetCompatibility(encLabel, curContainer);
                var tip = HbCatalog.CompatibilityTip(encLabel, curContainer, forContainerOption: false);
                ApplyCompatItemState(_encoder, item, encLabel, level, tip);
            }

            foreach (var obj in _container.Items)
            {
                if (obj is not ComboBoxItem item || item.Tag is not string container) continue;
                var level = HbCatalog.GetCompatibility(curEnc, container);
                var tip = HbCatalog.CompatibilityTip(curEnc, container, forContainerOption: true);
                ApplyCompatItemState(_container, item, container, level, tip);
            }

            if (HbCatalog.GetCompatibility(curEnc, curContainer) == HbCompatibility.Warning)
            {
                var activeTip = HbCatalog.CompatibilityTip(curEnc, curContainer, forContainerOption: false);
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
        finally
        {
            _syncCompat = false;
        }
    }

    private static void ApplyCompatItemState(ComboBox owner, ComboBoxItem item, string rawLabel, HbCompatibility level, string? tooltip)
    {
        // Keep IsEnabled = true so WinUI 3 continues raising hover ToolTips; selection is blocked in SelectionChanged.
        item.IsEnabled = true;
        item.Opacity = level == HbCompatibility.Unsupported ? 0.45 : 1.0;

        var displayText = level == HbCompatibility.Warning ? $"{Core.L.T(rawLabel)} ⚠" : Core.L.T(rawLabel);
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

    private static void SelectItem(ComboBox box, IReadOnlyList<string> items, string? value)
    {
        var idx = 0;
        for (int i = 0; i < items.Count; i++)
        {
            if (string.Equals(items[i], value, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
        }
        box.SelectedIndex = Math.Min(idx, Math.Max(0, box.Items.Count - 1));
    }

    private static Button MakeAudioLink()
    {
        var link = new Button
        {
            Content = Core.L.T("音频参数"),
            Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Foreground = S.Accent,
        };
        link.Click += (_, _) => App.Window?.SelectTab(1);
        return link;
    }

    private string ModeName => _rateMode.SelectedIndex switch
    {
        1 => "bitrate",
        2 => "twopass",
        _ => "quality",
    };

    private void UpdateSummary()
    {
        if (!HbCore.Available) return;
        var enc = SelectedEncoderLabel;
        var rate = ModeName switch
        {
            "quality" => $"CRF {Ui.Val(_quality):0.##}",
            _ => $"目标码率 {Ui.IVal(_bitrate)} kbps",
        };
        var container = SelectedContainer;
        var audio = _audioMode.SelectedItem as string ?? "复制音频流";
        var prefix = _isBatchMode
            ? (_batch.Count > 0
                ? (Core.L.IsEnglish ? $"Batch: {_batch.Count} files · " : $"批量 {_batch.Count} 个文件　·　")
                : (Core.L.IsEnglish ? "Batch mode · " : "批量模式　·　"))
            : "";
        _summary.Text = $"{prefix}{Core.L.T(enc)}　·　{Core.L.T(rate)}　·　{container}　·　{Core.L.T(audio)}";
    }

    private void UpdateRateMode()
    {
        _quality.Visibility = ModeName == "quality" ? Visibility.Visible : Visibility.Collapsed;
        _bitrate.Visibility = ModeName == "quality" ? Visibility.Collapsed : Visibility.Visible;

        switch (ModeName)
        {
            case "bitrate":
                _rateLabel.Text = "目标码率";

                break;
            case "twopass":
                _rateLabel.Text = "目标码率";

                break;
            default:
                _rateLabel.Text = "CRF";

                break;
        }
        UpdateSummary();
    }


    /// <summary>Keeps 宽/高 in the source aspect ratio while 保持比例 is on (like the chain link in Premiere).</summary>
    private void SyncResolution(bool fromWidth)
    {
        if (_syncResolution || _lockRatio.IsChecked != true) return;
        // The ratio must stay the one from when the lock was enabled (or from the loaded file);
        // deriving it from the two boxes would make the update a no-op while typing.
        if (_lockedRatio <= 0.01) _lockedRatio = _srcRatio > 0.01 ? _srcRatio : (_height.Value > 0 ? _width.Value / _height.Value : 16.0 / 9);
        var ratio = _lockedRatio > 0.01 ? _lockedRatio : EffectiveRatio();
        _syncResolution = true;
        try
        {
            static double Even(double v) => Math.Max(2, Math.Round(v / 2) * 2);
            if (fromWidth) _height.Value = Even(Ui.Val(_width) / ratio);
            else _width.Value = Even(Ui.Val(_height) * ratio);
        }
        finally { _syncResolution = false; }
    }

    /// <summary>Source ratio when a file is loaded, otherwise the ratio currently typed in the two boxes.</summary>
    private double EffectiveRatio()
    {
        if (_srcRatio > 0.01) return _srcRatio;
        var w = Ui.Val(_width);
        var h = Ui.Val(_height);
        return w > 0 && h > 0 ? w / h : 16.0 / 9;
    }

    /// <summary>The checkbox itself shows the locked ratio, e.g. 保持比例（16:9）.</summary>
    private void UpdateLockLabel()
    {
        var ratio = _lockRatio.IsChecked == true && _lockedRatio > 0.01 ? _lockedRatio : EffectiveRatio();
        _lockRatio.Content = Core.L.IsEnglish
            ? $"Lock ratio ({RatioText(ratio)})"
            : $"保持比例（{RatioText(ratio)}）";
    }

    /// <summary>Turns a pixel ratio into the smallest integer pair that fits (16:9, 4:3, 21:9...).</summary>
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

    /// <summary>Keep-resolution greys out the width/height boxes instead of leaving them editable.</summary>
    private void UpdateKeepResolution()
    {
        var keep = _keep.IsChecked == true;
        _width.IsEnabled = !keep;
        _height.IsEnabled = !keep;
        // 不用 IsEnabled：禁用态会让 CheckBox 整块变成灰色圆角底，视觉上太重。
        _lockRatio.IsHitTestVisible = !keep;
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
        if (string.IsNullOrWhiteSpace(_in.Text)) { Ui.ShowError("请先选择视频"); return; }
        var ext = "." + SelectedContainer;
        var name = Path.GetFileNameWithoutExtension(_in.Text) + "_hb";
        var p = await Pick.SaveAsync(name, ext);
        if (p != null) _out.Text = p;
    }

    private async void OnPickSub(object sender, RoutedEventArgs e)
    {
        var p = await Pick.FileAsync(Pick.SubFilters);
        if (p != null) _sub.Text = p;
    }

    private void SetInput(string path)
    {
        _in.Text = path;
        var dir = Path.GetDirectoryName(path) ?? "";
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = "." + SelectedContainer;
        _out.Text = Cmd.UniquePath(Path.Combine(dir, name + "_hb" + ext));
        _ = LoadInfoAsync(path);
    }


    /// <summary>宽 × 高 用两等分列铺满控件列，右边缘才能和上下几行对齐。</summary>
    private FrameworkElement MakeResolutionHost()
    {
        var g = new Grid { ColumnSpacing = 6 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _width.Width = double.NaN;
        _height.Width = double.NaN;
        _width.HorizontalAlignment = HorizontalAlignment.Stretch;
        _height.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(_width, 0);
        Grid.SetColumn(_height, 2);
        var times = Ui.Label("×");
        Grid.SetColumn(times, 1);
        g.Children.Add(_width);
        g.Children.Add(times);
        g.Children.Add(_height);
        return g;
    }
    private void ClearSingleFiles()
    {
        _scanVersion++;
        _in.Text = "";
        _out.Text = "";
        _sub.Text = "";
        _title = null;
        _srcRatio = 0;
        _info.Text = "";
        if (_lockRatio.IsChecked == true) _lockedRatio = EffectiveRatio();
        UpdateLockLabel();
    }

    private async Task LoadInfoAsync(string path)
    {
        var version = ++_scanVersion;
        _info.Text = "读取媒体信息…";
        try
        {
            var titles = await HbCore.ScanAsync(path, null, System.Threading.CancellationToken.None);
            if (version != _scanVersion) return;

            _title = titles.OrderByDescending(t => t.Seconds).FirstOrDefault();
            if (_title is null) { _info.Text = "无法读取媒体信息（libhb 没有返回标题）"; return; }
            _info.Text = _title.Summary;


            // 默认把源视频的分辨率填在框里，方便直接看到原始尺寸。
            _srcRatio = _title.Height > 0 ? (double)_title.Width / _title.Height : 0;
            if (_title.Width > 0 && _title.Height > 0)
            {
                _syncResolution = true;
                _width.Value = _title.Width;
                _height.Value = _title.Height;
                _syncResolution = false;
            }
        }
        catch (Exception ex)
        {
            if (version != _scanVersion) return;
            _info.Text = "读取媒体信息失败：" + ex.Message;
        }
    }

    private HbSpec BuildSpec(string input, string output, string? subtitle, HbTitle? title)
    {
        var spec = new HbSpec
        {
            Input = input,
            Output = output,
            TitleIndex = title?.Index ?? 1,
            Encoder = HbCatalog.EncoderByName(SelectedEncoderLabel)?.Name ?? "x264",
            Speed = _speed.SelectedItem as string ?? "medium",
            Quality = Ui.Val(_quality) > 0 ? Math.Round(Ui.Val(_quality)) : 24,
            Bitrate = ModeName == "quality" ? 0 : Math.Max(1, Ui.IVal(_bitrate)),
            MultiPass = ModeName == "twopass",
            Turbo = false,
            Container = SelectedContainer,
            Width = Ui.IVal(_width),
            Height = Ui.IVal(_height),
            KeepResolution = _keep.IsChecked == true,
            FpsText = _keepFps.IsChecked == true
                ? "保持原帧率"
                : ((_fpsMode.SelectedItem as string) == "整数帧率"
                    ? _fpsNum.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
                    : (_fps.SelectedItem as string ?? "30")),
            AudioMode = Math.Clamp(_audioMode.SelectedIndex, 0, 2),
            AudioBitrate = App.Settings.HbAudioBitrate,
            SubtitleMode = _subMode.SelectedIndex switch
            {
                1 => "soft",
                2 => "burn",
                _ => "none",
            },
            SubtitleFile = string.IsNullOrWhiteSpace(subtitle) ? null : subtitle,
            StartFrame = Ui.IVal(_start),
            FrameCount = Ui.IVal(_frames),
        };

        if (title != null)
        {
            foreach (var sub in title.Subs) spec.SourceSubs.Add(sub);
        }
        return spec;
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
                await RunBatchAsync();
            else
                await RunSingleEncodeAsync();
        }
        finally
        {
            if (btn != null) btn.IsEnabled = true;
        }
    }

    private async Task RunSingleEncodeAsync()
    {
        try
        {
            if (!HbCore.Available) { Ui.ShowError(HbCore.UnavailableReason); return; }
            if (Ui.WarnIfInvalid(_in.Text, "视频")) return;
            if (!File.Exists(_in.Text)) { Ui.ShowError("找不到输入文件：" + _in.Text); return; }
            if (Ui.WarnIfInvalid(_out.Text, "输出文件")) return;
            if (string.Equals(Path.GetFullPath(_in.Text), Path.GetFullPath(_out.Text), StringComparison.OrdinalIgnoreCase))
            {
                Ui.ShowError("输出文件不能与输入文件相同");
                return;
            }

            await SanitizeForContainerAsync();

            Persist();
            App.Trace("encode: start");
            var title = _title ?? (await HbCore.ScanAsync(_in.Text, null, System.Threading.CancellationToken.None))
                .OrderByDescending(t => t.Seconds).FirstOrDefault();
            var spec = BuildSpec(_in.Text, _out.Text, _sub.Text, title);
            App.Trace($"encode: spec encoder={spec.Encoder} title={spec.TitleIndex} q={spec.Quality} br={spec.Bitrate} mp={spec.MultiPass} container={spec.Container} keep={spec.KeepResolution} audio={spec.AudioMode} sub={spec.SubtitleMode}");

            double frames = EstimateFrames(title);
            var ok = await Job.RunAsync("压制视频", async ctx =>
            {
                ctx.ExpectedFrames = frames;
                ctx.ExpectedSeconds = title?.Seconds ?? 0;
                await ctx.RunHandBrakeAsync(spec);
            }, Path.GetFileName(spec.Input));
            App.Trace("encode: finished ok=" + ok);
            if (ok) _info.Text = "压制完成：" + spec.Output;
        }
        catch (Exception ex)
        {
            App.Trace("encode: exception " + ex.GetType().Name);
            await Ui.ShowDialog("压制失败", ex.Message);
        }
    }

    /// <summary>Soft subtitles and some codecs need Matroska; switch the container instead of failing.</summary>
    private async Task SanitizeForContainerAsync()
    {
        var container = SelectedContainer;
        var needsMkv = _subMode.SelectedIndex == 1 || _subMode.SelectedIndex == 2;
        if (needsMkv && container != "mkv")
        {
            SelectCompatItem(_container, "mkv");
            await Ui.ShowDialog("已自动改为 mkv", "内嵌字幕（软字幕/烧录）需要 mkv 容器，已把容器切换为 mkv。");
            return;
        }
        if (HbCatalog.GetCompatibility(SelectedEncoderLabel, container) == HbCompatibility.Unsupported)
        {
            SelectCompatItem(_container, "mkv");
            await Ui.ShowDialog("已自动改为 mkv", $"当前编码器 {SelectedEncoderLabel} 与容器 {container} 不兼容，已把容器切换为 mkv。");
        }
    }

    /// <summary>
    /// 批量压制：一个文件一个窗口，成功后关窗再开下一个；失败就停在那个窗口上。
    /// </summary>
    private async Task RunBatchAsync()
    {
        try
        {
            if (!HbCore.Available) { Ui.ShowError(HbCore.UnavailableReason); return; }
            if (_batch.Count == 0) { Ui.ShowError("批量列表是空的：先把视频拖进列表，或点「添加」。"); return; }

            await SanitizeForContainerAsync();

            _batchOutDir = _batchOut.Text.Trim();
            Persist();

            var files = _batch.Where(File.Exists).ToArray();
            if (files.Length == 0) { Ui.ShowError("列表里的文件都不存在或已被移动。"); return; }

            var format = SelectedContainer;
            // Snapshot every UI value before the body runs on a worker thread.
            var embedSub = _batchSub.IsChecked == true;
            // 每个文件都是独立窗口，标题里的（i/总数）由我们自己拼，避免失败时后缀错位。
            Job.BeginQueue(1);

            int done = 0;
            var failed = new List<string>();

            for (int i = 0; i < files.Length; i++)
            {
                var file = files[i];
                var output = Cmd.OutputIn(file, "_hb", "." + format, _batchOutDir);
                string? subtitle = null;
                if (embedSub)
                {
                    foreach (var ext in new[] { ".ass", ".srt", ".ssa" })
                    {
                        var candidate = Path.Combine(Path.GetDirectoryName(file) ?? "", Path.GetFileNameWithoutExtension(file) + ext);
                        if (File.Exists(candidate)) { subtitle = candidate; break; }
                    }
                }

                var title = (await HbCore.ScanAsync(file, null, System.Threading.CancellationToken.None))
                    .OrderByDescending(t => t.Seconds).FirstOrDefault();
                // BuildSpec reads the combo boxes, so it has to run on the UI thread.
                var specTcs = new System.Threading.Tasks.TaskCompletionSource<HbSpec>();
                DispatcherQueue.TryEnqueue(() =>
                {
                    try { specTcs.SetResult(BuildSpec(file, output, subtitle, title)); }
                    catch (Exception ex) { specTcs.SetException(ex); }
                });
                var spec = await specTcs.Task;
                spec.Container = format;
                var frames = EstimateFrames(title);
                var index = i + 1;

                var ok = await Job.RunAsync(
                    Path.GetFileName(file) + $"（{index}/{files.Length}）",
                    async ctx =>
                    {
                        ctx.ExpectedFrames = frames;
                        ctx.Log($"=== [{index}/{files.Length}] {Path.GetFileName(file)}");
                        var retries = Math.Max(0, App.Settings.BatchRetryCount);
                        for (int attempt = 0; ; attempt++)
                        {
                            try
                            {
                                await ctx.RunHandBrakeAsync(spec);
                                return;
                            }
                            catch (Exception ex) when (attempt < retries && !ctx.Token.IsCancellationRequested)
                            {
                                ctx.Log($"第 {attempt + 1}/{retries} 次重试：{ex.Message}");
                            }
                        }
                    },
                    null,   // 标题已带（i/总数），不要再让 Job 追加后缀
                    // 最后一个成功就保留窗口，让用户看到“全部完成”。
                    autoCloseOnSuccess: index < files.Length);

                if (!ok) { failed.Add(Path.GetFileName(file)); }
                done++;
            }

            _info.Text = failed.Count == 0
                ? $"批量压制完成：{done} 个文件"
                : $"完成 {done} / {files.Length}，失败 {failed.Count} 个：{string.Join("、", failed)}";

        }
        catch (Exception ex)
        {
            App.Trace("batch encode: exception " + ex);
            await Ui.ShowDialog("批量压制失败", ex.Message);
        }
    }

    private static double EstimateFrames(HbTitle? title)
    {
        if (title is null || title.Seconds <= 0) return 0;
        var fps = title.Fps > 0 ? title.Fps : 25;
        return Math.Round(title.Seconds * fps);
    }

    private void Persist()
    {
        var s = App.Settings;
        s.HbEncoder = SelectedEncoderLabel;
        s.HbSpeed = _speed.SelectedItem as string ?? "medium";
        s.HbMode = ModeName;
        s.HbQuality = Math.Round(Ui.Val(_quality));
        s.HbBitrate = Ui.IVal(_bitrate);
        s.HbContainer = SelectedContainer;
        s.HbFpsMode = _fpsMode.SelectedItem as string ?? "常用帧率";
        s.HbFps = _keepFps.IsChecked == true
            ? "保持原帧率"
            : ((_fpsMode.SelectedItem as string) == "整数帧率"
                ? _fpsNum.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
                : (_fps.SelectedItem as string ?? "30"));
        s.HbAudioMode = _audioMode.SelectedItem as string ?? HbCatalog.AudioModes[0];
        s.HbAudioBitrate = App.Settings.HbAudioBitrate;
        s.HbSubtitleMode = _subMode.SelectedItem as string ?? HbCatalog.SubtitleModes[0];
        s.Width = Ui.IVal(_width);
        s.Height = Ui.IVal(_height);
        s.KeepResolution = _keep.IsChecked == true;
        s.StartFrame = Ui.IVal(_start);
        s.FrameCount = Ui.IVal(_frames);
        s.VideoBatchMode = _isBatchMode;
        s.OutputDir = _batchOut.Text.Trim();
        s.EmbedSubBatch = _batchSub.IsChecked == true;
        s.BatchFormat = SelectedContainer;
        s.Save();
    }
}
