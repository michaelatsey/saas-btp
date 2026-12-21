using System.Text.Json;
using MicroKit.Domain.ValueObjects.Common;
using MicroKit.Persistence.Abstractions;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Adapters.IntegrationTests.Notices;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Factors;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Codes.Issue;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Testing;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Recoveries;

/// <summary>A session's rows: its authorization and one refresh token.</summary>
internal sealed record SeededSession(Guid Authorization, Guid Token);

/// <summary>
/// What the tests of a recovery's effect share: <see cref="NoticeBench"/>, the recoveries' tables emptied with its own,
/// recoveries asked as the request's handler asks them, and reads of every row an account has.
/// </summary>
internal sealed class EffectBench : IAsyncDisposable
{
    /// <summary>The name the scheduler's effect job is registered and logged by.</summary>
    private const string Job = "RecoveryEffects";

    private readonly IdentityDatabase _database;

    private EffectBench(IdentityDatabase database, NoticeBench notices)
    {
        _database = database;
        Notices = notices;
    }

    public NoticeBench Notices { get; }

    public FakeTimeProvider Clock => Notices.Clock;

    /// <summary>What the module logged at Error.</summary>
    public IEnumerable<string> Errors => Notices.Logs.Entries.Where(entry => entry.Level >= LogLevel.Error).Select(entry => entry.Message);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Starts <see cref="NoticeBench"/>, its settings edited by <paramref name="edit"/>, the recoveries' tables emptied.</summary>
    public static async Task<EffectBench> StartAsync(
        IdentityDatabase database, Action<IServiceCollection>? configure = null, Action<Dictionary<string, string?>>? edit = null)
    {
        await IdentityDatabase.ExecuteAsync(database.Identity, "delete from identity.recoveries; delete from identity.recovery_waits");
        return new EffectBench(database, await NoticeBench.StartAsync(database, edit: edit, configure: configure));
    }

    /// <summary>Runs the effect job once, as a run of the scheduler runs it.</summary>
    public Task RunAsync(TimeSpan? patience = null) => RunAsync(Job, patience);

    /// <summary>Runs the scheduler's notice retries once (ADR-ARCH-066).</summary>
    public Task RetryNoticesAsync() => RunAsync("NoticeRetries", null);

    private Task RunAsync(string name, TimeSpan? patience)
    {
        var scheduler = SchedulerOf(Notices.Module);
        return scheduler.RunJobAsync(Assert.Single(scheduler.Jobs, job => job.Name == name), Token).WaitAsync(patience ?? Patience, Token);
    }

    /// <summary>Runs the effect job once the recoveries asked until now are due.</summary>
    public Task RunWhenDueAsync(TimeSpan? ahead = null)
    {
        Clock.Advance(Recovery.Delay + (ahead ?? TimeSpan.FromSeconds(1)));
        return RunAsync();
    }

    /// <summary>
    /// Asks, now, a self-service recovery of <paramref name="account"/> and records its notices as
    /// <c>RequestRecoveryHandler</c> does, in one unit of work that commits; nothing is sent.
    /// </summary>
    public Task<RecoveryId> AskAsync(
        AccountId account, Contact[] removed, Contact? added, Contact requester, Guid? session = null, bool removesFactor = false) =>
        Notices.Module.InUnitOfWorkAsync(async services =>
        {
            var accounts = services.GetRequiredService<IAccountRepository>();
            var recoveries = services.GetRequiredService<IRecoveryRepository>();
            var notices = services.GetRequiredService<INotices>();
            await recoveries.HoldSelfServiceWaitAsync(requester.NormalizedValue, Clock.GetUtcNow(), Token);
            Assert.True(await accounts.HoldForChangeAsync(account, Token));
            var held = (await accounts.FindAsync(account, Token))!;
            var recovery = Recovery.RequestSelfService(
                held, removed, removesFactor, added, session ?? Guid.CreateVersion7(), requester.NormalizedValue, new Actor(account.Value.ToString("D")), Clock);
            await recoveries.AddAsync(recovery, Token);

            var removals = Removals.Of(removed, removesFactor);
            Contact[] everyone = [.. held.Contacts.Select(contact => contact.Contact)];
            Contact[] linked = removesFactor ? everyone : removed;
            Contact[] others = [.. everyone.Except(linked)];
            await notices.RecordAsync(
                account, linked, NoticeContent.RecoveryRequestedWithStopLink(recovery.RequestedAt, recovery.DueAt, removals, added), recovery.RequestedAt, recovery.Id, Token);
            if (others.Length > 0)
            {
                await notices.RecordAsync(
                    account, others, Message.RecoveryRequestedCancelOnly(recovery.RequestedAt, recovery.DueAt, removals, added), recovery.RequestedAt, recovery.Id, Token);
            }

            await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(Token);
            return recovery.Id;
        });

