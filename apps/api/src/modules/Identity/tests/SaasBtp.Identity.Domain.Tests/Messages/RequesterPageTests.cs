using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Domain.Tests.Messages;

/// <summary>
/// <c>{page}</c>, the address of the requester's page of an assisted recovery: the identity service's
/// anonymous page <c>/assisted</c> (contract.md section 3.4), at most 40 characters (section 7).
/// </summary>
public sealed class RequesterPageTests
{
    private static readonly MessageSettings Settings = SettingsOn("https://id.btp.ci");

    private static MessageSettings SettingsOn(string origin) =>
        MessageSettings.Create("SaaS BTP", "+2252722204000", "operateur@saasbtp.ci", origin).Value;

    /// <summary>The longest origin the settings accept (the stop link's bound, #284) leaves the page within its 40 characters.</summary>
    [Fact]
    public void BP002_Contract7_ThePageOfTheLongestOriginIsWithin40Characters()
    {
        const string Longest = "https://sso.saasbtp.ci";
        Assert.Equal(StopLink.MaxOriginLength, Longest.Length);

        var page = RequesterPage.Create($"{Longest}/assisted", SettingsOn(Longest));

        Assert.True(page.IsSuccess);
        Assert.InRange(page.Value.Value.Length, 1, RequesterPage.MaxLength);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("bonjour")]
    [InlineData("/assisted")]
    [InlineData("https://id.btp.ci/r")]
    [InlineData("https://id.btp.ci/stop")]
    [InlineData("https://id.btp.ci/assisted/")]
    [InlineData("https://id.btp.ci/assisted?x=1")]
    [InlineData("https://id.btp.ci/assisted#x")]
    [InlineData("http://id.btp.ci/assisted")]
    [InlineData("https://user@id.btp.ci/assisted")]
    [InlineData("https://id.btp.ci/./assisted")]
    [InlineData("https://ID.btp.ci/assisted")]
    [InlineData("https://id.btp.ci:443/assisted")]
    [InlineData("https://id.btp.ci/assisted ")]
    [InlineData("https://other.example/assisted")]
    [InlineData("https://id.btp.ci.other.example/assisted")]
    [InlineData("https://id.btp.ci:8443/assisted")]
    public void BP002_Contract3_4_AnythingButTheRequestersPageIsRefused(string? text)
    {
        var page = RequesterPage.Create(text, Settings);

        Assert.True(page.IsFailure, $"'{text}' was accepted.");
        Assert.Same(MessageErrors.InvalidRequesterPage, page.Error);
    }

    [Fact]
    public void BP002_Contract3_4_ThePageOnTheIdentityHostsOriginIsAccepted()
    {
        Assert.True(RequesterPage.Create("https://id.btp.ci/assisted", Settings).IsSuccess);
        Assert.True(RequesterPage.Create("https://other.example/assisted", Settings).IsFailure);
    }
}
