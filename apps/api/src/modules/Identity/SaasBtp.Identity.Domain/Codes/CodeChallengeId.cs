using MicroKit.Domain.Identifiers;

namespace SaasBtp.Identity.Domain.Codes;

/// <summary>
/// The identifier of a code challenge, a UUIDv7 (naming.md, "Aggregate identifiers"). A challenge is
/// also unique on its contact's normalized value (contract.md §2, one per normalized contact).
/// </summary>
/// <param name="Value">The UUID.</param>
public readonly record struct CodeChallengeId(Guid Value) : IEntityId
{
    /// <summary>A new identifier: a UUIDv7 whose timestamp is <paramref name="at"/>.</summary>
    /// <param name="at">The instant of the creation, read from the injected clock.</param>
    public static CodeChallengeId New(DateTimeOffset at) => new(Guid.CreateVersion7(at));
}
