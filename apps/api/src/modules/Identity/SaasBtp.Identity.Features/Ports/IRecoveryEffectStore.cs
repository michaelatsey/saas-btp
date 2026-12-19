using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// What a recovery's effect needs of the database beyond the repositories (contract.md §5; ADR-ARCH-054 decision 3,
/// ADR-ARCH-057 decision 5, ADR-ARCH-061 decision 5; #282): its unit of work, whose every wait for a lock is bounded,
/// the lock that keeps another account from gaining a profile meanwhile, and the end of the sessions it ends.
/// </summary>
internal interface IRecoveryEffectStore
{
    /// <summary>
    /// Runs <paramref name="operation"/> in one unit of work, no wait for a lock in it lasting more than 30 s
    /// (ADR-ARCH-054 decision 3), flushes what it changed and commits; when it returns null, everything it wrote is
    /// rolled back.
    /// </summary>
    /// <typeparam name="TResult">What the operation comes to.</typeparam>
    /// <param name="operation">The operation; null for nothing to commit.</param>
    /// <param name="cancellationToken">The host's stop.</param>
    /// <returns>What the operation returned.</returns>
    Task<TResult?> InUnitOfWorkAsync<TResult>(Func<CancellationToken, Task<TResult?>> operation, CancellationToken cancellationToken = default)
        where TResult : class;

    /// <summary>
    /// Takes, until the unit of work ends, the exclusive advisory lock of <paramref name="other"/>, class (a): every unit
    /// of work of that account in the API holds it shared, so that none writes a profile for it from then on, and one
    /// written before is seen (ADR-ARCH-054 decisions 3 to 5).
    /// </summary>
    /// <param name="other">The account that holds the recovery's new contact.</param>
    /// <param name="cancellationToken">The host's stop.</param>
    Task HoldAsync(AccountId other, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends the sessions an effect ends, their tokens revoked in one statement, (f), then their authorizations in
    /// another, (g), each in ascending identifier over both accounts (ADR-ARCH-061 decision 5): those of
    /// <paramref name="recovered"/> signed in with one of <paramref name="removed"/>, and every one of
    /// <paramref name="ended"/>.
    /// </summary>
    /// <remarks>
    /// The request ended every session of the recovered account but the requester's, signed in with a contact the recovery
    /// keeps (TSK-6): that one goes on, as does any opened since with a kept contact.
    /// </remarks>
    /// <param name="recovered">The recovered account, its row held <c>for update</c>.</param>
    /// <param name="removed">The contacts it lost.</param>
    /// <param name="ended">The account that ended, its row held before its deletion, or null when none did.</param>
    /// <param name="cancellationToken">The host's stop.</param>
    Task EndSessionsAsync(
        AccountId recovered, IReadOnlyCollection<Contact> removed, AccountId? ended, CancellationToken cancellationToken = default);
}
