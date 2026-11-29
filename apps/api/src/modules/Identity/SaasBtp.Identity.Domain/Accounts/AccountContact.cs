using MicroKit.Domain.ValueObjects;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Accounts;

/// <summary>
/// A contact an account holds, and when its control was proved (contract.md §2, "Contact"). Every
/// contact an account holds is confirmed: a contact enters an account only after its code
/// (BP002-D1, contract.md §3.2).
/// </summary>
public sealed record AccountContact : IValueObject
{
    /// <summary>The contact <paramref name="contact"/>, confirmed at <paramref name="confirmedAt"/>.</summary>
    /// <param name="contact">The contact, read by <see cref="ContactReader"/>.</param>
    /// <param name="confirmedAt">When its control was proved; held at offset zero.</param>
    /// <exception cref="ArgumentNullException"><paramref name="contact"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="confirmedAt"/> is the default instant.</exception>
    public AccountContact(Contact contact, DateTimeOffset confirmedAt)
    {
        ArgumentNullException.ThrowIfNull(contact);
        if (confirmedAt == default)
            throw new ArgumentOutOfRangeException(nameof(confirmedAt), "A held contact is confirmed at an instant.");

        Contact = contact;
        ConfirmedAt = confirmedAt.ToUniversalTime();
    }

    /// <summary>The contact.</summary>
    public Contact Contact { get; }

    /// <summary>When the contact's control was proved, at offset zero.</summary>
    public DateTimeOffset ConfirmedAt { get; }
}
