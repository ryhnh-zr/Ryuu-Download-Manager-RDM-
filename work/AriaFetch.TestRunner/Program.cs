using AriaFetch;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

internal static class Program
{
    private const string BaseUrl = "http://127.0.0.1:8765";
    private static readonly List<string> Results = [];

    [STAThread]
    private static async Task<int> Main(string[] args)
    {
        var root = args.Length == 0 ? Path.Combine(Environment.CurrentDirectory, "test-run") : Path.GetFullPath(args[0]);
        var state = Path.Combine(root, "state");
        var output = Path.Combine(root, "downloads");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(output);
        Environment.SetEnvironmentVariable("ARIAFETCH_DATA_DIR", state);
        Environment.SetEnvironmentVariable("ARIAFETCH_DOWNLOAD_DIR", output);

        try
        {
            await TestCoreScenarios(output);
            await TestPauseResume(output);
            await TestInterruptedSegmentsResume(output);
            await TestVersionChange(output);
            await TestSpeedControl(output);
            await TestParallelSpeed(output);
            await TestScheduledDownload(output);

            await TestFiveSlotQueue(output);
            await TestStartPauseAll(output);
            await TestPerExtensionDestinations(output);
            TestCompletionDialogPreference();
            TestPersistence(state);
            await TestStateSanitization(output, state);
            await TestCorruptQueuePreservation(state);
            Environment.SetEnvironmentVariable("ARIAFETCH_DATA_DIR", Path.Combine(root, "schedule-hash-state"));
            await TestScheduleLimitAndHash();
            Console.WriteLine("PASS: " + Results.Count + " checks");
            foreach (var result in Results) Console.WriteLine("  PASS  " + result);
            Console.WriteLine("TEST_ROOT=" + root);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL: " + ex);
            foreach (var result in Results) Console.WriteLine("  PASS  " + result);
            Console.Error.WriteLine("TEST_ROOT=" + root);
            return 1;
        }
    }

