namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// Discovery and the JWKS (contract.md §3.1 "Discovery and keys", #271 Done when items 1 and 2):
/// answered without any credential, advertising only what the server enables, and publishing the
/// public keys of the configured signing certificates.
/// </summary>
[Collection(FieldHostGroup.Name)]
public sealed class DiscoveryTests(FieldHost host)
{
    [Fact]
    public async Task DiscoveryIsServedAnonymouslyAndOffersOnlyTheEnabledFlows()
    {
        using var client = host.Client();
        using var response = await client.GetAsync(new Uri("/.well-known/openid-configuration", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = document.RootElement;

        Assert.Equal(new Uri(host.Address, "connect/authorize"), new Uri(root.GetProperty("authorization_endpoint").GetString()!));
        Assert.Equal(new Uri(host.Address, "connect/token"), new Uri(root.GetProperty("token_endpoint").GetString()!));
        Assert.Equal(["authorization_code", "refresh_token"], Strings(root, "grant_types_supported").Order());
        Assert.Equal(["S256"], Strings(root, "code_challenge_methods_supported"));
        Assert.Equal(["code"], Strings(root, "response_types_supported"));

        // No endpoint but the authorization and token ones and the JWKS (#271 Scope): no revocation,
        // introspection, end-session, userinfo, device or pushed authorization endpoint.
        Assert.Equal(
            ["authorization_endpoint", "token_endpoint"],
            root.EnumerateObject().Select(property => property.Name).Where(name => name.EndsWith("_endpoint", StringComparison.Ordinal)).Order());
        Assert.Equal(new Uri(host.Address, ".well-known/jwks"), new Uri(root.GetProperty("jwks_uri").GetString()!));
        // OpenIddict enables openid by default (OpenIddictServerOptions.Scopes); the host removes it, so
        // only the four scopes of #271 are offered.
        Assert.Equal(["api", "identity", "offline_access", "sync"], Strings(root, "scopes_supported").Order());
    }

    /// <summary>
    /// The JWKS lists every registered signing key: the current certificate and the next one, not
    /// valid yet, each under its thumbprint (ADR-ARCH-060); the expired certificate is not registered,
    /// and its setting is logged.
    /// </summary>
    [Fact]
    public async Task TheJwksIsServedAnonymouslyAndPublishesEveryRegisteredSigningKey()
    {
        using var client = host.Client();
        using var response = await client.GetAsync(new Uri("/.well-known/jwks", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var keys = document.RootElement.GetProperty("keys").EnumerateArray().ToList();

        Assert.All(keys, key =>
        {
            Assert.Equal("EC", key.GetProperty("kty").GetString());
            Assert.Equal("P-256", key.GetProperty("crv").GetString());
            Assert.Equal("sig", key.GetProperty("use").GetString());
            Assert.Equal("ES256", key.GetProperty("alg").GetString());
        });
        Assert.Equal(
            new[] { host.Current, host.Next }.Select(certificate => (certificate.Thumbprint, certificate.X, certificate.Y)).Order(),
            keys.Select(key => (key.GetProperty("kid").GetString()!, (string?)key.GetProperty("x").GetString(), (string?)key.GetProperty("y").GetString())).Order());
        Assert.Contains(host.StartEntries, entry =>
            IsolatedHost.HasMessage(entry, "The signing certificate Identity:SigningCertificates:2 has expired and is not registered."));
    }

    private static IEnumerable<string> Strings(JsonElement root, string name) =>
        root.GetProperty(name).EnumerateArray().Select(value => value.GetString()!);
}
