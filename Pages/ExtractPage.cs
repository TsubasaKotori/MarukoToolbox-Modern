using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MarukoToolbox.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarukoToolbox.Pages;

/// <summary>
/// Modern visual Track Extractor: drops obsolete FLV / blind track 0..4 buttons and UI-blocking GetResult().
/// Asynchronously probes all video, audio, subtitle, attachment, and chapter streams; users simply check & extract losslessly.
/// </summary>
public sealed class ExtractPage : UserControl
{
    private readonly PathRow _fileRow = new("选择视频", 96);
    private readonly TextBlock _summary = Ui.Hint("拖入任意视频/音频文件，自动列出所有视频、音频、字幕与附件轨道");
    private readonly ListView _streamList = Ui.List(300);
    private readonly Button _extractBtn = Ui.PrimaryBtn("抽取选中轨道", 136);
    private readonly Button _chaptersBtn = Ui.Btn("导出章节文件", 120);
    private readonly TextBlock _info = Ui.Hint("");

    private readonly List<(StreamInfo Stream, CheckBox Box)> _rows = new();
    private MediaInfo? _mi;
    private CancellationTokenSource? _probeCts;

    public ExtractPage()
    {
        var st = AppState.Current;
        _fileRow.Text = st.ExtractInput;
        _fileRow.Box.PlaceholderText = L.T("选择或拖入媒体文件");

        _fileRow.Button.Click += async (_, _) =>
        {
            var p = await Pick.FileAsync(Pick.MediaFilters.Concat(Pick.AudioFilters));
            if (p != null) await LoadAsync(p);
        };
        Ui.AttachPathRowFileDrop(_fileRow, files =>
        {
            if (files.Count > 0) _ = LoadAsync(files[0]);
        }, "拖放媒体文件");
        Ui.AttachFileDrop(this, files =>
        {
            if (files.Count > 0) _ = LoadAsync(files[0]);
        });

        var clearFileBtn = Ui.ClearBtn();
        clearFileBtn.Click += (_, _) =>
        {
            CancelProbe();
            _fileRow.Text = "";
            AppState.Current.ExtractInput = "";
            AppState.Current.ExtractMediaInfo = null;
            AppState.Current.ExtractSelectedStreams.Clear();
            AppState.Current.ExtractHasSavedSelection = false;
            _mi = null;
            _streamList.Items.Clear();
            _rows.Clear();
            _extractBtn.IsEnabled = false;
            _chaptersBtn.Visibility = Visibility.Collapsed;
            _summary.Text = L.T("拖入任意视频/音频文件，自动列出所有视频、音频、字幕与附件轨道");
            _info.Text = "";
        };

        var selAll = Ui.Btn("全选", 72);
        var selAud = Ui.Btn("仅音频", 84);
        var selSub = Ui.Btn("仅字幕", 84);
        var selNone = Ui.Btn("清空选择", 88);
        selAll.Click += (_, _) => SetChecks(_ => true);
        selAud.Click += (_, _) => SetChecks(s => s.Type == "audio");
        selSub.Click += (_, _) => SetChecks(s => s.Type == "subtitle");
        selNone.Click += (_, _) => SetChecks(_ => false);

        _extractBtn.Click += OnExtract;
        _extractBtn.IsEnabled = false;
        _chaptersBtn.Click += OnExportChapters;
        _chaptersBtn.Visibility = Visibility.Collapsed;

        _streamList.SelectionMode = ListViewSelectionMode.None;

        var toolbar = Ui.Row(6,
            (Ui.Auto(), Ui.HStack(6, selAll, selAud, selSub, selNone)),
            (Ui.Star(), Ui.Label("")),
            (Ui.Auto(), _chaptersBtn),
            (Ui.Auto(), _extractBtn));

        Content = Ui.Page(
            Ui.Group("文件", Ui.VStack(6, _fileRow, _summary), null, clearFileBtn),
            Ui.Group("轨道抽取", Ui.VStack(8, _streamList, toolbar, _info),
                "自动识别每条轨道的编码与语言并匹配正确扩展名（.aac/.flac/.opus/.ass/.srt/.sup/字体附件），无损直出到源目录。"));

        SubscribeEvents();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        if (st.ExtractMediaInfo != null) RenderStreams(st.ExtractMediaInfo);
        else if (!string.IsNullOrWhiteSpace(st.ExtractInput) && File.Exists(st.ExtractInput))
            _ = LoadAsync(st.ExtractInput);
    }

