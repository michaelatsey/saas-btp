using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SaasBtp.Identity.Adapters.IntegrationTests.Delivery;
using SaasBtp.Identity.Adapters.IntegrationTests.Limits;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Testing;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Notices;

/// <summary>
/// The tests that read or write <c>identity.notices</c>, <c>identity.notice_sends</c> and
/// <c>identity.daily_notice_counts</c> as a whole: the scheduler's notice jobs read across the whole
/// tables, so these tests run one at a time, each emptying the tables first, and never alongside the
/// daily ceiling's tests, which one of them writes.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class NoticesTables
{
    public const string Name = "notices, whole tables";
}

/// <summary>One row of <c>identity.notices</c>, as the container's superuser reads it.</summary>
internal sealed record NoticeRow(
    Guid Id,
    Guid AccountId,
    string RecipientValue,
    string Kind,
    string RetryRule,
    int Attempts,
    DateTimeOffset NextAttemptAt,
    DateTimeOffset? ClaimedUntil,
    DateTimeOffset? SentAt,
    DateTimeOffset? GaveUpAt,
    DateTimeOffset? AlertedAt);

/// <summary>One row of <c>identity.notice_sends</c>, with its notice's account and recipient.</summary>
internal sealed record SendRow(Guid NoticeId, Guid AccountId, string RecipientValue, string Channel, string ProviderMessageId, DateTimeOffset AcceptedAt);

/// <summary>One row of <c>identity.daily_notice_counts</c>.</summary>
internal sealed record DayCountRow(DateOnly Day, int SmsCount, DateTimeOffset? ReachedAt, DateTimeOffset? AlertedAt);

/// <summary>
/// The module on the migrated database with the providers on a <see cref="ProviderStub"/> and a test
/// clock, and what the notices' tests share. Each answer the stub accepts carries an identifier of its
/// own, kept with the recipient it was sent to.
/// </summary>
internal sealed class NoticeBench : IAsyncDisposable
{
    /// <summary>A moment of the day the tests start at, at the clock's resolution.</summary>
    public static readonly DateTimeOffset At = new(2026, 12, 5, 9, 30, 0, TimeSpan.Zero);

    public static readonly DateOnly Today = DateOnly.FromDateTime(At.UtcDateTime);

    private static int _phones;

    private static int _francePhones;

    /// <summary>
    /// A new Ivorian mobile number: contacts are unique across the shared database, so the numbers are counted, never drawn,
    /// and begin with <c>05</c>, where the assembly's other generators, which draw theirs, begin with <c>07</c>.
    /// </summary>
    public static Contact NewPhone() => Reader.Read($"+22505{Interlocked.Increment(ref _phones):D8}").Value;

    /// <summary>A new French mobile number, of the staging list, counted as <see cref="NewPhone"/>'s.</summary>
    public static Contact NewFrancePhone() => Reader.Read($"+33612{Interlocked.Increment(ref _francePhones):D6}").Value;

    /// <summary>A new e-mail address.</summary>
    public static Contact NewAddress() => Reader.Read($"Awa.{Guid.NewGuid():N}@exemple.ci").Value;

    private readonly ConcurrentQueue<(string Id, string To)> _accepted = new();

    private int _answered;

    private Func<int, StubRequest, StubAnswer?> _answer = (_, _) => null;

    private NoticeBench(IdentityDatabase database, ProviderStub stub, ModuleServices module, CapturingLoggerProvider logs, FakeTimeProvider clock)
    {
        Database = database;
        Stub = stub;
        Module = module;
        Logs = logs;
        Clock = clock;
        stub.Answer(Answer);
    }

    public static ContactReader Reader => new(DestinationList.Create(["+225", "+33"]).Value, e => e?.ToUpperInvariant());

    public static MessageRenderer Renderer => DeliveryBench.Renderer;

    public IdentityDatabase Database { get; }

    public FakeTimeProvider Clock { get; }

    public ProviderStub Stub { get; }

    public ModuleServices Module { get; }

    public CapturingLoggerProvider Logs { get; }

    /// <summary>Each identifier the stub returned in an acceptance, with the recipient of its request, in order.</summary>
    public IReadOnlyList<(string Id, string To)> Accepted => [.. _accepted];

    /// <summary>The SMS and e-mail requests the stub received, the operator's alerts excluded.</summary>
    public IReadOnlyList<StubRequest> NoticeRequests =>
        [.. Stub.Requests.Where(request => !IsOperatorAlert(request))];

    /// <summary>The e-mails the stub received for the operator.</summary>
    public IReadOnlyList<StubRequest> OperatorAlerts => [.. Stub.Requests.Where(IsOperatorAlert)];

