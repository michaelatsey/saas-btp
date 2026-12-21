using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.OperatorConsole;
using SaasBtp.Identity.Features.OperatorConsole.Disputes;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Pages;

namespace SaasBtp.Identity.Adapters.OperatorConsole;

/// <summary>
/// Renders a console page with Razor's <see cref="HtmlRenderer"/> as static HTML (ADR-ARCH-071, ADR-ARCH-074
/// decision 7), mapping each page of the slice to its document.
/// </summary>
internal sealed class RazorConsolePageRenderer(IServiceProvider services, ILoggerFactory loggerFactory) : IConsolePageRenderer
{
    private static readonly CompositeFormat ShellLead = CompositeFormat.Parse(ConsolePageTexts.ShellLead);

    public async Task<string> RenderAsync(ConsolePage page)
    {
        return page switch
        {
            ConsolePage.Assisted assisted => await RenderAsync<AssistedConsolePageView>(Document(assisted)).ConfigureAwait(false),
            ConsolePage.Dispute => await RenderAsync<DisputeConsolePageView>(DisputeDocument()).ConfigureAwait(false),
            ConsolePage.DisputeRead read => await RenderAsync<DisputeReadPageView>(Document(read.View)).ConfigureAwait(false),
            _ => await RenderAsync<ConsolePageView>(Document(page)).ConfigureAwait(false),
        };
    }

    private async Task<string> RenderAsync<TView>(object document)
        where TView : IComponent
    {
        await using var renderer = new HtmlRenderer(services, loggerFactory);
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(ConsolePageView.Document)] = document });
            var output = await renderer.RenderComponentAsync<TView>(parameters);
            return output.ToHtmlString();
        }).ConfigureAwait(false);
    }

    private static AssistedConsoleDocument Document(ConsolePage.Assisted page) => new(
        ConsolePageTexts.Title, ConsolePageTexts.AssistedHeading, ConsolePageTexts.AssistedLead, ConsoleNames.Script,
        page.CheckPath, ConsolePageTexts.AssistedCheck, ConsolePageTexts.AssistedFormer, ConsolePageTexts.AssistedNew,
        ConsolePageTexts.AssistedRequester, AssistedRequest.MaxRequesterLength, ConsolePageTexts.AssistedButton, ConsolePageTexts.AssistedFailure);

    private static DisputeConsoleDocument DisputeDocument() => new(
        ConsolePageTexts.Title, ConsolePageTexts.DisputeHeading, ConsolePageTexts.DisputeLead, ConsoleNames.Script,
        ConsolePageTexts.DisputeContact, ConsolePageTexts.DisputeSubject, [.. DisputeSubjects.All.Select(entry => entry.Subject)],
        ConsolePageTexts.DisputeDate, ConsolePageTexts.DisputeReported, DisputeEntry.MaxReportedLength, ConsolePageTexts.DisputePathLegend,
        [.. DisputePaths.Tokens.Select(entry => new DisputePathOption(entry.Token, ConsolePageTexts.Of(entry.Path)))],
        ConsolePageTexts.DisputeButton, ConsolePageTexts.DisputeFailure);

    private static DisputeReadDocument Document(DisputeView view) => new(
        ConsolePageTexts.Title,
        ConsolePageTexts.DisputeReadHeading,
        [
            new ConsoleFact(ConsolePageTexts.DisputeReadSubject, MessageTexts.Subject(view.Kind)),
            new ConsoleFact(ConsolePageTexts.DisputeReadDate, view.Date),
            new ConsoleFact(ConsolePageTexts.DisputeReadReported, view.Reported),
            new ConsoleFact(ConsolePageTexts.DisputeReadPath, ConsolePageTexts.Of(view.Path)),
            new ConsoleFact(ConsolePageTexts.DisputeReadOperator, view.OperatorAccount.ToString("D")),
            new ConsoleFact(ConsolePageTexts.DisputeReadRecordedAt, Message.DateOf(view.RecordedAt)),
        ],
        ConsolePageTexts.DisputeNoticesHeading,
        [
            ConsolePageTexts.DisputeColumnSubject, ConsolePageTexts.DisputeColumnRecipient, ConsolePageTexts.DisputeColumnDate,
            ConsolePageTexts.DisputeColumnSent, ConsolePageTexts.DisputeColumnGaveUp, ConsolePageTexts.DisputeColumnStatuses,
        ],
        [
            .. view.Notices.Select(notice => (IReadOnlyList<string>)
            [
                MessageTexts.Subject(notice.Kind),
                notice.Recipient.Value,
                notice.Date,
                notice.SentAt is { } sent ? Message.DateOf(sent) : "",
                notice.GaveUpAt is { } gaveUp ? Message.DateOf(gaveUp) : "",
                string.Join(" ; ", notice.Statuses.Select(StatusText)),
            ]),
        ],
        new ConsoleLink(ConsoleNames.Shell, ConsolePageTexts.DisputeBack));

    private static string StatusText(DisputedStatus status) =>
        (status.Channel == ContactKind.Phone ? "SMS" : "e-mail") + " : " + status.Status
        + (status.ErrorCode is { } code ? " (" + code + ")" : "") + ", " + Message.DateOf(status.ReceivedAt);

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
            "sign-out", ConsolePageTexts.SignOutButton, ConsolePageTexts.SignOutFailure, null,
            [new ConsoleLink(ConsoleNames.Assisted, ConsolePageTexts.AssistedHeading), new ConsoleLink(ConsoleNames.Disputes, ConsolePageTexts.DisputeHeading)]),
        _ => throw new ArgumentOutOfRangeException(nameof(page), page.GetType().Name, "A console page the renderer does not know."),
    };
}
