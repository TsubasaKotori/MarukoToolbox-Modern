using System;
using System.IO;
using System.Threading;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarukoToolbox.Pages;

/// <summary>
/// Modern Windows 11 SettingsCard-style Settings page.
/// Every single control is genuinely wired (zero placeholder/dead switches).
/// Includes Component Center with one-click FFmpeg download & live hardware re-scan.
/// </summary>
public sealed class SettingsPage : UserControl
{
    private readonly ComboBox _lang = Ui.Combo(L.Chinese, L.English);
    private readonly ComboBox _theme = Ui.Combo("跟随系统", "浅色", "深色");

    private readonly PathRow _ffmpeg = new("...");
    private readonly PathRow _ffprobe = new("...");
    private readonly PathRow _player = new("...");
    private readonly PathRow _mkvmerge = new("...");
    private readonly PathRow _hbCli = new("...");
    private readonly PathRow _mediaInfo = new("...");
    private readonly TextBlock _ffmpegStatus = Ui.Hint("");
    private readonly ProgressBar _dlBar = new() { Minimum = 0, Maximum = 1, Height = 5, Visibility = Visibility.Collapsed };

    private readonly ComboBox _engine = Ui.Combo("FFmpeg（默认）", "HandBrake（可选）");
    private readonly ComboBox _hwdec = Ui.Combo("auto", "none", "d3d11va", "cuda", "qsv");
    private readonly NumBox _concurrent = Ui.Num(1, 1, 4, 1, 80);
    private readonly ComboBox _priority = Ui.Combo("低", "普通", "较高");
    private readonly NumBox _threads = Ui.Num(0, 0, 256, 1, 88);
    private readonly TextBox _customArgs = Ui.Text();

    private readonly ComboBox _postAction = Ui.Combo("无动作", "打开输出目录", "播放提示音", "自动关机（30秒倒计时）", "系统休眠");
    private readonly NumBox _retry = Ui.Num(0, 0, 10, 1, 80);
    private readonly ToggleSwitch _cleanupTemp = new() { OnContent = "", OffContent = "", MinWidth = 0, IsOn = true };
    private readonly TextBlock _info = Ui.Hint("");

    private bool _downloading;
    private bool _suppressAutoSave;

