namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The authorization requests OpenIddict refuses before the pass-through (#271 Done when item 3,
/// ADR-ARCH-059 decisions 4 and 14, contract.md §3.1). OpenIddict 7.9.0 answers every refusal of
/// validation locally, never by a redirect: <c>AttachRedirectUri</c> sets no redirect URI on the
/// response of a rejected request, and <c>ProcessLocalErrorResponse</c> writes a 400
/// <c>text/plain</c> body of <c>name:value</c> lines. The identifier in <c>error_uri</c> names the
/// check that refused it.
/// </summary>
[Collection(FieldHostGroup.Name)]
public sealed class AuthorizationRequestTests(FieldHost host)
{
    private const string FieldClient = "saasbtp-field";

    private const string AllScopes = "offline_access api identity sync";

    /// <summary>
    /// The control: OpenIddict reads the client from the database, in the request's unit of work,
    /// accepts the request and hands it to the pass-through, the sign-in pages (#318). This host sets neither
    /// <c>Messages</c> nor the Turnstile settings, so the pages answer 500 with no body, where every refusal of
    /// OpenIddict is a 400 with its own body (<see cref="PassedThrough"/>).
    /// </summary>
    [Fact]
    public async Task AValidRequestPassesOpenIddictAndReachesThePassThrough()
    {
        using var response = await AuthorizeAsync(Request());

        await PassedThrough(response);
    }

    /// <summary>
    /// OpenIddict matches its endpoint with or without a trailing slash, so the unit of work must open
    /// for both: without it, the client lookup is refused by the context's interceptor (500).
    /// </summary>
    [Fact]
    public async Task AValidRequestWithATrailingSlashAlsoRunsInTheUnitOfWork()
    {
        using var client = host.Client();
        var request = Request();
        var query = string.Join('&', request.Select(parameter => $"{Uri.EscapeDataString(parameter.Key)}={Uri.EscapeDataString(parameter.Value)}"));

        using var response = await client.GetAsync(new Uri($"/connect/authorize/?{query}", UriKind.Relative), TestContext.Current.CancellationToken);

        await PassedThrough(response);
    }

    [Theory]
    [InlineData(HostSettings.FieldRedirectUri + "/")]
    [InlineData("https://field.example.test/sign-in/other")]
    [InlineData("https://elsewhere.example.test/sign-in/callback")]
    public async Task ARedirectUriThatIsNotTheRegisteredOneExactlyIsRefused(string redirectUri)
    {
        var request = Request();
        request["redirect_uri"] = redirectUri;

        await AssertRefusedAsync(request, "invalid_request", "ID2043");
    }

    [Fact]
    public async Task ARequestWithoutAPkceChallengeIsRefused()
    {
        var request = Request();
        request.Remove("code_challenge");
        request.Remove("code_challenge_method");

        await AssertRefusedAsync(request, "invalid_request", "ID2054");
    }

    /// <summary>
    /// <c>plain</c> is refused because the host removes it from the server's code challenge methods:
    /// <c>OpenIddictServerOptions.CodeChallengeMethods</c> holds <c>plain</c> and <c>S256</c> by
    /// default, and <c>ValidateCodeChallengeParameters</c> rejects a method outside that set (ID2032).
    /// </summary>
    [Fact]
    public async Task APlainCodeChallengeMethodIsRefused()
    {
        var request = Request();
        request["code_challenge_method"] = "plain";

        await AssertRefusedAsync(request, "invalid_request", "ID2032");
    }

    /// <summary>
    /// <c>sync</c> is a registered scope, so only the client-level permission check refuses it:
    /// <c>ValidateScopePermissions</c>, ID2051.
    /// </summary>
    [Fact]
    public async Task ARegisteredScopeTheClientIsNotPermittedIsRefused()
    {
        var request = Request(FieldHost.ClientWithoutSync);
        request["scope"] = "offline_access api sync";

        await AssertRefusedAsync(request, "invalid_request", "ID2051");
    }

    /// <summary>The same client, asking only for scopes it is permitted: the refusal above is the permission's.</summary>
    [Fact]
    public async Task TheClientWithoutSyncIsAcceptedForItsOwnScopes()
    {
        var request = Request(FieldHost.ClientWithoutSync);
        request["scope"] = "offline_access api";

        using var response = await AuthorizeAsync(request);

        await PassedThrough(response);
    }

    /// <summary>A scope the server does not register, refused at server level (<c>ValidateScopes</c>).</summary>
    [Fact]
    public async Task AnUnregisteredScopeIsRefused()
    {
        var request = Request();
        request["scope"] = "offline_access api email";

        await AssertRefusedAsync(request, "invalid_scope", "ID2052");
    }

    /// <summary>
    /// <c>openid</c>, which OpenIddict enables by default and lets every client ask for without a
    /// permission, is not a scope of the identity service (#271 Scope, ADR-ARCH-059 decision 5): the host
    /// removes it, so <c>ValidateScopes</c> refuses it.
    /// </summary>
    [Fact]
    public async Task TheOpenIdScopeIsRefused()
    {
        var request = Request();
        request["scope"] = "openid offline_access api";

        await AssertRefusedAsync(request, "invalid_scope", "ID2052");
    }

    /// <summary>
    /// A challenge without a method is <c>plain</c> (RFC 7636 §4.3): <c>ValidateCodeChallengeParameters</c>
    /// refuses it, ID2029, because <c>plain</c> is not among the server's methods.
    /// </summary>
    [Fact]
    public async Task AChallengeWithoutAMethodIsRefused()
    {
        var request = Request();
        request.Remove("code_challenge_method");

        await AssertRefusedAsync(request, "invalid_request", "ID2029");
    }

    /// <summary>An interactive endpoint answers an unknown client <c>invalid_request</c> (<c>ValidateClientId</c>).</summary>
    [Fact]
    public async Task AnUnknownClientIsRefused()
    {
        await AssertRefusedAsync(Request("unknown-client"), "invalid_request", "ID2052");
    }

    private async Task AssertRefusedAsync(Dictionary<string, string> request, string error, string identifier)
    {
        using var response = await AuthorizeAsync(request);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        var parameters = Parameters(body);
        Assert.Equal(error, parameters.GetValueOrDefault("error"));
        Assert.Equal($"https://documentation.openiddict.com/errors/{identifier}", parameters.GetValueOrDefault("error_uri"));
    }

    private async Task<HttpResponseMessage> AuthorizeAsync(Dictionary<string, string> request)
    {
        using var client = host.Client();
        var query = string.Join('&', request.Select(parameter => $"{Uri.EscapeDataString(parameter.Key)}={Uri.EscapeDataString(parameter.Value)}"));

        return await client.GetAsync(new Uri($"/connect/authorize?{query}", UriKind.Relative), TestContext.Current.CancellationToken);
    }

    /// <summary>A request the field application would send, with an S256 challenge (RFC 7636 §4.2).</summary>
    private static Dictionary<string, string> Request(string clientId = FieldClient)
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));

        return new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = clientId,
            ["redirect_uri"] = HostSettings.FieldRedirectUri,
            ["scope"] = AllScopes,
            ["state"] = Base64Url(RandomNumberGenerator.GetBytes(16)),
            ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["code_challenge_method"] = "S256",
        };
    }

    /// <summary>The <c>name:value</c> lines of OpenIddict's local error body, split at the first colon.</summary>
    private static Dictionary<string, string> Parameters(string body) =>
        body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(':', 2))
            .Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0], parts => parts[1]);

    private static string Base64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The request reached the sign-in pages: on this host, without their settings, 500 with no body.</summary>
    private static async Task PassedThrough(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
}
