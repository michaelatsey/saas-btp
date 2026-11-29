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

    [Fact]
    public void BP002_Contract7_APageOf40CharactersIsAccepted()
    {
        const string Text = "https://identite.plateforme1.ci/assisted";

        var page = RequesterPage.Create(Text, SettingsOn("https://identite.plateforme1.ci"));

        Assert.Equal(40, Text.Length);
        Assert.True(page.IsSuccess);
        Assert.Equal(Text, page.Value.Value);
    }

    [Fact]
    public void BP002_Contract7_APageOf41CharactersIsRefused()
    {
        const string Text = "https://identite.plateforme12.ci/assisted";

        var page = RequesterPage.Create(Text, SettingsOn("https://identite.plateforme12.ci"));

        Assert.Equal(41, Text.Length);
        Assert.True(page.IsFailure);
        Assert.Same(MessageErrors.InvalidRequesterPage, page.Error);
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
