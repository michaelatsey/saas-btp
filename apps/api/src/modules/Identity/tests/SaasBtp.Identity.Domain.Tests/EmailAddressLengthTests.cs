using System.Text;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// The length of an e-mail address (ADR-ARCH-067, amending ADR-ARCH-052 decision 3): over 254 UTF-16
/// code units as entered, the white space around it removed, it is refused with the one error of an
/// input that is not a contact (contract.md §3.1's 422), before any Unicode normalization; none, of any
/// length or composition, makes the reading throw. From 10.0.16 Identity's normalizer, the one
/// <see cref="Readers"/> gives the reader, throws on a text over 256 code units that is not ASCII.
/// </summary>
public sealed class EmailAddressLengthTests
{
    /// <summary>The longest address read, as entered (ADR-ARCH-067).</summary>
    private const int Longest = 254;

    private const string Ascii = "b";
    private const string Composed = "\u00E9";
    private const string Decomposed = "e\u0301";

    /// <summary>Four code units that compose into one, U+1F82: the longest canonical decomposition.</summary>
    private const string FourUnits = "\u03B1\u0313\u0300\u0345";

    [Theory]
    [InlineData(Ascii, Longest - 1)]
    [InlineData(Ascii, Longest)]
    [InlineData(Composed, Longest - 1)]
    [InlineData(Composed, Longest)]
    [InlineData(Decomposed, Longest - 1)]
    [InlineData(Decomposed, Longest)]
    [InlineData(FourUnits, Longest)]
    public void ADR_ARCH_067_AnAddressUpToTheBoundIsReadAndRecordedAsEntered(string letter, int length)
    {
        var entered = Address(letter, length);

        var read = Readers.InProduction().Read(entered);

        Assert.True(read.IsSuccess);
        Assert.Equal(entered, read.Value.Value);
        Assert.Equal(Readers.NormalizeEmail(entered), read.Value.NormalizedValue);
    }

    [Theory]
    [InlineData(Ascii, Longest + 1)]
    [InlineData(Ascii, 256)]
    [InlineData(Ascii, 257)]
    [InlineData(Ascii, 50_000)]
    [InlineData(Composed, Longest + 1)]
    [InlineData(Composed, 256)]
    [InlineData(Composed, 257)]
    [InlineData(Composed, 50_000)]
    [InlineData(Decomposed, Longest + 1)]
    [InlineData(Decomposed, 256)]
    [InlineData(Decomposed, 257)]
    [InlineData(Decomposed, 50_000)]
    [InlineData(FourUnits, 257)]
    public void ADR_ARCH_067_AnAddressOverTheBoundIsRefused(string letter, int length) =>
        AssertRefused(Address(letter, length));

    /// <summary>
    /// The bound is on the text as entered, which is what is recorded and sent to: the composed writing
    /// of the same address, under the bound, is read.
    /// </summary>
    [Fact]
    public void ADR_ARCH_067_TheLengthIsTheEnteredFormsNotTheComposedOnes()
    {
        var entered = Address(Decomposed, 300);
        var composed = entered.Normalize();
        Assert.True(composed.Length <= Longest);

        AssertRefused(entered);
        Assert.True(Readers.InProduction().Read(composed).IsSuccess);
    }

    [Fact]
    public void ADR_ARCH_067_TheWhiteSpaceAroundTheAddressIsNotCounted()
    {
        var entered = Address(Decomposed, Longest);

        var read = Readers.InProduction().Read(new string(' ', 200) + entered + "\t\r\n");

        Assert.True(read.IsSuccess);
        Assert.Equal(entered, read.Value.Value);
    }

    /// <summary>
    /// An address within the bound as entered whose composed form is over the normalizer's 256: NFC
    /// writes U+0958 as two code units. MicroKit's <c>Email</c> bounds the composed form, the one the
    /// reader normalizes the second time, so it is refused rather than thrown on.
    /// </summary>
    [Fact]
    public void ADR_ARCH_067_AnAddressThatNfcLengthensOverTheLimitIsRefused()
    {
        var entered = Address("\u0958", 200);
        Assert.True(entered.Length <= Longest);
        Assert.True(entered.Normalize().Length > 256);

        AssertRefused(entered);
    }

