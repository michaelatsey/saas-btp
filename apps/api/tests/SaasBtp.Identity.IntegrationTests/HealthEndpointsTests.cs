using System.Net;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The host started with no configuration (<see cref="IsolatedHost"/>) outside Production, and its
/// health endpoints (ADR-ARCH-018 decision 6). The host has no dependency yet, so readiness runs no
/// check; its database check comes with the Identity context's database (#259).
/// </summary>
public sealed class HealthEndpointsTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Theory]
    [InlineData("Development")]
    [InlineData("Staging")]
    public async Task TheHostStartsWithNoConfigurationAndAnswersBothHealthEndpoints200(string environment)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Timeout);

        using var host = await IsolatedHost.StartAsync(environment, timeout.Token);
        using var client = new HttpClient { BaseAddress = host.Address };

        foreach (var path in new[] { "/health/live", "/health/ready" })
        {
            using var response = await client.GetAsync(new Uri(path, UriKind.Relative), timeout.Token);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(timeout.Token));
        }
    }
}
