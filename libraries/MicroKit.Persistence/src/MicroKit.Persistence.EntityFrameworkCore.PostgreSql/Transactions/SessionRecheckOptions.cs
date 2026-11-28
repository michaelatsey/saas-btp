namespace MicroKit.Persistence.EntityFrameworkCore.PostgreSql;

/// <summary>
/// Turns on, for a context registered by <see cref="PostgreSqlEfCoreBuilderExtensions.UsePostgreSQL{TContext}"/>,
/// the shared advisory lock on the caller's account and the session re-check of ADR-ARCH-054
/// decision 4, run in every transaction right after the subject statement.
/// </summary>
/// <remarks>
/// Added in this repository (ADR-ARCH-035 §8, issue #257). The library names no object of the
/// Identity module: the host gives the statement, for the API
/// <c>select identity.session_is_active(@session)</c> (ADR-ARCH-053 decision 5).
/// </remarks>
public sealed record SessionRecheckOptions
{
    /// <summary>The name of the check's one parameter, without its <c>@</c>.</summary>
    public const string SessionParameterName = "session";

    /// <summary>
    /// Gets the statement that answers whether the unit of work's session is still active: constant
    /// text, never built from a value (ADR-ARCH-032 §3), whose only parameter is <c>@session</c>, a
    /// <c>uuid</c> set from <see cref="IUnitOfWorkSession.Current"/>, and which returns one row of one
    /// <c>boolean</c> column, false for an ended or absent session. False is the caller's refusal
    /// (<see cref="UnitOfWorkSessionEndedException"/>); NULL, no row, or another type is a fault of the
    /// host (<see cref="InvalidOperationException"/>). A registration whose text holds no
    /// <c>@session</c> is refused with <see cref="ArgumentException"/>: a guard against a statement that
    /// omits the parameter, matched on the text only, so it does not tell the parameter from the same
    /// text in a comment or a string literal.
    /// </summary>
    public required string CheckSql { get; init; }
}
