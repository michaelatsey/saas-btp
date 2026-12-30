namespace SaasBtp.Access.Domain.Permissions;

/// <summary>What a permission is asked of: a workspace or the whole organization, never both (ADR-ARCH-095 section 1).</summary>
public enum PermissionLevel
{
    /// <summary>Asked of one workspace, which the person must have a current access to (INV-ACCESS-14).</summary>
    Workspace = 0,

    /// <summary>Asked of the whole organization.</summary>
    Organization = 1,
}
