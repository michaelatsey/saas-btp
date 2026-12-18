using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SaasBtp.Identity.Features.Means.Read;
using SaasBtp.Identity.Features.SignedIn;
using SaasBtp.Identity.Features.SignIn.RequestCode;

namespace SaasBtp.Identity.Features.Contacts.AddContact;

/// <summary>
/// <c>POST /api/v1/me/contacts</c>, add a contact with its code (contract.md §3.2; #276): 201 with the contact,
/// with no <c>Location</c>, since no endpoint reads one contact; 422 for a wrong code, 410 for an expired or
/// replaced one, 429 with <c>Retry-After</c> for a lock, each as at sign-in and the same whether or not another
/// account holds the contact; 403 once the code is correct and the account has a stronger factor and no proof of it for this addition (#278, #279); 409 once
/// the code is correct and another account holds it; 400 for a body it
/// cannot read; the answers of every signed-in operation (<see cref="SignedInEndpoint"/>).
/// </summary>
internal static class AddContactEndpoint
{
    /// <summary>The 422's one message (ADR-ARCH-057 decision 6).</summary>
    public const string WrongCodeMessage = "The code is wrong.";

    /// <summary>The 410's title (ADR-ARCH-057 decision 6).</summary>
    public const string ExpiredTitle = "The code has expired.";

    /// <summary>The 403's title (contract.md §3.2).</summary>
    public const string StrongerAuthenticationTitle = "Stronger authentication is required.";

    /// <summary>The 409's title (contract.md §3.2).</summary>
    public const string BelongsTitle = "The contact belongs to another account.";

    private const string Operation = "AddContact";

    public static IEndpointRouteBuilder MapAddContact(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        var add = (Func<HttpContext, Task<IResult>>)AddAsync;

        endpoints.MapPost("/me/contacts", add)
            .Accepts<AddContactRequest>("application/json")
            .WithName(Operation)
            .WithTags("Contacts")
            .Produces<ContactResponse>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesSignedInRefusals();

        // A request whose content type is not JSON, answered 400 with no body rather than routing's 415.
        endpoints.MapPost("/me/contacts", add)
            .WithOrder(1)
            .ExcludeFromDescription();

        return endpoints;
    }

    private static Task<IResult> AddAsync(HttpContext context) =>
        SignedInEndpoint.AnswerAsync<AddContactOutcome>(
            context,
            Operation,
            async (services, requestAborted) =>
            {
                var (body, unreadable) = await SignedInEndpoint.ReadBodyAsync<ReceivedAddContactRequest>(context, requestAborted).ConfigureAwait(false);
                if (body is null)
                    return new AddContactOutcome.Unreadable(unreadable);

                var hostStopped = services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped;
                return await services.GetRequiredService<AddContactHandler>()
                    .AddAsync(body.Code?.Contact, body.Code?.Code, requestAborted, hostStopped).ConfigureAwait(false);
            },
            outcome => Answer(context, outcome));

    private static IResult Answer(HttpContext context, AddContactOutcome outcome)
    {
        switch (outcome)
        {
            case AddContactOutcome.Added added:
                return TypedResults.Created((string?)null, ContactResponse.Of(added.Contact));

            case AddContactOutcome.AlreadyHeld held:
                return TypedResults.Created((string?)null, ContactResponse.Of(held.Contact));

            case AddContactOutcome.Wrong:
                return TypedResults.Problem(new HttpValidationProblemDetails(
                    new Dictionary<string, string[]>(StringComparer.Ordinal) { ["code"] = [WrongCodeMessage] })
                {
                    Status = StatusCodes.Status422UnprocessableEntity,
                });

            case AddContactOutcome.Expired:
                return TypedResults.Problem(statusCode: StatusCodes.Status410Gone, title: ExpiredTitle);

            case AddContactOutcome.Locked locked:
                var clock = context.RequestServices.GetRequiredService<TimeProvider>();
                context.Response.Headers.RetryAfter =
                    RetryAfter.Seconds(clock.GetUtcNow(), locked.RetryAt).ToString(CultureInfo.InvariantCulture);
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status429TooManyRequests, title: RequestSignInCodeEndpoint.TooManyAttemptsTitle);

            case AddContactOutcome.StrongerAuthenticationRequired:
                return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: StrongerAuthenticationTitle);

            case AddContactOutcome.BelongsToAnother:
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: BelongsTitle);

            case AddContactOutcome.Unreadable:
                return TypedResults.BadRequest();

            case AddContactOutcome.RecoveryPending:
                return SignedInEndpoint.RecoveryPending();

            default:
                throw new InvalidOperationException($"An addition came to an answer the endpoint does not give: {outcome.GetType().Name}.");
        }
    }
}
