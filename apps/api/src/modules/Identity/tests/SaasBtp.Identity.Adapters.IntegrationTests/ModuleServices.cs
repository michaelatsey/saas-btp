using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// The Identity module as <c>AddIdentityModule</c> registers it, connected to the migrated database
/// with the connection string given, as the identity host would register it.
/// </summary>
internal sealed class ModuleServices : IAsyncDisposable
{
    private readonly ServiceProvider _provider;

    private ModuleServices(ServiceProvider provider) => _provider = provider;

    /// <summary>Registers the module on <paramref name="connectionString"/>, every registration validated.</summary>
    public static ModuleServices Start(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIdentityModule(Configuration(connectionString));

        return new ModuleServices(services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }));
    }

    /// <summary>
    /// A configuration holding the connection string the module reads, and the destination list the
    /// contact reader is built with (ADR-ARCH-055 decision 2, the staging list).
    /// </summary>
    public static IConfiguration Configuration(string? connectionString) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:SaasBtp"] = connectionString,
                ["Contacts:Destinations:0"] = "+225",
                ["Contacts:Destinations:1"] = "+33",
            })
            .Build();

    public AsyncServiceScope Scope() => _provider.CreateAsyncScope();

    /// <summary>Runs <paramref name="operation"/> in one unit of work of a scope of its own, and commits it.</summary>
    public async Task<T> InUnitOfWorkAsync<T>(Func<IServiceProvider, Task<T>> operation)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = Scope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<ITransactionalUnitOfWork>();

        return await unitOfWork.ExecuteAsync(
            static (state, _) => state.operation(state.services),
            (operation, services: scope.ServiceProvider),
            cancellationToken);
    }

    /// <summary>Runs <paramref name="operation"/> in one unit of work of a scope of its own, and commits it.</summary>
    public Task InUnitOfWorkAsync(Func<IServiceProvider, Task> operation) =>
        InUnitOfWorkAsync<bool>(async services =>
        {
            await operation(services);
            return true;
        });

    public ValueTask DisposeAsync() => _provider.DisposeAsync();
}
