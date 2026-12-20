using MicroKit.Domain.Aggregates;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Recoveries;

namespace SaasBtp.Identity.Adapters.Persistence.Recoveries;

/// <summary>
/// The row of a recovery in <c>identity.recoveries</c>: the domain's <see cref="Recovery"/> as stored, written only
/// by <see cref="RecoveryRepository"/>.
/// </summary>
/// <remarks>
/// The domain's recovery is not an EF Core entity: its contacts are built only by the contact reader. The record
/// carries MicroKit's aggregate version in its place, so it is marked <see cref="IAggregateRoot"/>, as the code
/// challenge's record is (sql.md, Optimistic concurrency).
/// </remarks>
internal sealed class RecoveryRecord : IAggregateRoot
{
    /// <summary>The recovery's UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>The account it recovers.</summary>
    public Guid AccountId { get; set; }

    /// <summary>Who asked it, stored as its token (<see cref="RecoveryKindConverter"/>).</summary>
    public RecoveryKind Kind { get; set; }

    /// <summary>Whether it removes the account's factor.</summary>
    public bool RemovesFactor { get; set; }

    /// <summary>The kind of the contact it adds, or null when it adds none.</summary>
    public ContactKind? AddedContactKind { get; set; }

    /// <summary>The contact it adds as recorded; null with <see cref="AddedContactKind"/>.</summary>
    public string? AddedContactValue { get; set; }

    /// <summary>Its normalized value; null with <see cref="AddedContactKind"/>.</summary>
    public string? AddedContactNormalizedValue { get; set; }

    /// <summary>The session that asked it; null for an assisted one.</summary>
    public Guid? RequesterSessionId { get; set; }

    /// <summary>The normalized value of the contact that session was signed in with; null with <see cref="RequesterSessionId"/>.</summary>
    public string? RequesterContactNormalizedValue { get; set; }

    /// <summary>When it was asked, at offset zero.</summary>
    public DateTimeOffset RequestedAt { get; set; }

    /// <summary>From when it may take effect, at offset zero.</summary>
    public DateTimeOffset DueAt { get; set; }

    /// <summary>How it ended, as the script's token, or null while it is pending. Its effect sets it (#282), or its stop or cancellation (#283).</summary>
    public string? Outcome { get; set; }

    /// <summary>When it ended; null while it is pending.</summary>
    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>Audit: when it was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Audit: who created it.</summary>
    public string CreatedBy { get; set; } = "";

    /// <summary>Audit: when it last changed, or null.</summary>
    public DateTimeOffset? UpdatedAt { get; set; }

    /// <summary>Audit: who last changed it, or null.</summary>
    public string? UpdatedBy { get; set; }

    /// <summary>The contacts it removes.</summary>
    public List<RecoveryRemovalRecord> Removals { get; } = [];
}

/// <summary>A contact a recovery removes, in <c>identity.recovery_removals</c>, as the account held it at the request.</summary>
internal sealed class RecoveryRemovalRecord
{
    /// <summary>The row's UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>The recovery that removes it.</summary>
    public Guid RecoveryId { get; set; }

    /// <summary>The contact's kind.</summary>
    public ContactKind Kind { get; set; }

    /// <summary>The contact as recorded.</summary>
    public string Value { get; set; } = "";

    /// <summary>Its normalized value.</summary>
    public string NormalizedValue { get; set; } = "";
}

/// <summary>
/// The wait between the self-service requests made through one contact, in <c>identity.recovery_waits</c>
/// (ADR-ARCH-056 decision 1). Mapped so that the mapping test compares it with the script; written and read by
/// <see cref="RecoveryRepository"/>'s SQL only.
/// </summary>
internal sealed class RecoveryWaitRecord
{
    /// <summary>The row's UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>The contact's normalized value, unique: the conflict target of the creating insert.</summary>
    public string NormalizedValue { get; set; } = "";

    /// <summary>The requests stopped or cancelled in a row.</summary>
    public int Stops { get; set; }

    /// <summary>Until when the next request is refused; null without a stop.</summary>
    public DateTimeOffset? WaitsUntil { get; set; }

    /// <summary>When the last one was stopped or cancelled; null without a stop.</summary>
    public DateTimeOffset? LastEndedAt { get; set; }
}
