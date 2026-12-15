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
