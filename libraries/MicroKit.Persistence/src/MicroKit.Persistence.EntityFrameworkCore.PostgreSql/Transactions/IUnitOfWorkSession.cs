namespace MicroKit.Persistence.EntityFrameworkCore.PostgreSql;

/// <summary>
/// The session of the current unit of work, which a context registered by
/// <see cref="PostgreSqlEfCoreBuilderExtensions.UsePostgreSQL{TContext}"/> with a
/// <see cref="SessionRecheckOptions"/> checks again in every transaction (ADR-ARCH-054 decision 4).
/// </summary>
/// <remarks>
/// <para>
/// Added in this repository (ADR-ARCH-035 §8, issue #257): the host implements it from the token it
/// has validated. The session is the token's <c>sid</c>, a UUID (ADR-ARCH-053 decision 5).
/// </para>
/// <para>
/// <see cref="Current"/> is <see langword="null"/> when the unit of work has no session. With the
/// re-check on, a transaction then fails to start with <see cref="InvalidOperationException"/>, a
/// fault of the host rather than a refusal of the caller: the request's own session check
/// (ADR-ARCH-043 decision 2) has already answered 401 to a token without a <c>sid</c>, so no unit of
/// work runs for one. Only a check that answers that the session is not active is the caller's
/// refusal (<see cref="UnitOfWorkSessionEndedException"/>).
/// </para>
/// <para>
/// It is resolved as <see cref="IUnitOfWorkSubject"/> is: from the scope that resolves the context,
/// or, with <see cref="ProviderOptions.PoolSize"/> set, once from the root provider, so it must then
/// be registered as a singleton that reads the current unit of work at each call; any other lifetime
/// is refused when the first context is resolved.
/// </para>
/// </remarks>
public interface IUnitOfWorkSession
{
    /// <summary>Gets the session of the current unit of work, or <see langword="null"/> without one.</summary>
    Guid? Current { get; }
}
