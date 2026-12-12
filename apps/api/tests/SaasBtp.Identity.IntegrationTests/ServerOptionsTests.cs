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

    /// <summary>ADR-ARCH-059 decision 9: the sync audience, once configured, is registered with the two others.</summary>
    [Fact]
    public void TheServerRegistersTheConfiguredSyncAudienceToo()
    {
        using var server = InProcessServer.Start("https://sync.example.test", TestCertificates.Signing());

        Assert.Equal(["https://sync.example.test", "saasbtp-api", "saasbtp-identity"], server.Options.Audiences.Order(StringComparer.Ordinal));
    }

    /// <summary>ADR-ARCH-044 decisions 3 and 4: rolling, 30 seconds of leeway, 30 days that no refresh extends.</summary>
    [Fact]
    public void RefreshTokensRollForThirtyDaysThatNoRefreshExtends()
    {
        using var server = InProcessServer.Start(TestCertificates.Signing());

        Assert.False(server.Options.DisableRollingRefreshTokens);
        Assert.Equal(TimeSpan.FromSeconds(30), server.Options.RefreshTokenReuseLeeway);
        Assert.Equal(TimeSpan.FromDays(30), server.Options.RefreshTokenLifetime);
        Assert.True(server.Options.DisableSlidingRefreshTokenExpiration);
    }

    [Fact]
    public void AccessTokensAreNotEncrypted()
    {
        using var server = InProcessServer.Start(TestCertificates.Signing());

        Assert.True(server.Options.DisableAccessTokenEncryption);
    }

    /// <summary>ADR-ARCH-044 for the access token; OpenIddict's default, kept, for the code (ADR-ARCH-059 decision 4).</summary>
    [Fact]
    public void AnAccessTokenLastsTenMinutesAndAnAuthorizationCodeFive()
    {
        using var server = InProcessServer.Start(TestCertificates.Signing());

        Assert.Equal(TimeSpan.FromMinutes(10), server.Options.AccessTokenLifetime);
        Assert.Equal(TimeSpan.FromMinutes(5), server.Options.AuthorizationCodeLifetime);
    }

    [Fact]
    public void TheAuthorizationAndTokenEndpointsRunInPassThrough()
    {
        using var server = InProcessServer.Start(TestCertificates.Signing());

        Assert.True(server.AspNetCoreOptions.EnableAuthorizationEndpointPassthrough);
        Assert.True(server.AspNetCoreOptions.EnableTokenEndpointPassthrough);
    }
}