    /// <summary>
    /// Empties the three tables, starts a stub and the module in Development, every delivery setting set,
    /// on a clock at <paramref name="at"/>.
    /// </summary>
    /// <param name="database">The migrated database.</param>
    /// <param name="at">The clock's start, <see cref="At"/> when null.</param>
    /// <param name="edit">Edits the settings.</param>
    /// <param name="configure">Adds to the module's services, after them.</param>
    public static async Task<NoticeBench> StartAsync(
        IdentityDatabase database,
        DateTimeOffset? at = null,
        Action<Dictionary<string, string?>>? edit = null,
        Action<IServiceCollection>? configure = null)
    {
        await EmptyTablesAsync(database);
        var stub = await ProviderStub.StartAsync(TestContext.Current.CancellationToken);
        var settings = DeliveryBench.Settings(stub.Address);
        settings["environment"] = "Development";
        edit?.Invoke(settings);
        var logs = new CapturingLoggerProvider();
        var clock = new FakeTimeProvider(at ?? At);
        var module = DailyCountsHarness.Module(
            database.Identity,
            clock,
            settings: settings,
            configure: services =>
            {
                services.AddLogging(logging => logging.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
                configure?.Invoke(services);
            });
        return new NoticeBench(database, stub, module, logs, clock);
    }

    /// <summary>
    /// Answers the <c>n</c>th request (from 1) with what <paramref name="answer"/> returns for it, or, when it
    /// returns null, as the providers accept a send, with an identifier of its own.
    /// </summary>
    public void Answer(Func<int, StubRequest, StubAnswer?> answer) => _answer = answer;

    /// <summary>Answers every request as a provider failure (HTTP 500).</summary>
    public void FailEverySend() => Answer((_, _) => new StubAnswer(500));

    /// <summary>Seeds an account, created at <see cref="At"/>, holding <paramref name="held"/>.</summary>
    public async Task<AccountId> SeedAccountAsync(params Contact[] held) =>
        new(await IdentityAccounts.SeedAsync(Database.Identity, At, Seeded(held[0]), [.. held.Skip(1).Select(Seeded)]));

    /// <summary>
    /// A change of <paramref name="account"/>'s contacts, a minute before the clock's now, in a unit of work of
    /// a scope of its own, as a change's handler makes it: it reads the contacts the account holds, removes
    /// <paramref name="removed"/> from the table, and records <paramref name="notice"/> to the contacts read
    /// before the removal; the unit of work commits, or rolls back after it all when
    /// <paramref name="rollBack"/>. The scope stays open for <see cref="Recorded.SendAsync"/>.
    /// </summary>
    public async Task<Recorded> RemoveContactAsync(AccountId account, Contact removed, Message notice, bool rollBack = false)
    {
        var scope = Module.Scope();
        var services = scope.ServiceProvider;
        var notices = services.GetRequiredService<INotices>();
        var at = Clock.GetUtcNow().AddMinutes(-1);
        try
        {
            await services.GetRequiredService<ITransactionalUnitOfWork>().ExecuteAsync(
                async (state, token) =>
                {
                    var (provider, owner, gone, message, when, back) = state;
                    var rows = await provider.GetRequiredService<IUnitOfWorkSqlQuery<IdentityStoreDbContext>>().SqlQueryAsync<HeldRow>(
                        $"""select kind as "Kind", value as "Value", normalized_value as "NormalizedValue" from identity.contacts where account_id = {owner.Value} order by id""",
                        token);
                    var reader = provider.GetRequiredService<ContactReader>();
                    Contact[] heldBefore = [.. rows.Select(row => reader.Restore(row.Kind == "phone" ? ContactKind.Phone : ContactKind.Email, row.Value, row.NormalizedValue))];
                    var deleted = await provider.GetRequiredService<IdentityStoreDbContext>().Database.ExecuteSqlInterpolatedAsync(
                        $"delete from identity.contacts where account_id = {owner.Value} and normalized_value = {gone.NormalizedValue}",
                        token);
                    Assert.Equal(1, deleted);
                    await provider.GetRequiredService<INotices>().RecordAsync(owner, heldBefore, message, when, null, token);
                    if (back)
                        throw new RolledBackException();
                    return true;
                },
                (services, account, removed, notice, at, rollBack),
                TestContext.Current.CancellationToken);
        }
        catch (RolledBackException)
        {
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }

        return new Recorded(scope, notices);
    }

    /// <summary>The normalized values of the contacts <paramref name="account"/> holds, as the superuser reads them.</summary>
    public async Task<List<string>> HeldAsync(AccountId account) =>
        await ReadAsync(
            $"select normalized_value from identity.contacts where account_id = '{account.Value:D}' order by normalized_value",
            reader => reader.GetString(0));

    /// <summary>Inserts a notice <paramref name="id"/>, recorded 24 hours before <paramref name="gaveUpAt"/> and given up then, committed.</summary>
    public async Task<Guid> InsertGivenUpAsync(Guid id, DateTimeOffset gaveUpAt)
    {
        await IdentityDatabase.ExecuteAsync(
            Database.Identity,
            """
            insert into identity.notices
              (id, account_id, recipient_kind, recipient_value, recipient_normalized_value, kind, content, event_at,
               retry_rule, recorded_at, attempts, next_attempt_at, gave_up_at)
            values (@id, @account, 'phone', '+2250700000000', '+2250700000000', 'factor_registered',
                    '{"date": "5 déc. 2026"}'::jsonb, @at, 'day', @at, 1, @at, @gaveUp)
            """,
            ("id", id),
            ("account", Guid.CreateVersion7()),
            ("at", gaveUpAt.AddHours(-24).ToUniversalTime()),
            ("gaveUp", gaveUpAt.ToUniversalTime()));
        return id;
    }

    /// <summary>
    /// Records <paramref name="notice"/> to <paramref name="heldBefore"/>, of a change a minute before the
    /// clock's now, in a unit of work of a scope of its own, which commits (or rolls back after the record, when <paramref name="rollBack"/>); the scope stays
    /// open for <see cref="Recorded.SendAsync"/>.
    /// </summary>
    public Task<Recorded> RecordAsync(
        AccountId account, Contact[] heldBefore, Message notice, RecoveryId? recovery = null, bool rollBack = false) =>
        RecordAsync(
            (notices, at, token) => notices.RecordAsync(account, heldBefore, notice, at, recovery, token), rollBack);

    /// <summary>Records <paramref name="content"/> as the other overload does a message.</summary>
    public Task<Recorded> RecordAsync(AccountId account, Contact[] heldBefore, NoticeContent content, RecoveryId? recovery) =>
        RecordAsync((notices, at, token) => notices.RecordAsync(account, heldBefore, content, at, recovery, token), rollBack: false);

    private async Task<Recorded> RecordAsync(Func<INotices, DateTimeOffset, CancellationToken, Task> record, bool rollBack)
    {
        var scope = Module.Scope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<ITransactionalUnitOfWork>();
        var notices = scope.ServiceProvider.GetRequiredService<INotices>();
        var at = Clock.GetUtcNow().AddMinutes(-1);
        try
        {
            await unitOfWork.ExecuteAsync(
                async (state, token) =>
                {
                    await state.record(state.notices, state.at, token);
                    if (state.rollBack)
                        throw new RolledBackException();
                    return true;
                },
                (notices, record, at, rollBack),
                TestContext.Current.CancellationToken);
        }
        catch (RolledBackException)
        {
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }

        return new Recorded(scope, notices);
    }

    /// <summary>Ends <paramref name="recovery"/>'s notices in a unit of work of its own, which commits.</summary>
    public Task EndRecoveryAsync(RecoveryId recovery) =>
        Module.InUnitOfWorkAsync(services => services.GetRequiredService<INotices>().EndRecoveryAsync(recovery, TestContext.Current.CancellationToken));

    /// <summary>Deletes every row of the three tables, as <c>saasbtp_identity</c>.</summary>
    public static async Task<int> EmptyTablesAsync(IdentityDatabase database)
    {
        // A dispute holds its notice (on delete restrict), and its policy keeps it from the identity role for 2 years: the
        // superuser clears the disputes another test left (#288).
        await IdentityDatabase.ExecuteAsync(database.Superuser, "delete from identity.dispute_records");
        return await IdentityDatabase.ExecuteAsync(
            database.Identity,
            "delete from identity.notice_sends; delete from identity.notices; delete from identity.daily_notice_counts");
    }

    /// <summary>Every notice, in ascending id, as the container's superuser.</summary>
    public async Task<List<NoticeRow>> NoticesAsync() =>
        await ReadAsync(
            """
            select id, account_id, recipient_value, kind, retry_rule, attempts, next_attempt_at, claimed_until,
                   sent_at, gave_up_at, alerted_at
            from identity.notices order by id
            """,
            reader => new NoticeRow(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetInt32(5),
                Moment(reader, 6)!.Value,
                Moment(reader, 7),
                Moment(reader, 8),
                Moment(reader, 9),
                Moment(reader, 10)));

    /// <summary>Every send, with its notice's account and recipient, in order of acceptance then identifier.</summary>
    public async Task<List<SendRow>> SendsAsync() =>
        await ReadAsync(
            """
            select s.notice_id, n.account_id, n.recipient_value, s.channel, s.provider_message_id, s.accepted_at
            from identity.notice_sends s join identity.notices n on n.id = s.notice_id
            order by s.accepted_at, s.provider_message_id
            """,
            reader => new SendRow(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), Moment(reader, 5)!.Value));

