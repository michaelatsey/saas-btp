namespace SaasBtp.Identity.Features.Contacts.RequestCode;

/// <summary>
/// The body of <c>POST /api/v1/me/codes</c> as the OpenAPI document describes it (contract.md §3.2). The
/// endpoint reads <see cref="ReceivedRequestContactCodeRequest"/>.
/// </summary>
/// <param name="Contact">A mobile phone number of the destination list, or an e-mail address, as written.</param>
/// <param name="TurnstileToken">
/// The Turnstile widget's token, for a contact the account does not hold (ADR-ARCH-055 decision 1); not read
/// for a contact it holds (ADR-ARCH-057 decision 7): optional, so that a request for a held contact may omit it.
/// </param>
internal sealed record RequestContactCodeRequest(string Contact, string? TurnstileToken = null);

/// <summary>The body as received: a missing <c>contact</c> is answered 422, a missing token read as none.</summary>
/// <param name="Contact">The contact as written, or null.</param>
/// <param name="TurnstileToken">The token, or null.</param>
internal sealed record ReceivedRequestContactCodeRequest(string? Contact, string? TurnstileToken);
