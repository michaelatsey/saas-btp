using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using SaasBtp.Identity.Adapters.Persistence.Accounts;
using SaasBtp.Identity.Adapters.Persistence.CodeChallenges;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;
using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Adapters.Persistence.Notices;

/// <summary>
/// The mapping of <see cref="NoticeRecord"/> onto <c>identity.notices</c>, as
/// <c>0013__identity__create_notices.sql</c> creates it. The table, column, key and index names are
/// <see cref="StoreNames"/>'.
/// </summary>
internal sealed class NoticeConfiguration : IEntityTypeConfiguration<NoticeRecord>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<NoticeRecord> builder)
    {
        builder.HasKey(notice => notice.Id);
        builder.Property(notice => notice.Id).ValueGeneratedNever();
        builder.Property(notice => notice.RecipientKind).HasConversion(new ContactKindConverter()).HasMaxLength(ContactKindConverter.TokenLength);
        builder.Property(notice => notice.RecipientValue).HasMaxLength(ContactConfiguration.ValueLength).IsRequired();
        builder.Property(notice => notice.RecipientNormalizedValue).HasMaxLength(ContactConfiguration.NormalizedValueLength).IsRequired();
        builder.Property(notice => notice.Kind).HasConversion(new NoticeKindConverter()).HasMaxLength(NoticeKindConverter.TokenLength);
        builder.Property(notice => notice.Content).HasColumnType("jsonb").IsRequired();
        builder.Property(notice => notice.RetryRule).HasConversion(new NoticeRetryRuleConverter()).HasMaxLength(NoticeRetryRuleConverter.TokenLength);
        builder.HasIndex(notice => notice.NextAttemptAt).HasFilter("sent_at is null");
        builder.HasIndex(notice => notice.AccountId);
        builder.HasIndex(notice => notice.RecoveryId).HasFilter("recovery_id is not null");
        builder.HasIndex(notice => notice.GaveUpAt).HasFilter("alerted_at is null");
    }
}

/// <summary>The mapping of <see cref="NoticeSendRecord"/> onto <c>identity.notice_sends</c>.</summary>
internal sealed class NoticeSendConfiguration : IEntityTypeConfiguration<NoticeSendRecord>
{
    /// <summary>The longest provider identifier kept.</summary>
    public const int ProviderMessageIdLength = 256;

    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<NoticeSendRecord> builder)
    {
        builder.HasKey(send => send.Id);
        builder.Property(send => send.Id).ValueGeneratedNever();
        builder.Property(send => send.Channel).HasConversion(new CodeRouteConverter()).HasMaxLength(CodeRouteConverter.TokenLength);
        builder.Property(send => send.ProviderMessageId).HasMaxLength(ProviderMessageIdLength).IsRequired();
        builder.HasIndex(send => send.ProviderMessageId).IsUnique();
        builder.HasOne<NoticeRecord>().WithMany().HasForeignKey(send => send.NoticeId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>
/// The mapping of <see cref="NoticeStopSecretRecord"/> onto <c>identity.notice_stop_secrets</c>, as
/// <c>0017__identity__create_recoveries.sql</c> creates it.
/// </summary>
internal sealed class NoticeStopSecretConfiguration : IEntityTypeConfiguration<NoticeStopSecretRecord>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<NoticeStopSecretRecord> builder)
    {
        builder.HasKey(secret => secret.Id);
        builder.Property(secret => secret.Id).ValueGeneratedNever();
        builder.Property(secret => secret.SecretSha256).IsRequired();
        builder.HasIndex(secret => secret.SecretSha256).IsUnique();
        builder.HasIndex(secret => secret.NoticeId);
        builder.HasOne<NoticeRecord>().WithMany().HasForeignKey(secret => secret.NoticeId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>
/// The mapping of <see cref="NoticeStopRecord"/> onto <c>identity.notice_stops</c>, as
/// <c>0018__identity__create_notice_stops.sql</c> creates it; its replaced codes as the code challenges' are.
/// </summary>
internal sealed class NoticeStopConfiguration : IEntityTypeConfiguration<NoticeStopRecord>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<NoticeStopRecord> builder)
    {
        builder.HasKey(stop => stop.Id);
        builder.Property(stop => stop.Id).ValueGeneratedNever();
        builder.Property(stop => stop.CodeHash).HasMaxLength(CodeChallengeConfiguration.HashLength);
        builder.HasIndex(stop => stop.NoticeId).IsUnique();
        builder.HasOne<NoticeRecord>().WithMany().HasForeignKey(stop => stop.NoticeId).OnDelete(DeleteBehavior.Cascade);
        CodeChallengeConfiguration.MapReplacedCodes(builder, stop => stop.ReplacedCodes);
    }
}

/// <summary>The mapping of <see cref="DailyNoticeCountRecord"/> onto <c>identity.daily_notice_counts</c>.</summary>
internal sealed class DailyNoticeCountConfiguration : IEntityTypeConfiguration<DailyNoticeCountRecord>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<DailyNoticeCountRecord> builder)
    {
        builder.HasKey(count => count.Id);
        builder.Property(count => count.Id).ValueGeneratedNever();
        builder.HasIndex(count => count.Day).IsUnique();
    }
}