    private bool _subscribed;

    private void SubscribeEvents()
    {
        if (_subscribed) return;
        _subscribed = true;
        AppState.Current.ExtractInputRequested += OnExternalInput;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SubscribeEvents();
        var pending = AppState.Current.ExtractInput;
        if (!string.IsNullOrWhiteSpace(pending) &&
            !string.Equals(_fileRow.Text, pending, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(pending))
        {
            _ = LoadAsync(pending);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            _subscribed = false;
            AppState.Current.ExtractInputRequested -= OnExternalInput;
        }
        CancelProbe();
    }

    private void CancelProbe()
    {
        var cts = _probeCts;
        _probeCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
    }

    private void OnExternalInput(string path) => DispatcherQueue.TryEnqueue(() => _ = LoadAsync(path));

    private async Task LoadAsync(string path)
    {
        CancelProbe();
        _probeCts = new CancellationTokenSource();
        var ct = _probeCts.Token;

        _fileRow.Text = path;
        AppState.Current.ExtractInput = path;
        _summary.Text = L.T("正在读取媒体信息…");
        _streamList.Items.Clear();
        _rows.Clear();
        _extractBtn.IsEnabled = false;
        _chaptersBtn.Visibility = Visibility.Collapsed;

        var mi = await Ff.ProbeAsync(path, ct);
        if (ct.IsCancellationRequested) return;

        _mi = mi;
        AppState.Current.ExtractMediaInfo = mi;
        // A freshly probed file starts from the default audio/subtitle selection.
        AppState.Current.ExtractSelectedStreams.Clear();
        AppState.Current.ExtractHasSavedSelection = false;
        if (mi == null)
        {
            _summary.Text = L.T("无法读取媒体信息（不是媒体文件，或 ffprobe 不可用）。");
            return;
        }
        RenderStreams(mi);
    }

    private void RenderStreams(MediaInfo mi)
    {
        _mi = mi;
        _summary.Text = mi.CompactSummary;
        _streamList.Items.Clear();
        _rows.Clear();

        foreach (var s in mi.Streams)
        {
            var typeTag = s.IsAttachedPic ? L.T("封面") : s.Type.ToLowerInvariant() switch
            {
                "video" => L.T("视频"),
                "audio" => L.T("音频"),
                "subtitle" => L.T("字幕"),
                "attachment" => L.T("附件"),
                _ => s.Type,
            };
            // Restore the user's previous selection for the cached media info; also survives page rebuilds.
            var saved = AppState.Current.ExtractSelectedStreams;
            var initial = AppState.Current.ExtractHasSavedSelection
                ? saved.Contains(s.Index)
                : s.Type is "audio" or "subtitle";
            var chk = Ui.Chk(s.ShortLabel, initial);
            chk.Checked += (_, _) => { saved.Add(s.Index); AppState.Current.ExtractHasSavedSelection = true; };
            chk.Unchecked += (_, _) => { saved.Remove(s.Index); AppState.Current.ExtractHasSavedSelection = true; };
            var row = Ui.HStack(8, Ui.Badge(typeTag), chk);
            _rows.Add((s, chk));
            _streamList.Items.Add(row);
        }

        _extractBtn.IsEnabled = _rows.Count > 0;
        _chaptersBtn.Visibility = mi.Chapters.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _info.Text = L.F("检测到 {0} 条轨道{1}", "Found {0} streams{1}",
            mi.Streams.Count, mi.Chapters.Count > 0 ? L.F("、{0} 个章节", ", {0} chapters", mi.Chapters.Count) : "");
    }

    private void SetChecks(Func<StreamInfo, bool> pred)
    {
        foreach (var (s, box) in _rows) box.IsChecked = pred(s);
    }

    private void OnExtract(object sender, RoutedEventArgs e)
    {
        if (_mi == null || !File.Exists(_mi.Path)) { Ui.ShowError("请先选择视频"); return; }
        var selected = _rows.Where(r => r.Box.IsChecked == true).Select(r => r.Stream).ToList();
        if (selected.Count == 0) { Ui.ShowError("请至少勾选一条要抽取的轨道"); return; }
        if (!Ui.CheckFfmpegAvailable()) return;

        var src = Path.GetFullPath(_mi.Path);
        var dir = Path.GetDirectoryName(src) ?? "";
        if (!string.IsNullOrEmpty(dir) && !Ui.ValidateOutputDirectory(dir, out dir)) return;
        var baseName = Path.GetFileNameWithoutExtension(src);
        var srcFileName = Path.GetFileName(src);
        var duration = _mi.Duration;
        var ffmpegExe = Tools.HasFfmpeg ? Tools.Ffmpeg : "ffmpeg";

        var reserved = TaskQueue.Current.GetReservedOutputPaths();
        var specs = new List<QueueJobSpec>(selected.Count);
        for (int i = 0; i < selected.Count; i++)
        {
            var st = selected[i];
            var ext = Cmd.ExtractExtensionFor(st);
            var fallbackName = $"{baseName}_{st.Type}_track{st.Index}{ext}";
            string candidate = st.Type == "attachment"
                ? Cmd.ResolveSafeAttachmentPath(dir, st.AttachmentFileName, fallbackName)
                : Path.Combine(dir, fallbackName);
            var output = Cmd.UniquePath(candidate, reserved);
            if (!Cmd.IsPathInside(dir, output))
            {
                Ui.ShowError(L.T("附件输出路径不安全，已阻止写入。"));
                return;
            }
            var args = Cmd.ExtractStream(src, st, output);

            specs.Add(new QueueJobSpec(
                $"{L.T("抽取")} #{st.Index} ({st.Codec}) · {srcFileName}",
                async ctx =>
                {
                    ctx.ExpectedSeconds = duration;
                    await ctx.RunFfmpegAsync(args).ConfigureAwait(false);
                },
                FileName: srcFileName,
                OutputPath: output,
                EngineTag: "FFmpeg",
                CommandPreview: Runner.FormatCommandLine(ffmpegExe, args)));
        }

        TaskQueue.Current.EnqueueRange(specs, openWindow: true);
        _info.Text = L.F("已提交 {0} 条轨道抽取任务", "Queued {0} track extraction jobs", specs.Count);
    }

    private void OnExportChapters(object sender, RoutedEventArgs e)
    {
        if (_mi == null || _mi.Chapters.Count == 0) return;
        if (!File.Exists(_mi.Path)) { Ui.ShowError(L.F("文件不存在：{0}", "File not found: {0}", _mi.Path)); return; }
        var dir = Path.GetDirectoryName(_mi.Path) ?? "";
        if (!string.IsNullOrEmpty(dir) && !Ui.ValidateOutputDirectory(dir, out dir)) return;
        var outPath = Cmd.UniquePath(
            Path.Combine(dir, Path.GetFileNameWithoutExtension(_mi.Path) + "_chapters.txt"),
            TaskQueue.Current.GetReservedOutputPaths());
        var sb = new StringBuilder();
        for (int i = 0; i < _mi.Chapters.Count; i++)
        {
            var ch = _mi.Chapters[i];
            var ts = TimeSpan.FromSeconds(Math.Max(0, ch.StartSeconds));
            var idx = (i + 1).ToString("00");
            sb.AppendLine($"CHAPTER{idx}={(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds:000}");
            sb.AppendLine($"CHAPTER{idx}NAME={ch.Title}");
        }
        try
        {
            File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
            _info.Text = L.F("已导出章节文件：{0}", "Chapters exported: {0}", outPath);
        }
        catch (Exception ex) { Ui.ShowError(ex.Message); }
    }
}
