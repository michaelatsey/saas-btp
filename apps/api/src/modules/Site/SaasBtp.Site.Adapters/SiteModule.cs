using MicroKit.Persistence.EntityFrameworkCore;
using MicroKit.Persistence.EntityFrameworkCore.PostgreSql;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Site.Adapters.Persistence;
using SaasBtp.Site.Features;

namespace SaasBtp.Site.Adapters;

/// <summary>
/// The single entry point of the Site module (ADR-ARCH-034 §2): a host registers the module and maps
/// its routes through these two methods, called by type, and through nothing else.
/// </summary>
public static class SiteModule
{
    /// <summary>The connection string the module's context connects with, as <c>saasbtp_api</c> (ADR-ARCH-028).</summary>
    private const string ConnectionStringName = "SaasBtp";

    /// <summary>Registers everything the Site module needs, explicitly: no assembly scanning.</summary>
    /// <remarks>
    /// <para>
    /// With the connection string <c>SaasBtp</c> set, it registers the module's context on the
    /// <c>site</c> schema and its unit of work through the copied PostgreSQL provider, which sets each
    /// transaction's subject first and refuses a command outside a transaction (ADR-ARCH-033 §4,
    /// ADR-ARCH-034 §3). Without it, the module registers no persistence: the API starts and answers its
    /// health endpoints without a database (<c>apps/api/CLAUDE.md</c>).
    /// </para>
    /// <para>
    /// The subject port, the session port and the re-check of the session are the host's. The re-check is
    /// read here, from the service collection, so the host registers it before it calls this method: every
    /// unit of work runs it first (ADR-ARCH-054 decision 4), and without one each fails before any
    /// statement of the module.
    /// </para>
    /// </remarks>
    /// <param name="services">The host's service collection.</param>
    /// <param name="configuration">The host's configuration.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddSiteModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return services;
        }

        services.AddPersistence(connectionString);
        services.AddFeatures();

        return services;
    }

    /// <summary>Maps the routes of the Site module on the given route builder.</summary>
    /// <param name="endpoints">The route builder of the API's major version.</param>
    /// <returns>The same route builder.</returns>
    public static IEndpointRouteBuilder MapSiteEndpoints(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapFeatures();

    /// <summary>
    /// The persistence adapter: the module's context and its unit of work, each registered under a type
    /// that names the context. MicroKit's <c>AddUnitOfWork</c> is not called: it also registers
    /// <c>IUnitOfWork</c>, <c>ITransactionalUnitOfWork</c> and the other ports that name no context, which
    /// the API host already has from Access, and a second registration would win by its order. An adapter
    /// of this module takes <see cref="EfUnitOfWork{TContext}"/> of <see cref="SiteDbContext"/>.
    /// </summary>
    private static void AddPersistence(this IServiceCollection services, string connectionString)
    {
        services.AddMicroKitPersistence(persistence => persistence.AddEntityFrameworkCore()
            .UsePostgreSQL<SiteDbContext>(connectionString, sessionRecheck: SessionRecheck.Of(services)));

        services.AddScoped<EfUnitOfWork<SiteDbContext>>();
        services.AddScoped<IUnitOfWorkSqlQuery<SiteDbContext>>(
            provider => provider.GetRequiredService<EfUnitOfWork<SiteDbContext>>());
    }
}
