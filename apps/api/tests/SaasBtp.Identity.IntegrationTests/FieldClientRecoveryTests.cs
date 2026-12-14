namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The field client's registration when the database refuses it at first (the maintainer's F4 decision
/// in #271): the failure is logged, the host stays live and is not ready, and once the database accepts
/// <c>saasbtp_identity</c> again the next attempt registers the client and the host becomes ready,
/// without a restart. The database refuses the role by <c>alter role ... nologin</c>, run as the
/// superuser on a database of this class's own.
/// </summary>
public sealed class FieldClientRecoveryTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

    [Fact]
    public async Task AFailedRegistrationIsLoggedAndRetriedUntilTheHostIsReady()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Timeout);
        await SetLoginAsync(allowed: false, timeout.Token);
        try
        {
            var variables = new Dictionary<string, string>
            {
                [HostSettings.ConnectionString] = database.Migrated.Database.IdentityConnectionString,
                [HostSettings.RedirectUri] = HostSettings.FieldRedirectUri,
            };

            // The web client is also required for readiness (#320), and is written the same way.
            foreach (var (name, value) in HostSettings.WebClient())
                variables[name] = value;
            using var host = await IsolatedHost.StartAsync("Development", timeout.Token, variables);
            using var client = new HttpClient { BaseAddress = host.Address };

            await host.ReadUntilAsync(
                entry => IsolatedHost.HasMessage(entry, "The field client saasbtp-field could not be written to the store; retrying in five seconds."),
                timeout.Token);
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, "/health/live", timeout.Token));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, await StatusAsync(client, "/health/ready", timeout.Token));

            await SetLoginAsync(allowed: true, timeout.Token);

            await host.ReadUntilEachAsync(timeout.Token, HostSettings.FieldClientRegistered, HostSettings.WebClientRegistered);
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, "/health/ready", timeout.Token));
        }
        finally
        {
            await SetLoginAsync(allowed: true, CancellationToken.None);
        }
    }

    private async Task SetLoginAsync(bool allowed, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(database.Migrated.Database.SuperuserConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(allowed ? "alter role saasbtp_identity login" : "alter role saasbtp_identity nologin", connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, string path, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), cancellationToken);
        return response.StatusCode;
    }
}
