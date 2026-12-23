using System.Text.RegularExpressions;
using Microsoft.AspNetCore.TestHost;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// Adding a contact while signed in, on the identity host's real pipeline and PostgreSQL (TSK-3; contract.md
/// §3.2, §4, §9; #276): <c>POST /api/v1/me/codes</c> and <c>POST /api/v1/me/contacts</c>, with the providers
/// (<see cref="ProviderStub"/>), Siteverify's HTTP client (a token beginning <c>pass</c> passes, <c>down</c>
/// fails Siteverify, any other is refused), the per-IP limit and the clock replaced.
/// </summary>
public sealed partial class ContactAdditionTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string Codes = "/api/v1/me/codes";

    private const string Contacts = "/api/v1/me/contacts";

    private const string Hostname = "id.example.test";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// BP002-AC-03, the host's part: an account created with one contact asks for E1's code with a token
    /// Turnstile passes, then adds E1 with it: it holds both, confirmed (contract.md §9).
    /// </summary>
    [Fact]
    public async Task BP002_AC_03_AnAccountAsksForANewContactsCodeAndHoldsItConfirmedOnceAdded()
    {
        await using var bench = await Bench.StartAsync(database, day: 1);
        var awa = await bench.SignInAsync(Phone());
        var e1 = Email();

        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, e1, Pass())).Status);
        var added = await bench.AddAsync(awa, e1, bench.LastCodeTo(e1));

        Assert.Equal(HttpStatusCode.Created, added.Status);
        using (var body = JsonDocument.Parse(added.Body))
        {
            Assert.Equal("email", body.RootElement.GetProperty("kind").GetString());
            Assert.Equal(e1, body.RootElement.GetProperty("value").GetString());
        }

        Assert.Null(added.Location);
        Assert.Equal([awa.Contact, e1], (await bench.ContactsOfAsync(awa.Account)).Order(StringComparer.Ordinal));
        Assert.Equal(["true"], await bench.ReadAsync("select (confirmed_at is not null)::text from identity.contacts where value = @v", ("v", e1)));
        Assert.Equal(["true"], await bench.ReadAsync("select coalesce(live_used, false)::text from identity.code_challenges where normalized_value = @v", ("v", Normalized(e1))));
        Assert.Equal(["true"], await bench.ReadAsync("select (updated_at is not null and updated_by = @by)::text from identity.accounts where id = @id", ("by", awa.Account.ToString("D")), ("id", awa.Account)));
    }

    /// <summary>
    /// BP002-AC-22: signed in with P1 only, E1 added; P1 receives the "Contact added" SMS with the operator's
    /// contact information, and E1 receives no notice.
    /// </summary>
    [Fact]
    public async Task BP002_AC_22_TheFormerContactIsNotifiedWithTheOperatorsContactInformation()
    {
        await using var bench = await Bench.StartAsync(database, day: 2);
        var awa = await bench.SignInAsync(Phone());
        var e1 = Email();

        await bench.RequestCodeAsync(awa, e1, Pass());
        Assert.Equal(HttpStatusCode.Created, (await bench.AddAsync(awa, e1, bench.LastCodeTo(e1))).Status);

        var notice = Assert.Single(await bench.NoticeSmsEventuallyAsync(awa.Contact));
        Assert.Contains("a été ajouté à votre compte", notice.Body, StringComparison.Ordinal);
        Assert.Contains("a***@example.ci", notice.Body, StringComparison.Ordinal);
        Assert.Contains("operateur@saasbtp.ci", notice.Body, StringComparison.Ordinal);
        Assert.Contains("+2252722204000", notice.Body, StringComparison.Ordinal);
        Assert.Single(bench.Stub.Emails, email => email.To.Contains(e1));
        Assert.Equal(["contact_added|" + awa.Contact], await bench.NoticesOfAsync(awa.Account));
    }

    /// <summary>BP002-AC-22, an account of two contacts adding a third: one notice to each former contact, none to the new one.</summary>
    [Fact]
    public async Task BP002_AC_22_EachFormerContactIsNotifiedOnceAndTheNewOneNot()
    {
        await using var bench = await Bench.StartAsync(database, day: 3);
        var p1 = Phone();
        var e0 = Email();
        var awa = await bench.SignInAsync(p1, e0);
        var e1 = Email();

        await bench.RequestCodeAsync(awa, e1, Pass());
        Assert.Equal(HttpStatusCode.Created, (await bench.AddAsync(awa, e1, bench.LastCodeTo(e1))).Status);

        Assert.Equal(
            new[] { "contact_added|" + e0, "contact_added|" + p1 }.Order(StringComparer.Ordinal),
            (await bench.NoticesOfAsync(awa.Account)).Order(StringComparer.Ordinal));
        Assert.Single(await bench.NoticeSmsEventuallyAsync(p1));
        await Bench.UntilAsync(() => bench.Stub.Emails.Any(email => email.To.Contains(e0) && email.Subject == "Contact ajouté"));
        Assert.Single(bench.Stub.Emails, email => email.To.Contains(e0));
        var toE1 = Assert.Single(bench.Stub.Emails, email => email.To.Contains(e1));
        Assert.Equal("Votre code", toE1.Subject);
    }

    /// <summary>
    /// BP002-AC-24: Koffi holds E1. Awa's code requests for E1 and for an unheld E2 give the same whole response,
    /// for 403 (no token, a refused token), for 202 and for the interval's 429; with E1's correct code she is
    /// told E1 belongs to another account, and neither account changes.
    /// </summary>
    [Fact]
    public async Task BP002_AC_24_AnotherAccountsContactAnswersAsAnUnheldOneUntilItsCorrectCodeThen409()
    {
        await using var bench = await Bench.StartAsync(database, day: 4);
        var e1 = Email();
        var koffi = await bench.SeedAsync(e1);
        var awa = await bench.SignInAsync(Phone());
        var e2 = Email();

        foreach (var token in new[] { null, "fail-" + Guid.NewGuid().ToString("N") })
        {
            var forbidden = await bench.SnapshotAsync(awa, e1, token);
            Assert.StartsWith("403", forbidden, StringComparison.Ordinal);
            Assert.Equal(await bench.SnapshotAsync(awa, e2, token), forbidden);
        }

        var accepted = await bench.SnapshotAsync(awa, e1, Pass());
        Assert.StartsWith("202", accepted, StringComparison.Ordinal);
        Assert.Equal(await bench.SnapshotAsync(awa, e2, Pass()), accepted);
        bench.Clock.Advance(TimeSpan.FromSeconds(1));
        var interval = await bench.SnapshotAsync(awa, e1, Pass());
        Assert.StartsWith("429", interval, StringComparison.Ordinal);
        Assert.Contains("Retry-After: 59\n", interval, StringComparison.Ordinal);
        Assert.Equal(await bench.SnapshotAsync(awa, e2, Pass()), interval);

        var before = await bench.Person.SnapshotAsync();
        var refused = await bench.AddAsync(awa, e1, bench.LastCodeTo(e1));

        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        using (var problem = JsonDocument.Parse(refused.Body))
            Assert.Equal("The contact belongs to another account.", problem.RootElement.GetProperty("title").GetString());
        Assert.Equal(before, await bench.Person.SnapshotAsync());
        Assert.Equal([e1], await bench.ContactsOfAsync(koffi));
        Assert.Empty(await bench.NoticesOfAsync(awa.Account));
        Assert.Empty(await bench.NoticesOfAsync(koffi));
    }

    /// <summary>
    /// A wrong, replaced, expired or locked code is answered 422, 410, 410 and 429 as at sign-in, the same whole
    /// response for an unheld contact and for another account's contact; a wrong code is counted, and no
    /// account changes.
    /// </summary>
    [Fact]
    public async Task WrongReplacedExpiredAndLockedCodesAnswerTheSameForAnUnheldContactAndAnotherAccounts()
    {
        await using var bench = await Bench.StartAsync(database, day: 5);
        var e1 = Email();
        await bench.SeedAsync(e1);
        var awa = await bench.SignInAsync(Phone());
        var e2 = Email();
        await bench.RequestCodeAsync(awa, e1, Pass());
        await bench.RequestCodeAsync(awa, e2, Pass());
        var (first1, first2) = (bench.LastCodeTo(e1), bench.LastCodeTo(e2));
        var before = await bench.AccountsAsync();

        var wrong = await bench.AddSnapshotAsync(awa, e1, Other(first1));
        Assert.StartsWith("422", wrong, StringComparison.Ordinal);
        Assert.Contains("The code is wrong.", wrong, StringComparison.Ordinal);
        Assert.Equal(await bench.AddSnapshotAsync(awa, e2, Other(first2)), wrong);
        Assert.Equal(["1"], await bench.FailuresAsync(e1));
        Assert.Equal(["1"], await bench.FailuresAsync(e2));

        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        await bench.RequestCodeAsync(awa, e1, Pass());
        await bench.RequestCodeAsync(awa, e2, Pass());
        var replaced = await bench.AddSnapshotAsync(awa, e1, first1);
        Assert.StartsWith("410", replaced, StringComparison.Ordinal);
        Assert.Contains("The code has expired.", replaced, StringComparison.Ordinal);
        Assert.Equal(await bench.AddSnapshotAsync(awa, e2, first2), replaced);

        var (second1, second2) = (bench.LastCodeTo(e1), bench.LastCodeTo(e2));
        bench.Clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));
        awa = await bench.SignInAsync(awa.Account, awa.Contact);
        var expired = await bench.AddSnapshotAsync(awa, e1, second1);
        Assert.StartsWith("410", expired, StringComparison.Ordinal);
        Assert.Equal(await bench.AddSnapshotAsync(awa, e2, second2), expired);

        string? locked = null;
        for (var attempt = 0; attempt < 12 && locked is null; attempt++)
        {
            var one = await bench.AddSnapshotAsync(awa, e1, Other(second1));
            Assert.Equal(await bench.AddSnapshotAsync(awa, e2, Other(second2)), one);
            if (one.StartsWith("429", StringComparison.Ordinal))
                locked = one;
        }

        Assert.NotNull(locked);
        Assert.Contains("Retry-After: 900\n", locked, StringComparison.Ordinal);
        Assert.Contains("Too many attempts.", locked, StringComparison.Ordinal);
        Assert.Equal(before, await bench.AccountsAsync());
        Assert.Empty(await bench.NoticesOfAsync(awa.Account));
    }

    /// <summary>
    /// A contact the caller's account already holds: 201 with the contact as held, nothing written but the
    /// failure count's return to zero, no notice, and the code not used (the maintainer's direction on #276).
    /// </summary>
    [Fact]
    public async Task AContactTheAccountHoldsIsAnswered201AndTheCodeIsNotUsed()
    {
        await using var bench = await Bench.StartAsync(database, day: 6);
        var awa = await bench.SignInAsync(Phone());

        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, awa.Contact, null)).Status);
        var code = bench.LastCodeTo(awa.Contact);
        Assert.Equal((HttpStatusCode)422, (await bench.AddAsync(awa, awa.Contact, Other(code))).Status);
        Assert.Equal(["1"], await bench.FailuresAsync(awa.Contact));
        var before = await bench.Person.SnapshotAsync();

        var held = await bench.AddAsync(awa, awa.Contact, code);

        Assert.Equal(HttpStatusCode.Created, held.Status);
        using (var body = JsonDocument.Parse(held.Body))
            Assert.Equal(awa.Contact, body.RootElement.GetProperty("value").GetString());
        Assert.Equal(before, await bench.Person.SnapshotAsync());
        Assert.Equal(["0"], await bench.FailuresAsync(awa.Contact));
        Assert.Equal(["false"], await bench.ReadAsync("select live_used::text from identity.code_challenges where normalized_value = @v", ("v", awa.Contact)));
        Assert.Empty(await bench.NoticesOfAsync(awa.Account));
    }

    /// <summary>
    /// A held contact's code needs no Turnstile token and is counted in the day's ceiling; at it, 429 until
    /// midnight UTC, nothing sent; a token sent with a held contact is never verified, and leaves no row.
    /// </summary>
    [Fact]
    public async Task AHeldContactsCodeNeedsNoTokenAndIsCountedInTheCeiling()
    {
        await using var bench = await Bench.StartAsync(database, day: 7, ceilings: ("Sms", "2"));
        var p1 = Phone();
        var awa = await bench.SignInAsync(p1);

        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, p1, null)).Status);
        Assert.Equal(["1"], await bench.DayCountAsync("sms"));
        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        var token = Pass();
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, p1, token)).Status);
        Assert.Equal(0, bench.Siteverify.Calls);
        Assert.Empty(await bench.TokenRowsAsync(token));
        Assert.Equal(["2"], await bench.DayCountAsync("sms"));

        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        var sent = bench.Stub.Requests.Count;
        var refused = await bench.RequestCodeAsync(awa, p1, null);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.Status);
        var midnight = new DateTimeOffset(bench.Clock.Now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
        Assert.Equal(((int)Math.Ceiling((midnight - bench.Clock.Now).TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture), refused.RetryAfter);
        Assert.Equal(sent, bench.Stub.Requests.Count);
        Assert.Equal(["2"], await bench.DayCountAsync("sms"));
    }

    /// <summary>
    /// The check before Siteverify writes nothing: a held contact's request carrying a token, refused at the
    /// ceiling, for a contact with no challenge row before, leaves no challenge row and no token row, and
    /// Siteverify is not called.
    /// </summary>
    [Fact]
    public async Task TheCheckBeforeSiteverifyIsRolledBackAndWritesNothing()
    {
        await using var bench = await Bench.StartAsync(database, day: 8, ceilings: ("Email", "1"));
        var e0 = Email();
        var awa = await bench.SignInAsync(Phone(), e0);
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, Email(), Pass())).Status);
        Assert.Empty(await bench.ChallengeRowsAsync(e0));
        var token = Pass();
        var calls = bench.Siteverify.Calls;

        var refused = await bench.RequestCodeAsync(awa, e0, token);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.Status);
        Assert.Equal(calls, bench.Siteverify.Calls);
        Assert.Empty(await bench.ChallengeRowsAsync(e0));
        Assert.Empty(await bench.TokenRowsAsync(token));
    }

    /// <summary>
    /// A contact the caller's account does not hold: a missing token, a token Siteverify refuses, Siteverify
    /// failing and a token accepted before give 403 "The check failed. Try again.", send nothing, count
    /// nothing and leave no challenge row (ADR-ARCH-055 decisions 1 and 4).
    /// </summary>
    [Fact]
    public async Task ANewContactWithoutAPassingTokenIs403AndTakesNothing()
    {
        await using var bench = await Bench.StartAsync(database, day: 9);
        var awa = await bench.SignInAsync(Phone());
        var e1 = Email();
        var repeated = Pass();
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, Email(), repeated)).Status);
        var sent = bench.Stub.Requests.Count;
        var count = await bench.DayCountAsync("email");

        foreach (var token in new[] { null, "fail-" + Guid.NewGuid().ToString("N"), "down-" + Guid.NewGuid().ToString("N"), repeated })
        {
            var answer = await bench.RequestCodeAsync(awa, e1, token);

            Assert.Equal(HttpStatusCode.Forbidden, answer.Status);
            using var problem = JsonDocument.Parse(answer.Body);
            Assert.Equal("The check failed. Try again.", problem.RootElement.GetProperty("title").GetString());
        }

        Assert.Equal(sent, bench.Stub.Requests.Count);
        Assert.Equal(count, await bench.DayCountAsync("email"));
        Assert.Empty(await bench.ChallengeRowsAsync(e1));
    }

    /// <summary>
    /// A new contact's request refused by the ceiling: 429 with <c>Retry-After</c>, nothing sent or counted, no
    /// challenge row left for a contact that had none, the token's acceptance committed.
    /// </summary>
    [Fact]
    public async Task ACeilingRefusalOfANewContactLeavesNoChallengeRowAndCommitsTheToken()
    {
        await using var bench = await Bench.StartAsync(database, day: 10, ceilings: ("Email", "1"));
        var awa = await bench.SignInAsync(Phone());
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, Email(), Pass())).Status);
        var sent = bench.Stub.Requests.Count;
        var (e1, token) = (Email(), Pass());

        var refused = await bench.RequestCodeAsync(awa, e1, token);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.Status);
        Assert.NotNull(refused.RetryAfter);
        Assert.Empty(await bench.ChallengeRowsAsync(e1));
        Assert.Single(await bench.TokenRowsAsync(token));
        Assert.Equal(sent, bench.Stub.Requests.Count);
        Assert.Equal(["1"], await bench.DayCountAsync("email"));
    }

    /// <summary>
    /// A new contact's request refused by the per-IP limit: 429 with <c>Retry-After</c>, nothing sent, no
    /// challenge row left for a contact that had none, the token's acceptance committed.
    /// </summary>
    [Fact]
    public async Task APerIpRefusalOfANewContactLeavesNoChallengeRowAndCommitsTheToken()
    {
        await using var bench = await Bench.StartAsync(database, day: 11);
        var awa = await bench.SignInAsync(Phone());
        var other = Email();
        for (var request = 0; request < 100; request++)
            Assert.NotEqual(HttpStatusCode.InternalServerError, await bench.SignInCodeAsync(other));
        var sent = bench.Stub.Requests.Count;
        var (e1, token) = (Email(), Pass());

        var refused = await bench.RequestCodeAsync(awa, e1, token);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.Status);
        Assert.NotNull(refused.RetryAfter);
        Assert.Empty(await bench.ChallengeRowsAsync(e1));
        Assert.Single(await bench.TokenRowsAsync(token));
        Assert.Equal(sent, bench.Stub.Requests.Count);
    }

    /// <summary>A contact's empty challenge row that existed before a refused signed-in request stays.</summary>
    [Fact]
    public async Task AChallengeRowThatExistedBeforeARefusalStays()
    {
        await using var bench = await Bench.StartAsync(database, day: 12, ceilings: ("Email", "1"));
        var awa = await bench.SignInAsync(Phone());
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, Email(), Pass())).Status);
        var e1 = Email();
        await bench.SeedEmptyChallengeAsync(e1);
        var row = await bench.ChallengeRowsAsync(e1);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await bench.RequestCodeAsync(awa, e1, Pass())).Status);

        Assert.Equal(row, await bench.ChallengeRowsAsync(e1));
    }

    /// <summary>
    /// A sign-in code request waiting on the challenge row a refused signed-in request inserted gets its own
    /// answer once that row is deleted, not 500.
    /// </summary>
    [Fact]
    public async Task ARequestWaitingOnARowARefusalDeletesGetsItsOwnAnswer()
    {
        const string application = "contact-addition-waiter";
        await using var bench = await Bench.StartAsync(database, day: 13, ceilings: ("Email", "1"), application: application);
        var awa = await bench.SignInAsync(Phone());
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, Email(), Pass())).Status);
        var e1 = Email();
        HeldLocks? account = null;
        bench.Siteverify.Calling = async () =>
            account = await bench.Person.HoldAsync("select id from identity.accounts where id = @id for update", ("id", awa.Account));

        var refused = bench.RequestCodeAsync(awa, e1, Pass());
        await bench.Person.WaitingAsync(application, 1);
        bench.Siteverify.Calling = null;
        var waiting = bench.SignInCodeTaskAsync(e1);
        await bench.Person.WaitingAsync(application, 2);
        await account!.DisposeAsync();

        Assert.Equal(HttpStatusCode.TooManyRequests, (await refused).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, await waiting);
        Assert.Single(await bench.ChallengeRowsAsync(e1));
    }

    /// <summary>
    /// Siteverify failing answers the same whole 403 for another account's contact as for an unheld one, and
    /// sends, counts and writes nothing for either (ADR-ARCH-057 decision 11).
    /// </summary>
    [Fact]
    public async Task AFailingSiteverifyAnswersTheSameWhole403ForAnotherAccountsContactAsForAnUnheldOne()
    {
        await using var bench = await Bench.StartAsync(database, day: 25);
        var e1 = Email();
        await bench.SeedAsync(e1);
        var awa = await bench.SignInAsync(Phone());
        var e2 = Email();
        var sent = bench.Stub.Requests.Count;
        var count = await bench.DayCountAsync("email");
        var rows = await bench.ChallengeRowsAsync(e1);
        var accounts = await bench.AccountsAsync();

        var held = await bench.SnapshotAsync(awa, e1, "down-" + Guid.NewGuid().ToString("N"));
        var calls = bench.Siteverify.Calls;
        var unheld = await bench.SnapshotAsync(awa, e2, "down-" + Guid.NewGuid().ToString("N"));

        Assert.StartsWith("403", held, StringComparison.Ordinal);
        Assert.Equal(unheld, held);
        Assert.True(calls > 0);
        Assert.Equal(2 * calls, bench.Siteverify.Calls);
        Assert.Equal(sent, bench.Stub.Requests.Count);
        Assert.Equal(count, await bench.DayCountAsync("email"));
        Assert.Equal(rows, await bench.ChallengeRowsAsync(e1));
        Assert.Empty(await bench.ChallengeRowsAsync(e2));
        Assert.Equal(accounts, await bench.AccountsAsync());
    }

    /// <summary>
    /// Two first code requests for one new contact at once, each with its own passing token and the ceiling not
    /// reached: one 202 and one 429 with <c>Retry-After</c>, one code sent and one counted (ADR-ARCH-057
    /// decision 11). Both pass Siteverify before either records; the caller's account is then held, so that both
    /// recordings are seen waiting together before it is released.
    /// </summary>
    [Fact]
    public async Task TwoFirstRequestsForANewContactAtOnceAreAnswered202And429AndSendOneCode()
    {
        const string application = "contact-addition-first-requests";
        await using var bench = await Bench.StartAsync(database, day: 26, application: application);
        var awa = await bench.SignInAsync(Phone());
        var e1 = Email();
        var sent = bench.Stub.Requests.Count;
        HeldLocks? account = null;
        var arrived = 0;
        var bothVerified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bench.Siteverify.Calling = async () =>
        {
            if (Interlocked.Increment(ref arrived) == 2)
            {
                account = await bench.Person.HoldAsync("select id from identity.accounts where id = @id for update", ("id", awa.Account));
                bothVerified.SetResult();
            }

            await bothVerified.Task.WaitAsync(Token);
        };

        var first = bench.RequestCodeAsync(awa, e1, Pass());
        var second = bench.RequestCodeAsync(awa, e1, Pass());
        await bench.Person.WaitingAsync(application, 2);
        bench.Siteverify.Calling = null;
        await account!.DisposeAsync();

        var answers = (await Task.WhenAll(first, second)).OrderBy(answer => answer.Status).ToList();
        Assert.Equal(HttpStatusCode.Accepted, answers[0].Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, answers[1].Status);
        Assert.NotNull(answers[1].RetryAfter);
        Assert.Single(bench.Stub.Emails, email => email.To.Contains(e1) && email.Subject == "Votre code");
        Assert.Equal(sent + 1, bench.Stub.Requests.Count);
        Assert.Equal(["1"], await bench.DayCountAsync("email"));
    }

    /// <summary>
    /// A contact not held at the check and held by the caller's account at the recording: the code is recorded
    /// and sent as for a held contact, counted, and the token, which Siteverify passed, is not accepted locally.
    /// </summary>
    [Fact]
    public async Task AContactAddedBetweenTheCheckAndTheRecordingIsAnsweredAsHeldAndItsTokenLeavesNoRow()
    {
        await using var bench = await Bench.StartAsync(database, day: 14);
        var awa = await bench.SignInAsync(Phone());
        var e1 = Email();
        bench.Siteverify.Calling = () => bench.AddContactRowAsync(awa.Account, e1);
        var token = Pass();

        var answer = await bench.RequestCodeAsync(awa, e1, token);

        Assert.Equal(HttpStatusCode.Accepted, answer.Status);
        Assert.Equal(1, bench.Siteverify.Calls);
        Assert.Single(bench.Stub.Emails, email => email.To.Contains(e1));
        Assert.Equal(["1"], await bench.DayCountAsync("email"));
        Assert.Empty(await bench.TokenRowsAsync(token));
    }

    /// <summary>
    /// The session ended once Siteverify passed the token, before the recording: 401 with the bare challenge,
    /// nothing committed, the token's local acceptance rolled back; signed in again, the same token, which the
    /// stand-in Siteverify passes again, is accepted.
    /// </summary>
    [Fact]
    public async Task ASessionEndedBeforeTheRecordingIs401AndRollsTheTokensAcceptanceBack()
    {
        await using var bench = await Bench.StartAsync(database, day: 15);
        var awa = await bench.SignInAsync(Phone());
        var e1 = Email();
        bench.Siteverify.Calling = () => bench.RevokeAsync(awa.Session.Session);
        var token = Pass();

        var ended = await bench.RequestCodeAsync(awa, e1, token);

        ended.AssertBare401();
        Assert.Empty(await bench.TokenRowsAsync(token));
        Assert.Empty(await bench.ChallengeRowsAsync(e1));
        Assert.Equal(["0"], await bench.DayCountAsync("email"));
        Assert.Empty(bench.Stub.Requests);

        bench.Siteverify.Calling = null;
        var again = await bench.SignInAsync(awa.Account, awa.Contact);
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(again, e1, token)).Status);
    }

    /// <summary>
    /// The session ended while the recording waits on its re-read of the session, for a contact the account
    /// does not hold and no token: 401 with the bare challenge, not 403, nothing committed, nothing sent.
    /// </summary>
    [Fact]
    public async Task ASessionEndedAtTheRecordingsReReadIs401Not403()
    {
        const string application = "contact-addition-reread";
        await using var bench = await Bench.StartAsync(database, day: 16, application: application);
        var awa = await bench.SignInAsync(Phone());
        var e1 = Email();

        Task<Answer> answer;
        await using (var revoking = await bench.RevokingAsync(awa.Session.Session))
        {
            answer = bench.RequestCodeAsync(awa, e1, null);
            await bench.Person.WaitingAsync(application, 1);
            await revoking.CommitAsync();
        }

        (await answer).AssertBare401();
        Assert.Empty(await bench.ChallengeRowsAsync(e1));
        Assert.Empty(bench.Stub.Requests);
    }

    /// <summary>
    /// INV-ACCESS-10, a recovery's effect racing an addition (#282): another account takes E1, without its challenge as
    /// an effect does, while the addition waits for its account's row, or for its session's once it has decided to add
    /// it. Answered 409 as a contact another account holds, the code unused, the account unchanged, nobody notified.
    /// </summary>
    [Theory]
    [InlineData("accounts")]
    [InlineData("authorizations")]
    public async Task INV_ACCESS_10_AContactPassedToAnotherAccountMeanwhileIsAnswered409(string heldTable)
    {
        var application = "addition-race-" + Guid.NewGuid().ToString("N")[..8];
        await using var bench = await Bench.StartAsync(database, day: 28, application: application);
        var awa = await bench.SignInAsync(Phone());
        var koffi = await bench.SeedAsync(Phone());
        var e1 = Email();
        await bench.RequestCodeAsync(awa, e1, Pass());
        var code = bench.LastCodeTo(e1);
        var account = await bench.ReadAsync("select u::text from identity.accounts u where id = @id", ("id", awa.Account));

        Task<Answer> adding;
        await using (var holding = await bench.HoldingAsync(heldTable, heldTable == "accounts" ? awa.Account : awa.Session.Session))
        {
            adding = bench.AddAsync(awa, e1, code);
            await bench.Person.WaitingAsync(application, 1);
            await bench.AddContactRowAsync(koffi, e1);
        }

        var answer = await adding;
        Assert.Equal(HttpStatusCode.Conflict, answer.Status);
        Assert.Contains("The contact belongs to another account.", answer.Body, StringComparison.Ordinal);
        Assert.Equal([awa.Contact], await bench.ContactsOfAsync(awa.Account));
        Assert.Equal(account, await bench.ReadAsync("select u::text from identity.accounts u where id = @id", ("id", awa.Account)));
        Assert.Equal(["false"], await bench.ReadAsync("select live_used::text from identity.code_challenges where normalized_value = @v", ("v", Normalized(e1))));
        Assert.Empty(await bench.NoticesOfAsync(awa.Account));
    }

    /// <summary>
    /// The session ended while an addition waits on its re-read of the session: 401 with the bare challenge, no
    /// contact added, no notice, the code unused and its failure count unchanged.
    /// </summary>
    [Fact]
    public async Task ASessionEndedWhileAnAdditionHoldsItsUnitOfWorkIs401AndAddsNothing()
    {
        const string application = "contact-addition-add";
        await using var bench = await Bench.StartAsync(database, day: 17, application: application);
        var awa = await bench.SignInAsync(Phone());
        var e1 = Email();
        await bench.RequestCodeAsync(awa, e1, Pass());
        var code = bench.LastCodeTo(e1);
        await bench.AddAsync(awa, e1, Other(code));
        var challenge = await bench.ChallengeAsync(e1);
        var account = await bench.ReadAsync("select u::text from identity.accounts u where id = @id", ("id", awa.Account));

        Task<Answer> answer;
        await using (var revoking = await bench.RevokingAsync(awa.Session.Session))
        {
            answer = bench.AddAsync(awa, e1, code);
            await bench.Person.WaitingAsync(application, 1);
            await revoking.CommitAsync();
        }

        (await answer).AssertBare401();
        Assert.Equal([awa.Contact], await bench.ContactsOfAsync(awa.Account));
        Assert.Equal(account, await bench.ReadAsync("select u::text from identity.accounts u where id = @id", ("id", awa.Account)));
        Assert.Equal(challenge, await bench.ChallengeAsync(e1));
        Assert.Empty(await bench.NoticesOfAsync(awa.Account));
    }

    /// <summary>
    /// A definite rejection by the provider withdraws the unsent code: answered 500 with no body, and a sign-in
    /// code request for the contact at once is answered 202, not the interval's 429.
    /// </summary>
    [Fact]
    public async Task ADefiniteRejectionWithdrawsTheUnsentCode()
    {
        await using var bench = await Bench.StartAsync(database, day: 18);
        var awa = await bench.SignInAsync(Phone());
        var e1 = Email();
        bench.Stub.Answer(_ => new StubAnswer(422, """{"statusCode":422,"name":"validation_error","message":"refused"}"""));

        var refused = await bench.RequestCodeAsync(awa, e1, Pass());

        Assert.Equal(HttpStatusCode.InternalServerError, refused.Status);
        Assert.Empty(refused.Body);
        bench.Stub.Answer(ProviderStub.DefaultAnswer);
        Assert.Equal(HttpStatusCode.Accepted, await bench.SignInCodeAsync(e1));
    }

    /// <summary>
    /// Twilio did not process a request it answered 429 (#489): the unsent code is withdrawn, 500 with no body, and the
    /// next request for the contact is accepted at once, its code adding the contact.
    /// </summary>
    [Fact]
    public async Task Issue489_ACodeTwilioAnswers429IsWithdrawnAndDelaysNoOther()
    {
        await using var bench = await Bench.StartAsync(database, day: 27);
        var awa = await bench.SignInAsync(Email());
        var p1 = Phone();
        bench.Stub.Answer(_ => new StubAnswer(429, """{"code":20429,"message":"Too Many Requests","status":429}"""));

        var refused = await bench.RequestCodeAsync(awa, p1, Pass());

        Assert.Equal(HttpStatusCode.InternalServerError, refused.Status);
        Assert.Empty(refused.Body);
        Assert.Equal(["-|0"], await RecoveryEndings.CodeStateAsync(bench, p1));
        bench.Stub.Answer(ProviderStub.DefaultAnswer);
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, p1, Pass())).Status);
        Assert.Equal(HttpStatusCode.Created, (await bench.AddAsync(awa, p1, bench.LastCodeTo(p1))).Status);
    }

    /// <summary>
    /// A contact that is not usable (a phone number off the destination list, an e-mail address over 254 code
    /// units as entered) is 422 at both endpoints, with no challenge row, no Siteverify call and no send.
    /// </summary>
    [Theory]
    [InlineData("+33612345678")]
    [InlineData(null)]
    public async Task AnUnusableContactIs422AtBothEndpointsAndTouchesNothing(string? contact)
    {
        contact ??= new string('a', 64) + "@" + new string('b', 63) + "." + new string('c', 63) + "." + new string('d', 61) + ".ci";
        await using var bench = await Bench.StartAsync(database, day: 19);
        var awa = await bench.SignInAsync(Phone());

        var asked = await bench.RequestCodeAsync(awa, contact, Pass());
        Assert.Equal((HttpStatusCode)422, asked.Status);
        Assert.Contains("\"contact\":[", asked.Body, StringComparison.Ordinal);
        var added = await bench.AddAsync(awa, contact, "12345678");
        Assert.Equal((HttpStatusCode)422, added.Status);
        Assert.Contains("The code is wrong.", added.Body, StringComparison.Ordinal);

        Assert.Equal(0, bench.Siteverify.Calls);
        Assert.Empty(await bench.ChallengeRowsAsync(contact));
        Assert.Empty(bench.Stub.Requests);
    }

    /// <summary>
    /// The token is optional in the body (contract.md §3.2): a request that omits the property is answered 202
    /// for a contact the account holds, and 403 for one it does not.
    /// </summary>
    [Fact]
    public async Task ATokenOmittedIsAcceptedForAHeldContactAndRefusedForANewOne()
    {
        await using var bench = await Bench.StartAsync(database, day: 22);
        var awa = await bench.SignInAsync(Phone());
        var e1 = Email();

        var held = await bench.PostAsync(awa, Codes, new StringContent($$"""{"contact":"{{awa.Contact}}"}""", Encoding.UTF8, "application/json"));
        var unheld = await bench.PostAsync(awa, Codes, new StringContent($$"""{"contact":"{{e1}}"}""", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Accepted, held.Status);
        Assert.Equal(HttpStatusCode.Forbidden, unheld.Status);
        Assert.Single(bench.Stub.Sms, sms => sms.To == awa.Contact);
        Assert.Empty(await bench.ChallengeRowsAsync(e1));
    }

    /// <summary>
    /// A held contact's requests without a token take the client address's permits through the endpoint: after
    /// 100 of them in the hour, a sign-in code request and a held contact's own request from the same address
    /// are answered 429, and nothing more is sent.
    /// </summary>
    [Fact]
    public async Task AHeldContactsRequestsWithoutATokenCountAgainstThePerIpLimit()
    {
        await using var bench = await Bench.StartAsync(database, day: 23);
        var awa = await bench.SignInAsync(Phone());
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, awa.Contact, null)).Status);
        for (var request = 2; request <= 100; request++)
            Assert.Equal(HttpStatusCode.TooManyRequests, (await bench.RequestCodeAsync(awa, awa.Contact, null)).Status);
        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        var sent = bench.Stub.Requests.Count;

        Assert.Equal(HttpStatusCode.TooManyRequests, await bench.SignInCodeAsync(Email()));
        var own = await bench.RequestCodeAsync(awa, awa.Contact, null);

        Assert.Equal(HttpStatusCode.TooManyRequests, own.Status);
        Assert.NotNull(own.RetryAfter);
        Assert.Equal(sent, bench.Stub.Requests.Count);
    }

    /// <summary>
    /// A replacement code the provider definitely refuses, after the client went away, is still withdrawn on the
    /// host's stop: the previous code takes the live slot again, used, and answers 410; the refused one leaves
    /// no interval, so the next request is answered 202 at once.
    /// </summary>
    [Fact]
    public async Task ARefusedReplacementIsWithdrawnAfterTheClientWentAwayAndThePreviousCodeStaysUsed()
    {
        await using var bench = await Bench.StartAsync(database, day: 24);
        var awa = await bench.SignInAsync(Phone());
        var e1 = Email();
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, e1, Pass())).Status);
        var previous = bench.LastCodeTo(e1);
        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        var sent = bench.Stub.Requests.Count;
        bench.Stub.Answer(_ => new StubAnswer(422, """{"statusCode":422,"name":"validation_error","message":"refused"}""", Delay: TimeSpan.FromSeconds(1)));

        using (var leaving = CancellationTokenSource.CreateLinkedTokenSource(Token))
        {
            var request = bench.PostAsync(awa, Codes, JsonContent.Create(new { contact = e1, turnstileToken = Pass() }), leaving.Token);
            await Bench.UntilAsync(() => bench.Stub.Requests.Count > sent);
            await leaving.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        }

        await Bench.UntilAsync(async () => await bench.ReadAsync(
            "select coalesce(live_used, false)::text from identity.code_challenges where normalized_value = @v", ("v", Normalized(e1))) is ["true"]);
        bench.Stub.Answer(ProviderStub.DefaultAnswer);

        var replaced = await bench.AddAsync(awa, e1, previous);
        Assert.Equal(HttpStatusCode.Gone, replaced.Status);
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, e1, Pass())).Status);
    }

    /// <summary>
    /// Both endpoints require a signed-in person (ADR-ARCH-057 decision 3): without a token, with the API's
    /// token, or with an ended session's, 401 with the bare challenge, the body not read.
    /// </summary>
    [Fact]
    public async Task BothEndpointsRefuseARequestThatIsNotSignedIn()
    {
        await using var bench = await Bench.StartAsync(database, day: 21);
        var awa = await bench.SignInAsync(Phone());
        await bench.RevokeAsync(awa.Session.Session);
        var live = await bench.SignInAsync(awa.Account, awa.Contact);

        foreach (var path in new[] { Codes, Contacts })
        {
            (await bench.Person.SendAsync(HttpMethod.Post, path)).AssertBare401();
            (await bench.Person.SendAsync(HttpMethod.Post, path, live.Session.ApiToken)).AssertBare401();
            (await bench.PostAsync(awa, path, new StringContent("[]", Encoding.UTF8, "application/json"))).AssertBare401();
        }

        Assert.Equal(0, bench.Siteverify.Calls);
        Assert.Empty(bench.Stub.Requests);
    }

    /// <summary>A body that cannot be read is 400 with no body at both endpoints.</summary>
    [Fact]
    public async Task ABodyThatCannotBeReadIs400WithNoBody()
    {
        await using var bench = await Bench.StartAsync(database, day: 20);
        var awa = await bench.SignInAsync(Phone());

        foreach (var path in new[] { Codes, Contacts })
        {
            var answers = new[]
            {
                await bench.PostAsync(awa, path, new StringContent("[]", Encoding.UTF8, "application/json")),
                await bench.PostAsync(awa, path, new StringContent("contact", Encoding.UTF8, "text/plain")),
            };
            foreach (var answer in answers)
            {
                Assert.Equal(HttpStatusCode.BadRequest, answer.Status);
                Assert.Empty(answer.Body);
            }
        }
    }

    internal static string Email() => $"awa.{Guid.NewGuid():N}@example.ci";

    internal static string Phone() => "+22507" + RandomNumberGenerator.GetInt32(10_000_000, 100_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A token the stand-in Siteverify passes for the new contact's action.</summary>
    internal static string Pass() => $"pass-{Guid.NewGuid():N}";

    /// <summary>Another 8-digit code than <paramref name="code"/>.</summary>
    internal static string Other(string code) => code == "12345678" ? "87654321" : "12345678";

    internal static string Normalized(string contact) =>
        contact.Contains('@', StringComparison.Ordinal) ? contact.ToUpperInvariant() : contact;

    [GeneratedRegex(@"\b(?<code>\d{8})\b", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    /// <summary>A signed-in person of the bench: their account, their session and the contact they signed in with.</summary>
    internal sealed record Signed(Guid Account, PersonSession Session, string Contact);

    /// <summary>An answer of the two endpoints, and its whole response as text, its <c>traceId</c> removed.</summary>
    internal sealed record Answer(HttpStatusCode Status, IReadOnlyList<string> Challenges, string Body, string? RetryAfter, Uri? Location, string Snapshot)
    {
        public void AssertBare401()
        {
            Assert.Equal(HttpStatusCode.Unauthorized, Status);
            Assert.Equal(["Bearer"], Challenges);
            Assert.Empty(Body);
        }
    }

    /// <summary>The host, its stubs and what PostgreSQL holds, for one test; the removal, the change and the factor's tests use it too.</summary>
    internal sealed class Bench : IAsyncDisposable
    {
        private readonly ReadinessDatabase _database;

        private Bench(ReadinessDatabase database, PersonRequests person, ProviderStub stub, FakeSiteverify siteverify)
        {
            _database = database;
            Person = person;
            Stub = stub;
            Siteverify = siteverify;
        }

        public PersonRequests Person { get; }

        public ProviderStub Stub { get; }

        public FakeSiteverify Siteverify { get; }

        public SignInCodeRequestTests.SettableClock Clock => Person.Clock;

        /// <summary>The peer address the bench's requests come from; null for the default, <c>203.0.113.9</c>.</summary>
        public IPAddress? From { get; set; }

        /// <summary>
        /// The values of the header <see cref="ClientAddressProof.Header"/> sent with an access token, each a line of
        /// its own; null for none (ADR-ARCH-086 decision 1).
        /// </summary>
        public Func<string, string[]>? Proofs { get; set; }

        /// <summary>The requests come from the BFF for the browser at <paramref name="address"/>, with its proof.</summary>
        public void Behind(string address) => Proofs = token => [TestClientKeys.AddressProof(token, address, Clock.Now)];

        public static async Task<Bench> StartAsync(ReadinessDatabase database, int day, (string Route, string Ceiling)? ceilings = null, string? application = null,
            Action<IWebHostBuilder>? configure = null)
        {
            var stub = await ProviderStub.StartAsync(Token);
            var siteverify = new FakeSiteverify();
            var clock = new SignInCodeRequestTests.SettableClock(new DateTimeOffset(2050, 8, day, 8, 0, 0, TimeSpan.Zero));
            var person = await PersonRequests.StartAsync(
                database,
                builder =>
                {
                    builder.UseSetting("Delivery:Twilio:BaseAddress", stub.Address.ToString());
                    builder.UseSetting("Delivery:Resend:BaseAddress", stub.Address.ToString());
                    builder.UseSetting("Turnstile:Hostname", Hostname);
                    if (ceilings is { } set)
                        builder.UseSetting($"CodeCeilings:{set.Route}", set.Ceiling);
                    configure?.Invoke(builder);
                    builder.ConfigureTestServices(services =>
                    {
                        services.AddTransient<IStartupFilter, Peer>();
                        services.AddHttpClient("Siteverify").ConfigurePrimaryHttpMessageHandler(() => siteverify);
                    });
                },
                application is null ? null : PersonRequests.Named(database, application),
                clock);
            return new Bench(database, person, stub, siteverify);
        }

        /// <summary>Seeds an account holding <paramref name="first"/> and <paramref name="more"/>, and signs in to it with the first.</summary>
        public async Task<Signed> SignInAsync(string first, params string[] more)
        {
            var account = await SeedAsync(first, more);
            return await SignInAsync(account, first);
        }

        /// <summary>The session keeps the contact's normalized value, as the sign-in pages record it.</summary>
        public async Task<Signed> SignInAsync(Guid account, string contact) =>
            new(account, await Person.SignInAsync(account, Normalized(contact)), contact);

        /// <summary>As <see cref="SignInAsync(string, string[])"/>, through the web client.</summary>
        public async Task<Signed> SignInWebAsync(string first, params string[] more)
        {
            var account = await SeedAsync(first, more);
            return new(account, await Person.SignInWebAsync(account, Normalized(first)), first);
        }

        public Task<Guid> SeedAsync(string first, params string[] more) =>
            IdentityAccounts.SeedAsync(_database.Migrated.Database.SuperuserConnectionString, DateTimeOffset.UtcNow, Seeded(first), [.. more.Select(Seeded)]);

        public Task<Answer> RequestCodeAsync(Signed person, string contact, string? turnstileToken) =>
            PostAsync(person, Codes, JsonContent.Create(new { contact, turnstileToken }));

        public Task<Answer> AddAsync(Signed person, string contact, string code) =>
            PostAsync(person, Contacts, JsonContent.Create(new { code = new { contact, code } }));

        public async Task<string> SnapshotAsync(Signed person, string contact, string? turnstileToken) =>
            (await RequestCodeAsync(person, contact, turnstileToken)).Snapshot;

        public async Task<string> AddSnapshotAsync(Signed person, string contact, string code) =>
            (await AddAsync(person, contact, code)).Snapshot;

        public Task<Answer> PostAsync(Signed person, string path, HttpContent content, CancellationToken? cancellationToken = null) =>
            SendAsync(person, HttpMethod.Post, path, content, cancellationToken);

        /// <summary>Sends <paramref name="method"/> to <paramref name="path"/> for <paramref name="person"/>, with <paramref name="content"/> or no body.</summary>
        public async Task<Answer> SendAsync(Signed person, HttpMethod method, string path, HttpContent? content, CancellationToken? cancellationToken = null)
        {
            using (content)
            {
                var token = cancellationToken ?? Token;
                using var request = new HttpRequestMessage(method, path) { Content = content };
                request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {person.Session.IdentityToken}");
                if (From is { } from)
                    request.Headers.TryAddWithoutValidation(Peer.Header, from.ToString());
                if (Proofs?.Invoke(person.Session.IdentityToken) is { Length: > 0 } proofs)
                    request.Headers.TryAddWithoutValidation(ClientAddressProof.Header, proofs);
                using var response = await Person.Client.SendAsync(request, token);
                var body = await response.Content.ReadAsStringAsync(token);

                var text = new StringBuilder().Append((int)response.StatusCode).Append('\n');
                foreach (var header in response.Headers.Concat(response.Content.Headers).OrderBy(header => header.Key, StringComparer.Ordinal))
                    text.Append(header.Key).Append(": ").Append(string.Join(",", header.Value)).Append('\n');
                var stripped = body;
                if (body.StartsWith('{'))
                {
                    var node = System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject();
                    node.Remove("traceId");
                    stripped = node.ToJsonString();
                }

                return new Answer(
                    response.StatusCode,
                    [.. response.Headers.WwwAuthenticate.Select(challenge => challenge.ToString())],
                    body,
                    response.Headers.TryGetValues("Retry-After", out var retry) ? retry.Single() : null,
                    response.Headers.Location,
                    text.Append(stripped).ToString());
            }
        }

        /// <summary>An anonymous sign-in code request, with a token the stand-in passes for the sign-in's action.</summary>
        public Task<HttpStatusCode> SignInCodeAsync(string contact) => SignInCodeTaskAsync(contact);

        public async Task<HttpStatusCode> SignInCodeTaskAsync(string contact)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/sign-in/codes")
            {
                Content = JsonContent.Create(new { contact, turnstileToken = $"signin-{Guid.NewGuid():N}" }),
            };
            if (Proofs?.Invoke("") is { Length: > 0 } proofs)
                request.Headers.TryAddWithoutValidation(ClientAddressProof.Header, proofs);
            using var response = await Person.Client.SendAsync(request, Token);
            return response.StatusCode;
        }

        /// <summary>The code of the last code message sent to <paramref name="contact"/>.</summary>
        public string LastCodeTo(string contact)
        {
            var text = contact.Contains('@', StringComparison.Ordinal)
                ? Stub.Emails.Last(email => email.To.Contains(contact) && email.Subject == "Votre code").Text
                : Stub.Sms.Last(sms => sms.To == contact && sms.Body!.Contains("votre code est", StringComparison.Ordinal)).Body;
            return CodePattern().Match(text!).Groups["code"].Value;
        }

        /// <summary>The SMS notices to <paramref name="phone"/>, once the send after the commit has come.</summary>
        public async Task<List<StubSms>> NoticeSmsEventuallyAsync(string phone)
        {
            bool IsNotice(StubSms sms) => sms.To == phone && !sms.Body!.Contains("votre code est", StringComparison.Ordinal);
            await UntilAsync(() => Stub.Sms.Any(IsNotice));
            return [.. Stub.Sms.Where(IsNotice)];
        }

        public static async Task UntilAsync(Func<Task<bool>> condition)
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(Token);
            patience.CancelAfter(PersonRequests.Patience);
            while (!await condition())
                await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
        }

        public static async Task UntilAsync(Func<bool> condition)
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(Token);
            patience.CancelAfter(PersonRequests.Patience);
            while (!condition())
                await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
        }

        public Task<List<string>> ReadAsync(string sql, params (string Name, object Value)[] parameters) => Person.ReadAsync(sql, parameters);

        /// <summary>Every account and contact row, as committed.</summary>
        public async Task<List<string>> AccountsAsync() =>
            [.. (await Person.SnapshotAsync()).Where(row => row.StartsWith("account|", StringComparison.Ordinal) || row.StartsWith("contact|", StringComparison.Ordinal))];

        public Task<List<string>> ContactsOfAsync(Guid account) =>
            Person.ReadAsync("select value from identity.contacts where account_id = @id order by value", ("id", account));

        public Task<List<string>> NoticesOfAsync(Guid account) =>
            Person.ReadAsync("select kind || '|' || recipient_value from identity.notices where account_id = @id order by 1", ("id", account));

        public Task<List<string>> FailuresAsync(string contact) =>
            Person.ReadAsync("select consecutive_failures::text from identity.code_challenges where normalized_value = @v", ("v", Normalized(contact)));

        /// <summary>The challenge's row as text.</summary>
        public async Task<string> ChallengeAsync(string contact) =>
            Assert.Single(await Person.ReadAsync("select c::text from identity.code_challenges c where normalized_value = @v", ("v", Normalized(contact))));

        public Task<List<string>> ChallengeRowsAsync(string contact) =>
            Person.ReadAsync("select id::text from identity.code_challenges where normalized_value = @v", ("v", Normalized(contact)));

        public Task<List<string>> TokenRowsAsync(string token) =>
            Person.ReadAsync(
                "select accepted_at::text from identity.turnstile_tokens where token_hash = @hash",
                ("hash", SHA256.HashData(Encoding.UTF8.GetBytes(token))));

        public Task<List<string>> DayCountAsync(string route) =>
            Person.ReadAsync(
                "select coalesce(sum(code_count), 0)::text from identity.daily_code_counts where route = @route and day = @day",
                ("route", route),
                ("day", DateOnly.FromDateTime(Clock.Now.UtcDateTime)));

        /// <summary>Inserts an empty challenge row for <paramref name="email"/>, as a refused sign-in request leaves one.</summary>
        public Task SeedEmptyChallengeAsync(string email) =>
            ExecuteAsync(
                """
                insert into identity.code_challenges (id, normalized_value, replaced_codes, consecutive_failures, aggregate_version)
                values (@id, @v, '[]'::jsonb, 0, 1)
                """,
                ("id", Guid.CreateVersion7()),
                ("v", Normalized(email)));

        public Task AddContactRowAsync(Guid account, string email) =>
            ExecuteAsync(
                """
                insert into identity.contacts (id, account_id, kind, value, normalized_value, confirmed_at)
                values (@id, @account, 'email', @value, @normalized, now())
                """,
                ("id", Guid.CreateVersion7()),
                ("account", account),
                ("value", email),
                ("normalized", Normalized(email)));

        public Task RevokeAsync(Guid session) =>
            ExecuteAsync("update identity.authorizations set status = 'revoked' where id = @id", ("id", session));

        /// <summary>A transaction of the superuser that holds the row <paramref name="id"/> of <paramref name="table"/> until it is disposed.</summary>
        public async Task<Revoking> HoldingAsync(string table, Guid id)
        {
            var connection = new NpgsqlConnection(_database.Migrated.Database.SuperuserConnectionString);
            await connection.OpenAsync(Token);
            var transaction = await connection.BeginTransactionAsync(Token);
            await using var command = new NpgsqlCommand($"select id from identity.{table} where id = @id for update", connection, transaction);
            command.Parameters.AddWithValue("id", id);
            await command.ExecuteNonQueryAsync(Token);
            return new Revoking(connection, transaction);
        }

        /// <summary>A transaction of the superuser that has revoked <paramref name="session"/>, committed when asked.</summary>
        public async Task<Revoking> RevokingAsync(Guid session)
        {
            var connection = new NpgsqlConnection(_database.Migrated.Database.SuperuserConnectionString);
            await connection.OpenAsync(Token);
            var transaction = await connection.BeginTransactionAsync(Token);
            await using var command = new NpgsqlCommand("update identity.authorizations set status = 'revoked' where id = @id", connection, transaction);
            command.Parameters.AddWithValue("id", session);
            await command.ExecuteNonQueryAsync(Token);
            return new Revoking(connection, transaction);
        }

        public async ValueTask DisposeAsync()
        {
            await Person.DisposeAsync();
            await Stub.DisposeAsync();
        }

        public async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
        {
            await using var connection = new NpgsqlConnection(_database.Migrated.Database.SuperuserConnectionString);
            await connection.OpenAsync(Token);
            await using var command = new NpgsqlCommand(sql, connection);
            foreach (var (name, value) in parameters)
                command.Parameters.AddWithValue(name, value);
            await command.ExecuteNonQueryAsync(Token);
        }

        private static SeededContact Seeded(string contact) =>
            contact.Contains('@', StringComparison.Ordinal)
                ? new SeededContact("email", contact, Normalized(contact))
                : new SeededContact("phone", contact, contact);
    }

    /// <summary>
    /// Gives every request the same peer address, before the host's pipeline, unless the test names another in
    /// <see cref="Header"/> (<see cref="Bench.From"/>), which is removed before the host reads the request.
    /// </summary>
    private sealed class Peer : IStartupFilter
    {
        /// <summary>The test's own header naming the peer address of a request.</summary>
        public const string Header = "X-Test-Peer";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                var named = context.Request.Headers[Header].ToString();
                context.Request.Headers.Remove(Header);
                context.Connection.RemoteIpAddress = IPAddress.Parse(named.Length > 0 ? named : "203.0.113.9");
                return following(context);
            });
            next(app);
        };
    }

    /// <summary>A superuser's transaction that revoked a session, committed by the test.</summary>
    internal sealed class Revoking(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        private bool _done;

        public async Task CommitAsync()
        {
            _done = true;
            await transaction.CommitAsync(Token);
        }

        public async ValueTask DisposeAsync()
        {
            if (!_done)
                await transaction.RollbackAsync();
            await connection.DisposeAsync();
        }
    }

    /// <summary>
    /// Siteverify, answering a token that begins <c>pass</c> as passed for the new contact's action, one that
    /// begins <c>signin</c> as passed for the sign-in's, one that begins <c>down</c> with 503, any other as
    /// refused; <see cref="Calling"/> runs before it answers.
    /// </summary>
    internal sealed class FakeSiteverify : HttpMessageHandler
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Func<Task>? Calling { get; set; }

        /// <summary>The visitor's address the last verification named, <c>remoteip</c>.</summary>
        public string? RemoteIp { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var form = await request.Content!.ReadAsStringAsync(cancellationToken);
            RemoteIp = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(form)["remoteip"];
            var signIn = form.Contains("response=signin", StringComparison.Ordinal);
            if (!signIn)
            {
                Interlocked.Increment(ref _calls);
                if (Calling is { } calling)
                    await calling();
            }

            if (form.Contains("response=down", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

            var action = signIn ? "sign_in_code" : "new_contact_code";
            var answer = signIn || form.Contains("response=pass", StringComparison.Ordinal)
                ? $$"""{"success":true,"hostname":"{{Hostname}}","action":"{{action}}","error-codes":[]}"""
                : """{"success":false,"error-codes":["invalid-input-response"]}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }
}
