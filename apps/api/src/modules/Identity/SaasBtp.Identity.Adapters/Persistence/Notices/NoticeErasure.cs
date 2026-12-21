using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;
using SaasBtp.Identity.Adapters.Persistence.DeliveryStatuses;

namespace SaasBtp.Identity.Adapters.Persistence.Notices;

/// <summary>
/// Erases the notices past their kept time, with everything kept for them: the recipient's value, the sends, the stop
/// secrets' hashes, the stop page's tries and the delivery statuses (ADR-ARCH-079 decision 2; sql.md, "Audit / lifecycle").
/// </summary>
/// <remarks>
/// Lock order: class (d) of ADR-ARCH-057 decision 5, the notices in ascending id, then the rows that belong to them. It
/// skips a notice another unit of work holds, and leaves it to a later run.
/// </remarks>
internal sealed class NoticeErasure(
    IdentityStoreDbContext context,
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    DeliveryStatusErasure statuses,
    TimeProvider clock)
{
    /// <summary>How many notices one call erases at most.</summary>
    internal const int BatchSize = 1000;

    /// <summary>How long a notice is kept after it was sent, given up or its recovery ended, the latest of them.</summary>
    internal static readonly TimeSpan KeptFor = TimeSpan.FromDays(90);

    /// <summary>
    /// Erases one batch of the notices whose latest end is <see cref="KeptFor"/> old or more. Never one that still
    /// serves: still due (none of the three has happened), its recovery pending, given up with its alert still to be
    /// sent, held by a running claim of its send or of its alert, or referred to by a kept dispute record (ADR-ARCH-079
    /// decision 2, applied by ADR-ARCH-081).
    /// </summary>
    /// <returns>How many notices it erased.</returns>
    public async Task<int> EraseAsync(CancellationToken cancellationToken) =>
        await ErasePickedAsync(await PickAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    /// <summary>Picks and locks one batch of the notices past their kept time that no dispute refers to.</summary>
    internal async Task<Guid[]> PickAsync(CancellationToken cancellationToken)
    {
        var now = DailyCeilingStore.Now(clock);
        var endedBy = now - KeptFor;
        var notices = await sql.SqlQueryAsync<Guid>(
            $"""
            select id as "Value" from identity.notices
            where greatest(sent_at, gave_up_at, recovery_ended_at) <= {endedBy}
              and (retry_rule = 'day' or recovery_ended_at is not null)
              and not (gave_up_at is not null and alerted_at is null and sent_at is null)
              and (claimed_until is null or claimed_until <= {now})
              and (alert_claimed_until is null or alert_claimed_until <= {now})
              and not exists (select 1 from identity.dispute_records as dispute where dispute.notice_id = notices.id)
            order by id
            limit {BatchSize}
            for update skip locked
            """,
            cancellationToken).ConfigureAwait(false);
        return [.. notices];
    }

    /// <summary>
    /// Erases the notices <paramref name="picked"/> locked, but one a dispute now refers to: a dispute committed after the
    /// pick took its snapshot and before it locked the notice is not seen by the pick, and this statement, which runs
    /// later, sees it (ADR-ARCH-081). Once the notice is locked, no dispute can be added to it until this unit of work ends.
    /// </summary>
    internal async Task<int> ErasePickedAsync(Guid[] picked, CancellationToken cancellationToken)
    {
        if (picked.Length == 0)
            return 0;

        var undisputed = await sql.SqlQueryAsync<Guid>(
            $"""
            select picked.id as "Value" from unnest({picked}) as picked(id)
            where not exists (select 1 from identity.dispute_records as dispute where dispute.notice_id = picked.id)
            """,
            cancellationToken).ConfigureAwait(false);
        if (undisputed.Count == 0)
            return 0;

        // The statuses are found through the sends, so they go first; a notice's stop secrets and tries go with it (on delete cascade).
        var ids = undisputed.ToArray();
        await statuses.EraseOfNoticesAsync(ids, cancellationToken).ConfigureAwait(false);
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"delete from identity.notice_sends where notice_id = any({ids})", cancellationToken).ConfigureAwait(false);
        return await context.Database.ExecuteSqlInterpolatedAsync(
            $"delete from identity.notices where id = any({ids})", cancellationToken).ConfigureAwait(false);
    }
}
