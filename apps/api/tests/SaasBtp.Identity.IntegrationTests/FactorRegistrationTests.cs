using System.Buffers.Binary;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static SaasBtp.Identity.IntegrationTests.ContactAdditionTests;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// Registering the stronger factor, on the identity host's real pipeline and PostgreSQL (TSK-5; contract.md §2,
/// §3.2 "Register the factor", §4, §6, §9; ADR-ARCH-048 decision 1; #278): <c>POST /api/v1/me/factor</c> with a
/// code for every contact, the means that report it, and the addition and the change of a contact it refuses (the
/// maintainer's directions on #278), with the bench of <see cref="ContactAdditionTests"/>.
/// </summary>
public sealed partial class FactorRegistrationTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// BP002-AC-29: Awa's account holds P1 and E1. A code for P1 only is refused 403 and leaves no factor, P1's
    /// code unused; codes for P1 and E1 register it: 201 with ten distinct codes of 12 digits, not cacheable, both
    /// codes used, the account's modification stamped, and P1 and E1 each notified.
    /// </summary>
    [Fact]
    public async Task BP002_AC_29_RegisteringRequiresACodeForEveryContactAndNotifiesEachOfThem()
    {
        await using var bench = await Bench.StartAsync(database, day: 1);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        var p1Code = await CodeAsync(bench, awa, p1);

        var refused = await RegisterAsync(bench, awa, (p1, p1Code));

        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal("Every contact must be proved.", Title(refused));
        Assert.Empty(await FactorsOfAsync(bench, awa.Account));
        Assert.Equal(["false"], await UsedAsync(bench, p1));
        Assert.Empty(await bench.NoticesOfAsync(awa.Account));

        var e1Code = await CodeAsync(bench, awa, e1);
        var registered = await RegisterAsync(bench, awa, (p1, p1Code), (e1, e1Code));

        Assert.Equal(HttpStatusCode.Created, registered.Status);
        Assert.Null(registered.Location);
        Assert.Contains("Cache-Control: no-store\n", registered.Snapshot, StringComparison.Ordinal);
        var codes = CodesOf(registered);
        Assert.Equal(10, codes.Count);
        Assert.Equal(10, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.All(codes, code => Assert.Matches(TwelveDigits(), code));
        Assert.Single(await FactorsOfAsync(bench, awa.Account));
        Assert.Equal(["true"], await UsedAsync(bench, p1));
        Assert.Equal(["true"], await UsedAsync(bench, e1));
        Assert.Equal(
            ["true"],
            await bench.ReadAsync(
                "select (updated_at is not null and updated_by = @by)::text from identity.accounts where id = @id",
                ("by", awa.Account.ToString("D")),
                ("id", awa.Account)));

        Assert.Equal(
            new[] { "factor_registered|" + e1, "factor_registered|" + p1 }.Order(StringComparer.Ordinal),
            (await bench.NoticesOfAsync(awa.Account)).Order(StringComparer.Ordinal));
        var sms = Assert.Single(await bench.NoticeSmsEventuallyAsync(p1));
        Assert.Contains("codes de secours créés pour votre compte", sms.Body, StringComparison.Ordinal);
        await Bench.UntilAsync(() => bench.Stub.Emails.Any(email => email.To.Contains(e1) && email.Subject == "Codes de secours créés"));
    }

    /// <summary>A second registration, with fresh codes for every contact, is answered 409 and uses none of them.</summary>
    [Fact]
    public async Task ASecondRegistrationIsAnswered409AndUsesNoCode()
    {
        await using var bench = await Bench.StartAsync(database, day: 2);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        var first = await RegisterAsync(bench, awa, (p1, await CodeAsync(bench, awa, p1)), (e1, await CodeAsync(bench, awa, e1)));
        Assert.Equal(HttpStatusCode.Created, first.Status);
        var issued = CodesOf(first);
        var notices = await bench.NoticesOfAsync(awa.Account);

        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        var second = await RegisterAsync(bench, awa, (p1, await CodeAsync(bench, awa, p1)), (e1, await CodeAsync(bench, awa, e1)));

        Assert.Equal(HttpStatusCode.Conflict, second.Status);
        Assert.Equal("The account already has a stronger factor.", Title(second));
        Assert.All(issued, code => Assert.DoesNotContain(code, second.Snapshot, StringComparison.Ordinal));
        Assert.Equal(["false"], await UsedAsync(bench, p1));
        Assert.Equal(["false"], await UsedAsync(bench, e1));
        Assert.Single(await FactorsOfAsync(bench, awa.Account));
        Assert.Equal(["10"], await bench.ReadAsync(
            "select count(*)::text from identity.factor_codes c join identity.factors f on f.id = c.factor_id where f.account_id = @id",
            ("id", awa.Account)));
        Assert.Equal(notices, await bench.NoticesOfAsync(awa.Account));
    }

    /// <summary>The means report no factor before the registration, and a factor with 10 codes remaining after it.</summary>
    [Fact]
    public async Task TheMeansReportTheFactorWithItsTenCodesRemaining()
    {
        await using var bench = await Bench.StartAsync(database, day: 3);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);

        using (var before = JsonDocument.Parse(await MeansAsync(bench, awa)))
            Assert.Equal(JsonValueKind.Null, before.RootElement.GetProperty("factor").ValueKind);

        var registered = await RegisterAsync(bench, awa, (p1, await CodeAsync(bench, awa, p1)), (e1, await CodeAsync(bench, awa, e1)));
        Assert.Equal(HttpStatusCode.Created, registered.Status);

        var after = await MeansAsync(bench, awa);
        using (var means = JsonDocument.Parse(after))
            Assert.Equal(10, means.RootElement.GetProperty("factor").GetProperty("codesRemaining").GetInt32());
        Assert.All(CodesOf(registered), code => Assert.DoesNotContain(code, after, StringComparison.Ordinal));
    }

    /// <summary>
    /// One wrong code among the pairs, sent in an order other than the order the challenges are locked in: the 422
    /// names only that pair's code by its position, its failure is counted, the other code is not used, and both
    /// are accepted by the retry (contract.md §3.2, codes in a body; ADR-ARCH-057 decision 6).
    /// </summary>
    [Fact]
    public async Task AWrongCodeIsAnswered422ForItsPairOnlyAndTheOtherCodeStaysUsable()
    {
        await using var bench = await Bench.StartAsync(database, day: 4);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        var (p1Code, e1Code) = (await CodeAsync(bench, awa, p1), await CodeAsync(bench, awa, e1));

        // "+225..." sorts before "AWA...": the body sends E1 first and P1 second, the reverse of the lock order.
        Assert.True(string.CompareOrdinal(p1, Normalized(e1)) < 0);
        var wrong = await RegisterAsync(bench, awa, (e1, e1Code), (p1, Other(p1Code)));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Status);
        using (var problem = JsonDocument.Parse(wrong.Body))
        {
            var errors = problem.RootElement.GetProperty("errors");
            Assert.Equal(["codes[1].code"], errors.EnumerateObject().Select(field => field.Name));
            Assert.Equal(["The code is wrong."], errors.GetProperty("codes[1].code").EnumerateArray().Select(message => message.GetString()));
        }

        Assert.Equal(["1"], await bench.FailuresAsync(p1));
        Assert.Equal(["0"], await bench.FailuresAsync(e1));
        Assert.Equal(["false"], await UsedAsync(bench, e1));
        Assert.Empty(await FactorsOfAsync(bench, awa.Account));

        var registered = await RegisterAsync(bench, awa, (e1, e1Code), (p1, p1Code));
        Assert.Equal(HttpStatusCode.Created, registered.Status);
        Assert.Equal(["0"], await bench.FailuresAsync(p1));
    }

    /// <summary>
    /// A wrong code followed by a malformed pair: the 422 names only the wrong code, the first fault in the body, whose
    /// failure is counted, and neither code is used (contract.md §3.2, codes in a body).
    /// </summary>
    [Fact]
    public async Task AWrongCodeBeforeAMalformedPairIsTheOneAnswered()
    {
        await using var bench = await Bench.StartAsync(database, day: 9);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        var (p1Code, e1Code) = (await CodeAsync(bench, awa, p1), await CodeAsync(bench, awa, e1));

        var wrong = await RegisterAsync(bench, awa, (p1, Other(p1Code)), (e1, "1234"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Status);
        using (var problem = JsonDocument.Parse(wrong.Body))
            Assert.Equal(["codes[0].code"], problem.RootElement.GetProperty("errors").EnumerateObject().Select(field => field.Name));
        Assert.Equal(["1"], await bench.FailuresAsync(p1));
        Assert.Equal(["0"], await bench.FailuresAsync(e1));
        Assert.Equal(["false"], await UsedAsync(bench, p1));
        Assert.Equal(["false"], await UsedAsync(bench, e1));
        Assert.Empty(await FactorsOfAsync(bench, awa.Account));
        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(bench, awa, (p1, p1Code), (e1, e1Code))).Status);
    }

    /// <summary>
    /// contract.md §4 and ADR-ARCH-057 decision 6: a locked contact in a pair is answered 429 with its
    /// <c>Retry-After</c>, the same whole response whether another account holds the contact or none does; nothing is
    /// registered and the correct code before it is not used.
    /// </summary>
    [Fact]
    public async Task ALockedContactAnswersTheSameForAnotherAccountsContactAsForAnUnheldOne()
    {
        await using var bench = await Bench.StartAsync(database, day: 10);
        var (p1, e2, e3) = (Phone(), Email(), Email());
        await bench.SeedAsync(e2);
        var awa = await bench.SignInAsync(p1);
        var p1Code = await CodeAsync(bench, awa, p1);
        await bench.RequestCodeAsync(awa, e2, Pass());
        await bench.RequestCodeAsync(awa, e3, Pass());
        var (code2, code3) = (bench.LastCodeTo(e2), bench.LastCodeTo(e3));

        string? locked = null;
        for (var attempt = 0; attempt < 12 && locked is null; attempt++)
        {
            var one = await SnapshotAsync(bench, awa, (p1, p1Code), (e2, Other(code2)));
            Assert.Equal(await SnapshotAsync(bench, awa, (p1, p1Code), (e3, Other(code3))), one);
            if (one.StartsWith("429", StringComparison.Ordinal))
                locked = one;
        }

        Assert.NotNull(locked);
        Assert.Contains("Retry-After: 900\n", locked, StringComparison.Ordinal);
        Assert.Contains("Too many attempts.", locked, StringComparison.Ordinal);
        Assert.Empty(await FactorsOfAsync(bench, awa.Account));
        Assert.Equal(["false"], await UsedAsync(bench, p1));
    }

    /// <summary>
    /// contract.md §6 and §9: each stored code is a salted hash in Identity's version 3 format, whose salt is 16
    /// bytes (at least 32 bits), from which exactly one issued code derives, and none holds a code; the ten codes are
    /// in no log of the host.
    /// </summary>
    [Fact]
    public async Task TheStoredCodesAreSaltedHashesAndNoCodeIsLogged()
    {
        await using var bench = await Bench.StartAsync(database, day: 5);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);

        var registered = await RegisterAsync(bench, awa, (p1, await CodeAsync(bench, awa, p1)), (e1, await CodeAsync(bench, awa, e1)));
        Assert.Equal(HttpStatusCode.Created, registered.Status);
        var codes = CodesOf(registered);

        var hashes = await bench.ReadAsync(
            "select c.hash from identity.factor_codes c join identity.factors f on f.id = c.factor_id where f.account_id = @id and c.used_at is null",
            ("id", awa.Account));
        Assert.Equal(10, hashes.Count);
        foreach (var hash in hashes)
        {
            Assert.All(codes, code => Assert.DoesNotContain(code, hash, StringComparison.Ordinal));
            var stored = Convert.FromBase64String(hash);
            Assert.Equal(0x01, stored[0]);
            var saltLength = (int)BinaryPrimitives.ReadUInt32BigEndian(stored.AsSpan(9, 4));
            Assert.Equal(16, saltLength);
            Assert.True(saltLength * 8 >= 32);
            Assert.Single(codes, code => Derives(stored, code));
        }

        await bench.NoticeSmsEventuallyAsync(p1);
        var logged = bench.Person.Host.Logs.Entries
            .SelectMany(entry => entry.Properties.Append(entry.Message).Append(entry.Exception ?? string.Empty))
            .ToList();
        Assert.All(codes, code => Assert.DoesNotContain(logged, line => line.Contains(code, StringComparison.Ordinal)));
    }

    /// <summary>
    /// contract.md §4: a wrong code, and a replaced code, in a pair naming another account's contact are answered
    /// with the same whole response as in a pair naming a contact no account holds.
    /// </summary>
    [Fact]
    public async Task AWrongOrReplacedCodeAnswersTheSameForAnotherAccountsContactAsForAnUnheldOne()
    {
        await using var bench = await Bench.StartAsync(database, day: 6);
        var (p1, e1, e2, e3) = (Phone(), Email(), Email(), Email());
        await bench.SeedAsync(e2);
        var awa = await bench.SignInAsync(p1, e1);
        var p1Code = await CodeAsync(bench, awa, p1);
        await bench.RequestCodeAsync(awa, e2, Pass());
        await bench.RequestCodeAsync(awa, e3, Pass());
        var (first2, first3) = (bench.LastCodeTo(e2), bench.LastCodeTo(e3));

        var wrong = await SnapshotAsync(bench, awa, (p1, p1Code), (e2, Other(first2)));
        Assert.StartsWith("422", wrong, StringComparison.Ordinal);
        Assert.Equal(await SnapshotAsync(bench, awa, (p1, p1Code), (e3, Other(first3))), wrong);

        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        await bench.RequestCodeAsync(awa, e2, Pass());
        await bench.RequestCodeAsync(awa, e3, Pass());
        var replaced = await SnapshotAsync(bench, awa, (p1, p1Code), (e2, first2));
        Assert.StartsWith("410", replaced, StringComparison.Ordinal);
        Assert.Contains("The code has expired.", replaced, StringComparison.Ordinal);
        Assert.Equal(await SnapshotAsync(bench, awa, (p1, p1Code), (e3, first3)), replaced);

        Assert.Empty(await FactorsOfAsync(bench, awa.Account));
        Assert.Equal(["false"], await UsedAsync(bench, p1));
    }

    /// <summary>
    /// The maintainer's direction on #278 (contract.md §3.2, "Add a contact"): once the account has a factor, adding
    /// E2 with its correct code is refused 403, the contacts unchanged, E2's code not used and nobody notified.
    /// </summary>
    [Fact]
    public async Task WithAFactorAnAdditionIsRefused403AndItsCodeIsNotUsed()
    {
        await using var bench = await Bench.StartAsync(database, day: 7);
        var (p1, e1, e2) = (Phone(), Email(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        Assert.Equal(
            HttpStatusCode.Created,
            (await RegisterAsync(bench, awa, (p1, await CodeAsync(bench, awa, p1)), (e1, await CodeAsync(bench, awa, e1)))).Status);
        var notices = await bench.NoticesOfAsync(awa.Account);

        await bench.RequestCodeAsync(awa, e2, Pass());
        var refused = await bench.AddAsync(awa, e2, bench.LastCodeTo(e2));

        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal("Stronger authentication is required.", Title(refused));
        Assert.Equal(new[] { e1, p1 }.Order(StringComparer.Ordinal), (await bench.ContactsOfAsync(awa.Account)).Order(StringComparer.Ordinal));
        Assert.Equal(["false"], await UsedAsync(bench, e2));
        Assert.Equal(notices, await bench.NoticesOfAsync(awa.Account));
    }

    /// <summary>
    /// The maintainer's direction on #278 (contract.md §3.2, "Change a contact"): once the account has a factor,
    /// changing P1 for E2 with P1's and E2's correct codes is refused 403, the contacts unchanged, neither code used
    /// and no notice recorded.
    /// </summary>
    [Fact]
    public async Task WithAFactorAChangeIsRefused403AndNothingChanges()
    {
        await using var bench = await Bench.StartAsync(database, day: 11);
        var (p1, e1, e2) = (Phone(), Email(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        Assert.Equal(
            HttpStatusCode.Created,
            (await RegisterAsync(bench, awa, (p1, await CodeAsync(bench, awa, p1)), (e1, await CodeAsync(bench, awa, e1)))).Status);
        var notices = await bench.NoticesOfAsync(awa.Account);
        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        var p1Code = await CodeAsync(bench, awa, p1);
        await bench.RequestCodeAsync(awa, e2, Pass());

        var refused = await ChangeAsync(bench, awa, p1, p1Code, e2, bench.LastCodeTo(e2));

        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal("Stronger authentication is required.", Title(refused));
        Assert.Equal(new[] { e1, p1 }.Order(StringComparer.Ordinal), (await bench.ContactsOfAsync(awa.Account)).Order(StringComparer.Ordinal));
        Assert.Equal(["false"], await UsedAsync(bench, p1));
        Assert.Equal(["false"], await UsedAsync(bench, e2));
        Assert.Equal(notices, await bench.NoticesOfAsync(awa.Account));
    }

    /// <summary>
    /// The factor's refusal comes before the change's own answers (contract.md §3.2's order: the codes and proofs,
    /// then the operation's own refusals): with a factor, a change to a contact the account already holds, which
    /// without one is answered 200 as it is, is refused 403, neither code used.
    /// </summary>
    [Fact]
    public async Task WithAFactorAChangeToAHeldContactIsRefused403NotAnswered200()
    {
        await using var bench = await Bench.StartAsync(database, day: 12);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        Assert.Equal(
            HttpStatusCode.Created,
            (await RegisterAsync(bench, awa, (p1, await CodeAsync(bench, awa, p1)), (e1, await CodeAsync(bench, awa, e1)))).Status);
        bench.Clock.Advance(TimeSpan.FromSeconds(61));

        var refused = await ChangeAsync(bench, awa, p1, await CodeAsync(bench, awa, p1), e1, await CodeAsync(bench, awa, e1));

        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal("Stronger authentication is required.", Title(refused));
        Assert.Equal(["false"], await UsedAsync(bench, p1));
        Assert.Equal(["false"], await UsedAsync(bench, e1));
    }

    /// <summary>The registration requires a signed-in person (401 with the bare challenge) and a body it can read (400 with no body).</summary>
    [Fact]
    public async Task RegisteringRequiresASignedInPersonAndAReadableBody()
    {
        await using var bench = await Bench.StartAsync(database, day: 8);
        var awa = await bench.SignInAsync(Phone());

        using (var request = new HttpRequestMessage(HttpMethod.Post, PersonRequests.Factor) { Content = JsonContent.Create(new { codes = Array.Empty<object>() }) })
        using (var response = await bench.Person.Client.SendAsync(request, Token))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(["Bearer"], response.Headers.WwwAuthenticate.Select(challenge => challenge.ToString()));
        }

        foreach (var content in new HttpContent[]
                 {
                     new StringContent("codes", Encoding.UTF8, "text/plain"),
                     new StringContent("{", Encoding.UTF8, "application/json"),
                     new StringContent("""{"codes":"none"}""", Encoding.UTF8, "application/json"),
                 })
        {
            var answer = await bench.PostAsync(awa, PersonRequests.Factor, content);
            Assert.Equal(HttpStatusCode.BadRequest, answer.Status);
            Assert.Empty(answer.Body);
        }

        Assert.Empty(await FactorsOfAsync(bench, awa.Account));
    }

    /// <summary>Asks for a code for <paramref name="contact"/>, one the account holds, and returns it.</summary>
    private static async Task<string> CodeAsync(Bench bench, Signed person, string contact)
    {
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(person, contact, null)).Status);
        return bench.LastCodeTo(contact);
    }

    private static Task<Answer> RegisterAsync(Bench bench, Signed person, params (string Contact, string Code)[] pairs) =>
        bench.PostAsync(person, PersonRequests.Factor, JsonContent.Create(new { codes = pairs.Select(pair => new { contact = pair.Contact, code = pair.Code }) }));

    private static Task<Answer> ChangeAsync(Bench bench, Signed person, string former, string formerCode, string replacement, string replacementCode) =>
        bench.PostAsync(
            person,
            PersonRequests.ContactChanges,
            JsonContent.Create(new { former = new { contact = former, code = formerCode }, @new = new { contact = replacement, code = replacementCode } }));

    private static async Task<string> SnapshotAsync(Bench bench, Signed person, params (string Contact, string Code)[] pairs) =>
        (await RegisterAsync(bench, person, pairs)).Snapshot;

    private static async Task<string> MeansAsync(Bench bench, Signed person)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, PersonRequests.Means);
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {person.Session.IdentityToken}");
        using var response = await bench.Person.Client.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(Token);
    }

    private static List<string> CodesOf(Answer answer)
    {
        var body = JsonNode.Parse(answer.Body)!.AsObject();
        return [.. body["codes"]!.AsArray().Select(code => code!.GetValue<string>())];
    }

    private static string? Title(Answer answer)
    {
        using var problem = JsonDocument.Parse(answer.Body);
        return problem.RootElement.GetProperty("title").GetString();
    }

    private static Task<List<string>> FactorsOfAsync(Bench bench, Guid account) =>
        bench.ReadAsync("select id::text from identity.factors where account_id = @id", ("id", account));

    private static Task<List<string>> UsedAsync(Bench bench, string contact) =>
        bench.ReadAsync(
            "select coalesce(live_used, false)::text from identity.code_challenges where normalized_value = @v", ("v", Normalized(contact)));

    /// <summary>
    /// Whether <paramref name="code"/> derives <paramref name="stored"/>, Identity's version 3 format read with .NET's
    /// own PBKDF2: marker, PRF, iteration count and salt length (big-endian), salt, then the subkey.
    /// </summary>
    private static bool Derives(byte[] stored, string code)
    {
        var prf = BinaryPrimitives.ReadUInt32BigEndian(stored.AsSpan(1, 4));
        var iterations = (int)BinaryPrimitives.ReadUInt32BigEndian(stored.AsSpan(5, 4));
        var saltLength = (int)BinaryPrimitives.ReadUInt32BigEndian(stored.AsSpan(9, 4));
        Assert.Equal(2u, prf); // KeyDerivationPrf.HMACSHA512
        var salt = stored.AsSpan(13, saltLength);
        var subkey = stored.AsSpan(13 + saltLength);
        var derived = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(code), salt, iterations, HashAlgorithmName.SHA512, subkey.Length);
        return CryptographicOperations.FixedTimeEquals(derived, subkey);
    }

    [GeneratedRegex(@"^\d{12}$", RegexOptions.CultureInvariant)]
    private static partial Regex TwelveDigits();
}
