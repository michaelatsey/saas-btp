using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Features.Contacts.RequestCode;
using SaasBtp.Identity.Features.PageAssets;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.Pages;
using SaasBtp.Identity.Features.SignIn.RequestCode;
using SaasBtp.Identity.Features.StopPage;
using SaasBtp.Identity.Pages;

namespace SaasBtp.Identity.Adapters.SignIn.Pages;

/// <summary>
/// Renders a sign-in page (#318) with the Razor components of the module's Pages project (ADR-ARCH-071): it
/// maps the handler's page to a <see cref="SignInDocument"/>, its texts <see cref="SignInPageTexts"/>', and
/// renders <see cref="SignInPageView"/> as static HTML with <see cref="HtmlRenderer"/>, every call made through
/// its dispatcher (Microsoft Learn, "Render Razor components outside of ASP.NET Core": "Any calls to
/// RenderComponentAsync must be made in the context of calling InvokeAsync on a component dispatcher"). One
/// renderer per page, disposed once the page is rendered.
/// </summary>
internal sealed class RazorSignInPageRenderer(IServiceProvider services, ILoggerFactory loggerFactory) : ISignInPageRenderer
{
    /// <inheritdoc />
    public async Task<string> RenderAsync(SignInPageAnswer answer, string action)
    {
        var document = Document(answer, action);
        await using var renderer = new HtmlRenderer(services, loggerFactory);
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(SignInPageView.Document)] = document });
            var output = await renderer.RenderComponentAsync<SignInPageView>(parameters);
            return output.ToHtmlString();
        }).ConfigureAwait(false);
    }

    /// <summary>The parameters of <paramref name="answer"/>'s page, whose forms post to <paramref name="action"/>.</summary>
    internal static SignInDocument Document(SignInPageAnswer answer, string action)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var settings = answer.Operator ?? throw new InvalidOperationException("The pages render with the operator's contact information.");
        var footer = SignInPageTexts.Fill(SignInPageTexts.OperatorSentence, settings, null);

        SignInDocument Page(string step, string title, string? widgetScript, string? alert, string? lead, IReadOnlyList<SignInForm> forms) =>
            new(PageFrames.Frame, step, title, widgetScript, PageFrames.Alert(alert).Above, PageFrames.Message(lead), forms, footer);

        SignInForm Form(string flow, string step, string button, ContactField? contact = null, CodeField? code = null,
            TurnstileField? widget = null, params KeyValuePair<string, string>[] own) =>
            new(action, [.. answer.Parameters, new("flow", flow), new("step", step), .. own], contact, code, widget, button);

        return answer.Page switch
        {
            SignInPage.Contact contact => Page(
                PageTexts.Identification,
                SignInPageTexts.Title,
                SignInPageTexts.WidgetScript,
                Alert(contact.Notice),
                null,
                [
                    Form(contact.Flow, SignInPagesHandler.RequestStep, SignInPageTexts.RequestCode,
                        contact: new ContactField(SignInPageTexts.ContactLabel, contact.Value, PageFrames.Alert(Alert(contact.Notice)).UnderField),
                        widget: new TurnstileField(answer.SiteKey ?? string.Empty, RequestSignInCodeHandler.SignInCodeAction)),
                ]),

            SignInPage.Code code => Page(
                PageTexts.Verification,
                SignInPageTexts.Title,
                null,
                Alert(code.Notice),
                null,
                [
                    Form(code.Flow, SignInPagesHandler.VerifyStep, SignInPageTexts.Verify, code: new CodeField(SignInPageTexts.CodeLabel, PageFrames.Alert(Alert(code.Notice)).UnderField)),
                    Form(code.Flow, SignInPagesHandler.ContactStep, SignInPageTexts.NewCode),
                ]),

            SignInPage.CreationQuestion question => Page(
                PageTexts.Account,
                SignInPageTexts.Title,
                null,
                null,
                SignInPageTexts.Fill(SignInPageTexts.CreationQuestion, settings, question.MaskedContact),
                [
                    Form(question.Flow, SignInPagesHandler.CreateStep, SignInPageTexts.Create, own: [new("ticket", question.Ticket), new("creation", SignInPagesHandler.ConfirmCreation)]),
                    Form(question.Flow, SignInPagesHandler.CreateStep, SignInPageTexts.DoNotCreate, own: [new("ticket", question.Ticket), new("creation", SignInPagesHandler.DeclineCreation)]),
                ]),

            SignInPage.Declined declined => Page(
                PageTexts.Identification,
                SignInPageTexts.Title,
                null,
                null,
                SignInPageTexts.Fill(SignInPageTexts.Alternatives, settings, declined.MaskedContact),
                [Form(declined.Flow, SignInPagesHandler.ContactStep, SignInPageTexts.OtherContact)]),

            // A suspended contact (#331): the offer posts the ticket that carries the code; no widget, no code field.
            SignInPage.Suspended suspended => Page(
                PageTexts.Identification,
                SignInPageTexts.Title,
                null,
                null,
                SignInPageTexts.Suspended,
                [
                    Form(suspended.Flow, SignInPagesHandler.StopStep, StopPageTexts.Stop, own: [new("ticket", suspended.Ticket)]),
                    Form(suspended.Flow, SignInPagesHandler.ContactStep, SignInPageTexts.OtherContact),
                ]),

            SignInPage.TookEffect effect => Page(
                PageTexts.Identification,
                StopPageTexts.TookEffectHeading,
                null,
                null,
                SignInPageTexts.Fill(SignInPageTexts.TookEffect, settings, null),
                [Form(effect.Flow, SignInPagesHandler.ContactStep, SignInPageTexts.OtherContact)]),

            // Right after a creation (#319): every form carries the created value.
            SignInPage.SecondContactOffer offer => Page(
                PageTexts.Account,
                SignInPageTexts.Title,
                null,
                offer.PhoneOnly ? SignInPageTexts.PhoneOnly : null,
                SignInPageTexts.SecondContactOffered,
                [
                    Form(offer.Flow, SignInPagesHandler.AddStep, SignInPageTexts.Add, own: [new("created", offer.Created)]),
                    Form(offer.Flow, SignInPagesHandler.LaterStep, SignInPageTexts.Later, own: [new("created", offer.Created)]),
                ]),

            SignInPage.SecondContact second => Page(
                PageTexts.Account,
                SignInPageTexts.Title,
                SignInPageTexts.WidgetScript,
                Alert(second.Notice),
                SignInPageTexts.AddingContact,
                [
                    Form(second.Flow, SignInPagesHandler.SecondRequestStep, SignInPageTexts.RequestCode,
                        contact: new ContactField(SignInPageTexts.ContactLabel, second.Value, PageFrames.Alert(Alert(second.Notice)).UnderField),
                        widget: new TurnstileField(answer.SiteKey ?? string.Empty, RequestContactCodeHandler.NewContactCodeAction),
                        own: [new("created", second.Created)]),
                    Form(second.Flow, SignInPagesHandler.LaterStep, SignInPageTexts.Later, own: [new("created", second.Created)]),
                ]),

            SignInPage.SecondCode code => Page(
                PageTexts.Verification,
                SignInPageTexts.Title,
                null,
                Alert(code.Notice),
                null,
                [
                    Form(code.Flow, SignInPagesHandler.SecondVerifyStep, SignInPageTexts.Verify,
                        code: new CodeField(SignInPageTexts.CodeLabel, PageFrames.Alert(Alert(code.Notice)).UnderField), own: [new("created", code.Created)]),
                    Form(code.Flow, SignInPagesHandler.AddStep, SignInPageTexts.NewCode, own: [new("created", code.Created)]),
                    Form(code.Flow, SignInPagesHandler.LaterStep, SignInPageTexts.Later, own: [new("created", code.Created)]),
                ]),

            SignInPage.NoLongerValid => Page(PageTexts.Identification, SignInPageTexts.Title, null, null, SignInPageTexts.NoLongerValid, []),

            _ => throw new InvalidOperationException($"The pages render no {answer.Page.GetType().Name}."),
        };
    }

    private static string? Alert(Notice? notice) => notice is null ? null : SignInPageTexts.Of(notice);
}
