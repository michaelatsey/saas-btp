using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Features.OperatorConsole;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Pages;

namespace SaasBtp.Identity.Adapters.OperatorConsole;

/// <summary>
/// Renders a console page with Razor's <see cref="HtmlRenderer"/> as static HTML (ADR-ARCH-071, ADR-ARCH-074
/// decision 7), mapping each page of the slice to its <see cref="ConsoleDocument"/>.
/// </summary>
internal sealed class RazorConsolePageRenderer(IServiceProvider services, ILoggerFactory loggerFactory) : IConsolePageRenderer
{
    private static readonly CompositeFormat ShellLead = CompositeFormat.Parse(ConsolePageTexts.ShellLead);

    public async Task<string> RenderAsync(ConsolePage page)
    {
        var document = Document(page);
        await using var renderer = new HtmlRenderer(services, loggerFactory);
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(ConsolePageView.Document)] = document });
            var output = await renderer.RenderComponentAsync<ConsolePageView>(parameters);
            return output.ToHtmlString();
        }).ConfigureAwait(false);
    }

    internal static ConsoleDocument Document(ConsolePage page) => page switch
    {
        ConsolePage.SignIn => new ConsoleDocument(
            ConsolePageTexts.Title, ConsolePageTexts.SignInHeading, ConsolePageTexts.SignInLead, ConsoleNames.Script,
            "sign-in", ConsolePageTexts.SignInButton, ConsolePageTexts.SignInFailure, null),
        ConsolePage.Enrol => new ConsoleDocument(
            ConsolePageTexts.Title, ConsolePageTexts.EnrolHeading, ConsolePageTexts.EnrolLead, ConsoleNames.Script,
            "enrol", ConsolePageTexts.EnrolButton, ConsolePageTexts.EnrolFailure, ConsolePageTexts.EnrolSuccess),
        ConsolePage.Shell shell => new ConsoleDocument(
            ConsolePageTexts.Title, ConsolePageTexts.Title,
            string.Format(CultureInfo.InvariantCulture, ShellLead, shell.DisplayName), ConsoleNames.Script,
            "sign-out", ConsolePageTexts.SignOutButton, ConsolePageTexts.SignOutFailure, null),
        _ => throw new ArgumentOutOfRangeException(nameof(page), page.GetType().Name, "A console page the renderer does not know."),
    };
}
