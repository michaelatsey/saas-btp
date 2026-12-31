namespace SaasBtp.Site.Domain.Workspaces;

/// <summary>
/// The identifier of a workspace, a record of Access: this module holds the identifier alone, without a
/// foreign key (ADR-ARCH-033 decision 1). Not an identifier of this domain.
/// </summary>
/// <param name="Value">The UUID.</param>
public readonly record struct WorkspaceId(Guid Value);
