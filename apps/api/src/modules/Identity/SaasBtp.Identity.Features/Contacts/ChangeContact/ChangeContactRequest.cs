using SaasBtp.Identity.Features.Contacts.AddContact;

namespace SaasBtp.Identity.Features.Contacts.ChangeContact;

/// <summary>
/// The body of <c>POST /api/v1/me/contacts/changes</c> as the OpenAPI document describes it (contract.md §3.2,
/// "Change a contact": "<c>former</c>: the contact removed, and its code unless a proof is given; <c>new</c>: the
/// new contact's code"). The endpoint reads <see cref="ReceivedChangeContactRequest"/>.
/// </summary>
/// <param name="Former">The contact removed and the code sent to it.</param>
/// <param name="New">The new contact and the code sent to it.</param>
internal sealed record ChangeContactRequest(FormerContact Former, ContactCode New);

/// <summary>The contact removed and its code.</summary>
/// <param name="Contact">The contact as written.</param>
/// <param name="Code">
/// The 8-digit code sent to it; without it, an account with a stronger factor proves the change with a
/// <c>changeContact</c> proof whose target is the new contact, and an account without one changes nothing.
/// </param>
internal sealed record FormerContact(string Contact, string? Code = null);

/// <summary>The body as received.</summary>
/// <param name="Former">The pair of the contact removed, or null.</param>
/// <param name="New">The pair of the new contact, or null.</param>
internal sealed record ReceivedChangeContactRequest(ReceivedContactCode? Former, ReceivedContactCode? New);
