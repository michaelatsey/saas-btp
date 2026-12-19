using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Adapters.IntegrationTests.Scheduling;
using SaasBtp.Identity.Adapters.Persistence.CodeChallenges;
using SaasBtp.Identity.Adapters.Scheduling;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Features.Codes.Issue;
using SaasBtp.Identity.Features.Codes.Verify;
using static SaasBtp.Identity.Adapters.IntegrationTests.Erasure.ChallengeRows;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Erasure;

/// <summary>
/// The erasure of the code challenges (#406, ADR-ARCH-079 decision 1): one that counts no failure, runs no lock and
/// was sent no code within 24 hours is deleted by the scheduler; any other is kept; and an erasure concurrent with a
/// request, a verification or a use of the same contact's code loses neither.
/// </summary>
[Collection(Erasures.Name)]
public sealed class CodeChallengeErasureTests(IdentityDatabase database)
{
    private const string Job = nameof(CodeChallengeErasureJob);

    private const string Insert = "insert into identity.code_challenges";

    private const string Lock = "select * from identity.code_challenges";

    private static readonly DateTimeOffset At = new(2026, 12, 19, 10, 15, 30, TimeSpan.Zero);

    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A row that never held a code, as a refused request leaves it, and one whose code was sent exactly 24 hours ago.</summary>
    [Fact]
    public async Task ADR_ARCH_079_AChallengeNoLongerNeededIsErasedAndLeavesNoCopyOfTheContact()
    {
        var (empty, old, unlocked) = (NewEmail(), NewEmail(), NewEmail());
        await InsertAsync(database, empty);
        await InsertAsync(database, old, sentAt: At - Day);
        await InsertAsync(database, unlocked, sentAt: At - Day, lockedUntil: At);
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));

        await RunJobAsync(module, Job);

        foreach (var contact in new[] { empty, old, unlocked })
        {
            Assert.Empty(await database.ReadAsSuperuserAsync(
                "select id::text from identity.code_challenges c where upper(to_jsonb(c)::text) like '%' || @value || '%'",
                ("value", contact.ToUpperInvariant())));
        }
    }

    [Fact]
    public async Task ADR_ARCH_079_AChallengeStillNeededIsKept()
    {
        var (live, withinTheDay, locked, counted) = (NewEmail(), NewEmail(), NewEmail(), NewEmail());
        await InsertAsync(database, live, sentAt: At.AddMinutes(-9));
        await InsertAsync(database, withinTheDay, sentAt: At - Day + TimeSpan.FromMicroseconds(1));
        await InsertAsync(database, locked, lockedUntil: At.AddMicroseconds(1));
        await InsertAsync(database, counted, sentAt: At.AddYears(-1), failures: 1);
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));

        await RunJobAsync(module, Job);

        foreach (var contact in new[] { live, withinTheDay, locked, counted })
            Assert.True(await ExistsAsync(database, contact));
    }

    /// <summary>
    /// The maintainer's decision on a late code: the last one sent is answered expired and not counted until 24 hours
    /// after its sending; once its challenge is erased, wrong and counted.
    /// </summary>
    [Fact]
    public async Task BP002_AC_13_ALateCodeIsExpiredWithinTheDayOfItsSendingAndWrongOnceErased()
    {
        var clock = new FakeTimeProvider(At);
        var contact = NewEmail();
        await using var module = SchedulerHarness.Module(database.Identity, clock);
        var code = await IssueAsync(module, contact);

        clock.SetUtcNow(At + Day - TimeSpan.FromMinutes(1));
        await RunJobAsync(module, Job);
        Assert.IsType<VerifyCodeOutcome.Expired>(await VerifyAsync(module, contact, code));
        Assert.Equal(["0"], await FailuresAsync(database, contact));

        clock.SetUtcNow(At + Day);
        await RunJobAsync(module, Job);
        Assert.False(await ExistsAsync(database, contact));
        Assert.IsType<VerifyCodeOutcome.Wrong>(await VerifyAsync(module, contact, code));
        Assert.Equal(["1"], await FailuresAsync(database, contact));
    }

    [Fact]
    public async Task ADR_ARCH_079_AChallengeAnotherUnitOfWorkHoldsIsLeftToTheNextRun()
    {
        var contact = NewEmail();
        await InsertAsync(database, contact);
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));
        await using (var holder = await Held.BeginAsync(database.Identity))
        {
            await holder.IdsAsync("select id from identity.code_challenges where normalized_value = @value for update", ("value", contact.ToUpperInvariant()));
            await RunJobAsync(module, Job);
            Assert.True(await ExistsAsync(database, contact));
        }

        await RunJobAsync(module, Job);
        Assert.False(await ExistsAsync(database, contact));
    }

    [Fact]
    public async Task ADR_ARCH_079_AFullBatchIsRunAgainInAUnitOfWorkOfItsOwn()
    {
        await IdentityDatabase.ExecuteAsync(database.Identity, "delete from identity.code_challenges");
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.code_challenges (id, normalized_value, replaced_codes, consecutive_failures, aggregate_version)
            select gen_random_uuid(), 'BATCH-' || i, '[]'::jsonb, 0, 1 from generate_series(1, @count) as i
            """,
            ("count", CodeChallengeErasure.BatchSize + 1));
        var transactions = new TransactionCounter();
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At), configure: transactions.AddTo);

        await RunJobAsync(module, Job);

        Assert.Empty(await database.ReadAsSuperuserAsync("select id::text from identity.code_challenges"));
        Assert.Equal(2, transactions.Started);
    }

    /// <summary>
    /// A request's hold meets an existing row, which an erasure deletes before the hold locks it: the hold creates the
    /// row again, and the code it issues is kept and usable.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_079_ARequestWhoseChallengeIsErasedBeforeItsLockIsAnswered()
    {
        var contact = NewEmail();
        await InsertAsync(database, contact);
        var gate = new StatementGate();
        var beforeLock = gate.PauseBefore(Lock);
        await using var requests = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At), configure: gate.AddTo);
        await using var erasures = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));

        var issuing = IssueAsync(requests, contact);
        await beforeLock.Reached;
        await RunJobAsync(erasures, Job);
        Assert.False(await ExistsAsync(database, contact));
        beforeLock.Release();

        var code = await issuing.WaitAsync(Patience, Token);
        Assert.IsType<VerifyCodeOutcome.Correct>(await VerifyAsync(requests, contact, code));
    }

    /// <summary>
    /// The row disappears, others create it and erasures delete it, time after time, between the hold's statements: its
    /// second insert takes the row it meets in one step, after which no run can delete it, so no number of erasures makes
    /// the request fail, and the code it issues is kept and usable.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_079_ARequestWhoseChallengeKeepsDisappearingIsAnswered()
    {
        var contact = NewEmail();
        await InsertAsync(database, contact);
        var gate = new StatementGate();
        var beforeLock = gate.PauseBefore(Lock);
        var beforeSecondInsert = gate.PauseBefore(Insert, occurrence: 2);
        var beforeSecondLock = gate.PauseBefore(Lock, occurrence: 2);
        await using var requests = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At), configure: gate.AddTo);
        await using var erasures = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));

        var issuing = IssueAsync(requests, contact);
        await beforeLock.Reached;
        await RunJobAsync(erasures, Job);
        beforeLock.Release();
        await beforeSecondInsert.Reached;
        for (var disappearance = 0; disappearance < 5; disappearance++)
        {
            await InsertAsync(database, contact);
            await RunJobAsync(erasures, Job);
            Assert.False(await ExistsAsync(database, contact));
        }

        await InsertAsync(database, contact);
        beforeSecondInsert.Release();
        await beforeSecondLock.Reached;
        for (var run = 0; run < 5; run++)
            await RunJobAsync(erasures, Job);
        Assert.True(await ExistsAsync(database, contact));
        beforeSecondLock.Release();

        var code = await issuing.WaitAsync(Patience, Token);
        Assert.IsType<VerifyCodeOutcome.Correct>(await VerifyAsync(requests, contact, code));
        Assert.True(await ExistsAsync(database, contact));
    }

    /// <summary>A run while a request holds the contact's old row: the code it issues is there after, and usable.</summary>
    [Fact]
    public async Task ADR_ARCH_079_AnErasureDuringARequestLeavesItsCode()
    {
        var contact = NewEmail();
        await InsertAsync(database, contact, sentAt: At - Day);
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));

        var code = await module.InUnitOfWorkAsync(async services =>
        {
            var challenge = await HoldAsync(services, contact);
            await RunJobAsync(module, Job);
            var sent = Assert.IsType<IssueCodeOutcome.Sent>(services.GetRequiredService<IssueCodeHandler>().Handle(challenge));
            await FlushAsync(services);
            return sent.Code.Value;
        });

        await RunJobAsync(module, Job);
        Assert.IsType<VerifyCodeOutcome.Correct>(await VerifyAsync(module, contact, code));
    }

    /// <summary>A run while a wrong code is verified on an old row: the failure it counts is there after.</summary>
    [Fact]
    public async Task ADR_ARCH_047_AnErasureDuringAVerificationLeavesTheFailureCounted()
    {
        var contact = NewEmail();
        await InsertAsync(database, contact);
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At));

        await module.InUnitOfWorkAsync(async services =>
        {
            var challenge = await HoldAsync(services, contact);
            await RunJobAsync(module, Job);
            Assert.IsType<VerifyCodeOutcome.Wrong>(services.GetRequiredService<VerifyCodeHandler>().Handle(challenge, WrongCode));
            await FlushAsync(services);
        });

        await RunJobAsync(module, Job);
        Assert.Equal(["1"], await FailuresAsync(database, contact));
    }

    /// <summary>
    /// A run, 24 hours after the code's sending, while the unit of work that uses the code still holds its row: the
    /// use commits, and the row goes with the next run only.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_079_AnErasureDuringAUseLeavesTheCodeUsed()
    {
        var clock = new FakeTimeProvider(At);
        var contact = NewEmail();
        await using var module = SchedulerHarness.Module(database.Identity, clock);
        await using var erasures = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At + Day));
        var code = await IssueAsync(module, contact);

        await module.InUnitOfWorkAsync(async services =>
        {
            var challenge = await HoldAsync(services, contact);
            var correct = Assert.IsType<VerifyCodeOutcome.Correct>(services.GetRequiredService<VerifyCodeHandler>().Handle(challenge, code));
            await RunJobAsync(erasures, Job);
            challenge.Use(correct.VerifiedAt);
            await FlushAsync(services);
        });

        Assert.Equal(["true"], await database.ReadAsSuperuserAsync(
            "select live_used::text from identity.code_challenges where normalized_value = @value", ("value", contact.ToUpperInvariant())));
        Assert.IsType<VerifyCodeOutcome.Expired>(await VerifyAsync(module, contact, code));
        await RunJobAsync(erasures, Job);
        Assert.False(await ExistsAsync(database, contact));
    }

    /// <summary>ADR-ARCH-046 decision 5, "Failures carry over": nine failures survive every run, and the tenth locks the contact.</summary>
    [Fact]
    public async Task ADR_ARCH_047_NoErasureResetsTheFailureCount()
    {
        var clock = new FakeTimeProvider(At);
        var contact = NewEmail();
        await using var module = SchedulerHarness.Module(database.Identity, clock);
        await IssueAsync(module, contact);
        for (var failure = 1; failure < CodeChallenge.FailuresPerLock; failure++)
            await VerifyAsync(module, contact, WrongCode);

        clock.Advance(TimeSpan.FromDays(100));
        await RunJobAsync(module, Job);

        Assert.IsType<VerifyCodeOutcome.Locked>(await VerifyAsync(module, contact, WrongCode));
    }
}
