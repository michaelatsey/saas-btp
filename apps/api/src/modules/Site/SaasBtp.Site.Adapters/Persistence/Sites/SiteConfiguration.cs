using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SaasBtp.Site.Adapters.Persistence.Creations;

namespace SaasBtp.Site.Adapters.Persistence.Sites;

/// <summary>The mapping of a site to <c>site.sites</c>.</summary>
internal sealed class SiteConfiguration : IEntityTypeConfiguration<Domain.Sites.Site>
{
    public void Configure(EntityTypeBuilder<Domain.Sites.Site> builder)
    {
        builder.ToTable("sites", SiteTable.Schema);
        builder.HasKey(site => site.Id).HasName("pk_sites");
        builder.Property(site => site.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(site => site.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(site => site.Name).HasColumnName("name");
        builder.Property(site => site.State).HasColumnName("state");
        builder.Property(site => site.CreatedAt).HasColumnName("created_at");
        builder.Property(site => site.CreatedBy).HasColumnName("created_by");
        builder.Property(site => site.UpdatedAt).HasColumnName("updated_at");
        builder.Property(site => site.UpdatedBy).HasColumnName("updated_by");
        builder.Property<long>(AggregateVersion.PropertyName).HasColumnName("aggregate_version");

        // The receipt and the scope of its creation, on every column they share (contract.md BP-006 §3).
        builder.HasOne<CreationReceiptRecord>().WithMany()
            .HasForeignKey(site => new { site.Id, site.CreatedBy })
            .HasPrincipalKey(receipt => new { receipt.SiteId, receipt.CreatedBy })
            .HasConstraintName("fk_sites__creation_receipts");
        builder.HasOne<CreationScopeRecord>().WithMany()
            .HasForeignKey(site => new { site.Id, site.WorkspaceId, site.CreatedBy })
            .HasPrincipalKey(scope => new { scope.SiteId, scope.WorkspaceId, scope.CreatedBy })
            .HasConstraintName("fk_sites__creation_scopes");
    }
}
