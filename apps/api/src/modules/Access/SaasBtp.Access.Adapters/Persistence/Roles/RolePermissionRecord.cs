using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace SaasBtp.Access.Adapters.Persistence.Roles;

/// <summary>
/// A permission that a role allows, in <c>access.role_permissions</c> (ADR-ARCH-095 section 1). Mapped for the same reason
/// as <see cref="RoleRecord"/>, and queried by nothing at run time.
/// </summary>
internal sealed class RolePermissionRecord
{
    /// <summary>The row's UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>The role that allows it.</summary>
    public Guid RoleId { get; set; }

    /// <summary>The permission's token, as stored.</summary>
    public string Permission { get; set; } = "";

    /// <summary>What it is asked of, as stored: <c>workspace</c> or <c>organization</c>.</summary>
    public string Level { get; set; } = "";
}

/// <summary>The mapping of <see cref="RolePermissionRecord"/>, as <c>0023__access__create_roles.sql</c> creates its table.</summary>
internal sealed class RolePermissionConfiguration : IEntityTypeConfiguration<RolePermissionRecord>
{
    /// <summary>The length of a permission's column.</summary>
    public const int PermissionLength = 50;

    /// <summary>The length of <c>organization</c>, the longest level.</summary>
    public const int LevelLength = 12;

    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<RolePermissionRecord> builder)
    {
        builder.ToTable("role_permissions", AccessTable.Schema);
        builder.HasKey(allowed => allowed.Id).HasName("pk_role_permissions");
        builder.Property(allowed => allowed.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(allowed => allowed.RoleId).HasColumnName("role_id");
        builder.Property(allowed => allowed.Permission).HasColumnName("permission").HasMaxLength(PermissionLength);
        builder.Property(allowed => allowed.Level).HasColumnName("level").HasMaxLength(LevelLength);
        builder.HasIndex(allowed => new { allowed.RoleId, allowed.Permission })
            .IsUnique()
            .HasDatabaseName("ux_role_permissions__role_id_permission");
        builder.HasOne<RoleRecord>().WithMany().HasForeignKey(allowed => allowed.RoleId)
            .HasConstraintName("fk_role_permissions__roles")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
