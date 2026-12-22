using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Adapters.IntegrationTests.Notices;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.Recoveries.Cancel;
using SaasBtp.Identity.Features.Recoveries.Request;
using SaasBtp.Identity.Features.SignIn.StopRecovery;
using static SaasBtp.Identity.Adapters.IntegrationTests.Notices.NoticeBench;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Recoveries;

/// <summary>
/// A recovery's stop at sign-in and its cancel (#283; TSK-7; contract.md §5; ADR-ARCH-049 decision 6, ADR-ARCH-057 decisions
/// 5 and 11) against each other end of the recovery, on the migrated database as <c>saasbtp_identity</c>: their handlers as
/// the module registers them, the scheduler's own effect and notice jobs, on a test clock, the providers on a stub. Each
/// race is ordered by locks a test holds.
/// </summary>
[Collection(NoticesTables.Name)]
public sealed class RecoveryEndingTests(IdentityDatabase database)
{
    private readonly Contact P1 = NewPhone();

    private readonly Contact P2 = NewPhone();

    private readonly Contact E1 = NewAddress();

    private readonly Contact E2 = NewAddress();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>An effect that holds the locks first takes effect; the stop, or the cancel, that waited on it is told so and changes nothing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADR_ARCH_049_Decision6_AnEndingThatWaitedOnTheEffectIsToldItTookEffect(bool stopping)
    {
        await using var run = await RunAsync(stopping);
        await run.Bench.AskAsync(run.Account, [P1], P2, E1);
        run.Bench.Clock.Advance(Recovery.Delay);
        await run.PrepareAsync(P1, E2);

        Task effect;
        Task<string> ending;
        await using (var held = await HoldingAccountAsync(run.Account))
        {
            effect = run.Bench.RunAsync();
            await run.Bench.WaitingOnALockAsync("transactionid");
            ending = run.EndAsync();
            await run.Bench.WaitingOnALockAsync("transactionid", 2);
        }

        await effect;
        Assert.Equal("AlreadyTookEffect", await ending.WaitAsync(Patience, Token));
        Assert.Equal(["took_effect|true"], await run.Bench.OutcomesAsync(run.Account));
        Assert.Equal(Told("recovery_took_effect", P1, E1, E2), await run.Bench.ToldAsync(run.Account));
        Assert.Equal(["0|-|-"], await run.Bench.WaitAsync(E1));
        if (stopping)
            Assert.Equal(["false"], await UsedAsync(P1));
    }

    /// <summary>A stop, or a cancel, that holds the locks first ends the recovery; the effect that waited on it does nothing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADR_ARCH_049_Decision6_AnEffectThatWaitedOnTheEndingDoesNothing(bool stopping)
    {
        await using var run = await RunAsync(stopping);
        await run.Bench.AskAsync(run.Account, [P1], P2, E1);
        run.Bench.Clock.Advance(Recovery.Delay);
        await run.PrepareAsync(P1, E2);

        Task effect;
        Task<string> ending;
        await using (var held = await HoldingAccountAsync(run.Account))
        {
            ending = run.EndAsync();
            await run.Bench.WaitingOnALockAsync("transactionid");
            effect = run.Bench.RunAsync();
            await run.Bench.WaitingOnALockAsync("transactionid", 2);
        }

        Assert.Equal(run.Success, await ending.WaitAsync(Patience, Token));
        await effect;
        Assert.Equal([run.Token + "|true"], await run.Bench.OutcomesAsync(run.Account));
        Assert.Equal(Sorted(P1, E1, E2), await run.Bench.Notices.HeldAsync(run.Account));
        Assert.Equal(Told("recovery_" + run.Token, P1, E1, E2), await run.Bench.ToldAsync(run.Account));
        Assert.StartsWith("1|", Assert.Single(await run.Bench.WaitAsync(E1)), StringComparison.Ordinal);
        Assert.Empty(run.Bench.Errors);
    }

