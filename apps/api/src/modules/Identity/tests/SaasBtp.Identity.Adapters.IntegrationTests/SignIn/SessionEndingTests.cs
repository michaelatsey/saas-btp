using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Features.Means.Read;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.Sessions.EndCurrent;
using SaasBtp.Identity.Features.Sessions.EndOthers;
using SaasBtp.Identity.Features.SignedIn;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;
using static SaasBtp.Identity.Adapters.IntegrationTests.SignIn.SignInRows;

namespace SaasBtp.Identity.Adapters.IntegrationTests.SignIn;

/// <summary>
/// The units of work of the signed-in operations as the module delivers them (#274), their handlers resolved
/// from the module with a caller the test names: the statements that lock, in order (ADR-ARCH-057 decisions 4
/// and 5, ADR-ARCH-061 decisions 2 and 5), and the two endings against a redeemed token or code presented again
/// at the same time (#357).
/// </summary>
[Collection(AuthorizationCodes.Name)]
public sealed class SessionEndingTests(IdentityDatabase database)
{
    private const string SessionRevocation = "-- saasbtp: revoke authorizations from a session";

    private const string ReuseRevocation = "-- saasbtp: revoke valid authorizations by identifiers";

    private const string ExchangeCheck = "-- saasbtp: check the session of a token request";

    public enum Ending
    {
        SignOut,
        Others,
    }

    /// <summary>
    /// The account <c>for update</c> (e), the tokens of every ended session in one statement (f), then the
    /// ended sessions and the caller's in one statement <c>for update</c> (g), which is the caller's re-read:
    /// no <c>for share</c> before it, hence no lock upgraded.
    /// </summary>
    [Theory]
    [InlineData(Ending.SignOut)]
    [InlineData(Ending.Others)]
    public async Task ADR_ARCH_061_Decision2_AnEndingLocksTheAccountThenTheTokensThenTheSessionsOnceEach(Ending ending)
    {
        var gate = new StatementGate();
        var caller = new NamedCaller();
        await using var module = Module(database.Identity, TimeProvider.System, configure: caller.AddTo(gate));
        var (account, sessions) = await SessionsAsync(3);
        caller.Person = new SignedInPerson(new AccountId(account), sessions[1]);

        Assert.True(await EndAsync(module, ending));

        var locks = gate.Statements.Where(IsLock).ToList();
        Assert.Equal(3, locks.Count);
        Assert.Contains("from identity.accounts where id = ", locks[0].Text, StringComparison.Ordinal);
        Assert.Contains("for update", locks[0].Text, StringComparison.Ordinal);
        Assert.StartsWith("-- saasbtp: revoke tokens by authorizations", locks[1].Text, StringComparison.Ordinal);
        Assert.StartsWith(SessionRevocation, locks[2].Text, StringComparison.Ordinal);
        Assert.Contains("order by a.id\nfor update of a", locks[2].Text, StringComparison.Ordinal);
        Assert.Single(gate.Statements.Select(statement => statement.Transaction).Distinct());
        foreach (var session in sessions)
        {
            var expected = session == sessions[1] == (ending is Ending.SignOut) ? "revoked" : "valid";
            Assert.Equal(expected, await Rows.AuthorizationStatusAsync(database, session));
            Assert.All(await TokensAsync(database, session), token => Assert.EndsWith($"|{expected}", token, StringComparison.Ordinal));
        }
    }

