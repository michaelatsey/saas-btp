using SaasBtp.Identity.Domain.Recoveries;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>The wait after a stop or a cancellation (ADR-ARCH-056 decision 1): its growth, its cap and its 30-day reset.</summary>
public sealed class RecoveryWaitTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 19, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 8)]
    [InlineData(4, 16)]
    [InlineData(5, 24)]
    [InlineData(6, 24)]
    [InlineData(1_000_000, 24)]
    public void ADR_ARCH_056_Decision1_EachStopDoublesTheWaitUpToADay(int stops, int hours) =>
        Assert.Equal(new RecoveryWait(stops + 1, At.AddHours(hours)), RecoveryWait.After(stops, stops == 0 ? null : At.AddDays(-1), At));

    /// <summary>100 stops in a row, each under 30 days after the previous one: 24 hours exactly from the sixth on.</summary>
    [Fact]
    public void ADR_ARCH_056_Decision1_TheWaitStaysTwentyFourHoursOverManyStops()
    {
        var (wait, at) = (RecoveryWait.After(0, null, At), At);
        for (var stops = 2; stops <= 100; stops++)
        {
            var last = at;
            at = at.AddDays(30).AddTicks(-1);
            wait = RecoveryWait.After(wait.Stops, last, at);
            Assert.Equal(stops, wait.Stops);
            if (stops >= 6)
                Assert.Equal(at.AddHours(24), wait.Until);
        }
    }

    [Fact]
    public void ADR_ARCH_056_Decision1_TheCountStartsAgainThirtyDaysAfterTheLastStop()
    {
        Assert.Equal(new RecoveryWait(5, At.AddHours(16)), RecoveryWait.After(4, At.AddDays(-30).AddTicks(1), At));
        Assert.Equal(new RecoveryWait(1, At.AddHours(1)), RecoveryWait.After(4, At.AddDays(-30), At));
    }
}