    private static async Task TestCoreScenarios(string output)
    {
        var manager = new DownloadManager();
        bool rejectedUnsupportedProtocol = false;
        try { manager.AddUrls([$"{BaseUrl}/single?size=10", "ftp://example.test/file.zip"]); }
        catch (ArgumentException) { rejectedUnsupportedProtocol = true; }
        Assert(rejectedUnsupportedProtocol && manager.Jobs.Count == 0, "invalid batch is rejected without partially adding jobs");
        bool rejectedUrlCredentials = false;
        try { manager.AddUrls(["http://user:secret@example.test/file.zip"]); }
        catch (ArgumentException) { rejectedUrlCredentials = true; }
        Assert(rejectedUrlCredentials && manager.Jobs.Count == 0, "embedded URL credentials are rejected");
        string unique = $"{BaseUrl}/range?name=preview.dat&size=2048";
        var destination = Path.Combine(output, "preview");
        var later = DateTimeOffset.UtcNow.AddHours(1);
        Assert(manager.AddUrls([unique, unique], later, destination) == 1 && manager.AddUrls([unique], later) == 0, "queued and in-batch duplicates are skipped");
        var previewJob = manager.Jobs.Single();
        Assert(manager.GetDestinationFolder(previewJob) == destination, "explicit destination is assigned before start");
        var metadata = await manager.PreviewAsync(new Uri(unique), default);
        Assert(metadata.FileName == "preview.dat" && metadata.TotalBytes == 2048 && metadata.RangesSupported, "metadata preview reports server filename, length and validated range support");
        var waiting = previewJob.WaitForRetryAsync(TimeSpan.FromMinutes(1), default);
        Assert(previewJob.IsRetrying, "backoff is visible on the job");
        previewJob.RetryNow();
        await waiting.WaitAsync(TimeSpan.FromSeconds(2));
        Assert(!previewJob.IsRetrying, "manual retry immediately releases backoff");
        await manager.RemoveAsync(previewJob);
        string once = $"{BaseUrl}/range?name=one.only150&size=2048";
        manager.AddUrls([once], null, destination, rememberFolder: false);
        var onceJob = manager.Jobs[0];
        await WaitFor([onceJob], TimeSpan.FromSeconds(10));
        Assert(onceJob.Status == DownloadStatus.Completed && manager.GetHistory().Any(x => x.Url == once), "encrypted history retains the source URL for downloading again");
        Assert(manager.GetDestinationFolder(manager.Preview(new Uri($"{BaseUrl}/next.only150"))) != destination, "one-time folder choice does not change the default for its extension");
        await manager.RemoveAsync(onceJob);

        var jobs = manager.AddUrls([
            $"{BaseUrl}/range?name=segmented.bin&size=8388608",
            $"{BaseUrl}/single?name=single.txt&size=380123",
            $"{BaseUrl}/redirect",
            $"{BaseUrl}/redirect-userinfo",
            $"{BaseUrl}/unsafe?size=4096",
            $"{BaseUrl}/empty",
            $"{BaseUrl}/nosize?name=unknown.bin&size=523777",
            $"{BaseUrl}/flaky?name=retry.bin&size=262144",
            $"{BaseUrl}/notfound"
        ]);
        Assert(jobs == 9, "batch URLs enter the queue");
        var segmented = Find(manager, "/range");
        var single = Find(manager, "/single");
        var redirect = Find(manager, "/redirect");
        var redirectUserInfo = Find(manager, "/redirect-userinfo");
        var unsafeName = Find(manager, "/unsafe");
        var empty = Find(manager, "/empty");
        var unknown = Find(manager, "/nosize");
        var retry = Find(manager, "/flaky");
        var notFound = Find(manager, "/notfound");
        await WaitFor([segmented, single, redirect, redirectUserInfo, unsafeName, empty, unknown, retry, notFound], TimeSpan.FromSeconds(60));
        Assert(segmented.Status == DownloadStatus.Completed, "HTTP range download completes");
        Assert(new FileInfo(segmented.OutputPath).Length == 8388608, "segmented file has expected length");
        Assert(Hash(segmented.OutputPath) == ExpectedHash(8388608), "segmented file bytes match expected content");
        Assert(File.Exists(segmented.OutputPath + ":Zone.Identifier"), "downloaded file keeps the Windows Internet security zone mark");
        Assert(single.Status == DownloadStatus.Completed && new FileInfo(single.OutputPath).Length == 380123, "non-range server falls back to a single stream");
        Assert(redirect.Status == DownloadStatus.Completed && Path.GetFileName(redirect.OutputPath) == "redirect.bin", "relative HTTP redirect is followed safely");
        Assert(redirectUserInfo.Status == DownloadStatus.Failed, "redirects containing credentials are rejected");
        Assert(unsafeName.Status == DownloadStatus.Completed && Path.GetFileName(unsafeName.OutputPath) == "escape.exe", "server path traversal in filename is removed");
        Assert(empty.Status == DownloadStatus.Completed && new FileInfo(empty.OutputPath).Length == 0, "empty file is finalized correctly");
        Assert(unknown.Status == DownloadStatus.Completed && new FileInfo(unknown.OutputPath).Length == 523777, "unknown content length is downloaded correctly");
        Assert(retry.Status == DownloadStatus.Completed, "temporary 503 responses retry successfully");
        Assert(notFound.Status == DownloadStatus.Failed && !File.Exists(Path.Combine(output, notFound.FileName)), "404 is reported without publishing a partial file");
        Assert(Directory.GetFiles(output, ".aria-*.tmp").Length == 0, "no assembly temp files remain after successful downloads");
        long originalLength = new FileInfo(single.OutputPath).Length;
        manager.AddUrls([$"{BaseUrl}/single?name=single.txt&size=2048"]);
        var duplicate = manager.Jobs.First(j => j.Url.Contains("size=2048", StringComparison.Ordinal));
        await WaitFor([duplicate], TimeSpan.FromSeconds(10));
        Assert(duplicate.Status == DownloadStatus.Completed && Path.GetFileName(duplicate.OutputPath) == "single (1).txt" && new FileInfo(single.OutputPath).Length == originalLength, "existing files are preserved and the new file gets a unique name");
    }

