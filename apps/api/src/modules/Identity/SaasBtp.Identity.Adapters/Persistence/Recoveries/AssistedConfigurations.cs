using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SaasBtp.Identity.Adapters.Persistence.Accounts;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Persistence.Recoveries;

/// <summary>
/// The mapping of <see cref="AssistedRequestRecord"/> onto <c>identity.assisted_requests</c>, as
/// <c>0019__identity__create_assisted_recoveries.sql</c> creates it. It names no foreign key: the script says why.
/// </summary>
internal sealed class AssistedRequestConfiguration : IEntityTypeConfiguration<AssistedRequestRecord>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<AssistedRequestRecord> builder)
    {
        builder.HasKey(request => request.Id);
        builder.Property(request => request.Id).ValueGeneratedNever();
        builder.Property(request => request.RequesterName).HasMaxLength(AssistedRequest.MaxRequesterLength).IsRequired();
        builder.Property(request => request.FormerContactKind).HasConversion(new ContactKindConverter()).HasMaxLength(ContactKindConverter.TokenLength);
        builder.Property(request => request.FormerContactValue).HasMaxLength(ContactConfiguration.ValueLength).IsRequired();
        builder.Property(request => request.FormerContactNormalizedValue).HasMaxLength(ContactConfiguration.NormalizedValueLength).IsRequired();
        builder.Property(request => request.NewContactKind).HasConversion(new ContactKindConverter()).HasMaxLength(ContactKindConverter.TokenLength);
        builder.Property(request => request.NewContactValue).HasMaxLength(ContactConfiguration.ValueLength).IsRequired();
        builder.Property(request => request.NewContactNormalizedValue).HasMaxLength(ContactConfiguration.NormalizedValueLength).IsRequired();
        builder.HasIndex(request => new { request.NewContactNormalizedValue, request.RequestedAt }).IsUnique();
    }
}

/// <summary>
/// The mapping of <see cref="AssistedRecoveryRecord"/> onto <c>identity.assisted_recovery_records</c>, as
/// <c>0019__identity__create_assisted_recoveries.sql</c> creates it and <c>0020__identity__record_assisted_recovery_outcomes.sql</c>
/// changes it.
/// </summary>
internal sealed class AssistedRecoveryConfiguration : IEntityTypeConfiguration<AssistedRecoveryRecord>
{
    /// <summary>The length of the entry's column.</summary>
    public const int EntryLength = 20;

    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<AssistedRecoveryRecord> builder)
    {
        builder.HasKey(record => record.Id);
        builder.Property(record => record.Id).ValueGeneratedNever();
        builder.Property(record => record.Entry).HasMaxLength(EntryLength).IsRequired();
        builder.Property(record => record.RequesterName).HasMaxLength(AssistedRequest.MaxRequesterLength).IsRequired();
        builder.Property(record => record.NewContactKind).HasConversion(new ContactKindConverter()).HasMaxLength(ContactKindConverter.TokenLength);
        builder.Property(record => record.NewContactValue).HasMaxLength(ContactConfiguration.ValueLength).IsRequired();
        builder.Property(record => record.NewContactNormalizedValue).HasMaxLength(ContactConfiguration.NormalizedValueLength).IsRequired();
        builder.Property(record => record.Replaces).HasColumnType("jsonb").IsRequired();
        builder.HasIndex(record => new { record.RecoveryId, record.Entry }).IsUnique();

        // One outcome row per recovery (0020__identity__record_assisted_recovery_outcomes.sql).
        builder.HasIndex(record => record.RecoveryId).IsUnique().HasFilter($"(entry)::text <> '{AssistedRecoveryRecord.Requested}'::text");
    }
}

/// <summary>The mapping of <see cref="AssistedRecoveryWaitRecord"/> onto <c>identity.assisted_recovery_waits</c>.</summary>
internal sealed class AssistedRecoveryWaitConfiguration : IEntityTypeConfiguration<AssistedRecoveryWaitRecord>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<AssistedRecoveryWaitRecord> builder)
    {
        builder.HasKey(wait => wait.Id);
        builder.Property(wait => wait.Id).ValueGeneratedNever();
        builder.Property(wait => wait.NormalizedValue).HasMaxLength(ContactConfiguration.NormalizedValueLength).IsRequired();
        builder.HasIndex(wait => wait.NormalizedValue).IsUnique();
    }
}
