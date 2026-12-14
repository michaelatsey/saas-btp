namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The web client as the identity host writes it to the store (#320, ADR-ARCH-059 decision 6):
/// confidential, no secret, its public key the one key of its key set, with no private parameter, the one
/// redirect URI of its setting, exactly the seven permissions of decision 6 (no <c>sync</c>, no pushed
/// authorization endpoint, since #318 chose no pushed authorization request) and, separately, the PKCE
/// requirement. The row is read from <c>identity.applications</c> as the superuser, outside the host.
/// </summary>
public sealed class WebClientTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

    private static readonly string[] Permissions =
    [
        "ept:authorization", "ept:token", "gt:authorization_code", "gt:refresh_token", "rst:code",
        "scp:api", "scp:identity",
    ];

    [Fact]
    public async Task TheHostWritesTheWebClientWithExactlyItsPermissionsAndItsPublicKey()
    {
        using var timeout = NewTimeout();

        await StartUntilRegisteredAsync(timeout.Token);

        AssertIsTheDescriptor(await ReadAsync(timeout.Token));
    }

    [Fact]
    public async Task ARowChangedInTheStoreIsPutBackToTheDescriptorAtTheNextStart()
    {
        using var timeout = NewTimeout();
        await StartUntilRegisteredAsync(timeout.Token);
        var other = TestClientKeys.Other.ExportParameters(includePrivateParameters: false);

        await using (var connection = await OpenAsync(timeout.Token))
        await using (var command = new NpgsqlCommand(
            """
            update identity.applications
            set permissions = '["ept:authorization","ept:token","gt:authorization_code","gt:refresh_token","gt:client_credentials","rst:code","scp:api","scp:identity","scp:sync"]',
                redirect_uris = '["https://elsewhere.example.test/callback","https://app.example.test/bff/callback"]',
                requirements = '[]',
                json_web_key_set = @keys
            where client_id = 'saasbtp-web'
            """,
            connection))
        {
            command.Parameters.AddWithValue(
                "keys",
                $$"""{"keys":[{"kty":"EC","crv":"P-256","x":"{{Base64UrlEncoder.Encode(other.Q.X!)}}","y":"{{Base64UrlEncoder.Encode(other.Q.Y!)}}"}]}""");
            Assert.Equal(1, await command.ExecuteNonQueryAsync(timeout.Token));
        }

        await StartUntilRegisteredAsync(timeout.Token);

        AssertIsTheDescriptor(await ReadAsync(timeout.Token));
    }

    private static void AssertIsTheDescriptor(WebClientRow row)
    {
        Assert.Equal("confidential", row.ClientType);
        Assert.Equal("web", row.ApplicationType);
        Assert.Null(row.ClientSecret);
        Assert.Equal([HostSettings.WebRedirectUri], row.RedirectUris);
        Assert.Equal(Permissions.Order(), row.Permissions.Order());
        Assert.Equal(["ft:pkce"], row.Requirements);

        Assert.NotNull(row.JsonWebKeySet);
        var key = Assert.Single(new JsonWebKeySet(row.JsonWebKeySet).Keys);
        var (x, y) = TestClientKeys.WebPublicPoint;
        Assert.Equal(("EC", "P-256", x, y), (key.Kty, key.Crv, key.X, key.Y));
        Assert.Null(key.D);
        Assert.DoesNotContain("\"d\"", row.JsonWebKeySet, StringComparison.Ordinal);
    }

    private async Task StartUntilRegisteredAsync(CancellationToken cancellationToken)
    {
        var variables = HostSettings.Valid();
        variables[HostSettings.ConnectionString] = database.Migrated.Database.IdentityConnectionString;

        using var host = await IsolatedHost.StartAsync("Development", cancellationToken, variables);
        await host.ReadUntilAsync(entry => IsolatedHost.HasMessage(entry, HostSettings.WebClientRegistered), cancellationToken);
    }

    private async Task<WebClientRow> ReadAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            select client_type, application_type, client_secret, redirect_uris, permissions, requirements, json_web_key_set
            from identity.applications where client_id = 'saasbtp-web'
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        Assert.True(await reader.ReadAsync(cancellationToken), "No row for saasbtp-web.");
        var row = new WebClientRow(
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            Strings(reader, 3),
            Strings(reader, 4),
            Strings(reader, 5),
            reader.IsDBNull(6) ? null : reader.GetString(6));
        Assert.False(await reader.ReadAsync(cancellationToken), "More than one row for saasbtp-web.");

        return row;
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(database.Migrated.Database.SuperuserConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static string[] Strings(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? [] : JsonSerializer.Deserialize<string[]>(reader.GetString(ordinal))!;

    private static CancellationTokenSource NewTimeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Timeout);
        return timeout;
    }

    private sealed record WebClientRow(
        string ClientType,
        string? ApplicationType,
        string? ClientSecret,
        string[] RedirectUris,
        string[] Permissions,
        string[] Requirements,
        string? JsonWebKeySet);
}
