using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Delivery;

/// <summary>
/// Twilio's delivery status callbacks (#265, ADR-ARCH-075): verified with the account's primary Auth Token, as
/// Twilio documents its default signature, then read into a status. One of the pieces of code that know a provider
/// (ADR-ARCH-045 decision 1).
/// </summary>
/// <remarks>
/// <para>
/// Written from Twilio's documentation, read on 2026-12-18. The signature
/// (https://www.twilio.com/docs/usage/security, "Validating requests", dateModified 2026-10-14): "Take the full URL of
/// the request URL you specify ... from the protocol (https...) through the end of the query string"; "sort all the
/// POST parameters alphabetically (using Unix-style case-sensitive sorting order)"; "append the variable name and
/// value (with no delimiters)"; "Sign the resulting string with HMAC-SHA1 using your AuthToken as the key"; "Base64-encode
/// the resulting hash value"; "make sure you are using your primary AuthToken as the key". A request a shared key
/// signed carries <c>X-Twilio-Webhooks-Signature-Settings</c>; "If the header is absent, your account auth token
/// signed the request" (https://www.twilio.com/docs/usage/webhooks/webhooks-security, dateModified 2026-11-18). Shared
/// keys are not used (ADR-ARCH-075), so such a request is refused. The callback
/// (https://www.twilio.com/docs/messaging/guides/track-outbound-message-status, dateModified 2026-03-09): a POST
/// <c>application/x-www-form-urlencoded</c> holding <c>MessageSid</c>, <c>MessageStatus</c> and, on a failure,
/// <c>ErrorCode</c>; the sid has the pattern <c>^(SM|MM)[0-9a-fA-F]{32}$</c>
/// (https://www.twilio.com/docs/messaging/api/message-resource).
/// </para>
/// <para>
/// The URL Twilio signed is the one <see cref="TwilioSms"/> gives it, the identity origin and the SMS callbacks'
/// path, followed by the query string as received: the host behind its proxy does not see that URL, and rebuilds it
/// from its settings. The form's media type is compared, not the whole header, so that a <c>charset</c> parameter is
/// accepted. A field given twice is refused: a status callback gives each once. The signatures are compared in
/// constant time. Nothing of the callback is logged.
/// </para>
/// </remarks>
internal sealed partial class TwilioStatusCallback(
    IOptions<TwilioOptions> options, IOptions<MessagesOptions> messages, ILogger<TwilioStatusCallback> logger)
{
    /// <summary>The header of Twilio's signature.</summary>
    public const string SignatureHeader = "X-Twilio-Signature";

    /// <summary>The header of a request a shared key signed.</summary>
    public const string SharedKeyHeader = "X-Twilio-Webhooks-Signature-Settings";

    private const string FormMediaType = "application/x-www-form-urlencoded";

    private const int MaxStatusLength = 64;

    private const int MaxErrorCodeLength = 16;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Verifies and reads <paramref name="callback"/>.</summary>
    public CallbackVerdict Read(DeliveryCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);

        var authToken = options.Value.AuthToken;
        if (string.IsNullOrEmpty(authToken))
        {
            NotConfigured(logger, "Delivery:Twilio:AuthToken");
            return new CallbackVerdict.Refused();
        }

        if (OriginOf(messages.Value) is not { } origin)
        {
            NotConfigured(logger, "Messages");
            return new CallbackVerdict.Refused();
        }

        if (callback.Headers.ContainsKey(SharedKeyHeader)
            || !callback.Headers.TryGetValue(SignatureHeader, out var signatures) || signatures.Count != 1
            || !IsForm(callback.ContentType)
            || FormOf(callback.Body) is not { } form
            || !SignatureMatches(Signature(authToken, origin + DeliveryCallbackPaths.Sms + callback.Query, form), signatures[0]))
        {
            return new CallbackVerdict.Refused();
        }

        var fields = form.ToDictionary(field => field.Key, field => field.Value, StringComparer.Ordinal);
        if (!fields.TryGetValue("MessageSid", out var sid) || !MessageSid().IsMatch(sid)
            || !fields.TryGetValue("MessageStatus", out var status) || !IsStatus(status))
        {
            return new CallbackVerdict.Malformed();
        }

        string? errorCode = null;
        if (fields.TryGetValue("ErrorCode", out var code) && code.Length > 0)
        {
            if (code.Length > MaxErrorCodeLength || !code.All(char.IsAsciiDigit))
                return new CallbackVerdict.Malformed();
            errorCode = code;
        }

        return new CallbackVerdict.Reported(new DeliveryStatus(ContactKind.Phone, sid, status, errorCode, null, null));
    }

    /// <summary>
    /// Twilio's signature of a POST to <paramref name="url"/> with <paramref name="form"/>: the URL, then each field's
    /// name and value in Unix-style case-sensitive order, signed HMAC-SHA1 with <paramref name="authToken"/>, Base64.
    /// </summary>
    internal static string Signature(string authToken, string url, IEnumerable<KeyValuePair<string, string>> form)
    {
        var data = new StringBuilder(url);
        foreach (var (name, value) in form.OrderBy(field => field.Key, StringComparer.Ordinal))
            data.Append(name).Append(value);

#pragma warning disable CA5350 // HMAC-SHA1 is the algorithm Twilio documents for its signature, and the only one it uses with the Auth Token.
        return Convert.ToBase64String(HMACSHA1.HashData(Encoding.UTF8.GetBytes(authToken), Encoding.UTF8.GetBytes(data.ToString())));
#pragma warning restore CA5350
    }

    /// <summary>The identity host's origin, from a valid <c>Messages</c> group, or null without one.</summary>
    internal static string? OriginOf(MessagesOptions messages) =>
        messages.IsUnset
            ? null
            : MessageSettings.Create(messages.PlatformName, messages.OperatorPhone, messages.OperatorEmail, messages.IdentityOrigin) is { IsSuccess: true } settings
                ? settings.Value.IdentityOrigin
                : null;

    /// <summary>Whether two Base64 signatures are equal, compared in constant time.</summary>
    internal static bool SignatureMatches(string expected, string received) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(received));

    private static bool IsForm(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out var media)
        && string.Equals(media.MediaType, FormMediaType, StringComparison.OrdinalIgnoreCase);

    /// <summary>The form's fields, each given once, or null when the body is not UTF-8, gives a field twice or is beyond the reader's limits.</summary>
    private static List<KeyValuePair<string, string>>? FormOf(byte[] body)
    {
        string text;
        try
        {
            text = StrictUtf8.GetString(body);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> fields;
        try
        {
            using var reader = new FormReader(text);
            fields = reader.ReadForm();
        }
        catch (InvalidDataException)
        {
            // Beyond the reader's limits (1,024 fields): no status callback is.
            return null;
        }

        return fields.Values.Any(values => values.Count != 1)
            ? null
            : [.. fields.Select(field => new KeyValuePair<string, string>(field.Key, field.Value[0] ?? ""))];
    }

    /// <summary>1 to 64 printable ASCII characters other than a space, as Twilio's statuses are written.</summary>
    private static bool IsStatus(string status) =>
        status.Length is > 0 and <= MaxStatusLength && status.All(c => c is > ' ' and <= '~');

    [GeneratedRegex(@"^(SM|MM)[0-9a-fA-F]{32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex MessageSid();

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A Twilio delivery status callback was refused: {Setting} is not set")]
    private static partial void NotConfigured(ILogger logger, string setting);
}
