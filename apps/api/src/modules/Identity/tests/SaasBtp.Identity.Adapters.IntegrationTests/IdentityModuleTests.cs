using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using SaasBtp.Identity.Adapters;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// The module's entry point on a host that has no configuration at all: startup, and the
/// build-time OpenAPI generation that performs one, need neither a database nor a secret
/// (ADR-ARCH-018 decision 5). And the destination list, a setting of the identity host
/// (ADR-ARCH-055 decision 2), read when it is first used.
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

    /// <summary>
    /// The destination list is read from the setting with no connection string: it is registered
    /// with or without a database (ADR-ARCH-055 decision 2, ADR-ARCH-018 decision 5).
    /// </summary>
    [Fact]
    public void ADR_ARCH_055_DestinationListIsReadFromTheSetting()
    {
        using var services = Services(new Dictionary<string, string?>
        {
            ["Contacts:Destinations:0"] = "+225",
            ["Contacts:Destinations:1"] = "+33",
        });

        var list = services.GetRequiredService<DestinationList>();

        Assert.Equal([33, 225], list.CountryCodes);
        Assert.Same(list, services.GetRequiredService<DestinationList>());
    }

    [Fact]
    public void ADR_ARCH_055_DestinationListIsRegisteredWithAConnectionStringToo()
    {
        using var services = Services(new Dictionary<string, string?>
        {
            ["ConnectionStrings:SaasBtp"] = "Host=identity-module-tests.invalid;Database=none",
            ["Contacts:Destinations:0"] = "+225",
        });

        Assert.Equal([225], services.GetRequiredService<DestinationList>().CountryCodes);
    }

    /// <summary>
    /// With its connection string, the module registers the contact reader once, built from the
    /// destination list it registers and the container's <see cref="ILookupNormalizer"/> (ADR-ARCH-052
    /// decision 4), and the accounts' repository once.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheContactReaderReadsWithTheRegisteredListAndTheContainersNormalizer(bool franceListed)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:SaasBtp"] = "Host=identity-module-tests.invalid;Database=none",
            ["Contacts:Destinations:0"] = "+225",
        };
        if (franceListed)
            settings["Contacts:Destinations:1"] = "+33";
        var services = new ServiceCollection().AddLogging();
        services.AddIdentityModule(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());

        Assert.Single(services, service => service.ServiceType == typeof(ContactReader));
        Assert.Single(services, service => service.ServiceType == typeof(IAccountRepository));

        // The container's normalizer replaced by one that records its calls: the reader must call it.
        var normalizer = new RecordingNormalizer();
        services.Replace(ServiceDescriptor.Scoped<ILookupNormalizer>(_ => normalizer));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<ContactReader>();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IAccountRepository>());
        Assert.True(reader.Read("+225 07 47 31 84 32").IsSuccess);
        Assert.Equal(franceListed, reader.Read("+33 6 12 34 56 78").IsSuccess);
        Assert.Equal("AWA@EXAMPLE.CI", reader.Read("awa@example.ci").Value.NormalizedValue);
        Assert.Contains("awa@example.ci", normalizer.Emails);
    }

    public static readonly TheoryData<string?> InvalidEntries = new(null, "", "225", "+999", "France");

    [Theory]
    [MemberData(nameof(InvalidEntries))]
    public void ADR_ARCH_055_MissingOrInvalidDestinationListFailsWhenFirstResolved(string? entry)
    {
        var settings = new Dictionary<string, string?>();
        if (entry is not null)
            settings["Contacts:Destinations:0"] = entry;

        using var services = Services(settings);

        var exception = Assert.Throws<OptionsValidationException>(() => services.GetRequiredService<DestinationList>());
        Assert.Contains("Contacts:Destinations", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>Identity's normalizer, recording the addresses it is given.</summary>
    private sealed class RecordingNormalizer : ILookupNormalizer
    {
        private readonly UpperInvariantLookupNormalizer _normalizer = new();

        public ConcurrentQueue<string> Emails { get; } = new();

        public string? NormalizeEmail(string? email)
        {
            if (email is not null)
                Emails.Enqueue(email);
            return _normalizer.NormalizeEmail(email);
        }

        public string? NormalizeName(string? name) => _normalizer.NormalizeName(name);
    }

    private static ServiceProvider Services(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return new ServiceCollection()
            .AddIdentityModule(configuration)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }
}
