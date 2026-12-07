using System.Threading;

namespace AriaFetch;

internal sealed class SiteHeader
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
}

/// <summary>A dynamically adjustable gate for active download jobs.</summary>
internal sealed class DownloadSlotGate
{
    private readonly object _sync = new();
    private int _limit;
    private int _active;
    private readonly List<Waiter> _waiting = [];

    public DownloadSlotGate(int limit) => _limit = Math.Clamp(limit, 1, 5);

    public void SetLimit(int limit)
    {
        lock (_sync)
        {
            _limit = Math.Clamp(limit, 1, 5);
            ReleaseAvailableSlots();
        }
    }

    public async Task AcquireAsync(DownloadJob job, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Waiter waiter;
        lock (_sync)
        {
            if (_active < _limit && _waiting.Count == 0)
            {
                _active++;
                return;
            }
            waiter = new Waiter(job);
            _waiting.Add(waiter);

        }
        using var registration = token.Register(() => Cancel(waiter));
        await waiter.Granted.Task.ConfigureAwait(false);
    }

    public void Release()
    {
        lock (_sync)
        {
            if (_active <= 0) return;
            _active--;
            ReleaseAvailableSlots();
        }
    }

    private void Cancel(Waiter waiter)
    {
        lock (_sync)
        {
            if (_waiting.Remove(waiter)) waiter.Granted.TrySetCanceled();
            ReleaseAvailableSlots();
        }
    }

    private void ReleaseAvailableSlots()
    {
        while (_active < _limit && _waiting.Count > 0)
        {
            var next = _waiting.OrderByDescending(w => w.Job.Priority).ThenBy(w => w.Job.CreatedAt).First();
            _waiting.Remove(next);
            if (next.Granted.TrySetResult()) _active++;
        }
    }

    private sealed class Waiter(DownloadJob job)
    {
        public DownloadJob Job { get; } = job;
        public TaskCompletionSource Granted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
