using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Features.Contacts;

/// <summary>
/// Whether the caller's account holds a contact that <see cref="ContactReader.Read"/> refuses and
/// <see cref="ContactReader.ReadHeld"/> reads: a phone number whose country has left the destination list (#470). Such a
/// contact is accepted only as one the account holds, to be removed or replaced, or to be the target of a proof for its
/// removal; one it does not hold is answered as <see cref="ContactReader.Read"/>'s refusal.
/// </summary>
internal static class HeldContacts
{
    /// <summary>Whether <paramref name="account"/> holds <paramref name="contact"/>, read with no lock.</summary>
    /// <remarks>
    /// Read before the pending recovery and before any row is held (<c>SignedInHandler.RefusedByBodyAsync</c>), so
    /// that a contact the account does not hold holds no challenge and has no code verified; the operation reads it
    /// again under the account's row with <see cref="Holds"/>.
    /// </remarks>
    public static async Task<bool> HoldsAsync(IAccountRepository accounts, AccountId account, Contact contact, CancellationToken cancellationToken) =>
        (await accounts.FindByContactAsync(contact, cancellationToken).ConfigureAwait(false))?.Id == account;

    /// <summary>Whether <paramref name="account"/>, as read under its row, holds <paramref name="contact"/>.</summary>
    public static bool Holds(Account account, Contact contact) =>
        account.Contacts.Any(held => string.Equals(held.Contact.NormalizedValue, contact.NormalizedValue, StringComparison.Ordinal));

    /// <summary>
    /// Whether the account <paramref name="account"/> names, read under its row, which the caller holds, holds
    /// <paramref name="contact"/>.
    /// </summary>
    public static async Task<bool> HoldsUnderRowAsync(IAccountRepository accounts, AccountId account, Contact contact, CancellationToken cancellationToken) =>
        await accounts.FindAsync(account, cancellationToken).ConfigureAwait(false) is { } read && Holds(read, contact);
}
