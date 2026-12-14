namespace SaasBtp.Identity.Features.Contacts.AddContact;

/// <summary>
/// The body of <c>POST /api/v1/me/contacts</c> as the OpenAPI document describes it (contract.md §3.2: "Codes
/// in a body are <c>{ "contact", "code" }</c> pairs"). The endpoint reads <see cref="ReceivedAddContactRequest"/>.
/// </summary>
/// <param name="Code">The new contact and the code sent to it.</param>
internal sealed record AddContactRequest(ContactCode Code);

/// <summary>A contact and the code sent to it.</summary>
/// <param name="Contact">The contact as written.</param>
/// <param name="Code">The 8-digit code.</param>
internal sealed record ContactCode(string Contact, string Code);

/// <summary>The body as received: a missing pair, contact or code is the wrong code, 422.</summary>
/// <param name="Code">The pair, or null.</param>
internal sealed record ReceivedAddContactRequest(ReceivedContactCode? Code);

/// <summary>A pair as received.</summary>
/// <param name="Contact">The contact, or null.</param>
/// <param name="Code">The code, or null.</param>
internal sealed record ReceivedContactCode(string? Contact, string? Code);
