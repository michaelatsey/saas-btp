namespace SaasBtp.Identity.Clients;

/// <summary>
/// Writes the field client to the store once the host has started, in its own unit of work
/// (MicroKit's <see cref="ITransactionalUnitOfWork"/>, ADR-ARCH-053 decision 4). It never delays the
/// start and the start never needs the database (ADR-ARCH-018 decision 5): on a failure it logs and
/// tries again every five seconds until it succeeds or the host stops, and readiness stays unhealthy
/// meanwhile (<see cref="FieldClientHealthCheck"/>). With no valid redirect URI it logs that and
/// writes nothing.
/// </summary>
internal sealed partial class FieldClientRegistration(
    IServiceScopeFactory scopes,
    IOptions<FieldClientOptions> options,
    FieldClientState state,
    ILogger<FieldClientRegistration> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!FieldClient.TryReadRedirectUri(options.Value, out var redirectUri))
        {
            LogInvalidRedirectUri(logger, FieldClient.RedirectUriRule);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var unitOfWork = scope.ServiceProvider.GetRequiredService<ITransactionalUnitOfWork>();
                var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();

                await unitOfWork.ExecuteAsync(
                    static (write, token) => FieldClient.WriteAsync(write.applications, write.redirectUri, token),
                    (applications, redirectUri),
                    stoppingToken);

                state.MarkRegistered();
                LogRegistered(logger);
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // Any failure is logged and retried; the host stays live and not ready.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogFailed(logger, exception);
            }

            try
            {
                await Task.Delay(RetryDelay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "The field client saasbtp-field is registered.")]
    private static partial void LogRegistered(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "The field client saasbtp-field is not registered: {Rule}")]
    private static partial void LogInvalidRedirectUri(ILogger logger, string rule);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "The field client saasbtp-field could not be written to the store; retrying in five seconds.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
