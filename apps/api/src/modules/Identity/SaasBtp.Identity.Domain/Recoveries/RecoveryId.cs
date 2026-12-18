using MicroKit.Domain.Identifiers;

namespace SaasBtp.Identity.Domain.Recoveries;

/// <summary>The identifier of a recovery: a strongly typed UUIDv7 on MicroKit's <see cref="IEntityId"/> (naming.md, "Aggregate identifiers").</summary>
/// <param name="Value">The recovery's UUID.</param>
public readonly record struct RecoveryId(Guid Value) : IEntityId
{
    /// <summary>A new identifier, its timestamp <paramref name="at"/>.</summary>
    public static RecoveryId New(DateTimeOffset at) => new(Guid.CreateVersion7(at));
}
