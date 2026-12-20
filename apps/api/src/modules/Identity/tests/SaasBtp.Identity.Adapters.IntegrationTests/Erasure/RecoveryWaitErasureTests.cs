using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Adapters.IntegrationTests.Notices;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Adapters.IntegrationTests.Scheduling;
using SaasBtp.Identity.Adapters.Scheduling;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Erasure;

/// <summary>
/// The erasure of the waits between two recovery requests (#406, ADR-ARCH-079 decision 5): a wait that can delay no
/// request is deleted by the scheduler, any other is kept, and a request concurrent with an erasure is answered. The same of
/// the waits between two assisted requests for one new contact (#286, ADR-ARCH-056 decision 1).
/// </summary>
[Collection(Erasures.Name)]
public sealed class RecoveryWaitErasureTests(IdentityDatabase database)
{
    private const string Job = nameof(RecoveryWaitErasureJob);

    private static readonly DateTimeOffset At = new(2026, 12, 19, 10, 15, 30, TimeSpan.Zero);

    private static readonly TimeSpan Reset = TimeSpan.FromDays(30);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ADR_ARCH_079_AWaitThatCanDelayNoRequestIsErased()
    {
        var (none, reset, within) = (NewContact(), NewContact(), NewContact());
        await InsertAsync(none);
        await InsertAsync(reset, endedAt: At - Reset, until: At.AddDays(1));
        await InsertAsync(within, endedAt: At - Reset + TimeSpan.FromMicroseconds(1), until: At.AddDays(1));
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));

        // What is erased refused nothing before, and what is kept refuses as it did.
        Assert.Null(await HoldAsync(module, reset));
        await RunJobAsync(module, Job);

        Assert.Empty(await RowsAsync(none));
        Assert.Empty(await RowsAsync(reset));
        Assert.Equal(["1"], await RowsAsync(within));
        Assert.Equal(At.AddDays(1), await HoldAsync(module, within));
    }

    [Fact]
    public async Task ADR_ARCH_079_ARequestWhoseWaitIsErasedBeforeItsLockIsAnswered()
    {
        var contact = NewContact();
        await InsertAsync(contact);
        var gate = new StatementGate();
        var beforeLock = gate.PauseBefore(text =>
            text.Contains("from identity.recovery_waits", StringComparison.Ordinal) && text.Contains("for update", StringComparison.Ordinal));
        await using var requests = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At), configure: gate.AddTo);
        await using var erasures = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));

        var holding = HoldAsync(requests, contact);
        await beforeLock.Reached;
        await RunJobAsync(erasures, Job);
        Assert.Empty(await RowsAsync(contact));
        beforeLock.Release();

        Assert.Null(await holding.WaitAsync(Patience, Token));
        Assert.Equal(["0"], await RowsAsync(contact));
    }

    [Fact]
    public async Task ADR_ARCH_079_AWaitARequestHoldsIsLeftToTheNextRun()
    {
        var contact = NewContact();
        await InsertAsync(contact);
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));

        await module.InUnitOfWorkAsync(async services =>
        {
            await services.GetRequiredService<IRecoveryRepository>().HoldSelfServiceWaitAsync(contact, At, Token);
            await RunJobAsync(module, Job);
        });

        Assert.Equal(["0"], await RowsAsync(contact));
        await RunJobAsync(module, Job);
        Assert.Empty(await RowsAsync(contact));
    }

    /// <summary>A new contact's request counts for 30 days: erased at their end, not before; a wait only held is erased.</summary>
    [Fact]
    public async Task ADR_ARCH_056_AnAssistedWaitIsErasedOnceItHasPassed()
    {
        var (held, passed, running) = (NewAdded(), NewAdded(), NewAdded());
        await InsertAssistedAsync(held, null);
        await InsertAssistedAsync(passed, At);
        await InsertAssistedAsync(running, At.AddMicroseconds(1));
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));

        await RunJobAsync(module, Job);

        Assert.Empty(await AssistedRowsAsync(held));
        Assert.Empty(await AssistedRowsAsync(passed));
        Assert.Single(await AssistedRowsAsync(running));
        Assert.False(await CountAsync(module, running));
        Assert.True(await CountAsync(module, passed));
    }

    /// <summary>A full batch of either kind makes the job run again, so that no more than a batch is ever left behind.</summary>
    [Fact]
    public async Task ADR_ARCH_056_AFullBatchOfAssistedWaitsIsFollowedByAnother()
    {
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            "insert into identity.assisted_recovery_waits (id, normalized_value) select gen_random_uuid(), 'BATCH' || n || '@EXAMPLE.TEST' from generate_series(1, 1001) n");
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));

        await RunJobAsync(module, Job);

        Assert.Empty(await database.ReadAsSuperuserAsync("select normalized_value from identity.assisted_recovery_waits where normalized_value like 'BATCH%'"));
    }

    [Fact]
    public async Task ADR_ARCH_056_AnAssistedRequestWhoseWaitIsErasedBeforeItsLockIsCounted()
    {
        var added = NewAdded();
        await InsertAssistedAsync(added, null);
        var gate = new StatementGate();
        var beforeLock = gate.PauseBefore(text =>
            text.Contains("from identity.assisted_recovery_waits", StringComparison.Ordinal) && text.Contains("for update", StringComparison.Ordinal));
        await using var requests = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At), configure: gate.AddTo);
        await using var erasures = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));

        var counting = CountAsync(requests, added);
        await beforeLock.Reached;
        await RunJobAsync(erasures, Job);
        Assert.Empty(await AssistedRowsAsync(added));
        beforeLock.Release();

        Assert.True(await counting.WaitAsync(Patience, Token));
        Assert.Equal([At.AddDays(30).ToString("O")], await AssistedRowsAsync(added));
    }

    private static Contact NewAdded() => NoticeBench.NewAddress();

    private static Task<bool> CountAsync(ModuleServices module, Contact added) =>
        module.InUnitOfWorkAsync(services => services.GetRequiredService<IAssistedRequestStore>().TryCountAsync(added, At, Token));

    private async Task<List<string>> AssistedRowsAsync(Contact added) =>
        [.. (await database.ReadAsSuperuserAsync(
            "select coalesce(to_char(waits_until at time zone 'utc', 'YYYY-MM-DD\"T\"HH24:MI:SS.US'), '') from identity.assisted_recovery_waits where normalized_value = @contact",
            ("contact", added.NormalizedValue))).Select(text => text.Length == 0 ? text : DateTimeOffset.Parse(text + "Z", CultureInfo.InvariantCulture).ToString("O"))];

    private Task<int> InsertAssistedAsync(Contact added, DateTimeOffset? until) =>
        IdentityDatabase.ExecuteAsync(
            database.Identity,
            "insert into identity.assisted_recovery_waits (id, normalized_value, waits_until) values (@id, @contact, @until)",
            ("id", Guid.CreateVersion7()), ("contact", added.NormalizedValue), ("until", until));

    private static string NewContact() => ChallengeRows.NewEmail().ToUpperInvariant();

    private static Task<DateTimeOffset?> HoldAsync(ModuleServices module, string contact) =>
        module.InUnitOfWorkAsync(services => services.GetRequiredService<IRecoveryRepository>().HoldSelfServiceWaitAsync(contact, At, Token));

    private Task<List<string>> RowsAsync(string contact) =>
        database.ReadAsSuperuserAsync("select stops::text from identity.recovery_waits where normalized_value = @contact", ("contact", contact));

    private Task<int> InsertAsync(string contact, DateTimeOffset? endedAt = null, DateTimeOffset? until = null) =>
        IdentityDatabase.ExecuteAsync(
            database.Identity,
            "insert into identity.recovery_waits (id, normalized_value, stops, waits_until, last_ended_at) values (@id, @contact, @stops, @until, @ended)",
            ("id", Guid.CreateVersion7()), ("contact", contact), ("stops", endedAt is null ? 0 : 1), ("until", until), ("ended", endedAt));
}
