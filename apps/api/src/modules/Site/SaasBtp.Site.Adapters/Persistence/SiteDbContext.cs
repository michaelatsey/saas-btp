using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SaasBtp.Site.Adapters.Persistence.Creations;
using SaasBtp.Site.Adapters.Persistence.Sites;
using SaasBtp.Site.Domain.Sites;
using SaasBtp.Site.Domain.Workspaces;

namespace SaasBtp.Site.Adapters.Persistence;

/// <summary>
/// The Site module's database context, on the <c>site</c> schema only (ADR-ARCH-033 §3, ADR-ARCH-034
/// §3). It never creates or alters the schema: the migration runner owns it, and
/// <c>MappingMatchesMigratedSchema</c> compares this mapping with what the runner migrated.
/// </summary>
/// <remarks>
/// The three rows of a creation reference one another both ways. The model declares the site's relations
/// to its receipt and to its scope, so that EF Core inserts the site last; it leaves out the two keys back,
/// so that it sees no cycle (ADR-ARCH-033 §5). Every value is set by the API before the write, so no row is
/// read back when it is inserted.
/// </remarks>
internal sealed class SiteDbContext(DbContextOptions<SiteDbContext> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.AddActorConvention().AddAuditInstantConvention();

        configurationBuilder.Properties<SiteId>().HaveConversion<SiteIdConverter>();
        configurationBuilder.Properties<WorkspaceId>().HaveConversion<WorkspaceIdConverter>();
        configurationBuilder.Properties<SiteName>().HaveConversion<SiteNameConverter>().HaveMaxLength(SiteName.MaxLength);
        configurationBuilder.Properties<SiteState>().HaveConversion<SiteStateConverter>().HaveMaxLength(SiteTable.StateLength);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(SiteTable.Schema);

        modelBuilder.ApplyConfiguration(new CreationReceiptConfiguration());
        modelBuilder.ApplyConfiguration(new CreationScopeConfiguration());
        modelBuilder.ApplyConfiguration(new SiteConfiguration());
    }
}
