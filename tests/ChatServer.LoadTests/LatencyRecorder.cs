using System.Collections.Concurrent;

namespace ChatServer.LoadTests;

/// <summary>Thread-safe latency samples with nearest-rank percentiles.</summary>
internal sealed class LatencyRecorder
{
    private readonly ConcurrentBag<double> _samplesMs = [];

    public int Count => _samplesMs.Count;

    public TimeSpan Max => _samplesMs.IsEmpty ? TimeSpan.Zero : TimeSpan.FromMilliseconds(_samplesMs.Max());

    /// <summary>Negative samples are kept on purpose: an effect measured before its cause is a measurement error the caller must see.</summary>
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

    /// <summary>"n=… p50=… p95=… max=…" for the run summary.</summary>
    public string Summary() => Count == 0
        ? "n=0"
        : $"n={Count:N0} p50={Percentile(50).TotalMilliseconds:0} ms p95={Percentile(95).TotalMilliseconds:0} ms max={Max.TotalMilliseconds:0} ms";
}
