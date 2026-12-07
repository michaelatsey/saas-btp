using MicroKit.Domain.Aggregates;

namespace SaasBtp.Identity.Adapters.Persistence.CodeChallenges;

/// <summary>
/// The row of a code challenge in <c>identity.code_challenges</c>: the domain's
/// <see cref="Domain.Codes.CodeChallenge"/> as stored, written only by <see cref="CodeChallengeRepository"/>.
/// </summary>
/// <remarks>
/// The domain's challenge is not an EF Core entity: its contact is built only by the contact reader, and
/// the row stores the contact's normalized value alone. The record is the table's one EF Core type and
/// no library writes the row, so it carries MicroKit's aggregate version in the challenge's place: it
/// is marked <see cref="IAggregateRoot"/>, MicroKit's convention gives it the shadow concurrency token,
/// and every save that changes it bumps the version (sql.md, Optimistic concurrency).
/// </remarks>
internal sealed class CodeChallengeRecord : IAggregateRoot
{
    /// <summary>The challenge's UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>The contact's normalized value, unique: the row's lookup and the creating insert's conflict target.</summary>
    public string NormalizedValue { get; set; } = string.Empty;

    /// <summary>The live code's hash, or null when no code was sent.</summary>
    public string? LiveHash { get; set; }

    /// <summary>When the live code was sent, at offset zero; null with <see cref="LiveHash"/>.</summary>
    public DateTimeOffset? LiveSentAt { get; set; }

    /// <summary>Whether the live code was used; null with <see cref="LiveHash"/>.</summary>
    public bool? LiveUsed { get; set; }

    /// <summary>The replaced codes, oldest first, stored as one JSON array.</summary>
    public List<ReplacedCodeRecord> ReplacedCodes { get; set; } = [];

    /// <summary>The consecutive wrong codes.</summary>
    public int ConsecutiveFailures { get; set; }

    /// <summary>The end of the latest lock, at offset zero, or null.</summary>
    public DateTimeOffset? LockedUntil { get; set; }
}

/// <summary>A replaced code as stored: its hash and when it was sent, never the code.</summary>
internal sealed class ReplacedCodeRecord
{
    /// <summary>The code's hash.</summary>
    public string Hash { get; set; } = string.Empty;

    /// <summary>When it was sent, at offset zero.</summary>
    public DateTimeOffset SentAt { get; set; }
}
