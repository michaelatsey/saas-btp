using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.SignedIn;

/// <summary>
/// The base of the handler of every signed-in operation (contract.md §3.2; #274): one unit of work, its
/// locks in the order of ADR-ARCH-057 decision 5, and the caller's session read again under a lock, last
/// (its decision 4).
/// </summary>
/// <remarks>
/// <para>
/// The order of the refusals of contract.md §3.2: the host has already refused a request without an active
/// session, 401, before its body is read; the operation's endpoint checks the body, and, here, first, the part of
/// the body only the account can decide (<see cref="RefusedByBodyAsync"/>); then the pending recovery, 409, then
/// codes and proofs, then the operation's own refusals. A session found ended at the
/// re-read outranks them all: everything is rolled back, a refusal's counts included, and the answer is 401.
/// </para>
/// <para>
/// The locks: the classes before the account, (b) to (d), taken by the operation that has some before the
/// account (<see cref="HoldBeforeAccountAsync"/>: an addition takes its contact's code challenge there, #276);
/// the account, (e) (<see cref="HoldAccountAsync"/>); the pending recovery and the operation's own
/// rows, read and changed once it is held (<see cref="OperateAsync"/>); the session, (g)
/// (<see cref="ConfirmSessionAsync"/>). The day's count of an operation that sends a code, (h), comes
/// after the session, last of all.
/// </para>
/// <para>
/// The pending recovery (BP002-R12, #281) refuses every operation that gives <see cref="WhileRecoveryPending"/>,
/// before any code or proof is verified or counted, and writes nothing: the unit of work is rolled back. It is
/// read first with no lock, so that in the usual case no row of (b) to (d) is held and no code verified; then
/// again once the account's row is held, so that a recovery asked meanwhile, whose request held that row, is seen
/// (contract.md §5, "A change and a recovery request racing"): a code verified between the two reads leaves no
/// trace, its failure included.
/// </para>
/// </remarks>
/// <typeparam name="TOutcome">What the operation comes to, a refusal of its own included.</typeparam>
internal abstract class SignedInHandler<TOutcome>(
    ICaller caller, IAccountRepository accounts, ISessionStore sessions, IRecoveryRepository recoveries)
    where TOutcome : class
{
    private bool _refused;

    /// <summary>The account, for the operation and the endings.</summary>
    protected IAccountRepository Accounts { get; } = accounts;

    /// <summary>The sessions, for the endings.</summary>
    protected ISessionStore Sessions { get; } = sessions;

    /// <summary>The recoveries, for the pending one.</summary>
    protected IRecoveryRepository Recoveries { get; } = recoveries;

    /// <summary>
    /// What the operation answers while a recovery of the account is pending (BP002-R12): 409 "A recovery of this
    /// account is pending." for every change of the means, a recovery request included; null, the default, for an
    /// operation a pending recovery does not refuse (reading the means, ending sessions, the cancel).
    /// </summary>
    protected virtual TOutcome? WhileRecoveryPending => null;

    /// <summary>
    /// Whether <paramref name="outcome"/> rolls the unit of work back, for an operation that writes before it knows its
    /// refusal (the cancel, #283); never by default, so that a refusal keeps the failures it counted (contract.md §3.2).
    /// </summary>
    protected virtual bool WritesNothing(TOutcome outcome) => false;

    /// <summary>Runs the operation for the caller.</summary>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>
    /// The operation's outcome, committed unless it writes nothing, or null when the caller has no active session any more: nothing
    /// is written then.
    /// </returns>
    public async Task<TOutcome?> HandleAsync(CancellationToken cancellationToken = default)
    {
        if (caller.Current is not { } person)
            return null;

        return await Sessions.InUnitOfWorkAsync(
            async token =>
            {
                if (await RefusedByBodyAsync(person, token).ConfigureAwait(false) is { } refused)
                {
                    _refused = true;
                    return await ConfirmSessionAsync(person, token).ConfigureAwait(false) ? refused : null;
                }

                if (await RefusedByRecoveryAsync(person, token).ConfigureAwait(false))
                    return await ConfirmSessionAsync(person, token).ConfigureAwait(false) ? WhileRecoveryPending : null;

                await HoldBeforeAccountAsync(person, token).ConfigureAwait(false);

                // An account that no longer exists has no session.
                if (!await HoldAccountAsync(person.Account, token).ConfigureAwait(false))
                    return null;

                var outcome = await RefusedByRecoveryAsync(person, token).ConfigureAwait(false)
                    ? WhileRecoveryPending
                    : await OperateAsync(person, token).ConfigureAwait(false);

                return await ConfirmSessionAsync(person, token).ConfigureAwait(false) ? outcome : null;
            },
            outcome => _refused || WritesNothing(outcome),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> RefusedByRecoveryAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        if (WhileRecoveryPending is null)
            return false;

        _refused = await Recoveries.PendingAsync(person.Account, cancellationToken).ConfigureAwait(false) is not null;
        return _refused;
    }

    /// <summary>
    /// A refusal of the body that only the caller's account can decide, such as a contact the account may hold whose
    /// country has left the destination list (#470); none by default. It is read first in the unit of work, before the
    /// pending recovery and before any row is held, so that it is answered where the body's own refusals are, which
    /// come before the pending recovery (contract.md §3.2's order). It reads with no lock and holds nothing: an
    /// operation that uses it reads the account again once its row is held. An outcome it gives ends the operation,
    /// the unit of work rolled back; the session is read again first, as in every unit of work of a signed-in
    /// operation (ADR-ARCH-057 decision 4), and one found ended outranks the refusal.
    /// </summary>
    /// <returns>The refusal, or null to go on.</returns>
    protected virtual Task<TOutcome?> RefusedByBodyAsync(SignedInPerson person, CancellationToken cancellationToken) =>
        Task.FromResult<TOutcome?>(null);

    /// <summary>
    /// Takes the rows of classes (b) to (d) the operation needs before the account (ADR-ARCH-057 decision 5:
    /// "a signed-in operation that proves contacts takes (b) for all of them before (e)"); none by default.
    /// </summary>
    protected virtual Task HoldBeforeAccountAsync(SignedInPerson person, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Takes the account's row, <c>for share</c>; an operation that changes the account's means or ends its
    /// sessions takes it <c>for update</c> instead.
    /// </summary>
    /// <returns>Whether the account exists.</returns>
    protected virtual async Task<bool> HoldAccountAsync(AccountId account, CancellationToken cancellationToken) =>
        await Accounts.HoldAsync(account, cancellationToken).ConfigureAwait(false);

    /// <summary>The operation, the account's row held. It commits nothing.</summary>
    protected abstract Task<TOutcome> OperateAsync(SignedInPerson person, CancellationToken cancellationToken);

    /// <summary>
    /// Reads the caller's session again under its lock, <c>for share</c>. An operation that ends sessions
    /// replaces this step with its ending, whose one statement on the authorizations is the re-read.
    /// </summary>
    /// <returns>Whether the session is active.</returns>
    protected virtual Task<bool> ConfirmSessionAsync(SignedInPerson person, CancellationToken cancellationToken) =>
        Sessions.HoldAsync(person, cancellationToken);
}

/// <summary>
/// The base of the two endings of sessions: the account taken <c>for update</c>, so that no sign-in adds a
/// session and no other operation of the account runs meanwhile, then the ending as the re-read of the
/// caller's session (ADR-ARCH-061 decisions 2 and 5).
/// </summary>
internal abstract class EndSessionsHandler(ICaller caller, IAccountRepository accounts, ISessionStore sessions, IRecoveryRepository recoveries)
    : SignedInHandler<SessionsEnded>(caller, accounts, sessions, recoveries)
{
    /// <inheritdoc />
    protected sealed override async Task<bool> HoldAccountAsync(AccountId account, CancellationToken cancellationToken) =>
        await Accounts.HoldForChangeAsync(account, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    protected sealed override Task<SessionsEnded> OperateAsync(SignedInPerson person, CancellationToken cancellationToken) =>
        Task.FromResult(SessionsEnded.Instance);

    /// <inheritdoc />
    protected abstract override Task<bool> ConfirmSessionAsync(SignedInPerson person, CancellationToken cancellationToken);
}

/// <summary>The sessions asked to end have ended.</summary>
internal sealed class SessionsEnded
{
    public static readonly SessionsEnded Instance = new();

    private SessionsEnded()
    {
    }
}
