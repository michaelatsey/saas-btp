using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using OpenIddict.Server.AspNetCore;

namespace SaasBtp.Identity.Server;

/// <summary>
/// The token endpoint's pass-through (ADR-ARCH-042 decision 2, #272, #273): the code exchange, whose access
/// token names the API as its only audience, and the refresh, whose scope selects the one audience of the
/// access token (ADR-ARCH-057 decision 2, ADR-ARCH-059 decision 9).
/// </summary>
/// <remarks>
/// <para>
/// OpenIddict has already validated the request when it reaches it, the client, the code, its redirect URI
/// and its PKCE verifier, or the refresh token and the scopes asked, each granted at the exchange; and it
/// answers a refusal itself, in OAuth 2.0's format. Signing the principal in redeems the code or the refresh
/// token and issues the tokens; the Identity module's checks on the session and the account run inside it,
/// as handlers of the server. All of it runs in the request's unit of work
/// (<see cref="OpenIddictUnitOfWorkMiddleware"/>).
/// </para>
/// <para>
/// A refresh changes no scope of the principal, so the next refresh token keeps every one granted at the
/// exchange (ADR-ARCH-059 decision 4); OpenIddict gives the access token the scopes the request asks.
/// </para>
/// <para>
/// A refresh sets the audience as the principal's resource, on every refresh, not with <c>SetAudiences</c> as
/// the exchange does: a refresh token carries the resource of the token before it, and OpenIddict 7.9.0
/// reads the audiences only when there is no resource (<c>InferResources</c>), so the first one would stay.
/// </para>
/// </remarks>
internal static class TokenEndpoint
{
    /// <summary>
    /// Maps <c>POST /connect/token</c>, anonymous: the request authenticates itself with its code or its
    /// refresh token (ADR-ARCH-057 decision 3). It is absent from the OpenAPI document, which describes no OpenIddict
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
        if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType())
            return Results.NotFound();

        var presented = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = presented.Principal
            ?? throw new InvalidOperationException("A validated authorization code or refresh token has no principal.");

        if (request.IsAuthorizationCodeGrantType())
        {
            principal.SetAudiences(IdentityAudiences.Api);
        }
        else if (AudienceOf(request, context.RequestServices.GetRequiredService<SyncAudience>()) is { } audience)
        {
            principal.SetResources(audience);
        }
        else
        {
            // Nothing is signed in, so the refresh token is not redeemed and stays usable.
            return Results.Forbid(
                new AuthenticationProperties(new Dictionary<string, string?>
                {
                    [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.InvalidScope,
                    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = "No sync audience is configured.",
                }),
                [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
        }

        return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// The audience a refresh asks: <c>scope=identity</c> the identity service, <c>scope=sync</c> the sync
    /// audience, null when none is configured, and any other refresh the API, one that asks several scopes
    /// included.
    /// </summary>
    private static string? AudienceOf(OpenIddictRequest request, SyncAudience sync) => request.GetScopes() switch
    {
        [IdentityScopes.Identity] => IdentityAudiences.Identity,
        [IdentityScopes.Sync] => sync.Value,
        _ => IdentityAudiences.Api,
    };
}
