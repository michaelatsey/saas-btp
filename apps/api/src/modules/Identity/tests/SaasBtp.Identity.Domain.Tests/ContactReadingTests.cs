using MicroKit.Result;
using PhoneNumbers;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// The reading of a contact (ADR-ARCH-052 decisions 1 to 3, rule BP002-R5): a phone number parsed
/// with Côte d'Ivoire as the default region, accepted only as a valid mobile number of the
/// destination list and recorded in E.164; an e-mail address trimmed, recorded as entered and
/// compared on Identity's normalized form; anything else refused with one error (TSK-1's error,
/// ADR-ARCH-052 decision 5), a validation error, which contract.md §3.1 answers with 422.
/// </summary>
public sealed class ContactReadingTests
{
    private const string P1 = "+2250747318432";

    private static readonly PhoneNumberUtil Phones = PhoneNumberUtil.GetInstance();

    [Theory]
    [InlineData("+225 07 47 31 84 32")]
    [InlineData("00225 0747318432")]
    [InlineData("07 47 31 84 32")]
    [InlineData("0747318432")]
    [InlineData("+2250747318432")]
    [InlineData("07.47.31.84.32")]
    [InlineData("07-47-31-84-32")]
    [InlineData("(+225) 07 47 31 84 32")]
    [InlineData("  +225 07 47 31 84 32\t")]
    [InlineData("07\u00A047\u00A031\u00A084\u00A032")]
    [InlineData("07\u202F47\u202F31\u202F84\u202F32")]
    [InlineData("07\u200947\u200931\u200984\u200932")]
    [InlineData("07\u200747\u200731\u200784\u200732")]
    [InlineData("+225\u300007\u300047\u300031\u300084\u300032")]
    [InlineData("\u202A07 47 31 84 32\u202C")]
    [InlineData("\u202A+225 07 47 31 84 32\u202C")]
    [InlineData("\u200E07 47 31 84 32")]
    [InlineData("\u200E+225 07 47 31 84 32")]
    public void BP002_AC_10_OneMobileNumberHoweverWrittenIsOneContact(string written)
    {
        var contact = Read(Readers.InProduction(), written);

        Assert.Equal(Read(Readers.InProduction(), "+225 07 47 31 84 32"), contact);

        Assert.Equal(ContactKind.Phone, contact.Kind);
        Assert.Equal(P1, contact.Value);
        Assert.Equal(P1, contact.NormalizedValue);
    }

    /// <summary>
    /// The Bidi_Control characters of Unicode's PropList-18.0.0.txt that cannot show the digits in
    /// another order (LRM U+200E, LRE U+202A, PDF U+202C, LRO U+202D, LRI U+2066, FSI U+2068,
    /// PDI U+2069) are removed at the start and the end of the text, mixed with white space there.
    /// </summary>
    [Theory]
    [InlineData('\u200E')]
    [InlineData('\u202A')]
    [InlineData('\u202C')]
    [InlineData('\u202D')]
    [InlineData('\u2066')]
    [InlineData('\u2068')]
    [InlineData('\u2069')]
    public void BP002_AC_10_BidiControlCharactersAroundANumberAreIgnored(char mark)
    {
        var contact = Read(Readers.InProduction(), " " + mark + mark + " +225 07 47 31 84 32 " + mark + "\t");

        Assert.Equal(P1, contact.NormalizedValue);
    }

    /// <summary>
    /// A Bidi_Control character between the first and the last digit or sign is refused: an
    /// override or an isolate there changes the order the digits are shown in, so the number read
    /// would not be the number seen (code review finding F-cr8).
    /// </summary>
    [Theory]
    [InlineData("07\u202E23481374")]
    [InlineData("07 47\u200E 31 84 32")]
    [InlineData("+\u2066225 07 47 31 84 32\u2069")]
    [InlineData("\u202A+225\u202C07 47 31 84 32")]
    [InlineData("\u061C+225 07 47 31 84\u061C32")]
    public void BP002_TSK_1_BidiControlCharacterInsideANumberIsRefused(string written)
    {
        AssertRefused(Readers.InProduction(), written);
    }

