using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace SaasBtp.Identity.Features.SignedIn;

/// <summary>
/// The endpoint side of every signed-in operation (contract.md §3.2; #274, #276): it runs the
/// operation's handler and answers a session ended meanwhile 401, as the host answers one ended before, and
/// a failure 500, each with no body (ADR-ARCH-040).
/// </summary>
/// <remarks>
/// <para>
/// None of these endpoints declares who may call it: the host's fallback policy requires a signed-in person
/// of every endpoint that does not declare itself anonymous (ADR-ARCH-057 decision 3).
/// </para>
/// <para>
/// The handler is resolved inside the exception boundary, from the request: the host does not register the
/// module while it generates its OpenAPI document, and a service that cannot be resolved is answered this
/// 500 too. A failure is logged once, by its class. The client's own cancellation is rethrown.
/// </para>
/// </remarks>
internal static partial class SignedInEndpoint
{
    /// <summary>The title of every change of the means' 409 while a recovery is pending (contract.md §3.2).</summary>
    public const string RecoveryPendingTitle = "A recovery of this account is pending.";

    /// <summary>The bare challenge of a 401 (ADR-ARCH-038 decision 4, which ADR-ARCH-057 keeps).</summary>
    private const string Challenge = "Bearer";

    /// <summary>Runs <typeparamref name="THandler"/> and answers its outcome with <paramref name="answer"/>.</summary>
    /// <param name="context">The request.</param>
    /// <param name="operation">The operation's name, for the log.</param>
    /// <param name="answer">The answer to the operation's outcome.</param>
    public static Task<IResult> AnswerAsync<THandler, TOutcome>(
        HttpContext context, string operation, Func<TOutcome, IResult> answer)
        where THandler : SignedInHandler<TOutcome>
        where TOutcome : class =>
        AnswerAsync(
            context,
            operation,
            static (services, requestAborted) => services.GetRequiredService<THandler>().HandleAsync(requestAborted),
            answer);

    /// <summary>
    /// Runs <paramref name="run"/>, an operation with a body or a step after its commit, with the same answers:
    /// its outcome answered with <paramref name="answer"/>, null as a session ended meanwhile, 401.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="operation">The operation's name, for the log.</param>
    /// <param name="run">
    /// The operation, given the request's services and the request's cancellation; its handler, and the host's
    /// stop for a step after the commit that a client who leaves must not cut short, are resolved inside, so
    /// that a failure to resolve either is answered here.
    /// </param>
    /// <param name="answer">The answer to the operation's outcome.</param>
    public static async Task<IResult> AnswerAsync<TOutcome>(
        HttpContext context,
        string operation,
        Func<IServiceProvider, CancellationToken, Task<TOutcome?>> run,
        Func<TOutcome, IResult> answer)
        where TOutcome : class
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(answer);
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SignedInEndpoint).FullName!);

        try
        {
            if (await run(context.RequestServices, context.RequestAborted).ConfigureAwait(false) is { } outcome)
                return answer(outcome);

            SessionEnded(logger, operation, StatusCodes.Status401Unauthorized);
            context.Response.Headers.WWWAuthenticate = Challenge;
            return TypedResults.StatusCode(StatusCodes.Status401Unauthorized);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Any other failure is answered 500 with no detail (ADR-ARCH-040).
        catch (Exception failure)
#pragma warning restore CA1031
        {
            Failed(logger, operation, StatusCodes.Status500InternalServerError, EndpointFailure.ClassOf(failure));
            return TypedResults.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>The two answers every signed-in operation has in the OpenAPI document.</summary>
    public static RouteHandlerBuilder ProducesSignedInRefusals(this RouteHandlerBuilder endpoint) =>
        endpoint
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status500InternalServerError);

    /// <summary>
    /// The answer of every change of the means, a code request, a factor proof and a recovery request included, while a
    /// recovery of the account is pending (BP002-R12; #281). How to stop it is the text the applications show
    /// (contract.md §7, "A recovery pending"); the body names no other field (ADR-ARCH-057 decision 6).
    /// </summary>
    public static ProblemHttpResult RecoveryPending() =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: RecoveryPendingTitle);

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Signed-in operation {Operation} refused, answered {Status}: session ended")]
    private static partial void SessionEnded(ILogger logger, string operation, int status);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Signed-in operation {Operation} failed, answered {Status}: {Class}")]
    private static partial void Failed(ILogger logger, string operation, int status, string @class);

    /// <remarks>Read as <c>POST /api/v1/sign-in/codes</c> reads its own body (#276): a body that is not JSON, not a JSON object, or with a property of the wrong type cannot be read, and is answered 400 with no body.</remarks>
    /// <summary>The body, or why it cannot be read.</summary>
    /// <typeparam name="TBody">The body as received, each property nullable.</typeparam>
    /// <param name="context">The request.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>The body, or null with the class of the reason.</returns>
    /// <exception cref="OperationCanceledException">The client went away while its body was read.</exception>
    public static async Task<(TBody? Body, string Unreadable)> ReadBodyAsync<TBody>(HttpContext context, CancellationToken cancellationToken)
        where TBody : class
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
            throw new OperationCanceledException("The client went away while its body was read.", failure, cancellationToken);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return (null, "body unreadable");

            var options = context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
            try
            {
                var body = document.RootElement.Deserialize<TBody>(options);
                return body is null ? (null, "body unreadable") : (body, string.Empty);
            }
            catch (JsonException)
            {
                return (null, "body not bound");
            }
        }
    }
}