    public SettingsPage()
    {
        var s = App.Settings;

        _lang.Width = 148;
        _theme.Width = 148;
        _engine.Width = 220;
        _hwdec.Width = 136;
        _priority.Width = 136;
        _postAction.Width = 220;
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

        _ffmpeg.Button.Click += async (_, _) => { var p = await Pick.FileAsync(new[] { ".exe" }); if (p != null) { _ffmpeg.Text = p; Save(refreshTools: true); } };
        _ffprobe.Button.Click += async (_, _) => { var p = await Pick.FileAsync(new[] { ".exe" }); if (p != null) { _ffprobe.Text = p; Save(refreshTools: true); } };
        _player.Button.Click += async (_, _) => { var p = await Pick.FileAsync(new[] { ".exe" }); if (p != null) { _player.Text = p; Save(refreshTools: true); } };
        _mkvmerge.Button.Click += async (_, _) => { var p = await Pick.FileAsync(new[] { ".exe" }); if (p != null) { _mkvmerge.Text = p; Save(refreshTools: true); } };
        _hbCli.Button.Click += async (_, _) => { var p = await Pick.FileAsync(new[] { ".exe" }); if (p != null) { _hbCli.Text = p; Save(refreshTools: true); } };
        _mediaInfo.Button.Click += async (_, _) => { var p = await Pick.FileAsync(new[] { ".dll" }); if (p != null) { _mediaInfo.Text = p; Save(refreshTools: true); } };

        // Immediate auto-save on every preference control so toggling a switch or dropdown takes effect right away
        _engine.SelectionChanged += (_, _) => AutoSave();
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
        foreach (var pr in new[] { _ffmpeg, _ffprobe, _player, _mkvmerge, _hbCli, _mediaInfo })
        {
            pr.Box.LostFocus += (_, _) =>
            {
                if (ToolPathsChanged()) AutoSave(refreshTools: true);
            };
            Ui.AttachPathRowFileDrop(pr, files =>
            {
                if (files.Count > 0) { pr.Text = files[0]; Save(refreshTools: true); }
            }, "拖放程序文件");
        }

        var dlBtn = Tools.HasFfmpeg ? Ui.Btn("下载 FFmpeg", 128) : Ui.AccentBtn("下载 FFmpeg", 128);
        dlBtn.Click += async (_, _) => await DownloadFfmpegAsync(dlBtn);

        var rescanBtn = Ui.Btn("重新检测硬件", 116);
        rescanBtn.Click += async (_, _) =>
        {
            rescanBtn.IsEnabled = false;
            _info.Text = L.T("正在后台探测硬件编码器…");
            await Encoders.ScanAsync(force: true);
            _info.Text = Encoders.HardwareSummary();
            rescanBtn.IsEnabled = true;
        };

        var saveBtn = Ui.AccentBtn("保存设置", 104);
        saveBtn.Click += (_, _) => Save();

        var resetBtn = Ui.Btn("还原默认设置", 116);
        resetBtn.Click += (_, _) =>
        {
            App.ResetSettings();
            App.Settings.Save();
            Tools.Refresh(App.Settings);
            LoadFromSettings();
            App.Window?.ApplyTheme();
            App.Window?.RefreshFfmpegBanner();
            _info.Text = L.T("已还原默认设置");
        };

        var openLogsBtn = Ui.Btn("打开目录", 96);
        openLogsBtn.Click += (_, _) => Runner.OpenWithShell(AppPaths.LogsDir);

        var viewCrashBtn = Ui.Btn("查看日志", 96);
        viewCrashBtn.Click += (_, _) =>
        {
            var p = Path.Combine(AppPaths.DataDir, "crash.log");
            if (!File.Exists(p)) { _info.Text = L.T("暂无日志"); return; }
            try { Runner.LaunchExternal("notepad.exe", p); } catch (Exception ex) { Ui.ShowError(ex.Message); }
        };

        var delLogsBtn = Ui.Btn("删除日志", 96);
        delLogsBtn.Click += (_, _) =>
        {
            try
            {
                var crash = Path.Combine(AppPaths.DataDir, "crash.log");
                if (File.Exists(crash)) File.Delete(crash);
                if (Directory.Exists(AppPaths.LogsDir))
                    foreach (var f in Directory.GetFiles(AppPaths.LogsDir, "job-*.log"))
                        try { File.Delete(f); } catch { }
                _info.Text = L.T("日志已删除");
            }
            catch (Exception ex) { Ui.ShowError(ex.Message); }
        };

        // ---- Section 1: Appearance & Language (flat SettingsCards, zero nested cards) ----
        var appearanceSection = Ui.VStack(6,
            Ui.SectionTitle("外观与语言"),
            Ui.SettingsCard("\uE775", "界面语言", "切换后立即生效", _lang),
            Ui.SettingsCard("\uE790", "外观", "浅色、深色或跟随系统", _theme));

        // ---- Section 2: Component Center ----
        var compPanel = Ui.VStack(8,
            Ui.Row(8, (Ui.Auto(), dlBtn), (Ui.Auto(), rescanBtn), (Ui.Star(), _ffmpegStatus)),
            _dlBar,
            Ui.Row(8, (Ui.Px(132), Ui.Label("ffmpeg.exe")), (Ui.Star(), _ffmpeg)),
            Ui.Row(8, (Ui.Px(132), Ui.Label("ffprobe.exe")), (Ui.Star(), _ffprobe)),
            Ui.Row(8, (Ui.Px(132), Ui.Label("预览播放器")), (Ui.Star(), _player)),
            Ui.Row(8, (Ui.Px(132), Ui.Label("mkvmerge (可选)")), (Ui.Star(), _mkvmerge)),
            Ui.Row(8, (Ui.Px(132), Ui.Label("HandBrakeCLI (可选)")), (Ui.Star(), _hbCli)),
            Ui.Row(8, (Ui.Px(132), Ui.Label("MediaInfo.dll (可选)")), (Ui.Star(), _mediaInfo)));

        // ---- Section 3: Engine & Performance (flat SettingsCards) ----
        _customArgs.Width = 240;
        var perfSection = Ui.VStack(6,
            Ui.SectionTitle("引擎与性能"),
            Ui.SettingsCard("\uE950", "默认视频引擎", "默认使用 FFmpeg 独立进程；HandBrake 按需加载", _engine),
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
            Ui.Group("组件中心", compPanel, "留空路径则自动从工具目录与 PATH 探测；缺少 FFmpeg 可自动下载官方版本。"),
            perfSection,
            queueSection,
            Ui.VStack(6, footerRow, _info));

        RefreshComponentStatus();
    }

