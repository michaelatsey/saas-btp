using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The disputes the operator records and reads through the console (TSK-8; contract.md §3.4; ADR-ARCH-050 decisions 2
/// and 3; ADR-ARCH-081; #288). It writes nothing but the dispute record: no means, no recovery, no session.
/// </summary>
internal interface IDisputeStore
{
    /// <summary>
    /// Records a dispute of the latest notice sent to the entry's contact, of one of the entry's kinds, that shows the
    /// entry's <c>{date}</c>, in a unit of work of its own: the dispute's id, or null when no notice matches, nothing
    /// recorded.
    /// </summary>
    Task<Guid?> RecordAsync(DisputeEntry entry, Guid operatorAccount, DateTimeOffset recordedAt, CancellationToken cancellationToken);

    /// <summary>
    /// The kept dispute <paramref name="dispute"/>, with the notices and delivery statuses of the account its notice
    /// names and of no other; null for a dispute that does not exist or is no longer kept.
    /// </summary>
    Task<DisputeView?> ReadAsync(Guid dispute, CancellationToken cancellationToken);
}

/// <summary>The path the person who disputes a notice is directed to (TSK-8), a closed set.</summary>
internal enum DisputePath
{
    /// <summary>Remove the contact from their account (TSK-4).</summary>
    RemoveContact = 1,

    /// <summary>Recover the account themselves (TSK-6).</summary>
    SelfServiceRecovery = 2,

    /// <summary>Recover the account through the operator (TSK-9).</summary>
    AssistedRecovery = 3,
}

/// <summary>
/// A dispute as the operator enters it (ADR-ARCH-081): the contact the notice was sent to, the kinds its subject labels,
/// the <c>{date}</c> it shows, what the person reported and the path directed.
/// </summary>
/// <param name="Contact">The contact that received the notice.</param>
/// <param name="Kinds">The notice kinds the chosen subject labels.</param>
/// <param name="Date">The <c>{date}</c> the notice shows, as messages render it.</param>
/// <param name="Reported">What the person reported, trimmed.</param>
/// <param name="Path">The path the person is directed to.</param>
internal sealed record DisputeEntry(Contact Contact, IReadOnlyList<MessageKind> Kinds, string Date, string Reported, DisputePath Path)
{
    /// <summary>The longest report.</summary>
    public const int MaxReportedLength = 1000;
}

/// <summary>A kept dispute and what the operator reads with it.</summary>
/// <param name="Kind">The disputed notice's kind.</param>
/// <param name="Date">The <c>{date}</c> it shows.</param>
/// <param name="Reported">What the person reported.</param>
/// <param name="Path">The path directed.</param>
/// <param name="OperatorAccount">The operator who recorded it.</param>
/// <param name="RecordedAt">When.</param>
/// <param name="Notices">The notices of the disputed account, the latest first.</param>
internal sealed record DisputeView(
    MessageKind Kind, string Date, string Reported, DisputePath Path, Guid OperatorAccount, DateTimeOffset RecordedAt, IReadOnlyList<DisputedNotice> Notices);

/// <summary>A notice of the disputed account, its recipient masked as in contract.md §7.</summary>
/// <param name="Kind">Its kind.</param>
/// <param name="Recipient">Its recipient, masked.</param>
/// <param name="Date">The <c>{date}</c> it shows.</param>
/// <param name="SentAt">Its first acceptance by a provider, if any.</param>
/// <param name="GaveUpAt">When it was given up, if it was.</param>
/// <param name="Statuses">The delivery statuses its sends received, the latest first.</param>
internal sealed record DisputedNotice(
    MessageKind Kind, MaskedContact Recipient, string Date, DateTimeOffset? SentAt, DateTimeOffset? GaveUpAt, IReadOnlyList<DisputedStatus> Statuses);

/// <summary>A delivery status a provider reported for a send of a disputed account's notice.</summary>
/// <param name="Channel">The send's channel.</param>
/// <param name="Status">The status as the provider named it.</param>
/// <param name="ErrorCode">The provider's error code, if any.</param>
/// <param name="ReceivedAt">When the host received it.</param>
internal sealed record DisputedStatus(ContactKind Channel, string Status, string? ErrorCode, DateTimeOffset ReceivedAt);
