using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using MarukoToolbox.Pages;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.UI;

namespace MarukoToolbox;

public sealed partial class MainWindow : Window
{
    private static readonly string[] Order = { "video", "audio", "common", "mux", "extract", "avs", "mediainfo", "settings", "help" };
    private readonly Dictionary<string, UserControl> _pages = new();

    public MainWindow()
    {
        App.Trace("MainWindow: ctor start");
        InitializeComponent();
        App.Trace("MainWindow: InitializeComponent ok");
        Title = Core.L.T("小丸工具箱 Modern");

        // Modern Windows 11 chrome: the app draws into the title bar area and uses Mica as backdrop.
        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
            App.Trace("MainWindow: mica ok");
        }
        catch (Exception ex)
        {
            App.Trace("MainWindow: mica failed " + ex.Message);
        }

        try
        {
            var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "app-44.png");
            if (File.Exists(icon)) AppIcon.Source = new BitmapImage(new Uri(icon));
        }
        catch (Exception ex)
        {
            App.Trace("MainWindow: icon failed " + ex.Message);
        }

        ApplyTheme();

        // Resize only after the window has been activated: DisplayArea/AppWindow are not
        // reliable inside the constructor, which used to leave the window maximized.
        _startCompact = Array.IndexOf(Environment.GetCommandLineArgs(), "--compact") >= 0;
        _saveBoundsTimer = DispatcherQueue.CreateTimer();
        _saveBoundsTimer.Interval = TimeSpan.FromMilliseconds(500);
        _saveBoundsTimer.IsRepeating = false;
        _saveBoundsTimer.Tick += OnSaveBoundsTick;
        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnAppWindowClosing;
        Closed += OnWindowClosed;
        Root.Loaded += OnRootLoaded;
        Activated += (_, _) =>
        {
            if (_sizedOnce) return;
            _sizedOnce = true;
            ApplyMinimumWindowSize(force: true);
            EnsureXamlRootHooked();

            try
            {
                var icoPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
                if (System.IO.File.Exists(icoPath)) AppWindow.SetIcon(icoPath);
            }
            catch (Exception ex) { App.Trace("main icon failed: " + ex.Message); }

            RestoreOrInitializeWindow();
            SyncPaneToWidth(Nav.ActualWidth);
        };

        Root.ActualThemeChanged += (_, _) =>
        {
            if (_applyingTheme) return;
            Core.S.UseTheme(ResolveDark());
            DeferRebuild();
        };

        // PaneDisplayMode="Auto" (like DiskInfo): a wide window expands the pane, a narrow one
        // falls back to the compact icon rail. A manual collapse is not sticky: the next
        // width crossing re-syncs the pane.
        Nav.SizeChanged += (_, e) => SyncPaneToWidth(e.NewSize.Width);
        SyncPaneToWidth(Nav.ActualWidth);

        foreach (var item in AllNavItems())
        {
            if (item.Tag is string tag && NavText.TryGetValue(tag, out var zh)) item.Content = Core.L.T(zh);
        }
        try { AppTitle.Text = Core.L.T("小丸工具箱 Modern"); } catch { }
        Nav.SelectedItem = AllNavItems().First(i => (i.Tag as string) == "video");
        App.Trace("MainWindow: nav ok");
    }

    // Items live in MenuItems or FooterMenuItems (help/settings sit at the bottom).
    private IEnumerable<NavigationViewItem> AllNavItems() =>
        Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>();

    private static readonly Dictionary<string, string> NavText = new()
    {
        ["video"] = "视频",
        ["audio"] = "音频",
        ["common"] = "常用",
        ["mux"] = "封装",
        ["extract"] = "抽取",
        ["avs"] = "AVS",
        ["mediainfo"] = "MediaInfo",
        ["settings"] = "设置",
        ["help"] = "帮助",
    };

    /// <summary>Switches the whole shell (title, nav labels, every page) to the current language.</summary>
    public void ApplyLanguage()
    {
        Title = Core.L.T("小丸工具箱 Modern");
        try { AppTitle.Text = Core.L.T("小丸工具箱 Modern"); } catch { }
        foreach (var item in AllNavItems())
        {
            if (item.Tag is string tag && NavText.TryGetValue(tag, out var zh)) item.Content = Core.L.T(zh);
        }

        _pages.Clear();
        RebuildCurrentPage();
    }
    private const int DefaultLogicalWidth = 940;
    private const int CompactLogicalWidth = 760;
    private const int DefaultLogicalHeight = 640;
    private const int MinLogicalWidth = 760;
    private const int MinLogicalHeight = 480;
    private const double MaxStartupWidthRatio = 0.85;
    private const double MaxStartupHeightRatio = 0.78;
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

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (_saveBoundsTimer is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnSaveBoundsTick;
            _saveBoundsTimer = null;
        }
        AppWindow.Changed -= OnAppWindowChanged;
        AppWindow.Closing -= OnAppWindowClosing;
        Root.Loaded -= OnRootLoaded;
        if (_hookedXamlRoot is { } xamlRoot)
        {
            xamlRoot.Changed -= OnXamlRootChanged;
            _hookedXamlRoot = null;
        }
        SaveWindowPlacement();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        _saveBoundsTimer?.Stop();
        CaptureWindowPlacement();
        SaveWindowPlacement();
    }

    private void OnSaveBoundsTick(DispatcherQueueTimer sender, object args)
    {
        SaveWindowPlacement();
    }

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
        if (_startCompact) return false;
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
        catch (Exception ex)
        {
            App.Trace("capture placement failed " + ex.Message);
        }
        return _hasNormalBounds;
    }

    private void SaveWindowPlacement()
    {
        if (_startCompact || !_hasNormalBounds) return;
        var s = App.Settings;
        if (s.WindowWidth == _lastNormalLogicalW &&
            s.WindowHeight == _lastNormalLogicalH &&
            s.WindowX == _lastNormalX &&
            s.WindowY == _lastNormalY &&
            s.WindowMaximized == _windowMaximized)
        {
            return;
        }

        s.WindowWidth = _lastNormalLogicalW;
        s.WindowHeight = _lastNormalLogicalH;
        s.WindowX = _lastNormalX;
        s.WindowY = _lastNormalY;
        s.WindowMaximized = _windowMaximized;
        s.Save();
        App.Trace($"placement saved: {_lastNormalLogicalW}x{_lastNormalLogicalH} at ({_lastNormalX},{_lastNormalY}) max={_windowMaximized}");
    }

    private bool TryGetWorkAreaForRect(RectInt32 rect, out RectInt32 work)
    {
        try
        {
            var area = DisplayArea.GetFromRect(rect, DisplayAreaFallback.Primary);
            work = area.WorkArea;
            if (work.Width > 0 && work.Height > 0) return true;
        }
        catch (Exception ex)
        {
            App.Trace("display area rect failed " + ex.Message);
        }
        return TryGetWorkArea(out work);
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
                RectInt32 work;
                bool hasWorkArea;
                if (s.WindowX.HasValue && s.WindowY.HasValue)
                {
                    var probe = new RectInt32(
                        s.WindowX.Value,
                        s.WindowY.Value,
                        Math.Max(1, (int)Math.Round(savedW * scale)),
                        Math.Max(1, (int)Math.Round(savedH * scale)));
                    hasWorkArea = TryGetWorkAreaForRect(probe, out work);
                }
                else
                {
                    hasWorkArea = TryGetWorkArea(out work);
                }

                var (minW, minH) = ComputeMinimumPhysicalSize(scale, work, hasWorkArea);
                int w = (int)Math.Round(savedW * scale);
                int h = (int)Math.Round(savedH * scale);
                if (hasWorkArea)
                {
                    w = Math.Clamp(w, minW, work.Width);
                    h = Math.Clamp(h, minH, work.Height);
                }
                else
                {
                    w = Math.Max(minW, w);
                    h = Math.Max(minH, h);
                }

                int x = 0, y = 0;
                if (hasWorkArea)
                {
                    if (s.WindowX.HasValue && s.WindowY.HasValue)
                    {
                        x = Math.Clamp(s.WindowX.Value, work.X, work.X + Math.Max(0, work.Width - w));
                        y = Math.Clamp(s.WindowY.Value, work.Y, work.Y + Math.Max(0, work.Height - h));
                    }
                    else
                    {
                        x = work.X + Math.Max(0, (work.Width - w) / 2);
                        y = work.Y + Math.Max(0, (work.Height - h) / 2);
                    }
                    AppWindow.Move(new PointInt32(x, y));

                    var newScale = GetWindowScale();
                    if (Math.Abs(newScale - scale) >= 0.001)
                    {
                        scale = newScale;
                        ApplyMinimumWindowSize(force: true);
                        (minW, minH) = ComputeMinimumPhysicalSize(scale, work, hasWorkArea);
                        w = Math.Clamp((int)Math.Round(savedW * scale), minW, work.Width);
                        h = Math.Clamp((int)Math.Round(savedH * scale), minH, work.Height);
                        x = Math.Clamp(x, work.X, work.X + Math.Max(0, work.Width - w));
                        y = Math.Clamp(y, work.Y, work.Y + Math.Max(0, work.Height - h));
                        AppWindow.Move(new PointInt32(x, y));
                    }
                }

                AppWindow.Resize(new SizeInt32(w, h));
                _lastNormalX = x;
                _lastNormalY = y;
                _lastNormalLogicalW = Math.Max(MinLogicalWidth, savedW);
                _lastNormalLogicalH = Math.Max(MinLogicalHeight, savedH);
                _hasNormalBounds = true;
                _windowMaximized = false;

                if (s.WindowMaximized && AppWindow.Presenter is OverlappedPresenter op)
                {
                    op.Maximize();
                    _windowMaximized = true;
                }

                if (!AppWindow.IsVisible) AppWindow.Show();
                App.Trace($"placement restored: {w}x{h} at ({x},{y}) logical={savedW}x{savedH} max={_windowMaximized} @{scale:0.##}");
                return;
            }

            ResizeForDpi(_startCompact ? CompactLogicalWidth : DefaultLogicalWidth, DefaultLogicalHeight);
            if (!_startCompact) CaptureWindowPlacement();
        }
        catch (Exception ex)
        {
            App.Trace("restore placement failed " + ex.Message);
            ResizeForDpi(_startCompact ? CompactLogicalWidth : DefaultLogicalWidth, DefaultLogicalHeight);
        }
        finally
        {
            _restoringWindow = false;
        }
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        EnsureXamlRootHooked();
        ApplyMinimumWindowSize();
    }

    private void EnsureXamlRootHooked()
    {
        if (Root.XamlRoot is { } xamlRoot && _hookedXamlRoot is null)
        {
            _hookedXamlRoot = xamlRoot;
            xamlRoot.Changed += OnXamlRootChanged;
        }
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        ApplyMinimumWindowSize();
    }

    private double GetWindowScale()
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            uint dpi = GetDpiForWindow(hwnd);
            if (dpi > 0) return dpi / 96.0;
        }
        catch { }

        var rasterScale = Root.XamlRoot?.RasterizationScale ?? 0;
        return rasterScale > 0 ? rasterScale : 1.0;
    }

    private bool TryGetWorkArea(out RectInt32 work)
    {
        try
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            work = area.WorkArea;
            return work.Width > 0 && work.Height > 0;
        }
        catch (Exception ex)
        {
            App.Trace("display area failed " + ex.Message);
            work = default;
            return false;
        }
    }

    private (int MinW, int MinH) ComputeMinimumPhysicalSize(double scale, RectInt32 work, bool hasWorkArea)
    {
        var minW = (int)Math.Round(MinLogicalWidth * scale);
        var minH = (int)Math.Round(MinLogicalHeight * scale);
        if (hasWorkArea)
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
            if (!op.IsResizable) op.IsResizable = true;

            var scale = GetWindowScale();
            var hasWorkArea = TryGetWorkArea(out var work);
            if (!force &&
                Math.Abs(scale - _lastMinScale) < 0.001 &&
                work.X == _lastWorkArea.X &&
                work.Y == _lastWorkArea.Y &&
                work.Width == _lastWorkArea.Width &&
                work.Height == _lastWorkArea.Height)
            {
                return;
            }

            _lastMinScale = scale;
            _lastWorkArea = work;

            var (minW, minH) = ComputeMinimumPhysicalSize(scale, work, hasWorkArea);
            op.PreferredMinimumWidth = minW;
            op.PreferredMinimumHeight = minH;
            App.Trace($"min size: {minW}x{minH} @{scale:0.##}");
        }
        catch (Exception ex)
        {
            App.Trace("min size failed " + ex.Message);
        }
    }

    private void SyncPaneToWidth(double width)
    {
        if (width <= 0) return;
        var wide = width >= ExpandedThreshold;
        App.Trace($"pane sync: width={width:0.0} wide={wide} win={AppWindow.Size.Width}");
        if (wide == _paneWide) return;
        _paneWide = wide;
        Nav.IsPaneOpen = wide;
    }

    private bool _applyingTheme;
    private int _rebuildQueued;

    private static bool ResolveDark()
    {
        var setting = App.Settings.Theme;
        if (setting == "深色") return true;
        if (setting == "浅色") return false;
        return SystemPrefersDark();
    }

    /// <summary>Rebuild after the theme change has actually propagated, otherwise controls keep the old palette.</summary>
    private void DeferRebuild()
    {
        if (System.Threading.Interlocked.Exchange(ref _rebuildQueued, 1) == 1) return;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            System.Threading.Interlocked.Exchange(ref _rebuildQueued, 0);
            Core.S.UseTheme(ResolveDark());
            if (_pages.Count > 0) RebuildCurrentPage();
        });
    }

    /// <summary>Applies the 外观 setting (跟随系统 / 浅色 / 深色) to the whole window.</summary>
    public void ApplyTheme()
    {
        _applyingTheme = true;
        var setting = App.Settings.Theme;
        var theme = setting switch
        {
            "浅色" => ElementTheme.Light,
            "深色" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        Root.RequestedTheme = theme;
        var dark = ResolveDark();
        Core.S.UseTheme(dark);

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
            App.Trace("MainWindow: theme " + setting);
        }
        catch (Exception ex)
        {
            App.Trace("MainWindow: titlebar theme failed " + ex.Message);
        }

        _applyingTheme = false;
        if (_pages.Count > 0) DeferRebuild();
    }

    private static bool SystemPrefersDark()
    {
        try
        {
            var bg = new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
            return bg.R < 128;
        }
        catch { return false; }
    }

    /// <summary>Pages are built in C#, so the palette change only reaches them after a rebuild.</summary>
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

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem { Tag: string key }) return;
        try
        {
            if (!_pages.TryGetValue(key, out var page))
            {
                App.Trace($"page: {key} building");
                page = CreatePage(key);
                _pages[key] = page;
                App.Trace($"page: {key} built");
            }

            Host.Children.Clear();
            Host.Children.Add(page);
            App.Trace($"page: {key} shown");
        }
        catch (Exception ex)
        {
            App.Trace($"page {key} failed: {ex}");
            throw;
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    public int SelectedTabIndex
    {
        get
        {
            var item = Nav.SelectedItem as NavigationViewItem;
            var key = item?.Tag as string;
            return key is null ? 0 : Array.IndexOf(Order, key);
        }
    }

    public void SelectTab(int index)
    {
        if (index < 0 || index >= Order.Length) return;
        var key = Order[index];
        var item = AllNavItems().FirstOrDefault(i => (i.Tag as string) == key);
        if (item != null) Nav.SelectedItem = item;
    }

    /// <summary>Used by the settings page to jump back to a tab by key (e.g. "audio").</summary>
    public void SelectTab(string key)
    {
        var index = Array.IndexOf(Order, key);
        if (index >= 0) SelectTab(index);
    }

    public void LogLayout()
    {
        try
        {
            var root = Content as FrameworkElement;
            var scale = Content?.XamlRoot?.RasterizationScale ?? -1;
            App.Trace($"layout: raster={scale} visible={AppWindow.IsVisible} root={root?.ActualWidth}x{root?.ActualHeight} " +
                      $"nav={Nav.ActualWidth}x{Nav.ActualHeight} appWindow={AppWindow.Size.Width}x{AppWindow.Size.Height}");
            if (Host.Children.Count > 0 && Host.Children[0] is FrameworkElement page)
            {
                App.Trace($"layout: page={page.ActualWidth}x{page.ActualHeight} desired={page.DesiredSize.Width}x{page.DesiredSize.Height}");
                if (page is UserControl uc && uc.Content is FrameworkElement inner)
                    App.Trace($"layout: inner={inner.ActualWidth}x{inner.ActualHeight} desired={inner.DesiredSize.Width}x{inner.DesiredSize.Height}");
            }
        }
        catch (Exception ex)
        {
            App.Trace("layout: " + ex.Message);
        }
    }
    /// <summary>Size the window in logical pixels, clamped to the screen work area.</summary>
    private void ResizeForDpi(int width, int height)
    {
        try
        {
            double scale = GetWindowScale();
            bool hasWorkArea = TryGetWorkArea(out var work);
            var (minW, minH) = ComputeMinimumPhysicalSize(scale, work, hasWorkArea);
            int w = (int)Math.Round(width * scale);
            int h = (int)Math.Round(height * scale);

            if (hasWorkArea)
            {
                int margin = (int)Math.Round(24 * scale);
                int maxStartupW = Math.Min(work.Width - margin, (int)Math.Round(work.Width * MaxStartupWidthRatio));
                int maxStartupH = Math.Min(work.Height - margin, (int)Math.Round(work.Height * MaxStartupHeightRatio));
                w = Math.Max(minW, Math.Min(w, maxStartupW));
                h = Math.Max(minH, Math.Min(h, maxStartupH));
                int x = work.X + Math.Max(0, (work.Width - w) / 2);
                int y = work.Y + Math.Max(0, (work.Height - h) / 2);
                AppWindow.Move(new PointInt32(x, y));
                AppWindow.Resize(new SizeInt32(w, h));
            }
            else
            {
                AppWindow.Resize(new SizeInt32(Math.Max(minW, w), Math.Max(minH, h)));
            }

            if (!AppWindow.IsVisible) AppWindow.Show();

            App.Trace($"resize: {AppWindow.Size.Width}x{AppWindow.Size.Height} (asked {width}x{height} min {minW}x{minH} @{scale:0.##})");
        }
        catch (Exception ex)
        {
            App.Trace("resize: failed " + ex.Message);
        }
    }
}
