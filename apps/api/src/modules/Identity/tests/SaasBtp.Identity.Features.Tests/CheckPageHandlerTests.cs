using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Features.CheckPage;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The Turnstile check page's decision (#317; ADR-ARCH-059 decisions 7 and 14), with fake ports: the pair of a client
/// and a return URI accepted only when configured, compared exactly; the token returned only in the fragment, within
/// Siteverify's length; the settings named when they fail.
/// </summary>
public sealed class CheckPageHandlerTests
{
    private const string FieldReturn = "https://field.example.test/contacts/check";

    private const string WebReturn = "https://app.example.test/contacts/check?from=identity";

    private static readonly CheckReturnUris Configured =
        new([new("saasbtp-field", FieldReturn), new("saasbtp-web", WebReturn)], RedirectUriGiven: false);

    [Theory]
    [InlineData("saasbtp-field", FieldReturn)]
    [InlineData("saasbtp-web", WebReturn)]
    public async Task AConfiguredPairOpensThePageWithItsPairAndTheSiteKey(string clientId, string returnUri)
    {
        var answer = await Handler(out _).HandleAsync(new CheckRequest(false, clientId, returnUri, null), Token);

        Assert.Equal(new CheckPageAnswer.Page(clientId, returnUri, "site-key", CheckFailed: false), answer);
    }

    [Theory]
    [InlineData("saasbtp-web", FieldReturn)]
    [InlineData("saasbtp-field", "https://field.example.test/contacts/check/")]
    [InlineData("saasbtp-field", "https://Field.example.test/contacts/check")]
    [InlineData("saasbtp-field", "https://field.example.test/contacts/check?")]
    [InlineData("saasbtp-field", "https://field.example.test/contacts/check#")]
    [InlineData("saasbtp-field", "https://field.example.test/contacts/%63heck")]
    [InlineData("Saasbtp-field", FieldReturn)]
    [InlineData("saasbtp-field ", FieldReturn)]
    [InlineData(null, FieldReturn)]
    [InlineData("saasbtp-field", null)]
    public async Task AnyOtherPairIsRefusedOnTheOpeningAndOnThePost(string? clientId, string? returnUri)
    {
        var handler = Handler(out _);

        Assert.Same(CheckPageAnswer.Refused.Instance, await handler.HandleAsync(new CheckRequest(false, clientId, returnUri, null), Token));
        Assert.Same(CheckPageAnswer.Refused.Instance, await handler.HandleAsync(new CheckRequest(true, clientId, returnUri, "a-token"), Token));
    }

    [Theory]
    [InlineData("0.abc-DEF_123", "0.abc-DEF_123")]
    [InlineData("a+b/c=d&e#f?g h", "a%2Bb%2Fc%3Dd%26e%23f%3Fg%20h")]
    public async Task APostedTokenIsReturnedEscapedInTheFragmentOfTheReturnUri(string token, string escaped)
    {
        var answer = await Handler(out _).HandleAsync(new CheckRequest(true, "saasbtp-web", WebReturn, token), Token);

        Assert.Equal(new CheckPageAnswer.Return(WebReturn + "#token=" + escaped), answer);
    }

    [Fact]
    public async Task ATokenOfSiteverifysLengthIsReturnedAndALongerOneOrNoneIsNot()
    {
        var handler = Handler(out _);
        var longest = new string('t', CheckPageHandler.MaxTokenLength);

        Assert.IsType<CheckPageAnswer.Return>(await handler.HandleAsync(new CheckRequest(true, "saasbtp-field", FieldReturn, longest), Token));
        foreach (var token in new[] { longest + "t", string.Empty, null })
        {
            Assert.Equal(
                new CheckPageAnswer.Page("saasbtp-field", FieldReturn, "site-key", CheckFailed: true),
                await handler.HandleAsync(new CheckRequest(true, "saasbtp-field", FieldReturn, token), Token));
        }
    }

    [Fact]
    public async Task ATokenGivenToTheOpeningIsNeverReturned()
    {
        var answer = await Handler(out _).HandleAsync(new CheckRequest(false, "saasbtp-field", FieldReturn, "a-token"), Token);

        Assert.IsType<CheckPageAnswer.Page>(answer);
    }

    [Fact]
    public async Task InvalidReturnUrisFailAndNameTheSetting()
    {
        var answer = await Handler(out var logs, invalid: true).HandleAsync(new CheckRequest(false, "saasbtp-field", FieldReturn, null), Token);

        Assert.Same(CheckPageAnswer.Failed.Instance, answer);
        Assert.Equal([(LogLevel.Warning, "Check page not answered: the setting CheckPage:ReturnUris is not valid")], logs.Lines);
    }

