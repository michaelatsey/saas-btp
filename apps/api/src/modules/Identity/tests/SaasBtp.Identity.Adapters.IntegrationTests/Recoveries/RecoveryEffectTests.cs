using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Adapters.IntegrationTests.Notices;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Adapters.IntegrationTests.SignIn;
using SaasBtp.Identity.Adapters.Notices;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Factors;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Contacts.ChangeContact;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.WithCode;
using SaasBtp.Testing;
using static SaasBtp.Identity.Adapters.IntegrationTests.Notices.NoticeBench;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Recoveries;

/// <summary>
/// A self-service recovery's effect (#282; TSK-6, BP002-R13 to BP002-R15; contract.md §5; ADR-ARCH-054 decision 3,
/// ADR-ARCH-056 decision 1, ADR-ARCH-057 decision 5): the scheduler's registered job on the migrated database, as
/// <c>saasbtp_identity</c>, on a test clock, the providers on a stub.
/// </summary>
[Collection(NoticesTables.Name)]
public sealed class RecoveryEffectTests(IdentityDatabase database)
{
    private readonly Contact P1 = NewPhone();

    private readonly Contact P2 = NewPhone();

    private readonly Contact P3 = NewPhone();

    private readonly Contact E1 = NewAddress();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// BP002-AC-36, the effect: a second before 7 days nothing changes; at 7 days, at the next run, the account holds E1
    /// and P3 and no longer P1, P1 and E1 are told, and P3 is not (BP002-R15).
    /// </summary>
    [Fact]
    public async Task BP002_AC_36_AtSevenDaysTheLostPhoneIsRemovedAndTheNewOneAdded()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], P3, E1);
        var before = await bench.RowsOfAsync(account);

        bench.Clock.Advance(Recovery.Delay - TimeSpan.FromSeconds(1));
        await bench.RunAsync();
        Assert.Equal(before, await bench.RowsOfAsync(account));
        Assert.Empty(bench.Notices.NoticeRequests);

        bench.Clock.Advance(TimeSpan.FromSeconds(1));
        await bench.RunAsync();

        Assert.Equal(Sorted(E1, P3), await bench.Notices.HeldAsync(account));
        Assert.Equal(["took_effect|true"], await bench.OutcomesAsync(account));
        Assert.Equal(Told("recovery_took_effect", P1, E1), await bench.ToldAsync(account));
        Assert.Equal(Sorted(P1, E1), Recipients(bench));
        var sms = Assert.Single(bench.Notices.Stub.Sms);
        Assert.Contains("a pris effet", sms.Body, StringComparison.Ordinal);
        Assert.Equal(["$system"], await database.ReadAsSuperuserAsync("select updated_by from identity.accounts where id = @id", ("id", account.Value)));
    }

    /// <summary>BP002-AC-38, the effect: P1, removed, can then create an account of its own by signing in.</summary>
    [Fact]
    public async Task BP002_AC_38_TheRecycledNumberCanThenCreateItsOwnAccount()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], null, E1);

        await bench.RunWhenDueAsync();

        Assert.Equal(Sorted(E1), await bench.Notices.HeldAsync(account));
        await using var server = await SignInServer.StartAsync(database);
        await server.SignInAsync(P1.Value, CreationAnswer.Confirm);
        var holder = Assert.Single(await database.ReadAsSuperuserAsync(
            "select account_id::text from identity.contacts where normalized_value = @value", ("value", P1.NormalizedValue)));
        Assert.NotEqual(account.Value.ToString("D"), holder);
    }

    [Fact]
    public async Task BP002_AC_39_AChangedNumberIsReplaced()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], P2, E1);

        await bench.RunWhenDueAsync();

        Assert.Equal(Sorted(E1, P2), await bench.Notices.HeldAsync(account));
    }

    [Fact]
    public async Task BP002_AC_48_WithTwoPhonesTheLostOneIsRemovedAndTheOtherStays()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, P2);
        await bench.AskAsync(account, [P1], null, P2);

        await bench.RunWhenDueAsync();

        Assert.Equal(Sorted(P2), await bench.Notices.HeldAsync(account));
        Assert.Equal(Told("recovery_took_effect", P1, P2), await bench.ToldAsync(account));
    }

    /// <summary>
    /// BP002-AC-49, BP002-R14: P2's account, without a profile, ends with everything it held, a pending recovery of its
    /// own and that recovery's notices included; its other contact is free; its sessions are revoked; each contact it
    /// held is told, and P2 passes to the recovered account.
    /// </summary>
    [Fact]
    public async Task BP002_AC_49_TheEmptyAccountOfTheNewNumberEndsAndItsContactPasses()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        var (other, e2) = (await bench.Notices.SeedAccountAsync(P2, P3), P3);
        await bench.RegisterFactorAsync(other);
        var session = await bench.SessionAsync(other, P2);
        await bench.AskAsync(account, [P1], P2, E1);
        bench.Clock.Advance(TimeSpan.FromHours(1));
        var othersRecovery = await bench.AskAsync(other, [e2], null, P2, removesFactor: true);

        // Due an hour before the other account's own.
        await bench.RunWhenDueAsync(ahead: TimeSpan.FromMinutes(-30));

        Assert.Equal(Sorted(E1, P2), await bench.Notices.HeldAsync(account));
        Assert.Empty(await database.ReadAsSuperuserAsync(
            """
            select 'account' from identity.accounts where id = @id
            union all select 'contact' from identity.contacts where account_id = @id
            union all select 'factor' from identity.factors where account_id = @id
            union all select 'recovery' from identity.recoveries where account_id = @id
            """,
            ("id", other.Value)));
        Assert.Empty(await database.ReadAsSuperuserAsync(
            "select account_id::text from identity.contacts where normalized_value = @value", ("value", e2.NormalizedValue)));
        Assert.Equal(("revoked", "revoked"), await bench.StatusAsync(session));
        Assert.Equal(Told("account_ended", P2, e2), await bench.ToldAsync(other));
        Assert.Equal([MaskedContact.Of(P2).Value], await database.ReadAsSuperuserAsync(
            "select distinct content ->> 'contact' from identity.notices where account_id = @id and kind = 'account_ended'", ("id", other.Value)));
        Assert.Equal(["true"], await database.ReadAsSuperuserAsync(
            "select bool_and(recovery_ended_at is not null)::text from identity.notices where recovery_id = @id", ("id", othersRecovery.Value)));
        Assert.Equal(Told("recovery_took_effect", P1, E1), await bench.ToldAsync(account));
        Assert.Empty(bench.Errors);
    }

    /// <summary>INV-ACCESS-10: the contact passed is held by one account only, the recovered one, at every commit.</summary>
    [Fact]
    public async Task INV_ACCESS_10_TheContactPassedBelongsToOneAccount()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.Notices.SeedAccountAsync(P2);
        await bench.AskAsync(account, [P1], P2, E1);

        await bench.RunWhenDueAsync();

        Assert.Equal([account.Value.ToString("D")], await database.ReadAsSuperuserAsync(
            "select account_id::text from identity.contacts where normalized_value = @value", ("value", P2.NormalizedValue)));
    }

    /// <summary>
    /// INV-ACCESS-01: the account keeps its identifier, so its profile; the session that asked the recovery goes on, as a
    /// later one with a kept contact does; one signed in with the removed contact ends (BP002-R10).
    /// </summary>
    [Fact]
    public async Task INV_ACCESS_01_TheRecoveredAccountKeepsItsSubAndTheSessionsOfItsKeptContacts()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.ProfileAsync(account);
        var requester = await bench.SessionAsync(account, E1);
        await bench.AskAsync(account, [P1], P3, E1, requester.Authorization);
        var (kept, removed) = (await bench.SessionAsync(account, E1), await bench.SessionAsync(account, P1));

        await bench.RunWhenDueAsync();

        Assert.Equal([account.Value.ToString("D")], await database.ReadAsSuperuserAsync(
            "select distinct account_id::text from identity.contacts where normalized_value in (@e1, @p3)",
            ("e1", E1.NormalizedValue), ("p3", P3.NormalizedValue)));
        Assert.Equal(["1"], await database.ReadAsSuperuserAsync("select count(*)::text from access.profiles where user_id = @id", ("id", account.Value)));
        Assert.Equal(("valid", "valid"), await bench.StatusAsync(requester));
        Assert.Equal(("valid", "valid"), await bench.StatusAsync(kept));
        Assert.Equal(("revoked", "revoked"), await bench.StatusAsync(removed));
    }

    /// <summary>
    /// BP002-AC-50, ADR-ARCH-054 decision 3: an account created with P2 during the delay that founds a company, and asks
    /// a recovery of its own, is seen at the effect: the recovery does not take effect, the person is told, their
    /// account is as it was, and no row of the other account changes, its recovery's unsent notices included.
    /// </summary>
    [Fact]
    public async Task BP002_AC_50_AContactTakenByACompanyDuringTheDelayLeavesBothAccountsUnchanged()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.StoppedBeforeAsync(E1);
        await bench.AskAsync(account, [P1], P2, E1);
        bench.Clock.Advance(TimeSpan.FromDays(3));
        var other = await bench.Notices.SeedAccountAsync(P2, P3);
        await bench.ProfileAsync(other);
        await bench.SessionAsync(other, P2);
        await bench.AskAsync(other, [P3], null, P2);

        // One send of every notice has failed: the other account's stop link exists, and its notice is still to send.
        bench.Clock.Advance(TimeSpan.FromMinutes(1));
        bench.Notices.FailEverySend();
        await RunJobAsync(bench.Notices.Module, nameof(NoticeRetries));
        bench.Notices.Answer((_, _) => null);
        var failed = bench.Notices.NoticeRequests.Count;
        Assert.Equal(["1"], await database.ReadAsSuperuserAsync(
            "select count(*)::text from identity.notice_stop_secrets s join identity.notices n on n.id = s.notice_id where n.account_id = @id", ("id", other.Value)));
        var (mine, theirs, wait) = (await bench.MeansOfAsync(account), await bench.RowsOfAsync(other), await bench.WaitAsync(E1));

        bench.Clock.Advance(TimeSpan.FromDays(4));
        await bench.RunAsync();

        Assert.Equal(["did_not_take_effect|true"], await bench.OutcomesAsync(account));
        Assert.Equal(mine, await bench.MeansOfAsync(account));
        Assert.Equal(theirs, await bench.RowsOfAsync(other));
        Assert.Equal(wait, await bench.WaitAsync(E1));
        Assert.Equal(Told("recovery_did_not_take_effect", P1, E1), await bench.ToldAsync(account));
        Assert.Equal(Sorted(P1, E1), Recipients(bench, failed));

        await RunJobAsync(bench.Notices.Module, nameof(NoticeRetries));
        Assert.Equal(Sorted(P1, E1, P2, P3), Recipients(bench, failed));
        Assert.Contains("/stop#", bench.Notices.Stub.Sms.Last(sms => sms.To == P3.Value).Body, StringComparison.Ordinal);
    }

    /// <summary>It takes effect at most once: two runs at once, then another, change and tell nothing more.</summary>
    [Fact]
    public async Task ContractSection5_ARecoveryTakesEffectOnce()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], P3, E1);
        bench.Clock.Advance(Recovery.Delay);

        await Task.WhenAll(bench.RunAsync(), bench.RunAsync());
        var after = await bench.RowsOfAsync(account);
        bench.Clock.Advance(TimeSpan.FromMinutes(1));
        await bench.RunAsync();

        Assert.Equal(after, await bench.RowsOfAsync(account));
        Assert.Equal(Told("recovery_took_effect", P1, E1), await bench.ToldAsync(account));
        Assert.Equal(2, bench.Notices.NoticeRequests.Count);
        Assert.Empty(bench.Errors);
    }

    /// <summary>
    /// ADR-ARCH-054 decisions 3 and 5: the effect waits for the exclusive lock on the key the API's units of work share,
    /// computed here in SQL from the account's identifier. Held past 30 s, it writes nothing and leaves the recovery to
    /// the next run, while another due recovery of the run takes effect.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_054_Decision3_ALockHeldThirtySecondsLeavesTheRecoveryToTheNextRun()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        var other = await bench.Notices.SeedAccountAsync(P2);
        await bench.AskAsync(account, [P1], P2, E1);
        var (p4, e4) = (NewPhone(), NewAddress());
        var later = await bench.Notices.SeedAccountAsync(p4, e4);
        bench.Clock.Advance(TimeSpan.FromSeconds(1));
        await bench.AskAsync(later, [p4], null, e4);
        bench.Clock.Advance(Recovery.Delay);
        List<string> before = [.. await bench.RowsOfAsync(account), .. await bench.RowsOfAsync(other)];

        await using (var api = await Held.BeginAsync(database.Superuser))
        {
            await api.ExecuteAsync(SharedLock, ("id", other.Value));
            var started = TimeProvider.System.GetTimestamp();
            await bench.RunAsync(TimeSpan.FromMinutes(2));
            Assert.InRange(TimeProvider.System.GetElapsedTime(started), TimeSpan.FromSeconds(29), TimeSpan.FromSeconds(60));
        }

        Assert.Equal(before, [.. await bench.RowsOfAsync(account), .. await bench.RowsOfAsync(other)]);
        Assert.Equal(["took_effect|true"], await bench.OutcomesAsync(later));

        await bench.RunAsync();
        Assert.Equal(Sorted(E1, P2), await bench.Notices.HeldAsync(account));
    }

    /// <summary>ADR-ARCH-054 decision 4, first case: a profile written under the shared lock before the effect is seen by it.</summary>
    [Fact]
    public async Task ADR_ARCH_054_Decision4_AProfileCommittedWhileTheEffectWaitsIsSeen()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        var other = await bench.Notices.SeedAccountAsync(P2);
        await bench.AskAsync(account, [P1], P2, E1);
        bench.Clock.Advance(Recovery.Delay);

        Task run;
        await using (var founding = await Held.BeginAsync(database.Superuser))
        {
            await founding.ExecuteAsync(SharedLock, ("id", other.Value));
            await founding.ExecuteAsync(InsertProfile, ("id", Guid.CreateVersion7()), ("user", other.Value));
            run = bench.RunAsync();
            await bench.WaitingOnALockAsync("advisory");
            await founding.CommitAsync();
        }

        await run;
        Assert.Equal(["did_not_take_effect|true"], await bench.OutcomesAsync(account));
        Assert.Equal(Sorted(P2), await bench.Notices.HeldAsync(other));
    }

    /// <summary>ADR-ARCH-056 decisions 1 and 5: three stops counted, their wait elapsed, are forgotten by the effect.</summary>
    [Fact]
    public async Task ADR_ARCH_056_Decision1_TheRequestingContactsWaitIsNoneAfterAnEffect()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.StoppedBeforeAsync(E1);
        await bench.AskAsync(account, [P1], null, E1);
        Assert.StartsWith("3|", Assert.Single(await bench.WaitAsync(E1)), StringComparison.Ordinal);

        await bench.RunWhenDueAsync();

        Assert.Equal(["0|-|-"], await bench.WaitAsync(E1));
        Assert.Null(await bench.Notices.Module.InUnitOfWorkAsync(services => services.GetRequiredService<IRecoveryRepository>()
            .HoldSelfServiceWaitAsync(E1.NormalizedValue, bench.Clock.GetUtcNow(), Token)));
    }

    /// <summary>The request's notices, unsent until then, are ended by the effect and never sent; the recovery reads as no longer pending.</summary>
    [Fact]
    public async Task ADR_ARCH_066_Decision5_TheRecoverysNoticesAreEndedAndNotRetried()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        var recovery = await bench.AskAsync(account, [P1], P3, E1);
        bench.Clock.Advance(Recovery.Delay);

        // A whole run of the scheduler: the effect comes before the retries.
        await SchedulerOf(bench.Notices.Module).RunOnceAsync(Token);
        bench.Clock.Advance(TimeSpan.FromHours(2));
        await RunJobAsync(bench.Notices.Module, nameof(NoticeRetries));

        Assert.Equal(Sorted(P1, E1), Recipients(bench));
        Assert.DoesNotContain(bench.Notices.Stub.Sms, sms => sms.Body!.Contains("/stop#", StringComparison.Ordinal));
        Assert.Equal(["2|2"], await database.ReadAsSuperuserAsync(
            "select count(*)::text || '|' || count(recovery_ended_at)::text from identity.notices where recovery_id = @id", ("id", recovery.Value)));
        Assert.Null(await bench.Notices.Module.InUnitOfWorkAsync(services =>
            services.GetRequiredService<IRecoveryRepository>().PendingAsync(account, Token)));
    }

    /// <summary>ADR-ARCH-048 decisions 1 and 6: the factor removed, no proof of it serves, of any session.</summary>
    [Fact]
    public async Task ADR_ARCH_048_Decision6_NoProofOfARemovedFactorServes()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.RegisterFactorAsync(account);
        await bench.AskAsync(account, [], null, E1, removesFactor: true);
        bench.Clock.Advance(Recovery.Delay);
        Guid[] sessions = [Guid.CreateVersion7(), Guid.CreateVersion7()];
        foreach (var session in sessions)
            await bench.ProofAsync(account, session, P3);
        Assert.True(await ServesAsync(sessions[0]));

        await bench.RunAsync();

        Assert.Equal(["0"], await database.ReadAsSuperuserAsync("select count(*)::text from identity.factors where account_id = @id", ("id", account.Value)));
        foreach (var session in sessions)
            Assert.False(await ServesAsync(session));
        Assert.Equal(Sorted(P1, E1), await bench.Notices.HeldAsync(account));
        Assert.Equal(Told("recovery_took_effect", P1, E1), await bench.ToldAsync(account));

        async Task<bool> ServesAsync(Guid session)
        {
            var proofs = await bench.Notices.Module.InUnitOfWorkAsync(services =>
                services.GetRequiredService<IFactorStore>().ProofsAsync(account, session, FactorOperation.AddContact, Token));
            return proofs.Any(proof => proof.Serves(session, FactorOperation.AddContact, P3, bench.Clock.GetUtcNow()));
        }
    }

    /// <summary>
    /// Two due recoveries name two contacts of one account without a profile: the first effect ends that account, which
    /// frees the second's contact, and both take effect in the same run (contract.md §5).
    /// </summary>
    [Fact]
    public async Task ContractSection5_AnEffectThatFreesAnothersContactDefersNothing()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var (p4, e4) = (NewPhone(), NewAddress());
        var (first, second) = (await bench.Notices.SeedAccountAsync(P1, E1), await bench.Notices.SeedAccountAsync(p4, e4));
        await bench.Notices.SeedAccountAsync(P2, P3);
        await bench.AskAsync(first, [P1], P2, E1);
        bench.Clock.Advance(TimeSpan.FromSeconds(1));
        await bench.AskAsync(second, [p4], P3, e4);

        await bench.RunWhenDueAsync();

        Assert.Equal(Sorted(E1, P2), await bench.Notices.HeldAsync(first));
        Assert.Equal(Sorted(e4, P3), await bench.Notices.HeldAsync(second));
    }

    /// <summary>
    /// The order of the locks: an effect that waits for the first of the two accounts' rows, (e), in ascending identifier,
    /// holds the requesting contact's wait, (c), and the notices of both recoveries, (d), and not yet the second row.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision5_TheWaitAndTheNoticesAreHeldBeforeTheAccountsInAscendingOrder()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var (account, other) = (await bench.Notices.SeedAccountAsync(P1, E1), await bench.Notices.SeedAccountAsync(P2, P3));
        await bench.AskAsync(account, [P1], P2, E1);
        bench.Clock.Advance(TimeSpan.FromHours(1));
        await bench.AskAsync(other, [P3], null, P2);
        bench.Clock.Advance(Recovery.Delay - TimeSpan.FromMinutes(30));
        var rows = await IdsAsync("select id::text from identity.accounts where id in (@a, @b) order by id", ("a", account.Value), ("b", other.Value));
        var notices = await IdsAsync("select id::text from identity.notices where recovery_id is not null");
        var wait = await IdsAsync("select id::text from identity.recovery_waits where normalized_value = @v", ("v", E1.NormalizedValue));
        Assert.Equal((2, 4, 1), (rows.Count, notices.Count, wait.Count));

        Task run;
        await using (var held = await Held.BeginAsync(database.Superuser))
        {
            await held.ExecuteAsync("select id from identity.accounts where id = @id for update", ("id", rows[0]));
            run = bench.RunAsync();
            await bench.WaitingOnALockAsync("transactionid");

            Assert.Empty(await Rows.LockableAsync(database, "recovery_waits", "update", wait));
            Assert.Empty(await Rows.LockableAsync(database, "notices", "update", notices));
            Assert.Equal([rows[1]], await Rows.LockableAsync(database, "accounts", "update", rows));
        }

        await run;
        Assert.Equal(Sorted(E1, P2), await bench.Notices.HeldAsync(account));

        async Task<List<Guid>> IdsAsync(string sql, params (string Name, object? Value)[] parameters) =>
            [.. (await database.ReadAsSuperuserAsync(sql, parameters)).Select(Guid.Parse)];
    }

    /// <summary>
    /// An account takes the new contact after the effect looked its holder up, before it holds its rows: decided on the
    /// second reading, the effect starts again in the same run and ends that account, without a profile (BP002-R14).
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision5_AHolderThatAppearsMeanwhileIsSeenByTheSecondReading()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.StoppedBeforeAsync(E1);
        await bench.AskAsync(account, [P1], P2, E1);
        bench.Clock.Advance(Recovery.Delay);

        Task run;
        AccountId other;
        await using (var held = await Held.BeginAsync(database.Superuser))
        {
            await held.ExecuteAsync("select id from identity.recovery_waits where normalized_value = @v for update", ("v", E1.NormalizedValue));
            run = bench.RunAsync();
            await bench.WaitingOnALockAsync("transactionid");
            other = await bench.Notices.SeedAccountAsync(P2);
        }

        await run;
        Assert.Equal(Sorted(E1, P2), await bench.Notices.HeldAsync(account));
        Assert.Equal(Told("account_ended", P2), await bench.ToldAsync(other));
        Assert.Equal(Told("recovery_took_effect", P1, E1), await bench.ToldAsync(account));
    }

    /// <summary>
    /// An account takes the new contact after the second reading: the effect meets the contacts' unique key, nothing of
    /// it is committed, its notices included, the run's other recovery takes effect, and the next run settles this one.
    /// </summary>
    [Fact]
    public async Task INV_ACCESS_10_AnEffectThatMeetsTheUniqueKeyWritesNothingAndIsTakenByTheNextRun()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], P2, E1);
        var session = await bench.SessionAsync(account, P1);
        var (p4, e4) = (NewPhone(), NewAddress());
        var later = await bench.Notices.SeedAccountAsync(p4, e4);
        bench.Clock.Advance(TimeSpan.FromSeconds(1));
        await bench.AskAsync(later, [p4], null, e4);
        bench.Clock.Advance(Recovery.Delay);
        var before = await bench.RowsOfAsync(account);

        Task run;
        await using (var held = await Held.BeginAsync(database.Superuser))
        {
            await held.ExecuteAsync("select id from identity.tokens where id = @id for update", ("id", session.Token));
            run = bench.RunAsync();
            await bench.WaitingOnALockAsync("transactionid");
            await bench.Notices.SeedAccountAsync(P2);
        }

        await run;
        Assert.Equal(before, await bench.RowsOfAsync(account));
        Assert.Equal(["took_effect|true"], await bench.OutcomesAsync(later));

        await bench.RunAsync();
        Assert.Equal(Sorted(E1, P2), await bench.Notices.HeldAsync(account));
        Assert.Equal(("revoked", "revoked"), await bench.StatusAsync(session));
    }

    /// <summary>
    /// The effect races a signed-in addition of the same contact (#276): it passes P2 while the addition waits for its
    /// account's row, or for its session's once it has decided. Either way the addition is answered 409's outcome, its
    /// code not used, its account unchanged, and the effect's account holds P2.
    /// </summary>
    [Theory]
    [InlineData("accounts")]
    [InlineData("authorizations")]
    public async Task INV_ACCESS_10_AnAdditionRacingTheEffectIsToldTheContactBelongsToAnother(string heldTable)
    {
        var caller = new NamedCaller();
        await using var bench = await EffectBench.StartAsync(database, services => services.AddSingleton<ICaller>(caller));
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], P2, E1);
        bench.Clock.Advance(Recovery.Delay);
        var adding = await bench.Notices.SeedAccountAsync(P3);
        var session = await bench.SessionAsync(adding, P3);
        caller.Person = new SignedInPerson(adding, session.Authorization);
        var code = await bench.SendCodeAsync(P2);
        var before = await bench.RowsOfAsync(adding);

        Task<AddContactOutcome?> addition;
        await using (var held = await Held.BeginAsync(database.Superuser))
        {
            await held.ExecuteAsync(
                $"select id from identity.{heldTable} where id = @id for update",
                ("id", heldTable == "accounts" ? adding.Value : session.Authorization));
            addition = AddAsync();
            await bench.WaitingOnALockAsync("transactionid");
            await bench.RunAsync();
            Assert.Equal(Sorted(E1, P2), await bench.Notices.HeldAsync(account));
        }

        Assert.IsType<AddContactOutcome.BelongsToAnother>(await addition.WaitAsync(Patience, Token));
        Assert.Equal(before, await bench.RowsOfAsync(adding));
        Assert.Equal(Sorted(E1, P2), await bench.Notices.HeldAsync(account));
        Assert.Equal(["false"], await SignInRows.CodeUsedAsync(database, P2.Value));

        async Task<AddContactOutcome?> AddAsync()
        {
            await using var scope = bench.Notices.Module.Scope();
            return await scope.ServiceProvider.GetRequiredService<AddContactHandler>().AddAsync(P2.Value, code, Token, Token);
        }
    }

    /// <summary>
    /// The effect races a change whose new contact is the one it passes (#277, #482): it passes P2 while the change waits
    /// for its account's row, or for its session's once it has decided. Either way the change is answered 409's outcome,
    /// as the addition, neither code used, its account unchanged, and the effect's account holds P2 (contract.md §3.2).
    /// </summary>
    [Theory]
    [InlineData("accounts")]
    [InlineData("authorizations")]
    public async Task INV_ACCESS_10_AChangeRacingTheEffectIsToldTheContactBelongsToAnother(string heldTable)
    {
        var caller = new NamedCaller();
        await using var bench = await EffectBench.StartAsync(database, services => services.AddSingleton<ICaller>(caller));
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], P2, E1);
        bench.Clock.Advance(Recovery.Delay);
        var changing = await bench.Notices.SeedAccountAsync(P3);
        var session = await bench.SessionAsync(changing, P3);
        caller.Person = new SignedInPerson(changing, session.Authorization);
        var (former, added) = (await bench.SendCodeAsync(P3), await bench.SendCodeAsync(P2));
        var before = await bench.RowsOfAsync(changing);

        Task<ChangeContactOutcome?> change;
        await using (var held = await Held.BeginAsync(database.Superuser))
        {
            await held.ExecuteAsync(
                $"select id from identity.{heldTable} where id = @id for update",
                ("id", heldTable == "accounts" ? changing.Value : session.Authorization));
            change = ChangeAsync();
            await bench.WaitingOnALockAsync("transactionid");
            await bench.RunAsync();
            Assert.Equal(Sorted(E1, P2), await bench.Notices.HeldAsync(account));
        }

        Assert.IsType<ChangeContactOutcome.BelongsToAnother>(await change.WaitAsync(Patience, Token));
        Assert.Equal(before, await bench.RowsOfAsync(changing));
        Assert.Equal(Sorted(E1, P2), await bench.Notices.HeldAsync(account));
        Assert.Equal(["false"], await SignInRows.CodeUsedAsync(database, P2.Value));
        Assert.Equal(["false"], await SignInRows.CodeUsedAsync(database, P3.Value));

        async Task<ChangeContactOutcome?> ChangeAsync()
        {
            await using var scope = bench.Notices.Module.Scope();
            return await scope.ServiceProvider.GetRequiredService<ChangeContactHandler>()
                .ChangeAsync(P3.Value, former, P2.Value, added, Token, Token);
        }
    }

    /// <summary>
    /// The effect races a sign-in with the contact it passes (#482), over the authorization request: it passes P2 before
    /// the account the sign-in creates is written, or, P2 held by an account without a profile, ends that account before
    /// the sign-in holds its row. Either way the person is signed in to the account that now holds P2, the code used, the
    /// failures counted before it forgotten, and nothing of a creation is left (contract.md §3.1).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task INV_ACCESS_10_ASignInRacingTheEffectSignsInToTheAccountThatNowHoldsTheContact(bool held)
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        if (held)
            await bench.Notices.SeedAccountAsync(P2);
        await bench.AskAsync(account, [P1], P2, E1);
        bench.Clock.Advance(Recovery.Delay);
        var gate = new StatementGate();
        await using var server = await SignInServer.StartAsync(database, gate.AddTo);
        var code = await server.SendCodeAsync(P2.Value);
        for (var i = 0; i < 2; i++)
            Assert.Equal(nameof(SignInWithCodeOutcome.Wrong), (await server.AuthorizeAsync(P2.Value, Other(code))).Body);
        Assert.Equal(["2"], await FailuresAsync());
        var pause = gate.PauseBefore(text => held
            ? text.Contains("from identity.accounts", StringComparison.Ordinal) && text.Contains("for share", StringComparison.Ordinal)
            : text.Contains("INSERT INTO identity.accounts", StringComparison.Ordinal));

        var signingIn = server.AuthorizeAsync(P2.Value, code, held ? CreationAnswer.None : CreationAnswer.Confirm);
        await pause.Reached;
        await bench.RunAsync();
        Assert.Equal(Sorted(E1, P2), await bench.Notices.HeldAsync(account));
        var accounts = await AccountsAsync();
        pause.Release();
        var signedIn = await signingIn;

        Assert.Equal(HttpStatusCode.Redirect, signedIn.Status);
        Assert.NotEmpty(signedIn.Code);
        Assert.Equal(accounts, await AccountsAsync());
        Assert.Equal(Sorted(E1, P2), await bench.Notices.HeldAsync(account));
        var session = Assert.Single(await SignInRows.SessionsAsync(database, P2.Value)).Split('|');
        Assert.Equal((account.Value.ToString("D"), "valid"), (session[1], session[2]));
        Assert.Equal(["true"], await SignInRows.CodeUsedAsync(database, P2.Value));
        Assert.Equal(["0"], await FailuresAsync());

        Task<List<string>> FailuresAsync() => database.ReadAsSuperuserAsync(
            "select consecutive_failures::text from identity.code_challenges where normalized_value = @value", ("value", P2.NormalizedValue));

        Task<List<string>> AccountsAsync() => database.ReadAsSuperuserAsync("select id::text from identity.accounts order by id");
    }

    /// <summary>
    /// The account the sign-in found gave P2 up and goes on, its row locked by the sign-in, when the effect gives P2 to
    /// another account (#482): before the sign-in reads P2 again under that lock, or before it writes the account it
    /// creates. The sign-in lets that row go before it takes the other account's, as no unit of work takes two rows
    /// against their order, and signs the person in to the account that now holds P2 (contract.md §3.1).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task INV_ACCESS_10_ASignInHoldingTheContactsFormerAccountLetsItGoAndSignsInToTheNewOne(bool creating)
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        var former = await bench.Notices.SeedAccountAsync(P2, P3);
        await bench.AskAsync(account, [P1], P2, E1);
        bench.Clock.Advance(Recovery.Delay);
        var gate = new StatementGate();
        await using var server = await SignInServer.StartAsync(database, gate.AddTo);
        var code = await server.SendCodeAsync(P2.Value);
        var (holding, holdingAgain) = (gate.PauseBefore(HoldsAnAccount), gate.PauseBefore(HoldsAnAccount, occurrence: 2));
        var writing = gate.PauseBefore("INSERT INTO identity.accounts");

        var signingIn = server.AuthorizeAsync(P2.Value, code, creating ? CreationAnswer.Confirm : CreationAnswer.None);
        await holding.Reached;
        await IdentityDatabase.ExecuteAsync(
            database.Superuser, "delete from identity.contacts where normalized_value = @value", ("value", P2.NormalizedValue));
        if (!creating)
            await bench.RunAsync();
        holding.Release();
        if (creating)
        {
            await writing.Reached;
            await bench.RunAsync();
            writing.Release();
        }

        // Refused at once if the sign-in still held the row.
        await holdingAgain.Reached;
        await using (var free = await Held.BeginAsync(database.Superuser))
            await free.ExecuteAsync("select id from identity.accounts where id = @id for update nowait", ("id", former.Value));

        holdingAgain.Release();
        var signedIn = await signingIn;

        Assert.Equal(HttpStatusCode.Redirect, signedIn.Status);
        Assert.Equal(Sorted(E1, P2), await bench.Notices.HeldAsync(account));
        Assert.Equal([P3.Value], await bench.Notices.HeldAsync(former));
        var session = Assert.Single(await SignInRows.SessionsAsync(database, P2.Value)).Split('|');
        Assert.Equal((account.Value.ToString("D"), "valid"), (session[1], session[2]));
        Assert.Equal(["true"], await SignInRows.CodeUsedAsync(database, P2.Value));
        Assert.Equal(["2"], await database.ReadAsSuperuserAsync(
            "select count(*)::text from identity.accounts where id = any(@ids)", ("ids", new[] { account.Value, former.Value })));

        static bool HoldsAnAccount(string text) =>
            text.Contains("from identity.accounts", StringComparison.Ordinal) && text.Contains("for share", StringComparison.Ordinal);
    }

    /// <summary>
    /// ADR-ARCH-057 decision 11, a unit of work of the other account first (#289): a sign-in with P2, held by an account
    /// without a profile, has written its session and its code and holds that account's row; the effect that passes P2 waits.
    /// Released, the person is signed in, then the effect ends that account and the session just created with it (BP002-R14,
    /// ADR-ARCH-054 decision 3): no deadlock and no failure.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision11_AnEffectThatWaitsForASignInToTheOtherAccountEndsTheSessionItCreated()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        var other = await bench.Notices.SeedAccountAsync(P2);
        await bench.AskAsync(account, [P1], P2, E1);
        bench.Clock.Advance(Recovery.Delay);
        await using var server = await SignInServer.StartAsync(database);
        var code = await server.SendCodeAsync(P2.Value);
        var (reached, release) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        server.BeforeCommit = async _ =>
        {
            reached.TrySetResult();
            await release.Task.WaitAsync(Patience, Token);
        };

        var signingIn = server.AuthorizeAsync(P2.Value, code);
        await reached.Task.WaitAsync(Patience, Token);
        var effect = bench.RunAsync();
        await bench.WaitingOnALockAsync("transactionid");
        server.BeforeCommit = null;
        release.SetResult();

        var signedIn = await signingIn.WaitAsync(Patience, Token);
        await effect;
        Assert.Equal(HttpStatusCode.Redirect, signedIn.Status);
        Assert.Null(server.Failed);
        Assert.Empty(bench.Errors);
        Assert.Equal(["took_effect|true"], await bench.OutcomesAsync(account));
        Assert.Equal(Sorted(E1, P2), await bench.Notices.HeldAsync(account));
        Assert.Empty(await bench.Notices.HeldAsync(other));
        Assert.Equal(Told("account_ended", P2), await bench.ToldAsync(other));
        var session = Assert.Single(await SignInRows.SessionsAsync(database, P2.Value)).Split('|');
        Assert.Equal((other.Value.ToString("D"), "revoked"), (session[1], session[2]));
        (await server.ExchangeAsync(signedIn.Code, signedIn.Verifier)).AssertRefused("invalid_grant");
    }

    /// <summary>A code that is not <paramref name="code"/>.</summary>
    private static string Other(string code) => (code[0] == '0' ? '1' : '0') + code[1..];

    private const string SharedLock =
        "select pg_advisory_xact_lock_shared(('x' || left(replace(@id::uuid::text, '-', ''), 16))::bit(64)::bigint)";

    internal const string InsertProfile =
        "insert into access.profiles (id, user_id, created_at, created_by, aggregate_version) values (@id, @user, now(), 'recovery-tests', 1)";

    private static List<string> Sorted(params Contact[] contacts) =>
        [.. contacts.Select(contact => contact.NormalizedValue).Order(StringComparer.Ordinal)];

    private static List<string> Told(string kind, params Contact[] contacts) =>
        [.. contacts.Select(contact => $"{kind}|{contact.NormalizedValue}").Order(StringComparer.Ordinal)];

    /// <summary>The normalized recipients of every notice the providers were sent, after the first <paramref name="skipped"/>, in order of value.</summary>
    private static List<string> Recipients(EffectBench bench, int skipped = 0) =>
        [.. bench.Notices.NoticeRequests.Skip(skipped).Select(request => Reader.Read(RecipientOf(request)).Value.NormalizedValue).Order(StringComparer.Ordinal)];

    /// <summary>The caller a test names, in place of the one the module reads from a request.</summary>
    private sealed class NamedCaller : ICaller
    {
        public SignedInPerson? Person { get; set; }

        public SignedInPerson? Current => Person;
    }
}
