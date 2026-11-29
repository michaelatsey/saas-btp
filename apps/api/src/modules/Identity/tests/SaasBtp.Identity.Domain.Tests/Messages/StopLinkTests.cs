using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Domain.Tests.Messages;

/// <summary>
/// The stop link, <c>{lien}</c> (contract.md section 7, at most 50 characters): a page of the identity
/// service, reachable without signing in (ADR-ARCH-049 decision 3), carrying its secret in the
/// fragment, <c>/stop#&lt;secret&gt;</c>, never in a path, a query or a log (ADR-ARCH-057 decision 10).
/// </summary>
public sealed class StopLinkTests
{
    private const string Origin = "https://id.btp.ci/stop#";

    private static readonly MessageSettings Settings =
        MessageSettings.Create("SaaS BTP", "+2252722204000", "operateur@saasbtp.ci", "https://id.btp.ci").Value;

    [Fact]
    public void ADR_ARCH_057_ALinkOf50CharactersIsAccepted()
    {
        var text = Origin + new string('s', 50 - Origin.Length);

        var link = StopLink.Create(text, Settings);

        Assert.True(link.IsSuccess);
        Assert.Equal(50, link.Value.Value.Length);
        Assert.Equal(text, link.Value.Value);
    }

    [Fact]
    public void BP002_Contract7_ALinkOf51CharactersIsRefused()
    {
        var link = StopLink.Create(Origin + new string('s', 51 - Origin.Length), Settings);

        Assert.True(link.IsFailure);
        Assert.Same(MessageErrors.InvalidStopLink, link.Error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("https://id.btp.ci/stop")]
    [InlineData("https://id.btp.ci/stop#")]
    [InlineData("https://id.btp.ci/stop?s=secret")]
    [InlineData("https://id.btp.ci/stop?s=x#secret")]
    [InlineData("https://id.btp.ci/stop/secret")]
    [InlineData("https://id.btp.ci/secret#secret")]
    [InlineData("https://id.btp.ci/stop#a#b")]
    [InlineData("http://id.btp.ci/stop#secret")]
    [InlineData("https://user@id.btp.ci/stop#secret")]
    [InlineData("/stop#secret")]
    [InlineData("https://id.btp.ci/stop#secret ")]
    [InlineData("https://id.btp.ci/stop#sécrêt")]
    [InlineData("https://other.example/stop#secret")]
    [InlineData("https://id.btp.ci.other.example/stop#secret")]
    [InlineData("https://id.btp.ci:8443/stop#secret")]
    [InlineData("https://id.btp.ci/a/../stop#secret")]
    [InlineData("https://id.btp.ci/./stop#secret")]
    [InlineData("https://id.btp.ci:443/stop#secret")]
    [InlineData("https://ID.btp.ci/stop#secret")]
    [InlineData("https://id.btp.ci/%73top#secret")]
    public void ADR_ARCH_057_ALinkWithoutItsSecretInTheFragmentIsRefused(string? text)
    {
        var link = StopLink.Create(text, Settings);

        Assert.True(link.IsFailure, $"'{text}' was accepted.");
        Assert.Same(MessageErrors.InvalidStopLink, link.Error);
    }

    [Fact]
    public void BP002_Contract3_3_ALinkOnTheIdentityHostsOriginIsAccepted()
    {
        Assert.True(StopLink.Create("https://id.btp.ci/stop#secret", Settings).IsSuccess);
        Assert.True(StopLink.Create("https://other.example/stop#secret", Settings).IsFailure);
    }

    [Fact]
    public void BP002_Contract7_ASecretWithAnExtensionCharacterIsAccepted()
    {
        Assert.True(StopLink.Create("https://id.btp.ci/stop#se~cret", Settings).IsSuccess);
    }

    [Fact]
    public void ADR_ARCH_057_ALinkWrittenToALogShowsNoSecret()
    {
        var link = StopLink.Create(Origin + "Vh3kR9qLx2Pm7TzW4nBc8A", Settings).Value;

        Assert.DoesNotContain("Vh3kR9qLx2Pm7TzW4nBc8A", link.ToString(), StringComparison.Ordinal);
        Assert.StartsWith(Origin, link.ToString(), StringComparison.Ordinal);
    }
}