    private void LoadFromSettings()
    {
        _suppressAutoSave = true;
        try
        {
            var s = App.Settings;
            _lang.SelectedItem = s.Language == L.English ? L.English : L.Chinese;
            _theme.SelectedItem = _theme.Items.Contains(s.Theme) ? s.Theme : "跟随系统";

            _ffmpeg.Text = s.FfmpegPath ?? "";
            _ffprobe.Text = s.FfprobePath ?? "";
            _player.Text = s.PlayerPath ?? "";
            _mkvmerge.Text = s.MkvMergePath ?? "";
            _hbCli.Text = s.HandBrakePath ?? "";
            _mediaInfo.Text = s.MediaInfoPath ?? "";

            _engine.SelectedIndex = s.VideoEngine == "handbrake" ? 1 : 0;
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
            RefreshComponentStatus();
        }
        finally { _suppressAutoSave = false; }
    }

    private void RefreshComponentStatus()
    {
        _ffmpegStatus.Text = Tools.HasFfmpeg
            ? $"FFmpeg {L.T("已就绪")} · {Tools.Ffmpeg}"
            : L.T("未找到 ffmpeg，请在设置页一键下载或指定路径。");
    }

    private async System.Threading.Tasks.Task DownloadFfmpegAsync(Button btn)
    {
        if (_downloading) return;
        _downloading = true;
        btn.IsEnabled = false;
        _dlBar.Visibility = Visibility.Visible;
        try
        {
            var exe = await ToolDownloader.DownloadFfmpegAsync(p =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    _dlBar.IsIndeterminate = p.Fraction <= 0;
                    _dlBar.Value = p.Fraction;
                    _ffmpegStatus.Text = p.Stage;
                });
            }, CancellationToken.None);

            _ffmpeg.Text = exe;
            App.Settings.FfmpegPath = exe;
            App.Settings.FfprobePath = null;
            App.Settings.Save();
            Tools.Refresh(App.Settings);
            _ = Encoders.ScanAsync(force: true);
            App.Window?.RefreshFfmpegBanner();
            RefreshComponentStatus();
            _info.Text = L.T("FFmpeg 安装完成");
        }
        catch (Exception ex)
        {
            _info.Text = L.T("失败") + ": " + ex.Message;
        }
        finally
        {
            _downloading = false;
            btn.IsEnabled = true;
            _dlBar.Visibility = Visibility.Collapsed;
        }
    }

    private bool ToolPathsChanged()
    {
        var s = App.Settings;
        return !string.Equals(NullIfBlank(_ffmpeg.Text), s.FfmpegPath, StringComparison.Ordinal)
            || !string.Equals(NullIfBlank(_ffprobe.Text), s.FfprobePath, StringComparison.Ordinal)
            || !string.Equals(NullIfBlank(_player.Text), s.PlayerPath, StringComparison.Ordinal)
            || !string.Equals(NullIfBlank(_mkvmerge.Text), s.MkvMergePath, StringComparison.Ordinal)
            || !string.Equals(NullIfBlank(_hbCli.Text), s.HandBrakePath, StringComparison.Ordinal)
            || !string.Equals(NullIfBlank(_mediaInfo.Text), s.MediaInfoPath, StringComparison.Ordinal);
    }

    private void AutoSave(bool refreshTools = false)
    {
        if (_suppressAutoSave) return;
        Save(refreshTools, quiet: true);
    }

    private void Save(bool refreshTools = true, bool quiet = false)
    {
        var s = App.Settings;
        s.FfmpegPath = NullIfBlank(_ffmpeg.Text);
        s.FfprobePath = NullIfBlank(_ffprobe.Text);
        s.PlayerPath = NullIfBlank(_player.Text);
        s.MkvMergePath = NullIfBlank(_mkvmerge.Text);
        s.HandBrakePath = NullIfBlank(_hbCli.Text);
        s.MediaInfoPath = NullIfBlank(_mediaInfo.Text);

        s.VideoEngine = _engine.SelectedIndex == 1 ? "handbrake" : "ffmpeg";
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

        if (refreshTools)
        {
            Tools.Refresh(s);
            _ = Encoders.ScanAsync(force: true);
            App.Window?.RefreshFfmpegBanner();
            RefreshComponentStatus();
        }
        _info.Text = quiet
            ? L.T("设置已自动保存")
            : L.T("保存设置") + " · " + (Tools.HasFfmpeg ? Tools.Ffmpeg : L.T("未找到"));
    }

    private static string? NullIfBlank(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
}
