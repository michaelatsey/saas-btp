using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using OpenIddict.Server;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Adapters.Scheduling;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;
using static SaasBtp.Identity.Adapters.IntegrationTests.SignIn.SignInRows;

namespace SaasBtp.Identity.Adapters.IntegrationTests.SignIn;

/// <summary>
/// A database of its own, started and migrated as the assembly's is, for <see cref="PrunedReuseTests"/>.
/// </summary>
public sealed class PrunedReuseDatabase : IAsyncLifetime
{
    public IdentityDatabase Database { get; } = new();

    public ValueTask InitializeAsync() => Database.InitializeAsync();

    public ValueTask DisposeAsync() => Database.DisposeAsync();
}

/// <summary>
/// A refresh token presented again once the scheduler has pruned (ADR-ARCH-072, #417): through OpenIddict's
/// real token endpoint with the identity host's settings, a 30-day lifetime that never slides and a 30 s
/// reuse leeway (ADR-ARCH-044 decisions 3 and 4), and the scheduler's prune job run through its per-job
/// path on the same database. The session is signed in days ago on the server's clock, which is then moved
/// to the real now, the time the prune's <c>now()</c> reads.
/// </summary>
/// <remarks>
/// On a database of its own: the prune deletes every old row of the database it runs on, and a sign-in in
/// the past writes an authorization code that the expired-code job of the other sign-in tests, on the shared
/// database, would see as expired. The test server keeps OpenIddict's defaults, a 14-day sliding lifetime:
/// the host's are set here.
/// </remarks>
public sealed class PrunedReuseTests(PrunedReuseDatabase own) : IClassFixture<PrunedReuseDatabase>
{
    private const string Job = nameof(OpenIddictPruning);

    private IdentityDatabase Database => own.Database;

    /// <summary>
    /// Done when 1: the first refresh token, redeemed N days ago, more than 14, is kept by the prune; presented
    /// again beyond the leeway, it is refused and ends its session, every token of it revoked.
    /// </summary>
    [Theory]
    [InlineData(15)]
    [InlineData(29)]
    public async Task ADR_ARCH_072_ARefreshTokenReusedAfterThePruneEndsItsSession(int daysAgo)
    {
        await using var server = await StartAsync(TimeSpan.FromDays(daysAgo));
        var (session, first) = await SignedInAsync(server);
        Assert.Equal(HttpStatusCode.OK, (await server.RefreshAsync(first)).Status);

        await PruneAtTheRealNowAsync(server);
        (await server.RefreshAsync(first)).AssertRefused("invalid_grant");

        Assert.Equal("revoked", await Rows.AuthorizationStatusAsync(Database, session));
        var tokens = await TokensAsync(Database, session);
        Assert.NotEmpty(tokens);
        Assert.All(tokens, token => Assert.EndsWith("|revoked", token, StringComparison.Ordinal));
    }

    /// <summary>
    /// Done when 2: the first refresh token, issued 20 days ago, is redeemed now; the prune runs; presented
    /// again within the leeway, it is answered with tokens, and the session stays active.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_072_ARefreshTokenIssuedMoreThan14DaysAgoIsAnsweredWithinTheLeewayAfterThePrune()
    {
        await using var server = await StartAsync(TimeSpan.FromDays(20));
        var (session, first) = await SignedInAsync(server);
        server.Clock.SetUtcNow(NowToTheMicrosecond());
        Assert.Equal(HttpStatusCode.OK, (await server.RefreshAsync(first)).Status);

        await PruneAtTheRealNowAsync(server);
        var again = await server.RefreshAsync(first);

        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.False(string.IsNullOrEmpty(again.RefreshToken));
        Assert.Equal("valid", await Rows.AuthorizationStatusAsync(Database, session));
    }

    /// <summary>
    /// Done when 3: a session signed in 45 days ago, past its 30 days: the prune leaves none of its tokens
    /// and not its authorization, the API's session check answers false, and its first refresh token
    /// presented again is refused.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_072_ASessionPastItsThirtyDaysIsPrunedWholly()
    {
        await using var server = await StartAsync(TimeSpan.FromDays(45));
        var (session, first) = await SignedInAsync(server);
        var subject = Guid.Parse(Assert.Single(await Database.ReadAsSuperuserAsync(
            "select subject from identity.authorizations where id = @id", ("id", session))));
        Assert.Equal(HttpStatusCode.OK, (await server.RefreshAsync(first)).Status);

        await PruneAtTheRealNowAsync(server);

        Assert.Empty(await TokensAsync(Database, session));
        Assert.Null(await Rows.AuthorizationStatusAsync(Database, session));
        Assert.False(await Authorizations.SessionIsActiveAsync(Database, subject, session));
        (await server.RefreshAsync(first)).AssertRefused("invalid_grant");
    }

    /// <summary>The test server on this class's database, its clock <paramref name="ago"/> before the real now, with the host's lifetime settings.</summary>
    private Task<SignInServer> StartAsync(TimeSpan ago) =>
        SignInServer.StartAsync(
            Database,
            services => services.Configure<OpenIddictServerOptions>(options =>
            {
                options.RefreshTokenLifetime = TimeSpan.FromDays(30);
                options.DisableSlidingRefreshTokenExpiration = true;
                options.RefreshTokenReuseLeeway = TimeSpan.FromSeconds(30);
            }),
            start: NowToTheMicrosecond() - ago);

    /// <summary>Signs a new account in and exchanges its code: its session and its first refresh token.</summary>
    private async Task<(Guid Session, string RefreshToken)> SignedInAsync(SignInServer server)
    {
        var contact = NewEmail();
        await SeedAsync(Database, contact);
        var signedIn = await server.SignInAsync(contact);
        var tokens = await server.ExchangeAsync(signedIn.Code, signedIn.Verifier);
        Assert.Equal(HttpStatusCode.OK, tokens.Status);
        return (Guid.Parse(tokens.ReadAccessToken().GetClaim("sid").Value), tokens.RefreshToken);
    }

    /// <summary>Moves the server's clock to the real now, then runs the prune job once on a clock at the same instant.</summary>
    private async Task PruneAtTheRealNowAsync(SignInServer server)
    {
        var now = NowToTheMicrosecond();
        if (server.Clock.GetUtcNow() < now)
            server.Clock.SetUtcNow(now);
        await using var module = Module(Database.Identity, new FakeTimeProvider(server.Clock.GetUtcNow()));
        await RunJobAsync(module, Job);
    }
}
