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

    /// <summary>
    /// The web client's settings (#320) are all or nothing: one set without the other refuses the start in
    /// Production, as a setting of the field client does.
    /// </summary>
    [Theory]
    [InlineData(HostSettings.WebRedirectUriSetting, "Identity:WebClient:RedirectUri")]
    [InlineData(HostSettings.WebPublicKey, "Identity:WebClient:PublicKey")]
    public async Task InProductionTheHostRefusesToStartWithTheWebClientPartlySet(string variable, string setting)
    {
        var settings = HostSettings.Valid();
        settings.Remove(variable);

        await AssertRefusedAsync("Production", settings, setting);
    }

    /// <summary>
    /// With neither web client setting, the web client is not configured, and the host starts in Production
    /// without it (#320): a deployment that has no web application yet, and so no BFF key pair, keeps its
    /// identity host.
    /// </summary>
    [Fact]
    public async Task InProductionTheHostStartsWithoutTheWebClient()
    {
        using var timeout = NewTimeout();
        var settings = HostSettings.Valid();
        settings.Remove(HostSettings.WebRedirectUriSetting);
        settings.Remove(HostSettings.WebPublicKey);

        using var host = await IsolatedHost.StartAsync("Production", timeout.Token, settings);
        using var client = new HttpClient { BaseAddress = host.Address };
        using var response = await client.GetAsync(new Uri("/health/live", UriKind.Relative), timeout.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("http://app.example.test/bff/callback")]
    [InlineData("https://app.example.test/bff/callback#fragment")]
    [InlineData("/bff/callback")]
    public async Task InProductionTheHostRefusesToStartWithAnInvalidWebClientRedirectUri(string redirectUri)
    {
        var settings = HostSettings.Valid();
        settings[HostSettings.WebRedirectUriSetting] = redirectUri;

        await AssertRefusedAsync("Production", settings, "Identity:WebClient:RedirectUri");
    }

    /// <summary>
    /// The web client's public key is one <c>PUBLIC KEY</c> PEM block of an ECDSA key on P-256 (#320). A
    /// private key is refused, never written to the store nor printed (the helper checks that no
    /// <c>PRIVATE KEY</c> appears in the output); so are an RSA key, another curve, two blocks and text
    /// that is no PEM.
    /// </summary>
    [Theory]
    [InlineData("a PKCS#8 private key")]
    [InlineData("an EC private key")]
    [InlineData("an RSA public key")]
    [InlineData("a P-384 public key")]
    [InlineData("two public keys")]
    [InlineData("not PEM")]
    public async Task InProductionTheHostRefusesToStartWithAnInvalidWebClientPublicKey(string key)
    {
        var settings = HostSettings.Valid();
        settings[HostSettings.WebPublicKey] = InvalidPublicKey(key);

        await AssertRefusedAsync("Production", settings, "Identity:WebClient:PublicKey");
    }

    private static string InvalidPublicKey(string key)
    {
        switch (key)
        {
            case "a PKCS#8 private key":
                return TestClientKeys.Other.ExportPkcs8PrivateKeyPem();
            case "an EC private key":
                return TestClientKeys.Other.ExportECPrivateKeyPem();
            case "an RSA public key":
                using (var rsa = RSA.Create(2048))
                    return rsa.ExportSubjectPublicKeyInfoPem();
            case "a P-384 public key":
                using (var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384))
                    return p384.ExportSubjectPublicKeyInfoPem();
            case "two public keys":
                return TestClientKeys.WebPublicKeyPem + "\n" + TestClientKeys.Other.ExportSubjectPublicKeyInfoPem();
            case "not PEM":
                return "not-a-public-key";
            default:
                throw new ArgumentOutOfRangeException(nameof(key), key, null);
        }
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

    /// <summary>
    /// An identity origin longer than the 22 characters a stop link leaves it in an SMS (ADR-ARCH-077 decision 4, #284)
    /// refuses the start in every environment, naming the setting and not its value; one of 22 starts.
    /// </summary>
    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task TheHostRefusesToStartWithAnIdentityOriginTooLongForAStopLink(string environment)
    {
        const string longest = "https://sso.saasbtp.ci";
        const string tooLong = "https://sso2.saasbtp.ci";
        Assert.Equal((22, 23), (longest.Length, tooLong.Length));
        var settings = HostSettings.Valid();
        settings["Messages__IdentityOrigin"] = tooLong;

        var exit = await RefusedAsync(environment, settings, "Messages:IdentityOrigin");
        Assert.DoesNotContain("sso2", exit.AllText, StringComparison.Ordinal);

        using var timeout = NewTimeout();
        settings["Messages__IdentityOrigin"] = longest;
        using var host = await IsolatedHost.StartAsync(environment, timeout.Token, settings);
    }

    /// <summary>
    /// The delivery's settings (#264, Done when 5): in Production the host refuses to start without
    /// any of its three groups, as it does without certificates, naming the group and never a value.
    /// </summary>
    [Theory]
    [InlineData("Messages")]
    [InlineData("Delivery:Twilio")]
    [InlineData("Delivery:Resend")]
    public async Task InProductionTheHostRefusesToStartWithoutADeliveryGroup(string group)
    {
        var settings = HostSettings.Valid();
        foreach (var name in GroupOf(group))
            settings.Remove(name);

        await AssertRefusedAsync("Production", settings, group);
    }

    [Theory]
    [InlineData("+2250747318432")]
    [InlineData("SaaSBTPCodes")]
    [InlineData("12345")]
    public async Task InProductionTheHostRefusesToStartWithAnInvalidSenderId(string senderId)
    {
        var settings = HostSettings.Valid();
        settings["Delivery__Twilio__SenderId"] = senderId;

        await AssertRefusedAsync("Production", settings, "Delivery:Twilio");
    }

    /// <summary>A provider base address is honoured in Development only; anywhere else it refuses the start.</summary>
    [Theory]
    [InlineData("Production", HostSettings.TwilioBaseAddress, "Delivery:Twilio:BaseAddress")]
    [InlineData("Production", HostSettings.ResendBaseAddress, "Delivery:Resend:BaseAddress")]
    [InlineData("Staging", HostSettings.TwilioBaseAddress, "Delivery:Twilio:BaseAddress")]
    [InlineData("Staging", HostSettings.ResendBaseAddress, "Delivery:Resend:BaseAddress")]
    public async Task OutsideDevelopmentTheHostRefusesToStartWithABaseAddress(string environment, string variable, string setting)
    {
        var settings = HostSettings.Valid();
        settings[variable] = "http://127.0.0.1:5099";

        await AssertRefusedAsync(environment, settings, setting);
    }

    /// <summary>Outside Production a group is all or nothing: one partly set refuses the start, in Development too.</summary>
    [Fact]
    public async Task InDevelopmentTheHostRefusesToStartWithTwilioPartlySet()
    {
        var settings = new Dictionary<string, string> { ["Delivery__Twilio__ApiKeySecret"] = HostSettings.TwilioKeySecret };

        await AssertRefusedAsync("Development", settings, "Delivery:Twilio");
    }

    [Fact]
    public async Task InDevelopmentTheHostStartsWithNoDeliverySetting()
    {
        using var timeout = NewTimeout();

        using var host = await IsolatedHost.StartAsync("Development", timeout.Token, new Dictionary<string, string>());

        Assert.NotNull(host.Address);
    }

    /// <summary>
    /// The seam the host tests read what was sent through (BP-002 contract.md section 9, read as a fake
    /// at the boundary): a Development host with both base addresses on a <see cref="ProviderStub"/>.
    /// </summary>
    [Fact]
    public async Task InDevelopmentTheHostStartsWithTheProvidersOnALocalStub()
    {
        using var timeout = NewTimeout();
        await using var stub = await ProviderStub.StartAsync(timeout.Token);
        var settings = HostSettings.Delivery();
        settings[HostSettings.TwilioBaseAddress] = stub.Address.ToString();
        settings[HostSettings.ResendBaseAddress] = stub.Address.ToString();

        using var host = await IsolatedHost.StartAsync("Development", timeout.Token, settings);

        Assert.NotNull(host.Address);
    }

    /// <summary>
    /// The host refuses to start when the configuration's <c>environment</c> key, which the Identity
    /// module reads, differs from the host's environment: an unprefixed <c>ENVIRONMENT</c> variable
    /// would otherwise let a Production host take the delivery's rules of another environment (diff
    /// review of #264, D2).
    /// </summary>
    [Fact]
    public async Task TheHostRefusesToStartWhenTheConfigurationNamesAnotherEnvironment()
    {
        var settings = HostSettings.Valid();
        settings["ENVIRONMENT"] = "Development";

        await AssertRefusedAsync("Production", settings, "Development");
        await AssertRefusedAsync("Production", settings, "Production");
    }

    /// <summary>The two names compare as the host compares environments, ignoring case.</summary>
    [Fact]
    public async Task TheHostStartsWhenTheConfigurationNamesItsEnvironmentInAnotherCase()
    {
        using var timeout = NewTimeout();
        var settings = HostSettings.Valid();
        settings["ENVIRONMENT"] = "production";

        using var host = await IsolatedHost.StartAsync("Production", timeout.Token, settings);

        Assert.NotNull(host.Address);
    }

    /// <summary>
    /// Outside Development the proxy's address is required (#269): without it every person behind the
    /// proxy would share one address's code requests, and Siteverify would be given the proxy's address.
    /// </summary>
    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    public async Task OutsideDevelopmentTheHostRefusesToStartWithoutTheProxyAddress(string environment)
    {
        var settings = HostSettings.Valid();
        settings.Remove(HostSettings.KnownProxy);

        await AssertRefusedAsync(environment, settings, "ClientAddress:KnownProxy");
    }

    /// <summary>In every environment, a proxy address that is not one IP address refuses the start, naming the setting and not the value.</summary>
    [Theory]
    [InlineData("Development", "proxy-7Qx.internal")]
    [InlineData("Development", "10.0.0.0/8")]
    [InlineData("Production", "10.0.0.2, 10.0.0.3")]
    [InlineData("Production", "167772162")]
    [InlineData("Production", "010.0.0.2")]
    public async Task TheHostRefusesToStartWithAProxyAddressThatIsNotAnIPAddress(string environment, string value)
    {
        var settings = environment == "Development" ? new Dictionary<string, string>() : HostSettings.Valid();
        settings[HostSettings.KnownProxy] = value;

        var exit = await RefusedAsync(environment, settings, "ClientAddress:KnownProxy");

        Assert.DoesNotContain(value, exit.AllText, StringComparison.Ordinal);
    }

    /// <summary>
    /// Each of the three switches of ASP.NET Core's own forwarded headers clears the known proxies and
    /// networks, so that every peer is trusted (Microsoft Learn, "Security considerations for the ASP.NET
    /// Core Kestrel web server", Deployment topologies): the host refuses to start with any of them set.
    /// </summary>
    [Theory]
    [InlineData("ASPNETCORE_FORWARDEDHEADERS_ENABLED")]
    [InlineData("DOTNET_FORWARDEDHEADERS_ENABLED")]
    [InlineData("ForwardedHeaders_Enabled")]
    public async Task TheHostRefusesToStartWithForwardedHeadersEnabled(string variable)
    {
        var settings = HostSettings.Valid();
        settings[variable] = "true";

        await AssertRefusedAsync("Production", settings, "ForwardedHeaders_Enabled");
    }

    /// <summary>A daily ceiling that is not a positive whole number refuses the start, naming the setting (#269).</summary>
    [Theory]
    [InlineData("CodeCeilings__Sms", "CodeCeilings:Sms")]
    [InlineData("CodeCeilings__Email", "CodeCeilings:Email")]
    public async Task TheHostRefusesToStartWithACeilingThatIsNotPositive(string variable, string setting)
    {
        var settings = HostSettings.Valid();
        settings[variable] = "0";

        await AssertRefusedAsync("Production", settings, setting);
    }

    /// <summary>
    /// ADR-ARCH-059 decision 9: the sync audience is neither host's, in every environment. A trailing slash
    /// or another case makes no other audience: the JwtBearer handler ignores one trailing slash by default
    /// (<c>TokenValidationParameters.IgnoreTrailingSlashWhenValidatingAudience</c>).
    /// </summary>
    [Theory]
    [InlineData("Production", "saasbtp-api")]
    [InlineData("Production", "saasbtp-identity")]
    [InlineData("Development", "saasbtp-api")]
    [InlineData("Development", "saasbtp-identity")]
    [InlineData("Production", "saasbtp-api/")]
    [InlineData("Production", "SaasBtp-Identity")]
    [InlineData("Production", "https://sync.example.test saasbtp-api")]
    public async Task TheHostRefusesToStartWithASyncAudienceThatIsNotOneOfItsOwn(string environment, string audience)
    {
        var settings = HostSettings.Valid();
        settings[HostSettings.SyncAudience] = audience;

        await AssertRefusedAsync(environment, settings, "Identity:SyncAudience");
    }

    /// <summary>The control: an audience of its own starts the host.</summary>
    [Fact]
    public async Task TheHostStartsWithASyncAudienceOfItsOwn()
    {
        using var timeout = NewTimeout();
        var settings = HostSettings.Valid();
        settings[HostSettings.SyncAudience] = "https://sync.example.test";

        using var host = await IsolatedHost.StartAsync("Production", timeout.Token, settings);
    }

    private static string[] GroupOf(string group) => group switch
    {
        "Messages" => HostSettings.MessagesGroup,
        "Delivery:Twilio" => HostSettings.TwilioGroup,
        "Delivery:Resend" => HostSettings.ResendGroup,
        _ => throw new ArgumentOutOfRangeException(nameof(group), group, null),
    };

    private static async Task AssertRefusedAsync(string environment, Dictionary<string, string> settings, string expected) =>
        await RefusedAsync(environment, settings, expected);

    private static async Task<HostExit> RefusedAsync(string environment, Dictionary<string, string> settings, string expected)
    {
        using var timeout = NewTimeout();

        var exit = await IsolatedHost.RunToExitAsync(environment, settings, timeout.Token);

        Assert.False(exit.Listened, "The host started.");
        Assert.NotEqual(0, exit.ExitCode);
        Assert.Contains(expected, exit.AllText, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", exit.AllText, StringComparison.Ordinal);
        Assert.DoesNotContain(HostSettings.TwilioKeySecret, exit.AllText, StringComparison.Ordinal);
        Assert.DoesNotContain(HostSettings.ResendKey, exit.AllText, StringComparison.Ordinal);
        return exit;
    }

    private static CancellationTokenSource NewTimeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Timeout);
        return timeout;
    }
}
