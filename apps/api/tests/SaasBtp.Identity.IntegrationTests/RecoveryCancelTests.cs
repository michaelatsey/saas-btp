using static SaasBtp.Identity.IntegrationTests.ContactAdditionTests;
using static SaasBtp.Identity.IntegrationTests.RecoveryEndings;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// Cancelling a recovery signed in with a contact it keeps (TSK-7; contract.md §3.2; BP002-R11; ADR-ARCH-049 decisions 2
/// and 6; #283), <c>DELETE /api/v1/me/recoveries/pending</c>, and the wait a stop and a cancel put before the next request
/// (ADR-ARCH-056 decisions 1 and 5), on the identity host's real pipeline and PostgreSQL, with the bench of
/// <see cref="ContactAdditionTests"/>.
/// </summary>
public sealed class RecoveryCancelTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string NotKept = "The recovery must be cancelled with a contact it keeps.";

    private const string NothingToCancel = "There is no recovery to cancel.";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// BP002-AC-45: Awa, who asked the recovery with E1, cancels it: 204 with no body, the recovery ended as cancelled by
    /// her, P1 and E1 told, the recovery's notices ended, and P1's code stops nothing more, since P1 is suspended no more.
    /// </summary>
    [Fact]
    public async Task BP002_AC_45_TheRequesterCancelsAndEveryContactIsTold()
    {
        await using var bench = await Bench.StartAsync(database, day: 1);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        var awa = await bench.SignInAsync(account, e1);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, awa, p1)).Status);

        var cancelled = await CancelAsync(bench, awa);

        Assert.Equal((HttpStatusCode.NoContent, ""), (cancelled.Status, cancelled.Body));
        Assert.Equal([$"cancelled|true|{account:D}"], await RecoveriesOfAsync(bench, account));
        Assert.Equal(new[] { "recovery_cancelled|" + p1, "recovery_cancelled|" + e1 }.Order(StringComparer.Ordinal), await ToldAsync(bench, account));
        Assert.Equal(["true"], await NoticesEndedAsync(bench, account));
        Assert.Contains("\"recovery\":null", (await bench.SendAsync(awa, HttpMethod.Get, PersonRequests.Means, null)).Body, StringComparison.Ordinal);
        await Bench.UntilAsync(() => bench.Stub.Sms.Any(sms => sms.To == p1 && sms.Body!.Contains("a été annulée", StringComparison.Ordinal)));
        await Bench.UntilAsync(() => bench.Stub.Emails.Any(email => email.To.Contains(e1) && email.Subject == "Récupération annulée"));

        var stop = await StopAsync(bench, p1, await CodeAsync(bench, p1));
        Assert.Equal((HttpStatusCode.Conflict, "There is no recovery to stop."), (stop.Status, Title(stop.Body)));
    }

    /// <summary>ADR-ARCH-049 decision 2: any session signed in with a kept contact cancels, not only the requesting one.</summary>
    [Fact]
    public async Task ADR_ARCH_049_Decision2_ASessionOfAnotherKeptContactCancels()
    {
        await using var bench = await Bench.StartAsync(database, day: 2);
        var (p1, e1, e2) = (Phone(), Email(), Email());
        var account = await bench.SeedAsync(p1, e1, e2);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, e1), p1)).Status);

        Assert.Equal(HttpStatusCode.NoContent, (await CancelAsync(bench, await bench.SignInAsync(account, e2))).Status);

        // The wait is the requesting contact's, not the cancelling one's.
        Assert.Equal(["1|01:00:00"], await WaitAsync(bench, e1));
        Assert.Empty(await WaitAsync(bench, e2));
    }

    /// <summary>
    /// 403 for a session signed in with the contact the recovery removes, and for one whose contact the account holds no
    /// more: nothing is written, so the recovery goes on and its notices are still sent again.
    /// </summary>
    [Fact]
    public async Task ASessionOfAContactTheRecoveryDoesNotKeepIsRefusedAndWritesNothing()
    {
        await using var bench = await Bench.StartAsync(database, day: 3);
        var (p1, e1, gone) = (Phone(), Email(), Email());
        var account = await bench.SeedAsync(p1, e1, gone);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, e1), p1)).Status);
        var (removed, left) = (await bench.SignInAsync(account, p1), await bench.SignInAsync(account, gone));
        await bench.ExecuteAsync("delete from identity.contacts where account_id = @id and value = @v", ("id", account), ("v", gone));
        var before = await RowsAsync(bench, account, e1);

        foreach (var person in new[] { removed, left })
        {
            var refused = await CancelAsync(bench, person);
            Assert.Equal((HttpStatusCode.Forbidden, NotKept), (refused.Status, Title(refused.Body)));
        }

        Assert.Equal(before, await RowsAsync(bench, account, e1));
        Assert.Equal(["false"], await NoticesEndedAsync(bench, account));
    }

    /// <summary>
    /// 404 when nothing is pending: no recovery ever, one already cancelled, one already stopped. Without a session, 401.
    /// </summary>
    [Fact]
    public async Task WithNothingPendingThereIsNothingToCancel()
    {
        await using var bench = await Bench.StartAsync(database, day: 4);
        var (p1, p2, e1) = (Phone(), Phone(), Email());
        var account = await bench.SeedAsync(p1, p2, e1);
        var awa = await bench.SignInAsync(account, e1);
        (await bench.Person.SendAsync(HttpMethod.Delete, PersonRequests.PendingRecovery)).AssertBare401();

        await AssertNothingAsync(awa);
        Assert.Empty(await WaitAsync(bench, e1));

        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, awa, p1)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await CancelAsync(bench, awa)).Status);
        await AssertNothingAsync(awa);

        var other = await bench.SignInAsync(account, p2);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, other, p1)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await StopAsync(bench, p1, await CodeAsync(bench, p1))).Status);
        await AssertNothingAsync(other);

        async Task AssertNothingAsync(Signed person)
        {
            var refused = await CancelAsync(bench, person);
            Assert.Equal((HttpStatusCode.NotFound, NothingToCancel), (refused.Status, Title(refused.Body)));
        }
    }

    /// <summary>
    /// ADR-ARCH-049 decision 6: once the requester's recovery took effect, their cancel is 409 "The recovery has already taken
    /// effect."; for a session of another contact, which did not ask it, there is no recovery to cancel.
    /// </summary>
    [Fact]
    public async Task AfterTheRequestersRecoveryTookEffectTheCancelSaysSo()
    {
        await using var bench = await Bench.StartAsync(database, day: 5);
        var (p1, e1, e2) = (Phone(), Email(), Email());
        var account = await bench.SeedAsync(p1, e1, e2);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, e1), p1)).Status);
        bench.Clock.Advance(TimeSpan.FromDays(7));
        await TakeEffectAsync(bench, account, p1);
        var before = await RowsAsync(bench, account, e1);

        var late = await CancelAsync(bench, await bench.SignInAsync(account, e1));
        var another = await CancelAsync(bench, await bench.SignInAsync(account, e2));

        Assert.Equal((HttpStatusCode.Conflict, AlreadyTookEffect), (late.Status, Title(late.Body)));
        Assert.Equal((HttpStatusCode.NotFound, NothingToCancel), (another.Status, Title(another.Body)));
        Assert.Equal(before, await RowsAsync(bench, account, e1));
    }

    /// <summary>
    /// ADR-ARCH-056 decisions 1 and 5: after each stop or cancel, the next request through the requesting contact waits 1 h,
    /// then 2, 4, 8, 16 and never more than 24; it is 429 with the seconds left, and accepted at the wait's end. A request
    /// through another contact does not wait.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_056_Decision1_EachStopAndCancelDoublesTheWaitUpToADay()
    {
        await using var bench = await Bench.StartAsync(database, day: 6);
        var (p1, p2, e1) = (Phone(), Phone(), Email());
        var account = await bench.SeedAsync(p1, p2, e1);

        var stopping = true;
        foreach (var hours in new[] { 1, 2, 4, 8, 16, 24, 24 })
        {
            await EndOneAsync(bench, account, p1, e1, stopping);
            stopping = !stopping;

            var refused = await AskAsync(bench, await bench.SignInAsync(account, e1), p1);
            Assert.Equal((HttpStatusCode.TooManyRequests, "Too many attempts."), (refused.Status, Title(refused.Body)));
            Assert.Equal((hours * 3600).ToString(System.Globalization.CultureInfo.InvariantCulture), refused.RetryAfter);
            bench.Clock.Advance(TimeSpan.FromHours(hours) - TimeSpan.FromSeconds(1));
            Assert.Equal("1", (await AskAsync(bench, await bench.SignInAsync(account, e1), p1)).RetryAfter);
            bench.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        await EndOneAsync(bench, account, p1, e1, stopping);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, p2), p1)).Status);
    }

    /// <summary>
    /// ADR-ARCH-056 decision 1: the wait returns to none 30 days after the last stop or cancel. A cancel a minute before
    /// still doubles the stored count; one 30 days after the last waits one hour again, the wait's row still stored.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_056_Decision1_TheWaitStartsAgainThirtyDaysAfterTheLastStopOrCancel()
    {
        await using var bench = await Bench.StartAsync(database, day: 7);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        await EndOneAsync(bench, account, p1, e1, stopping: false);
        Assert.Equal(["1|01:00:00"], await WaitAsync(bench, e1));

        bench.Clock.Advance(TimeSpan.FromDays(30) - TimeSpan.FromMinutes(1));
        await EndOneAsync(bench, account, p1, e1, stopping: false);
        Assert.Equal(["2|02:00:00"], await WaitAsync(bench, e1));

        bench.Clock.Advance(TimeSpan.FromDays(30));
        await EndOneAsync(bench, account, p1, e1, stopping: true);
        Assert.Equal(["1|01:00:00"], await WaitAsync(bench, e1));
        Assert.Equal("3600", (await AskAsync(bench, await bench.SignInAsync(account, e1), p1)).RetryAfter);
    }

    /// <summary>Asks, signed in with <paramref name="requester"/>, a recovery that removes <paramref name="removed"/>, and stops or cancels it at once.</summary>
    private static async Task EndOneAsync(Bench bench, Guid account, string removed, string requester, bool stopping)
    {
        var person = await bench.SignInAsync(account, requester);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, person, removed)).Status);
        var status = stopping
            ? (await StopAsync(bench, removed, await CodeAsync(bench, removed))).Status
            : (await CancelAsync(bench, person)).Status;
        Assert.Equal(HttpStatusCode.NoContent, status);
    }
}
