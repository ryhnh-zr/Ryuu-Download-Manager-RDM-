namespace AriaFetch;

internal static class AccelerationPolicy
{
    public static int ChooseConnections(long size, bool ranges, bool hasValidator, int requested, int minimum, int maximum, string preset, bool diskHealthy)
    {
        if (!ranges || size < 2 * 1024 * 1024) return 1;
        int preferred = requested > 0 ? requested : preset switch { "stable" => 4, "turbo" => 16, _ => 8 };
        if (!hasValidator || !diskHealthy) preferred = Math.Min(preferred, 2);
        return Math.Clamp(preferred, Math.Max(1, minimum), Math.Clamp(maximum, 1, 16));
    }

    public static int ApplyLatencyCap(int connections, string preset, double latencyMs)
    {
        if (!double.IsFinite(latencyMs) || latencyMs <= 0) return connections;
        int cap = preset switch { "stable" => latencyMs > 250 ? 4 : 8, "turbo" => 16, _ => latencyMs > 500 ? 4 : latencyMs > 200 ? 8 : 12 };
        return Math.Max(1, Math.Min(connections, cap));
    }

    public static bool ShouldReduceParallelism(int retries, bool throttled, bool diskHealthy, double speed, double average) =>
        throttled || !diskHealthy || retries >= 2 || (average > 0 && speed < average * 0.35);

    public static TimeSpan RetryDelay(int attempt) => TimeSpan.FromMilliseconds(Math.Min(30_000, 500 * Math.Pow(2, Math.Clamp(attempt, 0, 6))));
}
