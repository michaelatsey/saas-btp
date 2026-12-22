using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// <c>POST /api/v1/sign-in/codes</c> through the identity host's real pipeline, in process, in
/// Development, on a migrated database (#395; contract.md §3.1, §4, §5, §7). Only the boundaries are
/// replaced, through public seams: the clock (<see cref="TimeProvider"/>), Siteverify's HTTP client (a
/// token beginning <c>pass</c> passes), the providers (<see cref="ProviderStub"/>, or a handler that
/// throws), and the peer's address (a startup filter, as <see cref="ClientAddressTests"/> does).
/// </summary>
/// <remarks>
/// Each test runs its own host, so that the per-IP limit, held in the host's memory, starts empty, on its
/// own UTC day, so that no other test's daily count is read, and with contacts of its own.
/// </remarks>
public sealed class SignInCodeRequestTests(SignInCodeRequestTests.Database database) : IClassFixture<SignInCodeRequestTests.Database>
{
    private const string Path = "/api/v1/sign-in/codes";

    private const string Hostname = "id.example.test";

    private const string ContactMessage = "The contact must be a mobile phone number or an e-mail address.";

    /// <summary>contract.md §7, the sign-in code's text, with <c>{nom}</c> the fake platform name.</summary>
    private static readonly Regex CodeMessage = new(
        @"^SaaS BTP : votre code est (?<code>\d{8})\. Il expire dans 10 minutes\. Ne le donnez à personne, opérateur compris\.$",
        RegexOptions.CultureInvariant);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// BP002-AC-06, the part #395 serves: asking for a code answers the same, header for header and byte
    /// for byte, whether or not an account holds the contact; first a 202, then the interval's 429.
    /// </summary>
    [Fact]
    public async Task BP002_AC_06_AskingForACodeAnswersTheSameWhetherOrNotAnAccountHoldsTheContact()
    {
        var clock = Clock(day: 1);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock);
        using var client = host.CreateClient();
        var (held, free) = (NewEmail(), NewEmail());
        await SeedAccountAsync(held);

        var first = (await SnapshotAsync(client, held), await SnapshotAsync(client, free));
        clock.Advance(TimeSpan.FromSeconds(1));
        var second = (await SnapshotAsync(client, held), await SnapshotAsync(client, free));

