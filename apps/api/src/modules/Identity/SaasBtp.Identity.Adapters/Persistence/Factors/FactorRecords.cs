namespace SaasBtp.Identity.Adapters.Persistence.Factors;

/// <summary>
/// The persistence adapter's record of an account's stronger factor, in <c>identity.factors</c> (contract.md §2,
/// "Stronger factor"; ADR-ARCH-048 decision 1): one an account at most.
/// </summary>
internal sealed class FactorRecord
{
    /// <summary>A UUIDv7, set when the factor is registered.</summary>
    public Guid Id { get; set; }

    /// <summary>The identifier of the account it belongs to: its Identity user's.</summary>
    public Guid AccountId { get; set; }

    /// <summary>When it was registered, at offset zero.</summary>
    public DateTimeOffset RegisteredAt { get; set; }
}

/// <summary>
/// One of a factor's codes, in <c>identity.factor_codes</c>: the salted hash Identity's password hasher made of
/// it, never the code (contract.md §6), and when a proof used it.
/// </summary>
internal sealed class FactorCodeRecord
{
    /// <summary>A UUIDv7, set when the code is stored.</summary>
    public Guid Id { get; set; }

    /// <summary>The factor it belongs to.</summary>
    public Guid FactorId { get; set; }

    /// <summary>Identity's version 3 hash of the code.</summary>
    public string Hash { get; set; } = string.Empty;

    /// <summary>When a proof used it; null while it is accepted.</summary>
    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>
/// A proof of the factor, in <c>identity.factor_proofs</c> (contract.md §2, "Factor proof"; ADR-ARCH-048 decision 6):
/// the session, the operation and its target it serves, when it was proved and when it was used.
/// </summary>
internal sealed class FactorProofRecord
{
    /// <summary>A UUIDv7, set when the factor is proved.</summary>
    public Guid Id { get; set; }

    /// <summary>The account whose factor was proved.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The session that proved it.</summary>
    public Guid SessionId { get; set; }

    /// <summary>The operation, as contract.md §3.2 names it.</summary>
    public string Operation { get; set; } = string.Empty;

    /// <summary>The normalized value of the operation's contact, or null.</summary>
    public string? Target { get; set; }

    /// <summary>When the factor was proved.</summary>
    public DateTimeOffset ProvedAt { get; set; }

    /// <summary>When the operation it served ran; null while unused.</summary>
    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>
/// A failed proof of the factor, in <c>identity.factor_failures</c> (contract.md §2, "Stronger factor"; ADR-ARCH-047
/// decision 3): the session that made it, the contact that session was signed in with, and the end of the contact
/// lock it started, if any.
/// </summary>
internal sealed class FactorFailureRecord
{
    /// <summary>A UUIDv7, set when the failure is counted.</summary>
    public Guid Id { get; set; }

    /// <summary>The account whose factor failed to be proved.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The session that made the attempt.</summary>
    public Guid SessionId { get; set; }

    /// <summary>The normalized value of the contact that session was signed in with.</summary>
    public string Contact { get; set; } = string.Empty;

    /// <summary>When it failed.</summary>
    public DateTimeOffset FailedAt { get; set; }

    /// <summary>The end of the contact lock this failure started; null when it started none.</summary>
    public DateTimeOffset? ContactLockedUntil { get; set; }
}
