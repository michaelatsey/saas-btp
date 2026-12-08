using System.Net;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The Turnstile check of a code request (ADR-ARCH-055 decision 1): the token the widget gave the
/// person, verified with Cloudflare's Siteverify before anything is counted or sent. A port of the
/// Features project, since the handlers cannot reach the Adapters that implement it (ADR-ARCH-034
/// decision 1).
/// </summary>
/// <remarks>
/// <para>
/// The verifier holds no transaction and writes nothing: an endpoint verifies the token before it
/// opens any unit of work, then records it with <see cref="ITurnstileTokenStore.TryAcceptAsync"/>, in a
/// unit of work committed before the per-IP permit and any code challenge row, which accepts it once
/// (ADR-ARCH-057 decision 5 (b); F6 of #270). On <see cref="TurnstileVerdict.Refused"/> the endpoint
/// counts and sends nothing (ADR-ARCH-055 decision 1).
/// </para>
/// <para>
/// It takes no contact, and refuses with one value whatever the cause, so that no caller can answer
/// differently by cause or by contact (BP002-R2, contract.md §4).
/// </para>
/// <para>
/// The identity host does not register the Identity module while it generates its OpenAPI document
/// (ADR-ARCH-057 decision 9): an endpoint resolves this port inside its exception boundary, from the
/// request's services, so that the document does not read it as the request's body and a host without
/// it answers the endpoint's own 500.
/// </para>
/// </remarks>
internal interface ITurnstileVerifier
{
    /// <summary>
    /// Verifies <paramref name="token"/> with Siteverify: one attempt, and one retry with the same
    /// idempotency key when the first fails; refused when both fail (fail closed).
    /// </summary>
    /// <param name="token">The widget's token, as the request carried it; missing when null or blank.</param>
    /// <param name="action">The request's action, which the widget's answer must carry.</param>
    /// <param name="remoteIp">
    /// The client's address, from the known proxy only (ADR-ARCH-055 decision 7); a check without it is
    /// refused.
    /// </param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns><see cref="TurnstileVerdict.Passed"/>, or <see cref="TurnstileVerdict.Refused"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="action"/> is null or blank: a caller's defect.</exception>
    Task<TurnstileVerdict> VerifyAsync(string? token, string action, IPAddress? remoteIp, CancellationToken cancellationToken = default);
}

/// <summary>The verdict of a Turnstile check: one refusal, whatever its cause.</summary>
internal enum TurnstileVerdict
{
    /// <summary>The token was refused, Siteverify could not be reached, or the request lacked what it needs.</summary>
    Refused = 0,

    /// <summary>Siteverify accepted the token for the configured hostname and the request's action.</summary>
    Passed = 1,
}
