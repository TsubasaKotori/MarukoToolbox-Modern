using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace MarukoToolbox.Core;

/// <summary>
/// Process-wide lightweight reactive state store (MVVM-lite without external dependencies).
/// Keeps form inputs, loaded MediaInfo, and batch queues alive across theme/language switches
/// and enables seamless cross-page handoff (e.g. MediaInfo -> Video / Extract / Trim).
/// </summary>
public sealed class AppState : ObservableObject
{
    public static AppState Current { get; } = new();

    // ---- Video page state ----
    public string VideoInput { get; set; } = "";
    public string VideoOutput { get; set; } = "";
    public string VideoSubtitle { get; set; } = "";
    public MediaInfo? VideoMediaInfo { get; set; }
    public string VideoCrop { get; set; } = "";
    public string VideoExtraFilter { get; set; } = "";
    public string VideoExtraCodecParams { get; set; } = "";
    public bool VideoUseTimeRange { get; set; }
    public string VideoStartTime { get; set; } = "00:00:00";
    public string VideoEndTime { get; set; } = "00:00:00";
    /// <summary>Explicit user-selected audio track (-1 = all, 0..N = specific track), or null to use smart default.</summary>
    public int? VideoAudioTrackIndex { get; set; }
    /// <summary>Explicit user-selected subtitle track (0..N), or null to use default track 0.</summary>
    public int? VideoSubtitleTrackIndex { get; set; }
    public ObservableCollection<string> VideoBatch { get; } = new();

    // ---- Audio page state ----
    public string AudioInput { get; set; } = "";
    public string AudioOutput { get; set; } = "";
    public string AudioMergeOutput { get; set; } = "";
    public bool AudioMergeOutputManual { get; set; }
    public string AudioCustomArgs { get; set; } = "";
    public ObservableCollection<string> AudioBatch { get; } = new();

    // ---- Common page state ----
    public string PicImage { get; set; } = "";
    public string PicAudio { get; set; } = "";
    public string PicOutput { get; set; } = "";
    public string ClipInput { get; set; } = "";
    public string ClipOutput { get; set; } = "";
    public string ClipStart { get; set; } = "00:00:00";
    public string ClipEnd { get; set; } = "00:00:20";
    public MediaInfo? ClipMediaInfo { get; set; }
    public string RotateInput { get; set; } = "";
    public string RotateOutput { get; set; } = "";
    public string GifInput { get; set; } = "";
    public string GifOutput { get; set; } = "";
    // Option controls are restored from here because the page instance is released on navigation.
    public double PicKbps { get; set; } = 160;
    public double PicFps { get; set; } = 1;
    public double PicCrf { get; set; } = 23;
    public double PicSeconds { get; set; } = 0;
    public int PicFitIndex { get; set; } = 0;
    public bool PicCopyAudio { get; set; }
    public int ClipModeIndex { get; set; } = 0;
    public int RotateModeIndex { get; set; } = 0;
    public bool RotateLossless { get; set; } = true;
    public int GifFormatIndex { get; set; } = 0;
    public double GifFps { get; set; } = 12;
    public double GifWidth { get; set; } = 480;
    public string GifStart { get; set; } = "00:00:00";
    public double GifDuration { get; set; } = 5;

    // ---- Mux page state ----
    public ObservableCollection<MuxTrackItemState> MuxTracks { get; } = new();
    public string MuxOutput { get; set; } = "";
    public string MuxContainer { get; set; } = "mp4";
    public string MuxFps { get; set; } = "原样";
    public string MuxDar { get; set; } = "原样";
    public bool MuxPreferMkvMerge { get; set; } = true;
    public string MuxBatchAudioPolicy { get; set; } = "复制音频流";
    public string MuxBatchFormat { get; set; } = "mp4";
    public ObservableCollection<string> MuxBatch { get; } = new();

    // ---- Extract page state ----
    public string ExtractInput { get; set; } = "";
    public MediaInfo? ExtractMediaInfo { get; set; }
    public HashSet<int> ExtractSelectedStreams { get; } = new();
    public bool ExtractHasSavedSelection { get; set; }

    // ---- Filter / Script page state ----
    public FilterSpec FilterSpec { get; } = new();
    public string FilterOutput { get; set; } = "";
    public string FilterScriptMode { get; set; } = "ffmpeg"; // ffmpeg | vs | avs
    public string FilterCustomScript { get; set; } = "";
    public bool FilterScriptManual { get; set; }

    // ---- MediaInfo page state ----
    public string MediaInfoPath { get; set; } = "";
    public MediaInfo? MediaInfoData { get; set; }

    // Cross-page handoff events so an already-constructed target page updates cleanly
    public event Action<string>? VideoInputRequested;
    public event Action<IReadOnlyList<string>>? VideoBatchRequested;
    public event Action<string>? VideoFilterRequested;
    public event Action<string>? AudioInputRequested;
    public event Action<IReadOnlyList<string>>? AudioBatchRequested;
    public event Action<string>? ExtractInputRequested;
    public event Action<string>? ClipInputRequested;
    public event Action<IReadOnlyList<string>>? MuxFilesRequested;
    public event Action<string>? MediaInfoRequested;

