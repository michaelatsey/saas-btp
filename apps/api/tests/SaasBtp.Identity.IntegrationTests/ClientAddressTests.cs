using Microsoft.AspNetCore.Mvc.Testing;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The client address the identity host's pipeline settles on (ADR-ARCH-055 decision 7, ADR-ARCH-059
/// decision 8; #269 Done when item 5): the address <c>X-Forwarded-For</c> gives, one hop, only when the
/// request comes from the proxy <c>ClientAddress__KnownProxy</c> names; the peer's own address from any
/// other source, the web application's server among them, and from every source when the setting is
/// unset. Through the host's real pipeline, in process, in Development without a database: a test
/// startup filter gives the connection a fake peer address before the host's pipeline and, after it,
/// answers an unmapped path with the address the pipeline settled on.
/// </summary>
public sealed class ClientAddressTests
{
    private const string Proxy = "10.0.0.2";

    private const string EchoPath = "/test/client-address";

    [Fact]
    public async Task ADR_ARCH_055_Decision7_FromTheKnownProxyTheForwardedAddressIsTheClients()
    {
        await using var host = new ClientAddressHost(Proxy);

        Assert.Equal("203.0.113.7", await host.AddressAsync(peer: Proxy, forwardedFor: "203.0.113.7"));
    }

    /// <summary>Only the last hop is read: the value the proxy appended, not one the client wrote before it.</summary>
    [Fact]
    public async Task FromTheKnownProxyOnlyTheLastHopIsRead()
    {
        await using var host = new ClientAddressHost(Proxy);

        Assert.Equal("203.0.113.7", await host.AddressAsync(peer: Proxy, forwardedFor: "198.51.100.1, 203.0.113.7"));
    }

    /// <summary>
    /// A dual-mode socket gives an IPv4 proxy as its IPv4-mapped IPv6 form: that form is the known proxy
    /// too, and the mapped form of another address is not (#269 diff review).
    /// </summary>
    [Fact]
    public async Task FromTheKnownProxysIPv4MappedFormTheForwardedAddressIsTheClients()
    {
        await using var host = new ClientAddressHost(Proxy);

        Assert.Equal("203.0.113.7", await host.AddressAsync(peer: "::ffff:" + Proxy, forwardedFor: "203.0.113.7"));
        Assert.Equal("::ffff:10.0.0.3", await host.AddressAsync(peer: "::ffff:10.0.0.3", forwardedFor: "203.0.113.7"));
    }

    /// <summary>From any other peer, the web application's server included, the header is ignored.</summary>
    [Fact]
    public async Task ADR_ARCH_059_Decision8_FromAnyOtherPeerTheHeaderIsIgnored()
    {
        await using var host = new ClientAddressHost(Proxy);

        Assert.Equal("10.0.0.3", await host.AddressAsync(peer: "10.0.0.3", forwardedFor: "203.0.113.7"));
    }

    [Fact]
    public async Task WithoutTheSettingTheHeaderIsIgnoredFromEveryPeer()
    {
        await using var host = new ClientAddressHost(knownProxy: null);

        Assert.Equal(Proxy, await host.AddressAsync(peer: Proxy, forwardedFor: "203.0.113.7"));
        Assert.Equal("10.0.0.3", await host.AddressAsync(peer: "10.0.0.3", forwardedFor: "203.0.113.7"));
    }

    /// <summary>The identity host in Development, in process, with the proxy setting given or not.</summary>
    private sealed class ClientAddressHost(string? knownProxy) : WebApplicationFactory<Program>
    {
        private const string PeerHeader = "X-Test-Peer";

        public async Task<string> AddressAsync(string peer, string forwardedFor)
        {
            using var client = CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, EchoPath);
            request.Headers.Add(PeerHeader, peer);
            request.Headers.Add("X-Forwarded-For", forwardedFor);

            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            if (knownProxy is not null)
                builder.UseSetting("ClientAddress:KnownProxy", knownProxy);
            builder.ConfigureServices(services => services.AddTransient<IStartupFilter, PeerAndEcho>());
        }

        /// <summary>Sets the peer's address before the host's pipeline; answers the echo path after it.</summary>
        private sealed class PeerAndEcho : IStartupFilter
        {
            public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
            {
                app.Use((context, following) =>
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse(context.Request.Headers[PeerHeader].ToString());
                    return following(context);
                });
                next(app);
                // An anonymous endpoint of the test's own: without it the host refuses the path, as every one
                // it does not serve.
                app.UseEndpoints(endpoints => endpoints
                    .MapGet(EchoPath, (HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "")
                    .AllowAnonymous());
            };
        }
    }
}
