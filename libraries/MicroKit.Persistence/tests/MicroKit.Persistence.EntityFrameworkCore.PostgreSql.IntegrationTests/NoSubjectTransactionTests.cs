using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace MicroKit.Persistence.EntityFrameworkCore.PostgreSql.IntegrationTests;

using MicroKit.Result;

/// <summary>
/// A context registered by <c>UsePostgreSQLWithoutSubject</c> keeps every transaction rule of
/// ADR-ARCH-033 §4 but sets no subject (ADR-ARCH-053 decision 4, issue #256): its unit of work runs
/// in one explicit transaction, a command outside a transaction and a transaction the unit of work
/// did not open are refused as on a context registered by <c>UsePostgreSQL</c>, and no statement
/// setting <c>app.user_id</c> is sent. No <see cref="IUnitOfWorkSubject"/> is registered unless a
/// test says so. What reached the database is read from the commands the Npgsql driver logged.
/// </summary>
[Collection(PostgreSqlServerSuite.Name)]
public sealed class NoSubjectTransactionTests(PostgreSqlServer server)
{
    // The refusals of the registration with a subject, as they read before issue #256.
    private const string CommandRefusalWithASubject =
        "A command was sent outside a transaction and refused before it reached the database. "
        + "Every command runs inside the transaction of a unit of work, which sets its subject first "
        + "(ADR-ARCH-033 §4).";

    private const string UseTransactionRefusalWithASubject =
        "A transaction passed in with Database.UseTransaction was refused: the context did not begin it, so "
        + "its subject was never set, and no unit of work opened it. Every command runs in the transaction "
        + "of a unit of work, which sets its subject first (ADR-ARCH-033 §4).";

    // Reads true when no subject is set in the transaction: never set in the session, or reset to
    // the empty string by the end of an earlier transaction-local setting.
    private const string NoSubjectSql = "select nullif(current_setting('app.user_id', true), '') is null as \"Value\"";

    private static readonly Guid Subject = Guid.Parse("0193f3c1-7c2a-7d4e-9a51-3b1f6c2d8e03");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Owner
    {
        ExecuteAsync,
        TryExecuteAsync,
    }

    public enum Refused
    {
        Query,
        QueryAsync,
        SaveChangesOfTwoRows,
        SaveChangesOfTwoRowsAsync,
        RawInsert,
        RawInsertAsync,
        Scalar,
        ScalarAsync,
    }

    public enum Entry
    {
        ExecuteAsync,
        ExecuteAsyncWithAResult,
        TryExecuteAsync,
        TryExecuteAsyncWithAValue,
        CommitAsync,
    }

    [Theory]
    [InlineData(Owner.ExecuteAsync)]
    [InlineData(Owner.TryExecuteAsync)]
    public async Task AUnitOfWorkRunsInOneExplicitTransactionAndSetsNoSubject(Owner owner)
    {
        await using var database = await server.CreateDatabaseAsync();
        await using var services = Build<CountedSubjectDbContext>(database.ConnectionString);
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CountedSubjectDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<EfUnitOfWork<CountedSubjectDbContext>>();
        var probe = Probe.Start();
        var reads = new List<long>();
        long seenAfterFirst = -1;
        var noSubject = false;

        async Task<Result> Operation(CancellationToken ct)
        {
            noSubject = (await context.Database.SqlQueryRaw<bool>(NoSubjectSql).ToListAsync(ct)).Single();
            await context.Rows.AddAsync(new SubjectRow { Name = "first" }, ct);
            await unitOfWork.CommitAsync(ct);
            reads.Add(await TransactionIdAsync(context, ct));
            seenAfterFirst = await context.Rows.LongCountAsync(ct);
            await context.Rows.AddAsync(new SubjectRow { Name = "second" }, ct);
            await unitOfWork.CommitAsync(ct);
            reads.Add(await TransactionIdAsync(context, ct));
            return Result.Success();
        }

        if (owner is Owner.ExecuteAsync)
            await unitOfWork.ExecuteAsync(static async (op, ct) => await op(ct), (Func<CancellationToken, Task<Result>>)Operation, Ct);
        else
            Assert.True((await unitOfWork.TryExecuteAsync(static (op, ct) => op(ct), (Func<CancellationToken, Task<Result>>)Operation, Ct)).IsSuccess);

        Assert.True(noSubject, "the unit of work's transaction must carry no subject");
        Assert.Equal(1, probe.TransactionsBegun);
        Assert.Equal(1, seenAfterFirst);
        Assert.Equal(2, reads.Count);
        Assert.Equal(reads[0], reads[1]);
        Assert.Single(probe.Commands.Select(c => c.ConnectorId).Distinct());
        AssertNoSubjectStatement(probe);
        Assert.Equal(2, await database.CountRowsAsync());
    }

