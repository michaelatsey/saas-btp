using MicroKit.Domain.Identifiers;

namespace SaasBtp.Identity.Domain.Accounts;

/// <summary>
/// The identifier of an account, a UUIDv7 (naming.md, "Aggregate identifiers"): the <c>sub</c> of
/// the account's tokens (ADR-ARCH-042 decision 2).
/// </summary>
/// <param name="Value">The UUID.</param>
public readonly record struct AccountId(Guid Value) : IEntityId
{
    /// <summary>A new identifier: a UUIDv7 whose timestamp is <paramref name="at"/>.</summary>
    /// <param name="at">The instant of the creation, read from the injected clock.</param>
    public static AccountId New(DateTimeOffset at) => new(Guid.CreateVersion7(at));
}