    /// <summary>The account <c>for share</c> (e), the operation's read, then the session <c>for share</c> (g), last.</summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision4_AReadHoldsTheAccountThenReadsTheSessionAgainLast()
    {
        var gate = new StatementGate();
        var caller = new NamedCaller();
        await using var module = Module(database.Identity, TimeProvider.System, configure: caller.AddTo(gate));
        var (account, sessions) = await SessionsAsync(1);
        caller.Person = new SignedInPerson(new AccountId(account), sessions[0]);
        await using var scope = module.Scope();

        Assert.Equal(account, (await scope.ServiceProvider.GetRequiredService<ReadMeansHandler>().HandleAsync(TestContext.Current.CancellationToken))?.Account.Id.Value);

        var locks = gate.Statements.Where(IsLock).ToList();
        Assert.Equal(2, locks.Count);
        Assert.Contains("from identity.accounts where id = ", locks[0].Text, StringComparison.Ordinal);
        Assert.StartsWith("-- saasbtp: hold the session of a signed-in person", locks[1].Text, StringComparison.Ordinal);
        Assert.All(locks, statement => Assert.Contains("for share", statement.Text, StringComparison.Ordinal));
        Assert.Same(locks[1], gate.Statements[^1]);
        Assert.Single(gate.Statements.Select(statement => statement.Transaction).Distinct());
    }

    /// <summary>A caller whose session has ended, or whose session is another account's, ends nothing: the tokens are rolled back.</summary>
    [Theory]
    [InlineData(Ending.SignOut, true)]
    [InlineData(Ending.SignOut, false)]
    [InlineData(Ending.Others, true)]
    [InlineData(Ending.Others, false)]
    public async Task ADR_ARCH_057_Decision4_ACallerWithoutAnActiveSessionEndsNothing(Ending ending, bool ended)
    {
        var caller = new NamedCaller();
        await using var module = Module(database.Identity, TimeProvider.System, configure: caller.AddTo(null));
        var (account, sessions) = await SessionsAsync(2);
        var (_, foreign) = await SessionsAsync(1);
        if (ended)
            await IdentityDatabase.ExecuteAsync(database.Identity, "update identity.authorizations set status = 'revoked' where id = @id", ("id", sessions[0]));
        caller.Person = new SignedInPerson(new AccountId(account), ended ? sessions[0] : foreign[0]);

        Assert.False(await EndAsync(module, ending));

        Assert.Equal("valid", await Rows.AuthorizationStatusAsync(database, sessions[1]));
        Assert.Equal("valid", await Rows.AuthorizationStatusAsync(database, foreign[0]));
        foreach (var session in new[] { sessions[0], sessions[1], foreign[0] })
            Assert.All(await TokensAsync(database, session), token => Assert.EndsWith("|valid", token, StringComparison.Ordinal));
    }

    /// <summary>
    /// The re-read under the lock counts the 30 days too (ADR-ARCH-044 decision 4): at their end, a request
    /// already past the host's check reads nothing and ends nothing.
    /// </summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public async Task ADR_ARCH_044_Decision4_TheReadUnderTheLockRefusesASessionPastItsThirtyDays(int secondsLeft, bool active)
    {
        var caller = new NamedCaller();
        var signedInAt = NowToTheMicrosecond();
        var (account, sessions) = await SessionsAsync(2, signedInAt);
        await using var module = Module(
            database.Identity,
            new Microsoft.Extensions.Time.Testing.FakeTimeProvider(signedInAt + TimeSpan.FromDays(30) - TimeSpan.FromSeconds(secondsLeft)),
            configure: services =>
            {
                caller.AddTo(null)(services);
                services.Configure<OpenIddict.Server.OpenIddictServerOptions>(server => server.RefreshTokenLifetime = TimeSpan.FromDays(30));
            });
        caller.Person = new SignedInPerson(new AccountId(account), sessions[0]);
        await using (var scope = module.Scope())
        {
            var means = await scope.ServiceProvider.GetRequiredService<ReadMeansHandler>().HandleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(active, means is not null);
        }

        Assert.Equal(active, await EndAsync(module, Ending.Others));
        Assert.Equal(active, await EndAsync(module, Ending.SignOut));

        foreach (var session in sessions)
            Assert.Equal(active ? "revoked" : "valid", await Rows.AuthorizationStatusAsync(database, session));
    }

