namespace SaasBtp.Identity.Clients;

/// <summary>
/// The web client, <c>saasbtp-web</c> (ADR-ARCH-059 decision 6, #320): the web application's server as a
/// BFF, a confidential client authenticated with <c>private_key_jwt</c>, its public key the one key of the
/// application's <c>JsonWebKeySet</c> (OpenIddict, "Assertion-based client authentication": the server
/// accepts client assertions without further configuration); one redirect URI, an exact <c>https</c> URI of
/// the web application; the authorization and token endpoints, the <c>authorization_code</c> and
/// <c>refresh_token</c> grants, the response type <c>code</c>, the scopes <c>api</c> and <c>identity</c>
/// (<c>offline_access</c> needs no permission), and nothing else: no <c>sync</c>, and no pushed
/// authorization endpoint, since the sign-in pages use no pushed authorization request (#318); PKCE
/// required. Both settings are read from <c>Identity:WebClient</c>; neither is a secret. They are all or
/// nothing: with neither, the web client is not configured, and the host runs without it, so that a
/// deployment with no web application yet, and so no BFF key pair, keeps its identity host; with one, both
/// are required and checked.
/// </summary>
internal static class WebClient
{
    /// <summary>The client identifier.</summary>
    public const string ClientId = "saasbtp-web";

    /// <summary>The section of <see cref="WebClientOptions"/>.</summary>
    public const string Section = "Identity:WebClient";

    /// <summary>The setting of the one redirect URI.</summary>
    public const string RedirectUriSetting = Section + ":" + nameof(WebClientOptions.RedirectUri);

    /// <summary>The setting of the public key.</summary>
    public const string PublicKeySetting = Section + ":" + nameof(WebClientOptions.PublicKey);

    /// <summary>What a valid redirect URI setting is, named in every refusal.</summary>
    public const string RedirectUriRule =
        RedirectUriSetting + " must be the web client's one redirect URI: an absolute https URI without a fragment.";

    /// <summary>What a valid public key setting is, named in every refusal; never the value.</summary>
    public const string PublicKeyRule =
        PublicKeySetting + " must be the web client's public key: one PEM block labelled PUBLIC KEY, of an ECDSA key on P-256.";

    private const string PublicKeyLabel = "PUBLIC KEY";

    /// <summary>The object identifier of the P-256 curve (RFC 5480 §2.1.1.1, secp256r1).</summary>
    private const string P256 = "1.2.840.10045.3.1.7";

    /// <summary>What the host logs when neither setting is set.</summary>
    public const string NotConfigured =
        "neither " + RedirectUriSetting + " nor " + PublicKeySetting + " is set, so it is not registered.";

    /// <summary>
    /// Whether the web client is configured: either of its settings is set. When it is not, the host runs
    /// without it; when it is, both settings must be valid.
    /// </summary>
    public static bool IsConfigured(WebClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return !string.IsNullOrWhiteSpace(options.RedirectUri) || !string.IsNullOrWhiteSpace(options.PublicKey);
    }

    /// <summary>The rule each setting of <paramref name="options"/> breaks, in the order of the settings; none when both are valid.</summary>
    public static IReadOnlyList<string> Refusals(WebClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var refusals = new List<string>();
        if (!TryReadRedirectUri(options, out _))
        {
            refusals.Add(RedirectUriRule);
        }

        if (!TryReadPublicKey(options, out _))
        {
            refusals.Add(PublicKeyRule);
        }

        return refusals;
    }

    /// <summary>The redirect URI of <paramref name="options"/>, when it is an absolute https URI without a fragment (RFC 6749 §3.1.2).</summary>
    public static bool TryReadRedirectUri(WebClientOptions options, out Uri redirectUri)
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

    /// <summary>
    /// The public key of <paramref name="options"/> as a JSON Web Key, when the setting is one PEM block
    /// labelled <c>PUBLIC KEY</c> (a SubjectPublicKeyInfo, RFC 7468 §13), with nothing but white space
    /// around it, of an ECDSA key on P-256, so that the BFF signs its assertions ES256 as the identity
    /// service signs its own tokens (ADR-ARCH-044 decision 1). Any other label is refused, so that a
    /// private key put in the setting by mistake is never read, nor written to the store.
    /// </summary>
    public static bool TryReadPublicKey(WebClientOptions options, out JsonWebKey publicKey)
    {
        ArgumentNullException.ThrowIfNull(options);

        publicKey = null!;
        var text = (options.PublicKey ?? string.Empty).AsSpan();
        if (!PemEncoding.TryFind(text, out var fields)
            || !text[fields.Label].SequenceEqual(PublicKeyLabel)
            || !text[..fields.Location.Start].IsWhiteSpace()
            || !text[fields.Location.End..].IsWhiteSpace())
        {
            return false;
        }

        var der = new byte[fields.DecodedDataLength];
        if (!Convert.TryFromBase64Chars(text[fields.Base64Data], der, out var written) || written != der.Length)
        {
            return false;
        }

        using var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(der, out var read);
            if (read != der.Length || key.ExportParameters(includePrivateParameters: false).Curve.Oid?.Value != P256)
            {
                return false;
            }

            publicKey = JsonWebKeyConverter.ConvertFromECDsaSecurityKey(new ECDsaSecurityKey(key));
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>The client exactly as decision 6 states it.</summary>
    public static OpenIddictApplicationDescriptor Descriptor(Uri redirectUri, JsonWebKey publicKey)
    {
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ApplicationType = ApplicationTypes.Web,
            ClientId = ClientId,
            ClientType = ClientTypes.Confidential,
            JsonWebKeySet = new JsonWebKeySet { Keys = { publicKey } },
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
        ]);
        descriptor.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);

        return descriptor;
    }

    /// <summary>
    /// Creates the client, or updates it to exactly <see cref="Descriptor"/>, so that a row changed in
    /// the store is put back. Called in a unit of work.
    /// </summary>
    public static async Task WriteAsync(
        IOpenIddictApplicationManager applications, Uri redirectUri, JsonWebKey publicKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(applications);

        var descriptor = Descriptor(redirectUri, publicKey);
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
