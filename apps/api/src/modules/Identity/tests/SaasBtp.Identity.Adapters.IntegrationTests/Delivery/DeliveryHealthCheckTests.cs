using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Delivery;

/// <summary>
/// Readiness of the delivery (ADR-ARCH-018 decision 6; the maintainer's decision F7 of 2026-11-29):
/// outside Development a delivery group left unset is reported Degraded, which ASP.NET Core answers
/// with HTTP 200 by default, so that staging runs ready without Twilio (#342, #292); in Development,
/// and with every group set, it is Healthy. The check is tagged <c>ready</c>, the tag the identity
/// host's <c>/health/ready</c> selects.
/// </summary>
public sealed class DeliveryHealthCheckTests
{
    [Theory]
    [InlineData("Development")]
    [InlineData("development")]
    public async Task InDevelopmentWithEveryGroupUnsetTheDeliveryIsHealthy(string environment)
    {
        var report = await CheckAsync(environment, []);

        Assert.Equal(HealthStatus.Healthy, report.Status);
    }

    [Theory]
    [InlineData("Staging", "Delivery:Twilio")]
    [InlineData("Staging", "Delivery:Resend")]
    [InlineData("Staging", "Messages")]
    public async Task OutsideDevelopmentAnUnsetGroupIsDegradedAndNamed(string environment, string group)
    {
        var settings = DeliveryBench.Settings(null);
        foreach (var key in DeliveryBench.Groups[group])
            settings.Remove(key);

        var report = await CheckAsync(environment, settings);

        Assert.Equal(HealthStatus.Degraded, report.Status);
        Assert.Contains(group, report.Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    public async Task WithEveryGroupSetTheDeliveryIsHealthy(string environment)
    {
        var report = await CheckAsync(environment, DeliveryBench.Settings(null));

        Assert.Equal(HealthStatus.Healthy, report.Status);
    }

    [Fact]
    public void TheCheckIsTaggedReady()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddIdentityModule(DeliveryBench.Configuration([]), "Development");
        using var provider = services.BuildServiceProvider();

        var registration = Assert.Single(
            provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<HealthCheckServiceOptions>>().Value.Registrations,
            r => r.Name == "delivery");
        Assert.Contains("ready", registration.Tags);
    }

    private static async Task<HealthReportEntry> CheckAsync(string environment, Dictionary<string, string?> settings)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddIdentityModule(DeliveryBench.Configuration(settings), environment);
        await using var provider = services.BuildServiceProvider();

        var report = await provider.GetRequiredService<HealthCheckService>()
            .CheckHealthAsync(r => r.Name == "delivery", TestContext.Current.CancellationToken);
        return Assert.Single(report.Entries).Value;
    }
}
