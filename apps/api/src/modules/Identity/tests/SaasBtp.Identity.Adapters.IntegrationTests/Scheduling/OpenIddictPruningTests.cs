using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using SaasBtp.Identity.Adapters.Scheduling;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Scheduling;

/// <summary>
/// The scheduler's OpenIddict pruning job (ADR-ARCH-053 decision 6, #266 Done when 3 and 4), run alone
/// through the scheduler's per-job path: OpenIddict's own <c>PruneAsync</c>, tokens then authorizations,
/// at the clock minus 14 days, measured on the entry's creation date; under a lock timeout of half the
/// database's <c>deadlock_timeout</c>.
/// </summary>
/// <remarks>
/// It may run in parallel: the clock is a fake started at the real now, so the threshold is at least
/// 12 days back, and every other test of the assembly writes OpenIddict rows created now. Only this
/// class's rows are older, and its tests run one after the other.
/// </remarks>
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
        var oldRedeemed = await InsertTokenAsync(database, subject, "redeemed", older);
        var oldExpired = await InsertTokenAsync(database, subject, "valid", older, expires: expired);
        var revokedAtThreshold = await InsertTokenAsync(database, subject, "revoked", threshold);
        var redeemedAtThreshold = await InsertTokenAsync(database, subject, "redeemed", threshold);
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
    /// The prune gives up on a row a request holds (Done when 4): a revoked authorization 15 days old with
    /// no token, held <c>for update</c> by another transaction, and an unrelated revoked token 15 days old
    /// that nothing holds. The token prune deletes the token, then the authorization prune times out:
    /// the run fails with <c>lock_not_available</c> (55P03), and its unit of work rolls back, so both rows
    /// are still there. Once the holder rolls back, the next run prunes both. No time bound but the hang
    /// guard: the ordering against <c>deadlock_timeout</c> is the settings tests'.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_ThePruneGivesUpOnAHeldRowAndLeavesItToTheNextRun()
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

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => RunJobAsync(module, Job));
        Assert.NotNull(FindSqlState(failure, PostgresErrorCodes.LockNotAvailable));
        Assert.True(await AuthorizationExistsAsync(database, authorization));
        Assert.True(await TokenExistsAsync(database, token));

        await hold.RollbackAsync(cancellationToken);
        await RunJobAsync(module, Job);

        Assert.False(await AuthorizationExistsAsync(database, authorization));
        Assert.False(await TokenExistsAsync(database, token));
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
