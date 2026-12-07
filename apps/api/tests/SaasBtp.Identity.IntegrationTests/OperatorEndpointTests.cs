namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// <c>GET /api/v1/operator</c>, the operator's contact information (contract.md §3.1, ADR-ARCH-050
/// decision 1), on the host run as its own process (<see cref="IsolatedHost"/>) with no database:
/// anonymous, it answers the configured <c>Messages__OperatorPhone</c> and
/// <c>Messages__OperatorEmail</c>, the values every notice gives (#393). With the <c>Messages</c> group
/// unset, possible outside Production only, it answers 500 with no body (ADR-ARCH-040 decision 1) and
/// logs a Warning naming the group.
/// </summary>
public sealed class OperatorEndpointTests
{
    private const string Path = "/api/v1/operator";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task WithoutATokenTheEndpointAnswersTheConfiguredContact(string environment)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Timeout);

        // Production requires every setting but the connection string (HostSettings.Valid); Development
        // only the delivery's, of which the Messages group is read here.
        var settings = environment == "Production" ? HostSettings.Valid() : HostSettings.Delivery();
        using var host = await IsolatedHost.StartAsync(environment, timeout.Token, settings);
        using var client = new HttpClient { BaseAddress = host.Address };

        using var response = await client.GetAsync(new Uri(Path, UriKind.Relative), timeout.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
        Assert.Equal(["phone", "email"], body.RootElement.EnumerateObject().Select(property => property.Name));
        Assert.Equal(settings["Messages__OperatorPhone"], body.RootElement.GetProperty("phone").GetString());
        Assert.Equal(settings["Messages__OperatorEmail"], body.RootElement.GetProperty("email").GetString());
    }

    [Fact]
    public async Task WithTheMessagesGroupUnsetTheEndpointAnswers500WithNoBodyAndLogsTheGroup()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Timeout);

        // Development with no setting: the Messages group is unset, which only Production refuses.
        using var host = await IsolatedHost.StartAsync("Development", timeout.Token);
        using var client = new HttpClient { BaseAddress = host.Address };

        using var response = await client.GetAsync(new Uri(Path, UriKind.Relative), timeout.Token);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(timeout.Token));

        var warning = await host.ReadUntilAsync(
            entry => IsolatedHost.ScopeValue(entry, "RequestPath") == Path
                && entry.GetProperty("LogLevel").GetString() == "Warning",
            timeout.Token);
        Assert.Contains("Messages", warning.GetProperty("Message").GetString(), StringComparison.Ordinal);
    }
}
