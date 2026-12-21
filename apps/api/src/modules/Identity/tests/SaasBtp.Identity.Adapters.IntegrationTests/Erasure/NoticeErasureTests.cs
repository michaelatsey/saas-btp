using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using SaasBtp.Identity.Adapters.Persistence;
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
/// claim holds is kept, as is one a kept dispute refers to (#288); a status tied to no kept notice goes 90 days after it was
/// received.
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

    /// <summary>A notice past its 90 days that a kept dispute refers to is kept, with all it holds (ADR-ARCH-079 decision 2, #288).</summary>
    [Fact]
    public async Task ADR_ARCH_079_Decision2_ANoticeAKeptDisputeRefersToIsKeptWithAllItHolds()
    {
        var notice = await InsertAsync(new Row(SentAt: Over));
        await InsertDisputeAsync(notice.Id);

        await RunAsync();

        Assert.Equal(["notice", "secret", "send", "status", "stop"], await HeldAsync(notice));
    }

    /// <summary>
    /// A dispute that the pick did not see, written once the pick had locked the batch and before the batch is erased,
    /// keeps its notice: the erasure reads the disputes again in a statement of its own after the pick, and erases the
    /// batch's other notices (ADR-ARCH-081). The dispute is written in the erasure's own transaction, the one place a
    /// dispute can be written between the pick and the erasure once the pick holds the notice's row; without the second
    /// read, the notice's delete would fail on the dispute's foreign key and erase nothing.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_081_ADisputeThePickDidNotSeeKeepsItsNoticeAndTheBatchsOthersAreErased()
    {
        var disputed = await InsertAsync(new Row(SentAt: Over));
        var other = await InsertAsync(new Row(SentAt: Over));
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));

        var erased = await module.InUnitOfWorkAsync(async services =>
        {
            var erasure = services.GetRequiredService<NoticeErasure>();
            var picked = await erasure.PickAsync(TestContext.Current.CancellationToken);
            Assert.Contains(disputed.Id, picked);
            Assert.Contains(other.Id, picked);
            await services.GetRequiredService<IdentityStoreDbContext>().Database.ExecuteSqlInterpolatedAsync(
                $"""
                insert into identity.dispute_records (id, notice_id, reported, path, operator_id, recorded_at)
                values ({Guid.CreateVersion7()}, {disputed.Id}, 'Inconnu', 'remove_contact', {Guid.CreateVersion7()}, {At})
                """,
                TestContext.Current.CancellationToken);
            return await erasure.ErasePickedAsync(picked, TestContext.Current.CancellationToken);
        });

        Assert.True(erased >= 1);
        Assert.Equal(["notice", "secret", "send", "status", "stop"], await HeldAsync(disputed));
        Assert.Equal([], await HeldAsync(other));
    }

    /// <summary>
    /// The race itself, on two connections (ADR-ARCH-081 decision 8): the erasure's pick takes its snapshot, a dispute of
    /// one of its notices is committed by another transaction before the pick locks that notice, and the pick, which did
    /// not see that dispute, locks and returns the notice; the erasure's second read sees the dispute, keeps the notice with
    /// all it holds, and erases the batch's other notice. The pick is held inside that window by a gate of this test alone:
    /// a restrictive row level security policy, for select, on <c>identity.notices</c>, whose function waits, on the
    /// disputed notice's row only, for an advisory lock the test holds. A policy's qualifier is evaluated on a row the scan
    /// reads, so after the statement's snapshot and before the row is locked. The notice is returned by the pick, so it was
    /// not skipped as a locked row: its protection is the second read's.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_081_ADisputeCommittedBetweenThePicksSnapshotAndItsLockKeepsItsNotice()
    {
        var token = TestContext.Current.CancellationToken;
        var disputed = await InsertAsync(new Row(SentAt: Over));
        var other = await InsertAsync(new Row(SentAt: Over));
        const long gateKey = 288_081;
        await IdentityDatabase.ExecuteAsync(
            database.Superuser,
            $$"""
            create schema erasure_gate;
            grant usage on schema erasure_gate to saasbtp_identity;
            create function erasure_gate.pass(notice uuid) returns boolean language plpgsql volatile as $gate$
            begin
              if notice = '{{disputed.Id:D}}'::uuid then
                perform pg_advisory_xact_lock_shared({{gateKey}});
              end if;
              return true;
            end
            $gate$;
            grant execute on function erasure_gate.pass(uuid) to saasbtp_identity;
            create policy notices__erasure_gate on identity.notices as restrictive for select to saasbtp_identity
              using (erasure_gate.pass(id));
            """);
        try
        {
            await using var holder = new NpgsqlConnection(database.Superuser);
            await holder.OpenAsync(token);
            await using (var hold = new NpgsqlCommand($"select pg_advisory_lock({gateKey})", holder))
                await hold.ExecuteNonQueryAsync(token);

            await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));
            var erasure = module.InUnitOfWorkAsync(async services =>
            {
                var notices = services.GetRequiredService<NoticeErasure>();
                var picked = await notices.PickAsync(token);
                return (Picked: picked, Erased: await notices.ErasePickedAsync(picked, token));
            });

            await UntilAsync(async () => (await database.ReadAsSuperuserAsync(
                "select count(*)::text from pg_locks where locktype = 'advisory' and objid::bigint = @key and not granted",
                ("key", (long)gateKey))).Single() == "1", token);
            Assert.False(erasure.IsCompleted);
            await InsertDisputeAsync(disputed.Id).WaitAsync(TimeSpan.FromSeconds(30), token);
            await using (var release = new NpgsqlCommand($"select pg_advisory_unlock({gateKey})", holder))
                await release.ExecuteNonQueryAsync(token);
            var (picked, erased) = await erasure.WaitAsync(TimeSpan.FromSeconds(30), token);

            Assert.Contains(disputed.Id, picked);
            Assert.Contains(other.Id, picked);
            Assert.True(erased >= 1);
            Assert.Equal(["notice", "secret", "send", "status", "stop"], await HeldAsync(disputed));
            Assert.Equal([], await HeldAsync(other));
        }
        finally
        {
            await IdentityDatabase.ExecuteAsync(
                database.Superuser,
                "drop policy if exists notices__erasure_gate on identity.notices; drop schema if exists erasure_gate cascade;");
        }
    }

    /// <summary>A dispute's insert for a notice already erased fails on its foreign key: it refers to nothing.</summary>
    [Fact]
    public async Task ADR_ARCH_079_Decision2_ADisputeOfAnErasedNoticeIsRefused()
    {
        var notice = await InsertAsync(new Row(SentAt: Over));
        await RunAsync();

        var refused = await Assert.ThrowsAsync<PostgresException>(() => InsertDisputeAsync(notice.Id));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, refused.SqlState);
    }

    private Task<int> InsertDisputeAsync(Guid notice) =>
        IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.dispute_records (id, notice_id, reported, path, operator_id, recorded_at)
            values (@id, @notice, 'Inconnu', 'remove_contact', @operator, now())
            """,
            ("id", Guid.CreateVersion7()), ("notice", notice), ("operator", Guid.CreateVersion7()));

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

    private static async Task UntilAsync(Func<Task<bool>> condition, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!await condition())
            await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
    }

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
