using System.Globalization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Features;
using SaasBtp.Identity.Features.OperatorConsole;
using SaasBtp.Identity.Adapters.Persistence.Operators;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.OperatorConsole;

/// <summary>
/// The operator console's authentication (ADR-ARCH-050 decision 2, ADR-ARCH-057 decision 3, ADR-ARCH-074):
/// its two cookie schemes, its policy, the passkeys' relying party, and its ports. Registered with the
/// module's persistence only, since every console operation reads the database; nothing else registers any
/// of them. The host's fallback policy stays the person scheme's, so that no person endpoint reads these
/// cookies and no console endpoint reads a person's token.
/// </summary>
internal static class ConsoleRegistration
{
    /// <summary>The longest console session, from its sign-in (ADR-ARCH-050 decision 2).</summary>
    public static readonly TimeSpan MaximumSession = TimeSpan.FromHours(12);

    /// <summary>The inactivity that ends a console session (ADR-ARCH-050 decision 2).</summary>
    public static readonly TimeSpan Inactivity = TimeSpan.FromMinutes(30);

    /// <summary>The longest passkey ceremony, Identity's authenticator timeout.</summary>
    public static readonly TimeSpan Ceremony = TimeSpan.FromMinutes(5);

    public static IServiceCollection AddOperatorConsole(this IServiceCollection services)
    {
        // The keys that protect the two cookies live in memory and are lost at a restart, as the tickets are
        // (ADR-ARCH-074 decision 2): nothing of the console survives a restart, and no key ring is written to disk.
        services.AddDataProtection().UseEphemeralDataProtectionProvider();

        services.AddAuthentication()
            .AddCookie(ConsoleNames.Scheme)
            .AddCookie(IdentityConstants.TwoFactorUserIdScheme);

        services.AddOptions<CookieAuthenticationOptions>(ConsoleNames.Scheme)
            .Configure<TimeProvider>((options, clock) =>
            {
                Harden(options, ConsoleNames.SessionCookie, Inactivity, clock);
                options.SessionStore = new ConsoleTicketStore(clock);
                options.Events = new CookieAuthenticationEvents
                {
                    OnRedirectToLogin = Answer(StatusCodes.Status401Unauthorized),
                    OnRedirectToAccessDenied = Answer(StatusCodes.Status403Forbidden),
                    OnRedirectToLogout = Answer(StatusCodes.Status204NoContent),
                    OnRedirectToReturnUrl = Answer(StatusCodes.Status204NoContent),
                    OnSigningIn = context =>
                    {
                        context.Properties.IsPersistent = false;
                        context.Properties.Items[ConsoleTicketStore.SignedInItem] = clock.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);
                        return Task.CompletedTask;
                    },
                    OnValidatePrincipal = context => ValidateAsync(context, clock),
                };
            });

        // Identity's passkey ceremony keeps its state under the two-factor scheme, which the sign-in manager
        // names: a cookie of the console's own, deleted by the step that reads it. Its state stays in the
        // protected cookie, with no ticket in the host's memory, so that the anonymous options requests store
        // nothing there and cannot fill the session's store (ADR-ARCH-074 decision 2).
        services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.TwoFactorUserIdScheme)
            .Configure<TimeProvider>((options, clock) =>
            {
                Harden(options, ConsoleNames.CeremonyCookie, Ceremony, clock);
                options.Events = new CookieAuthenticationEvents
                {
                    OnRedirectToLogin = Answer(StatusCodes.Status401Unauthorized),
                    OnRedirectToAccessDenied = Answer(StatusCodes.Status403Forbidden),
                    OnSigningIn = context =>
                    {
                        context.Properties.IsPersistent = false;
                        return Task.CompletedTask;
                    },
                };
            });

        // The relying party is the identity host's own https origin, one configured value, not the request's
        // host or scheme (ADR-ARCH-074 decision 4), although the host reads the scheme from its known proxy
        // (ADR-ARCH-085). Without the Messages
        // settings no origin is accepted, and the console's endpoints answer 500 before any ceremony.
        services.AddOptions<IdentityPasskeyOptions>()
            .Configure<IMessageSettingsSource>((options, source) =>
            {
                var origin = source.Settings?.IdentityOrigin;
                options.ServerDomain = origin is null ? null : new Uri(origin).Host;
                options.ValidateOrigin = context => ValueTask.FromResult(
                    origin is not null && !context.CrossOrigin && string.Equals(context.Origin, origin, StringComparison.Ordinal));
            });

        // The policy alone: the host registers authorization's services (its person scheme's fallback
        // policy), so that the module's services stand outside a web host too.
        services.Configure<AuthorizationOptions>(options => options.AddPolicy(ConsoleNames.Policy, policy => policy
            .AddAuthenticationSchemes(ConsoleNames.Scheme)
            .RequireAuthenticatedUser()
            .RequireClaim(ConsoleNames.RoleClaim, ConsoleNames.OperatorRole)));

        services.AddSingleton<ConsoleChallenges>();
        services.AddScoped<IConsoleSignInStore, ConsoleSignInStore>();
        services.AddScoped<IOperatorEnrolmentStore, OperatorEnrolmentStore>();
        services.AddScoped<IConsolePageRenderer, RazorConsolePageRenderer>();
        return services;
    }

    /// <summary>
    /// A cookie that the <c>__Host-</c> prefix admits: <c>Secure</c> always, path <c>/</c>, no domain; and
    /// <c>HttpOnly</c>, <c>SameSite=Strict</c>, never persistent.
    /// </summary>
    private static void Harden(CookieAuthenticationOptions options, string name, TimeSpan lifetime, TimeProvider clock)
    {
        options.Cookie.Name = name;
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.Path = "/";
        options.Cookie.Domain = null;
        options.Cookie.IsEssential = true;
        options.Cookie.MaxAge = null;
        options.ExpireTimeSpan = lifetime;
        options.SlidingExpiration = false;
        options.TimeProvider = clock;
    }

    private static Func<RedirectContext<CookieAuthenticationOptions>, Task> Answer(int status) => context =>
    {
        context.Response.StatusCode = status;
        HardenedEndpoint.Harden(context.Response);
        return Task.CompletedTask;
    };

    /// <summary>
    /// Ends the session 12 hours after its sign-in; otherwise renews it, so that its 30 minutes count from this
    /// request and an idle period of 30 minutes ends it.
    /// </summary>
    private static async Task ValidateAsync(CookieValidatePrincipalContext context, TimeProvider clock)
    {
        var signedIn = context.Properties.Items.TryGetValue(ConsoleTicketStore.SignedInItem, out var value)
            && DateTimeOffset.TryParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
                ? at
                : (DateTimeOffset?)null;
        if (signedIn is not { } start || clock.GetUtcNow() >= start + MaximumSession)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(ConsoleNames.Scheme).ConfigureAwait(false);
            return;
        }

        context.ShouldRenew = true;
    }
}
