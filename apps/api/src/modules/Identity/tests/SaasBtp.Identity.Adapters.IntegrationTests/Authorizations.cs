using Npgsql;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// OpenIddict authorizations written as the identity host writes them, as <c>saasbtp_identity</c>,
/// and read as the API reads them, as <c>saasbtp_api</c> in a read-only transaction whose first
/// statement sets its subject (ADR-ARCH-053 decision 5).
/// </summary>
internal static class Authorizations
{
    /// <summary>Inserts an authorization of <paramref name="subject"/> with <paramref name="status"/>; returns its identifier.</summary>
    public static async Task<Guid> InsertAsync(IdentityDatabase database, Guid subject, string status)
    {
        var id = Guid.CreateVersion7();
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.authorizations (id, creation_date, status, subject, type)
            values (@id, now(), @status, @subject, 'ad-hoc')
            """,
            ("id", id),
            ("status", status),
            ("subject", subject.ToString()));

        return id;
    }

    /// <summary>
    /// Runs <paramref name="sql"/> as <c>saasbtp_api</c>, in a read-only transaction whose first statement
    /// is <c>select set_config('app.user_id', @sub, true)</c>, and returns the first column of each row.
    /// A null <paramref name="subject"/> sets no subject.
    /// </summary>
    public static async Task<List<T>> ReadAsApiAsync<T>(IdentityDatabase database, Guid? subject, string sql, params (string Name, object Value)[] parameters)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(database.Api);
        await connection.OpenAsync(cancellationToken);
        // The transaction is opened read-only by its own start, so that the subject statement is the
        // first statement inside it, as ADR-ARCH-032 §3 requires.
        await using (var start = new NpgsqlCommand("start transaction read only", connection))
        {
            await start.ExecuteNonQueryAsync(cancellationToken);
        }

        if (subject is { } sub)
        {
            await using var setSubject = new NpgsqlCommand("select set_config('app.user_id', @sub, true)", connection);
            setSubject.Parameters.AddWithValue("sub", sub.ToString());
            await setSubject.ExecuteScalarAsync(cancellationToken);
        }

        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var rows = new List<T>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(reader.GetFieldValue<T>(0));
            }
        }

        await using (var commit = new NpgsqlCommand("commit", connection))
        {
            await commit.ExecuteNonQueryAsync(cancellationToken);
        }

        return rows;
    }

    /// <summary>Reads identifiers as <c>saasbtp_api</c>; see <see cref="ReadAsApiAsync{T}"/>.</summary>
    public static Task<List<Guid>> ReadAsApiAsync(IdentityDatabase database, Guid? subject, string sql) =>
        ReadAsApiAsync<Guid>(database, subject, sql);

    /// <summary>What <c>identity.session_is_active(sid)</c> answers <c>saasbtp_api</c> for <paramref name="subject"/>.</summary>
    public static async Task<bool> SessionIsActiveAsync(IdentityDatabase database, Guid subject, Guid sid) =>
        Assert.Single(await ReadAsApiAsync<bool>(database, subject, "select identity.session_is_active(@sid)", ("sid", sid)));
}
