namespace SaasBtp.Identity.Clients;

/// <summary>
/// The field client, <c>saasbtp-field</c> (ADR-ARCH-059 decision 5): public, no secret, one redirect
/// URI read from <c>Identity:FieldClient:RedirectUri</c>, since its hostname is the field sign-in
/// sub-issue's; the authorization and token endpoints, the <c>authorization_code</c> and
/// <c>refresh_token</c> grants, the response type <c>code</c>, the scopes <c>api</c>,
/// <c>identity</c> and <c>sync</c> (<c>offline_access</c> needs no permission), and nothing else;
/// PKCE required.
/// </summary>
internal static class FieldClient
{
    /// <summary>The client identifier.</summary>
    public const string ClientId = "saasbtp-field";

    /// <summary>The section of <see cref="FieldClientOptions"/>.</summary>
    public const string Section = "Identity:FieldClient";

    /// <summary>The setting of the one redirect URI.</summary>
    public const string RedirectUriSetting = Section + ":" + nameof(FieldClientOptions.RedirectUri);

    /// <summary>What a valid redirect URI setting is, named in every refusal.</summary>
    public const string RedirectUriRule =
        RedirectUriSetting + " must be the field client's one redirect URI: an absolute https URI without a fragment.";

    /// <summary>The redirect URI of <paramref name="options"/>, when it is an absolute https URI without a fragment (RFC 6749 §3.1.2).</summary>
    public static bool TryReadRedirectUri(FieldClientOptions options, out Uri redirectUri)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (Uri.TryCreate(options.RedirectUri, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && string.IsNullOrEmpty(uri.Fragment))
        {
            redirectUri = uri;
            return true;
        }

        redirectUri = null!;
        return false;
    }

    /// <summary>The client exactly as decision 5 states it.</summary>
    public static OpenIddictApplicationDescriptor Descriptor(Uri redirectUri)
    {
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = ClientId,
            ClientType = ClientTypes.Public,
        };
        descriptor.RedirectUris.Add(redirectUri);
        descriptor.Permissions.UnionWith(
        [
            Permissions.Endpoints.Authorization,
            Permissions.Endpoints.Token,
            Permissions.GrantTypes.AuthorizationCode,
            Permissions.GrantTypes.RefreshToken,
            Permissions.ResponseTypes.Code,
            Permissions.Prefixes.Scope + IdentityScopes.Api,
            Permissions.Prefixes.Scope + IdentityScopes.Identity,
            Permissions.Prefixes.Scope + IdentityScopes.Sync,
        ]);
        descriptor.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);

        return descriptor;
    }

    /// <summary>
    /// Creates the client, or updates it to exactly <see cref="Descriptor"/>, so that a row changed in
    /// the store is put back. Called in a unit of work.
    /// </summary>
    public static async Task WriteAsync(IOpenIddictApplicationManager applications, Uri redirectUri, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(applications);

        var descriptor = Descriptor(redirectUri);
        var application = await applications.FindByClientIdAsync(ClientId, cancellationToken);
        if (application is null)
        {
            await applications.CreateAsync(descriptor, cancellationToken);
        }
        else
        {
            await applications.UpdateAsync(application, descriptor, cancellationToken);
        }
    }
}
