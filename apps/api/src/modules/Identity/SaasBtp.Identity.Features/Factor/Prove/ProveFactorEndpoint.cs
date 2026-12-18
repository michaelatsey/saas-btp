using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Contacts.RemoveContact;
using SaasBtp.Identity.Features.SignedIn;
using SaasBtp.Identity.Features.SignIn.RequestCode;

namespace SaasBtp.Identity.Features.Factor.Prove;

/// <summary>
/// <c>POST /api/v1/me/factor/proofs</c>, prove the stronger factor for one operation (contract.md §3.2; #279): 204, a
/// proof for that operation and its target, held by the session for 5 minutes (ADR-ARCH-048 decision 6); 409 when
/// the account has no factor; 422 naming the fields at fault, or for a wrong code; 403 when the session's attempts
/// are retired, 429 with <c>Retry-After</c> for the contact's or the account's lock (ADR-ARCH-047 decision 3,
/// ADR-ARCH-057 decision 6); 400 for a body it cannot read; the answers of every signed-in operation
/// (<see cref="SignedInEndpoint"/>).
/// </summary>
internal static class ProveFactorEndpoint
{
    /// <summary>The 409's title (contract.md §3.2).</summary>
    public const string NoFactorTitle = "The account has no stronger factor.";

    /// <summary>The 403's title (ADR-ARCH-057 decision 6).</summary>
    public const string RetiredTitle = "Sign in again to use your backup codes.";

    /// <summary>The 422's one message for an operation the contract does not name.</summary>
    public const string OperationMessage = "The operation must be one a proof serves.";

    private const string Operation = "ProveFactor";

    public static IEndpointRouteBuilder MapProveFactor(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        var prove = (Func<HttpContext, Task<IResult>>)ProveAsync;

        endpoints.MapPost("/me/factor/proofs", prove)
            .Accepts<ProveFactorRequest>("application/json")
            .WithName(Operation)
            .WithTags("Factor")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesSignedInRefusals();

        // A request whose content type is not JSON, answered 400 with no body rather than routing's 415.
        endpoints.MapPost("/me/factor/proofs", prove)
            .WithOrder(1)
            .ExcludeFromDescription();

        return endpoints;
    }

    private static Task<IResult> ProveAsync(HttpContext context) =>
        SignedInEndpoint.AnswerAsync<ProveFactorOutcome>(
            context,
            Operation,
            async (services, requestAborted) =>
            {
                var (body, unreadable) = await SignedInEndpoint.ReadBodyAsync<ReceivedProveFactorRequest>(context, requestAborted).ConfigureAwait(false);
                if (body is null)
                    return new ProveFactorOutcome.Unreadable(unreadable);

                return await services.GetRequiredService<ProveFactorHandler>()
                    .ProveAsync(body.Operation, body.Target, body.Code, requestAborted).ConfigureAwait(false);
            },
            outcome => Answer(context, outcome));

    private static IResult Answer(HttpContext context, ProveFactorOutcome outcome) =>
        outcome switch
        {
            ProveFactorOutcome.Proved => TypedResults.NoContent(),
            ProveFactorOutcome.NoFactor => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: NoFactorTitle),
            ProveFactorOutcome.Unusable unusable => Unusable(unusable.Fields),
            ProveFactorOutcome.Wrong => Unusable([ProveFactorHandler.CodeField]),
            ProveFactorOutcome.Retired => TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: RetiredTitle),
            ProveFactorOutcome.Locked locked => RemoveContactEndpoint.Locked(context, locked.RetryAt),
            ProveFactorOutcome.Unreadable => TypedResults.BadRequest(),
            ProveFactorOutcome.RecoveryPending => SignedInEndpoint.RecoveryPending(),
            _ => throw new InvalidOperationException($"A proof came to an answer the endpoint does not give: {outcome.GetType().Name}."),
        };

    private static ProblemHttpResult Unusable(IReadOnlyList<string> fields)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            errors[field] = field switch
            {
                ProveFactorHandler.OperationField => [OperationMessage],
                ProveFactorHandler.TargetField => [RequestSignInCodeEndpoint.ContactMessage],
                _ => [AddContactEndpoint.WrongCodeMessage],
            };
        }

        return TypedResults.Problem(new HttpValidationProblemDetails(errors) { Status = StatusCodes.Status422UnprocessableEntity });
    }
}
