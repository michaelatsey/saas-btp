using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// <see cref="CodeChallenge.Restore"/>, the rebuilding of a stored challenge (#394): it keeps every
/// field as stored, behaves as the challenge it was taken from, and refuses state the challenge never
/// holds.
/// </summary>
public sealed class CodeChallengeRestoreTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 7, 9, 30, 0, TimeSpan.Zero);

    private static readonly Contact P1 = Readers.InProduction().Read("+225 07 47 31 84 32").Value;

    [Fact]
    public void RestoreKeepsEveryFieldAsStored()
    {
        var id = CodeChallengeId.New(At);
        var live = new LiveCode("live-hash", At.AddMinutes(2), Used: true);
        ReplacedCode[] replaced = [new("first-hash", At), new("second-hash", At.AddMinutes(1))];

        var restored = CodeChallenge.Restore(id, P1, live, replaced, 12, At.AddMinutes(30));

        Assert.Equal(id, restored.Id);
        Assert.Equal(P1, restored.Contact);
        Assert.Equal(live, restored.Live);
        Assert.Equal(replaced, restored.Replaced);
        Assert.Equal(12, restored.ConsecutiveFailures);
        Assert.Equal(At.AddMinutes(30), restored.LockedUntil);
    }

    /// <summary>
    /// A challenge rebuilt from another's state answers as that one does: its replaced code is expired,
    /// its live code correct, any other code wrong and counted.
    /// </summary>
    [Fact]
    public void ARestoredChallengeAnswersAsTheOneItWasTakenFrom()
    {
        var original = CodeChallenge.Open(P1, At);
        original.Issue("first", At);
        original.Issue("second", At + CodeChallenge.Interval);

        var restored = CodeChallenge.Restore(
            original.Id, original.Contact, original.Live, original.Replaced, original.ConsecutiveFailures, original.LockedUntil);
        var now = At + CodeChallenge.Interval + TimeSpan.FromSeconds(1);

        Assert.Equal(CodeCheck.Expired, restored.Verify(hash => hash == "first", now).Check);
        Assert.Equal(CodeCheck.Correct, restored.Verify(hash => hash == "second", now).Check);
        Assert.Equal(CodeCheck.Wrong, restored.Verify(_ => false, now).Check);
        Assert.Equal(1, restored.ConsecutiveFailures);
    }

    /// <summary>A replaced code older than the rolling hour is kept by the rebuild, and dropped by the next operation.</summary>
    [Fact]
    public void RestoreDropsNoHashAndTheNextOperationDropsTheOldOnes()
    {
        var restored = CodeChallenge.Restore(
            CodeChallengeId.New(At), P1, new LiveCode("live", At.AddMinutes(70), Used: false), [new ReplacedCode("old", At)], 0, null);

        Assert.Single(restored.Replaced);
        Assert.Equal(CodeCheck.Wrong, restored.Verify(hash => hash == "old", At.AddMinutes(71)).Check);
        Assert.Empty(restored.Replaced);
    }

    [Fact]
    public void RestoreRefusesANegativeFailureCount()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            CodeChallenge.Restore(CodeChallengeId.New(At), P1, null, [], -1, null));

        Assert.DoesNotContain(P1.Value, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RestoreRefusesReplacedCodesNotOldestFirst()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => CodeChallenge.Restore(
            CodeChallengeId.New(At), P1, new LiveCode("live", At.AddMinutes(3), Used: false),
            [new ReplacedCode("secret-later", At.AddMinutes(2)), new ReplacedCode("secret-earlier", At.AddMinutes(1))], 0, null));

        Assert.DoesNotContain("secret", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RestoreRefusesReplacedCodesWithoutALiveCode()
    {
        Assert.Throws<InvalidOperationException>(() =>
            CodeChallenge.Restore(CodeChallengeId.New(At), P1, null, [new ReplacedCode("replaced", At)], 0, null));
    }
}
