using SaasBtp.Identity.Features.Codes.Issue;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// Asking for a code against fake ports (ADR-ARCH-046 decisions 1, 3 and 4): its form, the hash
/// alone held, the 60-second interval and the five codes per rolling hour, each refusal saying
/// when to try again and hashing nothing.
/// </summary>
public sealed class IssueCodeHandlerTests
{
    [Fact]
    public void ACodeIsEightDecimalDigits()
    {
        var bench = new Bench();

        var code = bench.Send();

        Assert.Equal(8, code.Length);
        Assert.All(code, digit => Assert.True(char.IsAsciiDigit(digit)));
    }

    [Fact]
    public void OnlyTheCodesHashIsHeld()
    {
        var bench = new Bench();
        var first = bench.Send();
        bench.Wait(TimeSpan.FromSeconds(60));
        var second = bench.Send();

        string[] held = [bench.Challenge.Live!.Hash, .. bench.Challenge.Replaced.Select(code => code.Hash)];

        Assert.Equal(2, held.Length);
        Assert.All(held, hash =>
        {
            Assert.True(bench.Hasher.Made.ContainsKey(hash));
            Assert.DoesNotContain(first, hash, StringComparison.Ordinal);
            Assert.DoesNotContain(second, hash, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void TheCodeIsNotPrintedWithTheOutcome()
    {
        var bench = new Bench();

        var sent = Assert.IsType<IssueCodeOutcome.Sent>(bench.Ask());

        Assert.DoesNotContain(sent.Code.Value, sent.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(sent.Code.Value, sent.Code.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ACodeWithin60SecondsOfThePreviousIsRefusedWithWhenToTryAgain()
    {
        var bench = new Bench();
        bench.Send();
        bench.Wait(TimeSpan.FromSeconds(59));

        var refused = Assert.IsType<IssueCodeOutcome.Interval>(bench.Ask());

        Assert.Equal(Bench.Start.AddSeconds(60), refused.RetryAt);
        Assert.Single(bench.Hasher.Made);
    }

    [Fact]
    public void ACode60SecondsAfterThePreviousIsSent()
    {
        var bench = new Bench();
        bench.Send();
        bench.Wait(TimeSpan.FromSeconds(60));

        Assert.IsType<IssueCodeOutcome.Sent>(bench.Ask());
    }

    [Fact]
    public void ASixthCodeWithinARollingHourIsRefusedWithWhenToTryAgain()
    {
        var bench = new Bench();
        for (var i = 0; i < 5; i++)
        {
            bench.Send();
            bench.Wait(TimeSpan.FromMinutes(10));
        }

        // 08:50: five codes sent at 08:00, 08:10, 08:20, 08:30 and 08:40.
        var refused = Assert.IsType<IssueCodeOutcome.HourlyLimit>(bench.Ask());

        Assert.Equal(Bench.Start.AddHours(1), refused.RetryAt);
        Assert.Equal(5, bench.Hasher.Made.Count);

        bench.Wait(refused.RetryAt - bench.Clock.GetUtcNow() - TimeSpan.FromSeconds(1));
        Assert.IsType<IssueCodeOutcome.HourlyLimit>(bench.Ask());

        bench.Wait(TimeSpan.FromSeconds(1));
        Assert.IsType<IssueCodeOutcome.Sent>(bench.Ask());
    }

    [Fact]
    public void WhenSeveralLimitsApplyTheLatestTimeToTryAgainIsGiven()
    {
        var bench = new Bench();
        for (var i = 0; i < 4; i++)
        {
            bench.Send();
            bench.Wait(TimeSpan.FromMinutes(14));
        }

        // 08:56: the fifth code; at 08:56:30 both the interval (08:57) and the hourly limit (09:00) apply.
        bench.Send();
        bench.Wait(TimeSpan.FromSeconds(30));

        var refused = Assert.IsType<IssueCodeOutcome.HourlyLimit>(bench.Ask());
        Assert.Equal(Bench.Start.AddHours(1), refused.RetryAt);
    }

    [Fact]
    public void TheHandlersDependOnTheClockAndTheHasherOnly()
    {
        Type[] ports = [typeof(TimeProvider), typeof(ICodeHasher)];

        Assert.Equal(ports, Dependencies(typeof(IssueCodeHandler)));
        Assert.Equal(ports, Dependencies(typeof(VerifyCodeHandler)));
    }

    private static Type[] Dependencies(Type handler) =>
        [.. Assert.Single(handler.GetConstructors()).GetParameters().Select(parameter => parameter.ParameterType)];
}
