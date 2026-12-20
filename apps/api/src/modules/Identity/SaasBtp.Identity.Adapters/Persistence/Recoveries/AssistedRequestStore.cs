using System.Text.Json;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Adapters.Persistence.Accounts;
using SaasBtp.Identity.Adapters.Persistence.SignInCodes;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Persistence.Recoveries;

/// <summary>
/// <see cref="IAssistedRequestStore"/> on <c>identity.assisted_requests</c>, <c>identity.assisted_recovery_records</c> and
/// <c>identity.assisted_recovery_waits</c> (<c>0019__identity__create_assisted_recoveries.sql</c>).
/// </summary>
/// <remarks>
/// <see cref="RecordAsync"/> opens a DI scope of its own, as <see cref="SignInCodeStore"/> does, and runs its recording: the
/// request's row is written by the commit that writes the code, so that no statement joins those between the hold of the
/// day's count (h) and its counting but one insert that waits on nothing. The other members run in the caller's unit of work.
/// An account's row is held behind a savepoint and let go by rolling back to it, as <see cref="SignInAccountStore"/> does.
/// </remarks>
internal sealed class AssistedRequestStore(
    IServiceScopeFactory scopes,
    ITransactionalUnitOfWork unitOfWork,
    IdentityStoreDbContext context,
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    IAccountRepository accounts,
    ContactReader reader) : IAssistedRequestStore
{
    private const string BeforeHold = "assisted_account";

    /// <inheritdoc />
    public async Task<CodeRecording> RecordAsync(AssistedRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var services = scope.ServiceProvider;
            return await services.GetRequiredService<ITransactionalUnitOfWork>().ExecuteAsync(
                static (run, token) => SignInCodeStore.RecordInAsync(
                    run.services,
                    run.request.Added,
                    null,
                    token,
                    sentAt => run.services.GetRequiredService<IdentityStoreDbContext>().Set<AssistedRequestRecord>().Add(RecordOf(run.request, sentAt))),
                (services, request),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<AssistedRequest?> FindAsync(Contact added, DateTimeOffset sentAt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(added);

        var (normalized, at) = (added.NormalizedValue, sentAt.ToUniversalTime());
        var record = await context.Set<AssistedRequestRecord>().AsNoTracking()
            .SingleOrDefaultAsync(request => request.NewContactNormalizedValue == normalized && request.RequestedAt == at, cancellationToken)
            .ConfigureAwait(false);
        return record is null
            ? null
            : new AssistedRequest(
                reader.Restore(record.FormerContactKind, record.FormerContactValue, record.FormerContactNormalizedValue),
                reader.Restore(record.NewContactKind, record.NewContactValue, record.NewContactNormalizedValue),
                record.RequesterName,
                record.OperatorId);
    }

    /// <inheritdoc />
    public async Task<bool> TryCountAsync(Contact added, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(added);
        _ = Transaction;

        var (id, contact) = (Guid.CreateVersion7(now), added.NormalizedValue);
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            insert into identity.assisted_recovery_waits (id, normalized_value) values ({id}, {contact})
            on conflict (normalized_value) do nothing
            """,
            cancellationToken).ConfigureAwait(false);
        var wait = await LockedWaitAsync(contact, cancellationToken).ConfigureAwait(false);
        if (wait is null)
        {
            // The wait the insert met was erased before it was locked (RecoveryWaitErasure): one statement inserts it or
            // locks the one it meets, as for the self-service waits (ADR-ARCH-079 decision 5).
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                insert into identity.assisted_recovery_waits (id, normalized_value) values ({id}, {contact})
                on conflict (normalized_value) do update set normalized_value = excluded.normalized_value
                """,
                cancellationToken).ConfigureAwait(false);
            wait = await LockedWaitAsync(contact, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The assisted wait just locked could not be read.");
        }

        if (wait.WaitsUntil is { } running && running > now)
            return false;

        var until = (now + AssistedRequest.Period).ToUniversalTime();
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"update identity.assisted_recovery_waits set waits_until = {until} where normalized_value = {contact}",
            cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc />
    public async Task<bool> HoldAccountAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        await Transaction.CreateSavepointAsync(BeforeHold, cancellationToken).ConfigureAwait(false);
        return await accounts.HoldForChangeAsync(account, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task LetGoAsync(CancellationToken cancellationToken = default) =>
        Transaction.RollbackToSavepointAsync(BeforeHold, cancellationToken);

    /// <inheritdoc />
    public Task AddRecordAsync(Recovery recovery, AssistedRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recovery);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        _ = Transaction;

        context.Set<AssistedRecoveryRecord>().Add(new AssistedRecoveryRecord
        {
            Id = Guid.CreateVersion7(recovery.RequestedAt),
            RecoveryId = recovery.Id.Value,
            Entry = AssistedRecoveryRecord.Requested,
            RequesterName = request.Requester,
            NewContactKind = request.Added.Kind,
            NewContactValue = request.Added.Value,
            NewContactNormalizedValue = request.Added.NormalizedValue,
            OperatorId = request.Operator,
            RecordedAt = recovery.RequestedAt.ToUniversalTime(),
            Replaces = JsonSerializer.Serialize(new
            {
                contacts = recovery.RemovedContacts.Select(contact => new { kind = ContactKindConverter.ToToken(contact.Kind), value = contact.Value }),
                factor = recovery.RemovesFactor,
            }),
        });
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<TOutcome> InUnitOfWorkAsync<TOutcome>(
        Func<CancellationToken, Task<TOutcome>> operation, CancellationToken cancellationToken = default)
        where TOutcome : class
    {
        ArgumentNullException.ThrowIfNull(operation);

        return unitOfWork.ExecuteAsync(
            static async (run, token) =>
            {
                var outcome = await run.operation(token).ConfigureAwait(false);
                // Writes what the operation changed (the code's use or failure, the recovery): ExecuteAsync commits without it.
                await run.unitOfWork.CommitAsync(token).ConfigureAwait(false);
                return outcome;
            },
            (operation, unitOfWork),
            cancellationToken);
    }

    private static AssistedRequestRecord RecordOf(AssistedRequest request, DateTimeOffset sentAt) => new()
    {
        Id = Guid.CreateVersion7(sentAt),
        RequesterName = request.Requester,
        FormerContactKind = request.Former.Kind,
        FormerContactValue = request.Former.Value,
        FormerContactNormalizedValue = request.Former.NormalizedValue,
        NewContactKind = request.Added.Kind,
        NewContactValue = request.Added.Value,
        NewContactNormalizedValue = request.Added.NormalizedValue,
        OperatorId = request.Operator,
        RequestedAt = sentAt.ToUniversalTime(),
    };

    private async Task<WaitRow?> LockedWaitAsync(string contact, CancellationToken cancellationToken)
    {
        var rows = await sql.SqlQueryAsync<WaitRow>(
            $"""
            select waits_until as "WaitsUntil" from identity.assisted_recovery_waits
            where normalized_value = {contact}
            for update
            """,
            cancellationToken).ConfigureAwait(false);
        return rows.SingleOrDefault();
    }

    private IDbContextTransaction Transaction =>
        context.Database.CurrentTransaction
        ?? throw new InvalidOperationException("An assisted request is confirmed only in a unit of work's transaction.");

    private sealed class WaitRow
    {
        public DateTimeOffset? WaitsUntil { get; set; }
    }
}
