using System.Net;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Adapters.Scheduling;
using SaasBtp.Identity.Adapters.SignIn;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;
using static SaasBtp.Identity.Adapters.IntegrationTests.SignIn.SignInRows;

namespace SaasBtp.Identity.Adapters.IntegrationTests.SignIn;

/// <summary>
/// The code exchange and the revocation of an authorization whose code is never exchanged (ADR-ARCH-059
/// decisions 4 and 14, contract.md §3.1 and §5), through OpenIddict's token endpoint and the scheduler's
/// own job, on one test clock.
/// </summary>
[Collection(AuthorizationCodes.Name)]
public sealed class CodeExchangeTests(IdentityDatabase database)
{
    private const string Revocation = nameof(UnredeemedAuthorizationRevocation);

    /// <summary>OpenIddict's default, kept (ADR-ARCH-059 decision 4).</summary>
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);

    /// <summary>The first instant a code is expired at: OpenIddict still exchanges it at the end of its lifetime.</summary>
    private static readonly TimeSpan Expired = CodeLifetime + TimeSpan.FromMicroseconds(1);

    [Fact]
    public async Task ACodeIsExchangedOnceForTheSessionsTokens()
    {
        await using var server = await SignInServer.StartAsync(database);
        var (signedIn, session) = await SignInAsync(server);

        var tokens = await server.ExchangeAsync(signedIn.Code, signedIn.Verifier);

        Assert.Equal(HttpStatusCode.OK, tokens.Status);
        Assert.NotEmpty(tokens.RefreshToken);
        Assert.Equal(2, (await IssuedTokensAsync(database, session)).Count);
        (await server.ExchangeAsync(signedIn.Code, signedIn.Verifier)).AssertRefused("invalid_grant");
        Assert.Equal(2, (await IssuedTokensAsync(database, session)).Count);
        Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(database, session));
    }

    [Theory]
    [InlineData("no verifier", "invalid_request")]
    [InlineData("wrong verifier", "invalid_grant")]
    [InlineData("expired code", "invalid_grant")]
    [InlineData("ended session", "invalid_grant")]
    [InlineData("deleted account", "invalid_grant")]
    public async Task AnExchangeIsRefusedInOAuthsFormat(string cause, string error)
    {
        await using var server = await SignInServer.StartAsync(database);
        var contact = NewEmail();
        var account = await SeedAsync(database, contact);
        var signedIn = await server.SignInAsync(contact);
        var session = await SessionAsync(database, contact);
        var verifier = cause switch
        {
            "no verifier" => null,
            "wrong verifier" => new string('a', 43),
            _ => signedIn.Verifier,
        };
        switch (cause)
        {
            case "expired code":
                server.Clock.Advance(Expired);
                break;
            case "ended session":
                await IdentityDatabase.ExecuteAsync(database.Identity, "update identity.authorizations set status = 'revoked' where id = @id", ("id", session));
                break;
            case "deleted account":
                await IdentityDatabase.ExecuteAsync(database.Identity, "delete from identity.accounts where id = @id", ("id", account));
                break;
        }

        (await server.ExchangeAsync(signedIn.Code, verifier)).AssertRefused(error);

        Assert.Empty(await IssuedTokensAsync(database, session));
    }

    /// <summary>
    /// Two exchanges of one code, both past OpenIddict's validation before either redeems it: one answers
    /// tokens, and the other ends their session (ADR-ARCH-061 decision 7).
    /// </summary>
    [Fact]
    public async Task TwoExchangesAtOnceRedeemTheCodeOnce()
    {
        var gate = new StatementGate();
        await using var server = await SignInServer.StartAsync(database, gate.AddTo);
        var (signedIn, session) = await SignInAsync(server);
        // Each holds the statement of one exchange: the first takes the first, so the second meets the other.
        Pause[] redemptions = [gate.PauseBefore(Markers.UpdatesTokens), gate.PauseBefore(Markers.UpdatesTokens)];

        Task<TokenAnswer>[] exchanges =
        [
            server.ExchangeAsync(signedIn.Code, signedIn.Verifier),
            server.ExchangeAsync(signedIn.Code, signedIn.Verifier),
        ];
        await redemptions[0].Reached;
        await redemptions[1].Reached;
        redemptions[0].Release();
        redemptions[1].Release();
        var answers = await Task.WhenAll(exchanges).WaitAsync(Patience, TestContext.Current.CancellationToken);

        var tokens = Assert.Single(answers, answer => answer.Status == HttpStatusCode.OK);
        Assert.Equal(session.ToString(), tokens.ReadAccessToken().GetClaim("sid").Value);
        Assert.NotEmpty(tokens.RefreshToken);
        Assert.Single(answers, answer => answer.Status != HttpStatusCode.OK).AssertRefused("invalid_grant");
        Assert.Equal(2, (await IssuedTokensAsync(database, session)).Count);
        Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(database, session));
    }

    [Fact]
    public async Task AnUnexchangedAuthorizationIsRevokedOnceItsCodeExpiredAndNotBefore()
    {
        await using var server = await SignInServer.StartAsync(database);
        await using var scheduler = Module(database.Identity, server.Clock);
        var contact = NewEmail();
        var account = await SeedAsync(database, contact);
        await server.SignInAsync(contact);
        var session = await SessionAsync(database, contact);
        Assert.Empty(await IssuedTokensAsync(database, session));

        server.Clock.Advance(CodeLifetime);
        await RunJobAsync(scheduler, Revocation);
        Assert.Equal("valid", await Rows.AuthorizationStatusAsync(database, session));

        server.Clock.Advance(TimeSpan.FromMicroseconds(1));
        await RunJobAsync(scheduler, Revocation);

        Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(database, session));
        Assert.Equal(
            ["false"],
            await database.ReadAsSuperuserAsync(
                "select (select identity.session_is_active(@session) from set_config('app.user_id', @subject, false))::text",
                ("session", session), ("subject", account.ToString())));
    }

    [Fact]
    public async Task AnExchangedSessionIsKeptWhenItsCodesTimeIsPast()
    {
        await using var server = await SignInServer.StartAsync(database);
        await using var scheduler = Module(database.Identity, server.Clock);
        var (signedIn, session) = await SignInAsync(server);
        await server.ExchangeAsync(signedIn.Code, signedIn.Verifier);

        server.Clock.Advance(Expired);
        await RunJobAsync(scheduler, Revocation);

        Assert.Equal("valid", await Rows.AuthorizationStatusAsync(database, session));
    }

    /// <summary>One authorization a transaction, each locked before it is revoked (ADR-ARCH-059 decision 4).</summary>
    [Fact]
    public async Task EachAuthorizationIsRevokedInAUnitOfWorkOfItsOwn()
    {
        var gate = new StatementGate();
        await using var server = await SignInServer.StartAsync(database);
        await using var scheduler = Module(database.Identity, server.Clock, configure: gate.AddTo);
        await RunJobAsync(scheduler, Revocation);
        Guid[] sessions = [(await SignInAsync(server)).Session, (await SignInAsync(server)).Session, (await SignInAsync(server)).Session];
        server.Clock.Advance(Expired);
        var second = gate.PauseBefore(Markers.UpdatesAuthorizations, occurrence: 2);

        var job = RunJobAsync(scheduler, Revocation);
        await second.Reached;
        // Another connection reads the first revocation committed while the second has not been sent.
        string[] oneCommitted = ["revoked", "valid", "valid"];
        Assert.Equal(oneCommitted, (await StatusesAsync(sessions)).Order(StringComparer.Ordinal));
        second.Release();
        await job;

        Assert.All(await StatusesAsync(sessions), status => Assert.Equal("revoked", status));
        Assert.DoesNotContain(gate.Statements, statement => Markers.UpdatesTokens(statement.Text));
    }

    /// <summary>
    /// The exchange first: it started while the code was valid, and holds the authorization when the code's
    /// time passes. The job waits on it, reads again, and revokes nothing.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_059_Decision14_AnExchangeThatHoldsTheAuthorizationFirstKeepsItsSession()
    {
        await using var server = await SignInServer.StartAsync(database);
        var jobs = Rows.Named(database, "revocation-job");
        await using var scheduler = Module(jobs, server.Clock);
        var (signedIn, session) = await SignInAsync(server);
        await RunJobAsync(scheduler, Revocation);
        var (reached, release) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        server.BeforeCommit = async _ =>
        {
            reached.SetResult();
            await release.Task;
        };

        var exchange = server.ExchangeAsync(signedIn.Code, signedIn.Verifier);
        await reached.Task.WaitAsync(Patience, TestContext.Current.CancellationToken);
        server.Clock.Advance(Expired);
        var job = RunJobAsync(scheduler, Revocation);
        await Rows.WaitingOnALockAsync(database, Rows.ApplicationName(jobs));
        release.SetResult();

        var tokens = await exchange;
        await job;
        Assert.Equal(HttpStatusCode.OK, tokens.Status);
        Assert.Equal("valid", await Rows.AuthorizationStatusAsync(database, session));
        Assert.Equal(2, (await IssuedTokensAsync(database, session)).Count);
    }

    /// <summary>
    /// The job first: the exchange, started while the code was valid, has redeemed it when the job takes the
    /// authorization. It waits, then finds the session revoked: refused by the module's own check, since
    /// OpenIddict's validation had passed.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_059_Decision14_ARevocationThatHoldsTheAuthorizationFirstRefusesTheExchange()
    {
        var (exchangeGate, jobGate) = (new StatementGate(), new StatementGate());
        await using var server = await SignInServer.StartAsync(database, exchangeGate.AddTo);
        await using var scheduler = Module(database.Identity, server.Clock, configure: jobGate.AddTo);
        var (signedIn, session) = await SignInAsync(server);
        await RunJobAsync(scheduler, Revocation);
        var check = exchangeGate.PauseBefore("-- saasbtp: check the session of a token request");
        var revocation = jobGate.PauseBefore(Markers.UpdatesAuthorizations);

        var exchange = server.ExchangeAsync(signedIn.Code, signedIn.Verifier);
        await check.Reached;
        Assert.Contains(exchangeGate.Statements, statement => Markers.UpdatesTokens(statement.Text));
        server.Clock.Advance(Expired);
        var job = RunJobAsync(scheduler, Revocation);
        await revocation.Reached;
        check.Release();
        await Rows.WaitingOnALockAsync(database, server.ApplicationName);
        revocation.Release();

        await job;
        var refused = await exchange;
        refused.AssertRefused("invalid_grant");
        Assert.Equal(SessionCheck.CodeRefusal, refused.Description);
        Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(database, session));
        Assert.Empty(await IssuedTokensAsync(database, session));
    }

    private async Task<List<string?>> StatusesAsync(Guid[] sessions)
    {
        var statuses = new List<string?>();
        foreach (var session in sessions)
            statuses.Add(await Rows.AuthorizationStatusAsync(database, session));
        return statuses;
    }

    private async Task<(AuthorizationAnswer Answer, Guid Session)> SignInAsync(SignInServer server)
    {
        var contact = NewEmail();
        await SeedAsync(database, contact);
        var signedIn = await server.SignInAsync(contact);
        return (signedIn, await SessionAsync(database, contact));
    }
}
