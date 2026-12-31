using MicroKit.Domain.ValueObjects.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SaasBtp.Site.Domain.Sites;

namespace SaasBtp.Site.Adapters.Persistence.Creations;

/// <summary>
/// The receipt of a creation, in <c>site.creation_receipts</c> (contract.md BP-006 §3): that this person used
/// this reference, and nothing of a workspace. It is no aggregate. Its author reads it whatever became of
/// their access.
/// </summary>
internal sealed class CreationReceiptRecord
{
    /// <summary>The reference of the creation, which is the site's identifier.</summary>
    public required SiteId SiteId { get; init; }

    /// <summary>The person who created the site.</summary>
    public required Actor CreatedBy { get; init; }
}

/// <summary>The mapping of <see cref="CreationReceiptRecord"/>.</summary>
internal sealed class CreationReceiptConfiguration : IEntityTypeConfiguration<CreationReceiptRecord>
{
    public void Configure(EntityTypeBuilder<CreationReceiptRecord> builder)
    {
        builder.ToTable("creation_receipts", SiteTable.Schema);
        builder.HasKey(receipt => receipt.SiteId).HasName("pk_creation_receipts");
        builder.Property(receipt => receipt.SiteId).HasColumnName("site_id").ValueGeneratedNever();
        builder.Property(receipt => receipt.CreatedBy).HasColumnName("created_by");
        builder.HasAlternateKey(receipt => new { receipt.SiteId, receipt.CreatedBy })
            .HasName("ux_creation_receipts__site_id_created_by");
    }
}
