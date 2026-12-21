using System.Text.Json;
using MicroKit.Persistence.Abstractions;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SaasBtp.Identity.Adapters.Persistence.Notices;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.OperatorConsole.Disputes;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Persistence.Disputes;

/// <summary>
/// The disputes in <c>identity.dispute_records</c> (TSK-8; ADR-ARCH-050 decisions 2 and 3; ADR-ARCH-081; #288): the
/// record of a dispute against the latest matching notice, and the console's read of the disputed account's notices
/// and delivery statuses, of that account only. It inserts and reads; it never updates or deletes a dispute, which only
/// the retention does (<see cref="Records.RecordRetention"/>).
/// </summary>
/// <remarks>
/// Lock order (ADR-ARCH-057 decision 5, extended by ADR-ARCH-081): the insert takes the notice's row in class (d), the
/// foreign key's key share, and nothing else. An insert racing the notice's erasure fails on the foreign key, and is
/// answered as no notice matching: nothing is recorded.
/// </remarks>
internal sealed class DisputeStore(IServiceScopeFactory scopes, ContactReader reader) : IDisputeStore
{
    public async Task<Guid?> RecordAsync(DisputeEntry entry, Guid operatorAccount, DateTimeOffset recordedAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var dispute = Guid.CreateVersion7(recordedAt);
        var kinds = entry.Kinds.Select(NoticeKindConverter.ToToken).ToArray();
        var at = recordedAt.ToUniversalTime();
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            try
            {
                var recorded = await scope.ServiceProvider.GetRequiredService<ITransactionalUnitOfWork>().ExecuteAsync(
                    static (run, token) => run.services.GetRequiredService<IdentityStoreDbContext>().Database.ExecuteSqlInterpolatedAsync(
                        $"""
                        insert into identity.dispute_records (id, notice_id, reported, path, operator_id, recorded_at)
                        select {run.dispute}, notice.id, {run.entry.Reported}, {PathToken(run.entry.Path)}, {run.operatorAccount}, {run.at}
                        from identity.notices as notice
                        where notice.recipient_normalized_value = {run.entry.Contact.NormalizedValue}
                          and notice.kind = any({run.kinds})
                          and notice.content ->> 'date' = {run.entry.Date}
                        order by notice.event_at desc, notice.id desc
                        limit 1
                        """,
                        token),
                    (services: scope.ServiceProvider, dispute, entry, operatorAccount, at, kinds),
                    cancellationToken).ConfigureAwait(false);
                return recorded == 1 ? dispute : null;
            }
            catch (PersistenceException failure) when (failure.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
            {
                // The notice was erased between the match and the key share: there is none to dispute.
                return null;
            }
        }
    }

    /// <summary>The dispute and its account's notices, read in a unit of work of their own (ADR-ARCH-053 decision 4).</summary>
    public async Task<DisputeView?> ReadAsync(Guid dispute, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            return await scope.ServiceProvider.GetRequiredService<ITransactionalUnitOfWork>().ExecuteAsync(
                static (run, token) => run.store.ReadInAsync(run.services.GetRequiredService<IdentityStoreDbContext>(), run.dispute, token),
                (store: this, services: scope.ServiceProvider, dispute),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<DisputeView?> ReadInAsync(IdentityStoreDbContext context, Guid dispute, CancellationToken cancellationToken)
    {
        var found = await context.Set<DisputeRecord>().AsNoTracking()
            .Where(record => record.Id == dispute)
            .Join(context.Set<NoticeRecord>(), record => record.NoticeId, notice => notice.Id, (record, notice) => new { record, notice })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (found is null)
            return null;

        var account = found.notice.AccountId;
        var notices = await context.Set<NoticeRecord>().AsNoTracking()
            .Where(notice => notice.AccountId == account)
            .OrderByDescending(notice => notice.EventAt).ThenByDescending(notice => notice.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var statuses = (await context.Database.SqlQuery<StatusRow>(
                $"""
                select sent.notice_id as "NoticeId", status.channel as "Channel", status.status as "Status",
                       status.error_code as "ErrorCode", status.received_at as "ReceivedAt"
                from identity.notice_sends as sent
                join identity.notices as notice on notice.id = sent.notice_id
                join identity.delivery_statuses as status
                  on status.channel = sent.channel and status.provider_message_id = sent.provider_message_id
                where notice.account_id = {account}
                order by status.received_at desc, status.id desc
                """)
            .ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(status => status.NoticeId);

        return new DisputeView(
            found.notice.Kind,
            DateOf(found.notice.Content),
            found.record.Reported,
            PathOf(found.record.Path),
            found.record.OperatorId,
            found.record.RecordedAt,
            [.. notices.Select(notice => new DisputedNotice(
                notice.Kind,
                MaskedContact.Of(reader.Restore(notice.RecipientKind, notice.RecipientValue, notice.RecipientNormalizedValue)),
                DateOf(notice.Content),
                notice.SentAt,
                notice.GaveUpAt,
                [.. statuses[notice.Id].Select(status => new DisputedStatus(
                    status.Channel == "sms" ? ContactKind.Phone : ContactKind.Email, status.Status, status.ErrorCode, status.ReceivedAt))]))]);
    }

    /// <summary>The token of <paramref name="path"/>, as <c>0021__identity__create_dispute_records.sql</c> admits it.</summary>
    internal static string PathToken(DisputePath path) => DisputePaths.Tokens.Single(entry => entry.Path == path).Token;

    private static DisputePath PathOf(string token) => DisputePaths.Of(token)
        ?? throw new InvalidOperationException("A stored dispute path is not one of the tokens.");

    /// <summary>The <c>{date}</c> a notice's content holds (every notice kind holds one, <see cref="NoticeContent"/>).</summary>
    private static string DateOf(string content)
    {
        using var document = JsonDocument.Parse(content);
        return document.RootElement.TryGetProperty("date", out var date) ? date.GetString() ?? "" : "";
    }

    /// <summary>A delivery status of a send of the disputed account's notices.</summary>
    private sealed class StatusRow
    {
        public Guid NoticeId { get; set; }

        public string Channel { get; set; } = "";

        public string Status { get; set; } = "";

        public string? ErrorCode { get; set; }

        public DateTimeOffset ReceivedAt { get; set; }
    }
}
