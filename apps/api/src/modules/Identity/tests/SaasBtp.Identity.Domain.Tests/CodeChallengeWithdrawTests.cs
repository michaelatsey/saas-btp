using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// <see cref="CodeChallenge.Withdraw"/>, for a code the provider definitely refused (#395, the maintainer's
/// direction on #270): only the unsent code is dropped, the previous code stays voided, and every state
/// it leaves is one the store holds (<see cref="CodeChallenge.Restore"/>, and the schema's
/// <c>ck_code_challenges__replaced_codes</c>: never replaced codes without a live code).
/// </summary>
public sealed class CodeChallengeWithdrawTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 8, 9, 30, 0, TimeSpan.Zero);

    private static readonly Contact P1 = Readers.InProduction().Read("+225 07 47 31 84 32").Value;

    [Fact]
    public void TheOnlyCodeWithdrawnLeavesNoCode()
    {
        var challenge = CodeChallenge.Open(P1, At);
        challenge.Issue("first", At);

        challenge.Withdraw("first");

        Assert.Null(challenge.Live);
        Assert.Empty(challenge.Replaced);
        Assert.Null(challenge.RefusalAt(At.AddSeconds(1)));
        AssertRestorable(challenge);
    }

    /// <summary>
    /// The previous code takes the live slot again, used: answered expired, never usable, still counted
    /// by its sending time; the withdrawn code counts for nothing, so the person can ask again at once.
    /// </summary>
    [Fact]
    public void TheUnsentCodeIsDroppedAndThePreviousOneStaysVoided()
    {
        var second = At + CodeChallenge.Interval;
        var challenge = CodeChallenge.Open(P1, At);
        challenge.Issue("first", At);
        challenge.Issue("second", second);

        challenge.Withdraw("second");

        Assert.Equal(new LiveCode("first", At, Used: true), challenge.Live);
        Assert.Empty(challenge.Replaced);
        Assert.Equal(CodeCheck.Expired, challenge.Verify(hash => hash == "first", second.AddSeconds(1)).Check);
        Assert.Equal(CodeCheck.Wrong, challenge.Verify(hash => hash == "second", second.AddSeconds(1)).Check);
        Assert.Throws<MicroKit.Domain.Exceptions.BusinessRuleViolationException>(() => challenge.Use(second.AddSeconds(1)));
        Assert.Null(challenge.RefusalAt(second.AddSeconds(1)));
        AssertRestorable(challenge);
    }

    [Fact]
    public void ThePreviousCodeStillCountsForTheHourlyLimit()
    {
        var challenge = CodeChallenge.Open(P1, At);
        for (var i = 0; i < CodeChallenge.CodesPerHour; i++)
            challenge.Issue($"code-{i}", At + (CodeChallenge.Interval * i));

        challenge.Withdraw($"code-{CodeChallenge.CodesPerHour - 1}");

        var after = At + (CodeChallenge.Interval * CodeChallenge.CodesPerHour);
        Assert.Null(challenge.RefusalAt(after));
        challenge.Issue("again", after);
        var refusal = challenge.RefusalAt(after + CodeChallenge.Interval);
        Assert.Equal(CodeRefusalReason.HourlyLimit, refusal?.Reason);
        Assert.Equal(At + CodeChallenge.RollingHour, refusal?.RetryAt);
    }

    [Fact]
    public void ACodeANewerOneReplacedLeavesTheReplacedCodes()
    {
        var challenge = CodeChallenge.Open(P1, At);
        challenge.Issue("first", At);
        challenge.Issue("second", At + CodeChallenge.Interval);
        challenge.Issue("third", At + (CodeChallenge.Interval * 2));

        challenge.Withdraw("second");

        Assert.Equal(new LiveCode("third", At + (CodeChallenge.Interval * 2), Used: false), challenge.Live);
        Assert.Equal([new ReplacedCode("first", At)], challenge.Replaced);
        AssertRestorable(challenge);
    }

    [Fact]
    public void NothingChangesForAHashNotHeldOrAUsedCode()
    {
        var challenge = CodeChallenge.Open(P1, At);
        challenge.Issue("first", At);
        challenge.Issue("second", At + CodeChallenge.Interval);

        challenge.Withdraw("other");
        Assert.Equal("second", challenge.Live?.Hash);
        Assert.Single(challenge.Replaced);

        challenge.Use(At + CodeChallenge.Interval);
        challenge.Withdraw("second");
        Assert.Equal(new LiveCode("second", At + CodeChallenge.Interval, Used: true), challenge.Live);
        Assert.Single(challenge.Replaced);
    }

    [Fact]
    public void FailuresAndTheLockAreUntouched()
    {
        var challenge = CodeChallenge.Open(P1, At);
        challenge.Issue("first", At);
        for (var i = 0; i < CodeChallenge.FailuresPerLock; i++)
            challenge.Verify(_ => false, At.AddSeconds(1));
        challenge.Issue("second", At + CodeChallenge.LockDuration + CodeChallenge.Interval);

        challenge.Withdraw("second");

        Assert.Equal(CodeChallenge.FailuresPerLock, challenge.ConsecutiveFailures);
        Assert.Equal(At.AddSeconds(1) + CodeChallenge.LockDuration, challenge.LockedUntil);
    }

    private static void AssertRestorable(CodeChallenge challenge)
    {
        var restored = CodeChallenge.Restore(
            challenge.Id, challenge.Contact, challenge.Live, challenge.Replaced, challenge.ConsecutiveFailures, challenge.LockedUntil);
        Assert.Equal(challenge.Live, restored.Live);
        Assert.Equal(challenge.Replaced, restored.Replaced);
        Assert.True(challenge.Live is not null || challenge.Replaced.Count == 0, "Replaced codes without a live code.");
    }
}
