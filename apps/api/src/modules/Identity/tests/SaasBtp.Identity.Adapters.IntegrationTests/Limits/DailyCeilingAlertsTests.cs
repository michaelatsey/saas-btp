using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using SaasBtp.Identity.Adapters.IntegrationTests.Delivery;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;
using SaasBtp.Identity.Adapters.Scheduling;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Testing;
using static SaasBtp.Identity.Adapters.IntegrationTests.Limits.DailyCountsHarness;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Limits;

/// <summary>
/// The operator's alerts at 50 % and 100 % of each route's daily ceiling (ADR-ARCH-055 decision 5,
/// ADR-ARCH-062; #269 Done when item 4): the scheduler's job claims each threshold reached in a unit of
/// work of its own, sends it by e-mail to the operator's address (<c>Messages:OperatorEmail</c>) through
/// Resend outside any transaction, under an idempotency key of the route, the day, the threshold and the
/// digest of the payload, then records it sent in another unit of work; an alert not recorded sent is
/// sent again, with the same key and payload. The counts of past days are pruned once no alert is due.
/// Against the migrated database, Resend on a <see cref="ProviderStub"/>, on a test clock.
/// </summary>
[Collection(DailyCountsTable.Name)]
public sealed class DailyCeilingAlertsTests(IdentityDatabase database)
{
    private const string Alerts = nameof(DailyCeilingAlerts);

    private const string Pruning = nameof(DailyCountPruning);

    private static readonly string Operator = DeliveryBench.Messages.OperatorEmail;

