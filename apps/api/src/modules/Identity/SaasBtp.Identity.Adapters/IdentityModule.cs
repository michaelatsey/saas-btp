using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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
    /// Registers everything the Identity module needs, explicitly: no assembly scanning and no
    /// discovery by reflection.
    /// </summary>
    /// <remarks>
    /// The module has no adapter yet, so it registers nothing. What it registers later must still
    /// let the host start, and generate its OpenAPI document at build time, with neither a database
    /// nor a secret (ADR-ARCH-018 decision 5).
    /// </remarks>
    /// <param name="services">The identity host's service collection.</param>
    /// <param name="configuration">The identity host's configuration.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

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
}
