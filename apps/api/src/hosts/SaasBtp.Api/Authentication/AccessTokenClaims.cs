using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;

namespace SaasBtp.Api.Authentication;

/// <summary>
/// The checks of ADR-ARCH-038 decision 1 and ADR-ARCH-043 decision 1 the JWT bearer handler has no
/// parameter for, run once it has validated the signature, the type, the issuer, the audience and the
/// expiry; then the session's (ADR-ARCH-043 decision 2).
/// </summary>
internal static class AccessTokenClaims
{
    /// <summary>The subject, read without claim mapping (decision 3).</summary>
    public const string Subject = "sub";

    /// <summary>The session, the identity host's authorization (ADR-ARCH-044 decision 1).</summary>
    public const string Session = "sid";

    public const string IssuedAt = "iat";

    public const string Anonymous = "is_anonymous";

    /// <summary>
    /// Refuses the token, or reads its session: once per request, after the validation and before the
    /// authorization. A read that fails throws: the handler rethrows it, and the request is answered 500.
    /// </summary>
    public static async Task CheckAsync(TokenValidatedContext context)
    {
        var services = context.HttpContext.RequestServices;
        var refusal = Refusal(
            context.SecurityToken as JsonWebToken, context.Principal, services.GetRequiredService<TimeProvider>().GetUtcNow());
        refusal ??= await SessionRefusalAsync(context, services.GetRequiredService<SessionCheck>());

        if (refusal is not null)
        {
            context.Fail(new AccessTokenRefusedException(refusal));
        }
    }

    /// <summary>The <c>sub</c> of an authenticated principal, when it is a UUID.</summary>
    public static Guid? SubjectOf(ClaimsPrincipal? principal) => IdentifierOf(principal, Subject);

    /// <summary>The <c>sid</c> of an authenticated principal, when it is a UUID.</summary>
    public static Guid? SessionOf(ClaimsPrincipal? principal) => IdentifierOf(principal, Session);

    /// <summary>The <c>iat</c> of a principal, when it carries one in whole seconds.</summary>
    public static DateTimeOffset? IssuedAtOf(ClaimsPrincipal principal) =>
        long.TryParse(principal.FindFirst(IssuedAt)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
        && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;

    private static Guid? IdentifierOf(ClaimsPrincipal? principal, string claim) =>
        principal?.Identity?.IsAuthenticated == true
        && Guid.TryParseExact(principal.FindFirst(claim)?.Value, "D", out var identifier)
            ? identifier
            : null;

    private static async Task<string?> SessionRefusalAsync(TokenValidatedContext context, SessionCheck sessions)
    {
        if (SubjectOf(context.Principal) is not { } subject)
        {
            return "sub not a UUID";
        }

        if (SessionOf(context.Principal) is not { } session)
        {
            return "sid not a UUID";
        }

        return await sessions.IsActiveAsync(session, subject, context.HttpContext.RequestAborted)
            ? null
            : "session not active";
    }

    private static string? Refusal(JsonWebToken? token, ClaimsPrincipal? principal, DateTimeOffset now)
    {
        if (token is null || principal is null)
        {
            return "not a JSON web token";
        }

        // The handler accepts a token one of whose audiences is the API's; the identity host's tokens carry
        // exactly one (ADR-ARCH-043 decision 1).
        if (token.Audiences.Count() != 1)
        {
            return "more than one audience";
        }

        if (!token.TryGetPayloadValue<long>(IssuedAt, out var issuedAt))
        {
            return "no iat";
        }

        // A token issued later than now, beyond the skew, would make the lifetime bound and the
        // recent-token bound of decision 6 meaningless: its exp could be any time after now.
        if (issuedAt > now.ToUnixTimeSeconds() + (long)AccessTokenAuthentication.ClockSkew.TotalSeconds)
        {
            return "iat in the future";
        }

        // The handler has already required exp. Int128, so that no pair of claims overflows the
        // difference past the bound.
        if (!token.TryGetPayloadValue<long>("exp", out var expires)
            || (Int128)expires - issuedAt > (long)AccessTokenAuthentication.MaximumLifetime.TotalSeconds)
        {
            return "lifetime over one hour";
        }

        if (string.Equals(principal.FindFirst(Anonymous)?.Value, "true", StringComparison.OrdinalIgnoreCase))
        {
            return "anonymous session";
        }

        return null;
    }
}

/// <summary>A token refused by a check of <see cref="AccessTokenClaims"/>, with its fixed reason.</summary>
internal sealed class AccessTokenRefusedException : Exception
{
    public AccessTokenRefusedException()
        : this("refused")
    {
    }

    public AccessTokenRefusedException(string reason)
        : base(reason) => Reason = reason;

    public AccessTokenRefusedException(string reason, Exception innerException)
        : base(reason, innerException) => Reason = reason;

    public string Reason { get; }
}
