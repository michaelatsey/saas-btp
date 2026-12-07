using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace SaasBtp.Identity.Features.Operator.Read;

/// <summary>
/// <c>GET /api/v1/operator</c>, the operator's contact information (contract.md §3.1): anonymous, shown
/// on the sign-in pages, 200 with the configured <c>phone</c> and <c>email</c> (ADR-ARCH-050 decision 1),
/// read from <c>Messages__OperatorPhone</c> and <c>Messages__OperatorEmail</c>, the values every notice
/// gives.
/// </summary>
/// <remarks>
/// <para>
/// The <c>Messages</c> group is checked when the host starts: malformed or partly set, the host does not
/// start, in every environment, and in Production it is required. Left unset elsewhere, the endpoint
/// answers 500 with no body (ADR-ARCH-040 decision 1) and logs a Warning naming the group, never a
/// value; any other failure of the handler is answered 500 with no body and logged with its class only.
/// </para>
/// <para>
/// The handler is bound with <c>[FromServices]</c>: the host does not register the module while it
/// generates its OpenAPI document (ADR-ARCH-057 decision 9), so that no parameter is read as the body.
/// Resolving it happens before this endpoint runs, outside its catch: the host registers the module in
/// every run that serves requests.
/// </para>
/// </remarks>
internal static partial class ReadOperatorEndpoint
{
    /// <summary>The setting group the endpoint reads, named in its log.</summary>
    private const string MessagesGroup = "Messages";

    public static IEndpointRouteBuilder MapReadOperator(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        var read = (Func<ReadOperatorHandler, ILoggerFactory, IResult>)Read;

        endpoints.MapGet("/operator", read)
            .WithName("ReadOperator")
            .WithTags("Operator")
            .AllowAnonymous()
            .Produces<OperatorResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status500InternalServerError);

        return endpoints;
    }

    private static IResult Read([FromServices] ReadOperatorHandler handler, [FromServices] ILoggerFactory loggers)
    {
        var logger = loggers.CreateLogger(typeof(ReadOperatorEndpoint).FullName!);

        try
        {
            if (handler.Handle() is not { } settings)
            {
                NotConfigured(logger, StatusCodes.Status500InternalServerError, MessagesGroup);
                return TypedResults.StatusCode(StatusCodes.Status500InternalServerError);
            }

            return TypedResults.Ok(OperatorResponse.Of(settings));
        }
#pragma warning disable CA1031 // Any other failure is answered 500 with no detail (ADR-ARCH-040).
        catch (Exception failure)
#pragma warning restore CA1031
        {
            Failed(logger, StatusCodes.Status500InternalServerError, FailureClass(failure));
            return TypedResults.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>The type names of the exception and its inner ones, never a message.</summary>
    private static string FailureClass(Exception failure)
    {
        var parts = new List<string>();
        for (var current = failure; current is not null; current = current.InnerException)
        {
            parts.Add(current.GetType().Name);
        }

        return string.Join(" <- ", parts);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The operator's contact information is not configured, answered {Status}: {Setting} is unset")]
    private static partial void NotConfigured(ILogger logger, int status, string setting);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "The operator's contact information failed, answered {Status}: {Class}")]
    private static partial void Failed(ILogger logger, int status, string @class);
}
