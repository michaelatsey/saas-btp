namespace SaasBtp.Identity.Features.Contacts.RemoveContact;

/// <summary>
/// The body of <c>POST /api/v1/me/contacts/removals</c> as the OpenAPI document describes it (contract.md §3.2,
/// "Remove a contact": "<c>contact</c>; its <c>code</c>, or a factor proof"): the pair itself. The endpoint reads
/// <see cref="ReceivedRemoveContactRequest"/>.
/// </summary>
/// <param name="Contact">The contact to remove, as written.</param>
/// <param name="Code">
/// The 8-digit code sent to it; without it, a factor proof of the session for <c>removeContact</c> and this contact
/// (<c>POST /api/v1/me/factor/proofs</c>) proves the removal, and without either nothing is removed.
/// </param>
internal sealed record RemoveContactRequest(string Contact, string? Code = null);

/// <summary>The body as received.</summary>
/// <param name="Contact">The contact, or null.</param>
/// <param name="Code">The code, or null.</param>
internal sealed record ReceivedRemoveContactRequest(string? Contact, string? Code);
