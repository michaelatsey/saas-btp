using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Adapters.Persistence.DailyCounts;

/// <summary>
/// What the scheduler's jobs read and write of <c>identity.daily_code_counts</c>, each on the unit of
/// work it is called in (ADR-ARCH-062): the claim of the alerts due, the record of what their sends did,
/// and the pruning of past days' counts with no alert due.
/// </summary>
/// <remarks>
/// <para>
/// No row is ever locked while a provider answers: the alert job claims in a unit of work of its own,
/// which commits before any send, and records in another (F2 of #269's diff review). Both lock the rows
/// they change in ascending order of the day and the route, class (h) of ADR-ARCH-057 decision 5, and
/// await nothing after their statements but the next one of the same class and the commit.
/// </para>
/// <para>
/// Writes go through <c>Database.ExecuteSqlInterpolatedAsync</c> and reads through MicroKit's
/// <see cref="IUnitOfWorkSqlQuery{TContext}"/>. Every value is a parameter.
/// </para>
/// </remarks>
internal sealed class DailyCountAlerts(
    IdentityStoreDbContext context,
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    TimeProvider clock)
{
    /// <summary>How many rows one statement of <see cref="PruneAsync"/> deletes at most.</summary>
    internal const int PruneBatchSize = 1000;

    /// <summary>
    /// How long a claim keeps an alert from another run's claim: far longer than a run's sends take
    /// (each bounded by the provider client's timeout), so that a claim lapses only when its record was
    /// lost, and the alert is then sent again (at least once, ADR-ARCH-062 decision 3).
    /// </summary>
    internal static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(15);

    /// <summary>Whether any alert is due, claimed or not; read without a lock.</summary>
    public async Task<bool> AnyDueAsync(CancellationToken cancellationToken)
    {
        var due = await sql.SqlQueryAsync<bool>(
            $"""
            select exists (
              select 1 from identity.daily_code_counts
              where (half_reached_at is not null and half_alerted_at is null)
                 or (full_reached_at is not null and full_alerted_at is null)) as "Value"
            """,
            cancellationToken).ConfigureAwait(false);
        return due[0];
    }

    /// <summary>
    /// Claims every alert due that no claim holds, until <see cref="ClaimLease"/> from now: its rows are
    /// locked in ascending order of the day and the route, then each is claimed in one statement.
    /// </summary>
    /// <returns>The alerts claimed, by day, then route, the 50 % one before the 100 % one.</returns>
    public async Task<IReadOnlyList<DueAlert>> ClaimAsync(CancellationToken cancellationToken)
    {
        var now = DailyCeilingStore.Now(clock);
        var until = now + ClaimLease;
        var rows = await sql.SqlQueryAsync<ClaimRow>(
            $"""
            select route as "Route", day as "Day",
                   (half_reached_at is not null and half_alerted_at is null
                    and (half_claimed_until is null or half_claimed_until <= {now})) as "Half",
                   (full_reached_at is not null and full_alerted_at is null
                    and (full_claimed_until is null or full_claimed_until <= {now})) as "Full"
            from identity.daily_code_counts
            where (half_reached_at is not null and half_alerted_at is null
                   and (half_claimed_until is null or half_claimed_until <= {now}))
               or (full_reached_at is not null and full_alerted_at is null
                   and (full_claimed_until is null or full_claimed_until <= {now}))
            order by day, route
            for update
            """,
            cancellationToken).ConfigureAwait(false);

        var claimed = new List<DueAlert>();
        foreach (var row in rows.OrderBy(row => row.Day).ThenBy(row => row.Route, StringComparer.Ordinal))
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                update identity.daily_code_counts set
                  half_claimed_until = case when {row.Half} then {until} else half_claimed_until end,
                  full_claimed_until = case when {row.Full} then {until} else full_claimed_until end
                where route = {row.Route} and day = {row.Day}
                """,
                cancellationToken).ConfigureAwait(false);

            var route = CodeRouteConverter.FromToken(row.Route);
            if (row.Half)
                claimed.Add(new DueAlert(route, row.Day, 50, until));
            if (row.Full)
                claimed.Add(new DueAlert(route, row.Day, 100, until));
        }

        return claimed;
    }

    /// <summary>
    /// Records what each claimed alert's send did, in ascending order of the day, the route and the
    /// threshold: a sent one is marked sent now, in a statement that sets the mark only if it is still
    /// unset, and its claim cleared; a failed one has its claim cleared, so that the next run sends it.
    /// Each statement applies only where the alert's claim is still the one this run made (its lease
    /// time): once the claim lapsed and another run claimed the alert again, a late outcome changes
    /// nothing, and the newer run sends and records it (F7 of #269's diff review, cycle 2).
    /// </summary>
    public async Task RecordAsync(IEnumerable<(DueAlert Alert, bool Sent)> outcomes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        var now = DailyCeilingStore.Now(clock);
        var ordered = outcomes
            .OrderBy(outcome => outcome.Alert.Day)
            .ThenBy(outcome => CodeRouteConverter.ToToken(outcome.Alert.Route), StringComparer.Ordinal)
            .ThenBy(outcome => outcome.Alert.Threshold);
        foreach (var (alert, sent) in ordered)
        {
            var route = CodeRouteConverter.ToToken(alert.Route);
            var statement = (alert.Threshold, sent) switch
            {
                (50, true) => context.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    update identity.daily_code_counts set half_alerted_at = {now}, half_claimed_until = null
                    where route = {route} and day = {alert.Day} and half_alerted_at is null
                      and half_claimed_until = {alert.ClaimedUntil}
                    """,
                    cancellationToken),
                (50, false) => context.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    update identity.daily_code_counts set half_claimed_until = null
                    where route = {route} and day = {alert.Day} and half_claimed_until = {alert.ClaimedUntil}
                    """,
                    cancellationToken),
                (_, true) => context.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    update identity.daily_code_counts set full_alerted_at = {now}, full_claimed_until = null
                    where route = {route} and day = {alert.Day} and full_alerted_at is null
                      and full_claimed_until = {alert.ClaimedUntil}
                    """,
                    cancellationToken),
                (_, false) => context.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    update identity.daily_code_counts set full_claimed_until = null
                    where route = {route} and day = {alert.Day} and full_claimed_until = {alert.ClaimedUntil}
                    """,
                    cancellationToken),
            };
            await statement.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Deletes one batch of at most <see cref="PruneBatchSize"/> counts of days before today (UTC) with
    /// no alert due, in ascending order of the day and the route, skipping a row another unit of work
    /// holds (<c>for update skip locked</c>): it never waits on a code request. Today's counts are never
    /// deleted, nor a count with a threshold reached and not yet sent.
    /// </summary>
    /// <returns>How many rows it deleted.</returns>
    public Task<int> PruneAsync(CancellationToken cancellationToken)
    {
        var today = DailyCeilingStore.DayOf(clock.GetUtcNow());
        return context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            delete from identity.daily_code_counts
            where (route, day) in (
              select route, day from identity.daily_code_counts
              where day < {today}
                and not (half_reached_at is not null and half_alerted_at is null)
                and not (full_reached_at is not null and full_alerted_at is null)
              order by day, route
              limit {PruneBatchSize}
              for update skip locked)
            """,
            cancellationToken);
    }

    /// <summary>A row of <see cref="ClaimAsync"/>'s read, mapped by column name.</summary>
    private sealed class ClaimRow
    {
        public string Route { get; set; } = "";

        public DateOnly Day { get; set; }

        public bool Half { get; set; }

        public bool Full { get; set; }
    }
}

/// <summary>
/// An alert claimed: the route, the UTC day, the threshold (50 or 100), and the lease time its claim
/// set, which its record must still find.
/// </summary>
internal sealed record DueAlert(ContactKind Route, DateOnly Day, int Threshold, DateTimeOffset ClaimedUntil);
