using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenIddict.Abstractions;
using SaasBtp.Identity.Adapters;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// The module's entry point on a host that has no configuration at all: startup, and the
/// build-time OpenAPI generation that performs one, need neither a database nor a secret
/// (ADR-ARCH-018 decision 5).
/// </summary>
public sealed class IdentityModuleTests
{
    [Fact]
    public async Task TheModuleRegistersAndMapsWithNoConfiguration()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // An empty builder reads no environment variable, settings file or command line.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseTestServer();
        builder.Services.AddRouting();

        // Every registration the module makes must be resolvable as registered.
        builder.Host.UseDefaultServiceProvider(options =>
        {
            options.ValidateOnBuild = true;
            options.ValidateScopes = true;
        });

        builder.Services.AddIdentityModule(builder.Configuration);

        await using var app = builder.Build();
        app.MapGroup("/api/v1").MapIdentityEndpoints();

        var exception = await Record.ExceptionAsync(() => app.StartAsync(cancellationToken));

        Assert.Null(exception);
        await app.StopAsync(cancellationToken);
    }

    /// <summary>
    /// With its connection string, the module registers its context, Identity's user manager and
    /// OpenIddict's managers, every registration resolvable as registered, without connecting: the
    /// server named does not exist.
    /// </summary>
    [Fact]
    public async Task TheModuleRegistersItsStoresWithAConnectionStringWithoutConnecting()
    {
        await using var module = ModuleServices.Start("Host=identity-module-tests.invalid;Database=none");
        await using var scope = module.Scope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<Persistence.IdentityStoreDbContext>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<UserManager<Persistence.AccountUser>>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IOpenIddictScopeManager>());
    }
}
