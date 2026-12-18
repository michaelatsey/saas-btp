using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Contacts.RemoveContact;
using SaasBtp.Identity.Features.SignedIn;
using SaasBtp.Identity.Features.SignIn.RequestCode;

namespace SaasBtp.Identity.Features.Recoveries.Request;

/// <summary>
/// <c>POST /api/v1/me/recoveries</c>, ask for a self-service recovery (contract.md §3.2; #281): 202 with when it is
/// due; 409 while one is pending, for a recovery that would leave no contact or a new contact that cannot be used;
/// 403 asked with a contact it does not keep, or without the factor proof it needs; 422, 410 and 429 for the new
/// contact's code as at sign-in, 429 too within the requesting contact's wait; 422 for means the account does not
/// hold; 400 for a body it cannot read; the answers of every signed-in operation (<see cref="SignedInEndpoint"/>).
/// </summary>
/// <remarks>
/// How to stop the pending recovery is contract.md §7's screen text, which the applications show on the 409: no
/// field ADR-ARCH-040 does not name is used (ADR-ARCH-057 decision 6).
/// </remarks>
internal static class RequestRecoveryEndpoint
{
    /// <summary>The 409's title when no contact would remain (contract.md §3.2).</summary>
    public const string LeavesNoContactTitle = "The recovery would leave no contact.";

    /// <summary>The 403's title when the sign-in contact is not kept (contract.md §3.2).</summary>
    public const string ContactNotKeptTitle = "The recovery must be asked with a contact it keeps.";

    /// <summary>The 409's title for a new contact that cannot be used (contract.md §3.2).</summary>
    public const string NewContactTitle = "The new contact cannot be used.";

    /// <summary>The 422's one message for <c>removes</c> (ADR-ARCH-040 decision 4).</summary>
    public const string RemovesMessage = "The recovery must remove contacts of the account or its stronger factor.";

    private const string Operation = "RequestRecovery";

    public static IEndpointRouteBuilder MapRequestRecovery(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        var request = (Func<HttpContext, Task<IResult>>)RequestAsync;

        endpoints.MapPost("/me/recoveries", request)
            .Accepts<RequestRecoveryRequest>("application/json")
            .WithName(Operation)
            .WithTags("Recoveries")
            .Produces<RecoveryRequestedResponse>(StatusCodes.Status202Accepted)
            .Produces(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesSignedInRefusals();

        // A request whose content type is not JSON, answered 400 with no body rather than routing's 415.
        endpoints.MapPost("/me/recoveries", request)
            .WithOrder(1)
            .ExcludeFromDescription();

        return endpoints;
    }

    private static Task<IResult> RequestAsync(HttpContext context) =>
        SignedInEndpoint.AnswerAsync<RequestRecoveryOutcome>(
            context,
            Operation,
            async (services, requestAborted) =>
            {
                var (body, unreadable) = await SignedInEndpoint.ReadBodyAsync<ReceivedRequestRecoveryRequest>(context, requestAborted).ConfigureAwait(false);
                if (body is null)
                    return new RequestRecoveryOutcome.Unreadable(unreadable);

                var hostStopped = services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped;
                return await services.GetRequiredService<RequestRecoveryHandler>()
                    .RequestAsync(body.Removes, body.New is not null, body.New?.Contact, body.New?.Code, requestAborted, hostStopped).ConfigureAwait(false);
            },
            outcome => Answer(context, outcome));

    private static IResult Answer(HttpContext context, RequestRecoveryOutcome outcome) =>
        outcome switch
        {
            RequestRecoveryOutcome.Requested requested => TypedResults.Accepted((string?)null, new RecoveryRequestedResponse(requested.Recovery.DueAt)),
            RequestRecoveryOutcome.RecoveryPending => SignedInEndpoint.RecoveryPending(),
            RequestRecoveryOutcome.Unusable unusable => Unusable(unusable),
            RequestRecoveryOutcome.Wrong => RemoveContactEndpoint.Wrong("new.code"),
            RequestRecoveryOutcome.Expired => RemoveContactEndpoint.Expired(),
            RequestRecoveryOutcome.Locked locked => RemoveContactEndpoint.Locked(context, locked.RetryAt),
            RequestRecoveryOutcome.StrongerAuthenticationRequired => Refused(StatusCodes.Status403Forbidden, AddContactEndpoint.StrongerAuthenticationTitle),
            RequestRecoveryOutcome.LeavesNoContact => Refused(StatusCodes.Status409Conflict, LeavesNoContactTitle),
            RequestRecoveryOutcome.ContactNotKept => Refused(StatusCodes.Status403Forbidden, ContactNotKeptTitle),
            RequestRecoveryOutcome.NewContactNotUsable => Refused(StatusCodes.Status409Conflict, NewContactTitle),
            RequestRecoveryOutcome.Unreadable => TypedResults.BadRequest(),
            _ => throw new InvalidOperationException($"A recovery request came to an answer the endpoint does not give: {outcome.GetType().Name}."),
        };

    private static ProblemHttpResult Refused(int status, string title) => TypedResults.Problem(statusCode: status, title: title);

    private static ProblemHttpResult Unusable(RequestRecoveryOutcome.Unusable unusable)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (unusable.Removes)
            errors["removes"] = [RemovesMessage];
        if (unusable.NewContact)
            errors["new.contact"] = [RequestSignInCodeEndpoint.ContactMessage];
        if (unusable.NewCode)
            errors["new.code"] = [AddContactEndpoint.WrongCodeMessage];

        return TypedResults.Problem(new HttpValidationProblemDetails(errors) { Status = StatusCodes.Status422UnprocessableEntity });
    }
}
