using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using OpenIddict.Server;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Adapters.IntegrationTests.Scheduling;
using SaasBtp.Identity.Adapters.Persistence.Accounts;
using SaasBtp.Identity.Adapters.Scheduling;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Factors;
using SaasBtp.Identity.Features.Ports;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Erasure;

/// <summary>
/// The erasure of an account's factor proofs, factor failures and ended recoveries (#406, ADR-ARCH-079 decisions 4 and
/// 5): those that serve nothing are deleted by the scheduler under their account's row, and none ends a lock early.
/// </summary>
[Collection(Erasures.Name)]
public sealed class AccountRecordErasureTests(IdentityDatabase database)
{
    private const string Job = nameof(AccountRecordErasureJob);

    private const string Contact = "AWA@EXAMPLE.CI";

    private static readonly DateTimeOffset At = new(2026, 12, 19, 10, 15, 30, TimeSpan.Zero);

    private static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(30);

    private static readonly TimeSpan Kept = TimeSpan.FromDays(90);

    private static readonly TimeSpan Microsecond = TimeSpan.FromMicroseconds(1);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ADR_ARCH_079_AUsedOrExpiredProofIsErasedAndOneThatStillServesIsKept()
    {
        var account = await Rows.AccountAsync(database);
        await InsertProofAsync(account, At.AddMinutes(-1), usedAt: At);
        await InsertProofAsync(account, At - FactorProof.Lifetime);
        var serving = await InsertProofAsync(account, At - FactorProof.Lifetime + Microsecond);
        await using var module = Module();

        await RunJobAsync(module, Job);

        Assert.Equal([serving.ToString()], await IdsAsync("factor_proofs", account));
    }

    [Fact]
    public async Task ADR_ARCH_079_AFailureIsErasedOnceItsSessionIsPastItsWholeLifeAndItsLockOver()
    {
        var account = await Rows.AccountAsync(database);
        await InsertFailureAsync(account, Guid.NewGuid(), At - SessionLifetime);
        var within = await InsertFailureAsync(account, Guid.NewGuid(), At - SessionLifetime + Microsecond);
        var locking = await InsertFailureAsync(account, Guid.NewGuid(), At - SessionLifetime, lockedUntil: At + Microsecond);
        await InsertFailureAsync(account, Guid.NewGuid(), At - SessionLifetime, lockedUntil: At);
        await using var module = Module();

        await RunJobAsync(module, Job);

        Assert.Equal(new[] { within.ToString(), locking.ToString() }.Order(StringComparer.Ordinal), await IdsAsync("factor_failures", account));
    }

    /// <summary>ADR-ARCH-047 decision 3: a live session's five failures retire it, and a contact's lock runs, after a run as before.</summary>
    [Fact]
    public async Task ADR_ARCH_047_NoErasureEndsALockOfTheFactorEarly()
    {
        var account = await Rows.AccountAsync(database);
        var session = Guid.NewGuid();
        for (var failure = 0; failure < 5; failure++)
            await InsertFailureAsync(account, session, At.AddDays(-29).AddMinutes(failure));
        var until = At.AddHours(1);
        await InsertFailureAsync(account, Guid.NewGuid(), until - FactorLocks.ContactLockDuration, lockedUntil: until);
        await using var module = Module();
        var before = await StateAsync();

        await RunJobAsync(module, Job);

        Assert.Equal((5, (DateTimeOffset?)until), (before.SessionFailures, before.ContactLockedUntil));
        Assert.Equal(before, await StateAsync());

        Task<FactorLockState> StateAsync() => module.InUnitOfWorkAsync(services =>
            services.GetRequiredService<IFactorStore>().LockStateAsync(new AccountId(account), session, Contact, At, Token));
    }

    /// <summary>A session's lifetime set under the 24 hours a contact's failures are counted over does not shorten them.</summary>
    [Fact]
    public async Task ADR_ARCH_047_AFailureWithinTheContactsWindowIsKeptWhateverTheSessionsLifetime()
    {
        var account = await Rows.AccountAsync(database);
        await InsertFailureAsync(account, Guid.NewGuid(), At - FactorLocks.ContactWindow);
        var counted = await InsertFailureAsync(account, Guid.NewGuid(), At - FactorLocks.ContactWindow + Microsecond);
        await using var module = Module(TimeSpan.FromHours(1));

        await RunJobAsync(module, Job);

        Assert.Equal([counted.ToString()], await IdsAsync("factor_failures", account));
    }

    [Fact]
    public async Task ADR_ARCH_079_ARecoveryIsErasedWithItsRemovals90DaysAfterItsEndAndNeverWhilePending()
    {
        var account = await Rows.AccountAsync(database);
        var ended = await InsertRecoveryAsync(account, At - Kept);
        var within = await InsertRecoveryAsync(account, At - Kept + Microsecond);
        var pending = await InsertRecoveryAsync(account, null);
        await using var module = Module();

        await RunJobAsync(module, Job);

        Assert.Equal(new[] { within.ToString(), pending.ToString() }.Order(StringComparer.Ordinal), await IdsAsync("recoveries", account));
        Assert.Equal(["2"], await database.ReadAsSuperuserAsync(
            "select count(*)::text from identity.recovery_removals where recovery_id = any(@ids)", ("ids", new[] { ended, within, pending })));
    }

