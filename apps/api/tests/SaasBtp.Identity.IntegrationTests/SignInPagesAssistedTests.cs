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
    /// page shows the « Contact suspended » text of contract.md §7 and its offer to stop the recovery, with none of a refused
    /// code's texts; no session begins and the code is not used, so that the offer can stop the recovery with it.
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
        Assert.Contains(ContactSuspended, answer.Text, StringComparison.Ordinal);
        Assert.Contains(">Arrêter la récupération</button>", answer.Text, StringComparison.Ordinal);
        Assert.Contains(answer.Forms, form => form.Contains(KeyValuePair.Create("step", "stop")) && form.Any(field => field.Key == "ticket"));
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

    /// <summary>
    /// BP002-AC-52, the effect (#287): Awa's account holds P1 only and owns her company. The assisted recovery naming P1 with
    /// P2 takes effect once its delay has passed: signing in with P2 on the pages reaches her account, which holds P2 alone; P1
    /// is told the recovery took effect; and the record holds its request and its outcome, dated at the effect.
    /// </summary>
    [Fact]
    public async Task BP002_AC_52_AfterTheDelayTheNewContactSignsInToTheSameAccount()
    {
        await using var run = await RunAsync(day: 1, month: 3);
        var (p1, p2) = (Number("+2250759"), Number("+2250760"));
        var account = await IdentityAccounts.SeedAsync(run.Superuser, DateTimeOffset.UtcNow, new SeededContact("phone", p1, p1));
        await FoundCompanyAsync(run, account);
        await AssistAsync(run, p1, p2);

        await TakeEffectAsync(run);

        Assert.Equal(account.ToString("D"), await SignInAsync(run, p2));
        Assert.Equal([p2], await ReadAsync(run, "select value from identity.contacts where account_id = @id", ("id", account)));
        Assert.Equal(["took_effect"], await ReadAsync(run, "select outcome from identity.recoveries where account_id = @id", ("id", account)));
        Assert.Equal([$"recovery_took_effect|{p1}"], await ReadAsync(
            run, "select kind || '|' || recipient_normalized_value from identity.notices where account_id = @id and recovery_id is null", ("id", account)));
        Assert.Equal(["requested|false", "took_effect|true"], await RecordAsync(run, p2));
    }

    /// <summary>
    /// BP002-AC-57 through the pages: Awa's account holds only P1 and owns "Kouassi BTP"; she signs in with her new number P2.
    /// Its correct code asks the creation question, which offers the assisted recovery with the operator's phone and e-mail.
    /// She creates the account anyway, which takes part in no company. The assisted recovery naming P1 with P2 is recorded on
    /// the console and confirmed on the requester's page; nobody stops it. After the delay, P2 signs in to her own account,
    /// which still owns the company, and the account created with P2 no longer exists.
    /// </summary>
    [Fact]
    public async Task BP002_AC_57_ThePhoneOnlyDirectorWhoCreatedAnAccountWithHerNewNumberGetsHerOwnBack()
    {
        await using var run = await RunAsync(day: 5, month: 3);
        var (p1, p2) = (Number("+2250759"), Number("+2250760"));
        var account = await IdentityAccounts.SeedAsync(run.Superuser, DateTimeOffset.UtcNow, new SeededContact("phone", p1, p1));
        await FoundCompanyAsync(run, account);
        var before = await AccessRowsAsync(run, account);

        var code = await run.RequestCodeAsync(p2);
        var question = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));

        Assert.Contains(CreationQuestionStart, question.Text, StringComparison.Ordinal);
        Assert.Contains(
            "Si vous avez perdu tous vos contacts, demandez une récupération assistée à l'opérateur : +2252722204000, operateur@saasbtp.ci.",
            question.Text,
            StringComparison.Ordinal);
        var offer = await run.Browser.PostAsync(question.Fields("create", ("creation", "confirm")));
        var mistaken = Guid.Parse(await run.ExchangeAsync(Run.AssertRedirect(await run.Browser.PostAsync(offer.Fields("later")))));
        Assert.NotEqual(account, mistaken);
        Assert.Empty(await AccessRowsAsync(run, mistaken));

        // Past the wait between two codes for P2, whose sign-in code was just sent.
        run.Clock.Advance(TimeSpan.FromMinutes(2));
        await AssistAsync(run, p1, p2);
        await TakeEffectAsync(run);

        Assert.Equal(account.ToString("D"), await SignInAsync(run, p2));
        Assert.Equal(before, await AccessRowsAsync(run, account));
        Assert.Empty(await ReadAsync(run, "select id::text from identity.accounts where id = @id", ("id", mistaken)));
        Assert.Equal([p2], await ReadAsync(run, "select value from identity.contacts where account_id = @id", ("id", account)));
    }

    /// <summary>
    /// INV-ACCESS-01 (contract.md §9): the access token of that sign-in names the account's <c>sub</c> from before the request,
    /// and the profile, the company it owns and its membership, which Identity never writes, are as they were.
    /// </summary>
    [Fact]
    public async Task INV_ACCESS_01_TheRecoveredAccountKeepsItsSubAndItsCompany()
    {
        await using var run = await RunAsync(day: 2, month: 3);
        var (p1, p2) = (Number("+2250759"), Number("+2250760"));
        var account = await IdentityAccounts.SeedAsync(run.Superuser, DateTimeOffset.UtcNow, new SeededContact("phone", p1, p1));
        await FoundCompanyAsync(run, account);
        var before = await AccessRowsAsync(run, account);
        Assert.Equal(4, before.Count);
        await AssistAsync(run, p1, p2);

        await TakeEffectAsync(run);

        Assert.Equal(account.ToString("D"), await SignInAsync(run, p2));
        Assert.Equal(before, await AccessRowsAsync(run, account));
    }

    /// <summary>
    /// BP002-AC-58, without a stop: P1 was given to someone else. Its new holder receives the assisted notice, and their correct
    /// code signs nobody in during the delay. Nobody stops it: after the delay Awa signs in with P2 to her own account.
    /// </summary>
    [Fact]
    public async Task BP002_AC_58_TheNewHolderOfTheNumberIsRefusedAndAwaSignsInWithTheNewOne()
    {
        await using var run = await RunAsync(day: 3, month: 3);
        var (p1, p2) = (Number("+2250759"), Number("+2250760"));
        var account = await IdentityAccounts.SeedAsync(run.Superuser, DateTimeOffset.UtcNow, new SeededContact("phone", p1, p1));
        await AssistAsync(run, p1, p2);

        await ContactAdditionTests.Bench.UntilAsync(() => run.Stub.Sms.Any(sms => sms.To == p1));
        Assert.Contains("l'opérateur a enregistré", Assert.Single(run.Stub.Sms, sms => sms.To == p1).Body!, StringComparison.Ordinal);
        run.Clock.Advance(TimeSpan.FromDays(3));
        var code = await run.RequestCodeAsync(p1);
        var refused = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));
        Assert.Null(refused.Location);
        Assert.Equal(0, await CountAsync(run, "select count(*) from identity.authorizations where subject = @id::text and status = 'valid'", account));

        await TakeEffectAsync(run);

        Assert.Equal(account.ToString("D"), await SignInAsync(run, p2));
        Assert.Equal(["requested|false", "took_effect|true"], await RecordAsync(run, p2));
    }

    /// <summary>
    /// BP002-AC-58, stopped: the new holder of P1 stops the recovery from the notice's link with the code sent to P1. The
    /// recovery is stopped, Awa's account still holds P1 alone, and the record's outcome row says it was stopped.
    /// </summary>
    [Fact]
    public async Task BP002_AC_58_StoppedByTheNewHolderTheRecordSaysSo()
    {
        await using var run = await RunAsync(day: 4, month: 3);
        var (p1, p2) = (Number("+2250759"), Number("+2250760"));
        var account = await IdentityAccounts.SeedAsync(run.Superuser, DateTimeOffset.UtcNow, new SeededContact("phone", p1, p1));
        await AssistAsync(run, p1, p2);
        await ContactAdditionTests.Bench.UntilAsync(() => run.Stub.Sms.Any(sms => sms.To == p1));
        var secret = StopLinkText().Match(Assert.Single(run.Stub.Sms, sms => sms.To == p1).Body!).Groups[1].Value;
        run.Clock.Advance(TimeSpan.FromDays(1));

        Assert.Equal("code_sent", await PostStopAsync(run, "/stop/code", new { secret }));
        var stopCode = AssistedCode().Match(run.Stub.Sms.Last(sms => sms.To == p1).Body!).Value;
        Assert.Equal("stopped", await PostStopAsync(run, "/stop", new { secret, code = stopCode }));

        Assert.Equal(["stopped"], await ReadAsync(run, "select outcome from identity.recoveries where account_id = @id", ("id", account)));
        Assert.Equal([p1], await ReadAsync(run, "select value from identity.contacts where account_id = @id", ("id", account)));
        Assert.Equal(["requested|false", "stopped|true"], await RecordAsync(run, p2));
    }

    /// <summary>
    /// Gives <paramref name="account"/> a profile that owns a company and is its member, as founding it does (BP-001), in one
    /// statement so that the deferred keys between the company and its ownership hold at its commit.
    /// </summary>
    private static async Task FoundCompanyAsync(Run run, Guid account)
    {
        await using var connection = new NpgsqlConnection(run.Superuser);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(
            """
            with profile as (
              insert into access.profiles (id, user_id, created_at, created_by, aggregate_version)
              values (@profile, @user, now(), 'assisted-tests', 1) returning id),
            ownership as (
              insert into access.ownerships (id, profile_id, organization_id, created_at, created_by, aggregate_version)
              select @ownership, id, @organization, now(), 'assisted-tests', 1 from profile returning id),
            organization as (
              insert into access.organizations (id, name, status, current_ownership_id, created_at, created_by, aggregate_version)
              select @organization, 'Kouassi BTP', 'declared', id, now(), 'assisted-tests', 1 from ownership returning id)
            insert into access.memberships (id, profile_id, organization_id, created_at, created_by, aggregate_version)
            select @membership, profile.id, organization.id, now(), 'assisted-tests', 1 from profile, organization
            """,
            connection);
        foreach (var (name, value) in new[] { ("profile", Guid.CreateVersion7()), ("user", account), ("ownership", Guid.CreateVersion7()), ("organization", Guid.CreateVersion7()), ("membership", Guid.CreateVersion7()) })
            command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync(Token);
    }

    /// <summary>Every column of the account's profile, of the company it owns, of its ownership and of its membership.</summary>
    private static Task<List<string>> AccessRowsAsync(Run run, Guid account) =>
        ReadAsync(
            run,
            """
            select 'profile' || to_jsonb(p)::text from access.profiles p where p.user_id = @id
            union all select 'ownership' || to_jsonb(o)::text from access.ownerships o join access.profiles p on p.id = o.profile_id where p.user_id = @id
            union all select 'organization' || to_jsonb(g)::text from access.organizations g join access.ownerships o on o.id = g.current_ownership_id join access.profiles p on p.id = o.profile_id where p.user_id = @id
            union all select 'membership' || to_jsonb(m)::text from access.memberships m join access.profiles p on p.id = m.profile_id where p.user_id = @id
            order by 1
            """,
            ("id", account));

    /// <summary>Moves the host's clock 7 days on, past the delay of a recovery asked since its start, and runs the module's scheduler once then.</summary>
    private static async Task TakeEffectAsync(Run run)
    {
        run.Clock.Advance(TimeSpan.FromDays(7) + TimeSpan.FromMinutes(1));
        await SchedulerRuns.RunOnceAsync(run.Identity, run.Superuser, run.Clock.Now);
    }

    /// <summary>Signs in on the pages with <paramref name="contact"/>, in a browser of its own, and returns the token's <c>sub</c>.</summary>
    private static async Task<string> SignInAsync(Run run, string contact)
    {
        var browser = new PagesBrowser(run.Client);
        var signingIn = await run.RequestCodeAsync(contact, browser);
        return await run.ExchangeAsync(Run.AssertRedirect(await browser.PostAsync(signingIn.Page.Fields("verify", ("code", signingIn.Code)))));
    }

    /// <summary>The entries of the assisted record whose new contact is <paramref name="added"/>, and whether each was recorded at the host's now.</summary>
    private static Task<List<string>> RecordAsync(Run run, string added) =>
        ReadAsync(
            run,
            "select entry || '|' || (recorded_at = @now)::text from identity.assisted_recovery_records where new_contact_value = @added order by recorded_at",
            ("now", run.Clock.Now), ("added", added));

    private static async Task<List<string>> ReadAsync(Run run, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(run.Superuser);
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

    private static async Task<string> PostStopAsync(Run run, string path, object body)
    {
        using var answer = await run.Client.PostAsync(new Uri(path, UriKind.Relative), JsonContent.Create(body), Token);
        return JsonNode.Parse(await answer.Content.ReadAsStringAsync(Token))!["outcome"]!.GetValue<string>();
    }

    private static string Number(string prefix) =>
        prefix + Random.Shared.Next(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The whole assisted request: recorded by a new operator, its code entered on the requester's page. The code is the one
    /// SMS the record sends to <paramref name="added"/>, which may have received a sign-in code before.
    /// </summary>
    private static async Task AssistAsync(Run run, string former, string added)
    {
        var (console, _) = await AssistedRequests.OperatorAsync(run.Client, run.Services, run.Superuser);
        var before = run.Stub.Sms.Count(sms => sms.To == added);
        Assert.Equal(HttpStatusCode.Accepted, (await AssistedRequests.RecordAsync(console, former, added)).Status);
        var code = AssistedCode().Match(Assert.Single(run.Stub.Sms.Where(sms => sms.To == added).Skip(before)).Body!).Value;
        Assert.Contains(AssistedRequests.Recorded, (await AssistedRequests.ConfirmAsync(run.Client, added, code)).Text, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"(?<!\d)\d{8}(?!\d)")]
    private static partial Regex AssistedCode();
}
