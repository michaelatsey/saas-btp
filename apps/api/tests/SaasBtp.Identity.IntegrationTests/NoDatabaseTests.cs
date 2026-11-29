namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The OpenIddict server with no connection string (#271): the host registers the server, but the
/// Identity module registers neither OpenIddict's core nor its stores. Discovery and the JWKS read no
/// store and are served; the authorization endpoint needs the application store, so OpenIddict's
/// handlers, resolved with the constructor that throws ID0016 ("The core services must be registered
/// when enabling the OpenIddict server feature."), answer 500. The host is not ready meanwhile.
/// </summary>
public sealed class NoDatabaseTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task WithNoDatabaseDiscoveryIsServedAndTheAuthorizationEndpointFails()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Timeout);

        using var host = await IsolatedHost.StartAsync("Development", timeout.Token);
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = host.Address };

        using var discovery = await client.GetAsync(new Uri("/.well-known/openid-configuration", UriKind.Relative), timeout.Token);
        using var jwks = await client.GetAsync(new Uri("/.well-known/jwks", UriKind.Relative), timeout.Token);
        using var authorization = await client.GetAsync(
            new Uri($"/connect/authorize?response_type=code&client_id=saasbtp-field&redirect_uri={Uri.EscapeDataString(HostSettings.FieldRedirectUri)}", UriKind.Relative),
            timeout.Token);

        Assert.Equal(HttpStatusCode.OK, discovery.StatusCode);
        Assert.Equal(HttpStatusCode.OK, jwks.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, authorization.StatusCode);
    }
}
