using MicroKit.Persistence.EntityFrameworkCore;
using MicroKit.Persistence.EntityFrameworkCore.PostgreSql;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenIddict.EntityFrameworkCore.Models;
using OpenIddict.Server;
using SaasBtp.Identity.Adapters.AssistedPage;
using SaasBtp.Identity.Adapters.Caller;
using SaasBtp.Identity.Adapters.CheckPage;
using SaasBtp.Identity.Adapters.Codes;
using SaasBtp.Identity.Adapters.Contacts;
using SaasBtp.Identity.Adapters.Delivery;
using SaasBtp.Identity.Adapters.Notices;
using SaasBtp.Identity.Adapters.OperatorConsole;
using SaasBtp.Identity.Adapters.Persistence.Operators;
using SaasBtp.Identity.Adapters.Persistence.Notices;
using SaasBtp.Identity.Adapters.Limits;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Adapters.Persistence.Accounts;
using SaasBtp.Identity.Adapters.Persistence.CodeChallenges;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;
using SaasBtp.Identity.Adapters.Persistence.DeliveryStatuses;
using SaasBtp.Identity.Adapters.Persistence.Disputes;
using SaasBtp.Identity.Adapters.Persistence.Factors;
using SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;
using SaasBtp.Identity.Adapters.Persistence.Records;
using SaasBtp.Identity.Adapters.Persistence.Recoveries;
using SaasBtp.Identity.Adapters.Persistence.Sessions;
using SaasBtp.Identity.Adapters.Persistence.SignInCodes;
using SaasBtp.Identity.Adapters.Persistence.TurnstileTokens;
using SaasBtp.Identity.Adapters.Scheduling;
using SaasBtp.Identity.Adapters.SignIn;
using SaasBtp.Identity.Adapters.SignIn.Pages;
using SaasBtp.Identity.Adapters.StopPage;
using SaasBtp.Identity.Adapters.Turnstile;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features;
using SaasBtp.Identity.Features.Codes.Issue;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters;

/// <summary>
/// The single entry point of the Identity module (ADR-ARCH-034 §2): the identity host registers the
/// module and maps its routes through these two methods, called by type, and through nothing else.
/// The identity host is its only caller; the API host never references the module
/// (ADR-ARCH-042 decision 1, ADR-ARCH-058).
/// </summary>
public static class IdentityModule
{
    /// <summary>
    /// The connection string the module's context connects with, as <c>saasbtp_identity</c>
    /// (ADR-ARCH-053 decision 1). Its value is the identity host's own, from the <c>saas-btp-identity</c>
    /// Doppler project (ADR-ARCH-042 decision 1).
    /// </summary>
    private const string ConnectionStringName = "SaasBtp";

