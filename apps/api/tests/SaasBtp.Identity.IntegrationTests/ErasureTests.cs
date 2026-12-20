using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using static SaasBtp.Identity.IntegrationTests.ContactAdditionTests;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The scheduler's erasures (#406, ADR-ARCH-079; contract.md §5) against the identity host's real pipeline and
/// PostgreSQL: the module's scheduler runs once at the host's time, on the host's database, and the requests before,
/// during and after it answer as contract.md §3.1 says. The host in process runs no scheduler of its own.
/// </summary>
public sealed class ErasureTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// The row a request refused at the day's ceiling leaves goes with the next run, and the next day its contact is
    /// answered as one never seen.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_079_ARefusedRequestsChallengeIsErasedAndItsContactIsAnsweredAsOneNeverSeen()
    {
        await using var bench = await Bench.StartAsync(database, day: 1, ceilings: ("Email", "2"));
        var contact = Email();
        Assert.Equal(HttpStatusCode.Accepted, await bench.SignInCodeAsync(Email()));
        Assert.Equal(HttpStatusCode.Accepted, await bench.SignInCodeAsync(Email()));
        Assert.Equal(HttpStatusCode.TooManyRequests, await bench.SignInCodeAsync(contact));
        Assert.Single(await bench.ChallengeRowsAsync(contact));

        await RunSchedulerAsync(database, bench);

        Assert.Empty(await bench.ChallengeRowsAsync(contact));
        bench.Clock.Advance(TimeSpan.FromDays(1));
        var awa = await bench.SignInAsync(Phone());
        var answer = await bench.SnapshotAsync(awa, contact, Pass());
        Assert.StartsWith("202", answer, StringComparison.Ordinal);
        Assert.Equal(await bench.SnapshotAsync(awa, Email(), Pass()), answer);
        Assert.Equal(HttpStatusCode.Created, (await bench.AddAsync(awa, contact, bench.LastCodeTo(contact))).Status);
    }

    /// <summary>
    /// BP002-AC-13: a code entered the next morning, within 24 hours of its sending, is answered expired and not
    /// counted; once its challenge is erased, it is wrong and counted.
    /// </summary>
    [Fact]
    public async Task BP002_AC_13_ACodeEnteredTheNextMorningIsExpiredAndNotCounted()
    {
        await using var bench = await Bench.StartAsync(database, day: 4);
        var phone = Phone();
        var account = await bench.SeedAsync(phone);
        var contact = Email();
        Assert.Equal(HttpStatusCode.Accepted, await bench.SignInCodeAsync(contact));
        var code = bench.LastCodeTo(contact);

        bench.Clock.Advance(TimeSpan.FromHours(23));
        await RunSchedulerAsync(database, bench);
        var awa = await bench.SignInAsync(account, phone);
        Assert.Equal(HttpStatusCode.Gone, (await bench.AddAsync(awa, contact, code)).Status);
        Assert.Equal(["0"], await bench.FailuresAsync(contact));

        bench.Clock.Advance(TimeSpan.FromHours(1));
        await RunSchedulerAsync(database, bench);
        Assert.Empty(await bench.ChallengeRowsAsync(contact));
        awa = await bench.SignInAsync(account, phone);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await bench.AddAsync(awa, contact, code)).Status);
        Assert.Equal(["1"], await bench.FailuresAsync(contact));
    }

    /// <summary>ADR-ARCH-046 decision 5 and ADR-ARCH-047: a wrong code still counts after a run two days later, and the tenth locks.</summary>
    [Fact]
    public async Task ADR_ARCH_047_TheFailureCountCarriesOverEveryRun()
    {
        await using var bench = await Bench.StartAsync(database, day: 6);
        var phone = Phone();
        var account = await bench.SeedAsync(phone);
        var awa = await bench.SignInAsync(account, phone);
        var contact = Email();
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, contact, Pass())).Status);
        var wrong = Other(bench.LastCodeTo(contact));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await bench.AddAsync(awa, contact, wrong)).Status);

        bench.Clock.Advance(TimeSpan.FromDays(2));
        await RunSchedulerAsync(database, bench);

        Assert.Equal(["1"], await bench.FailuresAsync(contact));
        awa = await bench.SignInAsync(account, phone);
        for (var failure = 2; failure < 10; failure++)
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await bench.AddAsync(awa, contact, wrong)).Status);
        var tenth = await bench.AddAsync(awa, contact, wrong);
        Assert.Equal(HttpStatusCode.TooManyRequests, tenth.Status);
        Assert.Equal("900", tenth.RetryAfter);
    }

    /// <summary>
    /// A run while a request for the contact holds its challenge, erasable until that request commits: the request is
    /// answered 202, its challenge is kept, and its code serves.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_079_ARunDuringARequestLosesNeitherItsAnswerNorItsCode()
    {
        const string application = "erasure-during-request";
        await using var bench = await Bench.StartAsync(database, day: 10, application: application);
        var awa = await bench.SignInAsync(Phone());
        var contact = Email();
        Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, Email(), Pass())).Status);
        await bench.SeedEmptyChallengeAsync(contact);

        // The request takes the day's count last, its challenge held: it waits there while the scheduler runs.
        Task<Answer> requesting;
        await using (var count = await bench.Person.HoldAsync(
                         "select 1 from identity.daily_code_counts where day = @day for update", ("day", DateOnly.FromDateTime(bench.Clock.Now.UtcDateTime))))
        {
            requesting = bench.RequestCodeAsync(awa, contact, Pass());
            await bench.Person.WaitingAsync(application, 1);
            await RunSchedulerAsync(database, bench);
            Assert.False(requesting.IsCompleted);
            Assert.Single(await bench.ChallengeRowsAsync(contact));
            await count.ReleaseAsync();
        }

        Assert.Equal(HttpStatusCode.Accepted, (await requesting.WaitAsync(PersonRequests.Patience, Token)).Status);
        Assert.Equal(HttpStatusCode.Created, (await bench.AddAsync(awa, contact, bench.LastCodeTo(contact))).Status);
    }

    /// <summary>The notice of a contact added 90 days ago goes with its recipient and its sends; that of one added since stays.</summary>
    [Fact]
    public async Task ADR_ARCH_079_ANoticeIsErased90DaysAfterItWasSentAndNotBefore()
    {
        await using var bench = await Bench.StartAsync(database, day: 14);
        var (phone, first, second) = (Phone(), Email(), Email());
        var account = await bench.SeedAsync(phone);
        await AddContactAsync(first);
        bench.Clock.Advance(TimeSpan.FromDays(60));
        await AddContactAsync(second);
        Assert.Equal(3, (await bench.NoticesOfAsync(account)).Count);

        bench.Clock.Advance(TimeSpan.FromDays(30));
        await RunSchedulerAsync(database, bench);

        Assert.Equal(
            new[] { "contact_added|" + first, "contact_added|" + phone }.Order(StringComparer.Ordinal),
            (await bench.NoticesOfAsync(account)).Order(StringComparer.Ordinal));
        Assert.Equal(["2"], await bench.ReadAsync(
            "select count(*)::text from identity.notice_sends s join identity.notices n on n.id = s.notice_id where n.account_id = @id", ("id", account)));

        async Task AddContactAsync(string contact)
        {
            var awa = await bench.SignInAsync(account, phone);
            Assert.Equal(HttpStatusCode.Accepted, (await bench.RequestCodeAsync(awa, contact, Pass())).Status);
            Assert.Equal(HttpStatusCode.Created, (await bench.AddAsync(awa, contact, bench.LastCodeTo(contact))).Status);
            await Bench.UntilAsync(async () => (await bench.ReadAsync(
                "select id::text from identity.notices where account_id = @id and sent_at is null", ("id", account))).Count == 0);
        }
    }

    /// <summary>
    /// Runs the module's scheduler once at the bench's time, on <paramref name="database"/>, every job in its order, and
    /// returns once the last one has committed: a used factor proof seeded before the run, which that job erases, is gone.
    /// </summary>
    internal static async Task RunSchedulerAsync(ReadinessDatabase database, Bench bench)
    {
        var proof = Guid.CreateVersion7();
        await bench.ExecuteAsync(
            """
            insert into identity.factor_proofs (id, account_id, session_id, operation, proved_at, used_at)
            values (@id, @account, @id, 'removeFactor', @at, @at)
            """,
            ("id", proof), ("account", await bench.SeedAsync(Email())), ("at", bench.Clock.Now));

        // The first run comes a minute after the start (Scheduler.Period).
        var clock = new FakeTimeProvider(bench.Clock.Now - TimeSpan.FromMinutes(1));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(clock);
        services.AddIdentityModule(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:SaasBtp"] = database.Migrated.Database.IdentityConnectionString,
                ["Contacts:Destinations:0"] = "+225",
            })
            .Build());
        await using var provider = services.BuildServiceProvider();
        var scheduler = Assert.Single(provider.GetServices<IHostedService>(), service => service.GetType().Name == "Scheduler");
        await scheduler.StartAsync(Token);
        try
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            await Bench.UntilAsync(async () => (await bench.ReadAsync(
                "select id::text from identity.factor_proofs where id = @id", ("id", proof))).Count == 0);
        }
        finally
        {
            await scheduler.StopAsync(Token);
        }
    }
}
