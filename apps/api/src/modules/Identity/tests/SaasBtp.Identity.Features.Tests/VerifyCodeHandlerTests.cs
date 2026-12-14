using SaasBtp.Identity.Features.Codes.Issue;
using SaasBtp.Identity.Features.Codes.Verify;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// Entering a code against fake ports (ADR-ARCH-046 decisions 2, 3, 5 and 6, ADR-ARCH-047 decisions
/// 1 and 5): a lock first, then the live code, then the codes it replaced within the rolling hour;
/// any other entry is wrong and counted, whatever the state of the live code.
/// </summary>
public sealed class VerifyCodeHandlerTests
{
    [Fact]
    public void BP002_AC_12_AWrongCodeIsAnsweredWrongAndCountedThenTheRightCodeSucceeds()
    {
        var bench = new Bench();
        var code = bench.Send();

        Assert.IsType<VerifyCodeOutcome.Wrong>(bench.Enter(Bench.Other(code)));
        Assert.Equal(1, bench.Challenge.ConsecutiveFailures);

        Assert.IsType<VerifyCodeOutcome.Correct>(bench.Enter(code));
        Assert.Equal(0, bench.Challenge.ConsecutiveFailures);
    }

    [Fact]
    public void BP002_AC_13_ACodeEnteredAt9Min59IsAccepted()
    {
        var bench = new Bench();
        var code = bench.Send();
        bench.Wait(TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(59));

        Assert.IsType<VerifyCodeOutcome.Correct>(bench.Enter(code));
    }

    [Fact]
    public void BP002_AC_13_ACodeEnteredAt10Min01IsAnsweredExpiredNotCountedAndANewCodeSucceeds()
    {
        var bench = new Bench();
        var code = bench.Send();
        bench.Wait(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));

        Assert.IsType<VerifyCodeOutcome.Expired>(bench.Enter(code));
        Assert.Equal(0, bench.Challenge.ConsecutiveFailures);

