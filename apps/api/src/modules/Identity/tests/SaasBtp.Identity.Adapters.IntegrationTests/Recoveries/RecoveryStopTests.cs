using System.Text.RegularExpressions;
using MicroKit.Persistence.Abstractions;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Adapters.IntegrationTests.Notices;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Adapters.Notices;
using SaasBtp.Identity.Adapters.Persistence.Notices;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Factors;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Factor.Change;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.StopPage;
using SaasBtp.Testing;
using static SaasBtp.Identity.Adapters.IntegrationTests.Notices.NoticeBench;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Recoveries;

/// <summary>
/// The stop of a pending recovery from its notice (#284; TSK-7, BP002-R11; contract.md §3.3; ADR-ARCH-049 decisions 3, 4
/// and 6, ADR-ARCH-056 decision 1, ADR-ARCH-057 decision 11, ADR-ARCH-080): the stop page's handlers on the migrated
/// database, as <c>saasbtp_identity</c>, on a test clock, the providers on a stub.
/// </summary>
[Collection(NoticesTables.Name)]
public sealed partial class RecoveryStopTests(IdentityDatabase database)
{
    private readonly Contact P1 = NewPhone();

    private readonly Contact E1 = NewAddress();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// BP002-AC-40: someone who receives P1's codes stops the recovery that removes P1: the account's means are unchanged
    /// and both contacts are told. Asked again, refused for an hour then accepted, the carrier having blocked the SIM
    /// card: a stop code is sent and never entered, and the effect takes place after the delay.
    /// </summary>
    [Fact]
    public async Task BP002_AC_40_AStoppedRecoveryAskedAgainTakesEffectOnceNoCodeIsEntered()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], null, E1);
        var before = await bench.MeansOfAsync(account);

        await StopWithCodeAsync(bench, await SecretAsync(bench, P1), P1);

        Assert.Equal(["stopped|true"], await bench.OutcomesAsync(account));
        Assert.Equal(before, await bench.MeansOfAsync(account));
        Assert.Equal(Told(P1, E1), await bench.ToldAsync(account));
        Assert.Equal(bench.Clock.GetUtcNow().AddHours(1), await RefusedUntilAsync(bench, E1));

        bench.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Null(await RefusedUntilAsync(bench, E1));
        await bench.AskAsync(account, [P1], null, E1);
        Assert.IsType<StopPageAnswer.CodeSent>(await RequestAsync(bench, await SecretAsync(bench, P1)));

        await bench.RunWhenDueAsync();
        Assert.Equal([E1.NormalizedValue], await bench.Notices.HeldAsync(account));
        Assert.Equal(["stopped|false", "took_effect|true"], (await bench.OutcomesAsync(account)).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// BP002-AC-41: whoever holds P1 asks to remove E1; Awa stops it with a code sent to E1, and again when the same
    /// request is made again, the requester's wait growing from 1 to 2 hours. E1 has none: she then recovers P1 through it.
    /// </summary>
    [Fact]
    public async Task BP002_AC_41_TheSameRequestIsStoppedAgainAndTheRequestersWaitGrows()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);

        foreach (var hours in new[] { 1, 2 })
        {
            await bench.AskAsync(account, [E1], null, P1);
            await StopWithCodeAsync(bench, await SecretAsync(bench, E1), E1);
            Assert.Equal(bench.Clock.GetUtcNow().AddHours(hours), await RefusedUntilAsync(bench, P1));
            bench.Clock.Advance(TimeSpan.FromHours(hours));
            Assert.Null(await RefusedUntilAsync(bench, P1));
        }

        Assert.Null(await RefusedUntilAsync(bench, E1));
        await bench.AskAsync(account, [P1], null, E1);
        await bench.RunWhenDueAsync();
        Assert.Equal([E1.NormalizedValue], await bench.Notices.HeldAsync(account));
    }

    /// <summary>BP002-AC-42: the thief's stop, then the same recovery asked again once the wait has passed: nobody stops it.</summary>
    [Fact]
    public async Task BP002_AC_42_OnceTheSimIsBlockedTheSecondRequestTakesEffect()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], null, E1);
        await StopWithCodeAsync(bench, await SecretAsync(bench, P1), P1);
        bench.Clock.Advance(TimeSpan.FromHours(1));

        // A stopped recovery never takes effect, however late the job runs.
        await bench.RunWhenDueAsync();
        Assert.Equal(Sorted(P1, E1), await bench.Notices.HeldAsync(account));

        await bench.AskAsync(account, [P1], null, E1);
        await bench.RunWhenDueAsync();
        Assert.Equal([E1.NormalizedValue], await bench.Notices.HeldAsync(account));
    }

    /// <summary>ADR-ARCH-066 decision 5: once stopped, no notice of the recovery is sent again; only those of the stop are.</summary>
    [Fact]
    public async Task ADR_ARCH_066_Decision5_OnceStoppedNoNoticeOfTheRecoveryIsRetried()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], null, E1);
        await StopWithCodeAsync(bench, await SecretAsync(bench, P1), P1);
        Assert.Equal(3, bench.Notices.NoticeRequests.Count);

        for (var day = 0; day < 8; day++)
        {
            bench.Clock.Advance(TimeSpan.FromDays(1));
            await RunJobAsync(bench.Notices.Module, nameof(NoticeRetries));
        }

        Assert.Equal(3, bench.Notices.NoticeRequests.Count);
        Assert.Equal(["true", "true"], await database.ReadAsSuperuserAsync(
            "select (recovery_ended_at is not null)::text from identity.notices where account_id = @id and recovery_id is not null", ("id", account.Value)));
    }

    /// <summary>
    /// BP002-R15: each contact the account holds is told once, the contact suspended by the recovery included; a wrong code
    /// and a stop of a recovery already stopped tell nobody.
    /// </summary>
    [Fact]
    public async Task BP002_R15_EveryContactIsToldOfTheStopOnceAndOfNothingElse()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], null, E1);
        var secret = await SecretAsync(bench, P1);
        await RequestAsync(bench, secret);
        var code = CodeTo(bench, P1);

        Assert.IsType<StopPageAnswer.WrongCode>(await StopAsync(bench, secret, Other(code)));
        Assert.Empty(await bench.ToldAsync(account));
        Assert.IsType<StopPageAnswer.Stopped>(await StopAsync(bench, secret, code));
        Assert.IsType<StopPageAnswer.NothingToStop>(await StopAsync(bench, secret, code));

        Assert.Equal(Told(P1, E1), await bench.ToldAsync(account));
        Assert.Contains("a été stoppée", bench.Notices.Stub.Sms[^1].Body, StringComparison.Ordinal);
    }

    /// <summary>
    /// ADR-ARCH-066 decision 4, as ADR-ARCH-080 reads it: a stop code's SMS counts in the day's notices once accepted, on
    /// the acceptance's own UTC day; an e-mail and a refused SMS do not. The refused code is withdrawn: another is sent at once.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_066_Decision4_AnAcceptedSmsCountsOnItsDayAndNoOtherSendDoes()
    {
        await using var bench = await EffectBench.StartAsync(database);
        bench.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 5, 23, 59, 59, TimeSpan.Zero));
        var kept = NewPhone();
        var account = await bench.Notices.SeedAccountAsync(P1, E1, kept);
        await bench.AskAsync(account, [P1, E1], null, kept);
        var (phone, address) = (await SecretAsync(bench, P1), await SecretAsync(bench, E1));

        bench.Notices.Answer((_, _) => new StubAnswer(400, """{"code":21211,"message":"not valid","status":400}"""));
        Assert.IsType<StopPageAnswer.CodeNotSent>(await RequestAsync(bench, phone));
        Assert.IsType<StopPageAnswer.ExpiredCode>(await StopAsync(bench, phone, CodeTo(bench, P1)));
        Assert.Empty(await bench.Notices.DayCountsAsync());

        bench.Notices.Answer((_, _) => null);
        Assert.IsType<StopPageAnswer.CodeSent>(await RequestAsync(bench, address));
        Assert.Empty(await bench.Notices.DayCountsAsync());

        // Accepted after midnight, for a request made before it.
        bench.Notices.Answer((_, _) =>
        {
            bench.Clock.Advance(TimeSpan.FromSeconds(2));
            return null;
        });
        Assert.IsType<StopPageAnswer.CodeSent>(await RequestAsync(bench, phone));
        Assert.Equal((new DateOnly(2026, 12, 6), 1), Count(Assert.Single(await bench.Notices.DayCountsAsync())));
        Assert.Equal(["email", "sms"], (await bench.Notices.SendsAsync()).Select(send => send.Channel).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Twilio did not process a request it answered 429 (#489): the stop code is withdrawn and not counted, and another,
    /// which stops the recovery, is sent at once.
    /// </summary>
    [Fact]
    public async Task Issue489_AStopCodeTwilioAnswers429IsWithdrawnAndDelaysNoOther()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], null, E1);
        var secret = await SecretAsync(bench, P1);

        bench.Notices.Answer((_, _) => new StubAnswer(429, """{"code":20429,"message":"Too Many Requests","status":429}"""));
        Assert.IsType<StopPageAnswer.CodeNotSent>(await RequestAsync(bench, secret));
        Assert.IsType<StopPageAnswer.ExpiredCode>(await StopAsync(bench, secret, CodeTo(bench, P1)));
        Assert.Empty(await bench.Notices.DayCountsAsync());

        bench.Notices.Answer((_, _) => null);
        Assert.IsType<StopPageAnswer.CodeSent>(await RequestAsync(bench, secret));
        Assert.IsType<StopPageAnswer.Stopped>(await StopAsync(bench, secret, CodeTo(bench, P1)));
    }

    /// <summary>A provider that does not answer may have sent the code: it is kept, and stops the recovery; nothing is counted.</summary>
    [Fact]
    public async Task ADR_ARCH_049_Decision3_ACodeWhoseAcceptanceIsUnknownStillStops()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], null, E1);
        var secret = await SecretAsync(bench, P1);

        bench.Notices.Answer((_, _) => new StubAnswer(500));
        Assert.IsType<StopPageAnswer.CodeNotSent>(await RequestAsync(bench, secret));
        Assert.Empty(await bench.Notices.DayCountsAsync());
        bench.Notices.Answer((_, _) => null);

        Assert.IsType<StopPageAnswer.TooSoon>(await RequestAsync(bench, secret));
        Assert.IsType<StopPageAnswer.Stopped>(await StopAsync(bench, secret, CodeTo(bench, P1)));
    }

    /// <summary>
    /// The maintainer's decision of #284 (ADR-ARCH-080): the write of an accepted code's count fails for good. The person
    /// is told the code was sent, one Error names the notice and the provider's message and nothing else, the code is not
    /// sent again and the day's count stays as it was; the code stops the recovery.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_080_ACountThatCannotBeWrittenIsLoggedAndTheCodeStaysSent()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], null, E1);
        await bench.Notices.InsertDayCountAsync(Today, 7);
        var secret = await SecretAsync(bench, P1);

        await IdentityDatabase.ExecuteAsync(database.Superuser, "revoke insert, update on identity.daily_notice_counts from saasbtp_identity");
        try
        {
            Assert.IsType<StopPageAnswer.CodeSent>(await RequestAsync(bench, secret));
        }
        finally
        {
            await IdentityDatabase.ExecuteAsync(database.Superuser, "grant insert, update on identity.daily_notice_counts to saasbtp_identity");
        }

        var accepted = Assert.Single(bench.Notices.Accepted);
        Assert.Single(bench.Notices.NoticeRequests);
        Assert.Equal((Today, 7), Count(Assert.Single(await bench.Notices.DayCountsAsync())));
        Assert.Empty(await bench.Notices.SendsAsync());

        var code = CodeTo(bench, P1);
        var entry = Assert.Single(bench.Notices.Logs.Entries, entry => entry.Category == typeof(NoticeStopStore).FullName && entry.Level >= LogLevel.Warning);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains((await NoticeIdAsync(bench, P1)).ToString("D"), entry.AllText, StringComparison.Ordinal);
        Assert.Contains(accepted.Id, entry.AllText, StringComparison.Ordinal);
        Assert.All([P1.Value, P1.NormalizedValue, code, secret], kept => Assert.DoesNotContain(kept, entry.AllText, StringComparison.Ordinal));

        Assert.IsType<StopPageAnswer.Stopped>(await StopAsync(bench, secret, code));
    }

    /// <summary>ADR-ARCH-080: a count whose first write fails is tried again, and counted once.</summary>
    [Fact]
    public async Task ADR_ARCH_080_ACountWhoseFirstWriteFailsIsCountedOnce()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], null, E1);

        // A sequence keeps its value through the rollback of the write it fails.
        await IdentityDatabase.ExecuteAsync(
            database.Superuser,
            """
            create sequence identity.test_count_tries;
            create function identity.test_fail_first_count() returns trigger language plpgsql security definer set search_path = '' as $$
            begin
              if nextval('identity.test_count_tries') = 1 then raise exception 'the first write fails'; end if;
              return new;
            end $$;
            create trigger test_fail_first_count before insert on identity.daily_notice_counts
              for each row execute function identity.test_fail_first_count();
            """);
        try
        {
            Assert.IsType<StopPageAnswer.CodeSent>(await RequestAsync(bench, await SecretAsync(bench, P1)));
        }
        finally
        {
            await IdentityDatabase.ExecuteAsync(
                database.Superuser,
                """
                drop trigger test_fail_first_count on identity.daily_notice_counts;
                drop function identity.test_fail_first_count();
                drop sequence identity.test_count_tries;
                """);
        }

        Assert.Equal((Today, 1), Count(Assert.Single(await bench.Notices.DayCountsAsync())));
        Assert.Single(await bench.Notices.SendsAsync());
        Assert.Single(bench.Notices.NoticeRequests);
        Assert.DoesNotContain(bench.Notices.Logs.Entries, entry => entry.Category == typeof(NoticeStopStore).FullName);
    }

    /// <summary>
    /// ADR-ARCH-077 decisions 1, 3 and 5: a notice delivered while its provider's answer was lost is still due. A stop code
    /// asked from its link is counted once and leaves the notice's send and claim as they were, so that the scheduler
    /// still retries the notice while the recovery is pending.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_077_AnAcceptedStopCodeLeavesTheNoticesOwnRetriesAlone()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], null, E1);
        bench.Notices.FailEverySend();
        bench.Clock.Advance(TimeSpan.FromHours(1));
        await RunJobAsync(bench.Notices.Module, nameof(NoticeRetries));
        var delivered = Assert.Single(bench.Notices.Stub.Sms).Body!;
        var secret = Link().Match(delivered).Groups[1].Value;
        bench.Notices.Answer((_, _) => null);

        // As a send under way by another run would leave it.
        await IdentityDatabase.ExecuteAsync(
            database.Identity, "update identity.notices set claimed_until = @until where recipient_normalized_value = @to",
            ("until", bench.Clock.GetUtcNow().AddMinutes(2)), ("to", P1.NormalizedValue));
        var before = await OwnSendAsync(bench);
        Assert.Null(before.SentAt);
        Assert.NotNull(before.ClaimedUntil);

        Assert.IsType<StopPageAnswer.CodeSent>(await RequestAsync(bench, secret));

        Assert.Equal((Today, 1), Count(Assert.Single(await bench.Notices.DayCountsAsync())));
        Assert.Single(await bench.Notices.SendsAsync());
        Assert.Equal(before, await OwnSendAsync(bench));

        bench.Clock.Advance(TimeSpan.FromHours(2));
        await RunJobAsync(bench.Notices.Module, nameof(NoticeRetries));
        Assert.Equal(3, bench.Notices.Stub.Sms.Count);
        Assert.Matches(Link(), bench.Notices.Stub.Sms[^1].Body!);
        Assert.Equal(bench.Clock.GetUtcNow(), (await OwnSendAsync(bench)).SentAt);
        Assert.Equal((Today, 2), Count(Assert.Single(await bench.Notices.DayCountsAsync())));
    }

    /// <summary>
    /// ADR-ARCH-049 decision 3: the two links of one notice share its code, its interval and its five tries; another notice
    /// of the recovery keeps its own.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_049_Decision3_TheLinksOfANoticeShareItsTriesAndNoOthers()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var kept = NewPhone();
        var account = await bench.Notices.SeedAccountAsync(P1, E1, kept);
        await bench.AskAsync(account, [P1, E1], null, kept);
        var (first, second, other) = (await SecretAsync(bench, P1), await SecretAsync(bench, P1), await SecretAsync(bench, E1));

        await RequestAsync(bench, first);
        var code = CodeTo(bench, P1);
        Assert.Equal(bench.Clock.GetUtcNow().AddSeconds(60), Assert.IsType<StopPageAnswer.TooSoon>(await RequestAsync(bench, second)).RetryAt);
        Assert.IsType<StopPageAnswer.CodeSent>(await RequestAsync(bench, other));

        for (var wrong = 1; wrong < NoticeStop.FailuresPerCode; wrong++)
            Assert.IsType<StopPageAnswer.WrongCode>(await StopAsync(bench, wrong % 2 == 0 ? first : second, Other(code)));
        Assert.IsType<StopPageAnswer.ExpiredCode>(await StopAsync(bench, first, Other(code)));
        Assert.IsType<StopPageAnswer.ExpiredCode>(await StopAsync(bench, second, code));
        Assert.Equal(["pending|false"], await bench.OutcomesAsync(account));

        Assert.IsType<StopPageAnswer.Stopped>(await StopAsync(bench, other, CodeTo(bench, E1)));
    }

    /// <summary>The replaced code of a notice is answered expired and counts no failure (ADR-ARCH-057 decision 6).</summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision6_AReplacedStopCodeIsExpiredAndNotCounted()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], null, E1);
        var secret = await SecretAsync(bench, P1);
        await RequestAsync(bench, secret);
        var replaced = CodeTo(bench, P1);
        bench.Clock.Advance(TimeSpan.FromSeconds(60));
        await RequestAsync(bench, secret);

        for (var i = 0; i < 2 * NoticeStop.FailuresPerCode; i++)
            Assert.IsType<StopPageAnswer.ExpiredCode>(await StopAsync(bench, secret, replaced));
        Assert.IsType<StopPageAnswer.Stopped>(await StopAsync(bench, secret, CodeTo(bench, P1)));
    }

    /// <summary>A drawn code that repeats one the notice holds is drawn again, so that no entered code has two answers.</summary>
    [Fact]
    public async Task ADR_ARCH_049_Decision3_ACodeThatRepeatsAHeldOneIsDrawnAgain()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], null, E1);
        var secret = await SecretAsync(bench, P1);
        await RequestAsync(bench, secret);
        var first = CodeTo(bench, P1);
        bench.Clock.Advance(TimeSpan.FromSeconds(60));

        var draws = new Queue<string>([first, Other(first)]);
        await using var scope = bench.Notices.Module.Scope();
        var services = scope.ServiceProvider;
        var handler = new RequestStopCodeHandler(
            services.GetRequiredService<StopNotices>(),
            services.GetRequiredService<IRecoveryStopStore>(),
            services.GetRequiredService<INoticeStopStore>(),
            services.GetRequiredService<ICodeHasher>(),
            services.GetRequiredService<IMessageDelivery>(),
            bench.Clock)
        {
            Draw = () => SignInCode.TryParse(draws.Dequeue(), out var drawn) ? drawn : throw new InvalidOperationException("Not a code."),
        };

        Assert.IsType<StopPageAnswer.CodeSent>(await handler.RequestAsync(secret, Token));
        Assert.Empty(draws);
        Assert.Equal(Other(first), CodeTo(bench, P1));
    }

    /// <summary>
    /// ADR-ARCH-049 decision 4: five wrong factor codes make that path wait 15 minutes for this notice alone, a right code
    /// refused meanwhile and left unused, while the stop code works; nothing is counted on the account's factor.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_049_Decision4_FiveWrongFactorCodesWaitOnTheNoticeAlone()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        var codes = await RegisterFactorAsync(bench, account);
        await bench.AskAsync(account, [], null, P1, removesFactor: true);
        var (secret, again, other) = (await SecretAsync(bench, E1), await SecretAsync(bench, E1), await SecretAsync(bench, P1));
        var before = await bench.MeansOfAsync(account);

        // Not written as a factor's code: it can be none, and counts for nothing.
        for (var i = 0; i < NoticeStop.FactorFailuresPerWait; i++)
            Assert.IsType<StopPageAnswer.WrongCode>(await StopWithFactorAsync(bench, secret, "1234"));
        for (var wrong = 1; wrong < NoticeStop.FactorFailuresPerWait; wrong++)
            Assert.IsType<StopPageAnswer.WrongCode>(await StopWithFactorAsync(bench, wrong % 2 == 0 ? secret : again, Other(codes[0])));
        var until = bench.Clock.GetUtcNow().AddMinutes(15);
        Assert.Equal(until, Assert.IsType<StopPageAnswer.FactorWaits>(await StopWithFactorAsync(bench, secret, Other(codes[0]))).RetryAt);
        Assert.Equal(until, Assert.IsType<StopPageAnswer.FactorWaits>(await StopWithFactorAsync(bench, again, codes[0])).RetryAt);

        Assert.Equal(before, await bench.MeansOfAsync(account));
        Assert.Equal(["0"], await database.ReadAsSuperuserAsync("select count(*)::text from identity.factor_failures where account_id = @id", ("id", account.Value)));
        Assert.Equal(["0"], await UsedFactorCodesAsync(account));
        Assert.IsType<StopPageAnswer.WrongCode>(await StopWithFactorAsync(bench, other, Other(codes[0])));

        await StopWithCodeAsync(bench, secret, E1);
        Assert.Equal(before, await bench.MeansOfAsync(account));
    }

    /// <summary>Once the factor's wait has passed, a right code stops the recovery, is used, and the factor stays.</summary>
    [Fact]
    public async Task ADR_ARCH_049_Decision4_AFactorCodeStopsTheRecoveryThatRemovesItAndIsUsed()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        var codes = await RegisterFactorAsync(bench, account);
        await bench.AskAsync(account, [], null, P1, removesFactor: true);
        var secret = await SecretAsync(bench, E1);
        for (var wrong = 0; wrong < NoticeStop.FactorFailuresPerWait; wrong++)
            await StopWithFactorAsync(bench, secret, Other(codes[0]));

        bench.Clock.Advance(NoticeStop.FactorWait);
        Assert.IsType<StopPageAnswer.Stopped>(await StopWithFactorAsync(bench, secret, codes[0]));

        Assert.Equal(["stopped|true"], await bench.OutcomesAsync(account));
        Assert.Equal(["1"], await UsedFactorCodesAsync(account));
        Assert.Equal(["1"], await database.ReadAsSuperuserAsync("select count(*)::text from identity.factors where account_id = @id", ("id", account.Value)));
    }

    /// <summary>A recovery that keeps the factor is not stopped with it: a right code is answered as wrong and stays unused.</summary>
    [Fact]
    public async Task ADR_ARCH_049_Decision4_AFactorCodeDoesNotStopARecoveryThatKeepsTheFactor()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        var codes = await RegisterFactorAsync(bench, account);
        await bench.AskAsync(account, [P1], null, E1);
        var secret = await SecretAsync(bench, P1);

        Assert.False(Assert.IsType<StopPageAnswer.Pending>(await OnAsync(bench, services => services.GetRequiredService<StopNotices>().ReadAsync(secret, Token))).AcceptsFactorCode);
        Assert.IsType<StopPageAnswer.WrongCode>(await StopWithFactorAsync(bench, secret, codes[0]));

        Assert.Equal(["pending|false"], await bench.OutcomesAsync(account));
        Assert.Equal(["0"], await UsedFactorCodesAsync(account));
    }

    /// <summary>
    /// ADR-ARCH-049 decision 6, ADR-ARCH-057 decision 11: an effect and a stop at once, the first to hold the recovery's
    /// rows wins. The effect first: the stop is told it has taken effect; the stop first: the effect does nothing.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADR_ARCH_057_Decision11_AnEffectAndAStopAtOnceComeToOneEnd(bool effectFirst)
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], null, E1);
        bench.Clock.Advance(Recovery.Delay);
        var secret = await SecretAsync(bench, P1);
        await RequestAsync(bench, secret);
        var code = CodeTo(bench, P1);

        Task effect;
        Task<StopPageAnswer> stop;
        await using (var held = await Held.BeginAsync(database.Superuser))
        {
            await held.ExecuteAsync("select id from identity.accounts where id = @id for update", ("id", account.Value));
            if (effectFirst)
            {
                effect = bench.RunAsync();
                await WaitingAsync(1);
                stop = StopAsync(bench, secret, code);
            }
            else
            {
                stop = StopAsync(bench, secret, code);
                await WaitingAsync(1);
                effect = bench.RunAsync();
            }

            await WaitingAsync(2);
        }

        await effect;
        var answer = await stop.WaitAsync(Patience, Token);
        if (effectFirst)
        {
            Assert.Equal(bench.Clock.GetUtcNow(), Assert.IsType<StopPageAnswer.TookEffect>(answer).At);
            Assert.Equal(["took_effect|true"], await bench.OutcomesAsync(account));
            Assert.Equal([E1.NormalizedValue], await bench.Notices.HeldAsync(account));
        }
        else
        {
            Assert.IsType<StopPageAnswer.Stopped>(answer);
            Assert.Equal(["stopped|true"], await bench.OutcomesAsync(account));
            Assert.Equal(Sorted(P1, E1), await bench.Notices.HeldAsync(account));
            Assert.Equal(Told(P1, E1), await bench.ToldAsync(account));
        }

        Assert.Empty(bench.Errors);
    }

    /// <summary>ADR-ARCH-057 decision 11: a stop by factor code that waits for the factor's replacement meets the new codes only.</summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision11_AStopThatWaitsForTheFactorsReplacementRefusesTheFormerCode()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        var former = await RegisterFactorAsync(bench, account);
        await bench.AskAsync(account, [], null, P1, removesFactor: true);
        var secret = await SecretAsync(bench, E1);

        Task<StopPageAnswer>? stop = null;
        var codes = await CommitAsync(bench, async services =>
        {
            Assert.True(await services.GetRequiredService<IAccountRepository>().HoldForChangeAsync(account, Token));
            stop = StopWithFactorAsync(bench, secret, former[0]);
            await WaitingAsync(1);
            return await services.GetRequiredService<IFactorStore>().ReplaceAsync(account, bench.Clock.GetUtcNow(), By(account), Token);
        });

        Assert.IsType<StopPageAnswer.WrongCode>(await stop!.WaitAsync(Patience, Token));
        Assert.IsType<StopPageAnswer.Stopped>(await StopWithFactorAsync(bench, secret, codes[0]));
    }

    /// <summary>
    /// ADR-ARCH-057 decision 11, both sides as delivered (#289): a replacement of the factor that read no pending recovery,
    /// then a recovery asked, then its stop by a factor code; the replacement and the stop wait for the account's row. The
    /// replacement first: its second check refuses it (BP002-R12), nothing replaced, and the existing code stops the
    /// recovery. The stop first: the recovery is over, and the factor is replaced.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADR_ARCH_057_Decision11_AFactorCodeStopAndADeliveredReplacementEndWithoutADeadlock(bool replacementFirst)
    {
        var caller = new NamedCaller();
        var gate = new StatementGate();
        await using var bench = await EffectBench.StartAsync(database, services =>
        {
            services.AddSingleton<ICaller>(caller);
            gate.AddTo(services);
        });
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        var codes = await RegisterFactorAsync(bench, account);
        var session = (await bench.SessionAsync(account, P1)).Authorization;
        caller.Current = new SignedInPerson(account, session);
        await CommitAsync(bench, async services =>
        {
            await services.GetRequiredService<IFactorStore>()
                .AddProofAsync(FactorProof.Grant(account, session, FactorOperation.ReplaceFactor, null, bench.Clock.GetUtcNow()), Token);
            return true;
        });

        // Past its first check, which reads no pending recovery, and about to take the account's row.
        var holding = gate.PauseBefore(text =>
            text.Contains("from identity.accounts", StringComparison.Ordinal) && text.Contains("for update", StringComparison.Ordinal));
        var replacement = OnAsync(bench, services => services.GetRequiredService<ChangeFactorHandler>().ChangeAsync(FactorChange.Replace, null, Token, Token));
        await holding.Reached;
        await bench.AskAsync(account, [], null, P1, removesFactor: true);
        var secret = await SecretAsync(bench, E1);

        Task<StopPageAnswer> stop;
        await using (var held = await Held.BeginAsync(database.Superuser))
        {
            await held.ExecuteAsync("select id from identity.accounts where id = @id for update", ("id", account.Value));
            if (replacementFirst)
            {
                holding.Release();
                await WaitingAsync(1);
                stop = StopWithFactorAsync(bench, secret, codes[0]);
            }
            else
            {
                stop = StopWithFactorAsync(bench, secret, codes[0]);
                await WaitingAsync(1);
                holding.Release();
            }

            await WaitingAsync(2);
        }

        var replaced = await replacement.WaitAsync(Patience, Token);
        Assert.IsType<StopPageAnswer.Stopped>(await stop.WaitAsync(Patience, Token));
        Assert.Equal(["stopped|true"], await bench.OutcomesAsync(account));
        if (replacementFirst)
        {
            Assert.IsType<ChangeFactorOutcome.RecoveryPending>(replaced);
            Assert.Equal(["1"], await UsedFactorCodesAsync(account));
            Assert.Equal(Told(P1, E1), await bench.ToldAsync(account));
        }
        else
        {
            Assert.Equal(10, Assert.IsType<ChangeFactorOutcome.Replaced>(replaced).Codes.Except(codes).Count());
            Assert.Equal(["0"], await UsedFactorCodesAsync(account));
        }

        Assert.Empty(gate.Failed);
        Assert.Empty(bench.Errors);
    }

    /// <summary>ADR-ARCH-056 decision 1: a request through the requesting contact that waits for a stop is refused its hour.</summary>
    [Fact]
    public async Task ADR_ARCH_056_Decision1_ARequestThatWaitsForAStopIsRefusedUntilItsWaitEnds()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        await bench.AskAsync(account, [P1], null, E1);
        var secret = await SecretAsync(bench, P1);
        await RequestAsync(bench, secret);

        Task<StopPageAnswer> stop;
        Task<DateTimeOffset?> request;
        await using (var held = await Held.BeginAsync(database.Superuser))
        {
            await held.ExecuteAsync("select id from identity.accounts where id = @id for update", ("id", account.Value));
            stop = StopAsync(bench, secret, CodeTo(bench, P1));
            await WaitingAsync(1);
            request = RefusedUntilAsync(bench, E1);
            await WaitingAsync(2);
        }

        Assert.IsType<StopPageAnswer.Stopped>(await stop.WaitAsync(Patience, Token));
        Assert.Equal(bench.Clock.GetUtcNow().AddHours(1), await request.WaitAsync(Patience, Token));
    }

    /// <summary>The caller a test names, in place of the one the module reads from a request.</summary>
    private sealed class NamedCaller : ICaller
    {
        public SignedInPerson? Current { get; set; }
    }

    [GeneratedRegex("https://[^ ]+/stop#([A-Za-z0-9_-]{22})(?![A-Za-z0-9_-])")]
    private static partial Regex Link();

    [GeneratedRegex(@"(?<!\d)\d{8}(?!\d)")]
    private static partial Regex Code();

    private static (DateOnly Day, int Sms) Count(DayCountRow row) => (row.Day, row.SmsCount);

    private static string Other(string code) => (code[0] == '0' ? '1' : '0') + code[1..];

    private static MicroKit.Domain.ValueObjects.Common.Actor By(AccountId account) => new(account.Value.ToString("D"));

    private static List<string> Sorted(params Contact[] contacts) =>
        [.. contacts.Select(contact => contact.NormalizedValue).Order(StringComparer.Ordinal)];

    private static List<string> Told(params Contact[] contacts) =>
        [.. contacts.Select(contact => $"recovery_stopped|{contact.NormalizedValue}").Order(StringComparer.Ordinal)];

    /// <summary>The latest code sent to <paramref name="contact"/>, read from what the provider received.</summary>
    private static string CodeTo(EffectBench bench, Contact contact) =>
        Code().Match(contact.Kind == ContactKind.Phone
            ? bench.Notices.Stub.Sms.Last(sms => sms.To == contact.Value && sms.Body!.Contains("code pour stopper", StringComparison.Ordinal)).Body!
            : bench.Notices.Stub.Emails.Last(email => email.To.Contains(contact.Value) && email.Text!.Contains("code pour stopper", StringComparison.Ordinal)).Text!).Value;

    /// <summary>The pending recovery's notice to <paramref name="contact"/>.</summary>
    private static async Task<Guid> NoticeIdAsync(EffectBench bench, Contact contact) =>
        (await bench.Notices.NoticesAsync()).Last(row => row.RecipientValue == contact.Value && row.Kind == "recovery_requested_stop_link").Id;

    /// <summary>A new secret of the latest stop-link notice to <paramref name="contact"/>, as a send of it writes one.</summary>
    private async Task<string> SecretAsync(EffectBench bench, Contact contact)
    {
        var secret = StopSecret.Draw();
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            "insert into identity.notice_stop_secrets (id, notice_id, secret_sha256, issued_at) values (@id, @notice, @hash, @at)",
            ("id", Guid.CreateVersion7()), ("notice", await NoticeIdAsync(bench, contact)), ("hash", secret.Sha256()), ("at", bench.Clock.GetUtcNow()));
        return secret.Text;
    }

    private async Task<(DateTimeOffset? SentAt, DateTimeOffset? ClaimedUntil, DateTimeOffset NextAttemptAt, int Attempts)> OwnSendAsync(EffectBench bench)
    {
        var row = Assert.Single(await bench.Notices.NoticesAsync(), row => row.RecipientValue == P1.Value);
        return (row.SentAt, row.ClaimedUntil, row.NextAttemptAt, row.Attempts);
    }

    private Task<List<string>> UsedFactorCodesAsync(AccountId account) =>
        database.ReadAsSuperuserAsync(
            "select count(*)::text from identity.factor_codes c join identity.factors f on f.id = c.factor_id where f.account_id = @id and c.used_at is not null",
            ("id", account.Value));

    private static async Task<T> OnAsync<T>(EffectBench bench, Func<IServiceProvider, Task<T>> operation)
    {
        await using var scope = bench.Notices.Module.Scope();
        return await operation(scope.ServiceProvider);
    }

    private static Task<StopPageAnswer> RequestAsync(EffectBench bench, string secret) =>
        OnAsync(bench, services => services.GetRequiredService<RequestStopCodeHandler>().RequestAsync(secret, Token));

    private static Task<StopPageAnswer> StopAsync(EffectBench bench, string secret, string code) =>
        OnAsync(bench, services => services.GetRequiredService<StopFromNoticeHandler>().WithStopCodeAsync(secret, code, Token));

    private static Task<StopPageAnswer> StopWithFactorAsync(EffectBench bench, string secret, string code) =>
        OnAsync(bench, services => services.GetRequiredService<StopFromNoticeHandler>().WithFactorCodeAsync(secret, code, Token));

    private static async Task StopWithCodeAsync(EffectBench bench, string secret, Contact contact)
    {
        Assert.IsType<StopPageAnswer.CodeSent>(await RequestAsync(bench, secret));
        Assert.IsType<StopPageAnswer.Stopped>(await StopAsync(bench, secret, CodeTo(bench, contact)));
    }

    /// <summary>Registers the account's factor and returns its ten codes.</summary>
    private static Task<IReadOnlyList<string>> RegisterFactorAsync(EffectBench bench, AccountId account) =>
        CommitAsync(bench, services => services.GetRequiredService<IFactorStore>().RegisterAsync(account, bench.Clock.GetUtcNow(), By(account), Token));

    /// <summary>One unit of work that writes what the operation left tracked, then commits.</summary>
    private static Task<T> CommitAsync<T>(EffectBench bench, Func<IServiceProvider, Task<T>> operation) =>
        bench.Notices.Module.InUnitOfWorkAsync(async services =>
        {
            var result = await operation(services);
            await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(Token);
            return result;
        });

    /// <summary>Until when a request through <paramref name="requester"/> is refused now, as the request's handler reads it.</summary>
    private static Task<DateTimeOffset?> RefusedUntilAsync(EffectBench bench, Contact requester) =>
        bench.Notices.Module.InUnitOfWorkAsync(services => services.GetRequiredService<IRecoveryRepository>()
            .HoldSelfServiceWaitAsync(requester.NormalizedValue, bench.Clock.GetUtcNow(), Token));

    /// <summary>Returns once <paramref name="count"/> sessions of the module's role wait on a lock.</summary>
    private async Task WaitingAsync(int count)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Token);
        patience.CancelAfter(Patience);
        while ((await database.ReadAsSuperuserAsync(
            "select pid::text from pg_stat_activity where usename = 'saasbtp_identity' and wait_event_type = 'Lock'")).Count < count)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
        }
    }
}
