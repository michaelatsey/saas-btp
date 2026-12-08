using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace SaasBtp.Identity.Features.SignIn.RequestCode;

/// <summary>
/// <c>POST /api/v1/sign-in/codes</c>, ask for a sign-in code (TSK-1; contract.md §3.1; #395): anonymous
/// (ADR-ARCH-057 decision 3), called by the sign-in pages. It answers 202 with no body, 422 for a contact
/// that is neither a mobile number of the destination list nor an e-mail address, 403 for a refused
/// Turnstile token, 429 with <c>Retry-After</c> for a limit, 400 for a body it cannot read, and 500 with
/// no body for any other failure (ADR-ARCH-040; ADR-ARCH-057 decision 6). Every answer but 422 and 400 is
/// the same whether or not an account holds the contact (contract.md §4).
/// </summary>
/// <remarks>
/// <para>
/// The delegate takes only the <see cref="HttpContext"/>, and resolves its handler and the host's
/// lifetime from <see cref="HttpContext.RequestServices"/> inside its exception boundary: a host without
/// the module's persistence, where the handler is not registered, and a service that fails to resolve,
/// are answered this 500 too. The OpenAPI document, generated without the module (ADR-ARCH-057
/// decision 9), reads the body from <see cref="RequestSignInCodeRequest"/>.
/// </para>
/// <para>
/// Its boundary is <c>FoundCompanyEndpoint</c>'s: a cancellation of the client is rethrown while the
/// request's own phase runs (the body, the contact, Turnstile, the token's acceptance); once the host's
/// phase has started (the permit, the code's unit of work, the send), a cancellation is a failure as any
/// other, since the host is stopping. Any other exception is answered 500 with no body and logged once at
/// Error with its class (<see cref="EndpointFailure.ClassOf"/>).
/// </para>
/// </remarks>
internal static partial class RequestSignInCodeEndpoint
{
    /// <summary>The 422's one message (contract.md §3.1).</summary>
    public const string ContactMessage = "The contact must be a mobile phone number or an e-mail address.";

    /// <summary>The 403's title (ADR-ARCH-057 decision 6).</summary>
    public const string CheckFailedTitle = "The check failed. Try again.";

    /// <summary>The 429's title (ADR-ARCH-057 decision 6).</summary>
    public const string TooManyAttemptsTitle = "Too many attempts.";

    public static IEndpointRouteBuilder MapRequestSignInCode(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        var request = (Func<HttpContext, Task<IResult>>)RequestAsync;

        endpoints.MapPost("/sign-in/codes", request)
            .Accepts<RequestSignInCodeRequest>("application/json")
            .WithName("RequestSignInCode")
            .WithTags("SignIn")
            .AllowAnonymous()
            .Produces(StatusCodes.Status202Accepted)
            .Produces(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .Produces(StatusCodes.Status500InternalServerError);

        // The same operation for a request whose content type is not JSON, tried after the documented one
        // and never described, so that it is answered 400 with no body rather than routing's 415.
        endpoints.MapPost("/sign-in/codes", request)
            .WithOrder(1)
            .AllowAnonymous()
            .ExcludeFromDescription();

        return endpoints;
    }

    /// <summary>The endpoint's delegate; internal so that its boundary is tested against fake ports.</summary>
    internal static async Task<IResult> RequestAsync(HttpContext context)
    {
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(RequestSignInCodeEndpoint).FullName!);
        var requestAborted = context.RequestAborted;
        var clientPhase = true;

        try
        {
            var (body, unreadable) = await ReadAsync(context, requestAborted).ConfigureAwait(false);
            if (body is null)
            {
                Unreadable(logger, StatusCodes.Status400BadRequest, unreadable);
                return TypedResults.BadRequest();
            }

            // Resolved here, inside the boundary, so that a host without the module's persistence answers 500.
            var handler = context.RequestServices.GetRequiredService<RequestSignInCodeHandler>();
            var hostStopped = context.RequestServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped;

            var acceptance = await handler.AcceptAsync(
                body.Contact, body.TurnstileToken, context.Connection.RemoteIpAddress, requestAborted).ConfigureAwait(false);
            if (acceptance is SignInCodeAcceptance.Answered answered)
                return Answer(context, answered.Answer);

            clientPhase = false;
            var answer = await handler.IssueAsync((SignInCodeAcceptance.Accepted)acceptance, hostStopped).ConfigureAwait(false);
            return Answer(context, answer);
        }
        catch (OperationCanceledException) when (clientPhase && requestAborted.IsCancellationRequested)
        {
            // The client went away before anything was taken for it: there is no one to answer.
            throw;
        }
#pragma warning disable CA1031 // Any other failure is answered 500 with no detail (ADR-ARCH-040).
        catch (Exception failure)
#pragma warning restore CA1031
        {
            Failed(logger, StatusCodes.Status500InternalServerError, EndpointFailure.ClassOf(failure));
            return TypedResults.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    private static IResult Answer(HttpContext context, SignInCodeAnswer answer)
    {
        switch (answer)
        {
            case SignInCodeAnswer.Sent:
                return TypedResults.Accepted((string?)null);

            case SignInCodeAnswer.ContactNotUsable:
                return TypedResults.Problem(new HttpValidationProblemDetails(
                    new Dictionary<string, string[]>(StringComparer.Ordinal) { ["contact"] = [ContactMessage] })
                {
                    Status = StatusCodes.Status422UnprocessableEntity,
                });

            case SignInCodeAnswer.CheckFailed:
                return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: CheckFailedTitle);

            case SignInCodeAnswer.TooManyAttempts tooMany:
                context.Response.Headers.RetryAfter = tooMany.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
                return TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: TooManyAttemptsTitle);

            case SignInCodeAnswer.NotSent:
                return TypedResults.StatusCode(StatusCodes.Status500InternalServerError);

            default:
                throw new InvalidOperationException($"A code request came to an answer the endpoint does not give: {answer.GetType().Name}.");
        }
    }

    /// <summary>The body, or why it cannot be read: not JSON, not a JSON object, or a property of the wrong type.</summary>
    private static async Task<(ReceivedRequestSignInCodeRequest? Body, string Unreadable)> ReadAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!context.Request.HasJsonContentType())
            return (null, "body not JSON");

        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return (null, "body unreadable");
        }
        catch (IOException) when (!cancellationToken.IsCancellationRequested)
        {
            // Kestrel's BadHttpRequestException (a body over the size limit, a malformed chunk) is an IOException.
            return (null, "body unreadable");
        }
        catch (IOException failure)
        {
            // The client dropped while sending its body: its cancellation, rethrown by the request's phase,
            // not a failure of the host.
            throw new OperationCanceledException("The client went away while its body was read.", failure, cancellationToken);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return (null, "body unreadable");

            var options = context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
            try
            {
                var body = document.RootElement.Deserialize<ReceivedRequestSignInCodeRequest>(options);
                return body is null ? (null, "body unreadable") : (body, string.Empty);
            }
            catch (JsonException)
            {
                return (null, "body not bound");
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Sign-in code request refused, answered {Status}: {Class}")]
    private static partial void Unreadable(ILogger logger, int status, string @class);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Sign-in code request failed, answered {Status}: {Class}")]
    private static partial void Failed(ILogger logger, int status, string @class);
}
