using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Adapters.Persistence.TurnstileTokens;
using SaasBtp.Identity.Features.Ports;
using static SaasBtp.Identity.Adapters.IntegrationTests.TurnstileHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// The accepted-token store on PostgreSQL migrated by the runner, as <c>saasbtp_identity</c>: a token
/// accepted once is refused the second time within its 300 seconds, whatever Cloudflare answers
/// (ADR-ARCH-055 decision 1), its row the first lock of class (b) (ADR-ARCH-057 decision 5), created
/// by an insert that does nothing on conflict, then locked; an expired row counts for nothing.
/// </summary>
/// <remarks>
/// Every test here reads only the rows of its own tokens, so it runs in parallel with the others; the
/// tests that prune or read the whole table are in <see cref="TurnstileTokenPruneTests"/>.
/// </remarks>
public sealed class TurnstileTokenStoreTests(IdentityDatabase database)
{
    /// <summary>A nonzero offset, at whole microseconds, timestamptz's resolution.</summary>
    internal static readonly DateTimeOffset At = new DateTimeOffset(2026, 11, 29, 19, 12, 30, TimeSpan.FromHours(1)).AddTicks(4_567_890);

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Microsecond = TimeSpan.FromTicks(10);

    [Fact]
    public async Task ADR_ARCH_055_ATokenAcceptedOnceIsRepeatedTheSecondTime()
    {
        var token = NewToken();
        await using var module = Store(new FakeTimeProvider(At));

        Assert.Equal(TokenAcceptance.Accepted, await AcceptAsync(module, token));
        Assert.Equal(TokenAcceptance.Repeated, await AcceptAsync(module, token));

        var row = await RowAsync(database, token);
        Assert.Equal(Row(token, At), row);
        Assert.DoesNotContain(Convert.ToHexStringLower(System.Text.Encoding.UTF8.GetBytes(token)), row, StringComparison.Ordinal);
    }