    [Fact]
    public async Task ASqlReadInAUnitOfWorkRunsInItsTransactionAndSetsNoSubject()
    {
        await using var database = await server.CreateDatabaseAsync();
        await using var services = Build<SubjectDbContext>(database.ConnectionString);
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<EfUnitOfWork<SubjectDbContext>>();
        var sql = scope.ServiceProvider.GetRequiredService<IUnitOfWorkSqlQuery<SubjectDbContext>>();
        var probe = Probe.Start();

        // Outside the unit of work the read is refused, and its refusal names no subject.
        var outside = await Record.ExceptionAsync(async () => await sql.SqlQueryAsync<long>($"select txid_current() as \"Value\"", Ct));
        var refusal = Assert.IsType<InvalidOperationException>(outside).Message;
        Assert.Contains("outside the transaction of the unit of work", refusal);
        Assert.DoesNotContain("subject", refusal, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(probe.Commands);

        long readTransaction = -1;
        long contextTransaction = -2;
        IReadOnlyList<string> names = [];
        var noSubject = false;
        await unitOfWork.ExecuteAsync(
            async (_, ct) =>
            {
                await context.Rows.AddAsync(new SubjectRow { Name = "saved before the read" }, ct);
                await unitOfWork.CommitAsync(ct);
                noSubject = (await sql.SqlQueryAsync<bool>($"select nullif(current_setting('app.user_id', true), '') is null as \"Value\"", ct)).Single();
                readTransaction = (await sql.SqlQueryAsync<long>($"select txid_current() as \"Value\"", ct)).Single();
                contextTransaction = await TransactionIdAsync(context, ct);
                names = await sql.SqlQueryAsync<string>($"select \"Name\" as \"Value\" from subject_rows", ct);
            },
            0,
            Ct);

        Assert.True(noSubject, "the SQL read must run in a transaction that carries no subject");
        Assert.Equal(contextTransaction, readTransaction);
        Assert.Equal(["saved before the read"], names);
        AssertNoSubjectStatement(probe);
        Assert.Equal(1, await database.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATransactionBegunOnTheContextSetsNoSubject(bool async)
    {
        // On UsePostgreSQL, with no subject port, this begin fails "without a subject".
        await using var database = await server.CreateDatabaseAsync();
        await using var services = Build<SubjectDbContext>(database.ConnectionString);
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();
        var probe = Probe.Start();

        bool noSubject;
        if (async)
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Ct);
            noSubject = (await context.Database.SqlQueryRaw<bool>(NoSubjectSql).ToListAsync(Ct)).Single();
            await transaction.CommitAsync(Ct);
        }
        else
        {
            using var transaction = context.Database.BeginTransaction();
            noSubject = context.Database.SqlQueryRaw<bool>(NoSubjectSql).AsEnumerable().Single();
            transaction.Commit();
        }

        Assert.True(noSubject, "a transaction begun on the context must carry no subject");
        // The only command sent is the test's own read, as EF Core sends it (with a trailing line
        // break): nothing ran before it.
        Assert.Equal(NoSubjectSql, Assert.Single(probe.Commands).CommandText.TrimEnd());
    }

    [Theory]
    [InlineData(Refused.Query)]
    [InlineData(Refused.QueryAsync)]
    [InlineData(Refused.SaveChangesOfTwoRows)]
    [InlineData(Refused.SaveChangesOfTwoRowsAsync)]
    [InlineData(Refused.RawInsert)]
    [InlineData(Refused.RawInsertAsync)]
    [InlineData(Refused.Scalar)]
    [InlineData(Refused.ScalarAsync)]
    public async Task ACommandWithoutATransactionIsRefusedAndReachesNoDatabase(Refused command)
    {
        await using var database = await server.CreateDatabaseAsync();
        // Were automatic transactions still enabled, SaveChanges would begin one, and with no
        // subject to set the two rows would be written.
        await using var services = Build<CountedSubjectDbContext>(database.ConnectionString);
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CountedSubjectDbContext>();
        var probe = Probe.Start();

        var thrown = await Record.ExceptionAsync(() => RunAsync(context, command));

        var refusal = Present(thrown);
        if (command is Refused.SaveChangesOfTwoRows or Refused.SaveChangesOfTwoRowsAsync)
            refusal = Present(Assert.IsType<DbUpdateException>(refusal).InnerException);
        var message = Assert.IsType<InvalidOperationException>(refusal).Message;
        Assert.Contains("outside a transaction", message);
        Assert.DoesNotContain("subject", message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, probe.TransactionsBegun);
        Assert.Empty(probe.Commands);
        Assert.Equal(0, await database.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATransactionPassedInThroughUseTransactionIsRefused(bool async)
    {
        await using var database = await server.CreateDatabaseAsync();
        await using var services = Build<SubjectDbContext>(database.ConnectionString);
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();
        await context.Database.OpenConnectionAsync(Ct);
        var connection = context.Database.GetDbConnection();
        await using var external = await connection.BeginTransactionAsync(Ct);
        var probe = Probe.Start();

        var thrown = async
            ? await Record.ExceptionAsync(async () => await context.Database.UseTransactionAsync(external, Ct))
            : Record.Exception(() => context.Database.UseTransaction(external));

        var message = Assert.IsType<InvalidOperationException>(thrown).Message;
        Assert.Contains("UseTransaction", message);
        Assert.DoesNotContain("subject", message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(context.Database.CurrentTransaction);
        Assert.Empty(probe.Commands);
        Assert.Equal(System.Data.ConnectionState.Open, connection.State);

        // Nothing runs in it through the context: a command is refused as outside a transaction.
        var command = await Record.ExceptionAsync(() => context.Rows.ToListAsync(Ct));
        Assert.Contains("outside a transaction", Assert.IsType<InvalidOperationException>(command).Message);
        Assert.Empty(probe.Commands);

        await context.Database.CloseConnectionAsync();
        Assert.Equal(System.Data.ConnectionState.Closed, connection.State);
    }

    [Theory]
    [InlineData(Entry.ExecuteAsync)]
    [InlineData(Entry.ExecuteAsyncWithAResult)]
    [InlineData(Entry.TryExecuteAsync)]
    [InlineData(Entry.TryExecuteAsyncWithAValue)]
    [InlineData(Entry.CommitAsync)]
    public async Task AUnitOfWorkRefusesATransactionBegunOnTheContext(Entry entry)
    {
        await using var database = await server.CreateDatabaseAsync();
        await using var services = Build<SubjectDbContext>(database.ConnectionString);
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<EfUnitOfWork<SubjectDbContext>>();

        // Begun on the context, outside the unit of work: not refused itself (as on UsePostgreSQL),
        // but the unit of work did not open it.
        await using var caller = await context.Database.BeginTransactionAsync(Ct);

        var ran = await AssertRefusedAsync(context, unitOfWork, entry);

        Assert.False(ran, "a refused unit of work must not run its operation");
        Assert.Same(caller, context.Database.CurrentTransaction);
        Assert.NotNull(caller.GetDbTransaction().Connection);

        // The caller still owns its transaction: committing it writes nothing of the refused work.
        await caller.CommitAsync(Ct);
        Assert.Equal(0, await database.CountRowsAsync());
    }

    [Fact]
    public async Task APooledContextWithoutASubjectRefusesACommandOutsideATransactionAndSetsNoSubject()
    {
        await using var database = await server.CreateDatabaseAsync();
        // A scoped subject port, which UsePostgreSQL refuses on a pooled context: without a subject
        // no port is read, so none is checked.
        await using var services = Build<SubjectDbContext>(
            database.ConnectionString,
            s => s.AddScoped<IUnitOfWorkSubject>(_ => new FixedSubject(Subject)),
            new ProviderOptions { PoolSize = 2 });
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<EfUnitOfWork<SubjectDbContext>>();
        var probe = Probe.Start();

        var outside = await Record.ExceptionAsync(() => context.Rows.ToListAsync(Ct));
        Assert.Contains("outside a transaction", Assert.IsType<InvalidOperationException>(outside).Message);
        Assert.Empty(probe.Commands);

        var noSubject = await unitOfWork.ExecuteAsync(
            async (_, ct) =>
            {
                await context.Rows.AddAsync(new SubjectRow { Name = "pooled" }, ct);
                await unitOfWork.CommitAsync(ct);
                return (await context.Database.SqlQueryRaw<bool>(NoSubjectSql).ToListAsync(ct)).Single();
            },
            0,
            Ct);

        Assert.True(noSubject, "a pooled context's transaction must carry no subject");
        AssertNoSubjectStatement(probe);
        Assert.Equal(1, await database.CountRowsAsync());
    }

    [Fact]
    public async Task TheRegistrationWithASubjectKeepsItsRefusalMessages()
    {
        await using var database = await server.CreateDatabaseAsync();
        await using var services = Build<SubjectDbContext>(
            database.ConnectionString, s => s.AddSingleton<IUnitOfWorkSubject>(new FixedSubject(Subject)), withSubject: true);
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SubjectDbContext>();

        var command = await Record.ExceptionAsync(() => context.Rows.ToListAsync(Ct));
        Assert.Equal(CommandRefusalWithASubject, Assert.IsType<InvalidOperationException>(command).Message);

        await context.Database.OpenConnectionAsync(Ct);
        await using var external = await context.Database.GetDbConnection().BeginTransactionAsync(Ct);
        var used = await Record.ExceptionAsync(async () => await context.Database.UseTransactionAsync(external, Ct));
        Assert.Equal(UseTransactionRefusalWithASubject, Assert.IsType<InvalidOperationException>(used).Message);
        await context.Database.CloseConnectionAsync();
    }

    private static void AssertNoSubjectStatement(Probe probe)
    {
        Assert.NotEmpty(probe.Commands);
        Assert.DoesNotContain(probe.Commands, c => c.CommandText.Contains("set_config", StringComparison.OrdinalIgnoreCase));
    }

    // Calls the unit of work at the entry point; asserts the refusal; returns whether the operation ran.
    private static async Task<bool> AssertRefusedAsync(SubjectDbContext context, EfUnitOfWork<SubjectDbContext> unitOfWork, Entry entry)
    {
        var ran = false;
        async Task Work(CancellationToken ct)
        {
            ran = true;
            await context.Rows.AddAsync(new SubjectRow { Name = "refused" }, ct);
            await unitOfWork.CommitAsync(ct);
        }

        Exception? thrown;
        switch (entry)
        {
            case Entry.ExecuteAsync:
                thrown = await Record.ExceptionAsync(() => unitOfWork.ExecuteAsync(static (w, ct) => w(ct), (Func<CancellationToken, Task>)Work, Ct));
                break;
            case Entry.ExecuteAsyncWithAResult:
                thrown = await Record.ExceptionAsync(() => unitOfWork.ExecuteAsync(
                    static async (w, ct) =>
                    {
                        await w(ct);
                        return 1;
                    },
                    (Func<CancellationToken, Task>)Work,
                    Ct));
                break;
            case Entry.TryExecuteAsync:
                thrown = await Record.ExceptionAsync(async () => await unitOfWork.TryExecuteAsync(
                    static async (w, ct) =>
                    {
                        await w(ct);
                        return Result.Success();
                    },
                    (Func<CancellationToken, Task>)Work,
                    Ct));
                break;
            case Entry.TryExecuteAsyncWithAValue:
                thrown = await Record.ExceptionAsync(async () => await unitOfWork.TryExecuteAsync(
                    static async (w, ct) =>
                    {
                        await w(ct);
                        return Result.Success(1);
                    },
                    (Func<CancellationToken, Task>)Work,
                    Ct));
                break;
            case Entry.CommitAsync:
                // The change is staged outside any operation; only the commit is the unit of work's.
                await context.Rows.AddAsync(new SubjectRow { Name = "refused" }, Ct);
                thrown = await Record.ExceptionAsync(async () => await unitOfWork.CommitAsync(Ct));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(entry), entry, null);
        }

        var message = Assert.IsType<InvalidOperationException>(thrown).Message;
        Assert.Contains("did not open", message);
        Assert.DoesNotContain("subject", message, StringComparison.OrdinalIgnoreCase);
        return ran;
    }

    private static async Task RunAsync(SubjectDbContext context, Refused command)
    {
        switch (command)
        {
            case Refused.Query:
                _ = context.Rows.ToList();
                break;
            case Refused.QueryAsync:
                _ = await context.Rows.ToListAsync(Ct);
                break;
            case Refused.SaveChangesOfTwoRows:
                context.Rows.AddRange(new SubjectRow { Name = "one" }, new SubjectRow { Name = "two" });
                context.SaveChanges();
                break;
            case Refused.SaveChangesOfTwoRowsAsync:
                await context.Rows.AddRangeAsync([new SubjectRow { Name = "one" }, new SubjectRow { Name = "two" }], Ct);
                await context.SaveChangesAsync(Ct);
                break;
            case Refused.RawInsert:
                context.Database.ExecuteSql($"insert into subject_rows (\"Id\", \"Name\") values ({Guid.NewGuid()}, 'raw')");
                break;
            case Refused.RawInsertAsync:
                await context.Database.ExecuteSqlAsync($"insert into subject_rows (\"Id\", \"Name\") values ({Guid.NewGuid()}, 'raw')", Ct);
                break;
            case Refused.Scalar:
                _ = context.GetService<IRelationalDatabaseCreator>().HasTables();
                break;
            case Refused.ScalarAsync:
                _ = await context.GetService<IRelationalDatabaseCreator>().HasTablesAsync(Ct);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(command), command, null);
        }
    }

    private static async Task<long> TransactionIdAsync(SubjectDbContext context, CancellationToken ct) =>
        (await context.Database.SqlQueryRaw<long>("select txid_current() as \"Value\"").ToListAsync(ct)).Single();

    private static ServiceProvider Build<TContext>(
        string connectionString,
        Action<IServiceCollection>? configure = null,
        ProviderOptions? options = null,
        bool withSubject = false)
        where TContext : SubjectDbContext
    {
        var services = new ServiceCollection();
        configure?.Invoke(services);
        services.AddMicroKitPersistence(p => p.AddEntityFrameworkCore(ef =>
        {
            if (withSubject)
                ef.UsePostgreSQL<TContext>(connectionString, Probe.NpgsqlOptions, options);
            else
                ef.UsePostgreSQLWithoutSubject<TContext>(connectionString, Probe.NpgsqlOptions, options);
            ef.AddUnitOfWork<TContext>();
        }));
        return services.BuildServiceProvider(validateScopes: true);
    }

    private static Exception Present(Exception? exception)
    {
        Assert.NotNull(exception);
        return exception;
    }

    private sealed class FixedSubject(Guid? subject) : IUnitOfWorkSubject
    {
        public Guid? Current => subject;
    }
}
