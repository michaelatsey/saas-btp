using System.Text.Json.Nodes;
using static SaasBtp.Identity.IntegrationTests.ContactAdditionTests;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// Proving the stronger factor for one operation, on the identity host's real pipeline and PostgreSQL (TSK-3, TSK-4;
/// contract.md §3.2 "Prove the factor", "Add a contact", "Remove a contact", "Change a contact"; ADR-ARCH-047
/// decision 3; ADR-ARCH-048 decision 6; #279): <c>POST /api/v1/me/factor/proofs</c>, and the operations it serves,
/// with the bench of <see cref="ContactAdditionTests"/>.
/// </summary>
public sealed class FactorProofTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string Stronger = "Stronger authentication is required.";

    private const string MustBeProved = "The contact must be proved.";

    private const string Retired = "Sign in again to use your backup codes.";

    private const string Wrong = "000000000000";

    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);

    /// <summary>
    /// BP002-AC-30: with a factor, adding E1 with its code but no proof is answered 403 and the account holds only P1;
    /// with an addContact proof for E1 it holds P1 and E1. The proof used one code: the means report 9 remaining.
    /// </summary>
    [Fact]
    public async Task BP002_AC_30_WithAFactorAnAdditionNeedsAnAddContactProofForTheContact()
    {
        await using var bench = await Bench.StartAsync(database, day: 1);
        var (p1, e1) = (Phone(), Email());
        var (awa, codes) = await WithFactorAsync(bench, p1);

        await bench.RequestCodeAsync(awa, e1, Pass());
        var refused = await bench.AddAsync(awa, e1, bench.LastCodeTo(e1));

        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal(Stronger, Title(refused));
        Assert.Equal([p1], await bench.ContactsOfAsync(awa.Account));

        var proved = await ProveAsync(bench, awa, "addContact", e1, codes[0]);
        Assert.Equal(HttpStatusCode.NoContent, proved.Status);
        Assert.Empty(proved.Body);
        Assert.Equal(9, await RemainingAsync(bench, awa));

        var added = await bench.AddAsync(awa, e1, bench.LastCodeTo(e1));

        Assert.Equal(HttpStatusCode.Created, added.Status);
        Assert.Equal(new[] { e1, p1 }.Order(StringComparer.Ordinal), (await bench.ContactsOfAsync(awa.Account)).Order(StringComparer.Ordinal));
        Assert.Equal(["true"], await ProofsUsedAsync(bench, awa.Account));
    }

    /// <summary>
    /// BP002-AC-31: signed in with E1, Awa removes the lost P1 with a removeContact proof for P1 and no code: it is
    /// removed at once, and P1 and E1 are notified.
    /// </summary>
    [Fact]
    public async Task BP002_AC_31_ALostContactIsRemovedWithARemoveContactProofAndBothAreNotified()
    {
        await using var bench = await Bench.StartAsync(database, day: 2);
        var (p1, e1) = (Phone(), Email());
        var (account, codes) = await AccountWithFactorAsync(bench, p1, e1);
        var awa = await bench.SignInAsync(account, e1);

        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, awa, "removeContact", p1, codes[0])).Status);
        var removed = await RemoveAsync(bench, awa, p1, null);

        Assert.Equal(HttpStatusCode.NoContent, removed.Status);
        Assert.Equal([e1], await bench.ContactsOfAsync(account));
        Assert.Equal(
            new[] { "contact_removed|" + e1, "contact_removed|" + p1 }.Order(StringComparer.Ordinal),
            (await bench.NoticesOfAsync(account)).Where(notice => notice.StartsWith("contact_removed|", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// BP002-AC-35, INV-ACCESS-11 level 2: a proof for adding E2 does not serve removing P1, which needs a second
    /// proof; that one is used once, and a proof is void 5 minutes after it was granted.
    /// </summary>
    [Fact]
    public async Task BP002_AC_35_AProofServesOneOperationOnceWithinFiveMinutes()
    {
        await using var bench = await Bench.StartAsync(database, day: 3);
        var (p1, e1, e2, e3) = (Phone(), Email(), Email(), Email());
        var (account, codes) = await AccountWithFactorAsync(bench, p1, e1, e3);
        var awa = await bench.SignInAsync(account, e1);

        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, awa, "addContact", e2, codes[0])).Status);
        var refused = await RemoveAsync(bench, awa, p1, null);
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal(MustBeProved, Title(refused));

        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, awa, "removeContact", p1, codes[1])).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await RemoveAsync(bench, awa, p1, null)).Status);

        // Used once: E3 removed with its proof, then held again, its removal needs another proof.
        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, awa, "removeContact", e3, codes[2])).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await RemoveAsync(bench, awa, e3, null)).Status);
        await bench.AddContactRowAsync(account, e3);
        Assert.Equal(MustBeProved, Title(await RemoveAsync(bench, awa, e3, null)));

        // Void after 5 minutes.
        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, awa, "removeContact", e3, codes[3])).Status);
        bench.Clock.Advance(FiveMinutes);
        Assert.Equal(MustBeProved, Title(await RemoveAsync(bench, awa, e3, null)));

        Assert.Equal(new[] { e1, e3 }.Order(StringComparer.Ordinal), (await bench.ContactsOfAsync(account)).Order(StringComparer.Ordinal));
        Assert.Equal(["false", "false", "true", "true"], await ProofsUsedAsync(bench, account));
        Assert.Equal(6, await RemainingAsync(bench, awa));
    }

    /// <summary>A proof obtained in one session is refused in another session of the same account, and still serves its own.</summary>
    [Fact]
    public async Task INV_ACCESS_11_AProofServesOnlyTheSessionThatObtainedIt()
    {
        await using var bench = await Bench.StartAsync(database, day: 4);
        var (p1, e1) = (Phone(), Email());
        var (awa, codes) = await WithFactorAsync(bench, p1);
        var other = await bench.SignInAsync(awa.Account, p1);
        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, awa, "addContact", e1, codes[0])).Status);
        await bench.RequestCodeAsync(awa, e1, Pass());

        var refused = await bench.AddAsync(other, e1, bench.LastCodeTo(e1));

        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal(Stronger, Title(refused));
        Assert.Equal([p1], await bench.ContactsOfAsync(awa.Account));
        Assert.Equal(HttpStatusCode.Created, (await bench.AddAsync(awa, e1, bench.LastCodeTo(e1))).Status);
    }

    /// <summary>
    /// INV-ACCESS-11, the change: with a factor, changing P1 for P2 with P2's code and no proof is answered 403 and the
    /// account is unchanged; an addContact proof for P2, or a changeContact proof for another contact, does not serve;
    /// one changeContact proof targeting P2 does, without P1's code, and is used.
    /// </summary>
    [Fact]
    public async Task INV_ACCESS_11_AChangeIsServedOnlyByAChangeContactProofForTheNewContact()
    {
        await using var bench = await Bench.StartAsync(database, day: 5);
        var (p1, p2, e9) = (Phone(), Phone(), Email());
        var (awa, codes) = await WithFactorAsync(bench, p1);
        await bench.RequestCodeAsync(awa, p2, Pass());
        var p2Code = bench.LastCodeTo(p2);

        var bare = await ChangeAsync(bench, awa, p1, null, p2, p2Code);
        Assert.Equal(HttpStatusCode.Forbidden, bare.Status);
        Assert.Equal(Stronger, Title(bare));

        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, awa, "addContact", p2, codes[0])).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, awa, "changeContact", e9, codes[1])).Status);
        var unserved = await ChangeAsync(bench, awa, p1, null, p2, p2Code);
        Assert.Equal(HttpStatusCode.Forbidden, unserved.Status);
        Assert.Equal(Stronger, Title(unserved));
        Assert.Equal([p1], await bench.ContactsOfAsync(awa.Account));
        Assert.Equal(["false"], await UsedAsync(bench, p2));

        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, awa, "changeContact", p2, codes[2])).Status);
        var changed = await ChangeAsync(bench, awa, p1, null, p2, p2Code);

        Assert.Equal(HttpStatusCode.OK, changed.Status);
        Assert.Equal([p2], await bench.ContactsOfAsync(awa.Account));
        Assert.Equal(["true"], await UsedAsync(bench, p2));
        Assert.Equal(["false", "false", "true"], await ProofsUsedAsync(bench, awa.Account));
        Assert.Contains("contact_changed|" + p1, await bench.NoticesOfAsync(awa.Account));
    }

    /// <summary>Without a factor, a proof is answered 409 and nothing is counted.</summary>
    [Fact]
    public async Task WithoutAFactorAProofIsAnswered409()
    {
        await using var bench = await Bench.StartAsync(database, day: 6);
        var awa = await bench.SignInAsync(Phone());

        var refused = await ProveAsync(bench, awa, "removeFactor", null, Wrong);

        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.Equal("The account has no stronger factor.", Title(refused));
        Assert.Equal(["0"], await bench.ReadAsync("select count(*)::text from identity.factor_failures where account_id = @id", ("id", awa.Account)));
    }

    /// <summary>The fields of a proof that cannot be one are answered 422 each, nothing read: no failure counted.</summary>
    [Fact]
    public async Task AnUnusableProofIsAnswered422ForEachFieldAndCountsNothing()
    {
        await using var bench = await Bench.StartAsync(database, day: 7);
        var (awa, _) = await WithFactorAsync(bench, Phone());

        var answer = await bench.PostAsync(awa, PersonRequests.FactorProofs, JsonContent.Create(new { operation = "signIn", target = "x", code = "12" }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, answer.Status);
        using (var problem = JsonDocument.Parse(answer.Body))
            Assert.Equal(["code", "operation"], problem.RootElement.GetProperty("errors").EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["0"], await bench.ReadAsync("select count(*)::text from identity.factor_failures where account_id = @id", ("id", awa.Account)));
    }

    /// <summary>
    /// BP002-AC-21, the session: the 5th wrong code of a session is answered 403 and retires its attempts, the right
    /// code then refused unverified; another session of the same contact proves.
    /// </summary>
    [Fact]
    public async Task BP002_AC_21_FiveFailuresRetireTheSessionAndNotAnother()
    {
        await using var bench = await Bench.StartAsync(database, day: 8);
        var p1 = Phone();
        var (awa, codes) = await WithFactorAsync(bench, p1);
        var other = await bench.SignInAsync(awa.Account, p1);

        for (var i = 0; i < 4; i++)
        {
            var wrong = await ProveAsync(bench, awa, "addContact", Email(), Wrong);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Status);
        }

        var fifth = await ProveAsync(bench, awa, "addContact", Email(), Wrong);
        Assert.Equal(HttpStatusCode.Forbidden, fifth.Status);
        Assert.Equal(Retired, Title(fifth));
        Assert.Equal(Retired, Title(await ProveAsync(bench, awa, "addContact", Email(), codes[0])));
        Assert.Equal(10, await RemainingAsync(bench, awa));

        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, other, "addContact", Email(), codes[0])).Status);
    }

    /// <summary>
    /// BP002-AC-21, the contact, the account, and a coincidence of the tiers: two sessions of P1 fail 5 times each,
    /// the account at 90 failures before them. The 10th retires the second session, locks P1 24 hours and the account
    /// 15 minutes; a fresh session of P1 is told to come back after the later end, one of E1 after the account's; a
    /// proof granted before is not accepted during the lock.
    /// </summary>
    [Fact]
    public async Task BP002_AC_21_TenFailuresThroughOneContactLockItAndCountTowardsTheAccount()
    {
        await using var bench = await Bench.StartAsync(database, day: 9);
        var (p1, e1, e2) = (Phone(), Email(), Email());
        var (account, codes) = await AccountWithFactorAsync(bench, p1, e1);
        var (first, second, early) = (await bench.SignInAsync(account, p1), await bench.SignInAsync(account, p1), await bench.SignInAsync(account, e1));
        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, early, "addContact", e2, codes[0])).Status);
        await bench.ReadAsync("update identity.accounts set access_failed_count = 90 where id = @id returning id::text", ("id", account));

        for (var i = 0; i < 5; i++)
            await ProveAsync(bench, first, "addContact", Email(), Wrong);
        for (var i = 0; i < 4; i++)
            await ProveAsync(bench, second, "addContact", Email(), Wrong);
        var tenth = await ProveAsync(bench, second, "addContact", Email(), Wrong);

        Assert.Equal(HttpStatusCode.Forbidden, tenth.Status);
        Assert.Equal(Retired, Title(tenth));
        Assert.Equal(["10"], await bench.ReadAsync("select count(*)::text from identity.factor_failures where account_id = @id", ("id", account)));
        Assert.Equal(["true"], await bench.ReadAsync("select (lockout_end > now() + interval '14 minutes')::text from identity.accounts where id = @id", ("id", account)));

        var contact = await ProveAsync(bench, await bench.SignInAsync(account, p1), "addContact", Email(), codes[1]);
        Assert.Equal((HttpStatusCode)429, contact.Status);
        Assert.Equal("86400", contact.RetryAfter);

        var other = await ProveAsync(bench, await bench.SignInAsync(account, e1), "addContact", Email(), codes[1]);
        Assert.Equal((HttpStatusCode)429, other.Status);
        Assert.InRange(int.Parse(other.RetryAfter!, System.Globalization.CultureInfo.InvariantCulture), 880, 900);

        await bench.RequestCodeAsync(early, e2, Pass());
        var unaccepted = await bench.AddAsync(early, e2, bench.LastCodeTo(e2));
        Assert.Equal(HttpStatusCode.Forbidden, unaccepted.Status);
        Assert.Equal(Stronger, Title(unaccepted));
        Assert.Equal(9, await RemainingAsync(bench, early));
    }

    /// <summary>
    /// BP002-AC-21, the account alone: at 99 failures, the 100th is answered 429 with the 15 minutes; the right code
    /// is then refused unverified, none used; a sign-in still succeeds, since only the factor reads Identity's lockout.
    /// </summary>
    [Fact]
    public async Task BP002_AC_21_TheHundredthFailureLocksTheFactorAndNotTheSignIn()
    {
        await using var bench = await Bench.StartAsync(database, day: 10);
        var p1 = Phone();
        var (awa, codes) = await WithFactorAsync(bench, p1);
        await bench.ReadAsync("update identity.accounts set access_failed_count = 99 where id = @id returning id::text", ("id", awa.Account));

        var hundredth = await ProveAsync(bench, awa, "addContact", Email(), Wrong);

        Assert.Equal((HttpStatusCode)429, hundredth.Status);
        Assert.InRange(int.Parse(hundredth.RetryAfter!, System.Globalization.CultureInfo.InvariantCulture), 880, 900);
        var locked = await ProveAsync(bench, awa, "addContact", Email(), codes[0]);
        Assert.Equal((HttpStatusCode)429, locked.Status);
        Assert.Equal(10, await RemainingAsync(bench, awa));

        var signedIn = await bench.SignInAsync(awa.Account, p1);
        Assert.Equal(10, await RemainingAsync(bench, signedIn));
    }

    /// <summary>The proof requires a signed-in person (401 with the bare challenge) and a body it can read (400 with no body).</summary>
    [Fact]
    public async Task AProofRequiresASignedInPersonAndAReadableBody()
    {
        await using var bench = await Bench.StartAsync(database, day: 11);
        var awa = await bench.SignInAsync(Phone());

        using (var request = new HttpRequestMessage(HttpMethod.Post, PersonRequests.FactorProofs) { Content = JsonContent.Create(new { operation = "removeFactor", code = Wrong }) })
        using (var response = await bench.Person.Client.SendAsync(request, TestContext.Current.CancellationToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(["Bearer"], response.Headers.WwwAuthenticate.Select(challenge => challenge.ToString()));
        }

        foreach (var content in new HttpContent[]
                 {
                     new StringContent("code", Encoding.UTF8, "text/plain"),
                     new StringContent("{", Encoding.UTF8, "application/json"),
                 })
        {
            var answer = await bench.PostAsync(awa, PersonRequests.FactorProofs, content);
            Assert.Equal(HttpStatusCode.BadRequest, answer.Status);
            Assert.Empty(answer.Body);
        }
    }

    /// <summary>Seeds an account holding <paramref name="contacts"/>, registers its factor through the first, and returns its codes.</summary>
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

    private static async Task<(Signed Person, List<string> Codes)> WithFactorAsync(Bench bench, string contact)
    {
        var (account, codes) = await AccountWithFactorAsync(bench, contact);
        return (await bench.SignInAsync(account, contact), codes);
    }

    private static Task<Answer> ProveAsync(Bench bench, Signed person, string operation, string? target, string code) =>
        bench.PostAsync(person, PersonRequests.FactorProofs, JsonContent.Create(new { operation, target, code }));

    private static Task<Answer> RemoveAsync(Bench bench, Signed person, string contact, string? code) =>
        bench.PostAsync(person, PersonRequests.ContactRemovals, JsonContent.Create(new { contact, code }));

    private static Task<Answer> ChangeAsync(Bench bench, Signed person, string former, string? formerCode, string replacement, string replacementCode) =>
        bench.PostAsync(
            person,
            PersonRequests.ContactChanges,
            JsonContent.Create(new { former = new { contact = former, code = formerCode }, @new = new { contact = replacement, code = replacementCode } }));

    private static async Task<int> RemainingAsync(Bench bench, Signed person)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, PersonRequests.Means);
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {person.Session.IdentityToken}");
        using var response = await bench.Person.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var means = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return means.RootElement.GetProperty("factor").GetProperty("codesRemaining").GetInt32();
    }

    private static Task<List<string>> ProofsUsedAsync(Bench bench, Guid account) =>
        bench.ReadAsync("select (used_at is not null)::text from identity.factor_proofs where account_id = @id order by 1", ("id", account));

    private static Task<List<string>> UsedAsync(Bench bench, string contact) =>
        bench.ReadAsync(
            "select coalesce(live_used, false)::text from identity.code_challenges where normalized_value = @v", ("v", Normalized(contact)));

    private static string? Title(Answer answer)
    {
        using var problem = JsonDocument.Parse(answer.Body);
        return problem.RootElement.GetProperty("title").GetString();
    }
}