    /// <summary>
    /// A token held in one unit of work is neither accepted nor forgotten from a later one of the same scope,
    /// which no longer holds its row (#276).
    /// </summary>
    [Fact]
    public async Task AHoldEndsWithItsUnitOfWork()
    {
        var token = NewToken();
        await using var module = Store(new FakeTimeProvider(At));
        await using var scope = module.Scope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<ITransactionalUnitOfWork>();
        var store = scope.ServiceProvider.GetRequiredService<ITurnstileTokenStore>();

        await unitOfWork.ExecuteAsync(
            async (state, cancellationToken) => await state.HoldAsync(token, cancellationToken),
            store,
            TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => unitOfWork.ExecuteAsync(
            async (state, cancellationToken) =>
            {
                await state.ForgetHeldAsync(token, cancellationToken);
                return true;
            },
            store,
            TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => unitOfWork.ExecuteAsync(
            async (state, cancellationToken) =>
            {
                await state.AcceptHeldAsync(token, cancellationToken);
                return true;
            },
            store,
            TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A holds its transaction open after accepting a token; B, with the same token, waits on A's row,
    /// then is answered Repeated once A commits: exactly one acceptance.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_055_TwoAcceptancesAtOnceAcceptTheTokenOnce()
    {
        var token = NewToken();
        await using var module = Store(new FakeTimeProvider(At));

        var (first, second) = await RaceAsync(module, token);

        Assert.Equal(TokenAcceptance.Accepted, first);
        Assert.Equal(TokenAcceptance.Repeated, second);
        Assert.Equal(Row(token, At), await RowAsync(database, token));
    }

    /// <summary>
    /// An acceptance in a unit of work that rolls back leaves the token acceptable. This is intended
    /// (the maintainer's decision on F1): the rolled-back unit of work counted and sent nothing, so the
    /// token accepted again gives one effective acceptance, never two (ADR-ARCH-057 decision 5 places the
    /// row in the unit of work that issues the code).
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_055_AnAcceptanceRolledBackLeavesTheTokenAcceptable()
    {
        var token = NewToken();
        await using var module = Store(new FakeTimeProvider(At));

        await Assert.ThrowsAsync<RolledBack>(() => module.InUnitOfWorkAsync(async services =>
        {
            Assert.Equal(TokenAcceptance.Accepted, await services.GetRequiredService<ITurnstileTokenStore>().TryAcceptAsync(token, TestContext.Current.CancellationToken));
            throw new RolledBack();
        }));

        Assert.Null(await RowAsync(database, token));
        Assert.Equal(TokenAcceptance.Accepted, await AcceptAsync(module, token));
    }

    /// <summary>
    /// The expiry boundary, at whole microseconds (F10): one microsecond before its expiry the row still
    /// holds the token, unchanged; exactly at it the row counts for nothing, and the next acceptance
    /// renews it.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_055_ATokenIsRepeatedUntilItsExpiryAndAcceptedAgainFromIt()
    {
        var token = NewToken();
        var clock = new FakeTimeProvider(At);
        await using var module = Store(clock);
        Assert.Equal(TokenAcceptance.Accepted, await AcceptAsync(module, token));

        clock.SetUtcNow(At.AddSeconds(300) - Microsecond);
        Assert.Equal(TokenAcceptance.Repeated, await AcceptAsync(module, token));
        Assert.Equal(Row(token, At), await RowAsync(database, token));

        clock.SetUtcNow(At.AddSeconds(300));
        Assert.Equal(TokenAcceptance.Accepted, await AcceptAsync(module, token));
        Assert.Equal(Row(token, At.AddSeconds(300)), await RowAsync(database, token));
    }

    /// <summary>
    /// Two acceptances at once of a token whose row has expired: the first renews it while holding its
    /// lock; the second waits, reads the renewed expiry, and is answered Repeated.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_055_TwoAcceptancesAtOnceOfAnExpiredRowAcceptItOnce()
    {
        var token = NewToken();
        await InsertRowAsync(database.Identity, token, At.AddSeconds(-300));
        await using var module = Store(new FakeTimeProvider(At));

        var (first, second) = await RaceAsync(module, token);

        Assert.Equal(TokenAcceptance.Accepted, first);
        Assert.Equal(TokenAcceptance.Repeated, second);
        Assert.Equal(Row(token, At), await RowAsync(database, token));
    }

    /// <summary>
    /// The acceptance is timed when the row is held, not before a wait on it (Codex, diff review F16):
    /// A holds the token's row, the clock moves on 100 s while B waits, and A rolls back; B then
    /// accepts with the time it got the row, so its 300 seconds run from then. Both on a new token (B's
    /// insert waits on A's) and on an expired row (B's lock waits on A's renewal).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADR_ARCH_055_AnAcceptanceAfterAWaitIsTimedWhenTheRowIsHeld(bool expiredRow)
    {
        var token = NewToken();
        if (expiredRow)
            await InsertRowAsync(database.Identity, token, At.AddSeconds(-300));
        var clock = new FakeTimeProvider(At);
        await using var module = Store(clock);

        var (first, second) = await RaceAsync(module, token, firstRollsBack: true, whileWaiting: () => clock.Advance(TimeSpan.FromSeconds(100)));

        Assert.Equal(TokenAcceptance.Accepted, first);
        Assert.Equal(TokenAcceptance.Accepted, second);
        Assert.Equal(Row(token, At.AddSeconds(100)), await RowAsync(database, token));
    }

    /// <summary>
    /// A prune between the insert that did nothing and the lock (F8): the expired row it conflicted with
    /// is gone, so the store inserts once more, and that insert creates the row: accepted.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_055_ARowPrunedBeforeTheLockIsInsertedAgain()
    {
        var token = NewToken();
        await InsertRowAsync(database.Identity, token, At.AddSeconds(-300));
        var statements = new StoreStatements
        {
            BeforeLock = async count =>
            {
                if (count == 1)
                    Assert.Equal(1, await DeleteRowAsync(database.Identity, token));
            },
        };
        await using var module = Store(new FakeTimeProvider(At), statements.AddTo);

        Assert.Equal(TokenAcceptance.Accepted, await AcceptAsync(module, token));

        Assert.Equal(2, statements.Inserts);
        Assert.Equal(Row(token, At), await RowAsync(database, token));
    }

    /// <summary>
    /// The fail-closed branch (F8, F12): before each lock the conflicting expired row is deleted, and
    /// before the second insert another expired row of the hash is committed, so that both inserts do
    /// nothing and both locks find no row. Answered Repeated after exactly two inserts, no row left.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_055_ARowGoneAtBothLocksIsRepeated()
    {
        var token = NewToken();
        await InsertRowAsync(database.Identity, token, At.AddSeconds(-300));
        var statements = new StoreStatements
        {
            BeforeInsert = async count =>
            {
                if (count == 2)
                    Assert.Equal(1, await InsertRowAsync(database.Identity, token, At.AddSeconds(-300)));
            },
            BeforeLock = async _ => Assert.Equal(1, await DeleteRowAsync(database.Identity, token)),
        };
        await using var module = Store(new FakeTimeProvider(At), statements.AddTo);

        Assert.Equal(TokenAcceptance.Repeated, await AcceptAsync(module, token));

        Assert.Equal(2, statements.Inserts);
        Assert.Null(await RowAsync(database, token));
    }

    /// <summary>A blank or overlong token is a caller's defect, and the message carries no value.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("overlong")]
    public async Task ADR_ARCH_055_ABlankOrOverlongTokenThrowsWithoutItsValue(string kind)
    {
        var token = kind == "overlong" ? new string('t', 2049) : kind;
        await using var module = Store(new FakeTimeProvider(At));

        var exception = await Assert.ThrowsAnyAsync<ArgumentException>(() => AcceptAsync(module, token));

        Assert.Equal("token", exception.ParamName);
        if (token.Length > 0 && !string.IsNullOrWhiteSpace(token))
            Assert.DoesNotContain(token, exception.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Outside a unit of work the store's commands are refused, and nothing is written.</summary>
    [Fact]
    public async Task ADR_ARCH_055_TheStoreIsRefusedOutsideAUnitOfWork()
    {
        var token = NewToken();
        await using var module = Store(new FakeTimeProvider(At));
        await using var scope = module.Scope();

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<ITurnstileTokenStore>().TryAcceptAsync(token, TestContext.Current.CancellationToken));

        Assert.Null(await RowAsync(database, token));
    }

    private ModuleServices Store(TimeProvider clock, Action<IServiceCollection>? configure = null) =>
        Module(database.Identity, new SiteverifyExchanges(), new StubScript(), clock: clock, configure: configure);

    /// <summary>
    /// A accepts <paramref name="token"/> and holds its transaction open; B accepts it too, and is
    /// observed waiting on a lock; then <paramref name="whileWaiting"/> runs, and A commits, or rolls
    /// back when <paramref name="firstRollsBack"/>.
    /// </summary>
    private async Task<(TokenAcceptance First, TokenAcceptance Second)> RaceAsync(
        ModuleServices module, string token, bool firstRollsBack = false, Action? whileWaiting = null)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var accepted = new TaskCompletionSource<TokenAcceptance>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        var a = module.InUnitOfWorkAsync(async services =>
        {
            accepted.SetResult(await services.GetRequiredService<ITurnstileTokenStore>().TryAcceptAsync(token, cancellationToken));
            await gate.Task;
            if (firstRollsBack)
                throw new RolledBack();
        });
        Task<TokenAcceptance>? b = null;
        try
        {
            var first = await accepted.Task.WaitAsync(Patience, cancellationToken);
            b = module.InUnitOfWorkAsync(async services =>
            {
                var sql = services.GetRequiredService<IUnitOfWorkSqlQuery<IdentityStoreDbContext>>();
                backend.SetResult((await sql.SqlQueryAsync<int>($"select pg_backend_pid() as \"Value\"", cancellationToken)).Single());
                return await services.GetRequiredService<ITurnstileTokenStore>().TryAcceptAsync(token, cancellationToken);
            });

            var pid = await backend.Task.WaitAsync(Patience, cancellationToken);
            await WaitUntilAsync(async () => await database.ReadAsSuperuserAsync(
                "select coalesce(wait_event_type, '') from pg_stat_activity where pid = @pid", ("pid", pid)) is ["Lock"]);

            whileWaiting?.Invoke();
            gate.SetResult();
            if (firstRollsBack)
                await Assert.ThrowsAsync<RolledBack>(() => a);
            else
                await a;
            return (first, await b);
        }
        finally
        {
            gate.TrySetResult();
            await Task.WhenAll(new Task?[] { a, b }.OfType<Task>()).ContinueWith(static _ => { }, TaskScheduler.Default);
        }
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Patience);
        while (!await condition())
            await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
    }

    private sealed class RolledBack : Exception;
}

/// <summary>
/// The store's pruning (contract.md §2 "for 300 seconds", §5 the scheduler's deletion of records past
/// retention): rows whose expiry has come are deleted, younger ones kept, at whole microseconds (F10).
/// In the non-parallel collection: the prune deletes across the whole table.
/// </summary>
[Collection(TurnstileTable.Name)]
public sealed class TurnstileTokenPruneTests(IdentityDatabase database)
{
    [Fact]
    public async Task ADR_ARCH_055_PruningDeletesTheRowsWhoseExpiryHasCome()
    {
        await EmptyTableAsync(database.Identity);
        var at = TurnstileTokenStoreTests.At;
        var (expiring, younger) = (NewToken(), NewToken());
        var clock = new FakeTimeProvider(at);
        await using var module = Module(database.Identity, new SiteverifyExchanges(), new StubScript(), clock: clock);
        Assert.Equal(TokenAcceptance.Accepted, await AcceptAsync(module, expiring));
        clock.SetUtcNow(at + TimeSpan.FromTicks(10));
        Assert.Equal(TokenAcceptance.Accepted, await AcceptAsync(module, younger));

        clock.SetUtcNow(at.AddSeconds(300) - TimeSpan.FromTicks(10));
        Assert.Equal(0, await PruneAsync(module));
        Assert.Equal(
            new[] { Row(expiring, at), Row(younger, at + TimeSpan.FromTicks(10)) }.Order(StringComparer.Ordinal),
            (await TableAsync(database)).Order(StringComparer.Ordinal));

        clock.SetUtcNow(at.AddSeconds(300));
        Assert.Equal(1, await PruneAsync(module));
        Assert.Null(await RowAsync(database, expiring));
        Assert.Equal([Row(younger, at + TimeSpan.FromTicks(10))], await TableAsync(database));
    }

    /// <summary>
    /// A prune deletes one bounded batch, in ascending order of the hash, and returns how many it
    /// deleted (the maintainer's decision on F17): the scheduler job commits each batch in a unit of work
    /// of its own and calls it again while it returns a full batch.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_APruneDeletesOneBatchInHashOrder()
    {
        await EmptyTableAsync(database.Identity);
        var at = TurnstileTokenStoreTests.At;
        var rows = TurnstileTokenStore.PruneBatchSize + (TurnstileTokenStore.PruneBatchSize / 2);
        await SeedExpiredAsync(rows, at.AddSeconds(-300));
        var ascending = (await TableAsync(database)).Order(StringComparer.Ordinal).ToList();
        await using var module = Module(database.Identity, new SiteverifyExchanges(), new StubScript(), clock: new FakeTimeProvider(at));

        Assert.Equal(TurnstileTokenStore.PruneBatchSize, await PruneAsync(module));
        Assert.Equal(ascending[TurnstileTokenStore.PruneBatchSize..], (await TableAsync(database)).Order(StringComparer.Ordinal));
        Assert.Equal(rows - TurnstileTokenStore.PruneBatchSize, await PruneAsync(module));
        Assert.Equal(0, await PruneAsync(module));
        Assert.Empty(await TableAsync(database));
    }

    /// <summary>
    /// Two prunes at once over the same expired rows (the maintainer's decision on the reviewer's prune
    /// point; ADR-ARCH-057 decision 5): A deletes its batch and holds its unit of work open; B,
    /// meanwhile, skips A's locked rows instead of waiting on them, deletes the rest, and ends; then A
    /// commits. Every expired row is deleted exactly once, by one of them.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_TwoPrunesAtOnceDeleteEveryExpiredRowOnce()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await EmptyTableAsync(database.Identity);
        var at = TurnstileTokenStoreTests.At;
        var rows = TurnstileTokenStore.PruneBatchSize + (TurnstileTokenStore.PruneBatchSize / 2);
        await SeedExpiredAsync(rows, at.AddSeconds(-300));
        await using var moduleA = Module(database.Identity, new SiteverifyExchanges(), new StubScript(), clock: new FakeTimeProvider(at));
        await using var moduleB = Module(database.Identity, new SiteverifyExchanges(), new StubScript(), clock: new FakeTimeProvider(at));
        var deletedByA = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var a = moduleA.InUnitOfWorkAsync(async services =>
        {
            deletedByA.SetResult(await services.GetRequiredService<ITurnstileTokenStore>().PruneExpiredAsync(cancellationToken));
            await release.Task;
        });
        try
        {
            Assert.Equal(TurnstileTokenStore.PruneBatchSize, await deletedByA.Task.WaitAsync(Patience, cancellationToken));
            Assert.Equal(rows - TurnstileTokenStore.PruneBatchSize, await PruneAsync(moduleB).WaitAsync(Patience, cancellationToken));
            Assert.Equal(0, await PruneAsync(moduleB).WaitAsync(Patience, cancellationToken));
            release.SetResult();
            await a.WaitAsync(Patience, cancellationToken);

            Assert.Empty(await TableAsync(database));
        }
        finally
        {
            release.TrySetResult();
            await a.ContinueWith(static _ => { }, TaskScheduler.Default);
        }
    }

    /// <summary>
    /// A prune never waits on a code request: while a unit of work holds an expired row it is renewing,
    /// the prune skips that row, deletes the other expired one, and ends; the renewal then commits.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_APruneSkipsTheExpiredRowACodeRequestHolds()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await EmptyTableAsync(database.Identity);
        var at = TurnstileTokenStoreTests.At;
        var (held, other) = (NewToken(), NewToken());
        await InsertRowAsync(database.Identity, held, at.AddSeconds(-300));
        await InsertRowAsync(database.Identity, other, at.AddSeconds(-300));
        await using var module = Module(database.Identity, new SiteverifyExchanges(), new StubScript(), clock: new FakeTimeProvider(at));
        var accepted = new TaskCompletionSource<TokenAcceptance>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var request = module.InUnitOfWorkAsync(async services =>
        {
            accepted.SetResult(await services.GetRequiredService<ITurnstileTokenStore>().TryAcceptAsync(held, cancellationToken));
            await gate.Task;
        });
        try
        {
            Assert.Equal(TokenAcceptance.Accepted, await accepted.Task.WaitAsync(Patience, cancellationToken));
            Assert.Equal(1, await PruneAsync(module).WaitAsync(Patience, cancellationToken));
            gate.SetResult();
            await request.WaitAsync(Patience, cancellationToken);

            Assert.Equal([Row(held, at)], await TableAsync(database));
            Assert.Null(await RowAsync(database, other));
        }
        finally
        {
            gate.TrySetResult();
            await request.ContinueWith(static _ => { }, TaskScheduler.Default);
        }
    }

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    /// <summary>Writes <paramref name="count"/> rows accepted at <paramref name="at"/>, committed, as <c>saasbtp_identity</c>.</summary>
    private Task<int> SeedExpiredAsync(int count, DateTimeOffset at) =>
        IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.turnstile_tokens (token_hash, accepted_at, expires_at)
            select sha256(convert_to('prune-' || i, 'UTF8')), @at, @expires from generate_series(1, @count) as i
            """,
            ("at", at.ToUniversalTime()),
            ("expires", at.ToUniversalTime().AddSeconds(300)),
            ("count", count));

    private static Task<int> PruneAsync(ModuleServices module) =>
        module.InUnitOfWorkAsync(services =>
            services.GetRequiredService<ITurnstileTokenStore>().PruneExpiredAsync(TestContext.Current.CancellationToken));
}