    /// <summary>
    /// A right-to-left Bidi_Control character (ALM U+061C, RLM U+200F, RLE U+202B, RLO U+202E,
    /// RLI U+2067) is refused even at the start or the end: it shows the digits in another order
    /// (<c>\u202E0747318432</c> is shown 2348137470), so the number read would not be the number
    /// seen (code review finding F-cr12).
    /// </summary>
    [Theory]
    [InlineData('\u061C')]
    [InlineData('\u200F')]
    [InlineData('\u202B')]
    [InlineData('\u202E')]
    [InlineData('\u2067')]
    public void BP002_TSK_1_RightToLeftBidiControlCharacterAroundANumberIsRefused(char mark)
    {
        AssertRefused(Readers.InProduction(), mark + "0747318432");
        AssertRefused(Readers.InProduction(), "07 47 31 84 32" + mark);
        AssertRefused(Readers.InProduction(), "\u202A" + mark + "+225 07 47 31 84 32\u202C");
    }

    [Theory]
    [InlineData("+33 6 12 34 56 78")]
    [InlineData("0033 6 12 34 56 78")]
    [InlineData("+33 (0)6 12 34 56 78")]
    public void BP002_AC_10_NumberOfAnotherListedCountryIsReadFromItsPrefix(string written)
    {
        var contact = Read(Readers.InStaging(), written);

        Assert.Equal(ContactKind.Phone, contact.Kind);
        Assert.Equal("+33612345678", contact.Value);
        Assert.Equal("+33612345678", contact.NormalizedValue);
    }

    [Fact]
    public void BP002_AC_10_NumberWithoutPrefixIsReadAsIvorianEvenWhereAnotherCountryIsListed()
    {
        // "06 12 34 56 78" is a French mobile written nationally; with Côte d'Ivoire as the default
        // region it is not a valid number, so it is refused rather than read as French.
        AssertRefused(Readers.InStaging(), "06 12 34 56 78");
    }

    [Fact]
    public void BP002_AC_11_AddressesDifferingOnlyByCaseAreOneContactRecordedAsEntered()
    {
        var reader = Readers.InProduction();

        var first = Read(reader, "  Awa.Kone@Example.com ");
        var second = Read(reader, "\tawa.KONE@example.COM");

        Assert.Equal(ContactKind.Email, first.Kind);
        Assert.Equal(ContactKind.Email, second.Kind);
        Assert.Equal("Awa.Kone@Example.com", first.Value);
        Assert.Equal("awa.KONE@example.COM", second.Value);
        Assert.Equal(first.NormalizedValue, second.NormalizedValue);
        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.Equal(Readers.NormalizeEmail("Awa.Kone@Example.com"), first.NormalizedValue);
        Assert.Equal("AWA.KONE@EXAMPLE.COM", first.NormalizedValue);
    }

    /// <summary>
    /// An address with a letter whose case mapping folds it onto another letter is refused (code
    /// review finding F-cr7): Identity's normalizer would give it the normalized value of a
    /// different mailbox, so a look-alike address could take another's place under INV-ACCESS-10.
    /// </summary>
    [Theory]
    [InlineData("\u017Fam@x.ci")]
    [InlineData("\u03BB\u03CC\u03B3\u03BF\u03C2@x.gr")]
    [InlineData("\u00B5@x.ci")]
    public void INV_ACCESS_10_AddressWhoseNormalizedValueBelongsToAnotherSpellingIsRefused(string written)
    {
        var normalized = Readers.NormalizeEmail(written)!;
        Assert.NotEqual(written.Normalize().ToLowerInvariant(), normalized.ToLowerInvariant());

        AssertRefused(Readers.InProduction(), written);
    }

