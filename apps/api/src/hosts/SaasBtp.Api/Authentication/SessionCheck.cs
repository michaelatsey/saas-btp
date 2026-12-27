using Npgsql;

namespace SaasBtp.Api.Authentication;

/// <summary>
/// Whether the session of a token is active, read at every request with no cache (ADR-ARCH-043 decision 2),
/// so that a session that ended is refused from its next request: <c>identity.session_is_active</c>, the one
/// object of the schema <c>identity</c> the API uses (ADR-ARCH-053 decision 5). Each unit of work reads it
/// again, under the account's shared lock, with the same statement (<see cref="CheckSql"/>, ADR-ARCH-054
/// decision 4).
/// </summary>
/// <remarks>
/// <para>
/// It runs before any unit of work, on a connection of its own: a transaction opened read-only, whose first
/// statement sets the token's subject for the transaction, as every transaction of the API does. The
/// function reads under that subject, so another account's session reads as absent.
/// </para>
/// <para>
/// It does not count the session's 30 days: the identity host lets no access token outlive them
/// (ADR-ARCH-089), and the token's expiry has been checked before.
/// </para>
/// <para>
/// A failure is thrown as its class only: the driver's messages can quote the connection string, and the
/// JWT bearer handler logs the exception it rethrows.
/// </para>
/// </remarks>
internal sealed class SessionCheck(IConfiguration configuration)
{
    /// <summary>The check, its one parameter the session, as <c>SessionRecheckOptions</c> names it.</summary>
    public const string CheckSql = "select identity.session_is_active(@session)";

    private const string SetSubjectSql = "select set_config('app.user_id', @subject, true)";

    /// <summary>Whether <paramref name="session"/> is an active session of <paramref name="subject"/>.</summary>
    /// <exception cref="SessionCheckException">The session could not be read.</exception>
    public async Task<bool> IsActiveAsync(Guid session, Guid subject, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new NpgsqlConnection(
                configuration.GetConnectionString(DatabaseHealthCheck.ConnectionStringName));
            await connection.OpenAsync(cancellationToken);

            // One round trip for the four statements (ADR-ARCH-053, Consequences). The transaction is opened by a
            // statement, since the driver's own would begin read-write; one left open by a failure is rolled
            // back when the connection returns to the pool.
            await using var batch = new NpgsqlBatch(connection)
            {
                BatchCommands =
                {
                    new NpgsqlBatchCommand("begin transaction read only"),
                    new NpgsqlBatchCommand(SetSubjectSql) { Parameters = { new("subject", subject.ToString("D")) } },
                    new NpgsqlBatchCommand(CheckSql) { Parameters = { new("session", session) } },
                    new NpgsqlBatchCommand("commit"),
                },
            };
            object? answer = null;
            await using (var reader = await batch.ExecuteReaderAsync(cancellationToken))
            {
                // The subject's result, then the check's.
                if (await reader.NextResultAsync(cancellationToken) && await reader.ReadAsync(cancellationToken))
                {
                    answer = reader.GetValue(0);
                }

                // To the end, so that a commit that fails is a failure of the read.
                while (await reader.NextResultAsync(cancellationToken))
                {
                }
            }

            return answer is bool active ? active : throw new InvalidOperationException();
        }
        catch (Exception failure) when (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new SessionCheckException(failure is PostgresException { SqlState: var state }
                ? $"The session could not be read: {failure.GetType().Name} {state}."
                : $"The session could not be read: {failure.GetType().Name}.");
        }
    }
}

/// <summary>The host could not read a session: the request is answered 500, the token neither accepted nor refused.</summary>
internal sealed class SessionCheckException : Exception
{
    public SessionCheckException()
    {
    }

    public SessionCheckException(string message)
        : base(message)
    {
    }

    public SessionCheckException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
