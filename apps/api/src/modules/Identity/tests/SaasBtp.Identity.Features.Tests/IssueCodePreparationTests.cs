using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Features.Codes.Issue;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// <see cref="IssueCodeHandler.Prepare"/> and <see cref="IssueCodeHandler.Record"/> (#395): a drawn code
/// that repeats a code the challenge still holds is drawn again, once (BP002-AC-15); the check's cost is
/// at most 4 <c>Matches</c> a draw; and a recording instant earlier than the preparing one is refused
/// before anything of the challenge changes.
/// </summary>
public sealed class IssueCodePreparationTests
{
    private const string A = "11111111";
    private const string B = "22222222";
    private const string C = "33333333";

    [Fact]
    public void ADrawnCodeRepeatingTheLiveCodeIsDrawnAgain()
    {
        var bench = new Bench();
        var issuer = Drawing(bench, A, A, B);
        Assert.Equal(A, Sent(issuer.Handle(bench.Challenge)));
        bench.Wait(CodeChallenge.Interval);

        Assert.Equal(B, Sent(issuer.Handle(bench.Challenge)));

        Assert.IsType<VerifyCodeOutcome.Expired>(bench.Enter(A));
        Assert.IsType<VerifyCodeOutcome.Correct>(bench.Enter(B));
    }

    [Fact]
    public void ADrawnCodeRepeatingAReplacedCodeWithinTheHourIsDrawnAgain()
    {
        var bench = new Bench();
        var issuer = Drawing(bench, A, B, A, C);
        issuer.Handle(bench.Challenge);
        bench.Wait(CodeChallenge.Interval);
        issuer.Handle(bench.Challenge);
        bench.Wait(CodeChallenge.Interval);

        Assert.Equal(C, Sent(issuer.Handle(bench.Challenge)));

        Assert.IsType<VerifyCodeOutcome.Expired>(bench.Enter(A));
        Assert.IsType<VerifyCodeOutcome.Correct>(bench.Enter(C));
    }

    /// <summary>
    /// The live code is compared whatever its age (Codex c1 O1 of #395's plan review): the verification
    /// compares the live hash first, so a new code with an old message's digits would make that message
    /// verify again.
    /// </summary>
    [Fact]
    public void ADrawnCodeRepeatingALiveCodeOlderThanTheHourIsDrawnAgain()
    {
        var bench = new Bench();
        var issuer = Drawing(bench, A, A, B);
        issuer.Handle(bench.Challenge);
        bench.Wait(CodeChallenge.RollingHour * 2);

        Assert.Equal(B, Sent(issuer.Handle(bench.Challenge)));

        Assert.IsNotType<VerifyCodeOutcome.Correct>(bench.Enter(A));
        Assert.IsType<VerifyCodeOutcome.Correct>(bench.Enter(B));
    }

    [Fact]
    public void ASecondRepeatThrowsAndChangesNothing()
    {
        var bench = new Bench();
        var issuer = Drawing(bench, A, A, A);
        issuer.Handle(bench.Challenge);
        var live = bench.Challenge.Live;
        bench.Wait(CodeChallenge.Interval);

        Assert.Throws<InvalidOperationException>(() => issuer.Handle(bench.Challenge));

        Assert.Equal(live, bench.Challenge.Live);
        Assert.Empty(bench.Challenge.Replaced);
    }

    /// <summary>
    /// The redraw check's cost (#395's Scope; the plan's step 6.2): a request passes the limits with at most
    /// 4 codes in the hour, so a draw is checked with at most 4 <c>Matches</c>; with its one hash, a
    /// request costs at most 5 hasher operations, or 9 with the one redraw.
    /// </summary>
    [Fact]
    public void ADrawIsCheckedWithAtMostFourMatches()
    {
        var bench = new Bench();
        var hasher = new CountingHasher(bench.Hasher);
        var codes = new[] { "10000001", "10000002", "10000003", "10000004" };
        var issuer = Drawing(bench, hasher, [.. codes, "10000005", "10000004", "10000006"]);
        foreach (var _ in codes)
        {
            issuer.Handle(bench.Challenge);
            bench.Wait(CodeChallenge.Interval);
        }

        hasher.Reset();
        issuer.Handle(bench.Challenge);
        Assert.Equal((4, 1), (hasher.MatchesCalls, hasher.HashCalls));

        bench.Wait(CodeChallenge.Interval);
        hasher.Reset();
        Assert.IsType<IssueCodeOutcome.HourlyLimit>(issuer.Handle(bench.Challenge));
        Assert.Equal((0, 0), (hasher.MatchesCalls, hasher.HashCalls));
    }

