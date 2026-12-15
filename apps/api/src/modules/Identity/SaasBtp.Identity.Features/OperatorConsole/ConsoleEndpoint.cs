using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.OperatorConsole;

/// <summary>
/// The operator console's endpoints (ADR-ARCH-050 decision 2, ADR-ARCH-074), unversioned and absent from the
/// OpenAPI document (ADR-ARCH-057 decision 9). The sign-in's and the enrolment's pages and posts and the
/// console's script are anonymous (ADR-ARCH-057 decision 3, extended by ADR-ARCH-074); the shell and the
/// sign-out name the console's policy, and so its cookie scheme alone.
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
/// </remarks>
internal static partial class ConsoleEndpoint
{
    private const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; connect-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";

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
        endpoints.MapPost(ConsoleNames.SignOut, SignOutAsync).RequireAuthorization(ConsoleNames.Policy).ExcludeFromDescription();
        return endpoints;
    }

    private static void Anonymous(IEndpointConventionBuilder endpoint) =>
        endpoint.AllowAnonymous().ExcludeFromDescription();

    private static Task PageAsync(HttpContext context, ConsolePage page) =>
        AnswerAsync(context, async (services, _) =>
        {
            var html = await services.GetRequiredService<IConsolePageRenderer>().RenderAsync(page).ConfigureAwait(false);
            return Results.Content(html, "text/html; charset=utf-8", Encoding.UTF8);
        });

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
        AnswerAsync(context, async (services, aborted) =>
        {
            if (!context.Request.HasJsonContentType())
                return Results.BadRequest();
            var body = await ReadBodyAsync(context.Request, aborted).ConfigureAwait(false);
            if (body is null)
                return Results.BadRequest();
            return await operation(services.GetRequiredService<ConsoleHandler>(), body, aborted).ConfigureAwait(false);
        });

    private static async Task AnswerAsync(HttpContext context, Func<IServiceProvider, CancellationToken, Task<IResult>> operation)
    {
        var services = context.RequestServices;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ConsoleEndpoint).FullName!);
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

        Harden(context.Response);
        await result.ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// The headers every console answer carries (ADR-ARCH-074 decision 7), its refusals by the console's cookie
    /// schemes before an endpoint runs included.
    /// </summary>
    internal static void Harden(HttpResponse response)
    {
        var headers = response.Headers;
        headers.CacheControl = "no-store";
        headers.ContentSecurityPolicy = ContentSecurityPolicy;
        headers["Referrer-Policy"] = "no-referrer";
        headers.XContentTypeOptions = "nosniff";
    }

    /// <summary>The body as text, or null past <see cref="MaxBody"/> bytes.</summary>
    private static async Task<string?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength > MaxBody)
            return null;
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxBody)
                return null;
            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Operator console answered 500: the Messages settings, whose origin is the passkeys' relying party, are not set")]
    private static partial void Unconfigured(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Operator console failed, answered 500: {Class}")]
    private static partial void Failed(ILogger logger, string @class);
}
