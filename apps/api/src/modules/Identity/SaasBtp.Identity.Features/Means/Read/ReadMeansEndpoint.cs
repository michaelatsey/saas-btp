using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.Means.Read;

/// <summary>
/// <c>GET /api/v1/me/means</c>, the caller's means (contract.md §3.2; #274, #278): 200 with the contacts of
/// their account, and of no other, and its stronger factor's remaining codes.
/// </summary>
internal static class ReadMeansEndpoint
{
    private const string Operation = "ReadMeans";

    public static IEndpointRouteBuilder MapReadMeans(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        endpoints.MapGet("/me/means", (Func<HttpContext, Task<IResult>>)ReadAsync)
            .WithName(Operation)
            .WithTags("Means")
            .Produces<MeansResponse>(StatusCodes.Status200OK)
            .ProducesSignedInRefusals();

        return endpoints;
    }

    private static Task<IResult> ReadAsync(HttpContext context) =>
        SignedInEndpoint.AnswerAsync<ReadMeansHandler, AccountMeans>(
            context, Operation, static means => TypedResults.Ok(MeansResponse.Of(means)));
}
