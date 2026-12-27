using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignedIn;
using SaasBtp.Identity.Features.SignIn.RequestCode;

namespace SaasBtp.Identity.Features.StopPage;

/// <summary>
/// The stop page's endpoints (contract.md §3.3; ADR-ARCH-049 decisions 3 and 4, ADR-ARCH-057 decisions 3 and 10,
/// ADR-ARCH-080; #284): the page, its script and its three posts, anonymous, unversioned and absent from the OpenAPI
/// document.
/// </summary>
/// <remarks>
/// <para>
/// The notice's secret comes only in the body of a post, JSON of at most <see cref="MaxBody"/> bytes; a body that cannot
/// be read, or that does not give exactly one code to <c>POST /stop</c>, is 400 with no body. Every other answer is JSON:
/// its outcome, the French text the page shows and, for a pending recovery, whether a factor code stops it. 200, but 422
/// for a wrong code, 410 for an expired one, 429 with <c>Retry-After</c> for the code's interval and the factor's wait,
/// 409 for a recovery that has taken effect and 404 for nothing to stop where an act was asked, 500 for a code not sent.
/// </para>
/// <para>
/// A failure is answered 500 with no body and logged by its class; without the <c>Messages</c> settings, which the texts
/// and the codes need, every endpoint answers so and logs a Warning naming them. Nothing of a body is ever logged. The
/// services are resolved inside that handling. The two posts that act run on the host's stop once the body is read.
/// </para>
/// </remarks>
internal static partial class StopPageEndpoint
{
    /// <summary>The page's path, and the stop's post.</summary>
    public const string Path = "/stop";

    /// <summary>The largest body read: a secret and a code.</summary>
    internal const int MaxBody = 4 * 1024;

    private const string PageOperation = "page";

    public static IEndpointRouteBuilder MapStop(this IEndpointRouteBuilder endpoints)
    {
        Anonymous(endpoints.MapGet(Path, PageAsync));
        Anonymous(endpoints.MapGet(StopPageScript.Path, ScriptAsync));
        Anonymous(endpoints.MapPost("/stop/notice", NoticeAsync));
        Anonymous(endpoints.MapPost("/stop/code", CodeAsync));
        Anonymous(endpoints.MapPost(Path, StopAsync));
        return endpoints;
    }

    private static void Anonymous(IEndpointConventionBuilder endpoint) => endpoint.AllowAnonymous().ExcludeFromDescription();

    private static Task PageAsync(HttpContext context) =>
        AnswerAsync(context, PageOperation, async (services, _, _) =>
            Results.Content(await services.GetRequiredService<IStopPageRenderer>().RenderAsync().ConfigureAwait(false), "text/html; charset=utf-8", Encoding.UTF8));

    private static Task ScriptAsync(HttpContext context) =>
        AnswerAsync(context, "script", (_, _, _) => Task.FromResult(Results.Bytes(StopPageScript.Bytes, "text/javascript; charset=utf-8")));

    private static Task NoticeAsync(HttpContext context) =>
        PostAsync<SecretBody>(context, "notice", acts: false, _ => true, (services, body, _) =>
            services.GetRequiredService<StopNotices>().ReadAsync(body.Secret, context.RequestAborted));

    private static Task CodeAsync(HttpContext context) =>
        PostAsync<SecretBody>(context, "code", acts: true, _ => true, (services, body, stopped) =>
            services.GetRequiredService<RequestStopCodeHandler>().RequestAsync(body.Secret, stopped));

    private static Task StopAsync(HttpContext context) =>
        PostAsync<StopBody>(context, "stop", acts: true, body => body.Code is null != body.FactorCode is null, (services, body, stopped) =>
        {
            var handler = services.GetRequiredService<StopFromNoticeHandler>();
            return body.Code is { } code
                ? handler.WithStopCodeAsync(body.Secret, code, stopped)
                : handler.WithFactorCodeAsync(body.Secret, body.FactorCode!, stopped);
        });

    /// <summary>A JSON post. <paramref name="acts"/> tells one that sends or stops from one that only reads.</summary>
    private static Task PostAsync<TBody>(
        HttpContext context,
        string operation,
        bool acts,
        Func<TBody, bool> isWhole,
        Func<IServiceProvider, TBody, CancellationToken, Task<StopPageAnswer>> post)
        where TBody : class =>
        AnswerAsync(context, operation, async (services, settings, logger) =>
        {
            // The server's own limit: a longer body is refused by it, with a length or chunked, as one that cannot be read.
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                size.MaxRequestBodySize = MaxBody;
            var (body, unreadable) = await SignedInEndpoint.ReadBodyAsync<TBody>(context, context.RequestAborted).ConfigureAwait(false);
            if (body is null || !isWhole(body))
            {
                Answered(logger, operation, StatusCodes.Status400BadRequest, body is null ? unreadable : "body not whole");
                return Results.BadRequest();
            }

            var answer = await post(services, body, services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped).ConfigureAwait(false);
            var status = StatusOf(answer, acts);
            Answered(logger, operation, status, answer.GetType().Name);
            if (RetryAtOf(answer) is { } retryAt)
            {
                var seconds = RetryAfter.Seconds(services.GetRequiredService<TimeProvider>().GetUtcNow(), retryAt);
                context.Response.Headers.RetryAfter = HeaderUtilities.FormatNonNegativeInt64(seconds);
            }

            return Results.Json(
                new AnswerBody(
                    OutcomeOf(answer),
                    StopPageTexts.HeadingOf(answer),
                    StopPageTexts.Of(answer, settings),
                    answer is StopPageAnswer.Pending { AcceptsFactorCode: true }),
                statusCode: status);
        });

