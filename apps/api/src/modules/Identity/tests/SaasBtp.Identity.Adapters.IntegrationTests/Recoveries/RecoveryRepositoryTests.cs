using MicroKit.Domain.ValueObjects.Common;
using MicroKit.Persistence.Abstractions;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using SaasBtp.Identity.Adapters.IntegrationTests.Notices;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Testing;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Recoveries;

/// <summary>
/// The recoveries and the waits between two requests on the migrated database, through the module's repository as
/// <c>saasbtp_identity</c> (#281, contract.md §2, ADR-ARCH-056 decision 1), and the one question Identity asks of
/// Access. The database is shared by the assembly: every test reads contacts no other test holds.
/// </summary>
public sealed class RecoveryRepositoryTests(IdentityDatabase database)
{
    private static readonly DateTimeOffset At = new(2026, 12, 14, 10, 15, 30, TimeSpan.Zero);

    private static readonly Actor Person = new("recovery-repository-tests");

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly Contact Phone = NoticeBench.NewPhone();

    private readonly Contact Address = NoticeBench.NewAddress();

    private readonly Contact Added = NoticeBench.NewAddress();

    [Fact]
    public async Task BP002_R10_AnAddedRecoveryIsReadBackPending()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var account = await SeedAsync(Phone, Address);
        Assert.Null(await PendingAsync(module, account));

        var recovery = await AddAsync(module, account, Added);

        var pending = await PendingAsync(module, account);
        Assert.NotNull(pending);
        Assert.Equal((recovery.Id, RecoveryKind.SelfService, true, At.AddDays(7)), (pending.Id, pending.Kind, pending.RemovesFactor, pending.DueAt));
        Assert.Equal((Phone, Phone.Value), (Assert.Single(pending.RemovedContacts), pending.RemovedContacts[0].Value));
        Assert.Equal(
            [$"self_service|email|{Added.Value}|{Added.NormalizedValue}|{recovery.RequesterSession}|{Address.NormalizedValue}|{Person.Value}|1|t"],
            await database.ReadAsSuperuserAsync(
                """
                select concat_ws('|', kind, added_contact_kind, added_contact_value, added_contact_normalized_value, requester_session_id,
                  requester_contact_normalized_value, created_by, aggregate_version, requested_at = created_at and updated_at is null)
                from identity.recoveries where id = @id
                """,
                ("id", recovery.Id.Value)));