        var next = bench.Send();
        Assert.IsType<VerifyCodeOutcome.Correct>(bench.Enter(next));
    }

    [Fact]
    public void BP002_AC_13_ACodeEnteredAtExactly10MinutesIsAnsweredExpired()
    {
        var bench = new Bench();
        var code = bench.Send();
        bench.Wait(TimeSpan.FromMinutes(10));

        Assert.IsType<VerifyCodeOutcome.Expired>(bench.Enter(code));
    }

    [Fact]
    public void AnOldLiveCodeIsAnsweredExpired()
    {
        var bench = new Bench();
        var code = bench.Send();
        bench.Wait(TimeSpan.FromHours(3));

        Assert.IsType<VerifyCodeOutcome.Expired>(bench.Enter(code));
        Assert.Equal(0, bench.Challenge.ConsecutiveFailures);
    }

    [Fact]
    public void AUsedCodeIsAnsweredExpiredNotCounted()
    {
        var bench = new Bench();
        var code = bench.Send();
        var correct = Assert.IsType<VerifyCodeOutcome.Correct>(bench.Enter(code));

        bench.Challenge.Use(correct.VerifiedAt);

        Assert.IsType<VerifyCodeOutcome.Expired>(bench.Enter(code));
        Assert.Equal(0, bench.Challenge.ConsecutiveFailures);
    }

    [Fact]
    public void ACodeVerifiedJustBeforeItsExpiryIsUsedByTheOperationThatFollowsIt()
    {
        var bench = new Bench();
        var code = bench.Send();
        bench.Wait(TimeSpan.FromMinutes(10) - TimeSpan.FromMilliseconds(100));

        var correct = Assert.IsType<VerifyCodeOutcome.Correct>(bench.Enter(code));
        Assert.Equal(bench.Clock.GetUtcNow(), correct.VerifiedAt);

        // The operation runs after the code's 10 minutes; it uses the code at the verification's instant.
        bench.Wait(TimeSpan.FromMilliseconds(200));
        bench.Challenge.Use(correct.VerifiedAt);

        Assert.True(bench.Challenge.Live!.Used);
        Assert.IsType<VerifyCodeOutcome.Expired>(bench.Enter(code));
    }

    [Fact]
    public void ACorrectCodeIsNotUsedByItsVerification()
    {
        var bench = new Bench();
        var code = bench.Send();

        Assert.IsType<VerifyCodeOutcome.Correct>(bench.Enter(code));
        Assert.IsType<VerifyCodeOutcome.Correct>(bench.Enter(code));
        Assert.False(bench.Challenge.Live!.Used);
    }

    [Fact]
    public void AfterTheCodeIsUsedAWrongCodeIsAnsweredWrongAndCounted()
    {
        var bench = new Bench();
        var code = bench.Send();
        var correct = Assert.IsType<VerifyCodeOutcome.Correct>(bench.Enter(code));
        bench.Challenge.Use(correct.VerifiedAt);

        Assert.IsType<VerifyCodeOutcome.Wrong>(bench.Enter(Bench.Other(code)));
        Assert.Equal(1, bench.Challenge.ConsecutiveFailures);
    }

    [Fact]
    public void AfterTheCodeExpiresAWrongCodeIsAnsweredWrongAndCounted()
    {
        var bench = new Bench();
        var code = bench.Send();
        bench.Wait(TimeSpan.FromMinutes(11));

        Assert.IsType<VerifyCodeOutcome.Wrong>(bench.Enter(Bench.Other(code)));
        Assert.Equal(1, bench.Challenge.ConsecutiveFailures);
    }

    [Fact]
    public void WithNoCodeSentAnEntryIsAnsweredWrongAndCounted()
    {
        var bench = new Bench();

        Assert.IsType<VerifyCodeOutcome.Wrong>(bench.Enter("12345678"));
        Assert.Equal(1, bench.Challenge.ConsecutiveFailures);
    }

    [Fact]
    public void AReplacedCodeIsAnsweredExpiredNotCountedAndTheNewOneSucceeds()
    {
        var bench = new Bench();
        var first = bench.Send();
        bench.Wait(TimeSpan.FromSeconds(60));
        var second = bench.Send();

        Assert.IsType<VerifyCodeOutcome.Expired>(bench.Enter(first));
        Assert.Equal(0, bench.Challenge.ConsecutiveFailures);

        Assert.IsType<VerifyCodeOutcome.Correct>(bench.Enter(second));
    }

    [Fact]
    public void AReplacedCodeEnteredAfterItsOwn10MinutesButWithinTheHourIsAnsweredExpiredNotCounted()
    {
        var bench = new Bench();
        var first = bench.Send();
        bench.Wait(TimeSpan.FromMinutes(5));
        bench.Send();
        bench.Wait(TimeSpan.FromMinutes(40));

        Assert.IsType<VerifyCodeOutcome.Expired>(bench.Enter(first));
        Assert.Equal(0, bench.Challenge.ConsecutiveFailures);
    }

    [Fact]
    public void AReplacedCodeOlderThanTheRollingHourIsAnsweredWrongAndCounted()
    {
        var bench = new Bench();
        var first = bench.Send();
        bench.Wait(TimeSpan.FromMinutes(5));
        bench.Send();
        bench.Wait(TimeSpan.FromMinutes(55));

        // 09:00: the first code, sent at 08:00, has left the rolling hour; its hash is no longer held.
        Assert.IsType<VerifyCodeOutcome.Wrong>(bench.Enter(first));
        Assert.Equal(1, bench.Challenge.ConsecutiveFailures);
        Assert.Empty(bench.Challenge.Replaced);
    }

    /// <summary>
    /// The addition of a contact's verification (#276) answers the same, and writes nothing but the count:
    /// the replaced hash that left the rolling hour stays stored, where the sign-in's drops it (above).
    /// </summary>
    [Fact]
    public void AReplacedCodeOlderThanTheRollingHourIsAnsweredWrongAndCountedAndKeptByTheAdditionsVerification()
    {
        var bench = new Bench();
        var first = bench.Send();
        bench.Wait(TimeSpan.FromMinutes(5));
        bench.Send();
        bench.Wait(TimeSpan.FromMinutes(55));

        Assert.IsType<VerifyCodeOutcome.Wrong>(bench.Verifier.HandleKeepingReplaced(bench.Challenge, first));
        Assert.Equal(1, bench.Challenge.ConsecutiveFailures);
        Assert.Single(bench.Challenge.Replaced);
    }

    [Fact]
    public void AReplacedCodeNeverMakesACodeCorrect()
    {
        var bench = new Bench();
        var first = bench.Send();
        bench.Wait(TimeSpan.FromSeconds(60));
        bench.Send();

        Assert.IsNotType<VerifyCodeOutcome.Correct>(bench.Enter(first));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1234567")]
    [InlineData("123456789")]
    [InlineData("1234 678")]
    [InlineData("abcdefgh")]
    [InlineData("１２３４５６７８")]
    public void AMalformedCodeIsAnsweredWrongWithoutChangingTheChallenge(string? entered)
    {
        var bench = new Bench();
        var code = bench.Send();

        Assert.IsType<VerifyCodeOutcome.Wrong>(bench.Enter(entered));
        Assert.Equal(0, bench.Challenge.ConsecutiveFailures);

        bench.EnterWrong(code, 9);
        Assert.IsType<VerifyCodeOutcome.Locked>(bench.Enter(Bench.Other(code)));
        var until = bench.Challenge.LockedUntil;

        // During the lock too: answered wrong, the count and the lock unchanged.
        Assert.IsType<VerifyCodeOutcome.Wrong>(bench.Enter(entered));
        Assert.Equal(10, bench.Challenge.ConsecutiveFailures);
        Assert.Equal(until, bench.Challenge.LockedUntil);
    }

    [Fact]
    public void BP002_AC_16_TenConsecutiveWrongCodesLockTheContactFor15Minutes()
    {
        var bench = new Bench();
        var code = bench.Send();

        bench.EnterWrong(code, 9);
        var locked = Assert.IsType<VerifyCodeOutcome.Locked>(bench.Enter(Bench.Other(code)));
        var lockEnd = bench.Clock.GetUtcNow() + TimeSpan.FromMinutes(15);
        Assert.Equal(lockEnd, locked.RetryAt);

        // During the lock: no code sent, and the right code refused, not counted.
        bench.Wait(TimeSpan.FromMinutes(14));
        var refused = Assert.IsType<IssueCodeOutcome.Locked>(bench.Ask());
        Assert.Equal(lockEnd, refused.RetryAt);
        Assert.Single(bench.Hasher.Made);
        Assert.Equal(lockEnd, Assert.IsType<VerifyCodeOutcome.Locked>(bench.Enter(code)).RetryAt);
        Assert.Equal(10, bench.Challenge.ConsecutiveFailures);

        // After the lock: a new code succeeds.
        bench.Wait(TimeSpan.FromMinutes(1));
        var next = bench.Send();
        Assert.IsType<VerifyCodeOutcome.Correct>(bench.Enter(next));
        Assert.Equal(0, bench.Challenge.ConsecutiveFailures);
    }

    [Fact]
    public void BP002_AC_16_TheCountSurvivesANewCode()
    {
        var bench = new Bench();
        var code = bench.Send();
        bench.EnterWrong(code, 9);
        Assert.Equal(9, bench.Challenge.ConsecutiveFailures);

        bench.Wait(TimeSpan.FromSeconds(60));
        var next = bench.Send();
        Assert.Equal(9, bench.Challenge.ConsecutiveFailures);

        Assert.IsType<VerifyCodeOutcome.Locked>(bench.Enter(Bench.Other(next)));
    }

    [Fact]
    public void BP002_AC_16_TheCountSurvivesTheLocksEndAndReturnsToZeroOnlyOnACorrectCode()
    {
        var bench = new Bench();
        var code = bench.Send();
        bench.EnterWrong(code, 9);
        Assert.IsType<VerifyCodeOutcome.Locked>(bench.Enter(Bench.Other(code)));

        // Past the lock's end, the count is still 10: the end of a lock leaves it as it is.
        bench.Wait(TimeSpan.FromMinutes(15));
        Assert.Equal(10, bench.Challenge.ConsecutiveFailures);

        var next = bench.Send();
        Assert.IsType<VerifyCodeOutcome.Wrong>(bench.Enter(Bench.Other(next)));
        Assert.Equal(11, bench.Challenge.ConsecutiveFailures);

        // The 20th failure locks again.
        bench.EnterWrong(next, 8);
        Assert.IsType<VerifyCodeOutcome.Locked>(bench.Enter(Bench.Other(next)));
        Assert.Equal(20, bench.Challenge.ConsecutiveFailures);

        // Only a correct code returns it to zero.
        bench.Wait(TimeSpan.FromMinutes(15));
        var last = bench.Send();
        Assert.Equal(20, bench.Challenge.ConsecutiveFailures);
        Assert.IsType<VerifyCodeOutcome.Correct>(bench.Enter(last));
        Assert.Equal(0, bench.Challenge.ConsecutiveFailures);
    }
}
