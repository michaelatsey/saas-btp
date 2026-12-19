using System.Text.Json.Nodes;
using static SaasBtp.Identity.IntegrationTests.ContactAdditionTests;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// What the tests of a recovery's two endings by a person share (#283): asking a recovery, stopping it with the code
/// of a suspended contact, cancelling it signed in, and what PostgreSQL holds of it.
/// </summary>
internal static class RecoveryEndings
{
    public const string AlreadyTookEffect = "The recovery has already taken effect.";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Asks a recovery of <paramref name="person"/>'s account that removes <paramref name="removes"/>.</summary>
    public static Task<Answer> AskAsync(Bench bench, Signed person, params string[] removes) =>
        bench.PostAsync(person, PersonRequests.Recoveries, JsonContent.Create(new { removes }));

    /// <summary>Cancels the pending recovery of <paramref name="person"/>'s account.</summary>
    public static Task<Answer> CancelAsync(Bench bench, Signed person) =>
        bench.SendAsync(person, HttpMethod.Delete, PersonRequests.PendingRecovery, null);

    /// <summary>Stops, with no session, the recovery that suspends <paramref name="contact"/>.</summary>
    public static Task<AnonymousAnswer> StopAsync(Bench bench, string? contact, string? code) =>
        PostAsync(bench, PersonRequests.SignInStops, JsonContent.Create(new { contact, code }));

    /// <summary>Asks a sign-in code for <paramref name="contact"/>, with a token the stand-in passes.</summary>
    public static Task<AnonymousAnswer> AskCodeAsync(Bench bench, string contact) =>
        PostAsync(bench, "/api/v1/sign-in/codes", JsonContent.Create(new { contact, turnstileToken = $"signin-{Guid.NewGuid():N}" }));

    /// <summary>Asks a sign-in code for <paramref name="contact"/> and reads it from the message sent.</summary>
    public static async Task<string> CodeAsync(Bench bench, string contact)
    {
        Assert.Equal(HttpStatusCode.Accepted, (await AskCodeAsync(bench, contact)).Status);
        return bench.LastCodeTo(contact);
    }

    /// <summary>Posts <paramref name="content"/> to <paramref name="path"/> without a token.</summary>
    public static async Task<AnonymousAnswer> PostAsync(Bench bench, string path, HttpContent content)
    {
        using (content)
        {
            using var response = await bench.Person.Client.PostAsync(new Uri(path, UriKind.Relative), content, Token);
            var body = await response.Content.ReadAsStringAsync(Token);
            var text = new StringBuilder().Append((int)response.StatusCode).Append('\n');
            foreach (var header in response.Headers.Concat(response.Content.Headers).OrderBy(header => header.Key, StringComparer.Ordinal))
                text.Append(header.Key).Append(": ").Append(string.Join(",", header.Value)).Append('\n');
            if (body.StartsWith('{'))
            {
                var node = JsonNode.Parse(body)!.AsObject();
                node.Remove("traceId");
                body = node.ToJsonString();
            }

            return new AnonymousAnswer(
                response.StatusCode, body, response.Headers.TryGetValues("Retry-After", out var retry) ? retry.Single() : null, text.Append(body).ToString());
        }
    }

    /// <summary>Each recovery of <paramref name="account"/>, the first asked first: its outcome, when it ended and who ended it.</summary>
    public static Task<List<string>> RecoveriesOfAsync(Bench bench, Guid account) =>
        bench.ReadAsync(
            """
            select coalesce(outcome, 'pending') || '|' || coalesce((ended_at = @now)::text, '-') || '|' || coalesce(updated_by, '-')
            from identity.recoveries where account_id = @id order by requested_at
            """,
            ("id", account), ("now", bench.Clock.Now));

    /// <summary>The notices of <paramref name="account"/> other than its recoveries' requests.</summary>
    public static Task<List<string>> ToldAsync(Bench bench, Guid account) =>
        bench.ReadAsync(
            "select kind || '|' || recipient_value from identity.notices where account_id = @id and recovery_id is null order by kind || '|' || recipient_value collate \"C\"",
            ("id", account));

    /// <summary>Whether each notice of a requested recovery of <paramref name="account"/> is ended, so never sent again.</summary>
    public static Task<List<string>> NoticesEndedAsync(Bench bench, Guid account) =>
        bench.ReadAsync(
            "select distinct (recovery_ended_at is not null)::text from identity.notices where account_id = @id and recovery_id is not null", ("id", account));

    /// <summary>Every column of the account's recoveries, of its notices, and of the wait of <paramref name="requester"/>.</summary>
    public static Task<List<string>> RowsAsync(Bench bench, Guid account, string requester) =>
        bench.ReadAsync(
            """
            select 'recovery' || r::text from identity.recoveries r where r.account_id = @id
            union all select 'notice' || n::text from identity.notices n where n.account_id = @id
            union all select 'wait' || w::text from identity.recovery_waits w where w.normalized_value = @v
            order by 1
            """,
            ("id", account), ("v", Normalized(requester)));

    /// <summary>The wait of <paramref name="contact"/>: its stops, and how long it lasts from the clock's now.</summary>
    public static Task<List<string>> WaitAsync(Bench bench, string contact) =>
        bench.ReadAsync(
            "select stops::text || '|' || coalesce((waits_until - @now)::text, '-') from identity.recovery_waits where normalized_value = @v",
            ("v", Normalized(contact)), ("now", bench.Clock.Now));

    /// <summary>Whether the live code of <paramref name="contact"/> is used, and its consecutive failures.</summary>
    public static Task<List<string>> CodeStateAsync(Bench bench, string contact) =>
        bench.ReadAsync(
            "select coalesce(live_used::text, '-') || '|' || consecutive_failures::text from identity.code_challenges where normalized_value = @v",
            ("v", Normalized(contact)));

    /// <summary>
    /// The pending recovery of <paramref name="account"/> takes effect now, as the scheduler's job leaves it (#282):
    /// ended so, and <paramref name="removed"/> held no more. The host of these tests runs no scheduler.
    /// </summary>
    public static Task TakeEffectAsync(Bench bench, Guid account, string removed) =>
        bench.ExecuteAsync(
            """
            with ended as (
                update identity.recoveries set outcome = 'took_effect', ended_at = @now, updated_at = @now, updated_by = '$system'
                where account_id = @id and outcome is null)
            delete from identity.contacts where account_id = @id and value = @removed
            """,
            ("id", account), ("now", bench.Clock.Now), ("removed", removed));

    public static string? Title(string body) => JsonNode.Parse(body)!["title"]!.GetValue<string>();

    public static List<string> ErrorFields(string body) => [.. JsonNode.Parse(body)!["errors"]!.AsObject().Select(field => field.Key)];
}

/// <summary>An answer to a request without a session, and the whole response as text, its trace identifier left out.</summary>
internal sealed record AnonymousAnswer(HttpStatusCode Status, string Body, string? RetryAfter, string Snapshot);
