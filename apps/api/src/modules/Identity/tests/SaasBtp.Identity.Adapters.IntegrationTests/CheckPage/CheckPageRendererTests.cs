using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SaasBtp.Identity.Adapters.CheckPage;
using SaasBtp.Identity.Features.CheckPage;
using SaasBtp.Identity.Features.SignIn.Pages;

namespace SaasBtp.Identity.Adapters.IntegrationTests.CheckPage;

/// <summary>
/// The Turnstile check page's rendering (#317, ADR-ARCH-071): the HTML <see cref="RazorCheckPageRenderer"/> renders
/// from the Pages project's components, in French, every value encoded by Razor, the widget carrying the new
/// contact's action, and no script but Cloudflare's widget.
/// </summary>
public sealed partial class CheckPageRendererTests
{
    private const string Action = "/check";

    [Fact]
    public async Task ThePageCarriesTheWidgetTheNewContactsActionAndThePairInItsForm()
    {
        var html = await RenderAsync(new CheckPageAnswer.Page("saasbtp-web", "https://app.example.test/check?from=identity&x=1", "0x4AAAAAAAsitekey", CheckFailed: false));

        Assert.StartsWith("<!DOCTYPE html>", html, StringComparison.Ordinal);
        Assert.Contains("<html lang=\"fr\">", html, StringComparison.Ordinal);
        Assert.Contains($"<title>{CheckPageTexts.Title}</title>", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.Single(ScriptElement().Matches(html));
        Assert.Contains($"<script src=\"{SignInPageTexts.WidgetScript}\" async defer></script>", html, StringComparison.Ordinal);
        Assert.Contains("<form method=\"post\" action=\"/check\">", html, StringComparison.Ordinal);
        Assert.Contains("data-sitekey=\"0x4AAAAAAAsitekey\"", html, StringComparison.Ordinal);
        Assert.Contains("data-action=\"new_contact_code\"", html, StringComparison.Ordinal);
        Assert.Equal(
            [("client_id", "saasbtp-web"), ("return_uri", "https://app.example.test/check?from=identity&x=1")],
            HiddenField().Matches(html).Select(match => (WebUtility.HtmlDecode(match.Groups["name"].Value), WebUtility.HtmlDecode(match.Groups["value"].Value))));
        Assert.Contains(CheckPageTexts.Lead, WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.Contains(CheckPageTexts.Continue, WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.DoesNotContain("role=\"alert\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("blazor", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AFailedCheckShowsTheAlertFirst()
    {
        var html = WebUtility.HtmlDecode(await RenderAsync(new CheckPageAnswer.Page("saasbtp-field", "https://field.example.test/check", "k", CheckFailed: true)));

        Assert.Contains($"<p role=\"alert\">{CheckPageTexts.CheckFailed}</p>", html, StringComparison.Ordinal);
        Assert.True(html.IndexOf(CheckPageTexts.CheckFailed, StringComparison.Ordinal) < html.IndexOf(CheckPageTexts.Lead, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AValueHoldingMarkupCharactersIsRenderedEncoded()
    {
        const string markup = "\"><script>alert(1)</script><b a='x'>&amp;";

        var html = await RenderAsync(new CheckPageAnswer.Page(markup, markup, markup, CheckFailed: false));

        Assert.DoesNotContain("<script>alert", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<b a=", html, StringComparison.Ordinal);
        Assert.Single(ScriptElement().Matches(html));
        Assert.DoesNotContain(markup, html, StringComparison.Ordinal);
        Assert.Contains(markup, WebUtility.HtmlDecode(html), StringComparison.Ordinal);
    }

    private static async Task<string> RenderAsync(CheckPageAnswer.Page page)
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        return await new RazorCheckPageRenderer(services, NullLoggerFactory.Instance).RenderAsync(page, Action);
    }

    [GeneratedRegex("<input type=\"hidden\" name=\"(?<name>[^\"]*)\" value=\"(?<value>[^\"]*)\"\\s*/?>", RegexOptions.CultureInvariant)]
    private static partial Regex HiddenField();

    [GeneratedRegex("<script", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ScriptElement();
}
