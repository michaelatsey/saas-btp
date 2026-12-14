namespace SaasBtp.Identity.Clients;

/// <summary>
/// Readiness: the web client, once configured, is in the store (#320). A host configured with
/// <c>saasbtp-web</c> that has not written it cannot serve the web application's sign-in, so it is not
/// ready in any environment, as for the field client. A host with neither of its settings runs without it
/// (<see cref="WebClient.IsConfigured"/>), and this check does not hold its readiness back.
/// </summary>
internal sealed class WebClientHealthCheck(IOptions<WebClientOptions> options, WebClientState state) : IHealthCheck
{
    public const string Name = "web-client";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(
            !WebClient.IsConfigured(options.Value) ? HealthCheckResult.Healthy("The web client saasbtp-web is not configured.")
            : state.IsRegistered ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("The web client saasbtp-web is not registered."));
}
