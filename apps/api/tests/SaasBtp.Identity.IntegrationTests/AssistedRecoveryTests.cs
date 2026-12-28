using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static SaasBtp.Identity.IntegrationTests.AssistedRequests;
using static SaasBtp.Identity.IntegrationTests.ContactAdditionTests;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The assisted recovery asked through the platform operator (TSK-9, BP002-R9, BP002-R14; contract.md §3.4, §4;
/// ADR-ARCH-050, ADR-ARCH-056 decision 1; #286), on the identity host's real pipeline and PostgreSQL: the console's
/// request with a passkey session, the requester's page, and the stops of its notice, with the bench of
/// <see cref="ContactAdditionTests"/>. Its effect is #287's.
/// </summary>
public sealed partial class AssistedRecoveryTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// BP002-AC-52, the request: Awa's account holds P1 only. The operator records her request naming P1 with P2; the code
    /// goes to P2 with the page's address; entered there, it begins a recovery that suspends P1, ends every session and
    /// sends P1 the assisted notice with the stop link. The record holds who asked, P2, when, the operator and what it replaces.
    /// </summary>
    [Fact]
    public async Task BP002_AC_52_AnAssistedRequestSuspendsEveryMeansEndsEverySessionAndNotifiesTheFormerContact()
    {
        await using var bench = await StartAsync(1);
        var (p1, p2) = (Phone(), Phone());
        var account = await bench.SeedAsync(p1);
        var (first, second) = (await bench.SignInAsync(account, p1), await bench.SignInAsync(account, p1));
        var (console, operatorAccount) = await OperatorAsync(bench);

        var recorded = await RecordAsync(console, p1, p2, "  Awa Koné ");

        Assert.Equal((HttpStatusCode.Accepted, Outcome), (recorded.Status, TextOf(recorded)));
        var message = Assert.Single(bench.Stub.Sms, sms => sms.To == p2).Body!;
        Assert.Contains($"Saisissez-le sur {TestAuthenticator.Origin}/assisted .", message, StringComparison.Ordinal);
        Assert.DoesNotContain(bench.LastCodeTo(p2), recorded.Body, StringComparison.Ordinal);
        Assert.Empty(await RecoveriesAsync(bench, account));
        Assert.DoesNotContain(bench.Stub.Sms, sms => sms.To == p1);
        Assert.Equal("valid", await bench.Person.SessionStatusAsync(first.Session.Session));

        var askedAt = bench.Clock.Now;
        bench.Clock.Advance(TimeSpan.FromMinutes(5));
        var confirmed = await ConfirmAsync(bench, p2);

        Assert.Equal(HttpStatusCode.OK, confirmed.Status);
        Assert.Contains(Recorded, confirmed.Text, StringComparison.Ordinal);
        Assert.Equal(
            [$"assisted|false|{p2}|-|-|{bench.Clock.Now:O}|{bench.Clock.Now.AddDays(7):O}|pending|{p1}"], await RecoveriesAsync(bench, account));
        foreach (var session in new[] { first, second })
        {
            Assert.Equal("revoked", await bench.Person.SessionStatusAsync(session.Session.Session));
            Assert.DoesNotContain("valid", await bench.Person.TokenStatusesAsync(session.Session.Session));
            (await bench.Person.MeansAsync(session.Session.IdentityToken)).AssertBare401();
        }

        var notice = Assert.Single(await bench.NoticeSmsEventuallyAsync(p1)).Body!;
        Assert.StartsWith("SaaS BTP : l'opérateur a enregistré le 01/08/2050 à 08:05 GMT une demande de récupération", notice, StringComparison.Ordinal);
        Assert.Matches(Link(), notice);
        Assert.Equal([$"assisted_recovery_requested|{p1}"], await bench.NoticesOfAsync(account));
        Assert.Equal(["recovery"], await bench.ReadAsync("select retry_rule from identity.notices where account_id = @id", ("id", account)));

        Assert.Equal(
            [$"Awa Koné|{p2}|{operatorAccount}|{bench.Clock.Now:O}|requested|{p1}|false"],
            await RecordsAsync(bench, p2));
        Assert.Equal([$"Awa Koné|{p1}|{p2}|{operatorAccount}|{askedAt:O}"], await RequestsAsync(bench, p2));
        Assert.Equal([p1], await bench.ContactsOfAsync(account));
    }

    /// <summary>
    /// BP002-AC-52, every contact notified at once: the recovery begins and the answer cannot be written to the requester. P1's
    /// notice is sent all the same, before the request ends.
    /// </summary>
    [Fact]
    public async Task BP002_AC_52_AnAnswerThatCannotBeWrittenDoesNotDelayTheNotices()
    {
        var connection = new BrokenConnection();
        await using var bench = await Bench.StartAsync(database, 15, configure: builder =>
        {
            Configure(builder);
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(connection));
        });
        var (p1, p2) = (Phone(), Phone());
        var account = await bench.SeedAsync(p1);
        var (console, _) = await OperatorAsync(bench);
        Assert.Equal(HttpStatusCode.Accepted, (await RecordAsync(console, p1, p2)).Status);

        connection.Broken = true;
        var failure = await Record.ExceptionAsync(() => ConfirmAsync(bench, p2));
        connection.Broken = false;

        Assert.NotNull(failure);
        Assert.True(connection.Refused > 0, "The answer was written.");
        Assert.Equal(["pending"], await OutcomesAsync(bench, account));
        Assert.Matches(Link(), Assert.Single(bench.Stub.Sms, sms => sms.To == p1).Body!);
    }

    /// <summary>
    /// BP002-AC-54: Awa's account holds P1 and E1. The assisted recovery is stopped from E1's notice with the stop code sent
    /// to E1: her account still holds P1 and E1, neither is suspended any more, and P2 was never added. No self-service wait is
    /// begun. <see cref="SignInPagesTests"/> signs in again with each.
    /// </summary>
    [Fact]
    public async Task BP002_AC_54_StoppedFromTheAddressesNoticeTheAccountKeepsBothContacts()
    {
        await using var bench = await StartAsync(2);
        var (p1, e1, p2) = (Phone(), Email(), Phone());
        var account = await bench.SeedAsync(p1, e1);
        await RequestAsync(bench, p1, p2);
        Assert.Equal(["pending"], await OutcomesAsync(bench, account));
        var secret = await SecretAsync(bench, e1);

        Assert.Equal("pending", await StopPostAsync(bench, "/stop/notice", new { secret }));
        Assert.Equal("code_sent", await StopPostAsync(bench, "/stop/code", new { secret }));
        var code = Digits().Match(Texts(bench, e1).Last(text => text.Contains("code pour stopper", StringComparison.Ordinal))).Value;
        Assert.Equal("stopped", await StopPostAsync(bench, "/stop", new { secret, code }));

        Assert.Equal(["stopped"], await OutcomesAsync(bench, account));
        Assert.Equal(new[] { e1, p1 }.Order(StringComparer.Ordinal), (await bench.ContactsOfAsync(account)).Order(StringComparer.Ordinal));
        Assert.Empty(await bench.ReadAsync("select id::text from identity.contacts where value = @v", ("v", p2)));
        Assert.Empty(await bench.ReadAsync("select normalized_value from identity.recovery_waits where normalized_value = any(@v)", ("v", new[] { p1, p2, Normalized(e1) })));
        foreach (var contact in new[] { p1, e1 })
            await AssertStopFindsNothingAsync(bench, contact);
    }

    /// <summary>
    /// BP002-R11: the code of a sign-in with P1, left unused by the suspension, stops the assisted recovery at sign-in; every
    /// contact is told, and no self-service wait is begun.
    /// </summary>
    [Fact]
    public async Task BP002_R11_TheHolderOfTheFormerContactStopsTheAssistedRecoveryAtSignIn()
    {
        await using var bench = await StartAsync(20);
        var (p1, p2) = (Phone(), Phone());
        var account = await bench.SeedAsync(p1);
        await RequestAsync(bench, p1, p2);

        var answer = await RecoveryEndings.StopAsync(bench, p1, await RecoveryEndings.CodeAsync(bench, p1));

        Assert.Equal(HttpStatusCode.NoContent, answer.Status);
        Assert.Equal(["stopped"], await OutcomesAsync(bench, account));
        Assert.Equal([p1], await bench.ContactsOfAsync(account));
        Assert.Contains($"recovery_stopped|{p1}", await bench.NoticesOfAsync(account));
        Assert.Empty(await bench.ReadAsync("select normalized_value from identity.recovery_waits where normalized_value = any(@v)", ("v", new[] { p1, p2 })));
    }

    /// <summary>
    /// BP002-AC-55: the account holds P1, E1 and a stronger factor, which the assisted recovery removes too. Stopped from a
    /// notice with one of the factor's codes, the account is unchanged, its factor included.
    /// </summary>
    [Fact]
    public async Task BP002_AC_55_StoppedWithAFactorCodeTheAccountIsUnchanged()
    {
        await using var bench = await StartAsync(3);
        var (p1, e1, p2) = (Phone(), Email(), Phone());
        var (account, codes) = await AccountWithFactorAsync(bench, p1, e1);
        await RequestAsync(bench, e1, p2);
        Assert.Equal(["true"], await bench.ReadAsync("select removes_factor::text from identity.recoveries where account_id = @id", ("id", account)));
        Assert.EndsWith("|true", Assert.Single(await RecordsAsync(bench, p2)), StringComparison.Ordinal);
        var secret = await SecretAsync(bench, p1);

        Assert.Equal("stopped", await StopPostAsync(bench, "/stop", new { secret, factorCode = codes[0] }));

        Assert.Equal(["stopped"], await OutcomesAsync(bench, account));
        Assert.Equal(new[] { e1, p1 }.Order(StringComparer.Ordinal), (await bench.ContactsOfAsync(account)).Order(StringComparer.Ordinal));
        Assert.Equal(["1"], await bench.ReadAsync("select count(*)::text from identity.factors where account_id = @id", ("id", account)));
    }

    /// <summary>
    /// BP002-AC-56: P1 held, P3 held by no account, a former contact whose account has a recovery pending, the same new
    /// contact again within 30 days, and an account without a profile that already holds the new contact: the whole console
    /// answer and the whole page are the same each time, the code is used each time, and only the first begins a recovery.
    /// </summary>
    [Fact]
    public async Task BP002_AC_56_TheRequesterAndTheOperatorLearnNothingOfAnAccount()
    {
        await using var bench = await StartAsync(4);
        var (p1, p3, p4, p5) = (Phone(), Phone(), Phone(), Phone());
        var (held, limited, holder) = (await bench.SeedAsync(p1), await bench.SeedAsync(p4), await bench.SeedAsync(p5));
        var (p2, own) = (Phone(), Phone());
        await bench.ExecuteAsync(
            "insert into identity.contacts (id, account_id, kind, value, normalized_value, confirmed_at) values (@id, @account, 'phone', @v, @v, now())",
            ("id", Guid.CreateVersion7()), ("account", holder), ("v", own));
        var (console, _) = await OperatorAsync(bench);

        var (consoles, pages) = (new List<string>(), new List<string>());
        foreach (var (former, added) in new[] { (p1, p2), (p3, Phone()), (p1, Phone()), (p4, p2), (p5, own) })
        {
            consoles.Add(Snapshot(await RecordAsync(console, former, added)));
            var code = bench.LastCodeTo(added);
            var page = await AssistedRequests.ConfirmAsync(bench.Person.Client, added, code);
            Assert.Contains(Recorded, page.Text, StringComparison.Ordinal);
            pages.Add(page.Snapshot);
            var again = await AssistedRequests.ConfirmAsync(bench.Person.Client, added, code);
            Assert.Contains("Le code a expiré.", again.Text, StringComparison.Ordinal);
            bench.Clock.Advance(TimeSpan.FromSeconds(61));
        }

        Assert.Single(consoles.Distinct());
        Assert.Single(pages.Distinct());
        Assert.Equal(["pending"], await OutcomesAsync(bench, held));
        Assert.Empty(await OutcomesAsync(bench, limited));
        Assert.Empty(await OutcomesAsync(bench, holder));
        Assert.Single(await RecordsAsync(bench, p2));
    }

    /// <summary>
    /// BP002-AC-59, the assisted part: P2 belongs to Koffi, whose account has a profile. With P2's correct code the page says
    /// it cannot serve, whether the former contact is held or not, and nothing is created, counted or used.
    /// </summary>
    [Fact]
    public async Task BP002_AC_59_ANewContactOfAnAccountWithAProfileIsRefusedWhateverTheFormerContact()
    {
        await using var bench = await StartAsync(5);
        var (p1, p2, p3) = (Phone(), Phone(), Phone());
        var (awa, koffi) = (await bench.SeedAsync(p1), await bench.SeedAsync(p2));
        await bench.ExecuteAsync(
            "insert into access.profiles (id, user_id, created_at, created_by, aggregate_version) values (@id, @user, now(), 'integration-test', 1)",
            ("id", Guid.CreateVersion7()), ("user", koffi));
        var (console, _) = await OperatorAsync(bench);

        var pages = new List<string>();
        foreach (var former in new[] { p1, p3 })
        {
            Assert.Equal(Outcome, TextOf(await RecordAsync(console, former, p2)));
            var page = await ConfirmAsync(bench, p2);
            Assert.Contains(NotUsable, page.Text, StringComparison.Ordinal);
            Assert.DoesNotContain(Recorded, page.Text, StringComparison.Ordinal);
            pages.Add(page.Snapshot);
            bench.Clock.Advance(TimeSpan.FromSeconds(61));
        }

        Assert.Single(pages.Distinct());
        Assert.Empty(await OutcomesAsync(bench, awa));
        Assert.Empty(await RecordsAsync(bench, p2));
        Assert.Empty(await bench.ReadAsync("select id::text from identity.assisted_recovery_waits where normalized_value = @v", ("v", p2)));
        Assert.Equal(["false|0"], await RecoveryEndings.CodeStateAsync(bench, p2));
        Assert.Empty(await bench.NoticesOfAsync(awa));
        Assert.Empty(await bench.NoticesOfAsync(koffi));
    }

    /// <summary>BP002-R12: while an assisted recovery is pending, a signed-in change of the account's means is refused 409.</summary>
    /// <remarks>The request ended every session: this one is written after it, as no sign-in can be during the delay.</remarks>
    [Fact]
    public async Task BP002_R12_APendingAssistedRecoveryRefusesASignedInChange()
    {
        await using var bench = await StartAsync(6);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        await RequestAsync(bench, p1, Phone());
        var signedIn = await bench.SignInAsync(account, p1);

        var answer = await bench.PostAsync(signedIn, PersonRequests.ContactRemovals, JsonContent.Create(new { contact = e1 }));

        Assert.Equal(HttpStatusCode.Conflict, answer.Status);
        Assert.Equal("A recovery of this account is pending.", JsonNode.Parse(answer.Body)!["title"]!.GetValue<string>());
        using var means = JsonDocument.Parse((await bench.Person.MeansAsync(signedIn.Session.IdentityToken)).Body);
        Assert.Contains("assisted", means.RootElement.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(2, (await bench.ContactsOfAsync(account)).Count);
    }

    /// <summary>
    /// ADR-ARCH-056 decision 1: one assisted request per new contact in 30 days, whatever former contact, and one beyond it
    /// does not extend them; a self-service wait of the same contact is never read.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_056_Decision1_ANewContactServesOneAssistedRequestInThirtyDays()
    {
        await using var bench = await StartAsync(7);
        var (p1, p2, unheld) = (Phone(), Phone(), Phone());
        var account = await bench.SeedAsync(p1);
        await bench.ExecuteAsync(
            "insert into identity.recovery_waits (id, normalized_value, stops, waits_until, last_ended_at) values (@id, @v, 1, @until, @now)",
            ("id", Guid.CreateVersion7()), ("v", p2), ("until", bench.Clock.Now.AddYears(1)), ("now", bench.Clock.Now));
        await RequestAsync(bench, unheld, p2);
        var counted = bench.Clock.Now;
        bench.Clock.Advance(TimeSpan.FromDays(29));

        await RequestAsync(bench, p1, p2);
        Assert.Empty(await OutcomesAsync(bench, account));
        bench.Clock.Now = counted.AddDays(30);
        await RequestAsync(bench, p1, p2);

        Assert.Equal(["pending"], await OutcomesAsync(bench, account));
    }

    /// <summary>
    /// Two requests for one new contact naming two former contacts: the replaced code begins nothing, the current one
    /// touches the account its own request named only, and the request's instant is the code's.
    /// </summary>
    [Fact]
    public async Task ACodeServesTheRequestItWasSentForAlone()
    {
        await using var bench = await StartAsync(8);
        var (p1, p4, p2) = (Phone(), Phone(), Phone());
        var (first, second) = (await bench.SeedAsync(p1), await bench.SeedAsync(p4));
        var (console, _) = await OperatorAsync(bench);
        Assert.Equal(HttpStatusCode.Accepted, (await RecordAsync(console, p1, p2)).Status);
        var replaced = bench.LastCodeTo(p2);
        bench.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.Accepted, (await RecordAsync(console, p4, p2)).Status);

        Assert.Equal(
            ["true"],
            await bench.ReadAsync(
                "select (max(r.requested_at) = min(c.live_sent_at))::text from identity.assisted_requests r join identity.code_challenges c on c.normalized_value = r.new_contact_normalized_value where c.normalized_value = @v",
                ("v", p2)));
        Assert.Contains("Le code a expiré.", (await AssistedRequests.ConfirmAsync(bench.Person.Client, p2, replaced)).Text, StringComparison.Ordinal);
        Assert.Empty(await OutcomesAsync(bench, first));
        Assert.Contains(Recorded, (await ConfirmAsync(bench, p2)).Text, StringComparison.Ordinal);

        Assert.Empty(await OutcomesAsync(bench, first));
        Assert.Equal(["pending"], await OutcomesAsync(bench, second));
    }

    /// <summary>A code the provider refused is withdrawn and begins nothing; nor does a sign-in code of the same contact.</summary>
    [Fact]
    public async Task AWithdrawnCodeAndASignInCodeBeginNoRecovery()
    {
        await using var bench = await StartAsync(9);
        var (p1, p2) = (Phone(), Phone());
        var account = await bench.SeedAsync(p1);
        var (console, _) = await OperatorAsync(bench);
        bench.Stub.Answer(_ => new StubAnswer(400, """{"code":21211,"message":"refused","status":400}"""));

        var refused = await RecordAsync(console, p1, p2);
        bench.Stub.Answer(ProviderStub.DefaultAnswer);

        Assert.Equal((HttpStatusCode.InternalServerError, "Le code n'a pas pu être envoyé. Recommencez."), (refused.Status, TextOf(refused)));
        Assert.Contains("Le code est incorrect.", (await ConfirmAsync(bench, p2)).Text, StringComparison.Ordinal);
        bench.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(HttpStatusCode.Accepted, await bench.SignInCodeAsync(p2));
        Assert.Contains("Le code a expiré.", (await ConfirmAsync(bench, p2)).Text, StringComparison.Ordinal);
        Assert.Equal(["false|0"], await RecoveryEndings.CodeStateAsync(bench, p2));
        Assert.Empty(await OutcomesAsync(bench, account));
    }

    /// <summary>
    /// Twilio did not process a request it answered 429 (#489): the assisted request's code is withdrawn and begins
    /// nothing, and the operator's next request, a second later, is accepted, its code beginning the recovery.
    /// </summary>
    [Fact]
    public async Task Issue489_ACodeTwilioAnswers429IsWithdrawnAndDelaysNoOther()
    {
        await using var bench = await StartAsync(21);
        var (p1, p2) = (Phone(), Phone());
        var account = await bench.SeedAsync(p1);
        var (console, _) = await OperatorAsync(bench);
        bench.Stub.Answer(_ => new StubAnswer(429, """{"code":20429,"message":"Too Many Requests","status":429}"""));

        var refused = await RecordAsync(console, p1, p2);
        bench.Stub.Answer(ProviderStub.DefaultAnswer);

        Assert.Equal((HttpStatusCode.InternalServerError, "Le code n'a pas pu être envoyé. Recommencez."), (refused.Status, TextOf(refused)));
        Assert.Equal(["-|0"], await RecoveryEndings.CodeStateAsync(bench, p2));
        Assert.Contains("Le code est incorrect.", (await ConfirmAsync(bench, p2)).Text, StringComparison.Ordinal);
        Assert.Empty(await OutcomesAsync(bench, account));

        // Another instant, one request being recorded per contact and instant; far within the 60 seconds a kept code imposes.
        bench.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Accepted, (await RecordAsync(console, p1, p2)).Status);
        Assert.Contains(Recorded, (await ConfirmAsync(bench, p2)).Text, StringComparison.Ordinal);
        Assert.Equal(["pending"], await OutcomesAsync(bench, account));
    }

    /// <summary>
    /// Two new contacts, each with its own correct code, naming the same former contact at once: the account's row is
    /// awaited by both, both pages are the same, and one recovery and one record exist.
    /// </summary>
    [Fact]
    public async Task BP002_R12_TwoConfirmationsAtOnceOnOneAccountAreAnsweredAlikeAndBeginOneRecovery()
    {
        const string Application = "assisted-race";
        await using var bench = await StartAsync(10, Application);
        var (p1, a, b) = (Phone(), Phone(), Phone());
        var account = await bench.SeedAsync(p1);
        var (console, _) = await OperatorAsync(bench);
        Assert.Equal(HttpStatusCode.Accepted, (await RecordAsync(console, p1, a)).Status);
        Assert.Equal(HttpStatusCode.Accepted, (await RecordAsync(console, p1, b)).Status);

        Task<PageText>[] confirming;
        await using (var held = await bench.HoldingAsync("accounts", account))
        {
            confirming = [ConfirmAsync(bench, a), ConfirmAsync(bench, b)];
            await bench.Person.WaitingAsync(Application, 2);
        }

        var pages = await Task.WhenAll(confirming);
        Assert.All(pages, page => Assert.Contains(Recorded, page.Text, StringComparison.Ordinal));
        Assert.Equal(pages[0].Snapshot, pages[1].Snapshot);
        Assert.Equal(["pending"], await OutcomesAsync(bench, account));
        Assert.Single((await RecordsAsync(bench, a)).Concat(await RecordsAsync(bench, b)));
    }

    /// <summary>
    /// The former contact moves to another account while its holder's row is awaited: the first account is let go unchanged,
    /// and the recovery is the new holder's.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision5_AFormerContactThatMovesIsLookedUpAgain()
    {
        const string Application = "assisted-moved";
        await using var bench = await StartAsync(19, Application);
        var (p1, kept, other, p2) = (Phone(), Phone(), Phone(), Phone());
        var (before, after) = (await bench.SeedAsync(p1, kept), await bench.SeedAsync(other));
        var session = await bench.SignInAsync(before, kept);
        var (console, _) = await OperatorAsync(bench);
        Assert.Equal(HttpStatusCode.Accepted, (await RecordAsync(console, p1, p2)).Status);

        Task<PageText> confirming;
        await using (var held = await bench.HoldingAsync("accounts", before))
        {
            confirming = ConfirmAsync(bench, p2);
            await bench.Person.WaitingAsync(Application, 1);
            await bench.ExecuteAsync("update identity.contacts set account_id = @id where value = @v", ("id", after), ("v", p1));
        }

        Assert.Contains(Recorded, (await confirming).Text, StringComparison.Ordinal);
        Assert.Empty(await OutcomesAsync(bench, before));
        Assert.Equal("valid", await bench.Person.SessionStatusAsync(session.Session.Session));
        Assert.Equal(["pending"], await OutcomesAsync(bench, after));
        Assert.EndsWith($"|pending|{string.Join(',', new[] { p1, other }.Order(StringComparer.Ordinal))}", Assert.Single(await RecoveriesAsync(bench, after)), StringComparison.Ordinal);
    }

    /// <summary>The operator sees which field cannot serve, and nothing is sent, accepted or recorded.</summary>
    [Fact]
    public async Task TheConsoleRefusesWhatItCannotReadAndACheckThatFailed()
    {
        await using var bench = await StartAsync(11);
        var (p1, p2) = (Phone(), Phone());
        var (console, _) = await OperatorAsync(bench);

        foreach (var (former, added, requester) in new[]
                 {
                     ("not a contact", p2, "Awa"), (p1, "not a contact", "Awa"), (p1, "+14155550100", "Awa"), (p1, p2, " "),
                     (p1, p2, new string('a', 101)), (p1, p2, "Awa\nKoné"), (null, p2, "Awa"), (p1, null, "Awa"), (p1, p2, null),
                 })
        {
            var answer = await RecordAsync(console, former, added, requester);
            Assert.Equal((HttpStatusCode.UnprocessableEntity, "application/json"), (answer.Status, answer.ContentHeaders.ContentType!.MediaType));
        }

        Assert.Equal(0, bench.Siteverify.Calls);
        var token = $"passnew-{Guid.NewGuid():N}";
        Assert.Equal(HttpStatusCode.Accepted, (await RecordAsync(console, p1, p2, token: token)).Status);
        foreach (var bad in new[] { token, "refused", "down", "" })
        {
            var answer = await RecordAsync(console, p1, Phone(), token: bad);
            Assert.Equal((HttpStatusCode.Forbidden, "La vérification a échoué. Réessayez."), (answer.Status, TextOf(answer)));
        }

        var soon = await RecordAsync(console, p1, p2);
        Assert.Equal((HttpStatusCode.TooManyRequests, "60"), (soon.Status, soon.Headers.GetValues("Retry-After").Single()));
        Assert.StartsWith("Trop de demandes de code. Réessayez après le ", TextOf(soon), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, (await console.PostAsync(ConsolePath, "[]")).Status);
        // A former contact whose country is not, or no longer, on the destination list is taken, however it is written: nothing
        // is sent to it.
        var e2 = Email();
        Assert.Equal(HttpStatusCode.Accepted, (await RecordAsync(console, "00 33 6.12-34 56 78", e2)).Status);
        Assert.Contains("|+33612345678|", Assert.Single(await RequestsAsync(bench, e2)), StringComparison.Ordinal);
        Assert.Single(await RequestsAsync(bench, p2));
        Assert.Single(bench.Stub.Sms);
    }

    /// <summary>
    /// ADR-ARCH-056 decision 1: no per-IP limit applies to an assisted request. From one address within the hour, 101 are
    /// accepted and take none of the address's 100 sign-in code requests; once those are used up, the next sign-in code
    /// request is refused and the console's is not.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_056_Decision1_NoLimitPerAddressAppliesToAnAssistedRequest()
    {
        await using var bench = await StartAsync(12);
        var (console, _) = await OperatorAsync(bench);

        for (var i = 0; i < 101; i++)
            Assert.Equal(HttpStatusCode.Accepted, (await RecordAsync(console, Phone(), Email())).Status);
        for (var i = 0; i < 100; i++)
            Assert.Equal(HttpStatusCode.Accepted, (await RecoveryEndings.AskCodeAsync(bench, Email())).Status);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await RecoveryEndings.AskCodeAsync(bench, Email())).Status);
        var p2 = Phone();
        Assert.Equal(HttpStatusCode.Accepted, (await RecordAsync(console, Phone(), p2)).Status);
        Assert.Single(await RequestsAsync(bench, p2));
    }

    /// <summary>
    /// ADR-ARCH-050 decision 5: the console's operation alone leaves every account, contact, factor, session and recovery
    /// unchanged, and the console has no endpoint but its sign-in, its enrolment, its sign-out and this one.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_050_Decision5_TheConsolesOperationLeavesTheMeansUnchanged()
    {
        await using var bench = await StartAsync(13);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        await bench.SignInAsync(account, p1);
        var (console, _) = await OperatorAsync(bench);
        var before = await bench.Person.SnapshotAsync();

        Assert.Equal(HttpStatusCode.Accepted, (await RecordAsync(console, p1, Phone())).Status);

        Assert.Equal(before, await bench.Person.SnapshotAsync());
        Assert.Empty(await RecoveriesAsync(bench, account));
        Assert.Empty(await bench.NoticesOfAsync(account));
    }

    /// <summary>
    /// The console's page: the check first, then the form; 401 without the console's cookie; without the check page's pair,
    /// 500 and a Warning naming the setting.
    /// </summary>
    [Fact]
    public async Task TheConsolesPageOpensTheCheckPageAndNeedsItsPair()
    {
        await using (var bench = await StartAsync(14))
        {
            var (console, _) = await OperatorAsync(bench);
            var page = await console.GetAsync(ConsolePath);
            Assert.Equal(HttpStatusCode.OK, page.Status);
            var check = $"/check?client_id=saasbtp-console&return_uri={Uri.EscapeDataString(TestAuthenticator.Origin + ConsolePath)}";
            Assert.Contains($"href=\"{check}\"", WebUtility.HtmlDecode(page.Body), StringComparison.Ordinal);
            Assert.Single(Scripts().Matches(page.Body));
            Assert.Contains($"href=\"{ConsolePath}\"", (await console.GetAsync("/console")).Body, StringComparison.Ordinal);

            (await console.GetAsync(ConsolePath, withCookies: false)).AssertRefused();
            (await console.PostAsync(ConsolePath, "{}", withCookies: false)).AssertRefused();

            using var returned = await bench.Person.Client.PostAsync(
                new Uri("/check", UriKind.Relative),
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = "saasbtp-console", ["return_uri"] = TestAuthenticator.Origin + ConsolePath, ["cf-turnstile-response"] = "a token",
                }),
                Token);
            Assert.Equal(TestAuthenticator.Origin + ConsolePath + "#token=a%20token", returned.Headers.Location!.OriginalString);
        }

        await using var unset = await Bench.StartAsync(database, day: 15);
        var (browser, _) = await OperatorAsync(unset);
        var answer = await browser.GetAsync(ConsolePath);
        Assert.Equal((HttpStatusCode.InternalServerError, ""), (answer.Status, answer.Body));
        Assert.Contains(
            unset.Person.Host.Logs.Entries,
            entry => entry.Texts.Any(text => text.Contains("CheckPage:ReturnUris", StringComparison.Ordinal)));
    }

    /// <summary>
    /// The requester's page: a form, no script and no cookie; a wrong code is counted and answered as at sign-in, the tenth
    /// locks the contact; a page of neither form nor size is refused.
    /// </summary>
    [Fact]
    public async Task TheRequestersPageAnswersCodesAsTheSignInDoes()
    {
        await using var bench = await StartAsync(16);
        var (console, _) = await OperatorAsync(bench);
        var p2 = Phone();
        Assert.Equal(HttpStatusCode.Accepted, (await RecordAsync(console, Phone(), p2)).Status);
        var code = bench.LastCodeTo(p2);
        var opened = await OpenAsync(bench.Person.Client);

        Assert.Equal(HttpStatusCode.OK, opened.Status);
        Assert.Contains("<form method=\"post\" action=\"/assisted\">", opened.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", opened.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Cache-Control: no-store", opened.Snapshot, StringComparison.Ordinal);
        Assert.DoesNotContain("Set-Cookie", opened.Snapshot, StringComparison.Ordinal);
        Assert.Contains(
            "Content-Security-Policy: default-src 'none'; script-src 'self'; connect-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'; style-src 'self'; img-src 'self'; font-src 'self'",
            opened.Snapshot, StringComparison.Ordinal);
        foreach (var (contact, entered) in new[] { ("not a contact", code), (p2, "12"), (p2, Other(code)) })
        {
            Assert.Contains(
                "Le code est incorrect. Saisissez-le à nouveau.",
                (await AssistedRequests.ConfirmAsync(bench.Person.Client, contact, entered)).Text, StringComparison.Ordinal);
        }

        Assert.Equal(["false|1"], await RecoveryEndings.CodeStateAsync(bench, p2));
        var echoed = await AssistedRequests.ConfirmAsync(bench.Person.Client, "\"><b id=x>", Other(code));
        Assert.DoesNotContain("<b id=x>", echoed.Body, StringComparison.Ordinal);
        Assert.Contains("\"><b id=x>", echoed.Text, StringComparison.Ordinal);
        for (var wrong = 2; wrong <= 10; wrong++)
            await AssistedRequests.ConfirmAsync(bench.Person.Client, p2, Other(code));
        var locked = await AssistedRequests.ConfirmAsync(bench.Person.Client, p2, code);
        Assert.Contains("Trop de codes incorrects. Réessayez après le ", locked.Text, StringComparison.Ordinal);

        using var json = await bench.Person.Client.PostAsync(new Uri(Page, UriKind.Relative), JsonContent.Create(new { contact = p2, code }), Token);
        Assert.Equal(HttpStatusCode.BadRequest, json.StatusCode);
        foreach (var body in new[] { string.Concat(Enumerable.Repeat("a&", 2000)), "contact=" + new string('a', 4096) })
        {
            using var form = new StringContent(body, System.Text.Encoding.UTF8, "application/x-www-form-urlencoded");
            using var refused = await bench.Person.Client.PostAsync(new Uri(Page, UriKind.Relative), form, Token);
            Assert.Equal((HttpStatusCode.BadRequest, ""), (refused.StatusCode, await refused.Content.ReadAsStringAsync(Token)));
        }

        Assert.DoesNotContain(bench.Person.Host.Logs.Entries, entry => entry.Texts.Any(text => text.Contains(code, StringComparison.Ordinal) || text.Contains(p2, StringComparison.Ordinal)));
    }

    /// <summary>ADR-ARCH-076: the page's codes count for the client address; above 100 wrong codes none is verified, the answer a lock's.</summary>
    [Fact]
    public async Task ADR_ARCH_076_TheRequestersCodesCountForTheClientAddress()
    {
        await using var bench = await StartAsync(17);
        var (p1, p2) = (Phone(), Phone());
        var account = await bench.SeedAsync(p1);
        for (var contact = 0; contact < 10; contact++)
        {
            var email = Email();
            for (var wrong = 0; wrong < 10; wrong++)
                await AssistedRequests.ConfirmAsync(bench.Person.Client, email, "00000000");
        }

        var (console, _) = await OperatorAsync(bench);
        Assert.Equal(HttpStatusCode.Accepted, (await RecordAsync(console, p1, p2)).Status);

        Assert.Contains("Trop de codes incorrects.", (await ConfirmAsync(bench, p2)).Text, StringComparison.Ordinal);
        Assert.Equal(["false|0"], await RecoveryEndings.CodeStateAsync(bench, p2));
        Assert.Empty(await OutcomesAsync(bench, account));
    }

    /// <summary>
    /// A session that begins while the request waits for the account's row is ended by it. <see cref="SignInPagesTests"/>
    /// races a sign-in itself.
    /// </summary>
    [Fact]
    public async Task BP002_AC_52_ASessionBegunWhileTheRequestWaitsIsEndedToo()
    {
        const string Application = "assisted-sign-in";
        await using var bench = await StartAsync(18, Application);
        var (p1, p2) = (Phone(), Phone());
        var account = await bench.SeedAsync(p1);
        var (console, _) = await OperatorAsync(bench);
        Assert.Equal(HttpStatusCode.Accepted, (await RecordAsync(console, p1, p2)).Status);

        Task<PageText> confirming;
        var authorization = Guid.CreateVersion7();
        await using (var signingIn = await bench.Person.HoldAsync("select id from identity.accounts where id = @id for share", ("id", account)))
        {
            confirming = ConfirmAsync(bench, p2);
            await bench.Person.WaitingAsync(Application, 1);
            await bench.ExecuteAsync(
                """
                insert into identity.authorizations (id, application_id, concurrency_token, creation_date, properties, scopes, status, subject, type)
                select @id, a.id, gen_random_uuid()::text, @now, null, '[]', 'valid', @subject, 'ad-hoc' from identity.applications a limit 1
                """,
                ("id", authorization), ("now", bench.Clock.Now.UtcDateTime), ("subject", account.ToString("D")));
        }

        Assert.Contains(Recorded, (await confirming).Text, StringComparison.Ordinal);
        Assert.Equal("revoked", await bench.Person.SessionStatusAsync(authorization));
    }

    [GeneratedRegex("/stop#(?<secret>[A-Za-z0-9_-]{22})(?![A-Za-z0-9_-])")]
    private static partial Regex Link();

    [GeneratedRegex(@"(?<!\d)\d{8}(?!\d)")]
    private static partial Regex Digits();

    [GeneratedRegex("<script")]
    private static partial Regex Scripts();

    private static string Other(string code) => (code[0] == '0' ? '1' : '0') + code[1..];

    /// <summary>While <see cref="Broken"/>, no answer of the host can be written, as when its client is gone.</summary>
    private sealed class BrokenConnection : IStartupFilter
    {
        private int _refused;

        public bool Broken { get; set; }

        /// <summary>How many writes failed.</summary>
        public int Refused => _refused;

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, following) =>
            {
                if (Broken)
                    context.Response.Body = new BrokenStream(() => Interlocked.Increment(ref _refused));
                await following(context);
            });
            next(app);
        };
    }

    private sealed class BrokenStream(Action refused) : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            refused();
            throw new IOException("The connection is gone.");
        }
    }

    private Task<Bench> StartAsync(int day, string? application = null) =>
        Bench.StartAsync(database, day, application: application, configure: Configure);

    private Task<(ConsoleBrowser Browser, Guid Operator)> OperatorAsync(Bench bench) =>
        AssistedRequests.OperatorAsync(bench.Person.Client, bench.Person.Host.Services, database.Migrated.Database.SuperuserConnectionString);

    /// <summary>The whole request: recorded by a new operator, then confirmed by the requester.</summary>
    private async Task RequestAsync(Bench bench, string former, string added)
    {
        var (console, _) = await OperatorAsync(bench);
        Assert.Equal(HttpStatusCode.Accepted, (await RecordAsync(console, former, added)).Status);
        Assert.Contains(Recorded, (await ConfirmAsync(bench, added)).Text, StringComparison.Ordinal);
    }

    /// <summary>The last code sent to <paramref name="added"/>, entered on the requester's page.</summary>
    private static Task<PageText> ConfirmAsync(Bench bench, string added) =>
        AssistedRequests.ConfirmAsync(bench.Person.Client, added, bench.LastCodeTo(added));

    private static Task<List<string>> RecoveriesAsync(Bench bench, Guid account) =>
        bench.ReadAsync(
            """
            select r.kind || '|' || r.removes_factor::text || '|' || r.added_contact_value || '|' || coalesce(r.requester_session_id::text, '-') || '|'
                || coalesce(r.requester_contact_normalized_value, '-') || '|' || to_char(r.requested_at at time zone 'utc', 'YYYY-MM-DD"T"HH24:MI:SS.US') || '0+00:00|'
                || to_char(r.due_at at time zone 'utc', 'YYYY-MM-DD"T"HH24:MI:SS.US') || '0+00:00|' || coalesce(r.outcome, 'pending') || '|'
                || (select string_agg(m.value, ',' order by m.value) from identity.recovery_removals m where m.recovery_id = r.id)
            from identity.recoveries r where r.account_id = @id order by r.requested_at
            """,
            ("id", account));

    private static Task<List<string>> OutcomesAsync(Bench bench, Guid account) =>
        bench.ReadAsync("select coalesce(outcome, 'pending') from identity.recoveries where account_id = @id order by requested_at", ("id", account));

    /// <summary>The assisted recovery records whose new contact is <paramref name="added"/>.</summary>
    private static Task<List<string>> RecordsAsync(Bench bench, string added) =>
        bench.ReadAsync(
            """
            select requester_name || '|' || new_contact_value || '|' || operator_id || '|' || to_char(recorded_at at time zone 'utc', 'YYYY-MM-DD"T"HH24:MI:SS.US') || '0+00:00|'
                || entry || '|' || (select string_agg(c ->> 'value', ',' order by c ->> 'value') from jsonb_array_elements(replaces -> 'contacts') c) || '|' || (replaces ->> 'factor')
            from identity.assisted_recovery_records where new_contact_normalized_value = @v
            """,
            ("v", Normalized(added)));

    /// <summary>The console's requests whose new contact is <paramref name="added"/>.</summary>
    private static Task<List<string>> RequestsAsync(Bench bench, string added) =>
        bench.ReadAsync(
            """
            select requester_name || '|' || former_contact_value || '|' || new_contact_value || '|' || operator_id || '|'
                || to_char(requested_at at time zone 'utc', 'YYYY-MM-DD"T"HH24:MI:SS.US') || '0+00:00'
            from identity.assisted_requests where new_contact_normalized_value = @v order by requested_at
            """,
            ("v", Normalized(added)));

    private static IEnumerable<string> Texts(Bench bench, string contact) =>
        contact.Contains('@', StringComparison.Ordinal)
            ? bench.Stub.Emails.Where(email => email.To.Contains(contact)).Select(email => email.Text!)
            : bench.Stub.Sms.Where(sms => sms.To == contact).Select(sms => sms.Body!);

    /// <summary>The secret of the stop link sent to <paramref name="contact"/>, once it is sent.</summary>
    private static async Task<string> SecretAsync(Bench bench, string contact)
    {
        await Bench.UntilAsync(() => Texts(bench, contact).Any(text => Link().IsMatch(text)));
        return Link().Match(Texts(bench, contact).Last(text => Link().IsMatch(text))).Groups["secret"].Value;
    }

    private static async Task<string> StopPostAsync(Bench bench, string path, object body)
    {
        using var answer = await bench.Person.Client.PostAsync(new Uri(path, UriKind.Relative), JsonContent.Create(body), Token);
        return JsonNode.Parse(await answer.Content.ReadAsStringAsync(Token))!["outcome"]!.GetValue<string>();
    }

    /// <summary>A correct code for <paramref name="contact"/> finds no recovery that suspends it any more.</summary>
    private static async Task AssertStopFindsNothingAsync(Bench bench, string contact)
    {
        var code = await RecoveryEndings.CodeAsync(bench, contact);
        var answer = await RecoveryEndings.StopAsync(bench, contact, code);
        Assert.Equal(HttpStatusCode.Conflict, answer.Status);
        Assert.Equal("There is no recovery to stop.", JsonNode.Parse(answer.Body)!["title"]!.GetValue<string>());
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
}
