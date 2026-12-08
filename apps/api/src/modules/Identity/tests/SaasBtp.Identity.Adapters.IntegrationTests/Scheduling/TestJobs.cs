using MicroKit.Persistence.EntityFrameworkCore;
using Npgsql;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Adapters.Scheduling;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Scheduling;

/// <summary>
/// Reads, on the job's own unit of work, what proves where it runs: its transaction, the connection's
/// backend, and the subject, <c>nullif(current_setting('app.user_id', true), '')</c> as
/// <c>identity.session_is_active</c> reads it (a pooled connection reads a setting once defined as
/// <c>''</c>, <c>0006__identity__create_session_function.sql</c>).
/// </summary>
internal static class JobProbe
{
    public static async Task<JobEntry> ReadAsync(IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql, string job, CancellationToken cancellationToken)
    {
        var transaction = Assert.Single(await sql.SqlQueryAsync<long>($"select txid_current() as \"Value\"", cancellationToken));
        var backend = Assert.Single(await sql.SqlQueryAsync<int>($"select pg_backend_pid() as \"Value\"", cancellationToken));
        var subject = Assert.Single(await sql.SqlQueryAsync<string?>(
            $"select nullif(current_setting('app.user_id', true), '') as \"Value\"", cancellationToken));
        return new JobEntry(job, transaction, backend, subject);
    }
}

/// <summary>Records its run.</summary>
internal sealed class FirstJob(JobLog log, IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql) : IScheduledJob
{
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        log.Add(await JobProbe.ReadAsync(sql, nameof(FirstJob), cancellationToken));
        return false;
    }
}

/// <summary>Records its run; registered last, its entry closes a run.</summary>
internal sealed class SecondJob(JobLog log, IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql) : IScheduledJob
{
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        log.Add(await JobProbe.ReadAsync(sql, nameof(SecondJob), cancellationToken));
        return false;
    }
}

/// <summary>Asks to be run again once within the same run: two units of work.</summary>
internal sealed class RepeatingJob(JobLog log, IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql) : IScheduledJob
{
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        log.Add(await JobProbe.ReadAsync(sql, nameof(RepeatingJob), cancellationToken));
        return log.Count(nameof(RepeatingJob)) % 2 == 1;
    }
}

/// <summary>Throws on its first run, succeeds on the next ones.</summary>
internal sealed class FailingOnceJob(JobLog log) : IScheduledJob
{
    public const string Failure = "The first run of FailingOnceJob fails, as the test plans.";

    public Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        var first = log.Count(nameof(FailingOnceJob)) == 0;
        log.Add(new JobEntry(nameof(FailingOnceJob), 0, 0, null, Succeeded: !first));
        return first ? throw new InvalidOperationException(Failure) : Task.FromResult(false);
    }
}

/// <summary>
/// Throws an <see cref="AggregateException"/> of <see cref="Count"/> errors, the second a database error
/// with a SQLSTATE, as OpenIddict's own bulk prune did once a statement failed (before ADR-ARCH-061 decision 4).
/// </summary>
internal sealed class AggregateFailingJob(JobLog log) : IScheduledJob
{
    public const int Count = 1000;

    public const string DatabaseError = "canceling statement due to lock timeout (planned by the test)";

    public static string Other(int index) => $"Planned error {index} of the aggregate.";

    public Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        log.Add(new JobEntry(nameof(AggregateFailingJob), 0, 0, null, Succeeded: false));
        var errors = Enumerable.Range(0, Count)
            .Select(index => index == 1
                ? new InvalidOperationException("A wrapper of the database error.", new PostgresException(DatabaseError, "ERROR", "ERROR", "55P03"))
                : new InvalidOperationException(Other(index)))
            .ToList();
        throw new AggregateException("Planned aggregate.", errors);
    }
}

