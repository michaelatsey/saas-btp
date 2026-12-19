namespace SaasBtp.Identity.Features.SignIn.StopRecovery;

/// <summary>The body of <c>POST /api/v1/sign-in/stops</c> (contract.md §3.1), as the OpenAPI document describes it.</summary>
/// <param name="Contact">The suspended contact, a mobile phone number or an e-mail address.</param>
/// <param name="Code">The code sent to it to sign in.</param>
internal sealed record StopRecoveryRequest(string Contact, string Code);

/// <summary>The same body as received: each property may be missing.</summary>
internal sealed record ReceivedStopRecoveryRequest(string? Contact, string? Code);
