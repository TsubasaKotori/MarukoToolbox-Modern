using System;
using System.Diagnostics;
using System.IO;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarukoToolbox.Pages;

public sealed class SettingsPage : UserControl
{
    private readonly ComboBox _lang = Ui.Combo(Core.L.Chinese, Core.L.English);
    private readonly ComboBox _theme = Ui.Combo("跟随系统", "浅色", "深色");
    private readonly CheckBox _splash = Ui.Chk("显示启动画面", true);
    private readonly CheckBox _tray = Ui.Chk("托盘模式");
    private readonly ComboBox _priority = Ui.Combo("普通", "高", "低", "实时");
    private readonly NumBox _threads = Ui.Num(16, 0, 128);
    private readonly TextBox _custom = Ui.Text();
    private readonly PathRow _player = new("...");
    private readonly PathRow _ffmpeg = new("...");
    private readonly PathRow _ffprobe = new("...");
    private readonly CheckBox _cleanup = Ui.Chk("退出程序时删除所有临时文件", true);
    private readonly CheckBox _update = Ui.Chk("检查更新", true);
    private readonly CheckBox _x265 = Ui.Chk("启用x265", true);
    private readonly CheckBox _shutdown = Ui.Chk("压制完成自动关机");
    private readonly NumBox _retry = Ui.Num(0, 0, 10, 1, 80);
    private readonly TextBlock _info = Ui.Hint("");

