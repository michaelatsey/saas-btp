using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Delivery;

/// <summary>
/// The SMS adapter, on Twilio Programmable SMS (ADR-ARCH-045 decision 2): one of the two pieces of
/// code that know a provider.
/// </summary>
/// <remarks>
/// <para>
/// Written from Twilio's documentation, read on 2026-11-29. The request
/// (https://www.twilio.com/docs/messaging/api/message-resource, "Create a Message resource",
/// dateModified 2026-03-09): <c>POST https://api.twilio.com/2010-04-01/Accounts/{AccountSid}/Messages.json</c>,
/// <c>application/x-www-form-urlencoded</c>, with <c>To</c> ("in E.164 format"), <c>From</c> (an
/// "alphanumeric sender ID" is one) and <c>Body</c> ("up to 1,600 characters"). Its authentication
/// (https://www.twilio.com/docs/usage/requests-to-twilio, dateModified 2026-09-28): HTTP Basic, "Use
/// your API key SID as the username and your API key secret as the password". Its answer
/// (https://www.twilio.com/docs/usage/twilios-response, dateModified 2026-07-20): "201 Created", the
/// new resource, whose <c>sid</c> has the pattern <c>^(SM|MM)[0-9a-fA-F]{32}$</c>; an exception's JSON
/// holds <c>status</c>, <c>message</c>, <c>code</c> and <c>more_info</c>.
/// </para>
/// <para>
/// A success is a 2xx whose <c>sid</c> has that pattern, the identifier returned; any other answer is
/// a failed send (<see cref="ProviderAnswers"/>). Of an error, only the integer <c>code</c> is read,
/// for the log: its <c>message</c> can quote the number.
/// </para>
/// <para>
/// A 429 is a refused send (#489): "Requests that receive 429 responses aren't processed and are safe to
/// retry after backing off" (https://www.twilio.com/docs/api/errors/20429, read on 2026-12-22), so no
/// message exists. As with every status, one whose body is lost stays an unavailable send.
/// </para>
/// <para>
/// With the Auth Token that verifies the callbacks set, and the <c>Messages</c> group that gives the identity host's
/// origin, each request also carries <c>StatusCallback</c>, the host's own endpoint (#265, ADR-ARCH-075): "provide
/// your status callback URL in the StatusCallback parameter of each message for which you want to track the
/// MessageStatus" (https://www.twilio.com/docs/messaging/guides/track-outbound-message-status, dateModified
/// 2026-03-09). Without either, no callback could be verified, and the request carries none.
/// </para>
/// </remarks>
internal sealed partial class TwilioSms(HttpClient client, IOptions<TwilioOptions> options, IOptions<MessagesOptions> messages)
{
    /// <summary>The name of its <see cref="HttpClient"/>.</summary>
    public const string ClientName = "Delivery.Twilio";

    /// <summary>Twilio's API (https://www.twilio.com/docs/messaging/api/message-resource).</summary>
    public static readonly Uri ProviderAddress = new("https://api.twilio.com");

    /// <summary>The address requests are sent to: Twilio's, or a Development loopback setting.</summary>
    public Uri Endpoint => DeliverySettings.EndpointOf(options.Value.BaseAddress, ProviderAddress);

    /// <summary>Whether its settings are set (the host refuses to start with them partly set or invalid).</summary>
    public bool IsConfigured => !options.Value.IsUnset;

    /// <summary>Sends <paramref name="body"/> to <paramref name="to"/>, a number in E.164.</summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public async Task<ChannelAnswer> SendAsync(string to, string body, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var path = "2010-04-01/Accounts/" + Uri.EscapeDataString(settings.AccountSid!) + "/Messages.json";
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Endpoint, path));
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.ApiKeySid + ":" + settings.ApiKeySecret)));
        List<KeyValuePair<string, string>> fields =
        [
            new("To", to),
            new("From", settings.SenderId!),
            new("Body", body),
        ];
        if (StatusCallback(settings, messages.Value) is { } statusCallback)
            fields.Add(new("StatusCallback", statusCallback));
        request.Content = new FormUrlEncodedContent(fields);

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            // Once the caller has cancelled, whatever ended the request is the caller's cancellation.
            cancellationToken.ThrowIfCancellationRequested();
            return ProviderAnswers.Unanswered(exception);
        }

        using (response)
        {
            JsonElement? json;
            try
            {
                json = await ReadJsonAsync(response, cancellationToken);
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException)
            {
                // Once the caller has cancelled, whatever ended the request is the caller's cancellation.
                cancellationToken.ThrowIfCancellationRequested();
                return ProviderAnswers.Unanswered(exception, (int)response.StatusCode);
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                return ProviderAnswers.Refused(response.StatusCode, CodeOf(json));

            if (!response.IsSuccessStatusCode)
                return ProviderAnswers.Failed(response.StatusCode, CodeOf(json));

            return json is { } answer
                && ProviderAnswers.StringOf(answer, "sid") is { } sid
                && MessageSid().IsMatch(sid)
                    ? ProviderAnswers.Sent(sid, response.StatusCode)
                    : ProviderAnswers.WithoutIdentifier(response.StatusCode);
        }
    }

    /// <summary>
    /// The URL Twilio posts the message's statuses to: the identity origin and the SMS callbacks' path, which
    /// <see cref="TwilioStatusCallback"/> verifies; or null without the Auth Token or a valid <c>Messages</c> group.
    /// </summary>
    internal static string? StatusCallback(TwilioOptions twilio, MessagesOptions messages) =>
        string.IsNullOrEmpty(twilio.AuthToken) || TwilioStatusCallback.OriginOf(messages) is not { } origin
            ? null
            : origin + DeliveryCallbackPaths.Sms;

    /// <summary>
    /// The answer's JSON object, or null when it has none: its bytes parsed as UTF-8 JSON (RFC 8259
    /// section 8.1), whatever charset its <c>Content-Type</c> names, so that no answer's text makes a
    /// send throw (diff review of #264, D1).
    /// </summary>
    private static async Task<JsonElement?> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        ProviderAnswers.JsonObjectOf(await response.Content.ReadAsByteArrayAsync(cancellationToken));

    /// <summary>Twilio's integer error <c>code</c>, if the answer holds one, read with <c>TryGetInt32</c>, which cannot throw.</summary>
    private static int? CodeOf(JsonElement? json) =>
        json is { } answer && answer.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number
            && code.TryGetInt32(out var value)
            ? value
            : null;

    [GeneratedRegex(@"^(SM|MM)[0-9a-fA-F]{32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex MessageSid();
}
