using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Factor.Prove;
using SaasBtp.Identity.Features.SignedIn;
using SaasBtp.Identity.Features.SignIn.RequestCode;

namespace SaasBtp.Identity.Features.Factor.Change;

/// <summary>
/// <c>PUT /api/v1/me/factor</c>, replace the stronger factor, and <c>DELETE /api/v1/me/factor</c>, remove it, each with
/// a proof of the factor for that operation or a code for every contact (contract.md §3.2; #280): 200 with the ten new
/// codes, <c>Cache-Control: no-store</c> and no <c>Location</c>, or 204; 403 without a proof that serves and without a
/// code for every contact; 409 when the account has no factor and every contact is proved, or a proof serves (the
/// maintainer's direction on #280); 422 naming <c>codes</c> above the maximum of pairs (ADR-ARCH-078), or the first
/// faulty pair's code by its position, 410 for an expired or replaced code, 429 with <c>Retry-After</c> for a lock, each
/// as at sign-in; 400 for a body it cannot read; the answers of every signed-in operation (<see cref="SignedInEndpoint"/>).
/// </summary>
/// <remarks>
/// The body is optional: an empty one, whatever its content type, gives no codes, and the change is then proved by a
/// factor proof. A request has an empty body when the server says it can have none
/// (<see cref="IHttpRequestBodyDetectionFeature.CanHaveBody"/>: no <c>Content-Length</c> and no chunked
/// <c>Transfer-Encoding</c> in HTTP/1.x, or <c>Content-Length: 0</c>; <c>END_STREAM</c> on the headers in HTTP/2 and 3)
/// or, on a server that offers no such feature, when its <c>Content-Length</c> is 0, or absent without a
/// <c>Transfer-Encoding</c>.
/// </remarks>
internal static class ChangeFactorEndpoint
{
    /// <summary>The 403's title (contract.md §3.2).</summary>
    public const string NotProvedTitle = "Stronger authentication or every contact is required.";

    private const string Replace = "ReplaceFactor";

    private const string Remove = "RemoveFactor";

    public static IEndpointRouteBuilder MapReplaceFactor(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        var replace = (Func<HttpContext, Task<IResult>>)(context => ChangeAsync(context, FactorChange.Replace, Replace));

        endpoints.MapPut("/me/factor", replace)
            .Accepts<ChangeFactorRequest>(isOptional: true, "application/json")
            .WithName(Replace)
            .WithTags("Factor")
            .Produces<ReplaceFactorResponse>(StatusCodes.Status200OK)
            .ProducesRefusals();

        // A request whose content type is not JSON, answered 400 with no body rather than routing's 415, or with no body.
        endpoints.MapPut("/me/factor", replace)
            .WithOrder(1)
            .ExcludeFromDescription();

        return endpoints;
    }

    public static IEndpointRouteBuilder MapRemoveFactor(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        var remove = (Func<HttpContext, Task<IResult>>)(context => ChangeAsync(context, FactorChange.Remove, Remove));

        endpoints.MapDelete("/me/factor", remove)
            .Accepts<ChangeFactorRequest>(isOptional: true, "application/json")
            .WithName(Remove)
            .WithTags("Factor")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesRefusals();

        // A request whose content type is not JSON, answered 400 with no body rather than routing's 415, or with no body.
        endpoints.MapDelete("/me/factor", remove)
            .WithOrder(1)
            .ExcludeFromDescription();

        return endpoints;
    }

    /// <summary>Whether the request has an empty body (see the remarks).</summary>
    internal static bool HasNoBody(HttpRequest request)
    {
        if (request.HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>() is { } detection)
            return !detection.CanHaveBody || request.ContentLength == 0;

        return request.ContentLength == 0 || (request.ContentLength is null && !request.Headers.ContainsKey("Transfer-Encoding"));
    }

    private static RouteHandlerBuilder ProducesRefusals(this RouteHandlerBuilder endpoint) =>
        endpoint
            .Produces(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesSignedInRefusals();

    private static Task<IResult> ChangeAsync(HttpContext context, FactorChange change, string operation) =>
        SignedInEndpoint.AnswerAsync<ChangeFactorOutcome>(
            context,
            operation,
            async (services, requestAborted) =>
            {
                IReadOnlyList<ReceivedContactCode?>? codes = null;
                if (!HasNoBody(context.Request))
                {
                    var (body, unreadable) = await SignedInEndpoint.ReadBodyAsync<ReceivedChangeFactorRequest>(context, requestAborted).ConfigureAwait(false);
                    if (body is null)
                        return new ChangeFactorOutcome.Unreadable(unreadable);
                    codes = body.Codes;
                }

                var hostStopped = services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped;
                return await services.GetRequiredService<ChangeFactorHandler>()
                    .ChangeAsync(change, codes, requestAborted, hostStopped).ConfigureAwait(false);
            },
            outcome => Answer(context, outcome));

    private static IResult Answer(HttpContext context, ChangeFactorOutcome outcome)
    {
        switch (outcome)
        {
            case ChangeFactorOutcome.Replaced replaced:
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(new ReplaceFactorResponse(replaced.Codes));

            case ChangeFactorOutcome.Removed:
                return TypedResults.NoContent();

            case ChangeFactorOutcome.Wrong wrong:
                return TypedResults.Problem(new HttpValidationProblemDetails(
                    new Dictionary<string, string[]>(StringComparer.Ordinal)
                    {
                        [string.Create(CultureInfo.InvariantCulture, $"codes[{wrong.Index}].code")] = [AddContactEndpoint.WrongCodeMessage],
                    })
                {
                    Status = StatusCodes.Status422UnprocessableEntity,
                });

            case ChangeFactorOutcome.TooManyCodes:
                return TypedResults.Problem(new HttpValidationProblemDetails(
                    new Dictionary<string, string[]>(StringComparer.Ordinal) { ["codes"] = [EveryContactCodes.TooManyMessage] })
                {
                    Status = StatusCodes.Status422UnprocessableEntity,
                });

            case ChangeFactorOutcome.Expired:
                return TypedResults.Problem(statusCode: StatusCodes.Status410Gone, title: AddContactEndpoint.ExpiredTitle);

            case ChangeFactorOutcome.Locked locked:
                var clock = context.RequestServices.GetRequiredService<TimeProvider>();
                context.Response.Headers.RetryAfter =
                    RetryAfter.Seconds(clock.GetUtcNow(), locked.RetryAt).ToString(CultureInfo.InvariantCulture);
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status429TooManyRequests, title: RequestSignInCodeEndpoint.TooManyAttemptsTitle);

            case ChangeFactorOutcome.NoFactor:
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: ProveFactorEndpoint.NoFactorTitle);

            case ChangeFactorOutcome.NotProved:
                return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: NotProvedTitle);

            case ChangeFactorOutcome.Unreadable:
                return TypedResults.BadRequest();

            case ChangeFactorOutcome.RecoveryPending:
                return SignedInEndpoint.RecoveryPending();

            default:
                throw new InvalidOperationException($"A change of the factor came to an answer the endpoint does not give: {outcome.GetType().Name}.");
        }
    }
}
