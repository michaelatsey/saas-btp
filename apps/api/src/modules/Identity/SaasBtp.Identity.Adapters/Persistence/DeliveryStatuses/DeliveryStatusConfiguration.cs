using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;
using SaasBtp.Identity.Adapters.Persistence.Notices;

namespace SaasBtp.Identity.Adapters.Persistence.DeliveryStatuses;

/// <summary>
/// The mapping of <see cref="DeliveryStatusRecord"/> onto <c>identity.delivery_statuses</c>, as
/// <c>0016__identity__create_delivery_statuses.sql</c> creates it. The table, column, key and index names are
/// <see cref="StoreNames"/>'; each filter is written as PostgreSQL returns it, which the mapping test compares.
/// </summary>
internal sealed class DeliveryStatusConfiguration : IEntityTypeConfiguration<DeliveryStatusRecord>
{
    /// <summary>The longest status kept.</summary>
    public const int StatusLength = 64;

    /// <summary>The longest error code kept.</summary>
    public const int ErrorCodeLength = 16;

    /// <summary>The longest event identifier kept.</summary>
    public const int EventIdLength = 256;

    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<DeliveryStatusRecord> builder)
    {
        builder.HasKey(status => status.Id);
        builder.Property(status => status.Id).ValueGeneratedNever();
        builder.Property(status => status.Channel).HasConversion(new CodeRouteConverter()).HasMaxLength(CodeRouteConverter.TokenLength);
        builder.Property(status => status.ProviderMessageId).HasMaxLength(NoticeSendConfiguration.ProviderMessageIdLength).IsRequired();
        builder.Property(status => status.Status).HasMaxLength(StatusLength).IsRequired();
        builder.Property(status => status.ErrorCode).HasMaxLength(ErrorCodeLength);
        builder.Property(status => status.EventId).HasMaxLength(EventIdLength);
        builder.HasIndex(status => status.EventId).IsUnique().HasFilter("(channel)::text = 'email'::text");
        builder.HasIndex(status => new { status.ProviderMessageId, status.Status }).IsUnique().HasFilter("(channel)::text = 'sms'::text");
        builder.HasIndex(status => status.ProviderMessageId);
    }
}
