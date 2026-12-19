using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Domain.Tests.Messages;

/// <summary>
/// The configured placeholders of contract.md section 7: <c>{nom}</c>, the platform's name, at most 12
/// characters; <c>{tél}</c>, the operator's phone number in E.164, at most 16; <c>{e-mail}</c>, the
/// operator's address, at most 25 (ADR-ARCH-050 decision 1). A value out of its bound or its format
/// is refused, never cut; its alphabet is not restricted: a value outside GSM-7 renders, and is
/// counted, as it is.
/// </summary>
public sealed class MessageSettingsTests
{
    private const string Name = "SaaS BTP";
    private const string Phone = "+2252722204000";
    private const string Email = "operateur@saasbtp.ci";
    private const string Origin = "https://id.saasbtp.ci";

    [Fact]
    public void ADR_ARCH_050_SettingsAtTheirBoundsAreAccepted()
    {
        var settings = MessageSettings.Create("Plateforme12", "+498001234567890", "operateurs1@plateforme.ci", Origin);

        Assert.True(settings.IsSuccess);
        Assert.Equal("Plateforme12", settings.Value.PlatformName);
        Assert.Equal("+498001234567890", settings.Value.OperatorPhone);
        Assert.Equal("operateurs1@plateforme.ci", settings.Value.OperatorEmail);
        Assert.Equal(Origin, settings.Value.IdentityOrigin);
    }

