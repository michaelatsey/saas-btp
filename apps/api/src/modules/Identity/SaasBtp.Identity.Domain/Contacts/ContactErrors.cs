using MicroKit.Result;

namespace SaasBtp.Identity.Domain.Contacts;

/// <summary>The errors of reading a contact and its destination list.</summary>
public static class ContactErrors
{
    /// <summary>
    /// Not a contact the platform can use (TSK-1's error, ADR-ARCH-052 decision 5): neither a valid
    /// mobile phone number of a country of the destination list nor an e-mail address. A fixed line,
    /// a number of the former 8-digit plan, a number of a country off the list and any other text all
    /// get this one error; its message is contract.md §3.1's 422 title.
    /// </summary>
    public static readonly Error NotUsable = Error.Validation(
        ErrorCode.From("IDENTITY.CONTACT.NOT_USABLE"),
        "The contact must be a mobile phone number or an e-mail address.");

    /// <summary>
    /// A destination list that cannot be read (ADR-ARCH-055 decision 2): no entry, or an entry not
    /// written <c>+</c> then the digits of a country calling code libphonenumber knows.
    /// </summary>
    public static readonly Error InvalidDestinations = Error.Validation(
        ErrorCode.From("IDENTITY.DESTINATIONS.INVALID"),
        "The destination list must hold at least one country calling code, each written + then its digits (+225).");
}
