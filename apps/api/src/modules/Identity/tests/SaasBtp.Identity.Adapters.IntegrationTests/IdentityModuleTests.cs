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
using SaasBtp.Identity.Features.Ports;
using Jobs = SaasBtp.Identity.Adapters.Scheduling;
using NoticeJobs = SaasBtp.Identity.Adapters.Notices;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// The module's entry point on a host that has no configuration at all: without a connection string
/// it registers no persistence, so that the host starts with no database (ADR-ARCH-018 decision 5);
/// the identity host does not call it while it generates its OpenAPI document (ADR-ARCH-057
/// decision 9). And the settings of the identity host it registers in every case, each read when it
/// is first used: the destination list (ADR-ARCH-055 decision 2) and the Turnstile verifier's
/// settings (ADR-ARCH-055 decision 1).
/// </summary>
public sealed class IdentityModuleTests
{
    /// <summary>
    /// Outside Production. An empty builder's environment is Production by default, where the host
    /// refuses to start without the delivery's settings (#264, Done when 5): see
    /// <see cref="InProductionTheModuleRefusesToStartWithoutTheDeliverySettings"/>.
    /// </summary>
    [Fact]
    public async Task TheModuleRegistersAndMapsWithNoConfiguration()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // An empty builder reads no environment variable, settings file or command line.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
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
        app.MapIdentityEndpoints();

        var exception = await Record.ExceptionAsync(() => app.StartAsync(cancellationToken));

