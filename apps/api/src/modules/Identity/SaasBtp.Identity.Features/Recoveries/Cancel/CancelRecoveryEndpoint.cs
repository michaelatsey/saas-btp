using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SaasBtp.Identity.Features.SignedIn;
using SaasBtp.Identity.Features.SignIn.StopRecovery;

namespace SaasBtp.Identity.Features.Recoveries.Cancel;

/// <summary>
/// <c>DELETE /api/v1/me/recoveries/pending</c>, cancel one's own recovery (TSK-7; contract.md §3.2; #283): 204 once
/// cancelled; 403 signed in with a contact it does not keep; 404 when none is pending; 409 when it took effect first; the
/// answers of every signed-in operation (<see cref="SignedInEndpoint"/>).
/// </summary>
internal static class CancelRecoveryEndpoint
{
    /// <summary>The 403's title (contract.md §3.2).</summary>
    public const string ContactNotKeptTitle = "The recovery must be cancelled with a contact it keeps.";

    /// <summary>The 404's title (contract.md §3.2).</summary>
    public const string NothingToCancelTitle = "There is no recovery to cancel.";

    private const string Operation = "CancelRecovery";

    public static IEndpointRouteBuilder MapCancelRecovery(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        endpoints.MapDelete("/me/recoveries/pending", (Func<HttpContext, Task<IResult>>)CancelAsync)
            .WithName(Operation)
            .WithTags("Recoveries")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesSignedInRefusals();

        return endpoints;
    }

    private static Task<IResult> CancelAsync(HttpContext context) =>
        SignedInEndpoint.AnswerAsync<CancelRecoveryOutcome>(
            context,
            Operation,
            static (services, requestAborted) => services.GetRequiredService<CancelRecoveryHandler>()
                .CancelAsync(requestAborted, services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped),
            Answer);

    private static IResult Answer(CancelRecoveryOutcome outcome) =>
        outcome switch
        {
            CancelRecoveryOutcome.Cancelled => TypedResults.NoContent(),
            CancelRecoveryOutcome.ContactNotKept => Refused(StatusCodes.Status403Forbidden, ContactNotKeptTitle),
            CancelRecoveryOutcome.AlreadyTookEffect => Refused(StatusCodes.Status409Conflict, StopRecoveryEndpoint.AlreadyTookEffectTitle),
            CancelRecoveryOutcome.NothingToCancel => Refused(StatusCodes.Status404NotFound, NothingToCancelTitle),
            _ => throw new InvalidOperationException($"A cancel came to an answer the endpoint does not give: {outcome.GetType().Name}."),
        };

    private static ProblemHttpResult Refused(int status, string title) => TypedResults.Problem(statusCode: status, title: title);
}