    /// <summary>
    /// An address with a code point that NFC changes when taken alone is refused (code review finding
    /// F-cr13): a singleton such as the Kelvin sign U+212A, the Ohm sign U+2126 or the Angstrom sign
    /// U+212B, or a composition exclusion such as DEVANAGARI LETTER QA U+0958. NFC turns it into
    /// other code points, so it would share the normalized value of the address written with them.
    /// </summary>
    [Theory]
    [InlineData("\u212Aim@x.ci", "kim@x.ci")]
    [InlineData("\u2126mega@x.ci", "\u03C9mega@x.ci")]
    [InlineData("\u212Bsa@x.ci", "\u00E5sa@x.ci")]
    [InlineData("\u0958@x.in", "\u0915\u093C@x.in")]
    public void INV_ACCESS_10_AddressWithACodePointNfcReplacesIsRefused(string written, string other)
    {
        Assert.Equal(Readers.NormalizeEmail(other), Readers.NormalizeEmail(written));
        Read(Readers.InProduction(), other);

        AssertRefused(Readers.InProduction(), written);
    }

    [Fact]
    public void BP002_AC_11_DecomposedAccentIsOneContactWithItsPrecomposedForm()
    {
        var reader = Readers.InProduction();

        var precomposed = Read(reader, "\u00E9lodie@x.ci");
        var decomposed = Read(reader, "e\u0301lodie@x.ci");

        Assert.Equal(precomposed, decomposed);
        Assert.Equal("e\u0301lodie@x.ci", decomposed.Value);
    }

    /// <summary>
    /// A look-alike never takes the normalized value of another address. With dotless <c>ı</c>
    /// (U+0131) .NET's invariant upper-casing keeps the letter, so the look-alike is read, as a
    /// different contact; with <c>ſ</c> (U+017F), which the normalization folds onto <c>S</c>, it is
    /// refused.
    /// </summary>
    [Fact]
    public void INV_ACCESS_10_LookAlikeOfAnAcceptedAddressDoesNotTakeItsNormalizedValue()
    {
        var reader = Readers.InProduction();

        var victim = Read(reader, "victim@gmail.com");
        var lookAlike = Read(reader, "victim@gma\u0131l.com");

        Assert.Equal("VICTIM@GMAIL.COM", victim.NormalizedValue);
        Assert.Equal("VICTIM@GMA\u0131L.COM", lookAlike.NormalizedValue);
        Assert.NotEqual(victim, lookAlike);

        Assert.Equal("SAM@X.CI", Read(reader, "sam@x.ci").NormalizedValue);
        AssertRefused(reader, "\u017Fam@x.ci");
    }

    /// <summary>
    /// What the normalizer ADR-ARCH-052 decision 3 names gives for the four letters F-cr7 is about:
    /// it keeps dotless <c>ı</c> (U+0131) and folds <c>ſ</c>, a final <c>ς</c> and <c>µ</c> onto
    /// <c>S</c>, <c>Σ</c> and <c>Μ</c>. Only the folded ones are refused.
    /// </summary>
    [Theory]
    [InlineData("victim@gma\u0131l.com", "VICTIM@GMA\u0131L.COM", true)]
    [InlineData("\u017Fam@x.ci", "SAM@X.CI", false)]
    [InlineData("\u03BB\u03CC\u03B3\u03BF\u03C2@x.gr", "\u039B\u038C\u0393\u039F\u03A3@X.GR", false)]
    [InlineData("\u00B5@x.ci", "\u039C@X.CI", false)]
    public void INV_ACCESS_10_TheNormalizerKeepsDotlessIAndFoldsTheOthers(string written, string normalized, bool read)
    {
        Assert.Equal(normalized, Readers.NormalizeEmail(written));
        Assert.Equal(read, Readers.InProduction().Read(written).IsSuccess);
    }

