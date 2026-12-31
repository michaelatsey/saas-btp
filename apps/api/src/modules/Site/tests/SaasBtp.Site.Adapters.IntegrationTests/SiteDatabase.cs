using Npgsql;
using SaasBtp.Site.Adapters.IntegrationTests;
using SaasBtp.Testing;

[assembly: AssemblyFixture(typeof(SiteDatabase))]

namespace SaasBtp.Site.Adapters.IntegrationTests;

/// <summary>
/// One database migrated by the runner for the whole assembly. Every test creates its own people,
/// companies and sites under fresh identifiers. A test that changes a function or a role does it in a
/// transaction it rolls back, or in a database of its own.
/// </summary>
public sealed class SiteDatabase : IAsyncLifetime
{
    private MigratedDatabase? _migrated;

    private RolesDatabase Database =>
        _migrated?.Database ?? throw new InvalidOperationException("The database is not started.");

    internal string Api => Database.ApiConnectionString;

    internal string Migrator => Database.MigratorConnectionString;

    internal string Superuser => Database.SuperuserConnectionString;

    public async ValueTask InitializeAsync() =>
        _migrated = await MigratedDatabase.StartAsync(TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() => _migrated?.DisposeAsync() ?? ValueTask.CompletedTask;

    /// <summary>A transaction as <c>saasbtp_api</c>, its subject set first.</summary>
    internal Task<Session> AsAsync(Guid? subject) => Session.BeginAsync(Api, subject);

    /// <summary>A transaction as the container's superuser, which bypasses row level security.</summary>
    internal Task<Session> AsSuperuserAsync() => Session.BeginAsync(Superuser, subject: null);

    /// <summary>
    /// A transaction in which <paramref name="change"/> was made by the superuser, which then acts as
    /// <c>saasbtp_api</c> for <paramref name="subject"/>: disposing it undoes the change, which no other
    /// session sees.
    /// </summary>
    internal async Task<Session> AfterAsync(string change, Guid? subject)
    {
        var session = await Session.BeginAsync(Superuser, subject);
        try
        {
            await session.ExecuteAsync(change);
            await session.ExecuteAsync("set local role saasbtp_api");
            return session;
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    /// <summary>Runs one statement as the superuser, and commits it.</summary>
    internal async Task ChangeAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var session = await AsSuperuserAsync();
        await session.ExecuteAsync(sql, parameters);
        await session.CommitAsync();
    }

    /// <summary>The first column of a query on the catalogue, read as the superuser.</summary>
    internal async Task<IReadOnlyList<string>> ReadAsync(string sql)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(Superuser);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    /// <summary>The rows that exist under a reference, past row level security: site, receipt, scope.</summary>
    internal async Task<Rows> StoredAsync(Guid reference)
    {
        await using var session = await AsSuperuserAsync();
        return await session.RowsAsync(reference);
    }
}
