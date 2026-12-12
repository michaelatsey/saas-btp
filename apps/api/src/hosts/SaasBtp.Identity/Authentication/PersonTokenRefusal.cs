using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace SaasBtp.Identity.Authentication;

/// <summary>
/// Every 401 of the person scheme: a bare <c>WWW-Authenticate: Bearer</c> challenge, since
/// <c>IncludeErrorDetails</c> is off, and one log entry with its reason (ADR-ARCH-038 decision 4, which
/// ADR-ARCH-043 and ADR-ARCH-057 keep): no bearer token, the fixed reason of <see cref="PersonTokenClaims"/>,
/// or the type of the handler's exception. Never the token, a header value or an exception message.
/// </summary>
internal static partial class PersonTokenRefusal
{
    public static Task LogAsync(JwtBearerChallengeContext context)
    {
        var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger(typeof(PersonTokenRefusal).FullName!);

        var reason = context.AuthenticateFailure switch
        {
            null => "no bearer token",
            PersonTokenRefusedException refused => refused.Message,
            var failure => failure.GetType().Name,
        };
        Refused(logger, reason);

        return Task.CompletedTask;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Person token refused, answered 401: {Reason}")]
    private static partial void Refused(ILogger logger, string reason);
}
