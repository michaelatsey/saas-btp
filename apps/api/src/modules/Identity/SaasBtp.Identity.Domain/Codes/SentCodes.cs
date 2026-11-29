namespace SaasBtp.Identity.Domain.Codes;

/// <summary>The code a contact may use now, or used last (contract.md §2).</summary>
/// <param name="Hash">The code's hash, made by Identity's hasher (ADR-ARCH-042 decision 2); never the code.</param>
/// <param name="SentAt">When it was sent.</param>
/// <param name="Used">Whether the operation it performed used it (contract.md §3.1).</param>
public sealed record LiveCode(string Hash, DateTimeOffset SentAt, bool Used)
{
    /// <summary>When it expires: <see cref="CodeChallenge.Lifetime"/> after its sending (ADR-ARCH-046 decision 2).</summary>
    public DateTimeOffset ExpiresAt => SentAt + CodeChallenge.Lifetime;
}

/// <summary>
/// A code a newer one replaced, kept while its sending counts for the hourly limit, so that it is
/// answered as expired rather than wrong (contract.md §2, §3.1; ADR-ARCH-057 decision 6).
/// </summary>
/// <param name="Hash">The code's hash; never the code.</param>
/// <param name="SentAt">When it was sent.</param>
public sealed record ReplacedCode(string Hash, DateTimeOffset SentAt);
