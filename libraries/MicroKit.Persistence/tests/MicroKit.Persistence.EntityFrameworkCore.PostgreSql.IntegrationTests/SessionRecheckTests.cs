using System.Data;
using MicroKit.Persistence.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace MicroKit.Persistence.EntityFrameworkCore.PostgreSql.IntegrationTests;

using MicroKit.Result;

/// <summary>
/// With a <see cref="SessionRecheckOptions"/>, every transaction of a context <c>UsePostgreSQL</c>
/// registers takes a shared advisory lock on its subject's key and re-checks its session right
/// after the subject statement, before any statement of the module (ADR-ARCH-054 decisions 4 and 5,
/// ADR-ARCH-035 §8, issue #257). The order is read from the commands the Npgsql driver logged; the
/// locks from <c>pg_locks</c>. The check is a function of the test's database reading a table the
/// test changes, in place of the API's <c>identity.session_is_active</c>.
/// </summary>
[Collection(PostgreSqlServerSuite.Name)]
public sealed class SessionRecheckTests(PostgreSqlServer server)
{
    private const string SetSubjectAsSent = "select set_config('app.user_id', $1, true)";
    private const string LockAsSent = "select pg_advisory_xact_lock_shared($1)";
    private const string CheckSql = "select test_session_is_active(@session)";
    private const string CheckAsSent = "select test_session_is_active($1)";

    private static readonly Guid Subject = Guid.Parse("0193f3c1-7c2a-7d4e-9a51-3b1f6c2d8e01");
    private static readonly Guid Session = Guid.Parse("0193f3c1-7c2a-7d4e-9a51-3b1f6c2d8e5e");
    private static readonly long Key = AdvisoryLockKey.FromUuid(Subject);
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(15);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Begin
    {
        BeginTransaction,
        BeginTransactionAsync,
        UnitOfWorkExecuteAsync,
        UnitOfWorkTryExecuteAsync,
    }

    public enum SessionState
    {
        Ended,
        Absent,
    }

    [Theory]
    [InlineData(Begin.BeginTransaction)]
    [InlineData(Begin.BeginTransactionAsync)]
    [InlineData(Begin.UnitOfWorkExecuteAsync)]
    [InlineData(Begin.UnitOfWorkTryExecuteAsync)]
    public async Task WithTheRecheckTheSubjectTheLockAndTheCheckRunBeforeTheModulesFirstStatement(Begin begin)
    {
        await using var database = await CreateDatabaseAsync(active: true);
        await using var services = Build(database, Ports(), Recheck());
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();
        var probe = Probe.Start();
        IReadOnlyList<(string Mode, bool Granted)>? heldDuring = null;

        var invoked = await RunAsync(scope.ServiceProvider, context, begin, async () =>
        {
            heldDuring = await LocksAsync(database);
        });

        Assert.True(invoked);
        var commands = probe.Commands;
        Assert.True(commands.Count >= 4, $"{commands.Count} commands sent");
        Assert.Equal(SetSubjectAsSent, commands[0].CommandText);
        Assert.Equal([Subject.ToString()], commands[0].Parameters);
        Assert.Equal(LockAsSent, commands[1].CommandText);
        Assert.Equal([Key.ToString(System.Globalization.CultureInfo.InvariantCulture)], commands[1].Parameters);
        Assert.Equal(CheckAsSent, commands[2].CommandText);
        Assert.Equal([Session.ToString()], commands[2].Parameters);
        // Then the module's statements: EF Core's savepoint before a save in a transaction it did not
        // begin itself, and the insert; none of the three statements again.
        Assert.Contains(commands.Skip(3), c => c.CommandText.StartsWith("INSERT INTO subject_rows", StringComparison.Ordinal));
        Assert.DoesNotContain(commands.Skip(3), c => c.CommandText is SetSubjectAsSent or LockAsSent or CheckAsSent);
        Assert.All(commands, c => Assert.Equal(commands[0].ConnectorId, c.ConnectorId));

        // While the module's statement ran, its transaction held the shared lock on the subject's key.
        Assert.Equal([("ShareLock", true)], heldDuring);
        Assert.Equal(1, await database.CountRowsAsync());
        Assert.Empty(await LocksAsync(database));
    }

