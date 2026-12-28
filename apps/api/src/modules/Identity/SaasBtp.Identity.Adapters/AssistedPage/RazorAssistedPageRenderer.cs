using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Features.PageAssets;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.Recoveries.Assisted;
using SaasBtp.Identity.Features.SignIn.Pages;
using SaasBtp.Identity.Pages;

namespace SaasBtp.Identity.Adapters.AssistedPage;

/// <summary>Renders the assisted requester's page with Razor's <see cref="HtmlRenderer"/> as static HTML (ADR-ARCH-071; #286).</summary>
internal sealed class RazorAssistedPageRenderer(IServiceProvider services, ILoggerFactory loggerFactory) : IAssistedPageRenderer
{
    /// <inheritdoc />
    public async Task<string> RenderAsync(ConfirmAssistedRequestOutcome? answer, string? contact)
    {
        var document = Document(answer, contact);
        await using var renderer = new HtmlRenderer(services, loggerFactory);
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(AssistedPageView.Document)] = document });
            var output = await renderer.RenderComponentAsync<AssistedPageView>(parameters);
            return output.ToHtmlString();
        }).ConfigureAwait(false);
    }

    private static AssistedDocument Document(ConfirmAssistedRequestOutcome? answer, string? contact)
    {
        var ended = answer is ConfirmAssistedRequestOutcome.Recorded or ConfirmAssistedRequestOutcome.NewContactRefused;
        var (above, underField) = PageFrames.Alert(answer is null ? null : AssistedPageTexts.Of(answer));
        return new AssistedDocument(
            PageFrames.Frame,
            PageTexts.Account,
            AssistedPageTexts.Title,
            above,
            ended
                ? null
                : new AssistedForm(
                    RequestAssistedRecoveryHandler.RequesterPath,
                    AssistedPageTexts.Lead,
                    AssistedPageTexts.ContactLabel,
                    contact,
                    SignInPageTexts.CodeLabel,
                    underField,
                    SignInPageTexts.Verify));
    }
}
