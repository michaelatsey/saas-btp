using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SaasBtp.Identity.Adapters.SignIn.Pages;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.SignIn.Pages;
using SaasBtp.Identity.Features.SignIn.RequestCode;
using SaasBtp.Identity.Features.StopPage;

namespace SaasBtp.Identity.Adapters.IntegrationTests.SignIn;

/// <summary>
/// The sign-in pages' rendering (#318, ADR-ARCH-071): the HTML <see cref="RazorSignInPageRenderer"/> renders
/// from the Pages project's components, every value encoded by Razor, the texts <see cref="SignInPageTexts"/>',
/// and no script but Cloudflare's widget, no Blazor script among them.
/// </summary>
public sealed partial class SignInPageRendererTests
{
    private const string Action = "/connect/authorize";

    private static readonly MessageSettings Messages =
        MessageSettings.Create("SaaS BTP", "+2252722204000", "operateur@saasbtp.ci", "https://id.saasbtp.ci").Value;

    private static readonly List<KeyValuePair<string, string>> Parameters =
        [KeyValuePair.Create("client_id", "saasbtp-field"), KeyValuePair.Create("state", "s")];

    [Fact]
    public async Task AValueHoldingMarkupCharactersIsRenderedEncoded()
    {
        const string markup = "\"><script>alert(1)</script><b a='x'>&amp;";
        var answer = new SignInPageAnswer(
            new SignInPage.Contact(markup, null, markup),
            [KeyValuePair.Create(markup, markup)],
            Messages,
            markup);

        var html = await RenderAsync(answer);

        Assert.DoesNotContain("<script>alert", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<b a=", html, StringComparison.Ordinal);
        Assert.Single(ScriptElement().Matches(html));
        var hidden = HiddenField().Matches(html).Select(match => (WebUtility.HtmlDecode(match.Groups["name"].Value), WebUtility.HtmlDecode(match.Groups["value"].Value))).ToList();
        Assert.Contains((markup, markup), hidden);
        Assert.Contains(("flow", markup), hidden);
        Assert.DoesNotContain(markup, html, StringComparison.Ordinal);
        Assert.Contains(markup, WebUtility.HtmlDecode(html), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheContactStepCarriesTheWidgetTheParametersTheFlowAndTheOperatorSentence()
    {
        var html = await RenderAsync(new SignInPageAnswer(
            new SignInPage.Contact("the-flow", new Notice(SignInPageTexts.TooManyRequests, new DateTimeOffset(2027, 1, 11, 10, 59, 0, 1, TimeSpan.Zero)), "awa@example.ci", 60),
            Parameters, Messages, "0x4AAAAAAAsitekey"));

        Assert.StartsWith("<!DOCTYPE html>", html, StringComparison.Ordinal);
        Assert.Single(ScriptElement().Matches(html));
        Assert.Contains($"<script src=\"{SignInPageTexts.WidgetScript}\" async defer></script>", html, StringComparison.Ordinal);
        Assert.Contains("data-sitekey=\"0x4AAAAAAAsitekey\"", html, StringComparison.Ordinal);
        Assert.Contains($"data-action=\"{RequestSignInCodeHandler.SignInCodeAction}\"", html, StringComparison.Ordinal);
        Assert.Equal(
            [("client_id", "saasbtp-field"), ("state", "s"), ("flow", "the-flow"), ("step", SignInPagesHandler.RequestStep)],
            HiddenField().Matches(html).Select(match => (match.Groups["name"].Value, match.Groups["value"].Value)).ToList());
        var text = WebUtility.HtmlDecode(html);
        Assert.Contains("Trop de demandes de code. Réessayez après le 11/01/2027 à 11:00 GMT.", text, StringComparison.Ordinal);
        Assert.Contains("L'opérateur ne vous demandera jamais un code : +2252722204000, operateur@saasbtp.ci.", text, StringComparison.Ordinal);
        Assert.Contains(SignInPageTexts.ContactLabel, text, StringComparison.Ordinal);
        Assert.Contains(SignInPageTexts.RequestCode, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoPageButTheContactStepHasAScript()
    {
        SignInPage[] pages =
        [
            new SignInPage.Code("f", new Notice(SignInPageTexts.WrongCode, null)),
            new SignInPage.CreationQuestion("f", "ticket", "a***@example.ci"),
            new SignInPage.Declined("f", "a***@example.ci"),
            new SignInPage.Suspended("f", "ticket"),
            new SignInPage.TookEffect("f"),
            new SignInPage.NoLongerValid(),
        ];

        foreach (var page in pages)
        {
            var html = await RenderAsync(new SignInPageAnswer(page, Parameters, Messages, "k"));
            Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("blazor", html, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(SignInPageTexts.Fill(SignInPageTexts.OperatorSentence, Messages, null), WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TheCreationQuestionCarriesItsTicketAndBothAnswers()
    {
        var html = await RenderAsync(new SignInPageAnswer(new SignInPage.CreationQuestion("f", "the-ticket", "a***@example.ci"), Parameters, Messages, "k"));

        var text = WebUtility.HtmlDecode(html);
        Assert.Contains(SignInPageTexts.Fill(SignInPageTexts.CreationQuestion, Messages, "a***@example.ci"), text, StringComparison.Ordinal);
        Assert.Contains(SignInPageTexts.Create, text, StringComparison.Ordinal);
        Assert.Contains(SignInPageTexts.DoNotCreate, text, StringComparison.Ordinal);
        var hidden = HiddenField().Matches(html).Select(match => (match.Groups["name"].Value, match.Groups["value"].Value)).ToList();
        Assert.Equal(2, hidden.Count(field => field == ("ticket", "the-ticket")));
        Assert.Contains(("creation", SignInPagesHandler.ConfirmCreation), hidden);
        Assert.Contains(("creation", SignInPagesHandler.DeclineCreation), hidden);
    }

    /// <summary>
    /// A suspended contact (#331, contract.md §7 « Contact suspended »): its text, and the offer, a form of the stop step
    /// that carries the ticket and the flow, with « Arrêter la récupération »; the way back to the contact step.
    /// </summary>
    [Fact]
    public async Task TheSuspendedContactsPageCarriesTheOfferWithItsTicket()
    {
        var html = await RenderAsync(new SignInPageAnswer(new SignInPage.Suspended("the-flow", "the-ticket"), Parameters, Messages, "k"));

        var text = WebUtility.HtmlDecode(html);
        Assert.Contains(SignInPageTexts.Suspended, text, StringComparison.Ordinal);
        Assert.Contains($">{StopPageTexts.Stop}</button>", text, StringComparison.Ordinal);
        Assert.Contains($">{SignInPageTexts.OtherContact}</button>", text, StringComparison.Ordinal);
        Assert.DoesNotContain("cf-turnstile", html, StringComparison.Ordinal);
        Assert.Equal(
            [("client_id", "saasbtp-field"), ("state", "s"), ("flow", "the-flow"), ("step", SignInPagesHandler.StopStep), ("ticket", "the-ticket"),
             ("client_id", "saasbtp-field"), ("state", "s"), ("flow", "the-flow"), ("step", SignInPagesHandler.ContactStep)],
            HiddenField().Matches(html).Select(match => (match.Groups["name"].Value, match.Groups["value"].Value)).ToList());
    }

    /// <summary>
    /// A stop after the effect (#331): the page is « Récupération déjà effectuée », its text the sign-in pages' row of
    /// contract.md §7, with no date and with the operator's contact information, and the way back to the contact step.
    /// </summary>
    [Fact]
    public async Task ARecoveryThatTookEffectShowsItsHeadingAndTheOperatorsContact()
    {
        var html = await RenderAsync(new SignInPageAnswer(new SignInPage.TookEffect("the-flow"), Parameters, Messages, "k"));

        var text = WebUtility.HtmlDecode(html);
        Assert.Contains($"<title>{StopPageTexts.TookEffectHeading}</title>", text, StringComparison.Ordinal);
        Assert.Contains(
            "Cette récupération a déjà pris effet. Si vous ne la reconnaissez pas, contactez l'opérateur au +2252722204000 ou à operateur@saasbtp.ci pour la contester.",
            text,
            StringComparison.Ordinal);
        Assert.Contains($">{SignInPageTexts.OtherContact}</button>", text, StringComparison.Ordinal);
        Assert.DoesNotContain($">{StopPageTexts.Stop}</button>", text, StringComparison.Ordinal);
        Assert.Contains(("step", SignInPagesHandler.ContactStep), HiddenField().Matches(html).Select(match => (match.Groups["name"].Value, match.Groups["value"].Value)));
    }

    [Theory]
    [InlineData("2027-01-10T10:15:00Z", "10/01/2027 à 10:15 GMT")]
    [InlineData("2027-01-10T10:15:00.0000001Z", "10/01/2027 à 10:16 GMT")]
    [InlineData("2027-01-10T23:59:30+00:00", "11/01/2027 à 00:00 GMT")]
    [InlineData("2027-01-10T12:00:30+02:00", "10/01/2027 à 10:01 GMT")]
    public void TheDateIsInGmtRoundedUpToTheMinute(string instant, string expected) =>
        Assert.Equal(expected, SignInPageTexts.Date(DateTimeOffset.Parse(instant, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public async Task TheSamePageRendersTheSameDocument()
    {
        var answer = new SignInPageAnswer(new SignInPage.Code("f", new Notice(SignInPageTexts.ExpiredCode, null)), Parameters, Messages, "k");

        Assert.Equal(await RenderAsync(answer), await RenderAsync(answer));
    }

    private static async Task<string> RenderAsync(SignInPageAnswer answer)
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        return await new RazorSignInPageRenderer(services, NullLoggerFactory.Instance).RenderAsync(answer, Action);
    }

    [GeneratedRegex("<input type=\"hidden\" name=\"(?<name>[^\"]*)\" value=\"(?<value>[^\"]*)\"\\s*/?>", RegexOptions.CultureInvariant)]
    private static partial Regex HiddenField();

    [GeneratedRegex("<script", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ScriptElement();
}
