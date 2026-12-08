using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Adapters.IntegrationTests.Limits;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Ports;
using static SaasBtp.Identity.Adapters.IntegrationTests.Limits.DailyCountsHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.SignInCodes;

/// <summary>
/// The units of work of a sign-in code request (#395) on PostgreSQL: a recorded code is counted once, at
/// the instant read once the day's count is held; a refusal records and counts nothing; a clock that
/// steps back commits nothing; the (h) statement is the transaction's last; a withdrawal puts the
/// replaced code back, used.
/// </summary>
[Collection(DailyCountsTable.Name)]
public sealed class SignInCodeStoreTests(IdentityDatabase database)
{
    [Fact]
    public async Task ARecordedCodeIsCountedOnceAtTheHeldInstantAndItsHashVerifiesIt()
    {
        await EmptyTableAsync(database);
        var writing = NewEmail();
        await using var module = Module(database.Identity, Clock(), email: 10);

        var recorded = Assert.IsType<CodeRecording.Recorded>(await RecordAsync(module, writing));

        Assert.Equal((1, Today), await CountAsync());
        Assert.Equal([$"{recorded.Hash}|false|0|true"], await ChallengeAsync(writing, At));
        await using var scope = module.Scope();
        Assert.True(scope.ServiceProvider.GetRequiredService<ICodeHasher>().Matches(recorded.Hash, recorded.Code.Value));
    }

    /// <summary>A clock off a whole microsecond does not read as a step back: both instants are truncated alike (N4).</summary>
    [Fact]
    public async Task AClockStandingStillOffAWholeMicrosecondRecords()
    {
        await EmptyTableAsync(database);
        await using var module = Module(database.Identity, new FakeTimeProvider(At.AddTicks(7)), email: 10);

        Assert.IsType<CodeRecording.Recorded>(await RecordAsync(module, NewEmail()));
        Assert.Equal((1, Today), await CountAsync());
    }

    [Fact]
    public async Task AContactRefusalRecordsAndCountsNothingAndAnswersItsEnd()
    {
        await EmptyTableAsync(database);
        var writing = NewEmail();
        var clock = Clock();
        await using var module = Module(database.Identity, clock, email: 10);
        var first = Assert.IsType<CodeRecording.Recorded>(await RecordAsync(module, writing));
        clock.Advance(TimeSpan.FromSeconds(20));

        var refused = Assert.IsType<CodeRecording.ContactRefused>(await RecordAsync(module, writing));

        Assert.Equal(At + CodeChallenge.Interval, refused.RetryAt);
        Assert.Equal((1, Today), await CountAsync());
        Assert.Equal([$"{first.Hash}|false|0|true"], await ChallengeAsync(writing, At));
    }

    /// <summary>A contact refused while the ceiling is reached answers the latest of the two ends: the midnight.</summary>
    [Fact]
    public async Task AContactRefusalAtTheCeilingAnswersTheMidnightAndMarksIt()
    {
        await EmptyTableAsync(database);
        var writing = NewEmail();
        await using var module = Module(database.Identity, Clock(), email: 1);
        Assert.IsType<CodeRecording.Recorded>(await RecordAsync(module, writing));

        var refused = Assert.IsType<CodeRecording.ContactRefused>(await RecordAsync(module, writing));

        Assert.Equal(NextMidnight, refused.RetryAt);
        var row = await RowAsync(database, "email", Today);
        Assert.Equal((1, (DateTimeOffset?)At), (row!.Count, row.FullReachedAt));
    }

