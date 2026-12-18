using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Features.SignedIn;
using SaasBtp.Identity.Features.SignIn.RequestCode;

namespace SaasBtp.Identity.Features.Contacts.RequestCode;

/// <summary>
/// <c>POST /api/v1/me/codes</c>, ask, signed in, for a code for a contact (contract.md §3.2; #276): 202 with no
/// body; 422 for a contact that is neither a mobile number of the destination list nor an e-mail address; 403
/// for a contact the account does not hold without a token Turnstile passes and the host accepts now; 429 with
/// <c>Retry-After</c> for a limit; 400 for a body it cannot read; 401 with the bare challenge for a session
/// ended meanwhile, and 500 with no body for any other failure (ADR-ARCH-040; ADR-ARCH-057 decision 6).
/// </summary>
/// <remarks>
/// <para>
/// It does not go through <see cref="SignedInEndpoint.AnswerAsync{THandler, TOutcome}"/>, whose one unit of
/// work runs on the request's cancellation: its recording, send and withdrawal run on the host's stop (F7 of
/// #270), and only the request's own phase (the body, the contact, the check, Siteverify) rethrows the client's
/// cancellation. It keeps that entry's answers: 401 bare, 500 with no body, its handler resolved inside the
/// boundary from <see cref="HttpContext.RequestServices"/>.
/// </para>
/// </remarks>
internal static partial class RequestContactCodeEndpoint
{
    private const string Operation = "RequestContactCode";

    public static IEndpointRouteBuilder MapRequestContactCode(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        var request = (Func<HttpContext, Task<IResult>>)RequestAsync;

        endpoints.MapPost("/me/codes", request)
            .Accepts<RequestContactCodeRequest>("application/json")
            .WithName(Operation)
            .WithTags("Contacts")
            .Produces(StatusCodes.Status202Accepted)
            .Produces(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesSignedInRefusals();

        // A request whose content type is not JSON, answered 400 with no body rather than routing's 415.
        endpoints.MapPost("/me/codes", request)
            .WithOrder(1)
            .ExcludeFromDescription();

        return endpoints;
    }

    /// <summary>The endpoint's delegate.</summary>
    internal static async Task<IResult> RequestAsync(HttpContext context)
    {
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(RequestContactCodeEndpoint).FullName!);
        var requestAborted = context.RequestAborted;
        var clientPhase = true;

        try
        {
            var (body, unreadable) = await SignedInEndpoint.ReadBodyAsync<ReceivedRequestContactCodeRequest>(context, requestAborted).ConfigureAwait(false);
            if (body is null)
            {
                Unreadable(logger, StatusCodes.Status400BadRequest, unreadable);
                return TypedResults.BadRequest();
            }

            var handler = context.RequestServices.GetRequiredService<RequestContactCodeHandler>();
            var hostStopped = context.RequestServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped;

            var acceptance = await handler.AcceptAsync(
                body.Contact, body.TurnstileToken, context.Connection.RemoteIpAddress, requestAborted).ConfigureAwait(false);
            if (acceptance is ContactCodeAcceptance.Answered answered)
                return Answer(context, logger, answered.Answer);

            clientPhase = false;
            var answer = await handler.IssueAsync((ContactCodeAcceptance.Accepted)acceptance, hostStopped).ConfigureAwait(false);
            return Answer(context, logger, answer);
        }
        catch (OperationCanceledException) when (clientPhase && requestAborted.IsCancellationRequested)
        {
            // The client went away before anything was taken for it: there is no one to answer.
            throw;
        }
#pragma warning disable CA1031 // Any other failure is answered 500 with no detail (ADR-ARCH-040).
        catch (Exception failure)
#pragma warning restore CA1031
        {
            Failed(logger, StatusCodes.Status500InternalServerError, EndpointFailure.ClassOf(failure));
            return TypedResults.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    private static IResult Answer(HttpContext context, ILogger logger, ContactCodeAnswer answer)
    {
        switch (answer)
        {
            case ContactCodeAnswer.Sent:
                return TypedResults.Accepted((string?)null);

            case ContactCodeAnswer.ContactNotUsable:
                return TypedResults.Problem(new HttpValidationProblemDetails(
                    new Dictionary<string, string[]>(StringComparer.Ordinal) { ["contact"] = [RequestSignInCodeEndpoint.ContactMessage] })
                {
                    Status = StatusCodes.Status422UnprocessableEntity,
                });

            case ContactCodeAnswer.CheckFailed:
                return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: RequestSignInCodeEndpoint.CheckFailedTitle);

            case ContactCodeAnswer.TooManyAttempts tooMany:
                context.Response.Headers.RetryAfter = tooMany.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
                return TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: RequestSignInCodeEndpoint.TooManyAttemptsTitle);

            case ContactCodeAnswer.NotSent:
                return TypedResults.StatusCode(StatusCodes.Status500InternalServerError);

            case ContactCodeAnswer.SessionEnded:
                SessionEnded(logger, StatusCodes.Status401Unauthorized);
                context.Response.Headers.WWWAuthenticate = "Bearer";
                return TypedResults.StatusCode(StatusCodes.Status401Unauthorized);

            case ContactCodeAnswer.RecoveryPending:
                return SignedInEndpoint.RecoveryPending();

            default:
                throw new InvalidOperationException($"A code request came to an answer the endpoint does not give: {answer.GetType().Name}.");
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Signed-in code request refused, answered {Status}: {Class}")]
    private static partial void Unreadable(ILogger logger, int status, string @class);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Signed-in code request failed, answered {Status}: {Class}")]
    private static partial void Failed(ILogger logger, int status, string @class);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Signed-in code request refused, answered {Status}: session ended")]
    private static partial void SessionEnded(ILogger logger, int status);
}
