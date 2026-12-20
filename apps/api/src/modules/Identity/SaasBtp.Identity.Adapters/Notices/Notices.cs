using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Adapters.Persistence.Notices;
using SaasBtp.Identity.Adapters.Scheduling;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Notices;

/// <summary>
/// <see cref="INotices"/> on <c>identity.notices</c>: it records a change's notices in the change's unit of
/// work, and remembers them, in its scope, for <see cref="SendRecordedAsync"/>, which sends them as a run of
/// <see cref="NoticeRetries"/> does, through <see cref="Scheduler"/>'s three steps.
/// </summary>
internal sealed partial class Notices(
    NoticeStore store,
    IServiceScopeFactory scopes,
    ILogger<Notices> logger) : INotices
{
    private readonly List<Guid> _recorded = [];

    /// <inheritdoc />
    public Task RecordAsync(
        AccountId account,
        IReadOnlyCollection<Contact> heldBefore,
        Message notice,
        DateTimeOffset eventAt,
        RecoveryId? recovery,
        CancellationToken cancellationToken) =>
        RecordAsync(account, heldBefore, NoticeContent.Of(notice), eventAt, recovery, cancellationToken);

    /// <inheritdoc />
    public async Task RecordAsync(
        AccountId account,
        IReadOnlyCollection<Contact> heldBefore,
        NoticeContent content,
        DateTimeOffset eventAt,
        RecoveryId? recovery,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(heldBefore);
        ArgumentNullException.ThrowIfNull(content);
        if (heldBefore.Count == 0)
            throw new ArgumentException("A notice is sent to at least one contact.", nameof(heldBefore));

        var forRecovery = content.Kind is MessageKind.RecoveryRequestedWithStopLink
            or MessageKind.RecoveryRequestedCancelOnly
            or MessageKind.AssistedRecoveryRequested;
        if (forRecovery != recovery.HasValue)
        {
            throw new ArgumentException(
                "A recovery is given for the notice of a requested recovery, and for no other notice.", nameof(recovery));
        }

        var ids = await store.RecordAsync(
            [.. heldBefore.Select(contact => new NewNotice(account.Value, contact, content, eventAt, recovery?.Value))],
            cancellationToken).ConfigureAwait(false);
        _recorded.AddRange(ids);
    }

    /// <inheritdoc />
    public Task EndRecoveryAsync(RecoveryId recovery, CancellationToken cancellationToken) =>
        EndRecoveryAsync([recovery], cancellationToken);

    /// <inheritdoc />
    public Task EndRecoveryAsync(IReadOnlyCollection<RecoveryId> recoveries, CancellationToken cancellationToken) =>
        store.EndRecoveriesAsync([.. recoveries.Select(recovery => recovery.Value)], cancellationToken);

    /// <inheritdoc />
    public async Task SendRecordedAsync(CancellationToken cancellationToken)
    {
        if (_recorded.Count == 0)
            return;

        Guid[] ids = [.. _recorded];
        _recorded.Clear();
        try
        {
            await Scheduler.RunCallAsync<NoticeRetries, ClaimedNotice, AcceptedSend>(
                scopes,
                (job, token) => job.ClaimRecordedAsync(ids, token),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // A committed change is never failed by its notices: the scheduler sends them again.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogSendFailed(logger, ids.Length, exception);
        }
    }

    [LoggerMessage(
        EventId = 23,
        Level = LogLevel.Error,
        Message = "The send of {Count} notices after their change failed; the scheduler sends them.")]
    private static partial void LogSendFailed(ILogger logger, int count, Exception exception);
}
