using MicroKit.Persistence.EntityFrameworkCore;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;

namespace SaasBtp.Identity.Adapters.Persistence.Records;

/// <summary>
/// Deletes the records past their retention (contract.md §5; ADR-ARCH-050 decision 4; ADR-ARCH-081; #288): a dispute 2
/// years after it was recorded, an assisted request 2 years after it was made, and an assisted recovery's record 2 years
/// after its outcome row, whole, its two rows in one statement. A pending recovery's record, which has no outcome row, is
/// kept. The only code that deletes from the three tables (an architecture test holds it).
/// </summary>
/// <remarks>
/// The cutoff is the application's clock less 2 calendar years; the database bounds it with its own (the delete policies
/// of <c>0021__identity__create_dispute_records.sql</c>), so that a record the policy refuses is not deleted and counts
/// nothing. A plain delete, no <c>skip locked</c>: no update is granted on these tables and nothing locks their rows.
/// </remarks>
internal sealed class RecordRetention(IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql, TimeProvider clock)
{
    /// <summary>How many records of each kind one call deletes at most.</summary>
    internal const int BatchSize = 1000;

    /// <summary>How long a record is kept after its date.</summary>
    internal const int KeptForYears = 2;

    /// <summary>
    /// Deletes one batch of each kind, oldest first, each counted in records: an assisted recovery's record is one, its
    /// two rows deleted together.
    /// </summary>
    /// <returns>The records deleted, per kind.</returns>
    public async Task<RetainedBatch> DeleteAsync(CancellationToken cancellationToken)
    {
        var cutoff = DailyCeilingStore.Now(clock).AddYears(-KeptForYears);
        var disputes = await CountAsync(
            $"""
            with gone as (
              delete from identity.dispute_records
              where id in (
                select id from identity.dispute_records
                where recorded_at <= {cutoff}
                order by recorded_at, id
                limit {BatchSize})
              returning id)
            select count(*)::int as "Value" from gone
            """,
            cancellationToken).ConfigureAwait(false);
        var requests = await CountAsync(
            $"""
            with gone as (
              delete from identity.assisted_requests
              where id in (
                select id from identity.assisted_requests
                where requested_at <= {cutoff}
                order by requested_at, id
                limit {BatchSize})
              returning id)
            select count(*)::int as "Value" from gone
            """,
            cancellationToken).ConfigureAwait(false);
        var assisted = await CountAsync(
            $"""
            with picked as (
              select recovery_id from identity.assisted_recovery_records
              where entry <> 'requested' and recorded_at <= {cutoff}
              order by recorded_at, recovery_id
              limit {BatchSize}),
            gone as (
              delete from identity.assisted_recovery_records as row
              using picked
              where row.recovery_id = picked.recovery_id
              returning row.recovery_id)
            select count(distinct recovery_id)::int as "Value" from gone
            """,
            cancellationToken).ConfigureAwait(false);
        return new RetainedBatch(disputes, requests, assisted);
    }

    private async Task<int> CountAsync(FormattableString statement, CancellationToken cancellationToken) =>
        (await sql.SqlQueryAsync<int>(statement, cancellationToken).ConfigureAwait(false)).Single();
}

/// <summary>What one call of <see cref="RecordRetention"/> deleted, in records of each kind.</summary>
/// <param name="Disputes">The disputes.</param>
/// <param name="Requests">The assisted requests.</param>
/// <param name="AssistedRecords">The assisted recoveries' records, each of its two rows.</param>
internal sealed record RetainedBatch(int Disputes, int Requests, int AssistedRecords)
{
    /// <summary>Whether a kind filled its batch, so that the job runs again.</summary>
    public bool Full =>
        Disputes == RecordRetention.BatchSize || Requests == RecordRetention.BatchSize || AssistedRecords == RecordRetention.BatchSize;
}
