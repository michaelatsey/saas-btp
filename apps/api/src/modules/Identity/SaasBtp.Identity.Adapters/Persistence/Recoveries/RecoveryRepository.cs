using MicroKit.Domain.ValueObjects.Common;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Recoveries;

namespace SaasBtp.Identity.Adapters.Persistence.Recoveries;

/// <summary>
/// The recoveries in <c>identity.recoveries</c> and <c>identity.recovery_removals</c>, and the waits between two
/// requests in <c>identity.recovery_waits</c> (<c>0017__identity__create_recoveries.sql</c>). It never saves: the
/// unit of work writes an added recovery, or the end of one, with the change's other rows.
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
    public async Task<IReadOnlyList<RecoveryId>> DueSelfServiceAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        var due = await context.Set<RecoveryRecord>().AsNoTracking()
            .Where(recovery => recovery.Outcome == null && recovery.Kind == RecoveryKind.SelfService && recovery.DueAt <= at)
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
    public Task DeleteOfAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        EnsureInUnitOfWork();
        return context.Database.ExecuteSqlInterpolatedAsync(
            $"delete from identity.recoveries where account_id = {account.Value}", cancellationToken);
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
