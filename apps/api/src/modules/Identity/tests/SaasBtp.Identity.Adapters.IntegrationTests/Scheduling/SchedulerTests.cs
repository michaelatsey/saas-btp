using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Adapters.Scheduling;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Scheduling;

/// <summary>
/// The identity host's scheduler (contract.md §5, #266): one background service that runs every
/// registered job every minute, each in a unit of work of its own without a subject; a job that throws
/// is logged and run again by the next run, and does not stop the others.
/// </summary>
/// <remarks>
/// In the non-parallel collection: the scheduler runs every registered job, the module's own included,
/// whose Turnstile prune deletes across the whole of <c>identity.turnstile_tokens</c>. The clock is a
/// fake started at the real now, advanced by the test; after each advance the test waits for the
/// entries the run writes, never on a delay.
/// </remarks>
[Collection(TurnstileTable.Name)]
public sealed class SchedulerTests(IdentityDatabase database)
{
    [Fact]
    public async Task ContractSection5_TheSchedulerRunsItsJobsEveryMinute()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new TimerRecordingClock(NowToTheMicrosecond());
        var log = new JobLog();
        await using var module = Module(database.Identity, clock, configure: services => services
            .AddSingleton(log)
            .AddScheduledJob<FirstJob>()
            .AddScheduledJob<SecondJob>());
        var scheduler = SchedulerOf(module);
        await scheduler.StartAsync(cancellationToken);
        try
        {
            // The cadence, read where it is asked for: one timer, created when the scheduler starts, its
            // first tick due 60 s later and every 60 s after. A count of runs alone would not show it, since
            // a periodic timer coalesces the ticks it has not delivered.
            Assert.Equal([(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1))], clock.Timers);
            Assert.Empty(log.Entries);

            // The jobs run at those ticks: once at 60 s, again at 120 s, in registration order.
            clock.Advance(TimeSpan.FromSeconds(59));
            clock.Advance(TimeSpan.FromSeconds(1));
            await log.WaitForAsync(entries => entries.Count(entry => entry.Job == nameof(SecondJob)) == 1);
            Assert.Equal(1, log.Count(nameof(FirstJob)));
            Assert.Equal([nameof(FirstJob), nameof(SecondJob)], log.Entries.Select(entry => entry.Job));

