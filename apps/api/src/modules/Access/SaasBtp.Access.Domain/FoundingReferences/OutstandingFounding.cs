using SaasBtp.Access.Domain.Organizations;
using SaasBtp.Access.Domain.Profiles;

namespace SaasBtp.Access.Domain.FoundingReferences;

/// <summary>
/// Which reference an account founds with (BP001-R8, contract.md §2): the one of its outstanding founding, a new one being
/// recorded only when the account has none that can serve. With no infrastructure: what it is given is what the account's
/// unit of work read.
/// </summary>
public static class OutstandingFounding
{
    /// <summary>
    /// The reference <paramref name="user"/> founds with. Without <paramref name="follows"/>: their reference of the highest
    /// rank, or <paramref name="proposed"/> at rank 1 when they have none. With it: the reference of the rank just after
    /// it; when there is none, <paramref name="proposed"/> at that rank if they own the organization under
    /// <paramref name="follows"/>, and otherwise <paramref name="follows"/> itself, whose founding is still outstanding.
    /// </summary>
    /// <param name="user">The person.</param>
    /// <param name="recorded">Every reference given to them.</param>
    /// <param name="owned">The organizations they currently own, at least those under one of these references or the proposal.</param>
    /// <param name="proposed">The reference to record if one is needed: a UUIDv7, refused otherwise.</param>
    /// <param name="follows">The reference the answered one comes after, or null.</param>
    /// <param name="clock">The injected clock.</param>
    /// <returns>The reference, or null when <paramref name="follows"/> is not one of theirs.</returns>
    public static GivenReference? Give(
        UserId user,
        IReadOnlyCollection<FoundingReference> recorded,
        IReadOnlyCollection<Organization> owned,
        OrganizationId proposed,
        OrganizationId? follows,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        ArgumentNullException.ThrowIfNull(owned);
        ArgumentNullException.ThrowIfNull(clock);

        if (follows is not { } followed)
        {
            return recorded.MaxBy(reference => reference.Rank) is { } highest
                ? Answer(highest, isNew: false, recorded, owned)
                : Answer(FoundingReference.Give(proposed, user, FoundingReference.FirstRank, clock), isNew: true, recorded, owned);
        }

        if (recorded.SingleOrDefault(reference => reference.Id == followed) is not { } previous)
        {
            return null;
        }

        var nextRank = previous.Rank + 1;
        if (AtRank(nextRank, recorded, owned) is { } next)
        {
            return next;
        }

        return owned.Any(organization => organization.Id == previous.Id)
            ? Answer(FoundingReference.Give(proposed, user, nextRank, clock), isNew: true, recorded, owned)
            : Answer(previous, isNew: false, recorded, owned);
    }

    /// <summary>
    /// The reference already recorded at <paramref name="rank"/>, whatever came after it: what a call answers when another
    /// one recorded that rank first (contract.md §4).
    /// </summary>
    /// <param name="rank">The rank.</param>
    /// <param name="recorded">Every reference given to the account.</param>
    /// <param name="owned">The organizations the account currently owns, at least those under one of these references.</param>
    /// <returns>The reference, or null when none has that rank.</returns>
    public static GivenReference? AtRank(
        int rank, IReadOnlyCollection<FoundingReference> recorded, IReadOnlyCollection<Organization> owned)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        ArgumentNullException.ThrowIfNull(owned);

        return recorded.SingleOrDefault(reference => reference.Rank == rank) is { } found
            ? Answer(found, isNew: false, recorded, owned)
            : null;
    }

    /// <summary>
    /// The reference to record after <paramref name="inUse"/>, under which someone else's organization exists (contract.md §3):
    /// <paramref name="replacement"/> at the rank just after it, unless that rank exists.
    /// </summary>
    /// <param name="user">The person.</param>
    /// <param name="recorded">Every reference given to them.</param>
    /// <param name="inUse">The reference in use, one of theirs.</param>
    /// <param name="replacement">The reference to record: a UUIDv7, refused otherwise.</param>
    /// <param name="clock">The injected clock.</param>
    /// <returns>The reference to record, or null when the next rank already has one.</returns>
    /// <exception cref="ArgumentException"><paramref name="inUse"/> is not one of theirs, or the replacement is not a UUIDv7.</exception>
    public static FoundingReference? GiveNext(
        UserId user, IReadOnlyCollection<FoundingReference> recorded, OrganizationId inUse, OrganizationId replacement, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        ArgumentNullException.ThrowIfNull(clock);

        var previous = recorded.SingleOrDefault(reference => reference.Id == inUse)
            ?? throw new ArgumentException("The reference in use must be one of the account's.", nameof(inUse));

        var nextRank = previous.Rank + 1;
        return recorded.Any(reference => reference.Rank == nextRank)
            ? null
            : FoundingReference.Give(replacement, user, nextRank, clock);
    }

    private static GivenReference Answer(
        FoundingReference reference, bool isNew, IReadOnlyCollection<FoundingReference> recorded, IReadOnlyCollection<Organization> owned) =>
        new(
            reference,
            isNew,
            owned.SingleOrDefault(organization => organization.Id == reference.Id),
            [
                .. recorded
                    .Where(earlier => earlier.Rank < reference.Rank)
                    .OrderByDescending(earlier => earlier.Rank)
                    .Join(owned, earlier => earlier.Id, organization => organization.Id, (_, organization) => organization),
            ]);
}

/// <summary>The reference an account founds with, and the companies that already came of its references.</summary>
public sealed class GivenReference
{
    internal GivenReference(
        FoundingReference reference, bool isNew, Organization? organization, IReadOnlyList<Organization> previousOrganizations)
    {
        Reference = reference;
        IsNew = isNew;
        Organization = organization;
        PreviousOrganizations = previousOrganizations;
    }

    /// <summary>The reference.</summary>
    public FoundingReference Reference { get; }

    /// <summary>Whether it is still to be recorded.</summary>
    public bool IsNew { get; }

    /// <summary>The organization the account currently owns under it, or null.</summary>
    public Organization? Organization { get; }

    /// <summary>The organizations the account currently owns under its earlier references, the latest rank first.</summary>
    public IReadOnlyList<Organization> PreviousOrganizations { get; }
}
