using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The stop page's view of the notices with a stop link (contract.md §3.3; ADR-ARCH-049 decisions 3 and 4,
/// ADR-ARCH-077; #284): the notice a secret names, its tries (<see cref="NoticeStop"/>), shared by every secret the
/// notice was sent with, and the acceptance of its stop codes.
/// </summary>
/// <remarks>
/// A notice and its tries are class (d) of ADR-ARCH-057 decision 5. A recovery's every end, its effect included, marks
/// its notices under their rows, so a notice held here and not ended is of a recovery that no other unit of work can
/// end before this one does. All but <see cref="RecordAcceptedCodeAsync"/> run in the caller's unit of work.
/// </remarks>
internal interface INoticeStopStore
{
    /// <summary>
    /// The notice one of whose sends carried <paramref name="secret"/>, looked up by its SHA-256 with no lock, or null
    /// when none did, or the notice or its recovery is no longer stored.
    /// </summary>
    Task<StopNotice?> FindAsync(StopSecret secret, CancellationToken cancellationToken);

    /// <summary>
    /// Holds the notice's row, then its tries, created when the page is first used; null when its recovery has ended.
    /// </summary>
    Task<NoticeStop?> HoldAsync(StopNotice notice, CancellationToken cancellationToken);

    /// <summary>
    /// Holds every notice of the notice's recovery, in ascending identifier, then this one's tries, for the unit of work
    /// that may end the recovery; null when it has ended.
    /// </summary>
    Task<NoticeStop?> HoldAllAsync(StopNotice notice, CancellationToken cancellationToken);

    /// <summary>Writes the notice's tries, held with <see cref="HoldAsync"/> or <see cref="HoldAllAsync"/>.</summary>
    Task SaveAsync(StopNotice notice, NoticeStop stop, CancellationToken cancellationToken);

    /// <summary>
    /// Records that a provider accepted a stop code of <paramref name="notice"/> and, for an SMS, counts it in the day's
    /// volume of notices, in one write of its own (ADR-ARCH-066 decision 4, ADR-ARCH-080). Called once the provider has
    /// answered, outside any unit of work.
    /// </summary>
    /// <remarks>
    /// It never throws, since the code is sent whatever becomes of its count: a failed write is tried again, at once and
    /// within a bounded time, whatever the host's stop; when every try fails, it is logged at Error with the notice's and
    /// the provider's identifiers, and stays uncounted. Nothing is sent again for it.
    /// </remarks>
    /// <param name="notice">The notice.</param>
    /// <param name="sent">What the provider returned.</param>
    /// <param name="acceptedAt">When it answered: its UTC day is the one counted.</param>
    Task RecordAcceptedCodeAsync(StopNotice notice, SentMessage sent, DateTimeOffset acceptedAt);
}

/// <summary>A notice with a stop link, and the recovery it was sent for, as read with no lock.</summary>
/// <param name="Id">The notice's identifier.</param>
/// <param name="Recipient">The contact it was sent to, which the stop code is sent to.</param>
/// <param name="Account">The account whose recovery it is.</param>
/// <param name="Recovery">The recovery.</param>
/// <param name="RequesterContact">The normalized value of the contact the recovery was asked through; null for an assisted one.</param>
/// <param name="RemovesFactor">Whether it removes the stronger factor, one of whose codes then stops it too.</param>
/// <param name="Pending">Whether it was still pending.</param>
/// <param name="TookEffectAt">When it took effect, or null when it did not.</param>
internal sealed record StopNotice(
    Guid Id,
    Contact Recipient,
    AccountId Account,
    RecoveryId Recovery,
    string? RequesterContact,
    bool RemovesFactor,
    bool Pending,
    DateTimeOffset? TookEffectAt)
{
    /// <summary>The notice's identifier: never a contact.</summary>
    public override string ToString() => $"{nameof(StopNotice)} {{ {nameof(Id)} = {Id} }}";
}
