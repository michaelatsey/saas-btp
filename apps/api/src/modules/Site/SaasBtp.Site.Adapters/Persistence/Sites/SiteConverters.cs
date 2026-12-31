using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using SaasBtp.Site.Domain.Sites;
using SaasBtp.Site.Domain.Workspaces;

namespace SaasBtp.Site.Adapters.Persistence.Sites;

/// <summary>Stores a <see cref="SiteId"/> as its UUID.</summary>
internal sealed class SiteIdConverter() : ValueConverter<SiteId, Guid>(id => id.Value, value => new SiteId(value));

/// <summary>Stores a <see cref="WorkspaceId"/> as its UUID.</summary>
internal sealed class WorkspaceIdConverter() : ValueConverter<WorkspaceId, Guid>(id => id.Value, value => new WorkspaceId(value));

/// <summary>
/// Stores a <see cref="SiteName"/> as the measured name; reads it back through <see cref="SiteName.Create"/>,
/// the one way to build one.
/// </summary>
internal sealed class SiteNameConverter() : ValueConverter<SiteName, string>(name => name.Value, value => StoredSite.Name(value));

/// <summary>
/// Stores a <see cref="SiteState"/> as the token the table's check admits, <c>in_progress</c>
/// (<c>naming.md</c>, Enum value style).
/// </summary>
internal sealed class SiteStateConverter()
    : ValueConverter<SiteState, string>(state => StoredSite.Token(state), token => StoredSite.State(token));

/// <summary>Reads back what the API wrote of a site.</summary>
internal static class StoredSite
{
    public static SiteName Name(string stored)
    {
        var name = SiteName.Create(stored);
        return name.IsSuccess
            ? name.Value
            : throw new InvalidOperationException($"A stored site name is not valid ({name.Error.Code}): correct the row.");
    }

    public static string Token(SiteState state) => state switch
    {
        SiteState.InProgress => "in_progress",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "A site state has no token."),
    };

    public static SiteState State(string token) => token switch
    {
        "in_progress" => SiteState.InProgress,
        _ => throw new InvalidOperationException($"A stored site state, '{token}', is not a token of SiteState."),
    };
}
