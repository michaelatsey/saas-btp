using static SaasBtp.Identity.IntegrationTests.SignInStandInHost;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The web client <c>saasbtp-web</c> at the token endpoint, on the identity host's real pipeline (#320,
/// ADR-ARCH-059 decisions 6 and 14, rows "The BFF's authentication", "PKCE" and "Permissions"; contract.md
/// §3.1 and §6). Each code comes from an authorization request the host validated, with an S256 challenge
/// and the web client's scopes, <c>offline_access api identity</c>; each refused case has a fresh code of
/// its own, so that it is refused for its own cause and not for a code already used. The client assertions
/// are signed with the test key pair (<see cref="TestClientKeys"/>) and name the host's issuer as their
/// audience (RFC 7523 §3).
/// </summary>
public sealed class WebClientExchangeTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string WebScopes = "offline_access api identity";

    private const string Audience = PersonRequests.Issuer;

    private string Identity => database.Migrated.Database.IdentityConnectionString;

    /// <summary>
    /// contract.md §3.1, the code exchange, for <c>saasbtp-web</c> with a valid assertion. The host runs on the
    /// test's clock, so that <c>expires_in</c> is the access token's whole lifetime, and the assertion is dated
    /// by that clock.
    /// </summary>
    [Fact]
    public async Task ContractSection3_1_TheExchangeWithAValidAssertionGivesTheSessionsTokensForTheApiOnly()
    {
        var clock = new SignInCodeRequestTests.SettableClock(new DateTimeOffset(2050, 6, 1, 8, 0, 0, TimeSpan.Zero));
        await using var host = new SignInStandInHost(Identity, clock);
        using var client = await host.StartAsync();
        var (account, contact) = await SeedAsync();

        var (status, body) = await ExchangeAsync(client, await AuthorizeWebAsync(client, account, contact), Assertion(now: clock.Now));

        Assert.Equal(HttpStatusCode.OK, status);
        var answer = body!.Value;
        Assert.Equal("Bearer", answer.GetProperty("token_type").GetString());
        Assert.Equal(600, answer.GetProperty("expires_in").GetInt32());
        Assert.Equal(["api", "identity", "offline_access"], answer.GetProperty("scope").GetString()!.Split(' ').Order(StringComparer.Ordinal));
        Assert.NotEmpty(answer.GetProperty("refresh_token").GetString()!);
        var token = await ValidatedAsync(client, answer, lifetime: false);
        Assert.Equal(["saasbtp-api"], token.Audiences);
        Assert.Equal(account.ToString(), token.Subject);
        Assert.Equal(TestClientKeys.WebClientId, token.GetClaim("client_id").Value);
        Assert.Equal(clock.Now.UtcDateTime, token.IssuedAt);
        Assert.Equal(TimeSpan.FromMinutes(10), token.ValidTo - token.IssuedAt);
    }

    /// <summary>
    /// ADR-ARCH-059 decision 14, "The BFF's authentication": a confidential client authenticates at the token
    /// endpoint, so OpenIddict refuses the exchange before it reads the code: <c>invalid_client</c>, with 401
    /// as RFC 6749 §5.2 allows, and, for an assertion issued for another audience, <c>invalid_grant</c> with
    /// ID2094 ("doesn't contain any valid audience"). An assertion typed <c>JWT</c> rather than
    /// <c>client-authentication+jwt</c> is refused too (<see cref="TestClientKeys.AssertionType"/>).
    /// </summary>
    [Theory]
    [InlineData("none", HttpStatusCode.Unauthorized, "invalid_client")]
    [InlineData("signed by another key", HttpStatusCode.Unauthorized, "invalid_client")]
    [InlineData("expired", HttpStatusCode.Unauthorized, "invalid_client")]
    [InlineData("typed JWT", HttpStatusCode.Unauthorized, "invalid_client")]
    [InlineData("for another audience", HttpStatusCode.BadRequest, "invalid_grant")]
    [InlineData("naming another client", HttpStatusCode.Unauthorized, "invalid_client")]
    [InlineData("a client secret instead", HttpStatusCode.Unauthorized, "invalid_client")]
    public async Task ADR_ARCH_059_Decision14_TheExchangeWithoutAValidAssertionIsRefused(
        string assertion, HttpStatusCode refusal, string error)
    {
        await using var host = new SignInStandInHost(Identity);
        using var client = await host.StartAsync();
        var (account, contact) = await SeedAsync();
        var authorization = await AuthorizeWebAsync(client, account, contact);
        AssertIssuedACode(authorization);

        var (status, body) = await ExchangeAsync(client, authorization, InvalidCredentials(assertion));

        Assert.Equal((refusal, error), (status, body?.GetProperty("error").GetString()));
        if (assertion == "for another audience")
            Assert.Equal("https://documentation.openiddict.com/errors/ID2094", body!.Value.GetProperty("error_uri").GetString());
        // The same code, with a valid assertion: the refusal was the assertion's, and the code was not used.
        Assert.Equal(HttpStatusCode.OK, (await ExchangeAsync(client, authorization, Assertion())).Status);
    }

    /// <summary>
    /// ADR-ARCH-059 decision 14, "PKCE": the verifier is required, and must be the challenge's. Each case has a
    /// code the host issued, and is refused by the verifier's own check: <c>invalid_request</c> naming the
    /// missing <c>code_verifier</c>, or <c>invalid_grant</c> naming the verifier that does not match.
    /// </summary>
    [Theory]
    [InlineData(null, "invalid_request", "ID2054")]
    [InlineData("wrong", "invalid_grant", "ID2052")]
    public async Task ADR_ARCH_059_Decision14_TheExchangeWithoutTheVerifierOrWithAWrongOneIsRefused(
        string? verifier, string error, string identifier)
    {
        await using var host = new SignInStandInHost(Identity);
        using var client = await host.StartAsync();
        var (account, contact) = await SeedAsync();
        var authorization = await AuthorizeWebAsync(client, account, contact);
        AssertIssuedACode(authorization);
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = TestClientKeys.WebClientId,
            ["redirect_uri"] = HostSettings.WebRedirectUri,
            ["code"] = authorization.Code!,
        };
        if (verifier is not null)
            form["code_verifier"] = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        foreach (var (name, value) in Assertion())
            form[name] = value;

        var (status, body) = await TokenAsync(client, form);

        Assert.Equal((HttpStatusCode.BadRequest, error), (status, body?.GetProperty("error").GetString()));
        Assert.Equal($"https://documentation.openiddict.com/errors/{identifier}", body!.Value.GetProperty("error_uri").GetString());
        Assert.Contains("code_verifier", body.Value.GetProperty("error_description").GetString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A code is redeemed only by the client it was issued to: the field client's code presented by the web
    /// client with a valid assertion, and the web client's code presented by the field client, are refused.
    /// </summary>
    [Fact]
    public async Task ACodeIssuedToOneClientIsRefusedToTheOther()
    {
        await using var host = new SignInStandInHost(Identity);
        using var client = await host.StartAsync();
        var (account, contact) = await SeedAsync();
        var field = await AuthorizeAsync(client, account, contact);
        var web = await AuthorizeWebAsync(client, account, contact);
        AssertIssuedACode(field);
        AssertIssuedACode(web);

        var asWeb = await ExchangeAsync(client, field with { ClientId = TestClientKeys.WebClientId }, Assertion());
        var asField = await ExchangeAsync(client, web with { ClientId = SignInStandInHost.ClientId });

        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (asWeb.Status, asWeb.Body?.GetProperty("error").GetString()));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (asField.Status, asField.Body?.GetProperty("error").GetString()));
    }

    /// <summary>
    /// contract.md §6: the web application's server is authenticated with <c>private_key_jwt</c> at every
    /// request to the token endpoint, its refreshes included: a refresh token taken from the BFF's session
    /// store is of no use without the BFF's private key. A refresh refused for its client is refused before
    /// the token is read, so the same token is then refreshed with a valid assertion.
    /// </summary>
    [Fact]
    public async Task ContractSection6_ARefreshWithoutAValidAssertionIsRefused()
    {
        await using var host = new SignInStandInHost(Identity);
        using var client = await host.StartAsync();
        var (account, contact) = await SeedAsync();
        var (_, exchanged) = await ExchangeAsync(client, await AuthorizeWebAsync(client, account, contact), Assertion());
        var refreshToken = exchanged!.Value.GetProperty("refresh_token").GetString()!;
        var accessToken = exchanged.Value.GetProperty("access_token").GetString()!;

        var none = await RefreshAsync(client, refreshToken, credentials: new Dictionary<string, string>());
        var otherKey = await RefreshAsync(client, refreshToken, credentials: Assertion(TestClientKeys.Other));
        var (status, body) = await RefreshAsync(client, refreshToken, credentials: Assertion());

        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), (none.Status, none.Body?.GetProperty("error").GetString()));
        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_client"), (otherKey.Status, otherKey.Body?.GetProperty("error").GetString()));
        Assert.Equal(HttpStatusCode.OK, status);
        var answer = body!.Value;
        Assert.NotEqual(refreshToken, answer.GetProperty("refresh_token").GetString());
        Assert.NotEqual(accessToken, answer.GetProperty("access_token").GetString());
        var refreshed = await ValidatedAsync(client, answer);
        Assert.Equal(["saasbtp-api"], refreshed.Audiences);
        Assert.Equal(account.ToString(), refreshed.Subject);
    }

    /// <summary>
    /// ADR-ARCH-059 decision 14, "Permissions": <c>sync</c> is not the web client's, so a refresh for it is
    /// refused by the client's scope permission (<c>ValidateScopePermissions</c>, ID2051).
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_059_Decision14_ARefreshForSyncIsRefused()
    {
        await using var host = new SignInStandInHost(Identity);
        using var client = await host.StartAsync();
        var (account, contact) = await SeedAsync();
        var (_, exchanged) = await ExchangeAsync(client, await AuthorizeWebAsync(client, account, contact), Assertion());

        var (status, body) = await RefreshAsync(client, exchanged!.Value.GetProperty("refresh_token").GetString()!, Assertion(), "sync");

        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), (status, body?.GetProperty("error").GetString()));
        Assert.Equal("https://documentation.openiddict.com/errors/ID2051", body!.Value.GetProperty("error_uri").GetString());
    }

    /// <summary>
    /// ADR-ARCH-059 decision 14, "Permissions": a grant outside the web client's permissions is refused, with a
    /// valid assertion. The server enables only the authorization code and refresh token grants, both the web
    /// client's, so every other grant is refused at server level (<c>ValidateGrantType</c>, ID2032).
    /// </summary>
    [Theory]
    [InlineData("client_credentials")]
    [InlineData("password")]
    [InlineData("urn:ietf:params:oauth:grant-type:token-exchange")]
    [InlineData("urn:ietf:params:oauth:grant-type:device_code")]
    public async Task ADR_ARCH_059_Decision14_AGrantOutsideThePermissionsIsRefused(string grantType)
    {
        await using var host = new SignInStandInHost(Identity);
        using var client = await host.StartAsync();
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = grantType,
            ["client_id"] = TestClientKeys.WebClientId,
            ["scope"] = "api",
            ["username"] = "person@example.test",
            ["password"] = "123456",
        };
        foreach (var (name, value) in Assertion())
            form[name] = value;

        var (status, body) = await TokenAsync(client, form);

        Assert.Equal((HttpStatusCode.BadRequest, "unsupported_grant_type"), (status, body?.GetProperty("error").GetString()));
        Assert.Equal("https://documentation.openiddict.com/errors/ID2032", body!.Value.GetProperty("error_uri").GetString());
    }

    /// <summary>The authorization request was answered with a redirect carrying a code.</summary>
    private static void AssertIssuedACode(StandInAuthorization authorization)
    {
        Assert.Equal(HttpStatusCode.Redirect, authorization.Status);
        Assert.False(string.IsNullOrEmpty(authorization.Code), "The authorization request issued no code.");
    }

    private static Task<StandInAuthorization> AuthorizeWebAsync(HttpClient client, Guid account, string contact) =>
        AuthorizeAsync(client, account, contact, WebScopes, TestClientKeys.WebClientId, HostSettings.WebRedirectUri);

    private static Dictionary<string, string> Assertion(ECDsa? key = null, DateTimeOffset? now = null) => new()
    {
        ["client_assertion_type"] = TestClientKeys.JwtBearer,
        ["client_assertion"] = TestClientKeys.Assertion(Audience, key, now: now),
    };

    private static Dictionary<string, string> InvalidCredentials(string assertion) => assertion switch
    {
        "none" => [],
        "signed by another key" => Assertion(TestClientKeys.Other),
        "expired" => Credentials(TestClientKeys.Assertion(Audience, now: DateTimeOffset.UtcNow.AddHours(-1))),
        "typed JWT" => Credentials(TestClientKeys.Assertion(Audience, type: "JWT")),
        "for another audience" => Credentials(TestClientKeys.Assertion("https://elsewhere.example.test/")),
        "naming another client" => Credentials(TestClientKeys.Assertion(Audience, client: SignInStandInHost.ClientId)),
        "a client secret instead" => new() { ["client_secret"] = "not-a-secret-of-this-client" },
        _ => throw new ArgumentOutOfRangeException(nameof(assertion), assertion, null),
    };

    private static Dictionary<string, string> Credentials(string assertion) => new()
    {
        ["client_assertion_type"] = TestClientKeys.JwtBearer,
        ["client_assertion"] = assertion,
    };

    private static Task<(HttpStatusCode Status, JsonElement? Body)> RefreshAsync(
        HttpClient client, string refreshToken, Dictionary<string, string> credentials, string? scope = null)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = TestClientKeys.WebClientId,
            ["refresh_token"] = refreshToken,
        };
        if (scope is not null)
            form["scope"] = scope;
        foreach (var (name, value) in credentials)
            form[name] = value;

        return TokenAsync(client, form);
    }

    /// <summary>The access token of <paramref name="answer"/>, validated against the host's keys; its lifetime against the real clock unless <paramref name="lifetime"/> is false (a host on the test's clock).</summary>
    private static async Task<JsonWebToken> ValidatedAsync(HttpClient client, JsonElement answer, bool lifetime = true)
    {
        var keys = new JsonWebKeySet(await client.GetStringAsync(new Uri("/.well-known/jwks", UriKind.Relative), TestContext.Current.CancellationToken));
        var validated = await new JsonWebTokenHandler().ValidateTokenAsync(
            answer.GetProperty("access_token").GetString(),
            new TokenValidationParameters
            {
                IssuerSigningKeys = keys.GetSigningKeys(),
                ValidIssuer = PersonRequests.Issuer,
                ValidAudience = "saasbtp-api",
                ValidTypes = ["at+jwt"],
                ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
                ValidateLifetime = lifetime,
            });
        Assert.True(validated.IsValid, validated.Exception?.Message);
        return (JsonWebToken)validated.SecurityToken;
    }

    private async Task<(Guid Account, string Contact)> SeedAsync()
    {
        var email = $"awa.{Guid.NewGuid():N}@example.ci";
        return (await IdentityAccounts.SeedAsync(Identity, DateTimeOffset.UtcNow, new SeededContact("email", email, email.ToUpperInvariant())), email);
    }
}
