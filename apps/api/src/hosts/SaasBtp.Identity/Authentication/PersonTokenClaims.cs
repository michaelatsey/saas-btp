using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;

namespace SaasBtp.Identity.Authentication;

/// <summary>
/// The checks the JWT bearer handler has no parameter for, run once it has validated the signature, the type,
/// the issuer, the audience and the expiry: ADR-ARCH-043 decision 1.1's on the claims, the one audience of
/// ADR-ARCH-057 decision 1, then its decision 4's on the session.
/// </summary>
/// <remarks>
/// The claim checks repeat the API host's (<c>SaasBtp.Api/Authentication/AccessTokenClaims.cs</c>): the two
/// hosts share no project, and neither references the other.
/// </remarks>
internal static class PersonTokenClaims
{
    /// <summary>The account, read without claim mapping.</summary>
    public const string Subject = "sub";

    /// <summary>The session, OpenIddict's authorization (ADR-ARCH-044 decision 1).</summary>
    public const string Session = "sid";

    private const string IssuedAt = "iat";

    private const string Expires = "exp";

    private const string Anonymous = "is_anonymous";

    /// <summary>
    /// Refuses the token, or reads its session: once per request, after the validation and before the
    /// authorization. A read that fails throws: the handler rethrows it, and the request is answered 500.
    /// </summary>
    public static async Task CheckAsync(TokenValidatedContext context)
    {
        var services = context.HttpContext.RequestServices;
        var refusal = Refusal(context.SecurityToken as JsonWebToken, services.GetRequiredService<TimeProvider>().GetUtcNow());
        if (refusal is null)
        {
            var (account, session) = (IdentifierOf(context.Principal, Subject), IdentifierOf(context.Principal, Session));
            refusal = (account, session) switch
            {
                (null, _) => "sub not a UUID",
                (_, null) => "sid not a UUID",
                ({ } sub, { } sid) => await services.GetRequiredService<SessionRead>()
                    .IsActiveAsync(sid, sub, context.HttpContext.RequestAborted)
                    ? null
                    : "session not active",
            };
        }

        if (refusal is not null)
            context.Fail(new PersonTokenRefusedException(refusal));
    }

    private static string? Refusal(JsonWebToken? token, DateTimeOffset now)
    {
        if (token is null)
            return "not a JSON web token";

        // The handler accepts a token one of whose audiences is the identity one (ADR-ARCH-057 decision 1:
        // every access token carries exactly one).
        if (token.Audiences.Count() != 1)
            return "more than one audience";

        if (!token.TryGetPayloadValue<long>(IssuedAt, out var issuedAt))
            return "no iat";

        // A token issued later than now, beyond the skew, would make the bound on the lifetime meaningless.
        if (issuedAt > now.ToUnixTimeSeconds() + (long)PersonAuthentication.ClockSkew.TotalSeconds)
            return "iat in the future";

        // Int128, so that no pair of claims overflows the difference past the bound.
        if (!token.TryGetPayloadValue<long>(Expires, out var expires)
            || (Int128)expires - issuedAt > (long)PersonAuthentication.MaximumLifetime.TotalSeconds)
        {
            return "lifetime over one hour";
        }

        return token.TryGetClaim(Anonymous, out var anonymous) && string.Equals(anonymous.Value, "true", StringComparison.OrdinalIgnoreCase)
            ? "anonymous session"
            : null;
    }

    private static Guid? IdentifierOf(ClaimsPrincipal? principal, string claim) =>
        Guid.TryParseExact(principal?.FindFirst(claim)?.Value, "D", out var identifier) ? identifier : null;
}

/// <summary>A token refused by a check of <see cref="PersonTokenClaims"/>, with its fixed reason.</summary>
internal sealed class PersonTokenRefusedException : Exception
{
    public PersonTokenRefusedException()
        : this("refused")
    {
    }

    public PersonTokenRefusedException(string reason)
        : base(reason)
    {
    }

    public PersonTokenRefusedException(string reason, Exception innerException)
        : base(reason, innerException)
    {
    }
}
