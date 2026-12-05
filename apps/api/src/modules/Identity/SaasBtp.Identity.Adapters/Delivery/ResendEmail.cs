using System.Net.Http.Headers;
using System.Security.Cryptography;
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

    /// <summary>The header of an idempotent send.</summary>
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>The longest idempotency key Resend takes.</summary>
    public const int MaxIdempotencyKeyLength = 256;

    /// <summary>The length of a payload's digest in a key: SHA-256 in hexadecimal.</summary>
    public const int PayloadDigestLength = 64;

    /// <summary>The longest idempotency scope: with <c>/</c> and the digest, the key is at most 256 characters.</summary>
    public const int MaxIdempotencyScopeLength = MaxIdempotencyKeyLength - 1 - PayloadDigestLength;

    /// <summary>Resend's API (https://resend.com/docs/api-reference/introduction).</summary>
    public static readonly Uri ProviderAddress = new("https://api.resend.com");

    /// <summary>The address requests are sent to: Resend's, or a Development loopback setting.</summary>
    public Uri Endpoint => DeliverySettings.EndpointOf(options.Value.BaseAddress, ProviderAddress);

    /// <summary>Whether its settings are set (the host refuses to start with them partly set or invalid).</summary>
    public bool IsConfigured => !options.Value.IsUnset;

    /// <summary>Sends an e-mail of <paramref name="subject"/> and plain-text <paramref name="text"/> to <paramref name="to"/>.</summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public Task<ChannelAnswer> SendAsync(string to, string subject, string text, CancellationToken cancellationToken) =>
        SendAsync(to, subject, text, idempotencyScope: null, cancellationToken);

    /// <summary>
    /// Sends an e-mail of <paramref name="subject"/> and plain-text <paramref name="text"/> to
    /// <paramref name="to"/>, idempotently within <paramref name="idempotencyScope"/> when one is given.
    /// </summary>
    /// <remarks>
    /// <para>
    /// With a scope, the request carries the <c>Idempotency-Key</c> header
    /// (https://resend.com/docs/dashboard/emails/idempotency-keys, read on 2026-12-05): 1 to 256
    /// characters, kept by Resend for 24 hours, within which a request with the same key and payload is
    /// answered as the first was without sending again, one with another payload refused 409
    /// (<c>invalid_idempotent_request</c>), and one while the first runs refused 409
    /// (<c>concurrent_idempotent_requests</c>), each a failed send here. Resend treats a request as the
    /// same only for the same key and the same payload (https://resend.com/blog/engineering-idempotency-keys).
    /// </para>
    /// <para>
    /// The key is the scope, <c>/</c>, then the SHA-256, in lower-case hexadecimal, of the exact JSON body
    /// sent (sender, recipient, subject and text): one key never carries two payloads, so that a send
    /// repeated after a setting changed goes under a new key instead of being refused (F3 of #269's diff
    /// review). Only the operator's alerts give a scope (ADR-ARCH-062); the delivery port's messages give
    /// none.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// <paramref name="idempotencyScope"/> is empty or longer than <see cref="MaxIdempotencyScopeLength"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public async Task<ChannelAnswer> SendAsync(string to, string subject, string text, string? idempotencyScope, CancellationToken cancellationToken)
    {
        if (idempotencyScope is { Length: 0 or > MaxIdempotencyScopeLength })
            throw new ArgumentException("An idempotency scope is 1 to 191 characters long.", nameof(idempotencyScope));

        var settings = options.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Endpoint, "emails"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue(UserAgent, null));
        var body = JsonSerializer.SerializeToUtf8Bytes(new SendEmail(settings.From!, [to], subject, text), JsonSerializerOptions.Web);
        if (idempotencyScope is not null)
            request.Headers.Add(IdempotencyKeyHeader, $"{idempotencyScope}/{Convert.ToHexStringLower(SHA256.HashData(body))}");
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };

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
