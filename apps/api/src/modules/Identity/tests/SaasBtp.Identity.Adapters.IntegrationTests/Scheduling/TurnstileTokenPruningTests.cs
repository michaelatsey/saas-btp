using Microsoft.Extensions.Time.Testing;
using Npgsql;
using SaasBtp.Identity.Adapters.Persistence.TurnstileTokens;
using SaasBtp.Identity.Adapters.Scheduling;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;
using static SaasBtp.Identity.Adapters.IntegrationTests.TurnstileHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Scheduling;

/// <summary>
/// The scheduler's Turnstile job (#266 Done when 5, contract.md §5): it prunes the expired accepted
/// tokens through the store, each batch in a unit of work of its own, again while a full batch comes
/// back, so that one run deletes every expired row it finds unlocked; a row another transaction holds is
/// left to a later run; a row not yet expired is kept.
/// </summary>
/// <remarks>
/// In the non-parallel collection, each test emptying the table first: the job deletes across the
/// whole table, and the count of its units of work depends on every expired row there.
/// </remarks>
[Collection(TurnstileTable.Name)]
public sealed class TurnstileTokenPruningTests(IdentityDatabase database)
{
    private const string Job = nameof(TurnstileTokenPruning);

    private static readonly DateTimeOffset At = TurnstileTokenStoreTests.At;

    [Fact]
    public async Task ContractSection5_EveryExpiredTurnstileRowIsDeletedByTheNextRun()
    {
        await EmptyTableAsync(database.Identity);
        await SeedExpiredAsync(2 * TurnstileTokenStore.PruneBatchSize + 500);
        var young = NewToken();
        await InsertRowAsync(database.Identity, young, At);
        var transactions = new TransactionCounter();
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At), configure: transactions.AddTo);

        await RunJobAsync(module, Job);

        Assert.Equal([Row(young, At)], await TableAsync(database));
        Assert.Equal(3, transactions.Started);
    }

    [Fact]
    public async Task ContractSection5_ExactlyAFullBatchIsFollowedByAnEmptyOne()
    {
        await EmptyTableAsync(database.Identity);
        await SeedExpiredAsync(TurnstileTokenStore.PruneBatchSize);
        var transactions = new TransactionCounter();
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At), configure: transactions.AddTo);

        await RunJobAsync(module, Job);

        Assert.Empty(await TableAsync(database));
        Assert.Equal(2, transactions.Started);
    }

    /// <summary>
    /// A row another transaction holds is skipped, without waiting, and the others are deleted; the first
    /// run after the holder lets it go deletes it.
    /// </summary>
    [Fact]
    public async Task ContractSection5_AnExpiredRowHeldByAnotherUnitOfWorkIsDeletedByTheFirstRunThatFindsItUnlocked()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await EmptyTableAsync(database.Identity);
        var (held, first, second) = (NewToken(), NewToken(), NewToken());
        foreach (var token in new[] { held, first, second })
            await InsertRowAsync(database.Identity, token, At.AddSeconds(-300));
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));

        await using var holder = new NpgsqlConnection(database.Identity);
        await holder.OpenAsync(cancellationToken);
        await using var hold = await holder.BeginTransactionAsync(cancellationToken);
        await using (var select = new NpgsqlCommand("select token_hash from identity.turnstile_tokens where token_hash = @hash for update", holder, hold))
        {
            select.Parameters.AddWithValue("hash", Hash(held));
            await select.ExecuteScalarAsync(cancellationToken);
        }

        await RunJobAsync(module, Job);
        Assert.Equal([Row(held, At.AddSeconds(-300))], await TableAsync(database));

        await hold.RollbackAsync(cancellationToken);
        await RunJobAsync(module, Job);
        Assert.Empty(await TableAsync(database));
    }

    /// <summary>Writes <paramref name="count"/> rows that expired at <see cref="At"/>, committed, as <c>saasbtp_identity</c>.</summary>
    private Task<int> SeedExpiredAsync(int count) =>
        IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.turnstile_tokens (token_hash, accepted_at, expires_at)
            select sha256(convert_to('scheduler-prune-' || i, 'UTF8')), @at, @expires from generate_series(1, @count) as i
            """,
            ("at", At.AddSeconds(-300).ToUniversalTime()),
            ("expires", At.ToUniversalTime()),
            ("count", count));
}
