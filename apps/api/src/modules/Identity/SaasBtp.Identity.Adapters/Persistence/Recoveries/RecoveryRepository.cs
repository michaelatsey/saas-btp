using MicroKit.Domain.ValueObjects.Common;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Recoveries;

namespace SaasBtp.Identity.Adapters.Persistence.Recoveries;

/// <summary>
/// The recoveries in <c>identity.recoveries</c> and <c>identity.recovery_removals</c>, and the waits between two
/// requests in <c>identity.recovery_waits</c> (<c>0017__identity__create_recoveries.sql</c>); and the outcome rows of
/// the assisted recoveries' records in <c>identity.assisted_recovery_records</c>
/// (<c>0020__identity__record_assisted_recovery_outcomes.sql</c>), whose request's row <see cref="AssistedRequestStore"/>
/// writes. It never saves: the unit of work writes an added recovery, or the end of one, with the change's other rows.
/// </summary>
internal sealed class RecoveryRepository(
    IdentityStoreDbContext context,
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    ContactReader reader) : IRecoveryRepository
{
    /// <summary>Each outcome as <c>ck_recoveries__outcome</c> admits it.</summary>
    private static readonly Dictionary<RecoveryOutcome, string> Tokens = new()
    {
        [RecoveryOutcome.TookEffect] = TookEffect,
        [RecoveryOutcome.DidNotTakeEffect] = "did_not_take_effect",
        [RecoveryOutcome.Stopped] = "stopped",
        [RecoveryOutcome.Cancelled] = "cancelled",
    };

    private const string TookEffect = "took_effect";

    /// <inheritdoc />
    public async Task<PendingRecovery?> PendingAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        var pending = await context.Set<RecoveryRecord>().AsNoTracking()
            .Include(recovery => recovery.Removals)
            .SingleOrDefaultAsync(recovery => recovery.AccountId == account.Value && recovery.Outcome == null, cancellationToken)
            .ConfigureAwait(false);
        if (pending is null)
            return null;

        return new PendingRecovery(
            new RecoveryId(pending.Id),
            pending.Kind,
            RemovedBy(pending),
            pending.RemovesFactor,
            pending.DueAt);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RecoveryId>> DueAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        var due = await context.Set<RecoveryRecord>().AsNoTracking()
            .Where(recovery => recovery.Outcome == null && recovery.DueAt <= at)
            .OrderBy(recovery => recovery.DueAt).ThenBy(recovery => recovery.Id)
            .Select(recovery => recovery.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. due.Select(id => new RecoveryId(id))];
    }

    /// <inheritdoc />
    public async Task<Recovery?> FindPendingAsync(RecoveryId recovery, CancellationToken cancellationToken = default)
    {
        var pending = await context.Set<RecoveryRecord>().AsNoTracking()
            .Include(row => row.Removals)
            .SingleOrDefaultAsync(row => row.Id == recovery.Value && row.Outcome == null, cancellationToken)
            .ConfigureAwait(false);
        if (pending is null)
            return null;

        return Recovery.Restore(
            recovery,
            new AccountId(pending.AccountId),
            pending.Kind,
            RemovedBy(pending),
            pending.RemovesFactor,
            pending.AddedContactKind is { } kind
                ? reader.Restore(kind, pending.AddedContactValue!, pending.AddedContactNormalizedValue!)
                : null,
            pending.RequesterSessionId,
            pending.RequesterContactNormalizedValue,
            pending.RequestedAt,
            pending.DueAt,
            Actor.Restore(pending.CreatedBy));
    }

    /// <inheritdoc />
    public async Task EndAsync(Recovery recovery, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recovery);
        if (recovery.Outcome is not { } outcome)
            throw new ArgumentException("A recovery still pending has no end to write.", nameof(recovery));
        EnsureInUnitOfWork();

        var record = await context.Set<RecoveryRecord>()
            .SingleOrDefaultAsync(row => row.Id == recovery.Id.Value && row.Outcome == null, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"The recovery {recovery.Id.Value} to end is not pending.");
        record.Outcome = Tokens.TryGetValue(outcome, out var token)
            ? token
            : throw new InvalidOperationException($"The recovery outcome {outcome} has no stored token.");
        record.EndedAt = recovery.EndedAt?.ToUniversalTime();
        record.UpdatedAt = recovery.UpdatedAt?.ToUniversalTime();
        record.UpdatedBy = recovery.UpdatedBy?.Value;
        if (recovery.Kind == RecoveryKind.Assisted)
            await AddOutcomeRowAsync(recovery, outcome, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Appends to the record of the assisted <paramref name="recovery"/> the row of its <paramref name="outcome"/>, dated at
    /// its end: the request's row repeated, with the outcome as its entry (ADR-ARCH-050 decision 3). Written with the
    /// recovery's end, by the same commit.
    /// </summary>
    private async Task AddOutcomeRowAsync(Recovery recovery, RecoveryOutcome outcome, CancellationToken cancellationToken)
    {
        var entry = outcome switch
        {
            RecoveryOutcome.TookEffect => AssistedRecoveryRecord.TookEffect,
            RecoveryOutcome.DidNotTakeEffect => AssistedRecoveryRecord.DidNotTakeEffect,
            RecoveryOutcome.Stopped => AssistedRecoveryRecord.Stopped,

            // Unreachable: an assisted recovery removes every contact (Recovery.RequestAssisted), so Recovery.Keeps finds
            // none to cancel it with, and BP002-R12 refuses a contact added while it is pending.
            _ => throw new InvalidOperationException($"An assisted recovery has no outcome {outcome} in its record."),
        };
        var id = recovery.Id.Value;
        var requested = await context.Set<AssistedRecoveryRecord>().AsNoTracking()
            .SingleOrDefaultAsync(row => row.RecoveryId == id && row.Entry == AssistedRecoveryRecord.Requested, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException($"The assisted recovery {id} has no request's row in its record.");
        var endedAt = recovery.EndedAt!.Value;
        context.Set<AssistedRecoveryRecord>().Add(new AssistedRecoveryRecord
        {
            Id = Guid.CreateVersion7(endedAt),
            RecoveryId = id,
            Entry = entry,
            RequesterName = requested.RequesterName,
            NewContactKind = requested.NewContactKind,
            NewContactValue = requested.NewContactValue,
            NewContactNormalizedValue = requested.NewContactNormalizedValue,
            OperatorId = requested.OperatorId,
            RecordedAt = endedAt.ToUniversalTime(),
            Replaces = requested.Replaces,
        });
    }

    /// <inheritdoc />
    public async Task<EndedRecovery?> LastEndedAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        // One recovery at most is pending per account (BP002-R12), so the last asked is the last ended.
        var ended = await context.Set<RecoveryRecord>().AsNoTracking()
            .Where(recovery => recovery.AccountId == account.Value && recovery.Outcome != null)
            .OrderByDescending(recovery => recovery.RequestedAt).ThenByDescending(recovery => recovery.Id)
            .Select(recovery => new { recovery.Id, recovery.Outcome, recovery.RequesterContactNormalizedValue })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return ended is null
            ? null
            : new EndedRecovery(
                new RecoveryId(ended.Id), Tokens.Single(token => token.Value == ended.Outcome).Key, ended.RequesterContactNormalizedValue);
    }

    /// <inheritdoc />
    public Task<bool> TookEffectSinceAsync(Contact contact, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contact);

        var (removed, from) = (contact.NormalizedValue, since.ToUniversalTime());
        return context.Set<RecoveryRecord>().AsNoTracking()
            .AnyAsync(
                recovery => recovery.Outcome == TookEffect && recovery.EndedAt >= from
                    && recovery.Removals.Any(removal => removal.NormalizedValue == removed),
                cancellationToken);
    }

    /// <inheritdoc />
    public async Task DeleteOfAsync(AccountId account, DateTimeOffset endedAt, CancellationToken cancellationToken = default)
    {
        EnsureInUnitOfWork();

        // Its pending assisted recovery, at most one (BP002-R12), did not take effect; the ended ones have their outcome row.
        var (id, at) = (Guid.CreateVersion7(endedAt), endedAt.ToUniversalTime());
        await context.Database.ExecuteSqlInterpolatedAsync(
            $$"""
            insert into identity.assisted_recovery_records
              (id, recovery_id, entry, requester_name, new_contact_kind, new_contact_value, new_contact_normalized_value, operator_id, recorded_at, replaces)
            select {{id}}, d.recovery_id, {{AssistedRecoveryRecord.DidNotTakeEffect}}, d.requester_name, d.new_contact_kind, d.new_contact_value,
              d.new_contact_normalized_value, d.operator_id, {{at}}, d.replaces
            from identity.assisted_recovery_records d
            join identity.recoveries r on r.id = d.recovery_id
            where r.account_id = {{account.Value}} and r.outcome is null and r.kind = 'assisted' and d.entry = {{AssistedRecoveryRecord.Requested}}
            """,
            cancellationToken).ConfigureAwait(false);
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"delete from identity.recoveries where account_id = {account.Value}", cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task AddAsync(Recovery recovery, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recovery);
        EnsureInUnitOfWork();
        cancellationToken.ThrowIfCancellationRequested();

        var record = new RecoveryRecord
        {
            Id = recovery.Id.Value,
            AccountId = recovery.Account.Value,
            Kind = recovery.Kind,
            RemovesFactor = recovery.RemovesFactor,
            AddedContactKind = recovery.AddedContact?.Kind,
            AddedContactValue = recovery.AddedContact?.Value,
            AddedContactNormalizedValue = recovery.AddedContact?.NormalizedValue,
            RequesterSessionId = recovery.RequesterSession,
            RequesterContactNormalizedValue = recovery.RequesterContact,
            RequestedAt = recovery.RequestedAt.ToUniversalTime(),
            DueAt = recovery.DueAt.ToUniversalTime(),
            CreatedAt = recovery.CreatedAt.ToUniversalTime(),
            CreatedBy = recovery.CreatedBy.Value,
            UpdatedAt = recovery.UpdatedAt?.ToUniversalTime(),
            UpdatedBy = recovery.UpdatedBy?.Value,
        };
        record.Removals.AddRange(recovery.RemovedContacts.Select(contact => new RecoveryRemovalRecord
        {
            Id = Guid.CreateVersion7(recovery.RequestedAt),
            RecoveryId = record.Id,
            Kind = contact.Kind,
            Value = contact.Value,
            NormalizedValue = contact.NormalizedValue,
        }));
        context.Set<RecoveryRecord>().Add(record);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task<DateTimeOffset?> HoldSelfServiceWaitAsync(
        string requesterContact, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requesterContact);
        EnsureInUnitOfWork();

        var id = Guid.CreateVersion7(now);
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            insert into identity.recovery_waits (id, normalized_value, stops) values ({id}, {requesterContact}, 0)
            on conflict (normalized_value) do nothing
            """,
            cancellationToken).ConfigureAwait(false);
        var wait = await LockedWaitAsync(requesterContact, cancellationToken).ConfigureAwait(false);
        if (wait is null)
        {
            // The wait the insert met was erased before it was locked (RecoveryWaitErasure): one statement inserts it or
            // locks the one it meets, so that nothing can erase it before it is read (ADR-ARCH-079 decision 5).
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                insert into identity.recovery_waits (id, normalized_value, stops) values ({id}, {requesterContact}, 0)
                on conflict (normalized_value) do update set normalized_value = excluded.normalized_value
                """,
                cancellationToken).ConfigureAwait(false);
            wait = await LockedWaitAsync(requesterContact, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The recovery wait just locked could not be read.");
        }

        return wait is { WaitsUntil: { } until, LastEndedAt: { } ended } && until > now && ended + RecoveryWait.Reset > now
            ? until
            : null;
    }

    /// <summary>The wait of <paramref name="requesterContact"/>, locked, or null when there is none.</summary>
    private async Task<WaitRow?> LockedWaitAsync(string requesterContact, CancellationToken cancellationToken)
    {
        var rows = await sql.SqlQueryAsync<WaitRow>(
            $"""
            select stops as "Stops", waits_until as "WaitsUntil", last_ended_at as "LastEndedAt" from identity.recovery_waits
            where normalized_value = {requesterContact}
            for update
            """,
            cancellationToken).ConfigureAwait(false);
        return rows.SingleOrDefault();
    }

    /// <inheritdoc />
    public async Task CountStopAsync(string requesterContact, DateTimeOffset endedAt, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requesterContact);
        EnsureInUnitOfWork();

        var held = await LockedWaitAsync(requesterContact, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("A stop is counted on the wait its unit of work holds.");
        var wait = RecoveryWait.After(held.Stops, held.LastEndedAt, endedAt);
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            update identity.recovery_waits
            set stops = {wait.Stops}, waits_until = {wait.Until.ToUniversalTime()}, last_ended_at = {endedAt.ToUniversalTime()}
            where normalized_value = {requesterContact}
            """,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task ResetSelfServiceWaitAsync(string requesterContact, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requesterContact);
        EnsureInUnitOfWork();
        return context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            update identity.recovery_waits set stops = 0, waits_until = null, last_ended_at = null
            where normalized_value = {requesterContact}
            """,
            cancellationToken);
    }

    /// <summary>The contacts a stored recovery removes, in order of normalized value.</summary>
    private List<Contact> RemovedBy(RecoveryRecord recovery) =>
        [
            .. recovery.Removals
                .OrderBy(removal => removal.NormalizedValue, StringComparer.Ordinal)
                .Select(removal => reader.Restore(removal.Kind, removal.Value, removal.NormalizedValue)),
        ];

    private void EnsureInUnitOfWork()
    {
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A recovery or its wait is held only in a unit of work's transaction.");
    }

    private sealed class WaitRow
    {
        public int Stops { get; set; }

        public DateTimeOffset? WaitsUntil { get; set; }

        public DateTimeOffset? LastEndedAt { get; set; }
    }
}
