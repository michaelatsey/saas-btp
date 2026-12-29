using MicroKit.Domain.Aggregates;
using MicroKit.Domain.ValueObjects.Common;
using SaasBtp.Access.Domain.Organizations;
using SaasBtp.Access.Domain.Profiles;

namespace SaasBtp.Access.Domain.FoundingReferences;

/// <summary>
/// A reference the platform gave an account to found a company with, the identifier of the organization to found
/// (contract.md §1, BP001-R8). It holds no name and no state, gives no right, and never changes: whether a company came of
/// it is read from the organization under it. Only <see cref="OutstandingFounding"/> records one.
/// </summary>
public sealed class FoundingReference : AuditableAggregateRoot<OrganizationId>
{
    /// <summary>The rank of an account's first reference.</summary>
    public const int FirstRank = 1;

    private FoundingReference(OrganizationId id, UserId userId, int rank, DateTimeOffset createdAt, Actor createdBy)
        : base(id, createdAt, createdBy)
    {
        Identifier.Require(userId.Value, nameof(userId));
        ArgumentOutOfRangeException.ThrowIfLessThan(rank, FirstRank);

        UserId = userId;
        Rank = rank;
    }

    /// <summary>
    /// The account it was given to, by the identity provider's identifier: the person may have no profile before their
    /// first founding.
    /// </summary>
    public UserId UserId { get; private init; }

    /// <summary>Its place among the account's references, from <see cref="FirstRank"/>.</summary>
    public int Rank { get; private init; }

    /// <summary>Gives <paramref name="reference"/> to <paramref name="user"/> at <paramref name="rank"/>.</summary>
    /// <exception cref="ArgumentException">A reference that is not a UUIDv7, or a default person.</exception>
    internal static FoundingReference Give(OrganizationId reference, UserId user, int rank, TimeProvider clock)
    {
        if (!OrganizationId.IsVersion7(reference.Value))
            throw new ArgumentException(
                "The reference must be a UUIDv7 (naming.md, \"Aggregate identifiers\"); build it with OrganizationId.TryCreate.",
                nameof(reference));

        return new FoundingReference(reference, user, rank, clock.GetUtcNow(), new Actor(user.Value.ToString()));
    }
}