    private static async Task TestPauseResume(string output)
    {
        var manager = new DownloadManager();
        manager.AddUrls([$"{BaseUrl}/slow?name=resume.bin&size=16777216"]);
        var job = manager.Jobs[0];
        await Task.Delay(300);
        await manager.PauseAsync(job);
        await WaitForStatus(job, DownloadStatus.Paused, TimeSpan.FromSeconds(6));
        var partials = Directory.Exists(Path.Combine(Environment.GetEnvironmentVariable("ARIAFETCH_DATA_DIR")!, "parts", job.Id))
            ? Directory.GetFiles(Path.Combine(Environment.GetEnvironmentVariable("ARIAFETCH_DATA_DIR")!, "parts", job.Id), "*.part", SearchOption.AllDirectories).Sum(p => new FileInfo(p).Length)
            : 0;
        Assert(job.Status == DownloadStatus.Paused && partials > 0 && partials < 16777216 && job.DownloadedBytes > 0, "pause preserves and displays incomplete bytes");
        await manager.ResumeAsync(job);
        await WaitForStatus(job, DownloadStatus.Completed, TimeSpan.FromSeconds(40));
        Assert(new FileInfo(job.OutputPath).Length == 16777216 && Hash(job.OutputPath) == ExpectedHash(16777216), "resume continues saved ranges without corrupting bytes");
    }

