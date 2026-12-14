using MicroKit.Domain.ValueObjects.Common;
using MicroKit.Persistence.Abstractions;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Testing;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// The accounts and their contacts on PostgreSQL migrated by the runner, through the module's
/// repository as <c>saasbtp_identity</c>: two accounts never hold one normalized contact, whatever
/// its writing, even when created at once (INV-ACCESS-10, contract.md §5 "A creation confirmed twice
/// at once"); a lookup by a contact however written finds its account, and none for an unheld
/// contact (contract.md §9); the account row is a valid Identity user with its creation audit.
/// </summary>
/// <remarks>
/// The database is shared by the assembly: every test reads contacts no other test holds (a random
/// mobile number, an e-mail address with a random local part).
/// </remarks>
public sealed class AccountRepositoryTests(IdentityDatabase database)
{
    private static readonly Actor Creator = new("account-repository-tests");

    /// <summary>A nonzero offset, at microsecond precision, timestamptz's.</summary>
    private static readonly DateTimeOffset At = new DateTimeOffset(2026, 11, 29, 11, 42, 7, TimeSpan.FromHours(2)).AddTicks(1_234_560);

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>
    /// ADR-ARCH-057 decision 5 (e): a sign-in holds the account's row shared. It does not wait behind
    /// another sign-in's hold, and waits behind a unit of work that changes the account.
    /// </summary>
    [Theory]
    [InlineData("for share", false)]
    [InlineData("for update", true)]
    public async Task ADR_ARCH_057_Decision5_HoldingAnAccountWaitsOnlyBehindAChange(string held, bool waits)
    {
        using var named = new NamedPool(database, "account-hold");
        await using var module = ModuleServices.Start(named.ConnectionString);
        var account = await module.InUnitOfWorkAsync(services => CreateAsync(services, TwoWritings("email").Item1));
        await using var other = await Held.BeginAsync(database.Identity);
        await other.ExecuteAsync($"select id from identity.accounts where id = @id {held}", ("id", account.Id.Value));

        var hold = module.InUnitOfWorkAsync(services =>
            services.GetRequiredService<IAccountRepository>().HoldAsync(account.Id, TestContext.Current.CancellationToken).AsTask());
        if (waits)
        {
            await Rows.WaitingOnALockAsync(database, named.ApplicationName);
            await other.DisposeAsync();
        }

        Assert.True(await hold.WaitAsync(Patience, TestContext.Current.CancellationToken));
    }

    /// <summary>The hold of an ending of sessions, or of a change, excludes a sign-in's and every other.</summary>
    [Theory]
    [InlineData("for share")]
    [InlineData("for update")]
    public async Task ADR_ARCH_057_Decision5_HoldingAnAccountForAChangeWaitsBehindEveryHold(string held)
    {
        using var named = new NamedPool(database, "account-change");
        await using var module = ModuleServices.Start(named.ConnectionString);
        var account = await module.InUnitOfWorkAsync(services => CreateAsync(services, TwoWritings("email").Item1));
        await using var other = await Held.BeginAsync(database.Identity);
        await other.ExecuteAsync($"select id from identity.accounts where id = @id {held}", ("id", account.Id.Value));

        var hold = module.InUnitOfWorkAsync(services =>
            services.GetRequiredService<IAccountRepository>().HoldForChangeAsync(account.Id, TestContext.Current.CancellationToken).AsTask());
        await Rows.WaitingOnALockAsync(database, named.ApplicationName);
        await other.DisposeAsync();

        Assert.True(await hold.WaitAsync(Patience, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task HoldingForAChangeAnAccountThatDoesNotExistAnswersFalseAndOutsideAUnitOfWorkIsRefused()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var none = AccountId.New(At);

        Assert.False(await module.InUnitOfWorkAsync(services =>
            services.GetRequiredService<IAccountRepository>().HoldForChangeAsync(none, TestContext.Current.CancellationToken).AsTask()));
        await using var scope = module.Scope();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<IAccountRepository>().HoldForChangeAsync(none, TestContext.Current.CancellationToken).AsTask());
    }

    /// <summary>By its identifier, the account its contact finds, and no other.</summary>
    [Fact]
    public async Task AnAccountIsFoundByItsIdentifier()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var created = await module.InUnitOfWorkAsync(services => CreateAsync(services, TwoWritings("email").Item1));
        await module.InUnitOfWorkAsync(services => CreateAsync(services, TwoWritings("phone").Item1));

        var (byId, byContact, none) = await module.InUnitOfWorkAsync(async services =>
        {
            var accounts = services.GetRequiredService<IAccountRepository>();
            return (
                await accounts.FindAsync(created.Id, TestContext.Current.CancellationToken),
                await accounts.FindByContactAsync(created.Contacts[0].Contact, TestContext.Current.CancellationToken),
                await accounts.FindAsync(AccountId.New(At), TestContext.Current.CancellationToken));
        });

        Assert.NotNull(byId);
        Assert.False(byId.IsNew);
        Assert.Equal(created.Id, byId.Id);
        Assert.Equal(byContact!.Contacts, byId.Contacts);
        Assert.Equal((byContact.CreatedAt, byContact.CreatedBy), (byId.CreatedAt, byId.CreatedBy));
        Assert.Null(none);
    }

