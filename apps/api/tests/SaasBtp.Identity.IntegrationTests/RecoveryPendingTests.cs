using System.Text.Json.Nodes;
using static SaasBtp.Identity.IntegrationTests.ContactAdditionTests;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// What a pending recovery refuses and what it does not, on the identity host's real pipeline and PostgreSQL
/// (BP002-R12; contract.md §3.2, §5 "A change and a recovery request racing", §9; #281), with the bench of
/// <see cref="ContactAdditionTests"/> and a recovery written by <see cref="PendingRecoveries"/>.
/// </summary>
public sealed class RecoveryPendingTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string Pending = "A recovery of this account is pending.";

    private const string WrongCode = "000000000000";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// BP002-AC-46: while a recovery of Awa's account is pending, a second recovery, an addition, a removal, a change,
    /// a registration, a replacement or a removal of the factor, a factor proof and a code request are each answered 409
    /// "A recovery of this account is pending.", with a correct code, a wrong one or none, and write nothing; the means
    /// are read and the sessions ended as without a recovery.
    /// </summary>
    /// <remarks>The cancel, the last operation BP002-R12 allows, is in <see cref="RecoveryCancelTests"/>.</remarks>
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public async Task BP002_AC_46_APendingRecoveryRefusesEveryChangeOfTheMeansAndNothingElse(int day, bool withFactor)
    {
        await using var bench = await Bench.StartAsync(database, day);
        var (p1, e1, p2, p3) = (Phone(), Email(), Phone(), Phone());
        var account = await bench.SeedAsync(p1, e1);
        var factorCode = withFactor ? await RegisterFactorAsync(bench, account, p1, e1) : WrongCode;
        var other = await bench.SignInAsync(account, e1);
        var awa = await bench.SignInAsync(account, p1);
        var (p1Code, e1Code) = (await CodeAsync(bench, awa, p1), await CodeAsync(bench, awa, e1));
        var p2Code = await CodeAsync(bench, awa, p2, Pass());
        var recovery = await PendingRecoveries.InsertAsync(bench, awa, e1);
        var (verified, sent) = (bench.Siteverify.Calls, bench.Stub.Requests.Count);
        var before = await StateAsync(bench);

        (string Operation, HttpMethod Method, string Path, object? Body)[] refused =
        [
            ("a second recovery", HttpMethod.Post, PersonRequests.Recoveries, new { removes = new[] { e1 } }),
            ("add, correct code", HttpMethod.Post, PersonRequests.Contacts, new { code = new { contact = p2, code = p2Code } }),
            ("add, wrong code", HttpMethod.Post, PersonRequests.Contacts, new { code = new { contact = p2, code = Other(p2Code) } }),
            ("remove, correct code", HttpMethod.Post, PersonRequests.ContactRemovals, new { contact = e1, code = e1Code }),
            ("remove, wrong code", HttpMethod.Post, PersonRequests.ContactRemovals, new { contact = e1, code = Other(e1Code) }),
            ("remove, no code", HttpMethod.Post, PersonRequests.ContactRemovals, new { contact = e1 }),
            ("change, correct codes", HttpMethod.Post, PersonRequests.ContactChanges, ChangeOf(p1, p1Code, p2, p2Code)),
            ("change, wrong former code", HttpMethod.Post, PersonRequests.ContactChanges, ChangeOf(p1, Other(p1Code), p2, p2Code)),
            ("change, no former code", HttpMethod.Post, PersonRequests.ContactChanges, ChangeOf(p1, null, p2, p2Code)),
            ("register", HttpMethod.Post, PersonRequests.Factor, CodesOf((p1, p1Code), (e1, e1Code))),
            ("register, wrong code", HttpMethod.Post, PersonRequests.Factor, CodesOf((p1, Other(p1Code)), (e1, e1Code))),
            ("replace the factor, every contact", HttpMethod.Put, PersonRequests.Factor, CodesOf((p1, p1Code), (e1, e1Code))),
            ("replace the factor, no body", HttpMethod.Put, PersonRequests.Factor, null),
            ("remove the factor, every contact", HttpMethod.Delete, PersonRequests.Factor, CodesOf((p1, p1Code), (e1, e1Code))),
            ("remove the factor, no body", HttpMethod.Delete, PersonRequests.Factor, null),
            ("prove", HttpMethod.Post, PersonRequests.FactorProofs, new { operation = "removeContact", target = e1, code = factorCode }),
            ("prove, wrong code", HttpMethod.Post, PersonRequests.FactorProofs, new { operation = "removeFactor", code = WrongCode }),
            ("code, held contact", HttpMethod.Post, PersonRequests.ContactCodes, new { contact = p1 }),
            ("code, held contact with a token", HttpMethod.Post, PersonRequests.ContactCodes, new { contact = p1, turnstileToken = Pass() }),
            ("code, new contact", HttpMethod.Post, PersonRequests.ContactCodes, new { contact = p3, turnstileToken = Pass() }),
            ("code, new contact without a token", HttpMethod.Post, PersonRequests.ContactCodes, new { contact = p3 }),
        ];

        foreach (var (operation, method, path, body) in refused)
        {
            var answer = await bench.SendAsync(awa, method, path, body is null ? null : JsonContent.Create(body));

            Assert.True(answer.Status == HttpStatusCode.Conflict, $"{operation}: {(int)answer.Status} {answer.Body}");
            Assert.True(Pending == Title(answer), $"{operation}: {answer.Body}");
            Assert.True(before.SequenceEqual(await StateAsync(bench)), $"{operation} wrote.");
        }

        Assert.Equal(verified, bench.Siteverify.Calls);
        Assert.Equal(sent, bench.Stub.Requests.Count);

        // Allowed: the means, the other sessions' ending, then this session's.
        var means = await bench.Person.MeansAsync(awa.Session.IdentityToken);
        Assert.Equal(HttpStatusCode.OK, means.Status);
        using (var read = JsonDocument.Parse(means.Body))
            Assert.Equal(2, read.RootElement.GetProperty("contacts").GetArrayLength());
        (await bench.Person.EndOthersAsync(awa.Session.IdentityToken)).AssertNoContent();
        Assert.Equal("revoked", await bench.Person.SessionStatusAsync(other.Session.Session));
        Assert.Equal("valid", await bench.Person.SessionStatusAsync(awa.Session.Session));
        (await bench.Person.SignOutAsync(awa.Session.IdentityToken)).AssertNoContent();
        Assert.Equal("revoked", await bench.Person.SessionStatusAsync(awa.Session.Session));
        Assert.Equal(
            ["true"], await bench.ReadAsync("select (outcome is null)::text from identity.recoveries where id = @id", ("id", recovery)));
    }

    /// <summary>
    /// Contract.md §5, "A change and a recovery request racing": a removal that read no pending recovery waits for a row,
    /// before its code is verified (the contact's challenge) or after (the account's row); the recovery commits
    /// meanwhile; released, the removal is refused 409 by the second check, its correct code still usable, its wrong one
    /// not counted: once the recovery has ended, the same code removes the contact.
    /// </summary>
    [Theory]
    [InlineData(3, "challenge", true)]
    [InlineData(4, "challenge", false)]
    [InlineData(5, "account", true)]
    [InlineData(6, "account", false)]
    public async Task AChangeRacingARecoveryRequestIsRefusedByTheSecondPendingCheck(int day, string held, bool correct)
    {
        var application = $"recovery-race-{day}";
        await using var bench = await Bench.StartAsync(database, day, application: application);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        var code = await CodeAsync(bench, awa, e1);
        var before = await StateAsync(bench, withRecoveries: false);

        Guid recovery;
        Task<Answer> removal;
        await using (await HoldAsync(bench, held, awa, e1))
        {
            removal = RemoveAsync(bench, awa, e1, correct ? code : Other(code));
            await bench.Person.WaitingAsync(application, 1);
            recovery = await PendingRecoveries.InsertAsync(bench, awa, e1);
        }

        var refused = await removal;
        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.Equal(Pending, Title(refused));
        Assert.Equal(before, await StateAsync(bench, withRecoveries: false));

        await PendingRecoveries.EndAsync(bench, recovery);
        Assert.Equal(HttpStatusCode.NoContent, (await RemoveAsync(bench, awa, e1, code)).Status);
        Assert.Equal([p1], await bench.ContactsOfAsync(awa.Account));
    }

    /// <summary>
    /// Contract.md §5, "A change and a recovery request racing", both sides on their endpoints (#289): the removal of E1 and
    /// a recovery that removes E1 wait together for the account's row. The recovery first: it is asked, and the removal is
    /// refused 409, its code not used. The removal first: E1 is removed, and the recovery, which names a contact the account
    /// holds no more, is refused 422. Neither deadlocks.
    /// </summary>
    [Theory]
    [InlineData(8, true)]
    [InlineData(9, false)]
    public async Task ARemovalAndARecoveryRequestAtOnceCommitTheFirstAndRefuseTheOther(int day, bool recoveryFirst)
    {
        var application = $"recovery-race-{day}";
        await using var bench = await Bench.StartAsync(database, day, application: application);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        var code = await CodeAsync(bench, awa, e1);

        Task<Answer> removal;
        Task<Answer> recovery;
        await using (await bench.Person.HoldAsync("select id from identity.accounts where id = @id for update", ("id", awa.Account)))
        {
            if (recoveryFirst)
            {
                recovery = AskAsync();
                await bench.Person.WaitingAsync(application, 1);
                removal = RemoveAsync(bench, awa, e1, code);
            }
            else
            {
                removal = RemoveAsync(bench, awa, e1, code);
                await bench.Person.WaitingAsync(application, 1);
                recovery = AskAsync();
            }

            await bench.Person.WaitingAsync(application, 2);
        }

        var (removed, asked) = (await removal.WaitAsync(PersonRequests.Patience, Token), await recovery.WaitAsync(PersonRequests.Patience, Token));
        var recoveries = await bench.ReadAsync(
            "select coalesce(outcome, 'pending') from identity.recoveries where account_id = @id", ("id", awa.Account));
        var used = await bench.ReadAsync(
            "select live_used::text from identity.code_challenges where normalized_value = @v", ("v", Normalized(e1)));
        if (recoveryFirst)
        {
            Assert.Equal(HttpStatusCode.Accepted, asked.Status);
            Assert.Equal(HttpStatusCode.Conflict, removed.Status);
            Assert.Equal(Pending, Title(removed));
            Assert.Equal(["pending"], recoveries);
            Assert.Equal(["false"], used);
            Assert.Equal(new[] { p1, e1 }.Order(StringComparer.Ordinal), (await bench.ContactsOfAsync(awa.Account)).Order(StringComparer.Ordinal));
        }
        else
        {
            Assert.Equal(HttpStatusCode.NoContent, removed.Status);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, asked.Status);
            Assert.Empty(recoveries);
            Assert.Equal(["true"], used);
            Assert.Equal([p1], await bench.ContactsOfAsync(awa.Account));
        }

        Assert.DoesNotContain(
            bench.Person.Host.Logs.Entries.SelectMany(entry => entry.Texts), text => text.Contains("40P01", StringComparison.Ordinal));

        Task<Answer> AskAsync() => bench.PostAsync(awa, PersonRequests.Recoveries, JsonContent.Create(new { removes = new[] { e1 } }));
    }

    /// <summary>
    /// The same race for a code request: waiting for the account's row while the recovery commits, it is refused 409 by
    /// its recording, nothing written, sent or counted.
    /// </summary>
    [Fact]
    public async Task ACodeRequestRacingARecoveryRequestIsRefusedByItsRecording()
    {
        const string application = "recovery-race-code";
        await using var bench = await Bench.StartAsync(database, day: 7, application: application);
        var (p1, e1) = (Phone(), Email());
        var awa = await bench.SignInAsync(p1, e1);
        var before = await StateAsync(bench, withRecoveries: false);

        Task<Answer> request;
        await using (await HoldAsync(bench, "account", awa, e1))
        {
            request = bench.RequestCodeAsync(awa, p1, null);
            await bench.Person.WaitingAsync(application, 1);
            await PendingRecoveries.InsertAsync(bench, awa, e1);
        }

        var refused = await request;
        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.Equal(Pending, Title(refused));
        Assert.Equal(before, await StateAsync(bench, withRecoveries: false));
        Assert.Empty(await bench.ChallengeRowsAsync(p1));
        Assert.Empty(bench.Stub.Requests);
    }

    /// <summary>
    /// Holds the contact's challenge row, or the account's: <c>for no key update</c>, which the operations' locks wait for
    /// and the recovery's foreign key to the account does not.
    /// </summary>
    private static Task<HeldLocks> HoldAsync(Bench bench, string row, Signed person, string contact) => row switch
    {
        "challenge" => bench.Person.HoldAsync(
            "select id from identity.code_challenges where normalized_value = @v for no key update", ("v", Normalized(contact))),
        "account" => bench.Person.HoldAsync("select id from identity.accounts where id = @id for no key update", ("id", person.Account)),
        _ => throw new ArgumentOutOfRangeException(nameof(row), row, "Not a row a removal waits for."),
    };

    /// <summary>Every row a refused operation could have written, as committed; the recoveries too unless a test writes one meanwhile.</summary>
    private static Task<List<string>> StateAsync(Bench bench, bool withRecoveries = true) => bench.ReadAsync(
        """
        select 'account|' || r::text from identity.accounts r
        union all select 'contact|' || r::text from identity.contacts r
        union all select 'session|' || r::text from identity.authorizations r
        union all select 'challenge|' || r::text from identity.code_challenges r
        union all select 'turnstile|' || r::text from identity.turnstile_tokens r
        union all select 'count|' || r::text from identity.daily_code_counts r
        union all select 'factor|' || r::text from identity.factors r
        union all select 'factor code|' || r::text from identity.factor_codes r
        union all select 'factor failure|' || r::text from identity.factor_failures r
        union all select 'factor proof|' || r::text from identity.factor_proofs r
        union all select 'notice|' || r::text from identity.notices r
        """
        + (withRecoveries
            ? """

              union all select 'recovery|' || r::text from identity.recoveries r
              union all select 'removal|' || r::text from identity.recovery_removals r
              """
            : string.Empty)
        + "\norder by 1");

    /// <summary>Registers the account's factor with a code for each contact, and returns one of its codes.</summary>
    private static async Task<string> RegisterFactorAsync(Bench bench, Guid account, string first, string second)
    {
        var registering = await bench.SignInAsync(account, first);
        var pairs = CodesOf((first, await CodeAsync(bench, registering, first)), (second, await CodeAsync(bench, registering, second)));
        var registered = await bench.PostAsync(registering, PersonRequests.Factor, JsonContent.Create(pairs));
        Assert.Equal(HttpStatusCode.Created, registered.Status);
        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        return JsonNode.Parse(registered.Body)!["codes"]![0]!.GetValue<string>();
    }

    private static async Task<string> CodeAsync(Bench bench, Signed person, string contact, string? turnstileToken = null)
    {
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(person, contact, turnstileToken)).Status);
        return bench.LastCodeTo(contact);
    }

    private static object CodesOf(params (string Contact, string Code)[] pairs) =>
        new { codes = pairs.Select(pair => new { contact = pair.Contact, code = pair.Code }) };

    private static object ChangeOf(string former, string? formerCode, string replacement, string replacementCode) =>
        new { former = new { contact = former, code = formerCode }, @new = new { contact = replacement, code = replacementCode } };

    private static Task<Answer> RemoveAsync(Bench bench, Signed person, string contact, string code) =>
        bench.PostAsync(person, PersonRequests.ContactRemovals, JsonContent.Create(new { contact, code }));

    private static string? Title(Answer answer)
    {
        using var problem = JsonDocument.Parse(answer.Body);
        return problem.RootElement.GetProperty("title").GetString();
    }
}