    /// <summary>The order of the locks: an ending that waits for the account's row, (e), holds the code (b), the wait (c) and the notices (d).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADR_ARCH_057_Decision5_TheCodeTheWaitAndTheNoticesAreHeldBeforeTheAccount(bool stopping)
    {
        await using var run = await RunAsync(stopping);
        await run.Bench.AskAsync(run.Account, [P1], null, E1);
        await run.PrepareAsync(P1, E1);
        var notices = await IdsAsync("select id::text from identity.notices where account_id = @id", ("id", run.Account.Value));
        var wait = await IdsAsync("select id::text from identity.recovery_waits where normalized_value = @v", ("v", E1.NormalizedValue));
        var code = await IdsAsync("select id::text from identity.code_challenges where normalized_value = @v", ("v", P1.NormalizedValue));
        Assert.Equal((3, 1, stopping ? 1 : 0), (notices.Count, wait.Count, code.Count));

        Task<string> ending;
        await using (var held = await HoldingAccountAsync(run.Account))
        {
            ending = run.EndAsync();
            await run.Bench.WaitingOnALockAsync("transactionid");

            Assert.Empty(await Rows.LockableAsync(database, "recovery_waits", "update", wait));
            Assert.Empty(await Rows.LockableAsync(database, "notices", "update", notices));
            if (stopping)
                Assert.Empty(await Rows.LockableAsync(database, "code_challenges", "update", code));
        }

        Assert.Equal(run.Success, await ending.WaitAsync(Patience, Token));
    }

    /// <summary>
    /// The recovery read before the locks is ended and another asked, through another contact, while the ending waits for the
    /// first one's wait: the other is not ended, its notices go on and its wait is untouched, since none of its rows is held.
    /// Asked again, the same ending takes its locks and ends it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADR_ARCH_057_Decision5_ARecoveryThatReplacedTheOneReadIsNotEnded(bool stopping)
    {
        await using var run = await RunAsync(stopping);
        var first = await run.Bench.AskAsync(run.Account, [P1], null, E1);
        await run.PrepareAsync(P1, E1);

        Task<string> ending;
        RecoveryId second;
        await using (var held = await Held.BeginAsync(database.Superuser))
        {
            await held.ExecuteAsync("select id from identity.recovery_waits where normalized_value = @v for update", ("v", E1.NormalizedValue));
            ending = run.EndAsync();
            await run.Bench.WaitingOnALockAsync("transactionid");
            await IdentityDatabase.ExecuteAsync(
                database.Superuser,
                "update identity.recoveries set outcome = 'stopped', ended_at = @now where id = @id",
                ("now", run.Bench.Clock.GetUtcNow()), ("id", first.Value));
            second = await run.Bench.AskAsync(run.Account, [P1], null, E2);
        }

        Assert.Equal(run.Nothing, await ending.WaitAsync(Patience, Token));
        Assert.Equal(["false"], await NoticesEndedAsync(second));
        Assert.Equal(["0|-|-"], await run.Bench.WaitAsync(E2));
        Assert.Equal(["0|-|-"], await run.Bench.WaitAsync(E1));
        Assert.Empty(await run.Bench.ToldAsync(run.Account));

        Assert.Equal(run.Success, await run.EndAsync());
        Assert.Equal(["true"], await NoticesEndedAsync(second));
        Assert.StartsWith("1|", Assert.Single(await run.Bench.WaitAsync(E2)), StringComparison.Ordinal);
    }

    /// <summary>
    /// No recovery is pending when the cancel reads, and one is when it holds the account's row: it is as one asked after the
    /// cancel, so there is nothing to cancel and the recovery, its notices and its wait stay as asked.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision5_ARecoveryAskedWhileTheCancelWaitsIsNotCancelled()
    {
        await using var run = await RunAsync(stopping: false);
        await run.PrepareAsync(P1, E1);

        Task<RecoveryId> asking;
        Task<string> cancelling;
        await using (var held = await HoldingAccountAsync(run.Account))
        {
            asking = run.Bench.AskAsync(run.Account, [P1], null, E1);
            await run.Bench.WaitingOnALockAsync("transactionid");
            // Behind the request in the row's queue, so it holds the row after the request has committed.
            cancelling = run.EndAsync();
            await run.Bench.WaitingOnALockAsync("tuple");
        }

        var asked = await asking.WaitAsync(Patience, Token);
        Assert.Equal("NothingToCancel", await cancelling.WaitAsync(Patience, Token));
        Assert.Equal(["pending|false"], await run.Bench.OutcomesAsync(run.Account));
        Assert.Equal(["false"], await NoticesEndedAsync(asked));
        Assert.Equal(["0|-|-"], await run.Bench.WaitAsync(E1));
    }

