using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Contacts.RemoveContact;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.Contacts.ChangeContact;

/// <summary>
/// <c>POST /api/v1/me/contacts/changes</c>, change a contact for another with the codes of both (contract.md §3.2;
/// #277): 200 with the contacts; 403 "The contact must be proved." without the former contact's code, or when the
/// account does not hold it; 403 "Stronger authentication is required." once both codes are correct and the account
/// has a stronger factor (#278); 409 "The contact belongs to another account." once both codes are correct and another
/// account holds the new one; 422 for a wrong code or a field at fault, naming it, 410 for an expired or replaced
/// code, 429 with <c>Retry-After</c> for a lock, each as at sign-in and the same for every contact; 400 for a body
/// it cannot read; the answers of every signed-in operation (<see cref="SignedInEndpoint"/>).
/// </summary>
internal static class ChangeContactEndpoint
{
    private const string Operation = "ChangeContact";

    public static IEndpointRouteBuilder MapChangeContact(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        var change = (Func<HttpContext, Task<IResult>>)ChangeAsync;

        endpoints.MapPost("/me/contacts/changes", change)
            .Accepts<ChangeContactRequest>("application/json")
            .WithName(Operation)
            .WithTags("Contacts")
            .Produces<ContactsResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesSignedInRefusals();

        // A request whose content type is not JSON, answered 400 with no body rather than routing's 415.
        endpoints.MapPost("/me/contacts/changes", change)
            .WithOrder(1)
            .ExcludeFromDescription();

        return endpoints;
    }

    private static Task<IResult> ChangeAsync(HttpContext context) =>
        SignedInEndpoint.AnswerAsync<ChangeContactOutcome>(
            context,
            Operation,
            async (services, requestAborted) =>
            {
                var (body, unreadable) = await SignedInEndpoint.ReadBodyAsync<ReceivedChangeContactRequest>(context, requestAborted).ConfigureAwait(false);
                if (body is null)
                    return new ChangeContactOutcome.Unreadable(unreadable);

                var hostStopped = services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped;
                return await services.GetRequiredService<ChangeContactHandler>()
                    .ChangeAsync(body.Former?.Contact, body.Former?.Code, body.New?.Contact, body.New?.Code, requestAborted, hostStopped)
                    .ConfigureAwait(false);
            },
            outcome => Answer(context, outcome));

    private static IResult Answer(HttpContext context, ChangeContactOutcome outcome) =>
        outcome switch
        {
            ChangeContactOutcome.Changed changed => TypedResults.Ok(ContactsResponse.Of(changed.Account)),
            ChangeContactOutcome.Unchanged unchanged => TypedResults.Ok(ContactsResponse.Of(unchanged.Account)),
            ChangeContactOutcome.NotProved => RemoveContactEndpoint.MustBeProved(),
            ChangeContactOutcome.StrongerAuthenticationRequired => TypedResults.Problem(
                statusCode: StatusCodes.Status403Forbidden, title: AddContactEndpoint.StrongerAuthenticationTitle),
            ChangeContactOutcome.BelongsToAnother => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: AddContactEndpoint.BelongsTitle),
            ChangeContactOutcome.Unusable unusable => RemoveContactEndpoint.Unusable(unusable.ContactFields, unusable.CodeFields),
            ChangeContactOutcome.Wrong wrong => RemoveContactEndpoint.Wrong(wrong.Field),
            ChangeContactOutcome.Expired => RemoveContactEndpoint.Expired(),
            ChangeContactOutcome.Locked locked => RemoveContactEndpoint.Locked(context, locked.RetryAt),
            ChangeContactOutcome.Unreadable => TypedResults.BadRequest(),
            ChangeContactOutcome.RecoveryPending => SignedInEndpoint.RecoveryPending(),
            _ => throw new InvalidOperationException($"A change came to an answer the endpoint does not give: {outcome.GetType().Name}."),
        };
}
