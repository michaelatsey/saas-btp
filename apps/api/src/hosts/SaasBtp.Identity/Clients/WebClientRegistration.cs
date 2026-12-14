namespace SaasBtp.Identity.Clients;

/// <summary>
/// Writes the web client to the store once the host has started, in its own unit of work
/// (MicroKit's <see cref="ITransactionalUnitOfWork"/>, ADR-ARCH-053 decision 4). It never delays the
/// start and the start never needs the database (ADR-ARCH-018 decision 5): on a failure it logs and
/// tries again every five seconds until it succeeds or the host stops, and readiness stays unhealthy
/// meanwhile (<see cref="WebClientHealthCheck"/>). With neither setting it logs that the client is not
/// configured and writes nothing, and a row an earlier start wrote stays in the store. With one setting
/// missing or invalid it logs every rule broken, never a value, and writes nothing; it runs apart from the field client's registration, so that
/// outside Production, where the host starts with such settings, the field client is still written.
/// </summary>
internal sealed partial class WebClientRegistration(
    IServiceScopeFactory scopes,
    IOptions<WebClientOptions> options,
    WebClientState state,
    ILogger<WebClientRegistration> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!WebClient.IsConfigured(options.Value))
        {
            LogNotConfigured(logger);
            return;
        }

        if (WebClient.Refusals(options.Value) is { Count: > 0 } refusals)
        {
            LogInvalidSettings(logger, string.Join(' ', refusals));
            return;
        }

        WebClient.TryReadRedirectUri(options.Value, out var redirectUri);
        WebClient.TryReadPublicKey(options.Value, out var publicKey);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var unitOfWork = scope.ServiceProvider.GetRequiredService<ITransactionalUnitOfWork>();
                var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();

                await unitOfWork.ExecuteAsync(
                    static (write, token) => WebClient.WriteAsync(write.applications, write.redirectUri, write.publicKey, token),
                    (applications, redirectUri, publicKey),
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

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "The web client saasbtp-web is registered.")]
    private static partial void LogRegistered(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "The web client saasbtp-web is not registered: {Rule}")]
    private static partial void LogInvalidSettings(ILogger logger, string rule);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "The web client saasbtp-web is not configured: " + WebClient.NotConfigured)]
    private static partial void LogNotConfigured(ILogger logger);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "The web client saasbtp-web could not be written to the store; retrying in five seconds.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