    [Fact]
    public async Task ADR_ARCH_062_EachThresholdReachedIsSentOnceToTheOperatorUnderItsIdempotencyKey()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "sms", Today, 200, halfReachedAt: At.AddHours(-2), fullReachedAt: At.AddHours(-1));
        await InsertAsync(database, "email", Today, 500, halfReachedAt: At.AddHours(-1));
        await using var bench = await AlertBench.StartAsync(database);

        await RunJobAsync(bench.Module, Alerts);

        Assert.Equal(
            [Scope("email", "2026-12-05", 50), Scope("sms", "2026-12-05", 50), Scope("sms", "2026-12-05", 100)],
            Scopes(bench.Stub));
        Assert.All(bench.Stub.Emails, email => Assert.Equal([Operator], email.To));
        Assert.All(bench.Stub.Emails, email => Assert.Equal(DeliveryBench.From, email.From));
        Assert.Equal(
            [
                ("email", (DateTimeOffset?)At, (DateTimeOffset?)null),
                ("sms", (DateTimeOffset?)At, (DateTimeOffset?)At),
            ],
            (await TableAsync(database)).Select(row => (row.Route, row.HalfAlertedAt, row.FullAlertedAt)));

        await RunJobAsync(bench.Module, Alerts);
        Assert.Equal(3, bench.Stub.Requests.Count);
    }

    /// <summary>The alert's text, in French, names the route, the day and the threshold, and nothing else of the day.</summary>
    [Fact]
    public async Task TheAlertNamesTheRouteTheDayAndTheThresholdOnly()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "sms", Today, 100, halfReachedAt: At);
        await InsertAsync(database, "email", Today, 1000, halfReachedAt: At, fullReachedAt: At, halfAlertedAt: At);
        await using var bench = await AlertBench.StartAsync(database);

        await RunJobAsync(bench.Module, Alerts);

        Assert.Equal(
            [
                (
                    "Plafond quotidien des codes par e-mail : 100 % atteint le 2026-12-05",
                    "Les demandes de code par e-mail ont atteint 100 % du plafond quotidien le 2026-12-05 (UTC).\n\n"
                    + "Au-delà du plafond, les demandes de code par e-mail sont refusées jusqu'à minuit UTC. "
                    + "Le plafond est un réglage de l'hôte d'identité."
                ),
                (
                    "Plafond quotidien des codes par SMS : 50 % atteint le 2026-12-05",
                    "Les demandes de code par SMS ont atteint 50 % du plafond quotidien le 2026-12-05 (UTC).\n\n"
                    + "Au-delà du plafond, les demandes de code par SMS sont refusées jusqu'à minuit UTC. "
                    + "Le plafond est un réglage de l'hôte d'identité."
                ),
            ],
            bench.Stub.Emails.Select(email => (email.Subject, email.Text)));
    }

    /// <summary>A send that fails leaves the alert due; the next run sends it under the same key, with the same payload.</summary>
    [Fact]
    public async Task AFailedSendIsSentAgainByTheNextRunUnderTheSameKey()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "sms", Today, 100, halfReachedAt: At);
        await using var bench = await AlertBench.StartAsync(database);
        bench.Stub.Answer(_ => new StubAnswer(500));

        await RunJobAsync(bench.Module, Alerts);
        Assert.Null((await RowAsync(database, "sms", Today))!.HalfAlertedAt);

        bench.Stub.Answer(ProviderStub.DefaultAnswer);
        await RunJobAsync(bench.Module, Alerts);

        Assert.Equal(2, bench.Stub.Requests.Count);
        Assert.Equal(bench.Stub.Requests[0].Header("Idempotency-Key"), bench.Stub.Requests[1].Header("Idempotency-Key"));
        Assert.Equal(bench.Stub.Requests[0].Body, bench.Stub.Requests[1].Body);
        Assert.Equal(At, (await RowAsync(database, "sms", Today))!.HalfAlertedAt);
    }

    /// <summary>
    /// The host's stop after one alert was sent still records it: it is not sent again once its claim
    /// lapses; the alert whose send the stop cut stays due (#275's diff review, X4).
    /// </summary>
    [Fact]
    public async Task TheHostsStopAfterOneAlertWasSentStillRecordsIt()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "sms", Today, 200, halfReachedAt: At, fullReachedAt: At);
        await using var bench = await AlertBench.StartAsync(database);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var answered = 0;
        bench.Stub.Answer(request =>
        {
            if (Interlocked.Increment(ref answered) != 2)
                return ProviderStub.DefaultAnswer(request);
            stop.Cancel();
            return new StubAnswer(200, Delay: TimeSpan.FromSeconds(5));
        });
        var scheduler = SchedulerOf(bench.Module);

        try
        {
            // Resend's client answers a cancelled send as a failure or throws it: either way the run ends.
            await scheduler.RunJobAsync(Assert.Single(scheduler.Jobs, job => job.Name == Alerts), stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }

        var row = (await RowAsync(database, "sms", Today))!;
        Assert.Equal(((DateTimeOffset?)At, (DateTimeOffset?)null), (row.HalfAlertedAt, row.FullAlertedAt));
    }

    /// <summary>
    /// An alert whose send keeps failing does not hold back the others: the same run sends every later
    /// alert due, and the failed one stays due (#269 code review, finding 2).
    /// </summary>
    [Fact]
    public async Task AnAlertThatKeepsFailingDoesNotHoldBackTheOthers()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "email", Today.AddDays(-1), 1000, halfReachedAt: At.AddDays(-1), fullReachedAt: At.AddDays(-1), halfAlertedAt: At.AddDays(-1));
        await InsertAsync(database, "sms", Today, 200, halfReachedAt: At, fullReachedAt: At);
        await using var bench = await AlertBench.StartAsync(database);
        bench.Stub.Answer(request => ScopeOf(request) == Scope("email", "2026-12-04", 100)
            ? new StubAnswer(500)
            : ProviderStub.DefaultAnswer(request));

        await RunJobAsync(bench.Module, Alerts);

        Assert.Equal(
            [Scope("email", "2026-12-04", 100), Scope("sms", "2026-12-05", 50), Scope("sms", "2026-12-05", 100)],
            Scopes(bench.Stub));
        Assert.Equal(
            [("email", (DateTimeOffset?)null), ("sms", (DateTimeOffset?)At)],
            (await TableAsync(database)).Select(row => (row.Route, row.FullAlertedAt)));
    }

    /// <summary>
    /// Sends Resend accepted, whose record is then lost with its unit of work, stay claimed for the
    /// claim's lease, so that no other run sends them meanwhile; past it, each is sent again under the
    /// same key and the same payload, which Resend answers without sending again for 24 hours
    /// (ADR-ARCH-062): at least once (#269 diff review, F2).
    /// </summary>
    [Fact]
    public async Task SendsWhoseRecordIsLostAreSentAgainOnceTheirClaimLapsesUnderTheSameKeyAndPayload()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "email", Today, 1000, halfReachedAt: At, fullReachedAt: At);
        var recordFails = new FailFirstMark();
        await using var bench = await AlertBench.StartAsync(database, configure: recordFails.AddTo);

        await Assert.ThrowsAnyAsync<Exception>(() => RunJobAsync(bench.Module, Alerts));
        Assert.Equal(2, bench.Stub.Requests.Count);
        Assert.Equal((1000, (DateTimeOffset?)null, (DateTimeOffset?)null), await AlertedAsync("email"));

        await RunJobAsync(bench.Module, Alerts);
        Assert.Equal(2, bench.Stub.Requests.Count);

        bench.Clock.Advance(DailyCountAlerts.ClaimLease);
        await RunJobAsync(bench.Module, Alerts);

        var requests = bench.Stub.Requests;
        Assert.Equal(4, requests.Count);
        Assert.Equal([Scope("email", "2026-12-05", 50), Scope("email", "2026-12-05", 100)], requests.Take(2).Select(ScopeOf));
        Assert.Equal(requests.Take(2).Select(request => (request.Header("Idempotency-Key"), request.Body)), requests.Skip(2).Select(request => (request.Header("Idempotency-Key"), request.Body)));
        var sent = At + DailyCountAlerts.ClaimLease;
        Assert.Equal((1000, (DateTimeOffset?)sent, (DateTimeOffset?)sent), await AlertedAsync("email"));
    }

    /// <summary>
    /// No send is made inside a transaction: while Resend holds a send, the job holds no connection in a
    /// transaction and no count row, and a code request on the same route counts at once (#269 diff
    /// review, F2; ADR-ARCH-057 decision 5 (h)).
    /// </summary>
    [Fact]
    public async Task APausedSendHoldsNoTransactionAndDoesNotHoldBackCodeCounting()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await EmptyTableAsync(database);
        await InsertAsync(database, "sms", Today, 200, halfReachedAt: At, fullReachedAt: At);
        const string Application = "daily-ceiling-alerts-paused-send";
        await using var bench = await AlertBench.StartAsync(database, sms: 400, applicationName: Application);
        bench.Stub.Answer(request => request.Body.Contains("Plafond quotidien des codes par SMS : 100 %", StringComparison.Ordinal)
            ? ProviderStub.DefaultAnswer(request) with { Delay = TimeSpan.FromSeconds(5) }
            : ProviderStub.DefaultAnswer(request));

        var job = RunJobAsync(bench.Module, Alerts);
        var deadline = DateTimeOffset.UtcNow + Patience;
        while (bench.Stub.Requests.Count < 2)
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "The second alert was not sent.");
            await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
        }

        Assert.Empty(await database.ReadAsSuperuserAsync(
            "select pid::text from pg_stat_activity where application_name = @name and xact_start is not null",
            ("name", Application)));
        Assert.IsType<CeilingCount.Counted>(await CountAsync(bench.Module, ContactKind.Phone).WaitAsync(TimeSpan.FromSeconds(3), cancellationToken));
        Assert.False(job.IsCompleted, "The job ended before the count: the test proves nothing.");
        await job;
        Assert.Equal((201, (DateTimeOffset?)At, (DateTimeOffset?)At), await AlertedAsync("sms"));
    }

    /// <summary>
    /// A run whose claim lapsed while its send was held records nothing over a newer run's claim: once a
    /// second run has claimed the alert again, the first run's late outcome, a failure or a success,
    /// leaves the newer claim, and the alert, as they are (#269 diff review, cycle 2, F7).
    /// </summary>
    [Theory]
    [InlineData(500)]
    [InlineData(200)]
    public async Task ALateOutcomeOfALapsedClaimLeavesANewerClaimIntact(int status)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await EmptyTableAsync(database);
        await InsertAsync(database, "sms", Today, 100, halfReachedAt: At);
        await using var bench = await AlertBench.StartAsync(database);
        bench.Stub.Answer(request => (status == 200 ? ProviderStub.DefaultAnswer(request) : new StubAnswer(status))
            with { Delay = TimeSpan.FromSeconds(3) });

        var first = RunJobAsync(bench.Module, Alerts);
        var deadline = DateTimeOffset.UtcNow + Patience;
        while (bench.Stub.Requests.Count < 1)
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "The first run did not send.");
            await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
        }

        bench.Clock.Advance(DailyCountAlerts.ClaimLease + TimeSpan.FromSeconds(1));
        var newer = await bench.Module.InUnitOfWorkAsync(services =>
            services.GetRequiredService<DailyCountAlerts>().ClaimAsync(cancellationToken));
        Assert.Single(newer);
        Assert.False(first.IsCompleted, "The first run ended before the newer claim: the test proves nothing.");

        await first;

        var newerUntil = bench.Clock.GetUtcNow() + DailyCountAlerts.ClaimLease;
        Assert.Equal(
            [$"{newerUntil.ToUnixTimeSeconds()}/t"],
            await database.ReadAsSuperuserAsync(
                """
                select concat(extract(epoch from half_claimed_until)::bigint, '/', half_alerted_at is null)
                from identity.daily_code_counts where route = 'sms' and day = @day
                """,
                ("day", Today)));
    }

    /// <summary>
    /// An alert sent again after its recipient setting changed goes under another key, so that Resend
    /// never sees one key with two payloads (409 for 24 hours) (#269 diff review, F3).
    /// </summary>
    [Fact]
    public async Task AnAlertSentAgainAfterASettingChangeGoesUnderANewKey()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "sms", Today, 100, halfReachedAt: At);
        var recordFails = new FailFirstMark();
        string? firstKey;
        await using (var first = await AlertBench.StartAsync(database, configure: recordFails.AddTo))
        {
            await Assert.ThrowsAnyAsync<Exception>(() => RunJobAsync(first.Module, Alerts));
            firstKey = Assert.Single(first.Stub.Requests).Header("Idempotency-Key");
        }

        const string Relief = "astreinte@saasbtp.ci";
        var later = At + DailyCountAlerts.ClaimLease;
        await using var second = await AlertBench.StartAsync(database, at: later, edit: settings => settings["Messages:OperatorEmail"] = Relief);
        await RunJobAsync(second.Module, Alerts);

        var request = Assert.Single(second.Stub.Requests);
        Assert.Equal(Scope("sms", "2026-12-05", 50), ScopeOf(request));
        Assert.NotEqual(firstKey, request.Header("Idempotency-Key"));
        Assert.Equal([Relief], Assert.Single(second.Stub.Emails).To);
        Assert.Equal((100, (DateTimeOffset?)later, (DateTimeOffset?)null), await AlertedAsync("sms"));
    }

    /// <summary>
    /// A threshold reached yesterday, under a ceiling raised since, is still sent after midnight, under
    /// its own day's key; the day's count is pruned once nothing is due, never before.
    /// </summary>
    [Fact]
    public async Task AnAlertDueFromAPastDayIsSentThenItsCountIsPruned()
    {
        await EmptyTableAsync(database);
        var yesterday = Today.AddDays(-1);
        await InsertAsync(database, "sms", yesterday, 200, halfReachedAt: At.AddDays(-1), fullReachedAt: At.AddDays(-1));
        await using var bench = await AlertBench.StartAsync(database, sms: 400);

        await RunJobAsync(bench.Module, Pruning);
        Assert.Single(await TableAsync(database));

        await RunJobAsync(bench.Module, Alerts);
        Assert.Equal([Scope("sms", "2026-12-04", 50), Scope("sms", "2026-12-04", 100)], Scopes(bench.Stub));

        await RunJobAsync(bench.Module, Pruning);
        Assert.Empty(await TableAsync(database));
    }

    /// <summary>The pruning deletes the past days' counts with no alert due, and keeps today's and those still due.</summary>
    [Fact]
    public async Task ThePruningKeepsTodayAndEveryCountWithAnAlertDue()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "sms", Today.AddDays(-3), 10);
        await InsertAsync(database, "email", Today.AddDays(-2), 600, halfReachedAt: At.AddDays(-2), halfAlertedAt: At.AddDays(-2));
        await InsertAsync(database, "sms", Today.AddDays(-1), 200, halfReachedAt: At.AddDays(-1), fullReachedAt: At.AddDays(-1), halfAlertedAt: At.AddDays(-1));
        await InsertAsync(database, "email", Today, 1);
        await using var module = DailyCountsHarness.Module(database.Identity, Clock());

        await RunJobAsync(module, Pruning);

        Assert.Equal(
            [("sms", Today.AddDays(-1)), ("email", Today)],
            (await TableAsync(database)).Select(row => (row.Route, row.Day)));
    }

    /// <summary>
    /// The pruning never waits on a count another unit of work holds: it skips it, deletes the others,
    /// and the next run takes it (#269 diff review).
    /// </summary>
    [Fact]
    public async Task ThePruningSkipsACountAnotherUnitOfWorkHolds()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await EmptyTableAsync(database);
        await InsertAsync(database, "sms", Today.AddDays(-2), 10);
        await InsertAsync(database, "email", Today.AddDays(-2), 5);
        await using var module = DailyCountsHarness.Module(database.Identity, Clock());

        await using (var holder = new NpgsqlConnection(database.Identity))
        {
            await holder.OpenAsync(cancellationToken);
            await using var hold = await holder.BeginTransactionAsync(cancellationToken);
            await using (var select = new NpgsqlCommand("select 1 from identity.daily_code_counts where route = 'sms' for update", holder, hold))
                await select.ExecuteScalarAsync(cancellationToken);

            await RunJobAsync(module, Pruning).WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            Assert.Equal([("sms", Today.AddDays(-2))], (await TableAsync(database)).Select(row => (row.Route, row.Day)));
        }

        await RunJobAsync(module, Pruning);
        Assert.Empty(await TableAsync(database));
    }

    /// <summary>
    /// A pruning statement that deletes a full batch runs again within the same run, in a new unit of
    /// work, until a batch is short (#269 diff review).
    /// </summary>
    [Fact]
    public async Task AFullBatchOfPruningRunsAgainWithinTheSameRun()
    {
        await EmptyTableAsync(database);
        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.daily_code_counts (route, day, code_count)
            select route, day::date, 1
            from unnest(array['sms', 'email']) as route,
                 generate_series(@first::date, @last::date, interval '1 day') as day
            """,
            ("first", Today.AddDays(-501)),
            ("last", Today.AddDays(-1)));
        await InsertAsync(database, "sms", Today, 1);
        Assert.True((await TableAsync(database)).Count > DailyCountAlerts.PruneBatchSize + 1);
        await using var module = DailyCountsHarness.Module(database.Identity, Clock());

        await RunJobAsync(module, Pruning);

        Assert.Equal([("sms", Today)], (await TableAsync(database)).Select(row => (row.Route, row.Day)));
    }

    /// <summary>
    /// With Resend unset (outside Production), nothing is sent: each run warns, naming the settings, and
    /// the alert stays due.
    /// </summary>
    [Fact]
    public async Task WithResendUnsetEachRunWarnsAndTheAlertStaysDue()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "sms", Today, 100, halfReachedAt: At);
        await using var bench = await AlertBench.StartAsync(database, edit: settings =>
        {
            settings["Delivery:Resend:ApiKey"] = null;
            settings["Delivery:Resend:From"] = null;
        });

        await RunJobAsync(bench.Module, Alerts);
        await RunJobAsync(bench.Module, Alerts);

        Assert.Empty(bench.Stub.Requests);
        Assert.Null((await RowAsync(database, "sms", Today))!.HalfAlertedAt);
        Assert.Equal(2, bench.Warnings.Count(entry => entry.Message.Contains("Delivery:Resend", StringComparison.Ordinal)));
    }

    /// <summary>With the operator's address unset (outside Production), nothing is sent: each run warns, naming the setting.</summary>
    [Fact]
    public async Task WithTheOperatorAddressUnsetEachRunWarnsAndTheAlertStaysDue()
    {
        await EmptyTableAsync(database);
        await InsertAsync(database, "email", Today, 500, halfReachedAt: At);
        await using var bench = await AlertBench.StartAsync(database, edit: settings =>
        {
            foreach (var key in DeliveryBench.Groups["Messages"])
                settings[key] = null;
        });

        await RunJobAsync(bench.Module, Alerts);
        await RunJobAsync(bench.Module, Alerts);

        Assert.Empty(bench.Stub.Requests);
        Assert.Null((await RowAsync(database, "email", Today))!.HalfAlertedAt);
        Assert.Equal(2, bench.Warnings.Count(entry => entry.Message.Contains("Messages:OperatorEmail", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Each threshold is logged once, as a Warning, by the code request that reaches it, with the route,
    /// the day, the threshold, the count and the ceiling then in force; neither a refusal at the ceiling
    /// nor a run of the job logs it again, and no log entry carries the operator's address (#269 diff
    /// review; /code-review findings 3 and 4).
    /// </summary>
    [Fact]
    public async Task EachThresholdIsLoggedOnceAsAWarningWhenReachedWithoutAnyContact()
    {
        await EmptyTableAsync(database);
        await using var bench = await AlertBench.StartAsync(database, sms: 4);
        for (var request = 1; request <= 5; request++)
            await CountAsync(bench.Module, ContactKind.Phone);

        await RunJobAsync(bench.Module, Alerts);
        await RunJobAsync(bench.Module, Alerts);

        Assert.Equal(2, bench.Stub.Requests.Count);
        Assert.Equal(
            [("sms", "2026-12-05", "50", "2", "4"), ("sms", "2026-12-05", "100", "4", "4")],
            bench.Warnings
                .Select(warning => warning.State.ToDictionary(pair => pair.Key, pair => pair.Value))
                .Where(state => state.ContainsKey("Threshold") && state.ContainsKey("Ceiling"))
                .Select(state => (state["Route"], state["Day"], state["Threshold"], state["Count"], state["Ceiling"])));
        Assert.DoesNotContain(bench.Logs.Entries, entry => entry.AllText.Contains(Operator, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary><c>ceiling-alert/&lt;route&gt;/&lt;day&gt;/&lt;threshold&gt;</c>, the scope of an alert's key.</summary>
    private static string Scope(string route, string day, int threshold) => $"ceiling-alert/{route}/{day}/{threshold}";

    /// <summary>
    /// The scope of <paramref name="request"/>'s key, once its last segment is checked to be the SHA-256,
    /// in lower-case hexadecimal, of the body the request carries.
    /// </summary>
    private static string ScopeOf(StubRequest request)
    {
        var key = request.Header("Idempotency-Key");
        Assert.NotNull(key);
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(request.Body)));
        Assert.EndsWith("/" + digest, key, StringComparison.Ordinal);
        return key[..^(digest.Length + 1)];
    }

    /// <summary>The scope of every request's key, in the order sent.</summary>
    private static IEnumerable<string> Scopes(ProviderStub stub) => stub.Requests.Select(ScopeOf);

    /// <summary>Today's count of <paramref name="route"/> and its two sent marks.</summary>
    private async Task<(int Count, DateTimeOffset? HalfAlertedAt, DateTimeOffset? FullAlertedAt)> AlertedAsync(string route)
    {
        var row = (await RowAsync(database, route, Today))!;
        return (row.Count, row.HalfAlertedAt, row.FullAlertedAt);
    }

    /// <summary>The module on the database, the delivery settings valid with Resend on a stub, in Development, on a test clock.</summary>
    private sealed class AlertBench : IAsyncDisposable
    {
        private AlertBench(ProviderStub stub, ModuleServices module, CapturingLoggerProvider logs, FakeTimeProvider clock)
        {
            Stub = stub;
            Module = module;
            Logs = logs;
            Clock = clock;
        }

        public FakeTimeProvider Clock { get; }

        public ProviderStub Stub { get; }

        public ModuleServices Module { get; }

        public CapturingLoggerProvider Logs { get; }

        public IEnumerable<LogEntry> Warnings => Logs.Entries.Where(entry => entry.Level == LogLevel.Warning);

        public static async Task<AlertBench> StartAsync(
            IdentityDatabase database,
            int? sms = null,
            Action<Dictionary<string, string?>>? edit = null,
            Action<IServiceCollection>? configure = null,
            DateTimeOffset? at = null,
            string? applicationName = null)
        {
            var stub = await ProviderStub.StartAsync(TestContext.Current.CancellationToken);
            var settings = DeliveryBench.Settings(stub.Address);
            settings["environment"] = "Development";
            edit?.Invoke(settings);
            var logs = new CapturingLoggerProvider();
            var clock = new FakeTimeProvider(at ?? At);
            var module = DailyCountsHarness.Module(
                applicationName is null ? database.Identity : OwnPool(database.Identity, applicationName),
                clock,
                sms: sms,
                settings: settings,
                configure: services =>
                {
                    services.AddLogging(logging => logging.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
                    configure?.Invoke(services);
                });
            return new AlertBench(stub, module, logs, clock);
        }

        public async ValueTask DisposeAsync()
        {
            await Module.DisposeAsync();
            await Stub.DisposeAsync();
        }
    }

    /// <summary>Fails the first statement that records an alert sent, so that its unit of work rolls back.</summary>
    private sealed class FailFirstMark : DbCommandInterceptor
    {
        private int _marks;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("_alerted_at =", StringComparison.Ordinal) && Interlocked.Increment(ref _marks) == 1)
                throw new InvalidOperationException("The mark is lost.");
            return ValueTask.FromResult(result);
        }

        public void AddTo(IServiceCollection services) =>
            services.ConfigureDbContext<IdentityStoreDbContext>(options => options.AddInterceptors(this));
    }
}
