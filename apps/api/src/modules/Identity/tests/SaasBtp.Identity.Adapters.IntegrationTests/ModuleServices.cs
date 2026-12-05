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

    /// <summary>
    /// Registers the module on <paramref name="connectionString"/>, every registration validated. A
    /// <paramref name="clock"/>, when given, is registered before the module, whose own registration of
    /// the system clock then adds nothing; <paramref name="configure"/> then adds to this provider only,
    /// after the module, such as a test's handlers on the Siteverify client, a test interceptor or a
    /// capturing logger. <paramref name="settings"/>, when given, are added to <see cref="Configuration"/>'s,
    /// replacing any of the same key.
    /// </summary>
    public static ModuleServices Start(
        string connectionString,
        Action<IServiceCollection>? configure = null,
        TimeProvider? clock = null,
        IReadOnlyDictionary<string, string?>? settings = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var services = new ServiceCollection();
        services.AddLogging();
        if (clock is not null)
            services.AddSingleton(clock);
        services.AddIdentityModule(Configuration(connectionString, settings));
        configure?.Invoke(services);

        return new ModuleServices(services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }));
    }

    /// <summary>
    /// A configuration holding the connection string the module reads, the destination list the
    /// contact reader is built with (ADR-ARCH-055 decision 2, the staging list), and the Turnstile
    /// settings: Cloudflare's always-failing test secret, and a hostname of this test run's own
    /// (ADR-ARCH-055 decision 8). A test that needs others sets them with
    /// <c>Configure&lt;TurnstileOptions&gt;</c>.
    /// </summary>
    public static IConfiguration Configuration(string? connectionString, IReadOnlyDictionary<string, string?>? settings = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:SaasBtp"] = connectionString,
            ["Contacts:Destinations:0"] = "+225",
            ["Contacts:Destinations:1"] = "+33",
            ["Turnstile:SecretKey"] = TurnstileHarness.AlwaysFailingSecret,
            ["Turnstile:Hostname"] = TurnstileHarness.Hostname,
        };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
            values[key] = value;

        return new ConfigurationBuilder().AddInMemoryCollection(values.Where(setting => setting.Value is not null)).Build();
    }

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
