using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Adapters.IntegrationTests.SignIn;
using SaasBtp.Identity.Adapters.Scheduling;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Scheduling;

/// <summary>
/// The scheduler's OpenIddict pruning job (ADR-ARCH-053 decision 6, #266 Done when 3 and 4; ADR-ARCH-072,
/// #417, for the redeemed refresh tokens it keeps until they expire), run alone
/// through the scheduler's per-job path: the host stores' <c>PruneAsync</c> (ADR-ARCH-061 decision 4), with
/// OpenIddict's selection, tokens then authorizations, at the clock minus 14 days, measured on the entry's creation date; under a lock timeout of half the
/// database's <c>deadlock_timeout</c>.
/// </summary>
/// <remarks>
/// In the prune collection, with every other test that prunes or reads which old rows a prune selects
/// (ADR-ARCH-061): the clock is a fake started at the real now, so the threshold is at least 12 days back,
/// and every test outside that collection writes OpenIddict rows created now.
/// </remarks>
[Collection(OldEntries.Name)]
public sealed class OpenIddictPruningTests(IdentityDatabase database)
{
    private const string Job = nameof(OpenIddictPruning);

    private static readonly TimeSpan Microsecond = TimeSpan.FromTicks(10);

    [Fact]
    public async Task ADR_ARCH_053_PruningBoundaryIs14Days()
    {
        var now = NowToTheMicrosecond();
        var threshold = now - TimeSpan.FromDays(14);
        var subject = Guid.CreateVersion7();
        var older = threshold - Microsecond;
        var expired = now - TimeSpan.FromDays(1);
        var oldRevoked = await InsertTokenAsync(database, subject, "revoked", older);
        // A redeemed authorization code: ADR-ARCH-072 keeps a redeemed refresh token, never a code.
        var oldRedeemed = await InsertTokenAsync(database, subject, "redeemed", older, type: SignInRows.CodeType);
        var oldExpired = await InsertTokenAsync(database, subject, "valid", older, expires: expired);
        var revokedAtThreshold = await InsertTokenAsync(database, subject, "revoked", threshold);
        var redeemedAtThreshold = await InsertTokenAsync(database, subject, "redeemed", threshold, type: SignInRows.CodeType);
        var expiredAtThreshold = await InsertTokenAsync(database, subject, "valid", threshold, expires: expired);
        var session = await InsertAuthorizationAsync(database, subject, "valid", now - TimeSpan.FromDays(20));
        var validOld = await InsertTokenAsync(database, subject, "valid", now - TimeSpan.FromDays(20), session, expires: now + TimeSpan.FromDays(10));
        await using var module = Module(database.Identity, new FakeTimeProvider(now));

        await RunJobAsync(module, Job);

        Assert.False(await TokenExistsAsync(database, oldRevoked));
        Assert.False(await TokenExistsAsync(database, oldRedeemed));
        Assert.False(await TokenExistsAsync(database, oldExpired));
        Assert.True(await TokenExistsAsync(database, revokedAtThreshold));
        Assert.True(await TokenExistsAsync(database, redeemedAtThreshold));
        Assert.True(await TokenExistsAsync(database, expiredAtThreshold));
        Assert.True(await TokenExistsAsync(database, validOld));
        Assert.True(await AuthorizationExistsAsync(database, session));
    }

