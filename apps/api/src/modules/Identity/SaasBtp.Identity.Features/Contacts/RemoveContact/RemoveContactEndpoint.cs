using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.SignIn.RequestCode;
using SaasBtp.Identity.Features.SignedIn;

namespace SaasBtp.Identity.Features.Contacts.RemoveContact;

/// <summary>
/// <c>POST /api/v1/me/contacts/removals</c>, remove a contact with its code (contract.md §3.2; #277): 204 once the
/// account no longer holds it; 409 "The last contact cannot be removed."; 403 "The contact must be proved." without
/// a code; 422 for a wrong code or a field at fault, 410 for an expired or replaced code, 429 with
/// <c>Retry-After</c> for a lock, each as at sign-in and the same for every contact; 400 for a body it cannot
/// read; the answers of every signed-in operation (<see cref="SignedInEndpoint"/>). It also gives the answers the
/// change of a contact shares with it, each the same for every contact: a 422 names only the fields at fault, each
/// with its one fixed message (contract.md §3.2; ADR-ARCH-057 decision 6).
/// </summary>
internal static class RemoveContactEndpoint
{
    /// <summary>The 409's title (contract.md §3.2).</summary>
    public const string LastContactTitle = "The last contact cannot be removed.";

    /// <summary>The 403's title when the contact to remove is not proved (contract.md §3.2), the change's too.</summary>
    public const string MustBeProvedTitle = "The contact must be proved.";

    private const string Operation = "RemoveContact";

    /// <summary>422: <paramref name="contactFields"/> cannot be read as a contact, <paramref name="codeFields"/> are not 8 digits.</summary>
    /// <param name="contactFields">The contact fields at fault, as the body names them.</param>
    /// <param name="codeFields">The code fields at fault, as the body names them.</param>
    internal static IResult Unusable(IEnumerable<string> contactFields, IEnumerable<string> codeFields)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var field in contactFields)
            errors[field] = [RequestSignInCodeEndpoint.ContactMessage];
        foreach (var field in codeFields)
            errors[field] = [AddContactEndpoint.WrongCodeMessage];

        return TypedResults.Problem(new HttpValidationProblemDetails(errors) { Status = StatusCodes.Status422UnprocessableEntity });
    }

    /// <summary>422: the code of <paramref name="field"/> is wrong.</summary>
    /// <param name="field">The code's field, as the body names it.</param>
    internal static IResult Wrong(string field) => Unusable([], [field]);

    /// <summary>410: an expired, used or replaced code.</summary>
    internal static IResult Expired() =>
        TypedResults.Problem(statusCode: StatusCodes.Status410Gone, title: AddContactEndpoint.ExpiredTitle);

    /// <summary>429 with <c>Retry-After</c>: the contact is locked until <paramref name="retryAt"/>.</summary>
    /// <param name="context">The request, for its clock and its response's header.</param>
    /// <param name="retryAt">The lock's end.</param>
    internal static IResult Locked(HttpContext context, DateTimeOffset retryAt)
    {
        var clock = context.RequestServices.GetRequiredService<TimeProvider>();
        context.Response.Headers.RetryAfter = RetryAfter.Seconds(clock.GetUtcNow(), retryAt).ToString(CultureInfo.InvariantCulture);
        return TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: RequestSignInCodeEndpoint.TooManyAttemptsTitle);
    }

    /// <summary>403: the contact to remove is not proved.</summary>
    internal static IResult MustBeProved() =>
        TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: MustBeProvedTitle);

    public static IEndpointRouteBuilder MapRemoveContact(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        var remove = (Func<HttpContext, Task<IResult>>)RemoveAsync;

        endpoints.MapPost("/me/contacts/removals", remove)
            .Accepts<RemoveContactRequest>("application/json")
            .WithName(Operation)
            .WithTags("Contacts")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesSignedInRefusals();

        // A request whose content type is not JSON, answered 400 with no body rather than routing's 415.
        endpoints.MapPost("/me/contacts/removals", remove)
            .WithOrder(1)
            .ExcludeFromDescription();

        return endpoints;
    }

    private static Task<IResult> RemoveAsync(HttpContext context) =>
        SignedInEndpoint.AnswerAsync<RemoveContactOutcome>(
            context,
            Operation,
            async (services, requestAborted) =>
            {
                var (body, unreadable) = await SignedInEndpoint.ReadBodyAsync<ReceivedRemoveContactRequest>(context, requestAborted).ConfigureAwait(false);
                if (body is null)
                    return new RemoveContactOutcome.Unreadable(unreadable);

                var hostStopped = services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped;
                return await services.GetRequiredService<RemoveContactHandler>()
                    .RemoveAsync(body.Contact, body.Code, requestAborted, hostStopped).ConfigureAwait(false);
            },
            outcome => Answer(context, outcome));

    private static IResult Answer(HttpContext context, RemoveContactOutcome outcome) =>
        outcome switch
        {
            RemoveContactOutcome.Removed or RemoveContactOutcome.NotHeld => TypedResults.NoContent(),
            RemoveContactOutcome.LastContact => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: LastContactTitle),
            RemoveContactOutcome.NotProved => MustBeProved(),
            RemoveContactOutcome.Unusable unusable => Unusable(
                unusable.ContactUnusable ? ["contact"] : [], unusable.CodeMalformed ? ["code"] : []),
            RemoveContactOutcome.Wrong => Wrong("code"),
            RemoveContactOutcome.Expired => Expired(),
            RemoveContactOutcome.Locked locked => Locked(context, locked.RetryAt),
            RemoveContactOutcome.Unreadable => TypedResults.BadRequest(),
            RemoveContactOutcome.RecoveryPending => SignedInEndpoint.RecoveryPending(),
            _ => throw new InvalidOperationException($"A removal came to an answer the endpoint does not give: {outcome.GetType().Name}."),
        };
}
