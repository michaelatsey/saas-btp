using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;

namespace SaasBtp.Identity.Authentication;

/// <summary>
/// The host's authentication of a signed-in person, and its fallback policy (ADR-ARCH-057 decisions 1, 3 and
/// 4, #274): the JWT bearer handler, in a scheme of its own, accepts only an access token this host issued for
/// the identity audience, of a session that is active.
/// </summary>
/// <remarks>
/// <para>
/// No scheme is the default: OpenIddict registers one, the operator console will add its cookie, and an
/// endpoint is a person's unless it says otherwise, by the fallback policy, which names this scheme. Every
/// anonymous endpoint says so with <c>AllowAnonymous</c>.
/// </para>
/// <para>
/// The authorization middleware authenticates the fallback policy's scheme on an anonymous endpoint too, to
/// fill the user in. There the handler reads no token: such an endpoint is answered the same with any token,
/// or while no session can be read.
/// </para>
/// <para>
/// The keys and the issuer are the server's own, read in process from the options it signs with, through the
/// accessor it reads them with, since an ephemeral key exists in that instance only. Only the public part of
/// a key is handed to the handler. They change at a restart only (ADR-ARCH-044 decision 6).
/// </para>
/// </remarks>
internal static class PersonAuthentication
{
    /// <summary>The scheme of a person's access token.</summary>
    public const string Scheme = "Person";

    /// <summary>The type of an access token (RFC 9068), which OpenIddict writes.</summary>
    private const string AccessTokenType = "at+jwt";

    /// <summary>The clock skew of ADR-ARCH-043 decision 1.1.</summary>
    public static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    /// <summary>The longest lifetime, <c>exp</c> minus <c>iat</c>, the host accepts (ADR-ARCH-043 decision 1.1).</summary>
    public static readonly TimeSpan MaximumLifetime = TimeSpan.FromHours(1);

    /// <summary>Registers the scheme, its session check and the fallback policy. Nothing else registers any of them.</summary>
    public static IServiceCollection AddPersonAuthentication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<SessionRead>();
        services.AddSingleton<ClientAddressProof>();
        services.AddAuthentication().AddJwtBearer(Scheme, _ => { });

        // Runs after the handler's own configuration from Authentication:Schemes:Person and replaces what it
        // reads: the token validation parameters and the events are set here alone, and an authority, whose
        // issuer and keys the handler would trust too, is cleared before the handler fetches from it.
        services.AddOptions<JwtBearerOptions>(Scheme)
            .Configure<IOptionsMonitor<OpenIddictServerOptions>, TimeProvider>((bearer, server, clock) =>
            {
                var options = server.CurrentValue;

                bearer.Authority = null;
                bearer.MetadataAddress = null!;
                bearer.Configuration = null;
                bearer.ConfigurationManager = null;
                bearer.MapInboundClaims = false;
                bearer.IncludeErrorDetails = false;
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = options.Issuer!.AbsoluteUri,
                    ValidateAudience = true,
                    ValidAudience = IdentityAudiences.Identity,
                    IgnoreTrailingSlashWhenValidatingAudience = false,
                    ValidTypes = [AccessTokenType],
                    ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
                    IssuerSigningKeys = [.. options.SigningCredentials.Select(credentials => PublicKey(credentials.Key))],
                    RequireSignedTokens = true,
                    RequireExpirationTime = true,
                    ValidateLifetime = true,
                    // On the host's clock, as every other time it reads.
                    LifetimeValidator = (_, expires, _, _) => expires is { } at && clock.GetUtcNow().UtcDateTime < at + ClockSkew,
                    NameClaimType = PersonTokenClaims.Subject,
                };
                bearer.Events = new JwtBearerEvents
                {
                    OnMessageReceived = SkipAnonymousAsync,
                    OnTokenValidated = PersonTokenClaims.CheckAsync,
                    OnChallenge = PersonTokenRefusal.LogAsync,
                };
            });

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder(Scheme).RequireAuthenticatedUser().Build());

        return services;
    }

    private static Task SkipAnonymousAsync(MessageReceivedContext context)
    {
        if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            context.NoResult();

        return Task.CompletedTask;
    }

    /// <summary>The public part of a signing key, under the same identifier.</summary>
    private static ECDsaSecurityKey PublicKey(SecurityKey key) =>
        key is ECDsaSecurityKey { ECDsa: { } ecdsa }
            ? new ECDsaSecurityKey(ECDsa.Create(ecdsa.ExportParameters(includePrivateParameters: false))) { KeyId = key.KeyId }
            : throw new InvalidOperationException("A signing key of the server is not an ECDSA key (ADR-ARCH-044 decision 1).");
}
