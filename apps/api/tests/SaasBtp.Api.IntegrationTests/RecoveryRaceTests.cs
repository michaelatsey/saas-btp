using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using SaasBtp.Identity.Adapters;
using SaasBtp.Testing;

namespace SaasBtp.Api.IntegrationTests;

/// <summary>
/// A founding that races the effect of a recovery whose contact its person holds (BP002-AC-50, ADR-ARCH-054
/// decisions 4, 5 and 9), on the API host and the Identity module's own scheduler: whichever takes the lock on
/// the person's account first is seen whole by the other, and no founding is accepted from an account that ended.
/// </summary>
/// <remarks>
/// Each case is held where it matters by a lock the test takes as the superuser, and <c>pg_locks</c> shows what
/// holds the account's advisory lock and what waits for it: a refusal by the request's own session check would
/// never reach it, and logs another reason.
/// </remarks>
[Collection(SharedSessions.Name)]
public sealed class RecoveryRaceTests(FoundingDatabase database) : IDisposable
{
    /// <summary>The names the two hosts' connections carry, for <c>pg_stat_activity</c>.</summary>
    private const string ApiName = "race-api";

    private const string EffectName = "race-effect";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(25);

    private readonly TestKey _key = new("published");

    private readonly CapturedLogs _logs = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// The founding first: it holds its shared lock when the effect asks for the exclusive one, so the effect
    /// waits, finds the profile it committed, and does not take place.
    /// </summary>
    [Fact]
    public async Task BP002_AC_50_AFoundingThatHoldsItsLockFirstCommitsAndTheRecoveryDoesNotTakeEffect()
    {
        var race = await SeedAsync();
        await using var api = Start();
        Task<HttpResponseMessage> founding;
        await using (var profiles = await HoldAsync("lock table access.profiles in access exclusive mode"))
        {
            founding = Foundings.PostAsync(api, race.Token);
            await UntilAsync("the founding holds its shared lock and waits for the profiles", () => WaitsAsync(ApiName, "relation"));
            Assert.Equal(["ShareLock granted"], await AdvisoryLocksAsync(ApiName));

            await using var effect = await Effect.StartAsync(Named(database.Identity, EffectName));
            await UntilAsync("the effect waits for the exclusive lock", () => WaitsAsync(EffectName, "advisory"));
            Assert.Equal(["ExclusiveLock waiting"], await AdvisoryLocksAsync(EffectName));

            await profiles.ReleaseAsync();
            using var founded = await founding.WaitAsync(Patience, Token);
            Assert.Equal(HttpStatusCode.Created, founded.StatusCode);
            Assert.Equal("did_not_take_effect", await OutcomeAsync(race.Recovery));
        }

        Assert.Equal(1L, await database.ProfilesOfAsync(race.Founder));
        Assert.Equal(["valid", "valid"], await SessionStatusesAsync(race));
    }

    /// <summary>
    /// The effect first: the founding, its request's session check passed, asks for its lock while the effect
    /// holds it, and once the effect has committed finds its session ended.
    /// </summary>
    [Fact]
    public async Task BP002_AC_50_AFoundingThatWaitsForAnEffectThatTakesPlaceIsAnswered401AndNothingIsWritten()
    {
        var race = await SeedAsync();
        var before = await database.AccessRowsAsync();
        await using var api = Start();
        await using var row = await HoldAsync("select id from identity.accounts where id = @id for update", ("id", race.Recovered));

        await using var effect = await Effect.StartAsync(Named(database.Identity, EffectName));
        await UntilAsync("the effect holds the exclusive lock and waits for an account", () => WaitsAsync(EffectName, "transactionid", "tuple"));
        Assert.Equal(["ExclusiveLock granted"], await AdvisoryLocksAsync(EffectName));

        var founding = Foundings.PostAsync(api, race.Token);
        await UntilAsync("the founding waits for its shared lock", () => WaitsAsync(ApiName, "advisory"));
        Assert.Equal(["ShareLock waiting"], await AdvisoryLocksAsync(ApiName));
        await row.ReleaseAsync();

        using var refused = await founding.WaitAsync(Patience, Token);
        await AssertSessionEndedAsync(refused);
        Assert.Equal("took_effect", await OutcomeAsync(race.Recovery));
        Assert.Equal(before, await database.AccessRowsAsync());
    }

