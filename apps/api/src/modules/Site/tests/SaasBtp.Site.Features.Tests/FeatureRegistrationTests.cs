using Microsoft.Extensions.DependencyInjection;

namespace SaasBtp.Site.Features.Tests;

/// <summary>What Features registers: nothing until the module has its first slice.</summary>
public sealed class FeatureRegistrationTests
{
    [Fact]
    public void NoServiceIsRegisteredBeforeTheFirstSlice()
    {
        var services = new ServiceCollection();

        Assert.Same(services, services.AddFeatures());

        Assert.Empty(services);
    }
}