    [Theory]
    [InlineData(Begin.BeginTransaction, SessionState.Ended)]
    [InlineData(Begin.BeginTransaction, SessionState.Absent)]
    [InlineData(Begin.BeginTransactionAsync, SessionState.Ended)]
    [InlineData(Begin.BeginTransactionAsync, SessionState.Absent)]
    [InlineData(Begin.UnitOfWorkExecuteAsync, SessionState.Ended)]
    [InlineData(Begin.UnitOfWorkExecuteAsync, SessionState.Absent)]
    [InlineData(Begin.UnitOfWorkTryExecuteAsync, SessionState.Ended)]
    [InlineData(Begin.UnitOfWorkTryExecuteAsync, SessionState.Absent)]
    public async Task ASessionCheckAnsweringFalseRollsBackAndWritesNothing(Begin begin, SessionState state)
    {
        // Ended: the session's row says so. Absent: no row; the check answers false for both, as
        // identity.session_is_active does (ADR-ARCH-053 decision 5).
        await using var database = await CreateDatabaseAsync(active: state is SessionState.Ended ? false : null);
        await using var services = Build(database, Ports(), Recheck());
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();
        var probe = Probe.Start();
        var invoked = false;

        var thrown = await Record.ExceptionAsync(() => RunAsync(scope.ServiceProvider, context, begin, () =>
        {
            invoked = true;
            return Task.CompletedTask;
        }));

        Assert.IsType<UnitOfWorkSessionEndedException>(thrown);
        Assert.False(invoked);
        Assert.Null(context.Database.CurrentTransaction);
        Assert.Equal([SetSubjectAsSent, LockAsSent, CheckAsSent], probe.Commands.Select(c => c.CommandText));
        Assert.Equal(0, await database.CountRowsAsync());
        // The rollback released the shared lock.
        Assert.Empty(await LocksAsync(database));
    }

    [Fact]
    public async Task WithRetriesOnFailureARefusalIsNotRetried()
    {
        await using var database = await CreateDatabaseAsync(active: false);
        await using var services = Build(
            database, Ports(), Recheck(), new ProviderOptions { Retry = new RetryOnFailureOptions() });
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();
        var probe = Probe.Start();
        var invoked = false;

        var thrown = await Record.ExceptionAsync(() => RunAsync(scope.ServiceProvider, context, Begin.UnitOfWorkExecuteAsync, () =>
        {
            invoked = true;
            return Task.CompletedTask;
        }));

        Assert.IsType<UnitOfWorkSessionEndedException>(thrown);
        Assert.False(invoked);
        Assert.Single(probe.Commands, c => c.CommandText == CheckAsSent);
        Assert.Equal(0, await database.CountRowsAsync());
    }

