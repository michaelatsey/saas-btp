using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Features.PageAssets;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.StopPage;
using SaasBtp.Identity.Pages;

namespace SaasBtp.Identity.Adapters.StopPage;

/// <summary>Renders the stop page with Razor's <see cref="HtmlRenderer"/> as static HTML (ADR-ARCH-071, ADR-ARCH-080).</summary>
internal sealed class RazorStopPageRenderer(IServiceProvider services, ILoggerFactory loggerFactory) : IStopPageRenderer
{
    private static readonly StopDocument Document = new(
        PageFrames.Frame,
        PageTexts.Account,
        StopPageTexts.Title,
        StopPageTexts.Lead,
        StopPageScript.Path,
        StopPageTexts.SendCode,
        StopPageTexts.CodeLabel,
        StopPageTexts.Stop,
        StopPageTexts.FactorLead,
        StopPageTexts.FactorLabel,
        StopPageTexts.StopWithFactor,
        StopPageTexts.Failure,
        StopPageTexts.Retry,
        PageTexts.Error,
        PageFrames.Message(StopPageTexts.Opening),
        [.. new[] { PageTexts.Neutral, PageTexts.Success, PageTexts.Warning, PageTexts.Destructive }.Select(status => KeyValuePair.Create(status, PageTexts.WordOf(status)))]);

    /// <inheritdoc />
    public async Task<string> RenderAsync()
    {
        await using var renderer = new HtmlRenderer(services, loggerFactory);
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(StopPageView.Document)] = Document });
            var output = await renderer.RenderComponentAsync<StopPageView>(parameters);
            return output.ToHtmlString();
        }).ConfigureAwait(false);
    }
}
