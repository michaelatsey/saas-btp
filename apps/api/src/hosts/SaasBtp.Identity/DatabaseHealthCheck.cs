using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace SaasBtp.Identity;

/// <summary>
/// The readiness probe of the database the Identity context connects to (ADR-ARCH-018 decision 6):
/// it opens a connection with the context's connection string, as <c>saasbtp_identity</c>, and runs a
/// trivial query.
/// </summary>
/// <remarks>
/// <para>
/// The connection string is read when the probe runs, never when the host starts: a start, and the
/// build-time OpenAPI generation that performs one, need neither a database nor a secret
/// (ADR-ARCH-018 decision 5). A failure of any kind, a missing connection string included, is reported
/// by the health check service as unhealthy; the response carries the status only.
/// </para>
/// <para>
/// The API host's probe (<c>SaasBtp.Api/DatabaseHealthCheck.cs</c>), repeated: the two hosts share no
/// project, and neither references the other.
/// </para>
/// </remarks>
internal sealed class DatabaseHealthCheck(IConfiguration configuration) : IHealthCheck
{
    public const string Name = "database";

    public const string ReadinessTag = "ready";

    /// <summary>The connection string the Identity module's context reads (<c>IdentityModule</c>).</summary>
    public const string ConnectionStringName = "SaasBtp";

    /// <summary>
    /// How long the probe may take. The health check service cancels the probe after this delay, but a
    /// connection attempt that is waiting for the server does not end on cancellation: the same delay is
    /// therefore given to the driver, which then gives up by itself.
    /// </summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return new HealthCheckResult(
                context.Registration.FailureStatus,
                $"No connection string named '{ConnectionStringName}' is configured.");
        }

        NpgsqlConnectionStringBuilder probe;
        try
        {
            probe = new NpgsqlConnectionStringBuilder(connectionString)
            {
                Timeout = (int)Timeout.TotalSeconds,
                CommandTimeout = (int)Timeout.TotalSeconds,
            };
        }
        catch (Exception)
        {
            // The driver quotes what it cannot read in the message of its exception, credentials
            // included, and the health check service logs any exception a probe throws: this one stops
            // here.
            return new HealthCheckResult(
                context.Registration.FailureStatus,
                $"The connection string named '{ConnectionStringName}' is not an Npgsql connection string.");
        }

        await using var connection = new NpgsqlConnection(probe.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("select 1", connection);
        await command.ExecuteScalarAsync(cancellationToken);

        return HealthCheckResult.Healthy();
    }
}
