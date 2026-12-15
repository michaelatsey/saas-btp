using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SaasBtp.Identity.Adapters.Persistence.Accounts;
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

/// <summary>
/// The mapping of <see cref="FactorProofRecord"/> onto <c>identity.factor_proofs</c>, as
/// <c>0015__identity__create_factor_proofs.sql</c> creates it.
/// </summary>
internal sealed class FactorProofConfiguration : IEntityTypeConfiguration<FactorProofRecord>
{
    /// <summary>The length of an operation's name.</summary>
    public const int OperationLength = 32;

    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<FactorProofRecord> builder)
    {
        builder.HasKey(proof => proof.Id);
        builder.Property(proof => proof.Id).ValueGeneratedNever();
        builder.Property(proof => proof.Operation).HasMaxLength(OperationLength).IsRequired();
        builder.Property(proof => proof.Target).HasMaxLength(ContactConfiguration.NormalizedValueLength);
        builder.HasOne<AccountUser>().WithMany().HasForeignKey(proof => proof.AccountId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(proof => new { proof.AccountId, proof.SessionId });
    }
}

/// <summary>
/// The mapping of <see cref="FactorFailureRecord"/> onto <c>identity.factor_failures</c>, as
/// <c>0015__identity__create_factor_proofs.sql</c> creates it.
/// </summary>
internal sealed class FactorFailureConfiguration : IEntityTypeConfiguration<FactorFailureRecord>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<FactorFailureRecord> builder)
    {
        builder.HasKey(failure => failure.Id);
        builder.Property(failure => failure.Id).ValueGeneratedNever();
        builder.Property(failure => failure.Contact).HasMaxLength(ContactConfiguration.NormalizedValueLength).IsRequired();
        builder.HasOne<AccountUser>().WithMany().HasForeignKey(failure => failure.AccountId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(failure => new { failure.AccountId, failure.SessionId });
        builder.HasIndex(failure => new { failure.AccountId, failure.Contact, failure.FailedAt });
    }
}
