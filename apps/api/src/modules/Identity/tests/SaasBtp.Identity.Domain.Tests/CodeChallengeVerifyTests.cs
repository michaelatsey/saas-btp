using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// <see cref="CodeChallenge.VerifyKeepingReplaced"/>, the addition of a contact's verification, writes only
/// the failure count and the lock (#276, "nothing else written"): a replaced code that left the rolling hour
/// is ignored when compared, answered wrong and counted, but its hash is not dropped;
/// <see cref="CodeChallenge.Issue"/> and <see cref="CodeChallenge.Use"/> drop it, and the sign-in's
/// <see cref="CodeChallenge.Verify"/> drops it as before.
/// </summary>
public sealed class CodeChallengeVerifyTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);

    private static readonly Contact E1 = Readers.InProduction().Read("awa@example.com").Value;

    [Fact]
    public void AReplacedCodeOlderThanTheHourIsAnsweredWrongAndCountedAndItsHashKept()
    {
        var challenge = TwoCodes();
        var later = At + CodeChallenge.RollingHour;

        var verification = challenge.VerifyKeepingReplaced(hash => hash == "first", later);

        Assert.Equal(CodeCheck.Wrong, verification.Check);
        Assert.Equal(1, challenge.ConsecutiveFailures);
        Assert.Equal([new ReplacedCode("first", At)], challenge.Replaced);
    }

    [Fact]
    public void ACorrectCodeKeepsTheReplacedHashesOlderThanTheHour()
    {
        var challenge = TwoCodes();

        Assert.Equal(CodeCheck.Correct, challenge.VerifyKeepingReplaced(hash => hash == "second", At + CodeChallenge.RollingHour).Check);

        Assert.Single(challenge.Replaced);
    }

    [Fact]
    public void AReplacedCodeWithinTheHourIsStillAnsweredExpired()
    {
        var challenge = TwoCodes();

        Assert.Equal(CodeCheck.Expired, challenge.VerifyKeepingReplaced(hash => hash == "first", At.AddMinutes(30)).Check);
        Assert.Equal(0, challenge.ConsecutiveFailures);
    }

    [Fact]
    public void UseStillDropsTheReplacedCodesOlderThanTheHour()
    {
        var challenge = TwoCodes();
        var later = At + CodeChallenge.RollingHour;
        var second = At + TimeSpan.FromMinutes(55);
        challenge.VerifyKeepingReplaced(hash => hash == "second", later);

        challenge.Use(second.AddMinutes(5));

        Assert.Empty(challenge.Replaced);
    }

    [Fact]
    public void TheSignInsVerificationStillDropsTheReplacedCodesOlderThanTheHour()
    {
        var challenge = TwoCodes();

        Assert.Equal(CodeCheck.Wrong, challenge.Verify(hash => hash == "first", At + CodeChallenge.RollingHour).Check);

        Assert.Equal(1, challenge.ConsecutiveFailures);
        Assert.Empty(challenge.Replaced);
    }

    /// <summary>A code at 08:00 replaced by another at 08:55.</summary>
    private static CodeChallenge TwoCodes()
    {
        var challenge = CodeChallenge.Open(E1, At);
        challenge.Issue("first", At);
        challenge.Issue("second", At + TimeSpan.FromMinutes(55));
        return challenge;
    }
}
