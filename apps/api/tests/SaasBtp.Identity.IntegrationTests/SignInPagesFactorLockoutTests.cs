using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The factor's account-wide lock on an account the sign-in pages created, through the account repository
/// (ADR-ARCH-047 decision 3, Identity's lockout on the factor only; BP002-AC-21; #279).
/// </summary>
public sealed partial class SignInPagesTests
{
    private const string WrongFactorCode = "000000000000";

    /// <summary>
    /// Awa's account, created on the pages, has a factor. At 99 consecutive failed proofs, set in the database, the
    /// 100th is answered 429 with the 15 minutes; the right code is then refused 429 without being verified, none of
    /// the ten used. During the lock Awa signs in again with her contact's code, and a proof from that new session is
    /// refused 429 as well; the container's Identity options keep their own lockout.
    /// </summary>
    [Fact]
    public async Task BP002_AC_21_TheHundredthFailedProofLocksTheFactorOfACreatedAccountAndNotItsSignIn()
    {
        await using var run = await RunAsync(day: 17);
        var email = Run.NewEmail();
        var code = await run.RequestCodeAsync(email);
        var question = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));
        var offer = await run.Browser.PostAsync(question.Fields("create", ("creation", "confirm")));
        Run.AssertRedirect(await run.Browser.PostAsync(offer.Fields("later")));
        Assert.Equal(1, await run.AccountsHoldingAsync(email));
        Assert.Equal(["true"], await run.ReadAsync(
            $"select a.lockout_enabled::text from identity.accounts a join identity.contacts c on c.account_id = a.id where c.normalized_value = '{email.ToUpperInvariant()}'"));

        run.Clock.Advance(TimeSpan.FromMinutes(2));
        var token = await run.IdentityTokenAsync(email);
        run.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(run, token, "/api/v1/me/codes", new { contact = email })).Status);
        var registered = await SendAsync(run, token, "/api/v1/me/factor", new { codes = new[] { new { contact = email, code = LastCode(run) } } });
        Assert.Equal(HttpStatusCode.Created, registered.Status);
        var codes = JsonNode.Parse(registered.Body)!["codes"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();

        await run.ExecuteAsync(
            $"update identity.accounts set access_failed_count = 99 where id = (select account_id from identity.contacts where normalized_value = '{email.ToUpperInvariant()}')");
        var hundredth = await ProveAsync(run, token, WrongFactorCode);

        Assert.Equal((HttpStatusCode)429, hundredth.Status);
        Assert.InRange(int.Parse(hundredth.RetryAfter!, System.Globalization.CultureInfo.InvariantCulture), 880, 900);
        Assert.Equal((HttpStatusCode)429, (await ProveAsync(run, token, codes[0])).Status);
        Assert.Equal(10, await RemainingAsync(run, token));

        run.Clock.Advance(TimeSpan.FromMinutes(2));
        var again = await run.IdentityTokenAsync(email);
        Assert.Equal((HttpStatusCode)429, (await ProveAsync(run, again, codes[0])).Status);
        Assert.Equal(10, await RemainingAsync(run, again));

        var lockout = run.Services.GetRequiredService<IOptions<IdentityOptions>>().Value.Lockout;
        Assert.Equal((new LockoutOptions().MaxFailedAccessAttempts, new LockoutOptions().DefaultLockoutTimeSpan), (lockout.MaxFailedAccessAttempts, lockout.DefaultLockoutTimeSpan));
    }

    private static Task<(HttpStatusCode Status, string Body, string? RetryAfter)> ProveAsync(Run run, string token, string code) =>
        SendAsync(run, token, "/api/v1/me/factor/proofs", new { operation = "addContact", target = Run.NewEmail(), code });

    private static async Task<(HttpStatusCode Status, string Body, string? RetryAfter)> SendAsync(Run run, string token, string path, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await run.Client.SendAsync(request, Token);
        return (
            response.StatusCode,
            await response.Content.ReadAsStringAsync(Token),
            response.Headers.TryGetValues("Retry-After", out var retry) ? retry.Single() : null);
    }

    private static async Task<int> RemainingAsync(Run run, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/me/means");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await run.Client.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var means = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return means.RootElement.GetProperty("factor").GetProperty("codesRemaining").GetInt32();
    }

    private static string LastCode(Run run) => CodeText.Match(run.Stub.Emails[^1].Text ?? "").Groups["code"].Value;
}
