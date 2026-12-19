using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Features.Contacts.RemoveContact;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.SignIn.StopRecovery;

/// <summary>
/// <c>POST /api/v1/sign-in/stops</c>, stop the recovery that suspends a contact (TSK-7; contract.md §3.1; #283): anonymous
/// (ADR-ARCH-057 decision 3), called by the sign-in pages once a correct code came to the suspension. 204 once stopped; 409
/// when it took effect first or nothing suspends the contact; 422, 410 and 429 for the code as at sign-in, the same for
/// every contact; 400 for a body it cannot read, 500 for any other failure, each with no body (ADR-ARCH-040).
/// </summary>
/// <remarks>
/// Its boundary is <c>RequestSignInCodeEndpoint</c>'s: the handler is resolved inside it, so that a host without the
/// module's persistence answers this 500 too. The client's own cancellation is rethrown: its unit of work is rolled back,
/// and once it has committed only the host's stop ends the notices' send.
/// </remarks>
internal static partial class StopRecoveryEndpoint
{
    /// <summary>The 409's title for a recovery that took effect first (contract.md §3.1), the cancel's too.</summary>
    public const string AlreadyTookEffectTitle = "The recovery has already taken effect.";

    /// <summary>The 409's title when no pending recovery suspends the contact (contract.md §3.1).</summary>
    public const string NothingToStopTitle = "There is no recovery to stop.";

    public static IEndpointRouteBuilder MapStopRecoveryAtSignIn(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        var stop = (Func<HttpContext, Task<IResult>>)StopAsync;

        endpoints.MapPost("/sign-in/stops", stop)
            .Accepts<StopRecoveryRequest>("application/json")
            .WithName("StopRecoveryAtSignIn")
            .WithTags("SignIn")
            .AllowAnonymous()
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .Produces(StatusCodes.Status500InternalServerError);

        // A request whose content type is not JSON, answered 400 with no body rather than routing's 415.
        endpoints.MapPost("/sign-in/stops", stop)
            .WithOrder(1)
            .AllowAnonymous()
            .ExcludeFromDescription();

        return endpoints;
    }

    private static async Task<IResult> StopAsync(HttpContext context)
    {
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(StopRecoveryEndpoint).FullName!);
        var requestAborted = context.RequestAborted;

        try
        {
            var (body, unreadable) = await SignedInEndpoint.ReadBodyAsync<ReceivedStopRecoveryRequest>(context, requestAborted).ConfigureAwait(false);
            if (body is null)
            {
                Unreadable(logger, StatusCodes.Status400BadRequest, unreadable);
                return TypedResults.BadRequest();
            }

            var hostStopped = context.RequestServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped;
            var outcome = await context.RequestServices.GetRequiredService<StopRecoveryHandler>()
                .StopAsync(body.Contact, body.Code, requestAborted, hostStopped).ConfigureAwait(false);
            return Answer(context, outcome);
        }
        catch (OperationCanceledException) when (requestAborted.IsCancellationRequested)
        {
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

    private static IResult Answer(HttpContext context, StopRecoveryOutcome outcome) =>
        outcome switch
        {
            StopRecoveryOutcome.Stopped => TypedResults.NoContent(),
            StopRecoveryOutcome.AlreadyTookEffect => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: AlreadyTookEffectTitle),
            StopRecoveryOutcome.NothingToStop => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: NothingToStopTitle),
            StopRecoveryOutcome.Unusable unusable => RemoveContactEndpoint.Unusable(
                unusable.Contact ? ["contact"] : [], unusable.Code ? ["code"] : []),
            StopRecoveryOutcome.Wrong => RemoveContactEndpoint.Wrong("code"),
            StopRecoveryOutcome.Expired => RemoveContactEndpoint.Expired(),
            StopRecoveryOutcome.Locked locked => RemoveContactEndpoint.Locked(context, locked.RetryAt),
            _ => throw new InvalidOperationException($"A stop came to an answer the endpoint does not give: {outcome.GetType().Name}."),
        };

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Stop at sign-in refused, answered {Status}: {Class}")]
    private static partial void Unreadable(ILogger logger, int status, string @class);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Stop at sign-in failed, answered {Status}: {Class}")]
    private static partial void Failed(ILogger logger, int status, string @class);
}
