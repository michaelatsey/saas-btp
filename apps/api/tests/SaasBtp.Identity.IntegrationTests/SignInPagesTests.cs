using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The sign-in pages through the identity host's real pipeline, in process, in Development, on a migrated
/// database (#318; ADR-ARCH-059 decisions 4, 7 and 14; contract.md §3.1, §4, §6, §7): from the field
/// client's authorization request to the redirect with its authorization code. Only the boundaries are
/// replaced, through public seams: the clock, Siteverify's HTTP client (a token beginning <c>pass</c>
/// passes), the providers (<see cref="ProviderStub"/>) and the peer's address. A test walks the pages as a
/// browser does: the GET, then each form posted with the hidden fields the page returned.
/// </summary>
public sealed partial class SignInPagesTests(SignInPagesTests.Database database) : IClassFixture<SignInPagesTests.Database>
{
    private const string Hostname = "id.example.test";

    private const string SiteKey = "0x4AAAAAAAtestsitekey";

    private const string Verifier = "a-fixed-pkce-verifier-of-forty-three-characters-or-more-0123456789";

    private const string State = "the-clients-state";

    private const string NoLongerValid = "Cette demande de connexion n'est plus valable. Recommencez depuis l'application.";

    private const string WrongCode = "Le code est incorrect. Saisissez-le à nouveau.";

    private const string ExpiredCode = "Le code a expiré. Demandez-en un nouveau.";

    private const string NotUsable = "Ce contact n'est pas utilisable : saisissez un numéro de téléphone mobile ou une adresse e-mail.";

    private const string CheckFailed = "La vérification a échoué. Réessayez.";

    private const string CreationQuestionStart = "Aucun compte ne correspond à ";

    /// <summary>contract.md §7, « Contact suspended ».</summary>
    private const string ContactSuspended =
        "Une récupération de ce compte est en cours, et ce contact est suspendu jusqu'à sa fin. Si vous n'en êtes pas à l'origine, vous pouvez l'arrêter maintenant.";

    /// <summary>contract.md §7, the sign-in pages once the stop at sign-in stopped the recovery.</summary>
    private const string RecoveryStopped = "La récupération est arrêtée. Votre compte n'a pas changé.";

    /// <summary>contract.md §7, the sign-in pages once no recovery is left to stop.</summary>
    private const string NothingToStop = "Il n'y a rien à arrêter.";

    private static readonly Regex CodeText = new(@"votre code est (?<code>\d{8})\.", RegexOptions.CultureInvariant);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task APostedStepIsExtractedAndValidatedByOpenIddictBeforeThePages()
    {
        await using var run = await RunAsync(day: 1);
        var contact = Run.NewEmail();
        var page = await run.Browser.OpenAsync();
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("data-action=\"sign_in_code\"", page.Body, StringComparison.Ordinal);
        Assert.Contains($"data-sitekey=\"{SiteKey}\"", page.Body, StringComparison.Ordinal);

        // A redirect URI, a client, a challenge method and a scope altered on a POST: OpenIddict's own 400, no page.
        foreach (var (name, value) in new[]
                 {
                     ("redirect_uri", "https://elsewhere.example.test/cb"), ("client_id", "unknown"),
                     ("code_challenge_method", "plain"), ("scope", "openid unknown"),
                 })
        {
            var altered = page.With(name, value);
            var refused = await run.Browser.PostAsync(altered.Fields("request", ("contact", contact), ("cf-turnstile-response", PassingToken())));
            Assert.Equal(HttpStatusCode.BadRequest, refused.Status);
            Assert.StartsWith("text/plain", refused.ContentType, StringComparison.Ordinal);
        }

        Assert.Empty(run.Stub.Emails);
    }

    [Fact]
    public async Task BP002_AC_04_ACorrectCodeForAHeldContactRedirectsWithTheCodeWhicheverContactAndHoweverWritten()
    {
        await using var run = await RunAsync(day: 2);
        var email = Run.NewEmail();
        var phone = NewPhone();
        var account = await run.SeedAsync(email, phone);
        var accounts = await run.CountAsync("select count(*) from identity.accounts");

        foreach (var written in new[] { "  " + email.ToUpperInvariant() + " ", $"{phone[..4]} {phone[4..6]} {phone[6..8]} {phone[8..10]} {phone[10..]}" })
        {
            var code = await run.RequestCodeAsync(written);
            if (written.Contains('@', StringComparison.Ordinal))
            {
                // Every page carries the code messages' sentence on the operator, as the e-mail's footer gives it.
                var sentence = Regex.Replace(OperatorSentence().Match(run.Stub.Emails[^1].Text ?? "").Value, @"\s+", " ");
                Assert.StartsWith("L'opérateur ne vous demandera jamais un code : ", sentence, StringComparison.Ordinal);
                Assert.Contains(sentence, code.Page.Text, StringComparison.Ordinal);
            }

            var redirect = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));

