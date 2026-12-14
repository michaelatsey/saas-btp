using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Features.Means.Read;

namespace SaasBtp.Identity.Features.Contacts.ChangeContact;

/// <summary>
/// The body of the change's 200 (contract.md §3.2, "200: the contacts"): the account's contacts only, not the
/// means, which grow with the factor and the recovery (#278, #281).
/// </summary>
/// <param name="Contacts">The contacts the account holds, the oldest confirmed first.</param>
internal sealed record ContactsResponse(IReadOnlyList<ContactResponse> Contacts)
{
    /// <summary>The representation of <paramref name="account"/>'s contacts.</summary>
    public static ContactsResponse Of(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);

        return new([.. account.Contacts.Select(ContactResponse.Of)]);
    }
}