    public void SendToVideo(string filePath)
    {
        if (!string.Equals(VideoInput, filePath, StringComparison.OrdinalIgnoreCase))
        {
            VideoAudioTrackIndex = null;
            VideoSubtitleTrackIndex = null;
            VideoMediaInfo = null;
            VideoOutput = "";
            VideoSubtitle = "";
        }
        VideoInput = filePath;
        VideoInputRequested?.Invoke(filePath);
    }

    public void SendBatchToVideo(IReadOnlyList<string> files)
    {
        if (files.Count == 0) return;
        var seen = new HashSet<string>(VideoBatch, StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            if (!string.IsNullOrWhiteSpace(f) && seen.Add(f))
                VideoBatch.Add(f);
        }
        VideoBatchRequested?.Invoke(files);
    }

    public void SendFilterToVideo(string filterExpr, string? sourceVideo = null)
    {
        VideoExtraFilter = filterExpr;
        if (!string.IsNullOrWhiteSpace(sourceVideo))
        {
            if (!string.Equals(VideoInput, sourceVideo, StringComparison.OrdinalIgnoreCase))
            {
                VideoAudioTrackIndex = null;
                VideoSubtitleTrackIndex = null;
                VideoMediaInfo = null;
                VideoOutput = "";
                VideoSubtitle = "";
            }
            VideoInput = sourceVideo;
        }
        VideoFilterRequested?.Invoke(filterExpr);
    }

    public void SendToAudio(string filePath)
    {
        if (!string.Equals(AudioInput, filePath, StringComparison.OrdinalIgnoreCase))
            AudioOutput = "";
        AudioInput = filePath;
        AudioInputRequested?.Invoke(filePath);
    }

    public void SendBatchToAudio(IReadOnlyList<string> files)
    {
        if (files.Count == 0) return;
        var seen = new HashSet<string>(AudioBatch, StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            if (!string.IsNullOrWhiteSpace(f) && seen.Add(f))
                AudioBatch.Add(f);
        }
        AudioBatchRequested?.Invoke(files);
    }

    public void SendToExtract(string filePath)
    {
        if (!string.Equals(ExtractInput, filePath, StringComparison.OrdinalIgnoreCase))
        {
            ExtractMediaInfo = null;
            ExtractSelectedStreams.Clear();
            ExtractHasSavedSelection = false;
        }
        ExtractInput = filePath;
        ExtractInputRequested?.Invoke(filePath);
    }

    public void SendToClip(string filePath)
    {
        if (!string.Equals(ClipInput, filePath, StringComparison.OrdinalIgnoreCase))
        {
            ClipMediaInfo = null;
            ClipOutput = "";
        }
        ClipInput = filePath;
        ClipInputRequested?.Invoke(filePath);
    }

    public void SendToMux(IReadOnlyList<string> files)
    {
        if (files.Count == 0) return;
        MuxFilesRequested?.Invoke(files);
    }

    public void SendToMediaInfo(string filePath)
    {
        if (!string.Equals(MediaInfoPath, filePath, StringComparison.OrdinalIgnoreCase))
            MediaInfoData = null;
        MediaInfoPath = filePath;
        MediaInfoRequested?.Invoke(filePath);
    }
}

public sealed class MuxTrackItemState : ObservableObject
{
    private string _filePath = "";
    private string _kind = "video";
    private int _streamIndex;
    private string _language = "";
    private string _title = "";
    private bool _isDefault;
    private double _delaySeconds;

    public string FilePath { get => _filePath; set { if (SetProperty(ref _filePath, value)) OnPropertyChanged(nameof(DisplayName)); } }
    public string Kind { get => _kind; set { if (SetProperty(ref _kind, value)) OnPropertyChanged(nameof(DisplayName)); } }
    public int StreamIndex { get => _streamIndex; set { if (SetProperty(ref _streamIndex, value)) OnPropertyChanged(nameof(DisplayName)); } }
    public int? ContainerTrackId { get; set; }
    public string Language { get => _language; set { if (SetProperty(ref _language, value)) OnPropertyChanged(nameof(DisplayName)); } }
    public string Title { get => _title; set { if (SetProperty(ref _title, value)) OnPropertyChanged(nameof(DisplayName)); } }
    public bool IsDefault { get => _isDefault; set { if (SetProperty(ref _isDefault, value)) OnPropertyChanged(nameof(DisplayName)); } }
    public double DelaySeconds { get => _delaySeconds; set { if (SetProperty(ref _delaySeconds, value)) OnPropertyChanged(nameof(DisplayName)); } }

    public string DisplayName
    {
        get
        {
            var kindLabel = Kind.ToLowerInvariant() switch
            {
                "video" => L.T("视频"),
                "audio" => L.T("音频"),
                "subtitle" => L.T("字幕"),
                _ => Kind,
            };
            return $"{kindLabel} · {System.IO.Path.GetFileName(FilePath)}" +
                (string.IsNullOrEmpty(Title) ? "" : $" 「{Title}」") +
                (string.IsNullOrEmpty(Language) ? "" : $" [{Language}]") +
                (Math.Abs(DelaySeconds) > 0.001 ? $" ({DelaySeconds:+0.###;-0.###}s)" : "") +
                (IsDefault ? $" [{L.T("默认")}]" : "");
        }
    }

    public MuxTrackInput ToInput() => new(FilePath, Kind, StreamIndex,
        string.IsNullOrWhiteSpace(Language) ? null : Language,
        string.IsNullOrWhiteSpace(Title) ? null : Title,
        IsDefault, DelaySeconds, ContainerTrackId);
}
