using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SaasBtp.Access.Features.Ports;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace SaasBtp.Access.Features.FoundingReferences.Get;

/// <summary>
/// <c>POST /api/v1/founding-references</c>, get the reference to found with (contract.md §2): it reads the body, calls its
/// handler, and answers. The host has authenticated the caller before this runs, under its fallback policy: a token is
/// accepted for its whole lifetime, since nothing is founded (ADR-ARCH-038 decisions 1 and 6).
/// </summary>
/// <remarks>
/// As the founding's endpoint: 422 and 409 are problem details returned here; 400, 401 and 500 carry no body
/// (ADR-ARCH-040). The body is read here, so that one that cannot be read or bound is answered 400. Every refusal is logged
/// once with its class, never a value of the request or an exception message (ADR-ARCH-032 §5).
/// </remarks>
internal static partial class GetFoundingReferenceEndpoint
{
    /// <summary>The 422 message of each field, the same whatever its fault (ADR-ARCH-040 decision 4).</summary>
    private static readonly Dictionary<string, string> Messages = new(StringComparer.Ordinal)
    {
        [GetFoundingReferenceField.ProposedId] = "The proposed reference must be a UUIDv7.",
        [GetFoundingReferenceField.Follows] = "The reference to follow must be one of yours.",
    };

    /// <summary>The 409's title, the founding's own: only that the reference is in use (INV-ACCESS-09).</summary>
    private const string ReferenceInUse = "The reference is in use.";

    public static IEndpointRouteBuilder MapGetFoundingReference(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        var get = (Func<HttpContext, Task<IResult>>)GetAsync;

        endpoints.MapPost("/founding-references", get)
            .Accepts<GetFoundingReferenceRequest>("application/json")
            .WithName("GetFoundingReference")
            .WithTags("FoundingReferences")
            .Produces<FoundingReferenceResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
            .Produces(StatusCodes.Status500InternalServerError);

        // The same operation for a content type that is not JSON, never described: the endpoint answers it 400 with no
        // body, where routing would answer 415 (contract.md §2).
        endpoints.MapPost("/founding-references", get)
            .WithOrder(1)
            .ExcludeFromDescription();

        return endpoints;
    }

    private static async Task<IResult> GetAsync(HttpContext context)
    {
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(GetFoundingReferenceEndpoint).FullName!);
        var cancellationToken = context.RequestAborted;

        try
        {
            var (request, unreadable) = await ReadAsync(context, cancellationToken).ConfigureAwait(false);
            if (request is null)
            {
                Refused(logger, StatusCodes.Status400BadRequest, unreadable);
                return TypedResults.BadRequest();
            }

            // Resolved here, so that a host without the module's persistence answers this 500 too.
            var handler = context.RequestServices.GetRequiredService<GetFoundingReferenceHandler>();
            var outcome = await handler.HandleAsync(request.ProposedId!.Value, request.Follows, cancellationToken).ConfigureAwait(false);

            switch (outcome)
            {
                case GetFoundingReferenceOutcome.Given given:
                    return TypedResults.Ok(FoundingReferenceResponse.Of(given.Reference));

                case GetFoundingReferenceOutcome.ReferenceInUse:
                    Refused(logger, StatusCodes.Status409Conflict, "identifier in use");
                    return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: ReferenceInUse);

                case GetFoundingReferenceOutcome.Invalid invalid:
                    var fields = string.Join(", ", invalid.Fields);
                    Refused(logger, StatusCodes.Status422UnprocessableEntity, fields);
                    return TypedResults.Problem(new HttpValidationProblemDetails(
                        invalid.Fields.ToDictionary(field => field, field => new[] { Messages[field] }, StringComparer.Ordinal))
                    {
                        Status = StatusCodes.Status422UnprocessableEntity,
                    });

                default:
                    throw new InvalidOperationException($"The request came to an outcome it does not answer: {outcome.GetType().Name}.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The client went away: there is no one to answer.
            throw;
        }
        catch (SessionEndedException)
        {
            // Between the host's check of the token and a unit of work's (ADR-ARCH-054 decision 4).
            Refused(logger, StatusCodes.Status401Unauthorized, "session ended");
            context.Response.Headers.WWWAuthenticate = "Bearer";
            return TypedResults.StatusCode(StatusCodes.Status401Unauthorized);
        }
#pragma warning disable CA1031 // Any other failure is answered 500 with no detail (contract.md §2).
        catch (Exception failure)
#pragma warning restore CA1031
        {
            Failed(logger, StatusCodes.Status500InternalServerError, EndpointFailure.ClassOf(failure));
            return TypedResults.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>
    /// The body, or why it cannot be read or bound (contract.md §2, 400): not JSON, not a JSON object, a <c>proposedId</c>
    /// that is not a UUID, absent included, or a <c>follows</c> that is neither absent, null nor a UUID.
    /// </summary>
    private static async Task<(ReceivedGetFoundingReferenceRequest? Request, string Unreadable)> ReadAsync(
        HttpContext context, CancellationToken cancellationToken)
    {
        if (!context.Request.HasJsonContentType())
        {
            return (null, "body not JSON");
        }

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
            // Kestrel's BadHttpRequestException, or a transport failure while the request is still alive.
            return (null, "body unreadable");
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (null, "body unreadable");
            }

            var options = context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
            try
            {
                var request = document.RootElement.Deserialize<ReceivedGetFoundingReferenceRequest>(options);
                return request?.ProposedId is null ? (null, "proposedId not a UUID") : (request, string.Empty);
            }
            catch (JsonException)
            {
                return (null, "body not bound");
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Founding reference refused, answered {Status}: {Class}")]
    private static partial void Refused(ILogger logger, int status, string @class);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Founding reference failed, answered {Status}: {Class}")]
    private static partial void Failed(ILogger logger, int status, string @class);
}
