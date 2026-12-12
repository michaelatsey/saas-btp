using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using SaasBtp.Identity.Adapters.SignIn;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Features.Ports;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace SaasBtp.Identity.Adapters.Caller;

/// <summary>
/// The caller port, from the principal the host authenticated from its own access token: the account and
/// the session, the token's <c>sub</c> and <c>sid</c>, read without claim mapping (ADR-ARCH-057 decision 4).
/// </summary>
internal sealed class TokenCaller(IHttpContextAccessor requests) : ICaller
{
    public SignedInPerson? Current => From(requests.HttpContext?.User);

    /// <summary>The person of an authenticated principal whose account and session are UUIDs; otherwise none.</summary>
    public static SignedInPerson? From(ClaimsPrincipal? principal) =>
        principal?.Identity?.IsAuthenticated == true
        && Guid.TryParseExact(principal.FindFirst(Claims.Subject)?.Value, "D", out var account)
        && Guid.TryParseExact(principal.FindFirst(AuthorizationSignIn.SessionClaim)?.Value, "D", out var session)
            ? new SignedInPerson(new AccountId(account), session)
            : null;
}
