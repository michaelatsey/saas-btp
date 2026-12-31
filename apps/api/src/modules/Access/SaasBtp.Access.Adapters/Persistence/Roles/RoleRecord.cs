using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace SaasBtp.Access.Adapters.Persistence.Roles;

/// <summary>
/// A role, in <c>access.roles</c> (ADR-ARCH-095 section 1). It is no aggregate: scripts write it and the SQL functions of
/// Access read it. It is mapped so that <c>MappingMatchesMigratedSchema</c> compares its table like every other
/// (ADR-ARCH-033 §3); nothing queries it at run time.
/// </summary>
internal sealed class RoleRecord
{
    /// <summary>The role's UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>The company that made it; null for a role the product offers.</summary>
    public Guid? OrganizationId { get; set; }

    /// <summary>Its name, as stored.</summary>
    public string Token { get; set; } = "";
}

/// <summary>The mapping of <see cref="RoleRecord"/>, as <c>0023__access__create_roles.sql</c> creates its table.</summary>
internal sealed class RoleConfiguration : IEntityTypeConfiguration<RoleRecord>
{
    /// <summary>The length of <c>authorized_works_manager</c>, the longest token.</summary>
    public const int TokenLength = 24;

    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<RoleRecord> builder)
    {
        builder.ToTable("roles", AccessTable.Schema);
        builder.HasKey(role => role.Id).HasName("pk_roles");
        builder.Property(role => role.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(role => role.OrganizationId).HasColumnName("organization_id");
        builder.Property(role => role.Token).HasColumnName("token").HasMaxLength(TokenLength);

        // An offered role has no organization, and exists once.
        builder.HasIndex(role => new { role.OrganizationId, role.Token })
            .IsUnique()
            .AreNullsDistinct(false)
            .HasDatabaseName("ux_roles__organization_id_token");
    }
}