    [Fact]
    public async Task ADR_ARCH_079_AnAccountAnotherUnitOfWorkHoldsIsLeftToTheNextRun()
    {
        var (held, free) = (await Rows.AccountAsync(database), await Rows.AccountAsync(database));
        await InsertProofAsync(held, At, usedAt: At);
        await InsertProofAsync(free, At, usedAt: At);
        await using var module = Module();

        await module.InUnitOfWorkAsync(async services =>
        {
            await Rows.LockAccountAsync(services, held);
            await RunJobAsync(module, Job);
        });

        Assert.Single(await IdsAsync("factor_proofs", held));
        Assert.Empty(await IdsAsync("factor_proofs", free));
        await RunJobAsync(module, Job);
        Assert.Empty(await IdsAsync("factor_proofs", held));
    }

    [Fact]
    public async Task ADR_ARCH_079_AFullBatchOfAccountsIsRunAgain()
    {
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            "delete from identity.factor_proofs; delete from identity.factor_failures; delete from identity.recoveries where ended_at is not null");
        await IdentityDatabase.ExecuteAsync(
            database.Superuser,
            """
            with account as (
              insert into identity.accounts
              select seeded.*
              from identity.accounts as template, generate_series(1, @count) as i,
                lateral jsonb_populate_record(template, jsonb_build_object('id', md5(@template::text || i)::uuid, 'user_name', null, 'normalized_user_name', null)) as seeded
              where template.id = @template
              returning id)
            insert into identity.factor_proofs (id, account_id, session_id, operation, proved_at, used_at)
            select gen_random_uuid(), id, gen_random_uuid(), 'removeFactor', @at, @at from account
            """,
            ("template", await Rows.AccountAsync(database)), ("count", AccountRecordErasure.BatchSize + 1), ("at", At));
        var transactions = new TransactionCounter();
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At), configure: transactions.AddTo);

        await RunJobAsync(module, Job);

        Assert.Empty(await database.ReadAsSuperuserAsync("select id::text from identity.factor_proofs"));
        Assert.Equal(2, transactions.Started);
    }

    private ModuleServices Module(TimeSpan? sessionLifetime = null) =>
        SchedulerHarness.Module(
            database.Identity,
            new FakeTimeProvider(At),
            configure: services => services.Configure<OpenIddictServerOptions>(options => options.RefreshTokenLifetime = sessionLifetime ?? SessionLifetime));

    private Task<List<string>> IdsAsync(string table, Guid account) =>
        database.ReadAsSuperuserAsync($"select id::text from identity.{table} where account_id = @account order by id::text collate \"C\"", ("account", account));

    private async Task<Guid> InsertProofAsync(Guid account, DateTimeOffset provedAt, DateTimeOffset? usedAt = null)
    {
        var id = Guid.CreateVersion7();
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.factor_proofs (id, account_id, session_id, operation, target, proved_at, used_at)
            values (@id, @account, @session, 'addContact', @target, @proved, @used)
            """,
            ("id", id), ("account", account), ("session", Guid.NewGuid()), ("target", Contact), ("proved", provedAt), ("used", usedAt));
        return id;
    }

    private async Task<Guid> InsertFailureAsync(Guid account, Guid session, DateTimeOffset failedAt, DateTimeOffset? lockedUntil = null)
    {
        var id = Guid.CreateVersion7();
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.factor_failures (id, account_id, session_id, contact, failed_at, contact_locked_until)
            values (@id, @account, @session, @contact, @failed, @locked)
            """,
            ("id", id), ("account", account), ("session", session), ("contact", Contact), ("failed", failedAt), ("locked", lockedUntil));
        return id;
    }

    private async Task<Guid> InsertRecoveryAsync(Guid account, DateTimeOffset? endedAt)
    {
        var id = Guid.CreateVersion7();
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.recoveries
              (id, account_id, kind, removes_factor, requester_session_id, requester_contact_normalized_value,
               requested_at, due_at, outcome, ended_at, created_at, created_by, aggregate_version)
            values (@id, @account, 'self_service', false, @session, @contact, @asked, @due, @outcome, @ended, @asked, 'erasure-tests', 1);
            insert into identity.recovery_removals (id, recovery_id, kind, value, normalized_value)
            values (@removal, @id, 'email', @contact, @contact);
            """,
            ("id", id), ("account", account), ("session", Guid.NewGuid()), ("contact", Contact), ("asked", At.AddYears(-1)),
            ("due", At.AddYears(-1).AddDays(7)), ("outcome", endedAt is null ? null : "cancelled"), ("ended", endedAt), ("removal", Guid.CreateVersion7()));
        return id;
    }
}
