using System.Globalization;
using System.Text;
using MicroKit.Domain.Services;
using Email = MicroKit.Domain.ValueObjects.Common.Email;
using MicroKit.Result;
using PhoneNumbers;

namespace SaasBtp.Identity.Domain.Contacts;

/// <summary>
/// The one reading of a contact (ADR-ARCH-052 decision 4): every input of a contact goes through it
/// before any lookup and before any limit is counted, so that two writings never count as two
/// contacts.
/// </summary>
/// <remarks>
/// <para>
/// A phone number (decision 1) is parsed with libphonenumber, Côte d'Ivoire (<c>CI</c>) as the
/// default region: spaces, dots, dashes and parentheses are ignored, and a number of another
/// country is read from its <c>+</c> or <c>00</c> prefix. The text holds nothing else: ASCII
/// digits, a <c>+</c>, and those separators (a space being any Unicode space separator, so that a
/// no-break space typed by a keyboard is one). The Bidi_Control characters a right-to-left
/// interface adds around a copied number are removed first, at the start and the end of the text
/// only, mixed with white space there, and on this path only; an e-mail address keeps refusing
/// them through <see cref="Email"/>. Only those that cannot show the digits in another order are
/// removed (LRM, LRE, PDF, LRO, LRI, FSI, PDI). A right-to-left one (ALM, RLM, RLE, RLO, RLI) is
/// refused wherever it is, and any one between the first and the last digit or sign is refused:
/// there it changes the order the digits are shown in (<c>\u202E0747318432</c> is shown
/// 2348137470), so the number read would not be the number seen. libphonenumber would otherwise find a number inside
/// other text (<c>bonjour 0747318432</c>), read letters as digits, and set an extension apart that
/// E.164 then drops (<c>0747318432 ext 5</c>); a number with an extension is refused too. It is
/// accepted only if libphonenumber finds it valid, of type mobile, and of a country on the
/// <see cref="DestinationList"/>; it is recorded, and compared, in E.164 (decision 2).
/// </para>
/// <para>
/// Only <see cref="PhoneNumberType.MOBILE"/> is accepted, since a code cannot be sent to a fixed
/// line (ADR-ARCH-045). For Côte d'Ivoire and France, the lists of ADR-ARCH-055 decision 2,
/// libphonenumber's metadata tells mobile numbers from fixed lines. For a country whose numbers it
/// types as <see cref="PhoneNumberType.FIXED_LINE_OR_MOBILE"/> (the United States and Canada, for
/// example), every number would be refused: adding such a country to the list needs a decision
/// first, not a change of the setting alone.
/// </para>
/// <para>
/// An e-mail address (decision 3) is the text, without the white space around it, when it holds an
/// <c>@</c>. It must be one bare address, as MicroKit.Domain's <see cref="Email"/> defines it:
/// decision 3 checks its syntax only enough to tell it from a phone number, but decision 4 requires
/// that two writings never count as two contacts (INV-ACCESS-10), and a check of the <c>@</c> alone
/// lets one mailbox be written as many contacts (<c>a &lt;victim@x.ci&gt;</c>, a list, an invisible
/// character inside). <see cref="Email"/> is built only to validate; its lower-cased value is not
/// used. The address is recorded as entered and compared on the form of ASP.NET Core Identity's
/// <c>ILookupNormalizer</c>, which the caller gives as <c>normalizeEmail</c>: the Domain references
/// no ASP.NET Core type (ADR-ARCH-034 decision 1), and never upper-cases by hand (ADR-ARCH-052,
/// alternatives). The cost of that single definition is that <see cref="Email"/>'s stricter
/// refusals (a domain without a dot, a quoted local part) are refused here too.
/// </para>
/// <para>
/// An address over 254 UTF-16 code units as entered is refused before anything normalizes it
/// (ADR-ARCH-067, <see cref="BareAddress.MaxLength"/>), even when its composed form is shorter. From
/// ASP.NET Core 10.0.16 the normalizer throws on a text over 256 code units that is not ASCII. The
/// reader gives it two texts, and each has its own bound: the address as entered, bounded here, and its
/// lower-cased NFC form, which NFC can make longer than the entered one (U+0958) and which
/// <see cref="Email"/> bounds at 254. Both are needed for no address to make the reading throw.
/// </para>
/// <para>
/// An address is also refused when the normalization folds one of its letters onto another letter:
/// when the lower-cased normalized value differs from the lower-cased NFC form of the address, as
/// for <c>ſ</c> (U+017F, folded onto <c>S</c>), a final <c>ς</c> (onto <c>Σ</c>) or <c>µ</c>
/// (U+00B5, onto <c>Μ</c>). The check is made against the normalization the reader is given, not a
/// copy of it, on whole strings, so it refuses exactly what that normalization folds: dotless
/// <c>ı</c> (U+0131), which .NET's invariant upper-casing keeps, is not folded and reads as a
/// different contact. Without the check, a look-alike mailbox (<c>ſam@x.ci</c>) would take the
/// normalized value of another (<c>SAM@X.CI</c>), the value INV-ACCESS-10's uniqueness is on, a
/// path to another's account. The converse is checked too, with the same normalization on whole
/// strings: an address is refused when its lower-cased NFC form normalizes to another value, as for
/// <c>ẞ</c> (U+1E9E, which lowers to <c>ß</c>, which has no simple upper case) or <c>ϴ</c> (U+03F4,
/// which lowers to <c>θ</c>, which uppers to <c>Θ</c>); without it, <c>STRAẞE@x.de</c> and
/// <c>straße@x.de</c>, which differ only by letter case, would be two contacts. Together, the two
/// checks give two accepted addresses one normalized value exactly when they differ only by letter
/// case (BP002-AC-11), or are canonically equivalent. A look-alike that the normalization does not fold keeps its own
/// normalized value and takes no one's place, so it is accepted, as MicroKit's <see cref="Email"/>
/// states for look-alike letters. An address is refused too when one of its code points is changed
/// by NFC when taken alone: a singleton such as the Kelvin sign (U+212A, which NFC turns into
/// <c>K</c>), the Ohm sign (U+2126) or the Angstrom sign (U+212B), or a composition exclusion such as
/// DEVANAGARI LETTER QA (U+0958) or a CJK compatibility ideograph. The comparison above is made on
/// the NFC form and would not see it. A decomposed accent (<c>e</c> then U+0301) is not refused:
/// each of its code points is unchanged by NFC, and it is one contact with its precomposed form.
/// These are checks, not a normalization: the address is still recorded as entered and compared on
/// the normalized value. Their cost is that addresses with such letters are refused, as for the
/// reading of decision 3 above. Two accepted addresses therefore share a normalized value exactly
/// when they differ only by letter case or are canonically equivalent (a decomposed accent against
/// its precomposed form, for example).
/// </para>
/// <para>
/// Anything else is refused with one error, <see cref="ContactErrors.NotUsable"/>.
/// </para>
/// <para>
/// A domain service: it holds no state beyond the list and the normalization it is built with.
/// </para>
/// </remarks>
public sealed class ContactReader : IDomainService
{
    /// <summary>Côte d'Ivoire, the region of a number written without its country code.</summary>
    public const string DefaultRegion = "CI";

