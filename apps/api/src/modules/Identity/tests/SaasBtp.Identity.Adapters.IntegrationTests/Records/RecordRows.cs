using Npgsql;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Records;

/// <summary>
/// The rows of the three record tables the retention tests write (ADR-ARCH-050 decisions 3 and 4, ADR-ARCH-081; #288),
/// committed as <c>saasbtp_identity</c>, each dated an age before the database's clock, the calendar counted in UTC, as
/// the delete policies count it: a test never passes the application's cutoff to the database.
/// </summary>
internal static class RecordRows
{
    /// <summary>Just past the 2 years: a minute more.</summary>
    public const string Past = "2 years 1 minute";

    /// <summary>Just inside the 2 years: a minute less.</summary>
    public const string Inside = "2 years -1 minute";

    /// <summary>The instant <c>@age</c> before the database's clock, the calendar counted in UTC.</summary>
    public const string AgoSql = "((now() at time zone 'UTC') - @age::interval) at time zone 'UTC'";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Writes a notice of a new account, with its recipient, and returns its id.</summary>
    public static async Task<Guid> NoticeAsync(IdentityDatabase database, string age = "0 seconds")
    {
        var id = Guid.CreateVersion7();
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            $$"""
            insert into identity.notices
              (id, account_id, recipient_kind, recipient_value, recipient_normalized_value, kind, content, event_at,
               retry_rule, recorded_at, attempts, next_attempt_at, sent_at)
            values (@id, @account, 'phone', '+2250700000000', '+2250700000000', 'contact_added', '{}'::jsonb, {{AgoSql}},
                    'day', {{AgoSql}}, 0, {{AgoSql}}, {{AgoSql}})
            """,
            ("id", id), ("account", Guid.CreateVersion7()), ("age", age));
        return id;
    }

    /// <summary>Writes a dispute of <paramref name="notice"/>, <paramref name="age"/> old, and returns its id.</summary>
    public static async Task<Guid> DisputeAsync(IdentityDatabase database, Guid notice, string age)
    {
        var id = Guid.CreateVersion7();
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            $$"""
            insert into identity.dispute_records (id, notice_id, reported, path, operator_id, recorded_at)
            values (@id, @notice, 'Je n''ai pas ajouté ce numéro.', 'remove_contact', @operator, {{AgoSql}})
            """,
            ("id", id), ("notice", notice), ("operator", Guid.CreateVersion7()), ("age", age));
        return id;
    }

    /// <summary>Writes an assisted request, <paramref name="age"/> old, and returns its id.</summary>
    public static async Task<Guid> RequestAsync(IdentityDatabase database, string age)
    {
        var id = Guid.CreateVersion7();
        var added = $"awa.{Guid.NewGuid():N}@example.ci";
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            $$"""
            insert into identity.assisted_requests
              (id, requester_name, former_contact_kind, former_contact_value, former_contact_normalized_value,
               new_contact_kind, new_contact_value, new_contact_normalized_value, operator_id, requested_at)
            values (@id, 'Awa', 'phone', '+2250700000000', '+2250700000000', 'email', @added, @added, @operator, {{AgoSql}})
            """,
            ("id", id), ("added", added), ("operator", Guid.CreateVersion7()), ("age", age));
        return id;
    }

    /// <summary>
    /// Writes an assisted recovery's record: its requested row, and, unless <paramref name="outcomeAge"/> is null (a
    /// pending recovery), its outcome row, that old. Returns the recovery's id.
    /// </summary>
    public static async Task<Guid> AssistedAsync(IdentityDatabase database, string? outcomeAge, string requestedAge = "3 years")
    {
        var recovery = Guid.CreateVersion7();
        await using var connection = new NpgsqlConnection(database.Identity);
        await connection.OpenAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        await InsertAssistedRowAsync(connection, transaction, recovery, "requested", requestedAge);
        if (outcomeAge is not null)
            await InsertAssistedRowAsync(connection, transaction, recovery, "took_effect", outcomeAge);
        await transaction.CommitAsync(Token);
        return recovery;
    }

    /// <summary>Inserts one row of an assisted recovery's record in <paramref name="transaction"/>.</summary>
    public static async Task InsertAssistedRowAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid recovery, string entry, string age)
    {
        await using var command = new NpgsqlCommand(
            $$"""
            insert into identity.assisted_recovery_records
              (id, recovery_id, entry, requester_name, new_contact_kind, new_contact_value, new_contact_normalized_value,
               operator_id, recorded_at, replaces)
            values (@id, @recovery, @entry, 'Awa', 'email', 'awa@example.ci', 'awa@example.ci', @operator, {{AgoSql}},
                    '{"contacts": [], "factor": false}'::jsonb)
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("id", Guid.CreateVersion7());
        command.Parameters.AddWithValue("recovery", recovery);
        command.Parameters.AddWithValue("entry", entry);
        command.Parameters.AddWithValue("operator", Guid.CreateVersion7());
        command.Parameters.AddWithValue("age", age);
        await command.ExecuteNonQueryAsync(Token);
    }

    /// <summary>The entries of the recovery's record still held, sorted.</summary>
    public static Task<List<string>> EntriesAsync(IdentityDatabase database, Guid recovery) =>
        database.ReadAsSuperuserAsync(
            "select entry from identity.assisted_recovery_records where recovery_id = @recovery order by entry", ("recovery", recovery));

    /// <summary>Whether the row of <paramref name="table"/> with <paramref name="id"/> is still held.</summary>
    public static async Task<bool> HeldAsync(IdentityDatabase database, string table, Guid id) =>
        (await database.ReadAsSuperuserAsync($"select id::text from identity.{table} where id = @id", ("id", id))).Count == 1;

    /// <summary>
    /// Runs <paramref name="sql"/> as <c>saasbtp_identity</c> in a transaction of its own under the session time zone
    /// <paramref name="zone"/>, and commits: the rows it changed.
    /// </summary>
    public static async Task<int> AsIdentityAsync(IdentityDatabase database, string sql, string zone = "UTC", params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(database.Identity);
        await connection.OpenAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        await using (var set = new NpgsqlCommand($"set local time zone '{zone}'", connection, transaction))
            await set.ExecuteNonQueryAsync(Token);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var changed = await command.ExecuteNonQueryAsync(Token);
        await transaction.CommitAsync(Token);
        return changed;
    }
}