    /// <summary>
    /// Asks, now, an assisted recovery of <paramref name="account"/> adding <paramref name="added"/>, its record's row and its
    /// notice as <c>ConfirmAssistedRequestHandler</c> writes them, in one unit of work that commits; nothing is sent.
    /// </summary>
    public Task<RecoveryId> AskAssistedAsync(AccountId account, Contact added, string requester, Guid @operator) =>
        Notices.Module.InUnitOfWorkAsync(async services =>
        {
            var accounts = services.GetRequiredService<IAccountRepository>();
            var recoveries = services.GetRequiredService<IRecoveryRepository>();
            Assert.True(await accounts.HoldForChangeAsync(account, Token));
            var held = (await accounts.FindAsync(account, Token))!;
            var hasFactor = await services.GetRequiredService<IFactorStore>().RemainingAsync(account, Token) is not null;
            var recovery = Recovery.RequestAssisted(held, hasFactor, added, Actor.Anonymous, Clock);
            await recoveries.AddAsync(recovery, Token);
            Contact[] everyone = [.. held.Contacts.Select(contact => contact.Contact)];
            await services.GetRequiredService<IAssistedRequestStore>().AddRecordAsync(
                recovery, new AssistedRequest(everyone[0], added, requester, @operator), Token);
            await services.GetRequiredService<INotices>().RecordAsync(
                account, everyone, NoticeContent.AssistedRecoveryRequested(recovery.RequestedAt, recovery.DueAt), recovery.RequestedAt, recovery.Id, Token);

            await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(Token);
            return recovery.Id;
        });

    /// <summary>
    /// The rows of <paramref name="recovery"/>'s assisted record, in order of entry: what it records, who asked, its new
    /// contact, the operator, when it was recorded (<see cref="Stamp"/>), and what it replaces.
    /// </summary>
    public Task<List<string>> RecordOfAsync(RecoveryId recovery) =>
        _database.ReadAsSuperuserAsync(
            """
            select entry || '|' || requester_name || '|' || new_contact_kind || '|' || new_contact_value || '|' || new_contact_normalized_value
                || '|' || operator_id::text || '|' || to_char(recorded_at at time zone 'utc', 'YYYY-MM-DD"T"HH24:MI:SS.US') || '|' || replaces::text
            from identity.assisted_recovery_records where recovery_id = @id order by recorded_at, entry
            """,
            ("id", recovery.Value));

    /// <summary>An instant as <see cref="RecordOfAsync"/> writes it.</summary>
    public static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A session of <paramref name="account"/> signed in with <paramref name="contact"/> now, both its rows valid.</summary>
    public async Task<SeededSession> SessionAsync(AccountId account, Contact contact)
    {
        var id = Guid.CreateVersion7();
        await IdentityDatabase.ExecuteAsync(
            _database.Identity,
            """
            insert into identity.authorizations (id, creation_date, status, subject, type, properties)
            values (@id, @created, 'valid', @subject, 'ad-hoc', @properties)
            """,
            ("id", id), ("created", Clock.GetUtcNow()), ("subject", account.Value.ToString("D")),
            ("properties", JsonSerializer.Serialize(new Dictionary<string, string> { ["contact"] = contact.NormalizedValue })));
        return new SeededSession(id, await InsertTokenAsync(_database, account.Value, "valid", Clock.GetUtcNow(), id));
    }

    /// <summary>The status of a session's authorization, and of its token.</summary>
    public async Task<(string Authorization, string Token)> StatusAsync(SeededSession session) =>
        (Assert.Single(await _database.ReadAsSuperuserAsync("select status from identity.authorizations where id = @id", ("id", session.Authorization))),
            Assert.Single(await _database.ReadAsSuperuserAsync("select status from identity.tokens where id = @id", ("id", session.Token))));

    /// <summary>Registers <paramref name="account"/>'s stronger factor.</summary>
    public Task RegisterFactorAsync(AccountId account) =>
        CommitAsync(services => services.GetRequiredService<IFactorStore>()
            .RegisterAsync(account, Clock.GetUtcNow(), new Actor(account.Value.ToString("D")), Token));

    /// <summary>Grants <paramref name="session"/> a proof of the factor for adding <paramref name="target"/>.</summary>
    public Task ProofAsync(AccountId account, Guid session, Contact target) =>
        CommitAsync(services => services.GetRequiredService<IFactorStore>()
            .AddProofAsync(FactorProof.Grant(account, session, FactorOperation.AddContact, target, Clock.GetUtcNow()), Token));

    /// <summary>Gives <paramref name="account"/> a profile, as founding or joining a company does.</summary>
    public Task ProfileAsync(AccountId account) =>
        IdentityDatabase.ExecuteAsync(_database.Superuser, RecoveryEffectTests.InsertProfile, ("id", Guid.CreateVersion7()), ("user", account.Value));

