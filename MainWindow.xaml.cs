using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MarukoToolbox.Core;
using MarukoToolbox.Pages;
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

public sealed partial class MainWindow : Window
{
    private static readonly string[] Order = { "video", "audio", "common", "mux", "extract", "avs", "mediainfo", "settings", "help" };
    private readonly Dictionary<string, UserControl> _pages = new();

    private static readonly Dictionary<string, string> NavText = new()
    {
        ["video"] = "视频",
        ["audio"] = "音频",
        ["common"] = "常用",
        ["mux"] = "封装",
        ["extract"] = "抽取",
        ["avs"] = "滤镜/脚本",
        ["mediainfo"] = "MediaInfo",
        ["settings"] = "设置",
        ["help"] = "帮助",
    };

    private const int DefaultLogicalWidth = 1020;
    private const int CompactLogicalWidth = 780;
    private const int DefaultLogicalHeight = 700;
    private const int MinLogicalWidth = 760;
    private const int MinLogicalHeight = 520;
    private const double MaxStartupWidthRatio = 0.88;
    private const double MaxStartupHeightRatio = 0.84;
    private const double ExpandedThreshold = 900;

    private readonly bool _startCompact;
    private bool _sizedOnce;
    private bool _restoringWindow;
    private bool _hasNormalBounds;
    private int _lastNormalX;
    private int _lastNormalY;
    private int _lastNormalLogicalW;
    private int _lastNormalLogicalH;
    private bool _windowMaximized;
    private DispatcherQueueTimer? _saveBoundsTimer;
    private bool? _paneWide;
    private double _lastMinScale;
    private RectInt32 _lastWorkArea;
    private XamlRoot? _hookedXamlRoot;
    private IntPtr _hwnd;

    // On-demand popup window for encoding/batch tasks (only opened when a job starts)
    private TaskQueueWindow? _queueWindow;
    private bool _queueShowScheduled;
    private QueueItem? _pendingQueueFocusItem;
    private bool _downloadingFfmpeg;
    private CancellationTokenSource? _bannerDlCts;
    private Button? _bannerDlBtn;
    private ProgressBar? _bannerProg;
    private TextBlock? _bannerDlStatus;
    private bool _closed;
    private bool _forceClosing;
    private bool _confirmingClose;
    private bool _stoppingForExit;
    private TrayIcon? _trayIcon;

    private static string WindowTitle() => SingleInstance.FormatWindowTitle(L.T("小丸工具箱 Modern"), App.IsMultiInstance);

    public MainWindow()
    {
        App.Trace("MainWindow: ctor start");
        InitializeComponent();
        Title = WindowTitle();

        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
        }
        catch (Exception ex) { App.Trace("MainWindow: mica failed " + ex.Message); }

