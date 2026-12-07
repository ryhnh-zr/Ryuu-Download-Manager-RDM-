using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Collections.Concurrent;
using System.IO;
using System.Globalization;
#if RDM_DESKTOP
using Avalonia.Threading;
#else
using System.Windows;
#endif

namespace AriaFetch;

public sealed class DownloadManager
{
    public const int MaxConcurrentDownloads = 5;
    public const int MaxSpeedLevel = 16;
    public const int DefaultRetryAttempts = 4;
    private const int MaxQueueItems = 500;
    private const long MinSegmentedSize = 2 * 1024 * 1024;
    private const int MaxProfileHosts = 20;
    private const int MaxProfileHeaders = 8;
    private static readonly TimeSpan RequestHeaderTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ResponseIdleTimeout = TimeSpan.FromSeconds(45);
    private static readonly byte[] QueueFileMagic = Encoding.ASCII.GetBytes("RDMQ1\n");
#if RDM_DESKTOP
    private static string AccountIdentity => Environment.UserName;
#else
    private static string AccountIdentity => System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? "unknown-user";
#endif
    private static readonly byte[] QueueEncryptionEntropy = SHA256.HashData(Encoding.UTF8.GetBytes(
        "RDM queue / " + AccountIdentity));
    private static readonly byte[] ProfileEncryptionEntropy = SHA256.HashData(Encoding.UTF8.GetBytes(
        "RDM site-profiles / " + AccountIdentity));
    private static readonly HashSet<string> BlockedProfileHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "host", "range", "if-range", "if-match", "if-none-match", "if-modified-since", "content-length",
        "transfer-encoding", "connection", "upgrade", "proxy-connection", "te", "trailer", "keep-alive", "expect"
    };
    private readonly DownloadSlotGate _slots = new(MaxConcurrentDownloads);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _cancellations = new();
    private readonly ConcurrentDictionary<string, Task> _tasks = new();
    private readonly ConcurrentDictionary<string, SpeedSample> _speedSamples = new();
    private readonly ConcurrentDictionary<string, long> _lastProgressDisplay = new();
    private readonly ConcurrentDictionary<string, long> _lastProgressPersist = new();
    private readonly ConcurrentDictionary<string, string> _destinationFoldersByExtension = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<SiteHeader>> _siteProfiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _profileLock = new();
    private readonly object _taskLock = new();
    private readonly object _stateLock = new();
    private readonly string _stateDirectory;
    private readonly string _stateFile;
    private readonly string _profileFile;
    private readonly string _partsDirectory;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };
    private readonly HttpClient _http;
    private readonly DownloadRateLimiter _rateLimiter = new();
    private bool _isClosing;
    private bool _stateLoadFailed;

    public ObservableCollection<DownloadJob> Jobs { get; } = [];
    public string DestinationFolder { get; private set; }
    public string? StateLoadWarning { get; private set; }
    public string? StateSaveWarning { get; private set; }
    public int MinimumSpeedLevel { get; private set; } = 1;
    public int MaximumSpeedLevel { get; private set; } = 8;
    public int ActiveDownloadLimit { get; private set; } = MaxConcurrentDownloads;
    public int MaxRetryAttempts { get; private set; } = DefaultRetryAttempts;
    public int DefaultConnections { get; private set; }
    public string AccelerationPreset { get; private set; } = "balanced";
    public double SpeedLimitMBps { get; private set; }
    public IReadOnlyCollection<string> SiteProfileHosts { get { lock (_profileLock) return _siteProfiles.Keys.OrderBy(host => host, StringComparer.OrdinalIgnoreCase).ToArray(); } }
    public bool AutoResumeInterrupted { get; private set; } = true;
    public bool CalculateSha256 { get; private set; } = true;
    public bool ShowCompletionDialog { get; private set; } = true;
    public string UiLanguage { get; private set; } = "fa";
    public string UiTheme { get; private set; } = "light";
    public event Action<string>? Message;
    public sealed record HistoryEntry(string Id, string FileName, string OutputPath, DateTimeOffset Finished, string? Url = null);
    private readonly List<HistoryEntry> _history = [];
    public HistoryEntry[] GetHistory() { lock (_history) return _history.ToArray(); }
    private void Remember(DownloadJob job, DateTimeOffset finished)
    {
        lock (_history)
        {
            _history.RemoveAll(entry => entry.Id == job.Id);
            _history.Insert(0, new(job.Id, job.FileName, job.OutputPath, finished, job.Url));
            if (_history.Count > 500) _history.RemoveAt(500);
        }
    }
    public event Action<DownloadJob>? DownloadCompleted;

    public DownloadManager()
    {
        var configuredDataDirectory = Environment.GetEnvironmentVariable("ARIAFETCH_DATA_DIR");
        _stateDirectory = Path.GetFullPath(string.IsNullOrWhiteSpace(configuredDataDirectory) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RDM") : configuredDataDirectory);
        _stateFile = Path.Combine(_stateDirectory, "queue.json");
        _profileFile = Path.Combine(_stateDirectory, "profiles.dpapi");
        _partsDirectory = Path.Combine(_stateDirectory, "parts");
        Directory.CreateDirectory(_partsDirectory);
        var configuredDownloadDirectory = Environment.GetEnvironmentVariable("ARIAFETCH_DOWNLOAD_DIR");
        DestinationFolder = Path.GetFullPath(string.IsNullOrWhiteSpace(configuredDownloadDirectory) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads") : configuredDownloadDirectory);
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            MaxConnectionsPerServer = MaxConcurrentDownloads * MaxSpeedLevel,
            EnableMultipleHttp2Connections = true,
            ConnectTimeout = TimeSpan.FromSeconds(20)
        };
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan, DefaultRequestVersion = HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
        LoadProfiles();
        LoadState();
        _slots.SetLimit(ActiveDownloadLimit);
    }

    private void LoadState()
    {
        try
        {
            if (!File.Exists(_stateFile)) return;
            if (new FileInfo(_stateFile).Length > 10 * 1024 * 1024) throw new InvalidDataException("فایل صف از اندازه مجاز بزرگ‌تر است.");
            var bytes = File.ReadAllBytes(_stateFile);
            bool encrypted = bytes.Length >= QueueFileMagic.Length && bytes.AsSpan(0, QueueFileMagic.Length).SequenceEqual(QueueFileMagic);
            string json;
            if (encrypted)
            {
                try
                {
                    var protectedBytes = bytes.AsSpan(QueueFileMagic.Length).ToArray();
                    json = Encoding.UTF8.GetString(UnprotectState(protectedBytes, QueueEncryptionEntropy));
                }
                catch (CryptographicException ex)
                {
                    throw new InvalidDataException("صف دانلود با حساب فعلی ویندوز قابل رمزگشایی نیست؛ فایل اصلی حفظ شد.", ex);
                }
            }
            else json = Encoding.UTF8.GetString(bytes);
            var data = JsonSerializer.Deserialize<QueueState>(json);
            if (data is null) throw new InvalidDataException("ساختار صف دانلود معتبر نیست.");
            if (!string.IsNullOrWhiteSpace(data.DestinationFolder) && Path.IsPathFullyQualified(data.DestinationFolder)) DestinationFolder = Path.GetFullPath(data.DestinationFolder);
            foreach (var pair in data.DestinationFoldersByExtension ?? [])
            {
                var extension = NormalizeExtension(pair.Key);
                if (extension.Length > 0 && !string.IsNullOrWhiteSpace(pair.Value) && Path.IsPathFullyQualified(pair.Value))
                    _destinationFoldersByExtension[extension] = Path.GetFullPath(pair.Value);
            }
            MinimumSpeedLevel = Math.Clamp(data.MinimumSpeedLevel, 1, MaxSpeedLevel);
            MaximumSpeedLevel = Math.Clamp(data.MaximumSpeedLevel, MinimumSpeedLevel, MaxSpeedLevel);
            ActiveDownloadLimit = Math.Clamp(data.ActiveDownloadLimit, 1, MaxConcurrentDownloads);
            MaxRetryAttempts = Math.Clamp(data.MaxRetryAttempts, 1, 8);
            DefaultConnections = data.DefaultConnections <= 0 ? 0 : Math.Clamp(data.DefaultConnections, 1, MaxSpeedLevel);
            AccelerationPreset = data.AccelerationPreset is "stable" or "balanced" or "turbo" ? data.AccelerationPreset : "balanced";
            SpeedLimitMBps = double.IsFinite(data.SpeedLimitMBps) ? Math.Clamp(data.SpeedLimitMBps, 0, 100) : 0;
            AutoResumeInterrupted = data.AutoResumeInterrupted;
            CalculateSha256 = data.CalculateSha256;
            ShowCompletionDialog = data.ShowCompletionDialog;
            UiLanguage = UiText.Normalize(data.UiLanguage);
            UiTheme = data.UiTheme is "light" or "dark" ? data.UiTheme : "light";
            _rateLimiter.SetLimit(SpeedLimitMBps <= 0 ? 0 : (long)(SpeedLimitMBps * 1024 * 1024));
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var job in (data.Jobs ?? []).Take(MaxQueueItems))
            {
                if (!IsSupportedUrl(job.Url)) continue;
                job.FileName = SafeFileName(job.FileName, new Uri(job.Url));
                if (!Guid.TryParseExact(job.Id, "N", out _) || !seenIds.Add(job.Id))
                {
                    job.Id = Guid.NewGuid().ToString("N");
                    seenIds.Add(job.Id);
                    job.ResumeValidator = "";
                    job.ResumeValidatorKind = "";
                    job.CurrentLevel = 0;
                }
                job.CurrentLevel = Math.Clamp(job.CurrentLevel, 0, MaxSpeedLevel);
                job.SegmentCount = Math.Clamp(job.SegmentCount, 0, MaxSpeedLevel);
                job.RequestedConnections = job.RequestedConnections <= 0 ? 0 : Math.Clamp(job.RequestedConnections, 1, MaxSpeedLevel);
                job.Priority = Math.Clamp(job.Priority, 0, 9);
                job.SpeedLimitMBps = double.IsFinite(job.SpeedLimitMBps) ? Math.Clamp(job.SpeedLimitMBps, 0, 100) : 0;
                if (job.SpeedLimitMBps > 0) _rateLimiter.SetJobLimit(job.Id, (long)(job.SpeedLimitMBps * 1024 * 1024));
                if (!string.IsNullOrWhiteSpace(job.OutputDirectory) && Path.IsPathFullyQualified(job.OutputDirectory)) job.OutputDirectory = Path.GetFullPath(job.OutputDirectory);
                else job.OutputDirectory = "";
                if (!Enum.IsDefined(typeof(DownloadStatus), job.Status)) job.Status = DownloadStatus.Queued;
                if (job.Status == DownloadStatus.Scheduled && job.ScheduledAt is null) job.Status = DownloadStatus.Queued;
                if (job.Status == DownloadStatus.Downloading) job.Status = AutoResumeInterrupted ? DownloadStatus.Queued : DownloadStatus.Paused;
                job.SpeedBytesPerSecond = 0;
                Jobs.Add(job);
            }
            if (data.History != null) _history.AddRange(data.History.Take(500));
            else foreach (var job in Jobs.Reverse().Where(j => j.Status == DownloadStatus.Completed))
                Remember(job, File.Exists(job.OutputPath) ? File.GetLastWriteTimeUtc(job.OutputPath) : job.CreatedAt);
            if (!encrypted) SaveState();
        }
        catch (Exception ex)
        {
            _stateLoadFailed = true;
            StateLoadWarning = "صف قبلی باز نشد و برای حفظ دادهٔ اصلی بازنویسی نمی‌شود: " + ex.Message;
            Message?.Invoke(StateLoadWarning);
        }
    }

    public void StartQueuedJobs()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var job in Jobs.Where(j => j.Status == DownloadStatus.Scheduled && (j.ScheduledAt is null || j.ScheduledAt.Value <= now)).ToArray())
        {
            job.ScheduledAt = null;
            job.Status = DownloadStatus.Queued;
        }
        // Honor the per-download priority when releasing work into the five-slot gate.
        // CreatedAt is a stable FIFO tie-breaker so equal-priority jobs remain predictable.
        foreach (var job in Jobs.Where(j => j.Status == DownloadStatus.Queued)
                     .OrderByDescending(j => j.Priority)
                     .ThenBy(j => j.CreatedAt)
                     .ToArray()) Start(job);
        SaveState();
    }

    public async Task StartAllAsync()
    {
        foreach (var job in Jobs.Where(j => j.Status is DownloadStatus.Paused or DownloadStatus.Failed).ToArray())
            await ResumeAsync(job);
        StartQueuedJobs();
    }

    public async Task PauseAllAsync()
    {
        var targets = Jobs.Where(j => j.Status is DownloadStatus.Downloading or DownloadStatus.Queued).ToArray();
        foreach (var job in targets) Pause(job);
        Task[] active;
        lock (_taskLock) active = targets.Select(j => _tasks.TryGetValue(j.Id, out var task) ? task : Task.CompletedTask)
            .Where(t => !t.IsCompleted).ToArray();
        try { await Task.WhenAll(active); } catch { }
        SaveState();
    }

    public int ProcessScheduledJobs()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var job in Jobs.Where(j => j.ScheduledUntil <= now && j.Status is (DownloadStatus.Scheduled or DownloadStatus.Queued or DownloadStatus.Downloading)).ToArray()) Pause(job);
        var due = Jobs.Where(j => j.Status == DownloadStatus.Scheduled && (j.ScheduledAt is null || j.ScheduledAt.Value <= now)).ToArray();
        foreach (var job in due)
        {
            job.ScheduledAt = null;
            job.Status = DownloadStatus.Queued;
            Start(job);
        }
        if (due.Length > 0) SaveState();
        return due.Length;
    }

    public void SetDestination(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("پوشه معتبر نیست.");
        Directory.CreateDirectory(folder);
        DestinationFolder = Path.GetFullPath(folder);
        SaveState();
    }

    public string GetDestinationFolder(DownloadJob job)
    {
        if (job.Status == DownloadStatus.Completed && !string.IsNullOrWhiteSpace(job.OutputPath) && Path.IsPathFullyQualified(job.OutputPath))
            return Path.GetDirectoryName(Path.GetFullPath(job.OutputPath)) ?? DestinationFolder;
        if (!string.IsNullOrWhiteSpace(job.OutputDirectory) && Path.IsPathFullyQualified(job.OutputDirectory)) return Path.GetFullPath(job.OutputDirectory);
        var extension = NormalizeExtension(Path.GetExtension(job.FileName));
        return extension.Length > 0 && _destinationFoldersByExtension.TryGetValue(extension, out var folder) ? folder : DestinationFolder;
    }

    public void SetJobDestination(DownloadJob job, string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("پوشه معتبر نیست.");
        string fullPath = Path.GetFullPath(folder);
        Directory.CreateDirectory(fullPath);
        job.OutputDirectory = fullPath;
        string extension = NormalizeExtension(Path.GetExtension(job.FileName));
        if (extension.Length > 0) _destinationFoldersByExtension[extension] = fullPath;
        SaveState();
    }

    public async Task SetJobDestinationAsync(DownloadJob job, string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("پوشه معتبر نیست.");
        string fullPath = Path.GetFullPath(folder);
        Directory.CreateDirectory(fullPath);
        string extension = NormalizeExtension(Path.GetExtension(job.FileName));
        if (job.Status == DownloadStatus.Completed && File.Exists(job.OutputPath))
        {
            string oldFolder = Path.GetDirectoryName(Path.GetFullPath(job.OutputPath)) ?? "";
            if (!string.Equals(oldFolder.TrimEnd(Path.DirectorySeparatorChar), fullPath.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            {
                string movedPath = await Task.Run(() => MoveToUniquePath(job.OutputPath, fullPath, job.FileName));
                MarkInternetZone(movedPath);
                job.OutputPath = movedPath;
                job.FileName = Path.GetFileName(movedPath);
            }
        }
        job.OutputDirectory = fullPath;
        if (extension.Length > 0) _destinationFoldersByExtension[extension] = fullPath;
        SaveState();
    }

    public void SetCompletionDialogEnabled(bool enabled)
    {
        ShowCompletionDialog = enabled;
        SaveState();
    }

    public void SetPerformanceSettings(int minimumLevel, int maximumLevel, double speedLimitMBps)
    {
        minimumLevel = Math.Clamp(minimumLevel, 1, MaxSpeedLevel);
        maximumLevel = Math.Clamp(maximumLevel, minimumLevel, MaxSpeedLevel);
        speedLimitMBps = double.IsFinite(speedLimitMBps) ? Math.Clamp(speedLimitMBps, 0, 100) : 0;
        MinimumSpeedLevel = minimumLevel;
        MaximumSpeedLevel = maximumLevel;
        SpeedLimitMBps = speedLimitMBps;
        _rateLimiter.SetLimit(speedLimitMBps <= 0 ? 0 : (long)(speedLimitMBps * 1024 * 1024));
        SaveState();
    }

    public void SetAccelerationSettings(int activeDownloads, int maxRetryAttempts, string? preset, int defaultConnections)
    {
        ActiveDownloadLimit = Math.Clamp(activeDownloads, 1, MaxConcurrentDownloads);
        MaxRetryAttempts = Math.Clamp(maxRetryAttempts, 1, 8);
        AccelerationPreset = preset is "stable" or "balanced" or "turbo" ? preset : "balanced";
        DefaultConnections = defaultConnections <= 0 ? 0 : Math.Clamp(defaultConnections, 1, MaxSpeedLevel);
        _slots.SetLimit(ActiveDownloadLimit);
        SaveState();
    }

    public void SetJobTuning(DownloadJob job, int requestedConnections, double speedLimitMBps, int priority)
    {
        job.RequestedConnections = requestedConnections <= 0 ? 0 : Math.Clamp(requestedConnections, 1, MaxSpeedLevel);
        job.SpeedLimitMBps = double.IsFinite(speedLimitMBps) ? Math.Clamp(speedLimitMBps, 0, 100) : 0;
        job.Priority = Math.Clamp(priority, 0, 9);
        _rateLimiter.SetJobLimit(job.Id, job.SpeedLimitMBps <= 0 ? 0 : (long)(job.SpeedLimitMBps * 1024 * 1024));
        SaveState();
    }

    public void SaveSiteProfile(string host, string headerName, string headerValue)
    {
        if (!TryNormalizeHost(host, out string normalized)) throw new ArgumentException("نشانی میزبان پروفایل معتبر نیست.");
        if (!IsAllowedProfileHeader(headerName, out string name)) throw new ArgumentException("این سرآیند برای پروفایل سایت مجاز نیست.");
        if (string.IsNullOrEmpty(headerValue) || headerValue.Length > 4096 || headerValue.Any(char.IsControl)) throw new ArgumentException("مقدار سرآیند پروفایل معتبر نیست.");
        lock (_profileLock)
        {
            if (!_siteProfiles.TryGetValue(normalized, out var headers))
            {
                if (_siteProfiles.Count >= MaxProfileHosts) throw new InvalidOperationException("تعداد پروفایل میزبان‌ها از حد مجاز بیشتر است.");
                headers = [];
                _siteProfiles[normalized] = headers;
            }
            headers.RemoveAll(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
            if (headers.Count >= MaxProfileHeaders) throw new InvalidOperationException("تعداد سرآیندهای این میزبان از حد مجاز بیشتر است.");
            headers.Add(new SiteHeader { Name = name, Value = headerValue });
        }
        SaveProfiles();
    }

    public void ClearSiteProfile(string host)
    {
        if (!TryNormalizeHost(host, out string normalized)) throw new ArgumentException("نشانی میزبان پروفایل معتبر نیست.");
        lock (_profileLock) _siteProfiles.Remove(normalized);
        SaveProfiles();
    }

    public void SetUserPreferences(bool autoResumeInterrupted, bool calculateSha256, string language, string theme, bool showCompletionDialog = true)
    {
        AutoResumeInterrupted = autoResumeInterrupted;
        CalculateSha256 = calculateSha256;
        ShowCompletionDialog = showCompletionDialog;
        UiLanguage = UiText.Normalize(language);
        UiTheme = theme is "light" or "dark" ? theme : "light";
        SaveState();
    }

    public void RefreshLocalizedJobs()
    {
        foreach (var job in Jobs) job.RefreshLocalizedText();
    }

    public DownloadJob Preview(Uri uri) => new() { Url = uri.AbsoluteUri, FileName = SafeFileName(null, uri) };

    public async Task<DownloadJob> PreviewAsync(Uri uri, CancellationToken token)
    {
        var item = Preview(uri);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Range = new RangeHeaderValue(0, 0);
        using var response = await SendWithRedirectsAsync(request, token);
        EnsureSuccess(response);
        item.FileName = GetResponseFileName(response, uri);
        item.TotalBytes = response.Content.Headers.ContentRange?.Length ?? response.Content.Headers.ContentLength ?? -1;
        item.RangesSupported = response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange is { From: 0, To: 0, Length: not null } && GetStableValidator(response) != null;
        return item;
    }

    public int AddUrls(IEnumerable<string> urls, DateTimeOffset? scheduledAt = null, string? folder = null, bool rememberFolder = true, DateTimeOffset? scheduledUntil = null, string? expectedSha256 = null)
    {
        var validated = new List<Uri>();
        if (expectedSha256 != null && (expectedSha256.Length != 64 || !expectedSha256.All(Uri.IsHexDigit)))
            throw new ArgumentException(UiText.Get("HashFormat"));
        var seen = Jobs.Where(j => j.Status != DownloadStatus.Completed).Select(j => j.Url).ToHashSet(StringComparer.Ordinal);
        foreach (var raw in urls)
        {
            if (raw is null) continue;
            string url = raw.Trim();
            if (url.Length == 0) continue;
            if (!IsSupportedUrl(url)) throw new ArgumentException("فقط نشانی‌های کامل HTTP و HTTPS پشتیبانی می‌شوند: " + url);
            var uri = new Uri(url);
            if (seen.Add(uri.AbsoluteUri)) validated.Add(uri);
        }
        if (Jobs.Count + validated.Count > MaxQueueItems) throw new InvalidOperationException($"صف بیش از {MaxQueueItems} مورد نمی‌تواند داشته باشد.");
        if (scheduledUntil.HasValue && (!scheduledAt.HasValue || scheduledUntil <= scheduledAt)) throw new ArgumentException(UiText.Get("EndEqualsStart"));
        var schedule = scheduledAt?.ToUniversalTime();
        bool startLater = schedule is DateTimeOffset future && future > DateTimeOffset.UtcNow;
        foreach (var uri in validated)
        {
            var job = new DownloadJob
            {
                Url = uri.AbsoluteUri,
                FileName = SafeFileName(null, uri),
                Status = startLater ? DownloadStatus.Scheduled : DownloadStatus.Queued,
                ScheduledAt = startLater ? schedule : null,
                ScheduledUntil = scheduledUntil?.ToUniversalTime(),
                ExpectedSha256 = expectedSha256,
                RequestedConnections = DefaultConnections,
                RememberFolder = rememberFolder,
                OutputDirectory = folder ?? string.Empty
            };
            Jobs.Insert(0, job);
            if (!startLater) Start(job);
        }
        SaveState();
        return validated.Count;
    }

    public static bool TryParseUrlList(string? text, out string[] urls)
    {
        urls = [];
        if (string.IsNullOrWhiteSpace(text) || text.Length > 1_048_576) return false;
        string[] candidates = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (candidates.Length == 0 || candidates.Length > MaxQueueItems || candidates.Any(url => !IsSupportedUrl(url))) return false;
        urls = candidates;
        return true;
    }

    public int ImportUrlList(string? text, DateTimeOffset? scheduledAt = null)
    {
        if (!TryParseUrlList(text, out var urls)) return 0;
        return AddUrls(urls, scheduledAt);
    }

    public void Pause(DownloadJob job)
    {
        if (job.Status is DownloadStatus.Completed or DownloadStatus.Failed or DownloadStatus.Paused) return;
        job.Status = DownloadStatus.Paused;
        job.SpeedBytesPerSecond = 0;
        if (_cancellations.TryGetValue(job.Id, out var cts)) cts.Cancel();
        SaveState();
    }

    public async Task PauseAsync(DownloadJob job)
    {
        Pause(job);
        if (_tasks.TryGetValue(job.Id, out var task))
        {
            try { await task; } catch { }
        }
    }

    public async Task ResumeAsync(DownloadJob job)
    {
        if (job.Status is DownloadStatus.Completed or DownloadStatus.Downloading or DownloadStatus.Queued or DownloadStatus.Scheduled) return;
        if (_tasks.TryGetValue(job.Id, out var previous) && !previous.IsCompleted)
        {
            try { await previous; } catch { }
        }
        if (_isClosing || job.Status == DownloadStatus.Completed) return;
        if (job.ScheduledUntil <= DateTimeOffset.UtcNow) job.ScheduledUntil = null; // Explicit resume after the previous window.
        job.Error = "";
        if (job.ScheduledAt is DateTimeOffset future && future > DateTimeOffset.UtcNow)
            job.Status = DownloadStatus.Scheduled;
        else
        {
            job.ScheduledAt = null;
            job.Status = DownloadStatus.Queued;
            Start(job);
        }
        SaveState();
    }

    public async Task ReplaceLinkAsync(DownloadJob job, string url)
    {
        if (!IsSupportedUrl(url)) throw new ArgumentException(UiText.Get("LinkInstructions"));
        if (job.Status is not (DownloadStatus.Paused or DownloadStatus.Failed)) return;
        var previous = new Uri(job.Url);
        var replacement = new Uri(url);
        bool canCheckVersion = previous.GetLeftPart(UriPartial.Path) == replacement.GetLeftPart(UriPartial.Path)
            && job.ResumeValidatorKind == "etag" && job.ResumeValidator.Length > 0;
        job.Url = replacement.AbsoluteUri;
        if (canCheckVersion) await ResumeAsync(job);
        else await RestartAsync(job);
    }

    public async Task RestartAsync(DownloadJob job)
    {
        if (job.Status is DownloadStatus.Downloading or DownloadStatus.Queued) await PauseAsync(job);
        else if (_tasks.TryGetValue(job.Id, out var running) && !running.IsCompleted)
        {
            Pause(job);
            try { await running; } catch { }
        }
        ResetPartialFiles(job);
        job.DownloadedBytes = 0;
        job.Progress = 0;
        job.ResumeValidator = "";
        job.ResumeValidatorKind = "";
        job.SegmentCount = 0;
        job.CurrentLevel = 0;
        job.EffectiveConnections = 0;
        job.Sha256 = "";
        job.Error = "";
        job.OutputPath = "";
        job.RetryCount = 0;
        job.ServerThrottled = false;
        job.SpeedBytesPerSecond = 0;
        job.AverageSpeedBytesPerSecond = 0;
        job.PeakSpeedBytesPerSecond = 0;
        job.Status = DownloadStatus.Paused;
        await ResumeAsync(job);
    }

    public async Task RemoveAsync(DownloadJob job)
    {
        Pause(job);
        Task? task;
        lock (_taskLock) _tasks.TryGetValue(job.Id, out task);
        if (task is not null) { try { await task; } catch { } }
        Jobs.Remove(job);
        try { var dir = PartDirectory(job); if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        SaveState();
    }

    public async Task StopAllAsync()
    {
        _isClosing = true;
        foreach (var cts in _cancellations.Values.ToArray()) cts.Cancel();
        foreach (var job in Jobs.Where(j => j.Status is DownloadStatus.Downloading or DownloadStatus.Queued))
        {
            job.Status = DownloadStatus.Paused;
            job.SpeedBytesPerSecond = 0;
        }
        SaveState();
        Task[] tasks;
        lock (_taskLock) tasks = _tasks.Values.ToArray();
        try { await Task.WhenAll(tasks); } catch { }
        _http.Dispose();
    }

    private void Start(DownloadJob job)
    {
        if (_isClosing) return;
        if (_tasks.TryGetValue(job.Id, out var existing) && !existing.IsCompleted) return;
        var cts = new CancellationTokenSource();
        if (job.ScheduledUntil is DateTimeOffset deadline)
        {
            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero) { cts.Dispose(); Pause(job); return; }
            if (remaining.TotalMilliseconds <= uint.MaxValue - 1) cts.CancelAfter(remaining);
        }
        _cancellations[job.Id] = cts;
        var task = Task.Run(() => RunJobAsync(job, cts.Token));
        _tasks[job.Id] = task;
    }

    private async Task RunJobAsync(DownloadJob job, CancellationToken token)
    {
        bool acquired = false;
        try
        {
            await _slots.AcquireAsync(job, token);
            acquired = true;
            token.ThrowIfCancellationRequested();
            job.Status = DownloadStatus.Downloading;
            job.Error = "";
            job.SpeedBytesPerSecond = 0;
            _speedSamples[job.Id] = new SpeedSample();
            SaveState();
            await DownloadAsync(job, token); // A published file must retain completed status even at the deadline.
            Remember(job, DateTimeOffset.Now);
            job.Status = DownloadStatus.Completed;
            job.Progress = 100;
            job.SpeedBytesPerSecond = 0;
            SaveState();
            DownloadCompleted?.Invoke(job);
            Message?.Invoke("دانلود کامل شد: " + job.FileName);
        }
        catch (OperationCanceledException)
        {
            if (job.Status != DownloadStatus.Paused) job.Status = DownloadStatus.Paused;
            RefreshPausedProgress(job);
            job.SpeedBytesPerSecond = 0;
            SaveState();
        }
        catch (Exception ex)
        {
            job.Status = DownloadStatus.Failed;
            job.Error = ex is HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Gone or HttpStatusCode.Unauthorized } ? UiText.Get("LinkAccess") + " · " + ShortError(ex.Message) : ShortError(ex.Message);
            job.SpeedBytesPerSecond = 0;
            SaveState();
            Message?.Invoke($"دانلود ناموفق بود: {job.FileName} — {job.Error}");
        }
        finally
        {
            if (acquired) _slots.Release();
            _rateLimiter.SetJobLimit(job.Id, job.SpeedLimitMBps <= 0 ? 0 : (long)(job.SpeedLimitMBps * 1024 * 1024));
            if (_cancellations.TryRemove(job.Id, out var completedCts)) completedCts.Dispose();
            _tasks.TryRemove(job.Id, out _);
            _speedSamples.TryRemove(job.Id, out _);
            _lastProgressDisplay.TryRemove(job.Id, out _);
        }
    }

    private async Task DownloadAsync(DownloadJob job, CancellationToken token)
    {
        var uri = new Uri(job.Url);
        _rateLimiter.SetJobLimit(job.Id, job.SpeedLimitMBps <= 0 ? 0 : (long)(job.SpeedLimitMBps * 1024 * 1024));
        var probeClock = System.Diagnostics.Stopwatch.StartNew();
        using var response = await ProbeAsync(job, uri, token);
        probeClock.Stop();
        job.ProbeLatencyMilliseconds = probeClock.Elapsed.TotalMilliseconds;
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && response.Content.Headers.ContentRange?.Length == 0)
        {
            job.TotalBytes = 0;
            await CompleteEmptyAsync(job, token);
            return;
        }
        EnsureSuccess(response);
        long total = response.Content.Headers.ContentRange?.Length ?? response.Content.Headers.ContentLength ?? -1;
        bool ranges = response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange?.From == 0 && response.Content.Headers.ContentRange?.To == 0;
        if (ranges && response.Content.Headers.ContentRange?.Length is null) ranges = false;
        var validator = GetStableValidator(response);
        long partialBytes = GetPartialBytes(PartDirectory(job), SearchOption.AllDirectories);
        if (partialBytes > 0 && (validator is null || !string.Equals(job.ResumeValidator, validator.Value.Value, StringComparison.Ordinal) || !string.Equals(job.ResumeValidatorKind, validator.Value.Kind, StringComparison.Ordinal) || (job.TotalBytes > 0 && total > 0 && job.TotalBytes != total)))
        {
            ResetPartialFiles(job);
            job.DownloadedBytes = 0;
            job.Progress = 0;
            job.CurrentLevel = 0;
            job.SegmentCount = 0;
        }
        job.ResumeValidator = validator?.Value ?? "";
        job.ResumeValidatorKind = validator?.Kind ?? "";
        job.TotalBytes = total;
        var hintedName = GetResponseFileName(response, uri);
        if (!string.IsNullOrWhiteSpace(hintedName)) job.FileName = hintedName;
        if (job.RememberFolder && !string.IsNullOrWhiteSpace(job.OutputDirectory))
        {
            var extension = NormalizeExtension(Path.GetExtension(job.FileName));
            if (extension.Length > 0) _destinationFoldersByExtension[extension] = job.OutputDirectory;
        }
        response.Dispose();

        if (total == 0) { await CompleteEmptyAsync(job, token); return; }
        int requested = job.RequestedConnections > 0 ? job.RequestedConnections : DefaultConnections;
        bool diskHealthy = DiskHasRoom(GetDestinationFolder(job));
        int planned = AccelerationPolicy.ChooseConnections(total, ranges, validator is not null, requested, MinimumSpeedLevel, MaximumSpeedLevel, AccelerationPreset, diskHealthy);
        planned = AccelerationPolicy.ApplyLatencyCap(planned, AccelerationPreset, job.ProbeLatencyMilliseconds);
        if (job.ServerThrottled && requested == 0) planned = Math.Min(planned, 2);
        job.RangesSupported = ranges && validator is not null;
        job.EffectiveConnections = Math.Max(1, planned);
        if (planned > 1)
            await DownloadInSegmentsAsync(job, uri, total, planned, token);
        else
        {
            job.CurrentLevel = 1;
            job.EffectiveConnections = 1;
            await DownloadSingleAsync(job, uri, total, token);
        }

        token.ThrowIfCancellationRequested();
        await PublishFileAsync(job, token);
    }

    private async Task DownloadInSegmentsAsync(DownloadJob job, Uri uri, long total, int planned, CancellationToken token)
    {
        if (job.SegmentCount == 0)
            job.SegmentCount = Math.Clamp(Math.Max(planned, 2), 2, MaxSpeedLevel);
        int level = Math.Clamp(job.CurrentLevel > 0 ? job.CurrentLevel : Math.Min(planned, job.SegmentCount), 1, Math.Max(1, job.SegmentCount));
        for (; level >= MinimumSpeedLevel; level--)
        {
            token.ThrowIfCancellationRequested();
            job.CurrentLevel = level;
            job.EffectiveConnections = level;
            SaveState();
            try
            {
                await DownloadAtLevelAsync(job, uri, total, level, token);
                return;
            }
            catch (ParallelRangeRejectedException ex) when (level > MinimumSpeedLevel)
            {
                job.DownloadedBytes = GetPartialBytes(LevelDirectory(job, job.SegmentCount), SearchOption.TopDirectoryOnly);
                job.Progress = Math.Min(99.9, total > 0 ? job.DownloadedBytes * 100d / total : 0);
                int rejectedLevel = level;
                int drop = AccelerationPolicy.ShouldReduceParallelism(job.RetryCount, job.ServerThrottled, DiskHasRoom(GetDestinationFolder(job)), job.SpeedBytesPerSecond, job.AverageSpeedBytesPerSecond)
                    ? Math.Max(1, rejectedLevel / 2) : 1;
                job.ConnectionReason = "ServerLimit";
                job.CurrentLevel = Math.Max(MinimumSpeedLevel, rejectedLevel - drop);
                level = job.CurrentLevel + 1;
                Message?.Invoke($"سرور سطح {rejectedLevel} اتصال را نپذیرفت؛ با حفظ بخش‌های سالم، سطح {job.CurrentLevel} امتحان می‌شود. {ShortError(ex.Message)}");
                SaveState();
            }
            catch (ParallelRangeRejectedException) when (level == MinimumSpeedLevel && MinimumSpeedLevel == 1)
            {
                string segmentDirectory = LevelDirectory(job, job.SegmentCount);
                if (!ConsolidateContiguousSegments(job, segmentDirectory, total)) throw;
                job.SegmentCount = 0;
                job.CurrentLevel = 1;
                SaveState();
                await DownloadSingleAsync(job, uri, total, token);
                return;
            }
        }
    }

    private async Task DownloadAtLevelAsync(DownloadJob job, Uri uri, long total, int level, CancellationToken token)
    {
        int count = (int)Math.Min(job.SegmentCount, Math.Ceiling(total / (double)MinSegmentedSize));
        if (count < 2)
        {
            await DownloadSingleAsync(job, uri, total, token);
            return;
        }
        string levelDirectory = LevelDirectory(job, job.SegmentCount);
        Directory.CreateDirectory(levelDirectory);
        MigrateSinglePartialToSegments(job, levelDirectory, total, count);
        long chunk = (total + count - 1) / count;
        int maximum = Math.Min(level, count);
        bool adaptive = job.RequestedConnections == 0 && DefaultConnections == 0;
        int target = adaptive ? Math.Min(maximum, Math.Max(2, MinimumSpeedLevel)) : maximum;
        var active = new List<Task>();
        using var parallelism = new SemaphoreSlim(maximum, maximum);
        using var batch = CancellationTokenSource.CreateLinkedTokenSource(token);
        var sample = System.Diagnostics.Stopwatch.StartNew();
        long lastBytes = job.DownloadedBytes;
        double previousRate = 0;
        bool trial = false;
        int next = 0;
        try
        {
            while (next < count || active.Count > 0)
            {
                while (next < count && active.Count < target)
                {
                    long start = next * chunk;
                    active.Add(DownloadSegmentAsync(job, uri, levelDirectory, next++, start, Math.Min(total - 1, start + chunk - 1), total, parallelism, batch.Token));
                }
                job.EffectiveConnections = active.Count;
                var finished = await Task.WhenAny(active);
                await finished;
                active.Remove(finished);
                if (!adaptive || next == count || sample.ElapsedMilliseconds < 750) continue;
                long bytesNow = job.DownloadedBytes;
                double rate = Math.Max(0, bytesNow - lastBytes) / sample.Elapsed.TotalSeconds;
                if (trial && rate < previousRate * 1.05)
                {
                    target = Math.Max(1, target - 1);
                    job.ConnectionReason = "NoGain";
                    adaptive = false;
                }
                else if (target < maximum && rate > 0 && !job.ServerThrottled)
                {
                    target++;
                    trial = true;
                }
                previousRate = rate;
                lastBytes = bytesNow;
                sample.Restart();
            }
        }
        finally
        {
            batch.Cancel();
            try { await Task.WhenAll(active); } catch { }
        }
        var segmentFiles = Enumerable.Range(0, count).Select(i => Path.Combine(levelDirectory, $"seg-{i:D3}.part")).ToArray();
        long bytes = segmentFiles.Sum(f => File.Exists(f) ? new FileInfo(f).Length : 0);
        if (bytes != total) throw new IOException("اندازه فایل پس از دریافت بخش‌ها با اندازه اعلام‌شده هم‌خوانی ندارد.");
        job.DownloadedBytes = total;
        job.Progress = 100;
    }

    private async Task DownloadSegmentAsync(DownloadJob job, Uri uri, string levelDirectory, int index, long start, long end, long total, SemaphoreSlim parallelism, CancellationToken token)
    {
        Directory.CreateDirectory(levelDirectory);
        string path = Path.Combine(levelDirectory, $"seg-{index:D3}.part");
        long expected = end - start + 1;
        if (File.Exists(path) && new FileInfo(path).Length > expected) File.Delete(path);
        await parallelism.WaitAsync(token);
        try
        {
            for (int attempt = 0; attempt < MaxRetryAttempts; attempt++)
            {
                token.ThrowIfCancellationRequested();
                long existing = File.Exists(path) ? new FileInfo(path).Length : 0;
                if (existing == expected) return;
                long offset = start + existing;
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                    request.Headers.Range = new RangeHeaderValue(offset, end);
                    ApplyIfRange(request, job);
                    using var response = await SendWithRedirectsAsync(request, token);
                    if (response.StatusCode == HttpStatusCode.TooManyRequests)
                    {
                        job.ServerThrottled = true;
                        throw new ParallelRangeRejectedException("سرور تعداد درخواست‌های هم‌زمان را محدود کرد.");
                    }
                    EnsureSuccess(response);
                    EnsureValidatorMatches(response, job);
                    if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != offset || response.Content.Headers.ContentRange?.To is null || response.Content.Headers.ContentRange.To > end || response.Content.Headers.ContentRange.Length != total)
                        throw new ParallelRangeRejectedException("سرور محدودهٔ درخواستی را نپذیرفت.");
                    await using var output = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    await CopyResponseAsync(response, output, job, total, levelDirectory, token);
                }
                catch (ParallelRangeRejectedException) { throw; }
                catch (HttpRequestException ex) when (ex.StatusCode == (HttpStatusCode)429)
                {
                    job.ServerThrottled = true;
                    throw new ParallelRangeRejectedException("سرور تعداد درخواست‌های هم‌زمان را محدود کرد.", ex);
                }
                catch (Exception ex) when (attempt + 1 < MaxRetryAttempts && ShouldRetry(ex))
                {
                    job.RecordRetry();
                    await job.WaitForRetryAsync(AccelerationPolicy.RetryDelay(attempt), token);
                }
            }
            if (!File.Exists(path) || new FileInfo(path).Length != expected) throw new IOException("دریافت یکی از بخش‌های فایل کامل نشد؛ بخش دریافت‌شده برای ادامه حفظ شده است.");
        }
        finally { parallelism.Release(); }
    }

    private async Task DownloadSingleAsync(DownloadJob job, Uri uri, long total, CancellationToken token)
    {
        Directory.CreateDirectory(PartDirectory(job));
        string path = Path.Combine(PartDirectory(job), "single.part");
        job.EffectiveConnections = 1;
        for (int attempt = 0; attempt < MaxRetryAttempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            long existing = File.Exists(path) ? new FileInfo(path).Length : 0;
            if (total >= 0 && existing > total) { File.Delete(path); existing = 0; }
            if (existing > 0 && string.IsNullOrWhiteSpace(job.ResumeValidator))
            {
                File.Delete(path);
                existing = 0;
            }
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                if (existing > 0) request.Headers.Range = new RangeHeaderValue(existing, null);
                if (existing > 0) ApplyIfRange(request, job);
                using var response = await SendWithRedirectsAsync(request, token);
                EnsureSuccess(response);
                EnsureValidatorMatches(response, job);
                long offset;
                if (existing > 0 && response.StatusCode == HttpStatusCode.PartialContent)
                {
                    if (response.Content.Headers.ContentRange?.From != existing) throw new IOException("پاسخ ادامه دانلود از جای درستی شروع نشد.");
                    offset = existing;
                }
                else
                {
                    offset = 0;
                    if (existing > 0) { existing = 0; if (File.Exists(path)) File.Delete(path); }
                    if (response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange?.From != 0)
                        throw new IOException("سرور بایت‌های درخواستی را برنگرداند.");
                }
                await using var output = new FileStream(path, existing > 0 && offset > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await CopyResponseAsync(response, output, job, total, PartDirectory(job), token);
                long actual = new FileInfo(path).Length;
                if (total < 0 || actual == total) return;
                if (actual > total) throw new IOException("حجم دریافت‌شده از اندازه اعلام‌شده بیشتر شد.");
            }
            catch (Exception ex) when (attempt + 1 < MaxRetryAttempts && ShouldRetry(ex))
            {
                job.RecordRetry();
                await job.WaitForRetryAsync(AccelerationPolicy.RetryDelay(attempt), token);
            }
        }
        long final = File.Exists(path) ? new FileInfo(path).Length : 0;
        if (total >= 0 && final != total) throw new IOException("دریافت فایل کامل نشد؛ امکان ادامه را دوباره امتحان کنید.");
    }

    private async Task CopyResponseAsync(HttpResponseMessage response, Stream output, DownloadJob job, long total, string progressDirectory, CancellationToken token)
    {
        await using var input = await response.Content.ReadAsStreamAsync(token);
        var buffer = new byte[128 * 1024];
        var timer = System.Diagnostics.Stopwatch.StartNew();
        using var idleTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        while (true)
        {
            idleTimeout.CancelAfter(ResponseIdleTimeout);
            int read;
            try { read = await input.ReadAsync(buffer, idleTimeout.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException("دریافت داده از سرور بیش از ۴۵ ثانیه متوقف ماند.");
            }
            idleTimeout.CancelAfter(Timeout.InfiniteTimeSpan); // Only network reads count toward the idle timeout.
            if (read == 0) break;
            await _rateLimiter.WaitAsync(job.Id, read, token);
            await output.WriteAsync(buffer.AsMemory(0, read), token);
            if (_speedSamples.TryGetValue(job.Id, out var readSample)) readSample.Record(read);
            if (timer.ElapsedMilliseconds >= 750)
            {
                timer.Restart();
                long now = Environment.TickCount64;
                long last = _lastProgressDisplay.GetOrAdd(job.Id, now - 750);
                if (now - last < 750 || !_lastProgressDisplay.TryUpdate(job.Id, now, last)) continue;

                UpdateProgress(job, total, progressDirectory);
                if (_speedSamples.TryGetValue(job.Id, out var displaySample)) PublishSpeed(job, displaySample);
                SaveProgressIfDue(job.Id);
            }
        }
        await output.FlushAsync(token);
        UpdateProgress(job, total, progressDirectory);
        if (_speedSamples.TryGetValue(job.Id, out var finalSample)) PublishSpeed(job, finalSample);
        SaveProgressIfDue(job.Id);
    }

    private static void PublishSpeed(DownloadJob job, SpeedSample sample)
    {
        job.SpeedBytesPerSecond = sample.CurrentSpeed;
        job.AverageSpeedBytesPerSecond = sample.AverageSpeed;
        job.PeakSpeedBytesPerSecond = Math.Max(job.PeakSpeedBytesPerSecond, sample.PeakSpeed);
    }

    private void UpdateProgress(DownloadJob job, long total, string progressDirectory)
    {
        long bytesNow = GetPartialBytes(progressDirectory, SearchOption.TopDirectoryOnly);
        job.DownloadedBytes = bytesNow;
        job.TotalBytes = total;
        job.Progress = total > 0 ? Math.Min(100, bytesNow * 100d / total) : 0;
    }

    private void SaveProgressIfDue(string jobId)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        long interval = 5L * System.Diagnostics.Stopwatch.Frequency;
        while (true)
        {
            if (_lastProgressPersist.TryGetValue(jobId, out long last))
            {
                if (now - last < interval || !_lastProgressPersist.TryUpdate(jobId, now, last)) return;
            }
            else if (!_lastProgressPersist.TryAdd(jobId, now)) continue;
            break;
        }
        SaveState();
    }

    private void RefreshPausedProgress(DownloadJob job)
    {
        string progressDirectory = job.SegmentCount > 1 ? LevelDirectory(job, job.SegmentCount) : job.CurrentLevel > 1 ? LevelDirectory(job, job.CurrentLevel) : PartDirectory(job);
        long bytes = GetPartialBytes(progressDirectory, SearchOption.TopDirectoryOnly);
        if (bytes == 0) bytes = GetPartialBytes(PartDirectory(job), SearchOption.AllDirectories);
        job.DownloadedBytes = bytes;
        job.Progress = job.TotalBytes > 0 ? Math.Min(100, bytes * 100d / job.TotalBytes) : 0;
    }

    private static long GetPartialBytes(string directory, SearchOption searchOption)
    {
        if (!Directory.Exists(directory)) return 0;
        long sum = 0;
        foreach (var file in Directory.EnumerateFiles(directory, "*.part", searchOption))
        {
            try { sum += new FileInfo(file).Length; } catch (IOException) { }
        }
        return sum;
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 256 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
    }

    private async Task PublishFileAsync(DownloadJob job, CancellationToken token)
    {
        string destinationFolder = GetDestinationFolder(job);
        Directory.CreateDirectory(destinationFolder);
        job.FileName = SafeFileName(job.FileName, new Uri(job.Url));
        string dir = PartDirectory(job);
        string temp = Path.Combine(destinationFolder, $".aria-{job.Id}.tmp");
        if (File.Exists(temp)) File.Delete(temp);
        string destination;
        try
        {
            string levelDirectory = job.SegmentCount > 1 ? LevelDirectory(job, job.SegmentCount) : job.CurrentLevel > 1 ? LevelDirectory(job, job.CurrentLevel) : "";
            var segments = Directory.Exists(levelDirectory)
                ? Directory.GetFiles(levelDirectory, "seg-*.part").OrderBy(path => int.Parse(Regex.Match(Path.GetFileName(path), @"\d+").Value, CultureInfo.InvariantCulture)).ToArray()
                : [];
            if (segments.Length > 0)
            {
                await using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 256 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                foreach (var segment in segments)
                {
                    token.ThrowIfCancellationRequested();
                    await using var input = new FileStream(segment, FileMode.Open, FileAccess.Read, FileShare.Read, 256 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    await input.CopyToAsync(output, token);
                }
                await output.FlushAsync(token);
            }
            else
            {
                string single = Path.Combine(dir, "single.part");
                if (!File.Exists(single)) throw new IOException("فایل موقت دانلود پیدا نشد.");
                File.Copy(single, temp, false);
            }
            token.ThrowIfCancellationRequested();
            if (job.TotalBytes > 0 && new FileInfo(temp).Length != job.TotalBytes) { File.Delete(temp); throw new IOException("اندازه فایل نهایی صحیح نیست."); }
            job.Sha256 = CalculateSha256 || job.ExpectedSha256 != null ? await ComputeSha256Async(temp, token) : "";
            if (job.ExpectedSha256 != null && !string.Equals(job.ExpectedSha256, job.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(temp);
                throw new InvalidDataException(UiText.Get("HashMismatch"));
            }
            token.ThrowIfCancellationRequested();
            destination = MoveToUniquePath(temp, destinationFolder, job.FileName);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        MarkInternetZone(destination);
        job.FileName = Path.GetFileName(destination);
        job.OutputPath = destination;
        try { Directory.Delete(dir, true); } catch { }
        _speedSamples.TryRemove(job.Id, out _);
            _lastProgressDisplay.TryRemove(job.Id, out _);
    }

    private async Task CompleteEmptyAsync(DownloadJob job, CancellationToken token)
    {
        Directory.CreateDirectory(PartDirectory(job));
        string empty = Path.Combine(PartDirectory(job), "single.part");
        await File.WriteAllBytesAsync(empty, [], token);
        job.TotalBytes = 0;
        await PublishFileAsync(job, token);
    }

    private async Task<HttpResponseMessage> SendWithRedirectsAsync(HttpRequestMessage original, CancellationToken token)
    {
        Uri current = original.RequestUri ?? throw new InvalidOperationException("نشانی دانلود نامعتبر است.");
        for (int redirect = 0; redirect <= 5; redirect++)
        {
            if (current.Scheme is not ("http" or "https") || string.IsNullOrEmpty(current.Host) || !string.IsNullOrEmpty(current.UserInfo) || current.AbsoluteUri.Length > 8192)
                throw new InvalidOperationException("تغییر مسیر به نشانی ناامن یا نامعتبر رد شد.");
            if (original.RequestUri?.Scheme == "https" && current.Scheme != "https") throw new InvalidOperationException("تغییر مسیر امن HTTPS به HTTP رد شد.");
            using var request = new HttpRequestMessage(HttpMethod.Get, current) { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
            if (original.Headers.Range is not null) request.Headers.Range = original.Headers.Range;
            if (original.Headers.IfRange is not null) request.Headers.IfRange = original.Headers.IfRange;
            request.Headers.UserAgent.ParseAdd("RDM/1.5 (Ryuu Download Manager)");
            ApplySiteHeaders(request, current);
            using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            headerTimeout.CancelAfter(RequestHeaderTimeout);
            HttpResponseMessage response;
            try { response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerTimeout.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException("سرور در مهلت ۶۰ ثانیه‌ای پاسخی نداد.");
            }
            if (!IsRedirect(response.StatusCode)) return response;
            var location = response.Headers.Location;
            response.Dispose();
            if (location is null) throw new HttpRequestException("نشانی تغییر مسیر در پاسخ وجود ندارد.");
            current = location.IsAbsoluteUri ? location : new Uri(current, location);
        }
        throw new HttpRequestException("تعداد تغییر مسیرها از حد مجاز بیشتر شد.");
    }

    private async Task<HttpResponseMessage> ProbeAsync(DownloadJob job, Uri uri, CancellationToken token)
    {
        for (int attempt = 0; attempt < MaxRetryAttempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Range = new RangeHeaderValue(0, 0);
                var response = await SendWithRedirectsAsync(request, token);
                if (response.StatusCode == HttpStatusCode.TooManyRequests) job.ServerThrottled = true;
                if (IsTransient(response.StatusCode) && attempt + 1 < MaxRetryAttempts)
                {
                    var retryAfter = response.Headers.RetryAfter;
                    var delay = retryAfter?.Delta ?? (retryAfter?.Date - DateTimeOffset.UtcNow) ?? AccelerationPolicy.RetryDelay(attempt);
                    response.Dispose();
                    job.RecordRetry();
                    await job.WaitForRetryAsync(TimeSpan.FromSeconds(Math.Clamp(delay.TotalSeconds, 0.1, 120)), token);
                    continue;
                }
                return response;
            }
            catch (Exception ex) when (attempt + 1 < MaxRetryAttempts && ShouldRetry(ex))
            {
                job.RecordRetry();
                await job.WaitForRetryAsync(AccelerationPolicy.RetryDelay(attempt), token);
            }
        }
        throw new HttpRequestException("ارتباط اولیه با سرور برقرار نشد.");
    }

    private static bool IsTransient(HttpStatusCode status) => status == HttpStatusCode.RequestTimeout || status == (HttpStatusCode)429 || (int)status >= 500;

    private static bool ShouldRetry(Exception exception)
    {
        if (exception is OperationCanceledException) return false;
        if (exception is HttpRequestException { StatusCode: { } status }) return IsTransient(status);
        return exception is HttpRequestException or IOException or TimeoutException;
    }

    private static bool IsPermanentHttpFailure(Exception exception) =>
        exception is HttpRequestException { StatusCode: { } status } && !IsTransient(status);

    private static bool IsRedirect(HttpStatusCode code) => code is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)response.StatusCode} ({response.ReasonPhrase})", null, response.StatusCode);
    }

    private static (string Kind, string Value)? GetStableValidator(HttpResponseMessage response)
    {
        var etag = response.Headers.ETag;
        if (etag is not null && !etag.IsWeak) return ("etag", etag.ToString());
        var lastModified = response.Content.Headers.LastModified;
        return lastModified is null ? null : ("last-modified", lastModified.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
    }

    private static void ApplyIfRange(HttpRequestMessage request, DownloadJob job)
    {
        if (job.ResumeValidatorKind == "etag" && EntityTagHeaderValue.TryParse(job.ResumeValidator, out var etag) && !etag.IsWeak)
            request.Headers.IfRange = new RangeConditionHeaderValue(etag);
        else if (job.ResumeValidatorKind == "last-modified" && DateTimeOffset.TryParse(job.ResumeValidator, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var modified))
            request.Headers.IfRange = new RangeConditionHeaderValue(modified);
    }

    private static void EnsureValidatorMatches(HttpResponseMessage response, DownloadJob job)
    {
        if (string.IsNullOrWhiteSpace(job.ResumeValidator)) return;
        string? actual = job.ResumeValidatorKind switch
        {
            "etag" => response.Headers.ETag?.ToString(),
            "last-modified" => response.Content.Headers.LastModified?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            _ => null
        };
        if (!string.Equals(job.ResumeValidator, actual, StringComparison.Ordinal))
            throw new IOException("محتوای فایل در سرور هنگام دانلود تغییر کرده است؛ بخش‌ها با هم ترکیب نمی‌شوند.");
    }

    private string PartDirectory(DownloadJob job)
    {
        if (!Guid.TryParseExact(job.Id, "N", out _)) throw new InvalidOperationException("شناسه دانلود معتبر نیست.");
        return Path.Combine(_partsDirectory, job.Id);
    }

    private string LevelDirectory(DownloadJob job, int level) => Path.Combine(PartDirectory(job), $"level-{level}");

    private void ResetPartialFiles(DownloadJob job)
    {
        var directory = PartDirectory(job);
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }

    private void MigrateSinglePartialToSegments(DownloadJob job, string segmentDirectory, long total, int count)
    {
        string singlePath = Path.Combine(PartDirectory(job), "single.part");
        if (!File.Exists(singlePath) || count < 2) return;
        long singleLength = new FileInfo(singlePath).Length;
        if (singleLength == 0) { File.Delete(singlePath); return; }
        long chunk = (total + count - 1) / count;
        using var input = new FileStream(singlePath, FileMode.Open, FileAccess.Read, FileShare.Read, 256 * 1024, FileOptions.SequentialScan);
        var buffer = new byte[256 * 1024];
        long remaining = Math.Min(singleLength, total);
        for (int index = 0; index < count && remaining > 0; index++)
        {
            long expected = Math.Min(chunk, total - index * chunk);
            long toWrite = Math.Min(remaining, expected);
            string target = Path.Combine(segmentDirectory, $"seg-{index:D3}.part");
            using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.Read, 256 * 1024, FileOptions.SequentialScan);
            while (toWrite > 0)
            {
                int read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, toWrite));
                if (read == 0) break;
                output.Write(buffer, 0, read);
                toWrite -= read;
                remaining -= read;
            }
        }
        File.Delete(singlePath);
    }

    private bool ConsolidateContiguousSegments(DownloadJob job, string segmentDirectory, long total)
    {
        if (!Directory.Exists(segmentDirectory)) return false;
        int count = (int)Math.Min(job.SegmentCount, Math.Ceiling(total / (double)MinSegmentedSize));
        long chunk = (total + count - 1) / count;
        long prefix = 0;
        var segments = new List<string>();
        for (int i = 0; i < count; i++)
        {
            string path = Path.Combine(segmentDirectory, $"seg-{i:D3}.part");
            long expected = Math.Min(chunk, total - (long)i * chunk);
            if (!File.Exists(path)) break;
            long length = new FileInfo(path).Length;
            if (length > expected) return false;
            if (length == 0) break;
            segments.Add(path);
            prefix += length;
            if (length < expected) break;
        }
        if (segments.Count == 0) return false;
        string single = Path.Combine(PartDirectory(job), "single.part");
        string temp = single + ".repack";
        try
        {
            if (File.Exists(temp)) File.Delete(temp);
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 256 * 1024, FileOptions.SequentialScan))
            {
                foreach (string path in segments)
                {
                    using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 256 * 1024, FileOptions.SequentialScan);
                    input.CopyTo(output);
                }
                output.Flush(true);
            }
            if (File.Exists(single)) File.Delete(single);
            File.Move(temp, single);
            Directory.Delete(segmentDirectory, true);
            job.DownloadedBytes = prefix;
            job.Progress = total > 0 ? Math.Min(99.9, prefix * 100d / total) : 0;
            return true;
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }
    }

    private static string NormalizeExtension(string? extension)
    {
        string value = (extension ?? "").Trim().TrimStart('.').ToLowerInvariant();
        return value.Length is > 0 and <= 12 && value.All(c => char.IsAsciiLetterOrDigit(c)) ? value : "";
    }

    private static void MarkInternetZone(string filePath)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { File.WriteAllText(filePath + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n", Encoding.ASCII); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
    }

    private static bool IsSupportedUrl(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 8192 && Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && !string.IsNullOrWhiteSpace(uri.Host) && string.IsNullOrEmpty(uri.UserInfo);

    private static string GetResponseFileName(HttpResponseMessage response, Uri uri)
    {
        var disposition = response.Content.Headers.ContentDisposition;
        string? candidate = disposition?.FileNameStar ?? disposition?.FileName;
        return SafeFileName(candidate, uri);
    }

    private static string SafeFileName(string? candidate, Uri uri)
    {
        string name = candidate?.Trim().Trim('"') ?? "";
        if (name.Length == 0)
        {
            try { name = Uri.UnescapeDataString(uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? ""); } catch { }
        }
        name = Path.GetFileName(name.Replace('\\', '/'));
        var invalid = Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*".ToCharArray()).ToHashSet();
        name = new string(name.Where(c => !char.IsControl(c) && !invalid.Contains(c)).ToArray()).Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..") name = "download.bin";
        if (name.Length > 180) name = name[..160] + Path.GetExtension(name);
        var stem = Path.GetFileNameWithoutExtension(name).TrimEnd('.');
        if (Regex.IsMatch(stem, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", RegexOptions.IgnoreCase)) name = "_" + name;
        return name;
    }

    private static string MoveToUniquePath(string temporaryFile, string directory, string name)
    {
        string stem = Path.GetFileNameWithoutExtension(name);
        string ext = Path.GetExtension(name);
        for (int i = 0; i < 100_000; i++)
        {
            string candidate = Path.Combine(directory, i == 0 ? name : $"{stem} ({i}){ext}");
            try
            {
                File.Move(temporaryFile, candidate, false);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate)) { }
        }
        throw new IOException("نام یکتایی برای فایل پیدا نشد.");
    }

    private static string ShortError(string message) => message.Length <= 180 ? message : message[..177] + "…";

    private void SaveState()
    {
        if (_stateLoadFailed) return;
        void Persist()
        {
            try
            {
                lock (_stateLock)
                {
                    Directory.CreateDirectory(_stateDirectory);
                    var data = new QueueState
                    {
                        DestinationFolder = DestinationFolder,
                        DestinationFoldersByExtension = new Dictionary<string, string>(_destinationFoldersByExtension, StringComparer.OrdinalIgnoreCase),
                        History = GetHistory(),
                        Jobs = Jobs.Take(MaxQueueItems).ToList(),
                        MinimumSpeedLevel = MinimumSpeedLevel,
                        MaximumSpeedLevel = MaximumSpeedLevel,
                        ActiveDownloadLimit = ActiveDownloadLimit,
                        MaxRetryAttempts = MaxRetryAttempts,
                        DefaultConnections = DefaultConnections,
                        AccelerationPreset = AccelerationPreset,
                        SpeedLimitMBps = SpeedLimitMBps,
                        AutoResumeInterrupted = AutoResumeInterrupted,
                        CalculateSha256 = CalculateSha256,
                        ShowCompletionDialog = ShowCompletionDialog,
                        UiLanguage = UiLanguage,
                        UiTheme = UiTheme
                    };
                    string temp = _stateFile + ".tmp";
                    byte[] json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data, _jsonOptions));
                    byte[] protectedBytes = ProtectState(json, QueueEncryptionEntropy);
                    byte[] fileBytes = new byte[QueueFileMagic.Length + protectedBytes.Length];
                    QueueFileMagic.CopyTo(fileBytes, 0);
                    protectedBytes.CopyTo(fileBytes, QueueFileMagic.Length);
                    File.WriteAllBytes(temp, fileBytes);
                    File.Move(temp, _stateFile, true);
                    StateSaveWarning = null;
                }
            }
            catch (Exception ex)
            {
                StateSaveWarning = "ذخیره صف انجام نشد: " + ex.Message;
                Message?.Invoke(StateSaveWarning);
            }
        }
#if RDM_DESKTOP
        var dispatcher = Dispatcher.UIThread;
#else
        var dispatcher = Application.Current?.Dispatcher;
#endif
        if (dispatcher is null || dispatcher.CheckAccess()) Persist();
        else dispatcher.Invoke(Persist);
    }

    private byte[] ProtectState(byte[] data, byte[] purpose)
    {
#if RDM_DESKTOP
        return DesktopSecrets.Protect(_stateDirectory, data, purpose);
#else
        return ProtectedData.Protect(data, purpose, DataProtectionScope.LocalMachine);
#endif
    }

    private byte[] UnprotectState(byte[] data, byte[] purpose)
    {
#if RDM_DESKTOP
        return DesktopSecrets.Unprotect(_stateDirectory, data, purpose);
#else
        return ProtectedData.Unprotect(data, purpose, DataProtectionScope.LocalMachine);
#endif
    }

    private bool DiskHasRoom(string folder)
    {
        try
        {
            string root = Path.GetPathRoot(Path.GetFullPath(folder)) ?? folder;
            var drive = new DriveInfo(root);
            return drive.IsReady && drive.AvailableFreeSpace > 128L * 1024 * 1024;
        }
        catch { return true; }
    }

    private static bool TryNormalizeHost(string host, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(host) || host.Length > 253 || host.Contains('/') || host.Contains('@')) return false;
        if (Uri.TryCreate("https://" + host.Trim().TrimEnd('.'), UriKind.Absolute, out var uri) && uri.HostNameType != UriHostNameType.Unknown)
        { normalized = uri.IdnHost.ToLowerInvariant(); return true; }
        return false;
    }

    private static bool IsAllowedProfileHeader(string header, out string normalized)
    {
        normalized = header.Trim();
        if (normalized.Length is 0 or > 64 || BlockedProfileHeaders.Contains(normalized)) return false;
        return normalized.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
    }

    private void ApplySiteHeaders(HttpRequestMessage request, Uri uri)
    {
        lock (_profileLock)
        {
            if (!_siteProfiles.TryGetValue(uri.IdnHost, out var headers)) return;
            foreach (var header in headers)
                if (IsAllowedProfileHeader(header.Name, out var name))
                    request.Headers.TryAddWithoutValidation(name, header.Value);
        }
    }

    private void LoadProfiles()
    {
        try
        {
            if (!File.Exists(_profileFile) || new FileInfo(_profileFile).Length > 256 * 1024) return;
            var encrypted = File.ReadAllBytes(_profileFile);
            var json = UnprotectState(encrypted, ProfileEncryptionEntropy);
            var saved = JsonSerializer.Deserialize<Dictionary<string, List<SiteHeader>>>(json) ?? [];
            lock (_profileLock)
                foreach (var (host, headers) in saved.Take(MaxProfileHosts))
                    if (TryNormalizeHost(host, out var normalized))
                        _siteProfiles[normalized] = headers.Where(h => IsAllowedProfileHeader(h.Name, out _) && h.Value.Length <= 4096 && !h.Value.Any(char.IsControl)).Take(MaxProfileHeaders).ToList();
        }
        catch { /* Invalid or undecryptable profile files are left untouched. */ }
    }

    private void SaveProfiles()
    {
        try
        {
            byte[] json;
            lock (_profileLock) json = JsonSerializer.SerializeToUtf8Bytes(_siteProfiles, _jsonOptions);
            var encrypted = ProtectState(json, ProfileEncryptionEntropy);
            Directory.CreateDirectory(_stateDirectory);
            string temp = _profileFile + ".tmp";
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, _profileFile, true);
        }
        catch (Exception ex) { Message?.Invoke("ذخیره پروفایل سایت انجام نشد: " + ex.Message); }
    }

    private sealed class QueueState
    {
        public string DestinationFolder { get; set; } = "";
        public Dictionary<string, string> DestinationFoldersByExtension { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public HistoryEntry[]? History { get; set; }
        public List<DownloadJob>? Jobs { get; set; }
        public int MinimumSpeedLevel { get; set; } = 1;
        public int MaximumSpeedLevel { get; set; } = 8;
        public int ActiveDownloadLimit { get; set; } = MaxConcurrentDownloads;
        public int MaxRetryAttempts { get; set; } = DefaultRetryAttempts;
        public int DefaultConnections { get; set; }
        public string AccelerationPreset { get; set; } = "balanced";
        public double SpeedLimitMBps { get; set; }
        public bool AutoResumeInterrupted { get; set; } = true;
        public bool CalculateSha256 { get; set; } = true;
        public bool ShowCompletionDialog { get; set; } = true;
        public string UiLanguage { get; set; } = "fa";
        public string UiTheme { get; set; } = "light";
    }

    private sealed class ParallelRangeRejectedException : IOException
    {
        public ParallelRangeRejectedException(string message, Exception? inner = null) : base(message, inner) { }
    }

    private sealed class SpeedSample
    {
        private readonly object _sync = new();
        private long _totalBytes;
        private long _lastBytes;
        private long _originTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        private long _lastTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        private double _lastSpeed;
        private double _peakSpeed;
        private bool _initialized;

        public double CurrentSpeed { get { lock (_sync) return _lastSpeed; } }
        public double PeakSpeed { get { lock (_sync) return _peakSpeed; } }
        public double AverageSpeed
        {
            get
            {
                lock (_sync)
                {
                    double seconds = (System.Diagnostics.Stopwatch.GetTimestamp() - _originTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency;
                    return seconds < 0.05 || _totalBytes <= 0 ? _lastSpeed : _totalBytes / seconds;
                }
            }
        }

        public double Record(long byteCount)
        {
            lock (_sync)
            {
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (byteCount <= 0) return _lastSpeed;
                _totalBytes += byteCount;
                if (!_initialized)
                {
                    _initialized = true;
                    _originTimestamp = now;
                    _lastBytes = _totalBytes;
                    _lastTimestamp = now;
                    _lastSpeed = 0;
                    return 0;
                }
                double seconds = (now - _lastTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency;
                if (seconds >= 0.25)
                {
                    _lastSpeed = (_totalBytes - _lastBytes) / seconds;
                    if (_lastSpeed > _peakSpeed) _peakSpeed = _lastSpeed;
                    _lastBytes = _totalBytes;
                    _lastTimestamp = now;
                }
                return _lastSpeed;
            }
        }
    }
}

internal sealed class DownloadRateLimiter
{
    private readonly object _sync = new();
    private long _bytesPerSecond;
    private long _nextAvailableTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
    private readonly Dictionary<string, (long Limit, long Next)> _jobLimits = new(StringComparer.Ordinal);

    public void SetLimit(long bytesPerSecond)
    {
        lock (_sync)
        {
            _bytesPerSecond = Math.Max(0, bytesPerSecond);
            _nextAvailableTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        }
    }

    public void SetJobLimit(string id, long bytesPerSecond)
    {
        lock (_sync)
        {
            if (bytesPerSecond <= 0) _jobLimits.Remove(id);
            else _jobLimits[id] = (bytesPerSecond, System.Diagnostics.Stopwatch.GetTimestamp());
        }
    }

    public async Task WaitAsync(string id, int byteCount, CancellationToken token)
    {
        if (byteCount <= 0) return;
        double delaySeconds;
        lock (_sync)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            long next = now;
            if (_bytesPerSecond > 0)
            {
                long start = Math.Max(now, _nextAvailableTimestamp);
                _nextAvailableTimestamp = start + (long)Math.Ceiling(byteCount / (double)_bytesPerSecond * System.Diagnostics.Stopwatch.Frequency);
                next = Math.Max(next, _nextAvailableTimestamp);
            }
            if (_jobLimits.TryGetValue(id, out var job) && job.Limit > 0)
            {
                long start = Math.Max(now, job.Next);
                long jobNext = start + (long)Math.Ceiling(byteCount / (double)job.Limit * System.Diagnostics.Stopwatch.Frequency);
                _jobLimits[id] = (job.Limit, jobNext);
                next = Math.Max(next, jobNext);
            }
            delaySeconds = (double)(next - now) / System.Diagnostics.Stopwatch.Frequency;
        }
        if (delaySeconds > 0) await Task.Delay(TimeSpan.FromSeconds(delaySeconds), token);
    }

    public async Task WaitAsync(int byteCount, CancellationToken token)
    {
        if (byteCount <= 0) return;
        double delaySeconds;
        lock (_sync)
        {
            if (_bytesPerSecond <= 0) return;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            long start = Math.Max(now, _nextAvailableTimestamp);
            double duration = byteCount / (double)_bytesPerSecond;
            long durationTicks = (long)Math.Ceiling(duration * System.Diagnostics.Stopwatch.Frequency);
            _nextAvailableTimestamp = start + durationTicks;
            delaySeconds = (double)(_nextAvailableTimestamp - now) / System.Diagnostics.Stopwatch.Frequency;
        }
        if (delaySeconds > 0) await Task.Delay(TimeSpan.FromSeconds(delaySeconds), token);
    }
}
