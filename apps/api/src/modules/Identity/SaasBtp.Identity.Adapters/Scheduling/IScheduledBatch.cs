namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// A piece of work the identity host's scheduler runs at every run whose items are each a unit of work of their own
/// (contract.md §5), registered with <see cref="SchedulerRegistration.AddScheduledBatch{TJob}"/>.
/// </summary>
/// <remarks>
/// The scheduler resolves the job in a scope of its own, with no unit of work open, and calls <see cref="RunAsync"/>
/// once a run: the job opens a scope and a unit of work for each item, so that one that fails is rolled back alone. An
/// <see cref="IScheduledJob"/>, whose one exception ends the job for the run, would let it hold back the others.
/// </remarks>
internal interface IScheduledBatch
{
    /// <summary>Runs every item, logging one that fails and going on with the next.</summary>
    /// <param name="cancellationToken">The host's stop.</param>
    Task RunAsync(CancellationToken cancellationToken);
}
