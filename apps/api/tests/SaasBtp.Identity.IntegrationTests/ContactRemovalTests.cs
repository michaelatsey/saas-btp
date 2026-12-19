using static SaasBtp.Identity.IntegrationTests.ContactAdditionTests;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// Removing and changing a contact while signed in, on the identity host's real pipeline and PostgreSQL (TSK-4;
/// contract.md §3.2, §4, §9; #277): <c>POST /api/v1/me/contacts/removals</c> and
/// <c>POST /api/v1/me/contacts/changes</c>, on the addition's bench (<see cref="ContactAdditionTests.Bench"/>).
/// </summary>
public sealed class ContactRemovalTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string Removals = PersonRequests.ContactRemovals;

    private const string Changes = PersonRequests.ContactChanges;

    private const string MustBeProved = "The contact must be proved.";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// BP002-AC-26: an account holding P1 and E1 removes E1 with its code: it holds P1 only, the code is used,
    /// and P1 and E1 each receive "Contact removed".
    /// </summary>
    [Fact]
    public async Task BP002_AC_26_RemovingAContactWithItsCodeLeavesTheOtherAndNotifiesBoth()
    {
        await using var bench = await Bench.StartAsync(database, day: 1);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, e1, null)).Status);

        var removed = await RemoveAsync(bench, awa, e1, bench.LastCodeTo(e1));

        Assert.Equal(HttpStatusCode.NoContent, removed.Status);
        Assert.Empty(removed.Body);
        Assert.Equal([p1], await bench.ContactsOfAsync(awa.Account));
        Assert.Equal(["true"], await UsedAsync(bench, e1));
        Assert.Equal(["true"], await bench.ReadAsync("select (updated_at is not null and updated_by = @by)::text from identity.accounts where id = @id", ("by", awa.Account.ToString("D")), ("id", awa.Account)));
        Assert.Equal(
            new[] { "contact_removed|" + e1, "contact_removed|" + p1 }.Order(StringComparer.Ordinal),
            (await bench.NoticesOfAsync(awa.Account)).Order(StringComparer.Ordinal));
        var notice = Assert.Single(await bench.NoticeSmsEventuallyAsync(p1));
        Assert.Contains("a été retiré de votre compte", notice.Body, StringComparison.Ordinal);
        Assert.Contains("a***@example.ci", notice.Body, StringComparison.Ordinal);
        await Bench.UntilAsync(() => bench.Stub.Emails.Any(email => email.To.Contains(e1) && email.Subject == "Contact retiré"));
    }

    /// <summary>
    /// BP002-AC-25: an account holding P1 changes it for P2 with both codes: in one operation it holds P2 and no
    /// longer P1, both codes used; P1 receives "Contact changed", with the dispute instruction and the operator's
    /// phone and e-mail, and P2 receives no notice.
    /// </summary>
    [Fact]
    public async Task BP002_AC_25_ChangingAContactHoldsTheNewOneAndNotifiesTheFormer()
    {
        await using var bench = await Bench.StartAsync(database, day: 2);
        var (p1, p2) = (Phone(), Phone());
        var awa = await bench.SignInAsync(p1);
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, p1, null)).Status);
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, p2, Pass())).Status);

        var changed = await ChangeAsync(bench, awa, p1, bench.LastCodeTo(p1), p2, bench.LastCodeTo(p2));

        Assert.Equal(HttpStatusCode.OK, changed.Status);
        using (var body = JsonDocument.Parse(changed.Body))
        {
            var contact = Assert.Single(body.RootElement.GetProperty("contacts").EnumerateArray());
            Assert.Equal("phone", contact.GetProperty("kind").GetString());
            Assert.Equal(p2, contact.GetProperty("value").GetString());
            Assert.True(contact.GetProperty("confirmed").GetBoolean());
        }

        Assert.Equal([p2], await bench.ContactsOfAsync(awa.Account));
        Assert.Equal(["true"], await UsedAsync(bench, p1));
        Assert.Equal(["true"], await UsedAsync(bench, p2));
        Assert.Equal(["contact_changed|" + p1], await bench.NoticesOfAsync(awa.Account));
        var notice = Assert.Single(await bench.NoticeSmsEventuallyAsync(p1));
        Assert.Contains("a été remplacé sur votre compte", notice.Body, StringComparison.Ordinal);
        Assert.Contains("****" + p1[^4..], notice.Body, StringComparison.Ordinal);
        Assert.Contains("Si ce n'est pas vous, contactez l'opérateur", notice.Body, StringComparison.Ordinal);
        Assert.Contains("+2252722204000", notice.Body, StringComparison.Ordinal);
        Assert.Contains("operateur@saasbtp.ci", notice.Body, StringComparison.Ordinal);
        Assert.All(bench.Stub.Sms.Where(sms => sms.To == p2), sms => Assert.Contains("votre code est", sms.Body, StringComparison.Ordinal));
    }

    /// <summary>
    /// BP002-AC-27: the account's last contact, with its correct code, is answered 409 "The last contact cannot be
    /// removed."; the account is unchanged, the code unused, its failure count back to zero, and no notice.
    /// </summary>
    [Fact]
    public async Task BP002_AC_27_TheLastContactIsNotRemoved()
    {
        await using var bench = await Bench.StartAsync(database, day: 3);
        var awa = await bench.SignInAsync(Phone());
        await bench.RequestCodeAsync(awa, awa.Contact, null);
        var code = bench.LastCodeTo(awa.Contact);
        Assert.Equal((HttpStatusCode)422, (await RemoveAsync(bench, awa, awa.Contact, Other(code))).Status);
        Assert.Equal(["1"], await bench.FailuresAsync(awa.Contact));
        var before = await bench.Person.SnapshotAsync();

        var refused = await RemoveAsync(bench, awa, awa.Contact, code);

        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.Equal("The last contact cannot be removed.", Title(refused));
        Assert.Equal(before, await bench.Person.SnapshotAsync());
        Assert.Equal(["0"], await bench.FailuresAsync(awa.Contact));
        Assert.Equal(["false"], await UsedAsync(bench, awa.Contact));
        Assert.Empty(await bench.NoticesOfAsync(awa.Account));
    }

    /// <summary>
    /// BP002-AC-28: a removal without the code, the property omitted or null, is answered 403 "The contact must be
    /// proved.": nothing removed, no challenge row taken, nothing sent.
    /// </summary>
    [Fact]
    public async Task BP002_AC_28_ARemovalWithoutTheCodeIs403AndRemovesNothing()
    {
        await using var bench = await Bench.StartAsync(database, day: 4);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        var before = await bench.Person.SnapshotAsync();

        var omitted = await bench.PostAsync(awa, Removals, new StringContent($$"""{"contact":"{{e1}}"}""", Encoding.UTF8, "application/json"));
        var nulled = await RemoveAsync(bench, awa, e1, null);

        foreach (var refused in new[] { omitted, nulled })
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
            Assert.Equal(MustBeProved, Title(refused));
        }

        Assert.Equal(before, await bench.Person.SnapshotAsync());
        Assert.Empty(await bench.ChallengeRowsAsync(e1));
        Assert.Empty(bench.Stub.Requests);
    }

    /// <summary>
    /// INV-ACCESS-11: two removals at once of an account's two contacts, each with its code, serialize on the
    /// account's row: one is answered 204 and the other 409, and the account keeps one contact.
    /// </summary>
    [Fact]
    public async Task INV_ACCESS_11_TwoRemovalsAtOnceOfBothContactsLeaveOne()
    {
        const string application = "contact-removal-both";
        await using var bench = await Bench.StartAsync(database, day: 5, application: application);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        await bench.RequestCodeAsync(awa, p1, null);
        await bench.RequestCodeAsync(awa, e1, null);

        Task<Answer> first;
        Task<Answer> second;
        await using (await bench.Person.HoldAsync("select id from identity.accounts where id = @id for update", ("id", awa.Account)))
        {
            first = RemoveAsync(bench, awa, p1, bench.LastCodeTo(p1));
            second = RemoveAsync(bench, awa, e1, bench.LastCodeTo(e1));
            await bench.Person.WaitingAsync(application, 2);
        }

        var statuses = (await Task.WhenAll(first, second)).Select(answer => answer.Status).Order().ToList();
        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], statuses);
        Assert.Single(await bench.ContactsOfAsync(awa.Account));
        Assert.Equal(2, (await bench.NoticesOfAsync(awa.Account)).Count);
    }

    /// <summary>
    /// A contact the account does not hold, with its correct code: 204, nothing written but the failure count's
    /// return to zero, the code not used, no notice (the maintainer's decision on #277).
    /// </summary>
    [Fact]
    public async Task AContactTheAccountDoesNotHoldIsAnswered204AndNothingIsDone()
    {
        await using var bench = await Bench.StartAsync(database, day: 6);
        var awa = await bench.SignInAsync(Phone());
        var e1 = Email();
        await bench.RequestCodeAsync(awa, e1, Pass());
        var code = bench.LastCodeTo(e1);
        Assert.Equal((HttpStatusCode)422, (await RemoveAsync(bench, awa, e1, Other(code))).Status);
        Assert.Equal(["1"], await bench.FailuresAsync(e1));
        var before = await bench.Person.SnapshotAsync();

        var answer = await RemoveAsync(bench, awa, e1, code);

        Assert.Equal(HttpStatusCode.NoContent, answer.Status);
        Assert.Equal(before, await bench.Person.SnapshotAsync());
        Assert.Equal(["0"], await bench.FailuresAsync(e1));
        Assert.Equal(["false"], await UsedAsync(bench, e1));
        Assert.Empty(await bench.NoticesOfAsync(awa.Account));
    }

    /// <summary>
    /// A change whose former contact the account does not hold, both codes correct: 403 "The contact must be
    /// proved.", never carried out as an addition; both failure counts back to zero, neither code used, nothing
    /// else written (the maintainer's decision on #277). Behind a wrong former code, a wrong new code is not
    /// counted: the answer names the former's only.
    /// </summary>
    [Fact]
    public async Task AChangeOfAContactTheAccountDoesNotHoldIs403AndOnlyResetsTheCounts()
    {
        await using var bench = await Bench.StartAsync(database, day: 7);
        var awa = await bench.SignInAsync(Phone());
        var (e1, e2) = (Email(), Email());
        await bench.RequestCodeAsync(awa, e1, Pass());
        await bench.RequestCodeAsync(awa, e2, Pass());
        var (code1, code2) = (bench.LastCodeTo(e1), bench.LastCodeTo(e2));
        Assert.Equal(["new.code"], Fields(await ChangeAsync(bench, awa, e1, code1, e2, Other(code2))));
        Assert.Equal(["0"], await bench.FailuresAsync(e1));
        Assert.Equal(["1"], await bench.FailuresAsync(e2));

        // Behind a wrong former code the new one is not verified: its wrong code is not counted.
        Assert.Equal(["former.code"], Fields(await ChangeAsync(bench, awa, e1, Other(code1), e2, Other(code2))));
        Assert.Equal(["1"], await bench.FailuresAsync(e1));
        Assert.Equal(["1"], await bench.FailuresAsync(e2));
        var before = await bench.Person.SnapshotAsync();

        var refused = await ChangeAsync(bench, awa, e1, code1, e2, code2);

        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal(MustBeProved, Title(refused));
        Assert.Equal(before, await bench.Person.SnapshotAsync());
        Assert.Equal(["0"], await bench.FailuresAsync(e1));
        Assert.Equal(["0"], await bench.FailuresAsync(e2));
        Assert.Equal(["false"], await UsedAsync(bench, e1));
        Assert.Equal(["false"], await UsedAsync(bench, e2));
        Assert.Empty(await bench.NoticesOfAsync(awa.Account));
    }

    /// <summary>
    /// A change to a contact the account already holds, or to the former contact itself: 200 with the contacts
    /// as they are, neither code used, no notice, the former contact still held; nothing written but the codes'
    /// failure counts, raised by wrong codes before and committed back to zero (the maintainer's decision on #277).
    /// </summary>
    [Fact]
    public async Task AChangeToAHeldContactOrToTheSameIsAnswered200AndNothingIsDone()
    {
        await using var bench = await Bench.StartAsync(database, day: 8);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        await bench.RequestCodeAsync(awa, p1, null);
        await bench.RequestCodeAsync(awa, e1, null);
        var (codeP1, codeE1) = (bench.LastCodeTo(p1), bench.LastCodeTo(e1));
        Assert.Equal(["new.code"], Fields(await ChangeAsync(bench, awa, p1, codeP1, e1, Other(codeE1))));
        Assert.Equal(["former.code"], Fields(await ChangeAsync(bench, awa, p1, Other(codeP1), e1, codeE1)));
        Assert.Equal(["1"], await bench.FailuresAsync(p1));
        Assert.Equal(["1"], await bench.FailuresAsync(e1));
        var before = await bench.Person.SnapshotAsync();

        var held = await ChangeAsync(bench, awa, p1, codeP1, e1, codeE1);

        Assert.Equal(["0"], await bench.FailuresAsync(p1));
        Assert.Equal(["0"], await bench.FailuresAsync(e1));
        Assert.Equal(["former.code"], Fields(await ChangeAsync(bench, awa, p1, Other(codeP1), p1, Other(codeP1))));
        Assert.Equal(["1"], await bench.FailuresAsync(p1));

        var same = await ChangeAsync(bench, awa, p1, codeP1, p1, codeP1);

        Assert.Equal(["0"], await bench.FailuresAsync(p1));
        foreach (var answer in new[] { held, same })
        {
            Assert.Equal(HttpStatusCode.OK, answer.Status);
            using var body = JsonDocument.Parse(answer.Body);
            Assert.Equal(
                new[] { p1, e1 }.Order(StringComparer.Ordinal),
                body.RootElement.GetProperty("contacts").EnumerateArray().Select(contact => contact.GetProperty("value").GetString()).Order(StringComparer.Ordinal));
        }

        Assert.Equal(before, await bench.Person.SnapshotAsync());
        Assert.Equal(["false"], await UsedAsync(bench, p1));
        Assert.Equal(["false"], await UsedAsync(bench, e1));
        Assert.Empty(await bench.NoticesOfAsync(awa.Account));
    }

    /// <summary>
    /// A change to another account's contact, both codes correct: 409 "The contact belongs to another account.",
    /// neither account changed, neither code used.
    /// </summary>
    [Fact]
    public async Task AChangeToAnotherAccountsContactIs409AndChangesNeither()
    {
        await using var bench = await Bench.StartAsync(database, day: 9);
        var e1 = Email();
        var koffi = await bench.SeedAsync(e1);
        var awa = await bench.SignInAsync(Phone());
        await bench.RequestCodeAsync(awa, awa.Contact, null);
        await bench.RequestCodeAsync(awa, e1, Pass());
        var before = await bench.Person.SnapshotAsync();

        var refused = await ChangeAsync(bench, awa, awa.Contact, bench.LastCodeTo(awa.Contact), e1, bench.LastCodeTo(e1));

        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.Equal("The contact belongs to another account.", Title(refused));
        Assert.Equal(before, await bench.Person.SnapshotAsync());
        Assert.Equal([e1], await bench.ContactsOfAsync(koffi));
        Assert.Equal(["false"], await UsedAsync(bench, awa.Contact));
        Assert.Equal(["false"], await UsedAsync(bench, e1));
        Assert.Empty(await bench.NoticesOfAsync(awa.Account));
        Assert.Empty(await bench.NoticesOfAsync(koffi));
    }

    /// <summary>
    /// The body is answered before anything is held (contract.md §3.2): a contact that cannot be read, a new
    /// contact's code missing or a code that is not 8 digits is 422 naming each field at fault, with its message,
    /// and no well-formed field beside it, before a missing former code's 403; no account changed, no challenge row
    /// taken, nothing sent.
    /// </summary>
    [Fact]
    public async Task TheBodysFaultsAre422NamingTheirFieldsBeforeAMissingCodes403()
    {
        await using var bench = await Bench.StartAsync(database, day: 10);
        var awa = await bench.SignInAsync(Phone());
        var (off, e1) = ("+33612345678", Email());
        var before = await bench.Person.SnapshotAsync();

        foreach (var written in new[] { null, "12345678" })
        {
            var contact = await RemoveAsync(bench, awa, off, written);
            Assert.Equal(["contact"], Fields(contact));
            Assert.Contains("The contact must be a mobile phone number or an e-mail address.", contact.Body, StringComparison.Ordinal);
        }

        var code = await RemoveAsync(bench, awa, e1, "1234");
        Assert.Equal(["code"], Fields(code));
        Assert.Contains("The code is wrong.", code.Body, StringComparison.Ordinal);
        Assert.Equal(["contact"], Fields(await bench.PostAsync(awa, Removals, new StringContent("{}", Encoding.UTF8, "application/json"))));

        Assert.Equal(["former.contact"], Fields(await ChangeAsync(bench, awa, off, null, e1, "12345678")));
        Assert.Equal(["former.contact"], Fields(await ChangeAsync(bench, awa, off, "12345678", e1, "12345678")));
        var unreadableNew = await ChangeAsync(bench, awa, awa.Contact, "12345678", off, "12345678");
        Assert.Equal(["new.contact"], Fields(unreadableNew));
        Assert.Contains("The contact must be a mobile phone number or an e-mail address.", unreadableNew.Body, StringComparison.Ordinal);
        Assert.Equal(["new.code"], Fields(await ChangeAsync(bench, awa, awa.Contact, null, e1, null)));
        Assert.Equal(["former.code"], Fields(await ChangeAsync(bench, awa, awa.Contact, "12", e1, "12345678")));
        var every = await ChangeAsync(bench, awa, off, "12", off, "abcdefgh");
        Assert.Equal(["former.code", "former.contact", "new.code", "new.contact"], Fields(every));
        Assert.Equal(["new.code", "new.contact"], Fields(await bench.PostAsync(awa, Changes, JsonContent.Create(new { former = new { contact = awa.Contact } }))));

        var unproved = await ChangeAsync(bench, awa, awa.Contact, null, e1, "12345678");
        Assert.Equal(HttpStatusCode.Forbidden, unproved.Status);
        Assert.Equal(MustBeProved, Title(unproved));

        Assert.Equal(before, await bench.Person.SnapshotAsync());
        Assert.Empty(await bench.ChallengeRowsAsync(off));
        Assert.Empty(await bench.ChallengeRowsAsync(e1));
        Assert.Empty(await bench.ChallengeRowsAsync(awa.Contact));
        Assert.Empty(bench.Stub.Requests);
    }

    /// <summary>
    /// A removal's wrong, replaced, expired or locked code is answered 422, 410, 410 and 429 as at sign-in, the same
    /// whole response for a held contact, another account's and an unheld one; no account changes.
    /// </summary>
    [Fact]
    public async Task ARemovalsCodeFaultsAnswerTheSameForAHeldAnotherAccountsAndAnUnheldContact()
    {
        await using var bench = await Bench.StartAsync(database, day: 11);
        var (e1, e2, e3) = (Email(), Email(), Email());
        await bench.SeedAsync(e2);
        var awa = await bench.SignInAsync(Phone(), e1);
        string[] contacts = [e1, e2, e3];
        await RequestAllAsync(bench, awa, contacts);
        var first = contacts.Select(bench.LastCodeTo).ToArray();
        var before = await bench.AccountsAsync();

        var wrong = await SameForAllAsync(index => RemoveAsync(bench, awa, contacts[index], Other(first[index])));
        Assert.StartsWith("422", wrong, StringComparison.Ordinal);
        Assert.Contains("\"code\":[\"The code is wrong.\"]", wrong, StringComparison.Ordinal);

        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        await RequestAllAsync(bench, awa, contacts);
        var replaced = await SameForAllAsync(index => RemoveAsync(bench, awa, contacts[index], first[index]));
        Assert.StartsWith("410", replaced, StringComparison.Ordinal);
        Assert.Contains("The code has expired.", replaced, StringComparison.Ordinal);

        var second = contacts.Select(bench.LastCodeTo).ToArray();
        bench.Clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));
        awa = await bench.SignInAsync(awa.Account, awa.Contact);
        Assert.StartsWith("410", await SameForAllAsync(index => RemoveAsync(bench, awa, contacts[index], second[index])), StringComparison.Ordinal);

        var locked = await LockedForAllAsync(index => RemoveAsync(bench, awa, contacts[index], Other(second[index])));
        Assert.Contains("Retry-After: 900\n", locked, StringComparison.Ordinal);
        Assert.Contains("Too many attempts.", locked, StringComparison.Ordinal);
        Assert.Equal(before, await bench.AccountsAsync());
        Assert.Empty(await bench.NoticesOfAsync(awa.Account));
    }

    /// <summary>
    /// A change's new contact's wrong, replaced or locked code, the former's correct, is answered the same whole
    /// response for a new contact another account holds and for one no account holds; neither account changes.
    /// </summary>
    [Fact]
    public async Task AChangesNewCodeFaultsAnswerTheSameForAnotherAccountsContactAndAnUnheldOne()
    {
        await using var bench = await Bench.StartAsync(database, day: 12);
        var (e2, e3) = (Email(), Email());
        var koffi = await bench.SeedAsync(e2);
        var awa = await bench.SignInAsync(Phone());
        await bench.RequestCodeAsync(awa, awa.Contact, null);
        var former = bench.LastCodeTo(awa.Contact);
        string[] contacts = [e2, e3];
        await RequestAllAsync(bench, awa, contacts);
        var first = contacts.Select(bench.LastCodeTo).ToArray();
        var before = await bench.AccountsAsync();

        var wrong = await SameForAllAsync(index => ChangeAsync(bench, awa, awa.Contact, former, contacts[index], Other(first[index])), contacts.Length);
        Assert.StartsWith("422", wrong, StringComparison.Ordinal);
        Assert.Contains("\"new.code\":[\"The code is wrong.\"]", wrong, StringComparison.Ordinal);

        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        await RequestAllAsync(bench, awa, contacts);
        var replaced = await SameForAllAsync(index => ChangeAsync(bench, awa, awa.Contact, former, contacts[index], first[index]), contacts.Length);
        Assert.StartsWith("410", replaced, StringComparison.Ordinal);

        var second = contacts.Select(bench.LastCodeTo).ToArray();
        var locked = await LockedForAllAsync(index => ChangeAsync(bench, awa, awa.Contact, former, contacts[index], Other(second[index])), contacts.Length);
        Assert.Contains("Retry-After: 900\n", locked, StringComparison.Ordinal);
        Assert.Equal(before, await bench.AccountsAsync());
        Assert.Equal([e2], await bench.ContactsOfAsync(koffi));
        Assert.Equal(["false"], await UsedAsync(bench, awa.Contact));
        Assert.Empty(await bench.NoticesOfAsync(awa.Account));
        Assert.Empty(await bench.NoticesOfAsync(koffi));
    }

    /// <summary>
    /// The session ended while a removal, then a change, waits on its re-read of the session: 401 with the bare
    /// challenge, no contact removed or changed, the codes unused and the challenges unchanged, no notice.
    /// </summary>
    [Fact]
    public async Task ASessionEndedWhileARemovalOrAChangeHoldsItsUnitOfWorkIs401AndChangesNothing()
    {
        const string application = "contact-removal-ended";
        await using var bench = await Bench.StartAsync(database, day: 13, application: application);
        var (p1, e1, p2) = (Phone(), Email(), Phone());
        var awa = await bench.SignInAsync(p1, e1);
        await bench.RequestCodeAsync(awa, e1, null);
        await bench.RequestCodeAsync(awa, p1, null);
        await bench.RequestCodeAsync(awa, p2, Pass());
        var challenges = new[] { await bench.ChallengeAsync(e1), await bench.ChallengeAsync(p1), await bench.ChallengeAsync(p2) };
        var accounts = await bench.AccountsAsync();

        foreach (var operation in new Func<Signed, Task<Answer>>[]
        {
            signed => RemoveAsync(bench, signed, e1, bench.LastCodeTo(e1)),
            signed => ChangeAsync(bench, signed, p1, bench.LastCodeTo(p1), p2, bench.LastCodeTo(p2)),
        })
        {
            Task<Answer> answer;
            await using (var revoking = await bench.RevokingAsync(awa.Session.Session))
            {
                answer = operation(awa);
                await bench.Person.WaitingAsync(application, 1);
                await revoking.CommitAsync();
            }

            (await answer).AssertBare401();
            awa = await bench.SignInAsync(awa.Account, awa.Contact);
        }

        Assert.Equal(accounts, await bench.AccountsAsync());
        Assert.Equal(challenges, new[] { await bench.ChallengeAsync(e1), await bench.ChallengeAsync(p1), await bench.ChallengeAsync(p2) });
        Assert.Empty(await bench.NoticesOfAsync(awa.Account));
    }

    /// <summary>
    /// INV-ACCESS-10, a recovery's effect racing a change (#482): the change has staged everything (the former contact
    /// removed, the new one added, both codes used, the notice inserted) when another account takes the new contact,
    /// without its challenge as an effect does, while the change waits on its re-read of the session, and the commit is
    /// refused by the contacts' unique key. Answered 409 as a contact another account holds; the former contact still
    /// held, the new one not, the account's stamp unchanged, both codes unused, no notice persisted or sent.
    /// </summary>
    [Fact]
    public async Task INV_ACCESS_10_AChangeWhoseNewContactIsTakenAfterStagingIsAnswered409AndWritesNothing()
    {
        const string application = "contact-change-rollback";
        await using var bench = await Bench.StartAsync(database, day: 14, application: application);
        var p2 = Phone();
        var koffi = await bench.SeedAsync(Email());
        var awa = await bench.SignInAsync(Phone());
        await bench.RequestCodeAsync(awa, awa.Contact, null);
        await bench.RequestCodeAsync(awa, p2, Pass());
        var account = await bench.ReadAsync("select u::text from identity.accounts u where id = @id", ("id", awa.Account));
        var sms = bench.Stub.Sms.Count;

        Task<Answer> answer;
        await using (await bench.Person.HoldAsync("select id from identity.authorizations where id = @id for update", ("id", awa.Session.Session)))
        {
            answer = ChangeAsync(bench, awa, awa.Contact, bench.LastCodeTo(awa.Contact), p2, bench.LastCodeTo(p2));
            await bench.Person.WaitingAsync(application, 1);
            await bench.ExecuteAsync(
                """
                insert into identity.contacts (id, account_id, kind, value, normalized_value, confirmed_at)
                values (@id, @account, 'phone', @value, @value, now())
                """,
                ("id", Guid.CreateVersion7()),
                ("account", koffi),
                ("value", p2));
        }

        var refused = await answer;
        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.Equal("The contact belongs to another account.", Title(refused));
        Assert.Equal([awa.Contact], await bench.ContactsOfAsync(awa.Account));
        Assert.Contains(p2, await bench.ContactsOfAsync(koffi));
        Assert.Equal(account, await bench.ReadAsync("select u::text from identity.accounts u where id = @id", ("id", awa.Account)));
        Assert.Equal(["false"], await UsedAsync(bench, awa.Contact));
        Assert.Equal(["false"], await UsedAsync(bench, p2));
        Assert.Empty(await bench.NoticesOfAsync(awa.Account));
        Assert.Equal(sms, bench.Stub.Sms.Count);
    }

    /// <summary>
    /// Both endpoints require a signed-in person (ADR-ARCH-057 decision 3): without a token, with the API's token,
    /// or with an ended session's, 401 with the bare challenge, the body not read; a body that cannot be read is
    /// 400 with no body.
    /// </summary>
    [Fact]
    public async Task BothEndpointsRefuseARequestThatIsNotSignedInAndABodyThatCannotBeRead()
    {
        await using var bench = await Bench.StartAsync(database, day: 15);
        var awa = await bench.SignInAsync(Phone());
        await bench.RevokeAsync(awa.Session.Session);
        var live = await bench.SignInAsync(awa.Account, awa.Contact);

        foreach (var path in new[] { Removals, Changes })
        {
            (await bench.Person.SendAsync(HttpMethod.Post, path)).AssertBare401();
            (await bench.Person.SendAsync(HttpMethod.Post, path, live.Session.ApiToken)).AssertBare401();
            (await bench.PostAsync(awa, path, new StringContent("[]", Encoding.UTF8, "application/json"))).AssertBare401();

            foreach (var content in new[] { new StringContent("[]", Encoding.UTF8, "application/json"), new StringContent("contact", Encoding.UTF8, "text/plain") })
            {
                var answer = await bench.PostAsync(live, path, content);
                Assert.Equal(HttpStatusCode.BadRequest, answer.Status);
                Assert.Empty(answer.Body);
            }
        }

        Assert.Empty(bench.Stub.Requests);
    }

    private static Task<Answer> RemoveAsync(Bench bench, Signed person, string contact, string? code) =>
        bench.PostAsync(person, Removals, JsonContent.Create(new { contact, code }));

    private static Task<Answer> ChangeAsync(Bench bench, Signed person, string former, string? formerCode, string replacement, string? replacementCode) =>
        bench.PostAsync(person, Changes, JsonContent.Create(new { former = new { contact = former, code = formerCode }, @new = new { contact = replacement, code = replacementCode } }));

    private static async Task RequestAllAsync(Bench bench, Signed person, IEnumerable<string> contacts)
    {
        foreach (var contact in contacts)
            Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(person, contact, Pass())).Status);
    }

    /// <summary>The whole response of <paramref name="answer"/> for each contact index, asserted the same for all.</summary>
    private static async Task<string> SameForAllAsync(Func<int, Task<Answer>> answer, int count = 3)
    {
        var first = (await answer(0)).Snapshot;
        for (var index = 1; index < count; index++)
            Assert.Equal(first, (await answer(index)).Snapshot);
        return first;
    }

    /// <summary>Wrong codes for each contact index until the first 429, each round the same whole response for all.</summary>
    private static async Task<string> LockedForAllAsync(Func<int, Task<Answer>> answer, int count = 3)
    {
        for (var attempt = 0; attempt < 12; attempt++)
        {
            var one = await SameForAllAsync(answer, count);
            if (one.StartsWith("429", StringComparison.Ordinal))
                return one;
        }

        Assert.Fail("No attempt was answered 429.");
        return string.Empty;
    }

    private static Task<List<string>> UsedAsync(Bench bench, string contact) =>
        bench.ReadAsync("select coalesce(live_used, false)::text from identity.code_challenges where normalized_value = @v", ("v", Normalized(contact)));

    private static string? Title(Answer answer)
    {
        using var problem = JsonDocument.Parse(answer.Body);
        return problem.RootElement.GetProperty("title").GetString();
    }

    /// <summary>The fields a 422 names, sorted.</summary>
    private static List<string> Fields(Answer answer)
    {
        Assert.Equal((HttpStatusCode)422, answer.Status);
        using var problem = JsonDocument.Parse(answer.Body);
        return [.. problem.RootElement.GetProperty("errors").EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal)];
    }
}
