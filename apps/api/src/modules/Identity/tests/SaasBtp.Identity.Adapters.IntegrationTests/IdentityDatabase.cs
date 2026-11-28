using Npgsql;
using SaasBtp.Identity.Adapters.IntegrationTests;
using SaasBtp.Testing;

[assembly: AssemblyFixture(typeof(IdentityDatabase))]

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// One database for the whole assembly, migrated by the runner as <c>saasbtp_migrator</c>, on which
/// Supabase's own roles <c>anon</c>, <c>authenticated</c> and <c>service_role</c> exist before any
/// script runs, as on a Supabase project. Every test creates its rows under fresh identifiers, so
/// tests share it without seeing one another's data except where a test means to.
/// </summary>
/// <remarks>
/// A bare PostgreSQL has none of Supabase's roles. They are created here, as the container's
/// superuser, with the attributes Supabase gives them (no login, no inheritance; <c>service_role</c>
/// bypasses row level security), so that their privileges on <c>identity</c> can be read
/// (ADR-ARCH-053 decision 3, Consequences). Nothing of <c>auth</c> is created, and no script names
/// these roles; a script that granted one of them anything would be reported by the grant tests.
/// </remarks>
public sealed class IdentityDatabase : IAsyncLifetime
{
    /// <summary>Supabase's roles that must receive nothing on <c>identity</c> (ADR-ARCH-028 §5, ADR-ARCH-053 decision 3).</summary>
    public static readonly IReadOnlyList<string> SupabaseRoles = ["anon", "authenticated", "service_role"];

    private RolesDatabase? _database;

    private RolesDatabase Database => _database ?? throw new InvalidOperationException("The database is not started.");

    /// <summary>The identity host's role, <c>saasbtp_identity</c>.</summary>
    internal string Identity => Database.IdentityConnectionString;

    /// <summary>The API's role, <c>saasbtp_api</c>.</summary>
    internal string Api => Database.ApiConnectionString;

    /// <summary>The container's superuser, which bypasses row level security: for setup and observation only.</summary>
    internal string Superuser => Database.SuperuserConnectionString;

    public async ValueTask InitializeAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        _database = await RolesDatabase.StartAsync(cancellationToken);

        await ExecuteAsync(
            Superuser,
            """
            create role anon nologin noinherit;
            create role authenticated nologin noinherit;
            create role service_role nologin noinherit bypassrls;
            """);

        var result = await _database.MigrateAsync(cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"The runner exited with {result.ExitCode}: {result.Output}");
        }
    }

    public ValueTask DisposeAsync() => _database?.DisposeAsync() ?? ValueTask.CompletedTask;

    /// <summary>Runs statements on a connection of their own, with the given parameters.</summary>
    internal static async Task<int> ExecuteAsync(string connectionString, string sql, params (string Name, object? Value)[] parameters)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Reads the first column of every row as text, as the container's superuser.</summary>
    internal async Task<List<string>> ReadAsSuperuserAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(Superuser);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }
}
