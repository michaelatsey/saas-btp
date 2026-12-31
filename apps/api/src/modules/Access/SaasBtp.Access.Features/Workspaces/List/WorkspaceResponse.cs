using System.Text.Json.Serialization;

namespace SaasBtp.Access.Features.Workspaces.List;

/// <summary>
/// A workspace the caller can enter, as <c>GET /api/v1/workspaces</c> lists it (contract.md BP-001 §2, BP-006 §2).
/// </summary>
/// <param name="Id">Its identifier.</param>
/// <param name="Name">Its name.</param>
/// <param name="OrganizationId">The identifier of its organization.</param>
/// <param name="Permissions">The tokens of what the caller may do there; left out when they could not be read.</param>
/// <param name="CreatedAt">The instant at which it was created, in UTC.</param>
internal sealed record WorkspaceResponse(
    Guid Id,
    string Name,
    Guid OrganizationId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Permissions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? CreatedAt = null);
