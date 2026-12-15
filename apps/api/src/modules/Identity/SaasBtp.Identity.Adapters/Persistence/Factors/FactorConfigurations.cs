using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SaasBtp.Identity.Adapters.Persistence.CodeChallenges;

namespace SaasBtp.Identity.Adapters.Persistence.Factors;

/// <summary>
/// The mapping of <see cref="FactorRecord"/> onto <c>identity.factors</c>, as
/// <c>0014__identity__create_factor.sql</c> creates it. The table, column, key and index names are
/// <see cref="StoreNames"/>'.
/// </summary>
internal sealed class FactorConfiguration : IEntityTypeConfiguration<FactorRecord>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<FactorRecord> builder)
    {
        builder.HasKey(factor => factor.Id);
        builder.Property(factor => factor.Id).ValueGeneratedNever();
        builder.HasOne<AccountUser>().WithMany().HasForeignKey(factor => factor.AccountId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(factor => factor.AccountId).IsUnique();
    }
}

/// <summary>
/// The mapping of <see cref="FactorCodeRecord"/> onto <c>identity.factor_codes</c>, as
/// <c>0014__identity__create_factor.sql</c> creates it.
/// </summary>
internal sealed class FactorCodeConfiguration : IEntityTypeConfiguration<FactorCodeRecord>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<FactorCodeRecord> builder)
    {
        builder.HasKey(code => code.Id);
        builder.Property(code => code.Id).ValueGeneratedNever();
        builder.Property(code => code.Hash).HasMaxLength(CodeChallengeConfiguration.HashLength).IsRequired();
        builder.HasOne<FactorRecord>().WithMany().HasForeignKey(code => code.FactorId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(code => code.FactorId);
    }
}
