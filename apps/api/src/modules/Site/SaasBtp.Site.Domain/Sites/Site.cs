using MicroKit.Domain.Aggregates;
using MicroKit.Domain.ValueObjects.Common;
using SaasBtp.Site.Domain.People;
using SaasBtp.Site.Domain.Workspaces;

namespace SaasBtp.Site.Domain.Sites;

/// <summary>
/// A place of work that a company follows on the platform, known by its name (docs/domain/site.md). It
/// belongs to one workspace for its whole life (INV-SITE-01), and keeps who created it and when
/// (INV-SITE-03): the domain offers no operation that changes any of it.
/// </summary>
public sealed class Site : AuditableAggregateRoot<SiteId>
{
    // EF Core reads a site back through this constructor, so it checks nothing that a stored row was
    // already checked for.
    private Site(SiteId id, WorkspaceId workspaceId, SiteName name, SiteState state, DateTimeOffset createdAt, Actor createdBy)
        : base(id, createdAt, createdBy)
    {
        WorkspaceId = workspaceId;
        Name = name;
        State = state;
    }

    /// <summary>The workspace the site belongs to (INV-SITE-01).</summary>
    public WorkspaceId WorkspaceId { get; private init; }

    /// <summary>The name of the site (BP006-R4).</summary>
    public SiteName Name { get; private init; }

    /// <summary>Where the works stand: <see cref="SiteState.InProgress"/> from the creation on (INV-SITE-02).</summary>
    public SiteState State { get; private init; }

    /// <summary>Creates a site, in progress, at the instant <paramref name="clock"/> gives (INV-SITE-02, INV-SITE-03).</summary>
    /// <param name="reference">The reference of the creation, a UUIDv7, which identifies the site.</param>
    /// <param name="workspaceId">The workspace it belongs to.</param>
    /// <param name="name">Its name.</param>
    /// <param name="creator">The signed-in person whose request creates it.</param>
    /// <param name="clock">The clock of the server.</param>
    /// <returns>The site.</returns>
    /// <exception cref="ArgumentException">A reference that is not a UUIDv7, or a default workspace or person.</exception>
    public static Site Create(SiteId reference, WorkspaceId workspaceId, SiteName name, UserId creator, TimeProvider clock)
    {
        if (!SiteId.IsVersion7(reference.Value))
            throw new ArgumentException("The reference must be a UUIDv7 (naming.md, \"Aggregate identifiers\").", nameof(reference));

        Identifier.Require(workspaceId.Value, nameof(workspaceId));
        Identifier.Require(creator.Value, nameof(creator));
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(clock);

        return new Site(reference, workspaceId, name, SiteState.InProgress, clock.GetUtcNow(), new Actor(creator.Value.ToString()));
    }
}
