using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace SaasBtp.Identity.Adapters.Delivery;

/// <summary>
/// Readiness of the delivery (ADR-ARCH-018 decision 6): outside Development, a group left unset
/// (<c>Messages</c>, <c>Delivery:Twilio</c>, <c>Delivery:Resend</c>) is reported <c>Degraded</c>,
/// naming the groups and no value; otherwise <c>Healthy</c>. <c>Degraded</c> and not
/// <c>Unhealthy</c>, by the maintainer's decision of 2026-11-29 (#264, F7): staging runs without
/// Twilio until the sender ID is registered (#342), and its <c>/health/ready</c> must answer 200
/// (#292), which ASP.NET Core gives <c>Degraded</c> by default (Microsoft Learn, "Health checks in
/// ASP.NET Core", Customize the HTTP status code). Production never reaches it: it refuses to start
/// with a group unset.
/// </summary>
internal sealed class DeliveryHealthCheck(
    string environment,
    IOptions<MessagesOptions> messages,
    IOptions<TwilioOptions> twilio,
    IOptions<ResendOptions> resend) : IHealthCheck
{
    /// <summary>The check's name.</summary>
    public const string Name = "delivery";

    /// <summary>The tag the identity host's <c>/health/ready</c> selects (its <c>DatabaseHealthCheck.ReadinessTag</c>).</summary>
    public const string ReadinessTag = "ready";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (DeliverySettings.IsDevelopment(environment))
            return Task.FromResult(HealthCheckResult.Healthy());

        var unset = new List<string>();
        if (messages.Value.IsUnset)
            unset.Add(MessagesOptions.Section);
        if (twilio.Value.IsUnset)
            unset.Add(TwilioOptions.Section);
        if (resend.Value.IsUnset)
            unset.Add(ResendOptions.Section);

        return Task.FromResult(unset.Count == 0
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Degraded($"Unset, so its sends fail: {string.Join(", ", unset)}."));
    }
}
