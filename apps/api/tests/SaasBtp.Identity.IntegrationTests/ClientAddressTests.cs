using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static SaasBtp.Identity.IntegrationTests.ContactAdditionTests;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The client address the identity host's pipeline settles on (ADR-ARCH-084, ADR-ARCH-059
/// decision 8; #269 Done when item 5): the address <c>X-Forwarded-For</c> gives, its last value, only when the
/// request comes from the proxy <c>ClientAddress__KnownProxy</c> names; the peer's own address from any
/// other source, the web application's server among them, and from every source when the setting is
/// unset. Through the host's real pipeline, in process, in Development without a database: a test
/// startup filter gives the connection a fake peer address before the host's pipeline and, after it,
/// answers an unmapped path with the address the pipeline settled on.
/// <para>
/// Then the browser's address on the requests the web application's server forwards (ADR-ARCH-086 decision 1):
/// with PostgreSQL and sessions of the web client, from one peer address, the BFF's, with the signed proof.
/// </para>
/// </summary>
public sealed class ClientAddressTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    /// <summary>The address every request of the web application's server comes from.</summary>
    private static readonly IPAddress Bff = IPAddress.Parse("192.0.2.10");

    private const string BrowserA = "198.51.100.23";

    private const string BrowserB = "2001:db8::23";

    /// <summary>The limits of ADR-ARCH-055 decision 4 and of ADR-ARCH-076 decision 2.</summary>
    private const int Limit = 100;

    private const string WrongCode = "12345678";

    private const string Proxy = "10.0.0.2";

    private const string EchoPath = "/test/client-address";

    [Fact]
    public async Task ADR_ARCH_084_Decision1_FromTheKnownProxyTheForwardedAddressIsTheClients()
    {
        await using var host = new ClientAddressHost(Proxy);

        Assert.Equal("203.0.113.7", await host.AddressAsync(peer: Proxy, forwardedFor: "203.0.113.7"));
    }

    /// <summary>
    /// The last value is the client's, the one Cloudflare's edge wrote, not one the client wrote before it: in
    /// the forms observed behind the tunnel, a comma without a space included (ADR-ARCH-084 decision 7).
    /// </summary>
    [Theory]
    [InlineData("198.51.100.1, 203.0.113.7")]
    [InlineData("6.6.6.6,203.0.113.7")]
    [InlineData("6.6.6.6, 7.7.7.7,203.0.113.7")]
    [InlineData("6.6.6.6,2001:db8::7", "2001:db8::7")]
    public async Task ADR_ARCH_084_Decision1_FromTheKnownProxyTheLastValueIsTheClients(string forwardedFor, string client = "203.0.113.7")
    {
        await using var host = new ClientAddressHost(Proxy);

        Assert.Equal(client, await host.AddressAsync(peer: Proxy, forwardedFor: forwardedFor));
    }

    /// <summary>
    /// One value is read and no more, even when it is the known proxy's own address, the one case where the
    /// known proxies alone would let the middleware go on to a value the client wrote.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_084_Decision3_FromTheKnownProxyOneValueOnlyIsRead()
    {
        await using var host = new ClientAddressHost(Proxy);

        Assert.Equal(Proxy, await host.AddressAsync(peer: Proxy, forwardedFor: "198.51.100.1, " + Proxy));
    }

    /// <summary>
    /// ADR-ARCH-086 decision 3: only the text after the last comma is read, so a double quote the visitor never
    /// closes, in the same line or an earlier one, does not hide the value the edge wrote (ADR-ARCH-084 decision 3's
    /// former gap).
    /// </summary>
    [Theory]
    [InlineData("203.0.113.7", "\"6.6.6.6,203.0.113.7")]
    [InlineData("203.0.113.7", "\",203.0.113.7")]
    [InlineData("203.0.113.7", "\"6.6.6.6, 7.7.7.7, 203.0.113.7")]
    [InlineData("203.0.113.7", "\"6.6.6.6", "7.7.7.7,203.0.113.7")]
    [InlineData("203.0.113.7", "\"6.6.6.6", "203.0.113.7")]
    [InlineData("2001:db8::7", "\"6.6.6.6,2001:db8::7")]
    public async Task ADR_ARCH_086_Decision3_AQuoteTheVisitorNeverClosesHidesNothing(string client, params string[] forwardedFor)
    {
        await using var host = new ClientAddressHost(Proxy);

        Assert.Equal(client, await host.AddressAsync(Proxy, forwardedFor));
        // From any other peer the header stays ignored, cut or not.
        Assert.Equal("10.0.0.3", await host.AddressAsync("10.0.0.3", forwardedFor));
    }

    /// <summary>
    /// A last value that is not an address, or is empty, leaves the proxy's own address: the values before it are
    /// the visitor's, and are never read in its place (ADR-ARCH-084 decision 1).
    /// </summary>
    [Theory]
    [InlineData("6.6.6.6,unreadable")]
    [InlineData("6.6.6.6,203.0.113.7\"")]
    [InlineData("6.6.6.6,")]
    [InlineData("6.6.6.6, ")]
    [InlineData("6.6.6.6", "")]
    public async Task ADR_ARCH_086_Decision3_WithoutALastAddressNoEarlierValueIsUsed(params string[] forwardedFor)
    {
        await using var host = new ClientAddressHost(Proxy);

        Assert.Equal(Proxy, await host.AddressAsync(Proxy, forwardedFor));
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

    /// <summary>What can be wrong with a proof.</summary>
    private static readonly string[] Faults =
    [
        "missing", "two", "too long", "not a token", "typ JWT", "typ of a client assertion", "alg HS256", "alg none",
        "another issuer", "another audience", "the audience without its slash", "two audiences", "another key",
        "another token", "no ath", "lifetime over 60 s", "expired", "issued in the future", "no iat", "no exp",
        "no address", "an address with a port", "a shortened address", "two addresses",
    ];

    /// <summary>
    /// Two browsers behind the BFF have a limit on code requests each, and Siteverify gets each one's address. The
    /// BFF's own address is counted for neither: a field session from it still has its whole limit.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_086_Decision1_TwoBrowsersBehindTheBffAreCountedApartForCodeRequests()
    {
        await using var bench = await Bench.StartAsync(database, day: 1);
        bench.From = Bff;
        var awa = await bench.SignInWebAsync(Phone());
        var koffi = await bench.SignInWebAsync(Phone());

        bench.Behind(BrowserA);
        for (var request = 0; request < Limit; request++)
            Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, Email(), Pass())).Status);
        Assert.Equal(BrowserA, bench.Siteverify.RemoteIp);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await bench.RequestCodeAsync(awa, Email(), Pass())).Status);
        // The limit is the address's, whoever signs in there.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await bench.RequestCodeAsync(koffi, Email(), Pass())).Status);

        bench.Behind(BrowserB);
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(koffi, Email(), Pass())).Status);
        Assert.Equal(BrowserB, bench.Siteverify.RemoteIp);

        bench.Proofs = null;
        var field = await bench.SignInAsync(Phone());
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(field, Email(), Pass())).Status);
        Assert.Equal(Bff.ToString(), bench.Siteverify.RemoteIp);
    }

    /// <summary>
    /// A wrong code sent through the BFF counts against the browser's address on every route that takes a contact
    /// code (ADR-ARCH-076): one on each fills the first browser's limit, each route then refuses it there, and
    /// verifies the code from the second browser and from a field session at the BFF's own address.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_086_Decision1_WrongCodesAreCountedUnderTheBrowsersAddressOnEveryRoute()
    {
        await using var bench = await Bench.StartAsync(database, day: 2);
        bench.From = Bff;
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInWebAsync(p1, e1);
        var koffi = await bench.SignInWebAsync(Phone());

        // The former contact differs from a route to the other, so that none reaches its own lock.
        (HttpMethod Method, string Path, Func<object> Body)[] routes =
        [
            (HttpMethod.Post, PersonRequests.Contacts, () => new { code = new { contact = Email(), code = WrongCode } }),
            (HttpMethod.Post, PersonRequests.ContactRemovals, () => new { contact = e1, code = WrongCode }),
            (HttpMethod.Post, PersonRequests.ContactChanges, () => new { former = new { contact = e1, code = WrongCode }, @new = new { contact = Email(), code = WrongCode } }),
            (HttpMethod.Post, PersonRequests.Factor, () => new { codes = new[] { new { contact = p1, code = WrongCode }, new { contact = e1, code = WrongCode } } }),
            (HttpMethod.Put, PersonRequests.Factor, () => new { codes = new[] { new { contact = p1, code = WrongCode }, new { contact = e1, code = WrongCode } } }),
            (HttpMethod.Delete, PersonRequests.Factor, () => new { codes = new[] { new { contact = p1, code = WrongCode }, new { contact = e1, code = WrongCode } } }),
            (HttpMethod.Post, PersonRequests.Recoveries, () => new { removes = new[] { e1 }, @new = new { contact = Email(), code = WrongCode } }),
        ];

        async Task EachAnswersAsync(HttpStatusCode expected)
        {
            foreach (var (method, path, body) in routes)
            {
                var answer = await bench.SendAsync(awa, method, path, JsonContent.Create(body()));
                Assert.True(answer.Status == expected, $"{method} {path}: {(int)answer.Status} {answer.Body}");
            }
        }

        bench.Behind(BrowserA);
        for (var wrong = 0; wrong < Limit - routes.Length; wrong++)
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await bench.AddAsync(koffi, Email(), WrongCode)).Status);
        await EachAnswersAsync(HttpStatusCode.UnprocessableEntity);
        await EachAnswersAsync(HttpStatusCode.TooManyRequests);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await bench.AddAsync(koffi, Email(), WrongCode)).Status);

        bench.Behind(BrowserB);
        await EachAnswersAsync(HttpStatusCode.UnprocessableEntity);

        bench.Proofs = null;
        var field = await bench.SignInAsync(Phone());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await bench.AddAsync(field, Email(), WrongCode)).Status);
    }

    /// <summary>
    /// A request of a web session without one valid proof is a bare 401 before any handler: nothing is verified, sent
    /// or counted, and the log has the reason, never the proof nor the address.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADR_ARCH_086_Decision1_AWebSessionWithoutOneValidProofIsRefused(bool withKey)
    {
        await using var bench = await Bench.StartAsync(database, day: 3, configure: builder =>
        {
            builder.UseSetting("Logging:LogLevel:Default", "Trace");
            builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace");
            if (!withKey)
            {
                builder.ConfigureTestServices(services => services.Replace(ServiceDescriptor.Singleton(provider => new ClientAddressProof(
                    Microsoft.Extensions.Options.Options.Create(new WebClientOptions()),
                    provider.GetRequiredService<IOptionsMonitor<OpenIddictServerOptions>>(),
                    provider.GetRequiredService<TimeProvider>()))));
            }
        });
        bench.From = Bff;
        var awa = await bench.SignInWebAsync(Phone());
        var logs = bench.Person.Host.Logs;

        foreach (var fault in withKey ? Faults : ["none"])
        {
            var contact = Email();
            var before = logs.Entries.Count;
            string[] sent = [];
            bench.Proofs = token => sent = Faulty(fault, token, bench.Clock.Now);

            (await bench.RequestCodeAsync(awa, contact, Pass())).AssertBare401();
            (await bench.AddAsync(awa, contact, WrongCode)).AssertBare401();

            Assert.Equal(0, bench.Siteverify.Calls);
            Assert.Empty(await bench.ChallengeRowsAsync(contact));
            var events = logs.Entries.Skip(before).ToList();
            var refusals = events.Count(entry => entry.Message.StartsWith("Person token refused, answered 401: ", StringComparison.Ordinal)
                && entry.Message.Contains("client address proof", StringComparison.Ordinal));
            Assert.True(refusals == 2, $"{fault}: {refusals} refusals logged");
            var secrets = sent.SelectMany(proof => proof.Split('.')).Where(part => part.Length > 20).Append(BrowserA).ToList();
            foreach (var text in events.SelectMany(entry => entry.Texts))
                Assert.DoesNotContain(secrets, secret => text.Contains(secret, StringComparison.Ordinal));
        }

        // The session is sound: only the proof was wrong.
        bench.Behind(BrowserA);
        var sound = await bench.RequestCodeAsync(awa, Email(), Pass());
        Assert.Equal(withKey ? HttpStatusCode.Accepted : HttpStatusCode.Unauthorized, sound.Status);
    }

    /// <summary>Both sides of the 30 seconds of skew, on the host's clock: of the issuance, then of the expiry.</summary>
    [Fact]
    public async Task ADR_ARCH_086_Decision1_AProofIsAcceptedWithinTheClockSkew()
    {
        await using var bench = await Bench.StartAsync(database, day: 4);
        var awa = await bench.SignInWebAsync(Phone());

        foreach (var (issued, accepted) in new[] { (30, true), (31, false), (-89, true), (-90, false) })
        {
            bench.Proofs = token => [TestClientKeys.AddressProof(token, BrowserA, bench.Clock.Now.AddSeconds(issued))];
            var answer = await bench.SendAsync(awa, HttpMethod.Get, PersonRequests.Means, null);
            Assert.True(answer.Status == (accepted ? HttpStatusCode.OK : HttpStatusCode.Unauthorized), $"{issued} s: {(int)answer.Status}");
        }
    }

    /// <summary>
    /// The proof is read for the web client's sessions only: with one, valid for its token or not, a field session and
    /// an anonymous endpoint are answered as without, under their own peer's address.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_086_Decision1_AnyOtherClientAndAnonymousEndpointsIgnoreAProof()
    {
        await using var bench = await Bench.StartAsync(database, day: 5);
        var field = await bench.SignInAsync(Phone());
        const string peer = "203.0.113.9";

        foreach (var key in new[] { TestClientKeys.Web, TestClientKeys.Other })
        {
            bench.Proofs = token =>
                [TestClientKeys.AddressProof(token, BrowserA, bench.Clock.Now, credentials: Es256(key))];
            Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(field, Email(), Pass())).Status);
            Assert.Equal(peer, bench.Siteverify.RemoteIp);
            Assert.Equal(HttpStatusCode.Accepted, await bench.SignInCodeAsync(Email()));
            Assert.Equal(peer, bench.Siteverify.RemoteIp);
        }
    }

    /// <summary>
    /// An authorization that names no application is still an active session (ADR-ARCH-057 decision 4), of no web
    /// client: no proof is asked of it.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision4_ASessionOfNoClientIsActiveAndNeedsNoProof()
    {
        await using var bench = await Bench.StartAsync(database, day: 6);
        var awa = await bench.SignInAsync(Phone());
        await bench.ExecuteAsync("update identity.authorizations set application_id = null where id = @id", ("id", awa.Session.Session));

        Assert.Equal(HttpStatusCode.OK, (await bench.SendAsync(awa, HttpMethod.Get, PersonRequests.Means, null)).Status);
    }

    private static SigningCredentials Es256(ECDsa key) => new(new ECDsaSecurityKey(key), SecurityAlgorithms.EcdsaSha256);

    private static string[] Faulty(string fault, string token, DateTimeOffset now)
    {
        var seconds = now.ToUnixTimeSeconds();
        string Proof(Action<Dictionary<string, object>> change) => TestClientKeys.AddressProof(token, BrowserA, now, change);

        return fault switch
        {
            "missing" => [],
            "two" => [Proof(_ => { }), Proof(_ => { })],
            "too long" => [Proof(claims => claims["padding"] = new string('x', ClientAddressProof.MaximumLength))],
            "not a token" => ["not-a-token"],
            "typ JWT" => [TestClientKeys.AddressProof(token, BrowserA, now, type: "JWT")],
            "typ of a client assertion" => [TestClientKeys.AddressProof(token, BrowserA, now, type: TestClientKeys.AssertionType)],
            "alg HS256" => [TestClientKeys.AddressProof(token, BrowserA, now, credentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestClientKeys.WebPublicKeyPem)), SecurityAlgorithms.HmacSha256))],
            "alg none" => [$"{Base64UrlEncoder.Encode("""{"alg":"none","typ":"client-address+jwt"}""")}.{Proof(_ => { }).Split('.')[1]}."],
            "another issuer" => [Proof(claims => claims["iss"] = "saasbtp-field")],
            "another audience" => [Proof(claims => claims["aud"] = "https://elsewhere.example.test/")],
            "the audience without its slash" => [Proof(claims => claims["aud"] = PersonRequests.Issuer.TrimEnd('/'))],
            "two audiences" => [Proof(claims => claims["aud"] = new[] { PersonRequests.Issuer, "saasbtp-api" })],
            "another key" => [TestClientKeys.AddressProof(token, BrowserA, now, credentials: Es256(TestClientKeys.Other))],
            "another token" => [TestClientKeys.AddressProof(token + "x", BrowserA, now)],
            "no ath" => [Proof(claims => claims.Remove("ath"))],
            "lifetime over 60 s" => [Proof(claims => claims["exp"] = seconds + 61)],
            "expired" => [TestClientKeys.AddressProof(token, BrowserA, now.AddSeconds(-91))],
            "issued in the future" => [TestClientKeys.AddressProof(token, BrowserA, now.AddSeconds(31))],
            "no iat" => [Proof(claims => claims.Remove("iat"))],
            "no exp" => [Proof(claims => claims.Remove("exp"))],
            "no address" => [Proof(claims => claims.Remove("client_address"))],
            "an address with a port" => [Proof(claims => claims["client_address"] = BrowserA + ":443")],
            "a shortened address" => [Proof(claims => claims["client_address"] = "198.51.23")],
            "two addresses" => [Proof(claims => claims["client_address"] = $"6.6.6.6,{BrowserA}")],
            "none" => [Proof(_ => { })],
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, "Unknown fault."),
        };
    }

    /// <summary>The identity host in Development, in process, with the proxy setting given or not.</summary>
    private sealed class ClientAddressHost(string? knownProxy) : WebApplicationFactory<Program>
    {
        private const string PeerHeader = "X-Test-Peer";

        public async Task<string> AddressAsync(string peer, params string[] forwardedFor)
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
