using System.Net;
using System.Text.Json;
using MicroKit.Result;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Delivery;

/// <summary>How a provider's answer, or its absence, becomes the outcome of a send (#264, Done when 2).</summary>
internal static class ProviderAnswers
{
    /// <summary>
    /// The statuses by which either provider says it will not send the message: a fault of the request,
    /// its credentials or its content, which sending it again would not change. A status only one
    /// provider documents as not processed is that adapter's, through <see cref="Refused"/>.
    /// </summary>
    private static readonly HashSet<HttpStatusCode> Refusals =
    [
        HttpStatusCode.BadRequest,
        HttpStatusCode.Unauthorized,
        HttpStatusCode.Forbidden,
        HttpStatusCode.NotFound,
        HttpStatusCode.MethodNotAllowed,
        HttpStatusCode.Conflict,
        HttpStatusCode.Gone,
        HttpStatusCode.RequestEntityTooLarge,
        HttpStatusCode.UnsupportedMediaType,
        HttpStatusCode.UnprocessableEntity,
    ];

    /// <summary>The failed send of a status other than a success.</summary>
    public static Error FailureOf(HttpStatusCode status) =>
        Refusals.Contains(status) ? DeliveryErrors.Refused : DeliveryErrors.Unavailable;

    /// <summary>An answer that is a failure, with what of it may be logged.</summary>
    public static ChannelAnswer Failed(HttpStatusCode status, int? providerCode = null) =>
        new(FailureOf(status), (int)status, providerCode, null);

    /// <summary>
    /// An answer by which one provider alone says it did not process the request, whatever
    /// <see cref="FailureOf"/> makes of its status: no message exists, though a later send may succeed.
    /// </summary>
    public static ChannelAnswer Refused(HttpStatusCode status, int? providerCode = null) =>
        new(DeliveryErrors.Refused, (int)status, providerCode, null);

    /// <summary>A request that got no answer, or none that could be read.</summary>
    public static ChannelAnswer Unanswered(Exception exception, int? status = null) =>
        new(DeliveryErrors.Unavailable, status, null, exception.GetType().Name);

    /// <summary>A success.</summary>
    public static ChannelAnswer Sent(string providerMessageId, HttpStatusCode status) =>
        new(new SentMessage(providerMessageId), (int)status, null, null);

    /// <summary>
    /// <paramref name="answer"/>'s JSON object, or null when the bytes are not one: empty, not UTF-8
    /// JSON, or JSON of another shape. A body is never decoded by the charset it names (D1).
    /// </summary>
    public static JsonElement? JsonObjectOf(byte[] answer)
    {
        if (answer.Length == 0)
            return null;

        try
        {
            using var document = JsonDocument.Parse(answer);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The string property <paramref name="name"/> of <paramref name="json"/>, or null when it is
    /// absent, not a string, or cannot be decoded: a JSON string holding an unpaired surrogate escape
    /// parses, but reading it throws <see cref="InvalidOperationException"/> (Microsoft Learn,
    /// <c>Utf8JsonReader.GetString</c>, Exceptions). Every value read from a provider's answer is
    /// read through a method that cannot throw: this one, or a <c>Try</c> method (diff review of
    /// #264, D1, the maintainer's decision at the cap).
    /// </summary>
    public static string? StringOf(JsonElement json, string name)
    {
        if (!json.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            return null;

        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>A success without the identifier it must carry.</summary>
    public static ChannelAnswer WithoutIdentifier(HttpStatusCode status) =>
        new(DeliveryErrors.Unavailable, (int)status, null, null);
}
