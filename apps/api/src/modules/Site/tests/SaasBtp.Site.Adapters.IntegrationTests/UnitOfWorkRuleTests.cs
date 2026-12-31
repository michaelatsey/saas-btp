using MicroKit.Domain.Events;
using MicroKit.Persistence;
using MicroKit.Persistence.Abstractions;
using MicroKit.Persistence.EntityFrameworkCore;
using MicroKit.Persistence.EntityFrameworkCore.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Site.Adapters.Persistence;

namespace SaasBtp.Site.Adapters.IntegrationTests;

/// <summary>
/// The transaction rules of the Site unit of work (ADR-ARCH-033 §4, ADR-ARCH-034 §3, ADR-ARCH-054 decision 4), on
/// the context and unit of work that <c>AddSiteModule</c> registers.
/// </summary>
public sealed class UnitOfWorkRuleTests(SiteDatabase database)
{
    /// <summary>The ports of MicroKit's unit of work that name no context, which the host has from Access.</summary>
    private static readonly Type[] Neutral =
    [
        typeof(IUnitOfWork), typeof(ITransactionalContext), typeof(ITransactionalUnitOfWork), typeof(IResultUnitOfWork), typeof(IDomainEventsProvider),
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ADR_ARCH_033_ACommandWithoutATransactionIsRefused()
    {
        await using var module = ModuleServices.Start(database.Api);
        module.Subject.Current = Guid.NewGuid();
        await using var scope = module.Scope();

        var refusal = await Assert.ThrowsAnyAsync<Exception>(
            () => scope.ServiceProvider.GetRequiredService<SiteDbContext>().Set<Domain.Sites.Site>().CountAsync(Token));

        Assert.Contains("outside a transaction", refusal.GetBaseException().Message, StringComparison.Ordinal);
        Assert.Empty(module.Commands.Executed);
    }

    /// <summary>The SQL service is the unit of work of the same scope: it reads its subject, and refuses a read outside it.</summary>
    [Fact]
    public async Task ADR_ARCH_034_ASqlReadRunsInTheUnitOfWorkAndSeesItsSubject()
    {
        var user = Guid.NewGuid();
        await using var module = ModuleServices.Start(database.Api);
        module.Subject.Current = user;
        await using var scope = module.Scope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<EfUnitOfWork<SiteDbContext>>();
        var sql = scope.ServiceProvider.GetRequiredService<IUnitOfWorkSqlQuery<SiteDbContext>>();

        Assert.Same(unitOfWork, sql);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ReadSubjectAsync(sql, Token));
        Assert.Empty(module.Commands.Executed);

        Assert.Equal(user.ToString(), await unitOfWork.ExecuteAsync(static (sql, ct) => ReadSubjectAsync(sql, ct), sql, Token));
        Assert.Single(module.Commands.Executed);
    }

    [Fact]
    public async Task ADR_ARCH_033_WithoutASubjectNothingRuns()
    {
        await using var module = ModuleServices.Start(database.Api);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(module));

        Assert.StartsWith("A transaction was started without a subject", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(module.Commands.Executed);
    }

    [Fact]
    public async Task ADR_ARCH_054_Decision4_OnceTheSessionHasEndedNothingRuns()
    {
        await using var module = ModuleServices.Start(database.Api, TestSession.Ended);
        module.Subject.Current = Guid.NewGuid();

        await Assert.ThrowsAsync<UnitOfWorkSessionEndedException>(() => RunAsync(module));
        Assert.Empty(module.Commands.Executed);
    }

    [Fact]
    public async Task ADR_ARCH_054_Decision4_WithoutTheRecheckOfAHostNothingRuns()
    {
        await using var module = ModuleServices.Start(database.Api, recheck: null);
        module.Subject.Current = Guid.NewGuid();

        var refusal = await Assert.ThrowsAnyAsync<Exception>(() => RunAsync(module));

        Assert.Contains(nameof(SessionRecheckOptions.CheckSql), refusal.GetBaseException().Message, StringComparison.Ordinal);
        Assert.Empty(module.Commands.Executed);
    }

    /// <summary>
    /// Stand-ins for the registrations that the host has from Access, which this project may not reference
    /// (ADR-ARCH-034 decision 4): Site adds none beside them, and replaces none.
    /// </summary>
    [Fact]
    public void AddSiteModuleLeavesThePortsThatNameNoContextAsTheyWere()
    {
        var services = new ServiceCollection();
        foreach (var port in Neutral)
        {
            services.AddScoped(port, _ => throw new InvalidOperationException("A stand-in is never resolved."));
        }

        var before = services.ToArray();
        services.AddSiteModule(ModuleServices.Configuration(database.Api));

        Assert.Contains(services, service => service.ServiceType == typeof(EfUnitOfWork<SiteDbContext>));
        Assert.Equal(before, services.Where(service => Neutral.Contains(service.ServiceType)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void AddSiteModuleWithoutAConnectionStringRegistersNothing(string? connectionString)
    {
        var services = new ServiceCollection();

        services.AddSiteModule(ModuleServices.Configuration(connectionString));

        Assert.Empty(services);
    }

    private static async Task<string> ReadSubjectAsync(IUnitOfWorkSqlQuery<SiteDbContext> sql, CancellationToken ct) =>
        (await sql.SqlQueryAsync<string>($"select current_setting('app.user_id', true) as \"Value\"", ct)).Single();

    /// <summary>Runs a unit of work whose operation must never be reached.</summary>
    private static async Task RunAsync(ModuleServices module)
    {
        await using var scope = module.Scope();
        await scope.ServiceProvider.GetRequiredService<EfUnitOfWork<SiteDbContext>>().ExecuteAsync(
            static (_, _) =>
            {
                Assert.Fail("The operation of the unit of work ran.");
                return Task.CompletedTask;
            },
            0,
            Token);
    }
}
