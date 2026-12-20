using SaasBtp.Identity.Domain.Accounts;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The sessions of a signed-in person, in the unit of work of their request (contract.md §3.2, §5; #274): a
/// session is an OpenIddict authorization, its refresh and access tokens that authorization's.
/// </summary>
/// <remarks>
/// <para>
/// Every member but <see cref="InUnitOfWorkAsync"/> runs inside it, with the account's row, (e) of
/// ADR-ARCH-057 decision 5, held by the caller: <c>for share</c> for <see cref="HoldAsync"/>,
/// <c>for update</c> for the two endings.
/// </para>
/// <para>
/// The three read the caller's session again under its lock, (g), and say whether it is still active. A
/// request calls exactly one of them, and an ending takes the lock <c>for update</c> from the start: no
/// lock on a session is ever upgraded, the deadlock ADR-ARCH-061 decision 2 refuses.
/// </para>
/// </remarks>
internal interface ISessionStore
{
    /// <summary>
    /// Runs <paramref name="operation"/> in one unit of work and commits it, flushing first what the
    /// operation changed through the unit of work; when it returns null, the caller's session has ended,
    /// and everything it wrote is rolled back. An outcome <paramref name="rolledBack"/> names is returned, but
    /// everything it wrote is rolled back too: a refusal that writes nothing (BP002-R12, #281).
    /// </summary>
    /// <typeparam name="TOutcome">What the operation comes to.</typeparam>
    /// <param name="operation">The operation; null for an ended session.</param>
    /// <param name="rolledBack">Whether the outcome is returned with nothing written; asked of every outcome but null.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>The operation's outcome, committed or rolled back as said, or null, nothing written.</returns>
    /// <exception cref="ContactTakenException">
    /// Another account took a contact the operation adds before its commit; nothing is written.
    /// </exception>
    Task<TOutcome?> InUnitOfWorkAsync<TOutcome>(
        Func<CancellationToken, Task<TOutcome?>> operation, Func<TOutcome, bool> rolledBack, CancellationToken cancellationToken = default)
        where TOutcome : class;

    /// <summary>
    /// The normalized value of the contact <paramref name="person"/>'s session was signed in with (contract.md §2,
    /// "Session"), read without a lock: it is written once, when the session is created, and never changes.
    /// </summary>
    /// <param name="person">The caller.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>The contact's normalized value, or null when the session has none.</returns>
    Task<string?> SignedInContactAsync(SignedInPerson person, CancellationToken cancellationToken = default);

    /// <summary>Holds <paramref name="person"/>'s session <c>for share</c> until the unit of work ends.</summary>
    /// <param name="person">The caller.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>Whether the session is active.</returns>
    Task<bool> HoldAsync(SignedInPerson person, CancellationToken cancellationToken = default);

    /// <summary>Ends <paramref name="person"/>'s session: its tokens revoked, then its authorization.</summary>
    /// <param name="person">The caller.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>
    /// Whether the session was active until now. False: it had ended, and the unit of work is to be rolled back.
    /// </returns>
    Task<bool> EndAsync(SignedInPerson person, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends every other session of <paramref name="person"/>'s account, a sign-in whose code is not
    /// exchanged yet included: their tokens revoked, then their authorizations.
    /// </summary>
    /// <param name="person">The caller, whose own session goes on.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>
    /// Whether the caller's session is active. False: it had ended, and the unit of work is to be rolled back.
    /// </returns>
    Task<bool> EndOthersAsync(SignedInPerson person, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends every session of <paramref name="account"/> for someone who is not signed in to it, an assisted recovery's
    /// requester (TSK-9, BP002-AC-52), a sign-in whose code is not exchanged yet included: their tokens revoked, (f), then
    /// their authorizations, (g).
    /// </summary>
    /// <param name="account">The account, whose row the caller holds <c>for update</c>: a sign-in, which creates a session, waits for it.</param>
    /// <param name="cancellationToken">Cancels the ending.</param>
    Task EndAllAsync(AccountId account, CancellationToken cancellationToken = default);
}

/// <summary>
/// A contact the unit of work adds was taken by another account before its commit, which the contacts' unique key refused
/// (INV-ACCESS-10): a recovery's effect passes a contact without holding its code challenge (ADR-ARCH-054 decision 3).
/// </summary>
#pragma warning disable CA1032, CA1064 // Thrown by the session store alone; the addition and the change of a contact answer it.
internal sealed class ContactTakenException(Exception violation)
    : Exception("Another account took the contact before it was written.", violation);
#pragma warning restore CA1032, CA1064