    public SettingsPage()
    {
        var s = App.Settings;
        _lang.SelectedItem = s.Language == Core.L.English ? Core.L.English : Core.L.Chinese;
        _lang.SelectionChanged += (_, _) =>
        {
            if (_lang.SelectedItem is not string picked) return;
            App.Settings.Language = picked;
            App.Settings.Save();
            Core.L.SetLanguage(picked);
            App.Window?.ApplyLanguage();
        };
        _theme.SelectedItem = _theme.Items.Contains(s.Theme) ? s.Theme : "跟随系统";
        _theme.SelectionChanged += (_, _) =>
        {
            if (_theme.SelectedItem is not string picked) return;
            App.Settings.Theme = picked;
            App.Settings.Save();
            App.Window?.ApplyTheme();
            _info.Text = "外观已切换为：" + picked;
        };
        _shutdown.IsChecked = s.ShutdownWhenDone;
            _retry.Value = s.BatchRetryCount;
        _threads.Value = s.Threads;
        _player.Text = s.PlayerPath ?? "";
        _ffmpeg.Text = s.FfmpegPath ?? "";
        _ffprobe.Text = s.FfprobePath ?? "";

        _ffmpeg.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(new[] { ".exe" });
            if (p != null) _ffmpeg.Text = p;
        };
        _ffprobe.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(new[] { ".exe" });
            if (p != null) _ffprobe.Text = p;
        };
        _player.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(new[] { ".exe" });
            if (p != null) _player.Text = p;
        };

        var save = Ui.Btn("保存设置", 96);
        save.Click += (_, _) => Save();
        var reset = Ui.Btn("还原默认设置", 120);
        reset.Click += (_, _) =>
        {
            App.ResetSettings();
            App.Settings.Save();
            Tools.Refresh();
            RestoreUi();
            _theme.SelectedItem = "跟随系统";
        App.Window?.ApplyTheme();
        _info.Text = "已还原默认设置";
        };
        var viewLog = Ui.Btn("查看日志", 96);
        viewLog.Click += (_, _) => OpenLog();
        var delLog = Ui.Btn("删除日志", 96);
        delLog.Click += (_, _) =>
        {
            try
            {
                var path = Path.Combine(AppSettings.Dir, "crash.log");
                if (File.Exists(path)) File.Delete(path);
                _info.Text = "日志已删除";
            }
            catch (Exception ex) { Ui.ShowError(ex.Message); }
        };

        var settings = new StackPanel { Spacing = 4 };
        settings.Children.Add(Ui.Row(6, (Ui.Px(70), Ui.Label("界面语言")), (Ui.Px(150), _lang),
            (Ui.Auto(), Ui.Hint("切换后立即生效"))));
        settings.Children.Add(Ui.Row(6, (Ui.Px(70), Ui.Label("外观")), (Ui.Px(150), _theme),
            (Ui.Auto(), Ui.Hint("跟随系统设置自动切换浅色/深色"))));
        settings.Children.Add(Ui.HStack(20, _splash, _tray));

        var x264 = new StackPanel { Spacing = 4 };
        x264.Children.Add(Ui.Row(6, (Ui.Px(80), Ui.Label("x264优先级")), (Ui.Px(120), _priority),
            (Ui.Px(80), Ui.Label("x264线程")), (Ui.Px(120), _threads), (Ui.Auto(), Ui.Label("0 为自动"))));

        x264.Children.Add(_custom);

        var feature = new StackPanel { Spacing = 4 };
        feature.Children.Add(Ui.Row(6, (Ui.Px(80), Ui.Label("ffmpeg")), (Ui.Star(), _ffmpeg)));
        feature.Children.Add(Ui.Row(6, (Ui.Px(80), Ui.Label("ffprobe")), (Ui.Star(), _ffprobe)));
        feature.Children.Add(Ui.Row(6, (Ui.Px(80), Ui.Label("预览播放器")), (Ui.Star(), _player)));
        feature.Children.Add(Ui.HStack(20, _cleanup, _update, _x265, _shutdown));
        feature.Children.Add(Ui.Row(6,
            (Ui.Px(176), Ui.Label("批量压制失败重试")), (Ui.Px(80), _retry), (Ui.Px(30), Ui.Label("次")),
            (Ui.Star(), Ui.Hint("0 = 不重试，直接跳过该文件继续下一个") )));

        Content = Ui.Page(
            Ui.Group("界面设置", settings),
            Ui.Group("x264设置", x264, "自定义命令行参数会覆盖内置参数，但界面上设置的参数依然生效。"),
            Ui.Group("功能设置", feature),
            new StackPanel
            {
                Spacing = 4,
                Children = { Ui.HStack(10, save, reset, viewLog, delLog), _info }
            });
    }

    private void RestoreUi()
    {
        var s = App.Settings;
        _lang.SelectedItem = s.Language == Core.L.English ? Core.L.English : Core.L.Chinese;
        _theme.SelectedItem = _theme.Items.Contains(s.Theme) ? s.Theme : "跟随系统";
        _shutdown.IsChecked = s.ShutdownWhenDone;
            _retry.Value = s.BatchRetryCount;
        _threads.Value = s.Threads;
        _player.Text = s.PlayerPath ?? "";
        _ffmpeg.Text = s.FfmpegPath ?? "";
        _ffprobe.Text = s.FfprobePath ?? "";
        _info.Text = "当前使用：" + (string.IsNullOrEmpty(Tools.Ffmpeg) ? "未找到 ffmpeg" : Tools.Ffmpeg);
    }

    private void Save()
    {
        var s = App.Settings;
        s.Threads = Ui.IVal(_threads);
        s.ShutdownWhenDone = _shutdown.IsChecked == true;
            s.BatchRetryCount = (int)_retry.Value;
        s.PlayerPath = string.IsNullOrWhiteSpace(_player.Text) ? null : _player.Text;
        s.FfmpegPath = string.IsNullOrWhiteSpace(_ffmpeg.Text) ? null : _ffmpeg.Text;
        s.FfprobePath = string.IsNullOrWhiteSpace(_ffprobe.Text) ? null : _ffprobe.Text;
        s.Save();
        Tools.Refresh();
        _info.Text = "已保存。ffmpeg：" + (string.IsNullOrEmpty(Tools.Ffmpeg) ? "未找到" : Tools.Ffmpeg);
    }

    private void OpenLog()
    {
        try
        {
            var path = Path.Combine(AppSettings.Dir, "crash.log");
            if (!File.Exists(path))
            {
                _info.Text = "暂无日志";
                return;
            }
            Process.Start(new ProcessStartInfo("notepad.exe", path) { UseShellExecute = false });
        }
        catch (Exception ex) { Ui.ShowError(ex.Message); }
    }
}