    /// <summary>
    /// At the ceiling nothing of the challenge is written: a new contact's row is created empty, and
    /// committed, as no row would answer (ICodeChallengeRepository); the thresholds are marked.
    /// </summary>
    [Fact]
    public async Task AtTheCeilingNoCodeIsRecordedAndTheRefusalLastsUntilMidnight()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "email", Today, 3);
        var writing = NewEmail();
        await using var module = Module(database.Identity, Clock(), email: 3);

        var reached = Assert.IsType<CodeRecording.CeilingReached>(await RecordAsync(module, writing));

        Assert.Equal(NextMidnight, reached.RetryAt);
        Assert.Equal(["-|-|0|-"], await ChallengeAsync(writing, At));
        var row = await RowAsync(database, "email", Today);
        Assert.Equal((3, (DateTimeOffset?)At, (DateTimeOffset?)At), (row!.Count, row.HalfReachedAt, row.FullReachedAt));
    }

    /// <summary>
    /// The clock steps back once the day's count is held, within the day (the recording's guard) or across
    /// midnight (the hold's): nothing is recorded or counted.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AClockSteppingBackOnceTheCountIsHeldCommitsNothing(bool acrossMidnight)
    {
        await EmptyTableAsync(database);
        var writing = NewEmail();
        var start = acrossMidnight ? NextMidnight.AddMilliseconds(1) : At;
        var clock = new SettableClock(start);
        var commands = new Commands(() => clock.Now = start.AddSeconds(-1));
        await using var module = Module(database.Identity, clock, email: 10, configure: commands.AddTo);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => RecordAsync(module, writing));

        Assert.Contains("clock stepped back", refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(await TableAsync(database), row => row.Count > 0);
        Assert.Empty(await ChallengeAsync(writing, start));
    }

    /// <summary>
    /// ADR-ARCH-057 decision 5: the challenge's row is locked before the day's count, and the day's count
    /// is the transaction's last statement, after the challenge's write.
    /// </summary>
    [Fact]
    public async Task TheDaysCountIsTheLastStatementAfterTheChallengesWrite()
    {
        await EmptyTableAsync(database);
        var commands = new Commands(() => { });
        await using var module = Module(database.Identity, Clock(), email: 10, configure: commands.AddTo);

        Assert.IsType<CodeRecording.Recorded>(await RecordAsync(module, NewEmail()));

        var texts = commands.Texts.Where(text => text.Contains("identity.", StringComparison.Ordinal)).ToList();
        var challengeLock = texts.FindIndex(text => text.Contains("code_challenges", StringComparison.Ordinal) && text.Contains("for update", StringComparison.Ordinal));
        var countLock = texts.FindIndex(text => text.Contains("daily_code_counts", StringComparison.Ordinal) && text.Contains("for update", StringComparison.Ordinal));
        var challengeWrite = texts.FindIndex(text => text.TrimStart().StartsWith("UPDATE identity.code_challenges", StringComparison.OrdinalIgnoreCase));
        Assert.True(challengeLock >= 0 && challengeLock < countLock, string.Join("\n---\n", texts));
        Assert.True(countLock < challengeWrite, string.Join("\n---\n", texts));
        Assert.StartsWith("update identity.daily_code_counts", texts[^1].TrimStart(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusalReadsTheLatestEndAndCountsNothing()
    {
        await EmptyTableAsync(database);
        var writing = NewEmail();
        await using var module = Module(database.Identity, Clock(), email: 2);

        Assert.Null(await RefusalAsync(module, writing));
        Assert.IsType<CodeRecording.Recorded>(await RecordAsync(module, writing));
        Assert.Equal(At + CodeChallenge.Interval, await RefusalAsync(module, writing));

        Assert.IsType<CodeRecording.Recorded>(await RecordAsync(module, NewEmail()));
        Assert.Equal(NextMidnight, await RefusalAsync(module, writing));
        Assert.Equal((2, Today), await CountAsync());
    }

    /// <summary>A definite rejection withdraws the unsent code: the code it replaced is live again, used; the count stays.</summary>
    [Fact]
    public async Task AWithdrawalPutsTheReplacedCodeBackUsedAndKeepsTheCount()
    {
        await EmptyTableAsync(database);
        var writing = NewEmail();
        var clock = Clock();
        await using var module = Module(database.Identity, clock, email: 10);
        var first = Assert.IsType<CodeRecording.Recorded>(await RecordAsync(module, writing));
        clock.Advance(CodeChallenge.Interval);
        var second = Assert.IsType<CodeRecording.Recorded>(await RecordAsync(module, writing));

        await WithdrawAsync(module, writing, second.Hash);

        Assert.Equal([$"{first.Hash}|true|0|true"], await ChallengeAsync(writing, At));
        Assert.Equal((2, Today), await CountAsync());
    }

    [Fact]
    public async Task WithdrawingTheOnlyCodeLeavesNoCode()
    {
        await EmptyTableAsync(database);
        var writing = NewEmail();
        await using var module = Module(database.Identity, Clock(), email: 10);
        var only = Assert.IsType<CodeRecording.Recorded>(await RecordAsync(module, writing));

        await WithdrawAsync(module, writing, only.Hash);

        Assert.Equal(["-|-|0|-"], await ChallengeAsync(writing, At));
    }

    private static Task<CodeRecording> RecordAsync(ModuleServices module, string writing) =>
        InScopeAsync(module, (store, contact) => store.RecordAsync(contact, TestContext.Current.CancellationToken), writing);

    private static Task<DateTimeOffset?> RefusalAsync(ModuleServices module, string writing) =>
        InScopeAsync(module, (store, contact) => store.RefusalAsync(contact, TestContext.Current.CancellationToken), writing);

    private static Task<bool> WithdrawAsync(ModuleServices module, string writing, string hash) =>
        InScopeAsync(module, async (store, contact) =>
        {
            await store.WithdrawAsync(contact, hash, TestContext.Current.CancellationToken);
            return true;
        }, writing);

    /// <summary>Calls the store from a request's scope, as the endpoint does; the store opens its own.</summary>
    private static async Task<T> InScopeAsync<T>(ModuleServices module, Func<ISignInCodeStore, Contact, Task<T>> call, string writing)
    {
        await using var scope = module.Scope();
        var services = scope.ServiceProvider;
        var contact = services.GetRequiredService<ContactReader>().Read(writing).Value;
        return await call(services.GetRequiredService<ISignInCodeStore>(), contact);
    }

    private async Task<(int Count, DateOnly Day)> CountAsync()
    {
        var row = Assert.Single(await TableAsync(database), row => row.Route == "email");
        return (row.Count, row.Day);
    }

    /// <summary>The challenge of <paramref name="writing"/>: live hash, used, consecutive failures, and whether it was sent at <paramref name="sentAt"/>.</summary>
    private Task<List<string>> ChallengeAsync(string writing, DateTimeOffset sentAt) =>
        database.ReadAsSuperuserAsync(
            """
            select coalesce(live_hash, '-') || '|' || coalesce(live_used::text, '-') || '|' || consecutive_failures::text
              || '|' || coalesce((live_sent_at = @sent_at)::text, '-')
            from identity.code_challenges where normalized_value = @value
            """,
            ("value", writing.ToUpperInvariant()),
            ("sent_at", sentAt));

    private static string NewEmail() => $"awa.{Guid.NewGuid():N}@example.ci";

    /// <summary>A clock that may be set to an earlier instant, which <see cref="FakeTimeProvider"/> refuses.</summary>
    private sealed class SettableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Every command's text, in order; runs <paramref name="atFirstCountLock"/> just before the first locking select of the day's count.</summary>
    private sealed class Commands(Action atFirstCountLock) : DbCommandInterceptor
    {
        private readonly List<string> _texts = [];
        private int _locks;

        public IReadOnlyList<string> Texts
        {
            get
            {
                lock (_texts)
                    return [.. _texts];
            }
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            if (command.CommandText.Contains("daily_code_counts", StringComparison.Ordinal)
                && command.CommandText.Contains("for update", StringComparison.Ordinal)
                && Interlocked.Increment(ref _locks) == 1)
            {
                atFirstCountLock();
            }

            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        public void AddTo(IServiceCollection services) =>
            services.ConfigureDbContext<IdentityStoreDbContext>(options => options.AddInterceptors(this));

        private void Record(DbCommand command)
        {
            lock (_texts)
                _texts.Add(command.CommandText);
        }
    }
}