    /// <summary>
    /// ADR-ARCH-072 decisions 1 to 4: every row older than 14 days, of OpenIddict's stored types. A redeemed
    /// refresh token of a valid session that has not expired is kept, and so is its authorization, so that
    /// its reuse still reaches OpenIddict's <c>ValidateTokenEntry</c>; the same token expired, of an ended
    /// session or with no expiration date is pruned, as are a revoked refresh token and a redeemed code.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_072_ARedeemedRefreshTokenIsKeptUntilItExpires()
    {
        var now = NowToTheMicrosecond();
        var old = now - TimeSpan.FromDays(20);
        var (future, past) = (now + TimeSpan.FromDays(10), now - TimeSpan.FromDays(1));
        var subject = Guid.CreateVersion7();
        var session = await InsertAuthorizationAsync(database, subject, "valid", old);
        var ended = await InsertAuthorizationAsync(database, subject, "revoked", old);
        var kept = await InsertTokenAsync(database, subject, "redeemed", old, session, future, TokenTypeIdentifiers.RefreshToken);
        try
        {
            var expired = await InsertTokenAsync(database, subject, "redeemed", old, session, past, TokenTypeIdentifiers.RefreshToken);
            var ofAnEndedSession = await InsertTokenAsync(database, subject, "redeemed", old, ended, future, TokenTypeIdentifiers.RefreshToken);
            var withNoExpiry = await InsertTokenAsync(database, subject, "redeemed", old, session, type: TokenTypeIdentifiers.RefreshToken, noExpiry: true);
            var revoked = await InsertTokenAsync(database, subject, "revoked", old, session, future, TokenTypeIdentifiers.RefreshToken);
            var code = await InsertTokenAsync(database, subject, "redeemed", old, session, future, SignInRows.CodeType);
            await using var module = Module(database.Identity, new FakeTimeProvider(now));

            await RunJobAsync(module, Job);

            Assert.True(await TokenExistsAsync(database, kept));
            Assert.True(await AuthorizationExistsAsync(database, session));
            Assert.False(await TokenExistsAsync(database, expired));
            Assert.False(await TokenExistsAsync(database, ofAnEndedSession));
            Assert.False(await TokenExistsAsync(database, withNoExpiry));
            Assert.False(await TokenExistsAsync(database, revoked));
            Assert.False(await TokenExistsAsync(database, code));
            Assert.False(await AuthorizationExistsAsync(database, ended));
        }
        finally
        {
            // A kept row would be kept by every later prune of the collection too, unlike OpenIddict's.
            await IdentityDatabase.ExecuteAsync(database.Identity, "delete from identity.tokens where id = @id", ("id", kept));
        }
    }

    /// <summary>
    /// ADR-ARCH-072 decision 5: an expired token goes once it is also older than 14 days, measured on its
    /// creation. A session signed in 31 days ago whose last refresh was 2 days ago: its redeemed and its last
    /// refresh token, both expired, are kept while younger than 14 days; 13 days later both are pruned, then
    /// its authorization, which has no token left.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_072_AnExpiredRefreshTokenIsKeptUntilItIsOlderThan14Days()
    {
        var now = NowToTheMicrosecond();
        var subject = Guid.CreateVersion7();
        var signedIn = now - TimeSpan.FromDays(31);
        var deadline = signedIn + TimeSpan.FromDays(30);
        var refreshed = now - TimeSpan.FromDays(2);
        var session = await InsertAuthorizationAsync(database, subject, "valid", signedIn);
        var redeemed = await InsertTokenAsync(database, subject, "redeemed", refreshed, session, deadline, TokenTypeIdentifiers.RefreshToken);
        var last = await InsertTokenAsync(database, subject, "valid", refreshed, session, deadline, TokenTypeIdentifiers.RefreshToken);
        var clock = new FakeTimeProvider(now);
        await using var module = Module(database.Identity, clock);

        await RunJobAsync(module, Job);

        Assert.True(await TokenExistsAsync(database, redeemed));
        Assert.True(await TokenExistsAsync(database, last));
        Assert.True(await AuthorizationExistsAsync(database, session));

        clock.Advance(TimeSpan.FromDays(13));
        await RunJobAsync(module, Job);

        Assert.False(await TokenExistsAsync(database, redeemed));
        Assert.False(await TokenExistsAsync(database, last));
        Assert.False(await AuthorizationExistsAsync(database, session));
    }

