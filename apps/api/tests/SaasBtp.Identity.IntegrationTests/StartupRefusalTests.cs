namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The settings the host refuses to start with (#271 Done when item 4; ADR-ARCH-044 decisions 1 and
/// 6, ADR-ARCH-060; the maintainer's decisions in #271). Each host is run to its end and sent no request, so a
/// refusal proved here happens at start, not at a first request: OpenIddict checks its credentials
/// when its options are first created (<c>OpenIddictServerConfiguration.PostConfigure</c>), and the
/// host creates them at start (<c>ValidateOnStart</c>). Every case is given every other required
/// setting, so that it fails on its own cause only.
/// </summary>
public sealed class StartupRefusalTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>The control: with valid settings the host starts in Production and is live.</summary>
    [Fact]
    public async Task InProductionTheHostStartsWithValidSettings()
    {
        using var timeout = NewTimeout();

        using var host = await IsolatedHost.StartAsync("Production", timeout.Token, HostSettings.Valid());
        using var client = new HttpClient { BaseAddress = host.Address };
        using var response = await client.GetAsync(new Uri("/health/live", UriKind.Relative), timeout.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>ID0085: OpenIddict checks the encryption credentials before the signing ones.</summary>
    [Fact]
    public async Task InProductionTheHostRefusesToStartWithNoCertificate()
    {
        var settings = HostSettings.Valid();
        settings.Remove(HostSettings.SigningCertificate(0));
        settings.Remove(HostSettings.EncryptionCertificate(0));

        await AssertRefusedAsync("Production", settings, "At least one encryption key must be registered in the OpenIddict server options.");
    }

    /// <summary>ID0086.</summary>
    [Fact]
    public async Task InProductionTheHostRefusesToStartWithNoSigningCertificate()
    {
        var settings = HostSettings.Valid();
        settings.Remove(HostSettings.SigningCertificate(0));

        await AssertRefusedAsync("Production", settings, "At least one asymmetric signing key must be registered in the OpenIddict server options.");
    }

    /// <summary>
    /// The host's equivalent of ID0088 for its signing keys (ADR-ARCH-060), in every environment: an
    /// expired certificate is not registered, and with no other one the host refuses to start rather
    /// than sign with nothing, or with an ephemeral key.
    /// </summary>
    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task TheHostRefusesToStartWithOnlyExpiredSigningCertificates(string environment)
    {
        var settings = HostSettings.Valid();
        settings[HostSettings.SigningCertificate(0)] = TestCertificates.Signing(
            notBefore: DateTimeOffset.UtcNow.AddYears(-2), notAfter: DateTimeOffset.UtcNow.AddDays(-1)).Bundle;

        await AssertRefusedAsync(environment, settings, "Identity:SigningCertificates holds no certificate valid now");
    }

    /// <summary>A certificate not valid yet cannot sign either: alone, it refuses the start.</summary>
    [Fact]
    public async Task TheHostRefusesToStartWithOnlyASigningCertificateNotValidYet()
    {
        var settings = HostSettings.Valid();
        settings[HostSettings.SigningCertificate(0)] = TestCertificates.Signing(notBefore: DateTimeOffset.UtcNow.AddDays(1)).Bundle;

        await AssertRefusedAsync("Production", settings, "Identity:SigningCertificates holds no certificate valid now");
    }

    /// <summary>ID0087: encryption keeps OpenIddict's X.509 path and its own refusal (ADR-ARCH-060).</summary>
    [Fact]
    public async Task InProductionTheHostRefusesToStartWithNoValidEncryptionCertificate()
    {
        var settings = HostSettings.Valid();
        settings[HostSettings.EncryptionCertificate(0)] = TestCertificates.Encryption(
            notBefore: DateTimeOffset.UtcNow.AddYears(-2), notAfter: DateTimeOffset.UtcNow.AddDays(-1)).Bundle;

        await AssertRefusedAsync("Production", settings, "When using X.509 encryption credentials, at least one of the registered certificates must be valid.");
    }

    [Fact]
    public async Task InProductionTheHostRefusesToStartWithADevelopmentSigningCertificate()
    {
        var settings = HostSettings.Valid();
        settings[HostSettings.SigningCertificate(0)] = TestCertificates.Signing(subject: TestCertificates.DevelopmentSigningSubject).Bundle;

        await AssertRefusedAsync("Production", settings, "Identity:SigningCertificates:0");
    }

    [Fact]
    public async Task InProductionTheHostRefusesToStartWithADevelopmentEncryptionCertificate()
    {
        var settings = HostSettings.Valid();
        settings[HostSettings.EncryptionCertificate(0)] = TestCertificates.Encryption(TestCertificates.DevelopmentEncryptionSubject).Bundle;

        await AssertRefusedAsync("Production", settings, "Identity:EncryptionCertificates:0");
    }

    [Fact]
    public async Task InProductionTheHostRefusesToStartWithoutTheFieldClientRedirectUri()
    {
        var settings = HostSettings.Valid();
        settings.Remove(HostSettings.RedirectUri);

        await AssertRefusedAsync("Production", settings, "Identity:FieldClient:RedirectUri");
    }

    [Theory]
    [InlineData("http://field.example.test/sign-in/callback")]
    [InlineData("https://field.example.test/sign-in/callback#fragment")]
    [InlineData("/sign-in/callback")]
    public async Task InProductionTheHostRefusesToStartWithAnInvalidFieldClientRedirectUri(string redirectUri)
    {
        var settings = HostSettings.Valid();
        settings[HostSettings.RedirectUri] = redirectUri;

        await AssertRefusedAsync("Production", settings, "Identity:FieldClient:RedirectUri");
    }

    /// <summary>A P-384 key would sign ES384 (<c>OpenIddictServerBuilder.AddSigningKey</c>): refused in every environment.</summary>
    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task TheHostRefusesToStartWithASigningCertificateThatIsNotP256(string environment)
    {
        var settings = HostSettings.Valid();
        settings[HostSettings.SigningCertificate(0)] = TestCertificates.Signing(curve: ECCurve.NamedCurves.nistP384).Bundle;

        await AssertRefusedAsync(environment, settings, "Identity:SigningCertificates:0");
    }

    /// <summary>
    /// A signing certificate whose key usage excludes signing: OpenIddict's <c>AddSigningCertificate</c>
    /// refuses it (ID0070), and the host, which registers signing keys itself (ADR-ARCH-060), does too.
    /// </summary>
    [Fact]
    public async Task TheHostRefusesToStartWithASigningCertificateWhoseKeyUsageExcludesSigning()
    {
        var settings = HostSettings.Valid();
        settings[HostSettings.SigningCertificate(0)] = TestCertificates.Signing(keyUsage: X509KeyUsageFlags.KeyEncipherment).Bundle;

        await AssertRefusedAsync("Development", settings, "Identity:SigningCertificates:0");
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task TheHostRefusesToStartWithAnEncryptionCertificateThatIsNotRsa(string environment)
    {
        var settings = HostSettings.Valid();
        settings[HostSettings.EncryptionCertificate(0)] = TestCertificates.EcdsaEncryption().Bundle;

        await AssertRefusedAsync(environment, settings, "Identity:EncryptionCertificates:0");
    }

    [Fact]
    public async Task TheHostRefusesToStartWithACertificateSettingThatIsNotAPemBundle()
    {
        var settings = HostSettings.Valid();
        settings[HostSettings.SigningCertificate(0)] = "not a certificate";

        await AssertRefusedAsync("Development", settings, "Identity:SigningCertificates:0");
    }

    private static async Task AssertRefusedAsync(string environment, Dictionary<string, string> settings, string expected)
    {
        using var timeout = NewTimeout();

        var exit = await IsolatedHost.RunToExitAsync(environment, settings, timeout.Token);

        Assert.False(exit.Listened, "The host started.");
        Assert.NotEqual(0, exit.ExitCode);
        Assert.Contains(expected, exit.AllText, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", exit.AllText, StringComparison.Ordinal);
    }

    private static CancellationTokenSource NewTimeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Timeout);
        return timeout;
    }
}
