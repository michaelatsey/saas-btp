using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static SaasBtp.Identity.IntegrationTests.ContactAdditionTests;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The stop page of a pending recovery's notice, on the identity host's real pipeline and PostgreSQL (TSK-7, BP002-R11;
/// contract.md §3.3, §7; ADR-ARCH-049 decisions 3, 4 and 6, ADR-ARCH-057 decisions 10 and 11, ADR-ARCH-080; #284), with
/// the bench of <see cref="ContactAdditionTests"/>: its requests are anonymous, the recovery's are the person's.
/// </summary>
public sealed partial class StopPageTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string Page = "/stop";

    private const string Notice = "/stop/notice";

    private const string Code = "/stop/code";

    private const string CodeSent = "Un code d'arrêt a été envoyé. Il expire dans 10 minutes.";

    private const string Stopped = "La récupération est arrêtée. Votre compte n'a pas changé.";

    private const string NothingToStop = "Il n'y a rien à arrêter.";

    private const string Wrong = "Le code est incorrect. Saisissez-le à nouveau.";

    private const string Expired = "Le code a expiré. Demandez-en un nouveau.";

    /// <summary>Every logging category the settings may hold a level for, and the default.</summary>
    private static readonly string[] Categories =
        ["Default", "Microsoft", "Microsoft.AspNetCore", "Microsoft.EntityFrameworkCore", "Microsoft.Hosting.Lifetime", "OpenIddict", "System", "Npgsql"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// BP002-AC-41: someone signed in with P1 asks to remove E1; Awa, signed out, stops it from E1's notice with a code
    /// sent to E1: the account still holds both. The same request is refused for an hour, then stopped the same way and
    /// refused for two; Awa may recover P1 through E1.
    /// </summary>
    [Fact]
    public async Task BP002_AC_41_AwaStopsTheRemovalOfHerAddressAndTheSameRequestAgain()
    {
        await using var bench = await Bench.StartAsync(database, day: 1);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        var seen = 0;

        foreach (var hours in new[] { 1, 2 })
        {
            var other = await bench.SignInAsync(account, p1);
            Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, other, e1)).Status);
            var secret = await SecretAsync(bench, e1, seen++);

            AssertAnswer(await PostAsync(bench, Notice, new { secret }), HttpStatusCode.OK, "pending", "");
            AssertAnswer(await PostAsync(bench, Code, new { secret }), HttpStatusCode.OK, "code_sent", CodeSent);
            AssertAnswer(await PostAsync(bench, Page, new { secret, code = StopCodeTo(bench, e1) }), HttpStatusCode.OK, "stopped", Stopped);

            Assert.Equal(new[] { e1, p1 }.Order(StringComparer.Ordinal), (await bench.ContactsOfAsync(account)).Order(StringComparer.Ordinal));
            var refused = await AskAsync(bench, other, e1);
            Assert.Equal((HttpStatusCode.TooManyRequests, (hours * 3600).ToString(CultureInfo.InvariantCulture)), (refused.Status, refused.RetryAfter));
            bench.Clock.Advance(TimeSpan.FromHours(hours));
        }

        Assert.Equal(["stopped", "stopped"], await OutcomesAsync(bench, account));
        Assert.Equal(2, bench.Stub.Emails.Count(email => email.To.Contains(e1) && email.Subject == "Récupération arrêtée"));
        Assert.Equal(2, bench.Stub.Sms.Count(sms => sms.To == p1 && sms.Body!.Contains("a été stoppée", StringComparison.Ordinal)));
        var awa = await bench.SignInAsync(account, e1);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, awa, p1)).Status);
    }

    /// <summary>
    /// BP002-AC-43: someone signed in with P1 asks to remove the stronger factor only; Awa stops it from E1's notice with
    /// the stop code sent to E1, and the factor stays. The page is told that a factor code is accepted too.
    /// </summary>
    [Fact]
    public async Task BP002_AC_43_AKeptContactStopsTheRemovalOfTheFactor()
    {
        await using var bench = await Bench.StartAsync(database, day: 2);
        var (p1, e1) = (Phone(), Email());
        var (account, _) = await AccountWithFactorAsync(bench, p1, e1);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, p1), "factor")).Status);
        var secret = await SecretAsync(bench, e1);

        Assert.True((await PostAsync(bench, Notice, new { secret })).Json["acceptsFactorCode"]!.GetValue<bool>());
        await PostAsync(bench, Code, new { secret });
        AssertAnswer(await PostAsync(bench, Page, new { secret, code = StopCodeTo(bench, e1) }), HttpStatusCode.OK, "stopped", Stopped);

        Assert.Equal(["stopped"], await OutcomesAsync(bench, account));
        Assert.Equal(["1"], await bench.ReadAsync("select count(*)::text from identity.factors where account_id = @id", ("id", account)));
        Assert.Equal(["0"], await UsedFactorCodesAsync(bench, account));
    }

    /// <summary>
    /// ADR-ARCH-049 decision 4, ADR-ARCH-047 decision 4: a right factor code alone stops the recovery that removes the
    /// factor, no stop code asked, while the account's factor is locked for signed-in proofs; the factor stays, its code used.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_049_Decision4_AFactorCodeStopsWhateverTheFactorsOwnLocks()
    {
        await using var bench = await Bench.StartAsync(database, day: 3);
        var (p1, e1) = (Phone(), Email());
        var (account, codes) = await AccountWithFactorAsync(bench, p1, e1);
        var other = await bench.SignInAsync(account, p1);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, other, "factor")).Status);
        var secret = await SecretAsync(bench, e1);
        await bench.ExecuteAsync(
            """
            update identity.accounts set lockout_end = @until where id = @id;
            insert into identity.factor_failures (id, account_id, session_id, contact, failed_at, contact_locked_until)
            values (gen_random_uuid(), @id, @session, @contact, @now, @until);
            """,
            ("id", account), ("session", other.Session.Session), ("contact", Normalized(p1)), ("now", bench.Clock.Now), ("until", bench.Clock.Now.AddHours(12)));
        var locks = await LocksAsync(bench, account);

        AssertAnswer(await PostAsync(bench, Page, new { secret, factorCode = codes[0] }), HttpStatusCode.OK, "stopped", Stopped);

        Assert.Equal(["stopped"], await OutcomesAsync(bench, account));
        Assert.Equal(["1"], await UsedFactorCodesAsync(bench, account));
        Assert.Equal(["1"], await bench.ReadAsync("select count(*)::text from identity.factors where account_id = @id", ("id", account)));
        Assert.Equal(locks, await LocksAsync(bench, account));
        Assert.DoesNotContain(bench.Stub.Emails, email => email.Subject == "Code d'arrêt");
    }

    /// <summary>Five wrong factor codes make that path wait 15 minutes for the notice; the stop code still works.</summary>
    [Fact]
    public async Task ADR_ARCH_049_Decision4_FiveWrongFactorCodesWaitFifteenMinutes()
    {
        await using var bench = await Bench.StartAsync(database, day: 4);
        var (p1, e1) = (Phone(), Email());
        var (account, codes) = await AccountWithFactorAsync(bench, p1, e1);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, p1), "factor")).Status);
        var secret = await SecretAsync(bench, e1);

        for (var wrong = 1; wrong < 5; wrong++)
            AssertAnswer(await PostAsync(bench, Page, new { secret, factorCode = Other(codes[0]) }), HttpStatusCode.UnprocessableEntity, "wrong_code", Wrong);
        var text = $"Trop de codes incorrects. Réessayez après le {Date(bench.Clock.Now.AddMinutes(15))}.";
        foreach (var code in new[] { Other(codes[0]), codes[0] })
        {
            var waits = await PostAsync(bench, Page, new { secret, factorCode = code });
            AssertAnswer(waits, HttpStatusCode.TooManyRequests, "factor_waits", text);
            Assert.Equal("900", waits.RetryAfter);
        }

        await PostAsync(bench, Code, new { secret });
        AssertAnswer(await PostAsync(bench, Page, new { secret, code = StopCodeTo(bench, e1) }), HttpStatusCode.OK, "stopped", Stopped);
    }

    /// <summary>
    /// BP002-AC-51, ADR-ARCH-047 decision 4: E1 locked for signing in, unknown secrets posted to the page and the tries of
    /// another notice of the recovery used up: the holder's first code is sent at once and stops the recovery, and the
    /// contact's sign-in state is as it was.
    /// </summary>
    [Fact]
    public async Task BP002_AC_51_ALockForSigningInAndOthersTriesDoNotPreventTheStop()
    {
        await using var bench = await Bench.StartAsync(database, day: 5);
        var (p1, e1) = (Phone(), Email());
        var (account, _) = await AccountWithFactorAsync(bench, p1, e1);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, p1), "factor")).Status);
        var (secret, others) = (await SecretAsync(bench, e1), await SecretAsync(bench, p1));
        await bench.ExecuteAsync(
            "update identity.code_challenges set consecutive_failures = 10, locked_until = @until where normalized_value = @v",
            ("until", bench.Clock.Now.AddHours(24)), ("v", Normalized(e1)));
        var challenge = await bench.ChallengeAsync(e1);

        for (var i = 0; i < 12; i++)
        {
            AssertAnswer(await PostAsync(bench, Code, new { secret = Unknown() }), HttpStatusCode.NotFound, "nothing_to_stop", NothingToStop);
            AssertAnswer(await PostAsync(bench, Page, new { secret = Unknown(), code = "12345678" }), HttpStatusCode.NotFound, "nothing_to_stop", NothingToStop);
        }

        await PostAsync(bench, Code, new { secret = others });
        for (var i = 0; i < 6; i++)
            await PostAsync(bench, Page, new { secret = others, code = Other(StopCodeTo(bench, p1)) });
        AssertAnswer(await PostAsync(bench, Page, new { secret = others, code = StopCodeTo(bench, p1) }), HttpStatusCode.Gone, "expired_code", Expired);

        AssertAnswer(await PostAsync(bench, Code, new { secret }), HttpStatusCode.OK, "code_sent", CodeSent);
        AssertAnswer(await PostAsync(bench, Page, new { secret, code = Other(StopCodeTo(bench, e1)) }), HttpStatusCode.UnprocessableEntity, "wrong_code", Wrong);
        AssertAnswer(await PostAsync(bench, Page, new { secret, code = StopCodeTo(bench, e1) }), HttpStatusCode.OK, "stopped", Stopped);
        Assert.Equal(["stopped"], await OutcomesAsync(bench, account));
        Assert.Equal(challenge, await bench.ChallengeAsync(e1));
    }

    /// <summary>
    /// BP002-AC-51 as it is written: the holder of P1 asks a recovery that removes E1, and E1 is locked for signing in; the
    /// stop from E1's notice works during that lock and leaves it as it was.
    /// </summary>
    [Fact]
    public async Task BP002_AC_51_ASuspendedContactLockedForSigningInStopsItsRemoval()
    {
        await using var bench = await Bench.StartAsync(database, day: 21);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        Assert.Equal(HttpStatusCode.Accepted, await bench.SignInCodeAsync(e1));
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, p1), e1)).Status);
        var secret = await SecretAsync(bench, e1);
        Assert.Equal(
            ["1"],
            await bench.ReadAsync(
                "with locked as (update identity.code_challenges set consecutive_failures = 10, locked_until = @until where normalized_value = @v returning 1) select count(*)::text from locked",
                ("until", bench.Clock.Now.AddHours(24)), ("v", Normalized(e1))));
        var challenge = await bench.ChallengeAsync(e1);

        AssertAnswer(await PostAsync(bench, Code, new { secret }), HttpStatusCode.OK, "code_sent", CodeSent);
        AssertAnswer(await PostAsync(bench, Page, new { secret, code = StopCodeTo(bench, e1) }), HttpStatusCode.OK, "stopped", Stopped);

        Assert.Equal(["stopped"], await OutcomesAsync(bench, account));
        Assert.Equal([.. new[] { p1, e1 }.Order(StringComparer.Ordinal)], await bench.ContactsOfAsync(account));
        Assert.Equal(challenge, await bench.ChallengeAsync(e1));
    }

    /// <summary>
    /// ADR-ARCH-076, ADR-ARCH-049 decision 3: a wrong stop code takes none of the 100 wrong codes an address may enter in an
    /// hour, and an address that has entered them all still stops a recovery.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_076_AStopCodeNeitherTakesNorNeedsATryOfTheAddress()
    {
        await using var bench = await Bench.StartAsync(database, day: 22);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, e1), p1)).Status);
        var person = await bench.SignInAsync(Phone());
        var secret = await SecretAsync(bench, p1);
        AssertAnswer(await PostAsync(bench, Code, new { secret }), HttpStatusCode.OK, "code_sent", CodeSent);
        for (var i = 0; i < 99; i++)
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await bench.AddAsync(person, Email(), "12345678")).Status);

        for (var i = 0; i < 4; i++)
            AssertAnswer(await PostAsync(bench, Page, new { secret, code = Other(StopCodeTo(bench, p1)) }), HttpStatusCode.UnprocessableEntity, "wrong_code", Wrong);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await bench.AddAsync(person, Email(), "12345678")).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await bench.AddAsync(person, Email(), "12345678")).Status);
        AssertAnswer(await PostAsync(bench, Page, new { secret, code = StopCodeTo(bench, p1) }), HttpStatusCode.OK, "stopped", Stopped);
    }

    /// <summary>
    /// ADR-ARCH-049 decision 3: a second code before the notice's interval is refused with when to ask again and never
    /// locked, the interval doubling; 5 wrong codes void that code, and the next one works.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_049_Decision3_TheIntervalGrowsAndFiveWrongCodesVoidTheCode()
    {
        await using var bench = await Bench.StartAsync(database, day: 6);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, e1), p1)).Status);
        var secret = await SecretAsync(bench, p1);

        foreach (var seconds in new[] { 60, 120, 240 })
        {
            AssertAnswer(await PostAsync(bench, Code, new { secret }), HttpStatusCode.OK, "code_sent", CodeSent);
            var until = bench.Clock.Now.AddSeconds(seconds);
            for (var i = 0; i < 3; i++)
            {
                var refused = await PostAsync(bench, Code, new { secret });
                AssertAnswer(refused, HttpStatusCode.TooManyRequests, "too_soon", $"Trop de demandes de code. Réessayez après le {Date(until)}.");
                Assert.Equal(seconds.ToString(CultureInfo.InvariantCulture), refused.RetryAfter);
            }

            bench.Clock.Advance(TimeSpan.FromSeconds(seconds));
        }

        var voided = StopCodeTo(bench, p1);
        for (var wrong = 1; wrong < 5; wrong++)
            AssertAnswer(await PostAsync(bench, Page, new { secret, code = Other(voided) }), HttpStatusCode.UnprocessableEntity, "wrong_code", Wrong);
        AssertAnswer(await PostAsync(bench, Page, new { secret, code = Other(voided) }), HttpStatusCode.Gone, "expired_code", Expired);
        AssertAnswer(await PostAsync(bench, Page, new { secret, code = voided }), HttpStatusCode.Gone, "expired_code", Expired);

        await PostAsync(bench, Code, new { secret });
        AssertAnswer(await PostAsync(bench, Page, new { secret, code = StopCodeTo(bench, p1) }), HttpStatusCode.OK, "stopped", Stopped);
    }

    /// <summary>
    /// ADR-ARCH-047 decision 4, ADR-ARCH-049 decision 3: with the day's SMS ceiling reached and no Turnstile token, the
    /// stop code is sent; it is counted in the day's notices, never in the day's codes nor against the client's address.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_049_Decision3_NeitherTheCeilingNorTurnstileNorTheAddressLimitAppliesToAStopCode()
    {
        await using var bench = await Bench.StartAsync(database, day: 7, ceilings: ("Sms", "1"));
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, e1), p1)).Status);
        var secret = await SecretAsync(bench, p1);
        Assert.Equal(HttpStatusCode.Accepted, await bench.SignInCodeAsync(Phone()));
        Assert.Equal(HttpStatusCode.TooManyRequests, await bench.SignInCodeAsync(Phone()));
        var (verified, codes, notices) = (bench.Siteverify.Calls, await bench.DayCountAsync("sms"), await NoticeCountAsync(bench));

        // More posts than an address may make code requests in an hour; the address may then still ask for one.
        AssertAnswer(await PostAsync(bench, Code, new { secret }), HttpStatusCode.OK, "code_sent", CodeSent);
        for (var i = 0; i < 100; i++)
            Assert.Equal(HttpStatusCode.TooManyRequests, (await PostAsync(bench, Code, new { secret })).Status);

        Assert.Equal((verified, notices + 1), (bench.Siteverify.Calls, await NoticeCountAsync(bench)));
        Assert.Equal(codes, await bench.DayCountAsync("sms"));
        Assert.Equal(HttpStatusCode.Accepted, await bench.SignInCodeAsync(Email()));
        AssertAnswer(await PostAsync(bench, Page, new { secret, code = StopCodeTo(bench, p1) }), HttpStatusCode.OK, "stopped", Stopped);
    }

    /// <summary>
    /// ADR-ARCH-049 decision 3, ADR-ARCH-057 decision 10: an unknown, malformed, missing or stopped secret shows only that
    /// there is nothing to stop, whichever post it is given to; one whose recovery took effect shows it, with its date.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision10_EachSecretIsAnsweredByWhatBecameOfItsRecovery()
    {
        await using var bench = await Bench.StartAsync(database, day: 8);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, e1), p1)).Status);
        var secret = await SecretAsync(bench, p1);
        await PostAsync(bench, Code, new { secret });
        var code = StopCodeTo(bench, p1);

        foreach (var none in new[] { Unknown(), "not a secret", secret + "A", "", null })
            await AssertEndedAsync(none, HttpStatusCode.NotFound, "nothing_to_stop", NothingToStop, null);

        var at = new DateTimeOffset(2050, 8, 15, 9, 41, 30, TimeSpan.Zero);
        await bench.ExecuteAsync(
            """
            update identity.recoveries set outcome = 'took_effect', ended_at = @at where account_id = @id;
            update identity.notices set recovery_ended_at = @at where account_id = @id and recovery_id is not null;
            """,
            ("at", at), ("id", account));
        await AssertEndedAsync(
            secret, HttpStatusCode.Conflict, "took_effect",
            "Cette récupération a déjà pris effet le 15/08/2050 à 09:41 GMT. Si vous ne la reconnaissez pas, contactez l'opérateur au +2252722204000 ou à operateur@saasbtp.ci pour la contester. Si vous n'avez plus aucun contact de ce compte, demandez-lui une récupération assistée.",
            "Récupération déjà effectuée");

        await bench.ExecuteAsync("update identity.recoveries set outcome = 'stopped' where account_id = @id", ("id", account));
        await AssertEndedAsync(secret, HttpStatusCode.NotFound, "nothing_to_stop", NothingToStop, null);
        Assert.Single(bench.Stub.Sms, sms => sms.To == p1 && sms.Body!.Contains("code pour stopper", StringComparison.Ordinal));

        async Task AssertEndedAsync(string? named, HttpStatusCode acted, string outcome, string text, string? heading)
        {
            foreach (var (path, body, status) in new[]
                     {
                         (Notice, (object)new { secret = named }, HttpStatusCode.OK),
                         (Code, new { secret = named }, acted),
                         (Page, new { secret = named, code }, acted),
                     })
            {
                var answer = await PostAsync(bench, path, body);
                AssertAnswer(answer, status, outcome, text);
                Assert.Equal(heading, answer.Json["heading"]?.GetValue<string>());
            }
        }
    }

    /// <summary>
    /// A recovery that its requester cancelled, or that was stopped at sign-in (#283), leaves nothing to stop from its notice,
    /// even with a stop code sent before; one stopped from its notice leaves nothing to cancel.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_049_Decision6_ARecoveryEndedAnotherWayIsNotStoppedAgain()
    {
        await using var bench = await Bench.StartAsync(database, day: 23);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        foreach (var (asked, cancelled) in new[] { (0, true), (1, false) })
        {
            var awa = await bench.SignInAsync(account, e1);
            Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, awa, p1)).Status);
            var secret = await SecretAsync(bench, p1, asked);
            AssertAnswer(await PostAsync(bench, Code, new { secret }), HttpStatusCode.OK, "code_sent", CodeSent);
            var code = StopCodeTo(bench, p1);
            if (cancelled)
                Assert.Equal(HttpStatusCode.NoContent, (await RecoveryEndings.CancelAsync(bench, awa)).Status);
            else
                Assert.Equal(HttpStatusCode.NoContent, (await RecoveryEndings.StopAsync(bench, p1, await RecoveryEndings.CodeAsync(bench, p1))).Status);

            AssertAnswer(await PostAsync(bench, Page, new { secret, code }), HttpStatusCode.NotFound, "nothing_to_stop", NothingToStop);
            AssertAnswer(await PostAsync(bench, Notice, new { secret }), HttpStatusCode.OK, "nothing_to_stop", NothingToStop);
            bench.Clock.Advance(TimeSpan.FromHours(2));
        }

        Assert.Equal(["cancelled", "stopped"], await OutcomesAsync(bench, account));
        var requester = await bench.SignInAsync(account, e1);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, requester, p1)).Status);
        var last = await SecretAsync(bench, p1, 2);
        AssertAnswer(await PostAsync(bench, Code, new { secret = last }), HttpStatusCode.OK, "code_sent", CodeSent);
        AssertAnswer(await PostAsync(bench, Page, new { secret = last, code = StopCodeTo(bench, p1) }), HttpStatusCode.OK, "stopped", Stopped);
        Assert.Equal(HttpStatusCode.NotFound, (await RecoveryEndings.CancelAsync(bench, requester)).Status);
        Assert.Equal(["cancelled", "stopped", "stopped"], await OutcomesAsync(bench, account));
    }

    /// <summary>
    /// contract.md §6, ADR-ARCH-057 decision 10: with every category logged at Trace, no entry holds the secret, nor a code
    /// entered or sent, through every answer of the page, and no request carried the secret in its path or query.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision10_NoLogHoldsTheSecretOrACode()
    {
        await using var bench = await Bench.StartAsync(database, day: 9, configure: builder =>
        {
            foreach (var category in Categories)
                builder.UseSetting("Logging:LogLevel:" + category, "Trace");
        });
        var (p1, e1) = (Phone(), Email());
        var (account, codes) = await AccountWithFactorAsync(bench, p1, e1);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, p1), "factor")).Status);
        var secret = await SecretAsync(bench, e1);

        using (var page = await bench.Person.Client.GetAsync(new Uri(Page + "#" + secret, UriKind.Relative), Token))
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        await PostAsync(bench, Notice, new { secret });
        await PostAsync(bench, Code, new { secret });
        await PostAsync(bench, Code, new { secret });
        var code = StopCodeTo(bench, e1);
        await PostAsync(bench, Page, new { secret, code = Other(code) });
        await PostAsync(bench, Page, new { secret, factorCode = Other(codes[1]) });
        await PostAsync(bench, Page, new { secret, code, factorCode = codes[1] });
        AssertAnswer(await PostAsync(bench, Page, new { secret, code }), HttpStatusCode.OK, "stopped", Stopped);
        await PostAsync(bench, Notice, new { secret });

        var entries = bench.Person.Host.Logs.Entries;
        Assert.Contains(entries, entry => entry.Level == LogLevel.Trace);
        Assert.Contains(entries, entry => entry.Texts.Any(text => text.Contains(Notice, StringComparison.Ordinal)));
        foreach (var kept in new[] { secret, code, Other(code), codes[1], Other(codes[1]) })
            Assert.DoesNotContain(entries, entry => entry.Texts.Any(text => text.Contains(kept, StringComparison.Ordinal)));
    }

    /// <summary>
    /// contract.md §4: a stop code request is answered the same, its headers included, whether the notice's contact is
    /// still held by an account or by none.
    /// </summary>
    [Fact]
    public async Task ContractSection4_ACodeRequestIsAnsweredTheSameWhetherOrNotAnAccountHoldsTheContact()
    {
        await using var bench = await Bench.StartAsync(database, day: 10);
        var snapshots = new List<string>();
        foreach (var held in new[] { true, false })
        {
            var (p1, e1) = (Phone(), Email());
            var account = await bench.SeedAsync(p1, e1);
            Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, e1), p1)).Status);
            var secret = await SecretAsync(bench, p1);
            if (!held)
                await bench.ExecuteAsync("delete from identity.contacts where account_id = @id and value = @p1", ("id", account), ("p1", p1));

            snapshots.Add((await PostAsync(bench, Code, new { secret })).Snapshot);
            snapshots.Add((await PostAsync(bench, Code, new { secret })).Snapshot);
            Assert.Single(bench.Stub.Sms, sms => sms.To == p1 && sms.Body!.Contains("code pour stopper", StringComparison.Ordinal));
        }

        Assert.Equal(snapshots[..2], snapshots[2..]);
    }

    /// <summary>A client that leaves while its code is sent changes nothing: the code is sent, counted, and stops the recovery.</summary>
    [Fact]
    public async Task AClientThatLeavesDuringTheSendLosesNothingOfIt()
    {
        await using var bench = await Bench.StartAsync(database, day: 11);
        var (p1, e1) = (Phone(), Email());
        var account = await bench.SeedAsync(p1, e1);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(bench, await bench.SignInAsync(account, e1), p1)).Status);
        var secret = await SecretAsync(bench, p1);
        var notices = await NoticeCountAsync(bench);

        using (var leaving = CancellationTokenSource.CreateLinkedTokenSource(Token))
        {
            bench.Stub.Answer(request =>
            {
                leaving.Cancel();
                return ProviderStub.DefaultAnswer(request) with { Delay = TimeSpan.FromMilliseconds(300) };
            });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PostAsync(bench, Code, new { secret }, leaving.Token));
        }

        bench.Stub.Answer(ProviderStub.DefaultAnswer);
        await Bench.UntilAsync(async () => await NoticeCountAsync(bench) == notices + 1);
        AssertAnswer(await PostAsync(bench, Page, new { secret, code = StopCodeTo(bench, p1) }), HttpStatusCode.OK, "stopped", Stopped);
    }

    /// <summary>
    /// ADR-ARCH-080: the page is the same for every link, loads the host's one script and no inline one, says in French
    /// what it needs without script, and, as each answer, sets no cookie and is never stored, framed or given a referrer.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_080_ThePageLoadsTheHostsOneScriptAndNoOther()
    {
        await using var bench = await Bench.StartAsync(database, day: 12);

        using var page = await bench.Person.Client.GetAsync(new Uri(Page, UriKind.Relative), Token);
        var html = WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync(Token));
        Assert.Equal("text/html; charset=utf-8", page.Content.Headers.ContentType!.ToString());
        Assert.Equal(["<script src=\"/stop/page.js\" defer>"], Scripts().Matches(html).Select(match => match.Value));
        Assert.DoesNotMatch(@"\son\w+=|\sstyle=|<style|javascript:|\sname=""(?!viewport"")", html);
        foreach (var text in new[] { "Arrêter la récupération", "Code d'arrêt", "Recevoir un code d'arrêt", "Code de secours", "Réessayer" })
            Assert.Contains(text, html, StringComparison.Ordinal);

        // Before the script answers, or when it never runs, the opening text is all the page shows.
        Assert.Contains("<p id=\"stop-status\" role=\"status\" tabindex=\"-1\">Ouverture en cours. ", html, StringComparison.Ordinal);
        Assert.All(["<div id=\"stop-intro\" hidden", "<div id=\"stop-forms\" hidden", "<p id=\"stop-retry\" hidden"], hidden => Assert.Contains(hidden, html, StringComparison.Ordinal));

        using var script = await bench.Person.Client.GetAsync(new Uri("/stop/page.js", UriKind.Relative), Token);
        Assert.Equal("text/javascript; charset=utf-8", script.Content.Headers.ContentType!.ToString());
        using var post = await bench.Person.Client.PostAsync(new Uri(Notice, UriKind.Relative), JsonContent.Create(new { secret = Unknown() }), Token);
        foreach (var answer in new[] { page, script, post })
        {
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            Assert.False(answer.Headers.Contains("Set-Cookie"));
            Assert.True(answer.Headers.CacheControl!.NoStore);
            Assert.Equal("no-referrer", answer.Headers.GetValues("Referrer-Policy").Single());
            Assert.Equal("nosniff", answer.Headers.GetValues("X-Content-Type-Options").Single());
            // The page alone loads a stylesheet and an icon (ADR-ARCH-091): its script and its posts keep the console's policy.
            Assert.Equal(
                "default-src 'none'; script-src 'self'; connect-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'"
                + (answer == page ? "; style-src 'self'; img-src 'self'; font-src 'self'" : ""),
                answer.Headers.GetValues("Content-Security-Policy").Single());
        }
    }

    /// <summary>
    /// A body that cannot be read, that gives no code or both to the stop, or that is over 4 KB, with its length or
    /// chunked, is answered 400 with no body.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_080_ABodyThatCannotBeReadIsRefusedBare()
    {
        // Kestrel: the in-process server has no limit of a body's size.
        await using var person = await PersonRequests.StartAsync(database, kestrel: true);
        var secret = Unknown();
        var large = JsonSerializer.Serialize(new { secret, padding = new string('a', 4096) });
        (string Path, HttpContent Body, bool Chunked)[] refused =
        [
            (Notice, new StringContent("{}", Encoding.UTF8, "text/plain"), false),
            (Notice, new StringContent("[]", Encoding.UTF8, "application/json"), false),
            (Code, new StringContent("{\"secret\":", Encoding.UTF8, "application/json"), false),
            (Code, new StringContent("{\"secret\":1}", Encoding.UTF8, "application/json"), false),
            (Page, JsonContent.Create(new { secret }), false),
            (Page, JsonContent.Create(new { secret, code = "12345678", factorCode = "123456789012" }), false),
            (Notice, new StringContent(large, Encoding.UTF8, "application/json"), false),
            (Code, new StringContent(large, Encoding.UTF8, "application/json"), true),
            (Page, new StringContent(large, Encoding.UTF8, "application/json"), true),
        ];

        foreach (var (path, body, chunked) in refused)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = body };
            request.Headers.TransferEncodingChunked = chunked;
            using var answer = await person.Client.SendAsync(request, Token);
            Assert.Equal((path, HttpStatusCode.BadRequest), (path, answer.StatusCode));
            Assert.Empty(await answer.Content.ReadAsStringAsync(Token));
        }

        using var read = await person.Client.PostAsync(new Uri(Notice, UriKind.Relative), JsonContent.Create(new { secret, padding = new string('a', 3000) }), Token);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
    }

    [GeneratedRegex(@"/stop#(?<secret>[A-Za-z0-9_-]{22})(?![A-Za-z0-9_-])")]
    private static partial Regex Link();

    [GeneratedRegex(@"(?<!\d)\d{8}(?!\d)")]
    private static partial Regex Digits();

    [GeneratedRegex("<script[^>]*>")]
    private static partial Regex Scripts();

    private static string Unknown() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(16));

    private static string Other(string code) => (code[0] == '0' ? '1' : '0') + code[1..];

    /// <summary>contract.md §7's <c>{date}</c>, rounded up to the minute as a wait's end is shown.</summary>
    private static string Date(DateTimeOffset at) =>
        (at.Second == 0 ? at : at.AddSeconds(60 - at.Second)).UtcDateTime.ToString("dd'/'MM'/'yyyy 'à' HH':'mm 'GMT'", CultureInfo.InvariantCulture);

    private static Task<Answer> AskAsync(Bench bench, Signed person, params string[] removes) =>
        bench.PostAsync(person, PersonRequests.Recoveries, JsonContent.Create(new { removes }));

    /// <summary>An anonymous post of the page, with its whole answer.</summary>
    private static async Task<PageAnswer> PostAsync(Bench bench, string path, object body, CancellationToken? cancellationToken = null)
    {
        using var content = JsonContent.Create(body);
        using var answer = await bench.Person.Client.PostAsync(new Uri(path, UriKind.Relative), content, cancellationToken ?? Token);
        var text = await answer.Content.ReadAsStringAsync(Token);
        var headers = answer.Headers.Concat(answer.Content.Headers).Where(header => header.Key != "Date")
            .OrderBy(header => header.Key, StringComparer.Ordinal).Select(header => $"{header.Key}: {string.Join(",", header.Value)}");
        return new PageAnswer(
            answer.StatusCode,
            text,
            answer.Headers.TryGetValues("Retry-After", out var retry) ? retry.Single() : null,
            string.Join('\n', [((int)answer.StatusCode).ToString(CultureInfo.InvariantCulture), .. headers, text]));
    }

    private static void AssertAnswer(PageAnswer answer, HttpStatusCode status, string outcome, string text)
    {
        Assert.True(status == answer.Status, $"{status} expected: {answer.Snapshot}");
        Assert.Equal((outcome, text), (answer.Json["outcome"]!.GetValue<string>(), answer.Json["text"]!.GetValue<string>()));
    }

    /// <summary>The secret of the stop link sent to <paramref name="contact"/>, after the first <paramref name="seen"/>.</summary>
    private static async Task<string> SecretAsync(Bench bench, string contact, int seen = 0)
    {
        List<string> Sent() =>
            [.. Texts(bench, contact).Select(text => Link().Match(text)).Where(link => link.Success).Select(link => link.Groups["secret"].Value)];
        await Bench.UntilAsync(() => Sent().Count > seen);
        return Sent()[seen];
    }

    private static string StopCodeTo(Bench bench, string contact) =>
        Digits().Match(Texts(bench, contact).Last(text => text.Contains("code pour stopper", StringComparison.Ordinal))).Value;

    private static IEnumerable<string> Texts(Bench bench, string contact) =>
        contact.Contains('@', StringComparison.Ordinal)
            ? bench.Stub.Emails.Where(email => email.To.Contains(contact)).Select(email => email.Text!)
            : bench.Stub.Sms.Where(sms => sms.To == contact).Select(sms => sms.Body!);

    private static Task<List<string>> OutcomesAsync(Bench bench, Guid account) =>
        bench.ReadAsync("select coalesce(outcome, 'pending') from identity.recoveries where account_id = @id order by requested_at", ("id", account));

    private static Task<List<string>> UsedFactorCodesAsync(Bench bench, Guid account) =>
        bench.ReadAsync(
            "select count(*)::text from identity.factor_codes c join identity.factors f on f.id = c.factor_id where f.account_id = @id and c.used_at is not null",
            ("id", account));

    /// <summary>Every lock of the account's factor, as committed.</summary>
    private static Task<List<string>> LocksAsync(Bench bench, Guid account) =>
        bench.ReadAsync(
            """
            select access_failed_count::text || '|' || coalesce(lockout_end::text, '-') from identity.accounts where id = @id
            union all select f::text from identity.factor_failures f where f.account_id = @id
            """,
            ("id", account));

    private static async Task<int> NoticeCountAsync(Bench bench) =>
        int.Parse(
            Assert.Single(await bench.ReadAsync(
                "select coalesce(sum(sms_count), 0)::text from identity.daily_notice_counts where day = @day",
                ("day", DateOnly.FromDateTime(bench.Clock.Now.UtcDateTime)))),
            CultureInfo.InvariantCulture);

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

    /// <summary>An answer of the page's posts, and its whole response as text, its date removed.</summary>
    private sealed record PageAnswer(HttpStatusCode Status, string Body, string? RetryAfter, string Snapshot)
    {
        public JsonObject Json => JsonNode.Parse(Body)!.AsObject();
    }
}