    public static readonly TheoryData<string?, string?, string?> Refused = new()
    {
        // Over the bound.
        { "Plateforme123", Phone, Email },
        { Name, Phone, "operateurs12@plateforme.ci" },
        // Empty or missing.
        { "", Phone, Email },
        { null, Phone, Email },
        { "  ", Phone, Email },
        { Name, "", Email },
        { Name, null, Email },
        { Name, Phone, "" },
        { Name, Phone, null },
        // A line break, a control or an invisible character.
        { "BTP\n", Phone, Email },
        { "BTP\r", Phone, Email },
        { "B\tTP", Phone, Email },
        { "B\u200BTP", Phone, Email },
        { "B\u2028TP", Phone, Email },
        { "B\uD800TP", Phone, Email },
        // White space around.
        { " SaaS BTP", Phone, Email },
        { Name, " " + Phone, Email },
        { Name, Phone, Email + " " },
        // A phone number that is not a valid number written in its E.164 form.
        { Name, "+0", Email },
        { Name, "+1234", Email },
        { Name, "2252722204000", Email },
        { Name, "+225 27 22 20 40 00", Email },
        { Name, "+22527222040001", Email },
        { Name, "+2250747318432x", Email },
        // An address that is not one bare address.
        { Name, Phone, "@" },
        { Name, Phone, "a@" },
        { Name, Phone, "@saasbtp.ci" },
        { Name, Phone, "a b@saasbtp.ci" },
        { Name, Phone, "a@b@saasbtp.ci" },
        { Name, Phone, "<a@saasbtp.ci>" },
        // A domain label outside RFC 5321's sub-domain: a hyphen at its start or end, an empty label,
        // a character other than a letter, a digit or a hyphen, an address literal.
        { Name, Phone, "ops@-.ci" },
        { Name, Phone, "ops@-saasbtp.ci" },
        { Name, Phone, "ops@saasbtp-.ci" },
        { Name, Phone, "ops@saasbtp.-ci" },
        { Name, Phone, "ops@saasbtp..ci" },
        { Name, Phone, "ops@saas_btp.ci" },
        { Name, Phone, "ops@[127.0.0.1]" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void ADR_ARCH_050_ASettingOutOfItsBoundOrAlphabetIsRefused(string? name, string? phone, string? email)
    {
        var settings = MessageSettings.Create(name, phone, email, Origin);

        Assert.True(settings.IsFailure);
        Assert.Same(MessageErrors.InvalidSettings, settings.Error);
    }

    [Theory]
    [InlineData("ops@saas-btp.ci")]
    [InlineData("ops@a.b.c.ci")]
    [InlineData("ops@3com.ci")]
    [InlineData("o.p-s+1@x9.ci")]
    public void ADR_ARCH_050_ADomainOfLettersDigitsAndInnerHyphensIsAccepted(string email)
    {
        Assert.True(MessageSettings.Create(Name, Phone, email, Origin).IsSuccess);
    }

    [Theory]
    [InlineData("https://id.saasbtp.ci")]
    [InlineData("https://id.btp.ci:8443")]
    [InlineData("https://localhost:5081")]
    public void BP002_Contract3_TheIdentityOriginIsAnHttpsOriginInItsCanonicalForm(string origin)
    {
        var settings = MessageSettings.Create(Name, Phone, Email, origin);

        Assert.True(settings.IsSuccess);
        Assert.Equal(origin, settings.Value.IdentityOrigin);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("id.saasbtp.ci")]
    [InlineData("http://id.saasbtp.ci")]
    [InlineData("https://id.saasbtp.ci/")]
    [InlineData("https://id.saasbtp.ci/stop")]
    [InlineData("https://id.saasbtp.ci?x=1")]
    [InlineData("https://id.saasbtp.ci#x")]
    [InlineData("https://ops@id.saasbtp.ci")]
    [InlineData("https://ID.saasbtp.ci")]
    [InlineData("https://id.saasbtp.ci:443")]
    [InlineData(" https://id.saasbtp.ci")]
    public void BP002_Contract3_AnIdentityOriginOtherThanAnHttpsOriginIsRefused(string? origin)
    {
        var settings = MessageSettings.Create(Name, Phone, Email, origin);

        Assert.True(settings.IsFailure, $"'{origin}' was accepted.");
        Assert.Same(MessageErrors.InvalidSettings, settings.Error);
    }

    /// <summary>
    /// The stop link holds 50 characters, <c>/stop#</c> and the 22 of its secret included, so the origin at most 22
    /// (contract.md section 7; ADR-ARCH-077 decision 4; #284): on the longest accepted, every secret's link is built.
    /// </summary>
    [Fact]
    public void ADR_ARCH_077_Decision4_AnOriginTooLongForAStopLinkIsRefused()
    {
        const string Longest = "https://sso.saasbtp.ci";
        Assert.Equal((22, 22), (StopLink.MaxOriginLength, Longest.Length));

        var settings = MessageSettings.Create(Name, Phone, Email, Longest);
        Assert.Equal(StopLink.MaxLength, StopLink.Create($"{Longest}/stop#{StopSecret.Draw().Text}", settings.Value).Value.Value.Length);

        var refused = MessageSettings.Create(Name, Phone, Email, "https://sso2.saasbtp.ci");
        Assert.True(refused.IsFailure);
        Assert.Same(MessageErrors.InvalidSettings, refused.Error);
    }

    [Theory]
    [InlineData("Bâtir", Email)]
    [InlineData("B\U0001D4B7tir", Email)]
    [InlineData("Be\u0301tir", Email)]
    [InlineData("BTP~", Email)]
    [InlineData(Name, "op~@saasbtp.ci")]
    public void BP002_Contract7_AValueOutsideGsm7WithinItsBoundIsAccepted(string name, string email)
    {
        Assert.True(MessageSettings.Create(name, Phone, email, Origin).IsSuccess);
    }

    [Fact]
    public void ADR_ARCH_050_TheDomainCheckDoesNotChangeWhatAContactMayBe()
    {
        // The operator's address is checked label by label; a person's contact keeps ContactReader's
        // reading, which this change does not touch.
        Assert.True(MessageSettings.Create(Name, Phone, "ops@-.ci", Origin).IsFailure);
        Assert.True(Readers.InStaging().Read("ops@-.ci").IsSuccess);
    }
}
