using static SaasBtp.Identity.IntegrationTests.ContactAdditionTests;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The limit on code tries per client address, across contacts (ADR-ARCH-076; #439), on the signed-in routes that
/// take a contact code, on the identity host's real pipeline and PostgreSQL, with the bench of
/// <see cref="ContactAdditionTests"/>: the address filled with real wrong codes for contacts nobody asked a code for,
/// each counted against its contact (contract.md §3.2) and against the address. The sign-in pages' code step is
/// <see cref="SignInPagesTests"/>'.
/// </summary>
public sealed class CodeTriesPerAddressTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string Contacts = PersonRequests.Contacts;

    /// <summary>The bench's default peer address is <c>203.0.113.9</c>; this one is another.</summary>
    private static readonly IPAddress Elsewhere = IPAddress.Parse("198.51.100.7");

    /// <summary>
    /// Above the limit, an addition is refused 429 with the same whole response for a contact another account holds,
    /// one no account holds and a locked one, even with the right code: no challenge row created, no failure counted,
    /// the code not used. Below the limit nothing changed: the hundredth wrong code was answered 422. Another address
    /// adds the contact with the same code.
    /// </summary>
    [Fact]
    public async Task AboveTheLimitAnAdditionIsTheSameWhole429ForEveryContactAndAnotherAddressIsNotAffected()
    {
        await using var bench = await Bench.StartAsync(database, day: 1);
        var awa = await bench.SignInAsync(Phone());
        var (held, unheld, locked) = (Email(), Email(), Email());
        await bench.SeedAsync(held);
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, unheld, Pass())).Status);
        var code = bench.LastCodeTo(unheld);

        // Ten wrong codes lock a contact, the tenth counted too; then 89 for contacts nobody asked a code for.
        for (var attempt = 1; attempt <= 10; attempt++)
            Assert.Equal(attempt < 10 ? HttpStatusCode.UnprocessableEntity : HttpStatusCode.TooManyRequests, (await bench.AddAsync(awa, locked, "12345678")).Status);
        await FillAsync(bench, awa, 89);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await bench.AddAsync(awa, Email(), "12345678")).Status);

        var heldAnswer = await bench.AddSnapshotAsync(awa, held, "12345678");
        Assert.StartsWith("429\n", heldAnswer, StringComparison.Ordinal);
        Assert.Contains("Retry-After: 3600\n", heldAnswer, StringComparison.Ordinal);
        Assert.Contains("Too many attempts.", heldAnswer, StringComparison.Ordinal);
        Assert.Equal(heldAnswer, await bench.AddSnapshotAsync(awa, unheld, "12345678"));
        Assert.Equal(heldAnswer, await bench.AddSnapshotAsync(awa, unheld, code));
        Assert.Equal(heldAnswer, await bench.AddSnapshotAsync(awa, locked, "12345678"));

        Assert.Empty(await bench.ChallengeRowsAsync(held));
        Assert.Equal(["0"], await bench.FailuresAsync(unheld));
        Assert.Equal(["10"], await bench.FailuresAsync(locked));
        Assert.Equal([awa.Contact], await bench.ContactsOfAsync(awa.Account));

        bench.From = Elsewhere;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await bench.AddAsync(awa, held, "12345678")).Status);
        Assert.Equal(HttpStatusCode.Created, (await bench.AddAsync(awa, unheld, code)).Status);
    }

    /// <summary>
    /// Above the limit, a removal by code, a change and a factor registration are refused 429 "Too many attempts."
    /// with the address's time, their codes neither verified nor used; from another address the same codes are
    /// verified.
    /// </summary>
    [Fact]
    public async Task AboveTheLimitARemovalAChangeAndAFactorRegistrationAreRefusedAndAnotherAddressIsNot()
    {
        await using var bench = await Bench.StartAsync(database, day: 2);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, e1, null)).Status);
        var e1Code = bench.LastCodeTo(e1);
        await FillAsync(bench, awa, Limit);

        var removal = await bench.PostAsync(awa, PersonRequests.ContactRemovals, JsonContent.Create(new { contact = e1, code = e1Code }));
        var change = await bench.PostAsync(
            awa,
            PersonRequests.ContactChanges,
            JsonContent.Create(new { former = new { contact = e1, code = e1Code }, @new = new { contact = Email(), code = "12345678" } }));
        var registration = await bench.PostAsync(
            awa, PersonRequests.Factor, JsonContent.Create(new { codes = new[] { new { contact = p1, code = "12345678" }, new { contact = e1, code = e1Code } } }));

        foreach (var refused in new[] { removal, change, registration })
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, refused.Status);
            Assert.Equal("3600", refused.RetryAfter);
            Assert.Contains("Too many attempts.", refused.Body, StringComparison.Ordinal);
        }

        Assert.Equal(["0"], await bench.FailuresAsync(e1));
        Assert.Empty(await bench.ChallengeRowsAsync(p1));
        Assert.Empty(await FactorAsync(bench, awa));
        Assert.Equal([.. new[] { p1, e1 }.Order(StringComparer.Ordinal)], await bench.ContactsOfAsync(awa.Account));

        bench.From = Elsewhere;
        Assert.Equal(
            HttpStatusCode.UnprocessableEntity,
            (await bench.PostAsync(awa, PersonRequests.Factor, JsonContent.Create(new { codes = new[] { new { contact = p1, code = "12345678" }, new { contact = e1, code = e1Code } } }))).Status);
        Assert.Equal(["1"], await bench.FailuresAsync(p1));
        var replacement = Email();
        var verified = await bench.PostAsync(
            awa,
            PersonRequests.ContactChanges,
            JsonContent.Create(new { former = new { contact = e1, code = e1Code }, @new = new { contact = replacement, code = "12345678" } }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, verified.Status);
        Assert.Contains("new.code", verified.Body, StringComparison.Ordinal);
        Assert.Equal(["1"], await bench.FailuresAsync(replacement));
        Assert.Equal(HttpStatusCode.NoContent, (await bench.PostAsync(awa, PersonRequests.ContactRemovals, JsonContent.Create(new { contact = e1, code = e1Code }))).Status);
    }

    /// <summary>
    /// Above the limit, the stop at sign-in is refused with the same whole 429 for a suspended contact's right code and for a
    /// contact no account holds (#283): no code verified or used, no challenge created, the recovery still pending. An
    /// hour later the same code is verified, and answered as expired.
    /// </summary>
    [Fact]
    public async Task AboveTheLimitTheStopAtSignInIsTheSameWhole429ForEveryContact()
    {
        await using var bench = await Bench.StartAsync(database, day: 21);
        var (p1, e1, free) = (Phone(), Email(), Phone());
        var awa = await bench.SignInAsync(e1, p1);
        Assert.Equal(HttpStatusCode.Accepted, (await RecoveryEndings.AskAsync(bench, awa, p1)).Status);
        var code = await RecoveryEndings.CodeAsync(bench, p1);
        await FillAsync(bench, await bench.SignInAsync(Phone()), Limit);

        var refused = await RecoveryEndings.StopAsync(bench, p1, code);

        Assert.Equal((HttpStatusCode.TooManyRequests, "3600"), (refused.Status, refused.RetryAfter));
        Assert.Equal(refused.Snapshot, (await RecoveryEndings.StopAsync(bench, free, "12345678")).Snapshot);
        Assert.Equal(["false|0"], await RecoveryEndings.CodeStateAsync(bench, p1));
        Assert.Empty(await bench.ChallengeRowsAsync(free));
        Assert.Equal(["pending|-|-"], await RecoveryEndings.RecoveriesOfAsync(bench, awa.Account));

        bench.Clock.Advance(TimeSpan.FromMinutes(60));
        Assert.Equal(HttpStatusCode.Gone, (await RecoveryEndings.StopAsync(bench, p1, code)).Status);
    }

    /// <summary>
    /// Above the limit, a recovery that adds a contact is refused 429 with the address's time, its right code neither
    /// verified nor used and nothing recorded; from another address the same request is accepted. One that adds no
    /// contact takes no code, so the limit does not refuse it (#281).
    /// </summary>
    [Fact]
    public async Task AboveTheLimitARecoveryThatAddsAContactIsRefusedAndOneThatAddsNoneIsNot()
    {
        await using var bench = await Bench.StartAsync(database, day: 20);
        var (p1, e1, p3) = (Phone(), Email(), Phone());
        var awa = await bench.SignInAsync(e1, p1);
        var koffi = await bench.SignInAsync(Phone(), Email());
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, p3, Pass())).Status);
        var code = bench.LastCodeTo(p3);
        await FillAsync(bench, awa, Limit);

        Task<Answer> Recover() => bench.PostAsync(
            awa, PersonRequests.Recoveries, JsonContent.Create(new { removes = new[] { p1 }, @new = new { contact = p3, code } }));
        var before = await bench.ChallengeAsync(p3);
        var refused = await Recover();

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.Status);
        Assert.Equal("3600", refused.RetryAfter);
        Assert.Contains("Too many attempts.", refused.Body, StringComparison.Ordinal);
        Assert.Equal(before, await bench.ChallengeAsync(p3));
        Assert.Equal(["0"], await bench.ReadAsync("select count(*)::text from identity.recoveries where account_id = @id", ("id", awa.Account)));

        var withoutACode = await bench.PostAsync(
            koffi, PersonRequests.Recoveries, JsonContent.Create(new { removes = (await bench.ContactsOfAsync(koffi.Account)).Where(contact => contact != koffi.Contact) }));
        Assert.Equal(HttpStatusCode.Accepted, withoutACode.Status);

        bench.From = Elsewhere;
        Assert.Equal(HttpStatusCode.Accepted, (await Recover()).Status);
    }

    /// <summary>
    /// contract.md §3.2's order, the body, the pending recovery, then the codes: while a recovery is pending, every route
    /// that takes a contact code answers its 409 before the address's limit, and takes no place there. With one place
    /// left, each is sent a wrong code; the place is still free after them, for one wrong code of another person and
    /// no more; with none left, each is still 409, never 429 (BP002-R12, #281).
    /// </summary>
    [Fact]
    public async Task APendingRecoverysRefusalTakesNoPlaceAtTheAddressAndIsAnsweredBeforeItsLimit()
    {
        await using var bench = await Bench.StartAsync(database, day: 21);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        var koffi = await bench.SignInAsync(Phone());
        await FillAsync(bench, koffi, Limit - 1);
        await PendingRecoveries.InsertAsync(bench, awa, e1);

        const string wrong = "12345678";
        var everyContact = new { codes = new[] { new { contact = p1, code = wrong }, new { contact = e1, code = wrong } } };
        (HttpMethod Method, string Path, object Body)[] routes =
        [
            (HttpMethod.Post, PersonRequests.Recoveries, new { removes = new[] { e1 }, @new = new { contact = Phone(), code = wrong } }),
            (HttpMethod.Post, PersonRequests.Contacts, new { code = new { contact = Email(), code = wrong } }),
            (HttpMethod.Post, PersonRequests.ContactRemovals, new { contact = e1, code = wrong }),
            (HttpMethod.Post, PersonRequests.ContactChanges, new { former = new { contact = e1, code = wrong }, @new = new { contact = Email(), code = wrong } }),
            (HttpMethod.Post, PersonRequests.Factor, everyContact),
            (HttpMethod.Put, PersonRequests.Factor, everyContact),
            (HttpMethod.Delete, PersonRequests.Factor, everyContact),
        ];

        async Task EachIsThePendingRecoverys409Async()
        {
            foreach (var (method, path, body) in routes)
            {
                var refused = await bench.SendAsync(awa, method, path, JsonContent.Create(body));
                Assert.True(refused.Status == HttpStatusCode.Conflict, $"{method} {path}: {(int)refused.Status} {refused.Body}");
                Assert.Contains("A recovery of this account is pending.", refused.Body, StringComparison.Ordinal);
            }
        }

        await EachIsThePendingRecoverys409Async();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await bench.AddAsync(koffi, Email(), wrong)).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await bench.AddAsync(koffi, Email(), wrong)).Status);
        await EachIsThePendingRecoverys409Async();
    }

    /// <summary>
    /// Above the limit, a removal by code, a change and a factor registration each answer one whole 429, the same
    /// whatever their contacts (contract.md §4): the account's own contact with its right code or a wrong one, a
    /// contact another account holds, one no account holds, with or without its right code. Nothing is verified,
    /// created or counted.
    /// </summary>
    [Fact]
    public async Task AboveTheLimitARemovalAChangeAndARegistrationAreEachTheSameWhole429WhateverTheirContacts()
    {
        await using var bench = await Bench.StartAsync(database, day: 5);
        var (p1, e1, held, unheld) = (Phone(), Email(), Email(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        await bench.SeedAsync(held);
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, e1, null)).Status);
        var e1Code = bench.LastCodeTo(e1);
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, unheld, Pass())).Status);
        var unheldCode = bench.LastCodeTo(unheld);
        await FillAsync(bench, awa, Limit);

        async Task<string> Removal(string contact, string code) =>
            (await bench.PostAsync(awa, PersonRequests.ContactRemovals, JsonContent.Create(new { contact, code }))).Snapshot;

        async Task<string> Change(string former, string formerCode, string replacement, string replacementCode) =>
            (await bench.PostAsync(
                awa,
                PersonRequests.ContactChanges,
                JsonContent.Create(new { former = new { contact = former, code = formerCode }, @new = new { contact = replacement, code = replacementCode } }))).Snapshot;

        async Task<string> Registration(string first, string firstCode, string second, string secondCode) =>
            (await bench.PostAsync(
                awa, PersonRequests.Factor, JsonContent.Create(new { codes = new[] { new { contact = first, code = firstCode }, new { contact = second, code = secondCode } } }))).Snapshot;

        var removal = await Removal(e1, e1Code);
        AssertRefused(removal);
        Assert.Equal(removal, await Removal(e1, "12345678"));
        Assert.Equal(removal, await Removal(held, "12345678"));
        Assert.Equal(removal, await Removal(unheld, "12345678"));
        Assert.Equal(removal, await Removal(unheld, unheldCode));

        var change = await Change(e1, e1Code, unheld, unheldCode);
        AssertRefused(change);
        Assert.Equal(change, await Change(e1, "12345678", unheld, "12345678"));
        Assert.Equal(change, await Change(e1, e1Code, held, "12345678"));
        Assert.Equal(change, await Change(held, "12345678", unheld, unheldCode));

        var registration = await Registration(p1, "12345678", e1, e1Code);
        AssertRefused(registration);
        Assert.Equal(registration, await Registration(e1, e1Code, p1, "12345678"));
        Assert.Equal(registration, await Registration(held, "12345678", unheld, unheldCode));

        Assert.Equal(["0"], await bench.FailuresAsync(e1));
        Assert.Equal(["0"], await bench.FailuresAsync(unheld));
        Assert.Empty(await bench.ChallengeRowsAsync(held));
        Assert.Empty(await bench.ChallengeRowsAsync(p1));
        Assert.Equal([.. new[] { p1, e1 }.Order(StringComparer.Ordinal)], await bench.ContactsOfAsync(awa.Account));

        static void AssertRefused(string snapshot)
        {
            Assert.StartsWith("429\n", snapshot, StringComparison.Ordinal);
            Assert.Contains("Retry-After: 3600\n", snapshot, StringComparison.Ordinal);
            Assert.Contains("Too many attempts.", snapshot, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A request counts at most one wrong code (ADR-ARCH-076 decision 4): with 99 counted, a change whose former and
    /// new codes are both wrong is answered on the former, counts it alone, leaves the new contact's failures as they
    /// were, and the next try from the address is refused.
    /// </summary>
    [Fact]
    public async Task WithNinetyNineCountedAChangeWithTwoWrongCodesCountsOnlyTheFirstAndTheNextTryIsRefused()
    {
        await using var bench = await Bench.StartAsync(database, day: 3);
        var e1 = Email();
        var awa = await bench.SignInAsync(Phone(), e1);
        var replacement = Email();
        await FillAsync(bench, awa, Limit - 1);

        var change = await bench.PostAsync(
            awa,
            PersonRequests.ContactChanges,
            JsonContent.Create(new { former = new { contact = e1, code = "12345678" }, @new = new { contact = replacement, code = "12345678" } }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, change.Status);
        Assert.Contains("former.code", change.Body, StringComparison.Ordinal);
        Assert.Equal(["1"], await bench.FailuresAsync(e1));
        Assert.All(await bench.FailuresAsync(replacement), failures => Assert.Equal("0", failures));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await bench.AddAsync(awa, Email(), "12345678")).Status);
    }

    /// <summary>
    /// The same for a factor registration with two wrong codes: answered on the first pair, the second contact's
    /// failures unchanged, and the next try from the address refused.
    /// </summary>
    [Fact]
    public async Task WithNinetyNineCountedARegistrationWithTwoWrongCodesCountsOnlyTheFirstAndTheNextTryIsRefused()
    {
        await using var bench = await Bench.StartAsync(database, day: 4);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        await FillAsync(bench, awa, Limit - 1);

        var registration = await bench.PostAsync(
            awa, PersonRequests.Factor, JsonContent.Create(new { codes = new[] { new { contact = p1, code = "12345678" }, new { contact = e1, code = "12345678" } } }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, registration.Status);
        Assert.Contains("codes[0].code", registration.Body, StringComparison.Ordinal);
        Assert.Equal(["1"], await bench.FailuresAsync(p1));
        Assert.All(await bench.FailuresAsync(e1), failures => Assert.Equal("0", failures));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await bench.AddAsync(awa, Email(), "12345678")).Status);
    }

    /// <summary>
    /// Above the limit, replacing (<c>PUT</c>) or removing (<c>DELETE</c>) the factor with codes is refused with one
    /// whole 429, the same whatever the pairs (contract.md §4): the account's own contacts with their right codes or
    /// wrong ones, a contact another account holds, one no account holds. The challenges' rows stay as they were, none
    /// is created, no code is used and the factor stays the same. From another address a wrong code is answered 422
    /// and the same right codes make the change.
    /// </summary>
    [Theory]
    [InlineData("PUT", 6)]
    [InlineData("DELETE", 7)]
    public async Task AboveTheLimitAFactorChangeIsTheSameWhole429WhateverItsContactsAndAnotherAddressIsNotAffected(string method, int day)
    {
        await using var bench = await Bench.StartAsync(database, day);
        var (p1, e1, held, unheld) = (Phone(), Email(), Email(), Email());
        var awa = await SignInWithFactorAsync(bench, p1, e1);
        var factor = Assert.Single(await FactorAsync(bench, awa));
        await bench.SeedAsync(held);
        var (p1Code, e1Code) = (await CodeAsync(bench, awa, p1), await CodeAsync(bench, awa, e1));
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, unheld, Pass())).Status);
        var unheldCode = bench.LastCodeTo(unheld);
        await FillAsync(bench, awa, Limit);
        string[] before = [await bench.ChallengeAsync(p1), await bench.ChallengeAsync(e1), await bench.ChallengeAsync(unheld)];

        async Task<string> Change(params (string Contact, string Code)[] pairs) =>
            (await bench.SendAsync(awa, new HttpMethod(method), PersonRequests.Factor, Codes(pairs))).Snapshot;

        var refused = await Change((p1, p1Code), (e1, e1Code));
        Assert.StartsWith("429\n", refused, StringComparison.Ordinal);
        Assert.Contains("Retry-After: 3600\n", refused, StringComparison.Ordinal);
        Assert.Contains("Too many attempts.", refused, StringComparison.Ordinal);
        Assert.Equal(refused, await Change((e1, "12345678"), (p1, "12345678")));
        Assert.Equal(refused, await Change((held, "12345678"), (p1, p1Code)));
        Assert.Equal(refused, await Change((unheld, unheldCode), (p1, p1Code)));
        Assert.Equal(refused, await Change((unheld, "12345678")));

        string[] after = [await bench.ChallengeAsync(p1), await bench.ChallengeAsync(e1), await bench.ChallengeAsync(unheld)];
        Assert.Equal(before, after);
        Assert.Empty(await bench.ChallengeRowsAsync(held));
        Assert.Equal([factor], await FactorAsync(bench, awa));

        bench.From = Elsewhere;
        Assert.StartsWith("422\n", await Change((held, "12345678"), (p1, p1Code)), StringComparison.Ordinal);
        Assert.StartsWith(method == "PUT" ? "200\n" : "204\n", await Change((p1, p1Code), (e1, e1Code)), StringComparison.Ordinal);
        Assert.DoesNotContain(factor, await FactorAsync(bench, awa));
    }

    /// <summary>
    /// Replacing or removing the factor with two wrong codes, 99 counted: answered on the first pair, the second
    /// contact's failures unchanged, and the next try from the address refused.
    /// </summary>
    [Theory]
    [InlineData("PUT", 8)]
    [InlineData("DELETE", 9)]
    public async Task WithNinetyNineCountedAFactorChangeWithTwoWrongCodesCountsOnlyTheFirstAndTheNextTryIsRefused(string method, int day)
    {
        await using var bench = await Bench.StartAsync(database, day);
        var (p1, e1) = (Phone(), Email());
        var awa = await SignInWithFactorAsync(bench, p1, e1);
        await FillAsync(bench, awa, Limit - 1);

        var change = await bench.SendAsync(awa, new HttpMethod(method), PersonRequests.Factor, Codes((p1, "12345678"), (e1, "12345678")));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, change.Status);
        Assert.Contains("codes[0].code", change.Body, StringComparison.Ordinal);
        Assert.Equal(["1"], await bench.FailuresAsync(p1));
        Assert.Equal(["0"], await bench.FailuresAsync(e1));
        Assert.Equal(
            HttpStatusCode.TooManyRequests,
            (await bench.SendAsync(awa, new HttpMethod(method), PersonRequests.Factor, Codes((e1, "12345678")))).Status);
        Assert.Equal(["0"], await bench.FailuresAsync(e1));
    }

    /// <summary>A person signed in to an account holding <paramref name="p1"/> and <paramref name="e1"/>, its factor registered with a code for each, a minute ago.</summary>
    private static async Task<Signed> SignInWithFactorAsync(Bench bench, string p1, string e1)
    {
        var person = await bench.SignInAsync(p1, e1);
        var registered = await bench.PostAsync(
            person, PersonRequests.Factor, Codes((p1, await CodeAsync(bench, person, p1)), (e1, await CodeAsync(bench, person, e1))));
        Assert.Equal(HttpStatusCode.Created, registered.Status);
        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        return person;
    }

    private static async Task<string> CodeAsync(Bench bench, Signed person, string contact)
    {
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(person, contact, null)).Status);
        return bench.LastCodeTo(contact);
    }

    private static JsonContent Codes(params (string Contact, string Code)[] pairs) =>
        JsonContent.Create(new { codes = pairs.Select(pair => new { contact = pair.Contact, code = pair.Code }) });

    /// <summary>The account's factor as text, its identifier and those of its codes; empty without a factor.</summary>
    private static Task<List<string>> FactorAsync(Bench bench, Signed person) =>
        bench.ReadAsync(
            "select f.id::text || '|' || string_agg(c.id::text, ',' order by c.id) from identity.factors f join identity.factor_codes c on c.factor_id = f.id where f.account_id = @id group by f.id",
            ("id", person.Account));

    /// <summary>The limit of ADR-ARCH-076 decision 2.</summary>
    private const int Limit = 100;

    /// <summary>Counts <paramref name="count"/> wrong codes against the bench's address, each for a contact nobody asked a code for.</summary>
    private static async Task FillAsync(Bench bench, Signed person, int count)
    {
        for (var wrong = 0; wrong < count; wrong++)
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await bench.AddAsync(person, Email(), "12345678")).Status);
    }
}
