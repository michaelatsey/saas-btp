using SaasBtp.Identity.Domain.Recoveries;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// The stop codes and the tries of one notice (ADR-ARCH-049 decisions 3 and 4; ADR-ARCH-046 decisions 1 to 3; BP002-R11;
/// #284): when a code may be sent, never a lock, what an entered code comes to, and the wait of the factor's path.
/// </summary>
public sealed class NoticeStopTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 19, 9, 30, 0, TimeSpan.Zero);

    [Fact]
    public void ADR_ARCH_049_Decision3_TheFirstCodeIsSentAtOnceAndTheIntervalDoublesToOneHour()
    {
        var (stop, now) = (NoticeStop.None, At);
        Assert.Null(stop.CodeRefusedUntil(now));

        foreach (var minutes in new[] { 1, 2, 4, 8, 16, 32, 60, 60 })
        {
            stop = stop.Issue($"hash-{minutes}", now);
            var next = now.AddMinutes(minutes);
            Assert.Equal(next, stop.CodeRefusedUntil(now));
            Assert.Equal(next, stop.CodeRefusedUntil(next.AddTicks(-1)));
            Assert.Null(stop.CodeRefusedUntil(next));
            now = next;
        }
    }

    /// <summary>Never a lock: 200 codes, each sent at its next instant, the interval exactly one hour once capped.</summary>
    [Fact]
    public void ADR_ARCH_049_Decision3_TheIntervalStaysOneHourAtTheCountsOfAWholeRecovery()
    {
        var (stop, now) = (NoticeStop.None, At);
        for (var sent = 1; sent <= 200; sent++)
        {
            Assert.Null(stop.CodeRefusedUntil(now));
            stop = stop.Issue($"hash-{sent}", now);
            Assert.Equal(sent, stop.CodesSent);
            if (sent >= 7)
                Assert.Equal(now.AddHours(1), stop.NextCodeAt);
            now = stop.NextCodeAt!.Value;
        }

        Assert.Equal(StopCodeCheck.Correct, stop.Verify(Is("hash-200"), now.AddHours(-1)).Check);
    }

    [Fact]
    public void ACodeBeforeItsInstantIsNotIssued()
    {
        var stop = NoticeStop.None.Issue("first", At);

        Assert.Throws<InvalidOperationException>(() => stop.Issue("second", At.AddSeconds(59)));
    }

    [Fact]
    public void ADR_ARCH_046_Decision2_ACodeIsValidUnderTenMinutes()
    {
        var stop = NoticeStop.None.Issue("code", At);

        Assert.Equal((stop, StopCodeCheck.Correct), stop.Verify(Is("code"), At.AddMinutes(10).AddTicks(-1)));
        Assert.Equal((stop, StopCodeCheck.Expired), stop.Verify(Is("code"), At.AddMinutes(10)));
    }

    /// <summary>Four wrong codes leave the right one usable; the fifth voids it, and is answered so; a new code starts from none.</summary>
    [Fact]
    public void ADR_ARCH_049_Decision3_TheFifthWrongCodeVoidsTheCodeAndANewOneWorks()
    {
        var stop = NoticeStop.None.Issue("code", At);
        for (var failure = 1; failure <= 4; failure++)
        {
            (stop, var check) = stop.Verify(Nothing, At);
            Assert.Equal((StopCodeCheck.Wrong, failure), (check, stop.Live!.Failures));
            Assert.Equal(StopCodeCheck.Correct, stop.Verify(Is("code"), At).Check);
        }

        (stop, var fifth) = stop.Verify(Nothing, At);
        Assert.Equal(StopCodeCheck.Expired, fifth);

        var (after, voided) = stop.Verify(_ => throw new InvalidOperationException("Nothing is compared."), At);
        Assert.Equal((stop, StopCodeCheck.Expired), (after, voided));

        var next = stop.Issue("next", At.AddMinutes(1));
        Assert.Equal(StopCodeCheck.Correct, next.Verify(Is("next"), At.AddMinutes(1)).Check);
        Assert.Equal(0, next.Live!.Failures);
    }

    [Fact]
    public void WithoutACodeSentAnEntryIsExpiredAndCountsNothing() =>
        Assert.Equal((NoticeStop.None, StopCodeCheck.Expired), NoticeStop.None.Verify(Nothing, At));

    /// <summary>ADR-ARCH-057 decision 6: a replaced code is answered expired and uncounted while within the rolling hour, then wrong.</summary>
    [Fact]
    public void ADR_ARCH_057_Decision6_AReplacedCodeIsExpiredAndUncountedWithinTheHour()
    {
        var stop = NoticeStop.None.Issue("first", At).Issue("second", At.AddMinutes(1));

        Assert.Equal((stop, StopCodeCheck.Expired), stop.Verify(Is("first"), At.AddMinutes(2)));
        Assert.Equal((stop, StopCodeCheck.Expired), stop.Verify(Is("first"), At.AddHours(1).AddTicks(-1)));
        Assert.Equal(StopCodeCheck.Wrong, stop.Verify(Is("first"), At.AddHours(1)).Check);

        // Issued after the first left the hour, the third keeps the second only.
        var third = stop.Issue("third", At.AddHours(1));
        Assert.Equal(["second"], third.Replaced.Select(code => code.Hash));
    }

    /// <summary>A code the provider refused leaves no interval behind it; the one before it stays void.</summary>
    [Fact]
    public void AWithdrawnCodeCountsForNothingAndTheNextIsAllowedAtOnce()
    {
        var first = NoticeStop.None.Issue("first", At);
        var withdrawn = first.Issue("second", At.AddMinutes(1)).Withdraw("second");

        Assert.Equal(1, withdrawn.CodesSent);
        Assert.Null(withdrawn.CodeRefusedUntil(At.AddMinutes(1)));
        Assert.Equal(StopCodeCheck.Expired, withdrawn.Verify(Is("first"), At.AddMinutes(1)).Check);
        Assert.Equal(StopCodeCheck.Expired, withdrawn.Verify(Is("second"), At.AddMinutes(1)).Check);

        // The next one is the second sent: 2 minutes, and the first is still a replaced code.
        var next = withdrawn.Issue("third", At.AddMinutes(1));
        Assert.Equal(At.AddMinutes(3), next.NextCodeAt);
        Assert.Equal((next, StopCodeCheck.Expired), next.Verify(Is("first"), At.AddMinutes(1)));

        var none = NoticeStop.None.Issue("only", At).Withdraw("only");
        Assert.Equal((0, null, null), (none.CodesSent, none.NextCodeAt, none.Live));
    }

    [Fact]
    public void ACodeNoLongerLiveIsNotWithdrawn()
    {
        var stop = NoticeStop.None.Issue("first", At).Issue("second", At.AddMinutes(1));

        Assert.Same(stop, stop.Withdraw("first"));
        Assert.Same(NoticeStop.None, NoticeStop.None.Withdraw("first"));
    }

    /// <summary>ADR-ARCH-049 decision 4: five wrong factor codes make that path wait 15 minutes, again and again, and the stop codes not.</summary>
    [Fact]
    public void ADR_ARCH_049_Decision4_FiveWrongFactorCodesWaitFifteenMinutesAndLeaveTheStopCodeAlone()
    {
        var (stop, now) = (NoticeStop.None.Issue("code", At), At);
        for (var round = 0; round < 2; round++)
        {
            for (var failure = 1; failure <= 4; failure++)
            {
                stop = stop.FactorFailed(now);
                Assert.Null(stop.FactorRefusedUntil(now));
            }

            stop = stop.FactorFailed(now);
            Assert.Equal(0, stop.FactorFailures);
            Assert.Equal(now.AddMinutes(15), stop.FactorRefusedUntil(now));
            Assert.Equal(now.AddMinutes(15), stop.FactorRefusedUntil(now.AddMinutes(15).AddTicks(-1)));
            Assert.Null(stop.FactorRefusedUntil(now.AddMinutes(15)));
            if (round == 0)
                Assert.Equal(StopCodeCheck.Correct, stop.Verify(Is("code"), now).Check);
            now = now.AddMinutes(15);
        }
    }

    private static bool Nothing(string hash) => false;

    private static Func<string, bool> Is(string expected) => hash => hash == expected;
}
