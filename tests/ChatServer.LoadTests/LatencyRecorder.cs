using System.Collections.Concurrent;

namespace ChatServer.LoadTests;

/// <summary>Thread-safe latency samples with nearest-rank percentiles.</summary>
internal sealed class LatencyRecorder
{
    private readonly ConcurrentBag<double> _samplesMs = [];

    public int Count => _samplesMs.Count;

    public void Record(TimeSpan latency) => _samplesMs.Add(latency.TotalMilliseconds);

    public TimeSpan Percentile(double p)
    {
        if (_samplesMs.IsEmpty)
        {
            return TimeSpan.Zero;
        }

        var sorted = _samplesMs.Order().ToArray();
        var rank = (int)Math.Ceiling(p / 100.0 * sorted.Length) - 1;
        return TimeSpan.FromMilliseconds(sorted[Math.Clamp(rank, 0, sorted.Length - 1)]);
    }
}
