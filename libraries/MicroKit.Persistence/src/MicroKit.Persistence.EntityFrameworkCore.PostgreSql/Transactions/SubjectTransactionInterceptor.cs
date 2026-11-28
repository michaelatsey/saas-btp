using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MicroKit.Persistence.EntityFrameworkCore.PostgreSql;

/// <summary>
/// Sets the subject of each transaction as its first statement:
/// <c>select set_config('app.user_id', @subject, true)</c>, sent through ADO.NET on the
/// transaction's own connection once the transaction has started, before EF Core returns it and so
/// before any other command or savepoint (ADR-ARCH-032 §3, ADR-ARCH-033 §4). With a session
/// re-check, it then takes the shared advisory lock on the subject's key and re-checks the session
/// (ADR-ARCH-054 decision 4).
/// </summary>
/// <remarks>
/// <para>
/// Added in this repository (ADR-ARCH-035 §8). The setting is transaction-local
/// (<c>is_local</c> true): it ends with the transaction, committed or rolled back, so a pooled
/// connection never carries a subject into the next one.
/// </para>
/// <para>
/// A transaction started without a subject, or whose subject could not be set, is rolled back
/// and disposed, and the start fails with an error: no command runs in it. EF Core opened the
/// connection to begin it and leaves it open until the context closes it or is disposed.
/// </para>
/// <para>
/// With a <see cref="SessionRecheckOptions"/> (issue #257), right after the subject statement and
/// each as its own command, in this order: <c>select pg_advisory_xact_lock_shared(@key)</c>, the key
/// being <see cref="AdvisoryLockKey.FromUuid"/> of the subject, which waits while another transaction
/// holds the exclusive lock on that key; then the host's check, with the session of
/// <see cref="IUnitOfWorkSession"/>. Because the check is a statement of its own sent after the lock
/// is granted, under Read Committed it sees every transaction committed while the lock waited
/// (ADR-ARCH-054 decision 4). A check answering false rolls the transaction back, which releases the
/// lock, and the start fails with <see cref="UnitOfWorkSessionEndedException"/>. A missing session, a
/// check returning no row, NULL or an answer that is not a boolean, or a transaction
/// begun with an isolation level above Read Committed (its snapshot would be taken before the lock
/// wait) fails the start with
/// <see cref="InvalidOperationException"/>; a database error in either statement fails it with that
/// error. In every case the transaction is rolled back and disposed, and no statement of the module
/// runs in it.
/// </para>
/// </remarks>
internal sealed class SubjectTransactionInterceptor : DbTransactionInterceptor
{
    internal const string SetSubjectSql = "select set_config('app.user_id', @subject, true)";
    internal const string SharedLockSql = "select pg_advisory_xact_lock_shared(@key)";

    private readonly IUnitOfWorkSubject? _subject;
    private readonly SessionRecheckOptions? _recheck;
    private readonly IUnitOfWorkSession? _session;

    public SubjectTransactionInterceptor(IUnitOfWorkSubject? subject)
        : this(subject, recheck: null, session: null)
    {
    }

    public SubjectTransactionInterceptor(
        IUnitOfWorkSubject? subject, SessionRecheckOptions? recheck, IUnitOfWorkSession? session)
    {
        _subject = subject;
        _recheck = recheck;
        _session = session;
    }

    public override DbTransaction TransactionStarted(
        DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        try
        {
            var inputs = ReadInputs(result);
            using (var command = CreateSubjectCommand(connection, result, inputs.Subject))
                command.ExecuteNonQuery();

            if (inputs.Session is { } session)
            {
                using (var command = CreateLockCommand(connection, result, inputs.Subject))
                    command.ExecuteNonQuery();

                using var check = CreateCheckCommand(connection, result, session);
                EnsureActive(check.ExecuteScalar());
            }
        }
        catch
        {
            Abandon(result);
            throw;
        }

        return result;
    }

    public override async ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection, TransactionEndEventData eventData, DbTransaction result,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var inputs = ReadInputs(result);
            await using (var command = CreateSubjectCommand(connection, result, inputs.Subject))
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            if (inputs.Session is { } session)
            {
                await using (var command = CreateLockCommand(connection, result, inputs.Subject))
                    await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

                await using var check = CreateCheckCommand(connection, result, session);
                EnsureActive(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
            }
        }
        catch
        {
            await AbandonAsync(result).ConfigureAwait(false);
            throw;
        }

