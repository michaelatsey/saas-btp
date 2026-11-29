using System.Text;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Domain.Tests.Messages;

/// <summary>
/// The masking of <c>{contact}</c> (contract.md section 7), also the masking of a contact written to a
/// log (section 6): a phone number is its country code and its last four digits; an e-mail address
/// is its first character, <c>***</c>, <c>@</c> and its domain cut to its last 20 characters; at
/// most 25 characters.
/// </summary>
public sealed class MaskedContactTests
{
    [Theory]
    [InlineData("+2250747318432", "+225 ****8432")]
    [InlineData("0747318432", "+225 ****8432")]
    [InlineData("+33612345678", "+33 ****5678")]
    public void BP002_Contract7_APhoneNumberMasksToItsCountryCodeAndLastFourDigits(string written, string masked)
    {
        var contact = Readers.InStaging().Read(written).Value;

        Assert.Equal(masked, MaskedContact.Of(contact).Value);
        Assert.Equal(masked, MaskedContact.Of(contact).ToString());
    }

    [Theory]
    [InlineData("alice@exemple.com", "a***@exemple.com")]
    [InlineData("Alice.Konan@Exemple.CI", "A***@Exemple.CI")]
    [InlineData("alice@chantiers-abidjan.ci", "a***@chantiers-abidjan.ci")]
    [InlineData("bob@chantiers.abidjan-plateau.ci", "b***@s.abidjan-plateau.ci")]
    public void BP002_Contract7_AnAddressMasksToItsFirstCharacterAndItsDomainCutTo20(string written, string masked)
    {
        var contact = Readers.InStaging().Read(written).Value;

        Assert.Equal(masked, MaskedContact.Of(contact).Value);
    }

    [Fact]
    public void BP002_Contract7_TwoWritingsOfOneAddressMaskAlike()
    {
        // A precomposed letter and its decomposed form are one contact (ContactReader): one mask.
        var precomposed = Readers.InStaging().Read("\u00E9lise@exemple.com").Value;
        var decomposed = Readers.InStaging().Read("e\u0301lise@exemple.com").Value;

        Assert.Equal(precomposed, decomposed);
        Assert.Equal("\u00E9***@exemple.com", MaskedContact.Of(precomposed).Value);
        Assert.Equal(MaskedContact.Of(precomposed), MaskedContact.Of(decomposed));
    }

    [Fact]
    public void BP002_Contract7_AMaskedAddressIsAtMost25Characters()
    {
        var contact = Readers.InStaging().Read("a@" + new string('d', 40) + ".ci").Value;

        var masked = MaskedContact.Of(contact).Value;

        Assert.Equal(25, masked.Length);
        Assert.Equal("a***@" + new string('d', 17) + ".ci", masked);
    }

    [Fact]
    public void BP002_Contract7_AFirstCharacterOutsideTheBasicPlaneIsKeptWhole()
    {
        var contact = Readers.InStaging().Read("\U0001D4B6lice@exemple.com").Value;

        var masked = MaskedContact.Of(contact).Value;

        Assert.Equal("\U0001D4B6***@exemple.com", masked);
        Assert.True(Rune.DecodeFromUtf16(masked, out _, out _) == System.Buffers.OperationStatus.Done);
    }

    [Fact]
    public void BP002_Contract7_ADomainCutNeverSplitsASurrogatePair()
    {
        // The domain's last 20 characters, counted as Unicode scalar values, start right after the
        // first of its two non-BMP letters: the cut neither keeps half of it nor counts it twice.
        var domain = "\U0001D4B7\U0001D4B8" + new string('d', 16) + ".ci";
        var contact = Readers.InStaging().Read("a@" + domain).Value;

        var masked = MaskedContact.Of(contact).Value;

        Assert.Equal("a***@\U0001D4B8" + new string('d', 16) + ".ci", masked);
        Assert.Equal(25, masked.EnumerateRunes().Count());
    }

    [Property(MaxTest = 300)]
    public Property BP002_Contract7_AnyAddressMasksToAtMost25CharactersAndShowsOnlyItsFirst(
        NonEmptyArray<byte> local, NonEmptyArray<byte> domain)
    {
        var address = Ascii(local.Get) + "@" + Ascii(domain.Get) + ".ci";
        var read = Readers.InStaging().Read(address);

        var masked = read.IsSuccess ? MaskedContact.Of(read.Value).Value : null;

        return (read.IsSuccess
                && masked!.Length <= 25
                && masked.StartsWith(address[0] + "***@", StringComparison.Ordinal)
                && address[(address.IndexOf('@', StringComparison.Ordinal) + 1)..].EndsWith(masked[5..], StringComparison.Ordinal))
            .Label($"'{address}' -> '{masked}'");
    }

    private static string Ascii(byte[] bytes)
    {
        const string Alphanumeric = "abcdefghijklmnopqrstuvwxyz0123456789";
        return new string(bytes.Select(b => Alphanumeric[b % Alphanumeric.Length]).ToArray());
    }
}
