using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The creation flow on the sign-in pages (#319; ADR-ARCH-059 decision 4, ADR-ARCH-073; contract.md §3.1 "The
/// creation flow", §7, §8; BP002-AC-01 to BP002-AC-03): right after a creation, before the redirect, the second
/// contact offered, the phone-only notice, BP002-R6's warning, the second contact's code requested through #276's
/// handler and the contact added, or « Plus tard »; each step bound to the account just created, and closed by the
/// redirect.
/// </summary>
public sealed partial class SignInPagesTests
{
    private const string Offered = "Ajoutez un second contact : il vous permettra de récupérer votre compte si vous perdez le premier.";

    private const string PhoneOnlyStart = "Votre compte n'a qu'un numéro de téléphone.";

    private const string AddingContact = "N'ajoutez qu'un contact que vous seul contrôlez : quiconque le contrôle pourra se connecter à votre compte. N'ajoutez jamais le numéro d'un proche ou d'un collègue.";

    private const string HeldByAnother = "Ce contact appartient déjà à un autre compte : il n'a pas été ajouté.";

    [Fact]
    public async Task BP002_AC_01_AfterACreationWithAPhoneNumberThePagesOfferASecondContactWithThePhoneOnlyNoticeAndLaterRedirects()
    {
        await using var run = await RunAsync(day: 4);
        var phone = NewPhone();
        var offer = await CreateAsync(run, phone);

        Assert.Contains(Offered, offer.Text, StringComparison.Ordinal);
        Assert.Contains(PhoneOnlyStart, offer.Text, StringComparison.Ordinal);
        Assert.Contains(">Ajouter</button>", offer.Body, StringComparison.Ordinal);
        Assert.Contains(">Plus tard</button>", offer.Body, StringComparison.Ordinal);
        Assert.Null(offer.Location);

        var sub = await run.ExchangeAsync(Run.AssertRedirect(await run.Browser.PostAsync(offer.Fields("later"))));
        Assert.Equal(
            [$"{sub}|phone|{phone}|{phone}|true"],
            await run.ReadAsync($"select account_id::text || '|' || kind || '|' || value || '|' || normalized_value || '|' || (confirmed_at is not null)::text from identity.contacts where account_id = '{sub}'"));
    }

    [Fact]
    public async Task BP002_AC_02_AfterACreationWithAnAddressThePagesOfferASecondContactWithoutThePhoneOnlyNotice()
    {
        await using var run = await RunAsync(day: 5);
        var entered = $"Awa.Kone.{Guid.NewGuid():N}@Exemple.ci";
        var offer = await CreateAsync(run, "  " + entered + " ");

        Assert.Contains(Offered, offer.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(PhoneOnlyStart, offer.Text, StringComparison.Ordinal);

        var sub = await run.ExchangeAsync(Run.AssertRedirect(await run.Browser.PostAsync(offer.Fields("later"))));
        Assert.Equal(
            [$"{sub}|email|{entered}|{entered.ToUpperInvariant()}|true"],
            await run.ReadAsync($"select account_id::text || '|' || kind || '|' || value || '|' || normalized_value || '|' || (confirmed_at is not null)::text from identity.contacts where account_id = '{sub}'"));
    }

    [Fact]
    public async Task BP002_AC_03_AddingTheSecondContactShowsTheWarningThenLeavesBothContactsConfirmedNotifiesTheFirstAndRedirects()
    {
        await using var run = await RunAsync(day: 28);
        var (phone, email) = (NewPhone(), Run.NewEmail());
        var offer = await CreateAsync(run, phone);

        var second = await run.Browser.PostAsync(offer.Fields("add"));
        Assert.Contains(AddingContact, second.Text, StringComparison.Ordinal);
        Assert.Contains("data-action=\"new_contact_code\"", second.Body, StringComparison.Ordinal);
        var codePage = await RequestSecondAsync(run, second, email);
        var sms = run.Stub.Sms.Count;

        var location = Run.AssertRedirect(await run.Browser.PostAsync(codePage.Page.Fields("second-verify", ("code", codePage.Code))));

        var sub = await run.ExchangeAsync(location);
        Assert.Equal(
            [$"email|{email.ToUpperInvariant()}|true", $"phone|{phone}|true"],
            await run.ReadAsync($"select kind || '|' || normalized_value || '|' || (confirmed_at is not null)::text from identity.contacts where account_id = '{sub}' order by kind"));
        var notice = Assert.Single(run.Stub.Sms.Skip(sms));
        Assert.Contains("a été ajouté à votre compte", notice.Body, StringComparison.Ordinal);
    }

    /// <summary>
    /// The second contact's wrong, expired and locked codes, and a contact another account holds, are answered as
    /// contract.md §3.2's addition answers them: §7's texts, a lock with its <c>Retry-After</c>; after its correct
    /// code, a contact another account holds changes neither account and its code is not used.
    /// </summary>
    [Fact]
    public async Task TheSecondContactsCodeIsAnsweredAsTheSignedInAdditionAnswersIt()
    {
        await using var run = await RunAsync(day: 29);
        var phone = NewPhone();
        var offer = await CreateAsync(run, phone);
        var second = await run.Browser.PostAsync(offer.Fields("add"));

        // Wrong, then expired.
        var (e1, e2, held) = (Run.NewEmail(), Run.NewEmail(), Run.NewEmail());
        var first = await RequestSecondAsync(run, second, e1);
        var wrong = await run.Browser.PostAsync(first.Page.Fields("second-verify", ("code", Other(first.Code))));
        Assert.Equal(HttpStatusCode.OK, wrong.Status);
        Assert.Contains(WrongCode, wrong.Text, StringComparison.Ordinal);
        Assert.Contains("name=\"code\"", wrong.Body, StringComparison.Ordinal);
        run.Clock.Advance(TimeSpan.FromMinutes(11));
        var expired = await run.Browser.PostAsync(first.Page.Fields("second-verify", ("code", first.Code)));
        Assert.Contains(ExpiredCode, expired.Text, StringComparison.Ordinal);

        // Locked, with Retry-After.
        var lockedCode = await RequestSecondAsync(run, expired, e2);
        Page locked = lockedCode.Page;
        for (var attempt = 0; attempt < 10 && !locked.Text.Contains("Trop de codes incorrects.", StringComparison.Ordinal); attempt++)
            locked = await run.Browser.PostAsync(lockedCode.Page.Fields("second-verify", ("code", Other(lockedCode.Code))));
        Assert.Contains("Trop de codes incorrects. Réessayez après le ", locked.Text, StringComparison.Ordinal);
        Assert.Equal("900", locked.Header("Retry-After"));
        run.Clock.Advance(TimeSpan.FromMinutes(5));
        var stillLocked = await run.Browser.PostAsync(lockedCode.Page.Fields("second-verify", ("code", lockedCode.Code)));
        Assert.Contains("Trop de codes incorrects. Réessayez après le ", stillLocked.Text, StringComparison.Ordinal);
        Assert.Equal("600", stillLocked.Header("Retry-After"));

        // Held by another account, after its correct code.
        var other = await run.SeedAsync(held);
        var heldCode = await RequestSecondAsync(run, expired, held);
        var refused = await run.Browser.PostAsync(heldCode.Page.Fields("second-verify", ("code", heldCode.Code)));
        Assert.Equal(HttpStatusCode.OK, refused.Status);
        Assert.Contains(HeldByAnother, refused.Text, StringComparison.Ordinal);
        Assert.Equal([other.ToString()], await run.ReadAsync($"select account_id::text from identity.contacts where normalized_value = '{held.ToUpperInvariant()}'"));
        Assert.Equal(["false|0"], await run.ChallengeAsync(held));
        Assert.Equal(1, await run.CountAsync($"select count(*) from identity.contacts c join identity.contacts p on p.account_id = c.account_id where p.normalized_value = '{phone}'"));
    }

    /// <summary>
    /// An addition committed whose redirect then failed (the authorization request answers 500, the creation
    /// authorization still open): the contact is the account's, so a code request for it is refused as a failed
    /// check, whatever its token, with no code, no challenge, no count and no permit; the same addition step sent
    /// again ends the flow with the authorization code, without a second addition or notice.
    /// </summary>
    [Fact]
    public async Task AfterAnAdditionWhoseRedirectFailedTheContactIsNotAskedForAgainAndTheSameStepRedirects()
    {
        var failure = new FailOnce();
        await using var run = await RunAsync(day: 29, failure: failure);
        var (phone, email) = (NewPhone(), Run.NewEmail());
        var offer = await CreateAsync(run, phone);
        var second = await run.Browser.PostAsync(offer.Fields("add"));
        var codePage = await RequestSecondAsync(run, second, email);
        var verify = codePage.Page.Fields("second-verify", ("code", codePage.Code));
        var sms = run.Stub.Sms.Count;

        failure.Armed = true;
        var failed = await run.Browser.PostAsync(verify);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.Status);
        Assert.Equal(1, await run.CountAsync($"select count(*) from identity.contacts where normalized_value = '{email.ToUpperInvariant()}'"));

        var challenge = await run.ChallengeAsync(email);
        var (counts, emails) = (await DailyCountAsync(run), run.Stub.Emails.Count);
        foreach (var token in new[] { "x", NewContactToken() })
        {
            var refused = await run.Browser.PostAsync(second.Fields("second-request", ("contact", email), ("cf-turnstile-response", token)));
            Assert.Contains(CheckFailed, refused.Text, StringComparison.Ordinal);
        }

        Assert.Equal((counts, emails), (await DailyCountAsync(run), run.Stub.Emails.Count));
        Assert.Equal(challenge, await run.ChallengeAsync(email));

        var sub = await run.ExchangeAsync(Run.AssertRedirect(await run.Browser.PostAsync(verify)));
        Assert.Equal(
            [$"email|{email.ToUpperInvariant()}|true", $"phone|{phone}|true"],
            await run.ReadAsync($"select kind || '|' || normalized_value || '|' || (confirmed_at is not null)::text from identity.contacts where account_id = '{sub}' order by kind"));
        Assert.Single(run.Stub.Sms.Skip(sms), message => message.Body!.Contains("a été ajouté à votre compte", StringComparison.Ordinal));
        Assert.Equal(1, await run.CountAsync($"select count(*) from identity.tokens t join identity.authorizations a on a.id = t.authorization_id where a.subject = '{sub}' and t.type = '{CodeType}'"));

        // P1's code and the second contact's took two permits; nothing after them took one.
        await AssertPermitsLeftAsync(run, 98);
    }

    /// <summary>
    /// A step after a creation altered, removed, repeated or taken from another authorization request reaches no
    /// handler: "no longer valid", no challenge, no code, no count, no contact.
    /// </summary>
    [Fact]
    public async Task AnAlteredOrForeignCreatedValueReachesNoHandler()
    {
        await using var run = await RunAsync(day: 30);
        var offer = await CreateAsync(run, NewPhone());
        var second = await run.Browser.PostAsync(offer.Fields("add"));
        var created = second.Hidden.Single(field => field.Key == "created").Value;
        var otherBrowser = new PagesBrowser(run.Client);
        var otherOffer = await CreateAsync(run, NewPhone(), otherBrowser);
        var foreign = otherOffer.Hidden.Single(field => field.Key == "created").Value;
        var target = Run.NewEmail();
        var counts = await DailyCountAsync(run);
        var emails = run.Stub.Emails.Count;

        var attempts = new List<IEnumerable<KeyValuePair<string, string>>>
        {
            second.With("created", Flip(created)).Fields("second-request", ("contact", target), ("cf-turnstile-response", NewContactToken())),
            second.Without("created").Fields("second-request", ("contact", target), ("cf-turnstile-response", NewContactToken())),
            second.With("created", foreign).Fields("second-request", ("contact", target), ("cf-turnstile-response", NewContactToken())),
            second.Fields("second-request", ("contact", target), ("cf-turnstile-response", NewContactToken())).Append(KeyValuePair.Create("created", created)),
            second.With("state", "another-state").Fields("second-request", ("contact", target), ("cf-turnstile-response", NewContactToken())),
            second.With("created", Flip(created)).Fields("later"),
        };
        foreach (var attempt in attempts)
        {
            var refused = await run.Browser.PostAsync(attempt);
            Assert.Equal(HttpStatusCode.OK, refused.Status);
            Assert.Contains(NoLongerValid, refused.Text, StringComparison.Ordinal);
        }

        Assert.Equal(emails, run.Stub.Emails.Count);
        Assert.Equal(counts, await DailyCountAsync(run));
        Assert.Empty(await run.ChallengeAsync(target));
        Assert.Equal(0, await run.AccountsHoldingAsync(target));
    }

    /// <summary>
    /// The redirect closes the creation flow (ADR-ARCH-073): after « Plus tard », or after an addition and its
    /// redirect, the second contact's code request and its addition replayed with the same values answer "no
    /// longer valid", reaching no handler, and « Plus tard » replayed issues no second authorization code.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AfterTheRedirectTheStepsOfTheCreationFlowAreClosed(bool added)
    {
        await using var run = await RunAsync(day: added ? 31 : 30);
        var phone = NewPhone();
        var offer = await CreateAsync(run, phone);
        var second = await run.Browser.PostAsync(offer.Fields("add"));
        var codePage = await RequestSecondAsync(run, second, Run.NewEmail());
        var location = added
            ? Run.AssertRedirect(await run.Browser.PostAsync(codePage.Page.Fields("second-verify", ("code", codePage.Code))))
            : Run.AssertRedirect(await run.Browser.PostAsync(offer.Fields("later")));
        var sub = await run.ExchangeAsync(location);
        var contacts = await run.CountAsync($"select count(*) from identity.contacts where account_id = '{sub}'");
        var late = Run.NewEmail();
        var counts = await DailyCountAsync(run);
        var emails = run.Stub.Emails.Count;
        var codes = await run.CountAsync($"select count(*) from identity.tokens t join identity.authorizations a on a.id = t.authorization_id where a.subject = '{sub}' and t.type = '{CodeType}'");

        foreach (var replay in new[]
                 {
                     second.Fields("second-request", ("contact", late), ("cf-turnstile-response", NewContactToken())),
                     codePage.Page.Fields("second-verify", ("code", codePage.Code)),
                     offer.Fields("later"),
                     offer.Fields("add"),
                 })
        {
            var refused = await run.Browser.PostAsync(replay);
            Assert.Equal(HttpStatusCode.OK, refused.Status);
            Assert.Contains(NoLongerValid, refused.Text, StringComparison.Ordinal);
        }

        Assert.Equal(emails, run.Stub.Emails.Count);
        Assert.Equal(counts, await DailyCountAsync(run));
        Assert.Empty(await run.ChallengeAsync(late));
        Assert.Equal(contacts, await run.CountAsync($"select count(*) from identity.contacts where account_id = '{sub}'"));
        Assert.Equal(codes, await run.CountAsync($"select count(*) from identity.tokens t join identity.authorizations a on a.id = t.authorization_id where a.subject = '{sub}' and t.type = '{CodeType}'"));
        Assert.Equal(1, codes);

        // P1's code and the second contact's took two permits; the replays took none.
        await AssertPermitsLeftAsync(run, 98);
    }

    /// <summary>
    /// An addition and « Plus tard » posted at once, and a code request and « Plus tard » posted at once: whichever
    /// takes the creation authorization first decides. Either the step is committed whole before the redirect, or it
    /// writes and counts nothing; one authorization code, no deadlock.
    /// </summary>
    [Fact]
    public async Task AStepRacingTheRedirectIsCommittedWholeBeforeItOrNotAtAll()
    {
        await using var run = await RunAsync(day: 28);
        var permits = 0;
        for (var round = 0; round < 3; round++)
        {
            // An addition against « Plus tard ».
            var phone = NewPhone();
            var browser = new PagesBrowser(run.Client);
            var offer = await CreateAsync(run, phone, browser);
            var second = await browser.PostAsync(offer.Fields("add"));
            var email = Run.NewEmail();
            var codePage = await RequestSecondAsync(run, second, email, browser);
            permits += 2;
            var answers = await Task.WhenAll(
                browser.PostAsync(codePage.Page.Fields("second-verify", ("code", codePage.Code))),
                browser.PostAsync(offer.Fields("later")));
            Assert.Single(answers, answer => answer.Status == HttpStatusCode.Found);
            Assert.All(answers.Where(answer => answer.Status != HttpStatusCode.Found), answer => Assert.Contains(NoLongerValid, answer.Text, StringComparison.Ordinal));
            var sub = await run.ExchangeAsync(answers.Single(answer => answer.Status == HttpStatusCode.Found).Location!);
            var addedEmail = await run.CountAsync($"select count(*) from identity.contacts where account_id = '{sub}' and normalized_value = '{email.ToUpperInvariant()}'");
            Assert.Equal(addedEmail == 1 ? ["true|0"] : ["false|0"], await run.ChallengeAsync(email));
            Assert.Equal(1, await run.CountAsync($"select count(*) from identity.tokens t join identity.authorizations a on a.id = t.authorization_id where a.subject = '{sub}' and t.type = '{CodeType}'"));

            // A code request against « Plus tard ».
            var other = new PagesBrowser(run.Client);
            var otherOffer = await CreateAsync(run, NewPhone(), other);
            var otherSecond = await other.PostAsync(otherOffer.Fields("add"));
            permits++;
            var target = Run.NewEmail();
            var (counts, emails) = (await DailyCountAsync(run), run.Stub.Emails.Count);
            var racedAnswers = await Task.WhenAll(
                other.PostAsync(otherSecond.Fields("second-request", ("contact", target), ("cf-turnstile-response", NewContactToken()))),
                other.PostAsync(otherOffer.Fields("later")));
            Assert.Equal(HttpStatusCode.Found, racedAnswers[1].Status);
            var sent = racedAnswers[0].Body.Contains("name=\"code\"", StringComparison.Ordinal);
            if (!sent)
                Assert.Contains(NoLongerValid, racedAnswers[0].Text, StringComparison.Ordinal);
            Assert.Equal(sent ? counts + 1 : counts, await DailyCountAsync(run));
            Assert.Equal(sent ? emails + 1 : emails, run.Stub.Emails.Count);
            Assert.Equal(sent ? 1 : 0, (await run.ChallengeAsync(target)).Count);
            permits += sent ? 1 : 0;
            var raced = await run.ExchangeAsync(Run.AssertRedirect(racedAnswers[1]));
            Assert.Equal(1, await run.CountAsync($"select count(*) from identity.contacts where account_id = '{raced}'"));
            Assert.Equal(1, await run.CountAsync($"select count(*) from identity.tokens t join identity.authorizations a on a.id = t.authorization_id where a.subject = '{raced}' and t.type = '{CodeType}'"));
        }

        await AssertPermitsLeftAsync(run, 100 - permits);
    }

    /// <summary>
    /// The steps after a creation are bounded by the creation, not by the flow's own 30 minutes: a creation made
    /// past them goes on, and its steps end 30 minutes after it.
    /// </summary>
    [Fact]
    public async Task TheStepsAfterACreationLastThirtyMinutesFromTheCreationWhateverTheFlowsDeadline()
    {
        await using var run = await RunAsync(day: 29);
        var phone = NewPhone();
        var opened = await run.Browser.OpenAsync();
        run.Clock.Advance(TimeSpan.FromMinutes(29));
        var code = await run.RequestCodeAsync(phone, run.Browser, opened);
        run.Clock.Advance(TimeSpan.FromMinutes(6));
        var question = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));
        var offer = await run.Browser.PostAsync(question.Fields("create", ("creation", "confirm")));
        Assert.Contains(Offered, offer.Text, StringComparison.Ordinal);

        var second = await run.Browser.PostAsync(offer.Fields("add"));
        Assert.Contains(AddingContact, second.Text, StringComparison.Ordinal);
        await RequestSecondAsync(run, second, Run.NewEmail());
        await run.ExchangeAsync(Run.AssertRedirect(await run.Browser.PostAsync(offer.Fields("later"))));

        var lateOffer = await CreateAsync(run, NewPhone(), new PagesBrowser(run.Client));
        var lateSecond = await run.Browser.PostAsync(lateOffer.Fields("add"));
        var (counts, emails, late) = (await DailyCountAsync(run), run.Stub.Emails.Count, Run.NewEmail());
        run.Clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Contains(NoLongerValid, (await run.Browser.PostAsync(lateOffer.Fields("add"))).Text, StringComparison.Ordinal);
        Assert.Contains(
            NoLongerValid,
            (await run.Browser.PostAsync(lateSecond.Fields("second-request", ("contact", late), ("cf-turnstile-response", NewContactToken())))).Text,
            StringComparison.Ordinal);
        Assert.Equal((counts, emails), (await DailyCountAsync(run), run.Stub.Emails.Count));
        Assert.Empty(await run.ChallengeAsync(late));
        Assert.Contains(NoLongerValid, (await run.Browser.PostAsync(lateOffer.Fields("later"))).Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// The session the client receives after a creation is a new authorization, not the creation's, which is
    /// revoked; it carries the contact the account was created with (contract.md §2), the same subject and client.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSessionAfterACreationCarriesTheCreationContactOnAnAuthorizationOtherThanTheCreations(bool added)
    {
        await using var run = await RunAsync(day: 30);
        var phone = NewPhone();
        var offer = await CreateAsync(run, phone);
        var created = await run.ReadAsync(
            $"select a.id::text from identity.authorizations a join identity.contacts c on a.subject = c.account_id::text where c.normalized_value = '{phone}'");
        Page answer;
        if (added)
        {
            var codePage = await RequestSecondAsync(run, await run.Browser.PostAsync(offer.Fields("add")), Run.NewEmail());
            answer = await run.Browser.PostAsync(codePage.Page.Fields("second-verify", ("code", codePage.Code)));
        }
        else
        {
            answer = await run.Browser.PostAsync(offer.Fields("later"));
        }

        var (status, body) = await SignInStandInHost.TokenAsync(run.Client, ExchangeOf(Run.AssertRedirect(answer)));
        Assert.Equal(HttpStatusCode.OK, status);
        var sid = new JsonWebToken(body!.Value.GetProperty("access_token").GetString()).GetClaim("sid").Value;
        Assert.NotEqual(Assert.Single(created), sid);
        Assert.Equal(
            [$"revoked|{phone}", $"valid|{phone}"],
            await run.ReadAsync(
                $"""
                select a.status || '|' || (a.properties::jsonb ->> 'contact') from identity.authorizations a
                where a.id in ('{created[0]}', '{sid}')
                  and a.subject = (select subject from identity.authorizations where id = '{sid}')
                  and a.application_id = (select application_id from identity.authorizations where id = '{sid}')
                order by a.status
                """));
    }

    /// <summary>The token response of a creation has exactly the fields of a sign-in's: nothing tells the client of the creation.</summary>
    [Fact]
    public async Task NoFieldOfTheTokenResponseTellsTheClientOfACreation()
    {
        await using var run = await RunAsync(day: 31);
        var held = Run.NewEmail();
        await run.SeedAsync(held);
        var heldCode = await run.RequestCodeAsync(held);
        var (signInStatus, signIn) = await SignInStandInHost.TokenAsync(
            run.Client, ExchangeOf(Run.AssertRedirect(await run.Browser.PostAsync(heldCode.Page.Fields("verify", ("code", heldCode.Code))))));

        var creator = new PagesBrowser(run.Client);
        var offer = await CreateAsync(run, Run.NewEmail(), creator);
        var (creationStatus, creation) = await SignInStandInHost.TokenAsync(run.Client, ExchangeOf(Run.AssertRedirect(await creator.PostAsync(offer.Fields("later")))));

        Assert.Equal(HttpStatusCode.OK, signInStatus);
        Assert.Equal(HttpStatusCode.OK, creationStatus);
        Assert.Equal(Names(signIn!.Value), Names(creation!.Value));
        Assert.Equal(
            ClaimNames(signIn.Value.GetProperty("access_token").GetString()!),
            ClaimNames(creation.Value.GetProperty("access_token").GetString()!));
        Assert.Equal(signIn.Value.GetProperty("scope").GetString(), creation.Value.GetProperty("scope").GetString());

        static List<string> Names(JsonElement body) => [.. body.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)];

        static List<string> ClaimNames(string token) => [.. new JsonWebToken(token).Claims.Select(claim => claim.Type).Distinct().Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Turnstile and the counts, through the pages (ADR-ARCH-055 decisions 1, 4 and 5): a second contact's code
    /// request with a token missing, refused or reused sends nothing and takes no permit and no count; a passing
    /// one, verified under <c>new_contact_code</c>, takes a per-IP permit and the route's daily count; at the
    /// per-IP limit the page says when to try again, with <c>Retry-After</c>. The account's own contact, entered
    /// as the second, needs no proof: nothing is requested, and the flow ends as for a contact already held.
    /// </summary>
    [Fact]
    public async Task TheSecondContactsCodeRequestIsCheckedAndCountedAsANewContactsCode()
    {
        await using var run = await RunAsync(day: 31);
        var phone = NewPhone();
        var offer = await CreateAsync(run, phone);
        var second = await run.Browser.PostAsync(offer.Fields("add"));
        var page = await run.Browser.OpenAsync();

        // The creation took one permit (P1's code); 96 more and the other creation's below leave two before the limit
        // of 100: one for the passing token, one that shows its reuse took none. So nothing between here and there,
        // the refused tokens and the account's own contact included, may take one.
        for (var request = 0; request < 96; request++)
            Assert.Contains("name=\"code\"", (await run.Browser.PostAsync(page.Fields("request", ("contact", Run.NewEmail()), ("cf-turnstile-response", PassingToken())))).Body, StringComparison.Ordinal);

        var target = Run.NewEmail();
        var (counts, emails) = (await DailyCountAsync(run), run.Stub.Emails.Count);
        var reused = NewContactToken();
        foreach (var token in new[] { "", "fail-new-contact", PassingToken() })
        {
            var refused = await run.Browser.PostAsync(second.Fields("second-request", ("contact", target), ("cf-turnstile-response", token)));
            Assert.Contains(CheckFailed, refused.Text, StringComparison.Ordinal);
            Assert.Equal((token, counts, emails), (token, await DailyCountAsync(run), run.Stub.Emails.Count));
        }

        Assert.Empty(await run.ChallengeAsync(target));

        // The account's own contact: no code, no count, the redirect.
        const string SmsCountSql = "select coalesce(sum(code_count), 0) from identity.daily_code_counts where route = 'sms'";
        var (smsCounts, sms) = (await run.CountAsync(SmsCountSql), run.Stub.Sms.Count);
        var own = await run.Browser.PostAsync(second.Fields("second-request", ("contact", phone), ("cf-turnstile-response", "")));
        Run.AssertRedirect(own);
        Assert.Equal((counts, emails), (await DailyCountAsync(run), run.Stub.Emails.Count));
        Assert.Equal((smsCounts, sms), (await run.CountAsync(SmsCountSql), run.Stub.Sms.Count));
        Assert.Equal(["true|0"], await run.ChallengeAsync(phone));

        // A passing token takes the last permit and the day's count; then the limit answers.
        var other = new PagesBrowser(run.Client);
        var otherSecond = await other.PostAsync((await CreateAsync(run, Run.NewEmail(), other)).Fields("add"));
        (counts, emails) = (await DailyCountAsync(run), run.Stub.Emails.Count);
        var sent = await other.PostAsync(otherSecond.Fields("second-request", ("contact", target), ("cf-turnstile-response", reused)));
        Assert.Contains("name=\"code\"", sent.Body, StringComparison.Ordinal);
        Assert.Equal((counts + 1, emails + 1), (await DailyCountAsync(run), run.Stub.Emails.Count));
        var again = await other.PostAsync(otherSecond.Fields("second-request", ("contact", Run.NewEmail()), ("cf-turnstile-response", reused)));
        Assert.Contains(CheckFailed, again.Text, StringComparison.Ordinal);
        Assert.Equal((counts + 1, emails + 1), (await DailyCountAsync(run), run.Stub.Emails.Count));
        var last = await other.PostAsync(otherSecond.Fields("second-request", ("contact", Run.NewEmail()), ("cf-turnstile-response", NewContactToken())));
        Assert.Contains("name=\"code\"", last.Body, StringComparison.Ordinal);
        (counts, emails) = (counts + 1, emails + 1);
        var limited = await other.PostAsync(otherSecond.Fields("second-request", ("contact", Run.NewEmail()), ("cf-turnstile-response", NewContactToken())));
        Assert.Contains("Trop de demandes de code. Réessayez après le ", limited.Text, StringComparison.Ordinal);
        Assert.NotNull(limited.Header("Retry-After"));
        Assert.Equal((counts + 1, emails + 1), (await DailyCountAsync(run), run.Stub.Emails.Count));
    }

    [Fact]
    public async Task NoLogHoldsTheSecondContactItsCodeItsTokenOrTheCreatedValue()
    {
        await using var run = await RunAsync(day: 28);
        var (phone, email) = (NewPhone(), Run.NewEmail());
        var offer = await CreateAsync(run, phone);
        var second = await run.Browser.PostAsync(offer.Fields("add"));
        var codePage = await RequestSecondAsync(run, second, email);
        var wrongCode = WrongCode8(codePage.Code);
        await run.Browser.PostAsync(codePage.Page.Fields("second-verify", ("code", wrongCode)));
        Run.AssertRedirect(await run.Browser.PostAsync(codePage.Page.Fields("second-verify", ("code", codePage.Code))));

        var secrets = new List<string> { phone, email, email.ToUpperInvariant(), codePage.Code, codePage.Token, wrongCode };
        secrets.AddRange(new[] { offer, second, codePage.Page }.SelectMany(page => page.Forms.SelectMany(form => form)).Where(field => field.Key == "created").Select(field => field.Value).Distinct());
        Assert.Contains(run.Logs.Lines, line => line.Category.StartsWith("OpenIddict.Server", StringComparison.Ordinal) && line.Message.Contains("authorization request", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(run.Logs.Lines.Where(Extraction), line => line.Message.Contains("\"created\":", StringComparison.Ordinal));
        foreach (var secret in secrets)
            Assert.DoesNotContain(run.Logs.Lines, line => line.Message.Contains(secret, StringComparison.Ordinal));
        Assert.DoesNotContain(run.Logs.Lines, line => line.Level >= LogLevel.Error);
    }

    /// <summary>
    /// The second contact's code above the limit on code tries per client address (ADR-ARCH-076): answered as a lock,
    /// with the address's time and <c>Retry-After</c>, the code neither verified nor counted, while its request is
    /// still answered with the code step; the whole page the same, right code or wrong, whether or not another
    /// account holds the contact.
    /// </summary>
    [Fact]
    public async Task AboveTheAddressLimitTheSecondContactsCodeIsAnsweredAsALockAndNotCounted()
    {
        await using var run = await RunAsync(day: 20);
        var offer = await CreateAsync(run, NewPhone());
        var second = await run.Browser.PostAsync(offer.Fields("add"));
        await run.FillCodeTriesAsync();
        var e1 = Run.NewEmail();
        var code = await RequestSecondAsync(run, second, e1);

        var refused = await run.Browser.PostAsync(code.Page.Fields("second-verify", ("code", code.Code)));

        Assert.Equal(HttpStatusCode.OK, refused.Status);
        Assert.Contains("Trop de codes incorrects. Réessayez après le 20/01/2027 à 11:00 GMT.", refused.Text, StringComparison.Ordinal);
        Assert.Equal("3600", refused.Header("Retry-After"));
        Assert.Equal(["false|0"], await run.ChallengeAsync(e1));
        Assert.Equal(0, await run.AccountsHoldingAsync(e1));

        // The whole page is the same once another account holds the contact (contract.md §4): the same step, posted
        // again, with the right code or a wrong one. Only the step's binding to the account just created differs, as
        // it differs between two answers to the same post: it is protected afresh for each answer.
        var again = await run.Browser.PostAsync(code.Page.Fields("second-verify", ("code", code.Code)));
        Assert.NotEqual(refused.Snapshot(), again.Snapshot());
        Assert.Equal(Unbound(refused), Unbound(again));
        await run.SeedAsync(e1);
        Assert.Equal(Unbound(refused), Unbound(await run.Browser.PostAsync(code.Page.Fields("second-verify", ("code", code.Code)))));
        Assert.Equal(Unbound(refused), Unbound(await run.Browser.PostAsync(code.Page.Fields("second-verify", ("code", Other(code.Code))))));
        Assert.Equal(["false|0"], await run.ChallengeAsync(e1));

        static string Unbound(Page page) => CreatedBinding().Replace(page.Snapshot(), "name=\"created\" value=\"\"");
    }

    [GeneratedRegex("name=\"created\" value=\"[^\"]*\"", RegexOptions.CultureInvariant)]
    private static partial Regex CreatedBinding();

    /// <summary>A creation on the pages with <paramref name="contact"/>: the code, the question, its confirmation; the offer.</summary>
    private static async Task<Page> CreateAsync(Run run, string contact, PagesBrowser? browser = null)
    {
        browser ??= run.Browser;
        var code = await run.RequestCodeAsync(contact, browser);
        var question = await browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));
        Assert.Contains(CreationQuestionStart, question.Text, StringComparison.Ordinal);
        var offer = await browser.PostAsync(question.Fields("create", ("creation", "confirm")));
        Assert.Equal(HttpStatusCode.OK, offer.Status);
        Assert.Contains(Offered, offer.Text, StringComparison.Ordinal);
        return offer;
    }

    /// <summary>The second contact's code requested from <paramref name="from"/>, read from the stub.</summary>
    private static async Task<RequestedCode> RequestSecondAsync(Run run, Page from, string contact, PagesBrowser? browser = null)
    {
        browser ??= run.Browser;
        var (emails, sms) = (run.Stub.Emails.Count, run.Stub.Sms.Count);
        var token = NewContactToken();
        var codeStep = await browser.PostAsync(from.Fields("second-request", ("contact", contact), ("cf-turnstile-response", token)));
        Assert.Equal(HttpStatusCode.OK, codeStep.Status);
        Assert.Contains("name=\"code\"", codeStep.Body, StringComparison.Ordinal);
        var text = run.Stub.Emails.Count > emails ? run.Stub.Emails[^1].Text : run.Stub.Sms[sms].Body;
        return new RequestedCode(codeStep, CodeText.Match(text ?? "").Groups["code"].Value, token);
    }

    /// <summary>The day's count of the e-mail route, the second contacts' in these tests (ADR-ARCH-055 decision 5).</summary>
    private static Task<int> DailyCountAsync(Run run) =>
        run.CountAsync("select coalesce(sum(code_count), 0) from identity.daily_code_counts where route = 'email'");

    /// <summary>
    /// The per-IP permits left to the run's client address (ADR-ARCH-055 decision 4): exactly
    /// <paramref name="left"/> sign-in code requests are answered with a code, and the next one is refused.
    /// </summary>
    private static async Task AssertPermitsLeftAsync(Run run, int left)
    {
        var browser = new PagesBrowser(run.Client);
        var page = await browser.OpenAsync();
        for (var request = 0; request < left; request++)
            Assert.Contains("name=\"code\"", (await browser.PostAsync(page.Fields("request", ("contact", Run.NewEmail()), ("cf-turnstile-response", PassingToken())))).Body, StringComparison.Ordinal);
        var refused = await browser.PostAsync(page.Fields("request", ("contact", Run.NewEmail()), ("cf-turnstile-response", PassingToken())));
        Assert.Contains("Trop de demandes de code. Réessayez après le ", refused.Text, StringComparison.Ordinal);
    }

    private static Dictionary<string, string> ExchangeOf(Uri location) => new()
    {
        ["grant_type"] = "authorization_code",
        ["client_id"] = SignInStandInHost.ClientId,
        ["redirect_uri"] = HostSettings.FieldRedirectUri,
        ["code"] = QueryHelpers.ParseQuery(location.Query)["code"].ToString(),
        ["code_verifier"] = Verifier,
    };

    private static string NewContactToken() => $"passnew-{Guid.NewGuid():N}";

    /// <summary>The type OpenIddict stores an authorization code's entry with.</summary>
    private const string CodeType = OpenIddictConstants.TokenTypeIdentifiers.Private.AuthorizationCode;
}
