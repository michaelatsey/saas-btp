using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace SaasBtp.Identity.Adapters.Delivery;

/// <summary>
/// The e-mail adapter, on Resend (ADR-ARCH-045 decision 3): one of the two pieces of code that know a
/// provider.
/// </summary>
/// <remarks>
/// <para>
/// Written from Resend's documentation, read on 2026-11-29. The request
/// (https://resend.com/docs/api-reference/emails/send-email): <c>POST https://api.resend.com/emails</c>,
/// JSON, with <c>from</c> (<c>Name &lt;email@example.com&gt;</c> accepted), <c>to</c> (an array of
/// addresses), <c>subject</c> and <c>text</c>, "The plain text version of the message". Its
/// authentication and headers (https://resend.com/docs/api-reference/introduction):
/// <c>Authorization: Bearer re_...</c>, and "All API requests must include a <c>User-Agent</c> header.
/// Requests without this header will be rejected with a <c>403</c>". Its answer: <c>200</c>
/// "Successful request." with <c>{"id": "..."}</c>, whose form is not documented.
/// </para>
/// <para>
/// The body #263 renders (plain text, paragraphs separated by a blank line, the stop-link sentence
/// before the footer) is sent as <c>text</c> alone, unchanged, with no <c>html</c>, by the
/// maintainer's decision of 2026-11-29. Resend's pages do not state what it does with <c>text</c>
/// when no <c>html</c> is given.
/// </para>
/// <para>
/// A success is a 2xx with a non-empty <c>id</c>, the identifier returned; any other answer is a
/// failed send (<see cref="ProviderAnswers"/>). An error's body is not read: its fields are not
/// documented.
/// </para>
/// </remarks>
internal sealed class ResendEmail(HttpClient client, IOptions<ResendOptions> options)
{
    /// <summary>The name of its <see cref="HttpClient"/>.</summary>
    public const string ClientName = "Delivery.Resend";

    /// <summary>The <c>User-Agent</c> every request carries.</summary>
    public const string UserAgent = "SaasBtp.Identity";

    /// <summary>Resend's API (https://resend.com/docs/api-reference/introduction).</summary>
    public static readonly Uri ProviderAddress = new("https://api.resend.com");

    /// <summary>The address requests are sent to: Resend's, or a Development loopback setting.</summary>
    public Uri Endpoint => DeliverySettings.EndpointOf(options.Value.BaseAddress, ProviderAddress);

    /// <summary>Whether its settings are set (the host refuses to start with them partly set or invalid).</summary>
    public bool IsConfigured => !options.Value.IsUnset;

    /// <summary>Sends an e-mail of <paramref name="subject"/> and plain-text <paramref name="text"/> to <paramref name="to"/>.</summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public async Task<ChannelAnswer> SendAsync(string to, string subject, string text, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Endpoint, "emails"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue(UserAgent, null));
        request.Content = JsonContent.Create(new SendEmail(settings.From!, [to], subject, text));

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
            if (!response.IsSuccessStatusCode)
                return ProviderAnswers.Failed(response.StatusCode);

            byte[] answer;
            try
            {
                // Read as bytes and parsed as UTF-8 JSON, whatever charset the answer names (D1).
                answer = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException)
            {
                // Once the caller has cancelled, whatever ended the request is the caller's cancellation.
                cancellationToken.ThrowIfCancellationRequested();
                return ProviderAnswers.Unanswered(exception, (int)response.StatusCode);
            }

            return IdOf(answer) is { } id
                ? ProviderAnswers.Sent(id, response.StatusCode)
                : ProviderAnswers.WithoutIdentifier(response.StatusCode);
        }
    }

    /// <summary>The non-empty <c>id</c> of a JSON answer, or null.</summary>
    private static string? IdOf(byte[] answer) =>
        ProviderAnswers.JsonObjectOf(answer) is { } json
        && ProviderAnswers.StringOf(json, "id") is { Length: > 0 } id
            ? id
            : null;

    /// <summary>The body of a send, its fields named as Resend documents them.</summary>
    private sealed record SendEmail(
        [property: JsonPropertyName("from")] string From,
        [property: JsonPropertyName("to")] string[] To,
        [property: JsonPropertyName("subject")] string Subject,
        [property: JsonPropertyName("text")] string Text);
}
