namespace SaasBtp.Identity.Adapters.Persistence.TurnstileTokens;

/// <summary>
/// An accepted Turnstile token, in <c>identity.turnstile_tokens</c>: its hash, never the token, and the
/// 300 seconds it is kept (contract.md §2, ADR-ARCH-055 decision 1). Mapped so that the mapping test
/// compares it with the script; written by <see cref="TurnstileTokenStore"/>'s SQL only.
/// </summary>
internal sealed class TurnstileTokenRecord
{
    /// <summary>The SHA-256 of the token's UTF-8 bytes, 32 bytes.</summary>
    public byte[] TokenHash { get; set; } = [];

    /// <summary>When the identity host accepted it, at whole microseconds.</summary>
    public DateTimeOffset AcceptedAt { get; set; }

    /// <summary>Its acceptance plus 300 seconds: from then on the row counts for nothing.</summary>
    public DateTimeOffset ExpiresAt { get; set; }
}