        Assert.Equal("202", first.Item1.Split('\n')[0]);
        Assert.Equal(first.Item1, first.Item2);
        Assert.StartsWith("429", second.Item1, StringComparison.Ordinal);
        Assert.Contains("Retry-After: 59", second.Item1, StringComparison.Ordinal);
        Assert.Equal(second.Item1, second.Item2);
        Assert.Equal(2, stub.Emails.Count);
    }

    /// <summary>
    /// BP002-AC-17: once 5 codes were asked within the hour, one more sends nothing and says when to ask
    /// again, the same whether or not an account holds the contact.
    /// </summary>
    [Fact]
    public async Task BP002_AC_17_TooManyCodesForOneContactSendNothingAndSayWhenTheSameWithOrWithoutAnAccount()
    {
        var clock = Clock(day: 2);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock);
        using var client = host.CreateClient();
        var (held, free) = (NewEmail(), NewEmail());
        await SeedAccountAsync(held);
        for (var code = 0; code < 5; code++)
        {
            Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, held));
            Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, free));
            clock.Advance(TimeSpan.FromMinutes(1));
        }

        var answers = (await SnapshotAsync(client, held), await SnapshotAsync(client, free));

        // The first code was sent 5 minutes ago: the hour ends in 55 minutes.
        Assert.StartsWith("429", answers.Item1, StringComparison.Ordinal);
        Assert.Contains("Retry-After: 3300", answers.Item1, StringComparison.Ordinal);
        Assert.Equal(answers.Item1, answers.Item2);
        Assert.Equal(10, stub.Emails.Count);
    }

    /// <summary>contract.md §7: the e-mail carries the code in the one text; the code, the contact and the token are in no log line.</summary>
    [Fact]
    public async Task TheCodeIsSentInTheContractsTextAndInNoLog()
    {
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, Clock(day: 3));
        using var client = host.CreateClient();
        var contact = NewEmail();
        var turnstile = PassingToken();

        using var response = await PostAsync(client, contact, turnstile);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
        var email = Assert.Single(stub.Emails);
        Assert.Equal([contact], email.To);
        // The code's line, then the notice every e-mail carries (contract.md §7).
        var match = CodeMessage.Match((email.Text ?? "").Split('\n')[0]);
        Assert.True(match.Success, email.Text);
        foreach (var value in new[] { match.Groups["code"].Value, contact, turnstile })
            Assert.DoesNotContain(host.Logs.Lines, line => line.Message.Contains(value, StringComparison.Ordinal));
    }

    /// <summary>
    /// Text that is not a contact, and an e-mail address over 254 code units as entered (ADR-ARCH-067):
    /// one with decomposed letters, on which Identity's normalizer throws from ASP.NET Core 10.0.16, its
    /// composed form short enough to be an address.
    /// </summary>
    public static TheoryData<string> UnusableContacts => new(
        "not a contact",
        $"awa@{string.Concat(Enumerable.Repeat("e\u0301", 130))}.ci");

    [Theory]
    [MemberData(nameof(UnusableContacts))]
    public async Task AnUnusableContactIs422WithTheOneMessageAndCountsNothing(string contact)
    {
        var clock = Clock(day: 4);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock);
        using var client = host.CreateClient();

        using var response = await PostAsync(client, contact, PassingToken());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        Assert.Equal([ContactMessage], body.RootElement.GetProperty("errors").GetProperty("contact").EnumerateArray().Select(message => message.GetString()));
        Assert.Equal(0, await CountAsync(clock));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task ABodyThatIsNotJsonIs400WithNoBody()
    {
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, Clock(day: 5));
        using var client = host.CreateClient();
        using var content = new StringContent("contact=x", Encoding.UTF8, "application/x-www-form-urlencoded");

        using var response = await client.PostAsync(new Uri(Path, UriKind.Relative), content, Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
    }

    /// <summary>A refused token is 403 and takes no permit: 100 of them leave the client address its 100 requests.</summary>
    [Fact]
    public async Task RefusedTokensAre403AndTakeNoPermitAndCountNothing()
    {
        var clock = Clock(day: 6);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock);
        using var client = host.CreateClient();
        var contact = NewEmail();

        for (var request = 0; request < 100; request++)
        {
            using var refused = await PostAsync(client, contact, $"fail-{Guid.NewGuid():N}");
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("The check failed. Try again.", (await ProblemAsync(refused)).GetProperty("title").GetString());
        }

        Assert.Equal(0, await CountAsync(clock));
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, contact));
        Assert.Equal(1, await CountAsync(clock));
    }

    /// <summary>A token that passed and took a permit is refused when it comes again (F6 of #270).</summary>
    [Fact]
    public async Task ATokenThatTookAPermitIsRefusedWhenReplayed()
    {
        var clock = Clock(day: 7);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock);
        using var client = host.CreateClient();
        var turnstile = PassingToken();

        using var first = await PostAsync(client, NewEmail(), turnstile);
        using var replayed = await PostAsync(client, NewEmail(), turnstile);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, replayed.StatusCode);
        Assert.Single(stub.Emails);
    }

    /// <summary>Two first requests for one contact at once: one code, one 429; the challenge's lock serializes them.</summary>
    [Fact]
    public async Task TwoConcurrentFirstRequestsSendOneCode()
    {
        var clock = Clock(day: 8);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock);
        using var client = host.CreateClient();
        var contact = NewEmail();

        var statuses = await Task.WhenAll(StatusAsync(client, contact), StatusAsync(client, contact));

        Assert.Equal([HttpStatusCode.Accepted, HttpStatusCode.TooManyRequests], statuses.Order());
        Assert.Single(stub.Emails);
        Assert.Equal(1, await CountAsync(clock));
    }

    /// <summary>
    /// O2, the per-IP limit's end the latest: the 100th permit with only the contact refusing answers the
    /// contact's 50 s, never the per-IP limit that granted it; the 101st, refused by both, answers the
    /// per-IP end. No message is sent but the first.
    /// </summary>
    [Fact]
    public async Task APerIpRefusalEndingAfterTheContactsAnswersThePerIpEnd()
    {
        var clock = Clock(day: 9);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock);
        using var client = host.CreateClient();
        var contact = NewEmail();
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, contact));
        for (var request = 2; request <= 99; request++)
            Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync(client, contact));
        clock.Advance(TimeSpan.FromSeconds(10));

        var hundredth = await SnapshotAsync(client, contact);
        var hundredAndFirst = await SnapshotAsync(client, contact);

        Assert.StartsWith("429", hundredth, StringComparison.Ordinal);
        Assert.Contains("Retry-After: 50\n", hundredth, StringComparison.Ordinal);
        Assert.StartsWith("429", hundredAndFirst, StringComparison.Ordinal);
        Assert.Contains("Retry-After: 3590\n", hundredAndFirst, StringComparison.Ordinal);
        Assert.Single(stub.Emails);
    }

    /// <summary>
    /// O2, the contact's end the latest: the per-IP limit refuses until its first permit is an hour old,
    /// the contact's hourly limit later still; the answer is the contact's end, and nothing is sent.
    /// </summary>
    [Fact]
    public async Task APerIpRefusalEndingBeforeTheContactsAnswersTheContactsEnd()
    {
        var clock = Clock(day: 10);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock);
        using var client = host.CreateClient();
        var (other, contact) = (NewEmail(), NewEmail());
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, other));
        for (var request = 2; request <= 95; request++)
            Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync(client, other));
        clock.Advance(TimeSpan.FromMinutes(30));
        for (var code = 0; code < 5; code++)
        {
            Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, contact));
            clock.Advance(TimeSpan.FromMinutes(1));
        }

        // Per-IP: refused until T + 60 min, 25 min from now; the contact: until T + 90 min, 55 min from now.
        var refused = await SnapshotAsync(client, contact);

        Assert.StartsWith("429", refused, StringComparison.Ordinal);
        Assert.Contains("Retry-After: 3300\n", refused, StringComparison.Ordinal);
        Assert.Equal(6, stub.Emails.Count);
    }

    /// <summary>At the route's ceiling a new contact is refused until midnight UTC; a contact the interval also refuses, the later of the two.</summary>
    [Fact]
    public async Task AtTheCeilingARequestIsRefusedUntilMidnight()
    {
        var clock = Clock(day: 11);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock, settings: new() { ["CodeCeilings:Email"] = "2" });
        using var client = host.CreateClient();
        var (first, second) = (NewEmail(), NewEmail());
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, first));
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, second));

        var fresh = await SnapshotAsync(client, NewEmail());
        var withInterval = await SnapshotAsync(client, second);

        // 10:00 UTC: midnight is 14 hours away.
        Assert.Contains("Retry-After: 50400\n", fresh, StringComparison.Ordinal);
        Assert.Contains("Retry-After: 50400\n", withInterval, StringComparison.Ordinal);
        Assert.Equal(2, stub.Emails.Count);
        Assert.Equal(2, await CountAsync(clock));
    }

    /// <summary>
    /// A definite refusal by the provider withdraws only the unsent code: 500 with no body; the code it
    /// replaced is live again and used, so answered expired; a new request is accepted at once.
    /// </summary>
    [Fact]
    public async Task ADefiniteRefusalWithdrawsTheUnsentCodeAndKeepsTheReplacedOneVoided()
    {
        var clock = Clock(day: 12);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock);
        using var client = host.CreateClient();
        var contact = NewEmail();
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, contact));
        var firstHash = Assert.Single(await ChallengeAsync(contact)).Split('|')[0];
        clock.Advance(TimeSpan.FromMinutes(1));
        stub.Answer(_ => new StubAnswer(400, """{"name":"validation_error","message":"refused"}"""));

        using var refused = await PostAsync(client, contact, PassingToken());

        Assert.Equal(HttpStatusCode.InternalServerError, refused.StatusCode);
        Assert.Empty(await refused.Content.ReadAsByteArrayAsync(Token));
        Assert.Equal([$"{firstHash}|true|[]"], await ChallengeAsync(contact));
        Assert.Equal(2, await CountAsync(clock));

        stub.Answer(ProviderStub.DefaultAnswer);
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, contact));
    }

    /// <summary>
    /// Twilio did not process a request it answered 429 (#489): the unsent code is withdrawn, 500 with no body, no code
    /// is in force, and a new request is accepted at once.
    /// </summary>
    [Fact]
    public async Task Issue489_ACodeTwilioAnswers429IsWithdrawnAndDelaysNoOther()
    {
        var phone = ContactAdditionTests.Phone();
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, Clock(day: 30));
        using var client = host.CreateClient();
        stub.Answer(_ => new StubAnswer(429, """{"code":20429,"message":"Too Many Requests","status":429}"""));

        using var refused = await PostAsync(client, phone, PassingToken());

        Assert.Equal(HttpStatusCode.InternalServerError, refused.StatusCode);
        Assert.Empty(await refused.Content.ReadAsByteArrayAsync(Token));
        Assert.Single(stub.Sms);
        Assert.Equal(["-|-|[]"], await ChallengeAsync(phone));

        stub.Answer(ProviderStub.DefaultAnswer);
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, phone));
    }

    /// <summary>An unavailable provider keeps the new code, which may have been sent: 500, then the interval refuses.</summary>
    [Fact]
    public async Task AnUnavailableProviderKeepsTheNewCode()
    {
        var clock = Clock(day: 13);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock);
        using var client = host.CreateClient();
        var contact = NewEmail();
        stub.Answer(_ => new StubAnswer(503));

        using var unavailable = await PostAsync(client, contact, PassingToken());

        Assert.Equal(HttpStatusCode.InternalServerError, unavailable.StatusCode);
        Assert.Empty(await unavailable.Content.ReadAsByteArrayAsync(Token));
        Assert.Matches(@"^.+\|false\|\[\]$", Assert.Single(await ChallengeAsync(contact)));
        stub.Answer(ProviderStub.DefaultAnswer);
        Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync(client, contact));
    }

    /// <summary>
    /// O4: a send that throws once the code's transaction committed is answered as Unavailable (the
    /// maintainer's direction on #395): an empty 500, the new code still live, the day counted once.
    /// </summary>
    [Fact]
    public async Task ASendThatThrowsAfterTheCommitKeepsTheCodeLiveAndCountsOnce()
    {
        var clock = Clock(day: 14);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock, configure: services =>
            services.AddHttpClient("Delivery.Resend").ConfigurePrimaryHttpMessageHandler(() => new ThrowingHandler()));
        using var client = host.CreateClient();
        var contact = NewEmail();

        using var response = await PostAsync(client, contact, PassingToken());

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
        Assert.Matches(@"^.+\|false\|\[\]$", Assert.Single(await ChallengeAsync(contact)));
        Assert.Equal(1, await CountAsync(clock));
        var error = Assert.Single(host.Logs.SignInCode, line => line.Level == LogLevel.Error);
        Assert.Equal("Sign-in code request failed, answered 500: InvalidOperationException", error.Message);
    }

    /// <summary>
    /// O3: the clock steps back across midnight once the day's row is held: an empty 500, nothing sent,
    /// no challenge committed and no count changed. The row is held by another transaction, so that the
    /// request waits on it; the clock is stepped back while it waits.
    /// </summary>
    [Fact]
    public async Task AClockSteppingBackAcrossMidnightOnceTheDayIsHeldCommitsNothing()
    {
        var midnight = new DateTimeOffset(2027, 1, 16, 0, 0, 0, TimeSpan.Zero);
        var clock = new SettableClock(midnight.AddMilliseconds(500));
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock);
        using var client = host.CreateClient();
        var contact = NewEmail();

        await using var connection = new NpgsqlConnection(database.Superuser);
        await connection.OpenAsync(Token);
        await using (var insert = new NpgsqlCommand(
            "insert into identity.daily_code_counts (route, day, code_count) values ('email', @day, 0) on conflict do nothing", connection))
        {
            insert.Parameters.AddWithValue("day", DateOnly.FromDateTime(midnight.UtcDateTime));
            await insert.ExecuteNonQueryAsync(Token);
        }

        await using var transaction = await connection.BeginTransactionAsync(Token);
        await using (var hold = new NpgsqlCommand("select code_count from identity.daily_code_counts where route = 'email' and day = @day for update", connection, transaction))
        {
            hold.Parameters.AddWithValue("day", DateOnly.FromDateTime(midnight.UtcDateTime));
            await hold.ExecuteScalarAsync(Token);
        }

        var request = PostAsync(client, contact, PassingToken());
        await WaitUntilTheDayIsAwaitedAsync();
        clock.Now = midnight.AddSeconds(-1);
        await transaction.CommitAsync(Token);
        using var response = await request;

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));
        Assert.Empty(stub.Requests);
        Assert.Empty(await ChallengeAsync(contact));
        // The day the request began on and the day the clock stepped back to: neither counted.
        Assert.Equal(["0"], await ReadAsync(
            "select coalesce(sum(code_count), 0)::text from identity.daily_code_counts where route = 'email' and day in (@before, @day)",
            ("before", DateOnly.FromDateTime(midnight.UtcDateTime).AddDays(-1)),
            ("day", DateOnly.FromDateTime(midnight.UtcDateTime))));
    }

    /// <summary>
    /// A client that goes away once the code is recorded leaves the request to finish on the host's
    /// cancellation: the e-mail is sent, the code stays live, and no failure is logged.
    /// </summary>
    [Fact]
    public async Task AClientGoneOnceTheCodeIsRecordedLeavesTheSendToFinish()
    {
        var clock = Clock(day: 17);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock);
        using var client = host.CreateClient();
        var contact = NewEmail();
        stub.Answer(request => ProviderStub.DefaultAnswer(request) with { Delay = TimeSpan.FromSeconds(1) });
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var request = SendAsync(client, contact, PassingToken(), gone.Token);
        await WaitUntilAsync(() => stub.Requests.Count == 1);
        await gone.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        await Task.Delay(TimeSpan.FromSeconds(2), Token);

        Assert.Single(stub.Emails);
        Assert.Matches(@"^.+\|false\|\[\]$", Assert.Single(await ChallengeAsync(contact)));
        Assert.Equal(1, await CountAsync(clock));
        Assert.DoesNotContain(host.Logs.SignInCode, line => line.Level >= LogLevel.Error);
    }

    /// <summary>
    /// BP002-AC-06 for a Turnstile refusal (#395 Done when item 1; diff review C1, X1): a refused token is
    /// answered the same whole 403 whether or not an account holds the contact.
    /// </summary>
    [Fact]
    public async Task BP002_AC_06_ARefusedTokenAnswersTheSameWhetherOrNotAnAccountHoldsTheContact()
    {
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, Clock(day: 18));
        using var client = host.CreateClient();
        var (held, free) = (NewEmail(), NewEmail());
        await SeedAccountAsync(held);

        var answers = (await SnapshotAsync(client, held, RefusedToken()), await SnapshotAsync(client, free, RefusedToken()));

        Assert.StartsWith("403", answers.Item1, StringComparison.Ordinal);
        Assert.Equal(answers.Item1, answers.Item2);
        Assert.Empty(stub.Requests);
    }

    /// <summary>
    /// BP002-AC-06 for the per-IP 429 (#395 Done when items 1 and 4; diff review C1, X1): once the address
    /// has taken its 100 permits, a contact an account holds and a fresh one get the same whole answer.
    /// </summary>
    [Fact]
    public async Task BP002_AC_06_ThePerIpRefusalAnswersTheSameWhetherOrNotAnAccountHoldsTheContact()
    {
        var clock = Clock(day: 19);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock);
        using var client = host.CreateClient();
        var (other, held, free) = (NewEmail(), NewEmail(), NewEmail());
        await SeedAccountAsync(held);
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, other));
        for (var request = 2; request <= 100; request++)
            Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync(client, other));

        var answers = (await SnapshotAsync(client, held), await SnapshotAsync(client, free));

        Assert.StartsWith("429", answers.Item1, StringComparison.Ordinal);
        Assert.Contains("Retry-After: 3600\n", answers.Item1, StringComparison.Ordinal);
        Assert.Equal(answers.Item1, answers.Item2);
        Assert.Single(stub.Emails);
        Assert.Equal(1, await CountAsync(clock));
    }

    /// <summary>
    /// BP002-AC-06 for the ceiling's 429 (#395 Done when items 1 and 4; diff review C1, X1): at the route's
    /// ceiling, a contact an account holds and a fresh one get the same whole answer, until midnight.
    /// </summary>
    [Fact]
    public async Task BP002_AC_06_TheCeilingsRefusalAnswersTheSameWhetherOrNotAnAccountHoldsTheContact()
    {
        var clock = Clock(day: 20);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock, settings: new() { ["CodeCeilings:Email"] = "2" });
        using var client = host.CreateClient();
        var (held, free) = (NewEmail(), NewEmail());
        await SeedAccountAsync(held);
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, NewEmail()));
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, NewEmail()));

        var answers = (await SnapshotAsync(client, held), await SnapshotAsync(client, free));

        Assert.StartsWith("429", answers.Item1, StringComparison.Ordinal);
        Assert.Contains("Retry-After: 50400\n", answers.Item1, StringComparison.Ordinal);
        Assert.Equal(answers.Item1, answers.Item2);
        Assert.Equal(2, stub.Emails.Count);
        Assert.Equal(2, await CountAsync(clock));
    }

    /// <summary>
    /// BP002-AC-06 for a lock's 429 (#395 Done when item 1; diff review X1): a contact locked after wrong
    /// codes (ADR-ARCH-047), held by an account or not, gets the same whole answer until the lock ends. The
    /// lock is seeded on the challenge's row, since entering codes is not this issue's endpoint.
    /// </summary>
    [Fact]
    public async Task BP002_AC_06_ALocksRefusalAnswersTheSameWhetherOrNotAnAccountHoldsTheContact()
    {
        var clock = Clock(day: 21);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock);
        using var client = host.CreateClient();
        var (held, free) = (NewEmail(), NewEmail());
        await SeedAccountAsync(held);
        await SeedLockAsync(held, clock.Now.AddMinutes(15));
        await SeedLockAsync(free, clock.Now.AddMinutes(15));

        var answers = (await SnapshotAsync(client, held), await SnapshotAsync(client, free));

        Assert.StartsWith("429", answers.Item1, StringComparison.Ordinal);
        Assert.Contains("Retry-After: 900\n", answers.Item1, StringComparison.Ordinal);
        Assert.Equal(answers.Item1, answers.Item2);
        Assert.Empty(stub.Requests);
        Assert.Equal(0, await CountAsync(clock));
    }

    /// <summary>
    /// #395 Done when item 5 through the host (diff review X2): after a missing, invalid or repeated token,
    /// or with Siteverify failing, the request is 403, no message is sent, the ceiling's count is unchanged,
    /// and an immediate request for the same contact with a valid token is answered 202.
    /// </summary>
    [Theory]
    [InlineData("missing", 22)]
    [InlineData("invalid", 23)]
    [InlineData("repeated", 24)]
    [InlineData("siteverify failing", 25)]
    public async Task ARefusedTokenSendsAndCountsNothingAndLeavesTheContactFree(string cause, int day)
    {
        var clock = Clock(day);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock);
        using var client = host.CreateClient();
        var contact = NewEmail();
        var token = cause switch
        {
            "invalid" => RefusedToken(),
            "siteverify failing" => $"down-{Guid.NewGuid():N}",
            _ => PassingToken(),
        };
        if (cause == "repeated")
        {
            // The token passes and is accepted once, for another contact.
            using var first = await PostAsync(client, NewEmail(), token);
            Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        }

        var (sent, counted) = (stub.Requests.Count, await CountAsync(clock));

        using (var refused = cause == "missing"
                   ? await client.PostAsync(new Uri(Path, UriKind.Relative), JsonContent.Create(new { contact }), Token)
                   : await PostAsync(client, contact, token))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("The check failed. Try again.", (await ProblemAsync(refused)).GetProperty("title").GetString());
        }

        Assert.Equal(sent, stub.Requests.Count);
        Assert.Equal(counted, await CountAsync(clock));
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, contact));
        Assert.Equal(sent + 1, stub.Requests.Count);
    }

    /// <summary>
    /// The ceiling reached, and the per-IP limit ending after midnight (#395 Done when item 4, "or until a
    /// later end of another limit that also refuses the request"; diff review, non-blocking): the answer is
    /// the per-IP end, not the midnight.
    /// </summary>
    [Fact]
    public async Task AtTheCeilingALaterEndOfAnotherRefusingLimitIsAnswered()
    {
        var clock = new SettableClock(new DateTimeOffset(2027, 1, 26, 23, 30, 0, TimeSpan.Zero));
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock, settings: new() { ["CodeCeilings:Email"] = "1" });
        using var client = host.CreateClient();
        var contact = NewEmail();
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, contact));
        for (var request = 2; request <= 100; request++)
            Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync(client, contact));

        // The ceiling refuses until midnight, 30 minutes away; the per-IP limit until 00:30, an hour away.
        var refused = await SnapshotAsync(client, NewEmail());

        Assert.StartsWith("429", refused, StringComparison.Ordinal);
        Assert.Contains("Retry-After: 3600\n", refused, StringComparison.Ordinal);
        Assert.Single(stub.Emails);
    }

    /// <summary>
    /// contract.md §7 on the SMS route (#395 Done when item 8; diff review X3): the SMS to the normalized
    /// number carries the code in the one text, the sms route is counted once, and neither the code, the
    /// number nor the token is in any log line.
    /// </summary>
    [Fact]
    public async Task TheCodeIsSentBySmsInTheContractsTextAndInNoLog()
    {
        const string phone = "+2250747318432";
        var clock = Clock(day: 27);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock);
        using var client = host.CreateClient();
        var turnstile = PassingToken();

        using var response = await PostAsync(client, "+225 07 47 31 84 32", turnstile);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var sms = Assert.Single(stub.Sms);
        Assert.Empty(stub.Emails);
        Assert.Equal(phone, sms.To);
        var match = CodeMessage.Match((sms.Body ?? "").Split('\n')[0]);
        Assert.True(match.Success, sms.Body);
        Assert.Equal(1, await CountAsync(clock, "sms"));
        Assert.Equal(0, await CountAsync(clock));
        foreach (var value in new[] { match.Groups["code"].Value, phone, turnstile })
            Assert.DoesNotContain(host.Logs.Lines, line => line.Message.Contains(value, StringComparison.Ordinal));
    }

    /// <summary>
    /// X4, the maintainer's arbitration on the pull request (#395 Done when item 4): the per-IP limit and the
    /// ceiling both refuse, the contact's own limits grant, and the per-IP limit ends before midnight UTC:
    /// the answer is the ceiling's midnight, nothing is sent and nothing counted.
    /// </summary>
    [Fact]
    public async Task APerIpRefusalEndingBeforeTheCeilingsMidnightAnswersTheMidnight()
    {
        var clock = Clock(day: 28);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock, settings: new() { ["CodeCeilings:Email"] = "1" });
        using var client = host.CreateClient();
        var other = NewEmail();
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, other));
        for (var request = 2; request <= 100; request++)
            Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync(client, other));

        // A contact no limit of its own refuses. The per-IP limit refuses until 11:00, an hour away; the
        // ceiling, reached, until midnight, 14 hours away.
        var refused = await SnapshotAsync(client, NewEmail());

        Assert.StartsWith("429", refused, StringComparison.Ordinal);
        Assert.Contains("Retry-After: 50400\n", refused, StringComparison.Ordinal);
        Assert.Single(stub.Emails);
        Assert.Equal(1, await CountAsync(clock));
    }

    /// <summary>
    /// X5, the maintainer's arbitration on the pull request (#395 Done when item 7 and the maintainer's
    /// direction): the day's count write fails after the code's unit of work has flushed the real challenge
    /// write. A trigger on the day's row raises SQLSTATE XC001 only when it sees the challenge already
    /// rewritten in the same transaction (XC000 otherwise), so the logged class proves the flush came first.
    /// The answer is an empty 500; nothing is sent; the challenge and the count are as before; the token's
    /// acceptance and the per-IP permit, committed before that unit of work, are kept.
    /// </summary>
    [Fact]
    public async Task ACountWriteFailingAfterTheChallengeIsFlushedCommitsNothingAndKeepsTheTokenAndThePermit()
    {
        var clock = Clock(day: 29);
        var day = DateOnly.FromDateTime(clock.Now.UtcDateTime);
        await using var stub = await ProviderStub.StartAsync(Token);
        await using var host = Host(stub, clock);
        using var client = host.CreateClient();
        var contact = NewEmail();

        // Permit 1: the first code. Permits 2 to 98: refused by the contact's interval.
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, contact));
        var before = Assert.Single(await ChallengeAsync(contact));
        var firstHash = before.Split('|')[0];
        for (var request = 2; request <= 98; request++)
            Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync(client, contact));
        clock.Advance(CodeChallengeInterval);

        var turnstile = PassingToken();
        await FailTheCountWriteAsync(contact, firstHash, day);
        try
        {
            // Permit 99: the code's unit of work rewrites the challenge, then the count's write fails.
            using var failed = await PostAsync(client, contact, turnstile);

            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.Empty(await failed.Content.ReadAsByteArrayAsync(Token));
            var error = Assert.Single(host.Logs.SignInCode, line => line.Level == LogLevel.Error);
            Assert.Contains("SQLSTATE XC001", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            await DropTheCountWriteFailureAsync(day);
        }

        Assert.Single(stub.Emails);
        Assert.Equal([before], await ChallengeAsync(contact));
        Assert.Equal(1, await CountAsync(clock));

        // The token's acceptance was kept: the same token is refused, and takes no permit.
        using (var replayed = await PostAsync(client, contact, turnstile))
            Assert.Equal(HttpStatusCode.Forbidden, replayed.StatusCode);

        // The permit was kept: permit 100 is the last; the 101st request is refused by the per-IP limit,
        // whose first permit was taken a minute ago.
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(client, contact));
        var refused = await SnapshotAsync(client, NewEmail());
        Assert.StartsWith("429", refused, StringComparison.Ordinal);
        Assert.Contains("Retry-After: 3540\n", refused, StringComparison.Ordinal);
    }

    /// <summary>A host without persistence answers 500 with no body: the handler is resolved inside the boundary.</summary>
    [Fact]
    public async Task AHostWithoutPersistenceAnswers500WithNoBody()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        using var host = await IsolatedHost.StartAsync("Development", timeout.Token);
        using var client = new HttpClient { BaseAddress = host.Address };

        using var response = await client.PostAsync(
            new Uri(Path, UriKind.Relative), JsonContent.Create(new { contact = NewEmail(), turnstileToken = PassingToken() }), timeout.Token);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(timeout.Token));
    }

    private CodeRequestHost Host(
        ProviderStub stub, TimeProvider clock, Dictionary<string, string>? settings = null, Action<IServiceCollection>? configure = null) =>
        new(database.Identity, stub, clock, settings ?? [], configure);

    private static SettableClock Clock(int day) => new(new DateTimeOffset(2027, 1, day, 10, 0, 0, TimeSpan.Zero));

    private static string NewEmail() => $"awa.{Guid.NewGuid():N}@example.ci";

    private static string PassingToken() => $"pass-{Guid.NewGuid():N}";

    private static string RefusedToken() => $"fail-{Guid.NewGuid():N}";

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string contact, string turnstileToken) =>
        SendAsync(client, contact, turnstileToken, Token);

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string contact, string turnstileToken, CancellationToken cancellationToken) =>
        client.PostAsync(new Uri(Path, UriKind.Relative), JsonContent.Create(new { contact, turnstileToken }), cancellationToken);

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, string contact)
    {
        using var response = await PostAsync(client, contact, PassingToken());
        return response.StatusCode;
    }

    /// <summary>
    /// The whole response as text: status, every header but none (TestServer adds no Date), and the body,
    /// with a problem's <c>traceId</c>, which differs for every request, removed.
    /// </summary>
    private static async Task<string> SnapshotAsync(HttpClient client, string contact, string? turnstileToken = null)
    {
        using var response = await PostAsync(client, contact, turnstileToken ?? PassingToken());
        var text = new StringBuilder().Append((int)response.StatusCode).Append('\n');
        foreach (var header in response.Headers.Concat(response.Content.Headers).OrderBy(header => header.Key, StringComparer.Ordinal))
            text.Append(header.Key).Append(": ").Append(string.Join(",", header.Value)).Append('\n');

        var body = await response.Content.ReadAsStringAsync(Token);
        if (body.Length > 0)
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject();
            node.Remove("traceId");
            body = node.ToJsonString();
        }

        return text.Append(body).ToString();
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return document.RootElement.Clone();
    }

    private Task<Guid> SeedAccountAsync(string email) =>
        IdentityAccounts.SeedAsync(database.Superuser, DateTimeOffset.UtcNow, new SeededContact("email", email, email.ToUpperInvariant()));

    private async Task<int> CountAsync(SettableClock clock, string route = "email") =>
        int.Parse(
            Assert.Single(await ReadAsync(
                "select coalesce(sum(code_count), 0)::text from identity.daily_code_counts where route = @route and day = @day",
                ("route", route),
                ("day", DateOnly.FromDateTime(clock.Now.UtcDateTime)))),
            System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A challenge for <paramref name="email"/> with no code, locked until <paramref name="until"/>, written as the repository writes one.</summary>
    private async Task SeedLockAsync(string email, DateTimeOffset until)
    {
        await using var connection = new NpgsqlConnection(database.Superuser);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(
            """
            insert into identity.code_challenges
              (id, normalized_value, live_hash, live_sent_at, live_used, replaced_codes, consecutive_failures, locked_until, aggregate_version)
            values (@id, @value, null, null, null, '[]'::jsonb, 0, @until, 1)
            """,
            connection);
        command.Parameters.AddWithValue("id", Guid.CreateVersion7());
        command.Parameters.AddWithValue("value", email.ToUpperInvariant());
        command.Parameters.AddWithValue("until", until);
        await command.ExecuteNonQueryAsync(Token);
    }

    /// <summary>The interval between two codes for one contact (ADR-ARCH-046).</summary>
    private static readonly TimeSpan CodeChallengeInterval = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Makes every write of the email route's count of <paramref name="day"/> fail, raising XC001 when the
    /// contact's challenge no longer holds <paramref name="firstHash"/> as its live code within the writing
    /// transaction, XC000 otherwise.
    /// </summary>
    private Task FailTheCountWriteAsync(string contact, string firstHash, DateOnly day) =>
        ExecuteAsSuperuserAsync(
            $"""
            create function identity.test_fail_count_{day:yyyyMMdd}() returns trigger language plpgsql as $function$
            begin
              if exists (select 1 from identity.code_challenges
                         where normalized_value = '{contact.ToUpperInvariant()}' and live_hash is distinct from '{firstHash}') then
                raise exception 'the count write failed after the challenge was rewritten' using errcode = 'XC001';
              end if;
              raise exception 'the count write failed before the challenge was rewritten' using errcode = 'XC000';
            end
            $function$;
            create trigger test_fail_count_{day:yyyyMMdd} before update on identity.daily_code_counts for each row
              when (new.route = 'email' and new.day = date '{day:yyyy-MM-dd}' and new.code_count <> old.code_count)
              execute function identity.test_fail_count_{day:yyyyMMdd}();
            """);

    private Task DropTheCountWriteFailureAsync(DateOnly day) =>
        ExecuteAsSuperuserAsync(
            $"""
            drop trigger if exists test_fail_count_{day:yyyyMMdd} on identity.daily_code_counts;
            drop function if exists identity.test_fail_count_{day:yyyyMMdd}();
            """);

    private async Task ExecuteAsSuperuserAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(database.Superuser);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Token);
    }

    /// <summary>The contact's challenge: live hash, whether used, the replaced codes.</summary>
    private Task<List<string>> ChallengeAsync(string contact) =>
        ReadAsync(
            "select coalesce(live_hash, '-') || '|' || coalesce(live_used::text, '-') || '|' || replaced_codes::text from identity.code_challenges where normalized_value = @value",
            ("value", contact.ToUpperInvariant()));

    private async Task<List<string>> ReadAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(database.Superuser);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);

        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Token);
        while (await reader.ReadAsync(Token))
            rows.Add(reader.GetString(0));

        return rows;
    }

    private Task WaitUntilTheDayIsAwaitedAsync() =>
        WaitUntilAsync(async () => (await ReadAsync(
            "select count(*)::text from pg_stat_activity where wait_event_type = 'Lock' and query like '%daily_code_counts%for update%'")) is ["1"]);

    private static Task WaitUntilAsync(Func<bool> condition) => WaitUntilAsync(() => Task.FromResult(condition()));

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!await condition())
            await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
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

    /// <summary>A clock that may be set to any instant, an earlier one included.</summary>
    internal sealed class SettableClock(DateTimeOffset now) : TimeProvider
    {
        private long _ticks = now.UtcTicks;

        public DateTimeOffset Now
        {
            get => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
            set => Interlocked.Exchange(ref _ticks, value.UtcTicks);
        }

        public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>The identity host in Development, in process, on the class's database, with its boundaries replaced.</summary>
    private sealed class CodeRequestHost(
        string connectionString, ProviderStub stub, TimeProvider clock, Dictionary<string, string> settings, Action<IServiceCollection>? configure)
        : WebApplicationFactory<Program>
    {
        public CapturedLogs Logs { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            foreach (var (name, value) in HostSettings.Delivery())
                builder.UseSetting(name.Replace("__", ":", StringComparison.Ordinal), value);
            builder.UseSetting("Delivery:Twilio:BaseAddress", stub.Address.ToString());
            builder.UseSetting("Delivery:Resend:BaseAddress", stub.Address.ToString());
            builder.UseSetting("ConnectionStrings:SaasBtp", connectionString);
            builder.UseSetting("Turnstile:SecretKey", "fake-turnstile-secret");
            builder.UseSetting("Turnstile:Hostname", Hostname);
            builder.UseSetting("Contacts:Destinations:0", "+225");
            builder.UseSetting("Identity:FieldClient:RedirectUri", HostSettings.FieldRedirectUri);
            foreach (var (name, value) in settings)
                builder.UseSetting(name, value);

            builder.ConfigureLogging(logging => logging.AddProvider(Logs));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(clock);
                services.AddTransient<IStartupFilter, Peer>();
                services.AddHttpClient("Siteverify").ConfigurePrimaryHttpMessageHandler(() => new FakeSiteverify());
                configure?.Invoke(services);
            });
        }

        /// <summary>Gives every request the same peer address, before the host's pipeline.</summary>
        private sealed class Peer : IStartupFilter
        {
            public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
            {
                app.Use((context, following) =>
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
                    return following(context);
                });
                next(app);
            };
        }
    }

    /// <summary>
    /// Siteverify, answering a token that begins <c>pass</c> as passed for the code request's action, one
    /// that begins <c>down</c> with 503 (Siteverify failing), any other as refused.
    /// </summary>
    private sealed class FakeSiteverify : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var form = await request.Content!.ReadAsStringAsync(cancellationToken);
            if (form.Contains("response=down", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

            var passes = form.Contains("response=pass", StringComparison.Ordinal);
            var answer = passes
                ? $$"""{"success":true,"hostname":"{{Hostname}}","action":"sign_in_code","error-codes":[]}"""
                : """{"success":false,"error-codes":["invalid-input-response"]}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>A provider's handler that throws an exception no adapter reads as a transport failure.</summary>
    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A defect in the send.");
    }

    /// <summary>Every log line the host writes, with its category, its level and its formatted message.</summary>
    internal sealed class CapturedLogs : ILoggerProvider
    {
        private const string SignInCodeCategory = "SaasBtp.Identity.Features.SignIn.";

        private readonly ConcurrentQueue<(string Category, LogLevel Level, string Message)> _lines = new();

        public IReadOnlyList<(string Category, LogLevel Level, string Message)> Lines => [.. _lines];

        /// <summary>The lines of the code request's endpoint and handler.</summary>
        public IReadOnlyList<(string Category, LogLevel Level, string Message)> SignInCode =>
            [.. _lines.Where(line => line.Category.StartsWith(SignInCodeCategory, StringComparison.Ordinal))];

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _lines);

        public void Dispose()
        {
        }

        private sealed class Logger(string category, ConcurrentQueue<(string, LogLevel, string)> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                lines.Enqueue((category, logLevel, formatter(state, exception)));
        }
    }
}
