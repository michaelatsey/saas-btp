namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The token endpoint offers the authorization code and refresh grants only (#271 Done when item 2,
/// ADR-ARCH-059 decision 4, ADR-ARCH-057 decision 2): the superseded contact-code grant and token
/// exchange are not enabled, so OpenIddict refuses them as unsupported (<c>ValidateGrantType</c>,
/// ID2032). Run in Development, where the host accepts http on the loopback.
/// </summary>
[Collection(FieldHostGroup.Name)]
public sealed class TokenRequestTests(FieldHost host)
{
    [Theory]
    [InlineData("urn:saasbtp:grant-type:contact-code")]
    [InlineData("urn:ietf:params:oauth:grant-type:token-exchange")]
    public async Task AGrantTheServerDoesNotEnableIsRefused(string grantType)
    {
        using var client = host.Client();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = grantType,
            ["client_id"] = "saasbtp-field",
            ["contact"] = "person@example.test",
            ["code"] = "123456",
        });

        using var response = await client.PostAsync(new Uri("/connect/token", UriKind.Relative), content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("unsupported_grant_type", document.RootElement.GetProperty("error").GetString());
        Assert.Equal("https://documentation.openiddict.com/errors/ID2032", document.RootElement.GetProperty("error_uri").GetString());
    }
}
