using MicroKit.Domain.ValueObjects.Common;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Site.Adapters.Persistence;
using SaasBtp.Site.Adapters.Persistence.Creations;
using SaasBtp.Site.Domain.People;
using SaasBtp.Site.Domain.Sites;
using SaasBtp.Site.Domain.Workspaces;

namespace SaasBtp.Site.Adapters.IntegrationTests;

/// <summary>
/// The three rows written through the module's own context and unit of work. The class has a database of its own:
/// one test commits another body of <c>site.may_read_site</c>.
/// </summary>
public sealed class CreationMappingTests(SiteDatabase database) : IClassFixture<SiteDatabase>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ASiteIsWrittenWithItsTwoRecordsAndReadBackAsItWas()
    {
        var company = await Company.FoundAsync(database);
        await using var module = ModuleServices.Start(database.Api);
        module.Subject.Current = company.Owner.UserId;

        var written = await WriteAsync(module, company);

        await using var scope = module.Scope();
        var context = scope.ServiceProvider.GetRequiredService<SiteDbContext>();
        var read = await scope.ServiceProvider.GetRequiredService<EfUnitOfWork<SiteDbContext>>().ExecuteAsync(
            static async (state, ct) => (
                Site: await state.context.Set<Domain.Sites.Site>().SingleAsync(site => site.Id == state.Id, ct),
                Receipt: await state.context.Set<CreationReceiptRecord>().SingleAsync(receipt => receipt.SiteId == state.Id, ct),
                Scope: await state.context.Set<CreationScopeRecord>().SingleAsync(record => record.SiteId == state.Id, ct)),
            (context, written.Id),
            Token);

        Assert.Equal(written.WorkspaceId, read.Site.WorkspaceId);
        Assert.Equal(written.Name, read.Site.Name);
        Assert.Equal(SiteState.InProgress, read.Site.State);
        Assert.Equal(ModuleServices.Now, read.Site.CreatedAt);
        Assert.Equal(new Actor(company.Owner.Actor), read.Site.CreatedBy);
        Assert.Null(read.Site.UpdatedAt);
        Assert.Null(read.Site.UpdatedBy);
        Assert.Equal(written.CreatedBy, read.Receipt.CreatedBy);
        Assert.Equal((written.WorkspaceId, written.CreatedBy), (read.Scope.WorkspaceId, read.Scope.CreatedBy));
    }

    /// <summary>Nothing is read back while the rows are inserted: a site that its author cannot read is written all the same.</summary>
    [Fact]
    public async Task ASiteThatItsAuthorCannotReadIsWrittenAllTheSame()
    {
        var company = await Company.FoundAsync(database);
        await using var module = ModuleServices.Start(database.Api);
        module.Subject.Current = company.Owner.UserId;
        await database.ChangeAsync(ReadingTests.MayReadSite("false"));
        try
        {
            var written = await WriteAsync(module, company);

            Assert.Equal(Rows.All, await database.StoredAsync(written.Id.Value));
            await using var session = await database.AsAsync(company.Owner.UserId);
            Assert.Equal(new Rows(0, 1, 1), await session.RowsAsync(written.Id.Value));
        }
        finally
        {
            await database.ChangeAsync(ReadingTests.MayReadSite("access.may_act_in(may_read_site.workspace_id)"));
        }
    }

    private static async Task<Domain.Sites.Site> WriteAsync(ModuleServices module, Company company)
    {
        var site = Domain.Sites.Site.Create(
            new SiteId(Guid.CreateVersion7()),
            new WorkspaceId(company.WorkspaceId),
            SiteName.Create(" Résidence du Parc ").Value,
            new UserId(company.Owner.UserId),
            new FakeTimeProvider(ModuleServices.Now));

        await using var scope = module.Scope();
        var context = scope.ServiceProvider.GetRequiredService<SiteDbContext>();
        await scope.ServiceProvider.GetRequiredService<EfUnitOfWork<SiteDbContext>>().ExecuteAsync(
            static async (state, ct) =>
            {
                // The site first: the model, not this order, puts it last.
                state.context.Add(state.site);
                state.context.Add(new CreationScopeRecord { SiteId = state.site.Id, WorkspaceId = state.site.WorkspaceId, CreatedBy = state.site.CreatedBy });
                state.context.Add(new CreationReceiptRecord { SiteId = state.site.Id, CreatedBy = state.site.CreatedBy });
                await state.context.SaveChangesAsync(ct);
            },
            (context, site),
            Token);
        return site;
    }
}
