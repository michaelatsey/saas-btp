using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Domain.Tests.Messages;

/// <summary>
/// The segment counter (contract.md section 7), as Twilio's documentation states it: GSM-7, 160
/// characters in one segment and 153 per segment beyond; UCS-2 as soon as one character is outside
/// GSM-7, 70 and 67; an extension character counts two; a character is never split across segments
/// (Twilio's Message Segment Calculator, which its documentation links).
/// </summary>
public sealed class SmsSegmentsTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(160, 1)]
    [InlineData(161, 2)]
    [InlineData(306, 2)]
    [InlineData(307, 3)]
    [InlineData(459, 3)]
    [InlineData(460, 4)]
    public void BP002_Contract7_Gsm7HoldsOneSegmentOf160Then153PerSegment(int length, int segments)
    {
        var count = SmsSegments.Count(new string('a', length));

        Assert.Equal(new SmsCount(SmsEncoding.Gsm7, segments), count);
    }

    [Fact]
    public void BP002_Contract7_TheTextsOfTheContractAreGsm7()
    {
        Assert.Equal(SmsEncoding.Gsm7, SmsSegments.Count("@£$¥èéùìòÇØøÅåΔ_ΦΓΛΩΠΨΣΘΞÆæßÉ !\"#¤%&'()*+,-./0123456789:;<=>?¡AZÄÖÑÜ§¿azäöñüà").Encoding);
    }

    [Theory]
    [InlineData('{')]
    [InlineData('}')]
    [InlineData('[')]
    [InlineData(']')]
    [InlineData('\\')]
    [InlineData('^')]
    [InlineData('~')]
    [InlineData('|')]
    [InlineData('€')]
    [InlineData('\f')]
    public void BP002_Contract7_AnExtensionCharacterStaysGsm7AndCountsTwo(char extension)
    {
        Assert.Equal(new SmsCount(SmsEncoding.Gsm7, 1), SmsSegments.Count(new string('a', 158) + extension));
        Assert.Equal(new SmsCount(SmsEncoding.Gsm7, 2), SmsSegments.Count(new string('a', 159) + extension));
    }

    [Fact]
    public void BP002_Contract7_AnExtensionCharacterIsNeverSplitAcrossSegments()
    {
        // 152 + 2 + 152 = 306 septets, two segments of 153 if the escape could be split; it moves
        // whole to the second segment, which then overflows into a third.
        var text = new string('a', 152) + "{" + new string('a', 152);

        Assert.Equal(new SmsCount(SmsEncoding.Gsm7, 3), SmsSegments.Count(text));
    }

    [Theory]
    [InlineData("ê")]
    [InlineData("ç")]
    [InlineData("â")]
    [InlineData("«")]
    [InlineData("’")]
    [InlineData(" ")]
    [InlineData("`")]
    [InlineData("\t")]
    public void BP002_Contract7_OneCharacterOutsideGsm7MakesTheWholeTextUcs2(string other)
    {
        Assert.Equal(SmsEncoding.Ucs2, SmsSegments.Count("Bonjour " + other).Encoding);
    }

    [Theory]
    [InlineData(70, 1)]
    [InlineData(71, 2)]
    [InlineData(134, 2)]
    [InlineData(135, 3)]
    public void BP002_Contract7_Ucs2HoldsOneSegmentOf70Then67PerSegment(int length, int segments)
    {
        var count = SmsSegments.Count("ê" + new string('a', length - 1));

        Assert.Equal(new SmsCount(SmsEncoding.Ucs2, segments), count);
    }

    [Fact]
    public void BP002_Contract7_TwilioExample152Gsm7CharactersAndOneUnicodeCharacterAreThreeSegments()
    {
        Assert.Equal(new SmsCount(SmsEncoding.Ucs2, 3), SmsSegments.Count(new string('a', 152) + "ê"));
    }

    [Fact]
    public void BP002_Contract7_ACharacterOutsideTheBasicPlaneCountsTwoUnits()
    {
        Assert.Equal(new SmsCount(SmsEncoding.Ucs2, 1), SmsSegments.Count("😀" + new string('a', 68)));
        Assert.Equal(new SmsCount(SmsEncoding.Ucs2, 2), SmsSegments.Count("😀" + new string('a', 69)));
    }

    [Fact]
    public void BP002_Contract7_ASurrogatePairIsNeverSplitAcrossSegments()
    {
        // 66 + 2 + 66 = 134 units, two segments of 67 if the pair could be split.
        var text = new string('a', 66) + "😀" + new string('a', 66);

        Assert.Equal(new SmsCount(SmsEncoding.Ucs2, 3), SmsSegments.Count(text));
    }

    [Fact]
    public void BP002_Contract7_ACharacterLongerThanASegmentFillsSegmentsWithNoneEmpty()
    {
        // One grapheme of 135 UTF-16 units cannot be sent whole in a segment of 67: it takes 67, 67
        // and 1, and no segment is counted empty before it.
        var grapheme = "a" + new string('\u0301', 134);

        Assert.Equal(new SmsCount(SmsEncoding.Ucs2, 3), SmsSegments.Count(grapheme));
        Assert.Equal(new SmsCount(SmsEncoding.Ucs2, 4), SmsSegments.Count("b" + grapheme));
    }

    [Fact]
    public void BP002_Contract7_AnEmptyTextIsNotCounted()
    {
        Assert.Throws<ArgumentException>(() => SmsSegments.Count(string.Empty));
    }
}
