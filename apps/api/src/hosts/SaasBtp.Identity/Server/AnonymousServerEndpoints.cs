namespace SaasBtp.Identity.Server;

/// <summary>
/// The endpoints of OpenIddict's server that answer without a person's token or a cookie, each declared
/// anonymous (ADR-ARCH-057 decision 3, as ADR-ARCH-059 decision 4 extends it). The token endpoint declares
/// itself in <see cref="TokenEndpoint"/>; the authorization endpoint's pass-through, the sign-in pages, is
/// the Identity module's (#318).
/// </summary>
internal static class AnonymousServerEndpoints
{
    /// <summary>The discovery document, at OpenIddict's default.</summary>
    public const string ConfigurationPath = "/.well-known/openid-configuration";

    /// <summary>The published keys, at OpenIddict's default.</summary>
    public const string JsonWebKeySetPath = "/.well-known/jwks";

    /// <summary>Maps discovery and the JWKS.</summary>
    /// <remarks>
    /// OpenIddict answers discovery and the JWKS itself, in the authentication middleware, before any endpoint
    /// runs: these two are never run, and state that the routes are anonymous.
    /// </remarks>
    public static void MapAnonymousServerEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(ConfigurationPath, static () => Results.NotFound())
            .AllowAnonymous()
            .ExcludeFromDescription();
        endpoints.MapGet(JsonWebKeySetPath, static () => Results.NotFound())
            .AllowAnonymous()
            .ExcludeFromDescription();
    }
}
