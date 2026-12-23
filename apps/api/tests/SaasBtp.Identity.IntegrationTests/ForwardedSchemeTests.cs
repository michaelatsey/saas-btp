namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The scheme the identity host settles on behind its proxy (ADR-ARCH-085, amending ADR-ARCH-084
/// decision 3; #292): <c>https</c> only when the known proxy says so in <c>X-Forwarded-Proto</c>, its last
/// value, and OpenIddict's transport check, which no environment but Development lifts, refuses every other
/// request. The host runs as its own process in Staging over HTTP, as behind the proxy, the tests' loopback
/// address being the known proxy, or not.
/// </summary>
public sealed class ForwardedSchemeTests
{
    private const string Loopback = "127.0.0.1";

    private const string Discovery = "/.well-known/openid-configuration";

    private const string Jwks = "/.well-known/jwks";

    /// <summary>A visitor's address, a documentation one.</summary>
    private const string ForwardedFor = "203.0.113.7";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task ADR_ARCH_085_FromTheKnownProxyHttpsIsTheRequestsScheme()
    {
        using var timeout = NewTimeout();
        using var host = await StartAsync(Loopback, timeout.Token);
        using var client = new HttpClient { BaseAddress = host.Address };

        using var jwks = await SendAsync(client, Jwks, "https", ForwardedFor, timeout.Token);
        Assert.Equal(HttpStatusCode.OK, jwks.StatusCode);

        using var discovery = await SendAsync(client, Discovery, "https", ForwardedFor, timeout.Token);
        Assert.Equal(HttpStatusCode.OK, discovery.StatusCode);
        using var document = JsonDocument.Parse(await discovery.Content.ReadAsStringAsync(timeout.Token));
        var root = document.RootElement;

        // The issuer is the configured origin; the endpoints follow the request, its scheme included.
        Assert.Equal(
            HostSettings.Delivery()["Messages__IdentityOrigin"] + "/", root.GetProperty("issuer").GetString());
        Assert.All(
            ["authorization_endpoint", "token_endpoint", "jwks_uri"],
            name => Assert.StartsWith("https://", root.GetProperty(name).GetString(), StringComparison.Ordinal));
    }

    /// <summary>
    /// No header, <c>http</c>, and a last value of <c>http</c> behind a visitor's own <c>https</c>: refused.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("http")]
    [InlineData("https,http")]
    [InlineData("https, http")]
    public async Task ADR_ARCH_085_FromTheKnownProxyAnythingButHttpsIsRefused(string? forwardedProto)
    {
        using var timeout = NewTimeout();
        using var host = await StartAsync(Loopback, timeout.Token);
        using var client = new HttpClient { BaseAddress = host.Address };

        await AssertRefusedAsync(client, forwardedProto, ForwardedFor, timeout.Token);
    }

    /// <summary>From a peer that is not the known proxy, the header is not read.</summary>
    [Fact]
    public async Task ADR_ARCH_085_FromAnyOtherPeerTheSchemeIsIgnored()
    {
        using var timeout = NewTimeout();
        using var host = await StartAsync(HostSettings.FakeProxy, timeout.Token);
        using var client = new HttpClient { BaseAddress = host.Address };

        await AssertRefusedAsync(client, "https", ForwardedFor, timeout.Token);
    }

    /// <summary>
    /// ADR-ARCH-086 decision 3, over real HTTP: a double quote the visitor never closes no longer stops the
    /// middleware before the scheme, and neither does an empty last value, for which there is no address to read.
    /// </summary>
    [Theory]
    [InlineData("\"6.6.6.6,203.0.113.7")]
    [InlineData("\",203.0.113.7")]
    [InlineData("\"6.6.6.6,2001:db8::7")]
    [InlineData("6.6.6.6,")]
    public async Task ADR_ARCH_086_Decision3_WithAQuoteNeverClosedOrAnEmptyLastValueTheSchemeIsRead(string forwardedFor)
    {
        using var timeout = NewTimeout();
        using var host = await StartAsync(Loopback, timeout.Token);
        using var client = new HttpClient { BaseAddress = host.Address };

        foreach (var path in new[] { Discovery, Jwks })
        {
            using var response = await SendAsync(client, path, "https", forwardedFor, timeout.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        // The scheme is still the header's own.
        await AssertRefusedAsync(client, "http", forwardedFor, timeout.Token);
    }

    /// <summary>
    /// ADR-ARCH-085 decision 9, kept by ADR-ARCH-086 decision 3: a last value that is there and is not an address
    /// stops the middleware before the scheme, so OpenIddict refuses the request.
    /// </summary>
    [Theory]
    [InlineData("6.6.6.6,unreadable")]
    [InlineData("6.6.6.6,203.0.113.7\"")]
    public async Task ADR_ARCH_085_WithALastValueThatIsNotAnAddressTheSchemeIsNotReadEither(string forwardedFor)
    {
        using var timeout = NewTimeout();
        using var host = await StartAsync(Loopback, timeout.Token);
        using var client = new HttpClient { BaseAddress = host.Address };

        await AssertRefusedAsync(client, "https", forwardedFor, timeout.Token);
    }

    /// <summary>From a peer that is not the known proxy, a quoted value changes nothing: the scheme is not read.</summary>
    [Fact]
    public async Task ADR_ARCH_086_Decision3_FromAnyOtherPeerAQuotedValueChangesNothing()
    {
        using var timeout = NewTimeout();
        using var host = await StartAsync(HostSettings.FakeProxy, timeout.Token);
        using var client = new HttpClient { BaseAddress = host.Address };

        await AssertRefusedAsync(client, "https", "\"6.6.6.6,203.0.113.7", timeout.Token);
    }

    private static Task<IsolatedHost> StartAsync(string knownProxy, CancellationToken cancellationToken)
    {
        var settings = HostSettings.Valid();
        settings[HostSettings.KnownProxy] = knownProxy;

        return IsolatedHost.StartAsync("Staging", cancellationToken, settings);
    }

    private static async Task AssertRefusedAsync(
        HttpClient client, string? forwardedProto, string forwardedFor, CancellationToken cancellationToken)
    {
        foreach (var path in new[] { Discovery, Jwks })
        {
            using var response = await SendAsync(client, path, forwardedProto, forwardedFor, cancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            // ID2083, OpenIddict's transport check, and no other refusal.
            Assert.Contains(
                "This server only accepts HTTPS requests.",
                await response.Content.ReadAsStringAsync(cancellationToken),
                StringComparison.Ordinal);
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, string path, string? forwardedProto, string forwardedFor, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        Assert.True(request.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor));
        if (forwardedProto is not null)
            Assert.True(request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", forwardedProto));

        return await client.SendAsync(request, cancellationToken);
    }

    private static CancellationTokenSource NewTimeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Timeout);
        return timeout;
    }
}
