using Microsoft.Extensions.Configuration;
using SaasBtp.Identity.Adapters.CheckPage;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.IntegrationTests.CheckPage;

/// <summary>
/// The check page's return URIs as the identity host's settings give them (#317; ADR-ARCH-059 decision 7): each entry
/// kept as written, read at each call; an entry that breaks the rule making the whole setting invalid; a client's
/// OAuth redirect URI never kept as a return URI.
/// </summary>
public sealed class ConfiguredCheckReturnUrisTests
{
    private const string FieldRedirect = "https://field.example.test/sign-in/callback";

    private const string WebRedirect = "https://app.example.test/bff/callback";

    [Fact]
    public void TheEntriesAreKeptAsWrittenInTheirOrder()
    {
        var read = Read(
            ("saasbtp-field", "https://field.example.test/contacts/check"),
            ("saasbtp-web", "https://app.example.test/contacts/check?from=identity"),
            ("saasbtp-field", "https://field.example.test:8443/Factor/%7Echeck"));

        Assert.Equal(
            [
                new CheckReturnUri("saasbtp-field", "https://field.example.test/contacts/check"),
                new CheckReturnUri("saasbtp-web", "https://app.example.test/contacts/check?from=identity"),
                new CheckReturnUri("saasbtp-field", "https://field.example.test:8443/Factor/%7Echeck"),
            ],
            read!.Accepted);
        Assert.False(read.RedirectUriGiven);
    }

    [Fact]
    public void NoEntryIsAnEmptyListAndNotInvalid()
    {
        var read = Read();

        Assert.Empty(read!.Accepted);
    }

    [Theory]
    [InlineData("saasbtp-field", "http://field.example.test/contacts/check")]
    [InlineData("saasbtp-field", "https://field.example.test/contacts/check#")]
    [InlineData("saasbtp-field", "https://field.example.test/contacts/check#x")]
    [InlineData("saasbtp-field", "/contacts/check")]
    [InlineData("saasbtp-field", "field.example.test/contacts/check")]
    [InlineData("saasbtp-field", "https://field.example.test/contacts/vérifier")]
    [InlineData("saasbtp-field", "https://fïeld.example.test/contacts/check")]
    [InlineData("saasbtp-field", "https://field.example.test/contacts/check ")]
    [InlineData("saasbtp-field", "https://field.example.test/contacts/check\r\nX-Injected: 1")]
    [InlineData("saasbtp-field", "")]
    [InlineData("saasbtp-field", null)]
    [InlineData("", "https://field.example.test/contacts/check")]
    [InlineData(" ", "https://field.example.test/contacts/check")]
    [InlineData(null, "https://field.example.test/contacts/check")]
    public void AnEntryThatBreaksTheRuleMakesTheSettingInvalid(string? clientId, string? uri)
    {
        Assert.Null(Read(("saasbtp-web", "https://app.example.test/contacts/check"), (clientId, uri)));
    }

    [Theory]
    [InlineData(FieldRedirect)]
    [InlineData(WebRedirect)]
    public void AnOAuthRedirectUriIsLeftOutAndSaidSoAndTheOthersKept(string redirect)
    {
        var read = Read(("saasbtp-field", redirect), ("saasbtp-field", "https://field.example.test/contacts/check"));

        Assert.Equal([new CheckReturnUri("saasbtp-field", "https://field.example.test/contacts/check")], read!.Accepted);
        Assert.True(read.RedirectUriGiven);
    }

    /// <summary>
    /// A return URI on a redirect URI's origin and path is left out however either is written: the host registers the
    /// redirect URI parsed (<c>FieldClient.TryReadRedirectUri</c>), so its host's case, its default port and the
    /// white space around it do not make it another URI, and a query or a trailing slash does not either.
    /// </summary>
    [Theory]
    [InlineData("https://Field.example.test:443/sign-in/callback", "https://field.example.test/sign-in/callback")]
    [InlineData(" https://field.example.test/sign-in/callback\n", "https://field.example.test/sign-in/callback")]
    [InlineData(FieldRedirect, "https://FIELD.example.test/sign-in/callback")]
    [InlineData(FieldRedirect, "https://field.example.test:443/sign-in/callback")]
    [InlineData(FieldRedirect, "https://field.example.test/sign-in/callback?from=check")]
    [InlineData(FieldRedirect, "https://field.example.test/sign-in/callback/")]
    [InlineData(FieldRedirect, "https://field.example.test/Sign-In/Callback")]
    [InlineData("https://field.example.test/sign-in/callback?app=1", "https://field.example.test/sign-in/callback")]
    public void AReturnUriOnARedirectUrisOriginAndPathIsLeftOutHoweverEitherIsWritten(string redirect, string returnUri)
    {
        var read = Read(redirect, ("saasbtp-field", returnUri), ("saasbtp-field", "https://field.example.test/contacts/check"));

        Assert.Equal([new CheckReturnUri("saasbtp-field", "https://field.example.test/contacts/check")], read!.Accepted);
        Assert.True(read.RedirectUriGiven);
    }

    [Theory]
    [InlineData("https://field.example.test/sign-in/callback-check")]
    [InlineData("https://field.example.test:8443/sign-in/callback")]
    [InlineData("https://other.example.test/sign-in/callback")]
    [InlineData("https://field.example.test/sign-in")]
    public void AReturnUriOnAnotherOriginOrPathIsKept(string returnUri)
    {
        var read = Read(("saasbtp-field", returnUri));

        Assert.Equal([new CheckReturnUri("saasbtp-field", returnUri)], read!.Accepted);
        Assert.False(read.RedirectUriGiven);
    }

    [Fact]
    public void TheSettingsAreReadAtEachCall()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var returnUris = new ConfiguredCheckReturnUris(configuration);
        Assert.Empty(returnUris.Read()!.Accepted);

        configuration["CheckPage:ReturnUris:0:ClientId"] = "saasbtp-field";
        configuration["CheckPage:ReturnUris:0:Uri"] = "https://field.example.test/contacts/check";

        Assert.Single(returnUris.Read()!.Accepted);
    }

    private static CheckReturnUris? Read(params (string? ClientId, string? Uri)[] entries) => Read(FieldRedirect, entries);

    private static CheckReturnUris? Read(string fieldRedirect, params (string? ClientId, string? Uri)[] entries)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Identity:FieldClient:RedirectUri"] = fieldRedirect,
            ["Identity:WebClient:RedirectUri"] = WebRedirect,
        };
        for (var index = 0; index < entries.Length; index++)
        {
            if (entries[index].ClientId is { } clientId)
                settings[$"CheckPage:ReturnUris:{index}:ClientId"] = clientId;
            if (entries[index].Uri is { } uri)
                settings[$"CheckPage:ReturnUris:{index}:Uri"] = uri;
        }

        return new ConfiguredCheckReturnUris(new ConfigurationBuilder().AddInMemoryCollection(settings).Build()).Read();
    }
}
