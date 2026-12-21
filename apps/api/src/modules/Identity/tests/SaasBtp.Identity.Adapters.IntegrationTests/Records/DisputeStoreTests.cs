using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using SaasBtp.Identity.Adapters.IntegrationTests.Scheduling;
using SaasBtp.Identity.Adapters.Persistence.Notices;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.OperatorConsole.Disputes;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Records;

/// <summary>
/// The dispute's match (ADR-ARCH-081; #288, Done when 4): a dispute names its notice by the contact that received it, its
/// subject and the <c>{date}</c> it shows; the latest of several matches is disputed; with none, nothing is recorded. The
/// subject « Récupération demandée » finds either kind of a requested recovery's notice, without the operator naming one.
/// </summary>
public sealed class DisputeStoreTests(IdentityDatabase database)
{
    private static readonly DateTimeOffset At = new(2026, 12, 21, 9, 30, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ADR_ARCH_081_ADisputeIsRecordedAgainstTheNoticeOfThatContactSubjectAndDate()
    {
        var e1 = NewEmail();
        var notice = await InsertNoticeAsync(e1, MessageKind.ContactAdded, At);
        await InsertNoticeAsync(e1, MessageKind.ContactRemoved, At);
        await InsertNoticeAsync(NewEmail(), MessageKind.ContactAdded, At);

        var dispute = await RecordAsync(e1, "Contact ajouté", At);

        Assert.NotNull(dispute);
        Assert.Equal([notice.ToString("D")], await NoticeOfAsync(dispute.Value));
    }

    /// <summary>
    /// The read of a recorded dispute, in a unit of work of its own: the disputed notice, and the notices of its account
    /// alone, each recipient masked; an unknown dispute reads as none.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_050_Decision2_TheReadShowsTheDisputedAccountsNoticesMaskedAndNoOther()
    {
        var e1 = NewEmail();
        await InsertNoticeAsync(e1, MessageKind.ContactAdded, At);
        await InsertNoticeAsync(NewEmail(), MessageKind.ContactAdded, At);
        var dispute = await RecordAsync(e1, "Contact ajouté", At);

        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At.AddDays(1)));
        await using var scope = module.Scope();
        var store = scope.ServiceProvider.GetRequiredService<IDisputeStore>();
        var view = await store.ReadAsync(dispute!.Value, Token);

