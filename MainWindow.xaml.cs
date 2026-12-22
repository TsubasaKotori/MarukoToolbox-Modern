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
        var startCompact = Array.IndexOf(Environment.GetCommandLineArgs(), "--compact") >= 0;
        Activated += (_, _) =>
        {
            if (_sizedOnce) return;
            _sizedOnce = true;
            try
            {
                if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter op)
                {
                    var sc = Root.XamlRoot?.RasterizationScale ?? 1.25;
                    op.PreferredMinimumWidth = (int)(880 * sc);
                    op.PreferredMinimumHeight = (int)(820 * sc);
                }
            }
            catch (Exception ex) { App.Trace("min size failed " + ex.Message); }

            try
            {
                var icoPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
                if (System.IO.File.Exists(icoPath)) AppWindow.SetIcon(icoPath);
            }
            catch (Exception ex) { App.Trace("main icon failed: " + ex.Message); }

            ResizeForDpi(startCompact ? 760 : 1000, 944);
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
    private const double ExpandedThreshold = 960;
    private bool _sizedOnce;
    private bool _paneWide;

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
            App.Trace($"layout: raster={scale} root={root?.ActualWidth}x{root?.ActualHeight} " +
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
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            uint dpi = GetDpiForWindow(hwnd);
            double scale = dpi <= 0 ? 1.25 : dpi / 96.0;
            int w = (int)(width * scale);
            int h = (int)(height * scale);

            try
            {
                var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
                var work = area.WorkArea;
                if (work.Width > 0 && work.Height > 0)
                {
                    w = Math.Min(w, (int)(work.Width - 24 * scale));
                    h = Math.Min(h, (int)(work.Height - 24 * scale));
                    AppWindow.Move(new PointInt32(
                        work.X + Math.Max(0, (work.Width - w) / 2),
                        work.Y + Math.Max(0, (work.Height - h) / 2)));
                }
            }
            catch (Exception ex)
            {
                App.Trace("resize: display area failed " + ex.Message);
            }

            AppWindow.Resize(new SizeInt32(Math.Max(640, w), Math.Max(480, h)));
            App.Trace($"resize: {AppWindow.Size.Width}x{AppWindow.Size.Height} (asked {width}x{height} @{scale})");
        }
        catch (Exception ex)
        {
            App.Trace("resize: failed " + ex.Message);
        }
    }
}
