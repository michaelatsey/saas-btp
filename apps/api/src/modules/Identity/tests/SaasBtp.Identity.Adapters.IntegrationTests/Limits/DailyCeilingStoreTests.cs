using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using SaasBtp.Identity.Adapters.Limits;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Ports;
using static SaasBtp.Identity.Adapters.IntegrationTests.Limits.DailyCountsHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Limits;

/// <summary>
/// The daily ceiling per route (ADR-ARCH-055 decisions 5 and 8, ADR-ARCH-057 decisions 5 (h) and 7;
/// #269 Done when items 2 and 3): each route's code requests counted per day (UTC) in
/// <c>identity.daily_code_counts</c>, the request over the ceiling refused with the next midnight UTC and
/// nothing counted, the count starting again from the next day; the 50 % and 100 % thresholds marked on
/// the row for the alerts. On a test clock, against the migrated database.
/// </summary>
[Collection(DailyCountsTable.Name)]
public sealed class DailyCeilingStoreTests(IdentityDatabase database)
{
    [Fact]
    public async Task ADR_ARCH_055_Decision8_TheRequestOverTheDailyCeilingIsRefusedUntilMidnightUtc()
    {
        await EmptyTableAsync(database);
        await using var module = Module(database.Identity, Clock(), sms: 4);

        for (var request = 1; request <= 4; request++)
            Assert.Same(CeilingCount.Counted.Instance, await CountAsync(module, ContactKind.Phone));

        Assert.Equal(new CeilingCount.Reached(NextMidnight), await CountAsync(module, ContactKind.Phone));
        Assert.Equal(4, (await RowAsync(database, "sms", Today))!.Count);
    }

    [Fact]
    public async Task ARefusalCountsNothing()
    {
        await EmptyTableAsync(database);
        await using var module = Module(database.Identity, Clock(), sms: 2);
        await CountAsync(module, ContactKind.Phone);
        await CountAsync(module, ContactKind.Phone);

        for (var refusal = 1; refusal <= 5; refusal++)
            Assert.IsType<CeilingCount.Reached>(await CountAsync(module, ContactKind.Phone));

        Assert.Equal(2, (await RowAsync(database, "sms", Today))!.Count);
    }

    [Fact]
    public async Task EachRouteHasItsOwnCeiling()
    {
        await EmptyTableAsync(database);
        await using var module = Module(database.Identity, Clock(), sms: 2, email: 3);
        await CountAsync(module, ContactKind.Phone);
        await CountAsync(module, ContactKind.Phone);

        Assert.IsType<CeilingCount.Reached>(await CountAsync(module, ContactKind.Phone));
        for (var request = 1; request <= 3; request++)
            Assert.Same(CeilingCount.Counted.Instance, await CountAsync(module, ContactKind.Email));
        Assert.IsType<CeilingCount.Reached>(await CountAsync(module, ContactKind.Email));

        Assert.Equal(
            [("email", 3), ("sms", 2)],
            (await TableAsync(database)).Select(row => (row.Route, row.Count)));
    }

    /// <summary>The count resets at midnight UTC: the first request of the next day counts 1, on a row of its own.</summary>
    [Fact]
    public async Task ADR_ARCH_055_Decision5_TheCountStartsAgainAtMidnightUtc()
    {
        await EmptyTableAsync(database);
        var clock = Clock();
        await using var module = Module(database.Identity, clock, sms: 2);
        await CountAsync(module, ContactKind.Phone);
        await CountAsync(module, ContactKind.Phone);
        clock.SetUtcNow(NextMidnight - TimeSpan.FromTicks(10));
        Assert.Equal(new CeilingCount.Reached(NextMidnight), await CountAsync(module, ContactKind.Phone));

        clock.SetUtcNow(NextMidnight);
        Assert.Same(CeilingCount.Counted.Instance, await CountAsync(module, ContactKind.Phone));

        Assert.Equal(
            [(Today, 2), (Today.AddDays(1), 1)],
            (await TableAsync(database)).Select(row => (row.Day, row.Count)));
    }