    private static async Task AnswerAsync(
        HttpContext context, string operation, Func<IServiceProvider, MessageSettings, ILogger, Task<IResult>> answer)
    {
        var services = context.RequestServices;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(StopPageEndpoint).FullName!);
        IResult result;
        try
        {
            if (services.GetRequiredService<IMessageSettingsSource>().Settings is { } settings)
            {
                result = await answer(services, settings, logger).ConfigureAwait(false);
            }
            else
            {
                Unconfigured(logger, operation);
                result = Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Any other failure is answered 500 with no detail (ADR-ARCH-040).
        catch (Exception failure)
#pragma warning restore CA1031
        {
            Failed(logger, operation, EndpointFailure.ClassOf(failure));
            context.Response.Clear();
            result = Results.StatusCode(StatusCodes.Status500InternalServerError);
        }

        // The page alone loads the stylesheet and the icon (ADR-ARCH-091).
        if (operation == PageOperation)
            HardenedEndpoint.HardenPage(context.Response);
        else
            HardenedEndpoint.Harden(context.Response);
        await result.ExecuteAsync(context).ConfigureAwait(false);
    }

    private static int StatusOf(StopPageAnswer answer, bool acts) => answer switch
    {
        StopPageAnswer.TookEffect when acts => StatusCodes.Status409Conflict,
        StopPageAnswer.NothingToStop when acts => StatusCodes.Status404NotFound,
        StopPageAnswer.WrongCode => StatusCodes.Status422UnprocessableEntity,
        StopPageAnswer.ExpiredCode => StatusCodes.Status410Gone,
        StopPageAnswer.TooSoon or StopPageAnswer.FactorWaits => StatusCodes.Status429TooManyRequests,
        StopPageAnswer.CodeNotSent => StatusCodes.Status500InternalServerError,
        _ => StatusCodes.Status200OK,
    };

    private static DateTimeOffset? RetryAtOf(StopPageAnswer answer) => answer switch
    {
        StopPageAnswer.TooSoon wait => wait.RetryAt,
        StopPageAnswer.FactorWaits wait => wait.RetryAt,
        _ => null,
    };

    /// <summary>The outcome's name in the answer, which the page's script reads.</summary>
    internal static string OutcomeOf(StopPageAnswer answer) => answer switch
    {
        StopPageAnswer.Pending => "pending",
        StopPageAnswer.TookEffect => "took_effect",
        StopPageAnswer.NothingToStop => "nothing_to_stop",
        StopPageAnswer.CodeSent => "code_sent",
        StopPageAnswer.CodeNotSent => "code_not_sent",
        StopPageAnswer.TooSoon => "too_soon",
        StopPageAnswer.Stopped => "stopped",
        StopPageAnswer.WrongCode => "wrong_code",
        StopPageAnswer.ExpiredCode => "expired_code",
        StopPageAnswer.FactorWaits => "factor_waits",
        _ => throw new ArgumentOutOfRangeException(nameof(answer), answer.GetType().Name, "An answer the page has no name for."),
    };

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Stop page {Operation} answered {Status}: {Class}")]
    private static partial void Answered(ILogger logger, string operation, int status, string @class);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Stop page {Operation} answered 500: the Messages settings are not set")]
    private static partial void Unconfigured(ILogger logger, string operation);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "Stop page {Operation} failed, answered 500: {Class}")]
    private static partial void Failed(ILogger logger, string operation, string @class);

    /// <summary>The body of <c>POST /stop/notice</c> and <c>POST /stop/code</c>.</summary>
    /// <param name="Secret">The secret of the notice's link.</param>
    internal sealed record SecretBody(string? Secret)
    {
        /// <summary>Never the secret.</summary>
        public override string ToString() => nameof(SecretBody);
    }

    /// <summary>The body of <c>POST /stop</c>: exactly one of the two codes.</summary>
    /// <param name="Secret">The secret of the notice's link.</param>
    /// <param name="Code">The stop code.</param>
    /// <param name="FactorCode">A code of the stronger factor.</param>
    internal sealed record StopBody(string? Secret, string? Code, string? FactorCode)
    {
        /// <summary>Never the secret nor a code.</summary>
        public override string ToString() => nameof(StopBody);
    }

    /// <summary>The answer to a post.</summary>
    /// <param name="Outcome">What the post came to.</param>
    /// <param name="Heading">The heading the page takes, or null for its own.</param>
    /// <param name="Text">The text the page shows, in French.</param>
    /// <param name="AcceptsFactorCode">Whether a code of the stronger factor stops this recovery.</param>
    internal sealed record AnswerBody(string Outcome, string? Heading, string Text, bool AcceptsFactorCode);
}
