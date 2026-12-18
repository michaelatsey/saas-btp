using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Recoveries;

namespace SaasBtp.Identity.Adapters.Persistence.Recoveries;

/// <summary>
/// The recoveries in <c>identity.recoveries</c> and <c>identity.recovery_removals</c>, and the waits between two
/// requests in <c>identity.recovery_waits</c> (<c>0017__identity__create_recoveries.sql</c>). It never saves: the
/// unit of work writes an added recovery with the change's other rows.
/// </summary>
internal sealed class RecoveryRepository(
    IdentityStoreDbContext context,
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    ContactReader reader) : IRecoveryRepository
{
    /// <summary>How long after the last stop or cancellation the wait is none again (ADR-ARCH-056 decision 1).</summary>
    internal static readonly TimeSpan WaitReset = TimeSpan.FromDays(30);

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
            [
                .. pending.Removals
                    .OrderBy(removal => removal.NormalizedValue, StringComparer.Ordinal)
                    .Select(removal => reader.Restore(removal.Kind, removal.Value, removal.NormalizedValue)),
            ],
            pending.RemovesFactor,
            pending.DueAt);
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
            Kind = RecoveryKind.SelfService,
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

        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            insert into identity.recovery_waits (id, normalized_value, stops) values ({Guid.CreateVersion7(now)}, {requesterContact}, 0)
            on conflict (normalized_value) do nothing
            """,
            cancellationToken).ConfigureAwait(false);
        var rows = await sql.SqlQueryAsync<WaitRow>(
            $"""
            select waits_until as "WaitsUntil", last_ended_at as "LastEndedAt" from identity.recovery_waits
            where normalized_value = {requesterContact}
            for update
            """,
            cancellationToken).ConfigureAwait(false);
        var wait = rows.Count == 1
            ? rows[0]
            : throw new InvalidOperationException("The recovery wait just created could not be locked.");

        return wait is { WaitsUntil: { } until, LastEndedAt: { } ended } && until > now && ended + WaitReset > now
            ? until
            : null;
    }

    private void EnsureInUnitOfWork()
    {
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A recovery or its wait is held only in a unit of work's transaction.");
    }

    private sealed class WaitRow
    {
        public DateTimeOffset? WaitsUntil { get; set; }

        public DateTimeOffset? LastEndedAt { get; set; }
    }
}