        Assert.NotNull(view);
        Assert.Equal((MessageKind.ContactAdded, Message.DateOf(At), DisputePath.RemoveContact), (view.Kind, view.Date, view.Path));
        var notice = Assert.Single(view.Notices);
        Assert.Equal("a***@example.ci", notice.Recipient.Value);
        Assert.Null(await store.ReadAsync(Guid.CreateVersion7(), Token));
    }

    /// <summary>
    /// A dispute whose notice is erased while its insert waits on that notice's row fails on the foreign key, and the store
    /// answers it as no notice matching: nothing is recorded (ADR-ARCH-081 decision 8).
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_081_ADisputeLosingTheRaceWithItsNoticesErasureRecordsNothing()
    {
        var e1 = NewEmail();
        var notice = await InsertNoticeAsync(e1, MessageKind.ContactAdded, At);
        await using var eraser = new NpgsqlConnection(database.Superuser);
        await eraser.OpenAsync(Token);
        await using var erasing = await eraser.BeginTransactionAsync(Token);
        await using (var hold = new NpgsqlCommand("select id from identity.notices where id = @id for update", eraser, erasing))
        {
            hold.Parameters.AddWithValue("id", notice);
            await hold.ExecuteScalarAsync(Token);
        }

        var recording = RecordAsync(e1, "Contact ajouté", At);
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            while ((await database.ReadAsSuperuserAsync(
                       """
                       select count(*)::text from pg_stat_activity
                       where wait_event_type = 'Lock' and query like '%insert into identity.dispute_records%'
                       """)).Single() == "0")
                await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
        }

        await using (var erase = new NpgsqlCommand("delete from identity.notices where id = @id", eraser, erasing))
        {
            erase.Parameters.AddWithValue("id", notice);
            await erase.ExecuteNonQueryAsync(Token);
        }

        await erasing.CommitAsync(Token);

        Assert.Null(await recording.WaitAsync(TimeSpan.FromSeconds(30), Token));
        Assert.Empty(await database.ReadAsSuperuserAsync("select id::text from identity.dispute_records where notice_id = @id", ("id", notice)));
    }

    [Fact]
    public async Task ADR_ARCH_081_TheLatestOfSeveralMatchingNoticesIsDisputed()
    {
        var e1 = NewEmail();
        await InsertNoticeAsync(e1, MessageKind.ContactAdded, At, eventAt: At);
        var latest = await InsertNoticeAsync(e1, MessageKind.ContactAdded, At, eventAt: At.AddSeconds(20));

        var dispute = await RecordAsync(e1, "Contact ajouté", At);

        Assert.Equal([latest.ToString("D")], await NoticeOfAsync(dispute!.Value));
    }

    [Theory]
    [InlineData("another contact")]
    [InlineData("another subject")]
    [InlineData("another minute")]
    public async Task ADR_ARCH_081_WithNoMatchingNoticeNothingIsRecorded(string differs)
    {
        var e1 = NewEmail();
        var notice = await InsertNoticeAsync(e1, MessageKind.ContactAdded, At);

        var dispute = await RecordAsync(
            differs == "another contact" ? NewEmail() : e1,
            differs == "another subject" ? "Contact retiré" : "Contact ajouté",
            differs == "another minute" ? At.AddMinutes(1) : At);

        Assert.Null(dispute);
        Assert.Empty(await database.ReadAsSuperuserAsync(
            "select id::text from identity.dispute_records where notice_id = @notice", ("notice", notice)));
    }

    [Theory]
    [InlineData(MessageKind.RecoveryRequestedWithStopLink)]
    [InlineData(MessageKind.RecoveryRequestedCancelOnly)]
    public async Task ADR_ARCH_081_EitherKindOfARequestedRecoverysNoticeIsDisputedByItsOneSubject(MessageKind kind)
    {
        var e1 = NewEmail();
        var notice = await InsertNoticeAsync(e1, kind, At, recovery: true);

        var dispute = await RecordAsync(e1, "Récupération demandée", At);

        Assert.Equal([notice.ToString("D")], await NoticeOfAsync(dispute!.Value));
    }

    private static string NewEmail() => $"awa.{Guid.NewGuid():N}@example.ci";

    private async Task<Guid?> RecordAsync(string contact, string subject, DateTimeOffset date)
    {
        await using var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(At.AddDays(1)));
        await using var scope = module.Scope();
        var services = scope.ServiceProvider;
        var entry = new DisputeEntry(
            services.GetRequiredService<ContactReader>().ReadHeld(contact).Value,
            DisputeSubjects.KindsOf(subject)!,
            Message.DateOf(date),
            "Je ne reconnais pas cet avis.",
            DisputePath.RemoveContact);
        return await services.GetRequiredService<IDisputeStore>().RecordAsync(entry, Guid.CreateVersion7(), At.AddDays(1), Token);
    }

    private Task<List<string>> NoticeOfAsync(Guid dispute) =>
        database.ReadAsSuperuserAsync("select notice_id::text from identity.dispute_records where id = @id", ("id", dispute));

    private async Task<Guid> InsertNoticeAsync(string email, MessageKind kind, DateTimeOffset shown, DateTimeOffset? eventAt = null, bool recovery = false)
    {
        var id = Guid.CreateVersion7();
        string normalized;
        await using (var module = SchedulerHarness.Module(database.Identity, new FakeTimeProvider(shown)))
        await using (var scope = module.Scope())
            normalized = scope.ServiceProvider.GetRequiredService<ContactReader>().ReadHeld(email).Value.NormalizedValue;

        await IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.notices
              (id, account_id, recipient_kind, recipient_value, recipient_normalized_value, kind, content, event_at,
               retry_rule, recovery_id, recorded_at, attempts, next_attempt_at)
            values (@id, @account, 'email', @email, @normalized, @kind, jsonb_build_object('date', @date::text), @event,
                    @rule, @recovery, @event, 0, @event)
            """,
            ("id", id),
            ("account", Guid.CreateVersion7()),
            ("email", email),
            ("normalized", normalized),
            ("kind", NoticeKindConverter.ToToken(kind)),
            ("date", Message.DateOf(shown)),
            ("event", eventAt ?? shown),
            ("rule", recovery ? "recovery" : "day"),
            ("recovery", recovery ? Guid.CreateVersion7() : null));
        return id;
    }
}
