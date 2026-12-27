using System.Net;

namespace SaasBtp.Api.IntegrationTests;

/// <summary>
/// The issuer, the audience and the JWKS address are configuration of each environment
/// (ADR-ARCH-038 decision 8). With one of them missing, or an issuer or a JWKS address that is not
/// an absolute https URI, or an audience other than the API's own (ADR-ARCH-043 decision 1), every request
/// is answered 500, liveness included, and the failure names the setting: a host set to the identity
/// host's audience accepts none of its tokens.
/// </summary>
public sealed class AccessTokenOptionsTests
{
    [Theory]
    [InlineData("AccessToken:Issuer", "")]
    [InlineData("AccessToken:Audience", "")]
    [InlineData("AccessToken:Audience", "saasbtp-identity")]
    [InlineData("AccessToken:Audience", "authenticated")]
    [InlineData("AccessToken:JwksUri", "")]
    [InlineData("AccessToken:Issuer", "http://id.issuer.test/")]
    [InlineData("AccessToken:JwksUri", "http://id.issuer.test/.well-known/jwks")]
    [InlineData("AccessToken:JwksUri", "/.well-known/jwks")]
    public async Task EveryRequestIsAnswered500WithAnInvalidSetting(string key, string value)
    {
        using var logs = new CapturedLogs();
        await using var api = new Api(new ApiFactory(databaseConnectionString: "", logs)
        {
            Settings = new Dictionary<string, string> { [key] = value },
        });

        Assert.Equal(HttpStatusCode.InternalServerError, await api.StatusAsync("/health/live", token: null));
        Assert.Contains(logs.Entries, entry =>
            entry.Contains("OptionsValidationException", StringComparison.Ordinal)
            && entry.Contains(key, StringComparison.Ordinal));
    }
}
