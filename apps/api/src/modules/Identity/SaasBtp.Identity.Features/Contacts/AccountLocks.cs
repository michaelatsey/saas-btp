using SaasBtp.Identity.Domain.Accounts;

namespace SaasBtp.Identity.Features.Contacts;

/// <summary>
/// The account rows, class (e) of ADR-ARCH-057 decision 5, of an operation that brings a new contact into the
/// caller's account (#276, #277): the caller's row <c>for update</c> and, when another account held the new contact
/// at the lookup after its correct code, that account's row <c>for share</c>, the two in ascending order of
/// identifier, as PostgreSQL orders uuid: byte-wise, in RFC 9562's order.
/// </summary>
internal static class AccountLocks
{
    /// <summary>Takes the caller's row and, when it is another account, the holder's, in ascending order.</summary>
    /// <param name="accounts">The accounts.</param>
    /// <param name="account">The caller's account.</param>
    /// <param name="holder">The account that held the new contact at the lookup, or null when none did.</param>
    /// <param name="cancellationToken">The unit of work's cancellation.</param>
    /// <returns>Whether the caller's account exists.</returns>
    public static async Task<bool> HoldAsync(
        IAccountRepository accounts, AccountId account, AccountId? holder, CancellationToken cancellationToken)
    {
        if (holder is not { } other || other == account)
            return await accounts.HoldForChangeAsync(account, cancellationToken).ConfigureAwait(false);

        if (Compare(other, account) < 0)
        {
            await accounts.HoldAsync(other, cancellationToken).ConfigureAwait(false);
            return await accounts.HoldForChangeAsync(account, cancellationToken).ConfigureAwait(false);
        }

        var exists = await accounts.HoldForChangeAsync(account, cancellationToken).ConfigureAwait(false);
        await accounts.HoldAsync(other, cancellationToken).ConfigureAwait(false);
        return exists;
    }

    private static int Compare(AccountId x, AccountId y) =>
        x.Value.ToByteArray(bigEndian: true).AsSpan().SequenceCompareTo(y.Value.ToByteArray(bigEndian: true));
}
