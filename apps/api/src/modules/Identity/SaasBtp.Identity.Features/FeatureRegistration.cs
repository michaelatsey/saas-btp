using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Features.Operator.Read;

namespace SaasBtp.Identity.Features;

/// <summary>
/// The handlers of the Identity module's slices, each registered explicitly, with no scanning
/// (ADR-ARCH-034 decision 2). Their endpoints are mapped by <see cref="FeatureEndpoint"/>: only an
/// <c>*Endpoint</c> type of Features depends on ASP.NET Core (ADR-ARCH-034 decision 7). Adding a
/// slice changes these two files and the slice's folder only.
/// </summary>
internal static class FeatureRegistration
{
    /// <summary>
    /// Registers the slices' handlers. <c>IdentityModule</c> calls this with or without a database: the
    /// operator's contact information needs none.
    /// </summary>
    public static IServiceCollection AddFeatures(this IServiceCollection services)
    {
        services.AddScoped<ReadOperatorHandler>();
        return services;
    }
}
