using System.Collections.Concurrent;
using System.Data.Common;
using System.Runtime.CompilerServices;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenIddict.EntityFrameworkCore.Models;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;
using SaasBtp.Identity.Adapters.Scheduling;
using SaasBtp.Testing;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;

/// <summary>
/// The collection of every test that prunes OpenIddict's entries, or reads which old entries a prune
/// selects: the prune reads every old row of the shared database, so these tests run one after the other.
/// Every other test of the assembly writes only rows the prune does not select: created now, valid,
/// unexpired, of a valid authorization or none.
/// </summary>
[CollectionDefinition(Name)]
public sealed class OldEntries
{
    public const string Name = "OpenIddict prune, old rows";
}

/// <summary>
/// The collection of the tests that lock a whole OpenIddict table (<c>lock table ... in exclusive mode</c>):
/// xUnit runs it alone, after the parallel collections, as it runs <see cref="TurnstileTable"/>. A table
/// lock request queues every later request on the table, the row locks of another test's transactions
/// included, and such a wait would be read by that test as one on a row. Running alone, it also never runs
/// with <see cref="OldEntries"/>.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WholeTables
{
    public const string Name = "OpenIddict tables, locked whole";
}

/// <summary>The comments that start the prune's locking statements, and EF Core's statements that change the locked rows.</summary>
internal static class Markers
{
    public const string PruneTokens = "-- saasbtp: prune tokens";
    public const string PruneAuthorizations = "-- saasbtp: prune authorizations";

    /// <summary>EF Core's statement that deletes tokens, whatever its quoting.</summary>
    public static bool DeletesTokens(string text) => IsStatement(text, "DELETE FROM", "tokens");

    /// <summary>EF Core's statement that deletes authorizations.</summary>
    public static bool DeletesAuthorizations(string text) => IsStatement(text, "DELETE FROM", "authorizations");

    /// <summary>EF Core's statement that updates tokens.</summary>
    public static bool UpdatesTokens(string text) => IsStatement(text, "UPDATE", "tokens");

    /// <summary>EF Core's statement that updates authorizations.</summary>
    public static bool UpdatesAuthorizations(string text) => IsStatement(text, "UPDATE", "authorizations");

