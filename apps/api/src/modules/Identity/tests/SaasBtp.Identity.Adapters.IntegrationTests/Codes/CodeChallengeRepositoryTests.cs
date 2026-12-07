using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Codes.Issue;
using SaasBtp.Identity.Features.Codes.Verify;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Codes;

/// <summary>
/// The code challenges on PostgreSQL migrated by the runner, as <c>saasbtp_identity</c>, through the
/// module as registered (#394): one row per normalized contact, created by an insert that does nothing
/// on conflict and then locked, class (b) of ADR-ARCH-057 decision 5; only the latest code verifies
/// (BP002-AC-15, ADR-ARCH-046 decision 3); a code is stored only as its hash and is in no log
/// (contract.md §6); the failure count and the lock are stored (ADR-ARCH-047 decision 1).
/// </summary>
/// <remarks>
/// Every unit of work flushes through the unit of work's <c>CommitAsync</c> before it
/// returns, as the repository's contract requires: <c>ExecuteAsync</c> commits the transaction without
/// saving. Every test reads only contacts of its own (an address with a random local part), so it runs
/// in parallel with the others.
/// </remarks>
public sealed class CodeChallengeRepositoryTests(IdentityDatabase database)
{
    /// <summary>An instant at whole microseconds, timestamptz's resolution.</summary>
    private static readonly DateTimeOffset At = new DateTimeOffset(2026, 12, 7, 10, 15, 30, TimeSpan.Zero).AddTicks(1_234_560);

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task BP002_AC_15_ASecondCodeVoidsTheFirst()
    {
        var clock = new FakeTimeProvider(At);
        var writing = NewEmail();
        await using var module = ModuleServices.Start(database.Identity, clock: clock);

        var first = Sent(await IssueAsync(module, writing));
        clock.Advance(CodeChallenge.Interval + TimeSpan.FromSeconds(1));
        var second = Sent(await IssueAsync(module, writing));

        // A fresh scope and unit of work: what was committed, not what a scope kept.
        var (firstAnswer, secondAnswer) = await module.InUnitOfWorkAsync(async services =>
        {
            var challenge = await HoldAsync(services, writing);
            var verify = services.GetRequiredService<VerifyCodeHandler>();
            var answers = (verify.Handle(challenge, first.Value), verify.Handle(challenge, second.Value));
            await FlushAsync(services);
            return answers;
        });

        Assert.IsType<VerifyCodeOutcome.Expired>(firstAnswer);
        Assert.IsType<VerifyCodeOutcome.Correct>(secondAnswer);
    }

    /// <summary>
    /// A holds a new contact's challenge and issues a code, keeping its transaction open; B holds the same
    /// contact and is observed waiting on a lock; A commits; B then holds A's row and its code is refused
    /// by the 60-second interval (contract.md §5, "A code requested twice, or at once"). One row; no
    /// deadlock.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_TwoFirstChallengesAtOnceLeaveOneRow()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var writing = NewEmail();
        await using var module = ModuleServices.Start(database.Identity, clock: new FakeTimeProvider(At));
        var issued = new TaskCompletionSource<IssueCodeOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        var a = module.InUnitOfWorkAsync(async services =>
        {
            var outcome = services.GetRequiredService<IssueCodeHandler>().Handle(await HoldAsync(services, writing));
            await FlushAsync(services);
            issued.SetResult(outcome);
            await gate.Task;
        });
        Task<IssueCodeOutcome>? b = null;
        try
        {
            Assert.IsType<IssueCodeOutcome.Sent>(await issued.Task.WaitAsync(Patience, cancellationToken));
            b = module.InUnitOfWorkAsync(async services =>
            {
                backend.SetResult(await BackendAsync(services));
                var outcome = services.GetRequiredService<IssueCodeHandler>().Handle(await HoldAsync(services, writing));
                await FlushAsync(services);
                return outcome;
            });

            await WaitOnLockAsync(await backend.Task.WaitAsync(Patience, cancellationToken));
            gate.SetResult();
            await a;

            var refused = Assert.IsType<IssueCodeOutcome.Interval>(await b);
            Assert.Equal(At + CodeChallenge.Interval, refused.RetryAt);
        }
        finally
        {
            gate.TrySetResult();
            await Task.WhenAll(new Task?[] { a, b }.OfType<Task>()).ContinueWith(static _ => { }, TaskScheduler.Default);
        }

