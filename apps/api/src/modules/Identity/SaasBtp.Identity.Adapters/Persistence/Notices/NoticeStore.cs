using System.Text.Json;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SaasBtp.Identity.Adapters.Persistence.Accounts;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Adapters.Persistence.Notices;

/// <summary>A notice to record: one contact held before the change, and what to send it.</summary>
internal sealed record NewNotice(
    Guid AccountId,
    Contact Recipient,
    NoticeContent Content,
    DateTimeOffset EventAt,
    Guid? RecoveryId);

/// <summary>A notice claimed for one send, until <see cref="ClaimedUntil"/>.</summary>
/// <param name="Id">The notice's identifier.</param>
/// <param name="RecipientKind">The recipient's kind, which is the channel.</param>
/// <param name="RecipientValue">The recipient as recorded.</param>
/// <param name="RecipientNormalizedValue">Its normalized value.</param>
/// <param name="Kind">The notice's kind.</param>
/// <param name="Content">The placeholders' values.</param>
/// <param name="ClaimedUntil">The claim's lease time, which the record matches.</param>
/// <param name="StopSecret">
/// The secret of this send's stop link, drawn at the claim, for a kind that carries one; null for any other. It is in
/// memory only: the store keeps its hash.
/// </param>
internal sealed record ClaimedNotice(
    Guid Id,
    ContactKind RecipientKind,
    string RecipientValue,
    string RecipientNormalizedValue,
    MessageKind Kind,
    IReadOnlyDictionary<string, string> Content,
    DateTimeOffset ClaimedUntil,
    StopSecret? StopSecret = null)
{
    /// <summary>The notice's identifier and kind: never its recipient, its content or its secret.</summary>
    public override string ToString() => $"{nameof(ClaimedNotice)} {{ {nameof(Id)} = {Id}, {nameof(Kind)} = {Kind} }}";
}

/// <summary>What a provider returned for a send it accepted, and when.</summary>
internal sealed record AcceptedSend(Features.Ports.SentMessage Sent, DateTimeOffset AcceptedAt);

/// <summary>An operator alert due (ADR-ARCH-066), claimed until <see cref="ClaimedUntil"/>.</summary>
internal abstract record DueNoticeAlert(DateTimeOffset ClaimedUntil);

/// <summary>The alert of a notice given up after 24 hours.</summary>
internal sealed record GivenUpNoticeAlert(Guid NoticeId, MessageKind Kind, ContactKind Channel, DateTimeOffset EventAt, DateTimeOffset ClaimedUntil)
    : DueNoticeAlert(ClaimedUntil);

/// <summary>The alert of a day whose SMS notices went above the threshold.</summary>
internal sealed record VolumeNoticeAlert(DateOnly Day, int Threshold, DateTimeOffset ClaimedUntil) : DueNoticeAlert(ClaimedUntil);

