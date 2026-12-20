using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Npgsql;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>An assisted recovery pending (TSK-9; #286) where the sign-in pages are needed: every means is suspended.</summary>
public sealed partial class SignInPagesTests
{
    /// <summary>
    /// BP002-AC-53, the outcome: while the assisted recovery naming P1 is pending, P1's correct code signs nobody in: the
    /// page asks for a contact again, with none of a refused code's texts, no session begins and the code is not used, so that
    /// it can stop the recovery. The text that says the contact is suspended is the sign-in pages' (#331).
    /// </summary>
    [Fact]
    public async Task BP002_AC_53_DuringTheDelayACorrectCodeOfTheFormerContactSignsNobodyIn()
    {
        await using var run = await RunAsync(day: 29);
        var (p1, p2) = (Number("+2250759"), Number("+2250760"));
        var account = await IdentityAccounts.SeedAsync(run.Superuser, DateTimeOffset.UtcNow, new SeededContact("phone", p1, p1));
        await AssistAsync(run, p1, p2);
        await ContactAdditionTests.Bench.UntilAsync(() => run.Stub.Sms.Any(sms => sms.To == p1));

        var code = await run.RequestCodeAsync(p1);
        var answer = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));

        Assert.Null(answer.Location);
        Assert.Contains("data-action=\"sign_in_code\"", answer.Body, StringComparison.Ordinal);
        Assert.All(["Le code est incorrect", "Le code a expiré", "Trop de codes incorrects"], text => Assert.DoesNotContain(text, answer.Text, StringComparison.Ordinal));
        Assert.Equal(0, await CountAsync(run, "select count(*) from identity.authorizations where subject = @id::text and status = 'valid'", account));
        Assert.Equal(["false|0"], await run.ChallengeAsync(p1));
    }

    /// <summary>
    /// BP002-AC-54, the sign-ins: the assisted recovery of an account that holds P1 and E1 is stopped from E1's notice with the
    /// code sent to E1; P1 and E1 each sign in to the account again, which still holds those two only, and P2 does not.
    /// </summary>
    [Fact]
    public async Task BP002_AC_54_OnceStoppedEachContactSignsInAgain()
    {
        await using var run = await RunAsync(day: 28);
        var (e1, p1, p2) = (Run.NewEmail(), Number("+2250759"), Number("+2250760"));
        var account = await run.SeedAsync(e1, p1);
        await AssistAsync(run, p1, p2);
        await ContactAdditionTests.Bench.UntilAsync(() => run.Stub.Emails.Any(email => email.To.Contains(e1)));
        var secret = StopLinkText().Match(Assert.Single(run.Stub.Emails, email => email.To.Contains(e1)).Text!).Groups[1].Value;

        Assert.Equal("code_sent", await StopAsync("/stop/code", new { secret }));
        var code = AssistedCode().Match(run.Stub.Emails.Last(email => email.To.Contains(e1)).Text!).Value;
        Assert.Equal("stopped", await StopAsync("/stop", new { secret, code }));

        run.Clock.Advance(TimeSpan.FromMinutes(2));
        foreach (var contact in new[] { p1, e1 })
        {
            var browser = new PagesBrowser(run.Client);
            var signingIn = await run.RequestCodeAsync(contact, browser);
            var location = Run.AssertRedirect(await browser.PostAsync(signingIn.Page.Fields("verify", ("code", signingIn.Code))));
            Assert.Equal(account.ToString("D"), await run.ExchangeAsync(location));
        }

        Assert.Equal(2, await CountAsync(run, "select count(*) from identity.contacts where account_id = @id", account));
        Assert.Equal(0, await CountAsync(run, $"select count(*) from identity.contacts where value = '{p2}' and @id is not null", account));

        async Task<string> StopAsync(string path, object body)
        {
            using var answer = await run.Client.PostAsync(new Uri(path, UriKind.Relative), JsonContent.Create(body), Token);
            return JsonNode.Parse(await answer.Content.ReadAsStringAsync(Token))!["outcome"]!.GetValue<string>();
        }
    }

    /// <summary>
    /// BP002-AC-52, every session ended: a sign-in with P1 and the requester's confirmation both wait for the account's row.
    /// The sign-in first: its session begins, the confirmation ends it, and its code is exchanged for nothing. The
    /// confirmation first: the sign-in finds P1 suspended. Either way the account has no valid session.
    /// </summary>
    [Theory]
    [InlineData(true, 26)]
    [InlineData(false, 27)]
    public async Task BP002_AC_52_ASignInConcurrentWithTheRequestLeavesNoValidSession(bool signInFirst, int day)
    {
        await using var run = await RunAsync(day);
        var (p1, p2) = (Number("+2250759"), Number("+2250760"));
        var account = await IdentityAccounts.SeedAsync(run.Superuser, DateTimeOffset.UtcNow, new SeededContact("phone", p1, p1));
        var (console, _) = await AssistedRequests.OperatorAsync(run.Client, run.Services, run.Superuser);
        Assert.Equal(HttpStatusCode.Accepted, (await AssistedRequests.RecordAsync(console, p1, p2)).Status);
        var assisted = AssistedCode().Match(Assert.Single(run.Stub.Sms, sms => sms.To == p2).Body!).Value;
        var signIn = await run.RequestCodeAsync(p1);

        Task<Page>? signingIn = null;
        Task<PageText>? confirming = null;
        await using (var connection = new NpgsqlConnection(run.Superuser))
        {
            await connection.OpenAsync(Token);
            await using var holding = await connection.BeginTransactionAsync(Token);
            await using var hold = new NpgsqlCommand("select id from identity.accounts where id = @id for update", connection, holding);
            hold.Parameters.AddWithValue("id", account);
            await hold.ExecuteNonQueryAsync(Token);
            foreach (var (signs, waiting) in new[] { (signInFirst, 1), (!signInFirst, 2) })
            {
                if (signs)
                    signingIn = run.Browser.PostAsync(signIn.Page.Fields("verify", ("code", signIn.Code)));
                else
                    confirming = AssistedRequests.ConfirmAsync(run.Client, p2, assisted);
                await ContactAdditionTests.Bench.UntilAsync(() =>
                    run.CountAsync("select count(*) from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock'").GetAwaiter().GetResult() == waiting);
            }

            await holding.CommitAsync(Token);
        }

        var signedIn = await signingIn!;
        Assert.Contains(AssistedRequests.Recorded, (await confirming!).Text, StringComparison.Ordinal);
        Assert.Equal(1, await CountAsync(run, "select count(*) from identity.recoveries where account_id = @id and kind = 'assisted' and outcome is null", account));
        Assert.Equal(signInFirst ? 1 : 0, await CountAsync(run, "select count(*) from identity.authorizations where subject = @id::text", account));
        Assert.Equal(0, await CountAsync(run, "select count(*) from identity.authorizations where subject = @id::text and status = 'valid'", account));
        Assert.Equal(0, await CountAsync(run, "select count(*) from identity.tokens where subject = @id::text and status = 'valid'", account));
        if (!signInFirst)
        {
            Assert.Null(signedIn.Location);
            return;
        }

        var (status, _) = await SignInStandInHost.TokenAsync(run.Client, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = SignInStandInHost.ClientId,
            ["redirect_uri"] = HostSettings.FieldRedirectUri,
            ["code"] = QueryHelpers.ParseQuery(Run.AssertRedirect(signedIn).Query)["code"].ToString(),
            ["code_verifier"] = Verifier,
        });
        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    private static string Number(string prefix) =>
        prefix + Random.Shared.Next(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The whole assisted request: recorded by a new operator, its code entered on the requester's page.</summary>
    private static async Task AssistAsync(Run run, string former, string added)
    {
        var (console, _) = await AssistedRequests.OperatorAsync(run.Client, run.Services, run.Superuser);
        Assert.Equal(HttpStatusCode.Accepted, (await AssistedRequests.RecordAsync(console, former, added)).Status);
        var code = AssistedCode().Match(Assert.Single(run.Stub.Sms, sms => sms.To == added).Body!).Value;
        Assert.Contains(AssistedRequests.Recorded, (await AssistedRequests.ConfirmAsync(run.Client, added, code)).Text, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"(?<!\d)\d{8}(?!\d)")]
    private static partial Regex AssistedCode();
}
