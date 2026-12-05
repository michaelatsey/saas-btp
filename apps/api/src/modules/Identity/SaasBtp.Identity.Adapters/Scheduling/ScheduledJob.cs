namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>A job the scheduler runs: the one name it is logged by, and how a scope resolves it.</summary>
/// <param name="Name">The job's type name, the only name the scheduler logs for it.</param>
/// <param name="Create">Resolves the job from the scope its unit of work belongs to.</param>
internal sealed record ScheduledJob(string Name, Func<IServiceProvider, IScheduledJob> Create);
