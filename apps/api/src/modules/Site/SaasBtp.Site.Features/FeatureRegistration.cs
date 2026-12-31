using Microsoft.Extensions.DependencyInjection;

namespace SaasBtp.Site.Features;

/// <summary>
/// The handlers of the Site module's slices, each registered explicitly, with no scanning
/// (ADR-ARCH-034 decision 2). The module has no slice yet: the creation of a site brings the first
/// one. Their endpoints are mapped by <see cref="FeatureEndpoint"/>.
/// </summary>
internal static class FeatureRegistration
{
    /// <summary>Registers the slices' handlers.</summary>
    public static IServiceCollection AddFeatures(this IServiceCollection services) => services;
}
