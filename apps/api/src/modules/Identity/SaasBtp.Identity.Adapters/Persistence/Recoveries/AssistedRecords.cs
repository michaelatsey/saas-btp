using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Adapters.Persistence.Recoveries;

/// <summary>
/// An assisted request the console recorded with its code, in <c>identity.assisted_requests</c>, append-only (TSK-9; #286):
/// what the requester's page finds by the new contact and the instant its live code was sent.
/// </summary>
internal sealed class AssistedRequestRecord
{
    /// <summary>The row's UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>Who asks, as they name themselves.</summary>
    public string RequesterName { get; set; } = "";

    /// <summary>The kind of the former contact named.</summary>
    public ContactKind FormerContactKind { get; set; }

    /// <summary>The former contact as recorded.</summary>
    public string FormerContactValue { get; set; } = "";

    /// <summary>Its normalized value.</summary>
    public string FormerContactNormalizedValue { get; set; } = "";

    /// <summary>The kind of the new contact.</summary>
    public ContactKind NewContactKind { get; set; }

    /// <summary>The new contact as recorded, which the code was sent to.</summary>
    public string NewContactValue { get; set; } = "";

    /// <summary>Its normalized value.</summary>
    public string NewContactNormalizedValue { get; set; } = "";

    /// <summary>The operator's account.</summary>
    public Guid OperatorId { get; set; }

    /// <summary>The instant the code was sent, its challenge's, at offset zero.</summary>
    public DateTimeOffset RequestedAt { get; set; }
}

/// <summary>
/// A row of an assisted recovery's record (ADR-ARCH-050 decision 3), in <c>identity.assisted_recovery_records</c>,
/// append-only: the request's, written with the recovery, then its outcome's, written when it ends, which repeats the
/// request's row with the outcome and its date (#287).
/// </summary>
internal sealed class AssistedRecoveryRecord
{
    /// <summary>The entry of the row written at the request.</summary>
    public const string Requested = "requested";

    /// <summary>The entry of the outcome row of a recovery that took effect.</summary>
    public const string TookEffect = "took_effect";

    /// <summary>The entry of the outcome row of a recovery that did not take effect, or was deleted with its account.</summary>
    public const string DidNotTakeEffect = "did_not_take_effect";

    /// <summary>The entry of the outcome row of a recovery that was stopped.</summary>
    public const string Stopped = "stopped";

    /// <summary>The row's UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>The recovery.</summary>
    public Guid RecoveryId { get; set; }

    /// <summary>What the row records.</summary>
    public string Entry { get; set; } = "";

    /// <summary>Who asked, as they named themselves.</summary>
    public string RequesterName { get; set; } = "";

    /// <summary>The kind of the new contact.</summary>
    public ContactKind NewContactKind { get; set; }

    /// <summary>The new contact as recorded.</summary>
    public string NewContactValue { get; set; } = "";

    /// <summary>Its normalized value.</summary>
    public string NewContactNormalizedValue { get; set; } = "";

    /// <summary>The operator's account.</summary>
    public Guid OperatorId { get; set; }

    /// <summary>When it was recorded, at offset zero: the request's instant, or the outcome's date.</summary>
    public DateTimeOffset RecordedAt { get; set; }

    /// <summary>The means it would replace, as JSON: <c>contacts</c>, each with its kind and value, and <c>factor</c>.</summary>
    public string Replaces { get; set; } = "";
}

/// <summary>
/// The wait between two assisted requests for one new contact, in <c>identity.assisted_recovery_waits</c> (ADR-ARCH-056
/// decision 1). Mapped so that the mapping test compares it with the script; written and read by
/// <see cref="AssistedRequestStore"/>'s SQL only.
/// </summary>
internal sealed class AssistedRecoveryWaitRecord
{
    /// <summary>The row's UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>The new contact's normalized value, unique: the conflict target of the creating insert.</summary>
    public string NormalizedValue { get; set; } = "";

    /// <summary>Until when another request begins no recovery; null when the row was only held.</summary>
    public DateTimeOffset? WaitsUntil { get; set; }
}
