namespace SaasBtp.Access.Domain.Permissions;

/// <summary>
/// The acts that a person may be allowed (docs/domain/access.md; ADR-ARCH-095 section 1), a closed set: an act enters it with
/// the process that needs it. Which role allows what is data, never code.
/// </summary>
public enum PermissionKind
{
    /// <summary>Create a site in a workspace (BP-006).</summary>
    CreateSite = 0,
}