/// <summary>
/// Runs the module's OpenIddict pruning job in its unit of work, then reads, in the same transaction,
/// the lock timeout it set and the deadlock timeout it read.
/// </summary>
internal sealed class LockTimeoutProbe(OpenIddictPruning pruning, IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql, LockTimeoutLog log) : IScheduledJob
{
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        await pruning.RunAsync(cancellationToken);
        log.Add(new LockTimeoutReading(
            Assert.Single(await sql.SqlQueryAsync<string>($"select current_setting('lock_timeout') as \"Value\"", cancellationToken)),
            Assert.Single(await sql.SqlQueryAsync<string>($"select current_setting('deadlock_timeout') as \"Value\"", cancellationToken)),
            Assert.Single(await sql.SqlQueryAsync<int>($"select pg_backend_pid() as \"Value\"", cancellationToken))));
        return false;
    }
}

/// <summary>Reads, in a unit of work of its own, the lock timeout the connection has.</summary>
internal sealed class LockTimeoutReader(IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql, LockTimeoutLog log) : IScheduledJob
{
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        log.Add(new LockTimeoutReading(
            Assert.Single(await sql.SqlQueryAsync<string>($"select current_setting('lock_timeout') as \"Value\"", cancellationToken)),
            Assert.Single(await sql.SqlQueryAsync<string>($"select current_setting('deadlock_timeout') as \"Value\"", cancellationToken)),
            Assert.Single(await sql.SqlQueryAsync<int>($"select pg_backend_pid() as \"Value\"", cancellationToken))));
        return false;
    }
}

/// <summary>What <see cref="LockTimeoutProbe"/> and <see cref="LockTimeoutReader"/> read, in order.</summary>
internal sealed class LockTimeoutLog
{
    private readonly List<LockTimeoutReading> _readings = [];

    public IReadOnlyList<LockTimeoutReading> Readings
    {
        get
        {
            lock (_readings)
                return [.. _readings];
        }
    }

    public void Add(LockTimeoutReading reading)
    {
        lock (_readings)
            _readings.Add(reading);
    }
}

/// <summary>The two settings, as <c>current_setting</c> writes them, and the connection's backend.</summary>
internal sealed record LockTimeoutReading(string LockTimeout, string DeadlockTimeout, int Backend);

/// <summary>What <see cref="InterruptedCall"/> was asked to do, and what its record received.</summary>
internal sealed class CallTrace
{
    public CallTrace(string stopAt) => StopAt = stopAt;

    /// <summary><c>check</c>: the check of the second claim throws; <c>stop</c>: the host stops during its call.</summary>
    public string StopAt { get; }

    public CancellationTokenSource Stop { get; } = new();

    public List<(string Claim, string? Result)> Recorded { get; } = [];

    public bool RecordCancellable { get; set; } = true;
}

/// <summary>A call job of three claims whose second is interrupted, by its check or by the host's stop.</summary>
internal sealed class InterruptedCall(CallTrace trace) : IScheduledCall<string, string>, IScheduledCallCheck<string>
{
    public const string CheckFailure = "The check of b failed.";

    public Task<IReadOnlyList<string>> ClaimAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>(["a", "b", "c"]);

    public Task<bool> StillDueAsync(string claim, CancellationToken cancellationToken) =>
        trace.StopAt == "check" && claim == "b" ? throw new InvalidOperationException(CheckFailure) : Task.FromResult(true);

    public Task<string?> CallAsync(string claim, CancellationToken cancellationToken)
    {
        if (trace.StopAt == "stop" && claim == "b")
        {
            trace.Stop.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
        }

        return Task.FromResult<string?>("sent-" + claim);
    }

    public Task RecordAsync(IReadOnlyList<CallOutcome<string, string>> outcomes, CancellationToken cancellationToken)
    {
        trace.Recorded.AddRange(outcomes.Select(outcome => (outcome.Claim, outcome.Result)));
        trace.RecordCancellable = cancellationToken.CanBeCanceled;
        return Task.CompletedTask;
    }
}
