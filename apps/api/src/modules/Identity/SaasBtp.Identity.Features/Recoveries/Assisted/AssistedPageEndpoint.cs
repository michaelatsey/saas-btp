using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Recoveries.Assisted;

/// <summary>
/// The page on which an assisted recovery's requester proves the new contact (contract.md §3.4; ADR-ARCH-057 decision 3;
/// #286): anonymous, unversioned and absent from the OpenAPI document, one HTML form with no script and no cookie.
/// </summary>
/// <remarks>
/// <para>
/// Every page is 200, whatever the code came to. A post that is not a form of at most <see cref="MaxBody"/> bytes is 400 with
/// no body; a failure is 500 with no body, logged by its class. Nothing of a body is ever logged.
/// </para>
/// <para>
/// The answer is complete before the recovery's notices are sent: how long it takes does not depend on their sending.
/// </para>
/// </remarks>
internal static partial class AssistedPageEndpoint
{
    /// <summary>The largest body read: a contact and a code.</summary>
    internal const int MaxBody = 4 * 1024;

    private const string FormType = "application/x-www-form-urlencoded";

    public static IEndpointRouteBuilder MapAssisted(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(RequestAssistedRecoveryHandler.RequesterPath, PageAsync).AllowAnonymous().ExcludeFromDescription();
        endpoints.MapPost(RequestAssistedRecoveryHandler.RequesterPath, ConfirmAsync).AllowAnonymous().ExcludeFromDescription();
        return endpoints;
    }

    private static Task PageAsync(HttpContext context) =>
        AnswerAsync(context, services => PageAsync(services, null, null));

    private static async Task ConfirmAsync(HttpContext context)
    {
        ConfirmAssistedRequestHandler? answered = null;
        try
        {
            await AnswerAsync(context, async services =>
            {
                if (await ReadFormAsync(context.Request, context.RequestAborted).ConfigureAwait(false) is not { } form)
                    return Results.BadRequest();

                var (contact, code) = (Field(form, "contact"), Field(form, "code"));
                var handler = services.GetRequiredService<ConfirmAssistedRequestHandler>();
                var outcome = await handler.ConfirmAsync(contact, code, HostStopped(services)).ConfigureAwait(false);
                answered = handler;
                return await PageAsync(services, outcome, contact).ConfigureAwait(false);
            }).ConfigureAwait(false);
            if (answered is not null)
                await context.Response.CompleteAsync().ConfigureAwait(false);
        }
        finally
        {
            // Whether or not the answer could be written: the recovery is committed.
            if (answered is not null)
                await answered.SendNoticesAsync(HostStopped(context.RequestServices)).ConfigureAwait(false);
        }
    }

    private static async Task<IResult> PageAsync(IServiceProvider services, ConfirmAssistedRequestOutcome? outcome, string? contact) =>
        Results.Content(
            await services.GetRequiredService<IAssistedPageRenderer>().RenderAsync(outcome, contact).ConfigureAwait(false),
            "text/html; charset=utf-8",
            Encoding.UTF8);

    private static async Task AnswerAsync(HttpContext context, Func<IServiceProvider, Task<IResult>> answer)
    {
        var services = context.RequestServices;
        IResult result;
        try
        {
            result = await answer(services).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Any other failure is answered 500 with no detail (ADR-ARCH-040).
        catch (Exception failure)
#pragma warning restore CA1031
        {
            Failed(services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AssistedPageEndpoint).FullName!), EndpointFailure.ClassOf(failure));
            context.Response.Clear();
            result = Results.StatusCode(StatusCodes.Status500InternalServerError);
        }

        HardenedEndpoint.HardenPage(context.Response);
        await result.ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>The form posted, or null when the body is not one or is too large.</summary>
    private static async Task<Dictionary<string, StringValues>?> ReadFormAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type) || !type.MediaType.Equals(FormType, StringComparison.OrdinalIgnoreCase))
            return null;
        if (await HardenedEndpoint.ReadBodyAsync(request, MaxBody, cancellationToken).ConfigureAwait(false) is not { } body)
            return null;

        try
        {
            return new FormReader(body).ReadForm();
        }
        catch (InvalidDataException)
        {
            // More fields than the reader takes: no form of this page.
            return null;
        }
    }

    /// <summary>The value of a field given once, or null.</summary>
    private static string? Field(Dictionary<string, StringValues> form, string name) =>
        form.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;

    private static CancellationToken HostStopped(IServiceProvider services) =>
        services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped;

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Assisted request page failed, answered 500: {Class}")]
    private static partial void Failed(ILogger logger, string @class);
}
