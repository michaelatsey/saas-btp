using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.SignedIn;
using SaasBtp.Identity.Features.SignIn.RequestCode;

namespace SaasBtp.Identity.Features.Factor.Register;

/// <summary>
/// <c>POST /api/v1/me/factor</c>, register the stronger factor with a code for every contact (contract.md §3.2;
/// #278): 201 with the ten codes, with no <c>Location</c>, since no endpoint reads them again, and
/// <c>Cache-Control: no-store</c>, so that no cache keeps them (contract.md §6); 422 naming <c>codes</c> above the
/// maximum of pairs (ADR-ARCH-078), or the first faulty pair's code by its position, 410 for an expired or replaced code, 429 with <c>Retry-After</c> for a lock, each
/// as at sign-in and the same whether or not another account holds the contact; 409 when the account already has
/// a factor; 403 when a contact has no pair; 400 for a body it cannot read; the answers of every signed-in
/// operation (<see cref="SignedInEndpoint"/>).
/// </summary>
internal static class RegisterFactorEndpoint
{
    /// <summary>The 409's title (contract.md §3.2).</summary>
    public const string AlreadyRegisteredTitle = "The account already has a stronger factor.";

    /// <summary>The 403's title (contract.md §3.2).</summary>
    public const string NotEveryContactTitle = "Every contact must be proved.";

    private const string Operation = "RegisterFactor";

    public static IEndpointRouteBuilder MapRegisterFactor(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        var register = (Func<HttpContext, Task<IResult>>)RegisterAsync;

        endpoints.MapPost("/me/factor", register)
            .Accepts<RegisterFactorRequest>("application/json")
            .WithName(Operation)
            .WithTags("Factor")
            .Produces<RegisterFactorResponse>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesSignedInRefusals();

        // A request whose content type is not JSON, answered 400 with no body rather than routing's 415.
        endpoints.MapPost("/me/factor", register)
            .WithOrder(1)
            .ExcludeFromDescription();

        return endpoints;
    }

    private static Task<IResult> RegisterAsync(HttpContext context) =>
        SignedInEndpoint.AnswerAsync<RegisterFactorOutcome>(
            context,
            Operation,
            async (services, requestAborted) =>
            {
                var (body, unreadable) = await SignedInEndpoint.ReadBodyAsync<ReceivedRegisterFactorRequest>(context, requestAborted).ConfigureAwait(false);
                if (body is null)
                    return new RegisterFactorOutcome.Unreadable(unreadable);

                var hostStopped = services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped;
                return await services.GetRequiredService<RegisterFactorHandler>()
                    .RegisterAsync(body.Codes, requestAborted, hostStopped).ConfigureAwait(false);
            },
            outcome => Answer(context, outcome));

    private static IResult Answer(HttpContext context, RegisterFactorOutcome outcome)
    {
        switch (outcome)
        {
            case RegisterFactorOutcome.Registered registered:
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Created((string?)null, new RegisterFactorResponse(registered.Codes));

            case RegisterFactorOutcome.Wrong wrong:
                return TypedResults.Problem(new HttpValidationProblemDetails(
                    new Dictionary<string, string[]>(StringComparer.Ordinal)
                    {
                        [string.Create(CultureInfo.InvariantCulture, $"codes[{wrong.Index}].code")] = [AddContactEndpoint.WrongCodeMessage],
                    })
                {
                    Status = StatusCodes.Status422UnprocessableEntity,
                });

            case RegisterFactorOutcome.TooManyCodes:
                return TypedResults.Problem(new HttpValidationProblemDetails(
                    new Dictionary<string, string[]>(StringComparer.Ordinal) { ["codes"] = [EveryContactCodes.TooManyMessage] })
                {
                    Status = StatusCodes.Status422UnprocessableEntity,
                });

            case RegisterFactorOutcome.Expired:
                return TypedResults.Problem(statusCode: StatusCodes.Status410Gone, title: AddContactEndpoint.ExpiredTitle);

            case RegisterFactorOutcome.Locked locked:
                var clock = context.RequestServices.GetRequiredService<TimeProvider>();
                context.Response.Headers.RetryAfter =
                    RetryAfter.Seconds(clock.GetUtcNow(), locked.RetryAt).ToString(CultureInfo.InvariantCulture);
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status429TooManyRequests, title: RequestSignInCodeEndpoint.TooManyAttemptsTitle);

            case RegisterFactorOutcome.AlreadyRegistered:
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: AlreadyRegisteredTitle);

            case RegisterFactorOutcome.NotEveryContact:
                return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: NotEveryContactTitle);

            case RegisterFactorOutcome.Unreadable:
                return TypedResults.BadRequest();

            case RegisterFactorOutcome.RecoveryPending:
                return SignedInEndpoint.RecoveryPending();

            default:
                throw new InvalidOperationException($"A registration came to an answer the endpoint does not give: {outcome.GetType().Name}.");
        }
    }
}
