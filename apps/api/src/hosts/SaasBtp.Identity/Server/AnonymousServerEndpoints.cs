namespace SaasBtp.Identity.Server;

/// <summary>
/// The endpoints of OpenIddict's server that answer without a person's token or a cookie, each declared
/// anonymous (ADR-ARCH-057 decision 3, as ADR-ARCH-059 decision 4 extends it). The token endpoint declares
/// itself in <see cref="TokenEndpoint"/>.
/// </summary>
internal static class AnonymousServerEndpoints
{
    /// <summary>The discovery document, at OpenIddict's default.</summary>
    public const string ConfigurationPath = "/.well-known/openid-configuration";

    /// <summary>The published keys, at OpenIddict's default.</summary>
    public const string JsonWebKeySetPath = "/.well-known/jwks";

    private static readonly string[] AuthorizationMethods = [HttpMethods.Get, HttpMethods.Post];

    /// <summary>
    /// Maps the authorization endpoint's pass-through, then discovery and the JWKS.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The authorization request reaches its pass-through once OpenIddict has validated it. The sign-in pages
    /// do not exist yet, so it is answered 404; without this endpoint the fallback policy would answer it 401.
    /// </para>
    /// <para>
    /// OpenIddict answers discovery and the JWKS itself, in the authentication middleware, before any endpoint
    /// runs: these two are never run, and state that the routes are anonymous.
    /// </para>
    /// </remarks>
    public static void MapAnonymousServerEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods(OpenIddictServer.AuthorizationPath, AuthorizationMethods, static () => Results.NotFound())
            .AllowAnonymous()
            .ExcludeFromDescription();
        endpoints.MapGet(ConfigurationPath, static () => Results.NotFound())
            .AllowAnonymous()
            .ExcludeFromDescription();
        endpoints.MapGet(JsonWebKeySetPath, static () => Results.NotFound())
            .AllowAnonymous()
            .ExcludeFromDescription();
    }
}
