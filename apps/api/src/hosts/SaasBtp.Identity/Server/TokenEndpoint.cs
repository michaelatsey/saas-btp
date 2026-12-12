using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using OpenIddict.Server.AspNetCore;

namespace SaasBtp.Identity.Server;

/// <summary>
/// The token endpoint's pass-through (ADR-ARCH-042 decision 2, #272): the code exchange, whose access
/// token names the API as its only audience (ADR-ARCH-057 decision 2).
/// </summary>
/// <remarks>
/// <para>
/// OpenIddict has already validated the client, the code, the redirect URI and the PKCE verifier when the
/// request reaches it, and answers a refusal itself, in OAuth 2.0's format. Signing the code's principal
/// in redeems the code and issues the tokens; the Identity module's check on the session and the account
/// runs inside it, as a handler of the server. All of it runs in the request's unit of work
/// (<see cref="OpenIddictUnitOfWorkMiddleware"/>).
/// </para>
/// <para>
/// Any other grant is answered 404, as before this endpoint: the refresh is #273's.
/// </para>
/// </remarks>
internal static class TokenEndpoint
{
    /// <summary>
    /// Maps <c>POST /connect/token</c>, anonymous: the request authenticates itself with its code
    /// (ADR-ARCH-057 decision 3). It is absent from the OpenAPI document, which describes no OpenIddict
    /// endpoint.
    /// </summary>
    public static void MapTokenEndpoint(this IEndpointRouteBuilder endpoints) =>
        // A route handler, not a RequestDelegate, which would discard the result.
        endpoints.MapPost(OpenIddictServer.TokenPath, (Delegate)ExchangeAsync)
            .AllowAnonymous()
            .ExcludeFromDescription();

    private static async Task<IResult> ExchangeAsync(HttpContext context)
    {
        var request = context.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The token endpoint was reached without an OpenIddict request.");
        if (!request.IsAuthorizationCodeGrantType())
            return Results.NotFound();

        var code = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = code.Principal
            ?? throw new InvalidOperationException("A validated authorization code has no principal.");

        return Results.SignIn(
            principal.SetAudiences(IdentityAudiences.Api),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }
}
