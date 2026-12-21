using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Adapters.IntegrationTests.Erasure;
using SaasBtp.Identity.Adapters.IntegrationTests.Scheduling;
using SaasBtp.Identity.Adapters.Persistence.Records;
using SaasBtp.Identity.Adapters.Scheduling;
using static SaasBtp.Identity.Adapters.IntegrationTests.Records.RecordRows;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Records;

/// <summary>
/// The scheduler's retention of the records (contract.md §5, §9; ADR-ARCH-050 decision 4; ADR-ARCH-081; #288, Done when 3
/// to 5): a dispute, an assisted request and an assisted recovery's record are deleted 2 years after their date, the last
/// whole; a pending recovery's record is kept; a batch counts records and never splits one; the job runs before the
/// notices' erasure, which then erases a notice a deleted dispute held. The application's clock is set a second before the
/// database's, so that what the job's cutoff selects the database's policies admit; the rows are dated by the database's
/// clock (<see cref="RecordRows"/>).
/// </summary>
[Collection(Erasures.Name)]
public sealed class RecordRetentionTests(IdentityDatabase database)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ADR_ARCH_050_Decision4_EachRecordIsKeptInsideItsTwoYearsAndDeletedPastThem()
    {
        var notice = await NoticeAsync(database);
        var (keptDispute, goneDispute) = (await DisputeAsync(database, notice, Inside), await DisputeAsync(database, notice, Past));
        var (keptRequest, goneRequest) = (await RequestAsync(database, Inside), await RequestAsync(database, Past));
        var (keptRecord, goneRecord) = (await AssistedAsync(database, Inside), await AssistedAsync(database, Past));
        var pending = await AssistedAsync(database, outcomeAge: null, requestedAge: "10 years");

        await RunRetentionAsync();

        Assert.True(await HeldAsync(database, "dispute_records", keptDispute));
        Assert.False(await HeldAsync(database, "dispute_records", goneDispute));
        Assert.True(await HeldAsync(database, "assisted_requests", keptRequest));
        Assert.False(await HeldAsync(database, "assisted_requests", goneRequest));
        Assert.Equal(["requested", "took_effect"], await EntriesAsync(database, keptRecord));
        Assert.Empty(await EntriesAsync(database, goneRecord));
        Assert.Equal(["requested"], await EntriesAsync(database, pending));
    }

    /// <summary>A clock ahead of the database's deletes nothing the database still keeps: the policies bound the job.</summary>
    [Fact]
    public async Task ADR_ARCH_081_AJobWhoseClockIsTenYearsAheadDeletesNoYoungRecord()
    {
        var notice = await NoticeAsync(database);
        var dispute = await DisputeAsync(database, notice, "1 day");
        var request = await RequestAsync(database, "1 day");
        var record = await AssistedAsync(database, "1 day", requestedAge: "8 days");

        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(DateTimeOffset.UtcNow.AddYears(10)));
        await SchedulerHarness.RunJobAsync(module, nameof(RecordRetentionJob));

        Assert.True(await HeldAsync(database, "dispute_records", dispute));
        Assert.True(await HeldAsync(database, "assisted_requests", request));
        Assert.Equal(["requested", "took_effect"], await EntriesAsync(database, record));
    }

    /// <summary>
    /// 1,001 finished records past their 2 years: a batch deletes 1,000 records, their 2,000 rows, and reports itself full;
    /// no recovery is left with one row; the next deletes the last.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_081_ABatchCountsRecordsAndNeverSplitsOne()
    {
        await EmptyAsync();
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            $$"""
            with recoveries as (
              select gen_random_uuid() as recovery_id, n from generate_series(1, @count) as n)
            insert into identity.assisted_recovery_records
              (id, recovery_id, entry, requester_name, new_contact_kind, new_contact_value, new_contact_normalized_value,
               operator_id, recorded_at, replaces)
            select gen_random_uuid(), recovery_id, entry, 'Awa', 'email', 'awa@example.ci', 'awa@example.ci', gen_random_uuid(),
                   {{AgoSql}} - make_interval(secs => n), '{"contacts": [], "factor": false}'::jsonb
            from recoveries cross join (values ('requested'), ('took_effect')) as entries(entry)
            """,
            ("count", RecordRetention.BatchSize + 1), ("age", Past));

        var first = await DeleteOnceAsync();

        Assert.Equal(new RetainedBatch(0, 0, RecordRetention.BatchSize), first);
        Assert.True(first.Full);
        Assert.Equal(["2"], await database.ReadAsSuperuserAsync("select count(*)::text from identity.assisted_recovery_records"));
        Assert.Empty(await database.ReadAsSuperuserAsync(
            "select recovery_id::text from identity.assisted_recovery_records group by recovery_id having count(*) <> 2"));

        var second = await DeleteOnceAsync();

        Assert.Equal(new RetainedBatch(0, 0, 1), second);
        Assert.False(second.Full);
        Assert.Empty(await database.ReadAsSuperuserAsync("select id::text from identity.assisted_recovery_records"));
    }

    [Fact]
    public async Task ADR_ARCH_081_AFullBatchOfDisputesOrRequestsIsRunAgain()
    {
        await EmptyAsync();
        var notice = await NoticeAsync(database);
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            $$"""
            insert into identity.dispute_records (id, notice_id, reported, path, operator_id, recorded_at)
            select gen_random_uuid(), @notice, 'Inconnu', 'remove_contact', gen_random_uuid(), {{AgoSql}} - make_interval(secs => n)
            from generate_series(1, @count) as n;
            insert into identity.assisted_requests
              (id, requester_name, former_contact_kind, former_contact_value, former_contact_normalized_value,
               new_contact_kind, new_contact_value, new_contact_normalized_value, operator_id, requested_at)
            select gen_random_uuid(), 'Awa', 'phone', '+2250700000000', '+2250700000000', 'email', 'a' || n || '@example.ci',
                   'a' || n || '@example.ci', gen_random_uuid(), {{AgoSql}} - make_interval(secs => n)
            from generate_series(1, @count) as n;
            """,
            ("notice", notice), ("count", RecordRetention.BatchSize + 1), ("age", Past));
        var transactions = new TransactionCounter();
        await using var module = SchedulerHarness.Module(database.Identity, Clock(), configure: transactions.AddTo);

        await SchedulerHarness.RunJobAsync(module, nameof(RecordRetentionJob));

        Assert.Empty(await database.ReadAsSuperuserAsync("select id::text from identity.dispute_records"));
        Assert.Empty(await database.ReadAsSuperuserAsync("select id::text from identity.assisted_requests"));
        Assert.Equal(2, transactions.Started);
    }

    /// <summary>The retention runs right before the notices' erasure, in every run (ADR-ARCH-081).</summary>
    [Fact]
    public async Task ADR_ARCH_081_TheRetentionRunsRightBeforeTheNoticesErasure()
    {
        await using var module = SchedulerHarness.Module(database.Identity, Clock());
        var names = SchedulerHarness.SchedulerOf(module).Jobs.Select(job => job.Name).ToList();

        Assert.Equal(names.IndexOf(nameof(NoticeErasureJob)) - 1, names.IndexOf(nameof(RecordRetentionJob)));
        Assert.True(names.IndexOf(nameof(RecordRetentionJob)) > 0);
    }

    /// <summary>
    /// One scheduler run: a dispute past its 2 years by the database's clock is deleted by the retention, and its notice,
    /// past its 90 days, is erased by the notices' erasure in that same run; a notice whose dispute is kept is not
    /// (ADR-ARCH-079 decision 2; #288, Done when 5).
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_079_Decision2_ANoticeIsKeptWhileItsDisputeIsAndErasedInTheRunThatDeletesIt()
    {
        var freed = await NoticeAsync(database, "100 days");
        await DisputeAsync(database, freed, Past);
        var held = await NoticeAsync(database, "100 days");
        var kept = await DisputeAsync(database, held, Inside);

        await using var module = SchedulerHarness.Module(database.Identity, Clock());
        await SchedulerHarness.SchedulerOf(module).RunOnceAsync(Token).WaitAsync(SchedulerHarness.Patience, Token);

        Assert.False(await HeldAsync(database, "notices", freed));
        Assert.True(await HeldAsync(database, "notices", held));
        Assert.True(await HeldAsync(database, "dispute_records", kept));
    }

    /// <summary>The application's clock, a second behind the database's.</summary>
    private static FakeTimeProvider Clock() => new(DateTimeOffset.UtcNow.AddSeconds(-1));

    private async Task RunRetentionAsync()
    {
        await using var module = SchedulerHarness.Module(database.Identity, Clock());
        await SchedulerHarness.RunJobAsync(module, nameof(RecordRetentionJob));
    }

    private async Task<RetainedBatch> DeleteOnceAsync()
    {
        await using var module = SchedulerHarness.Module(database.Identity, Clock());
        return await module.InUnitOfWorkAsync(services => services.GetRequiredService<RecordRetention>().DeleteAsync(Token));
    }

    /// <summary>Empties the three record tables as the superuser, each record whole.</summary>
    private Task<int> EmptyAsync() =>
        IdentityDatabase.ExecuteAsync(
            database.Superuser,
            "delete from identity.dispute_records; delete from identity.assisted_requests; delete from identity.assisted_recovery_records");
}
