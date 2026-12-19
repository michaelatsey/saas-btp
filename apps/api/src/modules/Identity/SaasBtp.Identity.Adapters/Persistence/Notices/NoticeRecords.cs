using SaasBtp.Identity.Adapters.Persistence.CodeChallenges;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Adapters.Persistence.Notices;

/// <summary>
/// A notice to one contact, in <c>identity.notices</c> (contract.md §2 "Notice", ADR-ARCH-055 decision 6,
/// ADR-ARCH-066). Mapped so that the mapping test compares it with the script; written and read by
/// <see cref="NoticeStore"/>'s SQL only.
/// </summary>
internal sealed class NoticeRecord
{
    /// <summary>The notice's UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>The account whose change it notifies.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The recipient's kind, stored <c>phone</c> or <c>email</c>.</summary>
    public ContactKind RecipientKind { get; set; }

    /// <summary>The recipient as recorded.</summary>
    public string RecipientValue { get; set; } = "";

    /// <summary>The recipient's normalized value.</summary>
    public string RecipientNormalizedValue { get; set; } = "";

    /// <summary>The notice's kind, stored as its token (<see cref="NoticeKindConverter"/>).</summary>
    public MessageKind Kind { get; set; }

    /// <summary>The placeholders' values, a JSON object.</summary>
    public string Content { get; set; } = "";

    /// <summary>When the change took place.</summary>
    public DateTimeOffset EventAt { get; set; }

    /// <summary>The retry rule, stored as its token (<see cref="NoticeRetryRuleConverter"/>).</summary>
    public NoticeRetryRule RetryRule { get; set; }

    /// <summary>The pending recovery of a notice whose rule is <see cref="NoticeRetryRule.Recovery"/>.</summary>
    public Guid? RecoveryId { get; set; }

    /// <summary>When that recovery ended.</summary>
    public DateTimeOffset? RecoveryEndedAt { get; set; }

    /// <summary>When the change's unit of work recorded it.</summary>
    public DateTimeOffset RecordedAt { get; set; }

    /// <summary>The failed sends recorded.</summary>
    public int Attempts { get; set; }

    /// <summary>From when the scheduler may send it.</summary>
    public DateTimeOffset NextAttemptAt { get; set; }

    /// <summary>Until when one send holds it.</summary>
    public DateTimeOffset? ClaimedUntil { get; set; }

    /// <summary>Its first acceptance by a provider.</summary>
    public DateTimeOffset? SentAt { get; set; }

    /// <summary>When it stopped being retried.</summary>
    public DateTimeOffset? GaveUpAt { get; set; }

    /// <summary>When the operator was alerted that it was given up.</summary>
    public DateTimeOffset? AlertedAt { get; set; }

    /// <summary>Until when one send of that alert holds it.</summary>
    public DateTimeOffset? AlertClaimedUntil { get; set; }
}

/// <summary>
/// One acceptance a provider returned for a notice, or for a stop code asked from it (#284, ADR-ARCH-080), in
/// <c>identity.notice_sends</c>: an SMS of either counts in the day's volume; only a send of the notice itself sets
/// <see cref="NoticeRecord.SentAt"/>.
/// </summary>
internal sealed class NoticeSendRecord
{
    /// <summary>The send's UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>The notice the provider accepted, or whose stop code it accepted.</summary>
    public Guid NoticeId { get; set; }

    /// <summary>The channel, stored <c>sms</c> or <c>email</c>.</summary>
    public ContactKind Channel { get; set; }

    /// <summary>The provider's identifier of the message.</summary>
    public string ProviderMessageId { get; set; } = "";

    /// <summary>When the delivery port returned the acceptance.</summary>
    public DateTimeOffset AcceptedAt { get; set; }
}

/// <summary>The SMS sends of notices and of their stop codes accepted on one UTC day, in <c>identity.daily_notice_counts</c>.</summary>
internal sealed class DailyNoticeCountRecord
{
    /// <summary>The row's UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>The UTC day counted.</summary>
    public DateOnly Day { get; set; }

    /// <summary>The SMS sends accepted that day.</summary>
    public int SmsCount { get; set; }

    /// <summary>When the count first went above the threshold.</summary>
    public DateTimeOffset? ReachedAt { get; set; }

    /// <summary>The threshold the count went above at <see cref="ReachedAt"/>, which the alert names.</summary>
    public int? Threshold { get; set; }

    /// <summary>When the day's alert was sent.</summary>
    public DateTimeOffset? AlertedAt { get; set; }

    /// <summary>Until when one send of that alert holds it.</summary>
    public DateTimeOffset? ClaimedUntil { get; set; }
}

/// <summary>How long a notice is retried (ADR-ARCH-055 decision 6).</summary>
internal enum NoticeRetryRule
{
    /// <summary>For 24 hours after it was recorded, then given up and alerted.</summary>
    Day = 1,

    /// <summary>Until a provider accepts it or its recovery has ended.</summary>
    Recovery = 2,
}

/// <summary>
/// The secret of one send of a stop-link notice, in <c>identity.notice_stop_secrets</c>, as its SHA-256 only
/// (ADR-ARCH-077). Mapped so that the mapping test compares it with the script; written by
/// <see cref="NoticeStore"/>'s SQL only.
/// </summary>
internal sealed class NoticeStopSecretRecord
{
    /// <summary>The row's UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>The notice whose send carried the secret.</summary>
    public Guid NoticeId { get; set; }

    /// <summary>The SHA-256 of the secret as written in the link, 32 bytes, unique.</summary>
    public byte[] SecretSha256 { get; set; } = [];

    /// <summary>When the send was claimed and the secret drawn.</summary>
    public DateTimeOffset IssuedAt { get; set; }
}

/// <summary>
/// The stop page's tries of one notice, in <c>identity.notice_stops</c> (ADR-ARCH-049 decisions 3 and 4; #284). Mapped so
/// that the mapping test compares it with the script; written and read by <see cref="NoticeStopStore"/>'s SQL only.
/// </summary>
internal sealed class NoticeStopRecord
{
    /// <summary>The row's UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>The notice, unique: whatever the secret its page was opened with.</summary>
    public Guid NoticeId { get; set; }

    /// <summary>The stop codes sent, those a provider definitely refused excluded.</summary>
    public int CodesSent { get; set; }

    /// <summary>From when the next may be sent; null: at once.</summary>
    public DateTimeOffset? NextCodeAt { get; set; }

    /// <summary>The latest code's hash, never the code.</summary>
    public string? CodeHash { get; set; }

    /// <summary>When it was sent.</summary>
    public DateTimeOffset? CodeSentAt { get; set; }

    /// <summary>The wrong codes entered since.</summary>
    public int? CodeFailures { get; set; }

    /// <summary>The codes it replaced, oldest first, stored as one JSON array.</summary>
    public List<ReplacedCodeRecord> ReplacedCodes { get; set; } = [];

    /// <summary>The wrong factor codes since the last wait began.</summary>
    public int FactorFailures { get; set; }

    /// <summary>The end of the latest wait of the factor's path.</summary>
    public DateTimeOffset? FactorWaitsUntil { get; set; }
}
