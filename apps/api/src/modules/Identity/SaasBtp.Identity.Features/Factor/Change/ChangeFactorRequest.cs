using SaasBtp.Identity.Features.Contacts.AddContact;

namespace SaasBtp.Identity.Features.Factor.Change;

/// <summary>
/// The optional body of <c>PUT</c> and <c>DELETE /api/v1/me/factor</c> as the OpenAPI document describes it (contract.md
/// §3.2: "a factor proof, or <c>codes</c> for every contact"). The endpoints read <see cref="ReceivedChangeFactorRequest"/>.
/// </summary>
/// <param name="Codes">
/// One pair for every contact of the account: the contact and the code sent to it. Without it, or without a body, a
/// factor proof of the session for <c>replaceFactor</c> or <c>removeFactor</c> (<c>POST /api/v1/me/factor/proofs</c>)
/// proves the change, and without either nothing changes.
/// </param>
internal sealed record ChangeFactorRequest(IReadOnlyList<ContactCode>? Codes = null);

/// <summary>The body as received: a missing pair, contact or code is a malformed field, 422.</summary>
/// <param name="Codes">The pairs, or null: the change is then proved by a factor proof.</param>
internal sealed record ReceivedChangeFactorRequest(IReadOnlyList<ReceivedContactCode?>? Codes);

/// <summary>The body of the replacement's 200: the ten new codes, shown once and never again (ADR-ARCH-048 decision 1).</summary>
/// <param name="Codes">The ten codes of 12 digits.</param>
internal sealed record ReplaceFactorResponse(IReadOnlyList<string> Codes);
