using System.Text;
using Microsoft.Extensions.Primitives;
using Microsoft.IdentityModel.JsonWebTokens;
using IPAddress = System.Net.IPAddress;

namespace SaasBtp.Identity.ClientAddress;

/// <summary>
/// The browser's address on a request the web application's server forwards (ADR-ARCH-086 decision 1): the
/// header <c>X-SaasBtp-Client-Address</c>, a JWT the BFF signs ES256 with the key of <c>saasbtp-web</c>, whose
/// public half is <c>Identity:WebClient:PublicKey</c>. It names its type, its issuer (the client) and its
/// audience (this host's issuer), states the address in <c>client_address</c>, lives 60 seconds at most, and
/// serves with one access token only, by the digest of that token in <c>ath</c> (as RFC 9449 §4.2 defines it).
/// </summary>
/// <remarks>
/// Required on every request of a session of the web client, and read on no other (<see cref="PersonTokenClaims"/>).
/// A refusal is a fixed reason: never the header, the address nor an exception's message.
/// </remarks>
internal sealed class ClientAddressProof(
    IOptions<WebClientOptions> webClient, IOptionsMonitor<OpenIddictServerOptions> server, TimeProvider clock)
{
    /// <summary>The header.</summary>
    public const string Header = "X-SaasBtp-Client-Address";

    /// <summary>The JWT's <c>typ</c>, so that no client assertion serves as a proof, nor the reverse.</summary>
    public const string TokenType = "client-address+jwt";

    /// <summary>The claim holding the browser's address.</summary>
    public const string AddressClaim = "client_address";

    /// <summary>The claim holding the access token's digest.</summary>
    public const string TokenDigestClaim = "ath";

    /// <summary>The longest header read.</summary>
    public const int MaximumLength = 2048;

    /// <summary>The longest lifetime, <c>exp</c> minus <c>iat</c>.</summary>
    public static readonly TimeSpan MaximumLifetime = TimeSpan.FromSeconds(60);

    private static readonly JsonWebTokenHandler Tokens = new();

    // Read once: the setting changes at a restart only. Null when there is no valid public key. Made of the public
    // point alone: the key WebClient reads keeps a reference to an ECDsa it has disposed, which cannot verify.
    private readonly Lazy<JsonWebKey?> _key = new(() => WebClient.TryReadPublicKey(webClient.Value, out var key)
        ? new JsonWebKey { Kty = key.Kty, Crv = key.Crv, X = key.X, Y = key.Y }
        : null);

    /// <summary>
    /// The address <paramref name="header"/> proves for a request carrying <paramref name="accessToken"/>, or the
    /// reason it is refused: exactly one of the two.
    /// </summary>
    public async Task<(IPAddress? Address, string? Refusal)> ReadAsync(StringValues header, string accessToken)
    {
        if (header.Count == 0)
            return (null, "client address proof missing");

        if (header.Count > 1)
            return (null, "more than one client address proof");

        var proof = header.ToString();
        if (proof.Length > MaximumLength)
            return (null, "client address proof too long");

        if (_key.Value is not { } key)
            return (null, "client address proof without a web client key");

        // The lifetime is checked below, on the host's clock.
        var result = await Tokens.ValidateTokenAsync(proof, new TokenValidationParameters
        {
            ValidIssuer = WebClient.ClientId,
            ValidAudience = server.CurrentValue.Issuer!.AbsoluteUri,
            IgnoreTrailingSlashWhenValidatingAudience = false,
            ValidTypes = [TokenType],
            ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
            IssuerSigningKey = key,
            RequireSignedTokens = true,
            ValidateLifetime = false,
        });
        if (!result.IsValid || result.SecurityToken is not JsonWebToken token || token.Audiences.Count() != 1)
            return (null, "client address proof not valid");

        if (!IsCurrent(token))
            return (null, "client address proof not current");

        if (!token.TryGetPayloadValue<string>(TokenDigestClaim, out var digest) || !IsDigestOf(digest, accessToken))
            return (null, "client address proof of another token");

        return token.TryGetPayloadValue<string>(AddressClaim, out var text)
            && !text.Contains('%', StringComparison.Ordinal)
            && ClientAddressOptions.ReadAddress(text) is { } address
                ? (address, null)
                : (null, "client address proof without an address");
    }

    private bool IsCurrent(JsonWebToken token)
    {
        if (!token.TryGetPayloadValue<long>(JwtRegisteredClaimNames.Iat, out var issued)
            || !token.TryGetPayloadValue<long>(JwtRegisteredClaimNames.Exp, out var expires))
        {
            return false;
        }

        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var skew = (long)PersonAuthentication.ClockSkew.TotalSeconds;
        // Int128, so that no pair of claims overflows.
        var lifetime = (Int128)expires - issued;
        return lifetime > 0 && lifetime <= (long)MaximumLifetime.TotalSeconds && issued <= now + skew && now < (Int128)expires + skew;
    }

    private static bool IsDigestOf(string digest, string accessToken) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(digest),
            Encoding.UTF8.GetBytes(Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(accessToken)))));
}