/// <summary>
/// A notice's kind as its token, an explicit converter (sql.md "Closed sets"): the token never depends on
/// the enumeration's names or numbers. Only the kinds a <see cref="NoticeContent"/> holds have one.
/// </summary>
internal sealed class NoticeKindConverter() : ValueConverter<MessageKind, string>(kind => ToToken(kind), token => FromToken(token))
{
    /// <summary>The longest token.</summary>
    public const int TokenLength = 30;

    private static readonly Dictionary<MessageKind, string> Tokens = new()
    {
        [MessageKind.ContactAdded] = "contact_added",
        [MessageKind.ContactRemoved] = "contact_removed",
        [MessageKind.ContactChanged] = "contact_changed",
        [MessageKind.FactorRegistered] = "factor_registered",
        [MessageKind.FactorReplaced] = "factor_replaced",
        [MessageKind.FactorRemoved] = "factor_removed",
        [MessageKind.RecoveryRequestedWithStopLink] = "recovery_requested_stop_link",
        [MessageKind.RecoveryRequestedCancelOnly] = "recovery_requested_cancel_only",
        [MessageKind.AssistedRecoveryRequested] = "assisted_recovery_requested",
        [MessageKind.RecoveryTookEffect] = "recovery_took_effect",
        [MessageKind.RecoveryStopped] = "recovery_stopped",
        [MessageKind.RecoveryCancelled] = "recovery_cancelled",
        [MessageKind.RecoveryDidNotTakeEffect] = "recovery_did_not_take_effect",
        [MessageKind.AccountEnded] = "account_ended",
    };

    /// <summary>The token of <paramref name="kind"/>.</summary>
    public static string ToToken(MessageKind kind) =>
        Tokens.TryGetValue(kind, out var token) ? token : throw new InvalidOperationException($"The kind {kind} has no stored notice token.");

    /// <summary>The kind of <paramref name="token"/>.</summary>
    public static MessageKind FromToken(string token) =>
        Tokens.FirstOrDefault(pair => pair.Value == token) is { Value: not null } found
            ? found.Key
            : throw new InvalidOperationException("A stored notice kind is not one of the notice tokens.");
}

/// <summary>A notice's retry rule as its token, <c>day</c> or <c>recovery</c>.</summary>
internal sealed class NoticeRetryRuleConverter() : ValueConverter<NoticeRetryRule, string>(rule => ToToken(rule), token => FromToken(token))
{
    /// <summary>The longest token.</summary>
    public const int TokenLength = 8;

    /// <summary>The token of <paramref name="rule"/>.</summary>
    public static string ToToken(NoticeRetryRule rule) => rule switch
    {
        NoticeRetryRule.Day => "day",
        NoticeRetryRule.Recovery => "recovery",
        _ => throw new InvalidOperationException($"The retry rule {rule} has no stored token."),
    };

    /// <summary>The rule of <paramref name="token"/>.</summary>
    public static NoticeRetryRule FromToken(string token) => token switch
    {
        "day" => NoticeRetryRule.Day,
        "recovery" => NoticeRetryRule.Recovery,
        _ => throw new InvalidOperationException("A stored retry rule is not one of the tokens day and recovery."),
    };
}
