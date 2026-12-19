using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Adapters.IntegrationTests.Notices;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Adapters.IntegrationTests.Scheduling;
using SaasBtp.Identity.Adapters.Persistence.Notices;
using SaasBtp.Identity.Adapters.Scheduling;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Erasure;

/// <summary>
/// The erasure of the notices and of the delivery statuses (#406, ADR-ARCH-079 decisions 2 and 3): a notice is deleted
/// 90 days after it was sent, given up or its recovery ended, the latest, with its recipient, its sends, its stop
/// secrets and the statuses tied to it; one still due, whose alert is to be sent, whose recovery is pending or that a
/// claim holds is kept; a status tied to no kept notice goes 90 days after it was received.
/// </summary>
[Collection(Erasures.Name)]
public sealed class NoticeErasureTests(IdentityDatabase database)
{
    private static readonly DateTimeOffset At = new(2026, 12, 19, 10, 15, 30, TimeSpan.Zero);

    /// <summary>The latest instant a notice's time is over at <see cref="At"/>.</summary>
    private static readonly DateTimeOffset Over = At.AddDays(-90);

    private static readonly DateTimeOffset Within = Over.AddMicroseconds(1);

    private static readonly DateTimeOffset Earlier = Over.AddDays(-5);

    /// <summary>The notices whose time is over: each with the latest instant it counts from at exactly 90 days.</summary>
    public static TheoryData<string> Erased => new(Cases(erased: true).Keys);

    /// <summary>The notices kept.</summary>
    public static TheoryData<string> Kept => new(Cases(erased: false).Keys);

    [Theory]
    [MemberData(nameof(Erased))]
    public async Task ADR_ARCH_079_ANoticePastItsTimeIsErasedWithAllItHolds(string name)
    {
        var notice = await InsertAsync(Cases(erased: true)[name]);

        await RunAsync();

        Assert.Equal([], await HeldAsync(notice));
    }

    [Theory]
    [MemberData(nameof(Kept))]
    public async Task ADR_ARCH_079_ANoticeStillNeededIsKeptWithAllItHolds(string name)
    {
        var notice = await InsertAsync(Cases(erased: false)[name]);

        await RunAsync();

        Assert.Equal(["notice", "secret", "send", "status", "stop"], await HeldAsync(notice));
    }

    [Fact]
    public async Task ADR_ARCH_079_ANoticeAnotherUnitOfWorkHoldsIsLeftToTheNextRun()
    {
        var notice = await InsertAsync(new Row(SentAt: Over));
        await using (var holder = await Held.BeginAsync(database.Identity))
        {
            await holder.IdsAsync("select id from identity.notices where id = @id for update", ("id", notice.Id));
            await RunAsync();
            Assert.Equal(5, (await HeldAsync(notice)).Count);
        }

        await RunAsync();
        Assert.Equal([], await HeldAsync(notice));
    }

