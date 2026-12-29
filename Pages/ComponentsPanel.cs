using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MarukoToolbox.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarukoToolbox.Pages;

/// <summary>
/// 组件中心（嵌入设置页）：用一张紧凑列表管理外部组件——状态徽章、路径与集成下载。
/// 已安装的组件把主按钮切换为「重新安装」；未安装时显示「下载」。
/// 低频操作（选择文件、删除已下载组件、打开目录、官方下载站 / 镜像链接）收进每行的「⋯」菜单；
/// 「清除自定义路径」只对用户自己指定的路径显示，集成下载安装的组件改用「删除」真正移除文件。
/// FFmpeg 的下载源（gyan.dev / BtbN / 自定义镜像）收进「下载 / 重新安装」按钮的下拉菜单，避免整页铺满表单。
/// </summary>
public sealed class ComponentsPanel : UserControl
{
    private enum Part { Ffmpeg, MkvToolNix, MediaInfo, HandBrake, Player }

    private sealed class ComponentRow
    {
        public Part Kind;
        public string Ext = ".exe";
        public string Description = "";
        public Grid Element = null!;
        public TextBlock Subtitle = null!;
        public Border BadgeHost = null!;
        public TextBlock BadgeText = null!;
        public Button? Download;
        public Button More = null!;
        public MenuFlyout Menu = null!;
        public MenuFlyoutItem OpenFolder = null!;
        public MenuFlyoutItem ClearPath = null!;
        public MenuFlyoutItem Delete = null!;
        public ProgressBar Progress = null!;
    }

    private readonly ComponentRow _ffmpeg;
    private readonly ComponentRow _mkv;
    private readonly ComponentRow _mediaInfo;
    private readonly ComponentRow _handBrake;
    private readonly ComponentRow _player;
    private readonly ComponentRow[] _allRows;

    private readonly MenuFlyout _ffmpegSourceMenu;
    private readonly TextBlock _info = Ui.Hint("");

    private bool _downloading;
    private bool _deleting;
    private ComponentRow? _activeRow;
    private bool _subscribed;
    private bool _unloaded;
    private int _refreshVersion;