        var other = await SeedAsync(NoticeBench.NewPhone());
        Assert.Null(await PendingAsync(module, other));
    }

    /// <summary>
    /// An assisted recovery (#286) is stored with no requester's session nor contact, read back pending and by its identifier,
    /// and refused by the table when its row does not name its requester as its kind does.
    /// </summary>
    [Fact]
    public async Task BP002_R9_AnAssistedRecoveryIsStoredWithNoRequestersSession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var module = ModuleServices.Start(database.Identity);
        var account = await SeedAsync(Phone, Address);
        var recovery = await module.InUnitOfWorkAsync(async services =>
        {
            var held = await services.GetRequiredService<IAccountRepository>().FindByContactAsync(Phone, cancellationToken);
            var asked = Recovery.RequestAssisted(held!, false, Added, Actor.Anonymous, new FakeTimeProvider(At));
            await services.GetRequiredService<IRecoveryRepository>().AddAsync(asked, cancellationToken);
            await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(cancellationToken);
            return asked;
        });

        var pending = await PendingAsync(module, account);
        var found = await module.InUnitOfWorkAsync(services => services.GetRequiredService<IRecoveryRepository>().FindPendingAsync(recovery.Id, cancellationToken));

        Assert.Equal((recovery.Id, RecoveryKind.Assisted), (pending!.Id, pending.Kind));
        Assert.Equal((RecoveryKind.Assisted, null, null, Added), (found!.Kind, found.RequesterSession, found.RequesterContact, found.AddedContact));
        Assert.Equal(new[] { Phone, Address }.ToHashSet(), found.RemovedContacts.ToHashSet());
        foreach (var change in new[]
                 {
                     "kind = 'self_service'", "requester_session_id = gen_random_uuid()", "requester_contact_normalized_value = 'X'",
                     "added_contact_kind = null, added_contact_value = null, added_contact_normalized_value = null",
                 })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() =>
                IdentityDatabase.ExecuteAsync(database.Identity, $"update identity.recoveries set {change} where id = @id", ("id", recovery.Id.Value)));
            Assert.Equal(PostgresErrorCodes.CheckViolation, refused.SqlState);
        }

        // Asked without its record's row, it is no recovery the effect job may meet in the shared database once due (#287).
        await IdentityDatabase.ExecuteAsync(database.Identity, "delete from identity.recoveries where id = @id", ("id", recovery.Id.Value));
    }

    /// <summary>BP002-R12: the unique key refuses a second pending recovery, and admits one once the first has ended.</summary>
    [Fact]
    public async Task BP002_R12_AnAccountHasAtMostOnePendingRecovery()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var account = await SeedAsync(Phone, Address);
        var first = await AddAsync(module, account, null);

        Exception? cause = await Assert.ThrowsAsync<PersistenceException>(() => AddAsync(module, account, null));
        while (cause is not null and not PostgresException)
            cause = cause.InnerException;
        var refused = Assert.IsType<PostgresException>(cause);
        Assert.Equal((PostgresErrorCodes.UniqueViolation, "ux_recoveries__account_id"), (refused.SqlState, refused.ConstraintName));

        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            "update identity.recoveries set outcome = 'cancelled', ended_at = @at where id = @id",
            ("at", At.AddHours(1)), ("id", first.Id.Value));
        Assert.Null(await PendingAsync(module, account));

        var second = await AddAsync(module, account, null);
        Assert.Equal(second.Id, (await PendingAsync(module, account))?.Id);
    }

    /// <summary>ADR-ARCH-056 decision 1: the wait refuses until its end, and is none without a stop or 30 days after the last.</summary>
    [Fact]
    public async Task ADR_ARCH_056_Decision1_TheWaitOfAContactRefusesUntilItsEnd()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var contact = Address.NormalizedValue;
        Assert.Null(await HoldAsync(module, contact, At));
        Assert.Null(await HoldAsync(module, contact, At));
        Assert.Equal(
            ["0"], await database.ReadAsSuperuserAsync("select stops::text from identity.recovery_waits where normalized_value = @contact", ("contact", contact)));

        await WaitAsync(contact, until: At.AddHours(2), endedAt: At);
        Assert.Equal(At.AddHours(2), await HoldAsync(module, contact, At.AddHours(2).AddSeconds(-1)));
        Assert.Null(await HoldAsync(module, contact, At.AddHours(2)));
        Assert.Null(await HoldAsync(module, Phone.NormalizedValue, At.AddHours(1)));

        // A wait longer than the reset, which no rule writes, shows that the reset ends it.
        await WaitAsync(contact, until: At.AddDays(40), endedAt: At);
        Assert.Equal(At.AddDays(40), await HoldAsync(module, contact, At.AddDays(30).AddSeconds(-1)));
        Assert.Null(await HoldAsync(module, contact, At.AddDays(30)));
    }

    /// <summary>ADR-ARCH-057 decision 5 (c): two requests through one contact take its wait one after the other, its first row included.</summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision5_TheWaitIsHeldUntilTheUnitOfWorkEnds()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var contact = Address.NormalizedValue;
        using var named = new NamedPool(database, "recovery-wait");
        await using var first = ModuleServices.Start(database.Identity);
        await using var second = ModuleServices.Start(named.ConnectionString);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var holding = first.InUnitOfWorkAsync(async services =>
        {
            await services.GetRequiredService<IRecoveryRepository>().HoldSelfServiceWaitAsync(contact, At, cancellationToken);
            held.SetResult();
            await release.Task.WaitAsync(Patience, cancellationToken);
        });
        await held.Task.WaitAsync(Patience, cancellationToken);
        var waiting = HoldAsync(second, contact, At);
        try
        {
            await Rows.WaitingOnALockAsync(database, named.ApplicationName);
            Assert.False(waiting.IsCompleted);
        }
        finally
        {
            release.SetResult();
        }

        await holding;
        Assert.Null(await waiting.WaitAsync(Patience, cancellationToken));
    }

    /// <summary>ADR-ARCH-054 decision 1: whether an account has a profile, read through Access's one function.</summary>
    [Fact]
    public async Task ADR_ARCH_054_Decision1_AnAccountsProfileIsReadThroughAccesssFunction()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var with = await SeedAsync(Phone);
        var without = await SeedAsync(Address);
        await IdentityDatabase.ExecuteAsync(
            database.Superuser,
            "insert into access.profiles (id, user_id, created_at, created_by, aggregate_version) values (@id, @user, now(), 'recovery-tests', 1)",
            ("id", Guid.CreateVersion7()), ("user", with.Value));

        Assert.True(await ExistsAsync(with));
        Assert.False(await ExistsAsync(without));

        Task<bool> ExistsAsync(AccountId account) => module.InUnitOfWorkAsync(services =>
            services.GetRequiredService<IAccountProfileQueries>().ExistsAsync(account, TestContext.Current.CancellationToken));
    }

    private async Task<AccountId> SeedAsync(params Contact[] held) =>
        new(await IdentityAccounts.SeedAsync(database.Identity, At.AddDays(-1), Seeded(held[0]), [.. held.Skip(1).Select(Seeded)]));

    private static SeededContact Seeded(Contact contact) =>
        new(contact.Kind == ContactKind.Phone ? "phone" : "email", contact.Value, contact.NormalizedValue);

    /// <summary>Asks a recovery that removes <see cref="Phone"/> and the factor, through <see cref="Address"/>, and commits it.</summary>
    private Task<Recovery> AddAsync(ModuleServices module, AccountId id, Contact? added) =>
        module.InUnitOfWorkAsync(async services =>
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var accounts = services.GetRequiredService<IAccountRepository>();
            Assert.True(await accounts.HoldForChangeAsync(id, cancellationToken));
            var account = await accounts.FindAsync(id, cancellationToken);
            var recovery = Recovery.RequestSelfService(
                account!, [Phone], removesFactor: true, added, Guid.CreateVersion7(), Address.NormalizedValue, Person, new FakeTimeProvider(At));
            await services.GetRequiredService<IRecoveryRepository>().AddAsync(recovery, cancellationToken);

            // ExecuteAsync commits without a flush; a signed-in operation's store flushes as here (SessionStore).
            await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(cancellationToken);
            return recovery;
        });

    private static Task<PendingRecovery?> PendingAsync(ModuleServices module, AccountId account) =>
        module.InUnitOfWorkAsync(services =>
            services.GetRequiredService<IRecoveryRepository>().PendingAsync(account, TestContext.Current.CancellationToken));

    private static Task<DateTimeOffset?> HoldAsync(ModuleServices module, string contact, DateTimeOffset now) =>
        module.InUnitOfWorkAsync(services =>
            services.GetRequiredService<IRecoveryRepository>().HoldSelfServiceWaitAsync(contact, now, TestContext.Current.CancellationToken));

    private Task<int> WaitAsync(string contact, DateTimeOffset until, DateTimeOffset endedAt) =>
        IdentityDatabase.ExecuteAsync(
            database.Identity,
            "update identity.recovery_waits set stops = 1, waits_until = @until, last_ended_at = @ended where normalized_value = @contact",
            ("until", until), ("ended", endedAt), ("contact", contact));
}
