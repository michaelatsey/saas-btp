using SaasBtp.Access.Domain.FoundingReferences;
using SaasBtp.Access.Features.Organizations;

namespace SaasBtp.Access.Features.FoundingReferences;

/// <summary>The reference the caller founds with, and the companies that already came of their references (contract.md §2).</summary>
/// <param name="Id">The reference, the `organizationId` of the founding to send.</param>
/// <param name="Organization">The organization the caller currently owns under it, or null.</param>
/// <param name="PreviousOrganizations">Those the caller currently owns under their earlier references, the latest first.</param>
internal sealed record FoundingReferenceResponse(
    Guid Id, OrganizationResponse? Organization, IReadOnlyList<OrganizationResponse> PreviousOrganizations)
{
    /// <summary>The representation of <paramref name="given"/>.</summary>
    public static FoundingReferenceResponse Of(GivenReference given) => new(
        given.Reference.Id.Value,
        given.Organization is null ? null : OrganizationResponse.Of(given.Organization),
        [.. given.PreviousOrganizations.Select(OrganizationResponse.Of)]);
}
