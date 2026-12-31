using MicroKit.Domain.ValueObjects.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SaasBtp.Site.Domain.Sites;
using SaasBtp.Site.Domain.Workspaces;

namespace SaasBtp.Site.Adapters.Persistence.Creations;

/// <summary>
/// The scope of a creation, in <c>site.creation_scopes</c> (contract.md BP-006 §3): the workspace in which this
/// person used this reference. It is no aggregate. Its author reads it while they take part in the workspace.
/// </summary>
internal sealed class CreationScopeRecord
{
    /// <summary>The reference of the creation, which is the site's identifier.</summary>
    public required SiteId SiteId { get; init; }

    /// <summary>The person who created the site.</summary>
    public required Actor CreatedBy { get; init; }

    /// <summary>The workspace of the site.</summary>
    public required WorkspaceId WorkspaceId { get; init; }
}

/// <summary>The mapping of <see cref="CreationScopeRecord"/>.</summary>
internal sealed class CreationScopeConfiguration : IEntityTypeConfiguration<CreationScopeRecord>
{
    public void Configure(EntityTypeBuilder<CreationScopeRecord> builder)
    {
        builder.ToTable("creation_scopes", SiteTable.Schema);
        builder.HasKey(scope => scope.SiteId).HasName("pk_creation_scopes");
        builder.Property(scope => scope.SiteId).HasColumnName("site_id").ValueGeneratedNever();
        builder.Property(scope => scope.CreatedBy).HasColumnName("created_by");
        builder.Property(scope => scope.WorkspaceId).HasColumnName("workspace_id");
        builder.HasAlternateKey(scope => new { scope.SiteId, scope.WorkspaceId, scope.CreatedBy })
            .HasName("ux_creation_scopes__site_id_workspace_id_created_by");
    }
}