        return result;
    }

    // Everything the statements need, read before any is sent: a missing input sends none.
    private (Guid Subject, Guid? Session) ReadInputs(DbTransaction transaction)
    {
        var subject = _subject?.Current ?? throw new InvalidOperationException(
            _subject is null
                ? "A transaction was started without a subject: no IUnitOfWorkSubject is registered. "
                  + "Register the host's implementation of IUnitOfWorkSubject (ADR-ARCH-033 §4)."
                : "A transaction was started without a subject: IUnitOfWorkSubject.Current is null. "
                  + "Every transaction runs for an authenticated subject (ADR-ARCH-033 §4).");

        if (_recheck is null)
            return (subject, null);

        // Unspecified is allowed: Npgsql begins such a transaction with an explicit READ COMMITTED,
        // whatever the server's default (pinned by SessionRecheckTests).
        if (transaction.IsolationLevel is not (IsolationLevel.Unspecified or IsolationLevel.ReadUncommitted or IsolationLevel.ReadCommitted))
        {
            throw new InvalidOperationException(
                $"A transaction was started with isolation level {transaction.IsolationLevel} on a context that re-checks "
                + "its session: its snapshot would be taken before the shared lock is granted, so the session check could "
                + "miss a commit made while it waited. Begin it at Read Committed (ADR-ARCH-054 decision 4).");
        }

        var session = _session?.Current ?? throw new InvalidOperationException(
            _session is null
                ? "A transaction was started without a session to re-check: no IUnitOfWorkSession is registered. "
                  + "Register the host's implementation of IUnitOfWorkSession (ADR-ARCH-054 decision 4)."
                : "A transaction was started without a session to re-check: IUnitOfWorkSession.Current is null. "
                  + "The request's session check refuses a token without a session before any unit of work runs "
                  + "(ADR-ARCH-043 decision 2).");

        return (subject, session);
    }

    private static DbCommand CreateSubjectCommand(DbConnection connection, DbTransaction transaction, Guid subject) =>
        CreateCommand(connection, transaction, SetSubjectSql, "subject", DbType.String, subject.ToString());

    private static DbCommand CreateLockCommand(DbConnection connection, DbTransaction transaction, Guid subject) =>
        CreateCommand(connection, transaction, SharedLockSql, "key", DbType.Int64, AdvisoryLockKey.FromUuid(subject));

    private DbCommand CreateCheckCommand(DbConnection connection, DbTransaction transaction, Guid session) =>
        CreateCommand(
            connection, transaction, _recheck!.CheckSql, SessionRecheckOptions.SessionParameterName, DbType.Guid, session);

    private static DbCommand CreateCommand(
        DbConnection connection, DbTransaction transaction, string sql, string name, DbType type, object value)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // a constant text, the provider's or the host's; its value is a parameter (ADR-ARCH-032 §3)
        command.CommandText = sql;
#pragma warning restore CA2100
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value;
        command.Parameters.Add(parameter);
        return command;
    }

    private static void EnsureActive(object? answer)
    {
        switch (answer)
        {
            case true:
                return;
            case false:
                throw new UnitOfWorkSessionEndedException();
            case null:
                // No row at all: the host's statement does not answer, which is its fault, not the
                // caller's (ADR-ARCH-043 decision 2: unreadable is a 500).
                throw new InvalidOperationException(
                    "The session check returned no row: SessionRecheckOptions.CheckSql must return one row of one boolean "
                    + "column (ADR-ARCH-054 decision 4).");
            case DBNull:
                // NULL is not an answer: identity.session_is_active answers false for an absent
                // session (ADR-ARCH-053 decision 5), so NULL is a fault of the host's statement.
                throw new InvalidOperationException(
                    "The session check answered NULL: SessionRecheckOptions.CheckSql must answer true or false, false "
                    + "for an ended or absent session (ADR-ARCH-054 decision 4, ADR-ARCH-053 decision 5).");
            default:
                throw new InvalidOperationException(
                    $"The session check answered a {answer.GetType().Name}, not a boolean: SessionRecheckOptions.CheckSql "
                    + "must return one row of one boolean column (ADR-ARCH-054 decision 4).");
        }
    }

    // Runs while an exception is in flight: a failure here must not replace it.
#pragma warning disable CA1031 // never mask the in-flight exception
    private static void Abandon(DbTransaction transaction)
    {
        try
        {
            transaction.Rollback();
        }
        catch (Exception)
        {
        }

        transaction.Dispose();
    }

    private static async ValueTask AbandonAsync(DbTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }

        await transaction.DisposeAsync().ConfigureAwait(false);
    }
#pragma warning restore CA1031
}
