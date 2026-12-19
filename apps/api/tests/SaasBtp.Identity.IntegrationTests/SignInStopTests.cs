using static SaasBtp.Identity.IntegrationTests.ContactAdditionTests;
using static SaasBtp.Identity.IntegrationTests.RecoveryEndings;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// Stopping a recovery at sign-in with the code of a contact it suspends (TSK-7; contract.md §3.1; BP002-R10, BP002-R11;
/// ADR-ARCH-049 decision 6, ADR-ARCH-056 decision 1; #283): <c>POST /api/v1/sign-in/stops</c> on the identity host's real
/// pipeline and PostgreSQL, with the bench of <see cref="ContactAdditionTests"/>. The sign-in pages' answer to the same
/// code is <see cref="SignInPagesTests"/>'.
/// </summary>
public sealed class SignInStopTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string NothingToStop = "There is no recovery to stop.";

    private const string TooMany = "Too many attempts.";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// BP002-AC-37, the stop: during a recovery that removes P1, P1's code stops it without signing anybody in: 204 with no
    /// body, the code used, the suspension lifted, P1 and E1 told, the recovery's notices ended. The requester's session
    /// goes on. The same code stops nothing more.
    /// </summary>
    [Fact]
    public async Task BP002_AC_37_TheCodeOfASuspendedContactStopsTheRecoveryAndEveryContactIsTold()
    {
        await using var bench = await Bench.StartAsync(database, day: 1);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        var someone = await bench.SignInAsync(account, e1);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, someone, p1)).Status);
        Assert.Equal(["false"], await NoticesEndedAsync(bench, account));
        var code = await CodeAsync(bench, p1);
        var sessions = await SessionsAsync(bench);

        var stopped = await StopAsync(bench, p1, code);

        Assert.Equal((HttpStatusCode.NoContent, ""), (stopped.Status, stopped.Body));
        Assert.Equal(["stopped|true|$anonymous"], await RecoveriesOfAsync(bench, account));
        Assert.Equal(new[] { "recovery_stopped|" + p1, "recovery_stopped|" + e1 }.Order(StringComparer.Ordinal), await ToldAsync(bench, account));
        Assert.Equal(["true"], await NoticesEndedAsync(bench, account));
        Assert.Equal(["true|0"], await CodeStateAsync(bench, p1));
        Assert.Equal(sessions, await SessionsAsync(bench));
        Assert.Contains("\"recovery\":null", (await bench.SendAsync(someone, HttpMethod.Get, PersonRequests.Means, null)).Body, StringComparison.Ordinal);
        await Bench.UntilAsync(() => bench.Stub.Sms.Any(sms => sms.To == p1 && sms.Body!.Contains("a été stoppée", StringComparison.Ordinal)));
        await Bench.UntilAsync(() => bench.Stub.Emails.Any(email => email.To.Contains(e1) && email.Subject == "Récupération arrêtée"));

        Assert.Equal(HttpStatusCode.Gone, (await StopAsync(bench, p1, code)).Status);
    }

    /// <summary>
    /// BP002-R10: a code request for a contact a pending recovery suspends is answered with the same whole response as one
    /// for a kept contact, another account's and one no account holds: the suspension is told only after a correct code.
    /// </summary>
    [Fact]
    public async Task BP002_R10_ACodeRequestForASuspendedContactIsAnsweredAsAnyOther()
    {
        await using var bench = await Bench.StartAsync(database, day: 2);
        var (p1, e1, other) = (Phone(), Email(), Phone());
        var account = await bench.SeedAsync(p1, e1);
        await bench.SeedAsync(other);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, e1), p1)).Status);

        var suspended = await AskCodeAsync(bench, p1);

        Assert.Equal(HttpStatusCode.Accepted, suspended.Status);
        foreach (var contact in new[] { e1, other, Phone() })
            Assert.Equal(suspended.Snapshot, (await AskCodeAsync(bench, contact)).Snapshot);
        // And once more, refused alike: too early.
        var early = await AskCodeAsync(bench, p1);
        Assert.Equal(HttpStatusCode.TooManyRequests, early.Status);
        Assert.Equal(early.Snapshot, (await AskCodeAsync(bench, other)).Snapshot);
    }

    /// <summary>
    /// contract.md §3.1, §4: a wrong, an expired and a locked code are answered as at sign-in, with the same whole response
    /// for a suspended contact, a kept one, another account's and one no account holds; each wrong code is counted, and the
    /// recovery goes on.
    /// </summary>
    [Fact]
    public async Task AWrongAnExpiredAndALockedCodeAreAnsweredTheSameForEveryContact()
    {
        await using var bench = await Bench.StartAsync(database, day: 3);
        var (p1, e1, other, free) = (Phone(), Email(), Email(), Phone());
        var account = await bench.SeedAsync(p1, e1);
        await bench.SeedAsync(other);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, e1), p1)).Status);
        string[] contacts = [p1, e1, other, free];
        var codes = new Dictionary<string, string>();
        foreach (var contact in contacts)
            codes[contact] = await CodeAsync(bench, contact);

        var wrong = await SameForEachAsync(contact => StopAsync(bench, contact, Other(codes[contact])));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "code"), (wrong.Status, Assert.Single(ErrorFields(wrong.Body))));
        Assert.Equal(["false|1"], await CodeStateAsync(bench, p1));

        bench.Clock.Advance(TimeSpan.FromMinutes(10));
        var expired = await SameForEachAsync(contact => StopAsync(bench, contact, codes[contact]));
        Assert.Equal(HttpStatusCode.Gone, expired.Status);

        for (var attempt = 0; attempt < 8; attempt++)
            await SameForEachAsync(contact => StopAsync(bench, contact, Other(codes[contact])));
        var locked = await SameForEachAsync(contact => StopAsync(bench, contact, Other(codes[contact])));
        Assert.Equal((HttpStatusCode.TooManyRequests, "900", TooMany), (locked.Status, locked.RetryAfter, Title(locked.Body)));
        Assert.Equal(["pending|-|-"], await RecoveriesOfAsync(bench, account));
        Assert.Empty(await ToldAsync(bench, account));

        async Task<AnonymousAnswer> SameForEachAsync(Func<string, Task<AnonymousAnswer>> stop)
        {
            var first = await stop(contacts[0]);
            foreach (var contact in contacts.Skip(1))
                Assert.Equal(first.Snapshot, (await stop(contact)).Snapshot);
            return first;
        }
    }

    /// <summary>A contact that cannot be read and a code that is not 8 digits are 422 on their fields; a body that cannot be read is 400 with no body.</summary>
    [Fact]
    public async Task ABodyAtFaultIsRefusedAndTouchesNothing()
    {
        await using var bench = await Bench.StartAsync(database, day: 4);
        var p1 = Phone();

        var both = await StopAsync(bench, "not a contact", "12");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, both.Status);
        Assert.Equal(["code", "contact"], ErrorFields(both.Body).Order(StringComparer.Ordinal));
        Assert.Equal(["contact"], ErrorFields((await StopAsync(bench, null, "12345678")).Body));
        Assert.Equal(["code"], ErrorFields((await StopAsync(bench, p1, null)).Body));

        foreach (var content in new HttpContent[]
                 {
                     new StringContent("{", Encoding.UTF8, "application/json"),
                     new StringContent("[]", Encoding.UTF8, "application/json"),
                     new StringContent("""{"contact":1,"code":"12345678"}""", Encoding.UTF8, "application/json"),
                     new StringContent("contact=x", Encoding.UTF8, "text/plain"),
                 })
        {
            var refused = await PostAsync(bench, PersonRequests.SignInStops, content);
            Assert.Equal((HttpStatusCode.BadRequest, ""), (refused.Status, refused.Body));
        }

        Assert.Empty(await bench.ChallengeRowsAsync(p1));
    }

    /// <summary>
    /// 409 "There is no recovery to stop." after the correct code of a contact nothing suspends: one no account holds, one of
    /// an account without a recovery, and one the pending recovery keeps. The code is not used, its failures return to zero
    /// as at sign-in, and the recovery goes on.
    /// </summary>
    [Fact]
    public async Task ACorrectCodeOfAContactNoRecoverySuspendsIsRefusedAndNotUsed()
    {
        await using var bench = await Bench.StartAsync(database, day: 5);
        var (p1, e1, other, free) = (Phone(), Email(), Email(), Phone());
        var account = await bench.SeedAsync(p1, e1);
        await bench.SeedAsync(other);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, e1), p1)).Status);
        var before = await RowsAsync(bench, account, e1);

        string? snapshot = null;
        foreach (var contact in new[] { free, other, e1 })
        {
            var code = await CodeAsync(bench, contact);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await StopAsync(bench, contact, Other(code))).Status);

            var refused = await StopAsync(bench, contact, code);

            Assert.Equal((HttpStatusCode.Conflict, NothingToStop), (refused.Status, Title(refused.Body)));
            Assert.Equal(snapshot ??= refused.Snapshot, refused.Snapshot);
            Assert.Equal(["false|0"], await CodeStateAsync(bench, contact));
        }

        Assert.Equal(before, await RowsAsync(bench, account, e1));
    }

    /// <summary>
    /// ADR-ARCH-049 decision 6: a recovery that took effect after P1's code was sent is 409 "The recovery has already taken
    /// effect.", the code not used. A code sent after the effect finds nothing to stop: P1 is then any contact no account holds.
    /// </summary>
    [Fact]
    public async Task ARecoveryThatTookEffectMeanwhileIsAnsweredAsSuch()
    {
        await using var bench = await Bench.StartAsync(database, day: 6);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, e1), p1)).Status);
        bench.Clock.Advance(TimeSpan.FromDays(7) - TimeSpan.FromMinutes(1));
        var code = await CodeAsync(bench, p1);
        bench.Clock.Advance(TimeSpan.FromMinutes(1));
        await TakeEffectAsync(bench, account, p1);
        bench.Clock.Advance(TimeSpan.FromMinutes(1));

        var refused = await StopAsync(bench, p1, code);

        Assert.Equal((HttpStatusCode.Conflict, AlreadyTookEffect), (refused.Status, Title(refused.Body)));
        Assert.Equal(["false|0"], await CodeStateAsync(bench, p1));
        Assert.Empty(await ToldAsync(bench, account));

        var later = await StopAsync(bench, p1, await CodeAsync(bench, p1));
        Assert.Equal((HttpStatusCode.Conflict, NothingToStop), (later.Status, Title(later.Body)));
    }

    /// <summary>A recovery past its due instant whose effect has not run is still pending, so still stopped (ADR-ARCH-049 decision 6).</summary>
    [Fact]
    public async Task ADR_ARCH_049_Decision6_ARecoveryDueButNotYetTakenIsStillStopped()
    {
        await using var bench = await Bench.StartAsync(database, day: 7);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, e1), p1)).Status);
        bench.Clock.Advance(TimeSpan.FromDays(7) + TimeSpan.FromMinutes(1));

        Assert.Equal(HttpStatusCode.NoContent, (await StopAsync(bench, p1, await CodeAsync(bench, p1))).Status);

        Assert.Equal(["stopped|true|$anonymous"], await RecoveriesOfAsync(bench, account));
    }

    /// <summary>Each session of the database, by its identifier and its status.</summary>
    private static Task<List<string>> SessionsAsync(Bench bench) =>
        bench.ReadAsync("select id::text || status from identity.authorizations order by 1");
}
