using Npgsql;

namespace SaasBtp.Site.Adapters.IntegrationTests;

/// <summary>How many rows a session reads under one reference: the site, its receipt, its scope.</summary>
internal sealed record Rows(long Sites, long Receipts, long Scopes)
{
    public static readonly Rows None = new(0, 0, 0);

    public static readonly Rows All = new(1, 1, 1);
}

/// <summary>
/// One transaction whose first statement sets the subject with a transaction-local <c>set_config</c>, as the
/// API does (ADR-ARCH-032 §3, ADR-ARCH-033 §4). Disposing it rolls back what was not committed.
/// </summary>
internal sealed class Session : IAsyncDisposable
{
    private readonly NpgsqlConnection _connection;

    private readonly NpgsqlTransaction _transaction;

    private readonly bool _ownsConnection;

    private Session(NpgsqlConnection connection, NpgsqlTransaction transaction, bool ownsConnection)
    {
        _connection = connection;
        _transaction = transaction;
        _ownsConnection = ownsConnection;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Opens a connection of its own and starts the transaction on it.</summary>
    public static Task<Session> BeginAsync(string connectionString, Guid? subject) =>
        BeginRawAsync(connectionString, subject?.ToString());

    /// <summary>
    /// Starts the transaction on a connection that the caller keeps open, so that successive sessions share one server
    /// session, as the pooler reuses one (ADR-ARCH-028 §4).
    /// </summary>
    public static Task<Session> OnAsync(NpgsqlConnection connection, Guid? subject) =>
        StartAsync(connection, subject?.ToString(), ownsConnection: false);

    /// <summary>As <see cref="BeginAsync"/>, with a subject that need not be a uuid.</summary>
    public static async Task<Session> BeginRawAsync(string connectionString, string? subject)
    {
        var connection = new NpgsqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(Token);
            return await StartAsync(connection, subject, ownsConnection: true);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public async Task<int> ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = Command(sql, parameters);
        return await command.ExecuteNonQueryAsync(Token);
    }

    /// <summary>The first column of the first row; a SQL null fails unless the caller asks for a nullable type.</summary>
    public async Task<T> ScalarAsync<T>(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = Command(sql, parameters);
        var value = await command.ExecuteScalarAsync(Token);
        if (value is null or DBNull)
        {
            return default(T) is null
                ? default!
                : throw new InvalidOperationException($"The statement returned null, read as {typeof(T).Name}: {sql}");
        }

        return (T)value;
    }

    public Task CommitAsync() => _transaction.CommitAsync(Token);

    public Task RollbackAsync() => _transaction.RollbackAsync(Token);

    /// <summary>Records the receipt of a creation, without reading it back.</summary>
    public Task InsertReceiptAsync(Guid reference, string? createdBy) =>
        InsertAsync("site.creation_receipts", ("site_id", reference), ("created_by", createdBy));

    /// <summary>Records the scope of a creation, without reading it back.</summary>
    public Task InsertScopeAsync(Guid reference, Guid? workspace, string? createdBy) =>
        InsertAsync("site.creation_scopes", ("site_id", reference), ("workspace_id", workspace), ("created_by", createdBy));

    /// <summary>Records a site, without reading it back.</summary>
    public Task InsertSiteAsync(Guid reference, Guid? workspace, string? createdBy, string state = "in_progress") =>
        InsertAsync(
            "site.sites",
            ("id", reference), ("workspace_id", workspace), ("name", "Résidence du Parc"), ("state", state),
            ("created_at", DateTimeOffset.UtcNow), ("created_by", createdBy), ("aggregate_version", 1L));

    /// <summary>What this session reads under <paramref name="reference"/>.</summary>
    public async Task<Rows> RowsAsync(Guid reference) => new(
        await ScalarAsync<long>("select count(*) from site.sites where id = @id", ("id", reference)),
        await ScalarAsync<long>("select count(*) from site.creation_receipts where site_id = @id", ("id", reference)),
        await ScalarAsync<long>("select count(*) from site.creation_scopes where site_id = @id", ("id", reference)));

    public async ValueTask DisposeAsync()
    {
        await _transaction.DisposeAsync();
        if (_ownsConnection)
        {
            await _connection.DisposeAsync();
        }
    }

    private static async Task<Session> StartAsync(NpgsqlConnection connection, string? subject, bool ownsConnection)
    {
        var session = new Session(connection, await connection.BeginTransactionAsync(Token), ownsConnection);
        if (subject is not null)
        {
            await session.ExecuteAsync("select set_config('app.user_id', @subject, true)", ("subject", subject));
        }

        return session;
    }

    private Task<int> InsertAsync(string table, params (string Name, object? Value)[] columns) =>
        ExecuteAsync(
            $"insert into {table} ({string.Join(", ", columns.Select(column => column.Name))}) "
            + $"values ({string.Join(", ", columns.Select(column => "@" + column.Name))})",
            columns);

    private NpgsqlCommand Command(string sql, (string Name, object? Value)[] parameters)
    {
        var command = new NpgsqlCommand(sql, _connection, _transaction);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }
}