    private static readonly PhoneNumberUtil Phones = PhoneNumberUtil.GetInstance();

    private readonly DestinationList _destinations;
    private readonly Func<string, string?> _normalizeEmail;

    /// <summary>Creates the reader of the given destination list and e-mail normalization.</summary>
    /// <param name="destinations">The country calling codes a phone number may have.</param>
    /// <param name="normalizeEmail">
    /// Identity's normalization of an e-mail address, <c>ILookupNormalizer.NormalizeEmail</c>.
    /// </param>
    public ContactReader(DestinationList destinations, Func<string, string?> normalizeEmail)
    {
        ArgumentNullException.ThrowIfNull(destinations);
        ArgumentNullException.ThrowIfNull(normalizeEmail);

        _destinations = destinations;
        _normalizeEmail = normalizeEmail;
    }

    /// <summary>Reads <paramref name="text"/> as a contact.</summary>
    /// <param name="text">The contact as entered; null counts as empty.</param>
    /// <returns>The contact, or <see cref="ContactErrors.NotUsable"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// The e-mail normalization gave no value: a defect of the caller, not of the text.
    /// </exception>
    public Result<Contact> Read(string? text)
    {
        var trimmed = (text ?? string.Empty).Trim();

        var contact = trimmed.Length == 0 ? null
            : IsEmail(trimmed) ? ReadEmail(trimmed)
            : ReadPhone(trimmed);

        return contact is null ? ContactErrors.NotUsable : contact;
    }

