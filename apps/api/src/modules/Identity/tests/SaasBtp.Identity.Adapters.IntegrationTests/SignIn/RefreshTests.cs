using System.Net;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Adapters.SignIn;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;
using static SaasBtp.Identity.Adapters.IntegrationTests.SignIn.SignInRows;

namespace SaasBtp.Identity.Adapters.IntegrationTests.SignIn;

/// <summary>
/// A refresh, and the reuse of a refresh token, against what ends a session at the same time (ADR-ARCH-057
/// decisions 5 and 11, ADR-ARCH-061 decision 2), through OpenIddict's token endpoint. An ending takes its
/// locks as a sign-out and as the ending of several sessions do (<see cref="Revocations"/>).
/// </summary>
[Collection(AuthorizationCodes.Name)]
public sealed class RefreshTests(IdentityDatabase database)
{
    private const string FirstRead = "-- saasbtp: read the session of a refresh";

    private const string Check = "-- saasbtp: check the session of a token request";

    private const string ChainRevocation = "-- saasbtp: revoke tokens by authorization\n";

    private const string SessionRevocation = "-- saasbtp: revoke valid authorizations by identifiers";

    /// <summary>OpenIddict's default leeway, which the identity host sets too.</summary>
    private static readonly TimeSpan Leeway = TimeSpan.FromSeconds(30);

    /// <summary>The session and the account read without a lock, the redemption (f), then the session <c>for share</c> (g).</summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision5_ARefreshReadsThenRedeemsThenHoldsItsSession()
    {
        var gate = new StatementGate();
        await using var server = await SignInServer.StartAsync(database, gate.AddTo);
        var (_, tokens) = await SignInAsync(server);
        var before = gate.Statements.Count;

        Assert.Equal(HttpStatusCode.OK, (await server.RefreshAsync(tokens.RefreshToken)).Status);

        var statements = gate.Statements.Skip(before).ToList();
        var read = statements.FindIndex(statement => statement.Text.Contains(FirstRead, StringComparison.Ordinal));
        var redemption = statements.FindIndex(statement => Markers.UpdatesTokens(statement.Text));
        var check = statements.FindIndex(statement => statement.Text.Contains(Check, StringComparison.Ordinal));
        Assert.InRange(read, 0, redemption - 1);
        Assert.InRange(redemption, read + 1, check - 1);
        Assert.DoesNotContain("for share", statements[read].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("for update", statements[read].Text, StringComparison.Ordinal);
        Assert.Contains("for share of a", statements[check].Text, StringComparison.Ordinal);
        Assert.Single(statements.Select(statement => statement.Transaction).Where(transaction => transaction != 0).Distinct());
    }

    /// <summary>The first reads refuse a deleted account: the presented token is not redeemed.</summary>
    [Fact]
    public async Task ARefreshOfADeletedAccountRedeemsNothing()
    {
        var gate = new StatementGate();
        await using var server = await SignInServer.StartAsync(database, gate.AddTo);
        var (session, tokens) = await SignInAsync(server);
        await DeleteAccountAsync(session);
        var (before, rows) = (gate.Statements.Count, await TokensAsync(database, session));

        (await server.RefreshAsync(tokens.RefreshToken)).AssertRefused("invalid_grant");

        Assert.DoesNotContain(gate.Statements.Skip(before), statement => Markers.UpdatesTokens(statement.Text));
        Assert.Equal(rows, await TokensAsync(database, session));
    }

    /// <summary>What ends the session after the first reads is seen by the check that follows the redemption.</summary>
    [Theory]
    [InlineData("ended session")]
    [InlineData("deleted account")]
    public async Task ADR_ARCH_057_Decision5_ARefreshWhoseSessionEndsAfterItsFirstReadsIsRefused(string cause)
    {
        var gate = new StatementGate();
        await using var server = await SignInServer.StartAsync(database, gate.AddTo);
        var (session, tokens) = await SignInAsync(server);
        var issued = (await IssuedTokensAsync(database, session)).Count;
        var redemption = gate.PauseBefore(Markers.UpdatesTokens, occurrence: 1);

        var refresh = server.RefreshAsync(tokens.RefreshToken);
        await redemption.Reached;
        Assert.Single(gate.Containing(FirstRead));
        if (cause == "ended session")
            await IdentityDatabase.ExecuteAsync(database.Identity, "update identity.authorizations set status = 'revoked' where id = @id", ("id", session));
        else
            await DeleteAccountAsync(session);
        redemption.Release();

        var refused = await refresh;
        refused.AssertRefused("invalid_grant");
        Assert.Equal(SessionCheck.RefreshRefusal, refused.Description);
        Assert.Equal(issued, (await IssuedTokensAsync(database, session)).Count);
    }

    /// <summary>The ending first: the refresh waits on it, then is refused, with no token issued.</summary>
    [Fact]
    public async Task BP002_AC_61_ARefreshThatMeetsTheEndingOfItsSessionIsRefused()
    {
        await using var server = await SignInServer.StartAsync(database);
        await using var ending = Module(database.Identity, server.Clock);
        var (session, tokens) = await SignInAsync(server);
        var issued = (await IssuedTokensAsync(database, session)).Count;
        var (locked, proceed) = (NewSignal(), NewSignal());

        var ended = ending.InUnitOfWorkAsync(services =>
            Revocations.RunAsync(services, RevocationKind.ByAuthorization, Guid.Empty, [session], locked, proceed.Task));
        await locked.Task.WaitAsync(Patience, TestContext.Current.CancellationToken);
        var refresh = server.RefreshAsync(tokens.RefreshToken);
        await Rows.WaitingOnALockAsync(database, server.ApplicationName);
        proceed.SetResult();

        await ended;
        (await refresh).AssertRefused("invalid_grant");
        Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(database, session));
        Assert.Equal(issued, (await IssuedTokensAsync(database, session)).Count);
    }