    /// <summary>A status reported lately goes with its notice, in the notices' job: the other job would keep it 90 days more.</summary>
    [Fact]
    public async Task ADR_ARCH_079_ANoticesStatusIsErasedWithItWhenItWasReceivedLately()
    {
        var notice = await InsertAsync(new Row(SentAt: Over), statusReceivedAt: At);
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));

        await RunJobAsync(module, nameof(NoticeErasureJob));

        Assert.Equal([], await HeldAsync(notice));
    }

    [Fact]
    public async Task ADR_ARCH_079_AStatusTiedToNoKeptNoticeIsErased90DaysAfterItWasReceived()
    {
        var kept = await InsertAsync(new Row(SentAt: Within));
        var (over, within) = (NewMessage(), NewMessage());
        await InsertStatusAsync("sms", over, Over);
        await InsertStatusAsync("sms", within, Within);

        await RunAsync();

        Assert.Empty(await StatusesAsync(over));
        Assert.Single(await StatusesAsync(within));
        Assert.Single(await StatusesAsync(kept.Message));
    }

    /// <summary>
    /// A status is tied to its notice by its channel and the provider's identifier together: an identifier two
    /// providers happen to share ties neither's status to the other's notice.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_075_AStatusOfTheOtherChannelUnderTheSameIdentifierIsNotTheNotices()
    {
        var erased = await InsertAsync(new Row(SentAt: Over));
        await InsertStatusAsync("email", erased.Message, Within);
        var kept = await InsertAsync(new Row(SentAt: Within));
        await InsertStatusAsync("email", kept.Message, Over);

        await RunAsync();

        Assert.Equal(["email"], await StatusesAsync(erased.Message));
        Assert.Equal(["sms"], await StatusesAsync(kept.Message));
    }

    [Fact]
    public async Task ADR_ARCH_079_AFullBatchIsRunAgain()
    {
        await NoticeBench.EmptyTablesAsync(database);
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.notices
              (id, account_id, recipient_kind, recipient_value, recipient_normalized_value, kind, content, event_at,
               retry_rule, recorded_at, attempts, next_attempt_at, sent_at)
            select gen_random_uuid(), gen_random_uuid(), 'phone', '+2250700000000', '+2250700000000', 'factor_registered', '{}'::jsonb,
                   @at, 'day', @at, 0, @at, @at
            from generate_series(1, @count)
            """,
            ("at", Over), ("count", NoticeErasure.BatchSize + 1));
        var transactions = new TransactionCounter();
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At), configure: transactions.AddTo);

        await RunJobAsync(module, nameof(NoticeErasureJob));

        Assert.Empty(await database.ReadAsSuperuserAsync("select id::text from identity.notices"));
        Assert.Equal(2, transactions.Started);
    }

    private static Dictionary<string, Row> Cases(bool erased) => erased
        ? new()
        {
            ["sent"] = new(SentAt: Over),
            ["given up and alerted"] = new(GaveUpAt: Over, AlertedAt: Over),
            ["given up, then accepted late, its alert never sent"] = new(GaveUpAt: Earlier, SentAt: Over),
            ["its recovery ended, never sent"] = new(Recovery: true, RecoveryEndedAt: Over),
            ["its recovery ended after it was sent"] = new(Recovery: true, SentAt: Earlier, RecoveryEndedAt: Over),
            ["a lapsed claim"] = new(SentAt: Over, ClaimedUntil: At),
            ["a lapsed claim of its alert"] = new(GaveUpAt: Earlier, SentAt: Over, AlertClaimedUntil: At),
        }
        : new()
        {
            ["sent within 90 days"] = new(SentAt: Within),
            ["given up and alerted within 90 days"] = new(GaveUpAt: Within, AlertedAt: Within),
            ["given up, then accepted late within 90 days"] = new(GaveUpAt: Earlier, SentAt: Within),
            ["its recovery ended within 90 days"] = new(Recovery: true, SentAt: Earlier, RecoveryEndedAt: Within),
            ["still due"] = new(),
            ["still due, its recovery pending"] = new(Recovery: true),
            ["sent, its recovery pending"] = new(Recovery: true, SentAt: Earlier),
            ["given up, its alert to be sent"] = new(GaveUpAt: Earlier),
            ["given up, its alert's claim lapsed"] = new(GaveUpAt: Earlier, AlertClaimedUntil: Over),
            ["a running claim"] = new(SentAt: Over, ClaimedUntil: At.AddMicroseconds(1)),
            ["a running claim of its alert"] = new(GaveUpAt: Earlier, SentAt: Over, AlertClaimedUntil: At.AddMicroseconds(1)),
        };

    /// <summary>One run of the two jobs, at <see cref="At"/>.</summary>
    private async Task RunAsync()
    {
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));
        await RunJobAsync(module, nameof(NoticeErasureJob));
        await RunJobAsync(module, nameof(DeliveryStatusErasureJob));
    }

    /// <summary>Writes the notice with one send, one stop secret, its stop page's tries and one status of its message, received long ago unless said.</summary>
    private async Task<Inserted> InsertAsync(Row row, DateTimeOffset? statusReceivedAt = null)
    {
        var inserted = new Inserted(Guid.CreateVersion7(), NewMessage());
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.notices
              (id, account_id, recipient_kind, recipient_value, recipient_normalized_value, kind, content, event_at, retry_rule, recovery_id,
               recovery_ended_at, recorded_at, attempts, next_attempt_at, claimed_until, sent_at, gave_up_at, alerted_at, alert_claimed_until)
            values (@id, @account, 'phone', '+2250700000000', '+2250700000000', @kind, '{}'::jsonb, @recorded, @rule, @recovery,
                    @ended, @recorded, 0, @recorded, @claimed, @sent, @gaveUp, @alerted, @alertClaimed);
            insert into identity.notice_sends (id, notice_id, channel, provider_message_id, accepted_at)
            values (@send, @id, 'sms', @message, @recorded);
            insert into identity.notice_stop_secrets (id, notice_id, secret_sha256, issued_at)
            values (@secret, @id, sha256(convert_to(@message, 'UTF8')), @recorded);
            insert into identity.notice_stops (id, notice_id, codes_sent, replaced_codes, factor_failures)
            values (@stop, @id, 0, '[]'::jsonb, 0);
            """,
            ("id", inserted.Id),
            ("account", Guid.CreateVersion7()),
            ("kind", row.Recovery ? "recovery_requested_stop_link" : "factor_registered"),
            ("rule", row.Recovery ? "recovery" : "day"),
            ("recovery", row.Recovery ? Guid.CreateVersion7() : null),
            ("ended", row.RecoveryEndedAt),
            ("recorded", Earlier.AddDays(-1)),
            ("claimed", row.ClaimedUntil),
            ("sent", row.SentAt),
            ("gaveUp", row.GaveUpAt),
            ("alerted", row.AlertedAt),
            ("alertClaimed", row.AlertClaimedUntil),
            ("send", Guid.CreateVersion7()),
            ("message", inserted.Message),
            ("secret", Guid.CreateVersion7()),
            ("stop", Guid.CreateVersion7()));
        await InsertStatusAsync("sms", inserted.Message, statusReceivedAt ?? Earlier);
        return inserted;
    }

    private Task<int> InsertStatusAsync(string channel, string message, DateTimeOffset receivedAt) =>
        IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.delivery_statuses (id, channel, provider_message_id, status, event_id, received_at)
            values (@id, @channel, @message, 'delivered', @event, @received)
            """,
            ("id", Guid.CreateVersion7()),
            ("channel", channel),
            ("message", message),
            ("event", channel == "email" ? Guid.NewGuid().ToString("N") : null),
            ("received", receivedAt));

    /// <summary>What the store still holds of the notice, sorted: the notice, its send, its secret, its message's status, its stop page's tries.</summary>
    private Task<List<string>> HeldAsync(Inserted notice) =>
        database.ReadAsSuperuserAsync(
            """
            select 'notice' from identity.notices where id = @id
            union all select 'secret' from identity.notice_stop_secrets where notice_id = @id
            union all select 'send' from identity.notice_sends where notice_id = @id
            union all select 'status' from identity.delivery_statuses where provider_message_id = @message
            union all select 'stop' from identity.notice_stops where notice_id = @id
            order by 1
            """,
            ("id", notice.Id), ("message", notice.Message));

    private Task<List<string>> StatusesAsync(string message) =>
        database.ReadAsSuperuserAsync("select channel from identity.delivery_statuses where provider_message_id = @message", ("message", message));

    private static string NewMessage() => "SM" + Guid.NewGuid().ToString("N");

    private sealed record Inserted(Guid Id, string Message);

    private sealed record Row(
        bool Recovery = false,
        DateTimeOffset? SentAt = null,
        DateTimeOffset? GaveUpAt = null,
        DateTimeOffset? AlertedAt = null,
        DateTimeOffset? RecoveryEndedAt = null,
        DateTimeOffset? ClaimedUntil = null,
        DateTimeOffset? AlertClaimedUntil = null);
}
