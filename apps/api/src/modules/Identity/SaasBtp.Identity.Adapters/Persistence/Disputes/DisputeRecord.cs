using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SaasBtp.Identity.Adapters.Persistence.Notices;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Persistence.Disputes;

/// <summary>
/// A dispute the operator recorded, in <c>identity.dispute_records</c>, append-only (TSK-8; ADR-ARCH-050 decision 3;
/// ADR-ARCH-081; #288): the notice the person does not recognize, what they reported, the operator, when, and the path
/// they were directed to.
/// </summary>
internal sealed class DisputeRecord
{
    /// <summary>The dispute's UUIDv7.</summary>
    public Guid Id { get; set; }

    /// <summary>The notice disputed.</summary>
    public Guid NoticeId { get; set; }

    /// <summary>What the person reported.</summary>
    public string Reported { get; set; } = "";

    /// <summary>The path the person was directed to, as stored.</summary>
    public string Path { get; set; } = "";

    /// <summary>The operator's account.</summary>
    public Guid OperatorId { get; set; }

    /// <summary>When the operator recorded it, at offset zero.</summary>
    public DateTimeOffset RecordedAt { get; set; }
}

/// <summary>
/// The mapping of <see cref="DisputeRecord"/> onto <c>identity.dispute_records</c>, as
/// <c>0021__identity__create_dispute_records.sql</c> creates it: its notice a foreign key, on delete restrict.
/// </summary>
internal sealed class DisputeConfiguration : IEntityTypeConfiguration<DisputeRecord>
{
    /// <summary>The length of the path's column.</summary>
    public const int PathLength = 30;

    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<DisputeRecord> builder)
    {
        builder.HasKey(dispute => dispute.Id);
        builder.Property(dispute => dispute.Id).ValueGeneratedNever();
        builder.Property(dispute => dispute.Reported).HasMaxLength(DisputeEntry.MaxReportedLength).IsRequired();
        builder.Property(dispute => dispute.Path).HasMaxLength(PathLength).IsRequired();
        builder.HasOne<NoticeRecord>().WithMany().HasForeignKey(dispute => dispute.NoticeId).OnDelete(DeleteBehavior.Restrict);
    }
}
