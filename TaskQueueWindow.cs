using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MarukoToolbox.Core;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace MarukoToolbox;

/// <summary>
/// On-demand popup window for encoding &amp; batch tasks.
/// Stays completely out of the main window when idle; opens automatically when tasks start.
/// Adapts between a sleek single-task progress view and a unified multi-task batch queue view.
/// </summary>
public sealed class TaskQueueWindow : Window
{
    private const int SingleLogicalWidth = 640;
    private const int SingleLogicalHeight = 440;
    private const int MultiLogicalWidth = 720;
    private const int MultiLogicalHeight = 560;
    private const int MinLogicalWidth = 500;
    private const int MinLogicalHeight = 340;
    private const int MaxLogBlocks = 300;

    private static readonly Regex ZeroErrors = new(
        @"\b(0\s+(decoder\s+|encoder\s+)?errors?|errors?\s*[:=]\s*0)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly MainWindow _owner;
    private readonly Grid _root = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Grid _titleBar = new() { Height = 34, Padding = new Thickness(12, 0, 0, 0), Background = new SolidColorBrush(Colors.Transparent) };
    private readonly TextBlock _titleText = Ui.Tabular(new TextBlock
    {
        FontFamily = S.UiFont,
        FontSize = 12,
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
    });

    // ---- Single-task view controls ----
    private readonly StackPanel _singleHeader = new() { Spacing = 8, Padding = new Thickness(20, 10, 20, 10) };
    private readonly TextBlock _singleTitle = new()
    {
        FontFamily = S.UiFont,
        FontSize = 14,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Border _singleBadge;
    private readonly TextBlock _singleBadgeText;
    private readonly TextBlock _singleStatus = Ui.Hint("");
    private readonly ProgressBar _singleBar = new() { Minimum = 0, Maximum = 1, Height = 6 };
    private readonly TextBlock _singleStats = Ui.Hint("");
    private readonly TextBlock _singleError = new()
    {
        FontFamily = S.UiFont,
        Style = S.AppStyle("ErrorTextStyle"),
        Visibility = Visibility.Collapsed,
        IsTextSelectionEnabled = true,
    };
    private readonly Grid _singleFooter = new() { Padding = new Thickness(20, 6, 20, 16), ColumnSpacing = 8 };
    private readonly Button _singleCopyCmdBtn = Ui.Btn("复制命令", 88);
    private readonly Button _singleOpenLogBtn = Ui.Btn("打开日志", 88);
    private readonly Button _singleOpenDirBtn = Ui.Btn("打开目录", 88);
    private readonly Button _singlePauseBtn = Ui.Btn("暂停", 76);
    private readonly Button _singleRetryBtn = Ui.Btn("重试", 76);
    private readonly Button _singleCancelBtn = Ui.Btn("取消", 76);
    private readonly Button _singleCloseBtn = Ui.AccentBtn("关闭", 84);

    // ---- Multi-task queue view controls ----
    private readonly StackPanel _multiHeader = new() { Spacing = 8, Padding = new Thickness(20, 10, 20, 10), Visibility = Visibility.Collapsed };
    private readonly TextBlock _multiSummary = Ui.Tabular(new TextBlock
    {
        FontFamily = S.UiFont,
        FontSize = 13,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    });
    private readonly Button _cancelAllBtn = Ui.Btn("取消全部", 88);
    private readonly Button _clearDoneBtn = Ui.Btn("清空已完成", 96);
    private readonly ProgressBar _multiBar = new() { Minimum = 0, Maximum = 1, Height = 5 };

    private readonly Grid _multiQueueHost = new() { Padding = new Thickness(20, 0, 20, 10), Visibility = Visibility.Collapsed };
    // Virtualized queue list: the repeater realizes only the rows that fit the viewport (plus its
    // buffer) and rebinds recycled rows, so a large batch does not create one UI tree per file.
    private readonly ItemsRepeater _queueRepeater = new() { Layout = new StackLayout { Spacing = 0 } };
    private readonly ScrollViewer _queueScroll = new()
    {
        Height = 178,
        Padding = new Thickness(2),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollMode = ScrollMode.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalScrollMode = ScrollMode.Disabled,
    };
    private readonly Border _queueSurface = new()
    {
        Style = S.AppStyle("ListSurfaceBorderStyle"),
        Padding = new Thickness(2),
    };

    private readonly Grid _multiLogHeader = new() { Padding = new Thickness(0, 0, 0, 6), ColumnSpacing = 8, Visibility = Visibility.Collapsed };
    private readonly TextBlock _logHeaderText = Ui.Label("实时日志", 0, true);
    private readonly Button _multiCopyCmdBtn = Ui.Btn("复制命令", 88);
    private readonly Button _multiOpenLogBtn = Ui.Btn("打开日志", 88);

    private readonly Grid _multiFooter = new() { Padding = new Thickness(20, 6, 20, 16), Visibility = Visibility.Collapsed };
    private Grid? _headerHost;
    private Grid? _footerHost;
    private Grid? _logContainer;
    private bool _modeLayoutReady;
    private bool _modeLayoutMulti;
    private readonly Button _multiCloseBtn = Ui.AccentBtn("关闭", 84);

    // ---- Shared colored live log view ----
    private readonly ListView _logListView = new()
    {
        Style = S.AppStyle("SurfaceListViewStyle"),
        SelectionMode = ListViewSelectionMode.None,
        IsItemClickEnabled = false,
        Padding = new Thickness(6, 4, 6, 4),
    };

    // ---- State & subscriptions ----
    private readonly HashSet<QueueRow> _realizedRows = new();
    private readonly Stack<QueueRow> _queueRowPool = new();
    private QueueRowFactory? _queueRowFactory;
    private readonly object _pendingLogGate = new();
    private readonly List<string> _pendingLogs = new();
    private readonly Queue<int> _logBlockLineCounts = new();
    private int _totalLogLines;
    private DispatcherQueueTimer? _logFlushTimer;
    private int _logTimerWake;

    private QueueItem? _singleBoundItem;
    private QueueItem? _logSubscribedItem;
    private ScrollViewer? _logScrollViewer;
    private bool _logScrollToEndPending;
    private bool _logFollowTail = true;
    private int _singleSyncQueued;
    private bool _userPinnedLog;
    private bool _isMultiMode;
    private bool _sizedOnce;
    private bool _sizedForMulti;
    private bool _closing;
    private bool _closed;
    private bool _forceClosing;
    private bool _confirmingClose;
    private bool _closeAfterStop;
    private int _modeSyncQueued;
    private IntPtr _hwnd;

    public TaskQueueWindow(MainWindow owner)
    {
        _owner = owner;
        Title = L.T("任务队列");
        _titleText.Text = L.T("任务队列");

        _singleBadgeText = Ui.Tabular(new TextBlock
        {
            Text = "FFmpeg",
            FontFamily = S.UiFont,
            FontSize = 11.5,
            Style = S.AppStyle("HintTextStyle"),
        });
        _singleBadge = new Border
        {
            Style = S.AppStyle("BadgeBorderStyle"),
            Child = _singleBadgeText,
            VerticalAlignment = VerticalAlignment.Center,
        };

        BuildLayout();
        Content = _root;

        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(_titleBar);
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
        }
        catch (Exception ex) { App.Trace("TaskQueueWindow: mica/titlebar failed " + ex.Message); }

        try
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(icoPath)) AppWindow.SetIcon(icoPath);
        }
        catch { }