    /// <summary>
    /// An address with a letter whose lower case the normalizer upper-cases to another letter is
    /// refused (review finding F4): <c>ẞ</c> (U+1E9E) lowers to <c>ß</c>, which has no simple upper
    /// case, and <c>ϴ</c> (U+03F4) lowers to <c>θ</c>, which uppers to <c>Θ</c>. Without the check,
    /// <c>STRAẞE@x.de</c> and <c>straße@x.de</c>, which differ only by letter case, would be two
    /// contacts. The lower-case writings are read.
    /// </summary>
    [Theory]
    [InlineData("STRA\u1E9EE@x.de", "stra\u00DFe@x.de")]
    [InlineData("\u03F4@x.gr", "\u03B8@x.gr")]
    public void BP002_AC_11_LetterWhoseLowerCaseUpperCasesToAnotherLetterIsRefused(string refused, string read)
    {
        Assert.NotEqual(Readers.NormalizeEmail(read), Readers.NormalizeEmail(refused));

        AssertRefused(Readers.InProduction(), refused);
        var contact = Read(Readers.InProduction(), read);
        Assert.Equal(read, contact.Value);
    }

    [Theory]
    [InlineData("\u00C9lodie@x.ci", "\u00E9LODIE@X.CI")]
    [InlineData("\u03BB\u03CC\u03B3\u03BF\u03C3@x.gr", "\u039B\u038C\u0393\u039F\u03A3@x.gr")]
    [InlineData("Awa@Example.com", "aWA@eXAMPLE.COM")]
    [InlineData("Stra\u00DFe@x.de", "STRA\u00DFE@X.DE")]
    [InlineData("\u0398\u03B5\u03CC@x.gr", "\u03B8\u0395\u038C@x.gr")]
    public void BP002_AC_11_AddressesDifferingOnlyByCaseInAnyScriptAreOneContact(string first, string second)
    {
        var reader = Readers.InProduction();

        var a = Read(reader, first);
        var b = Read(reader, second);

        Assert.Equal(a, b);
        Assert.Equal(first, a.Value);
        Assert.Equal(second, b.Value);
    }

    [Fact]
    public void BP002_AC_11_AddressesDifferingOtherwiseAreTwoContacts()
    {
        var reader = Readers.InProduction();

        var dotted = Read(reader, "awa.kone@example.com");
        var undotted = Read(reader, "awakone@example.com");
        var tagged = Read(reader, "awa.kone+btp@example.com");

        Assert.NotEqual(dotted.NormalizedValue, undotted.NormalizedValue);
        Assert.NotEqual(dotted.NormalizedValue, tagged.NormalizedValue);
        Assert.NotEqual(dotted, undotted);
    }

    /// <summary>A fixed line of Côte d'Ivoire: valid, but a code cannot be sent to it (ADR-ARCH-045).</summary>
    [Theory]
    [InlineData("+225 27 22 44 55 66")]
    [InlineData("27 22 44 55 66")]
    public void BP002_TSK_1_FixedLineIsRefused(string written)
    {
        var number = Phones.Parse(written, "CI");
        Assert.True(Phones.IsValidNumber(number));
        Assert.Equal(PhoneNumberType.FIXED_LINE, Phones.GetNumberType(number));

        AssertRefused(Readers.InProduction(), written);
    }

    /// <summary>A number of the former plan, 8 digits (ADR-ARCH-052 decision 1): not a valid number.</summary>
    [Theory]
    [InlineData("47 31 84 32")]
    [InlineData("+225 47 31 84 32")]
    [InlineData("0022547318432")]
    public void BP002_TSK_1_EightDigitNumberOfTheFormerPlanIsRefused(string written)
    {
        AssertRefused(Readers.InProduction(), written);
    }