/// <summary>
/// The notices in <c>identity.notices</c>, their sends in <c>identity.notice_sends</c> and their daily SMS
/// counts in <c>identity.daily_notice_counts</c> (<c>0013__identity__create_notices.sql</c>, ADR-ARCH-055
/// decision 6, ADR-ARCH-066), and the hashes of their stop links' secrets in <c>identity.notice_stop_secrets</c>
/// (<c>0017__identity__create_recoveries.sql</c>, ADR-ARCH-077), in raw SQL in the caller's unit of work.
/// </summary>
/// <remarks>
/// Lock order (ADR-ARCH-057 decision 5): a unit of work that claims, records or alerts locks its notice
/// rows in ascending id, then inserts its stop secrets or its send rows, then takes the day's notice count last, in the
/// place of (h), and waits on nothing after it but its commit.
/// </remarks>
internal sealed class NoticeStore(
    IdentityStoreDbContext context,
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    TimeProvider clock)
{
    /// <summary>How long a non-recovery notice is retried after it was recorded (ADR-ARCH-055 decision 6).</summary>
    internal static readonly TimeSpan RetryWindow = TimeSpan.FromHours(24);

    /// <summary>
    /// How long a claim keeps a notice or an alert from another send: far longer than a send takes (bounded
    /// by the provider client's timeout), so that a claim lapses only when its record was lost.
    /// </summary>
    internal static readonly TimeSpan ClaimLease = DailyCountAlerts.ClaimLease;

    /// <summary>How long after its record the scheduler may first send a notice: its change sends it meanwhile.</summary>
    internal static readonly TimeSpan FirstRetry = TimeSpan.FromMinutes(1);

    /// <summary>How many notices one run claims at most.</summary>
    internal const int ClaimBatchSize = 50;

    /// <summary>The SMS notices of a UTC day above which the operator is alerted (ADR-ARCH-066).</summary>
    internal const int DailySmsThreshold = 200;

    /// <summary>Inserts <paramref name="notices"/>, due a minute from now; returns their identifiers.</summary>
    public async Task<IReadOnlyList<Guid>> RecordAsync(IReadOnlyList<NewNotice> notices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notices);
        var now = DailyCeilingStore.Now(clock);
        var ids = new List<Guid>(notices.Count);
        foreach (var notice in notices)
        {
            var id = Guid.CreateVersion7(clock.GetUtcNow());
            var kind = RecipientToken(notice.Recipient.Kind);
            var noticeKind = NoticeKindConverter.ToToken(notice.Content.Kind);
            var content = JsonSerializer.Serialize(notice.Content.Values);
            var rule = NoticeRetryRuleConverter.ToToken(notice.RecoveryId is null ? NoticeRetryRule.Day : NoticeRetryRule.Recovery);
            var eventAt = notice.EventAt.ToUniversalTime();
            var next = now + FirstRetry;
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                insert into identity.notices
                  (id, account_id, recipient_kind, recipient_value, recipient_normalized_value, kind, content, event_at,
                   retry_rule, recovery_id, recorded_at, attempts, next_attempt_at)
                values
                  ({id}, {notice.AccountId}, {kind}, {notice.Recipient.Value}, {notice.Recipient.NormalizedValue}, {noticeKind},
                   cast({content} as jsonb), {eventAt}, {rule}, {notice.RecoveryId}, {now}, 0, {next})
                """,
                cancellationToken).ConfigureAwait(false);
            ids.Add(id);
        }

        return ids;
    }

    /// <summary>
    /// Marks the notices of every one of <paramref name="recoveryIds"/> as ended, their rows locked in one statement in
    /// ascending identifier: none of them is sent after it.
    /// </summary>
    public Task<int> EndRecoveriesAsync(Guid[] recoveryIds, CancellationToken cancellationToken)
    {
        var now = DailyCeilingStore.Now(clock);
        return context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            update identity.notices set recovery_ended_at = {now}
            where id in (
              select id from identity.notices
              where recovery_id = any({recoveryIds}) and recovery_ended_at is null
              order by id
              for update)
            """,
            cancellationToken);
    }

    /// <summary>
    /// Gives up every non-recovery notice still unsent 24 hours after its record that no claim holds, in
    /// ascending id, skipping a row another unit of work holds.
    /// </summary>
    public Task<int> GiveUpAsync(CancellationToken cancellationToken)
    {
        var now = DailyCeilingStore.Now(clock);
        var recordedBy = now - RetryWindow;
        return context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            update identity.notices set gave_up_at = {now}
            where id in (
              select id from identity.notices
              where retry_rule = 'day' and sent_at is null and gave_up_at is null
                and recorded_at <= {recordedBy}
                and (claimed_until is null or claimed_until <= {now})
              order by id
              for update skip locked)
            """,
            cancellationToken);
    }

    /// <summary>Claims at most <see cref="ClaimBatchSize"/> notices due, in ascending id.</summary>
    public Task<IReadOnlyList<ClaimedNotice>> ClaimDueAsync(CancellationToken cancellationToken) =>
        ClaimAsync(null, cancellationToken);

    /// <summary>
    /// Claims those of <paramref name="ids"/> still to send, without waiting for their first retry: the
    /// send of the notices a committed change recorded.
    /// </summary>
    public Task<IReadOnlyList<ClaimedNotice>> ClaimRecordedAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return ClaimAsync([.. ids], cancellationToken);
    }

    /// <summary>Whether the notice is still to send: unsent, not given up, and within its retry rule.</summary>
    public async Task<bool> StillDueAsync(Guid id, CancellationToken cancellationToken)
    {
        var now = DailyCeilingStore.Now(clock);
        var recordedAfter = now - RetryWindow;
        var due = await sql.SqlQueryAsync<bool>(
            $"""
            select exists (
              select 1 from identity.notices
              where id = {id} and sent_at is null and gave_up_at is null and recovery_ended_at is null
                and (retry_rule = 'recovery' or recorded_at > {recordedAfter})) as "Value"
            """,
            cancellationToken).ConfigureAwait(false);
        return due[0];
    }

    /// <summary>
    /// Records what each send did. Its notices are locked first, in ascending id. An accepted send inserts
    /// its row once per provider identifier, and sets the notice's first acceptance, whatever its claim and
    /// even once it was given up (a late acceptance); each SMS send inserted counts on the UTC day of its
    /// acceptance, the day's count taken last. A failed one, while its claim is still the one it made, has
    /// its claim cleared and its next attempt put off: a minute, doubled per failure, at most an hour.
    /// </summary>
    public async Task RecordAsync(IReadOnlyList<(ClaimedNotice Claim, AcceptedSend? Accepted)> outcomes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        if (outcomes.Count == 0)
            return;

        var now = DailyCeilingStore.Now(clock);
        var ordered = outcomes.OrderBy(outcome => outcome.Claim.Id).ToList();
        var ids = ordered.Select(outcome => outcome.Claim.Id).Distinct().ToArray();
        await sql.SqlQueryAsync<Guid>(
            $"""select id as "Value" from identity.notices where id = any({ids}) order by id for update""",
            cancellationToken).ConfigureAwait(false);

        var smsByDay = new SortedDictionary<DateOnly, int>();
        foreach (var (claim, accepted) in ordered)
        {
            if (accepted is null)
            {
                await context.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    update identity.notices set
                      attempts = attempts + 1,
                      next_attempt_at = {now} + least(interval '1 minute' * power(2, least(attempts, 6)), interval '1 hour'),
                      claimed_until = null
                    where id = {claim.Id} and sent_at is null and claimed_until = {claim.ClaimedUntil}
                    """,
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            var acceptedAt = accepted.AcceptedAt.ToUniversalTime();
            var counts = await InsertSendAsync(claim.Id, claim.RecipientKind, accepted.Sent, acceptedAt, cancellationToken).ConfigureAwait(false);
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                update identity.notices set
                  sent_at = least(sent_at, {acceptedAt}),
                  claimed_until = case when claimed_until = {claim.ClaimedUntil} then null else claimed_until end
                where id = {claim.Id}
                """,
                cancellationToken).ConfigureAwait(false);

            if (counts)
            {
                var day = DailyCeilingStore.DayOf(acceptedAt);
                smsByDay[day] = smsByDay.GetValueOrDefault(day) + 1;
            }
        }

        foreach (var (day, count) in smsByDay)
            await CountSmsAsync(day, count, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Records, as <see cref="RecordAsync(IReadOnlyList{ValueTuple{ClaimedNotice, AcceptedSend}}, CancellationToken)"/>
    /// records a notice's, the acceptance of a stop code of the notice <paramref name="noticeId"/> (#284, ADR-ARCH-080):
    /// the notice locked, its send inserted once per provider identifier, and an SMS inserted counted on the UTC day of its
    /// acceptance, the day's count taken last. The notice itself is left as it is: a code accepted says nothing of the
    /// notice's own send, which is still retried when it has none.
    /// </summary>
    public async Task RecordStopCodeAsync(
        Guid noticeId, ContactKind channel, Features.Ports.SentMessage sent, DateTimeOffset acceptedAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sent);
        await sql.SqlQueryAsync<Guid>(
            $"""select id as "Value" from identity.notices where id = {noticeId} for update""",
            cancellationToken).ConfigureAwait(false);
        var at = acceptedAt.ToUniversalTime();
        if (await InsertSendAsync(noticeId, channel, sent, at, cancellationToken).ConfigureAwait(false))
            await CountSmsAsync(DailyCeilingStore.DayOf(at), 1, DailyCeilingStore.Now(clock), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Whether any operator alert is due, claimed or not; read without a lock.</summary>
    public async Task<bool> AnyAlertDueAsync(CancellationToken cancellationToken)
    {
        var due = await sql.SqlQueryAsync<bool>(
            $"""
            select (exists (select 1 from identity.notices where gave_up_at is not null and alerted_at is null and sent_at is null)
                 or exists (select 1 from identity.daily_notice_counts where reached_at is not null and alerted_at is null)) as "Value"
            """,
            cancellationToken).ConfigureAwait(false);
        return due[0];
    }

    /// <summary>
    /// Claims the alerts due that no claim holds, locked in ascending id and day, and returns them in the
    /// order they are sent: those never tried first, then those whose last send failed longest ago (the
    /// maintainer's arbitration of #275's diff review, X2). The notices' alerts are of the notices given up
    /// and still unsent (one accepted late is no longer reported), at most
    /// <see cref="ClaimBatchSize"/>, then the days above the threshold, in ascending day.
    /// </summary>
    public async Task<IReadOnlyList<DueNoticeAlert>> ClaimAlertsAsync(CancellationToken cancellationToken)
    {
        var now = DailyCeilingStore.Now(clock);
        var until = now + ClaimLease;
        var notices = await sql.SqlQueryAsync<GivenUpRow>(
            $"""
            select id as "Id", kind as "Kind", recipient_kind as "RecipientKind", event_at as "EventAt",
                   alert_claimed_until as "TriedAt"
            from identity.notices
            where id in (
              select id from identity.notices
              where gave_up_at is not null and alerted_at is null and sent_at is null
                and (alert_claimed_until is null or alert_claimed_until <= {now})
              order by alert_claimed_until nulls first, id
              limit {ClaimBatchSize})
            order by id
            for update skip locked
            """,
            cancellationToken).ConfigureAwait(false);
        var noticeIds = notices.Select(row => row.Id).ToArray();
        if (noticeIds.Length > 0)
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"update identity.notices set alert_claimed_until = {until} where id = any({noticeIds})",
                cancellationToken).ConfigureAwait(false);
        }

        var days = await sql.SqlQueryAsync<DayRow>(
            $"""
            select day as "Day", threshold as "Threshold", claimed_until as "TriedAt" from identity.daily_notice_counts
            where reached_at is not null and alerted_at is null
              and (claimed_until is null or claimed_until <= {now})
            order by day
            for update skip locked
            """,
            cancellationToken).ConfigureAwait(false);
        var dayArray = days.Select(row => row.Day).ToArray();
        if (dayArray.Length > 0)
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"update identity.daily_notice_counts set claimed_until = {until} where day = any({dayArray})",
                cancellationToken).ConfigureAwait(false);
        }

        return
        [
            .. notices.OrderBy(row => row.TriedAt.HasValue).ThenBy(row => row.TriedAt).ThenBy(row => row.Id).Select(row => new GivenUpNoticeAlert(
                row.Id,
                NoticeKindConverter.FromToken(row.Kind),
                RecipientKindOf(row.RecipientKind),
                new DateTimeOffset(row.EventAt.UtcDateTime, TimeSpan.Zero),
                until)),
            .. days.OrderBy(row => row.TriedAt.HasValue).ThenBy(row => row.TriedAt).ThenBy(row => row.Day).Select(row => new VolumeNoticeAlert(row.Day, row.Threshold, until)),
        ];
    }

    /// <summary>
    /// Whether the alert of the notice <paramref name="noticeId"/> is still to send, just before its send:
    /// its notice still unsent, its alert unsent, and the claim still the one <paramref name="claimedUntil"/>
    /// names (ADR-ARCH-066 decision 3).
    /// </summary>
    public async Task<bool> AlertStillDueAsync(Guid noticeId, DateTimeOffset claimedUntil, CancellationToken cancellationToken)
    {
        var due = await sql.SqlQueryAsync<bool>(
            $"""
            select exists (
              select 1 from identity.notices
              where id = {noticeId} and sent_at is null and alerted_at is null
                and alert_claimed_until = {claimedUntil}) as "Value"
            """,
            cancellationToken).ConfigureAwait(false);
        return due[0];
    }

    /// <summary>
    /// Records what each alert's send did, the notices' in ascending id before the days' in ascending day:
    /// a sent one is marked sent and its claim cleared; a failed one has its claim set to now, already
    /// lapsed, so that the next run sends it again after the alerts never tried; each only while its claim
    /// is still the one it made.
    /// </summary>
    public async Task RecordAlertsAsync(IReadOnlyList<(DueNoticeAlert Alert, bool Sent)> outcomes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        var now = DailyCeilingStore.Now(clock);
        foreach (var (alert, sent) in outcomes.Where(o => o.Alert is GivenUpNoticeAlert).OrderBy(o => ((GivenUpNoticeAlert)o.Alert).NoticeId))
        {
            var id = ((GivenUpNoticeAlert)alert).NoticeId;
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                update identity.notices set
                  alerted_at = case when {sent} then {now} else alerted_at end,
                  alert_claimed_until = case when {sent} then null else {now} end
                where id = {id} and alerted_at is null and alert_claimed_until = {alert.ClaimedUntil}
                """,
                cancellationToken).ConfigureAwait(false);
        }

        foreach (var (alert, sent) in outcomes.Where(o => o.Alert is VolumeNoticeAlert).OrderBy(o => ((VolumeNoticeAlert)o.Alert).Day))
        {
            var day = ((VolumeNoticeAlert)alert).Day;
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                update identity.daily_notice_counts set
                  alerted_at = case when {sent} then {now} else alerted_at end,
                  claimed_until = case when {sent} then null else {now} end
                where day = {day} and alerted_at is null and claimed_until = {alert.ClaimedUntil}
                """,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<ClaimedNotice>> ClaimAsync(Guid[]? ids, CancellationToken cancellationToken)
    {
        var now = DailyCeilingStore.Now(clock);
        var until = now + ClaimLease;
        var recordedAfter = now - RetryWindow;
        var only = ids is not null;
        var among = ids ?? [];
        var rows = await sql.SqlQueryAsync<ClaimRow>(
            $"""
            select id as "Id", recipient_kind as "RecipientKind", recipient_value as "RecipientValue",
                   recipient_normalized_value as "RecipientNormalizedValue", kind as "Kind", content::text as "Content"
            from identity.notices
            where sent_at is null and gave_up_at is null and recovery_ended_at is null
              and (claimed_until is null or claimed_until <= {now})
              and (retry_rule = 'recovery' or recorded_at > {recordedAfter})
              and (({only} and id = any({among})) or (not {only} and next_attempt_at <= {now}))
            order by id
            limit {ClaimBatchSize}
            for update skip locked
            """,
            cancellationToken).ConfigureAwait(false);
        if (rows.Count == 0)
            return [];

        var claimed = rows.Select(row => row.Id).ToArray();
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"update identity.notices set claimed_until = {until} where id = any({claimed})",
            cancellationToken).ConfigureAwait(false);

        var claims = new List<ClaimedNotice>(rows.Count);
        foreach (var row in rows.OrderBy(row => row.Id))
        {
            var kind = NoticeKindConverter.FromToken(row.Kind);
            claims.Add(new ClaimedNotice(
                row.Id,
                RecipientKindOf(row.RecipientKind),
                row.RecipientValue,
                row.RecipientNormalizedValue,
                kind,
                JsonSerializer.Deserialize<Dictionary<string, string>>(row.Content)
                    ?? throw new InvalidOperationException("A stored notice's content is not an object."),
                until,
                NoticeContent.CarriesStopLinkOf(kind) ? await DrawStopSecretAsync(row.Id, now, cancellationToken).ConfigureAwait(false) : null));
        }

        return claims;
    }

    /// <summary>
    /// Draws the secret of one send of the notice <paramref name="noticeId"/>, whose row the caller holds, and keeps
    /// its hash beside those of its earlier sends, each valid until the recovery ends (ADR-ARCH-077). The hash is
    /// committed with the claim, before the send, so a link that reaches its recipient is always known.
    /// </summary>
    private async Task<StopSecret> DrawStopSecretAsync(Guid noticeId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var secret = StopSecret.Draw();
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            insert into identity.notice_stop_secrets (id, notice_id, secret_sha256, issued_at)
            values ({Guid.CreateVersion7(clock.GetUtcNow())}, {noticeId}, {secret.Sha256()}, {now})
            """,
            cancellationToken).ConfigureAwait(false);
        return secret;
    }

    /// <summary>
    /// Inserts a send of the notice, once per provider identifier, and returns whether the day's count takes it: an SMS
    /// whose row this call inserted.
    /// </summary>
    private async Task<bool> InsertSendAsync(
        Guid noticeId, ContactKind channel, Features.Ports.SentMessage sent, DateTimeOffset acceptedAt, CancellationToken cancellationToken)
    {
        var inserted = await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            insert into identity.notice_sends (id, notice_id, channel, provider_message_id, accepted_at)
            values ({Guid.CreateVersion7(clock.GetUtcNow())}, {noticeId}, {CodeRouteConverter.ToToken(channel)}, {sent.ProviderMessageId}, {acceptedAt})
            on conflict (provider_message_id) do nothing
            """,
            cancellationToken).ConfigureAwait(false);
        return inserted == 1 && channel == ContactKind.Phone;
    }

    /// <summary>Adds <paramref name="count"/> SMS to the count of <paramref name="day"/>, the last lock of its unit of work.</summary>
    private async Task CountSmsAsync(DateOnly day, int count, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            insert into identity.daily_notice_counts (id, day, sms_count) values ({Guid.CreateVersion7(clock.GetUtcNow())}, {day}, 0)
            on conflict (day) do nothing
            """,
            cancellationToken).ConfigureAwait(false);
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            update identity.daily_notice_counts set
              sms_count = sms_count + {count},
              reached_at = case when reached_at is null and sms_count + {count} > {DailySmsThreshold} then {now} else reached_at end,
              threshold = case when reached_at is null and sms_count + {count} > {DailySmsThreshold} then {DailySmsThreshold} else threshold end
            where day = {day}
            """,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The recipient's kind as <c>identity.contacts</c> stores it (<see cref="ContactKindConverter"/>'s tokens).</summary>
    private static string RecipientToken(ContactKind kind) => kind switch
    {
        ContactKind.Phone => "phone",
        ContactKind.Email => "email",
        _ => throw new InvalidOperationException($"The contact kind {kind} has no stored token."),
    };

    /// <summary>The recipient's kind of a stored token.</summary>
    internal static ContactKind RecipientKindOf(string token) => token switch
    {
        "phone" => ContactKind.Phone,
        "email" => ContactKind.Email,
        _ => throw new InvalidOperationException("A stored recipient kind is not one of the tokens phone and email."),
    };

    private sealed class ClaimRow
    {
        public Guid Id { get; set; }

        public string RecipientKind { get; set; } = "";

        public string RecipientValue { get; set; } = "";

        public string RecipientNormalizedValue { get; set; } = "";

        public string Kind { get; set; } = "";

        public string Content { get; set; } = "";
    }

    private sealed class DayRow
    {
        public DateOnly Day { get; set; }

        public int Threshold { get; set; }

        public DateTimeOffset? TriedAt { get; set; }
    }

    private sealed class GivenUpRow
    {
        public Guid Id { get; set; }

        public string Kind { get; set; } = "";

        public string RecipientKind { get; set; } = "";

        public DateTimeOffset EventAt { get; set; }

        public DateTimeOffset? TriedAt { get; set; }
    }
}
