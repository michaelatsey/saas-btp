using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SaasBtp.Access.Domain.FoundingReferences;

namespace SaasBtp.Access.Adapters.Persistence.FoundingReferences;

/// <summary>The mapping of a founding reference to <c>access.founding_references</c>.</summary>
internal sealed class FoundingReferenceConfiguration : IEntityTypeConfiguration<FoundingReference>
{
    /// <summary>The reference, given once across every account (<c>0022__access__create_founding_references.sql</c>).</summary>
    public const string PrimaryKey = "pk_founding_references";

    /// <summary>One reference for each account and rank (<c>0022__access__create_founding_references.sql</c>).</summary>
    public const string RankKey = "ux_founding_references__user_id_rank";

    public void Configure(EntityTypeBuilder<FoundingReference> builder)
    {
        AccessTable.Root(builder, "founding_references", PrimaryKey);
        builder.Property(r => r.UserId).HasColumnName("user_id");
        builder.Property(r => r.Rank).HasColumnName("rank");
        builder.HasIndex(r => new { r.UserId, r.Rank }).IsUnique().HasDatabaseName(RankKey);
    }
}