    /// <summary>The age is the entry's, as OpenIddict measures it: an old token revoked now is pruned.</summary>
    [Fact]
    public async Task ADR_ARCH_053_AnOldTokenRevokedRecentlyIsPruned()
    {
        var now = NowToTheMicrosecond();
        var subject = Guid.CreateVersion7();
        var token = await InsertTokenAsync(database, subject, "valid", now - TimeSpan.FromDays(20), expires: now + TimeSpan.FromDays(10));
        await using var module = Module(database.Identity, new FakeTimeProvider(now));

        await RunJobAsync(module, Job);
        Assert.True(await TokenExistsAsync(database, token));

        await SetTokenStatusAsync(database, token, "revoked");
        await RunJobAsync(module, Job);
        Assert.False(await TokenExistsAsync(database, token));
    }

    [Fact]
    public async Task ADR_ARCH_053_ARevokedAuthorizationOlderThan14DaysIsPrunedWithItsTokens()
    {
        var now = NowToTheMicrosecond();
        var subject = Guid.CreateVersion7();
        var old = await InsertAuthorizationAsync(database, subject, "revoked", now - TimeSpan.FromDays(15));
        var oldToken = await InsertTokenAsync(database, subject, "revoked", now - TimeSpan.FromDays(15), old);
        var young = await InsertAuthorizationAsync(database, subject, "revoked", now - TimeSpan.FromDays(13));
        await using var module = Module(database.Identity, new FakeTimeProvider(now));

        await RunJobAsync(module, Job);

        Assert.False(await TokenExistsAsync(database, oldToken));
        Assert.False(await AuthorizationExistsAsync(database, old));
        Assert.True(await AuthorizationExistsAsync(database, young));
    }

    /// <summary>
    /// An authorization goes only once none of its tokens is left (OpenIddict's authorization prune
    /// requires it, and <c>fk_tokens__authorizations</c> has no <c>on delete</c>): the run succeeds,
    /// keeping a young token and its old authorization, then prunes both once the token is old.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_053_AnOldAuthorizationWithAYoungTokenIsKeptUntilTheTokenIsOld()
    {
        var now = NowToTheMicrosecond();
        var subject = Guid.CreateVersion7();
        var authorization = await InsertAuthorizationAsync(database, subject, "revoked", now - TimeSpan.FromDays(15));
        var young = await InsertTokenAsync(database, subject, "revoked", now - TimeSpan.FromDays(13), authorization);
        var unrelated = await InsertTokenAsync(database, subject, "revoked", now - TimeSpan.FromDays(15));
        var clock = new FakeTimeProvider(now);
        await using var module = Module(database.Identity, clock);

        await RunJobAsync(module, Job);

        Assert.False(await TokenExistsAsync(database, unrelated));
        Assert.True(await TokenExistsAsync(database, young));
        Assert.True(await AuthorizationExistsAsync(database, authorization));

        clock.Advance(TimeSpan.FromDays(2));
        await RunJobAsync(module, Job);

        Assert.False(await TokenExistsAsync(database, young));
        Assert.False(await AuthorizationExistsAsync(database, authorization));
    }

    /// <summary>
    /// A pruned authorization is no longer a session: a valid ad-hoc one older than 14 days with no token
    /// left is pruned, as OpenIddict's authorization pruning does (Done when 3), and
    /// <c>identity.session_is_active</c>, read as the API reads it, turns false. A valid one with a token,
    /// and a valid permanent one, are kept.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_053_APrunedAuthorizationIsNoLongerAnActiveSession()
    {
        var now = NowToTheMicrosecond();
        var subject = Guid.CreateVersion7();
        var tokenless = await InsertAuthorizationAsync(database, subject, "valid", now - TimeSpan.FromDays(15));
        var withToken = await InsertAuthorizationAsync(database, subject, "valid", now - TimeSpan.FromDays(15));
        await InsertTokenAsync(database, subject, "valid", now - TimeSpan.FromDays(15), withToken, expires: now + TimeSpan.FromDays(15));
        var permanent = await InsertAuthorizationAsync(database, subject, "valid", now - TimeSpan.FromDays(15), type: "permanent");
        await using var module = Module(database.Identity, new FakeTimeProvider(now));
        Assert.True(await Authorizations.SessionIsActiveAsync(database, subject, tokenless));
        Assert.True(await Authorizations.SessionIsActiveAsync(database, subject, withToken));

        await RunJobAsync(module, Job);

        Assert.False(await AuthorizationExistsAsync(database, tokenless));
        Assert.False(await Authorizations.SessionIsActiveAsync(database, subject, tokenless));
        Assert.True(await AuthorizationExistsAsync(database, withToken));
        Assert.True(await Authorizations.SessionIsActiveAsync(database, subject, withToken));
        Assert.True(await AuthorizationExistsAsync(database, permanent));
    }

