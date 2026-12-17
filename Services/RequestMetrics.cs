namespace TheGrassIsGreener.Services;

public sealed record RequestMetricsSnapshot(
    long TotalRequests,
    int SampleSize,
    double AverageMs,
    double P95Ms,
    double PercentUnderTwoSeconds,
    int ServerErrors);

/// <summary>
/// Lightweight in-memory performance counter for the IT dashboard (FR-08.4, NFR-01: pages should render within 2 seconds).
/// Keeps the most recent requests only; it resets when the application restarts.
/// </summary>
public sealed class RequestMetrics
{
    private const int Capacity = 500;
    private readonly object gate = new();
    private readonly Queue<(double Ms, bool ServerError)> recent = new();
    private long total;

    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;

    public void Record(double milliseconds, bool serverError)
    {
        lock (gate)
        {
            total++;
            recent.Enqueue((milliseconds, serverError));
            while (recent.Count > Capacity)
                recent.Dequeue();
        }
    }

    public RequestMetricsSnapshot Snapshot()
    {
        lock (gate)
        {
            if (recent.Count == 0)
                return new RequestMetricsSnapshot(total, 0, 0, 0, 100, 0);

            var times = recent.Select(r => r.Ms).OrderBy(m => m).ToArray();
            var p95Index = Math.Min(times.Length - 1, (int)Math.Ceiling(times.Length * 0.95) - 1);
            var under = times.Count(m => m <= 2000);
            return new RequestMetricsSnapshot(
                total,
                times.Length,
                times.Average(),
                times[p95Index],
                under * 100.0 / times.Length,
                recent.Count(r => r.ServerError));
        }
    }
}
