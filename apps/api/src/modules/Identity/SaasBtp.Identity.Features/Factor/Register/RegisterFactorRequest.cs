using SaasBtp.Identity.Features.Contacts.AddContact;

namespace SaasBtp.Identity.Features.Factor.Register;

/// <summary>
/// The body of <c>POST /api/v1/me/factor</c> as the OpenAPI document describes it (contract.md §3.2: "codes: one
/// for every contact of the account", each a <c>{ "contact", "code" }</c> pair). The endpoint reads
/// <see cref="ReceivedRegisterFactorRequest"/>.
/// </summary>
/// <param name="Codes">One pair for every contact of the account: the contact and the code sent to it.</param>
internal sealed record RegisterFactorRequest(IReadOnlyList<ContactCode> Codes);

/// <summary>The body as received: a missing pair, contact or code is a malformed field, 422.</summary>
/// <param name="Codes">The pairs, or null: no pair proves no contact.</param>
internal sealed record ReceivedRegisterFactorRequest(IReadOnlyList<ReceivedContactCode?>? Codes);

/// <summary>The body of the 201: the ten codes, shown once and never again (ADR-ARCH-048 decision 1).</summary>
/// <param name="Codes">The ten codes of 12 digits.</param>
internal sealed record RegisterFactorResponse(IReadOnlyList<string> Codes);