    /// <summary>
    /// The prune skips a row a request holds and leaves it to the next run (ADR-ARCH-061 decision 4, which
    /// supersedes the wait and the 55P03 of ADR-ARCH-057 here): a revoked authorization 15 days old with no
    /// token, held <c>for update</c> by another transaction, and an unrelated revoked token 15 days old that
    /// nothing holds. The run succeeds: the token is deleted, the held authorization skipped and kept. Once
    /// the holder rolls back, the next run prunes it.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_061_ThePruneSkipsAHeldRowAndLeavesItToTheNextRun()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var now = NowToTheMicrosecond();
        var subject = Guid.CreateVersion7();
        var authorization = await InsertAuthorizationAsync(database, subject, "revoked", now - TimeSpan.FromDays(15));
        var token = await InsertTokenAsync(database, subject, "revoked", now - TimeSpan.FromDays(15));
        await using var module = Module(database.Identity, new FakeTimeProvider(now));

        await using var holder = new NpgsqlConnection(database.Identity);
        await holder.OpenAsync(cancellationToken);
        await using var hold = await holder.BeginTransactionAsync(cancellationToken);
        await using (var select = new NpgsqlCommand("select id from identity.authorizations where id = @id for update", holder, hold))
        {
            select.Parameters.AddWithValue("id", authorization);
            await select.ExecuteScalarAsync(cancellationToken);
        }

        await RunJobAsync(module, Job);
        Assert.True(await AuthorizationExistsAsync(database, authorization));
        Assert.False(await TokenExistsAsync(database, token));

        await hold.RollbackAsync(cancellationToken);
        await RunJobAsync(module, Job);

        Assert.False(await AuthorizationExistsAsync(database, authorization));
    }

    /// <summary>
    /// The job's unit of work sets the lock timeout to half the database's <c>deadlock_timeout</c>
    /// (<c>1s</c> here, the test database's default), logging no Warning; the setting is the transaction's
    /// own (<c>set local</c>): the next unit of work, on the same physical connection, which Npgsql neither
    /// replaces nor resets, reads <c>0</c>.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_ThePruningUnitOfWorkSetsALockTimeoutOfHalfTheDeadlockTimeout()
    {
        var connectionString = OwnPool(database.Identity, "pruning-set-local", oneUnresetConnection: true);
        var readings = new LockTimeoutLog();
        var logs = new CapturingLoggerProvider();
        await using var module = Module(connectionString, new FakeTimeProvider(NowToTheMicrosecond()), logs, services => services
            .AddSingleton(readings)
            .AddScheduledJob<LockTimeoutProbe>()
            .AddScheduledJob<LockTimeoutReader>());
        try
        {
            await RunJobAsync(module, nameof(LockTimeoutProbe));
            await RunJobAsync(module, nameof(LockTimeoutReader));

            var (inside, after) = (readings.Readings[0], readings.Readings[1]);
            Assert.Equal(("500ms", "1s"), (inside.LockTimeout, inside.DeadlockTimeout));
            Assert.Equal("0", after.LockTimeout);
            Assert.Equal(inside.Backend, after.Backend);
            Assert.DoesNotContain(logs.Entries, entry => entry.Category == typeof(OpenIddictPruning).FullName && entry.Level >= LogLevel.Warning);
        }
        finally
        {
            ClearPool(connectionString);
        }
    }
}
