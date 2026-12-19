using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;
using SaasBtp.Identity.Adapters.IntegrationTests.SignIn;
using SaasBtp.Identity.Adapters.Scheduling;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Features;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Testing;
using static SaasBtp.Identity.Adapters.IntegrationTests.SignIn.SignInRows;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Factors;

/// <summary>
/// The code pairs one request on the stronger factor carries (contract.md §3.2, "Register the factor", "Replace the
/// factor", "Remove the factor"; ADR-ARCH-078; #469), on the module's real endpoints and PostgreSQL: at most 10, and no
/// challenge row left by a refusal but the one whose wrong code was counted. The account and its session come from
/// OpenIddict's real server (<see cref="SignInServer"/>); only the caller is the test's.
/// </summary>
[Collection(AuthorizationCodes.Name)]
public sealed class FactorCodePairsTests(IdentityDatabase database)
{
    private const int Maximum = 10;

    private const string AnyCode = "12345678";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The three routes, by their method on <c>/api/v1/me/factor</c>.</summary>
    public static TheoryData<string> Routes => ["POST", "PUT", "DELETE"];

    /// <summary>
    /// One pair above the maximum: 422 whose one error is <c>codes</c>, whatever the first pair is, and no challenge
    /// row for any contact of the body.
    /// </summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task ABodyAboveTheMaximumIsAnswered422ForCodesAndCreatesNoChallenge(string method)
    {
        await using var bench = await Bench.StartAsync(database, NewPhone());
        var strangers = Strangers(Maximum + 1);

        foreach (var pairs in new[]
                 {
                     strangers.Select(contact => (contact, AnyCode)).ToArray(),
                     [("not a contact", AnyCode), .. strangers.Skip(1).Select(contact => (contact, AnyCode))],
                 })
        {
            var (status, body) = await bench.SendAsync(method, pairs);

            Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
            using var problem = JsonDocument.Parse(body);
            var error = Assert.Single(problem.RootElement.GetProperty("errors").EnumerateObject());
            Assert.Equal("codes", error.Name);
            Assert.Equal(["At most 10 codes are accepted."], error.Value.EnumerateArray().Select(message => message.GetString()));
        }

        Assert.Empty(await ChallengesAsync(strangers));
    }

    /// <summary>
    /// At the maximum, an account holding 10 contacts registers, replaces and removes its factor with a code for each,
    /// every code used.
    /// </summary>
    [Fact]
    public async Task ACodeForEachOfTenContactsRegistersReplacesAndRemovesTheFactor()
    {
        var contacts = Enumerable.Range(0, Maximum).Select(index => index % 2 == 0 ? NewPhone() : NewEmail()).ToArray();
        await using var bench = await Bench.StartAsync(database, contacts);

        foreach (var (method, expected, factors) in new[]
                 {
                     ("POST", HttpStatusCode.Created, "1"), ("PUT", HttpStatusCode.OK, "1"), ("DELETE", HttpStatusCode.NoContent, "0"),
                 })
        {
            bench.Server.Clock.Advance(TimeSpan.FromSeconds(61));
            var pairs = new List<(string, string)>();
            foreach (var contact in contacts)
                pairs.Add((contact, await bench.Server.SendCodeAsync(contact)));

            Assert.Equal(expected, (await bench.SendAsync(method, [.. pairs])).Status);

            Assert.Equal([factors], await bench.FactorsAsync());
            foreach (var contact in contacts)
                Assert.Equal(["true"], await CodeUsedAsync(database, contact));
        }
    }

