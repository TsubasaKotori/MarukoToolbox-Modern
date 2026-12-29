using System;
using System.IO;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarukoToolbox.Pages;

/// <summary>
/// Modern Windows 11 SettingsCard-style Settings page.
/// Every single control is genuinely wired (zero placeholder/dead switches).
/// The 组件中心 section embeds the compact ComponentsPanel directly (status badges, paths, downloads).
/// </summary>
public sealed class SettingsPage : UserControl
{
    private readonly ComponentsPanel _components = new();
    private readonly ComboBox _lang = Ui.Combo(L.Chinese, L.English);
    private readonly ComboBox _theme = Ui.Combo("跟随系统", "浅色", "深色");
    private readonly ComboBox _closeBehavior = Ui.Combo("每次询问", "最小化到托盘", "直接退出");

    private readonly ComboBox _hwdec = Ui.Combo("auto", "none", "d3d11va", "cuda", "qsv");
    private readonly NumBox _concurrent = Ui.Num(1, 1, 4, 1, 80);
    private readonly ComboBox _priority = Ui.Combo("低", "普通", "较高");
    private readonly NumBox _threads = Ui.Num(0, 0, 256, 1, 88);
    private readonly TextBox _customArgs = Ui.Text();

    private readonly ComboBox _postAction = Ui.Combo("无动作", "打开输出目录", "播放提示音", "自动关机（30秒倒计时）", "系统休眠");
    private readonly NumBox _retry = Ui.Num(0, 0, 10, 1, 80);
    private readonly ToggleSwitch _cleanupTemp = new() { OnContent = "", OffContent = "", MinWidth = 0, IsOn = true };
    private readonly TextBlock _info = Ui.Hint("");

    private bool _suppressAutoSave;

