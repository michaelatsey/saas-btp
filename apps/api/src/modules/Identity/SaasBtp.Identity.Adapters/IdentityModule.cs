using MicroKit.Persistence.EntityFrameworkCore;
using MicroKit.Persistence.EntityFrameworkCore.PostgreSql;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SaasBtp.Identity.Adapters.Contacts;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Adapters.Persistence.Accounts;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;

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
    /// <c>Guid</c> keys (ADR-ARCH-053 decision 2). The context is not pooled and its failures are not
    /// retried. It then registers the contact reader, scoped, built from the destination list and the
    /// container's <c>ILookupNormalizer.NormalizeEmail</c> (ADR-ARCH-052 decision 4), and the accounts'
    /// repository, scoped. None of these opens a connection when it is registered or resolved.
    /// </para>
    /// <para>
    /// Without it, the module registers none of these: the identity host starts, and generates its
    /// OpenAPI document at build time, with neither a database nor a secret (ADR-ARCH-018 decision 5),
    /// and its readiness check answers that the database is not reachable.
    /// </para>
    /// <para>
    /// In both cases it registers the destination list of ADR-ARCH-055 decision 2, read and validated
    /// when it is first resolved, never at start, so the host still starts with no setting.
    /// </para>
    /// </remarks>
    /// <param name="services">The identity host's service collection.</param>
    /// <param name="configuration">The identity host's configuration.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // The destination list of ADR-ARCH-055 decision 2, which every reading of a contact takes
        // (ADR-ARCH-052 decisions 1 and 4). Nothing else registers it or these options.
        services.AddOptions<ContactDestinationsOptions>()
            .Bind(configuration.GetSection(ContactDestinationsOptions.Section))
            .Validate(options => DestinationList.Create(options.Destinations).IsSuccess,
                "Contacts:Destinations must list at least one country calling code, each written + then its digits (+225).");
        services.AddSingleton(provider =>
            DestinationList.Create(provider.GetRequiredService<IOptions<ContactDestinationsOptions>>().Value.Destinations).Value);

        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return services;
        }

        services.AddPersistence(connectionString);

        return services;
    }

    /// <summary>
    /// Maps the routes of the Identity module on the given route builder. The module has no slice
    /// yet, so it maps none.
    /// </summary>
    /// <param name="endpoints">The route builder of the identity host's major version.</param>
    /// <returns>The same route builder.</returns>
    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        return endpoints;
    }

    /// <summary>
    /// The persistence adapter: the module's context and unit of work through the copied PostgreSQL
    /// provider, and the stores of ASP.NET Core Identity and OpenIddict on that context.
    /// </summary>
    private static void AddPersistence(this IServiceCollection services, string connectionString)
    {
        services.AddMicroKitPersistence(persistence => persistence.AddEntityFrameworkCore()
            .UsePostgreSQLWithoutSubject<IdentityStoreDbContext>(connectionString)
            .AddUnitOfWork<IdentityStoreDbContext>());

        services.AddIdentityCore<AccountUser>(options => options.Stores.SchemaVersion = IdentitySchemaVersions.Version3)
            .AddEntityFrameworkStores<IdentityStoreDbContext>();

        // The one reading of a contact (ADR-ARCH-052 decision 4), on Identity's normalizer, which
        // AddIdentityCore registers scoped: so is the reader. Nothing else registers either.
        services.AddScoped(provider => new ContactReader(
            provider.GetRequiredService<DestinationList>(),
            provider.GetRequiredService<ILookupNormalizer>().NormalizeEmail));
        services.AddScoped<IAccountRepository, AccountRepository>();

        services.AddOpenIddict()
            .AddCore(options => options.UseEntityFrameworkCore()
                .UseDbContext<IdentityStoreDbContext>()
                .ReplaceDefaultEntities<Guid>());
    }
}