    [Fact]
    public async Task WithoutTheSiteKeyThePageFailsAndNamesTheSettingButAReturnNeedsNoSiteKey()
    {
        var handler = Handler(out var logs, siteKey: null);

        Assert.Same(CheckPageAnswer.Failed.Instance, await handler.HandleAsync(new CheckRequest(false, "saasbtp-field", FieldReturn, null), Token));
        Assert.Equal([(LogLevel.Warning, "Check page not answered: the setting Turnstile:SiteKey is not set")], logs.Lines);
        Assert.IsType<CheckPageAnswer.Return>(await handler.HandleAsync(new CheckRequest(true, "saasbtp-field", FieldReturn, "a-token"), Token));
    }

    [Fact]
    public async Task AReturnUriLeftOutAsAnOAuthRedirectUriIsLoggedAndTheOthersStillServed()
    {
        var handler = Handler(out var logs, returnUris: Configured with { RedirectUriGiven = true });

        var answer = await handler.HandleAsync(new CheckRequest(true, "saasbtp-field", FieldReturn, "a-token"), Token);

        Assert.IsType<CheckPageAnswer.Return>(answer);
        Assert.Equal(
            [(LogLevel.Warning, "Check page: a return URI of the setting CheckPage:ReturnUris is an OAuth redirect URI and is never accepted")],
            logs.Lines);
    }

    /// <summary>
    /// A ReturnUri on a redirect URI the store holds is refused on the opening and on the post, however either is
    /// written, and logged; the other pairs are still served, and a stored value that is not a URI is skipped.
    /// </summary>
    [Theory]
    [InlineData("https://field.example.test/contacts/check")]
    [InlineData("https://FIELD.example.test:443/contacts/check/")]
    [InlineData("https://field.example.test/Contacts/Check?app=1")]
    public async Task AReturnUriOnARedirectUriTheStoreHoldsIsRefusedAndLogged(string stored)
    {
        var handler = Handler(out var logs, stored: ["not a uri", "https://elsewhere.example.test/callback", stored]);

        Assert.Same(CheckPageAnswer.Refused.Instance, await handler.HandleAsync(new CheckRequest(false, "saasbtp-field", FieldReturn, null), Token));
        Assert.Same(CheckPageAnswer.Refused.Instance, await handler.HandleAsync(new CheckRequest(true, "saasbtp-field", FieldReturn, "a-token"), Token));
        Assert.Equal(
            [(LogLevel.Warning, StoredRefused), (LogLevel.Warning, StoredRefused)],
            logs.Lines);
        Assert.IsType<CheckPageAnswer.Return>(await handler.HandleAsync(new CheckRequest(true, "saasbtp-web", WebReturn, "a-token"), Token));
    }

    [Fact]
    public async Task AStoreThatCannotBeReadFailsTheRequest()
    {
        var handler = new CheckPageHandler(new FakeReturnUris(Configured), new FailingStore(), new FakeWidget("site-key"), new CapturingLogs().CreateLogger<CheckPageHandler>());

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(new CheckRequest(true, "saasbtp-field", FieldReturn, "a-token"), Token));
    }

    private const string StoredRefused =
        "Check page: a return URI of the setting CheckPage:ReturnUris is an OAuth redirect URI held in the store and is never accepted";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// A handler on <see cref="Configured"/>, or on <paramref name="returnUris"/>, or on settings that are invalid, with
    /// <paramref name="stored"/> the store's redirect URIs, none by default.
    /// </summary>
    private static CheckPageHandler Handler(
        out CapturingLogs logs, CheckReturnUris? returnUris = null, bool invalid = false, string? siteKey = "site-key", string[]? stored = null)
    {
        logs = new CapturingLogs();
        return new CheckPageHandler(
            new FakeReturnUris(invalid ? null : returnUris ?? Configured), new FakeStore(stored ?? []), new FakeWidget(siteKey), logs.CreateLogger<CheckPageHandler>());
    }

    private sealed class FakeStore(string[] redirectUris) : IStoredRedirectUris
    {
        public Task<IReadOnlyList<string>> ReadAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>(redirectUris);
    }

    private sealed class FailingStore : IStoredRedirectUris
    {
        public Task<IReadOnlyList<string>> ReadAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("The store cannot be read.");
    }

    private sealed class FakeReturnUris(CheckReturnUris? returnUris) : ICheckReturnUris
    {
        public CheckReturnUris? Read() => returnUris;
    }

    private sealed class FakeWidget(string? siteKey) : ITurnstileWidget
    {
        public string? SiteKey => siteKey;
    }
}
