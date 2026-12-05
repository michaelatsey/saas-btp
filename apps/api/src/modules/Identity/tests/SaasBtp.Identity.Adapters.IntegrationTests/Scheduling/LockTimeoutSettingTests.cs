using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Adapters.Scheduling;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Scheduling;

/// <summary>
/// The pruning job reads the database's actual <c>deadlock_timeout</c> on each run and sets its lock
/// timeout to half of it, at least 1 ms (#266 Done when 4): shorter than it, except at its 1 ms
/// minimum, where it equals it and the job logs a Warning naming <c>deadlock_timeout</c>.
/// </summary>
/// <remarks>
/// Each test lowers <c>deadlock_timeout</c> for <c>saasbtp_identity</c> (<c>alter role ... set</c>, as
/// the container's superuser), which a connection reads when it logs in. So they run in the
/// non-parallel collection; each writes its rows before the change; the module runs on a pool of its
/// own (a distinct <c>Application Name</c>), whose connections log in after the change; and the role's
/// setting is reset and that pool cleared in a <c>finally</c>, so that no connection opened while the
/// role was altered outlives the test.
/// </remarks>
[Collection(TurnstileTable.Name)]
public sealed class LockTimeoutSettingTests(IdentityDatabase database)
{
    /// <summary>
    /// The same module runs the job at the default <c>1s</c>, then, once the role's setting is lowered to
    /// <c>400ms</c> and its pool cleared, again: the second run reads the new value, so the job reads it
    /// on each run rather than once.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_TheLockTimeoutFollowsALoweredDeadlockTimeout()
    {
        var connectionString = OwnPool(database.Identity, "pruning-deadlock-400ms");
        var readings = new LockTimeoutLog();
        var logs = new CapturingLoggerProvider();
        var module = Module(connectionString, new FakeTimeProvider(NowToTheMicrosecond()), logs, services => services
            .AddSingleton(readings)
            .AddScheduledJob<LockTimeoutProbe>());
        try
        {
            await RunJobAsync(module, nameof(LockTimeoutProbe));

            await SetRoleDeadlockTimeoutAsync("400ms");
            ClearPool(connectionString);
            await RunJobAsync(module, nameof(LockTimeoutProbe));

            Assert.Equal([("500ms", "1s"), ("200ms", "400ms")], readings.Readings.Select(reading => (reading.LockTimeout, reading.DeadlockTimeout)));
            Assert.DoesNotContain(logs.Entries, entry => entry.Category == typeof(OpenIddictPruning).FullName && entry.Level >= LogLevel.Warning);
        }
        finally
        {
            await ResetAsync(module, connectionString);
        }
    }

    /// <summary>
    /// At <c>deadlock_timeout</c>'s 1 ms minimum no enabled lock timeout is shorter (a lock timeout of 0
    /// turns it off): the job sets 1 ms, logs one Warning naming <c>deadlock_timeout</c>, and prunes.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_AtTheOneMillisecondMinimumTheLockTimeoutEqualsItWithAWarning()
    {
        var now = NowToTheMicrosecond();
        var token = await InsertTokenAsync(database, Guid.CreateVersion7(), "revoked", now - TimeSpan.FromDays(15));
        var connectionString = OwnPool(database.Identity, "pruning-deadlock-1ms");
        var readings = new LockTimeoutLog();
        var logs = new CapturingLoggerProvider();
        await SetRoleDeadlockTimeoutAsync("1ms");
        var module = Module(connectionString, new FakeTimeProvider(now), logs, services => services
            .AddSingleton(readings)
            .AddScheduledJob<LockTimeoutProbe>());
        try
        {
            await RunJobAsync(module, nameof(LockTimeoutProbe));

            var reading = Assert.Single(readings.Readings);
            Assert.Equal(("1ms", "1ms"), (reading.LockTimeout, reading.DeadlockTimeout));
            var warning = Assert.Single(logs.Entries, entry => entry.Category == typeof(OpenIddictPruning).FullName && entry.Level == LogLevel.Warning);
            Assert.Contains("deadlock_timeout", warning.Message, StringComparison.Ordinal);
            Assert.False(await TokenExistsAsync(database, token));
        }
        finally
        {
            await ResetAsync(module, connectionString);
        }
    }

    private Task<int> SetRoleDeadlockTimeoutAsync(string value) =>
        IdentityDatabase.ExecuteAsync(database.Superuser, $"alter role saasbtp_identity set deadlock_timeout = '{value}'");

    private async Task ResetAsync(ModuleServices module, string connectionString)
    {
        await IdentityDatabase.ExecuteAsync(database.Superuser, "alter role saasbtp_identity reset deadlock_timeout");
        await module.DisposeAsync();
        ClearPool(connectionString);
    }
}
