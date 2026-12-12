using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.Sessions.EndCurrent;

/// <summary>
/// <c>DELETE /api/v1/me/sessions/current</c>, signs the caller out
/// (contract.md §3.2; #274): 204, its access tokens refused from their next request and its refresh tokens
/// from now on.
/// </summary>
internal static class EndCurrentSessionEndpoint
{
    private const string Operation = "EndCurrentSession";

    public static IEndpointRouteBuilder MapEndCurrentSession(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        endpoints.MapDelete("/me/sessions/current", (Func<HttpContext, Task<IResult>>)EndAsync)
            .WithName(Operation)
            .WithTags("Sessions")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesSignedInRefusals();

        return endpoints;
    }

    private static Task<IResult> EndAsync(HttpContext context) =>
        SignedInEndpoint.AnswerAsync<EndCurrentSessionHandler, SessionsEnded>(
            context, Operation, static _ => TypedResults.NoContent());
}