    private static async Task TestInterruptedSegmentsResume(string output)
    {
        var manager = new DownloadManager();
        manager.SetPerformanceSettings(1, 8, 0);
        manager.AddUrls([$"{BaseUrl}/interrupt?name=interrupted.bin&size=16777216&segments=8"]);
        var job = manager.Jobs.Single(j => j.Url.Contains("/interrupt", StringComparison.Ordinal));
        await WaitForStatus(job, DownloadStatus.Failed, TimeSpan.FromSeconds(25));
        string parts = Path.Combine(Environment.GetEnvironmentVariable("ARIAFETCH_DATA_DIR")!, "parts", job.Id);
        long savedBytes = Directory.Exists(parts) ? Directory.GetFiles(parts, "*.part", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0;
        Assert(savedBytes > 0 && savedBytes < job.TotalBytes && job.SegmentCount == 8, "repeated socket drops leave resumable segment data and its original split plan intact");
        using var http = new HttpClient();
        await http.GetAsync(BaseUrl + "/interrupt-toggle");
        await manager.ResumeAsync(job);
        await WaitFor([job], TimeSpan.FromSeconds(45));
        Assert(job.Status == DownloadStatus.Completed && new FileInfo(job.OutputPath).Length == 16777216 && Hash(job.OutputPath) == ExpectedHash(16777216), "retry after transient network recovery resumes saved ranges without restarting or corrupting the file");
    }

    private static async Task TestFiveSlotQueue(string output)
    {
        var manager = new DownloadManager();
        var urls = Enumerable.Range(1, 6).Select(i => $"{BaseUrl}/slow?name=slot-{i}.bin&slot=slot{i}&size=33554432").ToArray();
        manager.AddUrls(urls);
        var slotJobs = manager.Jobs.Where(j => j.Url.Contains("slot=", StringComparison.Ordinal)).ToArray();
        await Task.Delay(750);
        int active = manager.Jobs.Count(j => j.Status == DownloadStatus.Downloading);
        int queued = manager.Jobs.Count(j => j.Status == DownloadStatus.Queued);
        Assert(active == DownloadManager.MaxConcurrentDownloads && queued == 1, "exactly five download jobs run while the sixth waits");
        await WaitFor(slotJobs, TimeSpan.FromSeconds(60));
        Assert(slotJobs.All(j => j.Status == DownloadStatus.Completed), "all queued jobs finish");
        using var http = new HttpClient();
        var metrics = await http.GetFromJsonAsync<Metrics>(BaseUrl + "/metrics");
        Assert(metrics is not null && metrics.PeakJobs == 5, "server observed no more than five simultaneous jobs");
        Assert(slotJobs.All(j => new FileInfo(j.OutputPath).Length == 33554432), "all six queued files have the expected length");
    }

    private static async Task TestStartPauseAll(string output)
    {
        var baseState = Path.Combine(Path.GetDirectoryName(output)!, "state");
        Environment.SetEnvironmentVariable("ARIAFETCH_DATA_DIR", Path.Combine(Path.GetDirectoryName(output)!, "group-state"));
        var manager = new DownloadManager();
        manager.SetPerformanceSettings(1, 8, 0.5);
        string marker = Guid.NewGuid().ToString("N");
        manager.AddUrls(Enumerable.Range(1, 3).Select(i => $"{BaseUrl}/slow?name=group-{marker}-{i}.bin&size=4194304&slot=group{marker}{i}"));
        var jobs = manager.Jobs.Where(j => j.Url.Contains(marker, StringComparison.Ordinal)).ToArray();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!jobs.Any(j => j.Status == DownloadStatus.Downloading) && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert(jobs.Any(j => j.Status == DownloadStatus.Downloading), "Start All launches queued jobs for the group-pause test: " + string.Join(" | ", jobs.Select(j => $"{j.Status}:{j.Error}")));
        await manager.PauseAllAsync();
        Assert(jobs.All(j => j.Status == DownloadStatus.Paused), "Pause All waits until every active and queued job is paused: " + string.Join(", ", jobs.Select(j => j.FileName + "=" + j.Status)));
        await manager.StartAllAsync();
        await Task.WhenAll(jobs.Select(j => WaitForStatus(j, DownloadStatus.Completed, TimeSpan.FromSeconds(40))));
        Assert(jobs.All(j => j.Status == DownloadStatus.Completed), "Start All resumes and completes every paused job");
        foreach (var job in jobs) Assert(File.Exists(job.OutputPath), "Start All publishes the complete file " + job.FileName);
        await manager.StopAllAsync();
        Environment.SetEnvironmentVariable("ARIAFETCH_DATA_DIR", baseState);
    }

    private static async Task TestPerExtensionDestinations(string output)
    {
        var manager = new DownloadManager();
        string jpgFolder = Path.Combine(output, "jpg-store");
        manager.AddUrls([$"{BaseUrl}/range?name=route-a.jpg&size=2048", $"{BaseUrl}/range?name=route-other.mp4&size=2048"]);
        var first = manager.Jobs.Single(j => j.Url.Contains("route-a.jpg", StringComparison.Ordinal));
        var other = manager.Jobs.Single(j => j.Url.Contains("route-other.mp4", StringComparison.Ordinal));
        await WaitFor([first, other], TimeSpan.FromSeconds(15));
        await manager.SetJobDestinationAsync(first, jpgFolder);
        Assert(first.Status == DownloadStatus.Completed && Path.GetDirectoryName(first.OutputPath) == jpgFolder && File.Exists(first.OutputPath), "changing a completed file destination moves the intact file safely");
        manager.AddUrls([$"{BaseUrl}/range?name=route-b.jpg&size=2048"]);
        var second = manager.Jobs.Single(j => j.Url.Contains("route-b.jpg", StringComparison.Ordinal));
        await WaitFor([second], TimeSpan.FromSeconds(15));
        Assert(Path.GetDirectoryName(second.OutputPath) == jpgFolder, "the last selected folder is remembered for later files with the same extension");
        manager.AddUrls([$"{BaseUrl}/range?name=route-c.mp4&size=2048"]);
        var third = manager.Jobs.Single(j => j.Url.Contains("route-c.mp4", StringComparison.Ordinal));
        await WaitFor([third], TimeSpan.FromSeconds(15));
        Assert(Path.GetDirectoryName(third.OutputPath) == output && Path.GetDirectoryName(other.OutputPath) == output, "a different extension keeps its own default folder");
        var reloaded = new DownloadManager();
        reloaded.AddUrls([$"{BaseUrl}/range?name=route-d.jpg&size=2048"]);
        var fourth = reloaded.Jobs.Single(j => j.Url.Contains("route-d.jpg", StringComparison.Ordinal));
        await WaitFor([fourth], TimeSpan.FromSeconds(15));
        Assert(Path.GetDirectoryName(fourth.OutputPath) == jpgFolder, "per-extension save folders survive app restart");
    }

    private static void TestCompletionDialogPreference()
    {
        var manager = new DownloadManager();
        manager.SetCompletionDialogEnabled(false);
        var reloaded = new DownloadManager();
        Assert(!reloaded.ShowCompletionDialog, "completion dialog suppression is saved across app restarts");
        reloaded.SetCompletionDialogEnabled(true);
        Assert(new DownloadManager().ShowCompletionDialog, "completion dialog can be re-enabled from settings");
    }

    private static async Task TestVersionChange(string output)
    {
        var manager = new DownloadManager();
        manager.SetPerformanceSettings(1, 2, 0.5);
        manager.AddUrls([$"{BaseUrl}/rotate?name=rotating.bin&size=16777216&slow=1"]);
        var job = manager.Jobs[0];
        var parts = Path.Combine(Environment.GetEnvironmentVariable("ARIAFETCH_DATA_DIR")!, "parts", job.Id);
        long savedBytes = 0;
        for (int i = 0; i < 50 && savedBytes == 0; i++)
        {
            await Task.Delay(100);
            if (Directory.Exists(parts)) savedBytes = Directory.GetFiles(parts, "*.part", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        }
        await manager.PauseAsync(job);
        savedBytes = Directory.Exists(parts) ? Directory.GetFiles(parts, "*.part", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0;
        Assert(savedBytes > 0 && savedBytes < 16777216, "version-change test pauses with partial data");
        int oldVersion = int.Parse(job.ResumeValidator.Trim('"').Split('-')[1]);
        using var http = new HttpClient();
        await http.GetAsync(BaseUrl + "/rotate-toggle");
        var metrics = await http.GetFromJsonAsync<Metrics>(BaseUrl + "/metrics");
        manager.SetPerformanceSettings(1, 8, 0);
        await manager.ResumeAsync(job);
        await WaitFor([job], TimeSpan.FromSeconds(45));
        string expected = metrics!.Rotation % 2 == 0 ? ExpectedHashVariant(16777216, 255) : ExpectedHash(16777216);
        Assert(metrics.Rotation != oldVersion && job.Status == DownloadStatus.Completed && Hash(job.OutputPath) == expected, "changed ETag discards old segments before resuming");
    }

    private static async Task TestSpeedControl(string output)
    {
        var manager = new DownloadManager();
        manager.SetPerformanceSettings(1, 1, 0.25);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        manager.AddUrls([$"{BaseUrl}/single?name=capped.bin&size=524288"]);
        var job = manager.Jobs[0];
        await Task.Delay(1650);
        double measuredSpeed = job.SpeedBytesPerSecond;
        await WaitFor([job], TimeSpan.FromSeconds(10));
        clock.Stop();
        Assert(job.Status == DownloadStatus.Completed && clock.Elapsed.TotalSeconds >= 1.7, "global speed cap is applied across the download stream");
        Assert(measuredSpeed > 0 && measuredSpeed < 1024 * 1024, "per-file throughput is measured while downloading");
        manager.SetPerformanceSettings(1, 8, 0);
    }

    private static async Task TestParallelSpeed(string output)
    {
        var manager = new DownloadManager();
        const int size = 8388608;
        manager.SetPerformanceSettings(1, 1, 0);
        var serialClock = System.Diagnostics.Stopwatch.StartNew();
        manager.AddUrls([$"{BaseUrl}/slow?name=serial-speed.bin&size={size}"]);
        var serial = manager.Jobs[0];
        await WaitFor([serial], TimeSpan.FromSeconds(30));
        serialClock.Stop();
        manager.SetPerformanceSettings(1, 8, 0);
        var parallelClock = System.Diagnostics.Stopwatch.StartNew();
        manager.AddUrls([$"{BaseUrl}/slow?name=parallel-speed.bin&size={size}"]);
        var parallel = manager.Jobs[0];
        await WaitFor([parallel], TimeSpan.FromSeconds(20));
        parallelClock.Stop();
        double serialRate = size / serialClock.Elapsed.TotalSeconds;
        double parallelRate = size / parallelClock.Elapsed.TotalSeconds;
        Assert(serial.Status == DownloadStatus.Completed && parallel.Status == DownloadStatus.Completed && parallelRate > serialRate * 1.25, $"parallel HTTP ranges improve measured throughput on a range-capable delayed test server ({serialRate / 1048576:0.00} vs {parallelRate / 1048576:0.00} MiB/s)");
    }

    private static async Task TestScheduledDownload(string output)
    {
        var manager = new DownloadManager();
        var scheduledAt = DateTimeOffset.Now.AddSeconds(4);
        manager.AddUrls([$"{BaseUrl}/single?name=scheduled.bin&size=4096"], scheduledAt);
        if (manager.StateSaveWarning is not null) throw new InvalidOperationException("Scheduled queue could not be saved: " + manager.StateSaveWarning);
        var original = manager.Jobs.Single(j => j.Url.Contains("scheduled.bin", StringComparison.Ordinal));
        Assert(original.Status == DownloadStatus.Scheduled && original.ScheduledAt is not null, "future downloads enter the scheduled state");

        var reloaded = new DownloadManager();
        var restored = reloaded.Jobs.SingleOrDefault(j => j.Id == original.Id)
            ?? throw new InvalidOperationException("Scheduled job did not reload: " + (reloaded.StateLoadWarning ?? "no state warning"));
        Assert(restored.Status == DownloadStatus.Scheduled && restored.ScheduledAt == original.ScheduledAt, "scheduled date and time survive an app restart");
        Assert(reloaded.ProcessScheduledJobs() == 0 && restored.Status == DownloadStatus.Scheduled, "scheduled download stays idle before its selected time");

        var delay = restored.ScheduledAt!.Value - DateTimeOffset.Now;
        if (delay > TimeSpan.Zero) await Task.Delay(delay + TimeSpan.FromMilliseconds(150));
        Assert(reloaded.ProcessScheduledJobs() == 1, "scheduler releases a download when its time arrives");
        await WaitFor([restored], TimeSpan.FromSeconds(10));
        Assert(restored.Status == DownloadStatus.Completed && new FileInfo(restored.OutputPath).Length == 4096, "scheduled download starts and completes at the due time");
    }

    private static async Task TestScheduleLimitAndHash()
    {
        var manager = new DownloadManager();
        manager.SetAccelerationSettings(1, 4, "balanced", 1);
        var start = DateTimeOffset.UtcNow.AddMilliseconds(500);
        var end = start.AddSeconds(2);
        manager.AddUrls(new[] { "window-a", "window-b" }.Select(name => $"{BaseUrl}/slow?name={name}.bin&size=33554432"), start, scheduledUntil: end);
        var batch = manager.Jobs.Take(2).ToArray();
        await Task.Delay(650);
        manager.ProcessScheduledJobs();
        await Task.Delay(700);
        Assert(batch.Any(j => j.Status == DownloadStatus.Downloading) && batch.Any(j => j.Status == DownloadStatus.Queued), "schedule window includes an active and a queued file");
        await Task.Delay(2200);
        Assert(batch.All(j => j.Status == DownloadStatus.Paused) && batch.Any(j => j.DownloadedBytes > 0) && batch.All(j => string.IsNullOrEmpty(j.OutputPath)), "deadline pauses active and queued transfers and preserves partial bytes");
        foreach (var job in batch) await manager.RemoveAsync(job);
        manager.SetAccelerationSettings(5, 4, "balanced", 0);
        foreach (bool match in new[] { true, false })
        {
            string url = $"{BaseUrl}/empty?verify={match}";
            manager.AddUrls([url], expectedSha256: match ? Convert.ToHexString(SHA256.HashData(Array.Empty<byte>())) : new string('0',64));
            var job = manager.Jobs[0];
            await WaitFor([job], TimeSpan.FromSeconds(10));
            Assert(match ? job.Status == DownloadStatus.Completed : job.Status == DownloadStatus.Failed && string.IsNullOrEmpty(job.OutputPath), "publisher hash controls publication: match=" + match);
        }
    }

    private static void TestPersistence(string state)
    {
        var reloaded = new DownloadManager();
        Assert(reloaded.Jobs.Count >= 18, "download queue and completed records survive manager restart");
        Assert(reloaded.MinimumSpeedLevel == 1 && reloaded.MaximumSpeedLevel == 8 && reloaded.SpeedLimitMBps == 0, "speed settings are restored across app restarts");
        var queueBytes = File.ReadAllBytes(Path.Combine(state, "queue.json"));
        Assert(Encoding.UTF8.GetString(queueBytes, 0, Math.Min(queueBytes.Length, 6)) == "RDMQ1\n" && !Encoding.UTF8.GetString(queueBytes).Contains("http://127.0.0.1:8765", StringComparison.Ordinal), "saved queue URLs are encrypted and bound to the current Windows account");
    }

    private static async Task TestStateSanitization(string output, string state)
    {
        string craftedState = state + "-crafted";
        Directory.CreateDirectory(craftedState);
        var maliciousState = new
        {
            DestinationFolder = output,
            Jobs = new[] { new DownloadJob { Id = "..\\..\\outside", Url = BaseUrl + "/empty", FileName = "..\\..\\escape.bin", Status = DownloadStatus.Paused } },
            MinimumSpeedLevel = 1,
            MaximumSpeedLevel = 8,
            SpeedLimitMBps = 0
        };
        File.WriteAllText(Path.Combine(craftedState, "queue.json"), JsonSerializer.Serialize(maliciousState));
        string? previousState = Environment.GetEnvironmentVariable("ARIAFETCH_DATA_DIR");
        Environment.SetEnvironmentVariable("ARIAFETCH_DATA_DIR", craftedState);
        try
        {
            var manager = new DownloadManager();
            var job = manager.Jobs.Single();
            Assert(Guid.TryParseExact(job.Id, "N", out _) && job.FileName == "escape.bin", "tampered queue IDs and filenames are contained");
            await manager.ResumeAsync(job);
            await WaitFor([job], TimeSpan.FromSeconds(10));
            Assert(job.Status == DownloadStatus.Completed && Path.GetDirectoryName(job.OutputPath) == output && new FileInfo(job.OutputPath).Length == 0, "crafted persisted state cannot write outside the download directory");
            var migratedBytes = File.ReadAllBytes(Path.Combine(craftedState, "queue.json"));
            Assert(Encoding.UTF8.GetString(migratedBytes, 0, Math.Min(migratedBytes.Length, 6)) == "RDMQ1\n", "legacy plaintext queue is migrated to encrypted storage after successful loading");
        }
        finally { Environment.SetEnvironmentVariable("ARIAFETCH_DATA_DIR", previousState); }
    }

    private static async Task TestCorruptQueuePreservation(string state)
    {
        string corruptState = state + "-corrupt";
        Directory.CreateDirectory(corruptState);
        string queuePath = Path.Combine(corruptState, "queue.json");
        byte[] original = Encoding.ASCII.GetBytes("RDMQ1\ninvalid-ciphertext");
        File.WriteAllBytes(queuePath, original);
        string? previousState = Environment.GetEnvironmentVariable("ARIAFETCH_DATA_DIR");
        Environment.SetEnvironmentVariable("ARIAFETCH_DATA_DIR", corruptState);
        try
        {
            var manager = new DownloadManager();
            manager.StartQueuedJobs();
            await manager.StopAllAsync();
            Assert(!string.IsNullOrWhiteSpace(manager.StateLoadWarning) && File.ReadAllBytes(queuePath).SequenceEqual(original), "unreadable encrypted queue is reported and preserved without overwrite");
        }
        finally { Environment.SetEnvironmentVariable("ARIAFETCH_DATA_DIR", previousState); }
    }

    private static DownloadJob Find(DownloadManager manager, string path) => manager.Jobs.Single(j => new Uri(j.Url).AbsolutePath == path);

    private static async Task WaitFor(IEnumerable<DownloadJob> targets, TimeSpan timeout)
    {
        var jobs = targets.ToArray();
        var stop = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < stop)
        {
            if (jobs.All(j => j.Status is DownloadStatus.Completed or DownloadStatus.Failed)) return;
            await Task.Delay(100);
        }
        throw new TimeoutException("Timed out waiting for jobs: " + string.Join(", ", jobs.Select(j => $"{j.FileName}={j.Status}/{j.Error}")));
    }

    private static async Task WaitForStatus(DownloadJob job, DownloadStatus expected, TimeSpan timeout)
    {
        var stop = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < stop)
        {
            if (job.Status == expected) return;
            await Task.Delay(30);
        }
        throw new TimeoutException($"Expected {job.FileName} to become {expected}, current state is {job.Status}.");
    }

    private static void Assert(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        Results.Add(label);
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static string ExpectedHash(int length)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var block = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        int blocks = length / block.Length;
        for (int i = 0; i < blocks; i++) hash.AppendData(block);
        int remainder = length % block.Length;
        if (remainder > 0) hash.AppendData(block.AsSpan(0, remainder));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string ExpectedHashVariant(int length, byte xor)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var block = Enumerable.Range(0, 256).Select(i => (byte)(i ^ xor)).ToArray();
        int blocks = length / block.Length;
        for (int i = 0; i < blocks; i++) hash.AppendData(block);
        int remainder = length % block.Length;
        if (remainder > 0) hash.AppendData(block.AsSpan(0, remainder));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private sealed class Metrics
    {
        [JsonPropertyName("peak_jobs")]
        public int PeakJobs { get; set; }
        [JsonPropertyName("flaky_requests")]
        public int FlakyRequests { get; set; }
        [JsonPropertyName("rotation")]
        public int Rotation { get; set; }
    }
}
