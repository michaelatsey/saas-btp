using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using SaasBtp.Identity.Features.CheckPage;
using SaasBtp.Identity.Features.OperatorConsole.Disputes;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.Recoveries.Assisted;
using SaasBtp.Identity.Features.SignIn.RequestCode;

namespace SaasBtp.Identity.Features.OperatorConsole;

/// <summary>
/// The operator console's endpoints (ADR-ARCH-050 decision 2, ADR-ARCH-074), unversioned and absent from the
/// OpenAPI document (ADR-ARCH-057 decision 9). The sign-in's and the enrolment's pages and posts and the
/// console's script are anonymous (ADR-ARCH-057 decision 3, extended by ADR-ARCH-074); the shell, the
/// assisted request's page and post (contract.md §3.4, #286), the dispute's page, post and read (contract.md §3.4, TSK-8,
/// #288) and the sign-out name the console's policy, and so its cookie scheme alone.
/// </summary>
/// <remarks>
/// <para>
/// Every answer carries <c>Cache-Control: no-store</c>, a content security policy that admits the console's
/// own script only, <c>Referrer-Policy: no-referrer</c> and <c>nosniff</c>. A post whose content type is not
/// JSON is answered 400; a refusal of a sign-in, an enrolment or its options 401, each with no body. Without
/// the <c>Messages</c> settings, whose origin is the passkeys' relying party, every endpoint answers 500 with
/// no body and logs a Warning naming <c>Messages</c>; any other failure answers 500 with no body, logged at
/// Error (ADR-ARCH-040). Each endpoint takes only the <see cref="HttpContext"/> and resolves its services
/// inside that handling, so that a host without the module's persistence answers that 500.
/// </para>
/// <para>
/// The assisted request's code needs a Turnstile token, and a console page loads no other origin: its page opens the
/// host's own check page, which returns the token in the fragment (ADR-ARCH-059 decision 7). The pair of
/// <see cref="ConsoleNames.CheckClient"/> and that page's address is one of <c>CheckPage:ReturnUris</c>; without it the page
/// answers 500 with no body and logs a Warning naming the setting. The post's answers are JSON, the French text the page
/// shows: 202, 422 for a field that cannot be used, 403 for the check, 429 with <c>Retry-After</c>, 500 for a code not sent.
/// </para>
/// <para>
/// A dispute's post answers JSON as well: 201 with the recorded dispute's page as <c>location</c>, 404 when no notice
/// matches, nothing recorded, and 422 for a field that cannot be used. The read of a dispute answers 404 with no body for
/// an id that is not a UUID or names no kept dispute. No dispute operation changes a means or a recovery: the handler
/// writes the dispute record alone (ADR-ARCH-081).
/// </para>
/// </remarks>
internal static partial class ConsoleEndpoint
{
    /// <summary>The largest body read: a credential is a few kilobytes.</summary>
    private const int MaxBody = 64 * 1024;

    public static IEndpointRouteBuilder MapConsole(this IEndpointRouteBuilder endpoints)
    {
        Anonymous(endpoints.MapGet(ConsoleNames.SignIn, context => PageAsync(context, new ConsolePage.SignIn())));
        Anonymous(endpoints.MapGet(ConsoleNames.Enrol, context => PageAsync(context, new ConsolePage.Enrol())));
        Anonymous(endpoints.MapGet(ConsoleNames.Script, ScriptAsync));
        Anonymous(endpoints.MapPost(ConsoleNames.SignInOptions, SignInOptionsAsync));
        Anonymous(endpoints.MapPost(ConsoleNames.SignIn, SignInAsync));
        Anonymous(endpoints.MapPost(ConsoleNames.EnrolOptions, EnrolOptionsAsync));
        Anonymous(endpoints.MapPost(ConsoleNames.Enrol, EnrolAsync));
        endpoints.MapGet(ConsoleNames.Shell, ShellAsync).RequireAuthorization(ConsoleNames.Policy).ExcludeFromDescription();
        endpoints.MapGet(ConsoleNames.Assisted, AssistedPageAsync).RequireAuthorization(ConsoleNames.Policy).ExcludeFromDescription();
        endpoints.MapPost(ConsoleNames.Assisted, AssistedAsync).RequireAuthorization(ConsoleNames.Policy).ExcludeFromDescription();
        endpoints.MapGet(ConsoleNames.Disputes, context => PageAsync(context, new ConsolePage.Dispute())).RequireAuthorization(ConsoleNames.Policy).ExcludeFromDescription();
        endpoints.MapPost(ConsoleNames.Disputes, DisputeAsync).RequireAuthorization(ConsoleNames.Policy).ExcludeFromDescription();
        endpoints.MapGet(ConsoleNames.Disputes + "/{dispute}", DisputeReadAsync).RequireAuthorization(ConsoleNames.Policy).ExcludeFromDescription();
        endpoints.MapPost(ConsoleNames.SignOut, SignOutAsync).RequireAuthorization(ConsoleNames.Policy).ExcludeFromDescription();
        return endpoints;
    }