    /// <summary>Every day's count, in ascending day.</summary>
    public async Task<List<DayCountRow>> DayCountsAsync() =>
        await ReadAsync(
            "select day, sms_count, reached_at, alerted_at from identity.daily_notice_counts order by day",
            reader => new DayCountRow(reader.GetFieldValue<DateOnly>(0), reader.GetInt32(1), Moment(reader, 2), Moment(reader, 3)));

    /// <summary>Writes a day's count, committed, as <c>saasbtp_identity</c>.</summary>
    public Task<int> InsertDayCountAsync(DateOnly day, int count, DateTimeOffset? reachedAt = null, int threshold = 200) =>
        IdentityDatabase.ExecuteAsync(
            Database.Identity,
            "insert into identity.daily_notice_counts (id, day, sms_count, reached_at, threshold) values (@id, @day, @count, @reached, @threshold)",
            ("id", Guid.CreateVersion7()),
            ("day", day),
            ("count", count),
            ("reached", reachedAt?.ToUniversalTime()),
            ("threshold", reachedAt is null ? null : threshold));

    /// <summary>Returns once the stub has received <paramref name="count"/> requests; fails the test after the scheduler's patience.</summary>
    public async Task WaitForRequestsAsync(int count)
    {
        var deadline = DateTimeOffset.UtcNow + Scheduling.SchedulerHarness.Patience;
        while (Stub.Requests.Count < count)
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, $"The stub did not receive {count} requests.");
            await Task.Delay(TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken);
        }
    }

    /// <summary>The recipient of an SMS or e-mail request.</summary>
    public static string RecipientOf(StubRequest request)
    {
        if (request.Path == "/emails")
        {
            using var body = JsonDocument.Parse(request.Body);
            return body.RootElement.GetProperty("to")[0].GetString()!;
        }

        return request.Form()["To"];
    }

    public async ValueTask DisposeAsync()
    {
        await Module.DisposeAsync();
        await Stub.DisposeAsync();
    }

    private static SeededContact Seeded(Contact contact) =>
        new(contact.Kind == ContactKind.Phone ? "phone" : "email", contact.Value, contact.NormalizedValue);

    private static bool IsOperatorAlert(StubRequest request) =>
        request.Path == "/emails" && RecipientOf(request) == DeliveryBench.Messages.OperatorEmail;

    private StubAnswer Answer(StubRequest request)
    {
        var n = Interlocked.Increment(ref _answered);
        if (_answer(n, request) is { } given)
            return given;

        var to = RecipientOf(request);
        if (request.Path == "/emails")
        {
            var id = $"resend-{n.ToString("D4", CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}";
            _accepted.Enqueue((id, to));
            return new StubAnswer(200, JsonSerializer.Serialize(new Dictionary<string, object> { ["id"] = id }));
        }

        var sid = "SM" + n.ToString("x4", CultureInfo.InvariantCulture) + Guid.NewGuid().ToString("N")[..28];
        _accepted.Enqueue((sid, to));
        return new StubAnswer(201, JsonSerializer.Serialize(new Dictionary<string, object> { ["sid"] = sid, ["status"] = "queued" }));
    }

    private async Task<List<T>> ReadAsync<T>(string sql, Func<NpgsqlDataReader, T> read)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(Database.Superuser);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellationToken))
            rows.Add(read(reader));
        return rows;
    }

    private static DateTimeOffset? Moment(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : new DateTimeOffset(reader.GetFieldValue<DateTime>(ordinal), TimeSpan.Zero);

    private sealed class HeldRow
    {
        public string Kind { get; set; } = "";

        public string Value { get; set; } = "";

        public string NormalizedValue { get; set; } = "";
    }

    /// <summary>Thrown after a record to roll its unit of work back.</summary>
    private sealed class RolledBackException : Exception;
}

/// <summary>A record made in a scope still open, whose notices <see cref="SendAsync"/> sends.</summary>
internal sealed class Recorded(AsyncServiceScope scope, INotices notices) : IAsyncDisposable
{
    /// <summary>Sends what the scope recorded, as a change does once its unit of work has committed.</summary>
    public Task SendAsync(CancellationToken? cancellationToken = null) =>
        notices.SendRecordedAsync(cancellationToken ?? TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() => scope.DisposeAsync();
}