    [Fact]
    public void ARedrawCostsAtMostNineOperations()
    {
        var bench = new Bench();
        var hasher = new CountingHasher(bench.Hasher);
        var codes = new[] { "10000001", "10000002", "10000003", "10000004" };
        var issuer = Drawing(bench, hasher, [.. codes, "10000004", "10000005"]);
        foreach (var _ in codes)
        {
            issuer.Handle(bench.Challenge);
            bench.Wait(CodeChallenge.Interval);
        }

        hasher.Reset();
        Assert.Equal("10000005", Sent(issuer.Handle(bench.Challenge)));
        Assert.Equal((8, 1), (hasher.MatchesCalls, hasher.HashCalls));
    }

    [Fact]
    public void ACodeIsRecordedAtTheRecordingInstant()
    {
        var bench = new Bench();
        var issuer = Drawing(bench, A);
        var preparation = Assert.IsType<CodePreparation.Prepared>(issuer.Prepare(bench.Challenge, Bench.Start));

        var sent = IssueCodeHandler.Record(bench.Challenge, preparation, Bench.Start, Bench.Start.AddMinutes(5));

        Assert.Equal(A, sent.Code.Value);
        Assert.Equal(Bench.Start.AddMinutes(5), bench.Challenge.Live?.SentAt);
    }

    /// <summary>
    /// The clock stepping back between preparing and recording (attempt 5 F1 of #270's plan review): refused
    /// before <see cref="CodeChallenge.Issue"/>, whatever the contact's rules would say at the earlier
    /// instant, so that nothing of the challenge changes and the caller's unit of work rolls back.
    /// </summary>
    [Fact]
    public void ARecordingInstantEarlierThanThePreparingOneIsRefused()
    {
        var bench = new Bench();
        var issuer = Drawing(bench, A);
        var preparation = Assert.IsType<CodePreparation.Prepared>(issuer.Prepare(bench.Challenge, Bench.Start));

        Assert.Throws<InvalidOperationException>(() =>
            IssueCodeHandler.Record(bench.Challenge, preparation, Bench.Start, Bench.Start.AddTicks(-10)));

        Assert.Null(bench.Challenge.Live);
    }

    [Fact]
    public void ARefusalPreparesNothing()
    {
        var bench = new Bench();
        var issuer = Drawing(bench, A, B);
        issuer.Handle(bench.Challenge);

        var preparation = Assert.IsType<CodePreparation.Refused>(issuer.Prepare(bench.Challenge, Bench.Start.AddSeconds(1)));

        Assert.Equal(new IssueCodeOutcome.Interval(Bench.Start + CodeChallenge.Interval), preparation.Outcome);
    }

    private static IssueCodeHandler Drawing(Bench bench, params string[] draws) => Drawing(bench, bench.Hasher, draws);

    private static IssueCodeHandler Drawing(Bench bench, ICodeHasher hasher, params string[] draws)
    {
        var next = new Queue<string>(draws);
        return new IssueCodeHandler(bench.Clock, hasher)
        {
            Draw = () => SignInCode.TryParse(next.Dequeue(), out var code) ? code : throw new InvalidOperationException("Not a code."),
        };
    }

    private static string Sent(IssueCodeOutcome outcome) => Assert.IsType<IssueCodeOutcome.Sent>(outcome).Code.Value;

    /// <summary>The hasher it wraps, counting each operation.</summary>
    private sealed class CountingHasher(ICodeHasher inner) : ICodeHasher
    {
        public int HashCalls { get; private set; }

        public int MatchesCalls { get; private set; }

        public void Reset() => (HashCalls, MatchesCalls) = (0, 0);

        public string Hash(string code)
        {
            HashCalls++;
            return inner.Hash(code);
        }

        public bool Matches(string hash, string code)
        {
            MatchesCalls++;
            return inner.Matches(hash, code);
        }
    }
}