    /// <summary>
    /// Units of work counting at once serialize on the day's row: from five under the ceiling, exactly
    /// five of twenty are counted, and the count stops at the ceiling.
    /// </summary>
    [Fact]
    public async Task ConcurrentRequestsAtTheCeilingAreCountedExactly()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "email", Today, 45);
        await using var module = Module(database.Identity, Clock(), email: 50);

        var counts = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => CountAsync(module, ContactKind.Email), TestContext.Current.CancellationToken)));

        Assert.Equal(5, counts.Count(count => count is CeilingCount.Counted));
        Assert.Equal(50, (await RowAsync(database, "email", Today))!.Count);
    }

    /// <summary>
    /// The request that brings the count to half the ceiling marks the 50 % threshold, the one that
    /// brings it to the ceiling the 100 % threshold, each at the clock's time, once.
    /// </summary>
    [Fact]
    public async Task TheRequestsThatReachHalfAndAllOfTheCeilingMarkTheirThresholds()
    {
        await EmptyTableAsync(database);
        var clock = Clock();
        await using var module = Module(database.Identity, clock, sms: 5);

        await CountAsync(module, ContactKind.Phone);
        await CountAsync(module, ContactKind.Phone);
        var row = await RowAsync(database, "sms", Today);
        Assert.Equal((2, (DateTimeOffset?)null, (DateTimeOffset?)null), (row!.Count, row.HalfReachedAt, row.FullReachedAt));

        clock.Advance(TimeSpan.FromMinutes(1));
        await CountAsync(module, ContactKind.Phone);
        var half = clock.GetUtcNow();
        row = await RowAsync(database, "sms", Today);
        Assert.Equal((3, (DateTimeOffset?)half, (DateTimeOffset?)null), (row!.Count, row.HalfReachedAt, row.FullReachedAt));

        clock.Advance(TimeSpan.FromMinutes(1));
        await CountAsync(module, ContactKind.Phone);
        clock.Advance(TimeSpan.FromMinutes(1));
        await CountAsync(module, ContactKind.Phone);
        var full = clock.GetUtcNow();
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.IsType<CeilingCount.Reached>(await CountAsync(module, ContactKind.Phone));

        row = await RowAsync(database, "sms", Today);
        Assert.Equal((5, (DateTimeOffset?)half, (DateTimeOffset?)full), (row!.Count, row.HalfReachedAt, row.FullReachedAt));
        Assert.Null(row.HalfAlertedAt);
        Assert.Null(row.FullAlertedAt);
    }

    /// <summary>A ceiling raised during the day counts further, and keeps the thresholds already reached.</summary>
    [Fact]
    public async Task ARaisedCeilingKeepsTheThresholdsAlreadyReached()
    {
        await EmptyTableAsync(database);
        var reached = At.AddHours(-1);
        await InsertAsync(database, "sms", Today, 4, halfReachedAt: reached.AddMinutes(-30), fullReachedAt: reached);
        await using var module = Module(database.Identity, Clock(), sms: 10);

        Assert.Same(CeilingCount.Counted.Instance, await CountAsync(module, ContactKind.Phone));

        var row = await RowAsync(database, "sms", Today);
        Assert.Equal((5, (DateTimeOffset?)reached.AddMinutes(-30), (DateTimeOffset?)reached), (row!.Count, row.HalfReachedAt, row.FullReachedAt));
    }

    /// <summary>A ceiling lowered under the day's count refuses the next request, which marks both thresholds.</summary>
    [Fact]
    public async Task ARefusalUnderALoweredCeilingMarksTheThresholds()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "email", Today, 3);
        await using var module = Module(database.Identity, Clock(), email: 3);

        Assert.Equal(new CeilingCount.Reached(NextMidnight), await CountAsync(module, ContactKind.Email));

        var row = await RowAsync(database, "email", Today);
        Assert.Equal((3, (DateTimeOffset?)At, (DateTimeOffset?)At), (row!.Count, row.HalfReachedAt, row.FullReachedAt));
    }

    /// <summary>
    /// A request that gets the day's row only after midnight UTC, having waited on it, counts on the new
    /// day: the day is read again once the row is held (F8 of the plan review).
    /// </summary>
    [Fact]
    public async Task ARequestHoldingItsRowOnlyAfterMidnightCountsOnTheNewDay()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "sms", Today, 2);
        var clock = Clock(NextMidnight - TimeSpan.FromMilliseconds(1));
        var midnight = new ClockAtFirstLock(clock, NextMidnight.AddMilliseconds(1));
        await using var module = Module(database.Identity, clock, sms: 2, configure: midnight.AddTo);

        Assert.Same(CeilingCount.Counted.Instance, await CountAsync(module, ContactKind.Phone));

        Assert.Equal(
            [(Today, 2), (Today.AddDays(1), 1)],
            (await TableAsync(database)).Select(row => (row.Day, row.Count)));
    }

    /// <summary>
    /// A request waiting on the day's row, which another unit of work holds across midnight UTC, counts on
    /// the new day once it gets the row: the former day's count is left as it was (F8 of the plan review,
    /// with a real wait, #269 diff review).
    /// </summary>
    [Fact]
    public async Task ARequestWaitingOnTheRowAcrossMidnightCountsOnTheNewDay()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await EmptyTableAsync(database);
        await InsertAsync(database, "sms", Today, 1);
        var clock = Clock(NextMidnight - TimeSpan.FromSeconds(1));
        const string Application = "daily-ceiling-midnight-wait";
        var connectionString = Scheduling.SchedulerHarness.OwnPool(database.Identity, Application);
        await using var module = Module(connectionString, clock, sms: 2);

        await using var holder = new NpgsqlConnection(database.Identity);
        await holder.OpenAsync(cancellationToken);
        await using var hold = await holder.BeginTransactionAsync(cancellationToken);
        await using (var select = new NpgsqlCommand("select code_count from identity.daily_code_counts where route = 'sms' and day = @day for update", holder, hold))
        {
            select.Parameters.AddWithValue("day", Today);
            await select.ExecuteScalarAsync(cancellationToken);
        }

        var count = CountAsync(module, ContactKind.Phone);
        await WaitUntilBlockedAsync(database, Application);
        clock.SetUtcNow(NextMidnight.AddMilliseconds(1));
        await hold.RollbackAsync(cancellationToken);

        Assert.Same(CeilingCount.Counted.Instance, await count.WaitAsync(Scheduling.SchedulerHarness.Patience, cancellationToken));
        Assert.Equal(
            [(Today, 1), (Today.AddDays(1), 1)],
            (await TableAsync(database)).Select(row => (row.Day, row.Count)));
    }

    /// <summary>
    /// A clock that steps back across midnight UTC once the day's row is held fails the count: it locks
    /// no row of the earlier day, so (h) stays in ascending order of the day (ADR-ARCH-057 decision 5),
    /// changes no row, and its unit of work commits nothing (#392).
    /// </summary>
    [Fact]
    public async Task ACountWhoseClockStepsBackAcrossMidnightOnceItsRowIsHeldFails()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "sms", Today, 1);
        var clock = new SettableClock(NextMidnight.AddMilliseconds(1));
        var commands = new DailyCountCommands(atFirstLock: () => clock.Now = NextMidnight - TimeSpan.FromMilliseconds(1));
        await using var module = Module(database.Identity, clock, sms: 2, configure: commands.AddTo);

        await Assert.ThrowsAsync<InvalidOperationException>(() => CountAsync(module, ContactKind.Phone));

        Assert.Equal([Today.AddDays(1), Today.AddDays(1)], commands.Days);
        Assert.Equal(
            [(Today, 1)],
            (await TableAsync(database)).Select(row => (row.Day, row.Count)));
    }

    /// <summary>The ceilings are ADR-ARCH-055 decision 5's when unset: 200 SMS and 1,000 e-mails a day.</summary>
    [Fact]
    public async Task TheDefaultCeilingsAre200SmsAnd1000Emails()
    {
        await using var module = Module(database.Identity, Clock());
        await using var scope = module.Scope();

        var options = scope.ServiceProvider.GetRequiredService<IOptions<CodeCeilingsOptions>>().Value;

        Assert.Equal((200, 1000), (options.Sms, options.Email));
        Assert.Equal((200, 1000), Defaults);
    }

    /// <summary>A ceiling that is not a positive whole number is refused, the setting named, its value not.</summary>
    [Theory]
    [InlineData("CodeCeilings:Sms", "0")]
    [InlineData("CodeCeilings:Sms", "-3")]
    [InlineData("CodeCeilings:Email", "0")]
    public async Task ACeilingThatIsNotPositiveIsRefused(string key, string value)
    {
        await using var module = Module(database.Identity, Clock(), settings: new Dictionary<string, string?> { [key] = value });
        await using var scope = module.Scope();

        var refusal = Assert.Throws<OptionsValidationException>(() => scope.ServiceProvider.GetRequiredService<IOptions<CodeCeilingsOptions>>().Value);

        Assert.Contains(key, refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>Moves the clock to <paramref name="then"/> just before the store's first locking select runs.</summary>
    private sealed class ClockAtFirstLock(FakeTimeProvider clock, DateTimeOffset then) : DbCommandInterceptor
    {
        private int _locks;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("daily_code_counts", StringComparison.Ordinal)
                && command.CommandText.Contains("for update", StringComparison.Ordinal)
                && Interlocked.Increment(ref _locks) == 1)
            {
                clock.SetUtcNow(then);
            }

            return ValueTask.FromResult(result);
        }

        public void AddTo(IServiceCollection services) =>
            services.ConfigureDbContext<IdentityStoreDbContext>(options => options.AddInterceptors(this));
    }

    /// <summary>A clock that may be set to any instant, an earlier one included, which <see cref="Microsoft.Extensions.Time.Testing.FakeTimeProvider"/> refuses.</summary>
    private sealed class SettableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>
    /// The day each statement on <c>identity.daily_code_counts</c> carries, in the order they run; runs
    /// <paramref name="atFirstLock"/> just before the store's first locking select.
    /// </summary>
    private sealed class DailyCountCommands(Action atFirstLock) : DbCommandInterceptor
    {
        private readonly List<DateOnly> _days = [];
        private int _locks;

        public IReadOnlyList<DateOnly> Days
        {
            get
            {
                lock (_days)
                    return [.. _days];
            }
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            if (command.CommandText.Contains("daily_code_counts", StringComparison.Ordinal)
                && command.CommandText.Contains("for update", StringComparison.Ordinal)
                && Interlocked.Increment(ref _locks) == 1)
            {
                atFirstLock();
            }

            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        private void Record(DbCommand command)
        {
            if (!command.CommandText.Contains("daily_code_counts", StringComparison.Ordinal))
                return;
            lock (_days)
                _days.AddRange(command.Parameters.Cast<DbParameter>().Select(parameter => parameter.Value).OfType<DateOnly>());
        }

        public void AddTo(IServiceCollection services) =>
            services.ConfigureDbContext<IdentityStoreDbContext>(options => options.AddInterceptors(this));
    }
}