    /// <summary>
    /// A refresh token reused beyond the leeway, or a code replayed, while its session signs out, or while
    /// another session ends every other: whichever takes the tokens first, the other waits for it, neither
    /// deadlocks, the token or code is refused and its session is ended.
    /// </summary>
    [Theory]
    [InlineData(Ending.SignOut, true, false)]
    [InlineData(Ending.SignOut, false, false)]
    [InlineData(Ending.Others, true, false)]
    [InlineData(Ending.Others, false, false)]
    [InlineData(Ending.SignOut, true, true)]
    [InlineData(Ending.SignOut, false, true)]
    [InlineData(Ending.Others, true, true)]
    [InlineData(Ending.Others, false, true)]
    public async Task ADR_ARCH_061_Decision2_AReuseOrAReplayAndADeliveredEndingBothEndWithoutADeadlock(Ending ending, bool reuseFirst, bool replay)
    {
        var serverGate = new StatementGate();
        var endingGate = new StatementGate();
        var caller = new NamedCaller();
        await using var server = await SignInServer.StartAsync(database, serverGate.AddTo);
        using var pool = new NamedPool(database, "delivered-ending");
        await using var module = Module(pool.ConnectionString, server.Clock, configure: caller.AddTo(endingGate));
        var contact = NewEmail();
        var account = await SeedAsync(database, contact);
        var other = await SessionOfAsync(server, contact);
        server.Clock.Advance(TimeSpan.FromMinutes(2));
        var reused = await SessionOfAsync(server, contact);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await server.RefreshAsync(reused.RefreshToken)).Status);
        server.Clock.Advance(TimeSpan.FromSeconds(30));
        caller.Person = new SignedInPerson(new AccountId(account), ending is Ending.SignOut ? reused.Session : other.Session);

        Task<TokenAnswer> reuse;
        Task<bool> ended;
        if (reuseFirst)
        {
            var pause = serverGate.PauseBefore(ReuseRevocation);
            reuse = PresentAgainAsync();
            await pause.Reached;
            ended = EndAsync(module, ending);
            await Rows.WaitingOnALockAsync(database, pool.ApplicationName);
            pause.Release();
        }
        else
        {
            var pause = endingGate.PauseBefore(SessionRevocation);
            ended = EndAsync(module, ending);
            await pause.Reached;
            reuse = PresentAgainAsync();
            await Rows.WaitingOnALockAsync(database, server.ApplicationName);
            pause.Release();
        }

        // A sign-out that waited for the reuse finds its own session ended by it.
        Assert.Equal(!(reuseFirst && ending is Ending.SignOut), await ended.WaitAsync(Patience, TestContext.Current.CancellationToken));
        (await reuse.WaitAsync(Patience, TestContext.Current.CancellationToken)).AssertRefused("invalid_grant");
        Assert.Empty(serverGate.Failed);
        Assert.Empty(endingGate.Failed);
        Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(database, reused.Session));
        Assert.Equal("valid", await Rows.AuthorizationStatusAsync(database, other.Session));
        Assert.All(await TokensAsync(database, reused.Session), token => Assert.EndsWith("|revoked", token, StringComparison.Ordinal));

        Task<TokenAnswer> PresentAgainAsync() =>
            replay ? server.ExchangeAsync(reused.Code, reused.Verifier) : server.RefreshAsync(reused.RefreshToken);
    }

    /// <summary>
    /// ADR-ARCH-059 decision 14, "Lock order": the exchange of a code while another session of the account ends every other,
    /// the code's among them (#289). The exchange first, its code redeemed (f) and its session not held yet (g): the ending
    /// waits, the tokens are answered, then their session is ended. The ending first, the tokens revoked (f) and the sessions
    /// not held yet (g): the exchange waits, then is refused with no token issued. Neither deadlocks.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADR_ARCH_059_Decision14_ACodeExchangeAndADeliveredEndingBothEndWithoutADeadlock(bool exchangeFirst)
    {
        var serverGate = new StatementGate();
        var endingGate = new StatementGate();
        var caller = new NamedCaller();
        await using var server = await SignInServer.StartAsync(database, serverGate.AddTo);
        using var pool = new NamedPool(database, "ending-meets-exchange");
        await using var module = Module(pool.ConnectionString, server.Clock, configure: caller.AddTo(endingGate));
        var contact = NewEmail();
        var account = await SeedAsync(database, contact);
        var staying = await SessionOfAsync(server, contact);
        server.Clock.Advance(TimeSpan.FromMinutes(2));
        var signedIn = await server.SignInAsync(contact);
        var session = Guid.Parse(Assert.Single(
            await SignInRows.SessionsAsync(database, contact), row => !row.StartsWith(staying.Session.ToString(), StringComparison.Ordinal)).Split('|')[0]);
        caller.Person = new SignedInPerson(new AccountId(account), staying.Session);

        Task<TokenAnswer> exchange;
        Task<bool> ended;
        if (exchangeFirst)
        {
            var before = serverGate.Statements.Count;
            var pause = serverGate.PauseBefore(ExchangeCheck);
            exchange = server.ExchangeAsync(signedIn.Code, signedIn.Verifier);
            await pause.Reached;
            Assert.Contains(serverGate.Statements.Skip(before), statement => Markers.UpdatesTokens(statement.Text));
            ended = EndAsync(module, Ending.Others);
            await Rows.WaitingOnALockAsync(database, pool.ApplicationName);
            pause.Release();
        }
        else
        {
            var pause = endingGate.PauseBefore(SessionRevocation);
            ended = EndAsync(module, Ending.Others);
            await pause.Reached;
            exchange = server.ExchangeAsync(signedIn.Code, signedIn.Verifier);
            await Rows.WaitingOnALockAsync(database, server.ApplicationName);
            pause.Release();
        }

        Assert.True(await ended.WaitAsync(Patience, TestContext.Current.CancellationToken));
        var answer = await exchange.WaitAsync(Patience, TestContext.Current.CancellationToken);
        Assert.Empty(serverGate.Failed);
        Assert.Empty(endingGate.Failed);
        Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(database, session));
        Assert.Equal("valid", await Rows.AuthorizationStatusAsync(database, staying.Session));
        if (exchangeFirst)
        {
            Assert.Equal(System.Net.HttpStatusCode.OK, answer.Status);
            (await server.RefreshAsync(answer.RefreshToken)).AssertRefused("invalid_grant");
        }
        else
        {
            answer.AssertRefused("invalid_grant");
            Assert.Empty(await IssuedTokensAsync(database, session));
        }
    }

    /// <summary>
    /// The second unit of work of a reuse whose own did not commit (ADR-ARCH-061 decision 8) locks the one
    /// authorization only: it and an ending wait for each other on that row, neither deadlocks, and the
    /// session is ended.
    /// </summary>
    [Theory]
    [InlineData(Ending.SignOut, true)]
    [InlineData(Ending.SignOut, false)]
    [InlineData(Ending.Others, true)]
    [InlineData(Ending.Others, false)]
    public async Task ADR_ARCH_061_Decision8_AnEndingAfterAFailureAndADeliveredEndingBothEndWithoutADeadlock(Ending ending, bool failureFirst)
    {
        var failureGate = new StatementGate();
        var endingGate = new StatementGate();
        var caller = new NamedCaller();
        using var failurePool = new NamedPool(database, "after-failure");
        using var endingPool = new NamedPool(database, "ending-meets-failure");
        await using var failing = Module(failurePool.ConnectionString, TimeProvider.System, configure: failureGate.AddTo);
        await using var module = Module(endingPool.ConnectionString, TimeProvider.System, configure: caller.AddTo(endingGate));
        var (account, sessions) = await SessionsAsync(2);
        var (reused, other) = (sessions[0], sessions[1]);
        caller.Person = new SignedInPerson(new AccountId(account), ending is Ending.SignOut ? reused : other);

        Task failure;
        Task<bool> ended;
        // Each is paused once it holds the authorization's row, before it writes it.
        if (failureFirst)
        {
            var pause = failureGate.PauseBefore(Markers.UpdatesAuthorizations);
            failure = EndAfterFailureAsync();
            await pause.Reached;
            ended = EndAsync(module, ending);
            await Rows.WaitingOnALockAsync(database, endingPool.ApplicationName);
            pause.Release();
        }
        else
        {
            var pause = endingGate.PauseBefore(Markers.UpdatesAuthorizations);
            ended = EndAsync(module, ending);
            await pause.Reached;
            failure = EndAfterFailureAsync();
            await Rows.WaitingOnALockAsync(database, failurePool.ApplicationName);
            pause.Release();
        }

        // A sign-out that waited finds its own session ended.
        Assert.Equal(!(failureFirst && ending is Ending.SignOut), await ended.WaitAsync(Patience, TestContext.Current.CancellationToken));
        await failure.WaitAsync(Patience, TestContext.Current.CancellationToken);
        Assert.Empty(failureGate.Failed);
        Assert.Empty(endingGate.Failed);
        Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(database, reused));
        Assert.Equal("valid", await Rows.AuthorizationStatusAsync(database, other));

        async Task EndAfterFailureAsync()
        {
            await using var scope = failing.Scope();
            scope.ServiceProvider.GetRequiredService<SessionsToEnd>().Record(reused.ToString());
            Assert.False(await Assert.Single(scope.ServiceProvider.GetServices<IExceptionHandler>()).TryHandleAsync(
                new DefaultHttpContext { RequestServices = scope.ServiceProvider },
                new InvalidOperationException("Injected by the test."),
                CancellationToken.None));
        }
    }

    private static bool IsLock(Statement statement) =>
        statement.Text.Contains("for share", StringComparison.Ordinal)
        || statement.Text.Contains("for update", StringComparison.Ordinal)
        || statement.Text.Contains("for no key update", StringComparison.Ordinal);

    /// <summary>Runs the delivered handler; whether the caller's session was active.</summary>
    private static async Task<bool> EndAsync(ModuleServices module, Ending ending)
    {
        await using var scope = module.Scope();
        SignedInHandler<SessionsEnded> handler = ending is Ending.SignOut
            ? scope.ServiceProvider.GetRequiredService<EndCurrentSessionHandler>()
            : scope.ServiceProvider.GetRequiredService<EndOtherSessionsHandler>();
        return await handler.HandleAsync(TestContext.Current.CancellationToken) is not null;
    }

    /// <summary>An account with <paramref name="count"/> valid sessions of two valid tokens each.</summary>
    private async Task<(Guid Account, List<Guid> Sessions)> SessionsAsync(int count, DateTimeOffset? signedInAt = null)
    {
        var now = signedInAt ?? NowToTheMicrosecond();
        var account = await SeedAsync(database, NewEmail());
        var sessions = new List<Guid>();
        for (var index = 0; index < count; index++)
            sessions.Add(await Rows.AuthorizationAsync(database, account.ToString(), "valid", now));
        for (var index = 0; index < count * 2; index++)
            await Rows.TokenAsync(database, account.ToString(), "valid", now, sessions[index % count], now + TimeSpan.FromDays(10));
        return (account, sessions);
    }

    private static async Task<(Guid Session, string RefreshToken, string Code, string Verifier)> SessionOfAsync(SignInServer server, string contact)
    {
        var signedIn = await server.SignInAsync(contact);
        var tokens = await server.ExchangeAsync(signedIn.Code, signedIn.Verifier);
        return (Guid.Parse(tokens.ReadAccessToken().GetClaim("sid").Value), tokens.RefreshToken, signedIn.Code, signedIn.Verifier);
    }

    /// <summary>The caller a test names, in place of the one the module reads from a request.</summary>
    private sealed class NamedCaller : ICaller
    {
        public SignedInPerson? Person { get; set; }

        public SignedInPerson? Current => Person;

        public Action<IServiceCollection> AddTo(StatementGate? gate) => services =>
        {
            services.AddSingleton<ICaller>(this);
            gate?.AddTo(services);
        };
    }
}