    /// <summary>
    /// Malformed Unicode within the bound: an address that would be read but for one unpaired surrogate,
    /// in its local part or its domain, short or at the bound. Composing it throws, so it is refused before.
    /// </summary>
    [Theory]
    [InlineData('\uD800')]
    [InlineData('\uDBFF')]
    [InlineData('\uDC00')]
    [InlineData('\uDFFF')]
    public void ADR_ARCH_067_AnAddressWithAnUnpairedSurrogateIsRefused(char surrogate)
    {
        foreach (var letter in new[] { Ascii, Decomposed })
        {
            foreach (var length in new[] { 20, Longest })
            {
                var valid = Address(letter, length);
                Assert.True(Readers.InProduction().Read(valid).IsSuccess);

                var inLocalPart = surrogate + valid[1..];
                var inDomain = valid[..^4] + surrogate + valid[^3..];
                foreach (var entered in new[] { inLocalPart, inDomain })
                {
                    Assert.Equal(length, entered.Length);
                    Assert.Throws<ArgumentException>(() => entered.Normalize());
                    AssertRefused(entered);
                }
            }
        }
    }

    /// <summary>
    /// The bound comes before the normalization, whose cost on a long crafted text is what the
    /// normalizer's own limit is for (GHSA-fq9x-gv3c-8fxr).
    /// </summary>
    [Fact]
    public void ADR_ARCH_067_AnAddressOverTheBoundNeverReachesTheNormalizer()
    {
        var normalized = new List<string>();
        var reader = new ContactReader(DestinationList.Create(Readers.Production).Value, email =>
        {
            normalized.Add(email);
            return email.Normalize().ToUpperInvariant();
        });

        Assert.Same(ContactErrors.NotUsable, reader.Read(Address(Decomposed, Longest + 1)).Error);
        Assert.Empty(normalized);

        Assert.True(reader.Read(Address(Decomposed, Longest)).IsSuccess);
        Assert.All(normalized, text => Assert.True(text.Length <= Longest));
        Assert.Equal(2, normalized.Count);
    }

    private static readonly string[] Letters = [Ascii, "\u00C9", Composed, Decomposed, FourUnits, "\u0958", "\U00010428"];

    private static readonly string[] Anything = [.. Letters, "\u017F", "\u212A", "\u200B", "\uD800", "\uDC00", "\U0001F600", ".", "-", " ", "@", "<"];

    private static readonly int[] Lengths = [10, 130, 200, 250, 253, 254, 255, 256, 257, 258, 300, 600, 1016, 1017, 5_000];

    /// <summary>
    /// No text with an <c>@</c> makes the reading throw: it is read, within the bound, or refused with
    /// the one error. Half the cases hold letters only, so that many are read.
    /// </summary>
    [Property(MaxTest = 1_000)]
    public Property ADR_ARCH_067_NoAddressMakesTheReadingThrow(NonEmptyArray<byte> pattern, byte length, bool lettersOnly)
    {
        var pieces = lettersOnly ? Letters : Anything;
        var unit = string.Concat(pattern.Get.Select(b => pieces[b % pieces.Length]));
        var entered = Address(unit, Lengths[length % Lengths.Length]);

        var read = Readers.InProduction().Read(entered);

        var trimmed = entered.Trim().Length;
        return (read.IsSuccess ? trimmed <= Longest : ReferenceEquals(ContactErrors.NotUsable, read.Error))
            .Label($"{entered.Length} code units, read: {read.IsSuccess}")
            .Classify(read.IsSuccess, "read")
            .Classify(trimmed > Longest, "over the bound");
    }

    /// <summary>
    /// An address of exactly <paramref name="length"/> code units, when <paramref name="unit"/> is not
    /// longer than what is left for it: a local part of ASCII letters, then a domain of
    /// <paramref name="unit"/> repeated, then <c>.ci</c>.
    /// </summary>
    private static string Address(string unit, int length)
    {
        const string End = ".ci";
        var left = length - End.Length - 1;
        var repeated = Math.Max(1, (left - 1) / unit.Length);
        var local = Math.Max(1, left - (repeated * unit.Length));
        var domain = new StringBuilder().Insert(0, unit, repeated);
        return $"{new string('a', local)}@{domain}{End}";
    }

    private static void AssertRefused(string entered)
    {
        var read = Readers.InProduction().Read(entered);

        Assert.True(read.IsFailure);
        Assert.Same(ContactErrors.NotUsable, read.Error);
    }
}