    /// <summary>
    /// The effect committed between the request's session check and its unit of work: the re-check refuses it
    /// before any statement of the module, since the profiles the founding reads first are locked meanwhile.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_054_Decision9_AUnitOfWorkThatStartsAfterTheEffectIsRefusedBeforeAnyModuleStatement()
    {
        var race = await SeedAsync();
        var before = await database.AccessRowsAsync();
        var gate = new BodyGate();
        await using var api = Start(gate);

        // The endpoint reads the body once the host has accepted the token, and before its unit of work.
        var founding = Foundings.PostAsync(api, race.Token);
        await gate.Reached.WaitAsync(Patience, Token);
        await using (await Effect.StartAsync(Named(database.Identity, EffectName)))
        {
            Assert.Equal("took_effect", await OutcomeAsync(race.Recovery));
        }

        await using (await HoldAsync("lock table access.profiles in access exclusive mode"))
        {
            gate.Open();
            using var refused = await founding.WaitAsync(Patience, Token);
            await AssertSessionEndedAsync(refused);
        }

        Assert.Equal(before, await database.AccessRowsAsync());
    }

    public void Dispose()
    {
        _key.Dispose();
        _logs.Dispose();
    }

    private static string Named(string connectionString, string application) =>
        new NpgsqlConnectionStringBuilder(connectionString) { ApplicationName = application }.ConnectionString;

    private static string Email(string name) => $"{name}.{Guid.NewGuid():N}@example.ci";

    private Api Start(BodyGate? gate = null) => new(new ApiFactory(Named(database.Api, ApiName), _logs)
    {
        Jwks = new TestJwks(_key),
        AddServices = services =>
        {
            if (gate is not null)
            {
                services.AddSingleton<IStartupFilter>(gate);
            }
        },
    });

    /// <summary>
    /// The founder, signed in and without a profile, and a recovery of another account, due since yesterday, that
    /// adds the founder's one contact to it: its effect ends the founder's account unless they have a profile.
    /// </summary>
    private async Task<Race> SeedAsync()
    {
        var (held, lost, kept) = (Email("awa"), Email("lost"), Email("kept"));
        var now = DateTimeOffset.UtcNow;
        var founder = await IdentityAccounts.SeedAsync(database.Superuser, now, new SeededContact("email", held, held.ToUpperInvariant()));
        var recovered = await IdentityAccounts.SeedAsync(
            database.Superuser,
            now,
            new SeededContact("email", kept, kept.ToUpperInvariant()),
            new SeededContact("email", lost, lost.ToUpperInvariant()));
        var requester = Guid.NewGuid();
        Sessions.Open(database.Superuser, requester, recovered.ToString("D"));
        var claims = TestTokens.Claims();
        claims["sub"] = founder.ToString("D");
        claims["contact_confirmed"] = true;
        var recovery = Guid.CreateVersion7();
        await Sessions.ExecuteAsync(
            database.Superuser,
            """
            with requested as (
              insert into identity.recoveries (
                id, account_id, kind, removes_factor, added_contact_kind, added_contact_value, added_contact_normalized_value,
                requester_session_id, requester_contact_normalized_value, requested_at, due_at, created_at, created_by, aggregate_version)
              values (@id, @account, 'self_service', false, 'email', @added, upper(@added),
                @session, upper(@kept), @now - interval '8 days', @now - interval '1 day', @now - interval '8 days', @account::text, 1)
              returning id)
            insert into identity.recovery_removals (id, recovery_id, kind, value, normalized_value)
            select @removal, id, 'email', @lost, upper(@lost) from requested
            """,
            ("id", recovery),
            ("account", recovered),
            ("added", held),
            ("session", requester),
            ("kept", kept),
            ("now", now),
            ("removal", Guid.CreateVersion7()),
            ("lost", lost));

        return new Race(founder, Guid.Parse((string)claims["sid"]), recovered, requester, recovery, database.Sign(claims, _key));
    }