    /// <summary>Records a code for <paramref name="contact"/> now, as a code request does, and returns its digits.</summary>
    public async Task<string> SendCodeAsync(Contact contact)
    {
        var code = "";
        await CommitAsync(async services =>
        {
            var read = services.GetRequiredService<ContactReader>().Read(contact.Value).Value;
            var challenge = await services.GetRequiredService<ICodeChallengeRepository>().HoldAsync(read, Token);
            code = Assert.IsType<IssueCodeOutcome.Sent>(services.GetRequiredService<IssueCodeHandler>().Handle(challenge)).Code.Value;
        });
        return code;
    }

    /// <summary>Three requests through <paramref name="contact"/> stopped in a row, the last a day ago, its wait elapsed.</summary>
    public Task StoppedBeforeAsync(Contact contact) =>
        IdentityDatabase.ExecuteAsync(
            _database.Identity,
            """
            insert into identity.recovery_waits (id, normalized_value, stops, waits_until, last_ended_at)
            values (@id, @contact, 3, @until, @ended)
            """,
            ("id", Guid.CreateVersion7()), ("contact", contact.NormalizedValue),
            ("until", Clock.GetUtcNow().AddHours(-20)), ("ended", Clock.GetUtcNow().AddDays(-1)));

    /// <summary>The wait of <paramref name="contact"/>: its stops, its end and the last stop.</summary>
    public Task<List<string>> WaitAsync(Contact contact) =>
        _database.ReadAsSuperuserAsync(
            """
            select stops::text || '|' || coalesce(waits_until::text, '-') || '|' || coalesce(last_ended_at::text, '-')
            from identity.recovery_waits where normalized_value = @contact
            """,
            ("contact", contact.NormalizedValue));

    /// <summary>Each recovery of <paramref name="account"/>: its outcome, and whether it ended at the clock's now.</summary>
    public Task<List<string>> OutcomesAsync(AccountId account) =>
        _database.ReadAsSuperuserAsync(
            "select coalesce(outcome, 'pending') || '|' || coalesce(ended_at = @now, false)::text from identity.recoveries where account_id = @id",
            ("now", Clock.GetUtcNow()), ("id", account.Value));

    /// <summary>The notices recorded for <paramref name="account"/> other than its recoveries' requests, in order of value.</summary>
    public async Task<List<string>> ToldAsync(AccountId account) =>
        [.. (await _database.ReadAsSuperuserAsync(
            "select kind || '|' || recipient_normalized_value from identity.notices where account_id = @id and recovery_id is null",
            ("id", account.Value))).Order(StringComparer.Ordinal)];

    /// <summary>Every column of the account's row, its contacts', its factor's and its sessions'.</summary>
    public Task<List<string>> MeansOfAsync(AccountId account) => _database.ReadAsSuperuserAsync(Means, ("id", account.Value));

    /// <summary><see cref="MeansOfAsync"/>, and every column of its recoveries, their removals, its notices and their secrets.</summary>
    public Task<List<string>> RowsOfAsync(AccountId account) =>
        _database.ReadAsSuperuserAsync(
            Means + """

            union all select 'recovery' || to_jsonb(r)::text from identity.recoveries r where r.account_id = @id
            union all select 'removal' || to_jsonb(m)::text from identity.recovery_removals m join identity.recoveries r on r.id = m.recovery_id where r.account_id = @id
            union all select 'notice' || to_jsonb(n)::text from identity.notices n where n.account_id = @id
            union all select 'secret' || to_jsonb(s)::text from identity.notice_stop_secrets s join identity.notices n on n.id = s.notice_id where n.account_id = @id
            order by 1
            """,
            ("id", account.Value));

    /// <summary>Returns once <paramref name="count"/> sessions of the module's role wait on a lock of <paramref name="kind"/>.</summary>
    public async Task WaitingOnALockAsync(string kind, int count = 1)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Token);
        patience.CancelAfter(Patience);
        while ((await _database.ReadAsSuperuserAsync(
            """
            select pid::text from pg_stat_activity
            where usename = 'saasbtp_identity' and wait_event_type = 'Lock' and wait_event = @kind
            """,
            ("kind", kind))).Count < count)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
        }
    }

    public ValueTask DisposeAsync() => Notices.DisposeAsync();

    private const string Means = """
        select 'account' || to_jsonb(a)::text from identity.accounts a where a.id = @id
        union all select 'contact' || to_jsonb(c)::text from identity.contacts c where c.account_id = @id
        union all select 'factor' || to_jsonb(f)::text from identity.factors f where f.account_id = @id
        union all select 'authorization' || to_jsonb(z)::text from identity.authorizations z where z.subject = @id::uuid::text
        union all select 'token' || to_jsonb(t)::text from identity.tokens t where t.subject = @id::uuid::text
        """;

    private Task CommitAsync(Func<IServiceProvider, Task> operation) =>
        Notices.Module.InUnitOfWorkAsync(async services =>
        {
            await operation(services);
            await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(Token);
        });
}
