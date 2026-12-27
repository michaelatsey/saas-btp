using Npgsql;
using SaasBtp.Testing;

[assembly: AssemblyFixture(typeof(SaasBtp.Api.IntegrationTests.SessionDatabase))]

namespace SaasBtp.Api.IntegrationTests;

/// <summary>
/// The sessions the tests' tokens name, written as the identity host stores them: a row of
/// <c>identity.authorizations</c>, OpenIddict's authorization, whose identifier is the token's <c>sid</c> and
/// whose subject is its <c>sub</c> (ADR-ARCH-044 decision 1). The API reads them as in production, through
/// <c>identity.session_is_active</c>.
/// </summary>
internal static class Sessions
{
    /// <summary>
    /// Opens the session <paramref name="claims"/> name, as the container's superuser; one already there stays
    /// as it is. Claims without a <c>sid</c> that is a UUID name none.
    /// </summary>
    public static void Open(string superuser, Dictionary<string, object> claims)
    {
        if (claims.TryGetValue("sid", out var sid) && Guid.TryParse(sid as string, out var session))
        {
            Open(superuser, session, (string)claims["sub"]);
        }
    }

    /// <summary>Opens the session <paramref name="session"/> of <paramref name="subject"/>, signed in to at <paramref name="signedInAt"/>, now by default.</summary>
    public static void Open(string superuser, Guid session, string subject, DateTimeOffset? signedInAt = null)
    {
        using var connection = new NpgsqlConnection(superuser);
        connection.Open();
        using var command = new NpgsqlCommand(
            """
            insert into identity.authorizations (id, concurrency_token, creation_date, status, subject, type)
            values (@id, gen_random_uuid()::text, @at, 'valid', @subject, 'ad-hoc')
            on conflict (id) do nothing
            """,
            connection);
        command.Parameters.AddWithValue("id", session);
        command.Parameters.AddWithValue("subject", subject);
        command.Parameters.AddWithValue("at", (signedInAt ?? DateTimeOffset.UtcNow).UtcDateTime);
        command.ExecuteNonQuery();
    }

    /// <summary>Ends <paramref name="session"/>, as signing out does: its authorization is revoked.</summary>
    public static Task EndAsync(string superuser, Guid session) =>
        ExecuteAsync(superuser, "update identity.authorizations set status = 'revoked' where id = @id", ("id", session));

    public static async Task ExecuteAsync(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    public static async Task<object?> ScalarAsync(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }
}

/// <summary>
/// One database migrated by the runner, shared by the classes that need an accepted token and count no row:
/// each token has a session of its own.
/// </summary>
public sealed class SessionDatabase : IAsyncLifetime
{
    private MigratedDatabase? _migrated;

    private RolesDatabase Database =>
        _migrated?.Database ?? throw new InvalidOperationException("The database is not started.");

    /// <summary>The connection string of <c>saasbtp_api</c>, the API's role.</summary>
    internal string Api => Database.ApiConnectionString;

    /// <summary>The container's superuser, for setup and observation only.</summary>
    internal string Superuser => Database.SuperuserConnectionString;

    public async ValueTask InitializeAsync() =>
        _migrated = await MigratedDatabase.StartAsync(TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() => _migrated?.DisposeAsync() ?? ValueTask.CompletedTask;

    /// <summary>Opens the session of <paramref name="claims"/>, for a test that then sets their dates and signs them at once.</summary>
    internal Dictionary<string, object> Open(Dictionary<string, object> claims)
    {
        Sessions.Open(Superuser, claims);
        return claims;
    }

    /// <summary>Opens the session of <paramref name="claims"/>, then signs them.</summary>
    internal string Sign(Dictionary<string, object> claims, TestKey key)
    {
        Sessions.Open(Superuser, claims);
        return TestTokens.Sign(claims, key);
    }
}

/// <summary>
/// The classes that end sessions and count the rows a refusal leaves: one database for them all, one test at a
/// time.
/// </summary>
[CollectionDefinition(Name)]
public sealed class SharedSessions : ICollectionFixture<FoundingDatabase>
{
    public const string Name = "sessions";
}