    /// <summary>
    /// ADR-ARCH-057 decision 11: a stop and a new recovery request through the requesting contact at once: the request waits
    /// for the stop's hold of their wait, then both commit, with no deadlock.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision11_AStopAndANewRequestThroughTheSameContactDoNotDeadlock()
    {
        await using var run = await RunAsync(stopping: true);
        await run.Bench.AskAsync(run.Account, [P1], null, E1);
        await run.PrepareAsync(P1, E1);

        Task<string> stopping;
        Task<RecoveryId> asking;
        await using (var held = await HoldingAccountAsync(run.Account))
        {
            stopping = run.EndAsync();
            await run.Bench.WaitingOnALockAsync("transactionid");
            asking = run.Bench.AskAsync(run.Account, [P1], null, E1);
            await run.Bench.WaitingOnALockAsync("transactionid", 2);
        }

        Assert.Equal(run.Success, await stopping.WaitAsync(Patience, Token));
        var second = await asking.WaitAsync(Patience, Token);
        Assert.Equal(["pending|false", "stopped|true"], (await run.Bench.OutcomesAsync(run.Account)).Order(StringComparer.Ordinal));
        Assert.Equal(["false"], await NoticesEndedAsync(second));
    }

    /// <summary>
    /// ADR-ARCH-057 decision 11, both sides as delivered (#289): a recovery request signed in with E1 that read no pending
    /// recovery, then one asked through E1 meanwhile, then its stop, which holds E1's wait (c) and waits for the account's
    /// row (e). The request waits on E1's wait, not on the account's row. Released, the stop stops the recovery, and the
    /// request is refused for the hour that stop gives E1 (ADR-ARCH-056 decision 1): no deadlock, no second recovery.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision11_ADeliveredRequestThatWaitsForAStopIsRefusedItsHour()
    {
        var caller = new NamedCaller();
        var gate = new StatementGate();
        await using var bench = await EffectBench.StartAsync(database, services =>
        {
            services.AddSingleton<ICaller>(caller);
            gate.AddTo(services);
        });
        await using var run = new Run(bench, caller, await bench.Notices.SeedAccountAsync(P1, E1, E2), stopping: true);
        caller.Current = new SignedInPerson(run.Account, (await bench.SessionAsync(run.Account, E1)).Authorization);

        // Past its first check, which reads no pending recovery, and holding nothing yet.
        var reading = gate.PauseBefore("-- saasbtp: read the contact a session was signed in with");
        var request = RequestAsync();
        await reading.Reached;
        await bench.AskAsync(run.Account, [P1], null, E1);
        await run.PrepareAsync(P1, E1);

        Task<string> stopping;
        await using (var held = await HoldingAccountAsync(run.Account))
        {
            stopping = run.EndAsync();
            await bench.WaitingOnALockAsync("transactionid");
            reading.Release();

            // A second session waiting on the account's row would wait on its tuple.
            await bench.WaitingOnALockAsync("transactionid", 2);
        }

        Assert.Equal(run.Success, await stopping.WaitAsync(Patience, Token));
        Assert.Equal(
            bench.Clock.GetUtcNow().AddHours(1),
            Assert.IsType<RequestRecoveryOutcome.Locked>(await request.WaitAsync(Patience, Token)).RetryAt);
        Assert.Equal(["stopped|true"], await bench.OutcomesAsync(run.Account));
        Assert.Empty(gate.Failed);
        Assert.Empty(bench.Errors);

        async Task<RequestRecoveryOutcome?> RequestAsync()
        {
            await using var scope = bench.Notices.Module.Scope();
            return await scope.ServiceProvider.GetRequiredService<RequestRecoveryHandler>()
                .RequestAsync([P1.Value], addsContact: false, null, null, Token, Token);
        }
    }

    /// <summary>
    /// The notices of a recovery not sent yet are never sent once it is stopped or cancelled, while those of another, still
    /// pending, are: the scheduler's retries send the second's only. The ending's own notices were sent after its commit.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AfterAStopOrACancelNoNoticeOfTheRecoveryIsSentAgain(bool stopping)
    {
        await using var run = await RunAsync(stopping);
        await run.Bench.AskAsync(run.Account, [P1], null, E1);
        var (p3, e3) = (NewPhone(), NewAddress());
        await run.Bench.AskAsync(await run.Bench.Notices.SeedAccountAsync(p3, e3), [p3], null, e3);
        await run.PrepareAsync(P1, E1);

        Assert.Equal(run.Success, await run.EndAsync());
        Assert.Equal(Sorted(P1, E1, E2), Recipients());

        run.Bench.Clock.Advance(TimeSpan.FromHours(1));
        await run.Bench.RetryNoticesAsync();

        Assert.Equal(Sorted(P1, E1, E2, p3, e3), Recipients());

        List<string> Recipients() =>
            [.. run.Bench.Notices.Accepted.Select(sent => sent.To.ToUpperInvariant()).Order(StringComparer.Ordinal)];
    }

