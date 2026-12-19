using System.Data.Common;
using System.Runtime.ExceptionServices;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// The identity host's scheduler (contract.md §5, the form ADR-ARCH-049 leaves to the contract): one
/// background service, in the host's single instance (ADR-ARCH-055 decision 4), that runs every
/// registered job every minute, each in units of work of its own without a subject.
/// </summary>
/// <remarks>
/// <para>
/// Its timer is a <see cref="PeriodicTimer"/> on the injected <see cref="TimeProvider"/>, created when
/// the service starts and before <see cref="BackgroundService.ExecuteAsync"/> runs (since .NET 10,
/// <c>BackgroundService.StartAsync</c> runs <c>ExecuteAsync</c> in the background), so that its first
/// tick is one minute after the start whatever the thread pool does. The first run is that tick: the
/// start never needs the database (ADR-ARCH-018 decision 5). A <see cref="PeriodicTimer"/> keeps at most
/// one pending tick, so two runs never overlap.
/// </para>
/// <para>
/// A run takes the jobs in registration order. For an <see cref="IScheduledJob"/>, it opens a scope,
/// resolves the job and the scope's unit of work, and runs the job in it; it does so again while the job
/// asks for it, each time in a new scope and unit of work. For an <see cref="IScheduledCall{TClaim, TResult}"/>,
/// which calls a service outside the database, it claims in a unit of work, calls with none, and records
/// in a new one, each step in a scope of its own (<see cref="RunCallAsync{TJob, TClaim, TResult}(IServiceScopeFactory, CancellationToken)"/>). For an
/// <see cref="IScheduledBatch"/>, it opens a scope and no unit of work: the job runs each of its items in one of its own
/// (<see cref="RunBatchAsync{TJob}"/>). A job that
/// throws has its unit of work rolled back by MicroKit, is logged at Error by its name, and the run goes on
/// with the next job; the next run takes it again. A job held back by the one that failed
/// (<see cref="ScheduledJob.HeldBackBy"/>) does not run in that run either.
/// </para>
/// </remarks>
internal sealed partial class Scheduler(
    IServiceScopeFactory scopes,
    IEnumerable<ScheduledJob> jobs,
    TimeProvider clock,
    ILogger<Scheduler> logger) : BackgroundService
{
    /// <summary>How often the scheduler runs its jobs.</summary>
    public static readonly TimeSpan Period = TimeSpan.FromMinutes(1);

    private PeriodicTimer? _timer;

    /// <summary>The registered jobs, in the order a run takes them.</summary>
    public IReadOnlyList<ScheduledJob> Jobs { get; } = [.. jobs];

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _timer = new PeriodicTimer(Period, clock);
        return base.StartAsync(cancellationToken);
    }

    public override void Dispose()
    {
        _timer?.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var timer = _timer ?? throw new InvalidOperationException("The scheduler runs only once started.");
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host stops.
        }
    }

    /// <summary>
    /// One run: every job, in registration order, a failing one logged and passed over, with the jobs it
    /// holds back.
    /// </summary>
    internal async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var failed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var job in Jobs)
        {
            if (job.HeldBackBy is { } first && failed.Contains(first))
            {
                LogJobHeldBack(logger, job.Name, first);
                continue;
            }

            try
            {
                await RunJobAsync(job, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // Any failure of a job is logged and the next run takes it again (contract.md §5).
            catch (Exception exception)
#pragma warning restore CA1031
            {
                failed.Add(job.Name);
                LogFailure(job.Name, exception);
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="job"/>, again while it asks for it. It catches nothing: the job's exception, as
    /// its unit of work rethrows it after its rollback, reaches the caller.
    /// </summary>
    internal async Task RunJobAsync(ScheduledJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);

        bool again;
        do
            again = await job.RunAsync(scopes, cancellationToken).ConfigureAwait(false);
        while (again && !cancellationToken.IsCancellationRequested);
    }

    /// <summary>One pass of an <see cref="IScheduledJob"/>: in a scope and a unit of work of its own.</summary>
    internal static Task<bool> RunInUnitOfWorkAsync<TJob>(IServiceScopeFactory scopes, CancellationToken cancellationToken)
        where TJob : class, IScheduledJob =>
        InUnitOfWorkAsync<TJob, bool>(scopes, static (job, token) => job.RunAsync(token), cancellationToken);

    /// <summary>One pass of an <see cref="IScheduledBatch"/>: in a scope, with no unit of work. Never run again within the run.</summary>
    internal static async Task<bool> RunBatchAsync<TJob>(IServiceScopeFactory scopes, CancellationToken cancellationToken)
        where TJob : class, IScheduledBatch
    {
        ArgumentNullException.ThrowIfNull(scopes);

        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
            await scope.ServiceProvider.GetRequiredService<TJob>().RunAsync(cancellationToken).ConfigureAwait(false);
        return false;
    }

    /// <summary>
    /// One pass of an <see cref="IScheduledCall{TClaim, TResult}"/>: its claim in a unit of work that commits,
    /// its calls in a scope with no unit of work and no transaction, then its record in a new unit of work.
    /// Never run again within the run.
    /// </summary>
    internal static Task<bool> RunCallAsync<TJob, TClaim, TResult>(IServiceScopeFactory scopes, CancellationToken cancellationToken)
        where TJob : class, IScheduledCall<TClaim, TResult>
        where TClaim : class
        where TResult : class =>
        RunCallAsync<TJob, TClaim, TResult>(scopes, static (job, token) => job.ClaimAsync(token), cancellationToken);

    /// <summary>
    /// One pass of an <see cref="IScheduledCall{TClaim, TResult}"/> whose claim step is <paramref name="claim"/>
    /// in place of the job's own <see cref="IScheduledCall{TClaim, TResult}.ClaimAsync"/>: the same three steps,
    /// each in a scope of its own, so that a caller outside the scheduler, such as the send of the notices a
    /// committed change recorded (#275), runs the job's calls and record as a run does. When the job is an
    /// <see cref="IScheduledCallCheck{TClaim}"/>, each claim is checked again in a unit of work of its own,
    /// committed before its call; one no longer due is not called, and is recorded as a failed call.
    /// When a check or a call throws, the host's stop included, the calls already made are still recorded,
    /// without the cancellation, then the exception is rethrown.
    /// </summary>
    internal static async Task<bool> RunCallAsync<TJob, TClaim, TResult>(
        IServiceScopeFactory scopes,
        Func<TJob, CancellationToken, Task<IReadOnlyList<TClaim>>> claim,
        CancellationToken cancellationToken)
        where TJob : class, IScheduledCall<TClaim, TResult>
        where TClaim : class
        where TResult : class
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(claim);

        var claims = await InUnitOfWorkAsync(scopes, claim, cancellationToken).ConfigureAwait(false);
        if (claims.Count == 0)
            return false;

        var checks = typeof(IScheduledCallCheck<TClaim>).IsAssignableFrom(typeof(TJob));
        var outcomes = new List<CallOutcome<TClaim, TResult>>(claims.Count);
        ExceptionDispatchInfo? stopped = null;
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var job = scope.ServiceProvider.GetRequiredService<TJob>();
            try
            {
                foreach (var claimed in claims)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var due = !checks || await InUnitOfWorkAsync<TJob, bool>(
                        scopes,
                        (checker, token) => ((IScheduledCallCheck<TClaim>)checker).StillDueAsync(claimed, token),
                        cancellationToken).ConfigureAwait(false);
                    var result = due ? await job.CallAsync(claimed, cancellationToken).ConfigureAwait(false) : null;
                    outcomes.Add(new CallOutcome<TClaim, TResult>(claimed, result));
                }
            }
#pragma warning disable CA1031 // Rethrown below, once the calls already made are recorded.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                stopped = ExceptionDispatchInfo.Capture(exception);
            }
        }

        // The calls made are recorded whatever stopped the loop (a failed check, the host's stop), and
        // without the host's stop: a provider that accepted a send must not see it sent again once the
        // claim lapses (#275's diff review). The claims never called keep their claim until it lapses.
        if (outcomes.Count > 0)
        {
            await InUnitOfWorkAsync<TJob, bool>(
                scopes,
                async (job, token) =>
                {
                    await job.RecordAsync(outcomes, token).ConfigureAwait(false);
                    return false;
                },
                CancellationToken.None).ConfigureAwait(false);
        }

        stopped?.Throw();
        return false;
    }

    /// <summary>Runs <paramref name="step"/> on <typeparamref name="TJob"/> in a scope and a unit of work of its own.</summary>
    private static async Task<TResult> InUnitOfWorkAsync<TJob, TResult>(
        IServiceScopeFactory scopes,
        Func<TJob, CancellationToken, Task<TResult>> step,
        CancellationToken cancellationToken)
        where TJob : class
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var unitOfWork = scope.ServiceProvider.GetRequiredService<ITransactionalUnitOfWork>();
            return await unitOfWork.ExecuteAsync(step, scope.ServiceProvider.GetRequiredService<TJob>(), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Logs a job's failure. An aggregate, which a job may throw (OpenIddict's own bulk prune did, with up
    /// to about 1000 errors once one statement failed, before the identity host's stores replaced it,
    /// ADR-ARCH-061 decision 4), is logged by the count of its errors and the first one that holds a
    /// database error with a SQLSTATE (the first one when none does), not whole every minute.
    /// </summary>
    private void LogFailure(string job, Exception exception)
    {
        if (exception is AggregateException { InnerExceptions.Count: > 0 } aggregate)
        {
            var first = aggregate.InnerExceptions.FirstOrDefault(HoldsDatabaseError) ?? aggregate.InnerExceptions[0];
            LogAggregatedJobFailed(logger, job, aggregate.InnerExceptions.Count, first);
            return;
        }

        LogJobFailed(logger, job, exception);
    }

    private static bool HoldsDatabaseError(Exception? exception) => exception switch
    {
        null => false,
        DbException { SqlState.Length: > 0 } => true,
        AggregateException aggregate => aggregate.InnerExceptions.Any(HoldsDatabaseError),
        _ => HoldsDatabaseError(exception.InnerException),
    };

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "The scheduled job {Job} failed; the next run takes it again.")]
    private static partial void LogJobFailed(ILogger logger, string job, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error,
        Message = "The scheduled job {Job} failed with {Count} errors, the first database error attached; the next run takes it again.")]
    private static partial void LogAggregatedJobFailed(ILogger logger, string job, int count, Exception exception);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information,
        Message = "The scheduled job {Job} did not run, since {First} failed; the next run takes both again.")]
    private static partial void LogJobHeldBack(ILogger logger, string job, string first);
}