    [Fact]
    public async Task HoldingAnAccountThatDoesNotExistAnswersFalseAndOutsideAUnitOfWorkIsRefused()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var none = AccountId.New(At);

        Assert.False(await module.InUnitOfWorkAsync(services =>
            services.GetRequiredService<IAccountRepository>().HoldAsync(none, TestContext.Current.CancellationToken).AsTask()));
        await using var scope = module.Scope();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<IAccountRepository>().HoldAsync(none, TestContext.Current.CancellationToken).AsTask());
    }

    [Theory]
    [InlineData("phone")]
    [InlineData("email")]
    public async Task INV_ACCESS_10_TheSecondInsertOfOneNormalizedContactFails(string kind)
    {
        var (writing, otherWriting) = TwoWritings(kind);
        await using var module = ModuleServices.Start(database.Identity);
        var first = await module.InUnitOfWorkAsync(services => CreateAsync(services, writing));
        Account? second = null;

        var exception = await Assert.ThrowsAsync<PersistenceException>(() => module.InUnitOfWorkAsync(async services =>
        {
            second = Create(services, otherWriting);
            await AddAndFlushAsync(services, second);
        }));

        AssertUniqueViolation(exception);
        Assert.NotNull(second);
        Assert.Equal(first.Contacts[0].Contact, second.Contacts[0].Contact);
        Assert.Equal(
            [first.Id.Value.ToString()],
            await database.ReadAsSuperuserAsync(
                "select account_id::text from identity.contacts where normalized_value = @value",
                ("value", first.Contacts[0].Contact.NormalizedValue)));
        Assert.Equal(["0"], await CountAccountsAsync(second.Id));
    }

    /// <summary>
    /// A holds its transaction open after flushing its account; B, holding the same contact, waits on
    /// A's unique index entry, then fails on the unique key once A commits; one account remains.
    /// </summary>
    [Fact]
    public async Task INV_ACCESS_10_TwoCreationsAtOnceLeaveOneAccount()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var (writing, otherWriting) = TwoWritings("phone");
        await using var module = ModuleServices.Start(database.Identity);
        var flushed = new TaskCompletionSource<Account>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Account? second = null;

        var a = module.InUnitOfWorkAsync(async services =>
        {
            flushed.SetResult(await CreateAsync(services, writing));
            await gate.Task;
        });
        Task? b = null;
        try
        {
            var first = await flushed.Task.WaitAsync(Patience, cancellationToken);

            b = module.InUnitOfWorkAsync(async services =>
            {
                var context = services.GetRequiredService<IdentityStoreDbContext>();
                backend.SetResult(await context.Database.SqlQuery<int>($"select pg_backend_pid() as \"Value\"").SingleAsync(cancellationToken));
                second = Create(services, otherWriting);
                await AddAndFlushAsync(services, second);
            });

            var pid = await backend.Task.WaitAsync(Patience, cancellationToken);
            await WaitUntilAsync(async () => await database.ReadAsSuperuserAsync(
                "select coalesce(wait_event_type, '') from pg_stat_activity where pid = @pid", ("pid", pid)) is ["Lock"]);

            gate.SetResult();
            await a;
            AssertUniqueViolation(await Assert.ThrowsAsync<PersistenceException>(() => b));

            // Read from fresh connections, once both transactions ended.
            Assert.NotNull(second);
            Assert.Equal(["1"], await CountAccountsAsync(first.Id));
            Assert.Equal(["0"], await CountAccountsAsync(second.Id));
            Assert.Equal(
                [first.Id.Value.ToString()],
                await database.ReadAsSuperuserAsync(
                    "select account_id::text from identity.contacts where normalized_value = @value",
                    ("value", first.Contacts[0].Contact.NormalizedValue)));
        }
        finally
        {
            // A failed observation never leaves A's transaction open, nor B waiting on it.
            gate.TrySetResult();
            await Task.WhenAll(new[] { a, b }.OfType<Task>()).ContinueWith(static _ => { }, TaskScheduler.Default);
        }
    }

    /// <summary>The account row carries its creation audit, and no modification audit (sql.md "Audit / lifecycle").</summary>
    [Fact]
    public async Task ACreatedAccountRowCarriesItsCreationAudit()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var account = await module.InUnitOfWorkAsync(services => CreateAsync(services, NewEmail()));

        var row = await database.ReadAsSuperuserAsync(
            """
            select to_char(created_at at time zone 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US') || '|' || created_by
                   || '|' || coalesce(updated_at::text, 'null') || '|' || coalesce(updated_by, 'null')
            from identity.accounts where id = @id
            """,
            ("id", account.Id.Value));

        Assert.Equal([$"{At.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss.ffffff}|{Creator.Value}|null|null"], row);
    }

    /// <summary>
    /// The account's audit columns have no database default (sql.md "Audit / lifecycle": the values
    /// come from the domain; the maintainer's decision on F7): MappingMatchesMigratedSchema compares
    /// no default, and the repository always writes them, so this reads the migrated schema itself.
    /// The creation pair is required (0010), the update pair nullable until the first modification.
    /// </summary>
    [Fact]
    public async Task TheAccountAuditColumnsHaveNoDatabaseDefault()
    {
        var columns = await database.ReadAsSuperuserAsync(
            """
            select column_name || ':' || is_nullable || ':' || coalesce(column_default, 'none')
            from information_schema.columns
            where table_schema = 'identity' and table_name = 'accounts'
              and column_name in ('created_at', 'created_by', 'updated_at', 'updated_by')
            order by column_name
            """);

        Assert.Equal(["created_at:NO:none", "created_by:NO:none", "updated_at:YES:none", "updated_by:YES:none"], columns);
    }

    /// <summary>
    /// An account row never lacks its creation audit (sql.md "Audit / lifecycle"): the database refuses
    /// either creation column set to null, whoever writes it.
    /// </summary>
    [Theory]
    [InlineData("created_at")]
    [InlineData("created_by")]
    public async Task TheAccountsTableRefusesAnAccountWithoutItsCreationAudit(string column)
    {
        var email = NewEmail();
        var id = await IdentityAccounts.SeedAsync(database.Identity, At, new SeededContact("email", email, email.ToUpperInvariant()));

        var refused = await Assert.ThrowsAsync<PostgresException>(() => IdentityDatabase.ExecuteAsync(
            database.Superuser, $"update identity.accounts set {column} = null where id = @id", ("id", id)));

        Assert.Equal(PostgresErrorCodes.NotNullViolation, refused.SqlState);
        Assert.Equal(column, refused.ColumnName);
    }

    /// <summary>The account row is an Identity user Identity's own manager accepts.</summary>
    [Fact]
    public async Task AnAddedAccountIsAValidIdentityUser()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var account = await module.InUnitOfWorkAsync(services => CreateAsync(services, NewEmail()));

        await module.InUnitOfWorkAsync(async services =>
        {
            var users = services.GetRequiredService<UserManager<AccountUser>>();
            var user = await users.FindByIdAsync(account.Id.Value.ToString());

            Assert.NotNull(user);
            Assert.True(await users.GetLockoutEnabledAsync(user));
            var updated = await users.UpdateAsync(user);
            Assert.True(updated.Succeeded, string.Join("; ", updated.Errors.Select(error => $"{error.Code}: {error.Description}")));
        });
    }

    /// <summary>Only the account <see cref="Account.Create"/> returned is inserted: a rebuilt one is refused, whatever its identifier.</summary>
    [Fact]
    public async Task AddAsyncRefusesAnAccountNotNewlyCreated()
    {
        await using var module = ModuleServices.Start(database.Identity);
        Account? restored = null;

        await Assert.ThrowsAsync<ArgumentException>(() => module.InUnitOfWorkAsync(async services =>
        {
            var contact = Read(services, NewEmail());
            restored = Account.Restore(AccountId.New(At), At, Creator, null, null, [new AccountContact(contact, At)]);
            await AddAndFlushAsync(services, restored);
        }));

        Assert.NotNull(restored);
        Assert.Equal(["0"], await CountAccountsAsync(restored.Id));
        Assert.Equal(
            ["0"],
            await database.ReadAsSuperuserAsync(
                "select count(*)::text from identity.contacts where normalized_value = @value",
                ("value", restored.Contacts[0].Contact.NormalizedValue)));
    }

    [Fact]
    public async Task ALookupByAContactHoweverWrittenFindsItsAccount()
    {
        var mobile = NewMobile();
        // Côte d'Ivoire's ten-digit numbers keep their leading 0 in E.164 (ADR-ARCH-052 decision 1).
        var e164 = "+225" + mobile;
        var email = $"Awa.{Guid.NewGuid():N}@Example.ci";
        var id = await IdentityAccounts.SeedAsync(
            database.Identity,
            At,
            new SeededContact("phone", e164, e164),
            new SeededContact("email", email, email.ToUpperInvariant()));
        await using var module = ModuleServices.Start(database.Identity);

        foreach (var writing in new[] { Spaced(mobile), mobile, email.ToLowerInvariant(), email.ToUpperInvariant() })
        {
            var found = await FindAsync(module, writing);

            Assert.NotNull(found);
            Assert.Equal(id, found.Id.Value);
            Assert.Equal([e164, email], found.Contacts.Select(held => held.Contact.Value).Order(StringComparer.Ordinal));
            Assert.All(found.Contacts, held => Assert.Equal(At, held.ConfirmedAt));
            Assert.Equal(At, found.CreatedAt);
            Assert.Equal(IdentityAccounts.SeededBy, found.CreatedBy.Value);
            Assert.Null(found.UpdatedAt);
            Assert.Null(found.UpdatedBy);
            Assert.False(found.IsNew);
        }

        var updatedAt = At.AddHours(1);
        await IdentityDatabase.ExecuteAsync(
            database.Superuser,
            "update identity.accounts set updated_at = @at, updated_by = @by where id = @id",
            ("at", updatedAt.ToUniversalTime()), ("by", "account-repository-tests-updater"), ("id", id));
        var modified = await FindAsync(module, email);
        Assert.NotNull(modified);
        Assert.Equal(updatedAt, modified.UpdatedAt);
        Assert.Equal("account-repository-tests-updater", modified.UpdatedBy?.Value);

        Assert.Null(await FindAsync(module, NewEmail()));
        Assert.Null(await FindAsync(module, NewMobile()));
    }

    [Fact]
    public async Task AnAddedAccountIsFoundWithItsContacts()
    {
        var mobile = NewMobile();
        await using var module = ModuleServices.Start(database.Identity);
        var added = await module.InUnitOfWorkAsync(services => CreateAsync(services, mobile));

        var found = await FindAsync(module, Spaced(mobile));

        Assert.NotNull(found);
        Assert.Equal(added.Id, found.Id);
        Assert.Equal(added.Contacts, found.Contacts);
        Assert.Equal(added.Contacts[0].Contact.Value, found.Contacts[0].Contact.Value);
        Assert.Equal(TimeSpan.Zero, found.Contacts[0].ConfirmedAt.Offset);
        Assert.Equal(At, found.CreatedAt);
        Assert.Equal(TimeSpan.Zero, found.CreatedAt.Offset);
        Assert.Equal(Creator, found.CreatedBy);
        Assert.Null(found.UpdatedAt);
        Assert.Null(found.UpdatedBy);
        Assert.False(found.IsNew);
    }

    /// <summary>
    /// An address the reader accepts is stored as entered, not composed: the longest one ADR-ARCH-067
    /// reads, 254 code units as entered, its domain of decomposed accented letters, found again by its
    /// composed writing.
    /// </summary>
    [Fact]
    public async Task AnAddressWithDecomposedLettersIsStoredAsEnteredAndFound()
    {
        var entered = AddressWithDecomposedLetters(length: 254);
        Assert.NotEqual(entered, entered.Normalize());
        await using var module = ModuleServices.Start(database.Identity);

        var added = await module.InUnitOfWorkAsync(services => CreateAsync(services, entered));
        var found = await FindAsync(module, entered.Normalize());

        Assert.NotNull(found);
        Assert.Equal(added.Id, found.Id);
        Assert.Equal(entered, found.Contacts[0].Contact.Value);
    }

    /// <summary>
    /// An address over 254 code units as entered is refused by the module's reader (ADR-ARCH-067), over
    /// the 256 at which the container's own normalizer throws from ASP.NET Core 10.0.16 included.
    /// </summary>
    [Theory]
    [InlineData(255)]
    [InlineData(257)]
    [InlineData(400)]
    public async Task AnAddressWithDecomposedLettersOverTheBoundIsRefused(int length)
    {
        var entered = AddressWithDecomposedLetters(length);
        Assert.True(entered.Normalize().Length <= 254);
        await using var module = ModuleServices.Start(database.Identity);

        var read = await module.InUnitOfWorkAsync(services =>
            Task.FromResult(services.GetRequiredService<ContactReader>().Read(entered)));

        Assert.True(read.IsFailure);
        Assert.Same(ContactErrors.NotUsable, read.Error);
    }

    /// <summary>
    /// The lookup takes no lock (the maintainer's decision on F12, ADR-ARCH-057 decision 5): it returns
    /// while another unit of work holds the account row and its contacts' rows.
    /// </summary>
    [Fact]
    public async Task ALookupReturnsWhileAnotherUnitOfWorkLocksTheAccount()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var email = NewEmail();
        var id = await IdentityAccounts.SeedAsync(database.Identity, At, new SeededContact("email", email, email.ToUpperInvariant()));
        await using var module = ModuleServices.Start(database.Identity);

        await using var locker = new NpgsqlConnection(database.Identity);
        await locker.OpenAsync(cancellationToken);
        await using var transaction = await locker.BeginTransactionAsync(cancellationToken);
        foreach (var sql in new[]
                 {
                     "select 1 from identity.accounts where id = @id for update",
                     "select 1 from identity.contacts where account_id = @id for update",
                 })
        {
            await using var command = new NpgsqlCommand(sql, locker, transaction);
            command.Parameters.AddWithValue("id", id);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        var found = await FindAsync(module, email).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);

        Assert.Equal(id, found?.Id.Value);
        await transaction.RollbackAsync(cancellationToken);
    }

    /// <summary>
    /// The contacts table holds only the kinds the converter writes (sql.md "Closed sets"): a contact
    /// of another kind, inserted as <c>saasbtp_identity</c>, is refused by <c>ck_contacts__kind</c>.
    /// </summary>
    [Fact]
    public async Task TheContactsTableRefusesAKindItDoesNotList()
    {
        var email = NewEmail();
        var id = await IdentityAccounts.SeedAsync(database.Identity, At, new SeededContact("email", email, email.ToUpperInvariant()));
        var fax = $"+22527{Random.Shared.Next(0, 100_000_000):D8}";

        var refused = await Assert.ThrowsAsync<PostgresException>(() => IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.contacts (id, account_id, kind, value, normalized_value, confirmed_at)
            values (@id, @account_id, 'fax', @value, @value, @confirmed_at)
            """,
            ("id", Guid.CreateVersion7()), ("account_id", id), ("value", fax), ("confirmed_at", At.ToUniversalTime())));

        Assert.Equal(PostgresErrorCodes.CheckViolation, refused.SqlState);
        Assert.Equal("ck_contacts__kind", refused.ConstraintName);
    }

    /// <summary>
    /// The update pairs this code never writes; a row without its creation audit is refused by the
    /// database itself (<see cref="TheAccountsTableRefusesAnAccountWithoutItsCreationAudit"/>).
    /// </summary>
    public static readonly TheoryData<string> InconsistentAudits = new(
        "updated_at = created_at + interval '1 hour'",
        "updated_by = 'account-repository-tests-updater'",
        "updated_at = created_at - interval '1 hour', updated_by = 'account-repository-tests-updater'");

    /// <summary>An account row whose audit this code never writes is refused as stored data, not as an argument.</summary>
    [Theory]
    [MemberData(nameof(InconsistentAudits))]
    public async Task ALookupRefusesAnAccountRowWithInconsistentAudit(string assignment)
    {
        var email = NewEmail();
        var id = await IdentityAccounts.SeedAsync(database.Identity, At, new SeededContact("email", email, email.ToUpperInvariant()));
        await IdentityDatabase.ExecuteAsync(database.Superuser, $"update identity.accounts set {assignment} where id = @id", ("id", id));
        await using var module = ModuleServices.Start(database.Identity);

        await Assert.ThrowsAsync<InvalidOperationException>(() => FindAsync(module, email));
    }

    /// <summary>
    /// An added contact is written confirmed at its addition, beside the ones held, and the account's row is
    /// stamped with the change; a lookup by the added contact finds the account (#276).
    /// </summary>
    [Fact]
    public async Task UpdateWritesTheAddedContactConfirmedAndStampsTheAccount()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var created = await module.InUnitOfWorkAsync(services => CreateAsync(services, NewEmail()));
        var added = NewMobile();
        var at = At.AddMinutes(5);

        await module.InUnitOfWorkAsync(async services =>
        {
            var account = (await services.GetRequiredService<IAccountRepository>().FindAsync(created.Id, TestContext.Current.CancellationToken))!;
            account.AddContact(Read(services, added), new Actor("account-updater"), new FakeTimeProvider(at));
            await services.GetRequiredService<IAccountRepository>().UpdateAsync(account, TestContext.Current.CancellationToken);
            await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(TestContext.Current.CancellationToken);
        });

        Assert.Equal(created.Id, (await FindAsync(module, added))?.Id);
        Assert.Equal(
            ["2"],
            await database.ReadAsSuperuserAsync("select count(*)::text from identity.contacts where account_id = @id", ("id", created.Id.Value)));
        Assert.Equal(
            ["true|account-updater"],
            await database.ReadAsSuperuserAsync(
                """
                select (c.confirmed_at = @at and u.updated_at = @at)::text || '|' || u.updated_by
                from identity.contacts c join identity.accounts u on u.id = c.account_id
                where c.normalized_value = @value
                """,
                ("at", at.ToUniversalTime()),
                ("value", Read(module, added).NormalizedValue)));
    }

    /// <summary>
    /// INV-ACCESS-10: a contact another account holds, added to an account that does not hold it, fails on
    /// the unique key at the commit; neither account changes.
    /// </summary>
    [Fact]
    public async Task INV_ACCESS_10_AnAddedContactAnotherAccountHoldsFailsOnTheUniqueKey()
    {
        var (writing, otherWriting) = TwoWritings("email");
        await using var module = ModuleServices.Start(database.Identity);
        var holder = await module.InUnitOfWorkAsync(services => CreateAsync(services, writing));
        var other = await module.InUnitOfWorkAsync(services => CreateAsync(services, NewMobile()));
        var before = await database.ReadAsSuperuserAsync(
            "select u::text from identity.accounts u where id = @a or id = @b order by id", ("a", holder.Id.Value), ("b", other.Id.Value));

        var exception = await Assert.ThrowsAsync<PersistenceException>(() => module.InUnitOfWorkAsync(async services =>
        {
            var account = (await services.GetRequiredService<IAccountRepository>().FindAsync(other.Id, TestContext.Current.CancellationToken))!;
            account.AddContact(Read(services, otherWriting), Creator, new FakeTimeProvider(At.AddMinutes(1)));
            await services.GetRequiredService<IAccountRepository>().UpdateAsync(account, TestContext.Current.CancellationToken);
            await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(TestContext.Current.CancellationToken);
        }));

        AssertUniqueViolation(exception);
        Assert.Equal(
            [holder.Id.Value.ToString()],
            await database.ReadAsSuperuserAsync(
                "select account_id::text from identity.contacts where normalized_value = @value",
                ("value", holder.Contacts[0].Contact.NormalizedValue)));
        Assert.Equal(["1"], await database.ReadAsSuperuserAsync("select count(*)::text from identity.contacts where account_id = @id", ("id", other.Id.Value)));
        Assert.Equal(before, await database.ReadAsSuperuserAsync(
            "select u::text from identity.accounts u where id = @a or id = @b order by id", ("a", holder.Id.Value), ("b", other.Id.Value)));
    }

    /// <summary>
    /// A removed contact's row is deleted at the commit and the account's row stamped with the removal; a lookup
    /// by the removed contact finds no account, and one by the contact kept still finds it (#277).
    /// </summary>
    [Fact]
    public async Task UpdateDeletesARemovedContactAndStampsTheAccount()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var (kept, removed) = (NewMobile(), NewEmail());
        var created = await module.InUnitOfWorkAsync(services => CreateAsync(services, kept));
        await UpdateAsync(module, created.Id, account => account.AddContact(Read(module, removed), Creator, new FakeTimeProvider(At.AddMinutes(1))));
        var at = At.AddMinutes(5);

        await UpdateAsync(module, created.Id, account => account.RemoveContact(Read(module, removed), new Actor("account-remover"), new FakeTimeProvider(at)));

        Assert.Null(await FindAsync(module, removed));
        Assert.Equal(created.Id, (await FindAsync(module, kept))?.Id);
        Assert.Equal(
            [Read(module, kept).NormalizedValue],
            await database.ReadAsSuperuserAsync("select normalized_value from identity.contacts where account_id = @id", ("id", created.Id.Value)));
        Assert.Equal(
            ["true|account-remover"],
            await database.ReadAsSuperuserAsync(
                "select (updated_at = @at)::text || '|' || updated_by from identity.accounts where id = @id",
                ("at", at.ToUniversalTime()),
                ("id", created.Id.Value)));
    }

    /// <summary>
    /// A change writes the former contact's deletion and the new contact's insertion in one commit: the former's
    /// row is gone, the new one is held confirmed at the change, and the account is stamped with it (#277).
    /// </summary>
    [Fact]
    public async Task UpdateWritesAChangeInOneCommit()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var (former, replacement) = (NewMobile(), NewMobile());
        var created = await module.InUnitOfWorkAsync(services => CreateAsync(services, former));
        var at = At.AddMinutes(5);

        await UpdateAsync(module, created.Id, account => account.ChangeContact(Read(module, former), Read(module, replacement), Creator, new FakeTimeProvider(at)));

        Assert.Null(await FindAsync(module, former));
        Assert.Equal(created.Id, (await FindAsync(module, replacement))?.Id);
        Assert.Equal(
            ["true"],
            await database.ReadAsSuperuserAsync(
                """
                select (c.confirmed_at = @at and u.updated_at = @at)::text
                from identity.contacts c join identity.accounts u on u.id = c.account_id
                where c.account_id = @id
                """,
                ("at", at.ToUniversalTime()),
                ("id", created.Id.Value)));
    }

    /// <summary>
    /// A change whose commit fails, here on the contacts' unique key because another account took the new contact
    /// meanwhile, writes neither half: the former contact is still held, the new one is not the account's, and the
    /// account's stamp is unchanged (INV-ACCESS-11, TSK-4 "one operation").
    /// </summary>
    [Fact]
    public async Task AChangeWhoseCommitFailsWritesNeitherHalf()
    {
        await using var module = ModuleServices.Start(database.Identity);
        var (former, replacement) = (NewMobile(), NewEmail());
        var created = await module.InUnitOfWorkAsync(services => CreateAsync(services, former));
        var other = await module.InUnitOfWorkAsync(services => CreateAsync(services, replacement));
        var before = await database.ReadAsSuperuserAsync("select u::text from identity.accounts u where id = @id", ("id", created.Id.Value));

        // The domain does not read other accounts: the change is staged whole, and the commit refuses it.
        var exception = await Assert.ThrowsAsync<PersistenceException>(() => UpdateAsync(
            module, created.Id, account => account.ChangeContact(Read(module, former), Read(module, replacement), Creator, new FakeTimeProvider(At.AddMinutes(1)))));

        AssertUniqueViolation(exception);
        Assert.Equal(created.Id, (await FindAsync(module, former))?.Id);
        Assert.Equal(other.Id, (await FindAsync(module, replacement))?.Id);
        Assert.Equal(before, await database.ReadAsSuperuserAsync("select u::text from identity.accounts u where id = @id", ("id", created.Id.Value)));
    }

    /// <summary>An account created in this unit of work is added, not updated.</summary>
    [Fact]
    public async Task UpdateRefusesANewAccount()
    {
        await using var module = ModuleServices.Start(database.Identity);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => module.InUnitOfWorkAsync(services =>
            services.GetRequiredService<IAccountRepository>().UpdateAsync(Create(services, NewEmail()), TestContext.Current.CancellationToken).AsTask()));
    }

    private static Contact Read(ModuleServices module, string writing)
    {
        using var scope = module.Scope();
        return Read(scope.ServiceProvider, writing);
    }

    private static (string Writing, string OtherWriting) TwoWritings(string kind)
    {
        if (kind == "phone")
        {
            var mobile = NewMobile();
            return (Spaced(mobile), mobile);
        }

        var local = $"awa.{Guid.NewGuid():N}";
        return ($"{local}@example.ci", $"{local.ToUpperInvariant()}@Example.CI");
    }

    /// <summary>A Côte d'Ivoire mobile number no other test holds, written nationally: <c>07</c> then 8 digits.</summary>
    private static string NewMobile() => $"07{Random.Shared.Next(0, 100_000_000):D8}";

    /// <summary><c>0747318432</c> as <c>+225 07 47 31 84 32</c>.</summary>
    private static string Spaced(string mobile) =>
        $"+225 {mobile[..2]} {mobile[2..4]} {mobile[4..6]} {mobile[6..8]} {mobile[8..]}";

    private static string NewEmail() => $"awa.{Guid.NewGuid():N}@example.ci";

    /// <summary>
    /// An address of <paramref name="length"/> code units no other test holds: a local part of 33 or 34
    /// ASCII characters, and a domain of decomposed accented letters.
    /// </summary>
    private static string AddressWithDecomposedLetters(int length)
    {
        var local = $"a{Guid.NewGuid():N}";
        var left = length - local.Length - "@.ci".Length;
        if (left % 2 == 1)
            local += "a";
        return $"{local}@{string.Concat(Enumerable.Repeat("e\u0301", left / 2))}.ci";
    }

    private static Contact Read(IServiceProvider services, string writing)
    {
        var read = services.GetRequiredService<ContactReader>().Read(writing);
        Assert.True(read.IsSuccess, $"'{writing}' is not read as a contact.");
        return read.Value;
    }

    private static Account Create(IServiceProvider services, string writing) =>
        Account.Create(Read(services, writing), Creator, new FakeTimeProvider(At));

    private static async Task AddAndFlushAsync(IServiceProvider services, Account account)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await services.GetRequiredService<IAccountRepository>().AddAsync(account, cancellationToken);
        await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(cancellationToken);
    }

    private static async Task<Account> CreateAsync(IServiceProvider services, string writing)
    {
        var account = Create(services, writing);
        await AddAndFlushAsync(services, account);
        return account;
    }

    /// <summary>Reads <paramref name="id"/>, changes it with <paramref name="change"/>, writes it back and commits, in one unit of work.</summary>
    private static Task UpdateAsync(ModuleServices module, AccountId id, Action<Account> change) =>
        module.InUnitOfWorkAsync(async services =>
        {
            var repository = services.GetRequiredService<IAccountRepository>();
            var account = (await repository.FindAsync(id, TestContext.Current.CancellationToken))!;
            change(account);
            await repository.UpdateAsync(account, TestContext.Current.CancellationToken);
            await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(TestContext.Current.CancellationToken);
        });

    private static Task<Account?> FindAsync(ModuleServices module, string writing) =>
        module.InUnitOfWorkAsync(services => services.GetRequiredService<IAccountRepository>()
            .FindByContactAsync(Read(services, writing), TestContext.Current.CancellationToken).AsTask());

    private Task<List<string>> CountAccountsAsync(AccountId id) =>
        database.ReadAsSuperuserAsync("select count(*)::text from identity.accounts where id = @id", ("id", id.Value));

    private static void AssertUniqueViolation(PersistenceException exception)
    {
        Exception? cause = exception;
        while (cause is not null and not PostgresException)
            cause = cause.InnerException;

        var postgres = Assert.IsType<PostgresException>(cause);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, postgres.SqlState);
        Assert.Equal("ux_contacts__normalized_value", postgres.ConstraintName);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Patience);
        while (!await condition())
            await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
    }
}
