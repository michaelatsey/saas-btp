using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SaasBtp.Identity.Adapters.IntegrationTests.Notices;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.StopPage;
using static SaasBtp.Identity.Adapters.IntegrationTests.Notices.NoticeBench;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Recoveries;

/// <summary>
/// An assisted recovery's effect and the outcome row of its record (#287; TSK-9, BP002-R13, BP002-R14, BP002-D3; contract.md
/// §5; ADR-ARCH-049 decisions 1 and 6, ADR-ARCH-050 decision 3, ADR-ARCH-054 decision 3): the scheduler's registered job and
/// the stop page's handlers on the migrated database, as <c>saasbtp_identity</c>, on a test clock, the providers on a stub.
/// </summary>
[Collection(NoticesTables.Name)]
public sealed partial class AssistedEffectTests(IdentityDatabase database)
{
    private const string Requester = "Awa Koné";

    private readonly Contact P1 = NewPhone();

    private readonly Contact P2 = NewPhone();

    private readonly Contact P3 = NewPhone();

    private readonly Contact E1 = NewAddress();

    private readonly Guid Operator = Guid.CreateVersion7();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// BP002-AC-52, the effect: Awa's account holds P1 only, a profile and a stronger factor. A second before 7 days nothing
    /// changes; at 7 days the same account holds P2 alone, keeps its profile and loses its factor, P1 is told, and the record
    /// holds its request and, appended, its outcome with its date, repeating who asked, P2, the operator and what it replaced.
    /// </summary>
    [Fact]
    public async Task BP002_AC_52_AfterTheDelayTheAccountHoldsOnlyTheNewContactAndTheRecordItsOutcome()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1);
        await bench.ProfileAsync(account);
        await bench.RegisterFactorAsync(account);
        var askedAt = bench.Clock.GetUtcNow();
        var recovery = await bench.AskAssistedAsync(account, P2, Requester, Operator);
        var requested = Assert.Single(await bench.RecordOfAsync(recovery));
        var before = await bench.RowsOfAsync(account);

        bench.Clock.Advance(Recovery.Delay - TimeSpan.FromSeconds(1));
        await bench.RunAsync();
        Assert.Equal(before, await bench.RowsOfAsync(account));
        Assert.Equal([requested], await bench.RecordOfAsync(recovery));

        bench.Clock.Advance(TimeSpan.FromSeconds(1));
        await bench.RunAsync();

        Assert.Equal([P2.NormalizedValue], await bench.Notices.HeldAsync(account));
        Assert.Equal(["took_effect|true"], await bench.OutcomesAsync(account));
        Assert.Equal(["1"], await database.ReadAsSuperuserAsync("select count(*)::text from access.profiles where user_id = @id", ("id", account.Value)));
        Assert.Equal(["0"], await database.ReadAsSuperuserAsync("select count(*)::text from identity.factors where account_id = @id", ("id", account.Value)));
        Assert.Equal([$"recovery_took_effect|{P1.NormalizedValue}"], await bench.ToldAsync(account));
        Assert.Contains("a pris effet", Assert.Single(bench.Notices.Stub.Sms, sms => sms.To == P1.Value).Body, StringComparison.Ordinal);
        Assert.StartsWith(
            $"requested|{Requester}|phone|{P2.Value}|{P2.NormalizedValue}|{Operator:D}|{EffectBench.Stamp(askedAt)}|", requested, StringComparison.Ordinal);
        Assert.Equal([requested, Outcome(requested, "took_effect", bench.Clock.GetUtcNow())], await bench.RecordOfAsync(recovery));
        Assert.Empty(bench.Errors);
    }

    /// <summary>
    /// BP002-AC-57, the effect: Awa created by mistake an account with P2 that takes part in no company. After the delay
    /// that account no longer exists and its contact is told, and Awa's own account holds P2; the record has its outcome.
    /// </summary>
    [Fact]
    public async Task BP002_AC_57_TheMistakenAccountOfTheNewNumberEndsAndAwasOwnHoldsIt()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1);
        await bench.ProfileAsync(account);
        var mistaken = await bench.Notices.SeedAccountAsync(P2);
        var recovery = await bench.AskAssistedAsync(account, P2, Requester, Operator);
        var requested = Assert.Single(await bench.RecordOfAsync(recovery));

        await bench.RunWhenDueAsync();

        Assert.Equal([P2.NormalizedValue], await bench.Notices.HeldAsync(account));
        Assert.Empty(await database.ReadAsSuperuserAsync("select id::text from identity.accounts where id = @id", ("id", mistaken.Value)));
        Assert.Equal([$"account_ended|{P2.NormalizedValue}"], await bench.ToldAsync(mistaken));
        Assert.Equal([requested, Outcome(requested, "took_effect", bench.Clock.GetUtcNow())], await bench.RecordOfAsync(recovery));
        Assert.Empty(bench.Errors);
    }

    /// <summary>
    /// BP002-AC-58, without a stop: P1 was given to someone else. The notice goes to P1, which the recovery suspends during
    /// the delay; nobody stops it, and after the delay Awa's account holds P2. The sign-in pages' tests sign in with each.
    /// </summary>
    [Fact]
    public async Task BP002_AC_58_NobodyStopsItAndTheAccountHoldsTheNewContact()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1);
        var recovery = await bench.AskAssistedAsync(account, P2, Requester, Operator);

        Assert.Equal(["assisted_recovery_requested"], await database.ReadAsSuperuserAsync(
            "select kind from identity.notices where recovery_id = @id and recipient_normalized_value = @p1", ("id", recovery.Value), ("p1", P1.NormalizedValue)));
        var pending = await bench.Notices.Module.InUnitOfWorkAsync(services => services.GetRequiredService<IRecoveryRepository>().PendingAsync(account, Token));
        Assert.Equal((recovery, RecoveryKind.Assisted), (pending!.Id, pending.Kind));
        Assert.Equal([P1], pending.RemovedContacts);

        await bench.RunWhenDueAsync();

        Assert.Equal([P2.NormalizedValue], await bench.Notices.HeldAsync(account));
        Assert.Equal(["took_effect", "requested"], Entries(await bench.RecordOfAsync(recovery)).Reverse());
    }

    /// <summary>
    /// BP002-AC-58, stopped: the new holder of P1 stops the recovery from its notice with the code sent to P1. Awa's account
    /// still holds P1, the record's outcome row says it was stopped, and later runs of the effect change and append nothing.
    /// </summary>
    [Fact]
    public async Task BP002_AC_58_TheNewHolderStopsItAndTheRecordSaysSo()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1);
        var recovery = await bench.AskAssistedAsync(account, P2, Requester, Operator);
        var requested = Assert.Single(await bench.RecordOfAsync(recovery));
        bench.Clock.Advance(TimeSpan.FromDays(2));

        var secret = await SecretAsync(bench, recovery, P1);
        Assert.IsType<StopPageAnswer.CodeSent>(await OnAsync(bench, services => services.GetRequiredService<RequestStopCodeHandler>().RequestAsync(secret, Token)));
        Assert.IsType<StopPageAnswer.Stopped>(await OnAsync(
            bench, services => services.GetRequiredService<StopFromNoticeHandler>().WithStopCodeAsync(secret, StopCodeTo(bench, P1), Token)));

        Assert.Equal(["stopped|true"], await bench.OutcomesAsync(account));
        var record = await bench.RecordOfAsync(recovery);
        Assert.Equal([requested, Outcome(requested, "stopped", bench.Clock.GetUtcNow())], record);

        await bench.RunWhenDueAsync();
        await bench.RunAsync();

        Assert.Equal([P1.NormalizedValue], await bench.Notices.HeldAsync(account));
        Assert.Equal(["stopped|false"], await bench.OutcomesAsync(account));
        Assert.Equal(Entries(record), Entries(await bench.RecordOfAsync(recovery)));
    }

    /// <summary>
    /// BP002-R14: the account created with P2 had no profile at the request and gains one during the delay. Nothing of either
    /// account changes, and the record's outcome row says the recovery did not take effect.
    /// </summary>
    [Fact]
    public async Task BP002_R14_AProfileGainedDuringTheDelayLeavesItWithoutEffectAndTheRecordSaysSo()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1);
        var other = await bench.Notices.SeedAccountAsync(P2);
        var recovery = await bench.AskAssistedAsync(account, P2, Requester, Operator);
        var requested = Assert.Single(await bench.RecordOfAsync(recovery));
        await bench.ProfileAsync(other);
        var (mine, theirs) = (await bench.MeansOfAsync(account), await bench.MeansOfAsync(other));

        await bench.RunWhenDueAsync();

        Assert.Equal(["did_not_take_effect|true"], await bench.OutcomesAsync(account));
        Assert.Equal(mine, await bench.MeansOfAsync(account));
        Assert.Equal(theirs, await bench.MeansOfAsync(other));
        Assert.Equal([$"recovery_did_not_take_effect|{P1.NormalizedValue}"], await bench.ToldAsync(account));
        Assert.Equal([requested, Outcome(requested, "did_not_take_effect", bench.Clock.GetUtcNow())], await bench.RecordOfAsync(recovery));
    }

    /// <summary>
    /// ADR-ARCH-054 decision 3 and ADR-ARCH-050 decision 3: the account without a profile that holds P2 has an assisted
    /// recovery of its own pending when Awa's recovery adding P2 takes effect. That account ends with its recovery, and the
    /// record of that recovery keeps its request and gets the outcome it came to, without effect, dated at Awa's effect.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_054_Decision3_AnAccountThatEndsGivesItsPendingAssistedRecoveryItsOutcome()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1, E1);
        var other = await bench.Notices.SeedAccountAsync(P2);
        await bench.AskAsync(account, [P1], P2, E1);
        bench.Clock.Advance(TimeSpan.FromHours(1));
        var othersRecovery = await bench.AskAssistedAsync(other, P3, "Koffi", Operator);
        var requested = Assert.Single(await bench.RecordOfAsync(othersRecovery));

        // Due an hour before the other account's own.
        await bench.RunWhenDueAsync(ahead: TimeSpan.FromMinutes(-30));

        Assert.Equal(Sorted(E1, P2), await bench.Notices.HeldAsync(account));
        Assert.Empty(await database.ReadAsSuperuserAsync(
            "select 'account' from identity.accounts where id = @id union all select 'recovery' from identity.recoveries where account_id = @id",
            ("id", other.Value)));
        Assert.Equal([requested, Outcome(requested, "did_not_take_effect", bench.Clock.GetUtcNow())], await bench.RecordOfAsync(othersRecovery));
        Assert.Empty(bench.Errors);
    }

    /// <summary>ADR-ARCH-050 decision 3: a recovery's record has one outcome row; the database refuses a second.</summary>
    [Fact]
    public async Task ADR_ARCH_050_Decision3_ARecordHasOneOutcomeRow()
    {
        await using var bench = await EffectBench.StartAsync(database);
        var account = await bench.Notices.SeedAccountAsync(P1);
        var recovery = await bench.AskAssistedAsync(account, P2, Requester, Operator);
        await bench.RunWhenDueAsync();

        var refused = await Assert.ThrowsAsync<PostgresException>(() => IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.assisted_recovery_records
              (id, recovery_id, entry, requester_name, new_contact_kind, new_contact_value, new_contact_normalized_value, operator_id, recorded_at, replaces)
            select @id, recovery_id, 'stopped', requester_name, new_contact_kind, new_contact_value, new_contact_normalized_value, operator_id, now(), replaces
            from identity.assisted_recovery_records where recovery_id = @recovery and entry = 'requested'
            """,
            ("id", Guid.CreateVersion7()), ("recovery", recovery.Value)));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, refused.SqlState);
        Assert.Equal(["requested", "took_effect"], Entries(await bench.RecordOfAsync(recovery)).Order(StringComparer.Ordinal));
    }

    /// <summary>The row <paramref name="requested"/> as its outcome <paramref name="entry"/> repeats it, recorded <paramref name="at"/>.</summary>
    private static string Outcome(string requested, string entry, DateTimeOffset at)
    {
        var fields = requested.Split('|', 8);
        fields[0] = entry;
        fields[6] = EffectBench.Stamp(at);
        return string.Join('|', fields);
    }

    private static IEnumerable<string> Entries(IEnumerable<string> record) => record.Select(row => row.Split('|')[0]);

    private static List<string> Sorted(params Contact[] contacts) =>
        [.. contacts.Select(contact => contact.NormalizedValue).Order(StringComparer.Ordinal)];

    /// <summary>A new secret of the recovery's notice to <paramref name="contact"/>, as a send of it writes one.</summary>
    private async Task<string> SecretAsync(EffectBench bench, RecoveryId recovery, Contact contact)
    {
        var notice = Assert.Single(await database.ReadAsSuperuserAsync(
            "select id::text from identity.notices where recovery_id = @id and recipient_normalized_value = @contact",
            ("id", recovery.Value), ("contact", contact.NormalizedValue)));
        var secret = StopSecret.Draw();
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            "insert into identity.notice_stop_secrets (id, notice_id, secret_sha256, issued_at) values (@id, @notice, @hash, @at)",
            ("id", Guid.CreateVersion7()), ("notice", Guid.Parse(notice)), ("hash", secret.Sha256()), ("at", bench.Clock.GetUtcNow()));
        return secret.Text;
    }

    private static async Task<T> OnAsync<T>(EffectBench bench, Func<IServiceProvider, Task<T>> operation)
    {
        await using var scope = bench.Notices.Module.Scope();
        return await operation(scope.ServiceProvider);
    }

    /// <summary>The latest stop code sent to the phone <paramref name="contact"/>.</summary>
    private static string StopCodeTo(EffectBench bench, Contact contact) =>
        Code().Match(bench.Notices.Stub.Sms.Last(sms => sms.To == contact.Value && sms.Body!.Contains("code pour stopper", StringComparison.Ordinal)).Body!).Value;

    [GeneratedRegex(@"(?<!\d)\d{8}(?!\d)")]
    private static partial Regex Code();
}
