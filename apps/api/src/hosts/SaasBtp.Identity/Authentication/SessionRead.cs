namespace SaasBtp.Identity.Authentication;

/// <summary>
/// Whether a session is active: its OpenIddict authorization exists, is valid and belongs to the account
/// (ADR-ARCH-057 decision 4), less than the 30 days of a session ago (ADR-ARCH-044 decision 4). Read from the host's own table as <c>saasbtp_identity</c>, at every request,
/// with no cache, so that a session that ended is refused from its next request.
/// </summary>
/// <remarks>
/// <para>
/// The one access of this host to its tables outside a unit of work (the extension of ADR-ARCH-053 decision
/// 4): a connection of its own, without a context, in an explicit read-only transaction. Every unit of work of
/// a signed-in person reads the session again under a lock, in the module.
/// </para>
/// <para>
/// The 30 days are the server's refresh token lifetime, counted from the authorization's creation, the
/// sign-in, as the module counts them for the refresh tokens. An access token refreshed just before they end
/// outlives them by up to its own 10 minutes, so its expiry does not say that the session has not ended.
/// </para>
/// <para>
/// A failure is thrown as its class only: the driver's messages can quote the connection string, and the
/// handler logs the exception it rethrows.
/// </para>
/// </remarks>
internal sealed class SessionRead(
    IConfiguration configuration, IOptionsMonitor<OpenIddictServerOptions> server, TimeProvider clock)
{
    /// <summary>Reads whether <paramref name="session"/> is an active session of <paramref name="account"/>.</summary>
    /// <exception cref="SessionReadException">The session could not be read.</exception>
    public async Task<bool> IsActiveAsync(Guid session, Guid account, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new NpgsqlConnection(
                configuration.GetConnectionString(DatabaseHealthCheck.ConnectionStringName));
            await connection.OpenAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            // First in the transaction, which is then read-only whatever follows.
            await using (var readOnly = new NpgsqlCommand("set transaction read only", connection, transaction))
            {
                await readOnly.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var command = new NpgsqlCommand(
                """
                select exists (
                  select 1 from identity.authorizations a
                  where a.id = @session and a.subject = @account and a.status = @status
                    and a.creation_date > @oldest)
                """,
                connection,
                transaction);
            command.Parameters.AddWithValue("session", session);
            command.Parameters.AddWithValue("account", account.ToString("D"));
            command.Parameters.AddWithValue("status", Statuses.Valid);
            command.Parameters.AddWithValue("oldest", (clock.GetUtcNow() - server.CurrentValue.RefreshTokenLifetime!.Value).UtcDateTime);
            var active = (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
            await transaction.CommitAsync(cancellationToken);

            return active;
        }
        catch (Exception failure) when (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new SessionReadException(failure is PostgresException { SqlState: var state }
                ? $"The session could not be read: {failure.GetType().Name} {state}."
                : $"The session could not be read: {failure.GetType().Name}.");
        }
    }
}

/// <summary>The host could not read a session: the request is answered 500, the token neither accepted nor refused.</summary>
internal sealed class SessionReadException : Exception
{
    public SessionReadException()
    {
    }

    public SessionReadException(string message)
        : base(message)
    {
    }

    public SessionReadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
