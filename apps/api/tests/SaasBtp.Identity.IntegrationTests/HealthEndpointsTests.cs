using System.Net;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The host's health endpoints (ADR-ARCH-018 decision 6), the host run as its own process
/// (<see cref="IsolatedHost"/>) outside Production. Liveness runs no check; readiness checks the
/// database the Identity context connects to, through <c>ConnectionStrings__SaasBtp</c>, as
/// <c>saasbtp_identity</c>. With no configuration at all the host still starts (decision 5).
/// </summary>
public sealed class HealthEndpointsTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string ConnectionStringVariable = "ConnectionStrings__SaasBtp";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Theory]
    [InlineData("Development")]
    [InlineData("Staging")]
    public async Task WithNoConfigurationTheHostStartsAndIsLiveButNotReady(string environment)
    {
        var answers = await AnswersAsync(environment, variables: null);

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

    [Fact]
    public async Task WithAReachableDatabaseTheHostIsLiveAndReady()
    {
        var answers = await AnswersAsync("Development", new Dictionary<string, string>
        {
            [ConnectionStringVariable] = database.Migrated.Database.IdentityConnectionString,
        });

        Assert.Equal((HttpStatusCode.OK, "Healthy"), answers.Live);
        Assert.Equal((HttpStatusCode.OK, "Healthy"), answers.Ready);
    }

    private static async Task<((HttpStatusCode, string) Live, (HttpStatusCode, string) Ready)> AnswersAsync(
        string environment, IReadOnlyDictionary<string, string>? variables)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Timeout);

        using var host = await IsolatedHost.StartAsync(environment, timeout.Token, variables);
        using var client = new HttpClient { BaseAddress = host.Address };

        async Task<(HttpStatusCode, string)> GetAsync(string path)
        {
            using var response = await client.GetAsync(new Uri(path, UriKind.Relative), timeout.Token);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(timeout.Token));
        }

        return (await GetAsync("/health/live"), await GetAsync("/health/ready"));
    }
}
