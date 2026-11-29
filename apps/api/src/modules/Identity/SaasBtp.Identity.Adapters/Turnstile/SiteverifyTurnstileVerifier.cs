using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Turnstile;

/// <summary>
/// The Turnstile check through Cloudflare's Siteverify (ADR-ARCH-055 decision 1), as Cloudflare's
/// "Validate the token" page states it, read on 2026-11-29
/// (https://developers.cloudflare.com/turnstile/get-started/server-side-validation/): a form posted
/// with <c>secret</c>, <c>response</c>, <c>remoteip</c> and <c>idempotency_key</c>, "A UUID you
/// generate to safely retry validation requests"; a token is at most 2048 characters; the answer's
/// <c>success</c>, <c>hostname</c> and <c>action</c> are checked ("Validate the action and hostname
/// when specified").
/// </summary>
/// <remarks>
/// <para>
/// One attempt, then, when it fails, one retry with the same idempotency key; a second failure is a
/// refusal (fail closed). An attempt fails when it outlasts <see cref="TurnstileOptions.AttemptTimeout"/>,
/// cannot reach Siteverify, answers a redirect (the named client follows none) or a 5xx, answers a body
/// that is not Siteverify's or is over the named client's 64 KB buffer, or answers <c>internal-error</c>
/// ("retry the request"). A readable answer that does not pass is refused at once, a 4xx carrying a
/// Siteverify refusal included, as Cloudflare answers a missing or invalid secret; a 4xx carrying
/// anything else is a failed attempt.
/// </para>
/// <para>
/// It writes nothing and holds no transaction. A refusal is logged with a fixed cause of this module's
/// own; nothing Cloudflare sends back, and neither the token, the secret nor the address, is logged. An
/// answer that blames the secret is also logged at Error. An IPv4-mapped IPv6 address is sent as IPv4.
/// </para>
/// </remarks>
internal sealed partial class SiteverifyTurnstileVerifier(
    IHttpClientFactory clients,
    IOptions<TurnstileOptions> options,
    ILogger<SiteverifyTurnstileVerifier> logger) : ITurnstileVerifier
{
    /// <summary>The named client's name.</summary>
    public const string ClientName = "Siteverify";

    /// <summary>The longest token Siteverify takes ("Maximum length: 2048 characters").</summary>
    public const int MaxTokenLength = 2048;

    /// <summary>The largest answer the named client buffers: a Siteverify answer is a few hundred bytes.</summary>
    public const int MaxAnswerSize = 64 * 1024;

    /// <summary>Cloudflare's Siteverify endpoint.</summary>
    public static readonly Uri Endpoint = new("https://challenges.cloudflare.com/turnstile/v0/siteverify");

    /// <summary>The settings, read, and so validated, when the verifier is first resolved.</summary>
    private readonly TurnstileOptions _settings = options.Value;

    /// <inheritdoc />
    public async Task<TurnstileVerdict> VerifyAsync(string? token, string action, IPAddress? remoteIp, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);

        if (string.IsNullOrWhiteSpace(token))
            return Refuse(RefusalCause.MissingToken);
        if (token.Length > MaxTokenLength)
            return Refuse(RefusalCause.TokenTooLong);
        if (remoteIp is null)
            return Refuse(RefusalCause.NoClientAddress);

        var settings = _settings;
        var client = clients.CreateClient(ClientName);
        KeyValuePair<string, string>[] form =
        [
            new("secret", settings.SecretKey),
            new("response", token),
            // An IPv4 client seen through a dual-stack socket is sent as the IPv4 address Cloudflare saw.
            new("remoteip", (remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp).ToString()),
            new("idempotency_key", Guid.NewGuid().ToString("D", CultureInfo.InvariantCulture)),
        ];

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var (answer, failure) = await AttemptAsync(client, form, settings.AttemptTimeout, cancellationToken).ConfigureAwait(false);
            if (answer is not null)
                return Decide(answer, settings.Hostname, action);

            AttemptFailed(logger, attempt, failure);
        }

        return Refuse(RefusalCause.Unavailable);
    }

    /// <summary>One attempt: Siteverify's answer, or why there is none to read.</summary>
    private static async Task<(SiteverifyAnswer? Answer, AttemptFailure Failure)> AttemptAsync(
        HttpClient client, KeyValuePair<string, string>[] form, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attempt.CancelAfter(timeout);
        try
        {
            using var content = new FormUrlEncodedContent(form);
            using var response = await client.PostAsync(Endpoint, content, attempt.Token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode && status is < 400 or >= 500)
                return (null, AttemptFailure.Status);

            // Read as bytes and parsed as UTF-8, JSON's encoding (RFC 8259 §8.1): the answer's Content-Type
            // charset, which ReadFromJsonAsync would honour and may reject, plays no part.
            var body = await ReadBoundedAsync(response.Content, attempt.Token).ConfigureAwait(false);
            if (body is null)
                return (null, AttemptFailure.Oversized);
            var answer = JsonSerializer.Deserialize<SiteverifyAnswer>(body);
            if (answer?.ErrorCodes?.Contains("internal-error", StringComparer.Ordinal) == true)
                return (null, AttemptFailure.InternalError);

            // Siteverify answers a missing or invalid secret with 400 and its own body (observed on
            // 2026-11-29): a 4xx is read, but only as a refusal; anything else it carries is a failed
            // attempt, so that a non-2xx answer can never pass a token.
            if (!response.IsSuccessStatusCode)
                return answer?.Success == false ? (answer, default) : (null, AttemptFailure.Status);
            if (answer?.Success is null)
                return (null, AttemptFailure.Unreadable);

            return (answer, default);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, AttemptFailure.Timeout);
        }
        catch (HttpRequestException)
        {
            return (null, AttemptFailure.Unreachable);
        }
        catch (JsonException)
        {
            return (null, AttemptFailure.Unreadable);
        }
    }

    /// <summary>
    /// The answer's bytes, at most <see cref="MaxAnswerSize"/>, or null when it is longer: by its
    /// Content-Length, or by reading one byte past the bound, whatever the content's own buffering.
    /// </summary>
    private static async Task<byte[]?> ReadBoundedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > MaxAnswerSize)
            return null;

        var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            var buffer = new byte[MaxAnswerSize + 1];
            var read = 0;
            int count;
            while (read < buffer.Length && (count = await stream.ReadAsync(buffer.AsMemory(read), cancellationToken).ConfigureAwait(false)) > 0)
                read += count;

            return read > MaxAnswerSize ? null : buffer[..read];
        }
    }

    /// <summary>A readable answer passes only with success, the identity host's hostname and the request's action.</summary>
    private TurnstileVerdict Decide(SiteverifyAnswer answer, string hostname, string action)
    {
        if (answer.Success != true)
            return Refuse(CauseOf(answer.ErrorCodes ?? []));
        if (!string.Equals(answer.Hostname, hostname, StringComparison.OrdinalIgnoreCase))
            return Refuse(RefusalCause.HostnameMismatch);
        if (answer.Action is null || !string.Equals(answer.Action, action, StringComparison.Ordinal))
            return Refuse(RefusalCause.ActionMismatch);

        return TurnstileVerdict.Passed;
    }

    /// <summary>
    /// Cloudflare's error codes mapped to a fixed cause; a code this module does not know is
    /// <see cref="RefusalCause.Other"/>. A secret error comes first, whatever token error the answer also
    /// carries, so that a broken secret always reaches the alerts.
    /// </summary>
    private static RefusalCause CauseOf(string[] codes) =>
        codes.Any(code => code is "missing-input-secret" or "invalid-input-secret") ? RefusalCause.SecretRejected
        : codes.Contains("invalid-input-response", StringComparer.Ordinal) ? RefusalCause.InvalidToken
        : codes.Contains("timeout-or-duplicate", StringComparer.Ordinal) ? RefusalCause.ExpiredOrDuplicate
        : codes.Contains("missing-input-response", StringComparer.Ordinal) ? RefusalCause.MissingToken
        : codes.Contains("bad-request", StringComparer.Ordinal) ? RefusalCause.BadRequest
        : RefusalCause.Other;

    private TurnstileVerdict Refuse(RefusalCause cause)
    {
        // A broken secret refuses every code request: it is logged at Error, so that it reaches the
        // alerts, and the check is refused as any other.
        if (cause == RefusalCause.SecretRejected)
            SecretRejected(logger);
        TurnstileRefused(logger, cause);
        return TurnstileVerdict.Refused;
    }

    [LoggerMessage(EventId = 1, EventName = "TurnstileRefused", Level = LogLevel.Information, Message = "A Turnstile check was refused: {Cause}.")]
    private static partial void TurnstileRefused(ILogger logger, RefusalCause cause);

    [LoggerMessage(EventId = 3, EventName = "SiteverifySecretRejected", Level = LogLevel.Error, Message = "Siteverify rejected the Turnstile secret key: every code request is refused until Turnstile:SecretKey is corrected.")]
    private static partial void SecretRejected(ILogger logger);

    [LoggerMessage(EventId = 2, EventName = "SiteverifyAttemptFailed", Level = LogLevel.Warning, Message = "Siteverify attempt {Attempt} failed: {Failure}.")]
    private static partial void AttemptFailed(ILogger logger, int attempt, AttemptFailure failure);

    /// <summary>Why a check was refused, in this module's own terms: never a string Cloudflare sent.</summary>
    internal enum RefusalCause
    {
        MissingToken,
        TokenTooLong,
        NoClientAddress,
        InvalidToken,
        ExpiredOrDuplicate,
        SecretRejected,
        BadRequest,
        HostnameMismatch,
        ActionMismatch,
        Unavailable,
        Other,
    }

    /// <summary>Why an attempt left no answer to read.</summary>
    internal enum AttemptFailure
    {
        Timeout,
        Unreachable,
        Status,
        Unreadable,
        Oversized,
        InternalError,
    }

    /// <summary>The fields of Siteverify's answer this check reads.</summary>
    private sealed record SiteverifyAnswer(
        [property: JsonPropertyName("success")] bool? Success,
        [property: JsonPropertyName("hostname")] string? Hostname,
        [property: JsonPropertyName("action")] string? Action,
        [property: JsonPropertyName("error-codes")] string[]? ErrorCodes);
}