    /// <summary>
    /// Reads <paramref name="text"/> as a contact an account may hold, only to look for it: as <see cref="Read"/> does, but
    /// a phone number, written the same ways and valid, has neither its type nor its country checked, since a held number of
    /// a country later removed from the list is still held (<see cref="Restore"/>). No code is ever sent to what it gives.
    /// </summary>
    /// <param name="text">The contact as entered; null counts as empty.</param>
    /// <returns>The contact, marked as rebuilt from storage when <see cref="Read"/> refuses it, or <see cref="ContactErrors.NotUsable"/>.</returns>
    public Result<Contact> ReadHeld(string? text)
    {
        var read = Read(text);
        if (read.IsSuccess || ParsePhone((text ?? string.Empty).Trim()) is not { } number)
            return read;

        var written = Phones.Format(number, PhoneNumberFormat.E164);
        return RestorePhone(written, written)?.AsRestored() is { } held ? held : read;
    }

    /// <summary>
    /// Reads a contact Identity holds, as <see cref="Read"/> recorded it: the contact equal to the one
    /// <see cref="Read"/> gave, marked as rebuilt from storage, which no new account accepts
    /// (<see cref="Accounts.Account.Create"/>).
    /// </summary>
    /// <remarks>
    /// A phone number's value and normalized value must be ordinally equal, and an E.164 number that
    /// libphonenumber parses and formats back to the same value. Neither its type nor the destination
    /// list is checked: a held number of a country later removed from the list still loads. An e-mail
    /// address must be read by <see cref="Read"/>'s own path to the same value and normalized value.
    /// </remarks>
    /// <param name="kind">Its kind.</param>
    /// <param name="value">Its value as recorded.</param>
    /// <param name="normalizedValue">Its normalized value as recorded.</param>
    /// <returns>The contact.</returns>
    /// <exception cref="InvalidOperationException">
    /// The stored values are not ones <see cref="Read"/> records: stored data this reader never wrote.
    /// </exception>
    public Contact Restore(ContactKind kind, string value, string normalizedValue)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(normalizedValue);

        var contact = kind switch
        {
            ContactKind.Phone => RestorePhone(value, normalizedValue),
            ContactKind.Email => RestoreEmail(value, normalizedValue),
            _ => null,
        };

