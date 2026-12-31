using System.Reflection;
using System.Text;
using SaasBtp.Site.Domain.Sites;

namespace SaasBtp.Site.Domain.Tests;

/// <summary>
/// The measure of the name of a site: BP006-R4, a company's name rule as BP-001 contract.md §2 states it
/// (<c>string.Trim()</c>, then a count in Unicode scalar values, the trimmed value otherwise unchanged).
/// </summary>
public sealed class SiteNameTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\u00A0 \r\n")]
    public void BP006_AC_07_ANameThatIsEmptyOnceTrimmedIsMissing(string? typed)
    {
        var name = SiteName.Create(typed);

        Assert.True(name.IsFailure);
        Assert.Equal(SiteNameErrors.Missing, name.Error);
    }

    [Theory]
    [InlineData("\u200B")]
    [InlineData("\uFEFF")]
    public void BP006_AC_07_AZeroWidthCharacterAloneIsNotMissing(string typed) =>
        Assert.Equal(typed, SiteName.Create(typed).Value.Value);

    [Fact]
    public void BP006_AC_07_WhiteSpaceAroundIsRemovedAndNothingElseChanges()
    {
        var decomposed = "Re\u0301sidence".Normalize(NormalizationForm.FormD);
        Assert.NotEqual(decomposed, decomposed.Normalize(NormalizationForm.FormC));

        var name = SiteName.Create($"\t\u00A0\u200B{decomposed}  du\tParc\uFEFF\u00A0\r\n");

        Assert.Equal($"\u200B{decomposed}  du\tParc\uFEFF", name.Value.Value);
    }

    [Fact]
    public void BP006_AC_07_ANameAtTheLimitOnceTrimmedIsKeptWhole()
    {
        var typed = new string('a', 200);

        Assert.Equal(200, SiteName.MaxLength);
        Assert.Equal(typed, SiteName.Create($"\t\u00A0 {typed} \u00A0\t").Value.Value);
    }

    [Fact]
    public void BP006_AC_07_ANameOneOverTheLimitIsTooLongAndIsNotShortened()
    {
        var name = SiteName.Create(new string('a', 201));

        Assert.True(name.IsFailure);
        Assert.Equal(SiteNameErrors.TooLong, name.Error);
    }

    [Fact]
    public void BP006_AC_07_ACharacterOfTwoUtf16CodeUnitsCountsOnce()
    {
        var typed = string.Concat(Enumerable.Repeat("\U0001F3D7", 200));
        Assert.Equal(400, typed.Length);

        Assert.Equal(typed, SiteName.Create(typed).Value.Value);
        Assert.Equal(SiteNameErrors.TooLong, SiteName.Create(typed + "\U0001F3D7").Error);
    }

    [Fact]
    public void BP006_AC_07_ALetterWithASeparateAccentCountsTwice()
    {
        Assert.True(SiteName.Create(string.Concat(Enumerable.Repeat("e\u0301", 100))).IsSuccess);
        Assert.Equal(SiteNameErrors.TooLong, SiteName.Create(string.Concat(Enumerable.Repeat("e\u0301", 101))).Error);
    }

    [Fact]
    public void BP006_AC_07_MissingAndTooLongAreToldApart() =>
        Assert.NotEqual(SiteNameErrors.Missing.Code, SiteNameErrors.TooLong.Code);

    [Fact]
    public void BP006_AC_07_ANameIsBuiltOnlyThroughItsMeasure()
    {
        Assert.Empty(typeof(SiteName).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        Assert.All(typeof(SiteName).GetProperties(), property => Assert.Null(property.SetMethod));
    }
}