    private static bool IsStatement(string text, string verb, string table)
    {
        var unquoted = text.Replace("\"", string.Empty, StringComparison.Ordinal).TrimStart();
        return unquoted.StartsWith($"{verb} identity.{table} ", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Checks on the statements the module's context sent.</summary>
internal static class Statements
{
    /// <summary>
    /// An <c>update</c> or a <c>delete</c> of the host's stores names the locked rows by one array parameter,
    /// <c>id = ANY (@ids)</c> (EF.Parameter, which Npgsql translates so), not by one parameter a row.
    /// </summary>
    public static void AssertOnLockedIdentifiers(Statement statement)
    {
        Assert.Matches(@"\.id = ANY \(@[A-Za-z0-9_]+\)", statement.Text);
        Assert.Single(statement.Parameters, parameter => parameter.Value is Guid[]);
    }

    /// <summary>The identifiers a statement of <see cref="AssertOnLockedIdentifiers"/>'s form was sent with, in order.</summary>
    public static Guid[] LockedIdentifiers(Statement statement)
    {
        AssertOnLockedIdentifiers(statement);
        return (Guid[])statement.Parameters.Single(parameter => parameter.Value is Guid[]).Value!;
    }
}

/// <summary>One statement the module's context sent: its text, its transaction, and its parameters.</summary>
internal sealed record Statement(string Text, int Transaction, IReadOnlyList<NpgsqlParameter> Parameters);

/// <summary>
/// A test's hold on the module's statements: it records each one, in order, with the transaction it ran in;
/// pauses a statement a test names, before it is sent, until the test releases it; and rewrites a statement
/// a test names, once (an injected failure). Added to the module's context with <see cref="AddTo"/>.
/// </summary>
internal sealed class StatementGate : DbCommandInterceptor
{
    private static readonly ConditionalWeakTable<DbTransaction, object> TransactionNumbers = new();
    private static int _lastTransaction;

    private readonly ConcurrentQueue<Statement> _statements = new();
    private readonly ConcurrentQueue<Statement> _failed = new();
    private readonly ConcurrentQueue<Pause> _pauses = new();
    private readonly ConcurrentQueue<Rewrite> _rewrites = new();

    public IReadOnlyList<Statement> Statements => [.. _statements];

    public IReadOnlyList<Statement> Failed => [.. _failed];

    /// <summary>Pauses the <paramref name="occurrence"/>th statement <paramref name="match"/> holds of, before it is sent.</summary>
    public Pause PauseBefore(Func<string, bool> match, int occurrence = 1)
    {
        var pause = new Pause(match, occurrence);
        _pauses.Enqueue(pause);
        return pause;
    }

    /// <summary>Pauses the <paramref name="occurrence"/>th statement that contains <paramref name="marker"/>.</summary>
    public Pause PauseBefore(string marker, int occurrence = 1) =>
        PauseBefore(text => text.Contains(marker, StringComparison.Ordinal), occurrence);

    /// <summary>Replaces the text of the first statement <paramref name="match"/> holds of with what <paramref name="replace"/> returns.</summary>
    public void RewriteOnce(Func<string, bool> match, Func<string, string> replace) => _rewrites.Enqueue(new Rewrite(match, replace));

    /// <summary>The statements that contain <paramref name="marker"/>.</summary>
    public IReadOnlyList<Statement> Containing(string marker) =>
        [.. Statements.Where(statement => statement.Text.Contains(marker, StringComparison.Ordinal))];

    /// <summary>
    /// Asserts that the unit of work seen waiting on a lock waits on a code challenge (b), and asked for no account's row
    /// (e) before it (ADR-ARCH-057 decision 5): among the statements from <paramref name="from"/> on, the last one sent
    /// is on the challenges and none holds an account. A hold is an insert, then a <c>for update</c>: either can wait.
    /// </summary>
    public void AssertWaitsOnAChallengeBeforeAnyAccount(int from = 0)
    {
        var sent = Statements.Skip(from).Select(statement => statement.Text).ToList();
        Assert.Contains("identity.code_challenges", sent[^1], StringComparison.Ordinal);
        Assert.DoesNotContain(sent, text => text.Contains("from identity.accounts", StringComparison.Ordinal)
            && (text.Contains("for share", StringComparison.Ordinal) || text.Contains("for update", StringComparison.Ordinal)));
    }

    public void AddTo(IServiceCollection services) =>
        services.ConfigureDbContext<IdentityStoreDbContext>(options => options.AddInterceptors(this));

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        await BeforeAsync(command, cancellationToken);
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await BeforeAsync(command, cancellationToken);
        return result;
    }

    public override async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        await BeforeAsync(command, cancellationToken);
        return result;
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        BeforeAsync(command, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        return result;
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        BeforeAsync(command, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        return result;
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        BeforeAsync(command, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        return result;
    }

    public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        _failed.Enqueue(Record(command));
        return Task.CompletedTask;
    }

    public override void CommandFailed(DbCommand command, CommandErrorEventData eventData) => _failed.Enqueue(Record(command));

    private async ValueTask BeforeAsync(DbCommand command, CancellationToken cancellationToken)
    {
        foreach (var rewrite in _rewrites)
        {
            if (rewrite.TryClaim(command.CommandText))
                command.CommandText = rewrite.Replace(command.CommandText);
        }

        _statements.Enqueue(Record(command));
        foreach (var pause in _pauses)
        {
            if (pause.TryClaim(command.CommandText))
                await pause.HoldAsync(cancellationToken);
        }
    }

    private static Statement Record(DbCommand command)
    {
        var transaction = command.Transaction is { } current
            ? (int)TransactionNumbers.GetValue(current, static _ => Interlocked.Increment(ref _lastTransaction))
            : 0;
        return new Statement(
            command.CommandText,
            transaction,
            [.. command.Parameters.Cast<NpgsqlParameter>().Select(parameter => parameter.Clone())]);
    }

    private sealed class Rewrite(Func<string, bool> match, Func<string, string> replace)
    {
        private int _claimed;

        public Func<string, string> Replace => replace;

        public bool TryClaim(string text) => match(text) && Interlocked.Exchange(ref _claimed, 1) == 0;
    }
}

/// <summary>One statement a <see cref="StatementGate"/> holds back: reached once it is about to be sent, sent once released.</summary>
internal sealed class Pause(Func<string, bool> match, int occurrence)
{
    private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _seen;

    /// <summary>Returns once the statement is held; fails the test after <see cref="Scheduling.SchedulerHarness.Patience"/>.</summary>
    public Task Reached => _reached.Task.WaitAsync(Patience, TestContext.Current.CancellationToken);

    public void Release() => _released.TrySetResult();

    internal bool TryClaim(string text) => match(text) && Interlocked.Increment(ref _seen) == occurrence;

    internal async Task HoldAsync(CancellationToken cancellationToken)
    {
        _reached.TrySetResult();
        await _released.Task.WaitAsync(Patience, cancellationToken);
    }
}

/// <summary>Counts the module's transactions that roll back.</summary>
internal sealed class RollbackCounter : DbTransactionInterceptor
{
    private int _rolledBack;
    private int _committed;

    public int RolledBack => _rolledBack;

    public int Committed => _committed;

    public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _rolledBack);
        return Task.CompletedTask;
    }

    public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => Interlocked.Increment(ref _rolledBack);

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _committed);
        return Task.CompletedTask;
    }

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => Interlocked.Increment(ref _committed);

    public void AddTo(IServiceCollection services) =>
        services.ConfigureDbContext<IdentityStoreDbContext>(options => options.AddInterceptors(this));
}