    [Fact]
    public async Task TwoUnitsOfWorkHoldingTheSharedLockOnOneKeyDoNotWait()
    {
        await using var database = await CreateDatabaseAsync(active: true);
        await using var services = Build(database, Ports(), Recheck());
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var aHolds = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bHolds = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var a = Task.Run(() => HoldAsync(services, aHolds, release.Task), Ct);
        await aHolds.Task.WaitAsync(Bound, Ct);
        // A holds its shared lock and is paused inside its operation: B, for the same subject, still
        // reaches its own operation.
        var b = Task.Run(() => HoldAsync(services, bHolds, release.Task), Ct);
        await bHolds.Task.WaitAsync(Bound, Ct);

        Assert.Equal([("ShareLock", true), ("ShareLock", true)], await LocksAsync(database));

        release.SetResult();
        await Task.WhenAll(a, b).WaitAsync(Bound, Ct);
        Assert.Equal(2, await database.CountRowsAsync());
        Assert.Empty(await LocksAsync(database));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AHolderOfTheExclusiveLockMakesANewUnitOfWorkWaitUntilItCommits(bool holderEndsTheSession)
    {
        await using var database = await CreateDatabaseAsync(active: true);
        await using var services = Build(database, Ports(), Recheck());
        await using var holder = new NpgsqlConnection(database.ConnectionString);
        await holder.OpenAsync(Ct);
        await using var exclusive = await holder.BeginTransactionAsync(Ct);
        await ExecuteAsync(holder, exclusive, "select pg_advisory_xact_lock($1)", Key);

        var waiting = Task.Run(async () =>
        {
            await using var scope = services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();
            await scope.ServiceProvider.GetRequiredService<ITransactionalContext>().ExecuteAsync(
                static async (c, ct) =>
                {
                    await c.Rows.AddAsync(new SubjectRow { Name = "waited" }, ct);
                    await c.SaveChangesAsync(ct);
                },
                context,
                Ct);
        }, Ct);

        // The unit of work asks for its shared lock and waits behind the exclusive one.
        Assert.True(await WaitForAsync(async () =>
            (await LocksAsync(database)).Contains(("ShareLock", false))), "the unit of work never waited on the lock");
        Assert.False(waiting.IsCompleted);
        Assert.Equal(0, await database.CountRowsAsync());

        if (holderEndsTheSession)
            await ExecuteAsync(holder, exclusive, "update test_sessions set active = false where id = $1", Session);
        await exclusive.CommitAsync(Ct);

        var thrown = await Record.ExceptionAsync(() => waiting.WaitAsync(Bound, Ct));
        if (holderEndsTheSession)
        {
            // Its check ran after the holder's commit, and saw the session ended.
            Assert.IsType<UnitOfWorkSessionEndedException>(thrown);
            Assert.Equal(0, await database.CountRowsAsync());
        }
        else
        {
            Assert.Null(thrown);
            Assert.Equal(1, await database.CountRowsAsync());
        }

        Assert.Empty(await LocksAsync(database));
    }

    [Theory]
    [InlineData(Begin.BeginTransactionAsync)]
    [InlineData(Begin.UnitOfWorkExecuteAsync)]
    public async Task WithoutTheRecheckTheRegistrationBehavesAsBefore(Begin begin)
    {
        await using var database = await CreateDatabaseAsync(active: false);
        // A session port that fails when read: without the option it is never read.
        await using var services = Build(
            database,
            s =>
            {
                s.AddSingleton<IUnitOfWorkSubject>(new FixedSubject(Subject));
                s.AddSingleton<IUnitOfWorkSession>(new UnreadableSession());
            },
            recheck: null);
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();
        var probe = Probe.Start();

        var invoked = await RunAsync(scope.ServiceProvider, context, begin, () => Task.CompletedTask);

        Assert.True(invoked);
        var commands = probe.Commands;
        Assert.Equal(SetSubjectAsSent, commands[0].CommandText);
        Assert.Contains(commands.Skip(1), c => c.CommandText.StartsWith("INSERT INTO subject_rows", StringComparison.Ordinal));
        Assert.DoesNotContain(commands, c => c.CommandText.Contains("pg_advisory", StringComparison.Ordinal));
        Assert.DoesNotContain(commands, c => c.CommandText.Contains("test_session", StringComparison.Ordinal));
        Assert.Equal(1, await database.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithTheRecheckAndNoSessionTheTransactionFailsToStart(bool portRegistered)
    {
        await using var database = await CreateDatabaseAsync(active: true);
        await using var services = Build(
            database,
            s =>
            {
                s.AddSingleton<IUnitOfWorkSubject>(new FixedSubject(Subject));
                if (portRegistered)
                    s.AddSingleton<IUnitOfWorkSession>(new FixedSession(null));
            },
            Recheck());
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();
        var probe = Probe.Start();

        var thrown = await Record.ExceptionAsync(async () => await context.Database.BeginTransactionAsync(Ct));

        Assert.Contains(nameof(IUnitOfWorkSession), Assert.IsType<InvalidOperationException>(thrown).Message);
        Assert.Null(context.Database.CurrentTransaction);
        Assert.Empty(probe.Commands);
        Assert.Empty(await LocksAsync(database));
    }

    [Fact]
    public async Task ACheckThatFailsAtTheDatabaseIsADatabaseErrorNotARefusal()
    {
        await using var database = await CreateDatabaseAsync(active: true);
        await using var services = Build(
            database, Ports(), new SessionRecheckOptions { CheckSql = "select test_session_check_fails(@session)" });
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();
        var invoked = false;

        var thrown = await Record.ExceptionAsync(() => RunAsync(scope.ServiceProvider, context, Begin.UnitOfWorkExecuteAsync, () =>
        {
            invoked = true;
            return Task.CompletedTask;
        }));

        Assert.IsType<PostgresException>(Assert.IsType<PersistenceException>(thrown).InnerException);
        Assert.False(invoked);
        Assert.Equal(0, await database.CountRowsAsync());
        Assert.Empty(await LocksAsync(database));
    }

    [Fact]
    public async Task ACheckWhoseAnswerIsNotABooleanFailsToStart()
    {
        await using var database = await CreateDatabaseAsync(active: true);
        await using var services = Build(
            database, Ports(), new SessionRecheckOptions { CheckSql = "select 1 where @session is not null" });
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();

        var thrown = await Record.ExceptionAsync(async () => await context.Database.BeginTransactionAsync(Ct));

        Assert.Contains("boolean", Assert.IsType<InvalidOperationException>(thrown).Message);
        Assert.Null(context.Database.CurrentTransaction);
        Assert.Empty(await LocksAsync(database));
    }

    [Theory]
    [InlineData(IsolationLevel.RepeatableRead)]
    [InlineData(IsolationLevel.Serializable)]
    public async Task WithTheRecheckATransactionAboveReadCommittedIsRefused(IsolationLevel level)
    {
        // Its snapshot would be taken before the lock wait, so the check could miss a commit made
        // while it waited (ADR-ARCH-054 decision 4 relies on Read Committed).
        await using var database = await CreateDatabaseAsync(active: true);
        await using var services = Build(database, Ports(), Recheck());
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();
        var probe = Probe.Start();

        var thrown = await Record.ExceptionAsync(async () => await context.Database.BeginTransactionAsync(level, Ct));

        Assert.Contains("Read Committed", Assert.IsType<InvalidOperationException>(thrown).Message);
        Assert.Null(context.Database.CurrentTransaction);
        Assert.Empty(probe.Commands);
        Assert.Empty(await LocksAsync(database));
    }

    [Fact]
    public async Task WithTheRecheckAnExplicitReadCommittedTransactionRuns()
    {
        await using var database = await CreateDatabaseAsync(active: true);
        await using var services = Build(database, Ports(), Recheck());
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();
        var probe = Probe.Start();

        await using (var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, Ct))
            await transaction.CommitAsync(Ct);

        Assert.Equal([SetSubjectAsSent, LockAsSent, CheckAsSent], probe.Commands.Select(c => c.CommandText));
    }

    [Fact]
    public async Task ACheckThatReturnsNoRowIsAFaultOfTheHostNotARefusal()
    {
        await using var database = await CreateDatabaseAsync(active: true);
        await using var services = Build(
            database, Ports(), new SessionRecheckOptions { CheckSql = "select true where @session is null" });
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();

        var thrown = await Record.ExceptionAsync(async () => await context.Database.BeginTransactionAsync(Ct));

        Assert.Contains("no row", Assert.IsType<InvalidOperationException>(thrown).Message);
        Assert.Null(context.Database.CurrentTransaction);
        Assert.Empty(await LocksAsync(database));
    }

    [Fact]
    public async Task ACheckThatAnswersNullIsAFaultOfTheHostNotARefusal()
    {
        await using var database = await CreateDatabaseAsync(active: true);
        await using var services = Build(
            database, Ports(), new SessionRecheckOptions { CheckSql = "select null::boolean where @session is not null" });
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();
        var invoked = false;

        var thrown = await Record.ExceptionAsync(() => RunAsync(scope.ServiceProvider, context, Begin.UnitOfWorkExecuteAsync, () =>
        {
            invoked = true;
            return Task.CompletedTask;
        }));

        Assert.Contains("NULL", Assert.IsType<InvalidOperationException>(thrown).Message);
        Assert.False(invoked);
        Assert.Null(context.Database.CurrentTransaction);
        Assert.Equal(0, await database.CountRowsAsync());
        Assert.Empty(await LocksAsync(database));
    }

    [Theory]
    [InlineData("select true")]
    [InlineData("select test_session_is_active(@sessionId)")]
    [InlineData(" ")]
    public void ACheckThatDoesNotTakeTheSessionIsRefusedAtRegistration(string checkSql)
    {
        var services = new ServiceCollection();

        var thrown = Record.Exception(() => Register(
            services, "Host=localhost;Database=unused;Username=unused;Password=unused",
            new SessionRecheckOptions { CheckSql = checkSql }));

        Assert.Equal("sessionRecheck", Assert.IsAssignableFrom<ArgumentException>(thrown).ParamName);
    }

    [Fact]
    public async Task ATransactionBegunWithoutAnIsolationLevelRunsAtReadCommittedWhateverTheServersDefault()
    {
        // Npgsql begins it with an explicit READ COMMITTED, so the server's default does not reach it,
        // and the check still runs after the lock wait in a statement of its own snapshot.
        await using var database = await CreateDatabaseAsync(active: true);
        await database.ExecuteAsync(
            "do $$ begin execute format('alter database %I set default_transaction_isolation = %L', current_database(), 'serializable'); end $$");
        await using var services = Build(database, Ports(), Recheck());
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();

        string level;
        await using (var transaction = await context.Database.BeginTransactionAsync(Ct))
        {
            level = (await context.Database
                .SqlQueryRaw<string>("select current_setting('transaction_isolation') as \"Value\"")
                .ToListAsync(Ct)).Single();
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal("read committed", level);
        // The default did reach a new session: one opened outside any pool reads it.
        await using var fresh = new NpgsqlConnection(
            new NpgsqlConnectionStringBuilder(database.ConnectionString) { Pooling = false }.ConnectionString);
        await fresh.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("show default_transaction_isolation", fresh);
        Assert.Equal("serializable", (string?)await command.ExecuteScalarAsync(Ct));
    }

    [Theory]
    [InlineData(ServiceLifetime.Scoped)]
    [InlineData(ServiceLifetime.Transient)]
    public async Task WithAPoolSizeASessionPortThatIsNotASingletonIsRefused(ServiceLifetime lifetime)
    {
        // Scopes not validated, so that the refusal is the provider's, not the container's.
        var services = new ServiceCollection();
        services.AddSingleton<IUnitOfWorkSubject>(new FixedSubject(Subject));
        services.Add(new ServiceDescriptor(typeof(IUnitOfWorkSession), _ => new FixedSession(Session), lifetime));
        Register(services, "Host=localhost;Database=unused;Username=unused;Password=unused", Recheck(), new ProviderOptions { PoolSize = 2 });
        await using var root = services.BuildServiceProvider(validateScopes: false);
        await using var scope = root.CreateAsyncScope();

        var thrown = Record.Exception(() => scope.ServiceProvider.GetRequiredService<SubjectDbContext>());

        var refusal = Assert.IsType<InvalidOperationException>(thrown);
        Assert.Contains(nameof(IUnitOfWorkSession), refusal.Message);
        Assert.Contains(lifetime.ToString(), refusal.Message);
    }

    // Runs one transaction that inserts a row, then calls during() before it commits. Returns
    // whether the transaction reached its first statement.
    private static async Task<bool> RunAsync(IServiceProvider scope, SubjectDbContext context, Begin begin, Func<Task> during)
    {
        var invoked = false;
        switch (begin)
        {
            case Begin.BeginTransaction:
            {
                using var transaction = context.Database.BeginTransaction();
                invoked = true;
                context.Rows.Add(new SubjectRow { Name = "one" });
                context.SaveChanges();
                await during();
                transaction.Commit();
                break;
            }

            case Begin.BeginTransactionAsync:
            {
                await using var transaction = await context.Database.BeginTransactionAsync(Ct);
                invoked = true;
                await context.Rows.AddAsync(new SubjectRow { Name = "one" }, Ct);
                await context.SaveChangesAsync(Ct);
                await during();
                await transaction.CommitAsync(Ct);
                break;
            }

            case Begin.UnitOfWorkExecuteAsync:
                await scope.GetRequiredService<ITransactionalContext>().ExecuteAsync(
                    async (c, ct) =>
                    {
                        invoked = true;
                        await c.Rows.AddAsync(new SubjectRow { Name = "one" }, ct);
                        await c.SaveChangesAsync(ct);
                        await during();
                    },
                    context,
                    Ct);
                break;

            case Begin.UnitOfWorkTryExecuteAsync:
            {
                var result = await scope.GetRequiredService<IResultUnitOfWork>().TryExecuteAsync(
                    async (c, ct) =>
                    {
                        invoked = true;
                        await c.Rows.AddAsync(new SubjectRow { Name = "one" }, ct);
                        await c.SaveChangesAsync(ct);
                        await during();
                        return Result.Success();
                    },
                    context,
                    Ct);
                Assert.True(result.IsSuccess);
                break;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(begin), begin, null);
        }

        return invoked;
    }

    // One unit of work that inserts a row, says it holds its lock, and waits to be released.
    private static async Task HoldAsync(IServiceProvider services, TaskCompletionSource holds, Task release)
    {
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();
        await scope.ServiceProvider.GetRequiredService<ITransactionalContext>().ExecuteAsync(
            async (c, ct) =>
            {
                await c.Rows.AddAsync(new SubjectRow { Name = "held" }, ct);
                await c.SaveChangesAsync(ct);
                holds.SetResult();
                await release.WaitAsync(Bound, ct);
            },
            context,
            Ct);
    }

    // The test's database, with a session table and the check functions; the session's row is
    // active, ended, or absent (null).
    private async Task<TestDatabase> CreateDatabaseAsync(bool? active)
    {
        var database = await server.CreateDatabaseAsync();
        await database.ExecuteAsync("""
            create table test_sessions (id uuid primary key, active boolean not null);
            create function test_session_is_active(session uuid) returns boolean
                language sql stable as $$ select coalesce((select active from test_sessions where id = session), false) $$;
            create function test_session_check_fails(session uuid) returns boolean
                language plpgsql as $$ begin raise exception 'the session cannot be read'; end $$;
            """);
        if (active is { } value)
        {
            await database.ExecuteAsync(
                $"insert into test_sessions (id, active) values ('{Session}', {(value ? "true" : "false")})");
        }

        return database;
    }

    // The advisory locks on the subject's key in the test's database, granted ones first.
    private static async Task<IReadOnlyList<(string Mode, bool Granted)>> LocksAsync(TestDatabase database)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            select mode, granted from pg_locks
            where locktype = 'advisory' and objsubid = 1
              and database = (select oid from pg_database where datname = current_database())
              and classid::bigint = ($1 >> 32) & 4294967295 and objid::bigint = $1 & 4294967295
            order by granted desc, mode
            """;
        command.Parameters.Add(new NpgsqlParameter { Value = Key });
        var locks = new List<(string, bool)>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
            locks.Add((reader.GetString(0), reader.GetBoolean(1)));
        return locks;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, object value)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter { Value = value });
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<bool> WaitForAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + Bound;
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
                return true;
            await Task.Delay(50, Ct);
        }

        return false;
    }

    private static SessionRecheckOptions Recheck() => new() { CheckSql = CheckSql };

    private static Action<IServiceCollection> Ports() => s =>
    {
        s.AddSingleton<IUnitOfWorkSubject>(new FixedSubject(Subject));
        s.AddSingleton<IUnitOfWorkSession>(new FixedSession(Session));
    };

    private static ServiceProvider Build(
        TestDatabase database, Action<IServiceCollection> ports, SessionRecheckOptions? recheck, ProviderOptions? options = null)
    {
        var services = new ServiceCollection();
        ports(services);
        Register(services, database.ConnectionString, recheck, options);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private static void Register(
        IServiceCollection services, string connectionString, SessionRecheckOptions? recheck, ProviderOptions? options = null) =>
        services.AddMicroKitPersistence(p => p.AddEntityFrameworkCore(ef =>
        {
            ef.UsePostgreSQL<SubjectDbContext>(connectionString, Probe.NpgsqlOptions, options, recheck);
            ef.AddUnitOfWork<SubjectDbContext>();
        }));

    private sealed class FixedSubject(Guid? subject) : IUnitOfWorkSubject
    {
        public Guid? Current => subject;
    }

    private sealed class FixedSession(Guid? session) : IUnitOfWorkSession
    {
        public Guid? Current => session;
    }

    private sealed class UnreadableSession : IUnitOfWorkSession
    {
        public Guid? Current => throw new InvalidOperationException("The session port was read without the re-check.");
    }
}