    public SettingsPage()
    {
        double appearanceComboW = Ui.UniformComboWidth(168, 232, _lang, _theme, _closeBehavior);
        _lang.Width = appearanceComboW;
        _theme.Width = appearanceComboW;
        _closeBehavior.Width = appearanceComboW;
        double perfComboW = Ui.UniformComboWidth(136, 200, _hwdec, _priority);
        _hwdec.Width = perfComboW;
        _priority.Width = perfComboW;
        _postAction.Width = Ui.UniformComboWidth(220, 280, _postAction);
        _customArgs.PlaceholderText = "-movflags +faststart  ...";

        LoadFromSettings();

        _lang.SelectionChanged += (_, _) =>
        {
            if (_lang.SelectedItem is not string picked) return;
            if (App.Settings.Language == picked) return;
            App.Settings.Language = picked;
            App.Settings.Save();
            L.SetLanguage(picked);
            App.Window?.ApplyLanguage();
        };

        _theme.SelectionChanged += (_, _) =>
        {
            if (_theme.SelectedItem is not string picked) return;
            if (App.Settings.Theme == picked) return;
            App.Settings.Theme = picked;
            App.Settings.Save();
            App.Window?.ApplyTheme();
            _info.Text = L.F("外观已切换：{0}", "Theme: {0}", L.T(picked));
        };

        // Immediate auto-save on every preference control so toggling a switch or dropdown takes effect right away
        _closeBehavior.SelectionChanged += (_, _) => AutoSave();
        _hwdec.SelectionChanged += (_, _) => AutoSave();
        _priority.SelectionChanged += (_, _) => AutoSave();
        _postAction.SelectionChanged += (_, _) => AutoSave();
        _concurrent.ValueChanged += (_, _) => AutoSave();
        _threads.ValueChanged += (_, _) => AutoSave();
        _retry.ValueChanged += (_, _) => AutoSave();
        _cleanupTemp.Toggled += (_, _) => AutoSave();
        _customArgs.LostFocus += (_, _) =>
        {
            if (!string.Equals(_customArgs.Text.Trim(), App.Settings.CustomFfmpegArgs, StringComparison.Ordinal))
                AutoSave();
        };

        var saveBtn = Ui.AccentBtn("保存设置", 104);
        saveBtn.Click += (_, _) => Save();

        var resetBtn = Ui.Btn("还原默认设置", 116);
        resetBtn.Click += (_, _) =>
        {
            bool wasEnglish = L.IsEnglish;
            App.ResetSettings();
            App.Settings.Save();
            L.SetLanguage(App.Settings.Language);
            _ = Encoders.ScanAsync(force: true);
            TaskQueue.Current.Pump();
            if (wasEnglish != L.IsEnglish)
            {
                // Suppress Unloaded auto-save so stale control values cannot overwrite the freshly reset settings.
                _suppressAutoSave = true;
                App.Window?.ApplyTheme();
                App.Window?.ApplyLanguage();
                return;
            }
            _components.ReloadFromSettings();
            LoadFromSettings();
            App.Window?.ApplyTheme();
            App.Window?.RefreshFfmpegBanner();
            _info.Text = L.T("已还原默认设置");
        };

        var openLogsBtn = Ui.Btn("打开日志目录", 96);
        openLogsBtn.Click += (_, _) => Runner.OpenFolder(AppPaths.LogsDir);

        var viewCrashBtn = Ui.Btn("查看崩溃日志", 96);
        viewCrashBtn.Click += (_, _) =>
        {
            var p = Path.Combine(AppPaths.DataDir, "crash.log");
            if (!File.Exists(p)) { _info.Text = L.T("暂无日志"); return; }
            try { Runner.LaunchExternal("notepad.exe", p); } catch (Exception ex) { Ui.ShowError(ex.Message); }
        };

        var delLogsBtn = Ui.Btn("删除日志", 96);
        delLogsBtn.Click += async (_, _) =>
        {
            delLogsBtn.IsEnabled = false;
            try
            {
                await System.Threading.Tasks.Task.Run(() =>
                {
                    var crash = Path.Combine(AppPaths.DataDir, "crash.log");
                    if (File.Exists(crash)) File.Delete(crash);
                    if (Directory.Exists(AppPaths.LogsDir))
                        foreach (var f in Directory.GetFiles(AppPaths.LogsDir, "job-*.log"))
                            try { File.Delete(f); } catch { }
                });
                _info.Text = L.T("日志已删除");
            }
            catch (Exception ex) { Ui.ShowError(ex.Message); }
            finally { delLogsBtn.IsEnabled = true; }
        };

        // ---- Section 1: General, Appearance & Language (flat SettingsCards, zero nested cards) ----
        var appearanceSection = Ui.VStack(6,
            Ui.SectionTitle("常规与外观"),
            Ui.SettingsCard("\uE775", "界面语言", "切换后立即生效", _lang),
            Ui.SettingsCard("\uE790", "外观", "浅色、深色或跟随系统", _theme),
            Ui.SettingsCard("\uE8BB", "关闭主窗口时", "点击右上角关闭按钮时的默认操作", _closeBehavior));

        // ---- Section 2: Components (compact list embedded directly, no separate page) ----
        var componentsSection = Ui.VStack(6,
            Ui.SectionTitle("组件中心", "按需下载并保存到应用数据目录；每行的「⋯」菜单可指定本地文件、删除已下载组件或前往官方下载站。"),
            _components);

        // ---- Section 3: Engine & Performance (flat SettingsCards) ----
        _customArgs.Width = 240;
        var perfSection = Ui.VStack(6,
            Ui.SectionTitle("引擎与性能"),
            Ui.SettingsCard("\uE7F4", "硬件解码", "配合硬件编码使用的解码后端", _hwdec),
            Ui.SettingsCard("\uE9D9", "任务并发数", "同时运行的 FFmpeg 任务数（1–4）", _concurrent),
            Ui.SettingsCard("\uEC4A", "进程优先级", "控制编码进程的系统调度优先级", _priority),
            Ui.SettingsCard("\uE95F", "全局线程数", "0 为自动", _threads),
            Ui.SettingsCard("\uE756", "全局附加 FFmpeg 参数", "", _customArgs));

        // ---- Section 4: Queue & Post-Actions (flat SettingsCards) ----
        var queueSection = Ui.VStack(6,
            Ui.SectionTitle("队列与收尾"),
            Ui.SettingsCard("\uE7E8", "队列全部完成后", "任务全部结束后的收尾操作", _postAction),
            Ui.SettingsCard("\uE72C", "批量失败重试次数", "", _retry),
            Ui.SettingsCard("\uE74D", "退出时自动清理临时文件", "", _cleanupTemp));

        // ---- Footer: left utility buttons, right primary actions ----
        var footerRow = Ui.Row(8,
            (Ui.Auto(), Ui.HStack(6, openLogsBtn, viewCrashBtn, delLogsBtn)),
            (Ui.Star(), new Border()),
            (Ui.Auto(), Ui.HStack(8, resetBtn, saveBtn)));

        Content = Ui.Page(
            appearanceSection,
            componentsSection,
            perfSection,
            queueSection,
            Ui.VStack(6, footerRow, _info));

        Unloaded += (_, _) =>
        {
            // Flush unsaved custom FFmpeg args when leaving via keyboard shortcuts (Ctrl+1..9) before LostFocus.
            if (!_suppressAutoSave && !string.Equals(_customArgs.Text.Trim(), App.Settings.CustomFfmpegArgs, StringComparison.Ordinal))
                AutoSave();
        };
    }