            clock.Advance(TimeSpan.FromMinutes(1));
            await log.WaitForAsync(entries => entries.Count(entry => entry.Job == nameof(SecondJob)) == 2);
            Assert.Equal(2, log.Count(nameof(FirstJob)));
        }
        finally
        {
            await scheduler.StopAsync(cancellationToken);
        }
    }

    /// <summary>
    /// A call job whose pass is interrupted, by a check that throws or by the host's stop, still records the
    /// calls already made, without the host's stop, then rethrows: a provider that accepted a send never
    /// sees it sent again once its claim lapses. The runner is every call job's, the daily ceiling's
    /// alerts and the notices included (#275's diff review).
    /// </summary>
    [Theory]
    [InlineData("check")]
    [InlineData("stop")]
    public async Task ContractSection5_AnInterruptedCallPassRecordsTheCallsAlreadyMade(string stopAt)
    {
        var trace = new CallTrace(stopAt);
        await using var module = Module(database.Identity, new FakeTimeProvider(NowToTheMicrosecond()), configure: services => services
            .AddSingleton(trace)
            .AddScheduledCall<InterruptedCall, string, string>());
        var scheduler = SchedulerOf(module);
        var job = Assert.Single(scheduler.Jobs, job => job.Name == nameof(InterruptedCall));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(trace.Stop.Token, TestContext.Current.CancellationToken);

        if (stopAt == "check")
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => scheduler.RunJobAsync(job, linked.Token));
            Assert.Equal(InterruptedCall.CheckFailure, failure.Message);
        }
        else
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scheduler.RunJobAsync(job, linked.Token));
        }

        Assert.Equal([("a", (string?)"sent-a")], trace.Recorded);
        Assert.False(trace.RecordCancellable);
    }

    [Fact]
    public async Task ContractSection5_AFailingJobIsLoggedAndRunAgainByTheNextRun()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new FakeTimeProvider(NowToTheMicrosecond());
        var log = new JobLog();
        var logs = new CapturingLoggerProvider();
        await using var module = Module(database.Identity, clock, logs, services => services
            .AddSingleton(log)
            .AddScheduledJob<FailingOnceJob>()
            .AddScheduledJob<SecondJob>());
        var scheduler = SchedulerOf(module);
        await scheduler.StartAsync(cancellationToken);
        try
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            await log.WaitForAsync(entries => entries.Any(entry => entry.Job == nameof(SecondJob)));

            // The job registered after the failing one still ran in that run.
            Assert.False(Assert.Single(log.Entries, entry => entry.Job == nameof(FailingOnceJob)).Succeeded);
            Assert.Equal(1, log.Count(nameof(SecondJob)));
            var failure = Assert.Single(JobErrors(logs, nameof(FailingOnceJob)));
            Assert.Contains(FailingOnceJob.Failure, failure.Exception, StringComparison.Ordinal);

            // The next run takes it again, and it succeeds.
            clock.Advance(TimeSpan.FromMinutes(1));
            await log.WaitForAsync(entries => entries.Count(entry => entry.Job == nameof(SecondJob)) == 2);
            Assert.True(log.Entries.Where(entry => entry.Job == nameof(FailingOnceJob)).Last().Succeeded);
            Assert.Single(JobErrors(logs, nameof(FailingOnceJob)));
        }
        finally
        {
            await scheduler.StopAsync(cancellationToken);
        }
    }

    /// <summary>
    /// A job that throws an aggregate (OpenIddict's own bulk prune did, before ADR-ARCH-061 decision 4):
    /// the entry names the job, their count, and the first that holds a database error, and no other.
    /// </summary>
    [Fact]
    public async Task ContractSection5_AnAggregatedFailureIsLoggedByItsCountAndFirstDatabaseError()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new FakeTimeProvider(NowToTheMicrosecond());
        var log = new JobLog();
        var logs = new CapturingLoggerProvider();
        await using var module = Module(database.Identity, clock, logs, services => services
            .AddSingleton(log)
            .AddScheduledJob<AggregateFailingJob>()
            .AddScheduledJob<SecondJob>());
        var scheduler = SchedulerOf(module);
        await scheduler.StartAsync(cancellationToken);
        try
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            await log.WaitForAsync(entries => entries.Any(entry => entry.Job == nameof(SecondJob)));

            var failure = Assert.Single(JobErrors(logs, nameof(AggregateFailingJob)));
            Assert.Contains(failure.State, pair => pair.Value == AggregateFailingJob.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Assert.Contains(AggregateFailingJob.DatabaseError, failure.Exception, StringComparison.Ordinal);
            Assert.Contains("55P03", failure.Exception, StringComparison.Ordinal);
            Assert.DoesNotContain(AggregateFailingJob.Other(0), failure.Exception, StringComparison.Ordinal);
            Assert.DoesNotContain(AggregateFailingJob.Other(2), failure.Exception, StringComparison.Ordinal);
            Assert.DoesNotContain(AggregateFailingJob.Other(AggregateFailingJob.Count - 1), failure.Exception, StringComparison.Ordinal);
        }
        finally
        {
            await scheduler.StopAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Every job, and every repetition of a job within a run, runs in a transaction of its own, with no
    /// subject set.
    /// </summary>
    [Fact]
    public async Task ContractSection5_EachJobRunsInAUnitOfWorkOfItsOwnWithoutASubject()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new FakeTimeProvider(NowToTheMicrosecond());
        var log = new JobLog();
        await using var module = Module(database.Identity, clock, configure: services => services
            .AddSingleton(log)
            .AddScheduledJob<FirstJob>()
            .AddScheduledJob<RepeatingJob>()
            .AddScheduledJob<SecondJob>());
        var scheduler = SchedulerOf(module);
        await scheduler.StartAsync(cancellationToken);
        try
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            await log.WaitForAsync(entries => entries.Any(entry => entry.Job == nameof(SecondJob)));

            Assert.Equal([nameof(FirstJob), nameof(RepeatingJob), nameof(RepeatingJob), nameof(SecondJob)], log.Entries.Select(entry => entry.Job));
            Assert.Equal(4, log.Entries.Select(entry => entry.TransactionId).Distinct().Count());
            Assert.All(log.Entries, entry => Assert.Null(entry.Subject));
        }
        finally
        {
            await scheduler.StopAsync(cancellationToken);
        }
    }

    /// <summary>The Error entries the scheduler wrote for <paramref name="job"/>, and none for another job.</summary>
    private static List<LogEntry> JobErrors(CapturingLoggerProvider logs, string job) =>
        [.. logs.Entries.Where(entry =>
            entry.Level == LogLevel.Error
            && entry.Category == typeof(Scheduler).FullName
            && entry.State.Any(pair => pair.Key == "Job" && pair.Value == job))];
}
