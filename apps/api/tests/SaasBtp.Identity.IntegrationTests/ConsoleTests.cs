using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The operator console's passkey sign-in (#285; ADR-ARCH-050 decision 2, ADR-ARCH-057 decisions 3 and 11,
/// ADR-ARCH-074), on the identity host and PostgreSQL, with a software authenticator and the host's clock.
/// </summary>
public sealed class ConsoleTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    /// <summary>Exactly the policy of ADR-ARCH-074 decision 7: the pages' stylesheet is not the console's (ADR-ARCH-091).</summary>
    private const string ConsolePolicy =
        "default-src 'none'; script-src 'self'; connect-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";

    private static readonly TimeSpan Inactivity = TimeSpan.FromMinutes(30);

    private static string NewName() => $"Awa Koné {Guid.NewGuid():N}";

    [Fact]
    public async Task AnOperatorEnrolsAPasskeyAndSignsInWithTheConsoleCookieOnPostgreSql()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var browser = new ConsoleBrowser(person.Client);
        using var authenticator = new TestAuthenticator();
        var name = NewName();
        var (account, secret, link) = await ConsoleBrowser.CreateOperatorAsync(person.Host.Services, Superuser, name);

        // The account: its identifier as user name, the operator role and the display name, no contact, no session.
        Assert.Equal([account.ToString("D")], await person.ReadAsync("select user_name from identity.accounts where id = @id", ("id", account)));
        Assert.Equal(
            ["display_name=" + name, "role=operator"],
            await person.ReadAsync("select claim_type || '=' || claim_value from identity.account_claims where user_id = @id order by 1", ("id", account)));
        Assert.Empty(await person.ReadAsync("select id::text from identity.contacts where account_id = @id", ("id", account)));

        var page = await browser.GetAsync("/console/enrol");
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("data-action=\"enrol\"", page.Body, StringComparison.Ordinal);
        Assert.Contains("<script src=\"/console/passkey.js\" defer></script>", page.Body, StringComparison.Ordinal);
        Assert.Equal("no-store", page.Headers.CacheControl?.ToString());
        Assert.Equal(ConsolePolicy, page.Headers.GetValues("Content-Security-Policy").Single());

        Assert.Equal(HttpStatusCode.NoContent, (await browser.EnrolAsync(authenticator, secret)).Status);
        // The passkey's row in the store of schema version 3, its data one JSON object; the secret used.
        Assert.Equal(
            ["object"],
            await person.ReadAsync("select jsonb_typeof(data) from identity.account_passkeys where user_id = @id", ("id", account)));
        Assert.Empty(await person.ReadAsync("select name from identity.account_tokens where user_id = @id", ("id", account)));

        var options = await browser.PostAsync("/console/sign-in/options", "{}");
        Assert.Equal(HttpStatusCode.OK, options.Status);
        AssertHardened(options.SetCookie(ConsoleBrowser.Ceremony));
        var signedIn = await browser.PostAsync("/console/sign-in", authenticator.Get(options.Body));
        Assert.Equal(HttpStatusCode.NoContent, signedIn.Status);
        AssertHardened(signedIn.SetCookie(ConsoleBrowser.Session));

        var shell = await browser.GetAsync("/console");
        Assert.Equal(HttpStatusCode.OK, shell.Status);
        Assert.Contains("Connecté : " + name, System.Net.WebUtility.HtmlDecode(shell.Body), StringComparison.Ordinal);
        Assert.Contains("data-action=\"sign-out\"", shell.Body, StringComparison.Ordinal);
        Assert.Equal(ConsolePolicy, shell.Headers.GetValues("Content-Security-Policy").Single());
        Assert.DoesNotContain(person.Host.Logs.Entries, entry => entry.Texts.Any(text => text.Contains(secret, StringComparison.Ordinal)));
        Assert.Contains(secret, link, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEnrolmentSecretIsRefusedTheSameUsedUnknownOrExpired()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var browser = new ConsoleBrowser(person.Client);
        using var first = new TestAuthenticator();
        using var second = new TestAuthenticator();
        var (_, used, _) = await ConsoleBrowser.CreateOperatorAsync(person.Host.Services, Superuser, NewName());
        Assert.Equal(HttpStatusCode.NoContent, (await browser.EnrolAsync(first, used)).Status);
        var (expiredAccount, expired, _) = await ConsoleBrowser.CreateOperatorAsync(person.Host.Services, Superuser, NewName());
        person.Clock.Advance(TimeSpan.FromHours(1));

        foreach (var secret in new[] { used, expired, "unknown-secret-of-the-right-length-0123456789abc" })
            (await browser.EnrolAsync(second, secret)).AssertRefused();
        Assert.Empty(await person.ReadAsync("select user_id::text from identity.account_passkeys where user_id = @id", ("id", expiredAccount)));
    }

    [Fact]
    public async Task TwoEnrolmentsWithOneSecretAtOnceStoreOnePasskey()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var (account, secret, _) = await ConsoleBrowser.CreateOperatorAsync(person.Host.Services, Superuser, NewName());
        using var first = new TestAuthenticator();
        using var second = new TestAuthenticator();
        var (a, b) = (new ConsoleBrowser(person.Client), new ConsoleBrowser(person.Client));
        var optionsA = await a.PostAsync("/console/enrol/options", JsonSerializer.Serialize(new { secret }));
        var optionsB = await b.PostAsync("/console/enrol/options", JsonSerializer.Serialize(new { secret }));

        var answers = await Task.WhenAll(
            a.PostAsync("/console/enrol", $$"""{"secret":"{{secret}}","credential":{{first.Create(optionsA.Body)}}}"""),
            b.PostAsync("/console/enrol", $$"""{"secret":"{{secret}}","credential":{{second.Create(optionsB.Body)}}}"""));

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Unauthorized], answers.Select(answer => answer.Status).Order());
        Assert.All(answers, answer => Assert.Empty(answer.Body));
        Assert.Single(await person.ReadAsync("select user_id::text from identity.account_passkeys where user_id = @id", ("id", account)));
        Assert.Empty(await person.ReadAsync("select name from identity.account_tokens where user_id = @id", ("id", account)));
    }

    [Fact]
    public async Task SigningOutEndsTheSessionAndItsCookieCopiedBeforeIsRefused()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var (browser, _, _) = await SignedInOperatorAsync(person);
        var copy = browser.CookieHeader;

        var signedOut = await browser.PostAsync("/console/sign-out", "{}");
        Assert.Equal(HttpStatusCode.NoContent, signedOut.Status);
        Assert.Contains("expires=Thu, 01 Jan 1970", signedOut.SetCookie(ConsoleBrowser.Session), StringComparison.OrdinalIgnoreCase);

        var replayed = await person.SendAsync(HttpMethod.Get, "/console", cookie: copy);
        Assert.Equal(HttpStatusCode.Unauthorized, replayed.Status);
        Assert.Empty(replayed.Body);
    }

    [Fact]
    public async Task ThirtyMinutesWithoutARequestEndTheSessionAndTwelveHoursEndItWhileActive()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var (browser, authenticator, _) = await SignedInOperatorAsync(person);
        using var _ = authenticator;

        person.Clock.Advance(Inactivity - TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/console")).Status);
        person.Clock.Advance(Inactivity - TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/console")).Status);
        person.Clock.Advance(Inactivity);
        var idle = await browser.GetAsync("/console");
        Assert.Equal(HttpStatusCode.Unauthorized, idle.Status);
        Assert.Empty(idle.Body);

        Assert.Equal(HttpStatusCode.NoContent, (await browser.SignInAsync(authenticator)).Status);
        var elapsed = TimeSpan.Zero;
        while (elapsed < TimeSpan.FromHours(12) - TimeSpan.FromMinutes(25))
        {
            person.Clock.Advance(TimeSpan.FromMinutes(25));
            elapsed += TimeSpan.FromMinutes(25);
            Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/console")).Status);
        }

        person.Clock.Advance(TimeSpan.FromHours(12) - elapsed);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/console")).Status);
    }

    [Fact]
    public async Task ARenewalAfterASignOutBringsNoSessionBackAndKeepsTheSignInInstant()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var store = person.Host.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get("Console").SessionStore!;
        var now = person.Clock.Now;
        AuthenticationTicket Ticket(string signedIn) => new(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "operator")], "Console")),
            new AuthenticationProperties(new Dictionary<string, string?> { [".console.signed-in"] = signedIn }) { ExpiresUtc = now + Inactivity },
            "Console");

        // A request authenticated before the sign-out, whose renewal runs after it: nothing comes back.
        var key = await store.StoreAsync(Ticket("first"), TestContext.Current.CancellationToken);
        Assert.NotNull(await store.RetrieveAsync(key, TestContext.Current.CancellationToken));
        await store.RemoveAsync(key, TestContext.Current.CancellationToken);
        await store.RenewAsync(key, Ticket("first"), TestContext.Current.CancellationToken);
        Assert.Null(await store.RetrieveAsync(key, TestContext.Current.CancellationToken));

        // A renewal keeps the sign-in instant the store holds, whatever the renewed ticket carries.
        var kept = await store.StoreAsync(Ticket("signed-in"), TestContext.Current.CancellationToken);
        await store.RenewAsync(kept, Ticket("later"), TestContext.Current.CancellationToken);
        Assert.Equal("signed-in", (await store.RetrieveAsync(kept, TestContext.Current.CancellationToken))!.Properties.Items[".console.signed-in"]);

        // An expired ticket is not renewed.
        person.Clock.Advance(Inactivity);
        await store.RenewAsync(kept, Ticket("signed-in"), TestContext.Current.CancellationToken);
        Assert.Null(await store.RetrieveAsync(kept, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnotherOperatorSigningInOnTheSameBrowserEndsTheFormerSessionAndCountsTwelveHoursFromItsOwnSignIn()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var browser = new ConsoleBrowser(person.Client);
        var (first, firstName) = await EnrolledOperatorAsync(person, browser);
        var (second, secondName) = await EnrolledOperatorAsync(person, browser);
        using var _ = first;
        using var __ = second;

        Assert.Equal(HttpStatusCode.NoContent, (await browser.SignInAsync(first)).Status);
        var former = browser.Cookies[ConsoleBrowser.Session];
        await KeepActiveAsync(person, browser, TimeSpan.FromHours(6));

        // The next operator signs in on the browser that still presents the first one's valid session.
        Assert.Equal(HttpStatusCode.NoContent, (await browser.SignInAsync(second)).Status);
        Assert.NotEqual(former, browser.Cookies[ConsoleBrowser.Session]);
        var shell = WebUtility.HtmlDecode((await browser.GetAsync("/console")).Body);
        Assert.Contains("Connecté : " + secondName, shell, StringComparison.Ordinal);
        Assert.DoesNotContain(firstName, shell, StringComparison.Ordinal);

        // The first session's cookie, copied before, resolves to no one now.
        var replayed = await person.SendAsync(HttpMethod.Get, "/console", cookie: $"{ConsoleBrowser.Session}={former}");
        Assert.Equal(HttpStatusCode.Unauthorized, replayed.Status);
        Assert.Empty(replayed.Body);

        await AssertEndsTwelveHoursAfterItsSignInAsync(person, browser, TimeSpan.FromHours(6));
    }

    [Fact]
    public async Task AnOperatorSigningInAgainGetsANewSessionWhoseTwelveHoursCountFromThatSignIn()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var browser = new ConsoleBrowser(person.Client);
        var (authenticator, name) = await EnrolledOperatorAsync(person, browser);
        using var _ = authenticator;

        Assert.Equal(HttpStatusCode.NoContent, (await browser.SignInAsync(authenticator)).Status);
        var former = browser.Cookies[ConsoleBrowser.Session];
        await KeepActiveAsync(person, browser, TimeSpan.FromHours(6));

        Assert.Equal(HttpStatusCode.NoContent, (await browser.SignInAsync(authenticator)).Status);
        Assert.NotEqual(former, browser.Cookies[ConsoleBrowser.Session]);
        Assert.Contains("Connecté : " + name, WebUtility.HtmlDecode((await browser.GetAsync("/console")).Body), StringComparison.Ordinal);
        var replayed = await person.SendAsync(HttpMethod.Get, "/console", cookie: $"{ConsoleBrowser.Session}={former}");
        Assert.Equal(HttpStatusCode.Unauthorized, replayed.Status);
        Assert.Empty(replayed.Body);

        await AssertEndsTwelveHoursAfterItsSignInAsync(person, browser, TimeSpan.FromHours(6));
    }

    [Fact]
    public async Task AnonymousCeremonyOptionsHoldNothingOnTheHostAndCannotKeepAnOperatorFromSigningIn()
    {
        // Every ticket store the console's cookie schemes hold is made full after one ticket: the next store
        // throws, as the console's store does when full. Only the operator's own session may take that place.
        await using var person = await PersonRequests.StartAsync(database, configure: builder => builder.ConfigureServices(services =>
            services.PostConfigureAll<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>(options =>
            {
                if (options.SessionStore is { } store)
                    options.SessionStore = new FullAfterOneTicket(store);
            })));
        var cookies = person.Host.Services.GetRequiredService<IOptionsMonitor<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>();
        Assert.Null(cookies.Get(Microsoft.AspNetCore.Identity.IdentityConstants.TwoFactorUserIdScheme).SessionStore);

        var browser = new ConsoleBrowser(person.Client);
        var (authenticator, _) = await EnrolledOperatorAsync(person, browser);
        using var _ = authenticator;

        // Anonymous callers, without any cookie, ask for sign-in and enrolment options many times over.
        for (var request = 0; request < 50; request++)
        {
            var anonymous = new ConsoleBrowser(person.Client);
            Assert.Equal(HttpStatusCode.OK, (await anonymous.PostAsync("/console/sign-in/options", "{}")).Status);
        }

        var signedIn = await browser.SignInAsync(authenticator);
        Assert.Equal(HttpStatusCode.NoContent, signedIn.Status);
        Assert.NotNull(signedIn.SetCookie(ConsoleBrowser.Session));
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/console")).Status);
    }

    [Fact]
    public async Task TheSchemesAreSeparatedTheConsoleCookieOnPersonEndpointsAndAPersonTokenOnTheConsole()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var session = await person.SignInAsync();
        var (browser, _, _) = await SignedInOperatorAsync(person);
        var console = browser.CookieHeader;

        // A console endpoint: without its cookie, and with a person's valid token for this host, refused.
        foreach (var (method, path) in new[] { (HttpMethod.Get, "/console"), (HttpMethod.Post, "/console/sign-out") })
        {
            foreach (var answer in new[]
                     {
                         await person.SendAsync(method, path),
                         await person.SendAsync(method, path, session.IdentityToken),
                     })
            {
                Assert.Equal(HttpStatusCode.Unauthorized, answer.Status);
                Assert.Empty(answer.Body);
                Assert.DoesNotContain("Bearer", answer.Challenges);
            }
        }

        Assert.Equal(HttpStatusCode.OK, (await person.MeansAsync(session.IdentityToken)).Status);

        // Every person endpoint, as the host maps it: the console cookie authenticates none.
        var personEndpoints = PersonEndpoints(person.Host.Services);
        Assert.Contains((HttpMethod.Get, PersonRequests.Means), personEndpoints);
        foreach (var (method, path) in personEndpoints)
            (await person.SendAsync(method, path, cookie: console)).AssertBare401();

        // The console's anonymous endpoints answer without either.
        foreach (var path in new[] { "/console/sign-in", "/console/enrol", "/console/passkey.js" })
            Assert.Equal(HttpStatusCode.OK, (await person.SendAsync(HttpMethod.Get, path)).Status);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/console")).Status);
    }

    [Fact]
    public async Task APersonsAccountCannotSignInToTheConsoleNorAForgedOrReplayedAssertion()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var (browser, authenticator, account) = await SignedInOperatorAsync(person);
        using var _ = authenticator;
        var stranger = new ConsoleBrowser(person.Client);

        // The sign count the store holds, sent again, as a replay does; then a signature that does not verify.
        authenticator.RepeatSignCount = true;
        (await stranger.SignInAsync(authenticator)).AssertRefused();
        authenticator.RepeatSignCount = false;
        (await stranger.SignInAsync(authenticator, wrongSignature: true)).AssertRefused();
        Assert.Equal(HttpStatusCode.NoContent, (await stranger.SignInAsync(authenticator)).Status);

        // The same passkey given to a person's account, as no flow does: that account is no operator.
        var (personAccount, _) = await person.SeedAsync();
        await person.ReadAsync(
            "update identity.account_passkeys set user_id = @person where user_id = @operator returning user_id::text",
            ("person", personAccount), ("operator", account));
        authenticator.UserHandle = TestAuthenticator.HandleOf(personAccount);
        (await new ConsoleBrowser(person.Client).SignInAsync(authenticator)).AssertRefused();
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/console")).Status);
    }

    [Fact]
    public async Task ACompletedSignInCeremonyPresentedAgainIsRefusedForAnAuthenticatorThatKeepsNoCounter()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var browser = new ConsoleBrowser(person.Client);
        using var authenticator = new TestAuthenticator { KeepsNoSignCount = true };
        var (_, secret, _) = await ConsoleBrowser.CreateOperatorAsync(person.Host.Services, Superuser, NewName());
        Assert.Equal(HttpStatusCode.NoContent, (await browser.EnrolAsync(authenticator, secret)).Status);

        // A ceremony completed once: its cookie and its assertion, both copied before the sign-in.
        var options = await browser.PostAsync("/console/sign-in/options", "{}");
        Assert.Equal(HttpStatusCode.OK, options.Status);
        var ceremony = browser.Cookies[ConsoleBrowser.Ceremony];
        var assertion = authenticator.Get(options.Body);
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/console/sign-in", assertion)).Status);
        Assert.Equal(0u, authenticator.SignCount);

        // Presented again, within the ceremony's 5 minutes, after the session it opened has been signed out.
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/console/sign-out", "{}")).Status);
        var replay = new ConsoleBrowser(person.Client);
        replay.Cookies[ConsoleBrowser.Ceremony] = ceremony;
        (await replay.PostAsync("/console/sign-in", assertion)).AssertRefused();

        // A fresh ceremony with the same authenticator still signs in.
        Assert.Equal(HttpStatusCode.NoContent, (await new ConsoleBrowser(person.Client).SignInAsync(authenticator)).Status);
    }

    [Fact]
    public async Task ARefusalOfTheConsolesPolicyCarriesTheConsolesHeaders()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var browser = new ConsoleBrowser(person.Client);

        foreach (var answer in new[] { await browser.GetAsync("/console"), await browser.PostAsync("/console/sign-out", "{}") })
        {
            answer.AssertRefused();
            Assert.Equal("no-store", answer.Headers.CacheControl?.ToString());
            Assert.Equal(ConsolePolicy, answer.Headers.GetValues("Content-Security-Policy").Single());
            Assert.Equal("no-referrer", answer.Headers.GetValues("Referrer-Policy").Single());
            Assert.Equal("nosniff", answer.Headers.GetValues("X-Content-Type-Options").Single());
        }
    }

    [Fact]
    public async Task AnAssertionNamingAPersonsAccountIsRefusedWithoutLockingItsRow()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var (personAccount, _) = await person.SeedAsync();
        using var authenticator = new TestAuthenticator { UserHandle = TestAuthenticator.HandleOf(personAccount) };

        // The person's row is locked by a unit of work of the person's own: an anonymous sign-in naming it neither
        // waits for that lock nor takes it, and is refused as any assertion of an account that is no operator.
        await using (await person.HoldAsync("select id from identity.accounts where id = @id for update", ("id", personAccount)))
        {
            var answer = await new ConsoleBrowser(person.Client).SignInAsync(authenticator)
                .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            answer.AssertRefused();
        }
    }

    [Fact]
    public async Task ALockedOutOperatorCannotSignIn()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var (browser, authenticator, account) = await SignedInOperatorAsync(person);
        using var _ = authenticator;

        await person.ReadAsync(
            "update identity.accounts set lockout_enabled = true, lockout_end = @until where id = @id returning id::text",
            ("until", person.Clock.Now.AddDays(1)), ("id", account));

        (await new ConsoleBrowser(person.Client).SignInAsync(authenticator)).AssertRefused();
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/console")).Status);
    }

    /// <summary>
    /// The command without its display name serves nothing (ADR-ARCH-074 decision 5): the host's binary, run as the
    /// maintainer types it, writes why to the standard error and exits 1, without ever listening.
    /// </summary>
    [Fact]
    public async Task CreateOperatorWithoutADisplayNameServesNothingAndExits1()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));

        var exit = await IsolatedHost.RunToExitAsync("Development", new Dictionary<string, string>(), timeout.Token, ["create-operator"]);

        Assert.False(exit.Listened, "The host started.");
        Assert.Equal(1, exit.ExitCode);
        Assert.Contains("create-operator \"<display name>\"", string.Join(Environment.NewLine, exit.Errors), StringComparison.Ordinal);
    }

    /// <summary>Without the database, the command serves nothing: it names the setting and exits 1 (ADR-ARCH-074 decision 5).</summary>
    [Fact]
    public async Task CreateOperatorWithoutTheDatabaseServesNothingAndExits1()
    {
        var exit = await RunCommandAsync(new Dictionary<string, string>(), ["create-operator", "Awa Koné"]);

        Assert.False(exit.Listened, "The host started.");
        Assert.Equal(1, exit.ExitCode);
        Assert.Contains("set ConnectionStrings__SaasBtp", string.Join(Environment.NewLine, exit.Errors), StringComparison.Ordinal);
    }

    /// <summary>
    /// With the Messages group set but not valid, the command serves nothing and touches no database: it writes the
    /// group's rule to the standard error and exits 1, as for the group unset (ADR-ARCH-074 decision 5). The
    /// connection string names no server that answers: the settings are read before any unit of work.
    /// </summary>
    [Fact]
    public async Task CreateOperatorWithAnInvalidMessagesGroupServesNothingAndExits1()
    {
        var settings = new Dictionary<string, string>
        {
            [HostSettings.ConnectionString] = "Host=127.0.0.1;Port=1;Database=saasbtp;Username=saasbtp_identity;Timeout=1",
            ["Messages__PlatformName"] = "SaaS BTP",
        };

        var exit = await RunCommandAsync(settings, ["create-operator", "Awa Koné"]);

        Assert.False(exit.Listened, "The host started.");
        Assert.Equal(1, exit.ExitCode);
        Assert.Contains("Messages:IdentityOrigin must be set", string.Join(Environment.NewLine, exit.Errors), StringComparison.Ordinal);
    }

    private static async Task<HostExit> RunCommandAsync(Dictionary<string, string> settings, string[] command)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        return await IsolatedHost.RunToExitAsync("Development", settings, timeout.Token, command);
    }

    private string Superuser => database.Migrated.Database.SuperuserConnectionString;

    /// <summary>An operator created and enrolled on the browser given, not signed in: its authenticator and name.</summary>
    private async Task<(TestAuthenticator Authenticator, string Name)> EnrolledOperatorAsync(PersonRequests person, ConsoleBrowser browser)
    {
        var authenticator = new TestAuthenticator();
        var name = NewName();
        var (_, secret, _) = await ConsoleBrowser.CreateOperatorAsync(person.Host.Services, Superuser, name);
        Assert.Equal(HttpStatusCode.NoContent, (await browser.EnrolAsync(authenticator, secret)).Status);
        return (authenticator, name);
    }

    /// <summary>Requests the shell every 20 minutes for the duration given, each answered.</summary>
    private static async Task KeepActiveAsync(PersonRequests person, ConsoleBrowser browser, TimeSpan duration)
    {
        var step = TimeSpan.FromMinutes(20);
        for (var elapsed = TimeSpan.Zero; elapsed < duration; elapsed += step)
        {
            person.Clock.Advance(step);
            Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/console")).Status);
        }
    }

    /// <summary>
    /// The session signed in now, the earlier one having been signed in the interval given before, outlives the
    /// earlier one's 12 hours and ends 12 hours after its own sign-in, while active.
    /// </summary>
    private static async Task AssertEndsTwelveHoursAfterItsSignInAsync(PersonRequests person, ConsoleBrowser browser, TimeSpan earlier)
    {
        var twelveHours = TimeSpan.FromHours(12);
        await KeepActiveAsync(person, browser, twelveHours - earlier);
        await KeepActiveAsync(person, browser, earlier - TimeSpan.FromMinutes(20));
        person.Clock.Advance(TimeSpan.FromMinutes(20));
        var ended = await browser.GetAsync("/console");
        Assert.Equal(HttpStatusCode.Unauthorized, ended.Status);
        Assert.Empty(ended.Body);
    }

    /// <summary>A ticket store full after one ticket: it throws on the next, as the console's does when full.</summary>
    private sealed class FullAfterOneTicket(Microsoft.AspNetCore.Authentication.Cookies.ITicketStore inner)
        : Microsoft.AspNetCore.Authentication.Cookies.ITicketStore
    {
        private int _stored;

        public Task<string> StoreAsync(Microsoft.AspNetCore.Authentication.AuthenticationTicket ticket) =>
            Interlocked.Increment(ref _stored) > 1
                ? throw new InvalidOperationException("The ticket store is full.")
                : inner.StoreAsync(ticket);

        public Task RenewAsync(string key, Microsoft.AspNetCore.Authentication.AuthenticationTicket ticket) => inner.RenewAsync(key, ticket);

        public Task<Microsoft.AspNetCore.Authentication.AuthenticationTicket?> RetrieveAsync(string key) => inner.RetrieveAsync(key);

        public Task RemoveAsync(string key) => inner.RemoveAsync(key);

        // The handler calls these: each is passed on as it is, so that the store's own behaviour is kept.
        public Task<string> StoreAsync(
            Microsoft.AspNetCore.Authentication.AuthenticationTicket ticket, Microsoft.AspNetCore.Http.HttpContext httpContext, CancellationToken cancellationToken) =>
            Interlocked.Increment(ref _stored) > 1
                ? throw new InvalidOperationException("The ticket store is full.")
                : inner.StoreAsync(ticket, httpContext, cancellationToken);

        public Task RenewAsync(
            string key, Microsoft.AspNetCore.Authentication.AuthenticationTicket ticket, Microsoft.AspNetCore.Http.HttpContext httpContext, CancellationToken cancellationToken) =>
            inner.RenewAsync(key, ticket, httpContext, cancellationToken);

        public Task<Microsoft.AspNetCore.Authentication.AuthenticationTicket?> RetrieveAsync(
            string key, Microsoft.AspNetCore.Http.HttpContext httpContext, CancellationToken cancellationToken) =>
            inner.RetrieveAsync(key, httpContext, cancellationToken);

        public Task RemoveAsync(string key, Microsoft.AspNetCore.Http.HttpContext httpContext, CancellationToken cancellationToken) =>
            inner.RemoveAsync(key, httpContext, cancellationToken);
    }

    /// <summary>An operator created, enrolled and signed in, on a browser of its own.</summary>
    private async Task<(ConsoleBrowser Browser, TestAuthenticator Authenticator, Guid Account)> SignedInOperatorAsync(PersonRequests person)
    {
        var browser = new ConsoleBrowser(person.Client);
        var authenticator = new TestAuthenticator();
        var (account, secret, _) = await ConsoleBrowser.CreateOperatorAsync(person.Host.Services, Superuser, NewName());
        Assert.Equal(HttpStatusCode.NoContent, (await browser.EnrolAsync(authenticator, secret)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await browser.SignInAsync(authenticator)).Status);
        Assert.True(browser.Cookies.ContainsKey(ConsoleBrowser.Session));
        return (browser, authenticator, account);
    }

    /// <summary>The host's person endpoints: every route neither anonymous nor the console's, each with each of its methods.</summary>
    private static List<(HttpMethod Method, string Path)> PersonEndpoints(IServiceProvider services) =>
        [.. services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null
                && !endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(data => data.Policy == "Console"))
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"])
                .Select(method => (new HttpMethod(method), "/" + endpoint.RoutePattern.RawText!.TrimStart('/'))))
            .Distinct()];

    /// <summary>A cookie the <c>__Host-</c> prefix admits, <c>HttpOnly</c>, <c>SameSite=Strict</c>, and a session cookie.</summary>
    private static void AssertHardened(string? setCookie)
    {
        Assert.NotNull(setCookie);
        var attributes = setCookie.Split(';').Skip(1).Select(part => part.Trim().ToLowerInvariant()).ToList();
        Assert.Contains("path=/", attributes);
        Assert.Contains("secure", attributes);
        Assert.Contains("httponly", attributes);
        Assert.Contains("samesite=strict", attributes);
        Assert.DoesNotContain(attributes, attribute => attribute.StartsWith("expires=", StringComparison.Ordinal)
            || attribute.StartsWith("max-age=", StringComparison.Ordinal) || attribute.StartsWith("domain=", StringComparison.Ordinal));
    }
}