    /// <summary>
    /// Registers everything the Identity module needs, explicitly: no assembly scanning and no
    /// discovery by reflection.
    /// </summary>
    /// <remarks>
    /// <para>
    /// With the connection string <c>SaasBtp</c> set, it registers the module's context on the
    /// <c>identity</c> schema and its unit of work through the copied PostgreSQL provider without a
    /// subject: EF Core's automatic transactions are disabled, every command runs in the unit of work's
    /// transaction, and no transaction sets <c>app.user_id</c> (ADR-ARCH-053 decision 4). On that context
    /// it registers ASP.NET Core Identity's core with its EF Core stores, on schema version 3
    /// (ADR-ARCH-042 decision 2, ADR-ARCH-050), and OpenIddict's core with its EF Core stores, with
    /// <c>Guid</c> keys (ADR-ARCH-053 decision 2), its token, authorization and application stores replaced
    /// by the host's, which lock the rows of their bulk statements in ascending identifier and refuse the
    /// methods no unit of work calls (ADR-ARCH-061 decisions 1 and 3). The context is not pooled and its failures are not
    /// retried. It then registers the contact reader, scoped, built from the destination list and the
    /// container's <c>ILookupNormalizer.NormalizeEmail</c> (ADR-ARCH-052 decision 4), the accounts'
    /// repository, scoped, the accepted Turnstile tokens' store, scoped (ADR-ARCH-055 decision 1), and
    /// the daily ceiling's store, scoped (ADR-ARCH-055 decision 5), and the code challenges: their
    /// repository, the code hasher over Identity's <c>IPasswordHasher&lt;AccountUser&gt;</c> (ADR-ARCH-042
    /// decision 2) and the two code handlers, each scoped (#394), and the sign-in code request's units of
    /// work and handler, scoped (#395), the caller port, the signed-in person's sessions and the handlers of
    /// the signed-in operations, scoped (#274), the sign-in with a code, scoped (#272), the checks of a code's
    /// exchange and of a refresh, the end of the session 30 days after its sign-in, and the ending of the session of a redeemed token or code presented again, handlers added to the
    /// OpenIddict server the host registers (#272, #273, #357), with the <see cref="IExceptionHandler"/> that
    /// ends that session when the request's unit of work did not commit, called by the host's unit of work
    /// middleware (ADR-ARCH-061 decision 8), the notices' store
    /// and port, each scoped (#275, ADR-ARCH-066), and the providers' delivery status callbacks: their two readers and
    /// their port, singletons that read only settings, and the store that records a status, scoped (#265, ADR-ARCH-075).
    /// None of these opens a connection when it is registered or resolved.
    /// </para>
    /// <para>
    /// With it, the module also registers the identity host's scheduler, a hosted service that runs its
    /// jobs every minute on that clock, each in a unit of work of its own without a subject, its first
    /// run a minute after the start (contract.md §5): the revocation of the authorizations whose code was
    /// never exchanged (ADR-ARCH-059 decision 4), then, unless it failed in that run, OpenIddict's pruning
    /// (ADR-ARCH-053 decision 6, in batches that skip the rows another transaction holds, ADR-ARCH-061
    /// decision 4), then the expired Turnstile tokens' (ADR-ARCH-055 decision 1), then the operator's daily ceiling alerts
    /// (ADR-ARCH-062), the effects of the recoveries whose delay has passed (#282), the notices' retries and
    /// their operator alerts (#275, ADR-ARCH-066), the
    /// pruning of past days' counts (ADR-ARCH-062), and, last, the erasures of what no longer serves: code challenges,
    /// recovery waits, notices, delivery statuses, and the accounts' factor proofs, factor failures and ended
    /// recoveries (#406, ADR-ARCH-079). Later work adds a job with
    /// <c>AddScheduledJob</c>, <c>AddScheduledCall</c> for one that calls a service outside the database, or
    /// <c>AddScheduledBatch</c> for one whose items are each a unit of work of their own. The scheduler is not registered while the host generates its OpenAPI
    /// document, since the host does not call this method then.
    /// </para>
    /// <para>
    /// Without it, the module registers none of these: the identity host starts with no database
    /// (ADR-ARCH-018 decision 5), and its readiness check answers that the database is not reachable.
    /// The identity host does not call this method at all while it generates its OpenAPI document
    /// (ADR-ARCH-057 decision 9, <c>Program.cs</c>), so that no store, delivery adapter or Turnstile
    /// registration is made then.
    /// </para>
    /// <para>
    /// In both cases it registers the destination list of ADR-ARCH-055 decision 2, and the Turnstile
    /// verifier of ADR-ARCH-055 decision 1 with its settings and its named client, which needs a secret
    /// and no database. Both are read and validated when first resolved, never at start, so the host
    /// still starts with no setting.
    /// </para>
    /// <para>
    /// In both cases it also registers the system clock unless a clock is registered already, the per-IP
    /// limit on code requests, a singleton in memory on that clock (ADR-ARCH-055 decision 4), and the
    /// daily ceilings' settings, <c>CodeCeilings:Sms</c> and <c>CodeCeilings:Email</c>, checked when the
    /// host starts (ADR-ARCH-055 decision 5).
    /// </para>
    /// <para>
    /// In both cases it also registers the delivery port, its Twilio and Resend adapters, their
    /// settings, checked when the host starts, and their readiness check (ADR-ARCH-045). Those rules
    /// depend on the host's environment, which it reads from the configuration's <c>environment</c>
    /// key; the host refuses to start when that key and its own environment differ (<c>Program.cs</c>).
    /// </para>
    /// <para>
    /// In both cases it also registers the handler of the operator's contact information, which reads the
    /// <c>Messages</c> settings and needs no database (#393), and the Turnstile check page (#317): its handler, its
    /// return URIs, read from <c>CheckPage:ReturnUris</c> at each request, the widget's site key,
    /// <c>Turnstile:SiteKey</c>, read at each use, which the sign-in pages also read, and its rendering
    /// (ADR-ARCH-071). The redirect URIs the store holds, which the page refuses too, are read from the store with a
    /// database, and are none without.
    /// </para>
    /// </remarks>
    /// <param name="services">The identity host's service collection.</param>
    /// <param name="configuration">The identity host's configuration.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        return services.AddIdentityModule(configuration, EnvironmentOf(configuration));
    }

    /// <summary>
    /// What <see cref="AddIdentityModule(IServiceCollection, IConfiguration)"/> registers, for the
    /// environment named: the module's tests call it with the environment they need, sharing no state.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The configuration.</param>
    /// <param name="environmentName">The host's environment (<c>Development</c>, <c>Staging</c>, <c>Production</c>).</param>
    /// <returns>The same service collection.</returns>
    internal static IServiceCollection AddIdentityModule(
        this IServiceCollection services, IConfiguration configuration, string environmentName)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(environmentName);

        // The destination list of ADR-ARCH-055 decision 2, which every reading of a contact takes
        // (ADR-ARCH-052 decisions 1 and 4). Nothing else registers it or these options.
        services.AddOptions<ContactDestinationsOptions>()
            .Bind(configuration.GetSection(ContactDestinationsOptions.Section))
            .Validate(options => DestinationList.Create(options.Destinations).IsSuccess,
                "Contacts:Destinations must list at least one country calling code, each written + then its digits (+225).");
        services.AddSingleton(provider =>
            DestinationList.Create(provider.GetRequiredService<IOptions<ContactDestinationsOptions>>().Value.Destinations).Value);

        services.AddTurnstileVerifier(configuration);

        // The injected clock, the system's unless the host or a test registered one first, and the limits
        // on code requests that need no database: the per-IP limit, in memory (ADR-ARCH-055 decision 4),
        // and the daily ceilings' settings (decision 5); and the limit on code tries per client address, in
        // memory (ADR-ARCH-076). Nothing else registers any of them.
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IClientAddressLimit, ClientAddressLimit>();
        services.AddSingleton<ICodeTryLimit, CodeTryLimit>();
        services.AddOptions<CodeCeilingsOptions>()
            .Bind(configuration.GetSection(CodeCeilingsOptions.Section))
            .Validate(options => options.Sms > 0, CodeCeilingsOptions.SmsRule)
            .Validate(options => options.Email > 0, CodeCeilingsOptions.EmailRule)
            .ValidateOnStart();

        // The delivery port and its adapters (ADR-ARCH-045). The host does not call this method while
        // it generates its OpenAPI document (ADR-ARCH-057 decision 9, Program.cs), so none of it is
        // registered then.
        services.AddDelivery(configuration, environmentName);

        // The slices' handlers (ADR-ARCH-034 decision 2): the operator's contact information reads the
        // delivery's settings above and needs no database; the Turnstile check page (#317) reads the store's
        // redirect URIs when there is one.
        services.AddFeatures();

        // The check page's ports (#317): its return URIs and the widget's site key, each read from the configuration
        // at each use, so that the host starts without them, and its rendering (ADR-ARCH-071); the stop page's rendering
        // (#284) and the assisted requester's page's (#286) need neither. The sign-in pages read the same site key. Nothing else registers any of them.
        services.AddSingleton<ICheckReturnUris>(new ConfiguredCheckReturnUris(configuration));
        services.AddSingleton<ICheckPageRenderer, RazorCheckPageRenderer>();
        services.AddSingleton<IStopPageRenderer, RazorStopPageRenderer>();
        services.AddSingleton<IAssistedPageRenderer, RazorAssistedPageRenderer>();
        services.AddSingleton<ITurnstileWidget>(new TurnstileWidget(configuration));

        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            // No store, so no redirect URI the check page must refuse beyond its settings' (#317). The store's
            // is registered with the persistence below, never both.
            services.AddSingleton<IStoredRedirectUris, NoStoredRedirectUris>();
            return services;
        }

        services.AddPersistence(connectionString, configuration);

        return services;
    }

    /// <summary>
    /// The host's environment, read as the host reads it: the host configuration's
    /// <c>environment</c> key (<see cref="HostDefaults.EnvironmentKey"/>), which
    /// <c>ASPNETCORE_ENVIRONMENT</c> sets and which <c>WebApplication.CreateBuilder</c>'s configuration
    /// includes, <c>Production</c> when it is absent, as the host's default is (Microsoft Learn,
    /// "ASP.NET Core Generic Host", Set up host configuration; "Configuration in ASP.NET Core",
    /// Default app configuration sources).
    /// </summary>
    private static string EnvironmentOf(IConfiguration configuration) =>
        configuration[HostDefaults.EnvironmentKey] is { Length: > 0 } name ? name : Environments.Production;

    /// <summary>
    /// Maps the routes of the Identity module's slices, each explicitly: under <c>/api/v1</c>, the group of
    /// the OpenAPI document <c>v1</c>, the anonymous ones of contract.md §3.1, each declared so, and the
    /// signed-in ones of its §3.2, which the host's fallback policy protects (ADR-ARCH-057 decision 3); and,
    /// unversioned, anonymous and absent from the document, the Turnstile check page (#317), the stop page of a pending
    /// recovery's notice (#284), the page of an assisted recovery's requester (#286), the pages' stylesheet and icon (ADR-ARCH-091) and the sign-in pages in the pass-through of OpenIddict's authorization endpoint (#318). The host maps them in every run, the generation of its
    /// OpenAPI document included, where the module is not registered.
    /// </summary>
    /// <param name="endpoints">The identity host's root route builder.</param>
    /// <returns>The same route builder.</returns>
    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapGroup("/api/v1").WithGroupName("v1").MapFeatures();
        endpoints.MapCheckPage();
        endpoints.MapOperatorConsole();
        endpoints.MapDeliveryStatuses();
        endpoints.MapStopPage();
        endpoints.MapAssistedPage();
        endpoints.MapPageAssets();
        return endpoints.MapPassThrough();
    }

    /// <summary>
    /// The maintainer's creation of an operator account, outside any person flow (ADR-ARCH-050 decision 2,
    /// ADR-ARCH-074 decision 5): the account, its operator role and display name, and a single-use enrolment
    /// secret valid one hour, in one unit of work. It returns the enrolment link, the secret in its fragment,
    /// for the maintainer's eyes only: the host's <c>create-operator</c> command writes it to the terminal.
    /// </summary>
    /// <param name="services">The identity host's built services, with the module's persistence.</param>
    /// <param name="displayName">The operator's display name, 1 to 100 characters.</param>
    /// <param name="cancellationToken">Cancels the creation.</param>
    /// <returns>The enrolment link.</returns>
    public static Task<string> CreateOperatorAsync(IServiceProvider services, string displayName, CancellationToken cancellationToken = default) =>
        OperatorAccounts.CreateAsync(services, displayName, cancellationToken);

    /// <summary>
    /// The Turnstile verifier (ADR-ARCH-055 decision 1): its settings, bound from <c>Turnstile</c> and
    /// validated when first resolved; the named client <c>Siteverify</c>, its primary handler following
    /// no redirect (Microsoft Learn, <c>SocketsHttpHandler.AllowAutoRedirect</c>: "The default value is
    /// true", and with false "all HTTP responses with an HTTP status code from 300 to 399 are returned to
    /// the application"), its own timeout off so that the verifier's per-attempt timeout applies, its
    /// buffer bounded to 64 KB, so that no answer is buffered without a bound; and the verifier, scoped.
    /// Nothing else registers any of them.
    /// </summary>
    private static void AddTurnstileVerifier(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<TurnstileOptions>()
            .Bind(configuration.GetSection(TurnstileOptions.Section))
            .Validate(options => options.IsValid(),
                "Turnstile:SecretKey must be set, and Turnstile:Hostname must be the identity host's DNS host name.");

        services.AddHttpClient(SiteverifyTurnstileVerifier.ClientName, client =>
            {
                client.Timeout = Timeout.InfiniteTimeSpan;
                client.MaxResponseContentBufferSize = SiteverifyTurnstileVerifier.MaxAnswerSize;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

        services.AddScoped<ITurnstileVerifier, SiteverifyTurnstileVerifier>();
    }

    /// <summary>
    /// The persistence adapter: the module's context and unit of work through the copied PostgreSQL
    /// provider, and the stores of ASP.NET Core Identity and OpenIddict on that context.
    /// </summary>
    private static void AddPersistence(this IServiceCollection services, string connectionString, IConfiguration configuration)
    {
        services.AddMicroKitPersistence(persistence => persistence.AddEntityFrameworkCore()
            .UsePostgreSQLWithoutSubject<IdentityStoreDbContext>(connectionString)
            .AddUnitOfWork<IdentityStoreDbContext>());

        // The sign-in manager is the operator console's alone (ADR-ARCH-050 decision 2, ADR-ARCH-074): persons
        // are signed in by OpenIddict. Nothing else registers it, its cookies or the console's policy.
        services.AddIdentityCore<AccountUser>(options => options.Stores.SchemaVersion = IdentitySchemaVersions.Version3)
            .AddEntityFrameworkStores<IdentityStoreDbContext>()
            .AddSignInManager<ConsoleSignInManager>();
        services.AddOperatorConsole();

        // The one reading of a contact (ADR-ARCH-052 decision 4), on Identity's normalizer, which
        // AddIdentityCore registers scoped: so is the reader. Nothing else registers either.
        services.AddScoped(provider => new ContactReader(
            provider.GetRequiredService<DestinationList>(),
            provider.GetRequiredService<ILookupNormalizer>().NormalizeEmail));
        services.AddScoped<IAccountRepository, AccountRepository>();
        services.AddScoped<ISignInAccountStore, SignInAccountStore>();

        // The recoveries and the waits between their requests, and whether an account has a profile in Access, read
        // through its one published function (#281). Nothing else registers either.
        services.AddScoped<IRecoveryRepository, RecoveryRepository>();
        services.AddScoped<IAccountProfileQueries, AccountProfileQueries>();
        // A recovery's effect: its bounded unit of work, its advisory lock and the sessions it ends (#282). Nothing
        // else registers it.
        services.AddScoped<IRecoveryEffectStore, RecoveryEffectStore>();
        // The unit of work of a stop by someone who is not signed in, at sign-in (#283) or from a notice (#284). Nothing else registers it.
        services.AddScoped<IRecoveryStopStore, RecoveryStopStore>();

        // The accepted Turnstile tokens (ADR-ARCH-055 decision 1) and the daily ceiling counts (decision
        // 5), on the injected clock registered above. Nothing else registers either.
        services.AddScoped<ITurnstileTokenStore, TurnstileTokenStore>();
        services.AddScoped<IDailyCeilingStore, DailyCeilingStore>();
        services.AddScoped<DailyCountAlerts>();

        // The code challenges (contract.md §2, ADR-ARCH-057 decision 5 (b)), the code hasher over the
        // IPasswordHasher<AccountUser> AddIdentityCore registers (ADR-ARCH-042 decision 2), and the
        // handlers that issue and verify codes on them (#262's ports), on the injected clock registered
        // above. Nothing else registers any of them.
        services.AddScoped<ICodeChallengeRepository, CodeChallengeRepository>();
        services.AddScoped<ICodeHasher, PasswordCodeHasher>();
        services.AddScoped<IssueCodeHandler>();
        services.AddScoped<VerifyCodeHandler>();
        // The request's try under the limit on code tries per client address (ADR-ARCH-076), freed once its
        // codes are verified with none wrong, at the latest when its scope ends. Nothing else registers it.
        services.AddScoped<CodeTries>();

        // The stronger factor (ADR-ARCH-048 decision 1, #278): Identity's recovery-code API on a manager and a
        // store of their own types, over the same context and the IPasswordHasher<AccountUser> AddIdentityCore
        // registers. The container's UserManager<AccountUser> and IUserStore<AccountUser> stay Identity's: none
        // is replaced. Nothing else registers any of them.
        services.AddScoped<FactorCodeStore>();
        services.AddScoped<FactorCodeManager>();
        services.AddScoped<IFactorStore, FactorStore>();

        // The units of work of a sign-in code request (#395), each in a scope of its own from the root,
        // and the request's handler, whose ports need the database (FeatureRegistration). Nothing else
        // registers either.
        services.AddScoped<ISignInCodeStore, SignInCodeStore>();
        // The signed-in code request's (#276): its check and its recording, each in a scope of its own.
        services.AddScoped<ISignedInCodeStore, SignedInCodeStore>();
        services.AddPersistedFeatures();

        // The signed-in person, from the principal the host authenticated, and their sessions, in the
        // request's own unit of work (#274). Nothing else registers either.
        services.AddHttpContextAccessor();
        services.AddScoped<ICaller, TokenCaller>();
        // The request's client address, as the host's pipeline settled it (ADR-ARCH-084). Nothing
        // else registers it.
        services.AddScoped<IClientAddress, RequestClientAddress>();
        services.AddScoped<ISessionStore, SessionStore>();

        // The notices (#275, ADR-ARCH-066): recorded in a change's unit of work and sent after it commits.
        // Nothing else registers it.
        services.AddScoped<NoticeStore>();
        services.AddScoped<INotices, Notices.Notices>();
        // The stop page's view of the notices with a stop link, and its tries (#284, ADR-ARCH-080). Nothing else registers it.
        services.AddScoped<INoticeStopStore, NoticeStopStore>();
        // The assisted requests, their recoveries' record and the wait of their new contact (#286). Nothing else registers it.
        services.AddScoped<IAssistedRequestStore, AssistedRequestStore>();
        // The disputes the console records and reads (#288, ADR-ARCH-081). Nothing else registers it.
        services.AddScoped<IDisputeStore, DisputeStore>();

        // The providers' delivery status callbacks (#265, ADR-ARCH-075): each verified by its provider's reader, which
        // reads only settings, and recorded by the store, which reads nothing. Registered with the persistence only,
        // with the handler that uses them (FeatureRegistration.AddPersistedFeatures). Nothing else registers them.
        services.AddSingleton<TwilioStatusCallback>();
        services.AddSingleton<ResendStatusCallback>();
        services.AddSingleton<IDeliveryCallbacks, DeliveryCallbacks>();
        services.AddScoped<IDeliveryStatusStore, DeliveryStatusStore>();

        // The sign-in of an authorization request, the checks of its code's exchange and of each refresh
        // (ADR-ARCH-059 decision 4, ADR-ARCH-057 decision 5), the session's deadline (ADR-ARCH-044
        // decision 4), and the ending of the session of a redeemed token or code presented again (decision 3,
        // ADR-ARCH-061 decisions 7 and 8), with the record it reads. The handlers are added to the server
        // the identity host registers: what AddEventHandler does on the server's builder (OpenIddict 7.9.0,
        // OpenIddictServerBuilder.cs), without registering a server here. Without a server, as in a test of
        // the module alone, these options are never read. Nothing else registers any of them.
        services.AddScoped<AuthorizationSignIn>();
        services.AddScoped<SessionsToEnd>();

        // The sign-in pages' ports (#318): the authorization request and its sign-in, the flow's protection
        // under the host's keys, held in memory by its one instance, and the pages' rendering (ADR-ARCH-071); and
        // the handler that keeps the pages' fields out of the server's log. The widget's site key is registered
        // with the check page's ports, which need no database. Nothing else registers any of them.
        services.AddScoped<IAuthorizationPass, AuthorizationPass>();
        // The redirect URIs the store holds, which the check page refuses as return URIs (#317, ADR-ARCH-059
        // decision 7); without a database, NoStoredRedirectUris is registered instead.
        services.AddScoped<IStoredRedirectUris, StoredRedirectUris>();
        // #276's handlers for the account a creation just made (#319, ADR-ARCH-073), each in a scope of its own
        // with that account as its caller: not a second ICaller, which stays TokenCaller alone.
        services.AddSingleton<ICreationContacts, CreationContacts>();
        // The stop at sign-in for the pages' offer (#331), in a scope of its own: StopRecoveryHandler stays registered once,
        // by the Features.
        services.AddSingleton<ISignInStops, SignInStops>();
        services.AddSingleton<ISignInPageRenderer, RazorSignInPageRenderer>();
        services.AddSingleton<ISignInFlowProtection, SignInFlowProtection>();
        foreach (var descriptor in new[]
                 {
                     RefreshCheck.Descriptor, SessionCheck.Descriptor, SessionDeadline.Descriptor, TokenPresentedAgain.Descriptor,
                     PageFieldsOutOfLogs.Descriptor,
                 })
        {
            services.Add(descriptor.ServiceDescriptor);
            services.Configure<OpenIddictServerOptions>(options => options.Handlers.Add(descriptor));
        }

        // That ending when the request's unit of work did not commit, a singleton that reads the record from the
        // request's services. The identity host's OpenIddictUnitOfWorkMiddleware calls it: no exception handler
        // middleware runs (ADR-ARCH-040), and it would not when the client has disconnected. Nothing else
        // registers an IExceptionHandler.
        services.AddSingleton<IExceptionHandler, SessionEndingAfterFailure>();

        services.AddOpenIddict()
            .AddCore(options =>
            {
                options.UseEntityFrameworkCore()
                    .UseDbContext<IdentityStoreDbContext>()
                    .ReplaceDefaultEntities<Guid>();

                // The host's token, authorization and application stores, whose bulk statements lock their
                // rows in ascending identifier (ADR-ARCH-061 decision 3), in place of OpenIddict's, with the
                // default Scoped lifetime. The order matters: ReplaceDefaultEntities<Guid>() itself replaces
                // these three closed store interfaces with OpenIddict's own stores (OpenIddict 7.9.0,
                // OpenIddictEntityFrameworkCoreBuilder.cs lines 77 to 116), and each Replace*Store below
                // replaces that descriptor in turn (OpenIddictCoreBuilder.cs lines 92, 172 and 332): called
                // before it, they would be silently overwritten. Each interface keeps one descriptor.
                options.ReplaceTokenStore<OpenIddictEntityFrameworkCoreToken<Guid>, IdentityTokenStore>()
                    .ReplaceAuthorizationStore<OpenIddictEntityFrameworkCoreAuthorization<Guid>, IdentityAuthorizationStore>()
                    .ReplaceApplicationStore<OpenIddictEntityFrameworkCoreApplication<Guid>, IdentityApplicationStore>();
            });

        // The bound of a prune phase, read by the token and the authorization stores (ADR-ARCH-061
        // decision 4). Nothing else registers it.
        services.AddSingleton(OpenIddictPruneBatch.Default);

        // The scheduler and its jobs (contract.md §5, #266), each job run in a unit of work of the
        // context above: the revocation of the authorizations whose code was never exchanged (ADR-ARCH-059
        // decision 4); OpenIddict's pruning (ADR-ARCH-053 decision 6, through the host's stores,
        // ADR-ARCH-061 decision 4), which does not run when that revocation failed, so that no such
        // authorization is deleted without being revoked; then the expired Turnstile tokens
        // (ADR-ARCH-055 decision 1), then the operator's daily ceiling alerts (ADR-ARCH-062), the recoveries'
        // effects (#282), before the notices' so that a due recovery's own are not sent again, the notices'
        // retries, which first give up the notices unsent after 24 hours, and their alerts (#275,
        // ADR-ARCH-066), then the past days' counts; and, last, the erasures of what no longer serves its
        // purpose (#406, ADR-ARCH-079), each on a store of its own, the records past their 2 years deleted before the
        // notices' erasure, so that a notice a deleted dispute held is erased in the same run (#288, ADR-ARCH-081).
        // Nothing else registers any of them.
        services.AddScoped<CodeChallengeErasure>();
        services.AddScoped<RecoveryWaitErasure>();
        services.AddScoped<DeliveryStatusErasure>();
        services.AddScoped<NoticeErasure>();
        services.AddScoped<AccountRecordErasure>();
        services.AddScoped<RecordRetention>();
        services.AddScheduler()
            .AddScheduledJob<UnredeemedAuthorizationRevocation>()
            .AddScheduledJobHeldBackBy<OpenIddictPruning, UnredeemedAuthorizationRevocation>()
            .AddScheduledJob<TurnstileTokenPruning>()
            .AddScheduledCall<DailyCeilingAlerts, DueAlert, SentMessage>()
            .AddScheduledBatch<RecoveryEffects>()
            .AddScheduledCall<NoticeRetries, ClaimedNotice, AcceptedSend>()
            .AddScheduledCall<NoticeAlerts, DueNoticeAlert, SentMessage>()
            .AddScheduledJob<DailyCountPruning>()
            .AddScheduledJob<CodeChallengeErasureJob>()
            .AddScheduledJob<RecoveryWaitErasureJob>()
            .AddScheduledJob<RecordRetentionJob>()
            .AddScheduledJob<NoticeErasureJob>()
            .AddScheduledJob<DeliveryStatusErasureJob>()
            .AddScheduledJob<AccountRecordErasureJob>();
    }
}
