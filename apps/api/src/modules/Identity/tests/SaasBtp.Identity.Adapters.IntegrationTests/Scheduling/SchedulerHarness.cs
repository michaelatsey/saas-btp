using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Adapters.Scheduling;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Scheduling;

/// <summary>
/// What the scheduler's tests share: the module with a clock and a capturing logger, its scheduler, a
/// run of one registered job through the scheduler's own per-job path, OpenIddict rows written with the
/// creation date a test needs, and reads of them as the container's superuser.
/// </summary>
internal static class SchedulerHarness
{
    /// <summary>How long a test waits for a run it caused, before it fails rather than hangs.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The module on <paramref name="connectionString"/>, with <paramref name="clock"/>, every log event
    /// captured by <paramref name="logs"/> when given, and <paramref name="configure"/> after the module
    /// (a test's own jobs, registered after the module's).
    /// </summary>
    public static ModuleServices Module(
        string connectionString,
        TimeProvider clock,
        CapturingLoggerProvider? logs = null,
        Action<IServiceCollection>? configure = null) =>
        ModuleServices.Start(
            connectionString,
            services =>
            {
                if (logs is not null)
                    services.AddLogging(logging => logging.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
                configure?.Invoke(services);
            },
            clock);

    /// <summary>The module's one scheduler, as the host would start it.</summary>
    public static Scheduler SchedulerOf(ModuleServices module)
    {
        using var scope = module.Scope();
        return Assert.Single(scope.ServiceProvider.GetServices<IHostedService>().OfType<Scheduler>());
    }

    /// <summary>Runs the registered job named <paramref name="name"/> once, as a run of the scheduler runs it.</summary>
    public static Task RunJobAsync(ModuleServices module, string name)
    {
        var scheduler = SchedulerOf(module);
        return scheduler.RunJobAsync(Assert.Single(scheduler.Jobs, job => job.Name == name), TestContext.Current.CancellationToken)
            .WaitAsync(Patience, TestContext.Current.CancellationToken);
    }

    /// <summary>A connection string of <paramref name="baseConnectionString"/>'s role with a pool of its own, named <paramref name="applicationName"/>.</summary>
    public static string OwnPool(string baseConnectionString, string applicationName, bool oneUnresetConnection = false)
    {
        var builder = new NpgsqlConnectionStringBuilder(baseConnectionString) { ApplicationName = applicationName };
        if (oneUnresetConnection)
        {
            builder.MaxPoolSize = 1;
            builder.NoResetOnClose = true;
        }

        return builder.ConnectionString;
    }

    /// <summary>Closes every idle connection of <paramref name="connectionString"/>'s pool.</summary>
    public static void ClearPool(string connectionString)
    {
        using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>
    /// Inserts an authorization created at <paramref name="created"/>, as <c>saasbtp_identity</c>, and
    /// returns its identifier.
    /// </summary>
    public static async Task<Guid> InsertAuthorizationAsync(
        IdentityDatabase database, Guid subject, string status, DateTimeOffset created, string type = "ad-hoc")
    {
        var id = Guid.CreateVersion7();
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.authorizations (id, creation_date, status, subject, type)
            values (@id, @created, @status, @subject, @type)
            """,
            ("id", id),
            ("created", created.ToUniversalTime()),
            ("status", status),
            ("subject", subject.ToString()),
            ("type", type));
        return id;
    }

    /// <summary>
    /// Inserts a token created at <paramref name="created"/>, of <paramref name="authorization"/> when
    /// given, expiring at <paramref name="expires"/> (30 days after its creation by default), of
    /// <paramref name="type"/>, as <c>saasbtp_identity</c>, and returns its identifier.
    /// </summary>
    /// <remarks>
    /// The default type, <c>refresh_token</c>, is one OpenIddict never stores: the prune selects such a row
    /// by its status, expiry and authorization alone. A test of what ADR-ARCH-072 keeps passes OpenIddict's
    /// own type, <see cref="OpenIddict.Abstractions.OpenIddictConstants.TokenTypeIdentifiers.RefreshToken"/>.
    /// </remarks>
    public static async Task<Guid> InsertTokenAsync(
        IdentityDatabase database, Guid subject, string status, DateTimeOffset created, Guid? authorization = null, DateTimeOffset? expires = null,
        string type = "refresh_token", bool noExpiry = false)
    {
        var id = Guid.CreateVersion7();
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.tokens (id, authorization_id, creation_date, expiration_date, status, subject, type)
            values (@id, @authorization, @created, @expires, @status, @subject, @type)
            """,
            ("id", id),
            ("authorization", authorization),
            ("created", created.ToUniversalTime()),
            ("expires", noExpiry ? (object?)null : (expires ?? created.AddDays(30)).ToUniversalTime()),
            ("status", status),
            ("subject", subject.ToString()),
            ("type", type));
        return id;
    }

    /// <summary>Sets a token's status, committed, as <c>saasbtp_identity</c>.</summary>
    public static Task<int> SetTokenStatusAsync(IdentityDatabase database, Guid token, string status) =>
        IdentityDatabase.ExecuteAsync(
            database.Identity,
            "update identity.tokens set status = @status where id = @id",
            ("status", status),
            ("id", token));

    /// <summary>Whether the token is still in the store, read as the container's superuser.</summary>
    public static async Task<bool> TokenExistsAsync(IdentityDatabase database, Guid token) =>
        (await database.ReadAsSuperuserAsync("select id::text from identity.tokens where id = @id", ("id", token))).Count == 1;

    /// <summary>Whether the authorization is still in the store, read as the container's superuser.</summary>
    public static async Task<bool> AuthorizationExistsAsync(IdentityDatabase database, Guid authorization) =>
        (await database.ReadAsSuperuserAsync("select id::text from identity.authorizations where id = @id", ("id", authorization))).Count == 1;

    /// <summary>
    /// The clock's instant at the real now, truncated to whole microseconds, <c>timestamptz</c>'s
    /// resolution, so that a row written at a threshold compares equal to it.
    /// </summary>
    public static DateTimeOffset NowToTheMicrosecond()
    {
        var ticks = DateTimeOffset.UtcNow.UtcTicks;
        return new DateTimeOffset(ticks - (ticks % TimeSpan.TicksPerMicrosecond), TimeSpan.Zero);
    }

    /// <summary>
    /// The first <see cref="PostgresException"/> with <paramref name="sqlState"/> in
    /// <paramref name="exception"/>'s whole chain: its inner exceptions, and an aggregate's.
    /// </summary>
    public static PostgresException? FindSqlState(Exception? exception, string sqlState) => exception switch
    {
        null => null,
        PostgresException postgres when postgres.SqlState == sqlState => postgres,
        AggregateException aggregate => aggregate.InnerExceptions.Select(inner => FindSqlState(inner, sqlState)).FirstOrDefault(found => found is not null),
        _ => FindSqlState(exception.InnerException, sqlState),
    };
}

/// <summary>
/// A fake clock that also records the schedule of every timer created on it: its first due time and its
/// period, as the timer's owner asked for them. A test reads the scheduler's cadence there, which the
/// count of runs alone cannot show, since a periodic timer coalesces the ticks it has not yet delivered.
/// </summary>
internal sealed class TimerRecordingClock(DateTimeOffset start) : FakeTimeProvider(start)
{
    private readonly ConcurrentQueue<(TimeSpan DueTime, TimeSpan Period)> _timers = new();

