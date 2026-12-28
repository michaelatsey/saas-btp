using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Features.CheckPage;
using SaasBtp.Identity.Features.Contacts.RequestCode;
using SaasBtp.Identity.Features.PageAssets;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.Pages;
using SaasBtp.Identity.Pages;

namespace SaasBtp.Identity.Adapters.CheckPage;

/// <summary>
/// Renders the Turnstile check page (#317) with the Razor components of the module's Pages project (ADR-ARCH-071),
/// as <c>RazorSignInPageRenderer</c> renders the sign-in pages: the page mapped to a <see cref="CheckDocument"/>, its
/// texts <see cref="CheckPageTexts"/>', rendered as static HTML with <see cref="HtmlRenderer"/> through its
/// dispatcher, one renderer per page. The widget carries <see cref="RequestContactCodeHandler.NewContactCodeAction"/>,
/// the action <c>POST /api/v1/me/codes</c> verifies a new contact's token under (#276).
/// </summary>
internal sealed class RazorCheckPageRenderer(IServiceProvider services, ILoggerFactory loggerFactory) : ICheckPageRenderer
{
    /// <inheritdoc />
    public async Task<string> RenderAsync(CheckPageAnswer.Page page, string action)
    {
        var document = Document(page, action);
        await using var renderer = new HtmlRenderer(services, loggerFactory);
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(CheckPageView.Document)] = document });
            var output = await renderer.RenderComponentAsync<CheckPageView>(parameters);
            return output.ToHtmlString();
        }).ConfigureAwait(false);
    }

    /// <summary>The parameters of <paramref name="page"/>, whose form posts to <paramref name="action"/>.</summary>
    internal static CheckDocument Document(CheckPageAnswer.Page page, string action)
    {
        ArgumentNullException.ThrowIfNull(page);
        return new CheckDocument(
            PageFrames.Frame,
            PageTexts.Identification,
            CheckPageTexts.Title,
            SignInPageTexts.WidgetScript,
            PageFrames.Message(page.CheckFailed ? CheckPageTexts.CheckFailed : null),
            CheckPageTexts.Lead,
            new SignInForm(
                action,
                [new("client_id", page.ClientId), new("return_uri", page.ReturnUri)],
                null,
                null,
                new TurnstileField(page.SiteKey, RequestContactCodeHandler.NewContactCodeAction),
                CheckPageTexts.Continue));
    }
}
