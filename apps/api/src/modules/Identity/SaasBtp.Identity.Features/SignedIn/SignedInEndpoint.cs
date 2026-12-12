using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace SaasBtp.Identity.Features.SignedIn;

/// <summary>
/// The endpoint side of every signed-in operation without a body (contract.md §3.2; #274): it runs the
/// operation's handler and answers a session ended meanwhile 401, as the host answers one ended before, and
/// a failure 500, each with no body (ADR-ARCH-040).
/// </summary>
/// <remarks>
/// <para>
/// None of these endpoints declares who may call it: the host's fallback policy requires a signed-in person
/// of every endpoint that does not declare itself anonymous (ADR-ARCH-057 decision 3).
/// </para>
/// <para>
/// The handler is resolved inside the exception boundary, from the request: the host does not register the
/// module while it generates its OpenAPI document, and a service that cannot be resolved is answered this
/// 500 too. A failure is logged once, by its class. The client's own cancellation is rethrown.
/// </para>
/// </remarks>
internal static partial class SignedInEndpoint
{
    /// <summary>The bare challenge of a 401 (ADR-ARCH-038 decision 4, which ADR-ARCH-057 keeps).</summary>
    private const string Challenge = "Bearer";

    /// <summary>Runs <typeparamref name="THandler"/> and answers its outcome with <paramref name="answer"/>.</summary>
    /// <param name="context">The request.</param>
    /// <param name="operation">The operation's name, for the log.</param>
    /// <param name="answer">The answer to the operation's outcome.</param>
    public static async Task<IResult> AnswerAsync<THandler, TOutcome>(
        HttpContext context, string operation, Func<TOutcome, IResult> answer)
        where THandler : SignedInHandler<TOutcome>
        where TOutcome : class
    {
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SignedInEndpoint).FullName!);

        try
        {
            var handler = context.RequestServices.GetRequiredService<THandler>();
            if (await handler.HandleAsync(context.RequestAborted).ConfigureAwait(false) is { } outcome)
                return answer(outcome);

            SessionEnded(logger, operation, StatusCodes.Status401Unauthorized);
            context.Response.Headers.WWWAuthenticate = Challenge;
            return TypedResults.StatusCode(StatusCodes.Status401Unauthorized);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Any other failure is answered 500 with no detail (ADR-ARCH-040).
        catch (Exception failure)
#pragma warning restore CA1031
        {
            Failed(logger, operation, StatusCodes.Status500InternalServerError, EndpointFailure.ClassOf(failure));
            return TypedResults.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>The two answers every signed-in operation has in the OpenAPI document.</summary>
    public static RouteHandlerBuilder ProducesSignedInRefusals(this RouteHandlerBuilder endpoint) =>
        endpoint
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status500InternalServerError);

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Signed-in operation {Operation} refused, answered {Status}: session ended")]
    private static partial void SessionEnded(ILogger logger, string operation, int status);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Signed-in operation {Operation} failed, answered {Status}: {Class}")]
    private static partial void Failed(ILogger logger, string operation, int status, string @class);
}
