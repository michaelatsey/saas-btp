using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// What the person endpoints accept (#274, ADR-ARCH-057 decisions 1, 3 and 4, ADR-ARCH-043 decision 1): an
/// access token of the host's own, for the identity audience alone, of a session that is active, and nothing
/// else. Every refusal is a 401 with the bare challenge, and writes nothing.
/// </summary>
public sealed class PersonTokenTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    /// <summary>Cookies the host must never take for a person: the console's, the web application's and Identity's own.</summary>
    private const string Cookies =
        "__Host-console=eyJvcGVyYXRvciI6dHJ1ZX0; __Host-Http-session=abcdef; .AspNetCore.Identity.Application=CfDJ8abc; .AspNetCore.Cookies=CfDJ8def";

    /// <summary>The tokens ADR-ARCH-043 refuses, by what is wrong with each.</summary>
    public static TheoryData<string> Refused => new(
        "another key", "another key under the host's kid", "HS256", "RS256", "alg none", "typ JWT", "no typ",
        "exp beyond the skew", "no exp", "no iat", "iat beyond the skew", "lifetime over one hour",
        "sub not a UUID", "no sub", "anonymous", "another issuer", "the request's host as issuer",
        "identity and api audiences", "identity audience with a slash", "identity audience in capitals", "no audience",
        "no sid", "sid not a UUID", "sid unknown", "sid of another account");

    [Fact]
    public async Task BP002_AC_23_NobodySignedInIsRefusedAndNothingIsWritten()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var session = await person.SignInAsync();
        var (status, sync) = await person.RefreshAsync(session.RefreshToken, "sync");
        Assert.Equal(HttpStatusCode.OK, status);
        var syncToken = sync!.Value.GetProperty("access_token").GetString()!;
        Assert.Equal([PersonRequests.SyncAudience], new JsonWebToken(syncToken).Audiences);
        Assert.Equal(["saasbtp-api"], new JsonWebToken(session.ApiToken).Audiences);
        var before = await person.SnapshotAsync();

        foreach (var (method, path) in PersonRequests.Operations)
        {
            (await person.SendAsync(method, path)).AssertBare401();
            (await person.SendAsync(method, path, session.ApiToken)).AssertBare401();
            (await person.SendAsync(method, path, syncToken)).AssertBare401();
            (await person.SendAsync(method, path, "not-a-token")).AssertBare401();
        }

        Assert.Equal(before, await person.SnapshotAsync());
        // The session itself is sound: only the audience was wrong.
        Assert.Equal(HttpStatusCode.OK, (await person.MeansAsync(session.IdentityToken)).Status);
    }

    [Fact]
    public async Task BP002_AC_23_NoCookieAuthenticatesAPerson()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var session = await person.SignInAsync();
        var before = await person.SnapshotAsync();

        foreach (var (method, path) in PersonRequests.Operations)
        {
            (await person.SendAsync(method, path, cookie: Cookies)).AssertBare401();
            (await person.SendAsync(method, path, cookie: $"access_token={session.IdentityToken}; Authorization=Bearer {session.IdentityToken}")).AssertBare401();
        }

        Assert.Equal(before, await person.SnapshotAsync());
    }

    /// <summary>The control of <see cref="ADR_ARCH_043_ATokenWithOneFaultIsRefused"/>: the same token without a fault.</summary>
    [Fact]
    public async Task ADR_ARCH_043_ATokenOfTheHostsKeyIsAccepted()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var session = await person.SignInAsync();

        Assert.Equal(HttpStatusCode.OK, (await person.MeansAsync(PersonRequests.Sign(person.Claims(session), person.HostKey))).Status);
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task ADR_ARCH_043_ATokenWithOneFaultIsRefused(string fault)
    {
        await using var person = await PersonRequests.StartAsync(database);
        var session = await person.SignInAsync();
        var token = await FaultyAsync(person, session, fault);
        var before = await person.SnapshotAsync();

        foreach (var (method, path) in PersonRequests.Operations)
            (await person.SendAsync(method, path, token)).AssertBare401();

        Assert.Equal(before, await person.SnapshotAsync());
    }

    /// <summary>Both sides of the 30 seconds, on the host's clock: of the expiry, then of the issuance.</summary>
    [Fact]
    public async Task ADR_ARCH_043_TheClockSkewIsThirtySeconds()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var session = await person.SignInAsync();
        var now = person.Clock.Now.ToUnixTimeSeconds();

        Assert.Equal(HttpStatusCode.OK, (await person.MeansAsync(Token(issued: now - 600, expires: now - 29))).Status);
        (await person.MeansAsync(Token(issued: now - 600, expires: now - 31))).AssertBare401();
        Assert.Equal(HttpStatusCode.OK, (await person.MeansAsync(Token(issued: now + 29, expires: now + 600))).Status);
        (await person.MeansAsync(Token(issued: now + 31, expires: now + 600))).AssertBare401();
        Assert.Equal(HttpStatusCode.OK, (await person.MeansAsync(Token(issued: now, expires: now + 3600))).Status);
        (await person.MeansAsync(Token(issued: now, expires: now + 3601))).AssertBare401();

        // A token of the host's own, by the passing of its ten minutes.
        person.Clock.Advance(TimeSpan.FromSeconds(629));
        Assert.Equal(HttpStatusCode.OK, (await person.MeansAsync(session.IdentityToken)).Status);
        person.Clock.Advance(TimeSpan.FromSeconds(2));
        (await person.MeansAsync(session.IdentityToken)).AssertBare401();

        string Token(long issued, long expires)
        {
            var claims = person.Claims(session);
            (claims["iat"], claims["exp"]) = (issued, expires);
            return PersonRequests.Sign(claims, person.HostKey);
        }
    }

    [Theory]
    [InlineData("revoked")]
    [InlineData("inactive")]
    [InlineData(null)]
    public async Task ADR_ARCH_057_Decision4_ASessionThatIsNotActiveIsRefused(string? status)
    {
        await using var person = await PersonRequests.StartAsync(database);
        var session = await person.SignInAsync();
        Assert.Equal(HttpStatusCode.OK, (await person.MeansAsync(session.IdentityToken)).Status);
        await person.ReadAsync(
            status is null
                ? "with gone as (delete from identity.tokens where authorization_id = @id) select 'gone'"
                : $"update identity.authorizations set status = '{status}' where id = @id returning id::text",
            ("id", session.Session));
        if (status is null)
            await person.ReadAsync("delete from identity.authorizations where id = @id returning id::text", ("id", session.Session));
        var before = await person.SnapshotAsync();

        foreach (var (method, path) in PersonRequests.Operations)
            (await person.SendAsync(method, path, session.IdentityToken)).AssertBare401();

        Assert.Equal(before, await person.SnapshotAsync());
    }

    /// <summary>
    /// The 30 days from the sign-in are absolute: a token refreshed just before they end expires with them
    /// (ADR-ARCH-089), and is refused as soon as they have, within the clock skew its expiry is checked with
    /// too, and writes nothing; a request sent before them is answered.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_044_Decision4_ASessionPastItsThirtyDaysIsRefusedWithinTheSkewOfItsTokensExpiry()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var (account, contact) = await person.SeedAsync();
        var session = await person.SignInAsync(account, contact);
        person.Clock.Advance(TimeSpan.FromDays(30) - TimeSpan.FromMinutes(1));
        var other = await person.SignInAsync(account, contact);
        var (status, body) = await person.RefreshAsync(session.RefreshToken, "identity");
        Assert.Equal(HttpStatusCode.OK, status);
        var token = body!.Value.GetProperty("access_token").GetString()!;
        person.Clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(HttpStatusCode.OK, (await person.MeansAsync(token)).Status);

        person.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.InRange(person.Clock.Now.UtcDateTime - new JsonWebToken(token).ValidTo, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        var before = await person.SnapshotAsync();

        foreach (var (method, path) in PersonRequests.Operations)
            (await person.SendAsync(method, path, token)).AssertBare401();

        Assert.Equal(before, await person.SnapshotAsync());
        Assert.Equal(HttpStatusCode.OK, (await person.MeansAsync(other.IdentityToken)).Status);
    }

    /// <summary>The host could not establish that the session is active: that does not make the token invalid.</summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision4_AFailedSessionReadIs500AndNothingIsWritten()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var session = await person.SignInAsync();
        var before = await person.SnapshotAsync();

        await using (await SessionsUnreadableAsync(person))
        {
            foreach (var (method, path) in PersonRequests.Operations)
            {
                var answer = await person.SendAsync(method, path, session.IdentityToken);
                Assert.Equal(HttpStatusCode.InternalServerError, answer.Status);
                Assert.Empty(answer.Challenges);
            }
        }

        Assert.Equal(before, await person.SnapshotAsync());
        Assert.Equal(HttpStatusCode.OK, (await person.MeansAsync(session.IdentityToken)).Status);
    }

    /// <summary>
    /// Outside Development, where no exception page is added, that 500 has no body (ADR-ARCH-057 decision 6):
    /// on Kestrel, with a token of the host's key, as OpenIddict issues none over http there.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision6_AFailedSessionReadHasNoBodyOutsideDevelopment()
    {
        await using var person = await PersonRequests.StartAsync(
            database,
            builder =>
            {
                builder.UseEnvironment("Staging");
                builder.UseSetting("ClientAddress:KnownProxy", "10.0.0.2");
            },
            kestrel: true);
        var token = PersonRequests.Sign(
            person.Claims(new PersonSession(Guid.NewGuid(), Guid.NewGuid(), "", "", "")), person.HostKey);
        // The control: the read answers, and the session it does not find is refused.
        (await person.MeansAsync(token)).AssertBare401();

        await using (await SessionsUnreadableAsync(person))
        {
            var answer = await person.MeansAsync(token);
            Assert.Equal((HttpStatusCode.InternalServerError, ""), (answer.Status, answer.Body));
            Assert.Empty(answer.Challenges);
        }
    }

    /// <summary>
    /// With a policy that shows <c>saasbtp_identity</c> its sessions in a read-only transaction only, the
    /// host's read still finds the session, and the unit of work's re-read, which locks, does not: the host
    /// refuses nothing, and the operation answers the 401.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision4_TheSessionIsReadInAReadOnlyTransactionOfItsOwn()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var session = await person.SignInAsync();
        await person.ReadAsync(
            """
            create policy probe on identity.authorizations as restrictive for select to saasbtp_identity
            using (current_setting('transaction_read_only') = 'on')
            """);
        try
        {
            (await person.MeansAsync(session.IdentityToken)).AssertBare401();
        }
        finally
        {
            await person.ReadAsync("drop policy probe on identity.authorizations");
        }

        Assert.DoesNotContain(person.Host.Logs.Entries, entry => entry.Message.StartsWith("Person token refused", StringComparison.Ordinal));
        Assert.Contains(person.Host.Logs.Entries, entry => entry.Message == "Signed-in operation ReadMeans refused, answered 401: session ended");
    }

    /// <summary>One issuer for the environment, whatever host the requests name (ADR-ARCH-043 decision 1.1).</summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision3_TheIssuerIsTheIdentityHostsOwnWhateverTheRequestsHost()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var (account, contact) = await person.SeedAsync();
        person.Client.BaseAddress = new Uri("http://proxy.example.test");
        var session = await person.SignInAsync(account, contact);

        Assert.Equal(PersonRequests.Issuer, new JsonWebToken(session.ApiToken).Issuer);
        Assert.Equal(PersonRequests.Issuer, new JsonWebToken(session.IdentityToken).Issuer);
        foreach (var host in new[] { "proxy.example.test", "bff.example.test", "localhost" })
            Assert.Equal(HttpStatusCode.OK, (await person.SendAsync(HttpMethod.Get, PersonRequests.Means, session.IdentityToken, host: host)).Status);
        using var discovery = JsonDocument.Parse(await person.Client.GetStringAsync(
            new Uri("/.well-known/openid-configuration", UriKind.Relative), TestContext.Current.CancellationToken));
        Assert.Equal(PersonRequests.Issuer, discovery.RootElement.GetProperty("issuer").GetString());
    }

    /// <summary>Without the origin, which Production requires, the issuer is a constant, not the request's host.</summary>
    [Fact]
    public async Task WithNoOriginConfiguredTheIssuerIsTheLocalConstant()
    {
        await using var person = await PersonRequests.StartAsync(database, builder =>
        {
            foreach (var setting in HostSettings.MessagesGroup)
                builder.UseSetting(setting.Replace("__", ":", StringComparison.Ordinal), "");
        });
        var (account, contact) = await person.SeedAsync();
        person.Client.BaseAddress = new Uri("http://emulator.example.test:5081");
        var session = await person.SignInAsync(account, contact);

        Assert.Equal("http://localhost/", new JsonWebToken(session.IdentityToken).Issuer);
        Assert.Equal(HttpStatusCode.OK, (await person.SendAsync(HttpMethod.Get, PersonRequests.Means, session.IdentityToken, host: "127.0.0.1:5081")).Status);
        var claims = person.Claims(session);
        claims["iss"] = "http://emulator.example.test:5081/";
        (await person.MeansAsync(PersonRequests.Sign(claims, person.HostKey))).AssertBare401();
    }

    /// <summary>contract.md §3.2: the account's contacts, and no other account's.</summary>
    [Fact]
    public async Task BP002_Contract3_TheMeansAreTheAccountsContacts()
    {
        await using var person = await PersonRequests.StartAsync(database);
        var phone = $"+22507{RandomNumberGenerator.GetInt32(10_000_000, 100_000_000)}";
        var (account, email) = await person.SeedAsync(phone);
        var (other, otherEmail) = await person.SeedAsync();
        var session = await person.SignInAsync(account, email);
        var otherSession = await person.SignInAsync(other, otherEmail);

        var answer = await person.MeansAsync(session.IdentityToken);

        Assert.Equal(HttpStatusCode.OK, answer.Status);
        using var document = JsonDocument.Parse(answer.Body);
        Assert.Equal(["contacts", "factor", "recovery"], document.RootElement.EnumerateObject().Select(property => property.Name));
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("factor").ValueKind);
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("recovery").ValueKind);
        Assert.Equal(
            new[] { ("email", email, true), ("phone", phone, true) }.Order(),
            document.RootElement.GetProperty("contacts").EnumerateArray().Select(contact =>
            {
                Assert.Equal(["kind", "value", "confirmed"], contact.EnumerateObject().Select(property => property.Name));
                return (contact.GetProperty("kind").GetString()!, contact.GetProperty("value").GetString()!, contact.GetProperty("confirmed").GetBoolean());
            }).Order());
        Assert.Contains(otherEmail, (await person.MeansAsync(otherSession.IdentityToken)).Body, StringComparison.Ordinal);
    }

    /// <summary>contract.md §6, with every category at <c>Trace</c>: no token sent to a person endpoint, accepted or refused.</summary>
    [Fact]
    public async Task ContractSection6_NoTokenOfAPersonRequestIsLoggedWithDiagnosticLoggingOn()
    {
        await using var person = await PersonRequests.StartAsync(database, builder =>
        {
            builder.UseSetting("Logging:LogLevel:Default", "Trace");
            builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace");
        });
        var (account, contact) = await person.SeedAsync();
        var session = await person.SignInAsync(account, contact);
        var other = await person.SignInAsync(account, contact);
        var tokens = new List<string> { session.ApiToken, session.IdentityToken, session.RefreshToken, other.ApiToken, other.IdentityToken, other.RefreshToken };
        foreach (var fault in Refused.Select(row => row.Data))
            tokens.Add(await FaultyAsync(person, session, fault));
        foreach (var token in tokens)
            await person.MeansAsync(token);
        await using (await SessionsUnreadableAsync(person))
            await person.MeansAsync(session.IdentityToken);
        (await person.EndOthersAsync(session.IdentityToken)).AssertNoContent();
        (await person.SignOutAsync(session.IdentityToken)).AssertNoContent();
        (await person.MeansAsync(session.IdentityToken)).AssertBare401();

        var events = person.Host.Logs.Entries;
        Assert.Contains(events, entry => entry.Level == LogLevel.Trace);
        Assert.Contains(events, entry => entry.Message.StartsWith("Person token refused", StringComparison.Ordinal));
        // The signature alone identifies a token whatever is done to the rest; an unsigned one by its payload.
        var parts = tokens.SelectMany(token => token.Split('.').Skip(1)).Where(part => part.Length > 20).Distinct(StringComparer.Ordinal).ToList();
        foreach (var text in events.SelectMany(entry => entry.Texts))
            Assert.DoesNotContain(parts, part => text.Contains(part, StringComparison.Ordinal));
    }

    private static async Task<HeldBack> SessionsUnreadableAsync(PersonRequests person)
    {
        await person.ReadAsync("revoke select on identity.authorizations from saasbtp_identity");
        return new HeldBack(() => person.ReadAsync("grant select on identity.authorizations to saasbtp_identity"));
    }

    private static async Task<string> FaultyAsync(PersonRequests person, PersonSession session, string fault)
    {
        var claims = person.Claims(session);
        var now = person.Clock.Now.ToUnixTimeSeconds();
        var key = person.HostKey;
        switch (fault)
        {
            case "another key":
                return PersonRequests.Sign(claims, Ecdsa("another"));
            case "another key under the host's kid":
                return PersonRequests.Sign(claims, Ecdsa(key.Key.KeyId));
            case "HS256":
                return PersonRequests.Sign(claims, new SigningCredentials(
                    new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)) { KeyId = key.Key.KeyId }, SecurityAlgorithms.HmacSha256));
            case "RS256":
                return PersonRequests.Sign(claims, new SigningCredentials(
                    new RsaSecurityKey(RSA.Create(2048)) { KeyId = key.Key.KeyId }, SecurityAlgorithms.RsaSha256));
            case "alg none":
                return $"{Encode("""{"alg":"none","typ":"at+jwt"}""")}.{Encode(JsonSerializer.Serialize(claims))}.";
            case "typ JWT":
                return PersonRequests.Sign(claims, key, "JWT");
            case "no typ":
                return Compact("""{"alg":"ES256","kid":"KID"}""".Replace("KID", key.Key.KeyId, StringComparison.Ordinal), claims, (ECDsaSecurityKey)key.Key);
            case "exp beyond the skew":
                (claims["iat"], claims["exp"]) = (now - 600, now - 31);
                break;
            case "no exp":
                claims.Remove("exp");
                // The handler sets a default lifetime on a payload without one, so this token is built by hand.
                return Compact("""{"alg":"ES256","typ":"at+jwt","kid":"KID"}""".Replace("KID", key.Key.KeyId, StringComparison.Ordinal), claims, (ECDsaSecurityKey)key.Key);
            case "no iat":
                claims.Remove("iat");
                return Compact("""{"alg":"ES256","typ":"at+jwt","kid":"KID"}""".Replace("KID", key.Key.KeyId, StringComparison.Ordinal), claims, (ECDsaSecurityKey)key.Key);
            case "iat beyond the skew":
                claims["iat"] = now + 31;
                break;
            case "lifetime over one hour":
                claims["exp"] = now + 3601;
                break;
            case "sub not a UUID":
                claims["sub"] = "awa";
                break;
            case "no sub":
                claims.Remove("sub");
                break;
            case "anonymous":
                claims["is_anonymous"] = true;
                break;
            case "another issuer":
                claims["iss"] = "https://elsewhere.example.test/";
                break;
            case "the request's host as issuer":
                claims["iss"] = "http://localhost/";
                break;
            case "identity and api audiences":
                claims["aud"] = new[] { "saasbtp-identity", "saasbtp-api" };
                break;
            case "identity audience with a slash":
                claims["aud"] = "saasbtp-identity/";
                break;
            case "identity audience in capitals":
                claims["aud"] = "SAASBTP-IDENTITY";
                break;
            case "no audience":
                claims.Remove("aud");
                break;
            case "no sid":
                claims.Remove("sid");
                break;
            case "sid not a UUID":
                claims["sid"] = "session";
                break;
            case "sid unknown":
                claims["sid"] = Guid.NewGuid().ToString("D");
                break;
            case "sid of another account":
                claims["sid"] = (await person.SignInAsync()).Session.ToString("D");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fault), fault, "No such fault.");
        }

        return PersonRequests.Sign(claims, key);
    }

    private static SigningCredentials Ecdsa(string identifier) =>
        new(new ECDsaSecurityKey(ECDsa.Create(ECCurve.NamedCurves.nistP256)) { KeyId = identifier }, SecurityAlgorithms.EcdsaSha256);

    private static string Compact(string header, Dictionary<string, object> claims, ECDsaSecurityKey key)
    {
        var content = $"{Encode(header)}.{Encode(JsonSerializer.Serialize(claims))}";
        return $"{content}.{Base64UrlEncoder.Encode(key.ECDsa.SignData(Encoding.ASCII.GetBytes(content), HashAlgorithmName.SHA256))}";
    }

    private static string Encode(string json) => Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(json));

    private sealed class HeldBack(Func<Task> restore) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await restore();
    }
}
