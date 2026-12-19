using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace SaasBtp.Identity.Adapters.Scheduling;

/// <summary>
/// Registers the identity host's scheduler and its jobs, explicitly: no assembly scanning and no
/// discovery by reflection. <see cref="IdentityModule"/> calls both, and only with a connection string,
/// since a job runs in a unit of work; the identity host does not call the module's entry point while it
/// generates its OpenAPI document (<c>Program.cs</c>), so neither is registered then.
/// </summary>
internal static class SchedulerRegistration
{
    /// <summary>
    /// Registers <see cref="Scheduler"/> as a hosted service, once: <c>AddHostedService</c> adds it with
    /// <c>TryAddEnumerable</c>, so a second call adds nothing.
    /// </summary>
    public static IServiceCollection AddScheduler(this IServiceCollection services) =>
        services.AddHostedService<Scheduler>();

    /// <summary>
    /// The way a job joins the scheduler: <typeparamref name="TJob"/> registered scoped, resolved in the
    /// scope of each of its units of work, and run at every run, after the jobs registered before it.
    /// Its type name is the one name it is logged by. A second registration of the same type adds nothing.
    /// </summary>
    public static IServiceCollection AddScheduledJob<TJob>(this IServiceCollection services)
        where TJob : class, IScheduledJob =>
        services.AddJob<TJob>(Scheduler.RunInUnitOfWorkAsync<TJob>);

    /// <summary>
    /// Registers <typeparamref name="TJob"/> as <see cref="AddScheduledJob{TJob}"/> does, held back by
    /// <typeparamref name="TFirst"/>, registered before it: in a run where that one fails,
    /// <typeparamref name="TJob"/> does not run, and the next run takes both again.
    /// </summary>
    public static IServiceCollection AddScheduledJobHeldBackBy<TJob, TFirst>(this IServiceCollection services)
        where TJob : class, IScheduledJob
        where TFirst : class, IScheduledJob =>
        services.AddJob<TJob>(Scheduler.RunInUnitOfWorkAsync<TJob>, typeof(TFirst).Name);

    /// <summary>
    /// The way a job that calls a service outside the database joins the scheduler:
    /// <typeparamref name="TJob"/> registered scoped, resolved in the scope of each of its steps (claim,
    /// calls, record), and run once at every run, after the jobs registered before it. Its type name is
    /// the one name it is logged by. A second registration of the same type adds nothing.
    /// </summary>
    public static IServiceCollection AddScheduledCall<TJob, TClaim, TResult>(this IServiceCollection services)
        where TJob : class, IScheduledCall<TClaim, TResult>
        where TClaim : class
        where TResult : class =>
        services.AddJob<TJob>(Scheduler.RunCallAsync<TJob, TClaim, TResult>);

    /// <summary>
    /// The way a job whose items are each a unit of work of their own joins the scheduler: <typeparamref name="TJob"/>
    /// registered scoped, resolved with no unit of work open, and run once at every run, after the jobs registered before
    /// it. Its type name is the one name it is logged by. A second registration of the same type adds nothing.
    /// </summary>
    public static IServiceCollection AddScheduledBatch<TJob>(this IServiceCollection services)
        where TJob : class, IScheduledBatch =>
        services.AddJob<TJob>(Scheduler.RunBatchAsync<TJob>);

    private static IServiceCollection AddJob<TJob>(
        this IServiceCollection services,
        Func<IServiceScopeFactory, CancellationToken, Task<bool>> run,
        string? heldBackBy = null)
        where TJob : class
    {
        ArgumentNullException.ThrowIfNull(services);

        var name = typeof(TJob).Name;
        if (services.Any(service => service.ImplementationInstance is ScheduledJob job && job.Name == name))
            return services;

        services.TryAddScoped<TJob>();
        return services.AddSingleton(new ScheduledJob(name, run, heldBackBy));
    }
}
