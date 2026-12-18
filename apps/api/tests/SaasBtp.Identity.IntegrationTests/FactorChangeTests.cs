using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static SaasBtp.Identity.IntegrationTests.ContactAdditionTests;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// Replacing and removing the stronger factor, on the identity host's real pipeline and PostgreSQL (TSK-5; contract.md
/// §3.2 "Replace the factor", "Remove the factor", §9; ADR-ARCH-048 decisions 1, 4 and 6; #280):
/// <c>PUT /api/v1/me/factor</c> and <c>DELETE /api/v1/me/factor</c>, each with a proof of the factor for its operation or
/// a code for every contact, with the bench of <see cref="ContactAdditionTests"/>.
/// </summary>
public sealed partial class FactorChangeTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string NotProved = "Stronger authentication or every contact is required.";

    private const string NoFactor = "The account has no stronger factor.";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// BP002-AC-32: with a removeFactor proof, a DELETE with no body removes the factor, its codes with it: 204, the
    /// means report no factor, the proof is kept used, and P1 and E1 each receive the "Factor removed" notice.
    /// </summary>
    [Fact]
    public async Task BP002_AC_32_RemovingTheFactorWithAProofLeavesNoneAndNotifiesEveryContact()
    {
        await using var bench = await Bench.StartAsync(database, day: 1);
        var (p1, e1) = (Phone(), Email());
        var (account, codes) = await AccountWithFactorAsync(bench, p1, e1);
        var awa = await bench.SignInAsync(account, p1);
        var factor = Assert.Single(await FactorsOfAsync(bench, account));

        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, awa, "removeFactor", codes[0])).Status);
        var removed = await RemoveAsync(bench, awa, null);

        Assert.Equal(HttpStatusCode.NoContent, removed.Status);
        Assert.Empty(removed.Body);
        Assert.Empty(await FactorsOfAsync(bench, account));
        Assert.Equal(["0"], await bench.ReadAsync("select count(*)::text from identity.factor_codes where factor_id = @f", ("f", Guid.Parse(factor))));
        Assert.Null(await RemainingAsync(bench, awa));
        Assert.Equal(["true"], await ProofsUsedAsync(bench, account));
        Assert.Equal(
            new[] { "factor_removed|" + e1, "factor_removed|" + p1 }.Order(StringComparer.Ordinal),
            await NoticesAsync(bench, account, "factor_removed|"));
        // P1 also received the registration's notice: the removal's is the one that names it.
        await Bench.UntilAsync(() => bench.Stub.Sms.Any(
            sms => sms.To == p1 && sms.Body?.Contains("codes de secours de votre compte supprimés", StringComparison.Ordinal) == true));
        await Bench.UntilAsync(() => bench.Stub.Emails.Any(email => email.To.Contains(e1) && email.Subject == "Codes de secours supprimés"));
    }

    /// <summary>
    /// BP002-AC-33: Awa lost her factor. A code for P1 only is refused 403, the factor kept with its ten codes and P1's
    /// code unused; a code for P1 and one for E1 remove it at once, both codes used, P1 and E1 notified.
    /// </summary>
    [Fact]
    public async Task BP002_AC_33_ALostFactorIsRemovedWithACodeForEveryContactAndRefusedWithOne()
    {
        await using var bench = await Bench.StartAsync(database, day: 2);
        var (p1, e1) = (Phone(), Email());
        var (account, _) = await AccountWithFactorAsync(bench, p1, e1);
        var awa = await bench.SignInAsync(account, e1);
        var (p1Code, e1Code) = (await CodeAsync(bench, awa, p1), await CodeAsync(bench, awa, e1));

        var refused = await RemoveAsync(bench, awa, Codes((p1, p1Code)));

        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal(NotProved, Title(refused));
        Assert.Single(await FactorsOfAsync(bench, account));
        Assert.Equal(10, await RemainingAsync(bench, awa));
        Assert.Equal(["false"], await UsedAsync(bench, p1));
        Assert.Empty(await NoticesAsync(bench, account, "factor_removed|"));

        var removed = await RemoveAsync(bench, awa, Codes((p1, p1Code), (e1, e1Code)));

        Assert.Equal(HttpStatusCode.NoContent, removed.Status);
        Assert.Empty(await FactorsOfAsync(bench, account));
        Assert.Null(await RemainingAsync(bench, awa));
        Assert.Equal(["true"], await UsedAsync(bench, p1));
        Assert.Equal(["true"], await UsedAsync(bench, e1));
        Assert.Equal(
            new[] { "factor_removed|" + e1, "factor_removed|" + p1 }.Order(StringComparer.Ordinal),
            await NoticesAsync(bench, account, "factor_removed|"));
    }

    /// <summary>
    /// BP002-AC-34: without a proof and without every contact's code, a replacement is refused 403 and the current
    /// factor stays, a removeFactor proof included; with a replaceFactor proof it is answered 200 with ten new codes,
    /// not cacheable, the former ones voided and refused, the means reporting 10 remaining, P1 and E1 notified; a code
    /// for every contact replaces it too (contract.md §9).
    /// </summary>
    [Fact]
    public async Task BP002_AC_34_ReplacingWithAProofIssuesTenNewCodesAndVoidsTheFormer()
    {
        await using var bench = await Bench.StartAsync(database, day: 3);
        var (p1, e1) = (Phone(), Email());
        var (account, former) = await AccountWithFactorAsync(bench, p1, e1);
        var awa = await bench.SignInAsync(account, p1);

        var bare = await ReplaceAsync(bench, awa, null);
        Assert.Equal(HttpStatusCode.Forbidden, bare.Status);
        Assert.Equal(NotProved, Title(bare));

        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, awa, "removeFactor", former[0])).Status);
        Assert.Equal(NotProved, Title(await ReplaceAsync(bench, awa, null)));

        var p1Code = await CodeAsync(bench, awa, p1);
        Assert.Equal(NotProved, Title(await ReplaceAsync(bench, awa, Codes((p1, p1Code)))));
        Assert.Equal(["false"], await UsedAsync(bench, p1));
        Assert.Equal(9, await RemainingAsync(bench, awa));
        Assert.Empty(await NoticesAsync(bench, account, "factor_replaced|"));

        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, awa, "replaceFactor", former[1])).Status);
        var replaced = await ReplaceAsync(bench, awa, null);

        Assert.Equal(HttpStatusCode.OK, replaced.Status);
        Assert.Contains("Cache-Control: no-store\n", replaced.Snapshot, StringComparison.Ordinal);
        var issued = CodesOf(replaced);
        Assert.Equal(10, issued.Count);
        Assert.Equal(10, issued.Distinct(StringComparer.Ordinal).Count());
        Assert.All(issued, code => Assert.Matches(TwelveDigits(), code));
        Assert.Empty(issued.Intersect(former, StringComparer.Ordinal));
        Assert.Single(await FactorsOfAsync(bench, account));
        Assert.Equal(10, await RemainingAsync(bench, awa));

        // The replaceFactor proof kept used; the removeFactor proof, unused, voided.
        Assert.Equal(["true"], await ProofsUsedAsync(bench, account));
        Assert.Equal(
            new[] { "factor_replaced|" + e1, "factor_replaced|" + p1 }.Order(StringComparer.Ordinal),
            await NoticesAsync(bench, account, "factor_replaced|"));
        await Bench.UntilAsync(() => bench.Stub.Emails.Any(email => email.To.Contains(e1) && email.Subject == "Codes de secours remplacés"));

        // A former code no longer proves; a new one does.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ProveAsync(bench, awa, "removeFactor", former[2])).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, awa, "removeFactor", issued[0])).Status);
        Assert.Equal(9, await RemainingAsync(bench, awa));

        // With a code for every contact.
        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        var again = await ReplaceAsync(bench, awa, Codes((p1, await CodeAsync(bench, awa, p1)), (e1, await CodeAsync(bench, awa, e1))));
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Empty(CodesOf(again).Intersect(issued, StringComparer.Ordinal));
        Assert.Equal(10, await RemainingAsync(bench, awa));
    }

    /// <summary>
    /// The maintainer's direction on #280: without a factor, PUT and DELETE with a correct code for every contact answer
    /// 409 "The account has no stronger factor.", with no code used, no notice and no factor; a code for one contact or
    /// none is answered 403, as without codes; a wrong code is answered 422 first and counted.
    /// </summary>
    [Fact]
    public async Task WithoutAFactorEveryContactsCorrectCodeIsAnswered409AndAWrongCode422()
    {
        await using var bench = await Bench.StartAsync(database, day: 4);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        var (p1Code, e1Code) = (await CodeAsync(bench, awa, p1), await CodeAsync(bench, awa, e1));

        foreach (var answer in new[]
                 {
                     await ReplaceAsync(bench, awa, Codes((p1, p1Code), (e1, e1Code))),
                     await RemoveAsync(bench, awa, Codes((e1, e1Code), (p1, p1Code))),
                 })
        {
            Assert.Equal(HttpStatusCode.Conflict, answer.Status);
            Assert.Equal(NoFactor, Title(answer));
        }

        foreach (var answer in new[] { await ReplaceAsync(bench, awa, Codes((p1, p1Code))), await RemoveAsync(bench, awa, Codes()) })
        {
            Assert.Equal(HttpStatusCode.Forbidden, answer.Status);
            Assert.Equal(NotProved, Title(answer));
        }

        Assert.Equal(["false"], await UsedAsync(bench, p1));
        Assert.Equal(["false"], await UsedAsync(bench, e1));

        var wrongFirst = await ReplaceAsync(bench, awa, Codes((p1, Other(p1Code)), (e1, e1Code)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongFirst.Status);
        Assert.Equal(["codes[0].code"], ErrorFields(wrongFirst));
        Assert.Equal(["1"], await bench.FailuresAsync(p1));

        var wrongSecond = await RemoveAsync(bench, awa, Codes((e1, e1Code), (p1, Other(p1Code))));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongSecond.Status);
        Assert.Equal(["codes[1].code"], ErrorFields(wrongSecond));
        Assert.Equal(["2"], await bench.FailuresAsync(p1));
        Assert.Equal(["false"], await UsedAsync(bench, e1));

        foreach (var answer in new[] { await ReplaceAsync(bench, awa, null), await RemoveAsync(bench, awa, null) })
        {
            Assert.Equal(HttpStatusCode.Forbidden, answer.Status);
            Assert.Equal(NotProved, Title(answer));
        }

        Assert.Empty(await FactorsOfAsync(bench, awa.Account));
        Assert.Empty(await bench.NoticesOfAsync(awa.Account));
    }

    /// <summary>
    /// An expired code is answered 410 and a locked contact 429 with <c>Retry-After</c>, as at sign-in; the factor and
    /// its codes are unchanged and nobody is notified.
    /// </summary>
    [Fact]
    public async Task AnExpiredCodeIsAnswered410AndALockedContact429()
    {
        await using var bench = await Bench.StartAsync(database, day: 8);
        var (p1, e1) = (Phone(), Email());
        var (account, _) = await AccountWithFactorAsync(bench, p1, e1);
        var awa = await bench.SignInAsync(account, p1);
        var (p1Code, e1Code) = (await CodeAsync(bench, awa, p1), await CodeAsync(bench, awa, e1));

        bench.Clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));
        var expired = await ReplaceAsync(bench, awa, Codes((p1, p1Code), (e1, e1Code)));
        Assert.Equal(HttpStatusCode.Gone, expired.Status);
        Assert.Equal("The code has expired.", Title(expired));

        var fresh = await CodeAsync(bench, awa, p1);
        Answer? locked = null;
        for (var attempt = 0; attempt < 12 && locked is null; attempt++)
        {
            var one = await RemoveAsync(bench, awa, Codes((p1, Other(fresh))));
            if (one.Status == HttpStatusCode.TooManyRequests)
                locked = one;
        }

        Assert.NotNull(locked);
        Assert.Equal("900", locked.RetryAfter);
        Assert.Equal("Too many attempts.", Title(locked));
        Assert.Single(await FactorsOfAsync(bench, account));
        Assert.Equal(10, await RemainingAsync(bench, awa));
        Assert.Empty(await NoticesAsync(bench, account, "factor_replaced|"));
        Assert.Empty(await NoticesAsync(bench, account, "factor_removed|"));
    }

    /// <summary>
    /// A proof is a proof of the factor it was granted under (ADR-ARCH-048 decisions 1 and 6): once the factor is
    /// replaced, a removeFactor or addContact proof granted before serves nothing, in any session, and the new factor
    /// stays; once it is removed and another registered, a removeContact proof granted before serves nothing either.
    /// </summary>
    [Fact]
    public async Task ProofsGrantedBeforeAChangeServeNothingAfterIt()
    {
        await using var bench = await Bench.StartAsync(database, day: 5);
        var (p1, e1, e2) = (Phone(), Email(), Email());
        var (account, codes) = await AccountWithFactorAsync(bench, p1, e1);
        var (first, second) = (await bench.SignInAsync(account, p1), await bench.SignInAsync(account, e1));
        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, first, "removeFactor", codes[0])).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, first, "addContact", codes[1], e2)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, second, "addContact", codes[2], e2)).Status);

        var replaced = await ReplaceAsync(bench, first, Codes((p1, await CodeAsync(bench, first, p1)), (e1, await CodeAsync(bench, first, e1))));
        Assert.Equal(HttpStatusCode.OK, replaced.Status);

        var refused = await RemoveAsync(bench, first, null);
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal(NotProved, Title(refused));
        Assert.Equal(10, await RemainingAsync(bench, first));

        await bench.RequestCodeAsync(first, e2, Pass());
        Assert.Equal(HttpStatusCode.Forbidden, (await bench.AddAsync(first, e2, bench.LastCodeTo(e2))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await bench.AddAsync(second, e2, bench.LastCodeTo(e2))).Status);
        Assert.Equal(["0"], await UnusedProofsAsync(bench, account));

        // Removed, then registered again: a removeContact proof of the removed factor serves nothing.
        var issued = CodesOf(replaced);
        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, first, "removeContact", issued[0], e1)).Status);
        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        var removed = await RemoveAsync(bench, first, Codes((p1, await CodeAsync(bench, first, p1)), (e1, await CodeAsync(bench, first, e1))));
        Assert.Equal(HttpStatusCode.NoContent, removed.Status);
        Assert.Equal(["0"], await UnusedProofsAsync(bench, account));
        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        var registered = await bench.PostAsync(
            first, PersonRequests.Factor, Codes((p1, await CodeAsync(bench, first, p1)), (e1, await CodeAsync(bench, first, e1))));
        Assert.Equal(HttpStatusCode.Created, registered.Status);

        var unproved = await bench.PostAsync(first, PersonRequests.ContactRemovals, JsonContent.Create(new { contact = e1, code = (string?)null }));
        Assert.Equal(HttpStatusCode.Forbidden, unproved.Status);
        Assert.Equal(new[] { e1, p1 }.Order(StringComparer.Ordinal), (await bench.ContactsOfAsync(account)).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// An empty body is no codes, whatever its content type: a JSON content type with no content, or an object
    /// without <c>codes</c>, is served by a proof.
    /// </summary>
    [Fact]
    public async Task AnEmptyBodyIsServedByAProofWhateverItsContentType()
    {
        await using var bench = await Bench.StartAsync(database, day: 6);
        var p1 = Phone();
        var (account, codes) = await AccountWithFactorAsync(bench, p1);
        var awa = await bench.SignInAsync(account, p1);

        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, awa, "replaceFactor", codes[0])).Status);
        var replaced = await ReplaceAsync(bench, awa, new StringContent(string.Empty, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, replaced.Status);
        Assert.Equal(10, await RemainingAsync(bench, awa));

        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, awa, "removeFactor", CodesOf(replaced)[0])).Status);
        var removed = await RemoveAsync(bench, awa, new StringContent(string.Empty, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.NoContent, removed.Status);
        Assert.Null(await RemainingAsync(bench, awa));
    }

    /// <summary>
    /// The body: 401 with the bare challenge without a token; 400 with no body for a body that cannot be read; 422 for
    /// a malformed first pair, nothing counted; an object without <c>codes</c> is served by a proof.
    /// </summary>
    [Fact]
    public async Task TheBodyIsReadAsEverySignedInOperationReadsItsOwn()
    {
        await using var bench = await Bench.StartAsync(database, day: 7);
        var p1 = Phone();
        var (account, codes) = await AccountWithFactorAsync(bench, p1);
        var awa = await bench.SignInAsync(account, p1);

        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Delete })
        {
            using var request = new HttpRequestMessage(method, PersonRequests.Factor);
            using var response = await bench.Person.Client.SendAsync(request, Token);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(["Bearer"], response.Headers.WwwAuthenticate.Select(challenge => challenge.ToString()));

            foreach (var content in new HttpContent[]
                     {
                         new StringContent("codes", Encoding.UTF8, "text/plain"),
                         new StringContent("{", Encoding.UTF8, "application/json"),
                         new StringContent("[]", Encoding.UTF8, "application/json"),
                     })
            {
                var unreadable = await bench.SendAsync(awa, method, PersonRequests.Factor, content);
                Assert.Equal(HttpStatusCode.BadRequest, unreadable.Status);
                Assert.Empty(unreadable.Body);
            }

            var malformed = await bench.SendAsync(
                awa, method, PersonRequests.Factor, JsonContent.Create(new { codes = new[] { new { contact = "not a contact", code = "12345678" } } }));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, malformed.Status);
            Assert.Equal(["codes[0].code"], ErrorFields(malformed));
        }

        Assert.Equal(10, await RemainingAsync(bench, awa));
        Assert.Equal(HttpStatusCode.NoContent, (await ProveAsync(bench, awa, "removeFactor", codes[0])).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await RemoveAsync(bench, awa, new StringContent("{}", Encoding.UTF8, "application/json"))).Status);
        Assert.Null(await RemainingAsync(bench, awa));
    }

    /// <summary>Seeds an account holding <paramref name="contacts"/>, registers its factor through the first, and returns its codes.</summary>
    private static async Task<(Guid Account, List<string> Codes)> AccountWithFactorAsync(Bench bench, params string[] contacts)
    {
        var account = await bench.SeedAsync(contacts[0], contacts[1..]);
        var registering = await bench.SignInAsync(account, contacts[0]);
        var pairs = new List<(string, string)>();
        foreach (var contact in contacts)
            pairs.Add((contact, await CodeAsync(bench, registering, contact)));

        var registered = await bench.PostAsync(registering, PersonRequests.Factor, Codes([.. pairs]));
        Assert.Equal(HttpStatusCode.Created, registered.Status);
        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        return (account, CodesOf(registered));
    }

    private static async Task<string> CodeAsync(Bench bench, Signed person, string contact)
    {
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(person, contact, null)).Status);
        return bench.LastCodeTo(contact);
    }

    private static JsonContent Codes(params (string Contact, string Code)[] pairs) =>
        JsonContent.Create(new { codes = pairs.Select(pair => new { contact = pair.Contact, code = pair.Code }) });

    private static Task<Answer> ReplaceAsync(Bench bench, Signed person, HttpContent? content) =>
        bench.SendAsync(person, HttpMethod.Put, PersonRequests.Factor, content);

    private static Task<Answer> RemoveAsync(Bench bench, Signed person, HttpContent? content) =>
        bench.SendAsync(person, HttpMethod.Delete, PersonRequests.Factor, content);

    private static Task<Answer> ProveAsync(Bench bench, Signed person, string operation, string code, string? target = null) =>
        bench.PostAsync(person, PersonRequests.FactorProofs, JsonContent.Create(new { operation, target, code }));

    private static async Task<int?> RemainingAsync(Bench bench, Signed person)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, PersonRequests.Means);
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {person.Session.IdentityToken}");
        using var response = await bench.Person.Client.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var means = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        var factor = means.RootElement.GetProperty("factor");
        return factor.ValueKind == JsonValueKind.Null ? null : factor.GetProperty("codesRemaining").GetInt32();
    }

    private static List<string> CodesOf(Answer answer) =>
        [.. JsonNode.Parse(answer.Body)!["codes"]!.AsArray().Select(code => code!.GetValue<string>())];

    private static string? Title(Answer answer)
    {
        using var problem = JsonDocument.Parse(answer.Body);
        return problem.RootElement.GetProperty("title").GetString();
    }

    private static List<string> ErrorFields(Answer answer)
    {
        using var problem = JsonDocument.Parse(answer.Body);
        return [.. problem.RootElement.GetProperty("errors").EnumerateObject().Select(field => field.Name)];
    }

    private static async Task<List<string>> NoticesAsync(Bench bench, Guid account, string kind) =>
        [.. (await bench.NoticesOfAsync(account)).Where(notice => notice.StartsWith(kind, StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

    private static Task<List<string>> FactorsOfAsync(Bench bench, Guid account) =>
        bench.ReadAsync("select id::text from identity.factors where account_id = @id", ("id", account));

    private static Task<List<string>> ProofsUsedAsync(Bench bench, Guid account) =>
        bench.ReadAsync("select (used_at is not null)::text from identity.factor_proofs where account_id = @id order by 1", ("id", account));

    private static Task<List<string>> UnusedProofsAsync(Bench bench, Guid account) =>
        bench.ReadAsync("select count(*)::text from identity.factor_proofs where account_id = @id and used_at is null", ("id", account));

    private static Task<List<string>> UsedAsync(Bench bench, string contact) =>
        bench.ReadAsync(
            "select coalesce(live_used, false)::text from identity.code_challenges where normalized_value = @v", ("v", Normalized(contact)));

    [GeneratedRegex(@"^\d{12}$", RegexOptions.CultureInvariant)]
    private static partial Regex TwelveDigits();
}