    /// <summary>
    /// At the maximum, the first faulty pair is answered as before: an expired code 410, which no limit counts. The
    /// contacts after it, which never asked for a code, have no row.
    /// </summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task AnExpiredCodeLeavesNoChallengeForTheContactsAfterIt(string method)
    {
        var p1 = NewPhone();
        await using var bench = await Bench.StartAsync(database, p1);
        bench.Server.Clock.Advance(TimeSpan.FromSeconds(61));
        var code = await bench.Server.SendCodeAsync(p1);
        bench.Server.Clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));
        var strangers = Strangers(Maximum - 1);

        var (status, _) = await bench.SendAsync(method, [(p1, code), .. strangers.Select(contact => (contact, AnyCode))]);

        Assert.Equal(HttpStatusCode.Gone, status);
        Assert.Empty(await ChallengesAsync(strangers));
        Assert.Equal([p1 + "|0"], await ChallengesAsync(p1));
    }

    /// <summary>
    /// At the maximum, a wrong code is answered 422 for its pair and counted (ADR-ARCH-047 decision 1), on the row of
    /// a contact that never asked for a code too: that row alone is left.
    /// </summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task AWrongCodeLeavesTheChallengeItIsCountedOnAndNoOther(string method)
    {
        var p1 = NewPhone();
        await using var bench = await Bench.StartAsync(database, p1);
        bench.Server.Clock.Advance(TimeSpan.FromSeconds(61));
        var code = await bench.Server.SendCodeAsync(p1);
        var strangers = Strangers(Maximum);

        var held = await bench.SendAsync(
            method, [(p1, code == AnyCode ? "87654321" : AnyCode), .. strangers.Skip(1).Select(contact => (contact, AnyCode))]);

        AssertWrong(held, 0);
        Assert.Equal([p1 + "|1"], await ChallengesAsync([p1, .. strangers]));

        var unheld = await bench.SendAsync(method, [.. strangers.Select(contact => (contact, AnyCode))]);

        AssertWrong(unheld, 0);
        Assert.Equal([strangers[0] + "|1"], await ChallengesAsync(strangers));

        var second = await bench.SendAsync(method, [(p1, code), .. strangers.Skip(1).Select(contact => (contact, AnyCode))]);

        AssertWrong(second, 1);
        Assert.Equal(
            new[] { strangers[0] + "|1", strangers[1] + "|1" }.Order(StringComparer.Ordinal), await ChallengesAsync(strangers));
        Assert.Equal(["false"], await CodeUsedAsync(database, p1));
    }

    private static void AssertWrong((HttpStatusCode Status, string Body) answer, int index)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, answer.Status);
        using var problem = JsonDocument.Parse(answer.Body);
        Assert.Equal([$"codes[{index}].code"], problem.RootElement.GetProperty("errors").EnumerateObject().Select(field => field.Name));
    }

    /// <summary>Phone numbers no account holds and no code was asked for, distinct.</summary>
    private static string[] Strangers(int count)
    {
        var strangers = new HashSet<string>(StringComparer.Ordinal);
        while (strangers.Count < count)
            strangers.Add(NewPhone());
        return [.. strangers];
    }

    /// <summary>The challenge rows of <paramref name="phones"/>, each <c>value|consecutive failures</c>, sorted.</summary>
    private Task<List<string>> ChallengesAsync(params string[] phones) =>
        database.ReadAsSuperuserAsync(
            """
            select normalized_value || '|' || consecutive_failures from identity.code_challenges
            where normalized_value = any(@values) order by normalized_value collate "C"
            """,
            ("values", phones));

    /// <summary>The module's endpoints on a test server, called by one signed-in person.</summary>
    private sealed class Bench : IAsyncDisposable
    {
        private readonly IdentityDatabase _database;
        private readonly WebApplication _app;
        private readonly string _connectionString;
        private readonly SignedInPerson _person;

        private Bench(IdentityDatabase database, SignInServer server, WebApplication app, string connectionString, SignedInPerson person)
        {
            _database = database;
            Server = server;
            _app = app;
            _connectionString = connectionString;
            _person = person;
        }

        /// <summary>The server the person signed in through, whose clock is the endpoints' too.</summary>
        public SignInServer Server { get; }

        /// <summary>An account holding <paramref name="contacts"/>, signed in with the first.</summary>
        public static async Task<Bench> StartAsync(IdentityDatabase database, params string[] contacts)
        {
            var server = await SignInServer.StartAsync(database);
            var seeded = contacts
                .Select(contact => contact.Contains('@', StringComparison.Ordinal)
                    ? new SeededContact("email", contact, contact.ToUpperInvariant())
                    : new SeededContact("phone", contact, contact))
                .ToArray();
            await IdentityAccounts.SeedAsync(database.Identity, DateTimeOffset.UtcNow, seeded[0], seeded[1..]);
            var signedIn = await server.SignInAsync(contacts[0]);
            var token = (await server.ExchangeAsync(signedIn.Code, signedIn.Verifier)).ReadAccessToken();
            var person = new SignedInPerson(new AccountId(Guid.Parse(token.Subject)), Guid.Parse(token.GetClaim("sid").Value));

            var connectionString = Rows.Named(database, "factor-code-pairs");
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Staging" });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Configuration.AddConfiguration(ModuleServices.Configuration(connectionString));
            builder.Services.AddSingleton<TimeProvider>(server.Clock);
            builder.Services.AddIdentityModule(builder.Configuration);
            builder.Services.Remove(builder.Services.Single(service => service.ImplementationType == typeof(Scheduler)));
            builder.Services.AddSingleton<ICaller>(new NamedCaller(person));
            var app = builder.Build();
            app.MapGroup("/api/v1").MapFeatures();
            await app.StartAsync(Token);

            return new Bench(database, server, app, connectionString, person);
        }

        public async Task<(HttpStatusCode Status, string Body)> SendAsync(string method, (string Contact, string Code)[] pairs)
        {
            using var client = _app.GetTestClient();
            using var request = new HttpRequestMessage(new HttpMethod(method), new Uri("/api/v1/me/factor", UriKind.Relative))
            {
                Content = JsonContent.Create(new { codes = pairs.Select(pair => new { contact = pair.Contact, code = pair.Code }) }),
            };
            using var response = await client.SendAsync(request, Token);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(Token));
        }

        public Task<List<string>> FactorsAsync() =>
            _database.ReadAsSuperuserAsync("select count(*)::text from identity.factors where account_id = @id", ("id", _person.Account.Value));

        public async ValueTask DisposeAsync()
        {
            await _app.DisposeAsync();
            await using (var connection = new NpgsqlConnection(_connectionString))
                NpgsqlConnection.ClearPool(connection);
            await Server.DisposeAsync();
        }
    }

    /// <summary>The caller a test names, in place of the one the module reads from a request.</summary>
    private sealed class NamedCaller(SignedInPerson person) : ICaller
    {
        public SignedInPerson? Current => person;
    }
}