    public IReadOnlyList<(TimeSpan DueTime, TimeSpan Period)> Timers => [.. _timers];

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        _timers.Enqueue((dueTime, period));
        return base.CreateTimer(callback, state, dueTime, period);
    }
}

/// <summary>Counts the transactions the module's context begins: one per unit of work.</summary>
internal sealed class TransactionCounter : DbTransactionInterceptor
{
    private int _started;

    public int Started => _started;

    public override ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _started);
        return ValueTask.FromResult(result);
    }

    public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        Interlocked.Increment(ref _started);
        return result;
    }

    /// <summary>Adds the interceptor to the module's context in <paramref name="services"/>.</summary>
    public void AddTo(IServiceCollection services) =>
        services.ConfigureDbContext<IdentityStoreDbContext>(options => options.AddInterceptors(this));
}

/// <summary>
/// What the test jobs did, in order, shared by every scope of one test's module; a test waits on it
/// for the entries a run must have written, never on a delay.
/// </summary>
internal sealed class JobLog
{
    private readonly ConcurrentQueue<JobEntry> _entries = new();
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IReadOnlyList<JobEntry> Entries => [.. _entries];

    public void Add(JobEntry entry)
    {
        _entries.Enqueue(entry);
        Interlocked.Exchange(ref _changed, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
    }

    /// <summary>Returns once <paramref name="done"/> holds of the entries; fails the test after <see cref="SchedulerHarness.Patience"/>.</summary>
    public async Task WaitForAsync(Func<IReadOnlyList<JobEntry>, bool> done)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(SchedulerHarness.Patience);
        while (true)
        {
            var changed = Volatile.Read(ref _changed).Task;
            if (done(Entries))
                return;
            await changed.WaitAsync(patience.Token);
        }
    }

    public int Count(string job) => Entries.Count(entry => entry.Job == job);
}

/// <summary>One run of a test job: its name, the transaction it ran in, the connection's backend and the subject it read.</summary>
internal sealed record JobEntry(string Job, long TransactionId, int Backend, string? Subject, bool Succeeded = true);
