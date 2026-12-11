using ChatServer.Shared.Sweeps;

namespace ChatServer.UnitTests;

/// <summary>ADR-0030: the reconciliation sweep for references to deleted users is configured through validated options (INV-25).</summary>
public sealed class DeletedUserSweepOptionsTests
{
    private static bool IsValid(DeletedUserSweepOptions o) => new DeletedUserSweepOptionsValidator().Validate(null, o).Succeeded;

    [Fact]
    public void INV25_the_defaults_are_every_ten_minutes_and_valid()
    {
        var defaults = new DeletedUserSweepOptions();

        Assert.Equal(600, defaults.IntervalSeconds);
        Assert.True(defaults.Enabled);
        Assert.True(IsValid(defaults));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(600)]
    [InlineData(DeletedUserSweepOptions.MaxIntervalSeconds)]
    public void INV25_an_interval_inside_the_range_is_accepted(int seconds)
        => Assert.True(IsValid(new DeletedUserSweepOptions { IntervalSeconds = seconds }));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(DeletedUserSweepOptions.MaxIntervalSeconds + 1)]
    public void INV25_an_interval_outside_the_range_is_rejected(int seconds)
        => Assert.False(IsValid(new DeletedUserSweepOptions { IntervalSeconds = seconds }));

    [Theory]
    [InlineData(1, true)]
    [InlineData(DeletedUserSweepOptions.MaxBatchSize, true)]
    [InlineData(0, false)]
    [InlineData(DeletedUserSweepOptions.MaxBatchSize + 1, false)]
    public void INV25_the_batch_size_is_bounded(int batch, bool valid)
        => Assert.Equal(valid, IsValid(new DeletedUserSweepOptions { BatchSize = batch }));

    [Fact]
    public void INV25_every_failure_is_reported_by_name()
    {
        var result = new DeletedUserSweepOptionsValidator().Validate(null, new DeletedUserSweepOptions { IntervalSeconds = 0, BatchSize = 0 });

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("DeletedUserSweep:IntervalSeconds", StringComparison.Ordinal));
        Assert.Contains(result.Failures!, f => f.Contains("DeletedUserSweep:BatchSize", StringComparison.Ordinal));
    }
}