    /// <summary>A valid mobile number of a country off the list (ADR-ARCH-055 decision 2).</summary>
    [Theory]
    [InlineData("production", "+33 6 12 34 56 78")]
    [InlineData("production", "0033612345678")]
    [InlineData("production", "+234 803 123 4567")]
    [InlineData("staging", "+234 803 123 4567")]
    [InlineData("staging", "+1 202 555 0123")]
    public void BP002_TSK_1_NumberOfCountryOffTheListIsRefused(string environment, string written)
    {
        var number = Phones.Parse(written, "CI");
        Assert.True(Phones.IsValidNumber(number));

        AssertRefused(environment == "production" ? Readers.InProduction() : Readers.InStaging(), written);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    [InlineData("bonjour")]
    [InlineData("not a contact")]
    [InlineData("@")]
    [InlineData("awa@")]
    [InlineData("@example.com")]
    [InlineData("+")]
    [InlineData("00")]
    [InlineData("bonjour 0747318432")]
    [InlineData("Tel: 0747318432")]
    [InlineData("tel:+2250747318432")]
    [InlineData("07/47/31/84/32")]
    [InlineData("0747318432 ext 5")]
    [InlineData("0747318432 x5")]
    [InlineData("0747318432;ext=5")]
    [InlineData("0747318432#")]
    [InlineData("\uFF10\uFF17\uFF14\uFF17\uFF13\uFF11\uFF18\uFF14\uFF13\uFF12")]
    [InlineData("07\u200B47 31 84 32")]
    [InlineData("\uFEFF07 47 31 84 32")]
    [InlineData("07\u00AD47 31 84 32")]
    public void BP002_TSK_1_TextThatIsNeitherIsRefused(string? written)
    {
        AssertRefused(Readers.InProduction(), written);
    }

    /// <summary>
    /// Text that is not one bare address (code review finding F-cr1): each would otherwise be a
    /// distinct normalized contact for one mailbox, against ADR-ARCH-052 decision 4 and
    /// INV-ACCESS-10. MicroKit.Domain's <c>Email</c> refuses them.
    /// </summary>
    [Theory]
    [InlineData("a <victim@x.ci>")]
    [InlineData("b <victim@x.ci>")]
    [InlineData("<victim@x.ci>")]
    [InlineData("a@x.ci, b@x.ci")]
    [InlineData("a@x.ci; b@x.ci")]
    [InlineData("vic\u200Btim@x.ci")]
    [InlineData("victim@x.ci\u200B")]
    [InlineData("\"awa kone\"@x.ci")]
    [InlineData("\"awa\"@x.ci")]
    [InlineData("awa kone@x.ci")]
    [InlineData("awa@@x.ci")]
    [InlineData("\u200Eawa@x.ci")]
    [InlineData("\u202Aawa@x.ci\u202C")]
    [InlineData("awa\u2066@x.ci")]
    public void BP002_TSK_1_TextThatIsNotOneBareAddressIsRefused(string written)
    {
        AssertRefused(Readers.InProduction(), written);
    }

    [Fact]
    public void ANormalizerThatGivesNoValueIsADefectOfTheCallerNotARefusal()
    {
        var reader = new ContactReader(DestinationList.Create(Readers.Production).Value, _ => null);

        Assert.Throws<InvalidOperationException>(() => reader.Read("awa@example.com"));
    }

    [Fact]
    public void BP002_TSK_1_RefusalIsOneValidationError()
    {
        var error = ContactErrors.NotUsable;

        Assert.Equal(ErrorCategory.Validation, error.Category);
        Assert.Equal("IDENTITY.CONTACT.NOT_USABLE", error.Code.Value);
        Assert.Equal("The contact must be a mobile phone number or an e-mail address.", error.Message);
    }

    private static Contact Read(ContactReader reader, string written)
    {
        var result = reader.Read(written);

        Assert.True(result.IsSuccess, $"'{written}' was refused.");
        return result.Value;
    }

    private static void AssertRefused(ContactReader reader, string? written)
    {
        var result = reader.Read(written);

        Assert.True(result.IsFailure, $"'{written}' was read.");
        Assert.Same(ContactErrors.NotUsable, result.Error);
    }
}
