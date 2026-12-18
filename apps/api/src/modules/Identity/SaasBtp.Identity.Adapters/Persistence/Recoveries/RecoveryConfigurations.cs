using MicroKit.Domain.ValueObjects.Common;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using SaasBtp.Identity.Adapters.Persistence.Accounts;
using SaasBtp.Identity.Domain.Recoveries;

namespace SaasBtp.Identity.Adapters.Persistence.Recoveries;

/// <summary>
/// The mapping of <see cref="RecoveryRecord"/> onto <c>identity.recoveries</c>, as
/// <c>0017__identity__create_recoveries.sql</c> creates it. The table, column, key and index names are
/// <see cref="StoreNames"/>'.
/// </summary>
internal sealed class RecoveryConfiguration : IEntityTypeConfiguration<RecoveryRecord>
{
    /// <summary>The length of the outcome's column.</summary>
    public const int OutcomeLength = 20;

    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<RecoveryRecord> builder)
    {
        builder.HasKey(recovery => recovery.Id);
        builder.Property(recovery => recovery.Id).ValueGeneratedNever();
        builder.Property(recovery => recovery.Kind).HasConversion(new RecoveryKindConverter()).HasMaxLength(RecoveryKindConverter.TokenLength);
        builder.Property(recovery => recovery.AddedContactKind).HasConversion(new ContactKindConverter()).HasMaxLength(ContactKindConverter.TokenLength);
        builder.Property(recovery => recovery.AddedContactValue).HasMaxLength(ContactConfiguration.ValueLength);
        builder.Property(recovery => recovery.AddedContactNormalizedValue).HasMaxLength(ContactConfiguration.NormalizedValueLength);
        builder.Property(recovery => recovery.RequesterContactNormalizedValue).HasMaxLength(ContactConfiguration.NormalizedValueLength).IsRequired();
        builder.Property(recovery => recovery.Outcome).HasMaxLength(OutcomeLength);
        builder.Property(recovery => recovery.CreatedBy).HasMaxLength(Actor.MaxLength).IsRequired();
        builder.Property(recovery => recovery.UpdatedBy).HasMaxLength(Actor.MaxLength);
        builder.HasOne<AccountUser>().WithMany().HasForeignKey(recovery => recovery.AccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(recovery => recovery.AccountId).IsUnique().HasFilter("outcome is null");
        builder.HasMany(recovery => recovery.Removals).WithOne().HasForeignKey(removal => removal.RecoveryId).OnDelete(DeleteBehavior.Cascade);

        // Declared here so that StoreNames names its column: MicroKit's convention adds the property only
        // when the model is finalized, after OnModelCreating.
        builder.Property<long>(AggregateVersion.PropertyName);
    }
}

/// <summary>The mapping of <see cref="RecoveryRemovalRecord"/> onto <c>identity.recovery_removals</c>.</summary>
internal sealed class RecoveryRemovalConfiguration : IEntityTypeConfiguration<RecoveryRemovalRecord>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<RecoveryRemovalRecord> builder)
    {
        builder.HasKey(removal => removal.Id);
        builder.Property(removal => removal.Id).ValueGeneratedNever();
        builder.Property(removal => removal.Kind).HasConversion(new ContactKindConverter()).HasMaxLength(ContactKindConverter.TokenLength);
        builder.Property(removal => removal.Value).HasMaxLength(ContactConfiguration.ValueLength).IsRequired();
        builder.Property(removal => removal.NormalizedValue).HasMaxLength(ContactConfiguration.NormalizedValueLength).IsRequired();
        builder.HasIndex(removal => new { removal.RecoveryId, removal.NormalizedValue }).IsUnique();
    }
}

/// <summary>The mapping of <see cref="RecoveryWaitRecord"/> onto <c>identity.recovery_waits</c>.</summary>
internal sealed class RecoveryWaitConfiguration : IEntityTypeConfiguration<RecoveryWaitRecord>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<RecoveryWaitRecord> builder)
    {
        builder.HasKey(wait => wait.Id);
        builder.Property(wait => wait.Id).ValueGeneratedNever();
        builder.Property(wait => wait.NormalizedValue).HasMaxLength(ContactConfiguration.NormalizedValueLength).IsRequired();
        builder.HasIndex(wait => wait.NormalizedValue).IsUnique();
    }
}

/// <summary>
/// Who asked a recovery as its token, an explicit converter (sql.md "Closed sets"). Only the self-service kind has
/// one: the assisted kind joins it, and the script's check, with the sub-issue that creates it (#286).
/// </summary>
internal sealed class RecoveryKindConverter() : ValueConverter<RecoveryKind, string>(kind => ToToken(kind), token => FromToken(token))
{
    /// <summary>The longest token.</summary>
    public const int TokenLength = 12;

    private static string ToToken(RecoveryKind kind) => kind switch
    {
        RecoveryKind.SelfService => "self_service",
        _ => throw new InvalidOperationException($"The recovery kind {kind} has no stored token."),
    };

    private static RecoveryKind FromToken(string token) => token switch
    {
        "self_service" => RecoveryKind.SelfService,
        _ => throw new InvalidOperationException("A stored recovery kind is not the token self_service."),
    };
}
