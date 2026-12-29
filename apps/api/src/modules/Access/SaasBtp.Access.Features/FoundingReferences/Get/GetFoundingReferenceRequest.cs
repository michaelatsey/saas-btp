namespace SaasBtp.Access.Features.FoundingReferences.Get;

/// <summary>
/// The body of <c>POST /api/v1/founding-references</c> as the contract states it (contract.md §2): the type the OpenAPI
/// document describes. Properties it does not define are ignored.
/// </summary>
/// <remarks>The endpoint reads a body as <see cref="ReceivedGetFoundingReferenceRequest"/>, so that an absent <c>proposedId</c> gets its answer.</remarks>
/// <param name="ProposedId">A new UUIDv7 for each call, recorded only when the caller has no reference that can serve.</param>
/// <param name="Follows">A reference of the caller, to get the one that comes after it.</param>
internal sealed record GetFoundingReferenceRequest(Guid ProposedId, Guid? Follows = null);

/// <summary>A body of <c>POST /api/v1/founding-references</c> as it is received, <c>proposedId</c> possibly absent or null.</summary>
/// <param name="ProposedId">The proposed reference, when present.</param>
/// <param name="Follows">The reference to follow, when present.</param>
internal sealed record ReceivedGetFoundingReferenceRequest(Guid? ProposedId, Guid? Follows);
