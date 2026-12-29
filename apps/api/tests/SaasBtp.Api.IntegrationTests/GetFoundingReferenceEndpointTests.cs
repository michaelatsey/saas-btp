using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace SaasBtp.Api.IntegrationTests;

/// <summary>
/// The Host proofs of BP001-AC-25 (contract.md §7) on <c>POST /api/v1/founding-references</c>: its answers and their
/// bodies (contract.md §2, ADR-ARCH-040) on the production validation path, with a database migrated by the runner and the
/// API connected as <c>saasbtp_api</c>. xUnit runs the class's tests one after another, so the row counts, read as the
/// container's superuser, change only by the request under test.
/// </summary>
public sealed class GetFoundingReferenceEndpointTests(FoundingDatabase database) : IClassFixture<FoundingDatabase>, IDisposable
{
    private const string Path = "/api/v1/founding-references";

    private readonly TestKey _key = new("published");

    private readonly CapturedLogs _logs = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BP001_AC_25_AReferenceIsAnswered200WithTheThreeProperties()
    {
        await using var api = Start();
        var token = Sign(TestTokens.Claims());
        var proposed = Guid.CreateVersion7();

        using var first = await PostAsync(api, Body(proposed), token);
        using var again = await PostAsync(api, Body(Guid.CreateVersion7()), token);

        var expected = $$"""{"id":"{{proposed:D}}","organization":null,"previousOrganizations":[]}""";
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, again.StatusCode));
        Assert.Equal(expected, await first.Content.ReadAsStringAsync(Token));
        Assert.Equal(expected, await again.Content.ReadAsStringAsync(Token));
    }

    /// <summary>Nothing is founded, so the bound of ADR-ARCH-038 decision 6 does not apply: any valid token is accepted.</summary>
    [Fact]
    public async Task BP001_AC_25_AValidTokenOlderThanTheFoundingsBoundIsAccepted()
    {
        await using var api = Start();
        var claims = TestTokens.Claims();
        var issuedAt = TestTokens.Floor(DateTimeOffset.UtcNow) - 1800;
        claims["iat"] = issuedAt;
        claims["exp"] = issuedAt + 3600;

        using var response = await PostAsync(api, Body(Guid.CreateVersion7()), Sign(claims));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task BP001_AC_25_WithoutATokenTheAnswerIs401AndNothingIsWritten()
    {
        await using var api = Start();
        var before = await database.AccessRowsAsync();

        using var response = await PostAsync(api, Body(Guid.CreateVersion7()), token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.ToString());
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
        Assert.Equal(before, await database.AccessRowsAsync());
    }

    [Theory]
    [InlineData("not json", "body unreadable")]
    [InlineData("null", "body unreadable")]
    [InlineData("{}", "proposedId not a UUID")]
    [InlineData("""{"proposedId":null}""", "proposedId not a UUID")]
    [InlineData("""{"proposedId":"not-a-uuid"}""", "body not bound")]
    [InlineData("""{"proposedId":"019b6a00-0000-7000-8000-000000000001","follows":"not-a-uuid"}""", "body not bound")]
    [InlineData("""{"proposedId":"019b6a00-0000-7000-8000-000000000001"}""", "body not JSON", "text/plain")]
    public async Task BP001_AC_25_ABodyThatCannotBeReadOrBoundIsAnswered400AndNothingIsWritten(
        string body, string reason, string mediaType = "application/json")
    {
        await using var api = Start();
        var token = Sign(TestTokens.Claims());
        var before = await database.AccessRowsAsync();

        using var response = await PostAsync(api, body, token, mediaType);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
        Assert.Equal(before, await database.AccessRowsAsync());
        Assert.Contains(_logs.Entries, entry => entry.Contains($"answered 400: {reason}", StringComparison.Ordinal));
    }

    /// <summary>The 422 of each field, byte for byte as ADR-ARCH-040 decision 4 writes it, whatever the field's fault.</summary>
    [Theory]
    [InlineData(true, false, "\"proposedId\":[\"The proposed reference must be a UUIDv7.\"]")]
    [InlineData(false, true, "\"follows\":[\"The reference to follow must be one of yours.\"]")]
    [InlineData(false, false, "\"follows\":[\"The reference to follow must be one of yours.\"]")]
    public async Task BP001_AC_25_AFieldAtFaultIsAnswered422AndNothingIsWritten(bool proposedAtFault, bool followsNotVersion7, string errors)
    {
        await using var api = Start();
        var token = Sign(TestTokens.Claims());
        var before = await database.AccessRowsAsync();
        var body = proposedAtFault
            ? Body(Guid.NewGuid())
            : Body(Guid.CreateVersion7(), followsNotVersion7 ? Guid.NewGuid() : Guid.CreateVersion7());

        using var response = await PostAsync(api, body, token);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.ToString());
        Assert.Equal(
            $$$"""{"type":"https://tools.ietf.org/html/rfc4918#section-11.2","title":"One or more validation errors occurred.","status":422,"errors":{{{{errors}}}}}""",
            await response.Content.ReadAsStringAsync(Token));
        Assert.Equal(before, await database.AccessRowsAsync());
    }

    /// <summary>The 409 has the founding's own body: only that the reference is in use.</summary>
    [Fact]
    public async Task BP001_AC_25_AProposalThatIsAnotherAccountsReferenceIsAnswered409AndNothingIsWritten()
    {
        await using var api = Start();
        var proposed = Guid.CreateVersion7();
        using var theirs = await PostAsync(api, Body(proposed), Sign(TestTokens.Claims()));
        Assert.Equal(HttpStatusCode.OK, theirs.StatusCode);
        var token = Sign(TestTokens.Claims());
        var before = await database.AccessRowsAsync();

        using var response = await PostAsync(api, Body(proposed), token);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.ToString());
        Assert.Equal(
            """{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.10","title":"The reference is in use.","status":409}""",
            await response.Content.ReadAsStringAsync(Token));
        Assert.Equal(before, await database.AccessRowsAsync());
    }

    public void Dispose()
    {
        _key.Dispose();
        _logs.Dispose();
    }

    private static string Body(Guid proposed, Guid? follows = null) =>
        JsonSerializer.Serialize(follows is null
            ? new Dictionary<string, object> { ["proposedId"] = proposed }
            : new Dictionary<string, object> { ["proposedId"] = proposed, ["follows"] = follows });

    private static async Task<HttpResponseMessage> PostAsync(
        ApiFactory api, string body, string? token, string mediaType = "application/json")
    {
        using var client = api.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Path, UriKind.Relative))
        {
            Content = new StringContent(body, Encoding.UTF8, mediaType),
        };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(request, Token);
    }

    /// <summary>Signs <paramref name="claims"/>, their session open.</summary>
    private string Sign(Dictionary<string, object> claims) => database.Sign(claims, _key);

    private ApiFactory Start() => new(database.Api, _logs) { Jwks = new TestJwks(_key) };
}
