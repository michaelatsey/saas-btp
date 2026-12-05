using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;

namespace SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;

/// <summary>
/// The identity host's stores replace OpenIddict's, once, and refuse the methods ADR-ARCH-061 decision 1
/// excludes (#356 Done when 3).
/// </summary>
public sealed class StoreRegistrationTests(IdentityDatabase database)
{
    /// <summary>
    /// For each of the three closed store interfaces, <c>AddIdentityModule</c> leaves exactly one descriptor,
    /// the host's store: <c>ReplaceDefaultEntities</c> registers OpenIddict's, and the module's
    /// <c>Replace*Store</c>, called after it, replaces it (root CLAUDE.md, "Check the container"). The
    /// prune's bound is registered once, at 1,000 rows and 1,000 batches.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_061_TheResolvedStoresAreTheHostsAndRegisteredOnce()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIdentityModule(ModuleServices.Configuration(database.Identity));

        (Type Service, Type Store)[] stores =
        [
            (typeof(IOpenIddictTokenStore<OpenIddictEntityFrameworkCoreToken<Guid>>), typeof(IdentityTokenStore)),
            (typeof(IOpenIddictAuthorizationStore<OpenIddictEntityFrameworkCoreAuthorization<Guid>>), typeof(IdentityAuthorizationStore)),
            (typeof(IOpenIddictApplicationStore<OpenIddictEntityFrameworkCoreApplication<Guid>>), typeof(IdentityApplicationStore)),
        ];
        foreach (var (service, store) in stores)
        {
            var descriptor = Assert.Single(services, descriptor => descriptor.ServiceType == service);
            Assert.Equal(store, descriptor.ImplementationType);
            Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
        }

        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(OpenIddictPruneBatch));

        await using var module = ModuleServices.Start(database.Identity);
        await using var scope = module.Scope();
        foreach (var (service, store) in stores)
            Assert.IsType(store, scope.ServiceProvider.GetRequiredService(service));
        Assert.Equal(new OpenIddictPruneBatch(1_000, 1_000), scope.ServiceProvider.GetRequiredService<OpenIddictPruneBatch>());
    }

    /// <summary>
    /// Each excluded method throws, called on the store and through OpenIddict's manager, before any
    /// statement is sent.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_061_EachExcludedMethodThrows()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var module = ModuleServices.Start(database.Identity);
        await using var scope = module.Scope();
        var services = scope.ServiceProvider;
        var tokens = Rows.Tokens(services);
        var authorizations = Rows.Authorizations(services);
        var applications = services.GetRequiredService<IOpenIddictApplicationStore<OpenIddictEntityFrameworkCoreApplication<Guid>>>();
        var tokenManager = services.GetRequiredService<IOpenIddictTokenManager>();
        var authorizationManager = services.GetRequiredService<IOpenIddictAuthorizationManager>();
        var applicationManager = services.GetRequiredService<IOpenIddictApplicationManager>();
        var identifier = Guid.NewGuid().ToString();

        Func<Task>[] excluded =
        [
            async () => await tokens.RevokeAsync("subject", "client", "valid", "refresh_token", cancellationToken),
            async () => await tokens.RevokeByApplicationIdAsync(identifier, cancellationToken),
            async () => await authorizations.RevokeAsync("subject", "client", "valid", "ad-hoc", cancellationToken),
            async () => await authorizations.RevokeByApplicationIdAsync(identifier, cancellationToken),
            async () => await authorizations.DeleteAsync(new OpenIddictEntityFrameworkCoreAuthorization<Guid> { Id = Guid.NewGuid() }, cancellationToken),
            async () => await applications.DeleteAsync(new OpenIddictEntityFrameworkCoreApplication<Guid> { Id = Guid.NewGuid() }, cancellationToken),
            async () => await tokenManager.RevokeAsync("subject", "client", "valid", "refresh_token", cancellationToken),
            async () => await tokenManager.RevokeByApplicationIdAsync(identifier, cancellationToken),
            async () => await authorizationManager.RevokeAsync("subject", "client", "valid", "ad-hoc", cancellationToken),
            async () => await authorizationManager.RevokeByApplicationIdAsync(identifier, cancellationToken),
            async () => await authorizationManager.DeleteAsync(new OpenIddictEntityFrameworkCoreAuthorization<Guid> { Id = Guid.NewGuid() }, cancellationToken),
            async () => await applicationManager.DeleteAsync(new OpenIddictEntityFrameworkCoreApplication<Guid> { Id = Guid.NewGuid() }, cancellationToken),
        ];

        foreach (var call in excluded)
        {
            var refusal = await Assert.ThrowsAsync<NotSupportedException>(call);
            Assert.Contains("ADR-ARCH-061 decision 1", refusal.Message, StringComparison.Ordinal);
        }
    }
}