        try
        {
            var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "app-44.png");
            if (File.Exists(icon)) AppIcon.Source = new BitmapImage(new Uri(icon));
        }
        catch { }

        // Wire TaskQueue dispatcher to this UI window
        TaskQueue.UiDispatcher = action =>
        {
            if (DispatcherQueue.HasThreadAccess) action();
            else DispatcherQueue.TryEnqueue(() => action());
        };
        Runner.ShellErrorHandler = msg => DispatcherQueue.TryEnqueue(() => Ui.ShowError(msg));
        TaskQueue.Current.SummaryChanged += OnQueueSummaryChanged;
        TaskQueue.Current.QueueOpenedRequested += OnQueueOpenedRequested;
        TaskQueue.Current.AllJobsCompleted += OnAllJobsCompleted;
        ToolDownloader.DownloadProgressChanged += OnGlobalDownloadProgress;
        ToolDownloader.DownloadFinished += OnGlobalDownloadFinished;

        ApplyTheme();
        BuildBanner();

        _startCompact = Array.IndexOf(Environment.GetCommandLineArgs(), "--compact") >= 0;
        _saveBoundsTimer = DispatcherQueue.CreateTimer();
        _saveBoundsTimer.Interval = TimeSpan.FromMilliseconds(500);
        _saveBoundsTimer.IsRepeating = false;
        _saveBoundsTimer.Tick += OnSaveBoundsTick;
        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnAppWindowClosing;
        Closed += OnWindowClosed;
        Root.Loaded += OnRootLoaded;

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        string? trayIcoPath = null;
        try
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(icoPath))
            {
                trayIcoPath = icoPath;
                AppWindow.SetIcon(icoPath);
            }
        }
        catch { }

        try
        {
            _trayIcon = new TrayIcon(
                trayIcoPath,
                WindowTitle(),
                onShowMain: () => DispatcherQueue.TryEnqueue(RestoreFromTray),
                onShowQueue: () => DispatcherQueue.TryEnqueue(ShowTaskQueueFromTray),
                onExit: () => DispatcherQueue.TryEnqueue(RequestExitFromTray));
            _trayIcon.Show();
        }
        catch (Exception ex) { App.Trace("MainWindow: tray init failed " + ex.Message); }

        ApplyMinimumWindowSize(force: true);
        RestoreOrInitializeWindow();
        _sizedOnce = true;

        Activated += (_, _) =>
        {
            EnsureXamlRootHooked();
            SyncPaneToWidth(Nav.ActualWidth);
        };

        Nav.SizeChanged += (_, e) => SyncPaneToWidth(e.NewSize.Width);
        SyncPaneToWidth(Nav.ActualWidth);

        ApplyNavLabels();
        SetupKeyboardAccelerators();
        SetupSidebarDropRouting();
        Nav.SelectedItem = AllNavItems().First(i => (i.Tag as string) == "video");
        App.Trace("MainWindow: ctor done");
    }

    private void SetupKeyboardAccelerators()
    {
        var tabKeys = new[]
        {
            Windows.System.VirtualKey.Number1, Windows.System.VirtualKey.Number2, Windows.System.VirtualKey.Number3,
            Windows.System.VirtualKey.Number4, Windows.System.VirtualKey.Number5, Windows.System.VirtualKey.Number6,
            Windows.System.VirtualKey.Number7, Windows.System.VirtualKey.Number8, Windows.System.VirtualKey.Number9,
        };
        for (int i = 0; i < tabKeys.Length && i < Order.Length; i++)
        {
            int idx = i;
            var acc = new KeyboardAccelerator { Key = tabKeys[i], Modifiers = Windows.System.VirtualKeyModifiers.Control };
            acc.Invoked += (_, e) => { SelectTab(idx); e.Handled = true; };
            Root.KeyboardAccelerators.Add(acc);
        }

        var queueAcc = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Q, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        queueAcc.Invoked += (_, e) => { ScheduleShowQueueWindow(); e.Handled = true; };
        Root.KeyboardAccelerators.Add(queueAcc);
    }

    private void SetupSidebarDropRouting()
    {
        foreach (var item in AllNavItems())
        {
            if (item.Tag is not string tag) continue;
            if (tag is not ("video" or "audio" or "common" or "mux" or "extract" or "mediainfo")) continue;
            Ui.AttachFileDrop(item, files => RouteSidebarDrop(tag, files), "拖放到此页");
        }
    }

    private void RouteSidebarDrop(string tag, IReadOnlyList<string> files)
    {
        if (files.Count == 0) return;
        bool alreadyOnTab = string.Equals((Nav.SelectedItem as NavigationViewItem)?.Tag as string, tag, StringComparison.OrdinalIgnoreCase);

        switch (tag)
        {
            case "video":
            {
                var videos = files.Where(Pick.IsMediaFile).ToList();
                var vList = videos.Count > 0 ? videos : files;
                if (vList.Count == 1)
                {
                    if (!alreadyOnTab)
                    {
                        App.Settings.VideoBatchMode = false;
                        App.Settings.Save();
                        AppState.Current.SendToVideo(vList[0]);
                        SelectTab(tag);
                    }
                    else
                    {
                        AppState.Current.SendToVideo(vList[0]);
                    }
                }
                else
                {
                    App.Settings.VideoBatchMode = true;
                    App.Settings.Save();
                    if (!alreadyOnTab)
                    {
                        AppState.Current.SendBatchToVideo(vList);
                        SelectTab(tag);
                    }
                    else
                    {
                        AppState.Current.SendBatchToVideo(vList);
                    }
                }
                break;
            }
            case "audio":
            {
                var audios = files.Where(f => Pick.IsAudioFile(f) || Pick.IsMediaFile(f)).ToList();
                var aList = audios.Count > 0 ? audios : files;
                if (aList.Count == 1)
                {
                    if (!alreadyOnTab)
                    {
                        App.Settings.AudioBatchMode = false;
                        App.Settings.Save();
                        AppState.Current.SendToAudio(aList[0]);
                        SelectTab(tag);
                    }
                    else
                    {
                        AppState.Current.SendToAudio(aList[0]);
                    }
                }
                else
                {
                    App.Settings.AudioBatchMode = true;
                    App.Settings.Save();
                    if (!alreadyOnTab)
                    {
                        AppState.Current.SendBatchToAudio(aList);
                        SelectTab(tag);
                    }
                    else
                    {
                        AppState.Current.SendBatchToAudio(aList);
                    }
                }
                break;
            }
            case "common":
            {
                var clip = files.FirstOrDefault(Pick.IsMediaFile) ?? files[0];
                if (!alreadyOnTab)
                {
                    AppState.Current.SendToClip(clip);
                    SelectTab(tag);
                }
                else
                {
                    AppState.Current.SendToClip(clip);
                }
                break;
            }
            case "mux":
                if (!alreadyOnTab) SelectTab(tag);
                AppState.Current.SendToMux(files);
                break;
            case "extract":
            {
                var ex = files.FirstOrDefault(f => Pick.IsMediaFile(f) || Pick.IsAudioFile(f)) ?? files[0];
                if (!alreadyOnTab)
                {
                    AppState.Current.SendToExtract(ex);
                    SelectTab(tag);
                }
                else
                {
                    AppState.Current.SendToExtract(ex);
                }
                break;
            }
            case "mediainfo":
                if (!alreadyOnTab)
                {
                    AppState.Current.SendToMediaInfo(files[0]);
                    SelectTab(tag);
                }
                else
                {
                    AppState.Current.SendToMediaInfo(files[0]);
                }
                break;
        }
    }

    private IEnumerable<NavigationViewItem> AllNavItems() =>
        Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>();

    private void ApplyNavLabels()
    {
        var title = WindowTitle();
        Title = title;
        try { AppTitle.Text = title; } catch { }
        foreach (var item in AllNavItems())
        {
            if (item.Tag is string tag && NavText.TryGetValue(tag, out var zh))
                item.Content = L.T(zh);
        }
        UpdateQueueNavItem();
    }

    private void UpdateQueueNavItem()
    {
        try
        {
            var q = TaskQueue.Current;
            if (q.ActiveCount > 0)
            {
                if (q.Items.Count <= 1)
                {
                    var pct = (int)Math.Round(q.OverallProgress * 100);
                    QueueNavItem.Content = L.F("任务 · {0}%", "Tasks · {0}%", pct);
                }
                else
                {
                    QueueNavItem.Content = L.F("任务 ({0}/{1})", "Tasks ({0}/{1})", q.CompletedCount, q.Items.Count);
                }
            }
            else if (q.FailedCount > 0)
            {
                QueueNavItem.Content = L.F("任务 · 失败 {0}", "Tasks · {0} failed", q.FailedCount);
            }
            else if (q.Items.Count > 0)
            {
                QueueNavItem.Content = L.F("任务 ({0})", "Tasks ({0})", q.Items.Count);
            }
            else
            {
                QueueNavItem.Content = L.T("任务队列");
            }
            UpdateTrayTooltip();
        }
        catch { }
    }

    private void UpdateTrayTooltip()
    {
        if (_trayIcon is null || _closed) return;
        var baseTitle = WindowTitle();
        var q = TaskQueue.Current;
        string tip;
        if (q.ActiveCount > 0)
        {
            tip = q.Items.Count <= 1
                ? $"{baseTitle} · {(int)Math.Round(q.OverallProgress * 100)}%"
                : $"{baseTitle} · {q.CompletedCount}/{q.Items.Count}";
        }
        else if (q.FailedCount > 0)
        {
            tip = L.F("{0} · 失败 {1}", "{0} · {1} failed", baseTitle, q.FailedCount);
        }
        else
        {
            tip = baseTitle;
        }
        _trayIcon.UpdateTooltip(tip);
    }

    // =========================================================================
    // Missing-FFmpeg onboarding banner
    // =========================================================================

    public void RefreshFfmpegBanner()
    {
        if (Tools.HasFfmpeg)
        {
            BannerHost.Visibility = Visibility.Collapsed;
            BannerHost.Children.Clear();
            _bannerDlBtn = null;
            _bannerProg = null;
            _bannerDlStatus = null;
            return;
        }
        BuildBanner();
    }

    private void OnGlobalDownloadProgress(string component, ToolDownloader.DownloadProgress p)
    {
        if (component != "ffmpeg" || _closed) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed || _bannerProg == null || _bannerDlStatus == null || _bannerDlBtn == null) return;
            _bannerDlBtn.Content = L.T("取消下载");
            _bannerProg.Visibility = Visibility.Visible;
            _bannerProg.IsIndeterminate = p.Fraction <= 0;
            _bannerProg.Value = p.Fraction;
            var mb = p.TotalBytes is > 0
                ? $" ({p.BytesReceived / 1024.0 / 1024.0:0.0} / {p.TotalBytes.Value / 1024.0 / 1024.0:0.0} MB)"
                : "";
            _bannerDlStatus.Visibility = Visibility.Visible;
            _bannerDlStatus.Text = p.Stage + mb;
        });
    }

    private void OnGlobalDownloadFinished(string component, bool succeeded, bool cancelled, string? errorMsg)
    {
        if (component != "ffmpeg" || _closed) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            if (succeeded)
            {
                RefreshFfmpegBanner();
                return;
            }
            if (_bannerDlBtn != null) _bannerDlBtn.Content = L.T("一键下载 FFmpeg");
            if (_bannerProg != null) _bannerProg.Visibility = Visibility.Collapsed;
            if (_bannerDlStatus != null)
            {
                _bannerDlStatus.Visibility = Visibility.Visible;
                _bannerDlStatus.Text = cancelled
                    ? L.T("已取消下载")
                    : L.T("失败") + ": " + (errorMsg ?? L.T("未知错误"));
            }
        });
    }

    private void BuildBanner()
    {
        BannerHost.Children.Clear();
        _bannerDlBtn = null;
        _bannerProg = null;
        _bannerDlStatus = null;
        if (Tools.HasFfmpeg)
        {
            BannerHost.Visibility = Visibility.Collapsed;
            return;
        }

        var dlBtn = Ui.PrimaryBtn("一键下载 FFmpeg", 148);
        var setBtn = Ui.Btn("组件中心", 100);
        var prog = new ProgressBar { Minimum = 0, Maximum = 1, Height = 4, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0) };
        var dlStatus = Ui.Hint("");
        dlStatus.Visibility = Visibility.Collapsed;
        _bannerDlBtn = dlBtn;
        _bannerProg = prog;
        _bannerDlStatus = dlStatus;

        // Reconnect UI immediately if FFmpeg is already downloading (e.g. after runtime language switch).
        if (ToolDownloader.IsDownloading && ToolDownloader.ActiveComponent == "ffmpeg")
        {
            dlBtn.Content = L.T("取消下载");
            prog.Visibility = Visibility.Visible;
            if (ToolDownloader.LastProgress is { } lp)
            {
                prog.IsIndeterminate = lp.Fraction <= 0;
                prog.Value = lp.Fraction;
                var mb = lp.TotalBytes is > 0
                    ? $" ({lp.BytesReceived / 1024.0 / 1024.0:0.0} / {lp.TotalBytes.Value / 1024.0 / 1024.0:0.0} MB)"
                    : "";
                dlStatus.Text = lp.Stage + mb;
                dlStatus.Visibility = Visibility.Visible;
            }
            else
            {
                prog.IsIndeterminate = true;
            }
        }

        setBtn.Click += (_, _) =>
        {
            SelectTab("settings");
            // The settings page may have just been created by the selection change; scroll after layout.
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_pages.TryGetValue("settings", out var p) && p is Pages.SettingsPage settingsPage)
                    settingsPage.ScrollToComponents();
            });
        };
        dlBtn.Click += async (_, _) =>
        {
            if (_downloadingFfmpeg || (ToolDownloader.IsDownloading && ToolDownloader.ActiveComponent == "ffmpeg"))
            {
                ToolDownloader.CancelActiveDownload();
                try { _bannerDlCts?.Cancel(); } catch { }
                return;
            }
            if (ToolDownloader.IsDownloading)
            {
                if (_bannerDlStatus != null)
                {
                    _bannerDlStatus.Visibility = Visibility.Visible;
                    _bannerDlStatus.Text = L.T("已有组件正在下载，请等待当前下载完成后再试。");
                }
                return;
            }
            _downloadingFfmpeg = true;
            _bannerDlCts?.Dispose();
            _bannerDlCts = new CancellationTokenSource();
            var ct = _bannerDlCts.Token;

            if (_bannerDlBtn != null) _bannerDlBtn.Content = L.T("取消下载");
            if (_bannerProg != null) { _bannerProg.Visibility = Visibility.Visible; _bannerProg.IsIndeterminate = true; }
            if (_bannerDlStatus != null) _bannerDlStatus.Visibility = Visibility.Visible;
            try
            {
                await ToolDownloader.DownloadFfmpegAsync(
                    onProgress: null, ct, App.Settings.FfmpegDownloadSource, App.Settings.FfmpegMirrorUrl);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!_closed && ToolDownloader.ActiveComponent != "ffmpeg")
                {
                    if (_bannerDlBtn != null) _bannerDlBtn.Content = L.T("一键下载 FFmpeg");
                    if (_bannerProg != null) _bannerProg.Visibility = Visibility.Collapsed;
                    if (_bannerDlStatus != null)
                    {
                        _bannerDlStatus.Visibility = Visibility.Visible;
                        _bannerDlStatus.Text = L.T("失败") + ": " + ex.Message;
                    }
                }
            }
            finally
            {
                _downloadingFfmpeg = false;
                _bannerDlCts?.Dispose();
                _bannerDlCts = null;
            }
        };

        var bar = new InfoBar
        {
            IsOpen = true,
            IsClosable = true,
            Severity = InfoBarSeverity.Warning,
            Title = L.T("提示"),
            Message = L.T("未检测到 FFmpeg，音视频功能需要 FFmpeg / FFprobe。"),
            Content = new StackPanel
            {
                Spacing = 4,
                Margin = new Thickness(0, 0, 0, 8),
                Children = { Ui.HStack(8, dlBtn, setBtn), prog, dlStatus },
            },
        };
        bar.Closed += (_, _) => BannerHost.Visibility = Visibility.Collapsed;

        BannerHost.Visibility = Visibility.Visible;
        BannerHost.Children.Add(bar);
    }

    // =========================================================================
    // On-demand Task Queue Popup Window & Taskbar Progress
    // =========================================================================

    private void OnQueueOpenedRequested(QueueItem item)
    {
        ScheduleShowQueueWindow(item);
    }

    private void ScheduleShowQueueWindow(QueueItem? focusItem = null)
    {
        if (_closed) return;
        if (focusItem != null) _pendingQueueFocusItem = focusItem;
        if (_queueShowScheduled) return;
        _queueShowScheduled = true;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _queueShowScheduled = false;
            var item = _pendingQueueFocusItem;
            _pendingQueueFocusItem = null;
            if (!_closed) ShowQueueWindow(item);
        });
    }

    public void ShowQueueWindow(QueueItem? focusItem = null)
    {
        if (_closed) return;
        if (_queueWindow is null)
        {
            var win = new TaskQueueWindow(this);
            _queueWindow = win;
            win.Closed += (_, _) =>
            {
                if (ReferenceEquals(_queueWindow, win))
                    _queueWindow = null;
                UpdateTaskbarProgress();
            };
            win.RestoreAndBringToFront();
        }
        else
        {
            _queueWindow.FocusItem(focusItem);
        }
    }

    private void OnQueueSummaryChanged()
    {
        UpdateTaskbarProgress();
        UpdateQueueNavItem();
    }

    private void UpdateTaskbarProgress()
    {
        if (_hwnd == IntPtr.Zero) return;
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
        else if (q.FailedCount > 0 && _queueWindow != null)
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
    // Post-queue completion actions (including cancellable 30s shutdown)
    // =========================================================================

    private async void OnAllJobsCompleted(string action, string? lastOutputPath)
    {
        try
        {
            switch (action)
            {
                case "open_folder":
                    if (!string.IsNullOrEmpty(lastOutputPath))
                        Runner.RevealInExplorer(lastOutputPath);
                    break;
                case "sound":
                    MessageBeep(0x00000040);
                    break;
                case "sleep":
                    RestoreFromTray();
                    if (await Ui.ShowConfirmAsync("队列完成", "所有任务已完成，是否立即使电脑休眠？", "立即休眠", "取消"))
                        SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false);
                    break;
                case "shutdown":
                    RestoreFromTray();
                    await RunShutdownCountdownAsync();
                    break;
            }
        }
        catch { }
    }

    private async Task RunShutdownCountdownAsync()
    {
        if (Content is not FrameworkElement root || root.XamlRoot is null) return;
        int remaining = 30;
        var msg = new TextBlock
        {
            Text = L.F("所有任务已完成，电脑将在 {0} 秒后关机。", "All tasks finished. Shutting down in {0} seconds.", remaining),
            TextWrapping = TextWrapping.Wrap,
        };
        var dlg = new ContentDialog
        {
            Title = L.T("准备关机"),
            Content = msg,
            CloseButtonText = L.T("取消关机"),
            RequestedTheme = Root.RequestedTheme,
            XamlRoot = root.XamlRoot,
        };

        var cancelled = false;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += (_, _) =>
        {
            remaining--;
            if (remaining <= 0)
            {
                timer.Stop();
                dlg.Hide();
                if (!cancelled)
                {
                    try { Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0") { UseShellExecute = false, CreateNoWindow = true }); }
                    catch { }
                }
            }
            else
            {
                msg.Text = L.F("所有任务已完成，电脑将在 {0} 秒后关机。", "All tasks finished. Shutting down in {0} seconds.", remaining);
            }
        };
        try
        {
            await Ui.ShowCustomDialogAsync(dlg, beforeShow: () => timer.Start(), afterHide: () => timer.Stop());
            if (remaining > 0) cancelled = true;
        }
        catch { cancelled = true; }
        finally { timer.Stop(); }
    }

    // =========================================================================
    // Theme & Language (Theme updates live via ThemeResource — ZERO state loss!)
    // =========================================================================

    public void ApplyTheme()
    {
        var setting = App.Settings.Theme;
        var theme = setting switch
        {
            "浅色" => ElementTheme.Light,
            "深色" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        Root.RequestedTheme = theme;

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

        _queueWindow?.ApplyTheme();
    }

    /// <summary>Re-localizes shell, banner, popup queue window, and pages while keeping all inputs/queues in AppState.</summary>
    public void ApplyLanguage()
    {
        ApplyNavLabels();
        BuildBanner();
        TaskQueue.Current.RefreshLanguage();
        _queueWindow?.ApplyLanguage();
        _pages.Clear();
        RebuildCurrentPage();
    }

    private void RebuildCurrentPage()
    {
        if (Nav.SelectedItem is not NavigationViewItem { Tag: string key }) return;
        _pages.Clear();
        Host.Children.Clear();
        var page = CreatePage(key);
        _pages[key] = page;
        Host.Children.Add(page);
    }

    private static UserControl CreatePage(string key) => key switch
    {
        "video" => new VideoPage(),
        "audio" => new AudioPage(),
        "common" => new CommonPage(),
        "mux" => new MuxPage(),
        "extract" => new ExtractPage(),
        "avs" => new AvsPage(),
        "mediainfo" => new MediaInfoPage(),
        "settings" => new SettingsPage(),
        _ => new HelpPage(),
    };

    private void Nav_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is NavigationViewItem { Tag: "queue" })
            ScheduleShowQueueWindow();
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem { Tag: string key } || key == "queue") return;
        try
        {
            var switchSw = Stopwatch.StartNew();
            bool created = !_pages.TryGetValue(key, out var page);
            if (created)
            {
                // Cache only the current page: page state lives in AppState / App.Settings, so the
                // previous page can be released to the GC (visiting all 9 pages used to keep ~30 MB
                // of private memory alive). Clear Host before creating the next page so the old
                // page's Unloaded unsubscribes static events and persists state first.
                _pages.Clear();
                Host.Children.Clear();
                page = CreatePage(key);
                _pages[key] = page;
            }
            var constructMs = switchSw.Elapsed.TotalMilliseconds;
            if (Host.Children.Count != 1 || !ReferenceEquals(Host.Children[0], page))
            {
                Host.Children.Clear();
                Host.Children.Add(page);
            }
            CollectReleasedPage();
            MeasureFirstFrame(key, created ? constructMs : 0, switchSw);
        }
        catch (Exception ex)
        {
            App.Trace($"page {key} failed: {ex}");
            throw;
        }
    }

    // First-frame baseline: the first CompositionTarget.Rendering tick after a page was attached
    // is the moment the new page actually reaches the screen. Only one hook is kept; a newer
    // switch before the tick simply replaces the pending sample.
    private string? _frameKey;
    private double _frameConstructMs;
    private Stopwatch? _frameSw;
    private bool _frameHooked;

    private void MeasureFirstFrame(string key, double constructMs, Stopwatch switchSw)
    {
        _frameKey = key;
        _frameConstructMs = constructMs;
        _frameSw = switchSw;
        if (_frameHooked) return;
        _frameHooked = true;
        CompositionTarget.Rendering += OnFrameRendering;
    }

    private void OnFrameRendering(object? sender, object e)
    {
        CompositionTarget.Rendering -= OnFrameRendering;
        _frameHooked = false;
        if (_closed || _frameKey is null || _frameSw is null) return;
        PerfTrace.RecordPageSwitch(_frameKey, _frameConstructMs, _frameSw.Elapsed.TotalMilliseconds);
        _frameKey = null;
        _frameSw = null;
    }

    private static int _gcQueued;

    private static readonly bool ForceGcOnNavigate = Array.IndexOf(Environment.GetCommandLineArgs(), "--force-gc-nav") >= 0;

    /// <summary>
    /// Diagnostic-only GC hook (enabled solely via --force-gc-nav). During normal navigation the
    /// .NET runtime manages collection without blocking the UI thread with full compacting pauses.
    /// </summary>
    private static void CollectReleasedPage()
    {
        if (!ForceGcOnNavigate) return;
        if (Interlocked.Exchange(ref _gcQueued, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300).ConfigureAwait(false);
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }
            finally { Interlocked.Exchange(ref _gcQueued, 0); }
        });
    }

    public int SelectedTabIndex
    {
        get
        {
            var key = (Nav.SelectedItem as NavigationViewItem)?.Tag as string;
            return key is null ? 0 : Array.IndexOf(Order, key);
        }
    }

    public void SelectTab(int index)
    {
        if (index < 0 || index >= Order.Length) return;
        SelectTab(Order[index]);
    }

    public void SelectTab(string key)
    {
        var item = AllNavItems().FirstOrDefault(i => (i.Tag as string) == key);
        if (item != null) Nav.SelectedItem = item;
    }

    // =========================================================================
    // Window placement, DPI, and clean teardown
    // =========================================================================

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        try { _bannerDlCts?.Cancel(); } catch { }
        _bannerDlCts?.Dispose();
        _bannerDlCts = null;
        if (_saveBoundsTimer is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnSaveBoundsTick;
            _saveBoundsTimer = null;
        }
        TaskQueue.Current.SummaryChanged -= OnQueueSummaryChanged;
        TaskQueue.Current.QueueOpenedRequested -= OnQueueOpenedRequested;
        TaskQueue.Current.AllJobsCompleted -= OnAllJobsCompleted;
        ToolDownloader.DownloadProgressChanged -= OnGlobalDownloadProgress;
        ToolDownloader.DownloadFinished -= OnGlobalDownloadFinished;
        Runner.ShellErrorHandler = null;
        ToolDownloader.CancelActiveDownload();
        TaskQueue.Current.CancelAll();
        Runner.KillAllSync(1500);

        _queueWindow?.ForceClose();
        _queueWindow = null;

        _trayIcon?.Dispose();
        _trayIcon = null;

        AppWindow.Changed -= OnAppWindowChanged;
        AppWindow.Closing -= OnAppWindowClosing;
        Root.Loaded -= OnRootLoaded;
        if (_hookedXamlRoot is { } xamlRoot)
        {
            xamlRoot.Changed -= OnXamlRootChanged;
            _hookedXamlRoot = null;
        }

        CompositionTarget.Rendering -= OnFrameRendering;
        _frameHooked = false;
        _frameKey = null;
        _frameSw = null;
        Host.Children.Clear();
        _pages.Clear();
        SaveWindowPlacement();
        AppSettings.FlushPendingSaves();
        if (App.Settings.CleanupTempOnExit) AppPaths.CleanupSessionTemp();
        App.ReleaseSingleInstance();
    }

    public void MinimizeToTray()
    {
        if (_closed) return;
        if (_trayIcon is not null && !_trayIcon.IsActive)
            _trayIcon.Show();
        if (_trayIcon is null || !_trayIcon.IsActive)
        {
            if (AppWindow.Presenter is OverlappedPresenter op)
                op.Minimize();
            App.Trace("MainWindow: tray icon unavailable, falling back to taskbar minimize");
            return;
        }
        _saveBoundsTimer?.Stop();
        CaptureWindowPlacement();
        SaveWindowPlacement();
        AppWindow.Hide();
    }

    private void EnsureVisibleForDialog()
    {
        if (_closed) return;
        if (!AppWindow.IsVisible ||
            (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }))
        {
            RestoreFromTray();
        }
    }

    public void RestoreFromTray()
    {
        if (_closed) return;
        try
        {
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

    private void ShowTaskQueueFromTray()
    {
        if (_closed) return;
        ShowQueueWindow();
    }

    private void RequestExitFromTray()
    {
        if (_closed || _stoppingForExit) return;
        if (TaskQueue.Current.ActiveCount == 0)
        {
            _saveBoundsTimer?.Stop();
            CaptureWindowPlacement();
            SaveWindowPlacement();
            _forceClosing = true;
            _queueWindow?.ForceClose();
            try { Close(); } catch { }
            return;
        }

        RestoreFromTray();
        if (_confirmingClose) return;
        if (Root.XamlRoot is null)
            _ = StopTasksAndForceCloseAsync();
        else
            _ = ConfirmCloseWithActiveTasksAsync();
    }

    private void SyncSettingsCloseBehavior()
    {
        if (_pages.TryGetValue("settings", out var page) && page is SettingsPage settingsPage)
            settingsPage.SyncCloseBehaviorFromSettings();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_stoppingForExit)
        {
            args.Cancel = true;
            return;
        }
        if (_forceClosing)
        {
            _saveBoundsTimer?.Stop();
            CaptureWindowPlacement();
            SaveWindowPlacement();
            return;
        }

        switch (App.Settings.CloseBehavior)
        {
            case AppSettings.CloseBehaviorMinimizeToTray:
                args.Cancel = true;
                MinimizeToTray();
                return;
            case AppSettings.CloseBehaviorExit:
                if (TaskQueue.Current.ActiveCount > 0)
                {
                    args.Cancel = true;
                    if (!_confirmingClose)
                        _ = ConfirmCloseWithActiveTasksAsync();
                    return;
                }
                _saveBoundsTimer?.Stop();
                CaptureWindowPlacement();
                SaveWindowPlacement();
                return;
            default:
                args.Cancel = true;
                if (!_confirmingClose)
                    _ = PromptCloseBehaviorAsync();
                return;
        }
    }

    private async Task PromptCloseBehaviorAsync()
    {
        if (_confirmingClose || _stoppingForExit || _closed || Root.XamlRoot is null) return;
        _confirmingClose = true;
        try
        {
            EnsureVisibleForDialog();
            var active = TaskQueue.Current.ActiveCount;
            var message = active > 0
                ? L.F(
                    "当前还有 {0} 个任务正在运行或等待。选择「最小化到托盘」可在后台继续运行，选择「直接退出」将停止所有任务。",
                    "There are still {0} active or pending task(s). Minimizing to tray keeps them running in the background; exiting directly will cancel all tasks.",
                    active)
                : L.T("点击关闭按钮时，你希望如何处理？");

            var minimizeRadio = Ui.Radio("最小化到托盘", "CloseBehaviorChoice", true);
            var exitRadio = Ui.Radio("直接退出", "CloseBehaviorChoice", false);
            var rememberChk = Ui.Chk("不再提示", false);
            var body = new StackPanel
            {
                Spacing = 8,
                MinWidth = 380,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    Ui.VStack(2, minimizeRadio, exitRadio),
                    rememberChk,
                    Ui.Hint("可在「设置 → 常规与外观」中随时更改此选项。"),
                },
            };

            var dlg = new ContentDialog
            {
                Title = L.T("关闭主窗口"),
                Content = body,
                MinWidth = 440,
                PrimaryButtonText = L.T("确认"),
                CloseButtonText = L.T("取消"),
                DefaultButton = ContentDialogButton.Primary,
                RequestedTheme = Root.RequestedTheme,
                XamlRoot = Root.XamlRoot,
            };
            if (S.AppStyle("AccentButtonStyle") is { } accentStyle)
                dlg.PrimaryButtonStyle = accentStyle;

            var res = await Ui.ShowCustomDialogAsync(dlg, beforeShow: EnsureVisibleForDialog);
            if (_closed || res != ContentDialogResult.Primary) return;

            if (exitRadio.IsChecked == true)
            {
                if (rememberChk.IsChecked == true)
                {
                    App.Settings.CloseBehavior = AppSettings.CloseBehaviorExit;
                    App.Settings.Save();
                    SyncSettingsCloseBehavior();
                }
                if (TaskQueue.Current.ActiveCount > 0)
                {
                    await StopTasksAndForceCloseAsync();
                }
                else
                {
                    _saveBoundsTimer?.Stop();
                    CaptureWindowPlacement();
                    SaveWindowPlacement();
                    _forceClosing = true;
                    _queueWindow?.ForceClose();
                    try { Close(); } catch { }
                }
            }
            else
            {
                if (rememberChk.IsChecked == true)
                {
                    App.Settings.CloseBehavior = AppSettings.CloseBehaviorMinimizeToTray;
                    App.Settings.Save();
                    SyncSettingsCloseBehavior();
                }
                MinimizeToTray();
            }
        }
        catch
        {
            _stoppingForExit = false;
        }
        finally { _confirmingClose = false; }
    }

    private async Task ConfirmCloseWithActiveTasksAsync()
    {
        if (_confirmingClose || _stoppingForExit || _closed || Root.XamlRoot is null) return;
        _confirmingClose = true;
        try
        {
            EnsureVisibleForDialog();
            var active = TaskQueue.Current.ActiveCount;
            if (active == 0)
            {
                _forceClosing = true;
                try { Close(); } catch { }
                return;
            }
            var dlg = new ContentDialog
            {
                Title = L.T("任务正在进行"),
                Content = new TextBlock
                {
                    Text = L.F(
                        "当前还有 {0} 个任务正在运行或等待，关闭主窗口将停止所有任务并退出。",
                        "There are still {0} active or pending task(s). Closing the main window will cancel all tasks and exit.",
                        active),
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = L.T("停止任务并退出"),
                CloseButtonText = L.T("继续运行"),
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = Root.RequestedTheme,
                XamlRoot = Root.XamlRoot,
            };
            var res = await Ui.ShowCustomDialogAsync(dlg, beforeShow: EnsureVisibleForDialog);
            if (res == ContentDialogResult.Primary)
                await StopTasksAndForceCloseAsync();
        }
        catch
        {
            _stoppingForExit = false;
        }
        finally { _confirmingClose = false; }
    }

    private async Task StopTasksAndForceCloseAsync()
    {
        if (_stoppingForExit || _closed) return;
        _stoppingForExit = true;
        try
        {
            _saveBoundsTimer?.Stop();
            CaptureWindowPlacement();
            SaveWindowPlacement();
            ToolDownloader.CancelActiveDownload();
            await TaskQueue.Current.CancelAllAndWaitAsync(TimeSpan.FromSeconds(4));
            _stoppingForExit = false;
            _forceClosing = true;
            _queueWindow?.ForceClose();
            try { Close(); } catch { }
        }
        catch
        {
            _stoppingForExit = false;
        }
    }

    private void OnSaveBoundsTick(DispatcherQueueTimer sender, object args) => SaveWindowPlacement();

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!_sizedOnce || _restoringWindow || _startCompact) return;
        if (!(args.DidSizeChange || args.DidPositionChange || args.DidPresenterChange)) return;
        if (args.DidPositionChange) ApplyMinimumWindowSize();
        if (CaptureWindowPlacement() && _saveBoundsTimer is { } timer)
        {
            timer.Stop();
            timer.Start();
        }
    }

    private bool CaptureWindowPlacement()
    {
        if (_startCompact || !AppWindow.IsVisible) return false;
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter op)
            {
                if (op.State == OverlappedPresenterState.Minimized) return false;
                if (op.State == OverlappedPresenterState.Maximized)
                {
                    _windowMaximized = true;
                    return _hasNormalBounds;
                }
                _windowMaximized = false;
            }
            var sz = AppWindow.Size;
            var pos = AppWindow.Position;
            if (sz.Width > 0 && sz.Height > 0 && pos.X > -30000 && pos.Y > -30000)
            {
                var scale = GetWindowScale();
                _lastNormalX = pos.X;
                _lastNormalY = pos.Y;
                _lastNormalLogicalW = Math.Max(MinLogicalWidth, (int)Math.Round(sz.Width / scale));
                _lastNormalLogicalH = Math.Max(MinLogicalHeight, (int)Math.Round(sz.Height / scale));
                _hasNormalBounds = true;
            }
        }
        catch { }
        return _hasNormalBounds;
    }

    private void SaveWindowPlacement()
    {
        if (_startCompact || !_hasNormalBounds) return;
        var s = App.Settings;
        if (s.WindowWidth == _lastNormalLogicalW && s.WindowHeight == _lastNormalLogicalH &&
            s.WindowX == _lastNormalX && s.WindowY == _lastNormalY && s.WindowMaximized == _windowMaximized)
            return;
        s.WindowWidth = _lastNormalLogicalW;
        s.WindowHeight = _lastNormalLogicalH;
        s.WindowX = _lastNormalX;
        s.WindowY = _lastNormalY;
        s.WindowMaximized = _windowMaximized;
        s.Save();
    }

    private void RestoreOrInitializeWindow()
    {
        _restoringWindow = true;
        try
        {
            var s = App.Settings;
            if (!_startCompact && s.WindowWidth is > 0 and var savedW && s.WindowHeight is > 0 and var savedH)
            {
                var scale = GetWindowScale();
                bool hasWork = TryGetWorkAreaForPoint(s.WindowX, s.WindowY, out var work);
                var (minW, minH) = ComputeMinimumPhysicalSize(scale, work, hasWork);
                int w = Math.Max(minW, (int)Math.Round(savedW * scale));
                int h = Math.Max(minH, (int)Math.Round(savedH * scale));
                if (hasWork)
                {
                    w = Math.Min(w, work.Width);
                    h = Math.Min(h, work.Height);
                    int x = s.WindowX.HasValue ? Math.Clamp(s.WindowX.Value, work.X, work.X + Math.Max(0, work.Width - w))
                                               : work.X + Math.Max(0, (work.Width - w) / 2);
                    int y = s.WindowY.HasValue ? Math.Clamp(s.WindowY.Value, work.Y, work.Y + Math.Max(0, work.Height - h))
                                               : work.Y + Math.Max(0, (work.Height - h) / 2);
                    AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
                    _lastNormalX = x; _lastNormalY = y;
                }
                else
                {
                    AppWindow.Resize(new SizeInt32(w, h));
                }
                _lastNormalLogicalW = Math.Max(MinLogicalWidth, savedW);
                _lastNormalLogicalH = Math.Max(MinLogicalHeight, savedH);
                _hasNormalBounds = true;
                if (s.WindowMaximized && AppWindow.Presenter is OverlappedPresenter op)
                {
                    op.Maximize();
                    _windowMaximized = true;
                }
                return;
            }
            ResizeForDpi(_startCompact ? CompactLogicalWidth : DefaultLogicalWidth, DefaultLogicalHeight);
            if (!_startCompact) CaptureWindowPlacement();
        }
        catch { ResizeForDpi(DefaultLogicalWidth, DefaultLogicalHeight); }
        finally { _restoringWindow = false; }
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        EnsureXamlRootHooked();
        ApplyMinimumWindowSize();
    }

    private void EnsureXamlRootHooked()
    {
        if (Root.XamlRoot is { } xr && _hookedXamlRoot is null)
        {
            _hookedXamlRoot = xr;
            xr.Changed += OnXamlRootChanged;
        }
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => ApplyMinimumWindowSize();

    private double GetWindowScale()
    {
        try
        {
            var hwnd = _hwnd != IntPtr.Zero ? _hwnd : WinRT.Interop.WindowNative.GetWindowHandle(this);
            uint dpi = GetDpiForWindow(hwnd);
            if (dpi > 0) return dpi / 96.0;
        }
        catch { }
        return Root.XamlRoot?.RasterizationScale is > 0 and var r ? r : 1.0;
    }

    private bool TryGetWorkArea(out RectInt32 work)
    {
        try
        {
            work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            return work.Width > 0 && work.Height > 0;
        }
        catch { work = default; return false; }
    }

    private bool TryGetWorkAreaForPoint(int? x, int? y, out RectInt32 work)
    {
        if (x.HasValue && y.HasValue)
        {
            try
            {
                var da = DisplayArea.GetFromPoint(new PointInt32(x.Value + 40, y.Value + 40), DisplayAreaFallback.Nearest);
                work = da.WorkArea;
                if (work.Width > 0 && work.Height > 0) return true;
            }
            catch { }
        }
        return TryGetWorkArea(out work);
    }

    private (int MinW, int MinH) ComputeMinimumPhysicalSize(double scale, RectInt32 work, bool hasWork)
    {
        var minW = (int)Math.Round(MinLogicalWidth * scale);
        var minH = (int)Math.Round(MinLogicalHeight * scale);
        if (hasWork)
        {
            var margin = (int)Math.Round(24 * scale);
            minW = Math.Min(minW, Math.Max(320, work.Width - margin));
            minH = Math.Min(minH, Math.Max(320, work.Height - margin));
        }
        return (minW, minH);
    }

    private void ApplyMinimumWindowSize(bool force = false)
    {
        try
        {
            if (AppWindow.Presenter is not OverlappedPresenter op) return;
            op.IsResizable = true;
            var scale = GetWindowScale();
            var hasWork = TryGetWorkArea(out var work);
            if (!force && Math.Abs(scale - _lastMinScale) < 0.001 && work.Equals(_lastWorkArea)) return;
            _lastMinScale = scale;
            _lastWorkArea = work;
            var (minW, minH) = ComputeMinimumPhysicalSize(scale, work, hasWork);
            op.PreferredMinimumWidth = minW;
            op.PreferredMinimumHeight = minH;
        }
        catch { }
    }

    private void SyncPaneToWidth(double width)
    {
        if (width <= 0) return;
        var wide = width >= ExpandedThreshold;
        if (wide == _paneWide) return;
        _paneWide = wide;
        Nav.IsPaneOpen = wide;
    }

    public void LogLayout()
    {
        try
        {
            var root = Content as FrameworkElement;
            App.Trace($"layout: visible={AppWindow.IsVisible} root={root?.ActualWidth}x{root?.ActualHeight} win={AppWindow.Size.Width}x{AppWindow.Size.Height}");
        }
        catch { }
    }

    private void ResizeForDpi(int width, int height)
    {
        try
        {
            double scale = GetWindowScale();
            bool hasWork = TryGetWorkArea(out var work);
            var (minW, minH) = ComputeMinimumPhysicalSize(scale, work, hasWork);
            int w = (int)Math.Round(width * scale);
            int h = (int)Math.Round(height * scale);
            if (hasWork)
            {
                int margin = (int)Math.Round(24 * scale);
                w = Math.Max(minW, Math.Min(w, Math.Min(work.Width - margin, (int)Math.Round(work.Width * MaxStartupWidthRatio))));
                h = Math.Max(minH, Math.Min(h, Math.Min(work.Height - margin, (int)Math.Round(work.Height * MaxStartupHeightRatio))));
                AppWindow.MoveAndResize(new RectInt32(
                    work.X + Math.Max(0, (work.Width - w) / 2),
                    work.Y + Math.Max(0, (work.Height - h) / 2),
                    Math.Max(minW, w),
                    Math.Max(minH, h)));
            }
            else
            {
                AppWindow.Resize(new SizeInt32(Math.Max(minW, w), Math.Max(minH, h)));
            }
        }
        catch { }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool MessageBeep(uint uType);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSuspendState(
        [MarshalAs(UnmanagedType.Bool)] bool hibernate,
        [MarshalAs(UnmanagedType.Bool)] bool forceCritical,
        [MarshalAs(UnmanagedType.Bool)] bool disableWakeEvent);
}
