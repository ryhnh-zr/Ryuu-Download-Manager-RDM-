using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
#if RDM_DESKTOP
using Avalonia.Threading;
#else
using System.Windows;
#endif

namespace AriaFetch;

public enum DownloadStatus { Queued, Downloading, Paused, Completed, Failed, Scheduled }

public sealed class DownloadJob : INotifyPropertyChanged
{
    private string _url = "";
    private string _fileName = "";
    private string _outputPath = "";
    private DownloadStatus _status;
    private double _progress;
    private long _totalBytes;
    private long _downloadedBytes;
    private double _speedBytesPerSecond;
    private string _error = "";
    private int _currentLevel;
    private DateTimeOffset? _scheduledAt;
    private string _sha256 = "";
    private double _averageSpeedBytesPerSecond;
    private double _peakSpeedBytesPerSecond;
    private int _effectiveConnections;
    private bool _rangesSupported;
    private int _priority;
    private int _requestedConnections;
    private double _speedLimitMBps;
    private double _probeLatencyMilliseconds;
    private bool _serverThrottled;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public bool RememberFolder { get; set; } = true;
    [JsonIgnore] public string? ConnectionReason { get; set; }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<TaskCompletionSource, DateTimeOffset> _retryWaits = new();
    [JsonIgnore] public bool IsRetrying => !_retryWaits.IsEmpty;
    public void RetryNow() { foreach (var wait in _retryWaits.Keys) wait.TrySetResult(); }
    public void RefreshRetryStatus() { if (IsRetrying) OnPropertyChanged(nameof(StatusText)); }
    internal async Task WaitForRetryAsync(TimeSpan delay, CancellationToken token)
    {
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _retryWaits[signal] = DateTimeOffset.UtcNow + delay;
        OnPropertyChanged(nameof(StatusText));
        try
        {
            do
            {
                try { await signal.Task.WaitAsync(delay, token); return; }
                catch (TimeoutException) { }
                delay = TimeSpan.FromSeconds(2);
            } while (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable());
        }
        finally { _retryWaits.TryRemove(signal, out _); OnPropertyChanged(nameof(StatusText)); }
    }
    private string RetryStatus => !System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable() ? UiText.Get("Offline") :
        UiText.Format("RetryIn", Math.Max(0, Math.Ceiling((_retryWaits.Values.DefaultIfEmpty(DateTimeOffset.UtcNow).Min() - DateTimeOffset.UtcNow).TotalSeconds)));
    public string Url { get => _url; set => Set(ref _url, value); }
    public string FileName { get => _fileName; set { if (Set(ref _fileName, value)) { OnPropertyChanged(nameof(FileTypeText)); OnPropertyChanged(nameof(FileIcon)); OnPropertyChanged(nameof(FileAccent)); } } }
    public string OutputPath { get => _outputPath; set => Set(ref _outputPath, value); }
    public string OutputDirectory { get; set; } = "";
    public DownloadStatus Status { get => _status; set { if (Set(ref _status, value)) OnPropertyChanged(nameof(StatusText)); } }
    public double Progress { get => _progress; set { if (Set(ref _progress, value)) OnPropertyChanged(nameof(ProgressText)); } }
    public long TotalBytes { get => _totalBytes; set { if (Set(ref _totalBytes, value)) { OnPropertyChanged(nameof(SizeText)); OnPropertyChanged(nameof(ProgressText)); OnPropertyChanged(nameof(RemainingText)); } } }
    public long DownloadedBytes { get => _downloadedBytes; set { if (Set(ref _downloadedBytes, value)) { OnPropertyChanged(nameof(ProgressText)); OnPropertyChanged(nameof(SizeText)); OnPropertyChanged(nameof(RemainingText)); } } }
    public double SpeedBytesPerSecond { get => _speedBytesPerSecond; set { if (Set(ref _speedBytesPerSecond, value)) { OnPropertyChanged(nameof(SpeedText)); OnPropertyChanged(nameof(RemainingText)); OnPropertyChanged(nameof(MeasurementText)); } } }
    public double AverageSpeedBytesPerSecond { get => _averageSpeedBytesPerSecond; set { if (Set(ref _averageSpeedBytesPerSecond, value)) OnPropertyChanged(nameof(MeasurementText)); } }
    public double PeakSpeedBytesPerSecond { get => _peakSpeedBytesPerSecond; set { if (Set(ref _peakSpeedBytesPerSecond, value)) OnPropertyChanged(nameof(MeasurementText)); } }
    public int EffectiveConnections { get => _effectiveConnections; set { if (Set(ref _effectiveConnections, value)) { OnPropertyChanged(nameof(LevelText)); OnPropertyChanged(nameof(MeasurementText)); } } }
    public bool RangesSupported { get => _rangesSupported; set { if (Set(ref _rangesSupported, value)) OnPropertyChanged(nameof(MeasurementText)); } }
    public int Priority { get => _priority; set { if (Set(ref _priority, Math.Clamp(value, 0, 9))) OnPropertyChanged(nameof(MeasurementText)); } }
    public int RequestedConnections { get => _requestedConnections; set { if (Set(ref _requestedConnections, value <= 0 ? 0 : Math.Clamp(value, 1, 16))) OnPropertyChanged(nameof(MeasurementText)); } }
    public double SpeedLimitMBps { get => _speedLimitMBps; set { if (Set(ref _speedLimitMBps, double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 0)) OnPropertyChanged(nameof(MeasurementText)); } }
    public double ProbeLatencyMilliseconds { get => _probeLatencyMilliseconds; set => Set(ref _probeLatencyMilliseconds, value); }
    public bool ServerThrottled { get => _serverThrottled; set => Set(ref _serverThrottled, value); }
    private int _retryCount;
    public int RetryCount { get => Volatile.Read(ref _retryCount); set => Interlocked.Exchange(ref _retryCount, value); }
    internal void RecordRetry()
    {
        Interlocked.Increment(ref _retryCount);
        OnPropertyChanged(nameof(StatusText));
    }
    public string Error { get => _error; set { if (Set(ref _error, value)) OnPropertyChanged(nameof(StatusText)); } }
    public string ResumeValidator { get; set; } = "";
    public string ResumeValidatorKind { get; set; } = "";
    public int CurrentLevel { get => _currentLevel; set { if (Set(ref _currentLevel, value)) OnPropertyChanged(nameof(LevelText)); } }
    public int SegmentCount { get; set; }
    public DateTimeOffset? ScheduledUntil { get; set; }
    public DateTimeOffset? ScheduledAt { get => _scheduledAt; set { if (Set(ref _scheduledAt, value)) OnPropertyChanged(nameof(ScheduleText)); } }
    public string? ExpectedSha256 { get; set; }
    public string Sha256 { get => _sha256; set => Set(ref _sha256, value); }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    [JsonIgnore] public string StatusText => Status switch
    {
        DownloadStatus.Queued => UiText.Get("StatusQueued"),
        DownloadStatus.Downloading when IsRetrying => RetryStatus,
        DownloadStatus.Downloading => RetryCount == 0 ? UiText.Get("StatusDownloading") : $"{UiText.Get("StatusDownloading")} · {UiText.Get("Retries")} {RetryCount}",
        DownloadStatus.Paused => UiText.Get("StatusPaused"),
        DownloadStatus.Completed => UiText.Get("StatusCompleted"),
        DownloadStatus.Failed => string.IsNullOrWhiteSpace(Error) ? UiText.Get("StatusFailed") : UiText.Get("StatusFailed") + ": " + Error,
        DownloadStatus.Scheduled => UiText.Get("StatusScheduled"),
        _ => UiText.Get("Unavailable")
    };
    [JsonIgnore] public string ScheduleText => ScheduledAt is DateTimeOffset time ? time.ToLocalTime().ToString("yyyy/MM/dd HH:mm", UiText.CultureInfoForUi()) : UiText.Get("Unavailable");
    [JsonIgnore] public string ProgressText => TotalBytes > 0 ? $"{Progress:0.0}%" : FormatSize(DownloadedBytes);
    [JsonIgnore] public string SizeText => TotalBytes > 0 ? $"{FormatSize(DownloadedBytes)} / {FormatSize(TotalBytes)}" : UiText.Get("UnknownSize");
    [JsonIgnore] public string SpeedText => Status == DownloadStatus.Downloading ? FormatSize((long)SpeedBytesPerSecond) + "/s" : UiText.Get("Unavailable");
    [JsonIgnore] public string LevelText => EffectiveConnections > 0 ? EffectiveConnections.ToString(UiText.CultureInfoForUi()) : Status == DownloadStatus.Downloading && CurrentLevel > 0 ? $"L{CurrentLevel}" : UiText.Get("Unavailable");
    [JsonIgnore] public string MeasurementText => string.Join(Environment.NewLine,
        $"{UiText.Get("Speed")}: {SpeedText}",
        $"{UiText.Get("Average")}: {FormatSize((long)AverageSpeedBytesPerSecond)}/s",
        $"{UiText.Get("Remaining")}: {RemainingText}",
        $"{UiText.Get("Progress")}: {SizeText}",
        $"{UiText.Get("Connections")}: {LevelText}",
        $"HTTP Range: {(RangesSupported ? "✓" : "—")}",
        ConnectionReason == null ? "" : UiText.Get(ConnectionReason));
    [JsonIgnore] public string RemainingText
    {
        get
        {
            if (Status != DownloadStatus.Downloading || SpeedBytesPerSecond < 1 || TotalBytes <= DownloadedBytes) return UiText.Get("Unavailable");
            var remaining = TimeSpan.FromSeconds((TotalBytes - DownloadedBytes) / SpeedBytesPerSecond);
            return remaining.TotalHours >= 1 ? remaining.ToString(@"hh\:mm\:ss") : remaining.ToString(@"mm\:ss");
        }
    }
    private (string Icon, string Color) Artwork => Path.GetExtension(FileName).TrimStart('.').ToLowerInvariant() switch
    {
        "zip" or "rar" or "7z" or "gz" or "bz2" or "xz" or "tar" or "tgz" or "cab" or "iso" or "zst" => ("archive", "#F4AE76"),
        "mp4" or "mkv" or "webm" or "mov" or "avi" or "wmv" or "m4v" or "mpg" or "mpeg" or "flv" or "ts" => ("video", "#5E8FE3"),
        "mp3" or "flac" or "wav" or "m4a" or "aac" or "ogg" or "opus" or "wma" or "aiff" or "midi" => ("audio", "#58BC98"),
        "png" or "jpg" or "jpeg" or "gif" or "webp" or "svg" or "heic" or "bmp" or "tiff" or "tif" or "avif" or "psd" or "raw" or "ico" => ("image", "#A29AE9"),
        "pdf" or "doc" or "docx" or "txt" or "rtf" or "epub" or "mobi" or "odt" or "ppt" or "pptx" or "md" => ("document", "#DD84A8"),
        "xls" or "xlsx" or "csv" or "ods" or "tsv" => ("sheet", "#D5A33D"),
        "cs" or "js" or "tsx" or "jsx" or "py" or "java" or "cpp" or "c" or "h" or "css" or "html" or "json" or "xml" or "yaml" or "yml" or "toml" or "sh" or "rs" or "go" or "sql" => ("code", "#44B4BC"),
        "exe" or "msi" or "msix" or "apk" or "dmg" or "dll" or "deb" or "rpm" or "bat" or "cmd" or "ps1" => ("app", "#E98578"),
        _ => ("other", "#9297DF")
    };
    [JsonIgnore] public string FileIcon => "pack://application:,,,/RDM;component/Assets/FileIcons/" + Artwork.Icon + ".png";
    [JsonIgnore] public string FileAccent => Artwork.Color;

    [JsonIgnore] public string FileTypeText => (Path.GetExtension(FileName).TrimStart('.').ToUpperInvariant() is { Length: > 0 } extension ? extension[..Math.Min(4, extension.Length)] : "FILE");

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(StatusText)); OnPropertyChanged(nameof(ScheduleText)); OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(SpeedText)); OnPropertyChanged(nameof(LevelText)); OnPropertyChanged(nameof(RemainingText)); OnPropertyChanged(nameof(MeasurementText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
#if RDM_DESKTOP
        var dispatcher = Dispatcher.UIThread;
#else
        var dispatcher = Application.Current?.Dispatcher;
#endif
        if (dispatcher is null || dispatcher.CheckAccess()) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        else dispatcher.Invoke(() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)));
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{Math.Max(0, bytes)} B";
        string[] units = ["KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = -1;
        do { value /= 1024; unit++; } while (value >= 1024 && unit < units.Length - 1);
        return $"{value.ToString("0.##", UiText.CultureInfoForUi())} {units[unit]}";
    }
}
