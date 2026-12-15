using SaasBtp.Identity.Domain.Factors;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// The stronger factor's locks (ADR-ARCH-047 decision 3; BP002-AC-21): a session retired at its 5th failed
/// proof, a contact's sessions refused 24 hours from the 10th failure within 24 hours, the account locked 15
/// minutes at 100 consecutive failures (Identity's lockout, whose end is given here).
/// </summary>
public sealed class FactorLocksTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void BP002_AC_21_NoLockLeavesTheFactorOpen() =>
        Assert.IsType<FactorLock.Open>(FactorLocks.Of(4, null, null, Now));

    [Fact]
    public void BP002_AC_21_TheFifthFailureOfASessionRetiresItWithNoEnd()
    {
        Assert.IsType<FactorLock.Retired>(FactorLocks.Of(5, null, null, Now));
        Assert.IsType<FactorLock.Retired>(FactorLocks.Of(5, null, null, Now.AddYears(1)));
    }

    [Fact]
    public void BP002_AC_21_AContactLockRefusesUntilItsEnd()
    {
        var until = Now.AddHours(3);

        Assert.Equal(until, Assert.IsType<FactorLock.Locked>(FactorLocks.Of(0, until, null, Now)).RetryAt);
        Assert.IsType<FactorLock.Open>(FactorLocks.Of(0, until, null, until));
    }

    [Fact]
    public void BP002_AC_21_TheAccountLockRefusesUntilItsEnd()
    {
        var until = Now.AddMinutes(15);

        Assert.Equal(until, Assert.IsType<FactorLock.Locked>(FactorLocks.Of(0, null, until, Now)).RetryAt);
    }

    [Fact]
    public void BP002_AC_21_ARetiredSessionIsToldToSignInAgainWhateverTheOtherLocks() =>
        Assert.IsType<FactorLock.Retired>(FactorLocks.Of(5, Now.AddHours(24), Now.AddMinutes(15), Now));

    [Fact]
    public void BP002_AC_21_TwoLocksAreAnsweredWithTheLaterEnd()
    {
        var contact = Now.AddHours(24);
        var account = Now.AddMinutes(15);

        Assert.Equal(contact, Assert.IsType<FactorLock.Locked>(FactorLocks.Of(1, contact, account, Now)).RetryAt);
        Assert.Equal(contact, Assert.IsType<FactorLock.Locked>(FactorLocks.Of(1, account, contact, Now)).RetryAt);
    }

    [Theory]
    [InlineData(9, false)]
    [InlineData(10, true)]
    [InlineData(11, true)]
    public void BP002_AC_21_TheTenthFailureWithinADayLocksTheContactForADay(int failuresWithinTheDay, bool locks)
    {
        var lockedUntil = FactorLocks.ContactLockAfter(failuresWithinTheDay, Now);

        Assert.Equal(locks ? Now.AddHours(24) : null, lockedUntil);
    }

    [Fact]
    public void TheTiersAreThoseOfTheDecision()
    {
        Assert.Equal(5, FactorLocks.SessionFailures);
        Assert.Equal(10, FactorLocks.ContactFailures);
        Assert.Equal(TimeSpan.FromHours(24), FactorLocks.ContactWindow);
        Assert.Equal(TimeSpan.FromHours(24), FactorLocks.ContactLockDuration);
        Assert.Equal(100, FactorLocks.AccountFailures);
        Assert.Equal(TimeSpan.FromMinutes(15), FactorLocks.AccountLockDuration);
    }
}
