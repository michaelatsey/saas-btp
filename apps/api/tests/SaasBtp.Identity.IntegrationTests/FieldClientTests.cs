namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The field client as the identity host writes it to the store (#271 Done when item 2,
/// ADR-ARCH-059 decision 5): public, no secret, the one redirect URI of its setting, exactly the
/// eight permissions of decision 5 and, separately, the PKCE requirement. The row is read from
/// <c>identity.applications</c> as the superuser, outside the host.
/// </summary>
public sealed class FieldClientTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

    private static readonly string[] Permissions =
    [
        "ept:authorization", "ept:token", "gt:authorization_code", "gt:refresh_token", "rst:code",
        "scp:api", "scp:identity", "scp:sync",
    ];

    [Fact]
    public async Task TheHostWritesTheFieldClientWithExactlyItsPermissions()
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

        await using (var connection = await OpenAsync(timeout.Token))
        await using (var command = new NpgsqlCommand(
            """
            update identity.applications
            set permissions = '["ept:authorization","ept:token","gt:authorization_code","gt:refresh_token","gt:client_credentials","rst:code","scp:api","scp:identity","scp:sync"]',
                redirect_uris = '["https://elsewhere.example.test/callback","https://field.example.test/sign-in/callback"]',
                requirements = '[]'
            where client_id = 'saasbtp-field'
            """,
            connection))
        {
            Assert.Equal(1, await command.ExecuteNonQueryAsync(timeout.Token));
        }

        await StartUntilRegisteredAsync(timeout.Token);

        AssertIsTheDescriptor(await ReadAsync(timeout.Token));
    }

    private static void AssertIsTheDescriptor(FieldClientRow row)
    {
        Assert.Equal("public", row.ClientType);
        Assert.Null(row.ClientSecret);
        Assert.Equal([HostSettings.FieldRedirectUri], row.RedirectUris);
        Assert.Equal(Permissions.Order(), row.Permissions.Order());
        Assert.Equal(["ft:pkce"], row.Requirements);
    }

    private async Task StartUntilRegisteredAsync(CancellationToken cancellationToken)
    {
        var variables = HostSettings.Valid();
        variables[HostSettings.ConnectionString] = database.Migrated.Database.IdentityConnectionString;

        using var host = await IsolatedHost.StartAsync("Development", cancellationToken, variables);
        await host.ReadUntilAsync(entry => IsolatedHost.HasMessage(entry, HostSettings.FieldClientRegistered), cancellationToken);
    }

    private async Task<FieldClientRow> ReadAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "select client_type, client_secret, redirect_uris, permissions, requirements from identity.applications where client_id = 'saasbtp-field'",
            connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        Assert.True(await reader.ReadAsync(cancellationToken), "No row for saasbtp-field.");
        var row = new FieldClientRow(
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            Strings(reader, 2),
            Strings(reader, 3),
            Strings(reader, 4));
        Assert.False(await reader.ReadAsync(cancellationToken), "More than one row for saasbtp-field.");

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

    private sealed record FieldClientRow(
        string ClientType, string? ClientSecret, string[] RedirectUris, string[] Permissions, string[] Requirements);
}
