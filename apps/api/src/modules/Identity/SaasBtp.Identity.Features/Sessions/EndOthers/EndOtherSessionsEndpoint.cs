using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.Sessions.EndOthers;

/// <summary>
/// <c>DELETE /api/v1/me/sessions/others</c>, ends every other session of the account
/// (contract.md §3.2; #274): 204, their access tokens refused from their next request and their refresh tokens
/// from now on.
/// </summary>
internal static class EndOtherSessionsEndpoint
{
    private const string Operation = "EndOtherSessions";

    public static IEndpointRouteBuilder MapEndOtherSessions(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        endpoints.MapDelete("/me/sessions/others", (Func<HttpContext, Task<IResult>>)EndAsync)
            .WithName(Operation)
            .WithTags("Sessions")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesSignedInRefusals();

        return endpoints;
    }

    private static Task<IResult> EndAsync(HttpContext context) =>
        SignedInEndpoint.AnswerAsync<EndOtherSessionsHandler, SessionsEnded>(
            context, Operation, static _ => TypedResults.NoContent());
}
