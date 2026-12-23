namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The test key pair of the web client <c>saasbtp-web</c> (#320, ADR-ARCH-059 decision 6), another
/// key pair on the same curve, and the client assertions the BFF would send (<c>private_key_jwt</c>,
/// RFC 7523 §3). The public key reaches the host as <c>Identity__WebClient__PublicKey</c>, the way a
/// deployment gives it; the private key never leaves the test.
/// </summary>
internal static class TestClientKeys
{
    /// <summary>The web client's identifier.</summary>
    public const string WebClientId = "saasbtp-web";

    /// <summary>The value of <c>client_assertion_type</c> for a JWT assertion (RFC 7523 §2.2).</summary>
    public const string JwtBearer = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";

    /// <summary>
    /// The <c>typ</c> header OpenIddict 7.9.0 requires of a client assertion (draft-ietf-oauth-rfc7523bis's
    /// explicit typing): an assertion typed <c>JWT</c>, the default of most libraries, is refused (ID2089).
    /// </summary>
    public const string AssertionType = "client-authentication+jwt";

    /// <summary>The web client's key pair: its public key is the one the host registers.</summary>
    public static ECDsa Web { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>Another P-256 key pair, which the host does not know.</summary>
    public static ECDsa Other { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>The web client's public key, as the setting holds it: one <c>PUBLIC KEY</c> PEM block.</summary>
    public static string WebPublicKeyPem { get; } = Web.ExportSubjectPublicKeyInfoPem();

    /// <summary>The public key's <c>x</c> and <c>y</c>, base64url, as a JSON Web Key holds them.</summary>
    public static (string X, string Y) WebPublicPoint
    {
        get
        {
            var parameters = Web.ExportParameters(includePrivateParameters: false);
            return (Base64UrlEncoder.Encode(parameters.Q.X!), Base64UrlEncoder.Encode(parameters.Q.Y!));
        }
    }

    /// <summary>
    /// A client assertion for <paramref name="audience"/>: <c>iss</c> and <c>sub</c> the client,
    /// a fresh <c>jti</c>, typed <paramref name="type"/>, signed ES256 with <paramref name="key"/> (the web
    /// client's by default), valid from a minute before <paramref name="now"/> for <paramref name="lifetime"/>.
    /// </summary>
    public static string Assertion(
        string audience,
        ECDsa? key = null,
        string client = WebClientId,
        DateTimeOffset? now = null,
        TimeSpan? lifetime = null,
        string type = AssertionType)
    {
        var issuedAt = (now ?? DateTimeOffset.UtcNow).AddMinutes(-1);
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = client,
            Audience = audience,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = client,
                ["jti"] = Guid.NewGuid().ToString("N"),
            },
            IssuedAt = issuedAt.UtcDateTime,
            NotBefore = issuedAt.UtcDateTime,
            Expires = issuedAt.Add(lifetime ?? TimeSpan.FromMinutes(5)).UtcDateTime,
            SigningCredentials = new SigningCredentials(new ECDsaSecurityKey(key ?? Web), SecurityAlgorithms.EcdsaSha256),
            TokenType = type,
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    /// <summary>
    /// The BFF's proof of a browser's address (ADR-ARCH-086 decision 1), issued at <paramref name="now"/> for 60
    /// seconds, for a request carrying <paramref name="accessToken"/>; <paramref name="change"/> alters its claims.
    /// </summary>
    public static string AddressProof(
        string accessToken,
        string address,
        DateTimeOffset now,
        Action<Dictionary<string, object>>? change = null,
        SigningCredentials? credentials = null,
        string type = ClientAddressProof.TokenType)
    {
        var claims = new Dictionary<string, object>
        {
            ["iss"] = WebClientId,
            ["aud"] = PersonRequests.Issuer,
            ["client_address"] = address,
            ["ath"] = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(accessToken))),
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.ToUnixTimeSeconds() + 60,
        };
        change?.Invoke(claims);
        var signing = credentials ?? new SigningCredentials(new ECDsaSecurityKey(Web), SecurityAlgorithms.EcdsaSha256);
        // The handler adds a lifetime of its own to a payload without one.
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(
            JsonSerializer.Serialize(claims), signing, new Dictionary<string, object> { ["typ"] = type });
    }
}