        Assert.Null(exception);
        await app.StopAsync(cancellationToken);
    }

    /// <summary>
    /// In Production the module, registered through its entry point on the host's configuration,
    /// refuses the start without the delivery's settings (#264, Done when 5), naming them.
    /// </summary>
    [Fact]
    public async Task InProductionTheModuleRefusesToStartWithoutTheDeliverySettings()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseTestServer();
        builder.Services.AddRouting();
        builder.Services.AddIdentityModule(builder.Configuration);

        await using var app = builder.Build();
        app.MapIdentityEndpoints();

        // Each of the three groups fails on its own, so the start reports them together.
        var exception = await Assert.ThrowsAsync<AggregateException>(() => app.StartAsync(cancellationToken));
        Assert.All(exception.InnerExceptions, inner => Assert.IsType<OptionsValidationException>(inner));
        Assert.Contains("Delivery:Twilio", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Delivery:Resend", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Messages", exception.Message, StringComparison.Ordinal);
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
        Assert.Single(services, service => service.ServiceType == typeof(ISignInAccountStore));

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

    /// <summary>
    /// With its settings and a connection string, the module registers the Turnstile verifier and the
    /// accepted-token store once each, and one clock, all resolvable (the maintainer's decisions on F9
    /// and F13: one registration method, the verifier outside the connection-string gate).
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_055_TheModuleRegistersTheTurnstileVerifierAndTheTokenStoreOnce()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddIdentityModule(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:SaasBtp"] = "Host=identity-module-tests.invalid;Database=none",
            ["Contacts:Destinations:0"] = "+225",
            ["Turnstile:SecretKey"] = TurnstileHarness.AlwaysFailingSecret,
            ["Turnstile:Hostname"] = TurnstileHarness.Hostname,
        }).Build());

        Assert.Single(services, service => service.ServiceType == typeof(ITurnstileVerifier));
        Assert.Single(services, service => service.ServiceType == typeof(ITurnstileTokenStore));
        Assert.Single(services, service => service.ServiceType == typeof(TimeProvider));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ITurnstileVerifier>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ITurnstileTokenStore>());
    }

    /// <summary>
    /// With a connection string, the module registers its scheduler as the one hosted service of that
    /// type, and its jobs in order: the revocation of the authorizations whose code was never exchanged
    /// (#272), the OpenIddict pruning and the Turnstile one (contract.md §5, #266), the daily ceiling's alerts,
    /// the recoveries' effects (#282), the notices' retries and alerts (#275), the past days' counts (ADR-ARCH-062, #269), then the erasures (ADR-ARCH-079), the
    /// records' retention right before the notices' erasure (ADR-ARCH-081); without one,
    /// neither, since a job runs in a unit of work. The identity host does not call
    /// the entry point while it generates its OpenAPI document (<c>Program.cs</c>), so the scheduler is
    /// not registered then either.
    /// </summary>
    [Fact]
    public void ContractSection5_TheSchedulerAndItsJobsAreRegisteredOnlyWithAConnectionString()
    {
        var withDatabase = new ServiceCollection().AddIdentityModule(ModuleServices.Configuration("Host=identity-module-tests.invalid;Database=none"));
        var withoutDatabase = new ServiceCollection().AddIdentityModule(new ConfigurationBuilder().Build());

        Assert.Single(withDatabase, service => service.ServiceType == typeof(IHostedService) && service.ImplementationType == typeof(Jobs.Scheduler));
        Assert.Equal(
            [
                nameof(Jobs.UnredeemedAuthorizationRevocation), nameof(Jobs.OpenIddictPruning),
                nameof(Jobs.TurnstileTokenPruning), nameof(Jobs.DailyCeilingAlerts), nameof(Jobs.RecoveryEffects),
                nameof(NoticeJobs.NoticeRetries), nameof(NoticeJobs.NoticeAlerts), nameof(Jobs.DailyCountPruning),
                nameof(Jobs.CodeChallengeErasureJob), nameof(Jobs.RecoveryWaitErasureJob), nameof(Jobs.RecordRetentionJob),
                nameof(Jobs.NoticeErasureJob),
                nameof(Jobs.DeliveryStatusErasureJob), nameof(Jobs.AccountRecordErasureJob),
            ],
            withDatabase.Select(service => service.ImplementationInstance).OfType<Jobs.ScheduledJob>().Select(job => job.Name));
        Assert.DoesNotContain(withoutDatabase, service => service.ImplementationType == typeof(Jobs.Scheduler));
        Assert.DoesNotContain(withoutDatabase, service => service.ImplementationInstance is Jobs.ScheduledJob);
    }

    /// <summary>
    /// With a connection string, the module registers the code hasher over Identity's password hasher,
    /// the two code handlers and the challenges' repository once each, all resolvable (#394, #262's
    /// ports, ADR-ARCH-042 decision 2); without one, none of them, since each needs the store.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_042_TheCodeHasherTheHandlersAndTheChallengesAreRegisteredOnce()
    {
        var withDatabase = new ServiceCollection().AddLogging()
            .AddIdentityModule(ModuleServices.Configuration("Host=identity-module-tests.invalid;Database=none"));
        var withoutDatabase = new ServiceCollection().AddIdentityModule(new ConfigurationBuilder().Build());
        Type[] codeServices =
        [
            typeof(ICodeHasher),
            typeof(Features.Codes.Issue.IssueCodeHandler),
            typeof(Features.Codes.Verify.VerifyCodeHandler),
            typeof(Domain.Codes.ICodeChallengeRepository),
        ];

        foreach (var type in codeServices)
        {
            Assert.Single(withDatabase, service => service.ServiceType == type);
            Assert.DoesNotContain(withoutDatabase, service => service.ServiceType == type);
        }

        await using var provider = withDatabase.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        Assert.IsType<Adapters.Codes.PasswordCodeHasher>(scope.ServiceProvider.GetRequiredService<ICodeHasher>());
        foreach (var type in codeServices)
            Assert.NotNull(scope.ServiceProvider.GetRequiredService(type));
    }

    /// <summary>
    /// Without a connection string the verifier, which needs a secret and no database, is still
    /// registered; the store, which needs the database, is not.
    /// </summary>
    [Fact]
    public void ADR_ARCH_055_WithoutAConnectionStringTheVerifierIsRegisteredAndTheStoreIsNot()
    {
        var services = new ServiceCollection().AddIdentityModule(new ConfigurationBuilder().Build());

        Assert.Single(services, service => service.ServiceType == typeof(ITurnstileVerifier));
        Assert.DoesNotContain(services, service => service.ServiceType == typeof(ITurnstileTokenStore));
    }

    public static readonly TheoryData<string?, string?> InvalidTurnstileSettings = new()
    {
        { null, TurnstileHarness.Hostname },
        { " ", TurnstileHarness.Hostname },
        { TurnstileHarness.AlwaysFailingSecret, null },
        { TurnstileHarness.AlwaysFailingSecret, "https://identity.saasbtp.test/" },
        { TurnstileHarness.AlwaysFailingSecret, "203.0.113.7" },
    };

    /// <summary>A missing secret, or a hostname that is not a DNS name, fails when the verifier is first resolved, naming the settings.</summary>
    [Theory]
    [MemberData(nameof(InvalidTurnstileSettings))]
    public async Task ADR_ARCH_055_MissingOrInvalidTurnstileSettingsFailWhenFirstResolved(string? secret, string? hostname)
    {
        var settings = new Dictionary<string, string?>();
        if (secret is not null)
            settings["Turnstile:SecretKey"] = secret;
        if (hostname is not null)
            settings["Turnstile:Hostname"] = hostname;
        await using var provider = new ServiceCollection()
            .AddIdentityModule(new ConfigurationBuilder().AddInMemoryCollection(settings).Build())
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();

        var exception = Assert.Throws<OptionsValidationException>(() => scope.ServiceProvider.GetRequiredService<ITurnstileVerifier>());
        Assert.Contains("Turnstile:SecretKey", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Turnstile:Hostname", exception.Message, StringComparison.Ordinal);
        if (secret is { Length: > 1 })
            Assert.DoesNotContain(secret, exception.Message, StringComparison.Ordinal);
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
