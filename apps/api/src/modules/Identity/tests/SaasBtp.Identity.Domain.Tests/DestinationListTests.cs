using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// The destination list (ADR-ARCH-055 decision 2): the country calling codes a phone number may
/// have, a setting: <c>+225</c> in production, <c>+225</c> and <c>+33</c> in staging.
/// </summary>
public sealed class DestinationListTests
{
    [Fact]
    public void ADR_ARCH_055_ProductionListHoldsCoteDIvoireOnly()
    {
        var list = DestinationList.Create(["+225"]).Value;

        Assert.Equal([225], list.CountryCodes);
        Assert.True(list.Contains(225));
        Assert.False(list.Contains(33));
    }

    [Fact]
    public void ADR_ARCH_055_ListCannotBeChangedThroughItsCodes()
    {
        var list = DestinationList.Create(["+225", "+33"]).Value;

        Assert.IsNotType<int[]>(list.CountryCodes);
        Assert.False(list.CountryCodes is ICollection<int> { IsReadOnly: false });
    }

    [Fact]
    public void ADR_ARCH_055_StagingListHoldsCoteDIvoireAndFrance()
    {
        var list = DestinationList.Create([" +225 ", "+33", "+225"]).Value;

        Assert.Equal([33, 225], list.CountryCodes);
        Assert.Equal(DestinationList.Create(["+33", "+225"]).Value, list);
        Assert.NotEqual(DestinationList.Create(["+225"]).Value, list);
    }

    public static readonly TheoryData<string?[]?> Invalid = new(
        null,
        [],
        [null],
        [""],
        ["225"],
        ["+"],
        ["+999"],
        ["+0"],
        ["+2 25"],
        ["+225", "France"],
        ["+-225"],
        ["+9999999999"],
        ["+800"],
        ["+881"],
        ["+882"],
        ["+979"],
        ["+033"],
        ["+001"],
        ["+0225"]);

    [Theory]
    [MemberData(nameof(Invalid))]
    public void ADR_ARCH_055_ListWithoutAKnownCountryCodeInEveryEntryIsRefused(string?[]? entries)
    {
        var result = DestinationList.Create(entries);

        Assert.True(result.IsFailure);
        Assert.Same(ContactErrors.InvalidDestinations, result.Error);
    }
}
