using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// The order several code challenges are held in (ADR-ARCH-057 decision 5 (b); 0012): UTF-8 bytes, as
/// <c>collate "C"</c> sorts, which UTF-16 ordinal order does not give for a character above U+FFFF against one
/// in U+E000 to U+FFFF.
/// </summary>
public sealed class ChallengeOrderTests
{
    [Fact]
    public void ACharacterAboveUFFFFSortsAfterOneInTheUpperBmpAsUtf8BytesDo()
    {
        const string Astral = "\U0001F600";
        const string UpperBmp = "Ａ";

        Assert.True(string.CompareOrdinal(Astral, UpperBmp) < 0);
        Assert.True(ChallengeOrder.Compare(Astral, UpperBmp) > 0);
        Assert.True(ChallengeOrder.Compare(UpperBmp, Astral) < 0);
        Assert.Equal(0, ChallengeOrder.Compare("+2250747318432", "+2250747318432"));
    }

    [Fact]
    public void ContactsAreOrderedAscendingEachOnce()
    {
        var reader = Readers.InProduction();
        Contact Read(string written) => reader.Read(written).Value;

        var ordered = ChallengeOrder.Of([Read("awa@example.com"), Read("+225 07 47 31 84 32"), Read("AWA@example.com")]);

        Assert.Equal(["+2250747318432", "AWA@EXAMPLE.COM"], ordered.Select(contact => contact.NormalizedValue));
    }
}
