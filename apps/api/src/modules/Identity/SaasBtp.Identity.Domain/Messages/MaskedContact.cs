using System.Globalization;
using System.Text;
using MicroKit.Domain.ValueObjects;
using PhoneNumbers;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Messages;

/// <summary>
/// A contact as a message or a log shows it (contract.md section 7, <c>{contact}</c>; section 6: "A
/// contact in a log is masked as in §7"): a phone number is its country code and its last four
/// digits (<c>+225 ****8432</c>); an e-mail address is its first character, <c>***</c>, then
/// <c>@</c> and its domain, cut to its last 20 characters (<c>a***@exemple.com</c>); at most 25
/// characters.
/// </summary>
/// <remarks>
/// <para>
/// An address is masked on its NFC form, so that two writings of one contact (a precomposed letter
/// and its decomposed form, one contact for <see cref="ContactReader"/>) mask alike. A character is
/// then a Unicode scalar value (<see cref="Rune"/>): no cut splits a surrogate pair.
/// </para>
/// <para>
/// The masking keeps the characters it shows, outside GSM-7 included. Such a contact makes an SMS
/// UCS-2, and an extension character (a first character <c>{</c>, <c>|</c>, <c>}</c>, <c>~</c> or
/// <c>^</c>, which an address may have) costs two septets: either can take an SMS past the count
/// contract.md section 7 gives, and section 7 states how such an SMS is sent and counted.
/// <see cref="SmsSegments"/> counts the text as it is rendered; nothing is changed to fit.
/// </para>
/// </remarks>
public sealed record MaskedContact : IValueObject
{
    /// <summary>The most characters a masked contact holds.</summary>
    public const int MaxLength = 25;

    private const int DomainLength = 20;

    private static readonly PhoneNumberUtil Phones = PhoneNumberUtil.GetInstance();

    private MaskedContact(string value) => Value = value;

    /// <summary>The masked contact.</summary>
    public string Value { get; }

    /// <summary>Masks <paramref name="contact"/>.</summary>
    public static MaskedContact Of(Contact contact)
    {
        ArgumentNullException.ThrowIfNull(contact);

        return new MaskedContact(contact.Kind == ContactKind.Phone ? Phone(contact.Value) : Email(contact.Value));
    }

    /// <summary>The masked contact.</summary>
    public override string ToString() => Value;

    /// <summary>A number recorded in E.164 (ADR-ARCH-052 decision 2): <c>+</c>, its country code, a space, <c>****</c>, its last four digits.</summary>
    private static string Phone(string e164)
    {
        var countryCode = Phones.Parse(e164, null).CountryCode;
        return "+" + countryCode.ToString(CultureInfo.InvariantCulture) + " ****" + e164[^4..];
    }

    /// <summary>An address: its first character, <c>***@</c>, and the last 20 characters of its domain.</summary>
    private static string Email(string address)
    {
        var composed = address.Normalize(NormalizationForm.FormC);
        var first = Rune.GetRuneAt(composed, 0).ToString();
        var domain = composed[(composed.LastIndexOf('@') + 1)..].EnumerateRunes().ToArray();
        var kept = domain.Length <= DomainLength ? domain : domain[^DomainLength..];
        return first + "***@" + string.Concat(kept.Select(r => r.ToString()));
    }
}