        ApplyTheme();

        _logFlushTimer = DispatcherQueue.CreateTimer();
        _logFlushTimer.Interval = TimeSpan.FromMilliseconds(100);
        _logFlushTimer.Tick += OnLogFlushTick;
        _logListView.PointerWheelChanged += OnLogListPointerWheelChanged;
        // Not started here: the 100 ms timer is armed on demand when a log line arrives and stopped
        // again once the pending batch is drained, so an idle window does no periodic UI work.

        TaskQueue.Current.Items.CollectionChanged += OnQueueItemsChanged;
        TaskQueue.Current.SummaryChanged += OnQueueSummaryChanged;
        AppWindow.Closing += OnAppWindowClosing;
        Closed += OnWindowClosed;
        Activated += OnWindowActivated;

        SyncModeAndContent(focusItem: TaskQueue.Current.SelectedItem ?? TaskQueue.Current.Items.FirstOrDefault());
        InitializeWindowBounds();
    }

    private void BuildLayout()
    {
        // Custom title bar
        var titleIcon = new Image { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app-44.png");
            if (File.Exists(iconPath)) titleIcon.Source = new BitmapImage(new Uri(iconPath));
        }
        catch { }

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(titleIcon);
        titleStack.Children.Add(_titleText);
        _titleBar.Children.Add(titleStack);

        // ---- Single-task header ----
        _singleStatus.VerticalAlignment = VerticalAlignment.Center;
        _singleStats.TextTrimming = TextTrimming.CharacterEllipsis;
        var singleTopRow = new Grid { ColumnSpacing = 8 };
        singleTopRow.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        singleTopRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        singleTopRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_singleTitle, 0);
        Grid.SetColumn(_singleBadge, 1);
        Grid.SetColumn(_singleStatus, 2);
        singleTopRow.Children.Add(_singleTitle);
        singleTopRow.Children.Add(_singleBadge);
        singleTopRow.Children.Add(_singleStatus);

        _singleHeader.Children.Add(singleTopRow);
        _singleHeader.Children.Add(_singleBar);
        _singleHeader.Children.Add(_singleStats);
        _singleHeader.Children.Add(_singleError);

        // ---- Single-task footer ----
        _singleCopyCmdBtn.Click += (_, _) => CopyCommand(_singleCopyCmdBtn, _singleBoundItem);
        _singleOpenLogBtn.Click += (_, _) => OpenLog(_singleBoundItem);
        _singleOpenDirBtn.Click += (_, _) => { if (_singleBoundItem != null) Runner.RevealInExplorer(_singleBoundItem.OutputPath); };
        _singlePauseBtn.Click += (_, _) => { if (_singleBoundItem != null) TaskQueue.Current.TogglePause(_singleBoundItem); };
        _singleRetryBtn.Click += (_, _) => { if (_singleBoundItem != null) TaskQueue.Current.RetryItem(_singleBoundItem); };
        _singleCancelBtn.Click += (_, _) => { if (_singleBoundItem != null) TaskQueue.Current.CancelItem(_singleBoundItem); };
        _singleCloseBtn.Click += (_, _) => RequestClose();

        _singleFooter.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _singleFooter.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        _singleFooter.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var singleLeftBtns = Ui.HStack(6, _singleCopyCmdBtn, _singleOpenLogBtn, _singleOpenDirBtn);
        var singleRightBtns = Ui.HStack(6, _singlePauseBtn, _singleRetryBtn, _singleCancelBtn, _singleCloseBtn);
        Grid.SetColumn(singleLeftBtns, 0);
        Grid.SetColumn(singleRightBtns, 2);
        _singleFooter.Children.Add(singleLeftBtns);
        _singleFooter.Children.Add(singleRightBtns);

        // ---- Multi-task header ----
        _cancelAllBtn.Click += (_, _) => TaskQueue.Current.CancelAll();
        _clearDoneBtn.Click += (_, _) => TaskQueue.Current.ClearFinished();

        var multiTopRow = new Grid { ColumnSpacing = 8 };
        multiTopRow.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        multiTopRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_multiSummary, 0);
        var multiTopBtns = Ui.HStack(6, _cancelAllBtn, _clearDoneBtn);
        Grid.SetColumn(multiTopBtns, 1);
        multiTopRow.Children.Add(_multiSummary);
        multiTopRow.Children.Add(multiTopBtns);

        _multiHeader.Children.Add(multiTopRow);
        _multiHeader.Children.Add(_multiBar);

        // ---- Multi-task queue list ----
        _queueRowFactory = new QueueRowFactory(this);
        _queueRepeater.ItemTemplate = _queueRowFactory;
        _queueScroll.Content = _queueRepeater;
        _queueSurface.Child = _queueScroll;
        _multiQueueHost.Children.Add(_queueSurface);

        // ---- Multi-task log header ----
        _multiCopyCmdBtn.Click += (_, _) => CopyCommand(_multiCopyCmdBtn, _logSubscribedItem);
        _multiOpenLogBtn.Click += (_, _) => OpenLog(_logSubscribedItem);
        _logHeaderText.VerticalAlignment = VerticalAlignment.Center;
        _logHeaderText.TextTrimming = TextTrimming.CharacterEllipsis;
        _multiLogHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
        _multiLogHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_logHeaderText, 0);
        var multiLogBtns = Ui.HStack(6, _multiCopyCmdBtn, _multiOpenLogBtn);
        Grid.SetColumn(multiLogBtns, 1);
        _multiLogHeader.Children.Add(_logHeaderText);
        _multiLogHeader.Children.Add(multiLogBtns);

        // ---- Multi-task footer ----
        _multiCloseBtn.HorizontalAlignment = HorizontalAlignment.Right;
        _multiCloseBtn.Click += (_, _) => RequestClose();
        _multiFooter.Children.Add(_multiCloseBtn);

        // ---- Shared log container ----
        var logContainer = new Grid { Padding = new Thickness(20, 0, 20, 10) };
        logContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        logContainer.RowDefinitions.Add(new RowDefinition { Height = Ui.Star() });
        Grid.SetRow(_multiLogHeader, 0);
        Grid.SetRow(_logListView, 1);
        logContainer.Children.Add(_logListView);
        _logContainer = logContainer;

        // ---- Header & Footer hosts ----
        // The single/multi mode panels are swapped in and out of these hosts by ApplyModeLayout:
        // WinUI's built-in EntranceThemeTransition only plays when a child enters the live tree,
        // so the mode switch animates the panels in instead of just collapsing them.
        _headerHost = Ui.EntranceChildren(new Grid(), 10);
        _footerHost = Ui.EntranceChildren(new Grid(), 10);

        // ---- Root grid ----
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = Ui.Star() });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Grid.SetRow(_titleBar, 0);
        Grid.SetRow(_headerHost, 1);
        Grid.SetRow(_multiQueueHost, 2);
        Grid.SetRow(logContainer, 3);
        Grid.SetRow(_footerHost, 4);

        _root.Children.Add(_titleBar);
        _root.Children.Add(_headerHost);
        _root.Children.Add(logContainer);
        _root.Children.Add(_footerHost);
    }

    // =========================================================================
    // Public API called by MainWindow
    // =========================================================================

    public void FocusItem(QueueItem? item)
    {
        if (_closed || _closing) return;
        _userPinnedLog = false;
        SyncModeAndContent(item);
        RestoreAndBringToFront();
    }

    public void ApplyTheme()
    {
        if (_closed || _closing) return;
        var setting = App.Settings.Theme;
        _root.RequestedTheme = setting switch
        {
            "浅色" => ElementTheme.Light,
            "深色" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        try
        {
            var bar = AppWindow.TitleBar;
            bar.PreferredTheme = setting switch
            {
                "浅色" => TitleBarTheme.Light,
                "深色" => TitleBarTheme.Dark,
                _ => TitleBarTheme.UseDefaultAppMode,
            };
            bar.ButtonBackgroundColor = Colors.Transparent;
            bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        }
        catch { }
    }

    public void ApplyLanguage()
    {
        if (_closed || _closing) return;
        _singleCopyCmdBtn.Content = L.T("复制命令");
        _singleOpenLogBtn.Content = L.T("打开日志");
        _singleOpenDirBtn.Content = L.T("打开目录");
        _singleRetryBtn.Content = L.T("重试");
        _singleCancelBtn.Content = L.T("取消");
        _singleCloseBtn.Content = L.T("关闭");
        _cancelAllBtn.Content = L.T("取消全部");
        _clearDoneBtn.Content = L.T("清空已完成");
        _multiCopyCmdBtn.Content = L.T("复制命令");
        _multiOpenLogBtn.Content = L.T("打开日志");
        _multiCloseBtn.Content = L.T("关闭");
        RefreshQueueRows();
        SyncSingleVisuals();
        UpdateHeaderAndTitle();
    }

    public void ForceClose()
    {
        if (_closed) return;
        _forceClosing = true;
        try { Close(); } catch { }
    }

    public void RestoreAndBringToFront()
    {
        if (_closed) return;
        try
        {
            if (_hwnd == IntPtr.Zero)
                _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

            AppWindow.Show();
            if (AppWindow.Presenter is OverlappedPresenter op && op.State == OverlappedPresenterState.Minimized)
                op.Restore();

            Activate();
            AppWindow.MoveInZOrderAtTop();
            if (_hwnd != IntPtr.Zero)
                SetForegroundWindow(_hwnd);
        }
        catch { }
    }

    // =========================================================================
    // Window sizing & centering relative to MainWindow
    // =========================================================================

    private void InitializeWindowBounds()
    {
        if (_sizedOnce || _closed) return;
        _sizedOnce = true;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

        bool multi = TaskQueue.Current.Items.Count > 1;
        _sizedForMulti = multi;
        var scale = GetTargetScale();
        ApplyMinimumSize(scale);
        SizeAndCenter(multi ? MultiLogicalWidth : SingleLogicalWidth, multi ? MultiLogicalHeight : SingleLogicalHeight, scale);
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (_closed || _closing) return;
        if (!_sizedOnce) InitializeWindowBounds();
        UpdateTaskbarProgress();
        if (_logScrollToEndPending) ScrollLogToEnd();
    }

    private double GetTargetScale()
    {
        try
        {
            var ownerHwnd = WinRT.Interop.WindowNative.GetWindowHandle(_owner);
            if (ownerHwnd != IntPtr.Zero)
            {
                uint ownerDpi = GetDpiForWindow(ownerHwnd);
                if (ownerDpi > 0) return ownerDpi / 96.0;
            }
        }
        catch { }
        return GetWindowScale();
    }

    private double GetWindowScale()
    {
        try
        {
            var hwnd = _hwnd != IntPtr.Zero ? _hwnd : WinRT.Interop.WindowNative.GetWindowHandle(this);
            uint dpi = GetDpiForWindow(hwnd);
            if (dpi > 0) return dpi / 96.0;
        }
        catch { }
        return _root.XamlRoot?.RasterizationScale is > 0 and var r ? r : 1.0;
    }

    private void ApplyMinimumSize(double? scaleOverride = null)
    {
        try
        {
            if (AppWindow.Presenter is not OverlappedPresenter op) return;
            op.IsResizable = true;
            var scale = scaleOverride ?? GetWindowScale();
            op.PreferredMinimumWidth = (int)Math.Round(MinLogicalWidth * scale);
            op.PreferredMinimumHeight = (int)Math.Round(MinLogicalHeight * scale);
        }
        catch { }
    }

    private void SizeAndCenter(int logicalW, int logicalH, double? scaleOverride = null)
    {
        try
        {
            var scale = scaleOverride ?? GetWindowScale();
            var work = DisplayArea.GetFromWindowId(_owner.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int w = Math.Min((int)Math.Round(logicalW * scale), Math.Max(360, work.Width - 32));
            int h = Math.Min((int)Math.Round(logicalH * scale), Math.Max(300, work.Height - 32));

            // Center over MainWindow if visible, else center in work area
            int x, y;
            var ownerPos = _owner.AppWindow.Position;
            var ownerSz = _owner.AppWindow.Size;
            if (_owner.AppWindow.IsVisible && ownerSz.Width > 0 && ownerSz.Height > 0 && ownerPos.X > -30000)
            {
                x = ownerPos.X + (ownerSz.Width - w) / 2;
                y = ownerPos.Y + (ownerSz.Height - h) / 2;
            }
            else
            {
                x = work.X + (work.Width - w) / 2;
                y = work.Y + (work.Height - h) / 2;
            }
            x = Math.Clamp(x, work.X, work.X + Math.Max(0, work.Width - w));
            y = Math.Clamp(y, work.Y, work.Y + Math.Max(0, work.Height - h));

            AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
        }
        catch (Exception ex) { App.Trace("TaskQueueWindow sizing failed: " + ex.Message); }
    }

    private void EnsureMultiHeightIfNeeded()
    {
        if (!_sizedOnce || _sizedForMulti || _closed) return;
        _sizedForMulti = true;
        try
        {
            var scale = GetWindowScale();
            var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int targetW = Math.Max(AppWindow.Size.Width, Math.Min((int)Math.Round(MultiLogicalWidth * scale), work.Width - 32));
            int targetH = Math.Max(AppWindow.Size.Height, Math.Min((int)Math.Round(MultiLogicalHeight * scale), work.Height - 32));
            if (targetW > AppWindow.Size.Width || targetH > AppWindow.Size.Height)
                AppWindow.Resize(new SizeInt32(targetW, targetH));
        }
        catch { }
    }

    // =========================================================================
    // Adaptive single-task vs multi-task synchronization
    // =========================================================================

    private void OnQueueItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_closed || _closing) return;
        // Defer layout switching until the current button Click handler and the entire
        // ObservableCollection.CollectionChanged broadcast finish. Swapping panels with
        // EntranceThemeTransition or detaching ItemsRepeater synchronously inside ClearFinished /
        // RemoveItem crashes WinUI's native tree with 0xc0000374 (heap corruption).
        ScheduleModeSync();
    }

    private void ScheduleModeSync()
    {
        if (_closed || _closing) return;
        if (Interlocked.Exchange(ref _modeSyncQueued, 1) != 0) return;
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () =>
        {
            Interlocked.Exchange(ref _modeSyncQueued, 0);
            if (_closed || _closing) return;
            SyncModeAndContent(focusItem: null);
        }))
            Interlocked.Exchange(ref _modeSyncQueued, 0);
    }

    private void OnQueueSummaryChanged()
    {
        if (_closed || _closing) return;

        if (_closeAfterStop && TaskQueue.Current.ActiveCount == 0)
        {
            _forceClosing = true;
            PrepareForCloseAndClearFinished();
            try { Close(); } catch { }
            return;
        }

        // In multi-task mode, automatically follow the active running item unless user clicked another row
        if (_isMultiMode && !_userPinnedLog)
        {
            var active = TaskQueue.Current.Items.FirstOrDefault(i => i.Status is JobStatus.Running or JobStatus.Paused);
            if (active != null && active != _logSubscribedItem)
            {
                TaskQueue.Current.SelectedItem = active;
                AttachLogView(active);
                SyncListSelection(active);
            }
        }

        FlushPendingLogs();
        UpdateHeaderAndTitle();
        SyncSingleVisuals();
        UpdateTaskbarProgress();
    }

    private void SyncModeAndContent(QueueItem? focusItem)
    {
        if (_closed || _closing) return;
        var items = TaskQueue.Current.Items;
        bool multi = items.Count > 1;
        _isMultiMode = multi;

        if (multi)
        {
            BindSingleItem(null);
            ApplyModeLayout(true);
            AttachQueueSource();
            EnsureMultiHeightIfNeeded();

            var target = focusItem
                ?? (_userPinnedLog && _logSubscribedItem != null && items.Contains(_logSubscribedItem) ? _logSubscribedItem : null)
                ?? items.FirstOrDefault(i => i.Status is JobStatus.Running or JobStatus.Paused)
                ?? TaskQueue.Current.SelectedItem
                ?? items.FirstOrDefault();

            if (target != null)
            {
                TaskQueue.Current.SelectedItem = target;
                if (target != _logSubscribedItem) AttachLogView(target);
                SyncListSelection(target);
            }
        }
        else
        {
            // Detach ItemsRepeater BEFORE removing _multiQueueHost from the live visual tree.
            DetachQueueSource();
            ApplyModeLayout(false);

            var sole = focusItem ?? items.FirstOrDefault();
            BindSingleItem(sole);
            if (sole != _logSubscribedItem) AttachLogView(sole);
        }

        UpdateHeaderAndTitle();
        UpdateTaskbarProgress();
    }

    /// <summary>
    /// Switches the window between the single-task and multi-task layouts. The panels are swapped
    /// in the header/footer/log/queue hosts rather than only toggled with Visibility: WinUI's
    /// built-in EntranceThemeTransition plays when an element enters the live tree, not when it
    /// merely becomes visible.
    /// </summary>
    private void ApplyModeLayout(bool multi)
    {
        if (_modeLayoutReady && multi == _modeLayoutMulti) return;
        _modeLayoutReady = true;
        _modeLayoutMulti = multi;

        _singleHeader.Visibility = multi ? Visibility.Collapsed : Visibility.Visible;
        _singleFooter.Visibility = multi ? Visibility.Collapsed : Visibility.Visible;
        _multiHeader.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        _multiQueueHost.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        _multiLogHeader.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        _multiFooter.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;

        if (_headerHost != null)
        {
            _headerHost.Children.Clear();
            _headerHost.Children.Add(multi ? _multiHeader : _singleHeader);
        }
        if (_footerHost != null)
        {
            _footerHost.Children.Clear();
            _footerHost.Children.Add(multi ? _multiFooter : _singleFooter);
        }
        if (_logContainer != null)
        {
            _logContainer.Children.Remove(_multiLogHeader);
            if (multi) _logContainer.Children.Add(_multiLogHeader);
        }
        _root.Children.Remove(_multiQueueHost);
        if (multi) _root.Children.Add(_multiQueueHost);
    }

    private void BindSingleItem(QueueItem? item)
    {
        if (_singleBoundItem == item)
        {
            SyncSingleVisuals();
            return;
        }
        if (_singleBoundItem != null)
            _singleBoundItem.PropertyChanged -= OnSingleItemPropertyChanged;
        _singleBoundItem = item;
        if (_singleBoundItem != null)
            _singleBoundItem.PropertyChanged += OnSingleItemPropertyChanged;
        SyncSingleVisuals();
    }

    private void OnSingleItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_closed || _closing) return;
        // A single progress tick sets several properties at once; coalesce them into one UI sync.
        if (Interlocked.Exchange(ref _singleSyncQueued, 1) != 0) return;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            Interlocked.Exchange(ref _singleSyncQueued, 0);
            if (_closed || _closing) return;
            SyncSingleVisuals();
            UpdateHeaderAndTitle();
        }))
            Interlocked.Exchange(ref _singleSyncQueued, 0);
    }

    private void SyncSingleVisuals()
    {
        if (_isMultiMode) return;
        var item = _singleBoundItem;
        if (item == null)
        {
            _singleTitle.Text = L.T("暂无任务");
            _singleBadge.Visibility = Visibility.Collapsed;
            _singleStatus.Text = "";
            _singleStats.Text = "";
            _singleError.Visibility = Visibility.Collapsed;
            _singleBar.IsIndeterminate = false;
            _singleBar.ShowError = false;
            _singleBar.ShowPaused = false;
            _singleBar.Value = 0;
            _singleCopyCmdBtn.IsEnabled = false;
            _singleOpenLogBtn.IsEnabled = false;
            _singleOpenDirBtn.Visibility = Visibility.Collapsed;
            _singlePauseBtn.Visibility = Visibility.Collapsed;
            _singleRetryBtn.Visibility = Visibility.Collapsed;
            _singleCancelBtn.Visibility = Visibility.Collapsed;
            _singleCloseBtn.Visibility = Visibility.Visible;
            return;
        }

        _singleTitle.Text = item.Title;
        _singleBadgeText.Text = item.EngineTag;
        _singleBadge.Visibility = string.IsNullOrWhiteSpace(item.EngineTag) ? Visibility.Collapsed : Visibility.Visible;
        _singleStatus.Text = item.Status == JobStatus.Failed ? L.T("已失败") : item.StatusText;
        _singleStats.Text = item.StatsText;
        _singleStats.Visibility = string.IsNullOrWhiteSpace(item.StatsText) ? Visibility.Collapsed : Visibility.Visible;

        if (item.Status == JobStatus.Failed)
        {
            var errLine = string.IsNullOrWhiteSpace(item.ErrorMessage) ? L.T("未知错误") : item.ErrorMessage;
            var logHint = !string.IsNullOrEmpty(item.LogPath) ? "\n" + L.F("日志文件：{0}", "Log file: {0}", item.LogPath) : "";
            _singleError.Text = errLine + logHint;
            _singleError.Visibility = Visibility.Visible;
        }
        else
        {
            _singleError.Visibility = Visibility.Collapsed;
        }

        ApplyBarVisualState(_singleBar, item.Status, item.Progress);

        _singleCopyCmdBtn.IsEnabled = !string.IsNullOrEmpty(item.CommandPreview);
        _singleOpenLogBtn.IsEnabled = !string.IsNullOrEmpty(item.LogPath);
        _singleOpenDirBtn.Visibility = item.CanOpenOutput ? Visibility.Visible : Visibility.Collapsed;

        _singlePauseBtn.Content = L.T(item.IsPaused ? "继续" : "暂停");
        _singlePauseBtn.Visibility = item.CanPauseResume ? Visibility.Visible : Visibility.Collapsed;
        _singleRetryBtn.Visibility = item.CanRetry ? Visibility.Visible : Visibility.Collapsed;
        _singleCancelBtn.Visibility = item.CanCancel ? Visibility.Visible : Visibility.Collapsed;
        _singleCancelBtn.IsEnabled = !_closeAfterStop;
        _singleCloseBtn.Visibility = item.IsActive ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateHeaderAndTitle()
    {
        var q = TaskQueue.Current;
        if (_closeAfterStop)
        {
            var stopping = L.T("正在停止…");
            _titleText.Text = stopping;
            Title = stopping;
            if (_isMultiMode) _multiSummary.Text = stopping;
            else _singleStatus.Text = stopping;
            return;
        }

        if (_isMultiMode)
        {
            var summary = q.SummaryText;
            _multiSummary.Text = summary;
            var done = q.CompletedCount;
            var total = q.Items.Count;
            var winTitle = q.ActiveCount > 0
                ? $"{L.T("任务队列")} ({done}/{total}) · {(int)Math.Round(q.OverallProgress * 100)}%"
                : $"{L.T("任务队列")} · {summary}";
            _titleText.Text = winTitle;
            Title = winTitle;

            _cancelAllBtn.IsEnabled = q.ActiveCount > 0;
            _clearDoneBtn.IsEnabled = q.FinishedCount > 0;

            var anyPaused = q.PausedCount > 0;
            var barStatus = q.ActiveCount > 0
                ? (anyPaused ? JobStatus.Paused : JobStatus.Running)
                : q.FailedCount > 0 ? JobStatus.Failed
                : q.CompletedCount > 0 ? JobStatus.Completed
                : JobStatus.Pending;
            ApplyBarVisualState(_multiBar, barStatus, q.OverallProgress);
        }
        else if (_singleBoundItem is { } item)
        {
            var winTitle = item.Status switch
            {
                JobStatus.Running => $"{item.Title} · {(int)Math.Round(item.Progress * 100)}%",
                JobStatus.Paused => $"{item.Title} · {L.T("已暂停")}",
                JobStatus.Completed => $"{item.Title} · {L.T("已完成")}",
                JobStatus.Failed => $"{item.Title} · {L.T("已失败")}",
                JobStatus.Cancelled => $"{item.Title} · {L.T("已取消")}",
                _ => item.Title,
            };
            _titleText.Text = winTitle;
            Title = winTitle;
        }
        else
        {
            _titleText.Text = L.T("任务队列");
            Title = L.T("任务队列");
        }
    }

    private static void ApplyBarVisualState(ProgressBar bar, JobStatus status, double progress)
    {
        bar.ShowPaused = status == JobStatus.Paused;
        bar.ShowError = status == JobStatus.Failed;
        bar.IsIndeterminate = status == JobStatus.Running && progress <= 0.001;
        bar.Value = status == JobStatus.Completed ? 1 : status == JobStatus.Failed ? 1 : Math.Clamp(progress, 0, 1);
    }

    private void UpdateTaskbarProgress()
    {
        if (_hwnd == IntPtr.Zero || _closed) return;
        var q = TaskQueue.Current;
        if (q.ActiveCount > 0)
        {
            var anyPaused = q.PausedCount > 0;
            var prog = q.OverallProgress;
            TaskbarProgress.SetState(_hwnd, anyPaused
                ? TaskbarProgressState.Paused
                : prog <= 0.001 ? TaskbarProgressState.Indeterminate : TaskbarProgressState.Normal);
            if (prog > 0.001) TaskbarProgress.SetValue(_hwnd, prog);
        }
        else if (q.FailedCount > 0)
        {
            TaskbarProgress.SetState(_hwnd, TaskbarProgressState.Error);
            TaskbarProgress.SetValue(_hwnd, 1);
        }
        else
        {
            TaskbarProgress.SetState(_hwnd, TaskbarProgressState.NoProgress);
        }
    }

    // =========================================================================
    // Multi-task queue list rows
    // =========================================================================

    private void AttachQueueSource()
    {
        if (ReferenceEquals(_queueRepeater.ItemsSource, TaskQueue.Current.Items)) return;
        _queueRepeater.ItemsSource = TaskQueue.Current.Items;
    }

    private void DetachQueueSource()
    {
        if (_queueRepeater.ItemsSource != null)
            _queueRepeater.ItemsSource = null;
        foreach (var row in _realizedRows) row.Unbind();
        _realizedRows.Clear();
    }

    private void RefreshQueueRows()
    {
        foreach (var row in _realizedRows) row.ApplyLanguage();
        UpdateRowSelectionVisuals();
    }

    private void SyncListSelection(QueueItem target) => UpdateRowSelectionVisuals();

    private void UpdateRowSelectionVisuals()
    {
        foreach (var row in _realizedRows) row.UpdateSelection();
    }

    /// <summary>Called by a realized row when the user clicks it: pins the log view to that item.</summary>
    private void SelectQueueItem(QueueItem item)
    {
        if (_closed) return;
        _userPinnedLog = true;
        TaskQueue.Current.SelectedItem = item;
        if (!ReferenceEquals(_logSubscribedItem, item)) AttachLogView(item);
        UpdateRowSelectionVisuals();
    }

    private QueueRow AcquireQueueRow()
    {
        var row = _queueRowPool.Count > 0 ? _queueRowPool.Pop() : new QueueRow(this);
        _realizedRows.Add(row);
        return row;
    }

    private void ReleaseQueueRow(QueueRow row)
    {
        row.Unbind();
        _realizedRows.Remove(row);
        if (_queueRowPool.Count < 48 && !_queueRowPool.Contains(row)) _queueRowPool.Push(row);
    }

    private sealed class QueueRowFactory : IElementFactory
    {
        // Hold the window weakly, like the batch row factories: the repeater's ItemTemplate must not
        // keep a closed window (and its native XAML tree) alive.
        private readonly WeakReference<TaskQueueWindow> _owner;
        public QueueRowFactory(TaskQueueWindow owner) => _owner = new WeakReference<TaskQueueWindow>(owner);

        public UIElement GetElement(ElementFactoryGetArgs args)
        {
            if (!_owner.TryGetTarget(out var owner) || owner._closed) return new Border();
            var row = owner.AcquireQueueRow();
            row.Bind(args.Data as QueueItem);
            return row;
        }

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            if (args.Element is QueueRow row && _owner.TryGetTarget(out var owner))
                owner.ReleaseQueueRow(row);
        }
    }

    /// <summary>
    /// One virtualized queue row. The element is created once, then rebound to whichever QueueItem
    /// the repeater hands to it; its PropertyChanged subscription always follows the bound item.
    /// </summary>
    private sealed class QueueRow : Grid
    {
        private readonly TaskQueueWindow _window;
        private readonly TextBlock _titleTb;
        private readonly TextBlock _badgeText;
        private readonly TextBlock _statusTb;
        private readonly TextBlock _statsTb;
        private readonly ProgressBar _bar;
        private readonly Button _pauseBtn;
        private readonly Button _cancelBtn;
        private readonly Button _retryBtn;
        private readonly Button _openBtn;
        private readonly Button _delBtn;
        private QueueItem? _item;
        private PropertyChangedEventHandler? _handler;
        private int _syncQueued;

        public QueueRow(TaskQueueWindow window)
        {
            _window = window;
            Style = S.AppStyle("QueueRowGridStyle");

            _titleTb = new TextBlock
            {
                FontFamily = S.UiFont,
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _badgeText = Ui.Tabular(new TextBlock
            {
                FontFamily = S.UiFont,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
            });
            var badge = new Border
            {
                Style = S.AppStyle("BadgeBorderStyle"),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _badgeText,
            };
            _statusTb = Ui.Hint("");
            _statusTb.FontSize = 11.5;
            _statusTb.VerticalAlignment = VerticalAlignment.Center;
            _statsTb = Ui.Hint("");
            _statsTb.FontSize = 11;
            _statsTb.TextTrimming = TextTrimming.CharacterEllipsis;
            _statsTb.VerticalAlignment = VerticalAlignment.Center;
            _bar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 1,
                Height = 4,
                Margin = new Thickness(0, 3, 0, 2),
            };

            _pauseBtn = SmallBtn("暂停", () => { if (_item != null) TaskQueue.Current.TogglePause(_item); });
            _cancelBtn = SmallBtn("取消", () => { if (_item != null) TaskQueue.Current.CancelItem(_item); });
            _retryBtn = SmallBtn("重试", () => { if (_item != null) TaskQueue.Current.RetryItem(_item); });
            _openBtn = SmallBtn("打开目录", () => { if (_item != null) Runner.RevealInExplorer(_item.OutputPath); });
            _delBtn = Ui.IconBtn("\uE711", "移除", 24, 10);
            _delBtn.Click += (_, _) => { if (_item != null) TaskQueue.Current.RemoveItem(_item); };

            var topRow = new Grid { ColumnSpacing = 6 };
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_titleTb, 0);
            Grid.SetColumn(badge, 1);
            Grid.SetColumn(_statusTb, 2);
            topRow.Children.Add(_titleTb);
            topRow.Children.Add(badge);
            topRow.Children.Add(_statusTb);

            var bottomRow = new Grid { ColumnSpacing = 6 };
            bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star() });
            bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_statsTb, 0);
            var actStack = Ui.HStack(4, _pauseBtn, _cancelBtn, _retryBtn, _openBtn, _delBtn);
            Grid.SetColumn(actStack, 1);
            bottomRow.Children.Add(_statsTb);
            bottomRow.Children.Add(actStack);

            var card = new StackPanel { Spacing = 2 };
            card.Children.Add(topRow);
            card.Children.Add(_bar);
            card.Children.Add(bottomRow);
            Children.Add(card);

            PointerPressed += (_, e) =>
            {
                if (_item == null) return;
                // Let action buttons inside the row handle their own clicks without switching the log view.
                DependencyObject? source = e.OriginalSource as DependencyObject;
                while (source != null && !ReferenceEquals(source, this))
                {
                    if (source is Button) return;
                    source = VisualTreeHelper.GetParent(source);
                }
                _window.SelectQueueItem(_item);
            };
        }

        public void Bind(QueueItem? item)
        {
            if (ReferenceEquals(_item, item))
            {
                SyncRow();
                return;
            }
            Unbind();
            _item = item;
            if (item != null)
            {
                _handler = OnItemPropertyChanged;
                item.PropertyChanged += _handler;
            }
            SyncRow();
            UpdateSelection();
        }

        public void Unbind()
        {
            if (_item != null && _handler != null)
                _item.PropertyChanged -= _handler;
            _item = null;
            _handler = null;
        }

        private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_window._closed) return;
            // One progress tick sets several properties; coalesce them into a single UI sync.
            if (Interlocked.Exchange(ref _syncQueued, 1) != 0) return;
            if (!_window.DispatcherQueue.TryEnqueue(() =>
            {
                Interlocked.Exchange(ref _syncQueued, 0);
                if (!_window._closed) SyncRow();
            }))
                Interlocked.Exchange(ref _syncQueued, 0);
        }

        public void SyncRow()
        {
            var item = _item;
            if (item == null)
            {
                _titleTb.Text = "";
                _badgeText.Text = "";
                _statusTb.Text = "";
                _statsTb.Text = "";
                return;
            }
            _titleTb.Text = item.Title;
            _badgeText.Text = item.EngineTag;
            _statusTb.Text = item.StatusText;
            _statsTb.Text = item.StatsText;
            ApplyBarVisualState(_bar, item.Status, item.Progress);
            _pauseBtn.Content = L.T(item.IsPaused ? "继续" : "暂停");
            _pauseBtn.Visibility = item.CanPauseResume ? Visibility.Visible : Visibility.Collapsed;
            _cancelBtn.Visibility = item.CanCancel ? Visibility.Visible : Visibility.Collapsed;
            _retryBtn.Visibility = item.CanRetry ? Visibility.Visible : Visibility.Collapsed;
            _openBtn.Visibility = item.CanOpenOutput ? Visibility.Visible : Visibility.Collapsed;
        }

        public void ApplyLanguage()
        {
            _cancelBtn.Content = L.T("取消");
            _retryBtn.Content = L.T("重试");
            _openBtn.Content = L.T("打开目录");
            ToolTipService.SetToolTip(_delBtn, L.T("移除"));
            SyncRow();
        }

        public void UpdateSelection()
        {
            bool selected = _item != null && ReferenceEquals(TaskQueue.Current.SelectedItem, _item);
            var style = S.AppStyle(selected ? "SelectedQueueRowGridStyle" : "QueueRowGridStyle");
            if (!ReferenceEquals(Style, style)) Style = style;
        }
    }

    private static Button SmallBtn(string text, Action onClick)
    {
        var b = new Button
        {
            Content = L.T(text),
            FontFamily = S.UiFont,
            FontSize = 11,
            Height = 24,
            MinHeight = 24,
            MinWidth = 24,
            Padding = new Thickness(6, 0, 6, 0),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    // =========================================================================
    // Batched, semantic-colored live log viewer
    // =========================================================================

    private void AttachLogView(QueueItem? item)
    {
        if (_logSubscribedItem != null)
            _logSubscribedItem.LogAppended -= OnSelectedLogAppended;

        lock (_pendingLogGate) _pendingLogs.Clear();
        _logListView.Items.Clear();
        _logBlockLineCounts.Clear();
        _totalLogLines = 0;
        _logFollowTail = true;

        _logSubscribedItem = item;
        if (item == null)
        {
            _logHeaderText.Text = L.T("实时日志");
            _multiCopyCmdBtn.IsEnabled = false;
            _multiOpenLogBtn.IsEnabled = false;
            return;
        }

        item.LogAppended += OnSelectedLogAppended;
        _logHeaderText.Text = $"{L.T("实时日志")} · {item.Title}";
        _multiCopyCmdBtn.IsEnabled = !string.IsNullOrEmpty(item.CommandPreview);
        _multiOpenLogBtn.IsEnabled = !string.IsNullOrEmpty(item.LogPath);

        FlushBatch(item.SnapshotLogs(), forceScrollToEnd: true);
    }

    private void OnSelectedLogAppended(string line)
    {
        lock (_pendingLogGate)
        {
            _pendingLogs.Add(line);
            if (_pendingLogs.Count > 600) _pendingLogs.RemoveRange(0, 300);
        }
        // Arm the 100 ms flush timer only while there is something to flush. Log lines arrive on
        // worker threads, so the start happens through the dispatcher.
        if (Interlocked.Exchange(ref _logTimerWake, 1) == 0)
        {
            if (!DispatcherQueue.TryEnqueue(EnsureLogFlushTimer))
                Interlocked.Exchange(ref _logTimerWake, 0);
        }
    }

    private void EnsureLogFlushTimer()
    {
        Interlocked.Exchange(ref _logTimerWake, 0);
        if (_closed) return;
        if (_logFlushTimer is { IsRunning: false } timer) timer.Start();
    }

    private void OnLogFlushTick(DispatcherQueueTimer sender, object args) => FlushPendingLogs();

    private void FlushPendingLogs()
    {
        if (_closed) return;
        List<string>? batch = null;
        bool pendingLeft;
        lock (_pendingLogGate)
        {
            if (_pendingLogs.Count > 0)
            {
                batch = new List<string>(_pendingLogs);
                _pendingLogs.Clear();
            }
            pendingLeft = _pendingLogs.Count > 0;
        }
        if (batch != null) FlushBatch(batch);

        // Nothing left to flush: stop the timer so an idle window does no periodic UI work. New
        // lines re-arm it through OnSelectedLogAppended → EnsureLogFlushTimer.
        if (!pendingLeft) _logFlushTimer?.Stop();

        // Keep Open Log / Copy Command enabled as soon as dynamic values populate
        if (_logSubscribedItem != null)
        {
            if (!string.IsNullOrEmpty(_logSubscribedItem.LogPath))
            {
                if (_isMultiMode) _multiOpenLogBtn.IsEnabled = true;
                else _singleOpenLogBtn.IsEnabled = true;
            }
            if (!string.IsNullOrEmpty(_logSubscribedItem.CommandPreview))
            {
                if (_isMultiMode) _multiCopyCmdBtn.IsEnabled = true;
                else _singleCopyCmdBtn.IsEnabled = true;
            }
        }
    }

    private void FlushBatch(IReadOnlyList<string> batch, bool forceScrollToEnd = false)
    {
        if (batch.Count == 0 || _closed) return;

        if (batch.Count > MaxLogBlocks)
            batch = batch.Skip(batch.Count - MaxLogBlocks).ToArray();

        // Keep following the tail until the user scrolls back up: a scroll request only reaches
        // the last block that exists at that moment, and blocks appended later would otherwise
        // leave the view stuck one batch behind.
        bool shouldAutoScroll = forceScrollToEnd || _logFollowTail || IsLogNearBottom();
        _logFollowTail = shouldAutoScroll;

        var grouped = new StringBuilder();
        int groupLines = 0;
        int currentKind = -1; // 0=normal, 1=warn, 2=error
        TextBlock? lastAdded = null;

        void EmitGroup()
        {
            if (grouped.Length == 0) return;
            var text = grouped.ToString().TrimEnd('\r', '\n');
            var count = groupLines;
            grouped.Clear();
            groupLines = 0;
            if (text.Length == 0 || count <= 0) return;
            var styleKey = currentKind switch
            {
                2 => "LogErrorTextStyle",
                1 => "LogWarnTextStyle",
                _ => "LogNormalTextStyle",
            };
            var tb = new TextBlock
            {
                Text = text,
                FontFamily = S.MonoFont,
                Style = S.AppStyle(styleKey),
                IsTextSelectionEnabled = true,
            };
            _logListView.Items.Add(tb);
            _logBlockLineCounts.Enqueue(count);
            _totalLogLines += count;
            lastAdded = tb;
        }

        foreach (var line in batch)
        {
            int kind = ClassifyLogLine(line);
            if (currentKind != -1 && kind != currentKind)
                EmitGroup();
            currentKind = kind;
            grouped.AppendLine(line);
            groupLines++;
        }
        EmitGroup();

        // Trim oldest blocks by actual line count so the visual tree strictly honors the 300-line bound.
        while (_totalLogLines > MaxLogBlocks && _logListView.Items.Count > 1)
        {
            _logListView.Items.RemoveAt(0);
            if (_logBlockLineCounts.Count > 0)
                _totalLogLines = Math.Max(0, _totalLogLines - _logBlockLineCounts.Dequeue());
            else
                break;
        }

        if (lastAdded != null && shouldAutoScroll)
        {
            _logScrollToEndPending = true;
            if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, ScrollLogToEnd))
                ScrollLogToEnd();
        }
    }

    private void ScrollLogToEnd()
    {
        if (_closed || !_logScrollToEndPending) return;
        _logScrollToEndPending = false;
        if (_logListView.Items.Count == 0)
            return;
        try
        {
            var sv = _logScrollViewer ??= FindDescendant<ScrollViewer>(_logListView);
            if (sv != null && sv.ScrollableHeight > 0)
                sv.ChangeView(null, sv.ScrollableHeight, null, disableAnimation: true);
            else
                _logListView.ScrollIntoView(_logListView.Items[^1]);
        }
        catch { }
    }

    private void OnLogListPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        // Scrolling up means the user is reading older lines, so stop following the tail. They
        // resume following by scrolling back to the bottom (IsLogNearBottom becomes true).
        if (e.GetCurrentPoint(_logListView).Properties.MouseWheelDelta > 0) _logFollowTail = false;
    }

    private bool IsLogNearBottom()
    {
        // Cache the template's ScrollViewer: the visual tree walk is otherwise repeated on every log flush.
        var sv = _logScrollViewer ??= FindDescendant<ScrollViewer>(_logListView);
        if (sv == null || sv.ScrollableHeight <= 1) return true;
        return sv.VerticalOffset >= sv.ScrollableHeight - 48;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindDescendant<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private static int ClassifyLogLine(string line)
    {
        // Both alternatives of the zero-errors pattern contain the word "error", so the regex can
        // only match lines that mention it; skip the regex for the vast majority of lines.
        var span = line.AsSpan();
        if (span.Contains("error", StringComparison.OrdinalIgnoreCase) && ZeroErrors.IsMatch(line)) return 0;
        if (span.Contains("error", StringComparison.OrdinalIgnoreCase) ||
            span.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
            span.Contains("permission denied", StringComparison.OrdinalIgnoreCase) ||
            span.Contains("失败", StringComparison.Ordinal) ||
            span.Contains("无法", StringComparison.Ordinal) ||
            span.Contains("权限不足", StringComparison.Ordinal))
            return 2;
        if (span.Contains("warning", StringComparison.OrdinalIgnoreCase) ||
            span.Contains("deprecat", StringComparison.OrdinalIgnoreCase) ||
            span.Contains("警告", StringComparison.Ordinal) ||
            span.Contains("忽略", StringComparison.Ordinal))
            return 1;
        return 0;
    }

    // =========================================================================
    // Actions & Safe close confirmation
    // =========================================================================

    private static void CopyCommand(Button btn, QueueItem? item)
    {
        if (item is { CommandPreview.Length: > 0 })
        {
            Ui.CopyToClipboard(item.CommandPreview);
            Ui.FlashButtonText(btn, "已复制");
        }
    }

    private static void OpenLog(QueueItem? item)
    {
        if (item is { LogPath.Length: > 0 } && File.Exists(item.LogPath))
        {
            try { Runner.LaunchExternal("notepad.exe", item.LogPath); } catch { }
        }
    }

    private void RequestClose()
    {
        if (_closed) return;
        if (TaskQueue.Current.ActiveCount == 0)
        {
            // Keep failed items so users don't lose error summaries or retry actions when closing the window.
            TaskQueue.Current.ClearCompletedKeepFailed();
            _forceClosing = true;
            try { Close(); } catch { }
        }
        else
        {
            _ = ConfirmCancelAndCloseAsync();
        }
    }

    private void PrepareForCloseAndClearFinished()
    {
        _closing = true;
        DetachQueueSource();
        TaskQueue.Current.ClearCompletedKeepFailed();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_forceClosing || _closed) return;

        if (TaskQueue.Current.ActiveCount == 0)
        {
            PrepareForCloseAndClearFinished();
            return;
        }

        args.Cancel = true;
        if (_confirmingClose || _closeAfterStop) return;
        _ = ConfirmCancelAndCloseAsync();
    }

    private async Task ConfirmCancelAndCloseAsync()
    {
        if (_confirmingClose || _closed || _closing || _root.XamlRoot is null) return;
        _confirmingClose = true;
        try
        {
            var activeCount = TaskQueue.Current.ActiveCount;
            if (activeCount == 0)
            {
                _forceClosing = true;
                PrepareForCloseAndClearFinished();
                try { Close(); } catch { }
                return;
            }

            var body = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock
                    {
                        Text = L.F(
                            "当前还有 {0} 个任务正在运行或等待，关闭窗口将取消这些未完成的任务。",
                            "There are still {0} active or pending task(s). Closing this window will cancel them.",
                            activeCount),
                        TextWrapping = TextWrapping.Wrap,
                    },
                    Ui.Hint("如需在后台运行，请点击右上角最小化按钮。"),
                },
            };

            var dlg = new ContentDialog
            {
                Title = L.T("任务正在进行"),
                Content = body,
                PrimaryButtonText = L.T("停止任务并关闭"),
                CloseButtonText = L.T("继续运行"),
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = _root.RequestedTheme,
                XamlRoot = _root.XamlRoot,
            };

            var res = await Ui.ShowCustomDialogAsync(dlg);
            if (res == ContentDialogResult.Primary && !_closed)
            {
                _closeAfterStop = true;
                UpdateHeaderAndTitle();
                SyncSingleVisuals();
                await TaskQueue.Current.CancelAllAndWaitAsync(TimeSpan.FromSeconds(4));

                if (!_closed)
                {
                    _forceClosing = true;
                    PrepareForCloseAndClearFinished();
                    try { Close(); } catch { }
                }
            }
        }
        catch { }
        finally { _confirmingClose = false; }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _closing = true;
        _closed = true;
        if (_logFlushTimer is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnLogFlushTick;
            _logFlushTimer = null;
        }
        if (_logSubscribedItem != null)
        {
            _logSubscribedItem.LogAppended -= OnSelectedLogAppended;
            _logSubscribedItem = null;
        }
        if (_singleBoundItem != null)
        {
            _singleBoundItem.PropertyChanged -= OnSingleItemPropertyChanged;
            _singleBoundItem = null;
        }
        DetachQueueSource();
        _queueRowPool.Clear();
        _queueRowFactory = null;
        _logBlockLineCounts.Clear();
        _totalLogLines = 0;

        TaskQueue.Current.Items.CollectionChanged -= OnQueueItemsChanged;
        TaskQueue.Current.SummaryChanged -= OnQueueSummaryChanged;
        AppWindow.Closing -= OnAppWindowClosing;
        Activated -= OnWindowActivated;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
