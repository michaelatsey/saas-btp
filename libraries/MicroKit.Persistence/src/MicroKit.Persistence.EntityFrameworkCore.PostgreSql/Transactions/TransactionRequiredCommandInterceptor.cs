using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MicroKit.Persistence.EntityFrameworkCore.PostgreSql;

/// <summary>
/// Refuses any command EF Core sends outside a transaction, before it reaches the database
/// (ADR-ARCH-033 §4, ADR-ARCH-053 decision 4): every command runs in the transaction of a unit of
/// work, and on a context registered by <c>UsePostgreSQL</c> a command without one would also run
/// without a subject.
/// </summary>
/// <remarks>
/// Added in this repository (ADR-ARCH-035 §8). <see cref="WithSubject"/> serves the contexts of
/// <c>UsePostgreSQL</c> and <see cref="WithoutSubject"/> those of <c>UsePostgreSQLWithoutSubject</c>
/// (issue #256): they refuse the same commands, and only their messages differ. Stateless: each
/// instance serves every context of its registration.
/// </remarks>
internal sealed class TransactionRequiredCommandInterceptor : DbCommandInterceptor
{
    private readonly string _refusal;

    private TransactionRequiredCommandInterceptor(string refusal)
    {
        _refusal = refusal;
    }

    /// <summary>Gets the instance of a context whose transactions set the subject first.</summary>
    public static TransactionRequiredCommandInterceptor WithSubject { get; } = new(
        "A command was sent outside a transaction and refused before it reached the database. "
        + "Every command runs inside the transaction of a unit of work, which sets its subject first "
        + "(ADR-ARCH-033 §4).");

    /// <summary>Gets the instance of a context whose transactions carry no subject (ADR-ARCH-053 decision 4).</summary>
    public static TransactionRequiredCommandInterceptor WithoutSubject { get; } = new(
        "A command was sent outside a transaction and refused before it reached the database. "
        + "Every command runs inside the transaction of a unit of work (ADR-ARCH-033 §4, ADR-ARCH-053 decision 4).");

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        EnsureTransaction(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        EnsureTransaction(command);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        EnsureTransaction(command);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        EnsureTransaction(command);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<object> ScalarExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        EnsureTransaction(command);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
        CancellationToken cancellationToken = default)
    {
        EnsureTransaction(command);
        return ValueTask.FromResult(result);
    }

    private void EnsureTransaction(DbCommand command)
    {
        if (command.Transaction is null)
            throw new InvalidOperationException(_refusal);
    }
}
