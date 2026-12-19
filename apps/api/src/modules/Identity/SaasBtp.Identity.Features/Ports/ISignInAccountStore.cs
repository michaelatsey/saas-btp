using SaasBtp.Identity.Domain.Accounts;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// What a sign-in needs of the database beyond the repositories to settle on one account (contract.md §3.1; #482). A
/// recovery's effect passes a contact without holding its code challenge (ADR-ARCH-054 decision 3), so it can give the
/// contact to another account while the sign-in takes the row of the one it found, or writes the one it creates: the
/// sign-in then lets go of what it took and looks the contact up again.
/// </summary>
internal interface ISignInAccountStore
{
    /// <summary>
    /// Takes class (e) on the account's row as <see cref="IAccountRepository.HoldAsync"/> does, so that
    /// <see cref="LetGoAsync"/> can release it before the unit of work ends.
    /// </summary>
    /// <param name="account">The account, as <see cref="IAccountRepository.FindByContactAsync"/> found it.</param>
    /// <param name="cancellationToken">Cancels the hold.</param>
    /// <returns>True when the row is held; false when the account no longer exists.</returns>
    /// <exception cref="InvalidOperationException">No unit of work's transaction is open.</exception>
    ValueTask<bool> HoldAsync(AccountId account, CancellationToken cancellationToken = default);

    /// <summary>
    /// Releases the row <see cref="HoldAsync"/> took last, so that another account's is never taken behind it, against
    /// their order (ADR-ARCH-057 decision 5 (e)). The locks taken before it stay held.
    /// </summary>
    /// <remarks>
    /// It undoes whatever the unit of work wrote since: the caller has written nothing since,
    /// <see cref="TryCreateAsync"/>'s refusal included, which leaves nothing written.
    /// </remarks>
    /// <param name="cancellationToken">Cancels the release.</param>
    /// <exception cref="InvalidOperationException">No unit of work's transaction is open.</exception>
    ValueTask LetGoAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes <paramref name="account"/> at once, with every other change pending in the caller's unit of work, which
    /// commits it: only the write tells whether the contact is still free.
    /// </summary>
    /// <param name="account">The account, as <see cref="Account.Create"/> returned it.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>
    /// True once it is written. False when another account holds its contact (INV-ACCESS-10): nothing of the account is
    /// written or pending, the unit of work goes on, its locks held and its other changes still pending.
    /// </returns>
    /// <exception cref="InvalidOperationException">No unit of work's transaction is open.</exception>
    ValueTask<bool> TryCreateAsync(Account account, CancellationToken cancellationToken = default);
}
