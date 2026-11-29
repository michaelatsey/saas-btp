using MicroKit.Domain.ValueObjects;

namespace SaasBtp.Identity.Domain.Contacts;

/// <summary>
/// A contact as Identity holds it (contract.md §2): its kind, its value as recorded and its
/// normalized value, the one INV-ACCESS-10's uniqueness is on. It is built only by
/// <see cref="ContactReader"/>, so every instance holds a value read as ADR-ARCH-052 states; its
/// properties are get-only, so no copy can change one without the other. Two contacts are equal
/// when their kind and normalized value are: two writings of one contact are one contact
/// (BP002-R5), whatever each recorded.
/// </summary>
/// <remarks>
/// <para>
/// A contact rebuilt from storage by <see cref="ContactReader.Restore"/> is marked as such
/// (<see cref="IsRestored"/>), and <see cref="Accounts.Account.Create"/> refuses it: only
/// <see cref="ContactReader.Read"/> applies all of ADR-ARCH-052's checks. The mark is not part of
/// equality, and a copy keeps it.
/// </para>
/// <para>
/// MicroKit's <c>Email</c> and <c>PhoneNumber</c> value objects do not hold its value. The value of
/// <c>Email</c> is lower-cased, where ADR-ARCH-052 decision 3 records the address as entered and
/// compares it on Identity's normalizer; <see cref="ContactReader"/> uses <c>Email</c> only to
/// validate that the text is one bare address. <c>PhoneNumber</c> keeps the digits as written, with
/// no default region and no E.164 form, where decisions 1 and 2 read the number with
/// libphonenumber.
/// </para>
/// </remarks>
public sealed record Contact : IValueObject
{
    private Contact(ContactKind kind, string value, string normalizedValue, bool isRestored = false)
    {
        Kind = kind;
        Value = value;
        NormalizedValue = normalizedValue;
        IsRestored = isRestored;
    }

    /// <summary>A phone number or an e-mail address.</summary>
    public ContactKind Kind { get; }

    /// <summary>
    /// The contact as recorded: a phone number in E.164 (<c>+2250747318432</c>, ADR-ARCH-052
    /// decision 2); an e-mail address as entered, without the white space around it (decision 3).
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// The value two writings of one contact share, on which contacts are compared and unique
    /// (INV-ACCESS-10): a phone number's E.164 form; an e-mail address's form under Identity's
    /// <c>ILookupNormalizer</c>.
    /// </summary>
    public string NormalizedValue { get; }

    /// <summary>
    /// Whether <see cref="ContactReader.Restore"/> rebuilt this contact from storage, rather than
    /// <see cref="ContactReader.Read"/> reading it from an input.
    /// </summary>
    internal bool IsRestored { get; }

    internal static Contact Phone(string e164) => new(ContactKind.Phone, e164, e164);

    internal static Contact Email(string entered, string normalized) => new(ContactKind.Email, entered, normalized);

    /// <summary>The same contact, marked as rebuilt from storage.</summary>
    internal Contact AsRestored() => new(Kind, Value, NormalizedValue, isRestored: true);

    /// <inheritdoc />
    public bool Equals(Contact? other) =>
        other is not null && Kind == other.Kind && string.Equals(NormalizedValue, other.NormalizedValue, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Kind, StringComparer.Ordinal.GetHashCode(NormalizedValue));

    /// <inheritdoc />
    public override string ToString() => Value;
}
