using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// What the tests of an assisted recovery share (TSK-9; #286): an operator signed in to the console with a passkey, the
/// request they record, and the requester's page, on whichever host of these tests its client reaches.
/// </summary>
internal static partial class AssistedRequests
{
    public const string ConsolePath = "/console/assisted";

    public const string Page = "/assisted";

    /// <summary>contract.md §3.4: the requester's page's one answer after a correct code.</summary>
    public const string Recorded =
        "Votre demande est enregistrée. Si elle concerne un compte, elle prendra effet dans 7 jours, sauf si elle est arrêtée. Connectez-vous alors avec ce nouveau contact.";

    /// <summary>contract.md §3.4, BP002-AC-59.</summary>
    public const string NotUsable = "Ce nouveau contact ne peut pas servir à une récupération.";

    /// <summary>The console's one outcome.</summary>
    public const string Outcome =
        "La demande est enregistrée. Un code a été envoyé au nouveau contact : la personne le saisit elle-même sur la page indiquée dans le message.";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The check page's pair of the console, as an environment configures it.</summary>
    public static void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("CheckPage:ReturnUris:0:ClientId", "saasbtp-console");
        builder.UseSetting("CheckPage:ReturnUris:0:Uri", TestAuthenticator.Origin + ConsolePath);
    }

    /// <summary>A browser signed in to the console as a new operator, and that operator's account.</summary>
    public static async Task<(ConsoleBrowser Browser, Guid Operator)> OperatorAsync(HttpClient client, IServiceProvider services, string superuser)
    {
        var browser = new ConsoleBrowser(client);
        using var authenticator = new TestAuthenticator();
        var (account, secret, _) = await ConsoleBrowser.CreateOperatorAsync(services, superuser, $"Opératrice {Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.NoContent, (await browser.EnrolAsync(authenticator, secret)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await browser.SignInAsync(authenticator)).Status);
        return (browser, account);
    }

    /// <summary>The console's post: the former contact named, the new one, who asks, and a token the stand-ins pass for a new contact's code.</summary>
    public static Task<ConsoleAnswer> RecordAsync(
        ConsoleBrowser browser, string? formerContact, string? newContact, string? requester = "Awa Koné", string? token = null) =>
        browser.PostAsync(
            ConsolePath,
            JsonSerializer.Serialize(new { formerContact, newContact, requester, turnstileToken = token ?? $"passnew-{Guid.NewGuid():N}" }));

    /// <summary>The requester's page's form, posted.</summary>
    public static async Task<PageText> ConfirmAsync(HttpClient client, string contact, string code)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["contact"] = contact, ["code"] = code });
        using var response = await client.PostAsync(new Uri(Page, UriKind.Relative), form, Token);
        return await ReadAsync(response);
    }

    public static async Task<PageText> OpenAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri(Page, UriKind.Relative), Token);
        return await ReadAsync(response);
    }

    /// <summary>The text of a console answer.</summary>
    public static string TextOf(ConsoleAnswer answer) => JsonNode.Parse(answer.Body)!["text"]!.GetValue<string>();

    /// <summary>
    /// A console answer whole, as text: status, headers and body. Of the session's cookie, renewed at each request and
    /// encrypted with a random vector, only the value's length is kept.
    /// </summary>
    public static string Snapshot(ConsoleAnswer answer) =>
        SessionValue().Replace(
            Whole(answer.Status, answer.Headers.Concat(answer.ContentHeaders), answer.Body),
            session => session.Groups["name"].Value + session.Groups["value"].Length);

    [GeneratedRegex("(?<name>__Host-console=)(?<value>[^;]+)")]
    private static partial Regex SessionValue();

    private static async Task<PageText> ReadAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Token);
        return new PageText(
            response.StatusCode, body, WebUtility.HtmlDecode(body), Whole(response.StatusCode, response.Headers.Concat(response.Content.Headers), body));
    }

    private static string Whole(HttpStatusCode status, IEnumerable<KeyValuePair<string, IEnumerable<string>>> headers, string body)
    {
        var text = new StringBuilder().Append((int)status).Append('\n');
        foreach (var header in headers.Where(header => header.Key != "Date").OrderBy(header => header.Key, StringComparer.Ordinal))
            text.Append(header.Key).Append(": ").Append(string.Join(",", header.Value)).Append('\n');
        return text.Append(body).ToString();
    }
}

/// <summary>An answer of the requester's page: its body, its text decoded, and the whole response.</summary>
internal sealed record PageText(HttpStatusCode Status, string Body, string Text, string Snapshot);
