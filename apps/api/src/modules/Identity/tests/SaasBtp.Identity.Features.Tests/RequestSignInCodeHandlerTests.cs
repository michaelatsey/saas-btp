using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.RequestCode;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// <see cref="RequestSignInCodeHandler"/> against fake ports (#395): the order of the steps, nothing
/// recorded or sent on a refusal, the token accepted before any permit, the host's token given to every
/// step after the permit, and a withdrawal on a definite rejection only.
/// </summary>
public sealed class RequestSignInCodeHandlerTests
{
    private static readonly CancellationToken Request = new CancellationTokenSource().Token;

    private static readonly CancellationToken Host = new CancellationTokenSource().Token;

    [Fact]
    public async Task ASentCodeRunsEveryStepInOrderAndTheStepsAfterThePermitOnTheHostsToken()
    {
        var bench = new SignInCodeBench();

        var answer = await RunAsync(bench);

        Assert.Equal(new SignInCodeAnswer.Sent(SignInCodeBench.Now), answer);
        Assert.Equal(["verify", "accept", "permit", "record", "send"], bench.Calls);
        Assert.Equal([Request, Request], bench.Journal.Take(2).Select(entry => entry.Token));
        Assert.Equal([Host, Host], bench.Journal.Skip(3).Select(entry => entry.Token));
        Assert.Single(bench.Delivery.Sent);
    }

    [Fact]
    public async Task AnUnusableContactIsRefusedBeforeAnythingElse()
    {
        var bench = new SignInCodeBench();

        var acceptance = await bench.Handler.AcceptAsync("not a contact", SignInCodeBench.Token, SignInCodeBench.Client, Request);

        Assert.Same(SignInCodeAnswer.ContactNotUsable.Instance, Assert.IsType<SignInCodeAcceptance.Answered>(acceptance).Answer);
        Assert.Empty(bench.Calls);
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("missing")]
    [InlineData("repeated")]
    public async Task ARefusedTokenTakesNoPermitAndRecordsNothing(string cause)
    {
        var bench = new SignInCodeBench();
        if (cause == "refused")
            bench.Turnstile.Verdict = Ports.TurnstileVerdict.Refused;
        if (cause == "repeated")
            bench.Store.Acceptance = TokenAcceptance.Repeated;

        var acceptance = await bench.Handler.AcceptAsync(
            SignInCodeBench.Phone, cause == "missing" ? null : SignInCodeBench.Token, SignInCodeBench.Client, Request);

        Assert.Same(SignInCodeAnswer.CheckFailed.Instance, Assert.IsType<SignInCodeAcceptance.Answered>(acceptance).Answer);
        Assert.DoesNotContain("permit", bench.Calls);
        Assert.DoesNotContain("record", bench.Calls);
        Assert.Empty(bench.Delivery.Sent);
    }

    [Fact]
    public async Task APerIpRefusalAnswersTheLatestEndOfTheLimitsThatRefuseAndRecordsNothing()
    {
        var bench = new SignInCodeBench();
        bench.Addresses.Permit = new AddressPermit.Refused(SignInCodeBench.Now.AddMinutes(10));
        bench.Store.Refusal = SignInCodeBench.Now.AddMinutes(30);

        var answer = await RunAsync(bench);

        Assert.Equal(new SignInCodeAnswer.TooManyAttempts(1800), answer);
        Assert.Equal(["verify", "accept", "permit", "refusal"], bench.Calls);
        Assert.Empty(bench.Delivery.Sent);
    }

    [Fact]
    public async Task APerIpRefusalAloneAnswersItsOwnEnd()
    {
        var bench = new SignInCodeBench();
        bench.Addresses.Permit = new AddressPermit.Refused(SignInCodeBench.Now.AddMinutes(10));

        Assert.Equal(new SignInCodeAnswer.TooManyAttempts(600), await RunAsync(bench));
    }

    [Fact]
    public async Task AContactOrCeilingRefusalSendsNothing()
    {
        var bench = new SignInCodeBench();
        bench.Store.Recording = new CodeRecording.ContactRefused(SignInCodeBench.Now.AddSeconds(42.2));
        Assert.Equal(new SignInCodeAnswer.TooManyAttempts(43), await RunAsync(bench));

        bench.Store.Recording = new CodeRecording.CeilingReached(SignInCodeBench.Now.AddHours(14));
        Assert.Equal(new SignInCodeAnswer.TooManyAttempts(14 * 3600), await RunAsync(bench));

        Assert.Empty(bench.Delivery.Sent);
        Assert.DoesNotContain("withdraw", bench.Calls);
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("off-list")]
    [InlineData("not-configured")]
    public async Task ADefiniteRejectionWithdrawsTheUnsentCodeOnTheHostsToken(string cause)
    {
        var bench = new SignInCodeBench();
        bench.Delivery.Failure = cause switch
        {
            "refused" => DeliveryErrors.Refused,
            "off-list" => DeliveryErrors.OffDestinationList,
            _ => DeliveryErrors.NotConfigured,
        };

        Assert.Same(SignInCodeAnswer.NotSent.Instance, await RunAsync(bench));

        Assert.Equal(["hash-1"], bench.Store.Withdrawn);
        Assert.Equal(Host, bench.Journal.Single(entry => entry.Call == "withdraw").Token);
    }

    [Fact]
    public async Task AnUnavailableProviderKeepsTheCode()
    {
        var bench = new SignInCodeBench();
        bench.Delivery.Failure = DeliveryErrors.Unavailable;

        Assert.Same(SignInCodeAnswer.NotSent.Instance, await RunAsync(bench));

        Assert.Empty(bench.Store.Withdrawn);
    }

    /// <summary>A send that throws is left as <c>Unavailable</c> (the maintainer's direction on #395): no withdrawal.</summary>
    [Fact]
    public async Task ASendThatThrowsWithdrawsNothing()
    {
        var bench = new SignInCodeBench();
        bench.Delivery.Throws = new InvalidOperationException("adapter defect");

        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(bench));

        Assert.Empty(bench.Store.Withdrawn);
    }

    [Fact]
    public void RetryAfterIsTheLatestEndInWholeSecondsAtLeastOne()
    {
        var now = SignInCodeBench.Now;
        var midnight = new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal(midnight, RetryAfter.Latest(now.AddSeconds(30), null, midnight));
        Assert.Equal(midnight.AddSeconds(50), RetryAfter.Latest(midnight, midnight.AddSeconds(50)));
        Assert.Throws<ArgumentException>(() => RetryAfter.Latest(null, null));
        Assert.Equal(1, RetryAfter.Seconds(now, now));
        Assert.Equal(1, RetryAfter.Seconds(now, now.AddTicks(1)));
        Assert.Equal(2, RetryAfter.Seconds(now, now.AddSeconds(1).AddTicks(1)));
        Assert.Equal(60, RetryAfter.Seconds(now, now.AddSeconds(60)));
    }

    private static async Task<SignInCodeAnswer> RunAsync(SignInCodeBench bench)
    {
        var acceptance = await bench.Handler.AcceptAsync(SignInCodeBench.Phone, SignInCodeBench.Token, SignInCodeBench.Client, Request);
        return await bench.Handler.IssueAsync(Assert.IsType<SignInCodeAcceptance.Accepted>(acceptance), Host);
    }
}
