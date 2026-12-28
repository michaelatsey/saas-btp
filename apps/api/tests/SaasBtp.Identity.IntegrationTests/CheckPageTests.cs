using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The Turnstile check page, <c>GET</c> and <c>POST /check</c> (#317; ADR-ARCH-059 decisions 4, 7 and 14, "The
/// check page"; contract.md §3.2 and §6), through the identity host's real pipeline, in process, in Development
/// and with no database, which the page does not need. The page returns the token only to a return URI configured
/// for the requesting client, compared exactly, in the fragment only; it is answered without a token and without
/// the console's cookie, reads neither, sets no cookie, and no log holds the token.
/// </summary>
public sealed class CheckPageTests
{
    private const string Path = "/check";

    private const string SiteKey = "0x4AAAAAAAchecksitekey";

    private const string FieldReturn = "https://field.example.test/contacts/check";

    private const string FieldFactorReturn = "https://field.example.test/factor/check";

    /// <summary>The web client's return URI, with a query of its own, kept as configured before the fragment.</summary>
    private const string WebReturn = "https://app.example.test/contacts/check?from=identity";

    private const string CheckFailed = "La vérification a échoué. Réessayez.";

    private const string ReturnUrisUnset = "Check page not answered: the setting CheckPage:ReturnUris is not valid";

    private const string SiteKeyUnset = "Check page not answered: the setting Turnstile:SiteKey is not set";

    private static readonly (string ClientId, string Uri)[] Configured =
    [
        ("saasbtp-field", FieldReturn),
        ("saasbtp-field", FieldFactorReturn),
        ("saasbtp-web", WebReturn),
        // The field client's OAuth redirect URI, given as a return URI: never accepted (ADR-ARCH-059 decision 7,
        // "a return URI of the client other than its OAuth redirect URI").
        ("saasbtp-field", HostSettings.FieldRedirectUri),
    ];

    /// <summary>
    /// Every pair that is not configured, as the raw form or query: another client's URI, each byte changed, an
    /// unknown client, the OAuth redirect URI, a parameter missing or repeated.
    /// </summary>
    public static TheoryData<string> Refused() =>
    [
        Pair("saasbtp-web", FieldReturn),
        Pair("saasbtp-field", WebReturn),
        Pair("saasbtp-field", "https://FIELD.example.test/contacts/check"),
        Pair("saasbtp-field", "https://field.example.test/Contacts/check"),
        Pair("saasbtp-field", FieldReturn + "/"),
        Pair("saasbtp-field", FieldReturn + "?x=1"),
        Pair("saasbtp-field", FieldReturn + "#x"),
        Pair("saasbtp-field", "http://field.example.test/contacts/check"),
        Pair("saasbtp-field", "https://field.example.test:443/contacts/check"),
        Pair("saasbtp-field", " " + FieldReturn),
        Pair("saasbtp-web", "https://app.example.test/contacts/check"),
        Pair("SAASBTP-FIELD", FieldReturn),
        Pair("saasbtp-other", FieldReturn),
        Pair("saasbtp-field", HostSettings.FieldRedirectUri),
        Pair("saasbtp-web", HostSettings.WebRedirectUri),
        $"return_uri={Uri.EscapeDataString(FieldReturn)}",
        "client_id=saasbtp-field",
        string.Empty,
        Pair("saasbtp-field", FieldReturn) + $"&return_uri={Uri.EscapeDataString(FieldReturn)}",
        Pair("saasbtp-field", FieldReturn) + "&client_id=saasbtp-field",
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ADR_ARCH_059_Decision7_AConfiguredReturnUriIsServedThePageWithTheWidgetAndTheNewContactsAction()
    {
        await using var host = new CheckHost();
        using var client = host.Client();

        foreach (var (clientId, uri) in Configured.SkipLast(1))
        {
            var answer = await GetAsync(client, Pair(clientId, uri));

            Assert.Equal(HttpStatusCode.OK, answer.Status);
            Assert.Equal("text/html; charset=utf-8", answer.Header("Content-Type"));
            Assert.StartsWith("<!DOCTYPE html>", answer.Body, StringComparison.Ordinal);
            Assert.Contains("<html lang=\"fr\">", answer.Body, StringComparison.Ordinal);
            Assert.Contains("<form method=\"post\" action=\"/check\">", answer.Body, StringComparison.Ordinal);
            Assert.Contains($"data-sitekey=\"{SiteKey}\"", answer.Body, StringComparison.Ordinal);
            Assert.Contains("data-action=\"new_contact_code\"", answer.Body, StringComparison.Ordinal);
            Assert.Equal(
                [("client_id", clientId), ("return_uri", uri)],
                Hidden(answer.Body));
            Assert.Equal(["https://challenges.cloudflare.com/turnstile/v0/api.js"], Scripts(answer.Body));
            Assert.DoesNotContain(CheckFailed, answer.Body, StringComparison.Ordinal);
            AssertPageHeaders(answer);
        }
    }

    [Fact]
    public async Task ADR_ARCH_059_Decision14_ThePostedTokenIsReturnedInTheFragmentOfTheConfiguredReturnUriOnly()
    {
        await using var host = new CheckHost();
        using var client = host.Client();

        foreach (var (clientId, uri) in Configured.SkipLast(1))
        {
            // A token as Turnstile gives it, and one with characters a fragment must escape.
            foreach (var token in new[] { NewToken(), NewToken() + "+/=&#? é" })
            {
                var answer = await PostAsync(client, Pair(clientId, uri) + $"&cf-turnstile-response={Uri.EscapeDataString(token)}");

                Assert.Equal(HttpStatusCode.SeeOther, answer.Status);
                Assert.Empty(answer.Body);
                var location = answer.Header("Location");
                Assert.Equal(uri + "#token=" + Uri.EscapeDataString(token), location);
                var returned = new Uri(location!);
                Assert.Equal(uri, returned.GetLeftPart(UriPartial.Query));
                Assert.Equal("#token=" + Uri.EscapeDataString(token), returned.Fragment);
                Assert.Equal(token, Uri.UnescapeDataString(returned.Fragment["#token=".Length..]));
                Assert.Equal("no-store", answer.Header("Cache-Control"));
                Assert.Equal("no-referrer", answer.Header("Referrer-Policy"));
                Assert.Null(answer.Header("Set-Cookie"));
            }
        }
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task ADR_ARCH_059_Decision14_AnyOtherReturnUriIsRefusedAndReceivesNothing(string pair)
    {
        await using var host = new CheckHost();
        using var client = host.Client();
        var token = NewToken();

        var get = await GetAsync(client, pair);
        var post = await PostAsync(client, pair + (pair.Length > 0 ? "&" : string.Empty) + $"cf-turnstile-response={token}");

        foreach (var answer in new[] { get, post })
        {
            Assert.Equal(HttpStatusCode.BadRequest, answer.Status);
            Assert.Empty(answer.Body);
            Assert.Null(answer.Header("Location"));
            Assert.Null(answer.Header("Set-Cookie"));
            Assert.DoesNotContain(answer.Headers, header => header.Value.Contains(token, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// A client's OAuth redirect URI configured as one of its return URIs is never accepted, on GET or POST, and is
    /// named in a Warning; the client's other return URI is still served (ADR-ARCH-059 decision 7).
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_059_Decision7_AnOAuthRedirectUriGivenAsAReturnUriIsRefusedAndTheClientsOtherReturnUriStillServed()
    {
        await using var host = new CheckHost();
        using var client = host.Client();
        var token = NewToken();
        var redirect = Pair("saasbtp-field", HostSettings.FieldRedirectUri);

        var get = await GetAsync(client, redirect);
        var post = await PostAsync(client, redirect + $"&cf-turnstile-response={token}");
        var other = await PostAsync(client, Pair("saasbtp-field", FieldReturn) + $"&cf-turnstile-response={token}");

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (get.Status, post.Status));
        Assert.Equal((string.Empty, string.Empty), (get.Body, post.Body));
        Assert.Equal(((string?)null, (string?)null), (get.Header("Location"), post.Header("Location")));
        Assert.Contains(host.Logs.Lines, line => line.Level == LogLevel.Warning
            && line.Message == "Check page: a return URI of the setting CheckPage:ReturnUris is an OAuth redirect URI and is never accepted");
        Assert.Equal(HttpStatusCode.SeeOther, other.Status);
        Assert.Equal(FieldReturn + "#token=" + token, other.Header("Location"));
    }

    /// <summary>Without a usable token, the page again with the alert, no redirect, and the posted value in no answer.</summary>
    [Fact]
    public async Task WithoutAUsableTokenThePageIsAnsweredAgainWithTheAlertAndEchoesNothing()
    {
        await using var host = new CheckHost();
        using var client = host.Client();
        var tooLong = new string('t', 2049);
        var pair = Pair("saasbtp-web", WebReturn);

        foreach (var form in new[]
                 {
                     pair,
                     pair + "&cf-turnstile-response=",
                     pair + $"&cf-turnstile-response={tooLong}",
                     pair + "&cf-turnstile-response=a&cf-turnstile-response=b",
                 })
        {
            var answer = await PostAsync(client, form);

            Assert.Equal(HttpStatusCode.OK, answer.Status);
            Assert.Null(answer.Header("Location"));
            Assert.Contains($"<p role=\"alert\">{CheckFailed}</p>", WebUtility.HtmlDecode(answer.Body), StringComparison.Ordinal);
            Assert.Equal([("client_id", "saasbtp-web"), ("return_uri", WebReturn)], Hidden(answer.Body));
            Assert.DoesNotContain(tooLong, answer.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(answer.Headers, header => header.Value.Contains(tooLong, StringComparison.Ordinal));
            AssertPageHeaders(answer);
        }

        var longest = new string('t', 2048);
        Assert.Equal(WebReturn + "#token=" + longest, (await PostAsync(client, pair + $"&cf-turnstile-response={longest}")).Header("Location"));
    }

    /// <summary>
    /// Every answer is the same with the console's cookie and a bearer token as without: the page reads neither, and
    /// no answer sets a cookie (ADR-ARCH-059 decisions 4 and 14).
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_059_Decision4_ThePageIsAnsweredTheSameWithTheConsolesCookieAndATokenAndSetsNoCookie()
    {
        await using var host = new CheckHost();
        using var client = host.Client();
        var token = NewToken();
        var requests = new (HttpMethod Method, string Form)[]
        {
            (HttpMethod.Get, Pair("saasbtp-field", FieldReturn)),
            (HttpMethod.Post, Pair("saasbtp-field", FieldReturn) + $"&cf-turnstile-response={token}"),
            (HttpMethod.Post, Pair("saasbtp-field", FieldReturn)),
            (HttpMethod.Get, Pair("saasbtp-web", FieldReturn)),
            (HttpMethod.Post, Pair("saasbtp-web", FieldReturn) + $"&cf-turnstile-response={token}"),
        };

        foreach (var (method, form) in requests)
        {
            var plain = await SendAsync(client, method, form);
            var credentialed = await SendAsync(client, method, form, request =>
            {
                request.Headers.Add("Cookie", "__Host-console=eyJvcGVyYXRvciI6dHJ1ZX0; .AspNetCore.Identity.Application=CfDJ8abc");
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "not-a-token");
            });

            Assert.Equal((plain.Status, plain.Body), (credentialed.Status, credentialed.Body));
            Assert.Equal(Comparable(plain.Headers), Comparable(credentialed.Headers));
            Assert.NotEqual(HttpStatusCode.Unauthorized, credentialed.Status);
            Assert.Null(plain.Header("Set-Cookie"));
            Assert.Null(credentialed.Header("Set-Cookie"));
            Assert.Null(credentialed.Header("WWW-Authenticate"));
        }
    }

    [Fact]
    public async Task NoLogHoldsTheToken()
    {
        await using var host = new CheckHost();
        using var client = host.Client();
        var tokens = new List<string>();

        foreach (var (clientId, uri) in Configured)
        {
            var token = NewToken();
            tokens.Add(token);
            await PostAsync(client, Pair(clientId, uri) + $"&cf-turnstile-response={token}");
            await PostAsync(client, Pair("saasbtp-other", uri) + $"&cf-turnstile-response={token}");
        }

        // The control: the requests were logged, every category at Trace.
        Assert.Contains(host.Logs.Lines, line => line.Level == LogLevel.Information && line.Message.Contains("POST", StringComparison.Ordinal) && line.Message.Contains(Path, StringComparison.Ordinal));
        Assert.Contains(host.Logs.Lines, line => line.Level == LogLevel.Trace);
        foreach (var token in tokens)
            Assert.DoesNotContain(host.Logs.Lines, line => line.Message.Contains(token, StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithNoReturnUriConfiguredEveryRequestIsRefused()
    {
        await using var host = new CheckHost(returnUris: []);
        using var client = host.Client();

        var get = await GetAsync(client, Pair("saasbtp-field", FieldReturn));
        var post = await PostAsync(client, Pair("saasbtp-field", FieldReturn) + $"&cf-turnstile-response={NewToken()}");

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (get.Status, post.Status));
        Assert.Equal(((string?)null, (string?)null), (get.Header("Location"), post.Header("Location")));
    }

    /// <summary>A return URI that breaks the rule makes every request an empty 500 naming the setting, never its value.</summary>
    [Theory]
    [InlineData("saasbtp-field", "http://field.example.test/contacts/check")]
    [InlineData("saasbtp-field", "https://field.example.test/contacts/check#frag")]
    [InlineData("saasbtp-field", "/contacts/check")]
    [InlineData("saasbtp-field", "https://field.example.test/contacts/vérifier")]
    [InlineData("saasbtp-field", "https://fïeld.example.test/contacts/check")]
    [InlineData(" ", "https://field.example.test/contacts/check")]
    [InlineData("saasbtp-field", " ")]
    public async Task AnInvalidReturnUriSettingAnswersAnEmptyFiveHundredAndNamesTheSetting(string clientId, string uri)
    {
        await using var host = new CheckHost(returnUris: [("saasbtp-web", WebReturn), (clientId, uri)]);
        using var client = host.Client();

        var get = await GetAsync(client, Pair("saasbtp-web", WebReturn));
        var post = await PostAsync(client, Pair("saasbtp-web", WebReturn) + $"&cf-turnstile-response={NewToken()}");

        foreach (var answer in new[] { get, post })
        {
            Assert.Equal(HttpStatusCode.InternalServerError, answer.Status);
            Assert.Empty(answer.Body);
            Assert.Null(answer.Header("Location"));
            Assert.Equal("no-store", answer.Header("Cache-Control"));
            Assert.Equal("no-referrer", answer.Header("Referrer-Policy"));
            Assert.Null(answer.Header("Set-Cookie"));
        }

        Assert.Contains(host.Logs.Lines, line => line.Level == LogLevel.Warning && line.Message == ReturnUrisUnset);
        Assert.DoesNotContain(host.Logs.Lines, line => line.Message.Contains(WebReturn, StringComparison.Ordinal) && line.Category.StartsWith("SaasBtp", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithoutTheSiteKeyThePageAnswersAnEmptyFiveHundredAndNamesTheSetting()
    {
        await using var host = new CheckHost(siteKey: false);
        using var client = host.Client();

        var answer = await GetAsync(client, Pair("saasbtp-field", FieldReturn));

        Assert.Equal(HttpStatusCode.InternalServerError, answer.Status);
        Assert.Empty(answer.Body);
        Assert.Equal("no-store", answer.Header("Cache-Control"));
        Assert.Equal("no-referrer", answer.Header("Referrer-Policy"));
        Assert.Contains(host.Logs.Lines, line => line.Level == LogLevel.Warning && line.Message == SiteKeyUnset);
    }

    private static void AssertPageHeaders(Answer answer)
    {
        Assert.Equal("no-store", answer.Header("Cache-Control"));
        Assert.Equal("no-referrer", answer.Header("Referrer-Policy"));
        Assert.Equal("nosniff", answer.Header("X-Content-Type-Options"));
        Assert.Equal(
            "script-src https://challenges.cloudflare.com; frame-src https://challenges.cloudflare.com; frame-ancestors 'none'; base-uri 'none'; object-src 'none'; style-src 'self'; img-src 'self'; font-src 'self'",
            answer.Header("Content-Security-Policy"));
        Assert.Null(answer.Header("Set-Cookie"));
    }

    private static string Pair(string clientId, string uri) =>
        $"client_id={Uri.EscapeDataString(clientId)}&return_uri={Uri.EscapeDataString(uri)}";

    /// <summary>A token shaped as Turnstile's, distinctive enough to be looked for in the logs.</summary>
    private static string NewToken() => $"0.check-{Guid.NewGuid():N}.{Guid.NewGuid():N}";

    private static List<(string Name, string Value)> Hidden(string html) =>
        [.. System.Text.RegularExpressions.Regex.Matches(html, "<input type=\"hidden\" name=\"(?<name>[^\"]*)\" value=\"(?<value>[^\"]*)\"\\s*/?>")
            .Select(match => (WebUtility.HtmlDecode(match.Groups["name"].Value), WebUtility.HtmlDecode(match.Groups["value"].Value)))];

    private static List<string> Scripts(string html) =>
        [.. System.Text.RegularExpressions.Regex.Matches(html, "<script(?<attributes>[^>]*)>", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .Select(match => System.Text.RegularExpressions.Regex.Match(match.Groups["attributes"].Value, "src=\"(?<src>[^\"]*)\"").Groups["src"].Value)];

    /// <summary>The headers, the date left out: it is the only one that may differ between two answers.</summary>
    private static List<KeyValuePair<string, string>> Comparable(List<KeyValuePair<string, string>> headers) =>
        [.. headers.Where(header => !header.Key.Equals("Date", StringComparison.OrdinalIgnoreCase))];

    private static Task<Answer> GetAsync(HttpClient client, string query) => SendAsync(client, HttpMethod.Get, query);

    private static Task<Answer> PostAsync(HttpClient client, string form) => SendAsync(client, HttpMethod.Post, form);

    private static async Task<Answer> SendAsync(HttpClient client, HttpMethod method, string form, Action<HttpRequestMessage>? extra = null)
    {
        using var request = method == HttpMethod.Get
            ? new HttpRequestMessage(method, form.Length > 0 ? $"{Path}?{form}" : Path)
            : new HttpRequestMessage(method, Path) { Content = new StringContent(form, Encoding.UTF8, "application/x-www-form-urlencoded") };
        extra?.Invoke(request);
        using var response = await client.SendAsync(request, Token);
        var headers = response.Headers.Concat(response.Content.Headers)
            .SelectMany(header => header.Value.Select(value => KeyValuePair.Create(header.Key, value)))
            .ToList();
        return new Answer(response.StatusCode, headers, await response.Content.ReadAsStringAsync(Token));
    }

    private sealed record Answer(HttpStatusCode Status, List<KeyValuePair<string, string>> Headers, string Body)
    {
        public string? Header(string name)
        {
            var values = Headers.Where(header => header.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(header => header.Value).ToList();
            return values.Count == 0 ? null : string.Join(", ", values);
        }
    }

    /// <summary>
    /// The identity host in Development, in process, with no database: the clients' redirect URIs, the widget's keys
    /// and the return URIs as a deployment gives them, every log category at Trace.
    /// </summary>
    private sealed class CheckHost((string ClientId, string Uri)[]? returnUris = null, bool siteKey = true) : WebApplicationFactory<Program>
    {
        public SignInCodeRequestTests.CapturedLogs Logs { get; } = new();

        public HttpClient Client() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Identity:FieldClient:RedirectUri", HostSettings.FieldRedirectUri);
            foreach (var (name, value) in HostSettings.WebClient())
                builder.UseSetting(name.Replace("__", ":", StringComparison.Ordinal), value);
            builder.UseSetting("Turnstile:SecretKey", "fake-turnstile-secret");
            builder.UseSetting("Turnstile:Hostname", "id.example.test");
            if (siteKey)
                builder.UseSetting("Turnstile:SiteKey", SiteKey);
            var index = 0;
            foreach (var (clientId, uri) in returnUris ?? Configured)
            {
                builder.UseSetting($"CheckPage:ReturnUris:{index}:ClientId", clientId);
                builder.UseSetting($"CheckPage:ReturnUris:{index}:Uri", uri);
                index++;
            }

            builder.UseSetting("Logging:LogLevel:Default", "Trace");
            builder.UseSetting("Logging:LogLevel:Microsoft", "Trace");
            builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace");
            builder.ConfigureLogging(logging => logging.AddProvider(Logs));
        }
    }
}
