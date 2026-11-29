using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Adapters.Persistence.Accounts;

/// <summary>
/// The persistence adapter's record of a contact an account holds, in <c>identity.contacts</c>: the
/// domain's <c>AccountContact</c> as stored, under the identifier of its account's Identity user.
/// </summary>
internal sealed class ContactRecord
{
    /// <summary>A UUIDv7, set when the contact is written.</summary>
    public Guid Id { get; set; }

    /// <summary>The identifier of the account that holds it: its Identity user's.</summary>
    public Guid AccountId { get; set; }

    /// <summary>A phone number or an e-mail address, stored as <c>phone</c> or <c>email</c>.</summary>
    public ContactKind Kind { get; set; }

    /// <summary>The contact as recorded.</summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>The value the contacts are unique on (INV-ACCESS-10).</summary>
    public string NormalizedValue { get; set; } = string.Empty;

    /// <summary>When its control was proved, at offset zero.</summary>
    public DateTimeOffset ConfirmedAt { get; set; }
}
