namespace SaasBtp.Access.Domain.Permissions;

/// <summary>
/// The one list of the permissions, each with its token and its level (ADR-ARCH-095 section 1). The check of
/// <c>access.role_permissions</c> repeats it.
/// </summary>
public static class PermissionList
{
    /// <summary>Every permission of the product.</summary>
    public static IReadOnlyList<PermissionKind> All { get; } = [PermissionKind.CreateSite];

    /// <summary>The token that names a permission, the same in the database and on the wire (<c>naming.md</c>, Enum value style).</summary>
    /// <param name="permission">The permission.</param>
    /// <returns>Its token.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The permission is not listed.</exception>
    public static string TokenOf(PermissionKind permission) => permission switch
    {
        PermissionKind.CreateSite => "create_site",
        _ => throw NotListed(permission),
    };

    /// <summary>What a permission is asked of.</summary>
    /// <param name="permission">The permission.</param>
    /// <returns>Its one level.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The permission is not listed.</exception>
    public static PermissionLevel LevelOf(PermissionKind permission) => permission switch
    {
        PermissionKind.CreateSite => PermissionLevel.Workspace,
        _ => throw NotListed(permission),
    };

    private static ArgumentOutOfRangeException NotListed(PermissionKind permission) =>
        new(nameof(permission), permission, "This permission has no token and no level.");
}
