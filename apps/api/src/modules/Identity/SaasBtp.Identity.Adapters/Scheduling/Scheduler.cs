using System.Data.Common;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// The identity host's scheduler (contract.md §5, the form ADR-ARCH-049 leaves to the contract): one
/// background service, in the host's single instance (ADR-ARCH-055 decision 4), that runs every
/// registered job every minute, each in a unit of work of its own without a subject.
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
/// A run takes the jobs in registration order. For each, it opens a scope, resolves the job and the
/// scope's unit of work, and runs the job in it; it does so again while the job asks for it, each time in
/// a new scope and unit of work. A job that throws has its unit of work rolled back by MicroKit, is
/// logged at Error by its name, and the run goes on with the next job; the next run takes it again.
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

    /// <summary>One run: every job, in registration order, a failing one logged and passed over.</summary>
    internal async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        foreach (var job in Jobs)
        {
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
                LogFailure(job.Name, exception);
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="job"/> in a unit of work of its own, again in a new one while it asks for it.
    /// It catches nothing: the job's exception, as the unit of work rethrows it after its rollback, reaches
    /// the caller.
    /// </summary>
    internal async Task RunJobAsync(ScheduledJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);

        bool again;
        do
        {
            var scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var unitOfWork = scope.ServiceProvider.GetRequiredService<ITransactionalUnitOfWork>();
                again = await unitOfWork.ExecuteAsync(
                    static (instance, token) => instance.RunAsync(token),
                    job.Create(scope.ServiceProvider),
                    cancellationToken).ConfigureAwait(false);
            }
        }
        while (again && !cancellationToken.IsCancellationRequested);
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
}