    private static void Anonymous(IEndpointConventionBuilder endpoint) =>
        endpoint.AllowAnonymous().ExcludeFromDescription();

    private static Task PageAsync(HttpContext context, ConsolePage page) =>
        AnswerAsync(context, (services, _) => RenderAsync(services, page));

    private static async Task<IResult> RenderAsync(IServiceProvider services, ConsolePage page) =>
        Results.Content(
            await services.GetRequiredService<IConsolePageRenderer>().RenderAsync(page).ConfigureAwait(false), "text/html; charset=utf-8", Encoding.UTF8);

    private static Task AssistedPageAsync(HttpContext context) =>
        AnswerAsync(context, (services, _) =>
        {
            var returnUri = services.GetRequiredService<IMessageSettingsSource>().Settings!.IdentityOrigin + ConsoleNames.Assisted;
            if (services.GetRequiredService<ICheckReturnUris>().Read() is { } configured
                && configured.Accepted.Contains(new CheckReturnUri(ConsoleNames.CheckClient, returnUri)))
            {
                var check = $"{CheckPageEndpoint.Path}?client_id={ConsoleNames.CheckClient}&return_uri={Uri.EscapeDataString(returnUri)}";
                return RenderAsync(services, new ConsolePage.Assisted(check));
            }

            CheckUnconfigured(LoggerOf(services), CheckReturnUris.Setting, ConsoleNames.CheckClient);
            return Task.FromResult(Results.StatusCode(StatusCodes.Status500InternalServerError));
        });

    private static Task AssistedAsync(HttpContext context) =>
        PostAsync(context, async (services, body, aborted) =>
        {
            if (ReadEntry(body) is not { } entry)
                return Results.BadRequest();

            var answer = await services.GetRequiredService<RequestAssistedRecoveryHandler>().RequestAsync(
                entry,
                ConsolePrincipal.Account(context.User),
                context.Connection.RemoteIpAddress,
                services.GetRequiredService<IMessageSettingsSource>().Settings!,
                aborted,
                services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped).ConfigureAwait(false);
            if (answer is RequestAssistedRecoveryAnswer.TooManyRequests { RetryAt: var retryAt })
            {
                var seconds = RetryAfter.Seconds(services.GetRequiredService<TimeProvider>().GetUtcNow(), retryAt);
                context.Response.Headers.RetryAfter = HeaderUtilities.FormatNonNegativeInt64(seconds);
            }

            return Results.Json(new AssistedAnswerBody(ConsolePageTexts.Of(answer)), contentType: "application/json", statusCode: StatusOf(answer));
        });

    private static Task DisputeAsync(HttpContext context) =>
        PostAsync(context, async (services, body, aborted) =>
        {
            if (Read<DisputeEntryText>(body) is not { } entry)
                return Results.BadRequest();

            var answer = await services.GetRequiredService<RecordDisputeHandler>().RecordAsync(
                entry, ConsolePrincipal.Account(context.User), aborted).ConfigureAwait(false);
            return answer switch
            {
                RecordDisputeAnswer.Recorded recorded => Results.Json(
                    new DisputeAnswerBody(ConsolePageTexts.Of(answer), $"{ConsoleNames.Disputes}/{recorded.Dispute:D}"),
                    contentType: "application/json",
                    statusCode: StatusCodes.Status201Created),
                RecordDisputeAnswer.NoNoticeMatches => Results.Json(
                    new DisputeAnswerBody(ConsolePageTexts.Of(answer), null), contentType: "application/json", statusCode: StatusCodes.Status404NotFound),
                _ => Results.Json(
                    new DisputeAnswerBody(ConsolePageTexts.Of(answer), null), contentType: "application/json", statusCode: StatusCodes.Status422UnprocessableEntity),
            };
        });

    private static Task DisputeReadAsync(HttpContext context) =>
        AnswerAsync(context, async (services, aborted) =>
        {
            if (!Guid.TryParseExact(context.Request.RouteValues["dispute"] as string, "D", out var dispute)
                || await services.GetRequiredService<IDisputeStore>().ReadAsync(dispute, aborted).ConfigureAwait(false) is not { } view)
            {
                return Results.NotFound();
            }

            return await RenderAsync(services, new ConsolePage.DisputeRead(view)).ConfigureAwait(false);
        });

    private static AssistedEntry? ReadEntry(string body) => Read<AssistedEntry>(body);