        Assert.Equal(["1"], await ReadAsync("select count(*)::text from identity.code_challenges where normalized_value = @value", writing));
    }

    /// <summary>
    /// Each code is stored as Identity's hash, which verifies it, never as itself: the live code in
    /// <c>live_hash</c>, the code it replaced in <c>replaced_codes</c>; neither is in the row, nor in any
    /// log entry of the module, EF Core's included, at any level, through issuing, replacing and verifying
    /// (ADR-ARCH-046 decision 3, contract.md §6).
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_046_ACodeIsStoredOnlyAsItsHashAndIsInNoLog()
    {
        var logs = new CapturingLoggerProvider();
        var clock = new FakeTimeProvider(At);
        var writing = NewEmail();
        await using var module = ModuleServices.Start(
            database.Identity,
            services => services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs)),
            clock);

        var replaced = Sent(await IssueAsync(module, writing)).Value;
        clock.Advance(CodeChallenge.Interval);
        var live = Sent(await IssueAsync(module, writing)).Value;
        Assert.NotEqual(replaced, live);
        await module.InUnitOfWorkAsync(async services =>
        {
            var verify = services.GetRequiredService<VerifyCodeHandler>();
            var challenge = await HoldAsync(services, writing);
            Assert.IsType<VerifyCodeOutcome.Expired>(verify.Handle(challenge, replaced));
            Assert.IsType<VerifyCodeOutcome.Correct>(verify.Handle(challenge, live));
            await FlushAsync(services);
        });

        var liveHash = Assert.Single(await ReadAsync("select live_hash from identity.code_challenges where normalized_value = @value", writing));
        var replacedHash = Assert.Single(await ReadAsync(
            "select r ->> 'hash' from identity.code_challenges c, jsonb_array_elements(c.replaced_codes) r where c.normalized_value = @value",
            writing));
        var row = Assert.Single(await ReadAsync("select row_to_json(c)::text from identity.code_challenges c where normalized_value = @value", writing));
        var hasher = new PasswordHasher<AccountUser>();
        var user = new AccountUser { CreatedAt = At, CreatedBy = "test" };
        Assert.NotEqual(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(user, liveHash, live));
        Assert.NotEqual(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(user, replacedHash, replaced));
        Assert.Equal(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(user, replacedHash, live));
        Assert.NotEmpty(logs.Entries);
        foreach (var code in new[] { replaced, live })
        {
            Assert.DoesNotContain(code, row, StringComparison.Ordinal);
            Assert.DoesNotContain(logs.Entries, entry => entry.AllText.Contains(code, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// Ten wrong codes, each in a unit of work of its own, are counted in the row and lock the contact
    /// (ADR-ARCH-047 decision 1): each unit of work's change is written back without a save call.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_047_TheFailureCountAndTheLockAreStored()
    {
        var writing = NewEmail();
        await using var module = ModuleServices.Start(database.Identity, clock: new FakeTimeProvider(At));
        await IssueAsync(module, writing);

        for (var attempt = 1; attempt <= CodeChallenge.FailuresPerLock; attempt++)
            await VerifyAsync(module, writing, "00000000");

        Assert.Equal(
            [$"{CodeChallenge.FailuresPerLock}|{(At + CodeChallenge.LockDuration).UtcDateTime:yyyy-MM-dd HH:mm:ss.ffffff}"],
            await ReadAsync(
                "select consecutive_failures || '|' || to_char(locked_until at time zone 'UTC', 'YYYY-MM-DD HH24:MI:SS.US') from identity.code_challenges where normalized_value = @value",
                writing));
        var answer = await VerifyAsync(module, writing, "00000000");
        Assert.Equal(At + CodeChallenge.LockDuration, Assert.IsType<VerifyCodeOutcome.Locked>(answer).RetryAt);
    }

    /// <summary>
    /// Every field reads back as the challenge held it, replaced codes oldest first, and the row's
    /// MicroKit version is 1 once created, bumped once by each committed change, and left by a unit of
    /// work that changes nothing (sql.md, Optimistic concurrency).
    /// </summary>
    [Fact]
    public async Task TheChallengeRoundTripsAndItsVersionIsBumpedOnEachChange()
    {
        var clock = new FakeTimeProvider(At);
        var writing = NewEmail();
        await using var module = ModuleServices.Start(database.Identity, clock: clock);

        await module.InUnitOfWorkAsync(async services =>
        {
            await HoldAsync(services, writing);
            await FlushAsync(services);
        });
        Assert.Equal(["1"], await VersionAsync(writing));

        Sent(await IssueAsync(module, writing));
        clock.Advance(CodeChallenge.Interval);
        Sent(await IssueAsync(module, writing));
        clock.Advance(CodeChallenge.Interval);
        var live = Sent(await IssueAsync(module, writing));
        await VerifyAsync(module, writing, "00000000");
        Assert.Equal(["5"], await VersionAsync(writing));

        var stored = await module.InUnitOfWorkAsync(async services =>
        {
            var challenge = await HoldAsync(services, writing);
            await FlushAsync(services);
            return challenge;
        });
        Assert.Equal(["5"], await VersionAsync(writing));
        Assert.Equal(1, stored.ConsecutiveFailures);
        Assert.Null(stored.LockedUntil);
        Assert.Equal(At + 2 * CodeChallenge.Interval, stored.Live!.SentAt);
        Assert.False(stored.Live.Used);
        Assert.Equal([At, At + CodeChallenge.Interval], stored.Replaced.Select(replaced => replaced.SentAt));

        await module.InUnitOfWorkAsync(async services =>
        {
            var challenge = await HoldAsync(services, writing);
            var verified = Assert.IsType<VerifyCodeOutcome.Correct>(services.GetRequiredService<VerifyCodeHandler>().Handle(challenge, live.Value));
            challenge.Use(verified.VerifiedAt);
            await FlushAsync(services);
        });
        Assert.Equal(["6"], await VersionAsync(writing));
        Assert.Equal(["true|0"], await ReadAsync("select live_used || '|' || consecutive_failures from identity.code_challenges where normalized_value = @value", writing));
    }

    /// <summary>
    /// Within one unit of work, challenges are held in ascending byte-wise order of the normalized value
    /// (ADR-ARCH-057 decision 5 (b)): a lower value after a higher one is refused, and the same value
    /// gives the same instance.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_ChallengesAreHeldInAscendingNormalizedValue()
    {
        var (lower, higher) = TwoOrderedEmails();
        await using var module = ModuleServices.Start(database.Identity, clock: new FakeTimeProvider(At));

        await module.InUnitOfWorkAsync(async services =>
        {
            var held = await HoldAsync(services, higher);
            Assert.Same(held, await HoldAsync(services, higher.ToUpperInvariant()));
            await Assert.ThrowsAsync<InvalidOperationException>(() => HoldAsync(services, lower));
        });
    }

    /// <summary>
    /// After the unit of work discards its changes, which clears the tracker, a hold of the same contact
    /// in the same transaction reads the row again, and what is then counted on it is stored: a cached
    /// challenge whose record is no longer tracked would be written by nothing.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_047_AHoldAfterDiscardedChangesIsStored()
    {
        var writing = NewEmail();
        await using var module = ModuleServices.Start(database.Identity, clock: new FakeTimeProvider(At));
        await IssueAsync(module, writing);

        var (first, second) = await module.InUnitOfWorkAsync(async services =>
        {
            var discarded = await HoldAsync(services, writing);
            services.GetRequiredService<VerifyCodeHandler>().Handle(discarded, "00000000");
            services.GetRequiredService<ITransactionalUnitOfWork>().DiscardChanges();
            var held = await HoldAsync(services, writing);
            services.GetRequiredService<VerifyCodeHandler>().Handle(held, "00000000");
            await FlushAsync(services);
            return (discarded, held);
        });

        Assert.NotSame(first, second);
        Assert.Equal(["1"], await ReadAsync("select consecutive_failures::text from identity.code_challenges where normalized_value = @value", writing));
    }

    /// <summary>
    /// The order is the byte-wise order of the values in UTF-8, collate "C"'s, not the order of their
    /// UTF-16 code units: a value with a character above U+FFFF (U+20000) sorts after one with U+FF71, though its
    /// surrogate sorts before it in UTF-16.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_TheOrderIsTheByteOrderOfCollateC()
    {
        var local = Guid.NewGuid().ToString("N");
        var lower = $"{local}\uFF71@example.ci";
        var higher = $"{local}\U00020000@example.ci";
        Assert.True(string.CompareOrdinal(higher, lower) < 0); // the UTF-16 order this test departs from
        await using var module = ModuleServices.Start(database.Identity, clock: new FakeTimeProvider(At));
        var sorted = await database.ReadAsSuperuserAsync(
            "select v from unnest(@values::text[]) v order by v collate \"C\"",
            ("values", new[] { higher.ToUpperInvariant(), lower.ToUpperInvariant() }));
        Assert.Equal([lower.ToUpperInvariant(), higher.ToUpperInvariant()], sorted);

        await module.InUnitOfWorkAsync(async services =>
        {
            var reader = services.GetRequiredService<ContactReader>();
            var repository = services.GetRequiredService<ICodeChallengeRepository>();
            var cancellationToken = TestContext.Current.CancellationToken;
            if (!reader.Read(lower).IsSuccess || !reader.Read(higher).IsSuccess)
                Assert.Fail("The contact reader refuses one of the two addresses.");
            await repository.HoldAsync(reader.Read(lower).Value, cancellationToken);
            await repository.HoldAsync(reader.Read(higher).Value, cancellationToken);
            await FlushAsync(services);
        });
    }

    /// <summary>
    /// Outside a unit of work the repository is refused before any statement, also in a scope that held
    /// the contact in an earlier unit of work.
    /// </summary>
    [Fact]
    public async Task TheRepositoryIsRefusedOutsideAUnitOfWork()
    {
        var writing = NewEmail();
        await using var module = ModuleServices.Start(database.Identity, clock: new FakeTimeProvider(At));
        await using var scope = module.Scope();
        var services = scope.ServiceProvider;

        await Assert.ThrowsAsync<InvalidOperationException>(() => HoldAsync(services, writing));
        await InScopeAsync(services, async () =>
        {
            await HoldAsync(services, writing);
            await FlushAsync(services);
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => HoldAsync(services, writing));
    }

    /// <summary>
    /// What the repository holds belongs to one transaction, not to its scope (both reviewers' obligation
    /// on the plan): in a second unit of work of the same scope, the hold waits on the lock another scope
    /// holds, reads what that scope committed, and its own commit succeeds.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_ALaterUnitOfWorkOfTheScopeLocksAndReadsTheRowAgain()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var writing = NewEmail();
        await using var module = ModuleServices.Start(database.Identity, clock: new FakeTimeProvider(At));
        await IssueAsync(module, writing);
        await using var scope = module.Scope();
        var services = scope.ServiceProvider;
        await InScopeAsync(services, async () =>
        {
            services.GetRequiredService<VerifyCodeHandler>().Handle(await HoldAsync(services, writing), "00000000");
            await FlushAsync(services);
        });

        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var other = module.InUnitOfWorkAsync(async others =>
        {
            others.GetRequiredService<VerifyCodeHandler>().Handle(await HoldAsync(others, writing), "00000000");
            await FlushAsync(others);
            held.SetResult();
            await gate.Task;
        });
        Task<int>? second = null;
        try
        {
            await held.Task.WaitAsync(Patience, cancellationToken);
            second = InScopeAsync(services, async () =>
            {
                backend.SetResult(await BackendAsync(services));
                var challenge = await HoldAsync(services, writing);
                var read = challenge.ConsecutiveFailures;
                services.GetRequiredService<VerifyCodeHandler>().Handle(challenge, "00000000");
                await FlushAsync(services);
                return read;
            });

            await WaitOnLockAsync(await backend.Task.WaitAsync(Patience, cancellationToken));
            gate.SetResult();
            await other;
            Assert.Equal(2, await second);
        }
        finally
        {
            gate.TrySetResult();
            await Task.WhenAll(new Task?[] { other, second }.OfType<Task>()).ContinueWith(static _ => { }, TaskScheduler.Default);
        }

        Assert.Equal(["3"], await ReadAsync("select consecutive_failures::text from identity.code_challenges where normalized_value = @value", writing));
    }

    /// <summary>A later unit of work of the scope may hold a lower value first: the order is per transaction.</summary>
    [Fact]
    public async Task ADR_ARCH_057_TheOrderIsCheckedWithinOneUnitOfWorkOnly()
    {
        var (lower, higher) = TwoOrderedEmails();
        await using var module = ModuleServices.Start(database.Identity, clock: new FakeTimeProvider(At));
        await using var scope = module.Scope();
        var services = scope.ServiceProvider;

        await InScopeAsync(services, async () =>
        {
            await HoldAsync(services, higher);
            await FlushAsync(services);
        });
        await InScopeAsync(services, async () =>
        {
            await HoldAsync(services, lower);
            await FlushAsync(services);
        });

        Assert.Equal(["1"], await ReadAsync("select count(*)::text from identity.code_challenges where normalized_value = @value", lower));
    }

    /// <summary>
    /// A unit of work that counted a wrong code, flushed, then threw is rolled back; the next unit of work
    /// of the same scope reads the stored count, counts its own wrong code, and a new scope reads it back.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_047_AfterARollbackTheScopeCountsFromTheStoredRow()
    {
        var writing = NewEmail();
        await using var module = ModuleServices.Start(database.Identity, clock: new FakeTimeProvider(At));
        await IssueAsync(module, writing);
        await VerifyAsync(module, writing, "00000000");
        await using var scope = module.Scope();
        var services = scope.ServiceProvider;

        await Assert.ThrowsAsync<RolledBack>(() => InScopeAsync(services, async () =>
        {
            services.GetRequiredService<VerifyCodeHandler>().Handle(await HoldAsync(services, writing), "00000000");
            await FlushAsync(services);
            throw new RolledBack();
        }));
        var read = await InScopeAsync(services, async () =>
        {
            var challenge = await HoldAsync(services, writing);
            var stored = challenge.ConsecutiveFailures;
            services.GetRequiredService<VerifyCodeHandler>().Handle(challenge, "00000000");
            await FlushAsync(services);
            return stored;
        });

        Assert.Equal(1, read);
        Assert.Equal(["2"], await ReadAsync("select consecutive_failures::text from identity.code_challenges where normalized_value = @value", writing));
    }

    private static SignInCode Sent(IssueCodeOutcome outcome) => Assert.IsType<IssueCodeOutcome.Sent>(outcome).Code;

    private static Task<IssueCodeOutcome> IssueAsync(ModuleServices module, string writing) =>
        module.InUnitOfWorkAsync(async services =>
        {
            var outcome = services.GetRequiredService<IssueCodeHandler>().Handle(await HoldAsync(services, writing));
            await FlushAsync(services);
            return outcome;
        });

    private static Task<VerifyCodeOutcome> VerifyAsync(ModuleServices module, string writing, string entered) =>
        module.InUnitOfWorkAsync(async services =>
        {
            var outcome = services.GetRequiredService<VerifyCodeHandler>().Handle(await HoldAsync(services, writing), entered);
            await FlushAsync(services);
            return outcome;
        });

    private static async Task<CodeChallenge> HoldAsync(IServiceProvider services, string writing)
    {
        var contact = services.GetRequiredService<ContactReader>().Read(writing).Value;
        return await services.GetRequiredService<ICodeChallengeRepository>().HoldAsync(contact, TestContext.Current.CancellationToken);
    }

    private static async Task FlushAsync(IServiceProvider services) =>
        await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(TestContext.Current.CancellationToken);

    /// <summary>Runs <paramref name="operation"/> in one unit of work of <paramref name="services"/>' own scope.</summary>
    private static Task<T> InScopeAsync<T>(IServiceProvider services, Func<Task<T>> operation) =>
        services.GetRequiredService<ITransactionalUnitOfWork>().ExecuteAsync(
            static (run, _) => run(), operation, TestContext.Current.CancellationToken);

    private static Task<bool> InScopeAsync(IServiceProvider services, Func<Task> operation) =>
        InScopeAsync(services, async () =>
        {
            await operation();
            return true;
        });

    private static async Task<int> BackendAsync(IServiceProvider services) =>
        (await services.GetRequiredService<IUnitOfWorkSqlQuery<IdentityStoreDbContext>>().SqlQueryAsync<int>(
            $"select pg_backend_pid() as \"Value\"", TestContext.Current.CancellationToken)).Single();

    private async Task WaitOnLockAsync(int pid)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Patience);
        while (await database.ReadAsSuperuserAsync(
                   "select coalesce(wait_event_type, '') from pg_stat_activity where pid = @pid", ("pid", pid)) is not ["Lock"])
            await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
    }

    /// <summary>Reads <paramref name="sql"/> for the normalized value of <paramref name="writing"/>, an e-mail address.</summary>
    private Task<List<string>> ReadAsync(string sql, string writing) =>
        database.ReadAsSuperuserAsync(sql, ("value", writing.ToUpperInvariant()));

    private Task<List<string>> VersionAsync(string writing) =>
        ReadAsync("select aggregate_version::text from identity.code_challenges where normalized_value = @value", writing);

    private static string NewEmail() => $"awa.{Guid.NewGuid():N}@example.ci";

    /// <summary>Two addresses whose normalized values sort, byte-wise, in this order.</summary>
    private static (string Lower, string Higher) TwoOrderedEmails()
    {
        var local = Guid.NewGuid().ToString("N");
        return ($"a.{local}@example.ci", $"b.{local}@example.ci");
    }

    private sealed class RolledBack : Exception;
}
