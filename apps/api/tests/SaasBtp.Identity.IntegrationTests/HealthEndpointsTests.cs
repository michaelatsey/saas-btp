namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The host's health endpoints (ADR-ARCH-018 decision 6), the host run as its own process
/// (<see cref="IsolatedHost"/>) outside Production. Liveness runs no check; readiness checks the
/// database the Identity context connects to, through <c>ConnectionStrings__SaasBtp</c>, as
/// <c>saasbtp_identity</c>, that the field client and the web client (#320) are in the store, and that the host does not run
/// on ephemeral keys outside Development (#271). With no database and no secret the host still starts
/// (decision 5): with no configuration at all in Development, and with only the proxy's address
/// elsewhere, which outside Development it requires (#269).
/// </summary>
public sealed class HealthEndpointsTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string ConnectionStringVariable = HostSettings.ConnectionString;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Theory]
    [InlineData("Development")]
    [InlineData("Staging")]
    public async Task WithNoConfigurationTheHostStartsAndIsLiveButNotReady(string environment)
    {
        var answers = await AnswersAsync(
            environment,
            environment == "Development" ? null : new Dictionary<string, string> { [HostSettings.KnownProxy] = HostSettings.FakeProxy });

        Assert.Equal((HttpStatusCode.OK, "Healthy"), answers.Live);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "Unhealthy"), answers.Ready);
    }

    [Fact]
    public async Task WithAnUnreachableDatabaseTheHostIsLiveButNotReady()
    {
        // Port 1 on the loopback: nothing listens there, so the connection is refused at once.
        var answers = await AnswersAsync("Development", new Dictionary<string, string>
        {
            [ConnectionStringVariable] = "Host=127.0.0.1;Port=1;Database=postgres;Username=saasbtp_identity;Password=unused",
        });

        Assert.Equal((HttpStatusCode.OK, "Healthy"), answers.Live);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "Unhealthy"), answers.Ready);
    }

    /// <summary>
    /// The field client's redirect URI is a required input (the maintainer's decision in #271), and so are
    /// the web client's settings (#320): with them, the host registers both clients, then is ready.
    /// </summary>
    [Fact]
    public async Task WithAReachableDatabaseTheHostIsLiveAndReady()
    {
        var answers = await AnswersAsync(
            "Development",
            WithWebClient(new Dictionary<string, string>
            {
                [ConnectionStringVariable] = database.Migrated.Database.IdentityConnectionString,
                [HostSettings.RedirectUri] = HostSettings.FieldRedirectUri,
            }),
            waitForRegistration: true);

        Assert.Equal((HttpStatusCode.OK, "Healthy"), answers.Live);
        Assert.Equal((HttpStatusCode.OK, "Healthy"), answers.Ready);
    }

    [Fact]
    public async Task WithAReachableDatabaseButNoFieldClientRedirectUriTheHostIsLiveButNotReady()
    {
        var answers = await AnswersAsync("Development", new Dictionary<string, string>
        {
            [ConnectionStringVariable] = database.Migrated.Database.IdentityConnectionString,
        });

        Assert.Equal((HttpStatusCode.OK, "Healthy"), answers.Live);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "Unhealthy"), answers.Ready);
    }

    /// <summary>
    /// The web client is all or nothing (#320): with neither of its settings it is not configured, the host
    /// logs so, writes the field client, and is ready without it, so that a deployment with no web application
    /// yet keeps a ready identity host.
    /// </summary>
    [Fact]
    public async Task WithAReachableDatabaseButNoWebClientSettingsTheHostIsReadyWithoutTheWebClient()
    {
        var answers = await AnswersAsync(
            "Development",
            new Dictionary<string, string>
            {
                [ConnectionStringVariable] = database.Migrated.Database.IdentityConnectionString,
                [HostSettings.RedirectUri] = HostSettings.FieldRedirectUri,
            },
            waitFor: [HostSettings.FieldClientRegistered, HostSettings.WebClientNotConfigured]);

        Assert.Equal((HttpStatusCode.OK, "Healthy"), answers.Live);
        Assert.Equal((HttpStatusCode.OK, "Healthy"), answers.Ready);
    }

    /// <summary>
    /// A web client partly set is required as the field client is (#320): with the field client registered and
    /// only the web client's redirect URI, the host is live but not ready. Outside Production it starts, and
    /// logs the rule broken.
    /// </summary>
    [Fact]
    public async Task WithAReachableDatabaseAndTheWebClientPartlySetTheHostIsLiveButNotReady()
    {
        var answers = await AnswersAsync(
            "Development",
            new Dictionary<string, string>
            {
                [ConnectionStringVariable] = database.Migrated.Database.IdentityConnectionString,
                [HostSettings.RedirectUri] = HostSettings.FieldRedirectUri,
                [HostSettings.WebRedirectUriSetting] = HostSettings.WebRedirectUri,
            },
            waitFor: [HostSettings.FieldClientRegistered, WebClientRefused]);

        Assert.Equal((HttpStatusCode.OK, "Healthy"), answers.Live);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "Unhealthy"), answers.Ready);
    }

    /// <summary>Staging with no certificate runs on ephemeral keys: live, the clients registered, but not ready.</summary>
    [Fact]
    public async Task InStagingOnEphemeralKeysTheHostIsLiveButNotReady()
    {
        var answers = await AnswersAsync(
            "Staging",
            WithWebClient(new Dictionary<string, string>
            {
                [ConnectionStringVariable] = database.Migrated.Database.IdentityConnectionString,
                [HostSettings.RedirectUri] = HostSettings.FieldRedirectUri,
                [HostSettings.KnownProxy] = HostSettings.FakeProxy,
            }),
            waitForRegistration: true);

        Assert.Equal((HttpStatusCode.OK, "Healthy"), answers.Live);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "Unhealthy"), answers.Ready);
    }

    [Fact]
    public async Task InStagingWithCertificatesTheHostIsLiveAndReady()
    {
        var variables = HostSettings.Valid();
        variables[ConnectionStringVariable] = database.Migrated.Database.IdentityConnectionString;

        var answers = await AnswersAsync("Staging", variables, waitForRegistration: true);

        Assert.Equal((HttpStatusCode.OK, "Healthy"), answers.Live);
        Assert.Equal((HttpStatusCode.OK, "Healthy"), answers.Ready);
    }

    /// <summary>
    /// Staging runs without Twilio until the sender ID is registered (the maintainer's decision of
    /// 2026-11-29, #342): an unset delivery group is reported Degraded, which ASP.NET Core answers 200,
    /// so that readiness still holds (#292).
    /// </summary>
    [Fact]
    public async Task InStagingWithoutTwilioTheHostIsReadyButDegraded()
    {
        var variables = HostSettings.Valid();
        foreach (var name in HostSettings.TwilioGroup)
            variables.Remove(name);
        variables[ConnectionStringVariable] = database.Migrated.Database.IdentityConnectionString;

        var answers = await AnswersAsync("Staging", variables, waitForRegistration: true);

        Assert.Equal((HttpStatusCode.OK, "Healthy"), answers.Live);
        Assert.Equal((HttpStatusCode.OK, "Degraded"), answers.Ready);
    }

    /// <summary>What the host logs when it starts with the web client's redirect URI and no public key (#320).</summary>
    private const string WebClientRefused =
        "The web client saasbtp-web is not registered: Identity:WebClient:PublicKey must be the web client's public key: one PEM block labelled PUBLIC KEY, of an ECDSA key on P-256.";

    private static Dictionary<string, string> WithWebClient(Dictionary<string, string> variables)
    {
        foreach (var (name, value) in HostSettings.WebClient())
            variables[name] = value;
        return variables;
    }

    private static async Task<((HttpStatusCode, string) Live, (HttpStatusCode, string) Ready)> AnswersAsync(
        string environment, IReadOnlyDictionary<string, string>? variables, bool waitForRegistration = false, string[]? waitFor = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Timeout);

        using var host = await IsolatedHost.StartAsync(environment, timeout.Token, variables);
        waitFor ??= waitForRegistration ? [HostSettings.FieldClientRegistered, HostSettings.WebClientRegistered] : [];
        await host.ReadUntilEachAsync(timeout.Token, waitFor);

        using var client = new HttpClient { BaseAddress = host.Address };

        async Task<(HttpStatusCode, string)> GetAsync(string path)
        {
            using var response = await client.GetAsync(new Uri(path, UriKind.Relative), timeout.Token);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(timeout.Token));
        }

        return (await GetAsync("/health/live"), await GetAsync("/health/ready"));
    }
}
