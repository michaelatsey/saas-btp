using System.Text.Json;
using System.Text.Json.Serialization;
using MicroKit.Persistence.Abstractions;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Persistence.Notices;

/// <summary>
/// <see cref="INoticeStopStore"/> on <c>identity.notice_stop_secrets</c>, <c>identity.notices</c> and
/// <c>identity.notice_stops</c> (<c>0018__identity__create_notice_stops.sql</c>), in raw SQL in the caller's unit of
/// work, as <see cref="NoticeStore"/> is.
/// </summary>
internal sealed partial class NoticeStopStore(
    IdentityStoreDbContext context,
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    ContactReader reader,
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<NoticeStopStore> logger) : INoticeStopStore
{
    /// <summary>How many times the record of an acceptance is tried.</summary>
    internal const int RecordTries = 3;

    /// <summary>How long all those tries may last together: the person waits for the answer meanwhile.</summary>
    internal static readonly TimeSpan RecordLimit = TimeSpan.FromSeconds(10);

    /// <inheritdoc />
    public async Task<StopNotice?> FindAsync(StopSecret secret, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var rows = await sql.SqlQueryAsync<NoticeRow>(
            $"""
            select n.id as "Id", n.recipient_kind as "RecipientKind", n.recipient_value as "RecipientValue",
                   n.recipient_normalized_value as "RecipientNormalizedValue", n.account_id as "AccountId",
                   r.id as "RecoveryId", r.requester_contact_normalized_value as "RequesterContact",
                   r.removes_factor as "RemovesFactor", r.outcome as "Outcome", r.ended_at as "EndedAt"
            from identity.notice_stop_secrets s
            join identity.notices n on n.id = s.notice_id
            join identity.recoveries r on r.id = n.recovery_id
            where s.secret_sha256 = {secret.Sha256()}
            """,
            cancellationToken).ConfigureAwait(false);
        return rows.SingleOrDefault() is { } row
            ? new StopNotice(
                row.Id,
                reader.Restore(NoticeStore.RecipientKindOf(row.RecipientKind), row.RecipientValue, row.RecipientNormalizedValue),
                new AccountId(row.AccountId),
                new RecoveryId(row.RecoveryId),
                row.RequesterContact,
                row.RemovesFactor,
                row.Outcome is null,
                row.Outcome == "took_effect" ? row.EndedAt : null)
            : null;
    }

    /// <inheritdoc />
    public async Task<NoticeStop?> HoldAsync(StopNotice notice, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notice);
        EnsureInUnitOfWork();
        var held = await sql.SqlQueryAsync<HeldRow>(
            $"""
            select id as "Id", recovery_ended_at is not null as "Ended" from identity.notices where id = {notice.Id} for update
            """,
            cancellationToken).ConfigureAwait(false);
        return await HoldTriesAsync(notice, held, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<NoticeStop?> HoldAllAsync(StopNotice notice, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notice);
        EnsureInUnitOfWork();
        var held = await sql.SqlQueryAsync<HeldRow>(
            $"""
            select id as "Id", recovery_ended_at is not null as "Ended" from identity.notices
            where recovery_id = {notice.Recovery.Value}
            order by id
            for update
            """,
            cancellationToken).ConfigureAwait(false);
        return await HoldTriesAsync(notice, held, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SaveAsync(StopNotice notice, NoticeStop stop, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notice);
        ArgumentNullException.ThrowIfNull(stop);
        EnsureInUnitOfWork();

        var next = stop.NextCodeAt?.ToUniversalTime();
        var (hash, sentAt, failures) = (stop.Live?.Hash, stop.Live?.SentAt.ToUniversalTime(), stop.Live?.Failures);
        var replaced = JsonSerializer.Serialize(stop.Replaced.Select(code => new StoredCode(code.Hash, code.SentAt.ToUniversalTime())));
        var waitsUntil = stop.FactorWaitsUntil?.ToUniversalTime();
        var written = await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            update identity.notice_stops set
              codes_sent = {stop.CodesSent},
              next_code_at = {next},
              code_hash = {hash},
              code_sent_at = {sentAt},
              code_failures = {failures},
              replaced_codes = cast({replaced} as jsonb),
              factor_failures = {stop.FactorFailures},
              factor_waits_until = {waitsUntil}
            where notice_id = {notice.Id}
            """,
            cancellationToken).ConfigureAwait(false);
        if (written != 1)
            throw new InvalidOperationException($"The stop tries of the notice {notice.Id} to write are not held.");
    }

    /// <inheritdoc />
    public async Task RecordAcceptedCodeAsync(StopNotice notice, SentMessage sent, DateTimeOffset acceptedAt)
    {
        ArgumentNullException.ThrowIfNull(notice);
        ArgumentNullException.ThrowIfNull(sent);

        using var limit = new CancellationTokenSource(RecordLimit);
        for (var attempt = 1; attempt <= RecordTries && !limit.IsCancellationRequested; attempt++)
        {
            try
            {
                var scope = scopes.CreateAsyncScope();
                await using (scope.ConfigureAwait(false))
                {
                    var unitOfWork = scope.ServiceProvider.GetRequiredService<ITransactionalUnitOfWork>();
                    await unitOfWork.ExecuteAsync(
                        static async (run, token) =>
                        {
                            await run.store.RecordStopCodeAsync(run.notice.Id, run.notice.Recipient.Kind, run.sent, run.acceptedAt, token)
                                .ConfigureAwait(false);
                            return true;
                        },
                        (store: scope.ServiceProvider.GetRequiredService<NoticeStore>(), notice, sent, acceptedAt),
                        limit.Token).ConfigureAwait(false);
                }

                return;
            }
#pragma warning disable CA1031 // The code is sent: nothing of its record fails the person's answer.
            catch (Exception)
#pragma warning restore CA1031
            {
                // Tried again: the provider's identifier keeps a try whose commit's answer was lost from counting twice.
            }
        }

        LogNotRecorded(logger, notice.Id, sent.ProviderMessageId);
    }

    /// <summary>The tries of <paramref name="notice"/>, whose row is among those <paramref name="held"/>, locked; null when it has ended.</summary>
    private async Task<NoticeStop?> HoldTriesAsync(StopNotice notice, IReadOnlyList<HeldRow> held, CancellationToken cancellationToken)
    {
        if (held.SingleOrDefault(row => row.Id == notice.Id) is not { Ended: false })
            return null;

        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            insert into identity.notice_stops (id, notice_id, codes_sent, replaced_codes, factor_failures)
            values ({Guid.CreateVersion7(clock.GetUtcNow())}, {notice.Id}, 0, '[]'::jsonb, 0)
            on conflict (notice_id) do nothing
            """,
            cancellationToken).ConfigureAwait(false);
        var rows = await sql.SqlQueryAsync<StopRow>(
            $"""
            select codes_sent as "CodesSent", next_code_at as "NextCodeAt", code_hash as "CodeHash", code_sent_at as "CodeSentAt",
                   code_failures as "CodeFailures", replaced_codes::text as "ReplacedCodes", factor_failures as "FactorFailures",
                   factor_waits_until as "FactorWaitsUntil"
            from identity.notice_stops where notice_id = {notice.Id}
            for update
            """,
            cancellationToken).ConfigureAwait(false);
        var row = rows.Single();
        var replaced = JsonSerializer.Deserialize<StoredCode[]>(row.ReplacedCodes)
            ?? throw new InvalidOperationException("The stored replaced stop codes are not an array.");
        return NoticeStop.Restore(
            row.CodesSent,
            row.NextCodeAt,
            row.CodeHash is { } hash ? new StopCode(hash, row.CodeSentAt!.Value, row.CodeFailures!.Value) : null,
            replaced.Select(code => new ReplacedCode(code.Hash, code.SentAt)),
            row.FactorFailures,
            row.FactorWaitsUntil);
    }

    private void EnsureInUnitOfWork()
    {
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A notice's stop tries are held only in a unit of work's transaction.");
    }

    [LoggerMessage(
        EventId = 25,
        Level = LogLevel.Error,
        Message = "The accepted stop code of the notice {NoticeId}, the provider's message {ProviderMessageId}, could not be recorded: it is missing from the day's count of notices.")]
    private static partial void LogNotRecorded(ILogger logger, Guid noticeId, string providerMessageId);

    /// <summary>A replaced code as <c>replaced_codes</c> holds it.</summary>
    private sealed record StoredCode([property: JsonPropertyName("hash")] string Hash, [property: JsonPropertyName("sent_at")] DateTimeOffset SentAt);

    private sealed class HeldRow
    {
        public Guid Id { get; set; }

        public bool Ended { get; set; }
    }

    private sealed class NoticeRow
    {
        public Guid Id { get; set; }

        public string RecipientKind { get; set; } = "";

        public string RecipientValue { get; set; } = "";

        public string RecipientNormalizedValue { get; set; } = "";

        public Guid AccountId { get; set; }

        public Guid RecoveryId { get; set; }

        public string RequesterContact { get; set; } = "";

        public bool RemovesFactor { get; set; }

        public string? Outcome { get; set; }

        public DateTimeOffset? EndedAt { get; set; }
    }

    private sealed class StopRow
    {
        public int CodesSent { get; set; }

        public DateTimeOffset? NextCodeAt { get; set; }

        public string? CodeHash { get; set; }

        public DateTimeOffset? CodeSentAt { get; set; }

        public int? CodeFailures { get; set; }

        public string ReplacedCodes { get; set; } = "";

        public int FactorFailures { get; set; }

        public DateTimeOffset? FactorWaitsUntil { get; set; }
    }
}