            var location = Run.AssertRedirect(redirect);
            Assert.Equal(State, QueryHelpers.ParseQuery(location.Query)["state"].ToString());
            var sub = await run.ExchangeAsync(location);
            Assert.Equal(account.ToString(), sub);
            run.Clock.Advance(TimeSpan.FromMinutes(2));
        }

        Assert.Equal(accounts, await run.CountAsync("select count(*) from identity.accounts"));
    }

    [Fact]
    public async Task BP002_AC_05_ACorrectCodeForAFreeContactAsksAndCreatesNothingAndDecliningCreatesNothing()
    {
        await using var run = await RunAsync(day: 3);
        var email = Run.NewEmail();
        var code = await run.RequestCodeAsync(email);

        var question = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));

        Assert.Equal(HttpStatusCode.OK, question.Status);
        Assert.Contains(CreationQuestionStart, question.Text, StringComparison.Ordinal);
        Assert.Contains("Créer le compte", question.Text, StringComparison.Ordinal);
        Assert.Contains("Ne pas créer", question.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(code.Code, question.Body, StringComparison.Ordinal);
        Assert.Equal(0, await run.AccountsHoldingAsync(email));
        var authorizations = await run.CountAsync("select count(*) from identity.authorizations");

        var declined = await run.Browser.PostAsync(question.Fields("create", ("creation", "decline")));

        Assert.Equal(HttpStatusCode.OK, declined.Status);
        Assert.Contains("Si vous avez déjà un compte avec un autre contact, connectez-vous avec celui-ci.", declined.Text, StringComparison.Ordinal);
        Assert.Equal(0, await run.AccountsHoldingAsync(email));
        Assert.Equal(authorizations, await run.CountAsync("select count(*) from identity.authorizations"));
    }

    /// <summary>
    /// contract.md §3.1, "The creation confirmed, but an account now holds the contact": as the sign-in case,
    /// signed in to that account, no account created, and the code used.
    /// </summary>
    [Fact]
    public async Task ACreationConfirmedAfterAnotherAccountTookTheContactSignsInToThatAccount()
    {
        await using var run = await RunAsync(day: 26);
        var email = Run.NewEmail();
        var code = await run.RequestCodeAsync(email);
        var question = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));
        Assert.Contains(CreationQuestionStart, question.Text, StringComparison.Ordinal);

        var holder = await run.SeedAsync(email);
        var accounts = await run.CountAsync("select count(*) from identity.accounts");
        var confirm = question.Fields("create", ("creation", "confirm"));

        var redirect = await run.Browser.PostAsync(confirm);

        Assert.Equal(holder.ToString(), await run.ExchangeAsync(Run.AssertRedirect(redirect)));
        Assert.Equal(accounts, await run.CountAsync("select count(*) from identity.accounts"));
        Assert.Equal(1, await run.AccountsHoldingAsync(email));
        Assert.Equal(["true|0"], await run.ChallengeAsync(email));
        var authorizations = await run.CountAsync("select count(*) from identity.authorizations");

        var again = await run.Browser.PostAsync(confirm);

        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Null(again.Location);
        Assert.Contains(ExpiredCode, again.Text, StringComparison.Ordinal);
        Assert.Equal(accounts, await run.CountAsync("select count(*) from identity.accounts"));
        Assert.Equal(authorizations, await run.CountAsync("select count(*) from identity.authorizations"));
    }

    [Fact]
    public async Task BP002_AC_14_TheSameCodeEnteredAgainAfterASignInIsRefusedAsExpired()
    {
        await using var run = await RunAsync(day: 6);
        var email = Run.NewEmail();
        await run.SeedAsync(email);
        var code = await run.RequestCodeAsync(email);
        var step = code.Page.Fields("verify", ("code", code.Code));
        Run.AssertRedirect(await run.Browser.PostAsync(step));
        var authorizations = await run.CountAsync("select count(*) from identity.authorizations");

        var again = await run.Browser.PostAsync(step);

        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Contains(ExpiredCode, again.Text, StringComparison.Ordinal);
        Assert.Equal(authorizations, await run.CountAsync("select count(*) from identity.authorizations"));
    }

    [Fact]
    public async Task ALaterCodeEnteredUnderAFlowThatSignedInIsAnsweredReplacedAndStaysUsableOnItsOwnFlow()
    {
        await using var run = await RunAsync(day: 7);
        var email = Run.NewEmail();
        var account = await run.SeedAsync(email);
        var first = await run.RequestCodeAsync(email);
        Run.AssertRedirect(await run.Browser.PostAsync(first.Page.Fields("verify", ("code", first.Code))));
        run.Clock.Advance(TimeSpan.FromMinutes(2));
        var other = new PagesBrowser(run.Client);
        var later = await run.RequestCodeAsync(email, other);
        var authorizations = await run.CountAsync("select count(*) from identity.authorizations");

        var replaced = await run.Browser.PostAsync(first.Page.Fields("verify", ("code", later.Code)));

        Assert.Equal(HttpStatusCode.OK, replaced.Status);
        Assert.Contains(ExpiredCode, replaced.Text, StringComparison.Ordinal);
        Assert.Equal(authorizations, await run.CountAsync("select count(*) from identity.authorizations"));
        Assert.Equal(["false|0"], await run.ChallengeAsync(email));
        Assert.Equal(account.ToString(), await run.ExchangeAsync(Run.AssertRedirect(await other.PostAsync(later.Page.Fields("verify", ("code", later.Code))))));
    }

    /// <summary>
    /// BP002-AC-37 on the pages: during a recovery that removes P1, asked by someone signed in with E1, P1's correct code
    /// signs nobody in: no redirect, so no authorization code, no authorization created, the code not used; the page shows
    /// the « Contact suspended » text of contract.md §7 and its offer, which carries the code encrypted, never in clear. A
    /// wrong code is answered as any wrong code. « Arrêter la récupération » then stops the recovery with that code, signing
    /// nobody in: the contact step holding P1 with the stopped text, the code used, P1 and E1 told; P1 signs in again with a
    /// new code.
    /// </summary>
    [Fact]
    public async Task BP002_AC_37_ASuspendedContactsCodeSignsNobodyInAndThenStopsTheRecovery()
    {
        await using var run = await RunAsync(day: 30);
        var (p1, e1) = (NewPhone(), Run.NewEmail());
        var account = await run.SeedAsync(e1, p1);
        Assert.Equal(HttpStatusCode.Accepted, await SendAsync(run, await run.IdentityTokenAsync(e1), HttpMethod.Post, PersonRequests.Recoveries, new { removes = new[] { p1 } }));

        var code = await run.RequestCodeAsync(p1);
        var authorizations = await run.CountAsync("select count(*) from identity.authorizations");
        var tokens = await run.CountAsync("select count(*) from identity.tokens");
        Assert.Contains(WrongCode, (await run.Browser.PostAsync(code.Page.Fields("verify", ("code", Other(code.Code))))).Text, StringComparison.Ordinal);

        var suspended = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));

        Assert.Equal(HttpStatusCode.OK, suspended.Status);
        Assert.Null(suspended.Location);
        Assert.Contains(ContactSuspended, suspended.Text, StringComparison.Ordinal);
        Assert.Contains(">Arrêter la récupération<", suspended.Text, StringComparison.Ordinal);
        Assert.Contains(suspended.Forms, form => form.Contains(KeyValuePair.Create("step", "stop")) && form.Any(field => field.Key == "ticket"));
        Assert.DoesNotContain(code.Code, suspended.Body, StringComparison.Ordinal);
        Assert.Equal(authorizations, await run.CountAsync("select count(*) from identity.authorizations"));
        Assert.Equal(tokens, await run.CountAsync("select count(*) from identity.tokens"));
        Assert.Equal(["false|0"], await run.ChallengeAsync(p1));

        var stopped = await run.Browser.PostAsync(suspended.Fields("stop"));

        Assert.Equal((HttpStatusCode.OK, null), (stopped.Status, stopped.Location));
        Assert.Contains(RecoveryStopped, stopped.Text, StringComparison.Ordinal);
        Assert.Contains($"value=\"{p1}\"", stopped.Text, StringComparison.Ordinal);
        Assert.Contains("data-action=\"sign_in_code\"", stopped.Body, StringComparison.Ordinal);
        Assert.Equal(["true|0"], await run.ChallengeAsync(p1));
        Assert.Equal(["stopped"], await run.ReadAsync($"select outcome from identity.recoveries where account_id = '{account}'"));
        Assert.Equal(authorizations, await run.CountAsync("select count(*) from identity.authorizations"));
        await ContactAdditionTests.Bench.UntilAsync(() => run.Stub.Sms.Any(sms => sms.To == p1 && sms.Body!.Contains("a été stoppée", StringComparison.Ordinal)));
        await ContactAdditionTests.Bench.UntilAsync(() => run.Stub.Emails.Any(email => email.To.Contains(e1) && email.Subject == "Récupération arrêtée"));
        run.Clock.Advance(TimeSpan.FromMinutes(2));
        var fresh = await run.RequestCodeAsync(p1);
        Assert.Equal(account.ToString(), await run.ExchangeAsync(Run.AssertRedirect(await run.Browser.PostAsync(fresh.Page.Fields("verify", ("code", fresh.Code))))));
    }

    /// <summary>
    /// BP002-AC-45 to its end: the recovery that suspends P1 is cancelled by the E1 session that asked it, and P1, whose
    /// code signed nobody in until then, signs in again, to the same account.
    /// </summary>
    [Fact]
    public async Task BP002_AC_45_AfterTheCancelP1SignsInAgainToTheSameAccount()
    {
        await using var run = await RunAsync(day: 31);
        var (p1, e1) = (NewPhone(), Run.NewEmail());
        var account = await run.SeedAsync(e1, p1);
        var awa = await run.IdentityTokenAsync(e1);
        Assert.Equal(HttpStatusCode.Accepted, await SendAsync(run, awa, HttpMethod.Post, PersonRequests.Recoveries, new { removes = new[] { p1 } }));
        var during = await run.RequestCodeAsync(p1);
        Assert.Null((await run.Browser.PostAsync(during.Page.Fields("verify", ("code", during.Code)))).Location);

        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(run, awa, HttpMethod.Delete, PersonRequests.PendingRecovery, null));

        run.Clock.Advance(TimeSpan.FromMinutes(2));
        var after = await run.RequestCodeAsync(p1);
        Assert.Equal(account.ToString(), await run.ExchangeAsync(Run.AssertRedirect(await run.Browser.PostAsync(after.Page.Fields("verify", ("code", after.Code))))));
    }

    /// <summary>Sends a signed-in operation with <paramref name="token"/>, and returns its status.</summary>
    private static async Task<HttpStatusCode> SendAsync(Run run, string token, HttpMethod method, string path, object? body)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await run.Client.SendAsync(request, Token);
        return response.StatusCode;
    }

    [Fact]
    public async Task BP002_AC_12_AWrongCodeAsksTheCodeAgain()
    {
        await using var run = await RunAsync(day: 8);
        var code = await run.RequestCodeAsync(Run.NewEmail());

        var wrong = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", Other(code.Code))));

        Assert.Equal(HttpStatusCode.OK, wrong.Status);
        Assert.Contains(WrongCode, wrong.Text, StringComparison.Ordinal);
        Assert.Contains("name=\"code\"", wrong.Body, StringComparison.Ordinal);
        Assert.Equal(code.Page.Hidden.Single(field => field.Key == "flow").Value, wrong.Hidden.Single(field => field.Key == "flow").Value);
    }

    [Fact]
    public async Task BP002_AC_13_AnExpiredCodeSaysSoAndANewCodeSignsIn()
    {
        await using var run = await RunAsync(day: 9);
        var email = Run.NewEmail();
        var account = await run.SeedAsync(email);
        var code = await run.RequestCodeAsync(email);
        run.Clock.Advance(TimeSpan.FromMinutes(10));

        var expired = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));

        Assert.Equal(HttpStatusCode.OK, expired.Status);
        Assert.Contains(ExpiredCode, expired.Text, StringComparison.Ordinal);
        Assert.Contains("data-action=\"sign_in_code\"", expired.Body, StringComparison.Ordinal);
        var fresh = await run.RequestCodeAsync(email);
        Assert.Equal(account.ToString(), await run.ExchangeAsync(Run.AssertRedirect(await run.Browser.PostAsync(fresh.Page.Fields("verify", ("code", fresh.Code))))));
    }

    [Fact]
    public async Task BP002_AC_16_ALockSaysWhenToTryAgainAndRefusesTheRightCode()
    {
        await using var run = await RunAsync(day: 10);
        var email = Run.NewEmail();
        var account = await run.SeedAsync(email);
        var code = await run.RequestCodeAsync(email);
        Page answer = code.Page;
        for (var attempt = 0; attempt < 10; attempt++)
            answer = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", Other(code.Code))));

        // Locked at 10:00 + 15 minutes.
        Assert.Contains("Trop de codes incorrects. Réessayez après le 10/01/2027 à 10:15 GMT.", answer.Text, StringComparison.Ordinal);
        var right = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));
        Assert.Contains("Trop de codes incorrects. Réessayez après le 10/01/2027 à 10:15 GMT.", right.Text, StringComparison.Ordinal);
        Assert.Null(right.Location);

        run.Clock.Advance(TimeSpan.FromMinutes(15));
        var fresh = await run.RequestCodeAsync(email);
        Assert.Equal(account.ToString(), await run.ExchangeAsync(Run.AssertRedirect(await run.Browser.PostAsync(fresh.Page.Fields("verify", ("code", fresh.Code))))));
    }

    [Fact]
    public async Task BP002_AC_17_TooManyCodesSaysWhenToTryAgainWithRetryAfter()
    {
        await using var run = await RunAsync(day: 11);
        var email = Run.NewEmail();
        for (var sent = 0; sent < 5; sent++)
        {
            await run.RequestCodeAsync(email);
            run.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        var page = await run.Browser.OpenAsync();
        var refused = await run.Browser.PostAsync(page.Fields("request", ("contact", email), ("cf-turnstile-response", PassingToken())));

        Assert.Equal(HttpStatusCode.OK, refused.Status);
        Assert.Equal("3300", refused.Header("Retry-After"));
        Assert.Contains("Trop de demandes de code. Réessayez après le 11/01/2027 à 11:00 GMT.", refused.Text, StringComparison.Ordinal);
        Assert.Equal(5, run.Stub.Emails.Count);
    }

    [Fact]
    public async Task ARefusedCodeRequestRendersANewWidgetWithNoTokenAndARetryReachesTheCodeStep()
    {
        await using var run = await RunAsync(day: 12);
        var page = await run.Browser.OpenAsync();
        var token = $"fail-{Guid.NewGuid():N}";

        var notUsable = await run.Browser.PostAsync(page.Fields("request", ("contact", "not a contact"), ("cf-turnstile-response", PassingToken())));
        var refused = await run.Browser.PostAsync(page.Fields("request", ("contact", Run.NewEmail()), ("cf-turnstile-response", token)));

        Assert.Contains(NotUsable, notUsable.Text, StringComparison.Ordinal);
        Assert.Contains(CheckFailed, refused.Text, StringComparison.Ordinal);
        foreach (var answer in new[] { notUsable, refused })
        {
            Assert.Contains("class=\"cf-turnstile\"", answer.Body, StringComparison.Ordinal);
            Assert.Contains("data-action=\"sign_in_code\"", answer.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(answer.Hidden, field => field.Key == "cf-turnstile-response");
            Assert.DoesNotContain(token, answer.Body, StringComparison.Ordinal);
        }

        var retried = await run.Browser.PostAsync(refused.Fields("request", ("contact", Run.NewEmail()), ("cf-turnstile-response", PassingToken())));
        Assert.Contains("name=\"code\"", retried.Body, StringComparison.Ordinal);
    }

    /// <summary>
    /// BP002-AC-06 and BP002-AC-19 on the pages (contract.md §4): the whole responses are equal for one
    /// contact held by no account, then held by one, from the same peer address with the same limits' state:
    /// each state on a host of its own, whose per-address limit starts empty, both under the same flow keys,
    /// the clock, the contact's challenge and the day's code counts set back to the same state. The responses
    /// compared end with the peer's hourly limit reached.
    /// </summary>
    [Fact]
    public async Task BP002_AC_06_AndBP002_AC_19_ThePagesAnswerTheSameWhetherOrNotAnAccountHoldsTheContact()
    {
        await using var first = await RunAsync(day: 13);
        var email = Run.NewEmail();

        var free = await first.SnapshotsAsync(email);
        await first.ExecuteAsync($"delete from identity.code_challenges where normalized_value = '{email.ToUpperInvariant()}'");
        await first.ExecuteAsync("delete from identity.daily_code_counts where day = date '2027-01-13'");
        await first.SeedAsync(email);
        await using var second = await RunAsync(day: 13, flowKeysOf: first);
        var held = await second.SnapshotsAsync(email);

        Assert.Equal(free.Count, held.Count);
        for (var index = 0; index < free.Count; index++)
            Assert.Equal(free[index], held[index]);
    }

    /// <summary>
    /// Above the limit on code tries per client address (ADR-ARCH-076; contract.md §4), the code step answers a wrong
    /// code and the right one with the locked contact's page, whose time is the address's, the whole page the same
    /// whether or not an account holds the contact: compared as BP002-AC-06 compares, one contact free then held, on
    /// two hosts under the same flow keys. The contact's failures stay at zero; a code request is still answered with
    /// the code step, since it is not a code try.
    /// </summary>
    [Fact]
    public async Task AboveTheAddressLimitTheCodeStepAnswersTheSameLockedPageWhetherOrNotAnAccountHoldsTheContact()
    {
        const string RetryText = "Trop de codes incorrects. Réessayez après le 18/01/2027 à 11:00 GMT.";
        await using var first = await RunAsync(day: 18);
        var email = Run.NewEmail();

        async Task<List<string>> AnswersAsync(Run run)
        {
            await run.FillCodeTriesAsync();
            var code = await run.RequestCodeAsync(email);
            var wrong = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", Other(code.Code))));
            var right = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));
            Assert.Contains(RetryText, wrong.Text, StringComparison.Ordinal);
            Assert.Contains(RetryText, right.Text, StringComparison.Ordinal);
            Assert.Null(right.Location);
            Assert.Equal(["false|0"], await run.ChallengeAsync(email));
            return [wrong.Snapshot(), right.Snapshot()];
        }

        var free = await AnswersAsync(first);
        await first.ExecuteAsync($"delete from identity.code_challenges where normalized_value = '{email.ToUpperInvariant()}'");
        await first.ExecuteAsync("delete from identity.daily_code_counts where day = date '2027-01-18'");
        await first.SeedAsync(email);
        await using var second = await RunAsync(day: 18, flowKeysOf: first);
        var held = await AnswersAsync(second);

        Assert.Equal(free, held);
    }

    /// <summary>
    /// Another client address is not affected by an address above the limit (ADR-ARCH-076): the right code refused
    /// from the filled address was neither verified nor used, and signs in from another address on the same flow.
    /// </summary>
    [Fact]
    public async Task AnAddressAboveTheLimitLeavesAnotherAddressesCodeStepAsItWas()
    {
        await using var run = await RunAsync(day: 19);
        var email = Run.NewEmail();
        var account = await run.SeedAsync(email);
        await run.FillCodeTriesAsync();
        var code = await run.RequestCodeAsync(email);

        var refused = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));
        Assert.Contains("Trop de codes incorrects. Réessayez après le 19/01/2027 à 11:00 GMT.", refused.Text, StringComparison.Ordinal);

        run.Peer = IPAddress.Parse("198.51.100.7");
        var wrong = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", Other(code.Code))));
        Assert.Contains(WrongCode, wrong.Text, StringComparison.Ordinal);
        Assert.Equal(account.ToString(), await run.ExchangeAsync(Run.AssertRedirect(await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code))))));
    }

    [Fact]
    public async Task AnotherContactsValidCodeUnderAFlowReachesNoAccount()
    {
        await using var run = await RunAsync(day: 14);
        var (a, b) = (Run.NewEmail(), Run.NewEmail());
        await run.SeedAsync(a);
        var accountB = await run.SeedAsync(b);
        var codeA = await run.RequestCodeAsync(a);
        var otherBrowser = new PagesBrowser(run.Client);
        var codeB = await run.RequestCodeAsync(b, otherBrowser);

        // Before any sign-in: the code is checked against the flow's contact.
        var before = await run.Browser.PostAsync(codeA.Page.Fields("verify", ("code", codeB.Code), ("contact", b)));
        Assert.Contains(WrongCode, before.Text, StringComparison.Ordinal);

        Run.AssertRedirect(await run.Browser.PostAsync(codeA.Page.Fields("verify", ("code", codeA.Code))));
        var authorizations = await run.CountAsync("select count(*) from identity.authorizations");

        var after = await run.Browser.PostAsync(codeA.Page.Fields("verify", ("code", codeB.Code), ("contact", b)));

        Assert.Equal(HttpStatusCode.OK, after.Status);
        Assert.Null(after.Location);
        Assert.Equal(authorizations, await run.CountAsync("select count(*) from identity.authorizations"));
        Assert.Equal(["false|0"], await run.ChallengeAsync(b));
        Assert.Equal(accountB.ToString(), await run.ExchangeAsync(Run.AssertRedirect(await otherBrowser.PostAsync(codeB.Page.Fields("verify", ("code", codeB.Code))))));
    }

    [Fact]
    public async Task AfterACreationReplayedAndAlteredStepsReachNoOtherAccountAndANewProofSignsInToItsOwnAccount()
    {
        await using var run = await RunAsync(day: 15);
        var email = Run.NewEmail();
        var code = await run.RequestCodeAsync(email);
        var question = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));
        var confirm = question.Fields("create", ("creation", "confirm"));
        Run.AssertRedirect(await run.Browser.PostAsync((await run.Browser.PostAsync(confirm)).Fields("later")));

        var replayed = await run.Browser.PostAsync(confirm);
        Assert.Contains(ExpiredCode, replayed.Text, StringComparison.Ordinal);
        Assert.Equal(1, await run.AccountsHoldingAsync(email));

        var flow = question.Hidden.Single(field => field.Key == "flow").Value;
        var ticket = question.Hidden.Single(field => field.Key == "ticket").Value;
        foreach (var altered in new[] { question.With("flow", Flip(flow)), question.With("ticket", Flip(ticket)), question.Without("ticket") })
        {
            var refused = await run.Browser.PostAsync(altered.Fields("create", ("creation", "confirm")));
            Assert.Equal(HttpStatusCode.OK, refused.Status);
            Assert.Contains(NoLongerValid, refused.Text, StringComparison.Ordinal);
        }

        run.Clock.Advance(TimeSpan.FromMinutes(2));
        var c = Run.NewEmail();
        var accountC = await run.SeedAsync(c);
        var codeC = await run.RequestCodeAsync(c, run.Browser, question);
        Assert.Equal(accountC.ToString(), await run.ExchangeAsync(Run.AssertRedirect(await run.Browser.PostAsync(codeC.Page.Fields("verify", ("code", codeC.Code))))));
    }

    [Fact]
    public async Task TwoConcurrentCodeStepsForOneContactSignInOnce()
    {
        await using var run = await RunAsync(day: 16);
        var email = Run.NewEmail();
        await run.SeedAsync(email);
        var code = await run.RequestCodeAsync(email);
        var step = code.Page.Fields("verify", ("code", code.Code));
        var before = await run.CountAsync("select count(*) from identity.authorizations");

        var answers = await Task.WhenAll(run.Browser.PostAsync(step), run.Browser.PostAsync(step));

        Assert.Single(answers, answer => answer.Status == HttpStatusCode.Found);
        Assert.Single(answers, answer => answer.Text.Contains(ExpiredCode, StringComparison.Ordinal));
        Assert.Equal(before + 1, await run.CountAsync("select count(*) from identity.authorizations"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailureAfterTheSignInChangedRowsCommitsNothingAndTheSameStepSignsInOnARetry(bool creation)
    {
        var failure = new FailOnce();
        await using var run = await RunAsync(day: creation ? 17 : 18, failure: failure);
        var email = Run.NewEmail();
        if (!creation)
            await run.SeedAsync(email);
        var code = await run.RequestCodeAsync(email);
        var step = code.Page.Fields("verify", ("code", code.Code));

        // After a creation, OpenIddict signs the session in at « Plus tard », which closes the creation flow (#319).
        if (creation)
        {
            var question = await run.Browser.PostAsync(step);
            step = (await run.Browser.PostAsync(question.Fields("create", ("creation", "confirm")))).Fields("later");
        }

        const string Statuses = "select string_agg(status, ',' order by id) from identity.authorizations";
        var authorizations = await run.ReadAsync(Statuses);

        failure.Armed = true;
        var failed = await run.Browser.PostAsync(step);

        Assert.Equal(HttpStatusCode.InternalServerError, failed.Status);
        Assert.Empty(failed.Body);
        Assert.Null(failed.Location);
        Assert.Equal(authorizations, await run.ReadAsync(Statuses));
        Assert.Equal(1, await run.AccountsHoldingAsync(email));
        Assert.Equal([creation ? "true|0" : "false|0"], await run.ChallengeAsync(email));
        Run.AssertRedirect(await run.Browser.PostAsync(step));
        Assert.Equal(1, await run.AccountsHoldingAsync(email));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailureOfTheCommitItselfAnswersAnEmptyFiveHundredAndTheSameStepSignsInOnARetry(bool creation)
    {
        await using var run = await RunAsync(day: creation ? 19 : 20);
        var email = Run.NewEmail();
        if (!creation)
            await run.SeedAsync(email);
        var code = await run.RequestCodeAsync(email);
        var step = code.Page.Fields("verify", ("code", code.Code));
        if (creation)
            step = (await run.Browser.PostAsync(step)).Fields("create", ("creation", "confirm"));
        var suffix = creation ? "c" : "s";
        await run.ExecuteAsync(
            $"""
            create function identity.test_fail_commit_{suffix}() returns trigger language plpgsql as $f$
            begin raise exception 'the commit failed' using errcode = 'XC318'; end $f$;
            create constraint trigger test_fail_commit_{suffix} after insert on identity.authorizations
              deferrable initially deferred for each row execute function identity.test_fail_commit_{suffix}();
            """);
        var authorizations = await run.CountAsync("select count(*) from identity.authorizations");

        var failed = await run.Browser.PostAsync(step);

        Assert.Equal(HttpStatusCode.InternalServerError, failed.Status);
        Assert.Empty(failed.Body);
        Assert.Null(failed.Location);
        Assert.Equal(authorizations, await run.CountAsync("select count(*) from identity.authorizations"));
        Assert.Equal(creation ? 0 : 1, await run.AccountsHoldingAsync(email));
        Assert.Equal(["false|0"], await run.ChallengeAsync(email));

        await run.ExecuteAsync($"drop trigger test_fail_commit_{suffix} on identity.authorizations; drop function identity.test_fail_commit_{suffix}();");
        var retried = await run.Browser.PostAsync(step);
        if (creation)
            retried = await run.Browser.PostAsync(retried.Fields("later"));
        Run.AssertRedirect(retried);
    }

    [Fact]
    public async Task ACodeRequestedNearTheFlowsDeadlineStaysUsableForItsLifetime()
    {
        await using var run = await RunAsync(day: 21);
        var email = Run.NewEmail();
        var account = await run.SeedAsync(email);
        var opened = await run.Browser.OpenAsync();
        run.Clock.Advance(TimeSpan.FromMinutes(29));
        var code = await run.RequestCodeAsync(email, run.Browser, opened);
        run.Clock.Advance(TimeSpan.FromMinutes(6));

        // Past the unbound flow's 30 minutes: only the steps that use the code are accepted.
        Assert.Contains(NoLongerValid, (await run.Browser.PostAsync(code.Page.Fields("contact"))).Text, StringComparison.Ordinal);
        Assert.Contains(NoLongerValid, (await run.Browser.PostAsync(code.Page.Fields("request", ("contact", email), ("cf-turnstile-response", PassingToken())))).Text, StringComparison.Ordinal);
        Assert.Single(run.Stub.Emails);
        Assert.Equal(account.ToString(), await run.ExchangeAsync(Run.AssertRedirect(await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code))))));

        // A code left unused past its 10 minutes, then a flow past its deadline.
        var other = new PagesBrowser(run.Client);
        var unused = await run.RequestCodeAsync(email, other);
        run.Clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Contains(ExpiredCode, (await other.PostAsync(unused.Page.Fields("verify", ("code", unused.Code)))).Text, StringComparison.Ordinal);
        run.Clock.Advance(TimeSpan.FromMinutes(21));
        Assert.Contains(NoLongerValid, (await other.PostAsync(unused.Page.Fields("verify", ("code", unused.Code)))).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AParameterChangedBetweenStepsIsRefusedEvenWhenOpenIddictAcceptsIt()
    {
        await using var run = await RunAsync(day: 22);
        var email = Run.NewEmail();
        await run.SeedAsync(email);
        var page = await run.Browser.OpenAsync();
        foreach (var (name, value) in new[] { ("state", "another"), ("scope", "offline_access api"), ("code_challenge", Challenge("another-verifier-of-forty-three-characters-at-least-000000")) })
        {
            var refused = await run.Browser.PostAsync(page.With(name, value).Fields("request", ("contact", email), ("cf-turnstile-response", PassingToken())));
            Assert.Equal(HttpStatusCode.OK, refused.Status);
            Assert.Contains(NoLongerValid, refused.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("<form", refused.Body, StringComparison.Ordinal);
        }

        Assert.Empty(run.Stub.Emails);
        var code = await run.RequestCodeAsync(email);
        var altered = await run.Browser.PostAsync(code.Page.With("state", "another").Fields("verify", ("code", code.Code)));
        Assert.Contains(NoLongerValid, altered.Text, StringComparison.Ordinal);
        Assert.Equal(["false|0"], await run.ChallengeAsync(email));

        // creation=confirm on a code step for a free contact creates nothing and asks the question.
        var free = Run.NewEmail();
        var freeCode = await run.RequestCodeAsync(free);
        var asked = await run.Browser.PostAsync(freeCode.Page.Fields("verify", ("code", freeCode.Code), ("creation", "confirm")));
        Assert.Contains(CreationQuestionStart, asked.Text, StringComparison.Ordinal);
        Assert.Equal(0, await run.AccountsHoldingAsync(free));
        var again = await run.Browser.PostAsync(freeCode.Page.Fields("verify", ("code", freeCode.Code)));
        Assert.NotEqual(asked.Hidden.Single(field => field.Key == "ticket").Value, again.Hidden.Single(field => field.Key == "ticket").Value);
    }

    /// <summary>
    /// ADR-ARCH-059 decision 14, "no cookie set for a person; the console's cookie ignored; each new anonymous
    /// endpoint answered without a token": every outcome of the pages is walked twice from equivalent state,
    /// anonymously, then with the console's real cookies, the session's of an operator signed in on that host with
    /// a passkey and the passkey ceremony's (#285), and a person's valid access token for this host, which a
    /// person endpoint accepts. Each walk runs on a host of its own, whose per-address limit starts empty, both
    /// under the same flow keys, from the same peer and clock, the walk's contacts and the day's code counts set
    /// back between them. The whole responses are equal step by step, but for the two values that are random by
    /// design: the creation question's ticket and the authorization code in the redirect. No answer sets a cookie.
    /// </summary>
    [Fact]
    public async Task ThePagesSetNoCookieAndAnswerEveryOutcomeTheSameWithCookiesAndAPersonsValidToken()
    {
        var (held, declined, created) = (Run.NewEmail(), Run.NewEmail(), Run.NewEmail());
        await using var anonymousRun = await RunAsync(day: 23);
        await anonymousRun.SeedAsync(held);
        await anonymousRun.AssertPersonTokenAcceptedAsync(await anonymousRun.IdentityTokenAsync(await anonymousRun.SeedPersonAsync()));
        var anonymous = await WalkEveryOutcomeAsync(anonymousRun, anonymousRun.Browser, held, declined, created);

        foreach (var contact in new[] { held, declined, created })
            await anonymousRun.ExecuteAsync($"delete from identity.code_challenges where normalized_value = '{contact.ToUpperInvariant()}'");
        await anonymousRun.ExecuteAsync($"delete from identity.accounts where id = (select account_id from identity.contacts where normalized_value = '{created.ToUpperInvariant()}')");
        await anonymousRun.ExecuteAsync("delete from identity.daily_code_counts where day = date '2027-01-23'");

        await using var credentialedRun = await RunAsync(day: 23, flowKeysOf: anonymousRun);
        var token = await credentialedRun.IdentityTokenAsync(await credentialedRun.SeedPersonAsync());
        await credentialedRun.AssertPersonTokenAcceptedAsync(token);
        var console = await SignedInOperatorAsync(credentialedRun);
        Assert.Equal([ConsoleBrowser.Session, ConsoleBrowser.Ceremony], console.Cookies.Keys.Order(StringComparer.Ordinal));
        var withCredentials = new PagesBrowser(credentialedRun.Client)
        {
            Extra = request =>
            {
                request.Headers.Add("Cookie", console.CookieHeader);
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            },
        };
        var credentialed = await WalkEveryOutcomeAsync(credentialedRun, withCredentials, held, declined, created);

        Assert.Equal(anonymous.Count, credentialed.Count);
        for (var index = 0; index < anonymous.Count; index++)
            Assert.Equal(RandomOutOf(anonymous[index]), RandomOutOf(credentialed[index]));
        Assert.Equal(2, credentialed.Count(answer => answer.Status == HttpStatusCode.Found));
        Assert.All(withCredentials.Seen.Concat(anonymousRun.Browser.Seen), answer => Assert.Null(answer.Header("Set-Cookie")));
        Assert.All(credentialed.Where(answer => answer.Status == HttpStatusCode.OK), answer =>
        {
            Assert.Equal("no-store", answer.Header("Cache-Control"));
            Assert.Equal(
                "script-src https://challenges.cloudflare.com; frame-src https://challenges.cloudflare.com; frame-ancestors 'none'; base-uri 'none'; object-src 'none'; style-src 'self'; img-src 'self'; font-src 'self'",
                answer.Header("Content-Security-Policy"));
        });
    }

    /// <summary>
    /// An operator account cannot sign in as a person (#285): created by the maintainer's command and enrolled, it
    /// holds no contact, so a sign-in on the pages with a contact an account holds, and a creation with a free one,
    /// each through its code, reach another account, and no session is ever created for the operator's.
    /// </summary>
    [Fact]
    public async Task AnOperatorAccountIsNeverReachedByAPersonsSignInOrCreation()
    {
        await using var run = await RunAsync(day: 28);
        var (operatorAccount, secret, _) = await ConsoleBrowser.CreateOperatorAsync(run.Services, run.Superuser, $"Opératrice {Guid.NewGuid():N}");
        using var authenticator = new TestAuthenticator();
        Assert.Equal(HttpStatusCode.NoContent, (await new ConsoleBrowser(run.Client).EnrolAsync(authenticator, secret)).Status);

        var held = Run.NewEmail();
        var heldAccount = await run.SeedAsync(held);
        var heldCode = await run.RequestCodeAsync(held);
        var signedIn = Run.AssertRedirect(await run.Browser.PostAsync(heldCode.Page.Fields("verify", ("code", heldCode.Code))));
        Assert.Equal(heldAccount.ToString("D"), await run.ExchangeAsync(signedIn));

        var browser = new PagesBrowser(run.Client);
        var free = await run.RequestCodeAsync(Run.NewEmail(), browser);
        var question = await browser.PostAsync(free.Page.Fields("verify", ("code", free.Code)));
        Assert.Contains(CreationQuestionStart, question.Text, StringComparison.Ordinal);
        var offered = await browser.PostAsync(question.Fields("create", ("creation", "confirm")));
        var created = await run.ExchangeAsync(Run.AssertRedirect(await browser.PostAsync(offered.Fields("later"))));
        Assert.NotEqual(operatorAccount.ToString("D"), created);
        Assert.NotEqual(heldAccount.ToString("D"), created);

        Assert.Equal(0, await CountAsync(run, "select count(*) from identity.contacts where account_id = @id", operatorAccount));
        Assert.Equal(0, await CountAsync(run, "select count(*) from identity.authorizations where subject = @id::text", operatorAccount));
    }

    /// <summary>The operator console answers 500 with no body and names the Messages settings when they are unset (#285).</summary>
    [Fact]
    public async Task WithoutTheMessagesSettingsTheConsoleAnswersAnEmptyFiveHundred()
    {
        await using var run = await RunAsync(day: 29, messages: false);

        foreach (var path in new[] { "/console/sign-in", "/console/enrol" })
        {
            using var answer = await run.Client.GetAsync(new Uri(path, UriKind.Relative), Token);
            Assert.Equal(HttpStatusCode.InternalServerError, answer.StatusCode);
            Assert.Empty(await answer.Content.ReadAsStringAsync(Token));
        }

        Assert.Contains(run.Logs.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains("the Messages settings", StringComparison.Ordinal));

        // No sign-in can start, so no console session exists: its policy refuses before the endpoint runs.
        using (var shell = await run.Client.GetAsync(new Uri("/console", UriKind.Relative), Token))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, shell.StatusCode);
            Assert.Empty(await shell.Content.ReadAsStringAsync(Token));
        }

        using (var signOut = await run.Client.PostAsync(
                   new Uri("/console/sign-out", UriKind.Relative), new StringContent("{}", Encoding.UTF8, "application/json"), Token))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, signOut.StatusCode);
            Assert.Empty(await signOut.Content.ReadAsStringAsync(Token));
        }

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => IdentityModule.CreateOperatorAsync(run.Services, "Awa Koné", Token));
        Assert.Contains("the whole Messages group", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>An operator created, enrolled and signed in to the console on the run's host, and a passkey ceremony begun.</summary>
    private static async Task<ConsoleBrowser> SignedInOperatorAsync(Run run)
    {
        var console = new ConsoleBrowser(run.Client);
        using var authenticator = new TestAuthenticator();
        var (_, secret, _) = await ConsoleBrowser.CreateOperatorAsync(run.Services, run.Superuser, $"Opérateur {Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.NoContent, (await console.EnrolAsync(authenticator, secret)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await console.SignInAsync(authenticator)).Status);
        Assert.Equal(HttpStatusCode.OK, (await console.GetAsync("/console")).Status);
        Assert.Equal(HttpStatusCode.OK, (await console.PostAsync("/console/sign-in/options", "{}")).Status);
        return console;
    }

    private static async Task<long> CountAsync(Run run, string sql, Guid id)
    {
        await using var connection = new NpgsqlConnection(run.Superuser);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        return (long)(await command.ExecuteScalarAsync(Token))!;
    }

    /// <summary>
    /// Every outcome of the pages, in one walk: the contact page, a refused check, the code step, too many codes, a
    /// wrong code, the redirect, the creation question and its decline, the creation question, its confirmation's
    /// offer of a second contact and « Plus tard »'s redirect, a step no longer valid, an expired code and a lock.
    /// </summary>
    private static async Task<List<Page>> WalkEveryOutcomeAsync(Run run, PagesBrowser browser, string held, string declined, string created)
    {
        var answers = new List<Page>();
        var page = await browser.OpenAsync();
        answers.Add(page);
        answers.Add(await browser.PostAsync(page.Fields("request", ("contact", held), ("cf-turnstile-response", "fail-the-same"))));
        var code = await run.RequestCodeAsync(held, browser, page);
        answers.Add(code.Page);
        var tooMany = await browser.PostAsync(page.Fields("request", ("contact", held), ("cf-turnstile-response", PassingToken())));
        Assert.NotNull(tooMany.Header("Retry-After"));
        answers.Add(tooMany);
        answers.Add(await browser.PostAsync(code.Page.Fields("verify", ("code", Other(code.Code)))));
        answers.Add(await browser.PostAsync(code.Page.Fields("verify", ("code", code.Code))));
        foreach (var (contact, answer) in new[] { (declined, "decline"), (created, "confirm") })
        {
            var free = await run.RequestCodeAsync(contact, browser, page);
            answers.Add(free.Page);
            var question = await browser.PostAsync(free.Page.Fields("verify", ("code", free.Code)));
            Assert.Contains(CreationQuestionStart, question.Text, StringComparison.Ordinal);
            answers.Add(question);
            var answered = await browser.PostAsync(question.Fields("create", ("creation", answer)));
            answers.Add(answered);
            if (answer == "confirm")
                answers.Add(await browser.PostAsync(answered.Fields("later")));
        }

        var altered = await browser.PostAsync(page.With("flow", Flip(page.Hidden.Single(field => field.Key == "flow").Value))
            .Fields("request", ("contact", held), ("cf-turnstile-response", PassingToken())));
        Assert.Contains(NoLongerValid, altered.Text, StringComparison.Ordinal);
        answers.Add(altered);
        run.Clock.Advance(TimeSpan.FromMinutes(2));
        var late = await run.RequestCodeAsync(held, browser, page);
        answers.Add(late.Page);
        run.Clock.Advance(TimeSpan.FromMinutes(11));
        var expired = await browser.PostAsync(late.Page.Fields("verify", ("code", late.Code)));
        Assert.Contains(ExpiredCode, expired.Text, StringComparison.Ordinal);
        answers.Add(expired);
        var locked = false;
        for (var attempt = 0; attempt < 10 && !locked; attempt++)
        {
            var wrong = await browser.PostAsync(late.Page.Fields("verify", ("code", Other(late.Code))));
            answers.Add(wrong);
            locked = wrong.Text.Contains("Trop de codes incorrects.", StringComparison.Ordinal);
        }

        Assert.True(locked, "The contact was never locked.");
        return answers;
    }

    /// <summary>
    /// The page's snapshot, the creation question's ticket, the creation's <c>created</c> value and the redirect's
    /// authorization code masked: all are random by design.
    /// </summary>
    private static string RandomOutOf(Page page)
    {
        var snapshot = page.Snapshot();
        foreach (var ticket in page.Forms.SelectMany(form => form).Where(field => field.Key is "ticket" or "created").Select(field => field.Value).Distinct())
            snapshot = snapshot.Replace(ticket, "{ticket}", StringComparison.Ordinal);
        if (page.Location is { } location && QueryHelpers.ParseQuery(location.Query).TryGetValue("code", out var code))
            snapshot = snapshot.Replace(code.ToString(), "{code}", StringComparison.Ordinal);
        return snapshot;
    }

    [Fact]
    public async Task WithoutTheMessagesSettingsThePagesAnswerAnEmptyFiveHundred()
    {
        await using var run = await RunAsync(day: 24, messages: false);

        var answer = await run.Browser.OpenAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, answer.Status);
        Assert.Empty(answer.Body);
        Assert.Contains(run.Logs.Lines, line => line.Level == LogLevel.Warning && line.Message == "Sign-in pages not answered: the setting Messages is not set");
    }

    [Fact]
    public async Task WithoutTheSiteKeyThePagesAnswerAnEmptyFiveHundredAndNameTheSetting()
    {
        await using var run = await RunAsync(day: 27, siteKey: false);

        var answer = await run.Browser.OpenAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, answer.Status);
        Assert.Empty(answer.Body);
        Assert.Contains(run.Logs.Lines, line => line.Level == LogLevel.Warning && line.Message == "Sign-in pages not answered: the setting Turnstile:SiteKey is not set");
    }

    [Fact]
    public async Task NoLogHoldsTheContactTheCodeTheTokenTheFlowTheTicketOrTheAuthorizationCode()
    {
        await using var run = await RunAsync(day: 25);
        var (held, free, declined) = (Run.NewEmail(), Run.NewEmail(), Run.NewEmail());
        await run.SeedAsync(held);
        var secrets = new List<string> { held, held.ToUpperInvariant(), free, free.ToUpperInvariant(), declined, declined.ToUpperInvariant() };

        var code = await run.RequestCodeAsync(held);
        secrets.Add(code.Code);
        secrets.Add(code.Token);
        secrets.Add(code.Page.Hidden.Single(field => field.Key == "flow").Value);

        // A POST's own extraction is logged, its OAuth parameters in it and the pages' fields removed; the wrong
        // code it posts is scanned for like the others.
        var extracted = run.Logs.Lines.Count(Extraction);
        var wrongCode = WrongCode8(code.Code);
        secrets.Add(wrongCode);
        await run.Browser.PostAsync(code.Page.Fields("verify", ("code", wrongCode)));
        var posted = Assert.Single(run.Logs.Lines.Where(Extraction).Skip(extracted));
        Assert.Contains(State, posted.Message, StringComparison.Ordinal);
        Assert.Contains("\"response_type\":", posted.Message, StringComparison.Ordinal);
        foreach (var field in new[] { "step", "flow", "contact", "cf-turnstile-response", "code", "ticket", "creation" })
            Assert.DoesNotContain($"\"{field}\":", posted.Message, StringComparison.Ordinal);
        var location = Run.AssertRedirect(await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code))));
        secrets.Add(QueryHelpers.ParseQuery(location.Query)["code"].ToString());
        foreach (var (contact, answer) in new[] { (free, "confirm"), (declined, "decline") })
        {
            var asked = await run.RequestCodeAsync(contact);
            var question = await run.Browser.PostAsync(asked.Page.Fields("verify", ("code", asked.Code)));
            secrets.Add(asked.Code);
            secrets.Add(asked.Token);
            secrets.Add(question.Hidden.Single(field => field.Key == "ticket").Value);
            await run.Browser.PostAsync(question.Fields("create", ("creation", answer)));
        }

        Assert.Contains(run.Logs.Lines, line => line.Category.StartsWith("OpenIddict.Server", StringComparison.Ordinal) && line.Message.Contains("authorization request", StringComparison.OrdinalIgnoreCase));
        foreach (var secret in secrets)
            Assert.DoesNotContain(run.Logs.Lines, line => line.Message.Contains(secret, StringComparison.Ordinal));
    }

    private static bool Extraction((string Category, LogLevel Level, string Message) line) =>
        line.Category.StartsWith("OpenIddict.Server", StringComparison.Ordinal)
        && line.Message.StartsWith("The authorization request was successfully extracted", StringComparison.Ordinal);

    [GeneratedRegex(@"L'opérateur ne vous demandera jamais un code :\s+[^\s,]+,\s+[^\s]+\.", RegexOptions.CultureInvariant)]
    private static partial Regex OperatorSentence();

    private static string PassingToken() => $"pass-{Guid.NewGuid():N}";

    private static string NewPhone() => "+22507" + RandomNumberGenerator.GetInt32(10_000_000, 100_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Other(string code) => code == "00000000" ? "11111111" : "00000000";

    /// <summary>A wrong code of eight random digits, other than <paramref name="code"/>, distinctive enough to be looked for in the logs.</summary>
    private static string WrongCode8(string code)
    {
        string wrong;
        do
            wrong = RandomNumberGenerator.GetInt32(10_000_000, 100_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture);
        while (wrong == code);
        return wrong;
    }

    private static string Flip(string value) => (value[0] == 'A' ? 'B' : 'A') + value[1..];

    private static string Challenge(string verifier) => Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private async Task<Run> RunAsync(
        int day, FailOnce? failure = null, bool messages = true, bool siteKey = true, Run? flowKeysOf = null, int month = 1)
    {
        var clock = new SignInCodeRequestTests.SettableClock(new DateTimeOffset(2027, month, day, 10, 0, 0, TimeSpan.Zero));
        var stub = await ProviderStub.StartAsync(Token);
        var host = new PagesHost(database.Identity, stub, clock, messages, failure, siteKey, flowKeysOf?.FlowKeys);
        var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        return new Run(database, host, stub, clock, client);
    }

    /// <summary>One migrated database for the class.</summary>
    public sealed class Database : IAsyncLifetime
    {
        private MigratedDatabase? _database;

        internal string Identity => (_database ?? throw new InvalidOperationException("Not started.")).Database.IdentityConnectionString;

        internal string Superuser => (_database ?? throw new InvalidOperationException("Not started.")).Database.SuperuserConnectionString;

        public async ValueTask InitializeAsync() => _database = await MigratedDatabase.StartAsync(TestContext.Current.CancellationToken);

        public async ValueTask DisposeAsync()
        {
            if (_database is not null)
                await _database.DisposeAsync();
        }
    }

    /// <summary>A host, its stub and its client, and what a test reads of the database.</summary>
    private sealed class Run(Database database, PagesHost host, ProviderStub stub, SignInCodeRequestTests.SettableClock clock, HttpClient client) : IAsyncDisposable
    {
        public PagesBrowser Browser { get; } = new(client);

        public HttpClient Client => client;

        /// <summary>The database as its superuser, to read what the host wrote.</summary>
        public string Superuser => database.Superuser;

        /// <summary>The database as the module's role, for the scheduler run outside the host.</summary>
        public string Identity => database.Identity;

        public ProviderStub Stub => stub;

        public SignInCodeRequestTests.SettableClock Clock => clock;

        public SignInCodeRequestTests.CapturedLogs Logs => host.Logs;

        /// <summary>The host's container.</summary>
        public IServiceProvider Services => host.Services;

        /// <summary>The peer address of the host's next requests.</summary>
        public IPAddress Peer
        {
            get => host.Peer;
            set => host.Peer = value;
        }

        /// <summary>
        /// Counts 100 wrong codes against the peer's address on the code step (ADR-ARCH-076): nine contacts locked by
        /// ten each, the tenth counted too, nine for a tenth contact, then a hundredth answered wrong as below the
        /// limit nothing changes.
        /// </summary>
        public async Task FillCodeTriesAsync()
        {
            for (var contact = 0; contact < 10; contact++)
            {
                var code = await RequestCodeAsync(NewEmail());
                for (var attempt = 0; attempt < (contact < 9 ? 10 : 9); attempt++)
                    await Browser.PostAsync(code.Page.Fields("verify", ("code", Other(code.Code))));
            }

            var last = await RequestCodeAsync(NewEmail());
            var hundredth = await Browser.PostAsync(last.Page.Fields("verify", ("code", Other(last.Code))));
            Assert.Contains(WrongCode, hundredth.Text, StringComparison.Ordinal);
        }

        /// <summary>The host's flow keys, the one instance of its flow protection.</summary>
        public object FlowKeys => host.Services.GetRequiredService(PagesHost.FlowProtection);

        public static string NewEmail() => $"awa.{Guid.NewGuid():N}@example.ci";

        public Task<Guid> SeedAsync(string email, string? phone = null) =>
            phone is null
                ? IdentityAccounts.SeedAsync(database.Superuser, DateTimeOffset.UtcNow, new SeededContact("email", email, email.ToUpperInvariant()))
                : IdentityAccounts.SeedAsync(database.Superuser, DateTimeOffset.UtcNow, new SeededContact("email", email, email.ToUpperInvariant()), new SeededContact("phone", phone, phone));

        /// <summary>Asks for a code on the pages, from <paramref name="from"/> or a new contact step, and reads it from the stub.</summary>
        public async Task<RequestedCode> RequestCodeAsync(string contact, PagesBrowser? browser = null, Page? from = null)
        {
            browser ??= Browser;
            var page = from ?? await browser.OpenAsync();
            var (emails, sms) = (stub.Emails.Count, stub.Sms.Count);
            var token = PassingToken();
            var codeStep = await browser.PostAsync(page.Fields("request", ("contact", contact), ("cf-turnstile-response", token)));
            Assert.Equal(HttpStatusCode.OK, codeStep.Status);
            Assert.Contains("name=\"code\"", codeStep.Body, StringComparison.Ordinal);
            var text = stub.Emails.Count > emails ? stub.Emails[^1].Text : stub.Sms[sms].Body;
            return new RequestedCode(codeStep, CodeText.Match(text ?? "").Groups["code"].Value, token);
        }

        public static Uri AssertRedirect(Page answer)
        {
            Assert.Equal(HttpStatusCode.Found, answer.Status);
            Assert.StartsWith(HostSettings.FieldRedirectUri + "?", answer.Location!.ToString(), StringComparison.Ordinal);
            return answer.Location;
        }

        /// <summary>Exchanges the code of <paramref name="location"/> and returns the access token's <c>sub</c>.</summary>
        public async Task<string> ExchangeAsync(Uri location)
        {
            var (status, body) = await SignInStandInHost.TokenAsync(client, new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = SignInStandInHost.ClientId,
                ["redirect_uri"] = HostSettings.FieldRedirectUri,
                ["code"] = QueryHelpers.ParseQuery(location.Query)["code"].ToString(),
                ["code_verifier"] = Verifier,
            });
            Assert.Equal(HttpStatusCode.OK, status);
            return new JsonWebToken(body!.Value.GetProperty("access_token").GetString()).Subject;
        }

        /// <summary>Asserts that a person endpoint of this host accepts <paramref name="token"/>.</summary>
        public async Task AssertPersonTokenAcceptedAsync(string token)
        {
            using var means = new HttpRequestMessage(HttpMethod.Get, "/api/v1/me/means");
            means.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            using var accepted = await client.SendAsync(means, Token);
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        }

        /// <summary>Seeds an account holding a new e-mail address and returns the address.</summary>
        public async Task<string> SeedPersonAsync()
        {
            var email = NewEmail();
            await SeedAsync(email);
            return email;
        }

        /// <summary>Signs in on the pages with <paramref name="email"/>, then refreshes with <c>scope=identity</c>: an access token for this host.</summary>
        public async Task<string> IdentityTokenAsync(string email)
        {
            var browser = new PagesBrowser(client);
            var code = await RequestCodeAsync(email, browser);
            var location = AssertRedirect(await browser.PostAsync(code.Page.Fields("verify", ("code", code.Code))));
            var (status, exchanged) = await SignInStandInHost.TokenAsync(client, new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = SignInStandInHost.ClientId,
                ["redirect_uri"] = HostSettings.FieldRedirectUri,
                ["code"] = QueryHelpers.ParseQuery(location.Query)["code"].ToString(),
                ["code_verifier"] = Verifier,
            });
            Assert.Equal(HttpStatusCode.OK, status);
            var (refreshed, body) = await SignInStandInHost.TokenAsync(client, new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["client_id"] = SignInStandInHost.ClientId,
                ["refresh_token"] = exchanged!.Value.GetProperty("refresh_token").GetString()!,
                ["scope"] = "identity",
            });
            Assert.Equal(HttpStatusCode.OK, refreshed);
            return body!.Value.GetProperty("access_token").GetString()!;
        }

        /// <summary>
        /// The snapshots of contract.md §4's answers for <paramref name="email"/>, the clock first set back: the last
        /// one once the peer's hourly limit is reached, by code requests for other contacts until one is refused.
        /// </summary>
        public async Task<List<string>> SnapshotsAsync(string email)
        {
            clock.Now = new DateTimeOffset(2027, 1, 13, 10, 0, 0, TimeSpan.Zero);
            var snapshots = new List<string>();
            var page = await Browser.OpenAsync();
            snapshots.Add(page.Snapshot());
            snapshots.Add((await Browser.PostAsync(page.Fields("request", ("contact", email), ("cf-turnstile-response", "fail-the-same")))).Snapshot());
            var first = await RequestCodeAsync(email, Browser, page);
            snapshots.Add(first.Page.Snapshot());
            snapshots.Add((await Browser.PostAsync(page.Fields("request", ("contact", email), ("cf-turnstile-response", PassingToken())))).Snapshot());
            snapshots.Add((await Browser.PostAsync(first.Page.Fields("verify", ("code", Other(first.Code))))).Snapshot());
            clock.Advance(TimeSpan.FromMinutes(1));
            var second = await RequestCodeAsync(email, Browser, page);
            snapshots.Add((await Browser.PostAsync(first.Page.Fields("verify", ("code", first.Code))).ConfigureAwait(false)).Snapshot());
            clock.Advance(TimeSpan.FromMinutes(10));
            snapshots.Add((await Browser.PostAsync(second.Page.Fields("verify", ("code", second.Code)))).Snapshot());
            Page last = second.Page;
            for (var attempt = 0; attempt < 9; attempt++)
                last = await Browser.PostAsync(second.Page.Fields("verify", ("code", Other(second.Code))));
            snapshots.Add(last.Snapshot());
            var filled = false;
            for (var request = 0; request < 2 * 100 && !filled; request++)
            {
                var other = await Browser.PostAsync(page.Fields("request", ("contact", NewEmail()), ("cf-turnstile-response", PassingToken())));
                filled = other.Header("Retry-After") is not null;
            }

            Assert.True(filled, "The peer's hourly limit was never reached.");
            var limited = await Browser.PostAsync(page.Fields("request", ("contact", email), ("cf-turnstile-response", PassingToken())));
            Assert.Contains("Trop de demandes de code.", limited.Text, StringComparison.Ordinal);
            snapshots.Add(limited.Snapshot());
            return snapshots;
        }

        public Task<int> AccountsHoldingAsync(string email) =>
            CountAsync($"select count(*) from identity.contacts where normalized_value = '{email.ToUpperInvariant()}'");

        /// <summary>The contact's live code: whether used, and the consecutive failures.</summary>
        public Task<List<string>> ChallengeAsync(string email) =>
            ReadAsync($"select coalesce(live_used::text, '-') || '|' || consecutive_failures::text from identity.code_challenges where normalized_value = '{email.ToUpperInvariant()}'");

        public async Task<int> CountAsync(string sql) => int.Parse(Assert.Single(await ReadAsync($"select ({sql})::text")), System.Globalization.CultureInfo.InvariantCulture);

        public async Task<List<string>> ReadAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(database.Superuser);
            await connection.OpenAsync(Token);
            await using var command = new NpgsqlCommand(sql, connection);
            var rows = new List<string>();
            await using var reader = await command.ExecuteReaderAsync(Token);
            while (await reader.ReadAsync(Token))
                rows.Add(reader.GetString(0));
            return rows;
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(database.Superuser);
            await connection.OpenAsync(Token);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(Token);
        }

        public async ValueTask DisposeAsync()
        {
            client.Dispose();
            await host.DisposeAsync();
            await stub.DisposeAsync();
        }
    }

    private sealed record RequestedCode(Page Page, string Code, string Token);

    /// <summary>A browser on the pages: it opens the field client's authorization request and posts the forms.</summary>
    private sealed class PagesBrowser(HttpClient client)
    {
        public Action<HttpRequestMessage>? Extra { get; init; }

        /// <summary>Every answer this browser received, in order.</summary>
        public List<Page> Seen { get; } = [];

        public async Task<Page> OpenAsync()
        {
            var query = QueryString.Create(OAuth());
            return await SendAsync(new HttpRequestMessage(HttpMethod.Get, OpenIddictServer.AuthorizationPath + query));
        }

        public Task<Page> PostAsync(IEnumerable<KeyValuePair<string, string>> fields) =>
            SendAsync(new HttpRequestMessage(HttpMethod.Post, OpenIddictServer.AuthorizationPath) { Content = new FormUrlEncodedContent(fields) });

        private async Task<Page> SendAsync(HttpRequestMessage request)
        {
            using (request)
            {
                Extra?.Invoke(request);
                using var response = await client.SendAsync(request, Token);
                var body = await response.Content.ReadAsStringAsync(Token);
                var headers = response.Headers.Concat(response.Content.Headers)
                    .Select(header => KeyValuePair.Create(header.Key, string.Join(",", header.Value)))
                    .ToList();
                var page = new Page(response.StatusCode, headers, body, response.Headers.Location);
                Seen.Add(page);
                return page;
            }
        }

        private static Dictionary<string, string?> OAuth() => new()
        {
            ["response_type"] = "code",
            ["client_id"] = SignInStandInHost.ClientId,
            ["redirect_uri"] = HostSettings.FieldRedirectUri,
            ["scope"] = "offline_access api identity sync",
            ["state"] = State,
            ["code_challenge"] = Challenge(Verifier),
            ["code_challenge_method"] = "S256",
        };
    }

    /// <summary>An answer of the pages, with the hidden fields of its form.</summary>
    private sealed partial record Page(HttpStatusCode Status, List<KeyValuePair<string, string>> Headers, string Body, Uri? Location)
    {
        /// <summary>The hidden fields of each form of the page, in order.</summary>
        public List<List<KeyValuePair<string, string>>> Forms { get; init; } = [.. FormElement().Matches(Body)
            .Select(form => HiddenField().Matches(form.Value)
                .Select(match => KeyValuePair.Create(WebUtility.HtmlDecode(match.Groups["name"].Value), WebUtility.HtmlDecode(match.Groups["value"].Value)))
                .ToList())];

        /// <summary>The hidden fields of the page's first form.</summary>
        public List<KeyValuePair<string, string>> Hidden => Forms.FirstOrDefault() ?? [];

        /// <summary>The body with its character references decoded, as a browser shows it.</summary>
        public string Text => WebUtility.HtmlDecode(Body);

        public string? ContentType => Header("Content-Type");

        public string? Header(string name) =>
            Headers.Where(header => string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)).Select(header => header.Value).FirstOrDefault();

        /// <summary>
        /// The form of <paramref name="step"/> posted (the page's first form when none is of that step): its
        /// hidden fields but the step's own, then <paramref name="fields"/>, each replacing a hidden one of its name.
        /// </summary>
        public List<KeyValuePair<string, string>> Fields(string step, params (string Name, string Value)[] fields)
        {
            var form = Forms.FirstOrDefault(hidden => hidden.Any(field => field.Key == "step" && field.Value == step)) ?? Hidden;
            return
            [
                .. form.Where(field => field.Key is not "step" and not "creation" && fields.All(given => given.Name != field.Key)),
                KeyValuePair.Create("step", step),
                .. fields.Select(field => KeyValuePair.Create(field.Name, field.Value)),
            ];
        }

        /// <summary>The page, <paramref name="name"/> set to <paramref name="value"/> in every form.</summary>
        public Page With(string name, string value) => this with
        {
            Forms = [.. Forms.Select(form => form.Select(field => field.Key == name ? KeyValuePair.Create(name, value) : field).ToList())],
        };

        /// <summary>The page, <paramref name="name"/> removed from every form.</summary>
        public Page Without(string name) => this with { Forms = [.. Forms.Select(form => form.Where(field => field.Key != name).ToList())] };

        /// <summary>Status, every header (TestServer adds no Date) and the body.</summary>
        public string Snapshot() =>
            $"{(int)Status}\n{string.Join("\n", Headers.OrderBy(header => header.Key, StringComparer.Ordinal).Select(header => $"{header.Key}: {header.Value}"))}\n{Body}";

        [GeneratedRegex("<form [^>]*>.*?</form>", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
        private static partial Regex FormElement();

        [GeneratedRegex("<input type=\"hidden\" name=\"(?<name>[^\"]*)\" value=\"(?<value>[^\"]*)\"\\s*/?>", RegexOptions.CultureInvariant)]
        private static partial Regex HiddenField();
    }

    /// <summary>A failure OpenIddict's server throws once, when armed, as it processes the sign-in, after the sign-in changed rows.</summary>
    private sealed class FailOnce
    {
        public bool Armed { get; set; }

        public ValueTask HandleAsync()
        {
            if (!Armed)
                return ValueTask.CompletedTask;
            Armed = false;
            throw new InvalidOperationException("A failure after the sign-in changed rows.");
        }
    }

    /// <summary>The identity host in Development, in process, with its boundaries replaced.</summary>
    private sealed class PagesHost(
        string connectionString, ProviderStub stub, TimeProvider clock, bool messages, FailOnce? failure, bool siteKey, object? flowKeys)
        : WebApplicationFactory<Program>
    {
        /// <summary>The pages' flow protection port, internal to the module: a host given another's instance shares its keys.</summary>
        public static readonly Type FlowProtection =
            Type.GetType("SaasBtp.Identity.Features.Ports.ISignInFlowProtection, SaasBtp.Identity.Features", throwOnError: true)!;

        public SignInCodeRequestTests.CapturedLogs Logs { get; } = new();

        public IPAddress Peer { get; set; } = IPAddress.Parse("203.0.113.9");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            // Without Messages the whole group is left unset, as outside Production it may be.
            foreach (var (name, value) in HostSettings.Delivery().Where(setting => messages || !setting.Key.StartsWith("Messages__", StringComparison.Ordinal)))
                builder.UseSetting(name.Replace("__", ":", StringComparison.Ordinal), value);
            builder.UseSetting("Delivery:Twilio:BaseAddress", stub.Address.ToString());
            builder.UseSetting("Delivery:Resend:BaseAddress", stub.Address.ToString());
            builder.UseSetting("ConnectionStrings:SaasBtp", connectionString);
            builder.UseSetting("Turnstile:SecretKey", "fake-turnstile-secret");
            builder.UseSetting("Turnstile:Hostname", Hostname);
            if (siteKey)
                builder.UseSetting("Turnstile:SiteKey", SiteKey);
            builder.UseSetting("Contacts:Destinations:0", "+225");
            builder.UseSetting("Identity:FieldClient:RedirectUri", HostSettings.FieldRedirectUri);
            builder.UseSetting("Logging:LogLevel:OpenIddict", "Debug");

            builder.ConfigureLogging(logging => logging.AddProvider(Logs));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(clock);
                services.AddTransient<IStartupFilter>(_ => new PeerFilter(this));
                services.AddHttpClient("Siteverify").ConfigurePrimaryHttpMessageHandler(() => new FakeSiteverify());
                services.Remove(services.Single(service => service.ImplementationType?.FullName == "SaasBtp.Identity.Adapters.Scheduling.Scheduler"));
                if (flowKeys is not null)
                {
                    services.RemoveAll(FlowProtection);
                    services.AddSingleton(FlowProtection, flowKeys);
                }
                if (failure is not null)
                {
                    services.AddOpenIddict().AddServer(options => options.AddEventHandler<OpenIddictServerEvents.ProcessSignInContext>(handler => handler
                        .UseInlineHandler(_ => failure.HandleAsync())
                        .SetOrder(OpenIddictServerHandlers.AttachSignInParameters.Descriptor.Order + 1)));
                }
            });
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            var host = base.CreateHost(builder);
            var started = Logs;
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(Token);
            patience.CancelAfter(TimeSpan.FromSeconds(60));
            while (!started.Lines.Any(line => line.Message == HostSettings.FieldClientRegistered))
                Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token).GetAwaiter().GetResult();
            return host;
        }

        private sealed class PeerFilter(PagesHost host) : IStartupFilter
        {
            public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
            {
                app.Use((context, following) =>
                {
                    context.Connection.RemoteIpAddress = host.Peer;
                    return following(context);
                });
                next(app);
            };
        }
    }

    /// <summary>
    /// Siteverify, answering a token that begins <c>passnew</c> as passed for a new contact's code request, any other
    /// that begins <c>pass</c> as passed for a sign-in code request, any other as refused.
    /// </summary>
    private sealed class FakeSiteverify : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var form = await request.Content!.ReadAsStringAsync(cancellationToken);
            // A token beginning passnew is the second contact's widget's (#319), any other pass token the sign-in's.
            var action = form.Contains("response=passnew", StringComparison.Ordinal) ? "new_contact_code" : "sign_in_code";
            var answer = form.Contains("response=pass", StringComparison.Ordinal)
                ? $$"""{"success":true,"hostname":"{{Hostname}}","action":"{{action}}","error-codes":[]}"""
                : """{"success":false,"error-codes":["invalid-input-response"]}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }
}
