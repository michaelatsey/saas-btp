using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SaasBtp.Identity.Adapters.Limits;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Persistence.DailyCounts;

/// <summary>
/// The daily ceiling per route in <c>identity.daily_code_counts</c>, on the caller's unit-of-work
/// transaction (ADR-ARCH-055 decision 5, ADR-ARCH-057 decision 5 (h)), with the ceilings of
/// <see cref="CodeCeilingsOptions"/>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="CountAsync"/> creates the day's row by an insert that does nothing on conflict, then locks
/// it (<c>for update</c>), then changes it in one statement: units of work counting at once serialize on
/// the row, and none counts past the ceiling. The day is read again once the row is held: a request that
/// waited on it past midnight UTC counts on the new day's row instead, locked after the former one, in
/// ascending order of the day within (h) (F8 of #269's plan review). A clock that has stepped back to
/// an earlier day once the row is held would break that order: the count then locks no other row and
/// fails with an <see cref="InvalidOperationException"/>, so the caller's unit of work rolls back and
/// commits nothing (#392).
/// </para>
/// <para>
/// The one statement counts the request when the count is under the ceiling, and marks the alerts'
/// thresholds the new count reaches: half the ceiling (count × 2 ≥ ceiling) and the ceiling itself, a
/// refusal at the ceiling included, each timed once and never cleared (ADR-ARCH-062). Nothing is awaited
/// after it: the caller's unit of work commits next. A threshold it marks for the first time is logged
/// once, as a Warning naming the route, the day, the threshold, the count and the ceiling then in force,
/// never a contact; should the caller's unit of work roll back, the request that marks it next logs it
/// again.
/// </para>
/// <para>
/// Writes go through <c>Database.ExecuteSqlInterpolatedAsync</c> and the lock through MicroKit's
/// <see cref="IUnitOfWorkSqlQuery{TContext}"/>, which runs only in the unit of work's own transaction.
/// Every value is a parameter. Times come from the injected clock, truncated to whole microseconds.
/// </para>
/// </remarks>
internal sealed partial class DailyCeilingStore(
    IdentityStoreDbContext context,
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    TimeProvider clock,
    IOptions<CodeCeilingsOptions> ceilings,
    ILogger<DailyCeilingStore> logger) : IDailyCeilingStore
{
    /// <summary>
    /// How many times a count looks for its row: a second day once the clock has passed midnight while it
    /// waited, and once more should the row it locked have gone.
    /// </summary>
    private const int Attempts = 3;

    /// <inheritdoc />
    public async Task<CeilingCount> CountAsync(ContactKind route, CancellationToken cancellationToken = default)
    {
        var token = CodeRouteConverter.ToToken(route);
        var ceiling = ceilings.Value.Of(route);
        var day = DayOf(Now(clock));

        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                insert into identity.daily_code_counts (route, day, code_count)
                values ({token}, {day}, 0)
                on conflict (route, day) do nothing
                """,
                cancellationToken).ConfigureAwait(false);

            var counts = await sql.SqlQueryAsync<HeldRow>(
                $"""
                select code_count as "Count", half_reached_at is not null as "HalfMarked",
                       full_reached_at is not null as "FullMarked"
                from identity.daily_code_counts
                where route = {token} and day = {day}
                for update
                """,
                cancellationToken).ConfigureAwait(false);

            // The row is held from here: the day and the thresholds' times are read now, not before a wait.
            var held = Now(clock);
            if (DayOf(held) < day)
            {
                throw new InvalidOperationException(
                    $"The clock stepped back from {DayText(day)} to {DayText(DayOf(held))} while the daily count of {token} was held.");
            }

            if (DayOf(held) > day)
            {
                day = DayOf(held);
                continue;
            }

            if (counts.Count == 0)
                continue;

            var row = counts[0];
            var count = row.Count;
            var counted = count < ceiling;
            var after = counted ? count + 1 : count;
            var half = (long)after * 2 >= ceiling;
            var full = after >= ceiling;
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                update identity.daily_code_counts set
                  code_count = {after},
                  half_reached_at = case when {half} then coalesce(half_reached_at, {held}) else half_reached_at end,
                  full_reached_at = case when {full} then coalesce(full_reached_at, {held}) else full_reached_at end
                where route = {token} and day = {day}
                """,
                cancellationToken).ConfigureAwait(false);

            if (half && !row.HalfMarked)
                LogThresholdReached(logger, token, DayText(day), 50, after, ceiling);
            if (full && !row.FullMarked)
                LogThresholdReached(logger, token, DayText(day), 100, after, ceiling);

            return counted ? CeilingCount.Counted.Instance : new CeilingCount.Reached(MidnightAfter(day));
        }

        throw new InvalidOperationException($"The daily count of {token} could not be held.");
    }

    /// <summary>The UTC day of <paramref name="at"/>.</summary>
    internal static DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.UtcDateTime);

    /// <summary>The midnight UTC that ends <paramref name="day"/>.</summary>
    internal static DateTimeOffset MidnightAfter(DateOnly day) => new(day.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    /// <summary><paramref name="day"/> as <c>yyyy-MM-dd</c>.</summary>
    private static string DayText(DateOnly day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "The daily ceiling of {Route} codes reached {Threshold} % on {Day}: {Count} counted, ceiling {Ceiling}.")]
    private static partial void LogThresholdReached(ILogger logger, string route, string day, int threshold, int count, int ceiling);

    /// <summary>The held row's count and which thresholds it had marked, mapped by column name.</summary>
    private sealed class HeldRow
    {
        public int Count { get; set; }

        public bool HalfMarked { get; set; }

        public bool FullMarked { get; set; }
    }

    /// <summary>The clock's instant at offset zero, truncated to whole microseconds.</summary>
    internal static DateTimeOffset Now(TimeProvider clock)
    {
        var ticks = clock.GetUtcNow().UtcTicks;
        return new DateTimeOffset(ticks - (ticks % TimeSpan.TicksPerMicrosecond), TimeSpan.Zero);
    }
}
