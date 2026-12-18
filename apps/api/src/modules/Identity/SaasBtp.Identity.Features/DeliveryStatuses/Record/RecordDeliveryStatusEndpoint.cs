using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.DeliveryStatuses.Record;

/// <summary>
/// <c>POST /delivery-statuses/sms</c> and <c>POST /delivery-statuses/email</c>, the providers' delivery status
/// callbacks (#265; contract.md §3.5; ADR-ARCH-057 decision 3; ADR-ARCH-075): anonymous, each authenticated by its
/// provider's signature, unversioned and absent from the OpenAPI document. It hands the request, as received, to
/// <see cref="RecordDeliveryStatusHandler"/> and answers what it decides, always with no body.
/// </summary>
/// <remarks>
/// <para>
/// 200: recorded, a replay of a recorded report, or a signed event that is no message's status. 400: signed, but no
/// status of the provider's form. 403: not authenticated as the provider documents, its secret unset included. 413:
/// a body above <see cref="MaxBodyBytes"/>. 500: any failure, the store's or a missing registration (a host
/// without a database), the response cleared first (ADR-ARCH-040). Nothing is recorded but on a 200.
/// </para>
/// <para>
/// It takes only the <see cref="HttpContext"/>, so that no antiforgery metadata is added and nothing is read as a
/// body by the OpenAPI document's generation, resolves its handler inside its exception boundary, and reads no
/// <c>Authorization</c> header and no cookie. It logs only the channel and the outcome, and a failure's class: never
/// a header, a field, an identifier, a signature or a secret (contract.md §6).
/// </para>
/// </remarks>
internal static partial class RecordDeliveryStatusEndpoint
{
    /// <summary>The most bytes of a callback's body read: a status callback is a small form or JSON object.</summary>
    public const int MaxBodyBytes = 64 * 1024;

    public static IEndpointRouteBuilder MapRecordDeliveryStatus(this IEndpointRouteBuilder endpoints)
    {
        foreach (var channel in new[] { ContactKind.Phone, ContactKind.Email })
        {
            endpoints.MapPost(DeliveryCallbackPaths.Of(channel), (HttpContext context) => HandleAsync(context, channel))
                .AllowAnonymous()
                .ExcludeFromDescription();
        }

        return endpoints;
    }

    /// <summary>The endpoint's delegate for <paramref name="channel"/>.</summary>
    internal static async Task HandleAsync(HttpContext context, ContactKind channel)
    {
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(RecordDeliveryStatusEndpoint).FullName!);
        var requestAborted = context.RequestAborted;
        var name = channel == ContactKind.Phone ? "sms" : "email";
        try
        {
            var body = await ReadBodyAsync(context.Request, requestAborted).ConfigureAwait(false);
            if (body is null)
            {
                Answered(logger, name, StatusCodes.Status413PayloadTooLarge);
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }

            var headers = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (header, values) in context.Request.Headers)
                headers[header] = [.. values.Select(value => value ?? "")];

            var callback = new DeliveryCallback(channel, context.Request.QueryString.Value ?? "", context.Request.ContentType, headers, body);
            var handler = context.RequestServices.GetRequiredService<RecordDeliveryStatusHandler>();
            var status = await handler.HandleAsync(callback, requestAborted).ConfigureAwait(false) switch
            {
                CallbackAnswer.Accepted => StatusCodes.Status200OK,
                CallbackAnswer.Malformed => StatusCodes.Status400BadRequest,
                _ => StatusCodes.Status403Forbidden,
            };
            Answered(logger, name, status);
            context.Response.StatusCode = status;
        }
        catch (OperationCanceledException) when (requestAborted.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Any other failure is answered 500 with no detail (ADR-ARCH-040).
        catch (Exception failure)
#pragma warning restore CA1031
        {
            Failed(logger, name, EndpointFailure.ClassOf(failure));
            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        }
    }

    /// <summary>The body's bytes, or null when it holds more than <see cref="MaxBodyBytes"/>.</summary>
    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        // The bytes are counted here rather than by lowering the server's limit, whose exceeding would throw: at most
        // one chunk past the bound is read.
        if (request.ContentLength > MaxBodyBytes)
            return null;

        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
                return null;
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "A delivery status callback on {Channel} was answered {Status}")]
    private static partial void Answered(ILogger logger, string channel, int status);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "A delivery status callback on {Channel} failed, answered 500: {Class}")]
    private static partial void Failed(ILogger logger, string channel, string @class);
}
