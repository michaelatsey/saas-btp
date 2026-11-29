namespace SaasBtp.Identity.Clients;

/// <summary>
/// Readiness: the field client is in the store. A host without <c>saasbtp-field</c> cannot serve the
/// field sign-in, so it is not ready in any environment (the maintainer's decision on F4 in #271).
/// </summary>
internal sealed class FieldClientHealthCheck(FieldClientState state) : IHealthCheck
{
    public const string Name = "field-client";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(state.IsRegistered
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("The field client saasbtp-field is not registered."));
}