    /// <summary>The refresh first: the ending waits on it, then ends the session, the tokens just issued included.</summary>
    [Fact]
    public async Task BP002_AC_61_AnEndingThatMeetsARefreshEndsTheSessionItRenewed()
    {
        await using var server = await SignInServer.StartAsync(database);
        var connection = Rows.Named(database, "ending");
        await using var ending = Module(connection, server.Clock);
        var (session, tokens) = await SignInAsync(server);
        var (reached, release) = (NewSignal(), NewSignal());
        server.BeforeCommit = async _ =>
        {
            reached.SetResult();
            await release.Task;
        };

        var refresh = server.RefreshAsync(tokens.RefreshToken);
        await reached.Task.WaitAsync(Patience, TestContext.Current.CancellationToken);
        var ended = ending.InUnitOfWorkAsync(services =>
            Revocations.RunAsync(services, RevocationKind.ByAuthorization, Guid.Empty, [session]));
        await Rows.WaitingOnALockAsync(database, Rows.ApplicationName(connection));
        release.SetResult();

        var renewed = await refresh;
        await ended;
        server.BeforeCommit = null;
        Assert.Equal(HttpStatusCode.OK, renewed.Status);
        Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(database, session));
        (await server.RefreshAsync(renewed.RefreshToken)).AssertRefused("invalid_grant");
    }

    /// <summary>Two refreshes of one token, both past OpenIddict's validation before either redeems it: both are answered (ADR-ARCH-044 decision 3).</summary>
    [Fact]
    public async Task TwoRefreshesOfOneTokenAtOnceAreBothAnswered()
    {
        var gate = new StatementGate();
        await using var server = await SignInServer.StartAsync(database, gate.AddTo);
        var (session, tokens) = await SignInAsync(server);
        Pause[] redemptions = [gate.PauseBefore(Markers.UpdatesTokens), gate.PauseBefore(Markers.UpdatesTokens)];

        Task<TokenAnswer>[] refreshes = [server.RefreshAsync(tokens.RefreshToken), server.RefreshAsync(tokens.RefreshToken)];
        await redemptions[0].Reached;
        await redemptions[1].Reached;
        redemptions[0].Release();
        redemptions[1].Release();
        var answers = await Task.WhenAll(refreshes).WaitAsync(Patience, TestContext.Current.CancellationToken);

        foreach (var answer in answers)
        {
            Assert.Equal(HttpStatusCode.OK, answer.Status);
            Assert.Equal(HttpStatusCode.OK, (await server.RefreshAsync(answer.RefreshToken)).Status);
        }

        Assert.Equal("valid", await Rows.AuthorizationStatusAsync(database, session));
    }

    /// <summary>The tokens (f), then the session's one authorization (g) <c>for update</c>, in one transaction, once.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADR_ARCH_061_Decision2_AReuseOrAReplayRevokesTheTokensThenTheSessionInOneTransaction(bool replay)
    {
        var gate = new StatementGate();
        await using var server = await SignInServer.StartAsync(database, gate.AddTo);
        var contact = NewEmail();
        await SeedAsync(database, contact);
        var signedIn = await server.SignInAsync(contact);
        var tokens = await server.ExchangeAsync(signedIn.Code, signedIn.Verifier);
        var session = Guid.Parse(tokens.ReadAccessToken().GetClaim("sid").Value);
        if (!replay)
            await ReuseReadyAsync(server, tokens);
        var before = gate.Statements.Count;

        var refused = replay
            ? await server.ExchangeAsync(signedIn.Code, signedIn.Verifier)
            : await server.RefreshAsync(tokens.RefreshToken);
        refused.AssertRefused("invalid_grant");

        var statements = gate.Statements.Skip(before).ToList();
        var chain = Assert.Single(statements, statement => statement.Text.Contains(ChainRevocation, StringComparison.Ordinal));
        var revocation = Assert.Single(statements, statement => statement.Text.Contains(SessionRevocation, StringComparison.Ordinal));
        Assert.Contains("for update of a", revocation.Text, StringComparison.Ordinal);
        Assert.True(statements.IndexOf(chain) < statements.IndexOf(revocation));
        Assert.Equal(chain.Transaction, revocation.Transaction);
        Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(database, session));
        Assert.All(await TokensAsync(database, session), token => Assert.EndsWith("|revoked", token, StringComparison.Ordinal));
    }

    /// <summary>A refused refresh that is no reuse revokes nothing.</summary>
    [Fact]
    public async Task ARefusalThatIsNoReuseLeavesTheSession()
    {
        await using var server = await SignInServer.StartAsync(database);
        var (session, tokens) = await SignInAsync(server);

        (await server.RefreshAsync(tokens.RefreshToken + "x")).AssertRefused("invalid_grant");
        (await server.RefreshAsync(tokens.RefreshToken, "unknown")).AssertRefused("invalid_scope");

        Assert.Equal("valid", await Rows.AuthorizationStatusAsync(database, session));
        Assert.Equal(HttpStatusCode.OK, (await server.RefreshAsync(tokens.RefreshToken)).Status);
    }

    /// <summary>
    /// A reuse at the same time as the sign-out of its session, or as the ending of several sessions of the
    /// account, its own among them: whichever takes the tokens first, the other waits, neither deadlocks,
    /// and the session is ended.
    /// </summary>
    [Theory]
    [InlineData(RevocationKind.ByAuthorization, true)]
    [InlineData(RevocationKind.ByAuthorization, false)]
    [InlineData(RevocationKind.BySessions, true)]
    [InlineData(RevocationKind.BySessions, false)]
    public async Task ADR_ARCH_061_Decision2_AReuseAndAnEndingBothEndWithoutADeadlock(RevocationKind kind, bool reuseFirst)
    {
        var gate = new StatementGate();
        await using var server = await SignInServer.StartAsync(database, gate.AddTo);
        var connection = Rows.Named(database, "ending");
        await using var ending = Module(connection, server.Clock);
        var contact = NewEmail();
        var account = await SeedAsync(database, contact);
        var (other, _) = await SessionOfAsync(server, contact);
        server.Clock.Advance(TimeSpan.FromMinutes(2));
        var (session, tokens) = await SessionOfAsync(server, contact);
        await ReuseReadyAsync(server, tokens);
        Guid[] sessions = kind is RevocationKind.ByAuthorization ? [session] : [other, session];

        Task<TokenAnswer> reuse;
        Task ended;
        if (reuseFirst)
        {
            var pause = gate.PauseBefore(SessionRevocation);
            reuse = server.RefreshAsync(tokens.RefreshToken);
            await pause.Reached;
            ended = ending.InUnitOfWorkAsync(services => Revocations.RunAsync(services, kind, account, sessions));
            await Rows.WaitingOnALockAsync(database, Rows.ApplicationName(connection));
            pause.Release();
        }
        else
        {
            var (locked, proceed) = (NewSignal(), NewSignal());
            ended = ending.InUnitOfWorkAsync(services => Revocations.RunAsync(services, kind, account, sessions, locked, proceed.Task));
            await locked.Task.WaitAsync(Patience, TestContext.Current.CancellationToken);
            reuse = server.RefreshAsync(tokens.RefreshToken);
            await Rows.WaitingOnALockAsync(database, server.ApplicationName);
            proceed.SetResult();
        }

        await ended.WaitAsync(Patience, TestContext.Current.CancellationToken);
        (await reuse.WaitAsync(Patience, TestContext.Current.CancellationToken)).AssertRefused("invalid_grant");
        Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(database, session));
        Assert.Equal(kind is RevocationKind.ByAuthorization ? "valid" : "revoked", await Rows.AuthorizationStatusAsync(database, other));
        Assert.All(await TokensAsync(database, session), token => Assert.EndsWith("|revoked", token, StringComparison.Ordinal));
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Redeems <paramref name="tokens"/>' refresh token, and lets the leeway pass.</summary>
    private static async Task ReuseReadyAsync(SignInServer server, TokenAnswer tokens)
    {
        Assert.Equal(HttpStatusCode.OK, (await server.RefreshAsync(tokens.RefreshToken)).Status);
        server.Clock.Advance(Leeway);
    }

    private Task<int> DeleteAccountAsync(Guid session) =>
        IdentityDatabase.ExecuteAsync(
            database.Identity,
            "delete from identity.accounts where id = (select subject::uuid from identity.authorizations where id = @id)",
            ("id", session));

    private async Task<(Guid Session, TokenAnswer Tokens)> SignInAsync(SignInServer server)
    {
        var contact = NewEmail();
        await SeedAsync(database, contact);
        return await SessionOfAsync(server, contact);
    }

    private static async Task<(Guid Session, TokenAnswer Tokens)> SessionOfAsync(SignInServer server, string contact)
    {
        var signedIn = await server.SignInAsync(contact);
        var tokens = await server.ExchangeAsync(signedIn.Code, signedIn.Verifier);
        return (Guid.Parse(tokens.ReadAccessToken().GetClaim("sid").Value), tokens);
    }
}