        // The values are not in the message: a contact is personal data.
        return contact?.AsRestored()
            ?? throw new InvalidOperationException($"A stored contact of kind {kind} is not one the contact reader records.");
    }

    private static Contact? RestorePhone(string value, string normalizedValue)
    {
        if (!string.Equals(value, normalizedValue, StringComparison.Ordinal) || !value.StartsWith('+'))
            return null;

        PhoneNumber number;
        try
        {
            number = Phones.Parse(value, null);
        }
        catch (NumberParseException)
        {
            return null;
        }

        return !number.HasExtension && string.Equals(Phones.Format(number, PhoneNumberFormat.E164), value, StringComparison.Ordinal)
            ? Contact.Phone(value)
            : null;
    }

    private Contact? RestoreEmail(string value, string normalizedValue)
    {
        if (!IsEmail(value) || !string.Equals(value, value.Trim(), StringComparison.Ordinal))
            return null;

        var read = ReadEmail(value);
        return read is not null
            && string.Equals(read.Value, value, StringComparison.Ordinal)
            && string.Equals(read.NormalizedValue, normalizedValue, StringComparison.Ordinal)
            ? read
            : null;
    }

    private static bool IsEmail(string trimmed) => trimmed.Contains('@', StringComparison.Ordinal);

    private Contact? ReadEmail(string trimmed)
    {
        if (!BareAddress.Is(trimmed))
            return null;

        var normalized = _normalizeEmail(trimmed);
        if (string.IsNullOrEmpty(normalized))
            throw new InvalidOperationException("The e-mail normalization gave no value.");

        // The normalization folds a letter onto another one (F-cr7), the lower-case writing of the
        // address normalizes otherwise (F4), or NFC replaces a code point on its own (F-cr13): refused,
        // so that two accepted addresses are one contact exactly when they differ only by letter case.
        // Email has refused unpaired surrogates, which Normalize would throw on.
        var lowered = trimmed.Normalize().ToLowerInvariant();
        if (!string.Equals(normalized.ToLowerInvariant(), lowered, StringComparison.Ordinal)
            || !string.Equals(_normalizeEmail(lowered), normalized, StringComparison.Ordinal)
            || HasCodePointNfcReplaces(trimmed))
        {
            return null;
        }

        return Contact.Email(trimmed, normalized);
    }

    /// <summary>Whether NFC changes one of the code points of <paramref name="text"/> taken alone.</summary>
    private static bool HasCodePointNfcReplaces(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (!rune.ToString().IsNormalized(NormalizationForm.FormC))
                return true;
        }

        return false;
    }

    /// <summary>The number <paramref name="trimmed"/> is written as, valid and with no extension, or null.</summary>
    private static PhoneNumber? ParsePhone(string trimmed)
    {
        if (NumberCharactersOrNull(trimmed) is not { } written)
            return null;

        try
        {
            var number = Phones.Parse(written, DefaultRegion);
            return number.HasExtension || !Phones.IsValidNumber(number) ? null : number;
        }
        catch (NumberParseException)
        {
            return null;
        }
    }

    private Contact? ReadPhone(string trimmed)
    {
        if (ParsePhone(trimmed) is not { } number
            || Phones.GetNumberType(number) != PhoneNumberType.MOBILE
            || !_destinations.Contains(number.CountryCode))
        {
            return null;
        }

        return Contact.Phone(Phones.Format(number, PhoneNumberFormat.E164));
    }

    /// <summary>
    /// <paramref name="text"/> without the white space and the Bidi_Control characters that cannot
    /// reorder digits (LRM, LRE, PDF, LRO, LRI, FSI, PDI) at its start and its end, and with every
    /// space separator written U+0020, when what remains holds only ASCII digits, <c>+</c>, dots,
    /// dashes, parentheses and space separators, the characters of a number written as decision 1
    /// states; otherwise null. Every other Bidi_Control character, a right-to-left one at an edge or
    /// any one inside, is refused, as is any other invisible character (U+200B, U+FEFF, U+00AD).
    /// libphonenumber ignores U+0020 and
    /// U+00A0 but refuses other spaces, such as the narrow no-break space (U+202F) French
    /// formatting inserts.
    /// </summary>
    private static string? NumberCharactersOrNull(string text)
    {
        var start = 0;
        var end = text.Length;
        while (start < end && (IsLeftToRightBidiControl(text[start]) || char.IsWhiteSpace(text[start])))
            start++;
        while (end > start && (IsLeftToRightBidiControl(text[end - 1]) || char.IsWhiteSpace(text[end - 1])))
            end--;

        var written = new char[end - start];
        var length = 0;
        for (var i = start; i < end; i++)
        {
            var c = text[i];
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator)
                written[length++] = ' ';
            else if (char.IsAsciiDigit(c) || c is '+' or '.' or '-' or '(' or ')')
                written[length++] = c;
            else
                return null;
        }

        return new string(written, 0, length);
    }

    /// <summary>
    /// Whether <paramref name="c"/> has the Unicode property Bidi_Control, as Unicode's
    /// PropList-18.0.0.txt lists it (dated 2026-08-07, https://www.unicode.org/Public/18.0.0/ucd/PropList.txt):
    /// U+061C ARABIC LETTER MARK, U+200E..U+200F (LEFT-TO-RIGHT MARK, RIGHT-TO-LEFT MARK),
    /// U+202A..U+202E (LEFT-TO-RIGHT EMBEDDING .. RIGHT-TO-LEFT OVERRIDE) and U+2066..U+2069
    /// (LEFT-TO-RIGHT ISOLATE .. POP DIRECTIONAL ISOLATE). .NET exposes no API for the property.
    /// </summary>
    private static bool IsBidiControl(char c) =>
        c is '\u061C' or (>= '\u200E' and <= '\u200F') or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

    /// <summary>
    /// Whether <paramref name="c"/> is a Bidi_Control character that cannot show digits in another
    /// order: LRM (U+200E), LRE (U+202A), PDF (U+202C), LRO (U+202D), LRI (U+2066), FSI (U+2068,
    /// resolved left to right around digits, which are not strong characters) and PDI (U+2069). The
    /// others, ALM (U+061C), RLM (U+200F), RLE (U+202B), RLO (U+202E) and RLI (U+2067), are right to
    /// left and are never removed.
    /// </summary>
    private static bool IsLeftToRightBidiControl(char c) =>
        IsBidiControl(c) && c is not ('\u061C' or '\u200F' or '\u202B' or '\u202E' or '\u2067');
}