/// <summary>
/// A transaction of another session, open until disposed (rolled back) or committed: the rows and locks a
/// test holds while the module runs.
/// </summary>
internal sealed class Held : IAsyncDisposable
{
    private readonly NpgsqlConnection _connection;
    private NpgsqlTransaction? _transaction;
    private int _disposed;

    private Held(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        _connection = connection;
        _transaction = transaction;
    }

    public static async Task<Held> BeginAsync(string connectionString)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        return new Held(connection, await connection.BeginTransactionAsync(cancellationToken));
    }

    public async Task<int> ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = Command(sql, parameters);
        return await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    public async Task<List<Guid>> IdsAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var command = Command(sql, parameters);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var ids = new List<Guid>();
        while (await reader.ReadAsync(cancellationToken))
            ids.Add(reader.GetGuid(0));
        return ids;
    }

    public async Task CommitAsync()
    {
        await _transaction!.CommitAsync(TestContext.Current.CancellationToken);
        _transaction = null;
    }

    /// <summary>
    /// Rolls back and closes, once: Npgsql reuses a transaction object for the next transaction of the same
    /// pooled connection, so a second dispose of the same object would end another session's transaction.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;
        if (_transaction is not null)
            await _transaction.DisposeAsync();
        _transaction = null;
        await _connection.DisposeAsync();
    }

    private NpgsqlCommand Command(string sql, (string Name, object? Value)[] parameters)
    {
        var command = new NpgsqlCommand(sql, _connection, _transaction);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }
}

/// <summary>Seeds, reads and probes OpenIddict's rows, and watches the sessions that wait on them.</summary>
internal static class Rows
{
    /// <summary>The age of an old entry: past the prune's 14 days.</summary>
    public static readonly TimeSpan Old = TimeSpan.FromDays(20);

