namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// One identity host in Development on a migrated database, with the field client's redirect URI, the web
/// client's settings (#320),
/// three signing certificates (the current one, the next of a rotation, not valid yet, and an expired
/// one; ADR-ARCH-044 decision 6, ADR-ARCH-060) and one encryption certificate, started once the store also holds <see cref="ClientWithoutSync"/>
/// and returned once the host has registered <c>saasbtp-field</c> and <c>saasbtp-web</c>.
/// </summary>
public sealed class FieldHost : IAsyncLifetime
{
    /// <summary>
    /// A client with the field client's permissions but <c>scp:sync</c>, written by the superuser
    /// before the host starts, so that no cache of the host holds it: the only client with a
    /// registered scope it is not permitted.
    /// </summary>
    public const string ClientWithoutSync = "test-without-sync";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

    private MigratedDatabase? _database;
    private IsolatedHost? _host;

    /// <summary>The signing certificate valid now.</summary>
    internal TestCertificate Current { get; } = TestCertificates.Signing();

    /// <summary>The next signing certificate of a rotation, not valid yet: published, never signing.</summary>
    internal TestCertificate Next { get; } = TestCertificates.Signing(notBefore: DateTimeOffset.UtcNow.AddDays(1), notAfter: DateTimeOffset.UtcNow.AddYears(2));

    /// <summary>An expired signing certificate, given as <c>Identity:SigningCertificates:2</c>: not registered, logged.</summary>
    internal TestCertificate Expired { get; } = TestCertificates.Signing(
        notBefore: DateTimeOffset.UtcNow.AddYears(-2), notAfter: DateTimeOffset.UtcNow.AddDays(-1));

    /// <summary>The address the host listens on.</summary>
    public Uri Address => (_host ?? throw new InvalidOperationException("The host is not started.")).Address;

    /// <summary>Every log entry the host wrote up to the two clients' registration.</summary>
    public IReadOnlyList<System.Text.Json.JsonElement> StartEntries =>
        (_host ?? throw new InvalidOperationException("The host is not started.")).Entries;

    /// <summary>An HTTP client on the host that never follows a redirect.</summary>
    public HttpClient Client() =>
        new(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = Address };

    public async ValueTask InitializeAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Timeout);

        _database = await MigratedDatabase.StartAsync(timeout.Token);
        await InsertClientWithoutSyncAsync(_database.Database.SuperuserConnectionString, timeout.Token);

        var variables = new Dictionary<string, string>
        {
            [HostSettings.ConnectionString] = _database.Database.IdentityConnectionString,
            [HostSettings.RedirectUri] = HostSettings.FieldRedirectUri,
            [HostSettings.SigningCertificate(0)] = Current.Bundle,
            [HostSettings.SigningCertificate(1)] = Next.Bundle,
            [HostSettings.SigningCertificate(2)] = Expired.Bundle,
            [HostSettings.EncryptionCertificate(0)] = TestCertificates.Encryption().Bundle,
        };
        foreach (var (name, value) in HostSettings.WebClient())
            variables[name] = value;
        _host = await IsolatedHost.StartAsync("Development", timeout.Token, variables);
        await _host.ReadUntilEachAsync(timeout.Token, HostSettings.FieldClientRegistered, HostSettings.WebClientRegistered);
    }

    public async ValueTask DisposeAsync()
    {
        _host?.Dispose();
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }

    private static async Task InsertClientWithoutSyncAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            insert into identity.applications (id, client_id, client_type, concurrency_token, permissions, redirect_uris, requirements)
            values (gen_random_uuid(), @client_id, 'public', gen_random_uuid()::text, @permissions, @redirect_uris, '["ft:pkce"]')
            """,
            connection);
        command.Parameters.AddWithValue("client_id", ClientWithoutSync);
        command.Parameters.AddWithValue(
            "permissions",
            """["ept:authorization","ept:token","gt:authorization_code","gt:refresh_token","rst:code","scp:api","scp:identity"]""");
        command.Parameters.AddWithValue("redirect_uris", $"""["{HostSettings.FieldRedirectUri}"]""");
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

/// <summary>The test classes that share one <see cref="FieldHost"/>.</summary>
[CollectionDefinition(Name)]
public sealed class FieldHostGroup : ICollectionFixture<FieldHost>
{
    public const string Name = "The identity host with the field client";
}
