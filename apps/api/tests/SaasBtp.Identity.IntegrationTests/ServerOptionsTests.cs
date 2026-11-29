namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The server settings of #271's Scope that no request reaches yet, read from the resolved options:
/// the audiences registered with <c>RegisterAudiences</c> (<c>OpenIddictServerOptions.Audiences</c>,
/// ADR-ARCH-057 decision 1), access tokens signed and not encrypted (ADR-ARCH-044 decision 1), and the
/// token endpoint in pass-through (<c>OpenIddictServerAspNetCoreOptions.EnableTokenEndpointPassthrough</c>,
/// set by <c>OpenIddictServerAspNetCoreBuilder.EnableTokenEndpointPassthrough</c>, OpenIddict 7.9.0).
/// </summary>
public sealed class ServerOptionsTests
{
    [Fact]
    public void TheServerRegistersExactlyTheTwoAudiences()
    {
        using var server = InProcessServer.Start(TestCertificates.Signing());

        Assert.Equal(["saasbtp-api", "saasbtp-identity"], server.Options.Audiences.Order());
    }

    [Fact]
    public void AccessTokensAreNotEncrypted()
    {
        using var server = InProcessServer.Start(TestCertificates.Signing());

        Assert.True(server.Options.DisableAccessTokenEncryption);
    }

    [Fact]
    public void TheAuthorizationAndTokenEndpointsRunInPassThrough()
    {
        using var server = InProcessServer.Start(TestCertificates.Signing());

        Assert.True(server.AspNetCoreOptions.EnableAuthorizationEndpointPassthrough);
        Assert.True(server.AspNetCoreOptions.EnableTokenEndpointPassthrough);
    }
}
