using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The fallback policy and the endpoints it leaves anonymous (#274, ADR-ARCH-057 decisions 3 and 11, ADR-ARCH-059
/// decision 4): each one says so, and is answered without a token, reading none.
/// </summary>
public sealed class AnonymousEndpointTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string ConsoleCookie = "__Host-console=eyJvcGVyYXRvciI6dHJ1ZX0; .AspNetCore.Identity.Application=CfDJ8abc";

    private static readonly string[] Anonymous =
    [
        "/.well-known/jwks",
        "/.well-known/openid-configuration",
        "/api/v1/operator",
        "/api/v1/sign-in/codes",
        "/api/v1/sign-in/stops",
        "/assisted",
        "/check",
        "/connect/authorize",
        "/connect/token",
        "/console/enrol",
        "/console/enrol/options",
        "/console/passkey.js",
        "/console/sign-in",
        "/console/sign-in/options",
        "/delivery-statuses/email",
        "/delivery-statuses/sms",
        "/favicon.ico",
        "/fonts/dm-sans.woff2",
        "/fonts/instrument-sans.woff2",
        "/health/live",
        "/health/ready",
        "/pages.css",
        "/stop",
        "/stop/code",
        "/stop/notice",
        "/stop/page.js",
    ];

    private static readonly string[] Person =
        [
            PersonRequests.Means, PersonRequests.CurrentSession, PersonRequests.OtherSessions, PersonRequests.ContactCodes, PersonRequests.Contacts,
            PersonRequests.ContactRemovals, PersonRequests.ContactChanges, PersonRequests.Factor, PersonRequests.FactorProofs,
            PersonRequests.Recoveries, PersonRequests.PendingRecovery,
        ];

    /// <summary>The operator console's signed-in endpoints, which name its policy (ADR-ARCH-074 decision 8).</summary>
    private static readonly string[] Console = ["/console", "/console/assisted", "/console/disputes", "/console/disputes/{dispute}", "/console/sign-out"];

    /// <summary>A new endpoint that declares itself anonymous, or a person's that does, fails here.</summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision3_EveryAnonymousEndpointSaysSoAndNoOtherIs()
    {
        await using var person = await PersonRequests.StartAsync(database);

        var endpoints = person.Host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .ToLookup(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null, endpoint => "/" + endpoint.RoutePattern.RawText!.Trim('/'));

        Assert.Equal(Anonymous, endpoints[true].Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(Person.Concat(Console).Order(StringComparer.Ordinal), endpoints[false].Distinct().Order(StringComparer.Ordinal));
        var consolePolicy = person.Host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(data => data.Policy == "Console"))
            .Select(endpoint => "/" + endpoint.RoutePattern.RawText!.Trim('/'));
        Assert.Equal(Console, consolePolicy.Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ADR_ARCH_057_Decision3_NoSchemeIsTheDefault()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var schemes = person.Host.Services.GetRequiredService<IAuthenticationSchemeProvider>();

        Assert.Null(await schemes.GetDefaultAuthenticateSchemeAsync());
        Assert.Null(await schemes.GetDefaultChallengeSchemeAsync());
        Assert.Null(await schemes.GetDefaultForbidSchemeAsync());
        Assert.Null(await schemes.GetDefaultSignInSchemeAsync());
        var policies = person.Host.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        var fallback = await policies.GetFallbackPolicyAsync();
        Assert.Equal(["Person"], fallback!.AuthenticationSchemes);
    }

    /// <summary>
    /// Only the host's own keys and issuer are trusted: the handler reads an authority from the configuration
    /// of its scheme, and would then also accept that authority's tokens.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision3_NoConfigurationAddsATrustedIssuer()
    {
        await using var person = await PersonRequests.StartAsync(database, builder =>
        {
            builder.UseSetting("Authentication:Schemes:Person:Authority", "https://elsewhere.example.test/");
            builder.UseSetting("Authentication:Schemes:Person:MetadataAddress", "https://elsewhere.example.test/metadata");
            builder.UseSetting("Authentication:Schemes:Person:ValidIssuer", "https://elsewhere.example.test/");
            builder.UseSetting("Authentication:Schemes:Person:ValidAudience", "elsewhere");
        });

        var options = person.Host.Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get("Person");

        Assert.Null(options.Authority);
        Assert.Null(options.Configuration);
        Assert.Null(options.ConfigurationManager);
        Assert.Equal(PersonRequests.Issuer, options.TokenValidationParameters.ValidIssuer);
        Assert.Null(options.TokenValidationParameters.ValidIssuers);
        Assert.Equal("saasbtp-identity", options.TokenValidationParameters.ValidAudience);
        Assert.Null(options.TokenValidationParameters.ValidAudiences);
        Assert.Equal([person.HostKey.Key.KeyId], options.TokenValidationParameters.IssuerSigningKeys.Select(key => key.KeyId));
        // The public part only.
        Assert.All(
            options.TokenValidationParameters.IssuerSigningKeys,
            key => Assert.ThrowsAny<CryptographicException>(() => Assert.IsType<ECDsaSecurityKey>(key).ECDsa.ExportParameters(includePrivateParameters: true)));
    }

    /// <summary>
    /// Each answer is the same without a token, with a token that is none, with an ended session's, and with a
    /// valid one while the host cannot read a session: no token is read.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision11_EachAnonymousEndpointIsAnsweredWithoutATokenAndReadsNone()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var session = await person.SignInAsync();
        (HttpMethod Method, string Path, HttpStatusCode Expected)[] requests =
        [
            (HttpMethod.Get, "/.well-known/jwks", HttpStatusCode.OK),
            (HttpMethod.Get, "/.well-known/openid-configuration", HttpStatusCode.OK),
            (HttpMethod.Get, "/api/v1/operator", HttpStatusCode.OK),
            (HttpMethod.Post, "/api/v1/sign-in/codes", HttpStatusCode.BadRequest),
            (HttpMethod.Post, "/api/v1/sign-in/stops", HttpStatusCode.BadRequest),
            // The check page, with no return URI configured on this host: refused, never challenged (#317).
            (HttpMethod.Get, "/check?client_id=saasbtp-field&return_uri=https%3A%2F%2Ffield.example.test%2Fcontacts%2Fcheck", HttpStatusCode.BadRequest),
            (HttpMethod.Post, "/check", HttpStatusCode.BadRequest),
            (HttpMethod.Get, Authorization(), HttpStatusCode.OK),
            (HttpMethod.Post, "/connect/token", HttpStatusCode.BadRequest),
            // The providers' callbacks, with no callback secret on this host: refused, never challenged (#265).
            (HttpMethod.Post, "/delivery-statuses/sms", HttpStatusCode.Forbidden),
            (HttpMethod.Post, "/delivery-statuses/email", HttpStatusCode.Forbidden),
            // The stop page, its script, and its posts with no body: never challenged (#284).
            (HttpMethod.Get, "/stop", HttpStatusCode.OK),
            (HttpMethod.Get, "/stop/page.js", HttpStatusCode.OK),
            (HttpMethod.Post, "/stop/notice", HttpStatusCode.BadRequest),
            (HttpMethod.Post, "/stop/code", HttpStatusCode.BadRequest),
            (HttpMethod.Post, "/stop", HttpStatusCode.BadRequest),
            // The assisted requester's page, and its post with no body: never challenged (#286).
            (HttpMethod.Get, "/assisted", HttpStatusCode.OK),
            (HttpMethod.Post, "/assisted", HttpStatusCode.BadRequest),
            // The pages' stylesheet and icon (ADR-ARCH-091).
            (HttpMethod.Get, "/pages.css", HttpStatusCode.OK),
            (HttpMethod.Get, "/favicon.ico", HttpStatusCode.OK),
            (HttpMethod.Get, "/fonts/dm-sans.woff2", HttpStatusCode.OK),
            (HttpMethod.Get, "/fonts/instrument-sans.woff2", HttpStatusCode.OK),
            (HttpMethod.Get, "/health/live", HttpStatusCode.OK),
            (HttpMethod.Get, "/health/ready", HttpStatusCode.OK),
        ];
        await person.ReadAsync("revoke select on identity.authorizations from saasbtp_identity");
        try
        {
            // The control: a person endpoint does read the session.
            Assert.Equal(HttpStatusCode.InternalServerError, (await person.MeansAsync(session.IdentityToken)).Status);
            foreach (var (method, path, expected) in requests)
            {
                foreach (var token in new[] { null, "not-a-token", session.IdentityToken })
                {
                    var answer = await person.SendAsync(method, path, token);
                    Assert.Equal((path, expected), (path, answer.Status));
                    Assert.Empty(answer.Challenges);
                }
            }
        }
        finally
        {
            await person.ReadAsync("grant select on identity.authorizations to saasbtp_identity");
        }
    }

    /// <summary>
    /// The pass-through, the sign-in pages, is reached, with or without the console's cookie, and answers the
    /// same page; the stand-in completes the same way: one code for each request.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_059_Decision4_TheAuthorizationEndpointIgnoresTheConsolesCookie()
    {
        await using var person = await PersonRequests.StartAsync(database);

        var without = await person.SendAsync(HttpMethod.Get, Authorization());
        var with = await person.SendAsync(HttpMethod.Get, Authorization(), cookie: ConsoleCookie);
        Assert.Equal((without.Status, without.Body), (with.Status, with.Body));
        Assert.Equal(HttpStatusCode.OK, with.Status);

        var (account, contact) = await person.SeedAsync();
        person.Client.DefaultRequestHeaders.Add("Cookie", ConsoleCookie);
        var answered = await SignInStandInHost.AuthorizeAsync(person.Client, account, contact);
        person.Client.DefaultRequestHeaders.Remove("Cookie");
        var plain = await SignInStandInHost.AuthorizeAsync(person.Client, account, contact);
        Assert.Equal((HttpStatusCode.Redirect, HttpStatusCode.Redirect), (answered.Status, plain.Status));
        Assert.Equal((true, true), (answered.Code is not null, plain.Code is not null));
    }

    /// <summary>A path nothing serves is not anonymous: refused without a token, not found with one.</summary>
    [Fact]
    public async Task AnUnknownPathIsRefusedWithoutATokenAndNotFoundWithOne()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var session = await person.SignInAsync();

        (await person.SendAsync(HttpMethod.Get, "/api/v1/me/unknown")).AssertBare401();
        Assert.Equal(HttpStatusCode.NotFound, (await person.SendAsync(HttpMethod.Get, "/api/v1/me/unknown", session.IdentityToken)).Status);
    }

    private static string Authorization() =>
        "/connect/authorize?response_type=code&client_id=saasbtp-field&scope=offline_access%20api&state=state"
        + $"&redirect_uri={Uri.EscapeDataString(HostSettings.FieldRedirectUri)}"
        + $"&code_challenge={Base64UrlEncoder.Encode(SHA256.HashData("verifier"u8))}&code_challenge_method=S256";
}
