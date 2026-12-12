namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// Ending sessions on the identity host's real pipeline and PostgreSQL (#274): signing out and ending every
/// other session (TSK-10, ADR-ARCH-044 decision 5), the requests in flight meanwhile (ADR-ARCH-057 decision 4)
/// and the units of work that meet (its decision 5, ADR-ARCH-061 decisions 2 and 10).
/// </summary>
public sealed class SessionEndingTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    /// <summary>The ending part of the lost phone: the sessions of every other device, and of no other account.</summary>
    [Fact]
    public async Task BP002_AC_36_BP002_AC_61_EndingEveryOtherSessionEndsThemAtTheirNextRequest()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var (account, contact) = await person.SeedAsync();
        var lost = await person.SignInAsync(account, contact);
        var kept = await person.SignInAsync(account, contact);
        var tablet = await person.SignInAsync(account, contact);
        var stranger = await person.SignInAsync();

        (await person.EndOthersAsync(kept.IdentityToken)).AssertNoContent();

        foreach (var ended in new[] { lost, tablet })
        {
            Assert.Equal("revoked", await person.SessionStatusAsync(ended.Session));
            Assert.Equal(["revoked"], await person.TokenStatusesAsync(ended.Session));
            foreach (var (method, path) in PersonRequests.Operations)
                (await person.SendAsync(method, path, ended.IdentityToken)).AssertBare401();
            await RefreshRefusedAsync(person, ended);
            Assert.False(await IsActiveForTheApiAsync(ended));
        }

        foreach (var active in new[] { kept, stranger })
        {
            Assert.Equal(HttpStatusCode.OK, (await person.MeansAsync(active.IdentityToken)).Status);
            Assert.Equal(HttpStatusCode.OK, (await person.RefreshAsync(active.RefreshToken)).Status);
            Assert.True(await IsActiveForTheApiAsync(active));
        }

        // With nothing left to end, it is done too.
        (await person.EndOthersAsync(kept.IdentityToken)).AssertNoContent();
    }

    /// <summary>The session part of signing out: this session, and no other.</summary>
    [Fact]
    public async Task BP002_AC_64_SigningOutEndsThisSessionOnly()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var (account, contact) = await person.SeedAsync();
        var session = await person.SignInAsync(account, contact);
        var other = await person.SignInAsync(account, contact);

        (await person.SignOutAsync(session.IdentityToken)).AssertNoContent();

        Assert.Equal("revoked", await person.SessionStatusAsync(session.Session));
        Assert.Equal(["revoked"], await person.TokenStatusesAsync(session.Session));
        foreach (var (method, path) in PersonRequests.Operations)
            (await person.SendAsync(method, path, session.IdentityToken)).AssertBare401();
        await RefreshRefusedAsync(person, session);
        Assert.False(await IsActiveForTheApiAsync(session));
        Assert.Equal(HttpStatusCode.OK, (await person.MeansAsync(other.IdentityToken)).Status);
        Assert.Equal(HttpStatusCode.OK, (await person.RefreshAsync(other.RefreshToken)).Status);
    }

    /// <summary>A sign-in whose code nobody exchanged yet is ended with the others: its code gives no session afterwards.</summary>
    [Fact]
    public async Task BP002_AC_61_ASignInNotExchangedYetGivesNoSessionAfterwards()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var (account, contact) = await person.SeedAsync();
        var session = await person.SignInAsync(account, contact);
        var pending = await SignInStandInHost.AuthorizeAsync(person.Client, account, contact);

        (await person.EndOthersAsync(session.IdentityToken)).AssertNoContent();

        var (status, body) = await SignInStandInHost.ExchangeAsync(person.Client, pending);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (status, body?.GetProperty("error").GetString()));
    }

    /// <summary>
    /// contract.md §5, "A request whose session ends in flight", the request first: it holds its session, so
    /// the sign-out waits for it and it is answered; the next one is refused.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_061_Decision10_ASignOutWaitsForARequestOfItsSessionAndNeitherDeadlocks()
    {
        const string Application = "in-flight-first";
        await using var person = await PersonRequests.StartAsync(database, connectionString: PersonRequests.Named(database, Application));
        var session = await person.SignInAsync();

        Task<PersonAnswer> read;
        Task<PersonAnswer> signOut;
        // The read holds its account's row when it meets this lock.
        await using (var contacts = await person.HoldAsync("lock table identity.contacts in access exclusive mode"))
        {
            read = person.MeansAsync(session.IdentityToken);
            await person.WaitingAsync(Application, 1);
            signOut = person.SignOutAsync(session.IdentityToken);
            await person.WaitingAsync(Application, 2);
            Assert.Equal("valid", await person.SessionStatusAsync(session.Session));
            await contacts.ReleaseAsync();
        }

        Assert.Equal(HttpStatusCode.OK, (await Ended(read)).Status);
        (await Ended(signOut)).AssertNoContent();
        (await person.MeansAsync(session.IdentityToken)).AssertBare401();
        AssertNoDeadlock(person);
    }

    /// <summary>
    /// The same, the session ended first: a request already past the host's check, and waiting for its
    /// account's row, finds its session ended under the lock, and writes nothing.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision4_ARequestWhoseSessionEndedMeanwhileWritesNothing()
    {
        const string Application = "in-flight-second";
        await using var person = await PersonRequests.StartAsync(database, connectionString: PersonRequests.Named(database, Application));
        foreach (var (method, path) in PersonRequests.Operations)
        {
            var (account, contact) = await person.SeedAsync();
            var session = await person.SignInAsync(account, contact);
            var other = await person.SignInAsync(account, contact);
            Task<PersonAnswer> request;
            List<string> before;
            await using (var row = await person.HoldAsync("select id from identity.accounts where id = @id for update", ("id", account)))
            {
                request = person.SendAsync(method, path, session.IdentityToken);
                await person.WaitingAsync(Application, 1);
                await person.ReadAsync("update identity.authorizations set status = 'revoked' where id = @id returning id::text", ("id", session.Session));
                before = await person.SnapshotAsync();
                await row.ReleaseAsync();
            }

            (await Ended(request)).AssertBare401();
            Assert.Equal(before, await person.SnapshotAsync());
            Assert.Equal("valid", await person.SessionStatusAsync(other.Session));
        }
    }

    /// <summary>
    /// The 30 days are compared with the clock once the session's row is held (ADR-ARCH-044 decision 4): a
    /// request accepted before they end, that waits for that row while they do, is refused and writes nothing.
    /// One that waits as long and gets the row a second earlier is answered.
    /// </summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(0, true)]
    public async Task ADR_ARCH_044_Decision4_ARequestThatWaitsForItsSessionPastItsThirtyDaysIsRefused(int secondsWaited, bool answered)
    {
        var application = $"deadline-{secondsWaited}";
        await using var person = await PersonRequests.StartAsync(database, connectionString: PersonRequests.Named(database, application));
        foreach (var (method, path) in PersonRequests.Operations)
        {
            var (account, contact) = await person.SeedAsync();
            var session = await person.SignInAsync(account, contact);
            person.Clock.Advance(TimeSpan.FromDays(30) - TimeSpan.FromMinutes(1));
            var other = await person.SignInAsync(account, contact);
            var (status, body) = await person.RefreshAsync(session.RefreshToken, "identity");
            Assert.Equal(HttpStatusCode.OK, status);
            var token = body!.Value.GetProperty("access_token").GetString()!;
            person.Clock.Advance(TimeSpan.FromSeconds(59));

            Task<PersonAnswer> request;
            var before = await person.SnapshotAsync();
            await using (var row = await person.HoldAsync("select id from identity.authorizations where id = @id for update", ("id", session.Session)))
            {
                request = person.SendAsync(method, path, token);
                await person.WaitingAsync(application, 1);
                person.Clock.Advance(TimeSpan.FromSeconds(secondsWaited));
                await row.ReleaseAsync();
            }

            var answer = await Ended(request);
            if (answered)
            {
                Assert.Equal(method == HttpMethod.Get ? HttpStatusCode.OK : HttpStatusCode.NoContent, answer.Status);
                continue;
            }

            answer.AssertBare401();
            Assert.Equal(before, await person.SnapshotAsync());
            Assert.Equal("valid", await person.SessionStatusAsync(other.Session));
        }
    }

    /// <summary>Two sessions of one account, each ending the other: one ends the other, which is then refused.</summary>
    [Fact]
    public async Task ADR_ARCH_061_Decision2_TwoSessionsEndingEachOtherLeaveExactlyOne()
    {
        const string Application = "each-other";
        await using var person = await PersonRequests.StartAsync(database, connectionString: PersonRequests.Named(database, Application));
        var (account, contact) = await person.SeedAsync();
        var first = await person.SignInAsync(account, contact);
        var second = await person.SignInAsync(account, contact);

        var answers = await AtOnceAsync(
            person, Application, account, () => person.EndOthersAsync(first.IdentityToken), () => person.EndOthersAsync(second.IdentityToken));

        var winner = Assert.Single(answers, answer => answer.Status == HttpStatusCode.NoContent);
        Assert.Single(answers, answer => !ReferenceEquals(answer, winner)).AssertBare401();
        string[] statuses = [await person.SessionStatusAsync(first.Session), await person.SessionStatusAsync(second.Session)];
        Assert.Equal(["revoked", "valid"], statuses.Order(StringComparer.Ordinal));
        AssertNoDeadlock(person);
    }

    [Fact]
    public async Task ADR_ARCH_061_Decision2_SigningOutWhileAnotherSessionEndsEveryOtherEndsWithoutADeadlock()
    {
        const string Application = "sign-out-others";
        await using var person = await PersonRequests.StartAsync(database, connectionString: PersonRequests.Named(database, Application));
        var (account, contact) = await person.SeedAsync();
        var leaving = await person.SignInAsync(account, contact);
        var staying = await person.SignInAsync(account, contact);

        var answers = await AtOnceAsync(
            person, Application, account, () => person.SignOutAsync(leaving.IdentityToken), () => person.EndOthersAsync(staying.IdentityToken));

        // Signed out first, or found ended by the other.
        Assert.Contains(answers[0].Status, new[] { HttpStatusCode.NoContent, HttpStatusCode.Unauthorized });
        answers[1].AssertNoContent();
        Assert.Equal("revoked", await person.SessionStatusAsync(leaving.Session));
        Assert.Equal("valid", await person.SessionStatusAsync(staying.Session));
        AssertNoDeadlock(person);
    }

    /// <summary>
    /// An ordinary refresh and the sign-out of its session, both waiting for the same token: whichever goes
    /// first, the session is ended, and nothing the refresh gave is accepted (ADR-ARCH-061 decision 9).
    /// </summary>
    [Fact]
    public async Task BP002_AC_61_ARefreshConcurrentWithTheSignOutOfItsSessionKeepsNothing()
    {
        const string Application = "refresh-sign-out";
        await using var person = await PersonRequests.StartAsync(database, connectionString: PersonRequests.Named(database, Application));
        var session = await person.SignInAsync();

        Task<(HttpStatusCode Status, JsonElement? Body)> refresh;
        Task<PersonAnswer> signOut;
        await using (var tokens = await person.HoldAsync(
                         "select id from identity.tokens where authorization_id = @id for update", ("id", session.Session)))
        {
            refresh = person.RefreshAsync(session.RefreshToken, "identity");
            await person.WaitingAsync(Application, 1);
            signOut = person.SignOutAsync(session.IdentityToken);
            await person.WaitingAsync(Application, 2);
            await tokens.ReleaseAsync();
        }

        (await Ended(signOut)).AssertNoContent();
        var (status, body) = await refresh.WaitAsync(PersonRequests.Patience, TestContext.Current.CancellationToken);
        Assert.Contains(status, new[] { HttpStatusCode.OK, HttpStatusCode.BadRequest });
        Assert.Equal("revoked", await person.SessionStatusAsync(session.Session));
        if (status == HttpStatusCode.OK)
        {
            (await person.MeansAsync(body!.Value.GetProperty("access_token").GetString())).AssertBare401();
            Assert.Equal(HttpStatusCode.BadRequest, (await person.RefreshAsync(body.Value.GetProperty("refresh_token").GetString()!)).Status);
        }

        await RefreshRefusedAsync(person, session);
        AssertNoDeadlock(person);
    }

    /// <summary>Both requests wait for the account's row before either goes on.</summary>
    private static async Task<PersonAnswer[]> AtOnceAsync(
        PersonRequests person, string application, Guid account, Func<Task<PersonAnswer>> first, Func<Task<PersonAnswer>> second)
    {
        Task<PersonAnswer[]> both;
        await using (var row = await person.HoldAsync("select id from identity.accounts where id = @id for update", ("id", account)))
        {
            both = Task.WhenAll(first(), second());
            await person.WaitingAsync(application, 2);
            await row.ReleaseAsync();
        }

        return await both.WaitAsync(PersonRequests.Patience, TestContext.Current.CancellationToken);
    }

    private static Task<PersonAnswer> Ended(Task<PersonAnswer> request) =>
        request.WaitAsync(PersonRequests.Patience, TestContext.Current.CancellationToken);

    private static async Task RefreshRefusedAsync(PersonRequests person, PersonSession session)
    {
        var (status, body) = await person.RefreshAsync(session.RefreshToken, "identity");
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_grant"), (status, body?.GetProperty("error").GetString()));
    }

    private static void AssertNoDeadlock(PersonRequests person) =>
        Assert.DoesNotContain(
            person.Host.Logs.Entries.SelectMany(entry => entry.Texts), text => text.Contains("40P01", StringComparison.Ordinal));

    /// <summary><c>identity.session_is_active</c>, as the API's role reads it.</summary>
    private async Task<bool> IsActiveForTheApiAsync(PersonSession session)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(database.Migrated.Database.ApiConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var subject = new NpgsqlCommand("select set_config('app.user_id', @subject, true)", connection, transaction))
        {
            subject.Parameters.AddWithValue("subject", session.Account.ToString());
            await subject.ExecuteScalarAsync(cancellationToken);
        }

        await using var command = new NpgsqlCommand("select identity.session_is_active(@session)", connection, transaction);
        command.Parameters.AddWithValue("session", session.Session);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }
}