    /// <summary>A connection string of the module's role whose sessions are named <paramref name="applicationName"/>.</summary>
    public static string Named(IdentityDatabase database, string applicationName) =>
        OwnPool(database.Identity, $"{applicationName}-{Guid.NewGuid():N}"[..Math.Min(60, applicationName.Length + 13)]);

    /// <summary>The application name of a connection string.</summary>
    public static string ApplicationName(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString).ApplicationName!;

    /// <summary>Seeds an account, whose identifier is the subject of its sessions; returns it.</summary>
    public static Task<Guid> AccountAsync(IdentityDatabase database)
    {
        var mail = $"{Guid.NewGuid():N}@sessions.test";
        return IdentityAccounts.SeedAsync(database.Identity, DateTimeOffset.UtcNow, new SeededContact("email", mail, mail.ToUpperInvariant()));
    }

    /// <summary>Inserts an authorization of every column a test names, committed; returns its identifier.</summary>
    public static async Task<Guid> AuthorizationAsync(IdentityDatabase database, string? subject, string? status, DateTimeOffset? created, string? type = "ad-hoc")
    {
        var id = Guid.CreateVersion7();
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            "insert into identity.authorizations (id, creation_date, status, subject, type) values (@id, @created, @status, @subject, @type)",
            ("id", id), ("created", created?.ToUniversalTime()), ("status", status), ("subject", subject), ("type", type));
        return id;
    }

    /// <summary>
    /// Inserts a token of every column a test names, committed; returns its identifier. Its <paramref name="type"/> is
    /// one OpenIddict stores, the refresh token's by default: a redeemed one of a valid session is kept until it
    /// expires (ADR-ARCH-072), so a test that prunes a redeemed token passes the authorization code's.
    /// </summary>
    public static async Task<Guid> TokenAsync(
        IdentityDatabase database, string? subject, string? status, DateTimeOffset? created, Guid? authorization, DateTimeOffset? expires,
        string type = TokenTypeIdentifiers.RefreshToken)
    {
        var id = Guid.CreateVersion7();
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.tokens (id, authorization_id, creation_date, expiration_date, status, subject, type)
            values (@id, @authorization, @created, @expires, @status, @subject, @type)
            """,
            ("id", id), ("authorization", authorization), ("created", created?.ToUniversalTime()),
            ("expires", expires?.ToUniversalTime()), ("status", status), ("subject", subject), ("type", type));
        return id;
    }

    /// <summary>A token's status as committed, or null when it is no longer in the store.</summary>
    public static async Task<string?> TokenStatusAsync(IdentityDatabase database, Guid token) =>
        (await database.ReadAsSuperuserAsync("select coalesce(status, '(null)') from identity.tokens where id = @id", ("id", token))).SingleOrDefault();

    /// <summary>An authorization's status as committed, or null when it is no longer in the store.</summary>
    public static async Task<string?> AuthorizationStatusAsync(IdentityDatabase database, Guid authorization) =>
        (await database.ReadAsSuperuserAsync("select coalesce(status, '(null)') from identity.authorizations where id = @id", ("id", authorization))).SingleOrDefault();

    /// <summary>
    /// Which of <paramref name="ids"/> another transaction of the module's role can lock now, in
    /// <paramref name="mode"/> (<c>share</c>, <c>key share</c>, <c>update</c>), skipping those it cannot.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> LockableAsync(IdentityDatabase database, string table, string mode, IEnumerable<Guid> ids)
    {
        await using var probe = await Held.BeginAsync(database.Identity);
        return (await probe.IdsAsync(
            $"select id from identity.{table} where id = any(@ids) order by id for {mode} skip locked",
            ("ids", ids.ToArray()))).ToHashSet();
    }

    /// <summary>Returns once a session named <paramref name="applicationName"/> waits on a lock; fails the test after <see cref="Scheduling.SchedulerHarness.Patience"/>.</summary>
    public static async Task WaitingOnALockAsync(IdentityDatabase database, string applicationName, string waitEvent = "%")
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(Patience);
        while (true)
        {
            var waiting = await database.ReadAsSuperuserAsync(
                "select pid::text from pg_stat_activity where application_name = @name and wait_event_type = 'Lock' and wait_event like @event",
                ("name", applicationName), ("event", waitEvent));
            if (waiting.Count > 0)
                return;
            await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
        }
    }

    /// <summary>Whether a session named <paramref name="applicationName"/> waits on a lock its transaction cannot get now.</summary>
    public static async Task<bool> IsWaitingAsync(IdentityDatabase database, string applicationName) =>
        (await database.ReadAsSuperuserAsync(
            "select pid::text from pg_stat_activity where application_name = @name and wait_event_type = 'Lock'",
            ("name", applicationName))).Count > 0;

    /// <summary>The token store the module resolves, as the host's type (ADR-ARCH-061, the plan's N3).</summary>
    public static IdentityTokenStore Tokens(IServiceProvider services) =>
        (IdentityTokenStore)services.GetRequiredService<OpenIddict.Abstractions.IOpenIddictTokenStore<OpenIddictEntityFrameworkCoreToken<Guid>>>();

    /// <summary>The authorization store the module resolves, as the host's type.</summary>
    public static IdentityAuthorizationStore Authorizations(IServiceProvider services) =>
        (IdentityAuthorizationStore)services.GetRequiredService<OpenIddict.Abstractions.IOpenIddictAuthorizationStore<OpenIddictEntityFrameworkCoreAuthorization<Guid>>>();

    /// <summary>Locks the account's row <c>for update</c>, class (e) of ADR-ARCH-057 decision 5, in the unit of work's transaction.</summary>
    public static Task<IReadOnlyList<Guid>> LockAccountAsync(IServiceProvider services, Guid account) =>
        services.GetRequiredService<IUnitOfWorkSqlQuery<IdentityStoreDbContext>>().SqlQueryAsync<Guid>(
            $"select id as \"Value\" from identity.accounts where id = {account} for update",
            TestContext.Current.CancellationToken);
}

/// <summary>Module helpers for the prune.</summary>
internal static class Prune
{
    /// <summary>
    /// The module, with <paramref name="configure"/>, with every scheduled registration other than
    /// <see cref="OpenIddictPruning"/> removed, of both kinds (<c>AddScheduledJob</c> and
    /// <c>AddScheduledCall</c>, which both register a <see cref="ScheduledJob"/>): a run of the scheduler
    /// then runs the OpenIddict prune only, whatever job is registered later.
    /// </summary>
    public static Action<IServiceCollection> OnlyOpenIddictPruning(Action<IServiceCollection>? configure = null) => services =>
    {
        foreach (var descriptor in services.Where(descriptor => descriptor.ImplementationInstance is ScheduledJob job && job.Name != nameof(OpenIddictPruning)).ToList())
            services.Remove(descriptor);
        configure?.Invoke(services);
    };

    /// <summary>Runs the OpenIddict prune once, through the scheduler's per-job path.</summary>
    public static Task RunAsync(ModuleServices module) => RunJobAsync(module, nameof(OpenIddictPruning));

    /// <summary>Prunes every old entry nothing holds, so that a test starts from its own rows only.</summary>
    public static async Task ClearAsync(IdentityDatabase database)
    {
        await using var module = Module(database.Identity, new Microsoft.Extensions.Time.Testing.FakeTimeProvider(NowToTheMicrosecond()));
        await RunAsync(module);
    }
}

/// <summary>
/// A pool of its own, named as <see cref="Rows.Named"/> names it, whose connections are closed with the test:
/// left idle, those of every test of the class count against the server's connections for minutes. Declare it
/// before the module that uses it, so that it is disposed after.
/// </summary>
internal sealed class NamedPool(IdentityDatabase database, string applicationName) : IDisposable
{
    public string ConnectionString { get; } = Rows.Named(database, applicationName);

    public string ApplicationName => Rows.ApplicationName(ConnectionString);

    public void Dispose() => ClearPool(ConnectionString);
}