    private void LoadFromSettings()
    {
        _suppressAutoSave = true;
        try
        {
            var s = App.Settings;
            _lang.SelectedItem = s.Language == L.English ? L.English : L.Chinese;
            _theme.SelectedItem = _theme.Items.Contains(s.Theme) ? s.Theme : "跟随系统";
            ApplyCloseBehaviorSelection(s.CloseBehavior);

            var hwIdx = Array.IndexOf(new[] { "auto", "none", "d3d11va", "cuda", "qsv" }, s.HardwareDecode);
            _hwdec.SelectedIndex = hwIdx >= 0 ? hwIdx : 0;
            _concurrent.Value = s.MaxConcurrentJobs;
            _priority.SelectedIndex = s.ProcessPriority switch { "low" => 0, "above_normal" => 2, _ => 1 };
            _threads.Value = s.Threads;
            _customArgs.Text = s.CustomFfmpegArgs;

            _postAction.SelectedIndex = s.PostJobAction switch
            {
                "open_folder" => 1,
                "sound" => 2,
                "shutdown" => 3,
                "sleep" => 4,
                _ => 0,
            };
            _retry.Value = s.BatchRetryCount;
            _cleanupTemp.IsOn = s.CleanupTempOnExit;
        }
        finally { _suppressAutoSave = false; }
    }

    /// <summary>Scrolls the settings page to the embedded components section (used by the missing-FFmpeg banner).</summary>
    public void ScrollToComponents()
    {
        try
        {
            _components.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0.0 });
        }
        catch { }
    }

    /// <summary>Re-reads tool paths and refreshes the embedded components list (e.g. after the banner download finished).</summary>
    public void ReloadComponents() => _components.ReloadFromSettings();

    /// <summary>Updates the close-behavior selector when changed externally (e.g. from the close prompt dialog).</summary>
    public void SyncCloseBehaviorFromSettings()
    {
        _suppressAutoSave = true;
        try { ApplyCloseBehaviorSelection(App.Settings.CloseBehavior); }
        finally { _suppressAutoSave = false; }
    }

    private void ApplyCloseBehaviorSelection(string behavior)
    {
        _closeBehavior.SelectedIndex = behavior switch
        {
            AppSettings.CloseBehaviorMinimizeToTray => 1,
            AppSettings.CloseBehaviorExit => 2,
            _ => 0,
        };
    }

    private void AutoSave()
    {
        if (_suppressAutoSave) return;
        Save(quiet: true);
    }

    private void Save(bool quiet = false)
    {
        var s = App.Settings;

        s.CloseBehavior = _closeBehavior.SelectedIndex switch
        {
            1 => AppSettings.CloseBehaviorMinimizeToTray,
            2 => AppSettings.CloseBehaviorExit,
            _ => AppSettings.CloseBehaviorAsk,
        };
        s.HardwareDecode = _hwdec.SelectedItem as string ?? "auto";
        s.MaxConcurrentJobs = Math.Clamp(Ui.IVal(_concurrent), 1, 4);
        s.ProcessPriority = _priority.SelectedIndex switch { 0 => "low", 2 => "above_normal", _ => "normal" };
        s.Threads = Ui.IVal(_threads);
        s.CustomFfmpegArgs = _customArgs.Text.Trim();

        s.PostJobAction = _postAction.SelectedIndex switch
        {
            1 => "open_folder",
            2 => "sound",
            3 => "shutdown",
            4 => "sleep",
            _ => "none",
        };
        s.BatchRetryCount = Ui.IVal(_retry);
        s.CleanupTempOnExit = _cleanupTemp.IsOn;
        s.Save();
        TaskQueue.Current.Pump();

        _info.Text = quiet
            ? L.T("设置已自动保存")
            : L.T("保存设置") + " · " + (Tools.HasFfmpeg ? Tools.Ffmpeg : L.T("未找到"));
    }
}