    private async Task AssertSessionEndedAsync(HttpResponseMessage response)
    {
        Refusal.AssertBare401(response);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Token));

        // The unit of work's refusal, and not the request's: the token itself was accepted.
        Assert.Single(_logs.Entries, entry => entry.Contains("Founding refused, answered 401: session ended", StringComparison.Ordinal));
        Assert.DoesNotContain(_logs.Entries, entry => entry.StartsWith(Refusal.LogPrefix, StringComparison.Ordinal));
    }

    /// <summary>How the recovery ended, once it has.</summary>
    private async Task<string> OutcomeAsync(Guid recovery)
    {
        string? outcome = null;
        await UntilAsync("the recovery ends", async () =>
        {
            outcome = await Sessions.ScalarAsync(
                database.Superuser, "select outcome from identity.recoveries where id = @id", ("id", recovery)) as string;
            return outcome is not null;
        });
        return outcome!;
    }

    private async Task<string[]> SessionStatusesAsync(Race race) =>
        (string[])(await Sessions.ScalarAsync(
            database.Superuser,
            "select array_agg(status::text) from identity.authorizations where id = any(@sessions)",
            ("sessions", new[] { race.FounderSession, race.RequesterSession })))!;

    /// <summary>The advisory locks of the connections named <paramref name="application"/>, each by its mode and whether it is held.</summary>
    private async Task<string[]> AdvisoryLocksAsync(string application) =>
        (string[])(await Sessions.ScalarAsync(
            database.Superuser,
            """
            select coalesce(array_agg(l.mode || case when l.granted then ' granted' else ' waiting' end), '{}')
            from pg_locks l join pg_stat_activity a on a.pid = l.pid
            where l.locktype = 'advisory' and a.application_name = @name
            """,
            ("name", application)))!;

    /// <summary>Whether a connection named <paramref name="application"/> waits for a lock of one of <paramref name="types"/>.</summary>
    private async Task<bool> WaitsAsync(string application, params string[] types) =>
        (bool)(await Sessions.ScalarAsync(
            database.Superuser,
            """
            select exists (
              select 1 from pg_locks l join pg_stat_activity a on a.pid = l.pid
              where not l.granted and l.locktype = any(@types) and a.application_name = @name)
            """,
            ("types", types),
            ("name", application)))!;

    private static async Task UntilAsync(string what, Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail($"Not within {Patience}: {what}.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20), Token);
        }
    }

    private async Task<HeldLock> HoldAsync(string sql, params (string Name, object Value)[] parameters)
    {
        var connection = new NpgsqlConnection(database.Superuser);
        await connection.OpenAsync(Token);
        var transaction = await connection.BeginTransactionAsync(Token);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(Token);
        return new HeldLock(connection, transaction);
    }

    /// <summary>The two people of a race, their sessions, the recovery, and the founder's token.</summary>
    private sealed record Race(Guid Founder, Guid FounderSession, Guid Recovered, Guid RequesterSession, Guid Recovery, string Token);

    /// <summary>A transaction of the superuser that holds its locks until it is released or disposed.</summary>
    private sealed class HeldLock(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        private bool _released;

        public async Task ReleaseAsync()
        {
            _released = true;
            await transaction.RollbackAsync(CancellationToken.None);
        }

        public async ValueTask DisposeAsync()
        {
            if (!_released)
            {
                await ReleaseAsync();
            }

            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    /// <summary>The Identity module's scheduler, whose first run, a minute after its start, takes the effect of the recoveries due.</summary>
    private sealed class Effect(ServiceProvider provider, IHostedService scheduler) : IAsyncDisposable
    {
        public static async Task<Effect> StartAsync(string identity)
        {
            var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<TimeProvider>(clock);
            services.AddIdentityModule(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:SaasBtp"] = identity,
                    ["Contacts:Destinations:0"] = "+225",
                })
                .Build());
            var provider = services.BuildServiceProvider();
            var scheduler = Assert.Single(provider.GetServices<IHostedService>(), service => service.GetType().Name == "Scheduler");
            await scheduler.StartAsync(Token);
            clock.Advance(TimeSpan.FromMinutes(1));
            return new Effect(provider, scheduler);
        }

        public async ValueTask DisposeAsync()
        {
            await scheduler.StopAsync(CancellationToken.None);
            await provider.DisposeAsync();
        }
    }

    /// <summary>Holds the first read of a request's body until the test opens it.</summary>
    private sealed class BodyGate : IStartupFilter
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Reached => _reached.Task;

        public void Open() => _open.TrySetResult();

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, inner) =>
            {
                context.Request.Body = new GatedStream(this, context.Request.Body);
                await inner(context);
            });
            next(app);
        };

        private sealed class GatedStream(BodyGate gate, Stream inner) : Stream
        {
            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => false;

            public override long Length => throw new NotSupportedException();

            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                gate._reached.TrySetResult();
                await gate._open.Task.WaitAsync(cancellationToken);
                return await inner.ReadAsync(buffer, cancellationToken);
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override void Flush()
            {
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
