namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The host's health endpoints (ADR-ARCH-018 decision 6), the host run as its own process
/// (<see cref="IsolatedHost"/>) outside Production. Liveness runs no check; readiness checks the
/// database the Identity context connects to, through <c>ConnectionStrings__SaasBtp</c>, as
/// <c>saasbtp_identity</c>, that the field client is in the store, and that the host does not run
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
    /// The field client's redirect URI is a required input (the maintainer's decision in #271): with
    /// it, the host registers the client, then is ready.
    /// </summary>
    [Fact]
    public async Task WithAReachableDatabaseTheHostIsLiveAndReady()
    {
        var answers = await AnswersAsync(
            "Development",
            new Dictionary<string, string>
            {
                [ConnectionStringVariable] = database.Migrated.Database.IdentityConnectionString,
                [HostSettings.RedirectUri] = HostSettings.FieldRedirectUri,
            },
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

    /// <summary>Staging with no certificate runs on ephemeral keys: live, the client registered, but not ready.</summary>
    [Fact]
    public async Task InStagingOnEphemeralKeysTheHostIsLiveButNotReady()
    {
        var answers = await AnswersAsync(
            "Staging",
            new Dictionary<string, string>
            {
                [ConnectionStringVariable] = database.Migrated.Database.IdentityConnectionString,
                [HostSettings.RedirectUri] = HostSettings.FieldRedirectUri,
                [HostSettings.KnownProxy] = HostSettings.FakeProxy,
            },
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

    private static async Task<((HttpStatusCode, string) Live, (HttpStatusCode, string) Ready)> AnswersAsync(
        string environment, IReadOnlyDictionary<string, string>? variables, bool waitForRegistration = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Timeout);

        using var host = await IsolatedHost.StartAsync(environment, timeout.Token, variables);
        if (waitForRegistration)
        {
            await host.ReadUntilAsync(entry => IsolatedHost.HasMessage(entry, HostSettings.FieldClientRegistered), timeout.Token);
        }

        using var client = new HttpClient { BaseAddress = host.Address };

        async Task<(HttpStatusCode, string)> GetAsync(string path)
        {
            using var response = await client.GetAsync(new Uri(path, UriKind.Relative), timeout.Token);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(timeout.Token));
        }

        return (await GetAsync("/health/live"), await GetAsync("/health/ready"));
    }
}