    /// <summary>An account holding P1, E1 and E2, and the ending the test names.</summary>
    private async Task<Run> RunAsync(bool stopping)
    {
        var caller = new NamedCaller();
        var bench = await EffectBench.StartAsync(database, services => services.AddSingleton<ICaller>(caller));
        return new Run(bench, caller, await bench.Notices.SeedAccountAsync(P1, E1, E2), stopping);
    }

    private async Task<Held> HoldingAccountAsync(AccountId account)
    {
        var held = await Held.BeginAsync(database.Superuser);
        await held.ExecuteAsync("select id from identity.accounts where id = @id for update", ("id", account.Value));
        return held;
    }

    private Task<List<string>> UsedAsync(Contact contact) =>
        database.ReadAsSuperuserAsync("select live_used::text from identity.code_challenges where normalized_value = @v", ("v", contact.NormalizedValue));

    private Task<List<string>> NoticesEndedAsync(RecoveryId recovery) =>
        database.ReadAsSuperuserAsync(
            "select distinct (recovery_ended_at is not null)::text from identity.notices where recovery_id = @id", ("id", recovery.Value));

    private async Task<List<Guid>> IdsAsync(string sql, params (string Name, object? Value)[] parameters) =>
        [.. (await database.ReadAsSuperuserAsync(sql, parameters)).Select(Guid.Parse)];

    private static List<string> Sorted(params Contact[] contacts) =>
        [.. contacts.Select(contact => contact.NormalizedValue).Order(StringComparer.Ordinal)];

    private static List<string> Told(string kind, params Contact[] contacts) =>
        [.. contacts.Select(contact => kind + "|" + contact.NormalizedValue).Order(StringComparer.Ordinal)];

    /// <summary>One ending, the stop at sign-in or the cancel, with what it needs prepared before the locks a test holds.</summary>
    private sealed class Run(EffectBench bench, NamedCaller caller, AccountId account, bool stopping) : IAsyncDisposable
    {
        private string? _contact;

        private string? _code;

        public EffectBench Bench => bench;

        public AccountId Account => account;

        /// <summary>The outcome of the ending when it ends the recovery.</summary>
        public string Success => stopping ? nameof(StopRecoveryOutcome.Stopped) : nameof(CancelRecoveryOutcome.Cancelled);

        /// <summary>Its outcome when no recovery is pending.</summary>
        public string Nothing => stopping ? nameof(StopRecoveryOutcome.NothingToStop) : nameof(CancelRecoveryOutcome.NothingToCancel);

        /// <summary>The stored outcome of a recovery it ends.</summary>
        public string Token => stopping ? "stopped" : "cancelled";

        /// <summary>Sends a code to <paramref name="suspended"/> for the stop, or signs in with <paramref name="kept"/> for the cancel.</summary>
        public async Task PrepareAsync(Contact suspended, Contact kept)
        {
            if (stopping)
                (_contact, _code) = (suspended.Value, await bench.SendCodeAsync(suspended));
            else
                caller.Current = new SignedInPerson(account, (await bench.SessionAsync(account, kept)).Authorization);
        }

        /// <summary>Runs the ending in a scope of its own, and returns its outcome's class.</summary>
        public async Task<string> EndAsync()
        {
            await using var scope = bench.Notices.Module.Scope();
            var token = TestContext.Current.CancellationToken;
            object? outcome = stopping
                ? await scope.ServiceProvider.GetRequiredService<StopRecoveryHandler>().StopAsync(_contact, _code, token, token)
                : await scope.ServiceProvider.GetRequiredService<CancelRecoveryHandler>().CancelAsync(token, token);
            return Assert.IsAssignableFrom<object>(outcome).GetType().Name;
        }

        public ValueTask DisposeAsync() => bench.DisposeAsync();
    }

    /// <summary>The caller a test names, in place of the one the module reads from a request.</summary>
    private sealed class NamedCaller : ICaller
    {
        public SignedInPerson? Current { get; set; }
    }
}
