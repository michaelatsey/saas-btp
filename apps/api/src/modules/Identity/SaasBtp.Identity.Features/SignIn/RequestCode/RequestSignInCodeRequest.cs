namespace SaasBtp.Identity.Features.SignIn.RequestCode;

/// <summary>
/// The body of <c>POST /api/v1/sign-in/codes</c> as the OpenAPI document describes it (contract.md
/// §3.1): both properties required, never null. The endpoint reads <see cref="ReceivedRequestSignInCodeRequest"/>.
/// </summary>
/// <param name="Contact">A mobile phone number of the destination list, or an e-mail address, as written.</param>
/// <param name="TurnstileToken">The Turnstile widget's token (ADR-ARCH-055 decision 1).</param>
internal sealed record RequestSignInCodeRequest(string Contact, string TurnstileToken);

/// <summary>
/// The body as received: each property may be missing, so that a missing <c>contact</c> is answered 422
/// and a missing <c>turnstileToken</c> 403, as an unusable contact and a refused token are.
/// </summary>
/// <param name="Contact">The contact as written, or null.</param>
/// <param name="TurnstileToken">The token, or null.</param>
internal sealed record ReceivedRequestSignInCodeRequest(string? Contact, string? TurnstileToken);
