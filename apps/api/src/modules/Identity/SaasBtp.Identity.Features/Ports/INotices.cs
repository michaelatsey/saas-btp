using MicroKit.Domain.Identifiers;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The notices of contract.md section 2 (BP002-R15, ADR-ARCH-055 decision 6, #275): every change of an
/// account's means, and every step of a recovery, is notified at once to every contact the account held
/// before it, through the delivery port, outside every ceiling and check, and retried until it is accepted.
/// </summary>
/// <remarks>
/// <para>
/// A change records its notice in its own unit of work (<see cref="RecordAsync"/>), so that a change rolled
/// back notifies nobody; once that unit of work has committed, it sends what it recorded
/// (<see cref="SendRecordedAsync"/>). What is not sent then, or fails, the identity host's scheduler sends
/// again: a notice of a pending recovery until a provider accepts it or the recovery has ended, any other
/// for 24 hours, after which the operator is alerted (ADR-ARCH-066).
/// </para>
/// <para>
/// It keeps the notices whose text carries no secret (<see cref="NoticeContent.Kinds"/>). The two notices
/// with the stop link are not sent through it.
/// </para>
/// </remarks>
internal interface INotices
{
    /// <summary>
    /// Records <paramref name="notice"/> to each contact of <paramref name="heldBefore"/>, once per contact,
    /// in the caller's unit of work.
    /// </summary>
    /// <param name="account">The account whose change it notifies.</param>
    /// <param name="heldBefore">
    /// Every contact the account held before the change, those it removes, suspends or loses included; at
    /// least one.
    /// </param>
    /// <param name="notice">The notice, of one of <see cref="NoticeContent.Kinds"/>.</param>
    /// <param name="eventAt">When the change took place, as the notice's text dates it.</param>
    /// <param name="recovery">
    /// The pending recovery a notice of a requested recovery is sent for (cancel only), retried until it
    /// ends; <c>null</c> for every other notice.
    /// </param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <exception cref="ArgumentException">
    /// No contact is given; the notice is not of <see cref="NoticeContent.Kinds"/>; or a recovery is given
    /// for a notice other than a requested recovery's, or none for one.
    /// </exception>
    Task RecordAsync(
        AccountId account,
        IReadOnlyCollection<Contact> heldBefore,
        Message notice,
        DateTimeOffset eventAt,
        RecoveryId? recovery,
        CancellationToken cancellationToken);

    /// <summary>
    /// In the unit of work that ends <paramref name="recovery"/> (its effect, stop or cancellation), stops
    /// the retries of its notices.
    /// </summary>
    /// <param name="recovery">The recovery ended.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    Task EndRecoveryAsync(RecoveryId recovery, CancellationToken cancellationToken);

    /// <summary>
    /// Sends, after the caller's unit of work has committed, the notices <see cref="RecordAsync"/> recorded
    /// in this scope, each outside any transaction. A notice the unit of work did not commit is not found,
    /// and not sent.
    /// </summary>
    /// <remarks>
    /// It never fails the caller's committed change: any failure but the cancellation of
    /// <paramref name="cancellationToken"/> is logged, and the notices are left to the scheduler. Pass the
    /// host's stop, never a request's abort, so that a client that leaves does not cut the sends short.
    /// </remarks>
    /// <param name="cancellationToken">The host's stop.</param>
    Task SendRecordedAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The identifier of a recovery a notice is sent for, until the recovery's own aggregate (#281, #286) gives
/// it its identifier: a strongly typed identifier on MicroKit's <see cref="IEntityId"/>, as
/// <see cref="AccountId"/> is.
/// </summary>
/// <param name="Value">The recovery's UUID.</param>
internal readonly record struct RecoveryId(Guid Value) : IEntityId;
