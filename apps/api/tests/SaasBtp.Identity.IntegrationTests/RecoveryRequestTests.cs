using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static SaasBtp.Identity.IntegrationTests.ContactAdditionTests;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// Asking a self-service recovery, on the identity host's real pipeline and PostgreSQL (TSK-6; contract.md §3.2, §7,
/// §9; ADR-ARCH-049 decisions 1 and 2, ADR-ARCH-054 decision 2, ADR-ARCH-077; #281):
/// <c>POST /api/v1/me/recoveries</c>, with the bench of <see cref="ContactAdditionTests"/>.
/// </summary>
public sealed partial class RecoveryRequestTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string NoContactLeft = "The recovery would leave no contact.";

    private const string NotKept = "The recovery must be asked with a contact it keeps.";

    private const string NewContactRefused = "The new contact cannot be used.";

    private const string Stronger = "Stronger authentication is required.";

    private const string Pending = "A recovery of this account is pending.";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// BP002-AC-36, the request's part: P1 lost, Awa signed in with E1 ends the other sessions, then asks to remove P1
    /// and add P3 with its code: 202 due in 7 days, the account unchanged, P3's code used, the means showing the
    /// recovery; P1 is sent a stop link and E1 how to cancel, P3 nothing; the link's secret is stored as its hash only.
    /// </summary>
    [Fact]
    public async Task BP002_AC_36_ALostPhoneIsRecoveredFromTheKeptEmailAndBothContactsAreNotified()
    {
        await using var bench = await Bench.StartAsync(database, day: 1);
        var (p1, e1, p3) = (Phone(), Email(), Phone());
        var account = await bench.SeedAsync(p1, e1);
        var lost = await bench.SignInAsync(account, p1);
        var awa = await bench.SignInAsync(account, e1);

        Assert.Equal(HttpStatusCode.NoContent, (await bench.SendAsync(awa, HttpMethod.Delete, PersonRequests.OtherSessions, null)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await bench.SendAsync(lost, HttpMethod.Get, PersonRequests.Means, null)).Status);
        Assert.Equal("null", await PendingAsync(bench, awa));
        var code = await NewCodeAsync(bench, awa, p3);
        var due = bench.Clock.Now.AddDays(7);

        var answer = await AskAsync(bench, awa, [p1], p3, code);

        Assert.Equal(HttpStatusCode.Accepted, answer.Status);
        Assert.Null(answer.Location);
        Assert.Equal(due, JsonNode.Parse(answer.Body)!["dueAt"]!.GetValue<DateTimeOffset>());
        Assert.Equal(new[] { e1, p1 }.Order(StringComparer.Ordinal), (await bench.ContactsOfAsync(account)).Order(StringComparer.Ordinal));
        Assert.Equal(["true"], await UsedAsync(bench, p3));

        var pending = JsonNode.Parse(await PendingAsync(bench, awa))!;
        Assert.Equal("selfService", pending["kind"]!.GetValue<string>());
        Assert.Equal([p1], pending["removes"]!["contacts"]!.AsArray().Select(contact => contact!.GetValue<string>()));
        Assert.False(pending["removes"]!["factor"]!.GetValue<bool>());
        Assert.Equal(due, pending["dueAt"]!.GetValue<DateTimeOffset>());

        Assert.Equal(
            new[] { "recovery_requested_cancel_only|" + e1, "recovery_requested_stop_link|" + p1 }.Order(StringComparer.Ordinal),
            (await bench.NoticesOfAsync(account)).Order(StringComparer.Ordinal));
        var secret = await StopSecretSmsAsync(bench, p1);
        await Bench.UntilAsync(() => bench.Stub.Emails.Any(email => email.To.Contains(e1) && email.Subject == "Récupération demandée"));
        Assert.DoesNotContain("/stop#", bench.Stub.Emails.Single(email => email.To.Contains(e1) && email.Subject == "Récupération demandée").Text!, StringComparison.Ordinal);
        Assert.DoesNotContain(bench.Stub.Sms, sms => sms.To == p3 && !sms.Body!.Contains("votre code est", StringComparison.Ordinal));
        await AssertOnlyHashedAsync(bench, account, [secret]);
    }

    /// <summary>
    /// BP002-AC-38, the request's part: P1 recycled, its holder signed in to the account is signed out from the moment
    /// Awa, signed in with E1, asks to remove P1; her own session stays.
    /// </summary>
    [Fact]
    public async Task BP002_AC_38_TheHolderOfARecycledNumberIsSignedOutOnceTheRecoveryIsAsked()
    {
        await using var bench = await Bench.StartAsync(database, day: 2);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        var holder = await bench.SignInAsync(account, p1);
        var awa = await bench.SignInAsync(account, e1);
        Assert.Equal(HttpStatusCode.OK, (await bench.SendAsync(holder, HttpMethod.Get, PersonRequests.Means, null)).Status);

        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, awa, [p1])).Status);

        Assert.Equal(HttpStatusCode.Unauthorized, (await bench.SendAsync(holder, HttpMethod.Get, PersonRequests.Means, null)).Status);
        Assert.NotEqual("valid", await bench.Person.SessionStatusAsync(holder.Session.Session));
        Assert.Equal(HttpStatusCode.OK, (await bench.SendAsync(awa, HttpMethod.Get, PersonRequests.Means, null)).Status);
    }

    /// <summary>
    /// BP002-AC-44: with a stronger factor kept, a recovery that adds P2 is refused 403 without its proof, a proof for
    /// another operation or another contact included, P2's code staying usable; with the proof for P2 it is asked.
    /// </summary>
    [Fact]
    public async Task BP002_AC_44_ARecoveryThatAddsAContactNeedsTheKeptFactorsProof()
    {
        await using var bench = await Bench.StartAsync(database, day: 3);
        var (p1, e1, p2) = (Phone(), Email(), Phone());
        var (account, codes) = await AccountWithFactorAsync(bench, p1, e1);
        var someone = await bench.SignInAsync(account, p1);
        var code = await NewCodeAsync(bench, someone, p2);

        await AssertRefusedAsync(bench, account, () => AskAsync(bench, someone, [e1], p2, code), HttpStatusCode.Forbidden, Stronger);
        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, someone, "addContact", codes[0], p2)).Status);
        await AssertRefusedAsync(bench, account, () => AskAsync(bench, someone, [e1], p2, code), HttpStatusCode.Forbidden, Stronger);
        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, someone, "requestRecovery", codes[1], Phone())).Status);
        await AssertRefusedAsync(bench, account, () => AskAsync(bench, someone, [e1], p2, code), HttpStatusCode.Forbidden, Stronger);
        Assert.Equal(["false"], await UsedAsync(bench, p2));

        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, someone, "requestRecovery", codes[2], p2)).Status);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, someone, [e1], p2, code)).Status);
        Assert.Equal(["true"], await bench.ReadAsync(
            "select (used_at is not null)::text from identity.factor_proofs where account_id = @id and used_at is not null", ("id", account)));
    }

    /// <summary>BP002-R8: a recovery that removes the factor, or adds no contact, needs no proof of it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARecoveryThatRemovesTheFactorOrAddsNothingNeedsNoProof(bool removesFactor)
    {
        await using var bench = await Bench.StartAsync(database, day: 4);
        var (p1, e1, p2) = (Phone(), Email(), Phone());
        var (account, _) = await AccountWithFactorAsync(bench, p1, e1);
        var awa = await bench.SignInAsync(account, p1);

        var answer = removesFactor
            ? await AskAsync(bench, awa, [e1, "factor"], p2, await NewCodeAsync(bench, awa, p2))
            : await AskAsync(bench, awa, [e1]);

        Assert.Equal(HttpStatusCode.Accepted, answer.Status);
    }

    /// <summary>
    /// BP002-AC-47: a recovery that removes E1 is 401 without a session, and 403 for someone signed in with E1; nothing
    /// changes.
    /// </summary>
    [Fact]
    public async Task BP002_AC_47_ARecoveryIsRefusedWithoutASessionOrWithAContactItRemoves()
    {
        await using var bench = await Bench.StartAsync(database, day: 5);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        var someone = await bench.SignInAsync(account, e1);

        using (var anonymous = await bench.Person.Client.PostAsync(new Uri(PersonRequests.Recoveries, UriKind.Relative), Body([e1], null, null), Token))
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Empty(await RecoveriesOfAsync(bench, account));

        await AssertRefusedAsync(bench, account, () => AskAsync(bench, someone, [e1]), HttpStatusCode.Forbidden, NotKept);
    }

    /// <summary>
    /// BP002-R9: a session signed in with E1, which the account holds no more, is not signed in with a contact the
    /// recovery keeps, though the recovery does not remove E1.
    /// </summary>
    [Fact]
    public async Task ASessionWhoseSignInContactTheAccountNoLongerHoldsIsRefused()
    {
        await using var bench = await Bench.StartAsync(database, day: 6);
        var (p1, p2, e1) = (Phone(), Phone(), Email());
        var account = await bench.SeedAsync(p1, p2, e1);
        var someone = await bench.SignInAsync(account, e1);
        await bench.ExecuteAsync("delete from identity.contacts where account_id = @id and value = @v", ("id", account), ("v", e1));

        await AssertRefusedAsync(bench, account, () => AskAsync(bench, someone, [p1]), HttpStatusCode.Forbidden, NotKept);
    }

    /// <summary>
    /// A recovery that removes every contact is 409, a new contact or not; one that removes the sign-in contact only is
    /// 403: each leaves the account as it was, and the new contact's code usable.
    /// </summary>
    [Fact]
    public async Task ARecoveryThatWouldLeaveNoContactIsRefusedBeforeTheContactItIsAskedWith()
    {
        await using var bench = await Bench.StartAsync(database, day: 7);
        var (p1, e1, p2) = (Phone(), Email(), Phone());
        var account = await bench.SeedAsync(p1, e1);
        var awa = await bench.SignInAsync(account, e1);

        await AssertRefusedAsync(bench, account, () => AskAsync(bench, awa, [p1, e1]), HttpStatusCode.Conflict, NoContactLeft);
        var code = await NewCodeAsync(bench, awa, p2);
        await AssertRefusedAsync(bench, account, () => AskAsync(bench, awa, [p1, e1], p2, code), HttpStatusCode.Conflict, NoContactLeft);
        Assert.Equal(["false"], await UsedAsync(bench, p2));
        await AssertRefusedAsync(bench, account, () => AskAsync(bench, awa, [e1]), HttpStatusCode.Forbidden, NotKept);
    }

    /// <summary>
    /// BP002-AC-59, the self-service part: P2 belongs to Koffi, whose account has a profile. The recovery that adds it
    /// with its correct code is 409, the code not used, Koffi's account and Awa's unchanged. Held by an account without
    /// a profile, P2 is accepted (BP002-R14).
    /// </summary>
    [Fact]
    public async Task BP002_AC_59_ANewContactOfAnAccountWithAProfileIsRefused()
    {
        await using var bench = await Bench.StartAsync(database, day: 8);
        var (p1, e1, p2) = (Phone(), Email(), Phone());
        var koffi = await bench.SeedAsync(p2);
        await bench.ExecuteAsync(
            "insert into access.profiles (id, user_id, created_at, created_by, aggregate_version) values (@id, @user, now(), 'integration-test', 1)",
            ("id", Guid.CreateVersion7()), ("user", koffi));
        var account = await bench.SeedAsync(p1, e1);
        var awa = await bench.SignInAsync(account, e1);
        var code = await NewCodeAsync(bench, awa, p2);

        await AssertRefusedAsync(bench, account, () => AskAsync(bench, awa, [p1], p2, code), HttpStatusCode.Conflict, NewContactRefused);

        Assert.Equal([p2], await bench.ContactsOfAsync(koffi));
        Assert.Empty(await bench.NoticesOfAsync(koffi));
        Assert.Equal(["false"], await UsedAsync(bench, p2));

        await bench.ExecuteAsync("delete from access.profiles where user_id = @user", ("user", koffi));
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, awa, [p1], p2, code)).Status);
        Assert.Equal([p2], await bench.ContactsOfAsync(koffi));
    }

    /// <summary>A new contact the account already holds cannot be added: 409, one the recovery removes included.</summary>
    [Fact]
    public async Task ANewContactTheAccountAlreadyHoldsIsRefused()
    {
        await using var bench = await Bench.StartAsync(database, day: 9);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        var awa = await bench.SignInAsync(account, e1);
        var code = await NewCodeAsync(bench, awa, p1);

        await AssertRefusedAsync(bench, account, () => AskAsync(bench, awa, [p1], p1, code), HttpStatusCode.Conflict, NewContactRefused);
    }

    /// <summary>
    /// ADR-ARCH-049 decision 2: a recovery that removes the factor only sends the stop link to every contact, the kept
    /// and requesting one included, each with a secret of its own, and no notice without it.
    /// </summary>
    [Fact]
    public async Task ARecoveryThatRemovesTheFactorSendsEveryContactAStopLink()
    {
        await using var bench = await Bench.StartAsync(database, day: 10);
        var (p1, e1) = (Phone(), Email());
        var (account, _) = await AccountWithFactorAsync(bench, p1, e1);
        var awa = await bench.SignInAsync(account, p1);

        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, awa, ["factor"])).Status);

        Assert.Equal(
            new[] { "recovery_requested_stop_link|" + e1, "recovery_requested_stop_link|" + p1 }.Order(StringComparer.Ordinal),
            (await bench.NoticesOfAsync(account)).Where(notice => notice.StartsWith("recovery_", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        var bySms = await StopSecretSmsAsync(bench, p1);
        await Bench.UntilAsync(() => bench.Stub.Emails.Any(email => email.To.Contains(e1) && email.Subject == "Récupération demandée"));
        var byEmail = StopLinkPattern().Match(bench.Stub.Emails.Single(email => email.To.Contains(e1) && email.Subject == "Récupération demandée").Text!);
        Assert.True(byEmail.Success);
        Assert.NotEqual(bySms, byEmail.Groups["secret"].Value);
        await AssertOnlyHashedAsync(bench, account, [bySms, byEmail.Groups["secret"].Value]);
        Assert.True(JsonNode.Parse(await PendingAsync(bench, awa))!["removes"]!["factor"]!.GetValue<bool>());
    }

    /// <summary>
    /// contract.md §3.2's order: a wrong or an expired code for the new contact is answered before the operation's own
    /// refusals, its failure counted; while a recovery is pending, the 409 is answered first and nothing is written.
    /// </summary>
    [Fact]
    public async Task TheNewContactsCodeIsAnsweredBeforeTheRefusalsAndThePendingRecoveryBeforeIt()
    {
        await using var bench = await Bench.StartAsync(database, day: 11);
        var (p1, e1, p2) = (Phone(), Email(), Phone());
        var account = await bench.SeedAsync(p1, e1);
        var awa = await bench.SignInAsync(account, e1);
        var code = await NewCodeAsync(bench, awa, p2);

        var wrong = await AskAsync(bench, awa, [p1, e1], p2, Other(code));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Status);
        Assert.Equal(["new.code"], ErrorFields(wrong));
        Assert.Equal(["1"], await bench.FailuresAsync(p2));

        bench.Clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Gone, (await AskAsync(bench, awa, [e1], p2, code)).Status);
        Assert.Empty(await RecoveriesOfAsync(bench, account));

        var p4 = Phone();
        var usable = await NewCodeAsync(bench, awa, p4);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, awa, [p1])).Status);
        var before = await bench.ChallengeAsync(p4);

        var pending = await AskAsync(bench, awa, [p1, e1], p4, Other(usable));

        Assert.Equal(HttpStatusCode.Conflict, pending.Status);
        Assert.Equal(Pending, Title(pending));
        Assert.Equal(before, await bench.ChallengeAsync(p4));
        Assert.Single(await RecoveriesOfAsync(bench, account));
    }

    /// <summary>A body without a usable <c>removes</c>, or whose means the account does not hold, is 422 on that field; nothing written.</summary>
    [Fact]
    public async Task MeansTheAccountDoesNotHoldAreRefusedOnTheirField()
    {
        await using var bench = await Bench.StartAsync(database, day: 12);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        var awa = await bench.SignInAsync(account, e1);

        foreach (var removes in new string[][] { [], ["not a contact"], [Phone()], [p1, Email()], ["factor"], [p1, "factor"] })
        {
            var refused = await AskAsync(bench, awa, removes);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Status);
            Assert.Equal(["removes"], ErrorFields(refused));
        }

        var malformed = await AskAsync(bench, awa, [p1], "not a contact", "12");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, malformed.Status);
        Assert.Equal(["new.code", "new.contact"], ErrorFields(malformed).Order(StringComparer.Ordinal));
        Assert.Equal(HttpStatusCode.BadRequest, (await bench.PostAsync(awa, PersonRequests.Recoveries, new StringContent("{", Encoding.UTF8, "application/json"))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await bench.PostAsync(awa, PersonRequests.Recoveries, new StringContent("removes=factor", Encoding.UTF8, "text/plain"))).Status);
        Assert.Empty(await RecoveriesOfAsync(bench, account));
        Assert.Empty(await bench.NoticesOfAsync(account));
    }

    /// <summary>
    /// A held number whose country is not on the destination list, which <c>GET /me/means</c> shows, is removed as written
    /// there, with another contact; one the account does not hold is 422.
    /// </summary>
    [Fact]
    public async Task AHeldNumberOfACountryNoLongerServedCanBeRecoveredAway()
    {
        await using var bench = await Bench.StartAsync(database, day: 14);
        var number = $"+1415{Random.Shared.Next(2_000_000, 10_000_000)}";
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(number, p1, e1);
        var awa = await bench.SignInAsync(account, e1);

        var unheld = await AskAsync(bench, awa, ["+14150000000"]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unheld.Status);
        Assert.Equal(["removes"], ErrorFields(unheld));

        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, awa, [number, p1, number])).Status);
        Assert.Equal(
            new[] { number, p1 }.Order(StringComparer.Ordinal),
            JsonNode.Parse(await PendingAsync(bench, awa))!["removes"]!["contacts"]!.AsArray().Select(contact => contact!.GetValue<string>()).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// A long <c>removes</c> is read in time proportional to its length: 100,000 distinct addresses are refused well
    /// before the patience a quadratic reading exceeds.
    /// </summary>
    [Fact]
    public async Task ALongListOfMeansIsRefusedWithoutComparingEachWithEveryOther()
    {
        await using var bench = await Bench.StartAsync(database, day: 15);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(await bench.SeedAsync(p1, e1), e1);
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Token);
        patience.CancelAfter(PersonRequests.Patience);

        var refused = await bench.PostAsync(
            awa, PersonRequests.Recoveries, Body([.. Enumerable.Range(0, 100_000).Select(n => $"a{n}@example.ci")], null, null), patience.Token);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Status);
    }

    /// <summary>
    /// BP002-R15, ADR-ARCH-056 decision 1: while E1's requests wait after a stop, one asked with E1 is 429 until the
    /// wait's end, the new contact's code not used; asked with P1, which has no wait, it is accepted.
    /// </summary>
    [Fact]
    public async Task ARequestWithinTheWaitOfItsContactIsRefusedUntilItsEnd()
    {
        await using var bench = await Bench.StartAsync(database, day: 13);
        var (p1, p2, e1, p3) = (Phone(), Phone(), Email(), Phone());
        var account = await bench.SeedAsync(p1, p2, e1);
        await bench.ExecuteAsync(
            """
            insert into identity.recovery_waits (id, normalized_value, stops, waits_until, last_ended_at)
            values (@id, @v, 1, @until, @ended)
            """,
            ("id", Guid.CreateVersion7()), ("v", Normalized(e1)), ("until", bench.Clock.Now.AddHours(24)), ("ended", bench.Clock.Now));
        var awa = await bench.SignInAsync(account, e1);
        var code = await NewCodeAsync(bench, awa, p3);

        var waiting = await AskAsync(bench, awa, [p1], p3, code);

        Assert.Equal(HttpStatusCode.TooManyRequests, waiting.Status);
        Assert.Equal("86400", waiting.RetryAfter);
        Assert.Equal(["false"], await UsedAsync(bench, p3));
        Assert.Empty(await RecoveriesOfAsync(bench, account));
        Assert.Empty(await bench.NoticesOfAsync(account));
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, p1), [p2])).Status);
    }

    private static Task<Answer> AskAsync(Bench bench, Signed person, string[] removes, string? contact = null, string? code = null) =>
        bench.PostAsync(person, PersonRequests.Recoveries, Body(removes, contact, code));

    private static JsonContent Body(string[] removes, string? contact, string? code) =>
        contact is null ? JsonContent.Create(new { removes }) : JsonContent.Create(new Dictionary<string, object> { ["removes"] = removes, ["new"] = new { contact, code } });

    /// <summary>Asserts the refusal, and that the account, its recoveries and its notices are as before it.</summary>
    private static async Task AssertRefusedAsync(Bench bench, Guid account, Func<Task<Answer>> ask, HttpStatusCode status, string title)
    {
        var (contacts, notices) = (await bench.ContactsOfAsync(account), await bench.NoticesOfAsync(account));

        var refused = await ask();

        Assert.Equal(status, refused.Status);
        Assert.Equal(title, Title(refused));
        Assert.Equal(contacts, await bench.ContactsOfAsync(account));
        Assert.Equal(notices, await bench.NoticesOfAsync(account));
        Assert.Empty(await RecoveriesOfAsync(bench, account));
    }

    /// <summary>Asserts that the stored secrets are the SHA-256 of <paramref name="secrets"/>, and that no row and no log line of the host holds one, nor a row its link.</summary>
    private static async Task AssertOnlyHashedAsync(Bench bench, Guid account, string[] secrets)
    {
        Assert.Equal(
            secrets.Select(secret => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(secret)))).Order(StringComparer.Ordinal),
            await bench.ReadAsync(
                """
                select encode(s.secret_sha256, 'hex') from identity.notice_stop_secrets s
                join identity.notices n on n.id = s.notice_id where n.account_id = @id order by 1
                """,
                ("id", account)));
        var rows = await bench.ReadAsync(
            "select n::text from identity.notices n where account_id = @id union all select r::text from identity.recoveries r where account_id = @id",
            ("id", account));
        Assert.All(rows, row => Assert.DoesNotContain("stop#", row, StringComparison.Ordinal));
        Assert.All(secrets, secret => Assert.All(rows, row => Assert.DoesNotContain(secret, row, StringComparison.Ordinal)));

        // The host's logs, the sends' included: the notices were received, so their lines are written.
        Assert.NotEmpty(bench.Person.Host.Logs.Entries);
        Assert.All(secrets, secret => Assert.DoesNotContain(
            bench.Person.Host.Logs.Entries, entry => entry.Texts.Any(text => text.Contains(secret, StringComparison.Ordinal))));
    }

    private static async Task<string> StopSecretSmsAsync(Bench bench, string phone)
    {
        await Bench.UntilAsync(() => bench.Stub.Sms.Any(sms => sms.To == phone && sms.Body!.Contains("/stop#", StringComparison.Ordinal)));
        var link = StopLinkPattern().Match(Assert.Single(bench.Stub.Sms, sms => sms.To == phone && sms.Body!.Contains("/stop#", StringComparison.Ordinal)).Body!);
        Assert.True(link.Success);
        return link.Groups["secret"].Value;
    }

    /// <summary>The <c>recovery</c> field of the means, as JSON.</summary>
    private static async Task<string> PendingAsync(Bench bench, Signed person)
    {
        var means = await bench.SendAsync(person, HttpMethod.Get, PersonRequests.Means, null);
        Assert.Equal(HttpStatusCode.OK, means.Status);
        var body = JsonNode.Parse(means.Body)!.AsObject();
        Assert.True(body.ContainsKey("recovery"));
        return body["recovery"]?.ToJsonString() ?? "null";
    }

    private static async Task<(Guid Account, List<string> Codes)> AccountWithFactorAsync(Bench bench, params string[] contacts)
    {
        var account = await bench.SeedAsync(contacts[0], contacts[1..]);
        var registering = await bench.SignInAsync(account, contacts[0]);
        var pairs = new List<object>();
        foreach (var contact in contacts)
        {
            Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(registering, contact, null)).Status);
            pairs.Add(new { contact, code = bench.LastCodeTo(contact) });
        }

        var registered = await bench.PostAsync(registering, PersonRequests.Factor, JsonContent.Create(new { codes = pairs }));
        Assert.Equal(HttpStatusCode.Created, registered.Status);
        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        return (account, [.. JsonNode.Parse(registered.Body)!["codes"]!.AsArray().Select(code => code!.GetValue<string>())]);
    }

    private static async Task<string> NewCodeAsync(Bench bench, Signed person, string contact)
    {
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(person, contact, Pass())).Status);
        return bench.LastCodeTo(contact);
    }

    private static Task<Answer> ProveAsync(Bench bench, Signed person, string operation, string code, string target) =>
        bench.PostAsync(person, PersonRequests.FactorProofs, JsonContent.Create(new { operation, target, code }));

    private static string Other(string code) => (code[0] == '0' ? '1' : '0') + code[1..];

    private static string? Title(Answer answer) => JsonNode.Parse(answer.Body)!["title"]!.GetValue<string>();

    private static List<string> ErrorFields(Answer answer) =>
        [.. JsonNode.Parse(answer.Body)!["errors"]!.AsObject().Select(field => field.Key)];

    private static Task<List<string>> RecoveriesOfAsync(Bench bench, Guid account) =>
        bench.ReadAsync("select id::text from identity.recoveries where account_id = @id", ("id", account));

    private static Task<List<string>> UsedAsync(Bench bench, string contact) =>
        bench.ReadAsync(
            "select coalesce(live_used, false)::text from identity.code_challenges where normalized_value = @v", ("v", Normalized(contact)));

    [GeneratedRegex(@"https://id\.saasbtp\.ci/stop#(?<secret>[A-Za-z0-9_-]{22})(?![A-Za-z0-9_-])", RegexOptions.CultureInvariant)]
    private static partial Regex StopLinkPattern();
}