    public ComponentsPanel()
    {
        _ffmpeg = CreateRow(Part.Ffmpeg, "\uE714", L.T("FFmpeg 套件"),
            L.T("视频、音频、封装、滤镜等全部核心功能的执行引擎；集成包提供 ffmpeg.exe / ffprobe.exe / ffplay.exe。"),
            ".exe", Ui.AccentBtn("下载", 88));
        _mkv = CreateRow(Part.MkvToolNix, "\uE7B8", L.T("MKVToolNix"),
            L.T("封装 / 抽取页的可选加速后端；集成包提供 mkvmerge.exe / mkvextract.exe 等工具。"),
            ".exe", Ui.Btn("下载", 88));
        _mediaInfo = CreateRow(Part.MediaInfo, "\uE946", L.T("MediaInfo"),
            L.T("MediaInfo 页读取详细参数的本地库（MediaInfo.dll）；未安装时该页回退到 ffprobe。"),
            ".dll", Ui.Btn("下载", 88));
        _handBrake = CreateRow(Part.HandBrake, "\uE786", L.T("HandBrakeCLI（可选）"),
            L.T("可选的 HandBrake 压制引擎（独立进程 HandBrakeCLI.exe）；下载后在视频页把「压制引擎」切换为 HandBrake 即可使用，不随安装包分发。"),
            ".exe", Ui.Btn("下载", 88));
        _player = CreateRow(Part.Player, "\uE768", L.T("预览播放器"),
            L.T("用于预览 / 试看播放生成的结果（ffplay、mpv、PotPlayer、VLC 等）"),
            ".exe", null);
        _allRows = new[] { _ffmpeg, _mkv, _mediaInfo, _handBrake, _player };

        foreach (var row in _allRows)
        {
            var r = row;
            if (r.Download is { } dl) dl.Click += (_, _) => OnDownloadClick(r);
            BuildRowMenu(r);
            r.More.Flyout = r.Menu;
        }

        _ffmpegSourceMenu = BuildFfmpegSourceMenu();
        _ffmpeg.Download!.Flyout = _ffmpegSourceMenu;

        var list = new StackPanel();
        for (int i = 0; i < _allRows.Length; i++)
        {
            if (i > 0) list.Children.Add(new Border { Style = S.AppStyle("DividerBorderStyle") });
            list.Children.Add(_allRows[i].Element);
        }

        Content = Ui.VStack(6,
            new Border { Style = S.AppStyle("CardBorderStyle"), Child = list },
            _info);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void SubscribeDownloadEvents()
    {
        if (_subscribed) return;
        _subscribed = true;
        ToolDownloader.DownloadProgressChanged += OnGlobalDownloadProgress;
        ToolDownloader.DownloadFinished += OnGlobalDownloadFinished;
    }

    private void UnsubscribeDownloadEvents()
    {
        if (!_subscribed) return;
        _subscribed = false;
        ToolDownloader.DownloadProgressChanged -= OnGlobalDownloadProgress;
        ToolDownloader.DownloadFinished -= OnGlobalDownloadFinished;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _unloaded = false;
        SubscribeDownloadEvents();
        SyncActiveDownloadFromGlobal();
        await RefreshStatusAsync(rescanTools: true);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _unloaded = true;
        UnsubscribeDownloadEvents();
    }

    private ComponentRow? RowForKey(string? key) => key switch
    {
        "ffmpeg" => _ffmpeg,
        "mkvtoolnix" => _mkv,
        "mediainfo" => _mediaInfo,
        "handbrake" => _handBrake,
        _ => null,
    };

    private void SyncActiveDownloadFromGlobal()
    {
        if (!ToolDownloader.IsDownloading) return;
        var row = RowForKey(ToolDownloader.ActiveComponent);
        if (row?.Download is not { } btn) return;

        _downloading = true;
        _activeRow = row;
        btn.Content = L.T("取消下载");
        if (ReferenceEquals(row, _ffmpeg)) btn.Flyout = null;
        SetBusyState(row);
        row.Progress.Visibility = Visibility.Visible;
        if (ToolDownloader.LastProgress is { } lp)
        {
            ApplyDownloadProgress(row, lp);
        }
        else
        {
            row.Progress.IsIndeterminate = true;
            row.Subtitle.Text = L.T("正在准备下载…");
        }
    }

    private static void ApplyDownloadProgress(ComponentRow row, ToolDownloader.DownloadProgress p)
    {
        row.Progress.IsIndeterminate = p.Fraction <= 0;
        row.Progress.Value = p.Fraction;
        var mb = p.TotalBytes is > 0
            ? $" ({p.BytesReceived / 1024.0 / 1024.0:0.0} / {p.TotalBytes.Value / 1024.0 / 1024.0:0.0} MB)"
            : "";
        row.Subtitle.Text = p.Stage + mb;
    }

    private void OnGlobalDownloadProgress(string component, ToolDownloader.DownloadProgress p)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_unloaded || !ToolDownloader.IsDownloading) return;
            var row = RowForKey(component);
            if (row == null) return;
            if (!_downloading || !ReferenceEquals(_activeRow, row))
                SyncActiveDownloadFromGlobal();
            ApplyDownloadProgress(row, p);
        });
    }

    private void OnGlobalDownloadFinished(string component, bool succeeded, bool cancelled, string? errorMsg)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_unloaded) return;
            var row = RowForKey(component) ?? _activeRow;
            _downloading = false;
            _activeRow = null;
            if (row?.Download is { } btn && ReferenceEquals(row, _ffmpeg))
                btn.Flyout = _ffmpegSourceMenu;
            if (row != null)
                row.Progress.Visibility = Visibility.Collapsed;
            SetBusyState(null);
            if (succeeded)
            {
                SetInfo(component switch
                {
                    "ffmpeg" => L.T("FFmpeg 安装完成"),
                    "mkvtoolnix" => L.T("MKVToolNix 安装完成"),
                    "mediainfo" => L.T("MediaInfo 安装完成"),
                    "handbrake" => L.T("HandBrake 安装完成"),
                    _ => "",
                });
            }
            else if (cancelled)
            {
                SetInfo(L.T("已取消下载"));
            }
            else if (!string.IsNullOrWhiteSpace(errorMsg))
            {
                SetInfo(L.T("失败") + ": " + errorMsg);
            }
            // ComponentInstalledCommit already updated App.Settings and ran Tools.Refresh before DownloadFinished fired.
            RefreshStatus();
        });
    }

    private static ComponentRow CreateRow(Part kind, string glyph, string title, string description, string ext, Button? download)
    {
        var row = new ComponentRow
        {
            Kind = kind,
            Ext = ext,
            Description = description,
            Download = download,
        };

        (row.BadgeHost, row.BadgeText) = MakeBadge();

        row.Subtitle = Ui.SpecText(description);
        ToolTipService.SetToolTip(row.Subtitle, description);

        row.Progress = new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Height = 4,
            IsIndeterminate = true,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 4, 0, 0),
        };

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleRow.Children.Add(Ui.Label(title, 0, true));
        titleRow.Children.Add(row.BadgeHost);

        var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(titleRow);
        textStack.Children.Add(row.Subtitle);
        textStack.Children.Add(row.Progress);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (download != null) actions.Children.Add(download);

        row.Menu = new MenuFlyout();
        row.More = Ui.IconBtn("\uE712", "更多操作", 32, 14);
        actions.Children.Add(row.More);

        var g = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 8, 0, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = Ui.Icon(glyph, 18, 0.85);
        icon.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(icon, 0);
        g.Children.Add(icon);

        Grid.SetColumn(textStack, 1);
        g.Children.Add(textStack);

        Grid.SetColumn(actions, 2);
        g.Children.Add(actions);

        row.Element = g;
        return row;
    }

    private static (Border Host, TextBlock Text) MakeBadge()
    {
        var text = Ui.Tabular(new TextBlock
        {
            FontSize = 11.5,
            FontFamily = S.UiFont,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var host = new Border
        {
            Style = S.AppStyle("BadgeBorderStyle"),
            VerticalAlignment = VerticalAlignment.Center,
            Child = text,
        };
        return (host, text);
    }

    private static void SetBadge(ComponentRow row, string text, bool accent)
    {
        row.BadgeText.Text = text;
        row.BadgeText.Style = accent ? S.AppStyle("AccentTextStyle") : null;
    }

    private static MenuFlyoutItem MenuItem(string text, string? glyph, Action action)
    {
        var item = new MenuFlyoutItem { Text = text };
        if (!string.IsNullOrEmpty(glyph))
            item.Icon = new FontIcon { Glyph = glyph, FontSize = 14 };
        item.Click += (_, _) => action();
        return item;
    }

    private static (string Text, string Url)[] Links(Part kind) => kind switch
    {
        Part.Ffmpeg => new[]
        {
            ("FFmpeg 官网", ToolDownloader.FfmpegOfficialSite),
            ("gyan.dev 下载站", ToolDownloader.FfmpegGyanSite),
            ("BtbN GitHub Releases", ToolDownloader.FfmpegBtbNSite),
        },
        Part.MkvToolNix => new[]
        {
            ("官方下载站", ToolDownloader.MkvToolNixSite),
            ("历史版本", ToolDownloader.MkvToolNixOlderSite),
            ("源码（Codeberg）", ToolDownloader.MkvToolNixSourceSite),
        },
        Part.MediaInfo => new[]
        {
            ("MediaInfo 官网", ToolDownloader.MediaInfoSite),
            ("MediaInfo 下载页", ToolDownloader.MediaInfoDownloadPage),
            ("源码（GitHub）", ToolDownloader.MediaInfoSourceSite),
        },
        Part.HandBrake => new[]
        {
            ("HandBrake 官网", ToolDownloader.HandBrakeSite),
            ("GitHub Releases", ToolDownloader.HandBrakeReleaseSite),
            ("源码（GitHub）", ToolDownloader.HandBrakeSourceSite),
        },
        _ => new[]
        {
            ("mpv 官网", ToolDownloader.MpvSite),
            ("mpv Windows 构建", ToolDownloader.MpvWindowsSite),
            ("PotPlayer 官网", ToolDownloader.PotPlayerSite),
            ("VLC 官网", ToolDownloader.VlcSite),
        },
    };

    private void BuildRowMenu(ComponentRow row)
    {
        var menu = row.Menu;

        menu.Items.Add(MenuItem(L.T("选择文件…"), "\uE8E5", () => _ = PickPathAsync(row)));
        row.OpenFolder = MenuItem(L.T("打开所在目录"), "\uE8B7", () => RevealPath(row));
        menu.Items.Add(row.OpenFolder);
        row.ClearPath = MenuItem(L.T("清除自定义路径"), "\uE711", () => SetManualPath(row, null));
        menu.Items.Add(row.ClearPath);
        row.Delete = MenuItem(L.T("删除"), "\uE74D", () => _ = DeleteManagedAsync(row));
        menu.Items.Add(row.Delete);
        menu.Items.Add(new MenuFlyoutSeparator());

        foreach (var (text, url) in Links(row.Kind))
        {
            var u = url;
            menu.Items.Add(MenuItem(L.T(text), "\uE774", () => Runner.OpenWithShell(u)));
        }
    }

    private MenuFlyout BuildFfmpegSourceMenu()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem(L.T("gyan.dev · release essentials（推荐）"), "\uE896",
            () => DownloadFfmpegFromAsync(ToolDownloader.FfmpegSourceGyan, null)));
        menu.Items.Add(MenuItem(L.T("BtbN GitHub · GPL 全功能构建"), "\uE896",
            () => DownloadFfmpegFromAsync(ToolDownloader.FfmpegSourceBtbN, null)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem(L.T("自定义镜像地址…"), "\uE70F", () => _ = CustomMirrorAsync()));
        return menu;
    }

    /// <summary>Re-reads tool paths and refreshes the row badges, e.g. after a download started elsewhere finished.</summary>
    public void ReloadFromSettings()
    {
        Tools.Refresh(App.Settings);
        RefreshStatus();
    }

    private void SetInfo(string text)
    {
        _info.Text = text;
        _info.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task PickPathAsync(ComponentRow row)
    {
        var p = await Pick.FileAsync(new[] { row.Ext });
        if (string.IsNullOrWhiteSpace(p)) return;
        SetManualPath(row, p);
    }

    private void SetManualPath(ComponentRow row, string? path)
    {
        var s = App.Settings;
        var v = NullIfBlank(path);
        switch (row.Kind)
        {
            case Part.Ffmpeg:
                if (string.Equals(v, s.FfmpegPath, StringComparison.OrdinalIgnoreCase)) return;
                s.FfmpegPath = v;
                s.FfprobePath = null; // ffprobe follows the ffmpeg folder automatically
                break;
            case Part.MkvToolNix:
                if (string.Equals(v, s.MkvMergePath, StringComparison.OrdinalIgnoreCase)) return;
                s.MkvMergePath = v;
                s.MkvExtractPath = null;
                break;
            case Part.MediaInfo:
                if (string.Equals(v, s.MediaInfoPath, StringComparison.OrdinalIgnoreCase)) return;
                s.MediaInfoPath = v;
                MediaInfoNative.Unload();
                break;
            case Part.HandBrake:
                if (string.Equals(v, s.HandBrakePath, StringComparison.OrdinalIgnoreCase)) return;
                s.HandBrakePath = v;
                break;
            default:
                if (string.Equals(v, s.PlayerPath, StringComparison.OrdinalIgnoreCase)) return;
                s.PlayerPath = v;
                break;
        }

        s.Save();
        Tools.Refresh(s);
        App.Window?.RefreshFfmpegBanner();
        RefreshStatus();
    }

    private static string? ResolvedPath(ComponentRow row) => row.Kind switch
    {
        Part.Ffmpeg => Tools.HasFfmpeg ? Tools.Ffmpeg : null,
        Part.MkvToolNix => Tools.HasMkvMerge ? Tools.MkvMerge : null,
        Part.MediaInfo => Tools.HasMediaInfoDll ? Tools.MediaInfoDll : null,
        Part.HandBrake => Tools.HasHandBrakeCli ? Tools.HandBrakeCli : null,
        _ => Tools.HasPlayer ? Tools.Player : null,
    };

    /// <summary>Folder the integrated downloader installs this component into (null when there is none, e.g. the preview player).</summary>
    private static string? ManagedDirOf(Part kind) => kind switch
    {
        Part.Ffmpeg => ToolDownloader.FfmpegManagedDir,
        Part.MkvToolNix => ToolDownloader.MkvToolNixManagedDir,
        Part.MediaInfo => ToolDownloader.MediaInfoManagedDir,
        Part.HandBrake => ToolDownloader.HandBrakeManagedDir,
        _ => null,
    };

    private static string DisplayName(Part kind) => kind switch
    {
        Part.Ffmpeg => L.T("FFmpeg 套件"),
        Part.MkvToolNix => L.T("MKVToolNix"),
        Part.MediaInfo => L.T("MediaInfo"),
        Part.HandBrake => L.T("HandBrakeCLI"),
        _ => L.T("预览播放器"),
    };

    private static void RevealPath(ComponentRow row)
    {
        var path = ResolvedPath(row);
        if (!string.IsNullOrEmpty(path) && File.Exists(path)) Runner.RevealInExplorer(path);
    }

    private readonly record struct RowProbeResult(bool ManualMissing, bool HasResolved, bool HasManaged);

    private static RowProbeResult ProbeRowDisk(Part kind, string? configured, string? resolved)
    {
        var manual = NullIfBlank(configured);
        bool manualMissing = manual != null && !File.Exists(manual);
        bool hasResolved = !string.IsNullOrEmpty(resolved) && File.Exists(resolved);
        var managedDir = ManagedDirOf(kind);
        bool hasManaged = managedDir != null && Directory.Exists(managedDir);
        return new RowProbeResult(manualMissing, hasResolved, hasManaged);
    }

    private async Task RefreshStatusAsync(bool rescanTools)
    {
        int ver = Interlocked.Increment(ref _refreshVersion);
        var s = App.Settings;
        var probes = await Task.Run(() =>
        {
            if (rescanTools) Tools.Refresh(s);
            return new Dictionary<Part, RowProbeResult>
            {
                [Part.Ffmpeg] = ProbeRowDisk(Part.Ffmpeg, s.FfmpegPath, ResolvedPath(_ffmpeg)),
                [Part.MkvToolNix] = ProbeRowDisk(Part.MkvToolNix, s.MkvMergePath, ResolvedPath(_mkv)),
                [Part.MediaInfo] = ProbeRowDisk(Part.MediaInfo, s.MediaInfoPath, ResolvedPath(_mediaInfo)),
                [Part.HandBrake] = ProbeRowDisk(Part.HandBrake, s.HandBrakePath, ResolvedPath(_handBrake)),
                [Part.Player] = ProbeRowDisk(Part.Player, s.PlayerPath, ResolvedPath(_player)),
            };
        });
        if (_unloaded || ver != _refreshVersion) return;
        ApplyStatusProbes(s, probes);
    }

    private void RefreshStatus()
    {
        _ = RefreshStatusAsync(rescanTools: false);
    }

    private void ApplyStatusProbes(AppSettings s, IReadOnlyDictionary<Part, RowProbeResult> probes)
    {
        bool ffmpegOk = Tools.HasFfmpeg && Tools.HasFfprobe;
        SetBadge(_ffmpeg, ffmpegOk ? L.T("已安装") : Tools.HasFfmpeg ? L.T("缺少 ffprobe") : L.T("未安装"), ffmpegOk);
        ApplyRow(_ffmpeg, s.FfmpegPath, ResolvedPath(_ffmpeg), probes[Part.Ffmpeg]);
        UpdateActionButton(_ffmpeg, Tools.HasFfmpeg, accentWhenMissing: true);

        if (Tools.HasMkvMerge && Tools.HasMkvExtract) SetBadge(_mkv, L.T("已安装"), true);
        else if (Tools.HasMkvMerge) SetBadge(_mkv, L.T("部分可用"), false);
        else SetBadge(_mkv, L.T("未安装"), false);
        ApplyRow(_mkv, s.MkvMergePath, ResolvedPath(_mkv), probes[Part.MkvToolNix]);
        UpdateActionButton(_mkv, Tools.HasMkvMerge, accentWhenMissing: false);

        SetBadge(_mediaInfo, Tools.HasMediaInfoDll ? L.T("已安装") : L.T("未安装"), Tools.HasMediaInfoDll);
        ApplyRow(_mediaInfo, s.MediaInfoPath, ResolvedPath(_mediaInfo), probes[Part.MediaInfo]);
        UpdateActionButton(_mediaInfo, Tools.HasMediaInfoDll, accentWhenMissing: false);

        SetBadge(_handBrake, Tools.HasHandBrakeCli ? L.T("已安装") : L.T("未安装"), Tools.HasHandBrakeCli);
        ApplyRow(_handBrake, s.HandBrakePath, ResolvedPath(_handBrake), probes[Part.HandBrake]);
        UpdateActionButton(_handBrake, Tools.HasHandBrakeCli, accentWhenMissing: false);

        SetBadge(_player, Tools.HasPlayer ? L.T("已检测") : L.T("未设置"), Tools.HasPlayer);
        ApplyRow(_player, s.PlayerPath, ResolvedPath(_player), probes[Part.Player]);
    }

    /// <summary>已安装的组件显示「重新安装」，未安装显示「下载」；只有缺失的 FFmpeg 用强调样式。</summary>
    private void UpdateActionButton(ComponentRow row, bool installed, bool accentWhenMissing)
    {
        var btn = row.Download;
        if (btn == null) return;
        if (_downloading && ReferenceEquals(row, _activeRow)) return; // 下载中由 RunDownloadAsync 显示「取消下载」

        // 不能把 Style 赋成 null：显式 null 会覆盖 WinUI 的隐式 Button 样式，按钮会退化成直角灰框。
        // 两个命名样式都来自 XamlControlsResources，与默认按钮（BasedOn DefaultButtonStyle）外观一致。
        if (S.AppStyle(!installed && accentWhenMissing ? "AccentButtonStyle" : "DefaultButtonStyle") is { } style)
            btn.Style = style;
        btn.Content = installed ? L.T("重新安装") : L.T("下载");
    }

    private static void ApplyRow(ComponentRow row, string? configured, string? resolved, RowProbeResult probe)
    {
        var manual = NullIfBlank(configured);
        bool manualMissing = probe.ManualMissing;
        bool hasResolved = probe.HasResolved;

        string subtitle;
        string tip;
        if (manualMissing)
        {
            if (hasResolved)
            {
                subtitle = L.F("指定路径不存在，已回退自动探测：{0}", "Configured path not found; using auto-detected: {0}", resolved!);
                tip = row.Description + "\n" + resolved;
            }
            else
            {
                subtitle = L.F("指定路径不存在：{0}", "Configured path not found: {0}", manual!);
                tip = subtitle;
            }
        }
        else if (hasResolved)
        {
            subtitle = resolved!;
            tip = row.Description + "\n" + resolved;
        }
        else
        {
            subtitle = row.Description;
            tip = row.Description;
        }

        row.Subtitle.Text = subtitle;
        ToolTipService.SetToolTip(row.Subtitle, tip);
        row.OpenFolder.IsEnabled = hasResolved;

        // A path written by the integrated downloader is not a user-chosen custom path:
        // clearing it would only fall back to the very same downloaded copy, so offer「删除」instead.
        var managedDir = ManagedDirOf(row.Kind);
        bool manualIsManaged = managedDir != null && ToolDownloader.IsPathInside(managedDir, manual);
        bool hasManaged = probe.HasManaged;
        row.ClearPath.Visibility = manual != null && !manualIsManaged ? Visibility.Visible : Visibility.Collapsed;
        row.Delete.Visibility = hasManaged ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Deletes the copy installed by the integrated downloader (after confirmation) and refreshes every dependent state.</summary>
    private async Task DeleteManagedAsync(ComponentRow row)
    {
        if (_downloading || _deleting || ToolDownloader.IsDownloading) return;
        var dir = ManagedDirOf(row.Kind);
        if (dir == null || !Directory.Exists(dir)) return;

        _deleting = true;
        SetBusyState(null, allDisabled: true);
        try
        {
            var name = DisplayName(row.Kind);
            bool ok = await Ui.ShowConfirmAsync(
                L.F("删除 {0}？", "Delete {0}?", name),
                L.F("将删除集成下载的组件文件及其所在目录：\n{0}\n\n你自己安装或指定的文件不受影响。",
                    "This deletes the component files downloaded by the app and their folder:\n{0}\n\nFiles you installed or picked yourself are not touched.", dir),
                L.T("确认删除"), L.T("取消"));
            if (!ok) return;

            await Task.Run(() =>
            {
                // Hold LoadGate across unload + delete so a concurrent MediaInfo probe cannot re-lock the DLL.
                if (row.Kind == Part.MediaInfo)
                    MediaInfoNative.RunWhileUnloaded(() => ToolDownloader.DeleteManagedFolder(dir));
                else
                    ToolDownloader.DeleteManagedFolder(dir);
            });

            var s = App.Settings;
            switch (row.Kind)
            {
                case Part.Ffmpeg:
                    if (ToolDownloader.IsPathInside(dir, s.FfmpegPath)) s.FfmpegPath = null;
                    if (ToolDownloader.IsPathInside(dir, s.FfprobePath)) s.FfprobePath = null;
                    if (ToolDownloader.IsPathInside(dir, s.PlayerPath)) s.PlayerPath = null;
                    break;
                case Part.MkvToolNix:
                    if (ToolDownloader.IsPathInside(dir, s.MkvMergePath)) s.MkvMergePath = null;
                    if (ToolDownloader.IsPathInside(dir, s.MkvExtractPath)) s.MkvExtractPath = null;
                    break;
                case Part.MediaInfo:
                    if (ToolDownloader.IsPathInside(dir, s.MediaInfoPath)) s.MediaInfoPath = null;
                    break;
                case Part.HandBrake:
                    if (ToolDownloader.IsPathInside(dir, s.HandBrakePath)) s.HandBrakePath = null;
                    break;
            }
            s.Save();
            await RefreshStatusAsync(rescanTools: true);
            App.Window?.RefreshFfmpegBanner();
            if (row.Kind == Part.Ffmpeg) _ = Encoders.ScanAsync(force: true);
            SetInfo(L.F("已删除 {0}", "Removed {0}", name));
        }
        catch (Exception ex)
        {
            SetInfo(L.T("删除失败：") + ex.Message);
            Ui.ShowError(L.F("删除失败：{0}\n\n请先停止正在使用该组件的任务（压制、预览等），或关闭占用文件的程序后重试。",
                "Delete failed: {0}\n\nStop any task that is using this component (encode, preview, …) or close the program holding the file, then try again.", ex.Message));
            _ = RefreshStatusAsync(rescanTools: true);
        }
        finally
        {
            _deleting = false;
            if (!_unloaded)
            {
                if (_downloading || ToolDownloader.IsDownloading)
                    SyncActiveDownloadFromGlobal();
                else
                    SetBusyState(null);
            }
        }
    }

    private void SetBusyState(ComponentRow? active, bool allDisabled = false)
    {
        foreach (var r in _allRows)
        {
            if (r.Download != null) r.Download.IsEnabled = !allDisabled && (active == null || ReferenceEquals(r, active));
            r.More.IsEnabled = !allDisabled && active == null;
        }
    }

    private void OnDownloadClick(ComponentRow row)
    {
        if (_deleting) return;
        if (_downloading || ToolDownloader.IsDownloading)
        {
            if (ReferenceEquals(row, _activeRow) || ReferenceEquals(row, RowForKey(ToolDownloader.ActiveComponent)))
                ToolDownloader.CancelActiveDownload();
            return;
        }

        // FFmpeg: the source menu opens automatically via Button.Flyout.
        if (row.Kind == Part.Ffmpeg) return;

        StartDownload(row);
    }

    private void DownloadFfmpegFromAsync(string source, string? customUrl)
    {
        if (_downloading || _deleting) return;

        var s = App.Settings;
        bool changed = s.FfmpegDownloadSource != source || (customUrl != null && s.FfmpegMirrorUrl != customUrl);
        s.FfmpegDownloadSource = source;
        if (customUrl != null) s.FfmpegMirrorUrl = customUrl;
        if (changed) s.Save();

        StartDownload(_ffmpeg, source, customUrl);
    }

    private async Task CustomMirrorAsync()
    {
        if (_downloading || _deleting) return;
        var url = await Ui.ShowPromptAsync(L.T("自定义镜像地址"), "https://example.com/ffmpeg-release-essentials.zip",
            App.Settings.FfmpegMirrorUrl ?? "");
        if (url == null) return;
        if (!ToolDownloader.IsHttpsUrl(url))
        {
            Ui.ShowError(L.T("下载地址无效（自定义镜像仅支持 https）。"));
            return;
        }
        DownloadFfmpegFromAsync(ToolDownloader.FfmpegSourceCustom, url);
    }

    private void StartDownload(ComponentRow row, string? source = null, string? customUrl = null)
    {
        if (_downloading || _deleting) return;
        if (ToolDownloader.IsDownloading)
        {
            SetInfo(L.T("已有组件正在下载，请等待当前下载完成后再试。"));
            return;
        }
        var btn = row.Download;
        if (btn == null) return;

        _downloading = true;
        _activeRow = row;

        btn.Content = L.T("取消下载");
        if (ReferenceEquals(row, _ffmpeg)) btn.Flyout = null; // active button becomes a plain cancel button
        SetBusyState(row);

        row.Progress.IsIndeterminate = true;
        row.Progress.Value = 0;
        row.Progress.Visibility = Visibility.Visible;
        row.Subtitle.Text = L.T("正在准备下载…");
        SetInfo("");

        // Run detached via a static method holding only a WeakReference to the panel so navigating
        // away lets the discarded page be collected while the download continues in the background.
        _ = RunDownloadDetachedAsync(row.Kind, source, customUrl, new WeakReference<ComponentsPanel>(this), DispatcherQueue);
    }

    private void HandleDownloadStartFailure(Part kind, string errorMsg)
    {
        var row = kind switch
        {
            Part.Ffmpeg => _ffmpeg,
            Part.MkvToolNix => _mkv,
            Part.MediaInfo => _mediaInfo,
            Part.HandBrake => _handBrake,
            _ => null,
        };
        if (ReferenceEquals(_activeRow, row))
        {
            _downloading = false;
            _activeRow = null;
            if (row?.Download is { } btn && ReferenceEquals(row, _ffmpeg))
                btn.Flyout = _ffmpegSourceMenu;
            if (row != null)
                row.Progress.Visibility = Visibility.Collapsed;
        }

        if (ToolDownloader.IsDownloading)
        {
            SyncActiveDownloadFromGlobal();
        }
        else
        {
            _downloading = false;
            _activeRow = null;
            _ffmpeg.Download!.Flyout = _ffmpegSourceMenu;
            foreach (var r in _allRows) r.Progress.Visibility = Visibility.Collapsed;
            SetBusyState(null);
            RefreshStatus();
        }

        if (!string.IsNullOrWhiteSpace(errorMsg))
            SetInfo(L.T("失败") + ": " + errorMsg);
    }

    private static async Task RunDownloadDetachedAsync(
        Part kind,
        string? source,
        string? customUrl,
        WeakReference<ComponentsPanel> ownerRef,
        Microsoft.UI.Dispatching.DispatcherQueue dispatcher)
    {
        try
        {
            switch (kind)
            {
                case Part.Ffmpeg:
                    await ToolDownloader.DownloadFfmpegAsync(null, CancellationToken.None, source, customUrl).ConfigureAwait(false);
                    break;
                case Part.MkvToolNix:
                    await ToolDownloader.DownloadMkvToolNixAsync(null, CancellationToken.None).ConfigureAwait(false);
                    break;
                case Part.MediaInfo:
                    await ToolDownloader.DownloadMediaInfoAsync(null, CancellationToken.None).ConfigureAwait(false);
                    break;
                case Part.HandBrake:
                    await ToolDownloader.DownloadHandBrakeAsync(null, CancellationToken.None).ConfigureAwait(false);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled downloads that acquired a slot are finalized via ToolDownloader.DownloadFinished.
        }
        catch (Exception ex)
        {
            // Covers rejections before AcquireDownloadSlot succeeds (e.g., busy slot), where DownloadFinished does not fire.
            var msg = ex.Message;
            dispatcher.TryEnqueue(() =>
            {
                if (ownerRef.TryGetTarget(out var panel) && !panel._unloaded)
                    panel.HandleDownloadStartFailure(kind, msg);
            });
        }
    }

    private static string? NullIfBlank(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
}
