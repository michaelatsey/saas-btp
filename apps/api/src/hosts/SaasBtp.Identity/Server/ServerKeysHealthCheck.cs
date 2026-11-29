namespace SaasBtp.Identity.Server;

/// <summary>
/// Readiness: outside Development, the server does not run on OpenIddict's ephemeral keys, so that a
/// deployed environment missing its certificates is never taken for ready (the maintainer's
/// direction 2 in #271).
/// </summary>
internal sealed class ServerKeysHealthCheck(ServerKeys keys, IHostEnvironment environment) : IHealthCheck
{
    public const string Name = "server-keys";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(keys.Ephemeral && !environment.IsDevelopment()
            ? HealthCheckResult.Unhealthy("The server runs on ephemeral keys: no certificate is configured.")
            : HealthCheckResult.Healthy());
}
