using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Features.Means.Read;

/// <summary>
/// The body of <c>GET /api/v1/me/means</c>'s 200 (contract.md §3.2): the account's contacts. The operator
/// factor and the pending recovery of that row come with the operations that store them (#278, #281).
/// </summary>
/// <param name="Contacts">The contacts the account holds, the oldest confirmed first.</param>
internal sealed record MeansResponse(IReadOnlyList<ContactResponse> Contacts)
{
    /// <summary>The representation of <paramref name="account"/>'s means.</summary>
    public static MeansResponse Of(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);

        return new([.. account.Contacts.Select(ContactResponse.Of)]);
    }
}

/// <summary>A contact of the account.</summary>
/// <param name="Kind"><c>phone</c> or <c>email</c>.</param>
/// <param name="Value">The contact as it is stored, a phone number in E.164.</param>
/// <param name="Confirmed">Whether its control was proved: true, as a contact enters an account only then.</param>
internal sealed record ContactResponse(string Kind, string Value, bool Confirmed)
{
    /// <summary>The representation of <paramref name="held"/>.</summary>
    public static ContactResponse Of(AccountContact held)
    {
        ArgumentNullException.ThrowIfNull(held);

        var kind = held.Contact.Kind switch
        {
            ContactKind.Phone => "phone",
            ContactKind.Email => "email",
            _ => throw new InvalidOperationException($"A contact of a kind the means do not represent: {held.Contact.Kind}."),
        };

        return new(kind, held.Contact.Value, Confirmed: true);
    }
}