    private static T? Read<T>(string body)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(body, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int StatusOf(RequestAssistedRecoveryAnswer answer) => answer switch
    {
        RequestAssistedRecoveryAnswer.Recorded => StatusCodes.Status202Accepted,
        RequestAssistedRecoveryAnswer.CheckFailed => StatusCodes.Status403Forbidden,
        RequestAssistedRecoveryAnswer.TooManyRequests => StatusCodes.Status429TooManyRequests,
        RequestAssistedRecoveryAnswer.NotSent => StatusCodes.Status500InternalServerError,
        _ => StatusCodes.Status422UnprocessableEntity,
    };

    private static Task ShellAsync(HttpContext context) =>
        PageAsync(context, new ConsolePage.Shell(ConsolePrincipal.DisplayName(context.User)));

    private static Task ScriptAsync(HttpContext context) =>
        AnswerAsync(context, (_, _) => Task.FromResult(Results.Bytes(ConsoleScript.Bytes, "text/javascript; charset=utf-8")));

    private static Task SignInOptionsAsync(HttpContext context) =>
        PostAsync(context, async (handler, _, aborted) =>
            Results.Content(await handler.SignInOptionsAsync(aborted).ConfigureAwait(false), "application/json; charset=utf-8", Encoding.UTF8));

    private static Task SignInAsync(HttpContext context) =>
        PostAsync(context, async (handler, body, aborted) =>
            await handler.SignInAsync(body, aborted).ConfigureAwait(false) ? Results.NoContent() : Results.Unauthorized());

    private static Task SignOutAsync(HttpContext context) =>
        PostAsync(context, async (handler, _, _) =>
        {
            await handler.SignOutAsync().ConfigureAwait(false);
            return Results.NoContent();
        });

    private static Task EnrolOptionsAsync(HttpContext context) =>
        PostAsync(context, async (handler, body, aborted) =>
            await handler.EnrolOptionsAsync(body, aborted).ConfigureAwait(false) is { } options
                ? Results.Content(options, "application/json; charset=utf-8", Encoding.UTF8)
                : Results.Unauthorized());

    private static Task EnrolAsync(HttpContext context) =>
        PostAsync(context, async (handler, body, aborted) =>
            await handler.EnrolAsync(body, aborted).ConfigureAwait(false) ? Results.NoContent() : Results.Unauthorized());

    /// <summary>A JSON post: 400 with no body for another content type or a body over <see cref="MaxBody"/>.</summary>
    private static Task PostAsync(HttpContext context, Func<ConsoleHandler, string, CancellationToken, Task<IResult>> operation) =>
        PostAsync(context, (IServiceProvider services, string body, CancellationToken aborted) =>
            operation(services.GetRequiredService<ConsoleHandler>(), body, aborted));

    /// <inheritdoc cref="PostAsync(HttpContext, Func{ConsoleHandler, string, CancellationToken, Task{IResult}})"/>
    private static Task PostAsync(HttpContext context, Func<IServiceProvider, string, CancellationToken, Task<IResult>> operation) =>
        AnswerAsync(context, async (services, aborted) =>
        {
            if (!context.Request.HasJsonContentType())
                return Results.BadRequest();
            var body = await HardenedEndpoint.ReadBodyAsync(context.Request, MaxBody, aborted).ConfigureAwait(false);
            if (body is null)
                return Results.BadRequest();
            return await operation(services, body, aborted).ConfigureAwait(false);
        });

    private static async Task AnswerAsync(HttpContext context, Func<IServiceProvider, CancellationToken, Task<IResult>> operation)
    {
        var services = context.RequestServices;
        var logger = LoggerOf(services);
        var aborted = context.RequestAborted;
        IResult result;
        try
        {
            if (services.GetRequiredService<IMessageSettingsSource>().Settings is null)
            {
                Unconfigured(logger);
                result = Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
            else
            {
                result = await operation(services, aborted).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (aborted.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Any other failure is answered 500 with no detail (ADR-ARCH-040).
        catch (Exception failure)
#pragma warning restore CA1031
        {
            Failed(logger, EndpointFailure.ClassOf(failure));
            // Nothing prepared before the failure is sent: no cookie of a sign-in that did not commit.
            context.Response.Clear();
            result = Results.StatusCode(StatusCodes.Status500InternalServerError);
        }

        HardenedEndpoint.Harden(context.Response);
        await result.ExecuteAsync(context).ConfigureAwait(false);
    }

    private static ILogger LoggerOf(IServiceProvider services) =>
        services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ConsoleEndpoint).FullName!);

    /// <summary>The answer to a dispute's post.</summary>
    /// <param name="Text">The text the page shows, in French.</param>
    /// <param name="Location">The recorded dispute's page, when it was recorded.</param>
    internal sealed record DisputeAnswerBody(string Text, string? Location);

    /// <summary>The answer to an assisted request.</summary>
    /// <param name="Text">The text the page shows, in French.</param>
    internal sealed record AssistedAnswerBody(string Text);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Operator console answered 500: the setting {Setting} has no entry of the client {Client} for the assisted request's page, or is not valid")]
    private static partial void CheckUnconfigured(ILogger logger, string setting, string client);

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Operator console answered 500: the Messages settings, whose origin is the passkeys' relying party, are not set")]
    private static partial void Unconfigured(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Operator console failed, answered 500: {Class}")]
    private static partial void Failed(ILogger logger, string @class);
}
