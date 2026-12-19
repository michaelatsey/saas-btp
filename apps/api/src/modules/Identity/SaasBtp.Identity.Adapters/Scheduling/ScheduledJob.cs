using Microsoft.Extensions.DependencyInjection;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>A job the scheduler runs: the one name it is logged by, and how one pass of it runs.</summary>
/// <param name="Name">The job's type name, the only name the scheduler logs for it.</param>
/// <param name="RunAsync">
/// One pass of the job, in scopes of the scheduler's factory (<see cref="Scheduler.RunInUnitOfWorkAsync{TJob}"/>,
/// <see cref="Scheduler.RunBatchAsync{TJob}"/> or <see cref="Scheduler.RunCallAsync{TJob, TClaim, TResult}(IServiceScopeFactory, CancellationToken)"/>); true when the job is to run again within the
/// same run.
/// </param>
/// <param name="HeldBackBy">
/// The name of the job whose failure in a run keeps this one from running in that run; null for a job no
/// other holds back.
/// </param>
internal sealed record ScheduledJob(
    string Name, Func<IServiceScopeFactory, CancellationToken, Task<bool>> RunAsync, string? HeldBackBy = null);
