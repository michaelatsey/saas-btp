using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>The stop page (#284) where the sign-in pages are needed too: the sign-in that follows a stop, and the settings both need.</summary>
public sealed partial class SignInPagesTests
{
    /// <summary>
    /// BP002-AC-38, the stop: Awa, signed in with E1, asks to remove P1, whose code then signs nobody in; its holder stops
    /// the recovery from the notice with a code sent to P1, without signing in: the account still holds P1, and the holder
    /// signs in to it again.
    /// </summary>
    [Fact]
    public async Task BP002_AC_38_TheHolderOfTheNumberStopsTheRecoveryAndSignsInAgain()
    {
        await using var run = await RunAsync(day: 30);
        var (e1, p1) = (Run.NewEmail(), "+2250758" + Random.Shared.Next(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture));
        var account = await run.SeedAsync(e1, p1);
        Assert.Equal(HttpStatusCode.Accepted, await SendAsync(run, await run.IdentityTokenAsync(e1), HttpMethod.Post, PersonRequests.Recoveries, new { removes = new[] { p1 } }));

        await ContactAdditionTests.Bench.UntilAsync(() => run.Stub.Sms.Any(sms => sms.To == p1));
        var secret = StopLinkText().Match(Assert.Single(run.Stub.Sms, sms => sms.To == p1).Body!).Groups[1].Value;
        var during = await run.RequestCodeAsync(p1);
        Assert.Null((await run.Browser.PostAsync(during.Page.Fields("verify", ("code", during.Code)))).Location);

        Assert.Equal("code_sent", await StopAsync("/stop/code", new { secret }));
        var code = StopCodeText().Match(run.Stub.Sms.Last(sms => sms.To == p1).Body!).Value;
        Assert.Equal("stopped", await StopAsync("/stop", new { secret, code }));

        Assert.Equal(1, await CountAsync(run, "select count(*) from identity.contacts where account_id = @id and kind = 'phone'", account));
        run.Clock.Advance(TimeSpan.FromMinutes(2));
        var browser = new PagesBrowser(run.Client);
        var signingIn = await run.RequestCodeAsync(p1, browser);
        var location = Run.AssertRedirect(await browser.PostAsync(signingIn.Page.Fields("verify", ("code", signingIn.Code))));
        Assert.Equal(account.ToString("D"), await run.ExchangeAsync(location));

        async Task<string> StopAsync(string path, object body)
        {
            using var answer = await run.Client.PostAsync(new Uri(path, UriKind.Relative), JsonContent.Create(body), Token);
            return JsonNode.Parse(await answer.Content.ReadAsStringAsync(Token))!["outcome"]!.GetValue<string>();
        }
    }

    /// <summary>Without the <c>Messages</c> settings, every endpoint of the stop page answers 500 with no body, and the log names them.</summary>
    [Fact]
    public async Task WithoutTheMessagesSettingsTheStopPageAnswersAnEmptyFiveHundred()
    {
        await using var run = await RunAsync(day: 31, messages: false);

        foreach (var (method, path) in new[] { (HttpMethod.Get, "/stop"), (HttpMethod.Get, "/stop/page.js"), (HttpMethod.Post, "/stop/notice"), (HttpMethod.Post, "/stop/code"), (HttpMethod.Post, "/stop") })
        {
            using var request = new HttpRequestMessage(method, path) { Content = method == HttpMethod.Post ? JsonContent.Create(new { secret = "", code = "" }) : null };
            using var answer = await run.Client.SendAsync(request, Token);
            Assert.Equal((path, HttpStatusCode.InternalServerError), (path, answer.StatusCode));
            Assert.Empty(await answer.Content.ReadAsStringAsync(Token));
        }

        Assert.Equal(5, run.Logs.Lines.Count(line => line.Level == LogLevel.Warning && line.Message.StartsWith("Stop page", StringComparison.Ordinal) && line.Message.EndsWith("the Messages settings are not set", StringComparison.Ordinal)));
    }

    [GeneratedRegex("/stop#([A-Za-z0-9_-]{22})(?![A-Za-z0-9_-])")]
    private static partial Regex StopLinkText();

    [GeneratedRegex(@"(?<!\d)\d{8}(?!\d)")]
    private static partial Regex StopCodeText();
}
