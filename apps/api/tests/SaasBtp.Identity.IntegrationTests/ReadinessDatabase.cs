using SaasBtp.Testing;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>A database migrated by the runner, with the roles of <c>roles.sql</c>, for the readiness that succeeds.</summary>
public sealed class ReadinessDatabase : IAsyncLifetime
{
    private MigratedDatabase? _migrated;

    public MigratedDatabase Migrated => _migrated ?? throw new InvalidOperationException("The database is not started.");

    public async ValueTask InitializeAsync() =>
        _migrated = await MigratedDatabase.StartAsync(TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() => _migrated?.DisposeAsync() ?? ValueTask.CompletedTask;
}
