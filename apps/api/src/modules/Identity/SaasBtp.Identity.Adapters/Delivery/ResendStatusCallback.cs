using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Delivery;

/// <summary>
/// Resend's delivery status webhooks (#265, ADR-ARCH-075): verified with the webhook's own signing secret, never with
/// the API key, as Resend documents through Svix, then read into a status. One of the pieces of code that know a
/// provider (ADR-ARCH-045 decision 1).
/// </summary>
/// <remarks>
/// <para>
/// Written from the documentation, read on 2026-12-18. Resend
/// (https://resend.com/docs/dashboard/webhooks/verify-webhooks-requests): the headers <c>svix-id</c>,
/// <c>svix-timestamp</c> and <c>svix-signature</c>; "Make sure that you're using the raw request body"; the signing
/// secret is the webhook's, "signed with a unique key specific to the endpoint". Svix
/// (https://docs.svix.com/receiving/verifying-payloads/how-manual): "The content to sign is composed by concatenating
/// the id, timestamp and payload, separated by the full-stop character"; "Svix uses an HMAC with SHA-256"; "use the
/// base64 portion of your signing secret (this is the part after the <c>whsec_</c> prefix) as the key"; the
/// signature header is "a list of space delimited signatures and their corresponding version identifiers", each
/// <c>v1,{base64}</c>; a constant-time comparison; and the timestamp compared "within your tolerance", which neither
/// page states: <see cref="Tolerance"/> is ADR-ARCH-075's. The events (https://resend.com/docs/dashboard/webhooks/event-types,
/// https://resend.com/docs/webhooks/emails/sent): <c>type</c>, <c>created_at</c> and <c>data.email_id</c>; the
/// statuses of a message are the <c>email.</c> events, the others (<c>contact.</c>, <c>domain.</c> ...) are no
/// message's. "Retries keep the same <c>svix-id</c> header".
/// </para>
/// <para>
/// Every value of the body is read with the readers that cannot throw (<see cref="ProviderAnswers"/>). Nothing of the
/// callback is logged.
/// </para>
/// </remarks>
internal sealed partial class ResendStatusCallback(IOptions<ResendOptions> options, TimeProvider clock, ILogger<ResendStatusCallback> logger)
{
    /// <summary>How far a callback's timestamp may be from the host's clock, either way (ADR-ARCH-075).</summary>
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    public const string IdHeader = "svix-id";

    public const string TimestampHeader = "svix-timestamp";

    public const string SignatureHeader = "svix-signature";

    private const string EmailEvents = "email.";

    private const string SignatureVersion = "v1,";

    private const int MaxTypeLength = 64;

    private const int MaxIdentifierLength = 256;

    /// <summary>Verifies and reads <paramref name="callback"/>.</summary>
    public CallbackVerdict Read(DeliveryCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);

        if (DeliverySettings.WebhookKeyOf(options.Value.WebhookSecret) is not { } key)
        {
            NotConfigured(logger, "Delivery:Resend:WebhookSecret");
            return new CallbackVerdict.Refused();
        }

        if (Single(callback, IdHeader) is not { Length: > 0 } id
            || Single(callback, TimestampHeader) is not { } timestamp
            || Single(callback, SignatureHeader) is not { } signatures
            || !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || !IsWithinTolerance(seconds)
            || !SignatureMatches(Signature(key, id, timestamp, callback.Body), signatures))
        {
            return new CallbackVerdict.Refused();
        }

        if (ProviderAnswers.JsonObjectOf(callback.Body) is not { } json || ProviderAnswers.StringOf(json, "type") is not { } type)
            return new CallbackVerdict.Malformed();
        if (!type.StartsWith(EmailEvents, StringComparison.Ordinal))
            return new CallbackVerdict.Ignored();
        if (type.Length > MaxTypeLength || id.Length > MaxIdentifierLength
            || !json.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || ProviderAnswers.StringOf(data, "email_id") is not { Length: > 0 and <= MaxIdentifierLength } emailId)
        {
            return new CallbackVerdict.Malformed();
        }

        DateTimeOffset? reportedAt = ProviderAnswers.StringOf(json, "created_at") is { } created
            && DateTimeOffset.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
                ? at.ToUniversalTime()
                : null;
        return new CallbackVerdict.Reported(new DeliveryStatus(ContactKind.Email, emailId, type, null, id, reportedAt));
    }

    /// <summary>
    /// Svix's signature: HMAC-SHA256 with <paramref name="key"/> over <c>{id}.{timestamp}.</c> and the body's bytes,
    /// unchanged, Base64.
    /// </summary>
    internal static string Signature(byte[] key, string id, string timestamp, byte[] body)
    {
        var prefix = Encoding.UTF8.GetBytes($"{id}.{timestamp}.");
        var content = new byte[prefix.Length + body.Length];
        prefix.CopyTo(content, 0);
        body.CopyTo(content, prefix.Length);
        return Convert.ToBase64String(HMACSHA256.HashData(key, content));
    }

    /// <summary>Whether one <c>v1,</c> entry of the space-delimited header is <paramref name="expected"/>, each compared in constant time.</summary>
    internal static bool SignatureMatches(string expected, string header)
    {
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var matched = false;
        foreach (var entry in header.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (entry.StartsWith(SignatureVersion, StringComparison.Ordinal)
                && CryptographicOperations.FixedTimeEquals(expectedBytes, Encoding.UTF8.GetBytes(entry[SignatureVersion.Length..])))
            {
                matched = true;
            }
        }

        return matched;
    }

    private bool IsWithinTolerance(long seconds)
    {
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        return Math.Abs((decimal)now - seconds) <= (decimal)Tolerance.TotalSeconds;
    }

    /// <summary>The header's one value, or null when it is absent or given more than once.</summary>
    private static string? Single(DeliveryCallback callback, string header) =>
        callback.Headers.TryGetValue(header, out var values) && values.Count == 1 ? values[0] : null;

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A Resend delivery status callback was refused: {Setting} is not set")]
    private static partial void NotConfigured(ILogger logger, string setting);
}
