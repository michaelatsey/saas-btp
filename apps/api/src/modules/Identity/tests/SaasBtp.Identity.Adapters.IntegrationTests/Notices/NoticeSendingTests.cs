using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Adapters.IntegrationTests.Delivery;
using SaasBtp.Identity.Adapters.IntegrationTests.Limits;
using SaasBtp.Identity.Adapters.Notices;
using SaasBtp.Identity.Adapters.Persistence.Notices;
using SaasBtp.Identity.Adapters.Scheduling;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Testing;
using static SaasBtp.Identity.Adapters.IntegrationTests.Notices.NoticeBench;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Notices;

/// <summary>
/// The notices of a change (#275, BP002-R15, contract.md §2, §5 and §7, ADR-ARCH-055 decision 6,
/// ADR-ARCH-066): recorded in the change's unit of work, sent after it commits to every contact the account
/// held before it, the removed ones included, with section 7's text and footer, each acceptance kept with
/// the provider's identifier; retried by the scheduler, a non-recovery notice for 24 hours then alerted to
/// the operator, a recovery's until it ends. Against the migrated database, the providers on a
/// <see cref="ProviderStub"/>, on a test clock.
/// </summary>
[Collection(NoticesTables.Name)]
public sealed class NoticeSendingTests(IdentityDatabase database)
{
    private const string Retries = nameof(NoticeRetries);

    private const string Alerts = nameof(NoticeAlerts);

    private readonly Contact Phone = NewPhone();

    private readonly Contact OtherPhone = NewPhone();

    private readonly Contact France = NewFrancePhone();

    private readonly Contact Address = NewAddress();

    private static readonly DateTimeOffset Changed = At.AddMinutes(-1);

    /// <summary>
    /// A change removes one of the account's three contacts: the notice goes, after the commit, to the three
    /// contacts the account held before it, read from the store in the change's unit of work, the removed one
    /// included, with section 7's text and footer.
    /// </summary>
    [Fact]
    public async Task Issue275_ANoticeIsSentAfterItsCommitToEveryContactHeldBefore_TheRemovedOneIncluded()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone, Address, France);
        var notice = Message.ContactRemoved(France, Changed);

        await using (var recorded = await bench.RemoveContactAsync(account, France, notice))
        {
            Assert.Equal<string>(Sorted(Address.NormalizedValue, Phone.NormalizedValue), await bench.HeldAsync(account));
            Assert.Empty(bench.Stub.Requests);
            await recorded.SendAsync();
        }

        var sms = Renderer.Sms(notice).Text;
        var email = Renderer.Email(notice);
        Assert.Equal(
            new[] { (Phone.Value, sms), (France.Value, sms) }.OrderBy(pair => pair.Item1, StringComparer.Ordinal),
            bench.Stub.Sms.Select(message => (message.To!, message.Body!)).OrderBy(pair => pair.Item1, StringComparer.Ordinal));
        var sent = Assert.Single(bench.Stub.Emails);
        Assert.Equal([Address.Value], sent.To);
        Assert.Equal((email.Subject, email.Body), (sent.Subject!, sent.Text!));

        var notices = await bench.NoticesAsync();
        Assert.Equal(3, notices.Count);
        Assert.All(notices, row => Assert.Equal((account.Value, "contact_removed", "day", (DateTimeOffset?)At), (row.AccountId, row.Kind, row.RetryRule, row.SentAt)));
    }

    /// <summary>Each acceptance is kept with the provider's identifier, against its notice and so its account (Done when, item 7).</summary>
    [Fact]
    public async Task Issue275_EachSentNoticeKeepsTheProvidersIdentifier_ThroughBothSendPaths()
    {
        await using var bench = await StartAsync(database);
        var first = await bench.SeedAccountAsync(Phone, Address);
        var second = await bench.SeedAccountAsync(OtherPhone);
        await using (var recorded = await bench.RecordAsync(first, [Phone, Address], Message.FactorRegistered(Changed)))
            await recorded.SendAsync();
        await using (await bench.RecordAsync(second, [OtherPhone], Message.FactorRemoved(Changed)))
        {
        }

        bench.Clock.Advance(TimeSpan.FromMinutes(1));
        await RunJobAsync(bench.Module, Retries);

        var sends = await bench.SendsAsync();
        Assert.Equal(3, sends.Count);
        Assert.Equal(3, sends.Select(send => send.ProviderMessageId).Distinct().Count());
        Assert.Equal(
            bench.Accepted.Select(accepted => (accepted.Id, accepted.To)).Order(),
            sends.Select(send => (send.ProviderMessageId, send.RecipientValue)).Order());
        Assert.Equal(
            new[] { (first.Value, Phone.Value, "sms"), (first.Value, Address.Value, "email"), (second.Value, OtherPhone.Value, "sms") }.Order(),
            sends.Select(send => (send.AccountId, send.RecipientValue, send.Channel)).Order());
    }

    [Fact]
    public async Task Issue275_ARolledBackChangeSendsNoNotice()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone, France);

        await using (var recorded = await bench.RemoveContactAsync(account, France, Message.ContactRemoved(France, Changed), rollBack: true))
            await recorded.SendAsync();
        Assert.Equal<string>(Sorted(France.NormalizedValue, Phone.NormalizedValue), await bench.HeldAsync(account));
        bench.Clock.Advance(TimeSpan.FromMinutes(5));
        await RunJobAsync(bench.Module, Retries);

        Assert.Empty(await bench.NoticesAsync());
        Assert.Empty(bench.Stub.Requests);
    }

    /// <summary>ADR-ARCH-055 decisions 6 and 8 (notice half): above both ceilings, a notice is still sent, with no Turnstile token.</summary>
    [Fact]
    public async Task ADR_ARCH_055_ANoticeIsSentWithTheDaysCeilingsReached()
    {
        await using var bench = await StartAsync(database);
        await DailyCountsHarness.EmptyTableAsync(database);
        await DailyCountsHarness.InsertAsync(database, "sms", Today, 200, halfReachedAt: At, fullReachedAt: At, halfAlertedAt: At, fullAlertedAt: At);
        await DailyCountsHarness.InsertAsync(database, "email", Today, 1000, halfReachedAt: At, fullReachedAt: At, halfAlertedAt: At, fullAlertedAt: At);
        try
        {
            var account = await bench.SeedAccountAsync(Phone, Address);
            await using (var recorded = await bench.RecordAsync(account, [Phone, Address], Message.ContactChanged(Phone, Changed)))
                await recorded.SendAsync();

            Assert.Single(bench.Stub.Sms);
            Assert.Single(bench.Stub.Emails);
            Assert.All(bench.Stub.Requests, request => Assert.DoesNotContain("turnstile", request.Body, StringComparison.OrdinalIgnoreCase));
            Assert.Equal([200, 1000], (await DailyCountsHarness.TableAsync(database)).Select(row => row.Count).Order());
        }
        finally
        {
            await DailyCountsHarness.EmptyTableAsync(database);
        }
    }

    /// <summary>The retry job never takes a notice in the minute its change sends it; the change's own send does.</summary>
    [Fact]
    public async Task Issue275_TheRetryJobRunRightAfterTheCommitClaimsNothing()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone);

        await using var recorded = await bench.RecordAsync(account, [Phone], Message.FactorReplaced(Changed));
        bench.Clock.Advance(TimeSpan.FromSeconds(59));
        await RunJobAsync(bench.Module, Retries);
        Assert.Empty(bench.Stub.Requests);
        Assert.All(await bench.NoticesAsync(), row => Assert.Null(row.ClaimedUntil));

        await recorded.SendAsync();
        Assert.Single(bench.Stub.Sms);
    }

    /// <summary>A notice whose change never sent it, or whose send was cut after its claim, is sent by the scheduler.</summary>
    [Fact]
    public async Task Issue275_ANoticeTheChangeDidNotSendIsSentByTheScheduler()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone, Address);
        await using (await bench.RecordAsync(account, [Phone, Address, France], Message.ContactRemoved(France, Changed)))
        {
        }

        bench.Clock.Advance(TimeSpan.FromMinutes(1));
        await RunJobAsync(bench.Module, Retries);

        Assert.Equal(Sorted(Address.Value, France.Value, Phone.Value), Recipients(bench));
        Assert.All(await bench.NoticesAsync(), row => Assert.NotNull(row.SentAt));
        Assert.Equal(3, (await bench.SendsAsync()).Count);
    }

    [Fact]
    public async Task Issue275_ASendCancelledAfterItsClaimIsSentOnceTheClaimLapses()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone);
        using var cancel = new CancellationTokenSource();
        bench.Answer((n, _) =>
        {
            if (n != 1)
                return null;
            cancel.Cancel();
            return new StubAnswer(201, Delay: TimeSpan.FromSeconds(5));
        });

        await using (var recorded = await bench.RecordAsync(account, [Phone], Message.FactorRemoved(Changed)))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => recorded.SendAsync(cancel.Token));

        bench.Clock.Advance(TimeSpan.FromMinutes(14));
        await RunJobAsync(bench.Module, Retries);
        Assert.Single(bench.Stub.Requests);

        bench.Clock.Advance(TimeSpan.FromMinutes(2));
        await RunJobAsync(bench.Module, Retries);
        Assert.Equal(2, bench.Stub.Requests.Count);
        Assert.NotNull(Assert.Single(await bench.NoticesAsync()).SentAt);
        Assert.Single(await bench.SendsAsync());
    }

    /// <summary>
    /// The host's stop during a pass still records the sends already accepted, so that none of them is sent
    /// again once its claim lapses; the notice whose send it cut is sent after the lapse.
    /// </summary>
    [Fact]
    public async Task Issue275_TheHostsStopMidPassStillRecordsTheSendsAlreadyAccepted()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone);
        using var cancel = new CancellationTokenSource();
        bench.Answer((n, _) =>
        {
            if (n != 2)
                return null;
            cancel.Cancel();
            return new StubAnswer(201, Delay: TimeSpan.FromSeconds(5));
        });

        await using (var recorded = await bench.RecordAsync(account, [Phone, OtherPhone], Message.FactorRegistered(Changed)))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => recorded.SendAsync(cancel.Token));

        var accepted = Assert.Single(bench.Accepted);
        var send = Assert.Single(await bench.SendsAsync());
        Assert.Equal((accepted.Id, accepted.To), (send.ProviderMessageId, send.RecipientValue));
        Assert.Equal(1, Assert.Single(await bench.DayCountsAsync()).SmsCount);

        bench.Clock.Advance(TimeSpan.FromMinutes(16));
        await RunJobAsync(bench.Module, Retries);
        Assert.Equal(3, bench.Stub.Requests.Count);
        Assert.Equal(RecipientOf(bench.Stub.Requests[1]), RecipientOf(bench.Stub.Requests[2]));
        Assert.NotEqual(accepted.To, RecipientOf(bench.Stub.Requests[2]));
        Assert.All(await bench.NoticesAsync(), row => Assert.NotNull(row.SentAt));
    }

    /// <summary>
    /// A "not accepted in 24 hours" alert claimed with others is checked again just before its send: a
    /// notice whose late acceptance is recorded while an earlier alert of the run is being sent is no longer
    /// alerted (ADR-ARCH-066 decision 3; the maintainer's arbitration of #275's diff review).
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_066_AnAlertClaimedBeforeItsNoticesLateAcceptanceIsNotSent()
    {
        await using var bench = await StartAsync(database);
        var first = await bench.InsertGivenUpAsync(Guid.CreateVersion7(At.AddSeconds(-2)), At);
        var second = await bench.InsertGivenUpAsync(Guid.CreateVersion7(At.AddSeconds(-1)), At);
        using var gate = new ManualResetEventSlim();
        bench.Answer((n, _) =>
        {
            if (n == 1)
                gate.Wait(TimeSpan.FromSeconds(8));
            return null;
        });

        var run = RunJobAsync(bench.Module, Alerts);
        await bench.WaitForRequestsAsync(1);
        await bench.Module.InUnitOfWorkAsync(services => services.GetRequiredService<NoticeRetries>().RecordAsync(
            [new CallOutcome<ClaimedNotice, AcceptedSend>(
                new ClaimedNotice(second, ContactKind.Phone, "+2250700000000", "+2250700000000", MessageKind.FactorRegistered, new Dictionary<string, string>(), At),
                new AcceptedSend(new SentMessage("SM" + Guid.NewGuid().ToString("N")), At))],
            TestContext.Current.CancellationToken));
        gate.Set();
        await run;

        var alert = Assert.Single(bench.OperatorAlerts);
        Assert.Contains(first.ToString("D"), alert.Body, StringComparison.Ordinal);
        var rows = await bench.NoticesAsync();
        Assert.Equal(
            [(first, (DateTimeOffset?)null, true), (second, (DateTimeOffset?)At, false)],
            rows.Select(row => (row.Id, row.SentAt, row.AlertedAt is not null)));
    }

    /// <summary>A notice given up and then accepted late, before its alert was sent, is no longer alerted.</summary>
    [Fact]
    public async Task ADR_ARCH_066_ANoticeAcceptedLateBeforeItsAlertIsNotAlerted()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone);
        using var gate = new ManualResetEventSlim();
        bench.Answer((n, _) =>
        {
            if (n == 1)
                gate.Wait(TimeSpan.FromSeconds(8));
            return null;
        });

        await using var recorded = await bench.RecordAsync(account, [Phone], Message.FactorRemoved(Changed));
        var send = recorded.SendAsync();
        await bench.WaitForRequestsAsync(1);
        bench.Clock.Advance(TimeSpan.FromHours(24));
        await RunJobAsync(bench.Module, Retries);
        Assert.NotNull(Assert.Single(await bench.NoticesAsync()).GaveUpAt);

        gate.Set();
        await send;
        await RunJobAsync(bench.Module, Alerts);

        Assert.Empty(bench.OperatorAlerts);
        var row = Assert.Single(await bench.NoticesAsync());
        Assert.Equal((At.AddHours(24), (DateTimeOffset?)null), (row.SentAt!.Value, row.AlertedAt));
    }

    /// <summary>One send that throws holds back neither the sends after it nor the record of those before it.</summary>
    [Fact]
    public async Task Issue275_ASendThatThrowsDoesNotHoldBackTheOthersOfItsBatch()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone);
        await using (await bench.RecordAsync(account, [Phone], Message.FactorRegistered(Changed)))
        {
        }

        bench.Clock.Advance(TimeSpan.FromSeconds(1));
        await using (await bench.RecordAsync(account, [OtherPhone], Message.FactorRegistered(Changed)))
        {
        }

        bench.Clock.Advance(TimeSpan.FromSeconds(1));
        await using (await bench.RecordAsync(account, [France], Message.FactorRegistered(Changed)))
        {
        }

        // Stored data the contact reader never wrote: restoring it throws when the second notice is sent.
        var broken = (await bench.NoticesAsync())[1];
        await IdentityDatabase.ExecuteAsync(
            database.Identity, "update identity.notices set recipient_normalized_value = 'x' where id = @id", ("id", broken.Id));

        bench.Clock.Advance(TimeSpan.FromMinutes(1));
        await RunJobAsync(bench.Module, Retries);

        Assert.Equal(Sorted(France.Value, Phone.Value), Recipients(bench));
        var rows = await bench.NoticesAsync();
        Assert.NotNull(rows[0].SentAt);
        Assert.NotNull(rows[2].SentAt);
        Assert.Equal((0, (DateTimeOffset?)null, 1), (rows[0].Attempts, rows[1].SentAt, rows[1].Attempts));
        Assert.Null(rows[1].ClaimedUntil);
        Assert.Equal(2, (await bench.SendsAsync()).Count);
    }

    /// <summary>A notice reads no kind of failure: one Twilio answered 429, a refused send (#489), is retried as one answered 500.</summary>
    [Theory]
    [InlineData(500)]
    [InlineData(429)]
    public async Task Issue275_AFailedSendIsRetriedOnceItsNextAttemptIsReached_NotBefore(int status)
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone);
        bench.Answer((n, _) => n == 1 ? new StubAnswer(status) : null);

        await using (var recorded = await bench.RecordAsync(account, [Phone], Message.ContactAdded(Address, Changed)))
            await recorded.SendAsync();
        var failed = Assert.Single(await bench.NoticesAsync());
        Assert.Equal((1, At.AddMinutes(1), (DateTimeOffset?)null), (failed.Attempts, failed.NextAttemptAt, failed.SentAt));

        bench.Clock.Advance(TimeSpan.FromSeconds(30));
        await RunJobAsync(bench.Module, Retries);
        Assert.Single(bench.Stub.Requests);

        bench.Clock.Advance(TimeSpan.FromSeconds(30));
        await RunJobAsync(bench.Module, Retries);
        Assert.Equal(2, bench.Stub.Requests.Count);
        Assert.Equal(At.AddMinutes(1), Assert.Single(await bench.NoticesAsync()).SentAt);
    }

    /// <summary>
    /// ADR-ARCH-055 decision 6, ADR-ARCH-066: a non-recovery notice still failing 24 hours after it was
    /// recorded is no longer retried, and the operator is alerted once, by e-mail under its idempotency key,
    /// with the alert's fixed text; a failed alert is sent again under the same key and payload.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_066_ANoticeStillFailingAfter24HoursIsAlertedToTheOperator()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone);
        bench.FailEverySend();
        await using (var recorded = await bench.RecordAsync(account, [Phone], Message.ContactRemoved(France, Changed)))
            await recorded.SendAsync();
        var notice = Assert.Single(await bench.NoticesAsync());

        bench.Clock.Advance(TimeSpan.FromHours(24));
        await RunJobAsync(bench.Module, Retries);
        var given = Assert.Single(await bench.NoticesAsync());
        Assert.Equal(At.AddHours(24), given.GaveUpAt);
        var sends = bench.Stub.Requests.Count;

        await RunJobAsync(bench.Module, Alerts);
        bench.Answer((_, request) => request.Path == "/emails" ? null : new StubAnswer(500));
        await RunJobAsync(bench.Module, Alerts);
        await RunJobAsync(bench.Module, Retries);

        var alerts = bench.OperatorAlerts;
        Assert.Equal(2, alerts.Count);
        Assert.Equal(sends + 2, bench.Stub.Requests.Count);
        Assert.Equal(alerts[0].Header("Idempotency-Key"), alerts[1].Header("Idempotency-Key"));
        Assert.Equal(alerts[0].Body, alerts[1].Body);
        Assert.Equal($"notice-alert/{notice.Id:D}/{Digest(alerts[1].Body)}", alerts[1].Header("Idempotency-Key"));
        var email = bench.Stub.Emails.Last(email => email.To.SequenceEqual([DeliveryBench.Messages.OperatorEmail]));
        Assert.Equal("Avis non envoyé en 24 heures : Contact retiré", email.Subject);
        Assert.Equal(
            "L'avis « Contact retiré » par SMS d'un changement du 2026-12-05 à 09:29 UTC n'a pas été accepté "
            + "par le fournisseur en 24 heures : il n'est plus renvoyé.\n\n"
            + $"Identifiant de l'avis : {notice.Id:D}.",
            email.Text);
        Assert.DoesNotContain(Phone.Value[4..], email.Text!, StringComparison.Ordinal);
        Assert.DoesNotContain(account.Value.ToString("D"), email.Text!, StringComparison.Ordinal);
        Assert.Equal(At.AddHours(24), Assert.Single(await bench.NoticesAsync()).AlertedAt);
    }

    /// <summary>
    /// ADR-ARCH-066 decision 3, for a number whose country left the destination list (#470, #513): the notice of its removal
    /// is refused before any request at each try, given up 24 hours after it was recorded, and alerted to the operator once;
    /// the account's other contact is told.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_066_ANoticeToANumberOffTheListIsNeverSentGivenUpAfter24HoursAndAlerted()
    {
        await using var bench = await StartAsync(database, edit: settings => settings["Contacts:Destinations:1"] = null);
        var account = await bench.SeedAccountAsync(France, Address);
        await using (var recorded = await bench.RemoveContactAsync(account, France, Message.ContactRemoved(France, Changed)))
            await recorded.SendAsync();
        var refused = Assert.Single(await bench.NoticesAsync(), row => row.RecipientValue == France.Value);
        Assert.Equal((1, (DateTimeOffset?)null, (DateTimeOffset?)null), (refused.Attempts, refused.SentAt, refused.GaveUpAt));

        for (var hour = 1; hour < 24; hour++)
        {
            bench.Clock.Advance(TimeSpan.FromHours(1));
            await RunJobAsync(bench.Module, Retries);
        }

        var tried = Assert.Single(await bench.NoticesAsync(), row => row.RecipientValue == France.Value);
        Assert.True(tried.Attempts > 1, "The notice was not retried.");
        Assert.Null(tried.GaveUpAt);
        Assert.Equal(
            tried.Attempts,
            bench.Logs.Entries.Count(entry =>
                entry.Category.EndsWith(".MessageDelivery", StringComparison.Ordinal)
                && entry.AllText.Contains(DeliveryErrors.OffDestinationList.Code.ToString(), StringComparison.Ordinal)));

        bench.Clock.Advance(TimeSpan.FromHours(1));
        await RunJobAsync(bench.Module, Retries);
        await RunJobAsync(bench.Module, Alerts);
        await RunJobAsync(bench.Module, Retries);
        await RunJobAsync(bench.Module, Alerts);

        var givenUp = Assert.Single(await bench.NoticesAsync(), row => row.RecipientValue == France.Value);
        Assert.Equal(
            (tried.Attempts, (DateTimeOffset?)null, (DateTimeOffset?)At.AddHours(24), (DateTimeOffset?)At.AddHours(24)),
            (givenUp.Attempts, givenUp.SentAt, givenUp.GaveUpAt, givenUp.AlertedAt));
        Assert.Contains(givenUp.Id.ToString("D"), Assert.Single(bench.OperatorAlerts).Body, StringComparison.Ordinal);
        Assert.Equal([Address.Value], bench.NoticeRequests.Select(RecipientOf));
    }

    /// <summary>
    /// A send claimed before the 24-hour mark and accepted after it is kept with its identifier, and raises no
    /// alert: its claim still held when the retry job looked for notices to give up.
    /// </summary>
    [Fact]
    public async Task Issue275_ASendClaimedBefore24HoursAndAcceptedAfterIsKeptWithoutAlert()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone);
        using var gate = new ManualResetEventSlim();
        bench.Answer((n, _) =>
        {
            if (n == 1)
                gate.Wait(TimeSpan.FromSeconds(8));
            return null;
        });
        await using (await bench.RecordAsync(account, [Phone], Message.FactorRemoved(Changed)))
        {
        }

        bench.Clock.Advance(TimeSpan.FromHours(23) + TimeSpan.FromMinutes(55));
        var held = RunJobAsync(bench.Module, Retries);
        await bench.WaitForRequestsAsync(1);

        bench.Clock.Advance(TimeSpan.FromMinutes(6));
        await RunJobAsync(bench.Module, Retries);
        await RunJobAsync(bench.Module, Alerts);
        Assert.Null(Assert.Single(await bench.NoticesAsync()).GaveUpAt);

        gate.Set();
        await held;
        await RunJobAsync(bench.Module, Retries);
        await RunJobAsync(bench.Module, Alerts);

        var row = Assert.Single(await bench.NoticesAsync());
        Assert.Equal((At.AddHours(24).AddMinutes(1), (DateTimeOffset?)null, (DateTimeOffset?)null), (row.SentAt!.Value, row.GaveUpAt, row.AlertedAt));
        Assert.Equal(bench.Accepted.Single().Id, Assert.Single(await bench.SendsAsync()).ProviderMessageId);
        Assert.Empty(bench.OperatorAlerts);
    }

    /// <summary>
    /// A send held past its claim and the 24-hour mark is given up and alerted meanwhile; its late
    /// acceptance is still kept with its identifier, and counted once.
    /// </summary>
    [Fact]
    public async Task Issue275_ALateAcceptanceOnANoticeGivenUpIsKept()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone);
        using var gate = new ManualResetEventSlim();
        bench.Answer((n, request) =>
        {
            if (n == 1)
                gate.Wait(TimeSpan.FromSeconds(8));
            return null;
        });

        await using var recorded = await bench.RecordAsync(account, [Phone], Message.FactorRemoved(Changed));
        var send = recorded.SendAsync();
        await bench.WaitForRequestsAsync(1);

        bench.Clock.Advance(TimeSpan.FromHours(24));
        await RunJobAsync(bench.Module, Retries);
        await RunJobAsync(bench.Module, Alerts);
        var given = Assert.Single(await bench.NoticesAsync());
        Assert.Equal((At.AddHours(24), (DateTimeOffset?)At.AddHours(24)), (given.GaveUpAt!.Value, given.AlertedAt));

        gate.Set();
        await send;

        var row = Assert.Single(await bench.NoticesAsync());
        Assert.Equal(At.AddHours(24), row.SentAt);
        Assert.Equal(bench.Accepted.Single(accepted => accepted.To == Phone.Value).Id, Assert.Single(await bench.SendsAsync()).ProviderMessageId);
        Assert.Equal(1, Assert.Single(await bench.DayCountsAsync()).SmsCount);
    }

    /// <summary>
    /// Two sends of one notice that overlap, its change's held past its claim and the retry job's, both
    /// accepted: both identifiers are kept against the notice and both counted, once each.
    /// </summary>
    [Fact]
    public async Task Issue275_OverlappingSendsOfOneNoticeKeepBothIdentifiers()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone);
        using var gate = new ManualResetEventSlim();
        bench.Answer((n, _) =>
        {
            if (n == 1)
                gate.Wait(TimeSpan.FromSeconds(8));
            return null;
        });

        await using var recorded = await bench.RecordAsync(account, [Phone], Message.FactorReplaced(Changed));
        var first = recorded.SendAsync();
        await bench.WaitForRequestsAsync(1);

        bench.Clock.Advance(TimeSpan.FromMinutes(16));
        await RunJobAsync(bench.Module, Retries);
        Assert.Equal(2, bench.Stub.Requests.Count);
        gate.Set();
        await first;

        var sends = await bench.SendsAsync();
        Assert.Equal(bench.Accepted.Select(accepted => accepted.Id).Order(), sends.Select(send => send.ProviderMessageId).Order());
        Assert.Equal(2, sends.Count);
        var notice = Assert.Single(await bench.NoticesAsync());
        Assert.All(sends, send => Assert.Equal(notice.Id, send.NoticeId));
        Assert.Equal(At.AddMinutes(16), notice.SentAt);
        Assert.Equal(2, Assert.Single(await bench.DayCountsAsync()).SmsCount);

        // The same record replayed adds nothing.
        var accepted = sends[0];
        await bench.Module.InUnitOfWorkAsync(async services =>
        {
            var job = services.GetRequiredService<NoticeRetries>();
            var claims = await job.ClaimRecordedAsync([notice.Id], TestContext.Current.CancellationToken);
            Assert.Empty(claims);
            await job.RecordAsync(
                [new CallOutcome<ClaimedNotice, AcceptedSend>(
                    new ClaimedNotice(notice.Id, ContactKind.Phone, Phone.Value, Phone.NormalizedValue, MessageKind.FactorReplaced, new Dictionary<string, string>(), At),
                    new AcceptedSend(new SentMessage(accepted.ProviderMessageId), accepted.AcceptedAt))],
                TestContext.Current.CancellationToken);
        });
        Assert.Equal(2, (await bench.SendsAsync()).Count);
        Assert.Equal(2, Assert.Single(await bench.DayCountsAsync()).SmsCount);
    }

    /// <summary>A delayed send starts no provider call for a notice past its 24 hours, nor for one whose recovery has ended.</summary>
    [Fact]
    public async Task Issue275_ADelayedSendCallsNoProviderForANoticeNoLongerDue()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone);
        var recovery = new RecoveryId(Guid.CreateVersion7());

        await using var late = await bench.RecordAsync(account, [Phone], Message.FactorRegistered(Changed));
        await using var ended = await bench.RecordAsync(
            account, [France], Message.RecoveryRequestedCancelOnly(Changed, Changed.AddDays(7), Removals.Of([France], false), null), recovery);
        await bench.EndRecoveryAsync(recovery);
        await ended.SendAsync();
        Assert.Empty(bench.Stub.Requests);

        bench.Clock.Advance(TimeSpan.FromHours(24));
        await late.SendAsync();
        Assert.Empty(bench.Stub.Requests);
    }

    /// <summary>
    /// Each claim of a batch is checked again before its call: while the first call is held, one later
    /// notice's recovery ends and another's 24 hours pass; neither reaches the delivery port, and an eligible
    /// notice of the batch still sends.
    /// </summary>
    [Fact]
    public async Task Issue275_EachClaimOfABatchIsCheckedAgainBeforeItsCall()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone);
        var recovery = new RecoveryId(Guid.CreateVersion7());
        using var gate = new ManualResetEventSlim();
        bench.Answer((n, _) =>
        {
            if (n == 1)
                gate.Wait(TimeSpan.FromSeconds(8));
            return null;
        });

        await using (await bench.RecordAsync(account, [Phone], Message.FactorRegistered(Changed)))
        {
        }

        bench.Clock.Advance(TimeSpan.FromSeconds(1));
        await using (await bench.RecordAsync(
            account, [France], Message.RecoveryRequestedCancelOnly(Changed, Changed.AddDays(7), Removals.Of([France], false), null), recovery))
        {
        }

        bench.Clock.Advance(TimeSpan.FromSeconds(1));
        await using (await bench.RecordAsync(account, [Address], Message.FactorReplaced(Changed)))
        {
        }

        bench.Clock.Advance(TimeSpan.FromHours(2));
        await using (await bench.RecordAsync(account, [OtherPhone], Message.FactorRemoved(Changed)))
        {
        }

        bench.Clock.Advance(TimeSpan.FromHours(21) + TimeSpan.FromMinutes(58));
        var batch = RunJobAsync(bench.Module, Retries);
        await bench.WaitForRequestsAsync(1);
        await bench.EndRecoveryAsync(recovery);
        bench.Clock.Advance(TimeSpan.FromMinutes(2));
        gate.Set();
        await batch;

        Assert.Equal(Sorted(OtherPhone.Value, Phone.Value), Recipients(bench));
        var rows = await bench.NoticesAsync();
        Assert.Equal([true, false, false, true], rows.Select(row => row.SentAt is not null));
    }

    /// <summary>
    /// ADR-ARCH-055 decision 6: a notice sent while its recovery is pending is retried past 24 hours and never
    /// alerted, until its recovery ends.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_055_ARecoverysNoticeIsRetriedUntilTheRecoveryEnds_NeverAlerted()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone, France);
        var recovery = new RecoveryId(Guid.CreateVersion7());
        bench.FailEverySend();

        await using (var recorded = await bench.RecordAsync(
            account, [Phone], Message.RecoveryRequestedCancelOnly(Changed, Changed.AddDays(7), Removals.Of([France], false), null), recovery))
            await recorded.SendAsync();

        bench.Clock.Advance(TimeSpan.FromHours(25));
        var before = bench.Stub.Requests.Count;
        await RunJobAsync(bench.Module, Retries);
        await RunJobAsync(bench.Module, Alerts);
        Assert.Equal(before + 1, bench.Stub.Requests.Count);
        var row = Assert.Single(await bench.NoticesAsync());
        Assert.Equal(("recovery", (DateTimeOffset?)null), (row.RetryRule, row.GaveUpAt));
        Assert.Empty(bench.OperatorAlerts);

        await bench.EndRecoveryAsync(recovery);
        bench.Clock.Advance(TimeSpan.FromHours(2));
        await RunJobAsync(bench.Module, Retries);
        Assert.Equal(before + 1, bench.Stub.Requests.Count);
    }

    /// <summary>A recovery is given exactly for a requested recovery's notice; a notice is given to at least one contact.</summary>
    [Fact]
    public async Task Issue275_TheRecordRefusesWhatItDoesNotKeep()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone);
        var recovery = new RecoveryId(Guid.CreateVersion7());
        var requested = Message.RecoveryRequestedCancelOnly(Changed, Changed.AddDays(7), Removals.Of([France], false), null);

        await Assert.ThrowsAsync<ArgumentException>(() => bench.RecordAsync(account, [], Message.FactorRegistered(Changed)));
        await Assert.ThrowsAsync<ArgumentException>(() => bench.RecordAsync(account, [Phone], Message.FactorRegistered(Changed), recovery));
        await Assert.ThrowsAsync<ArgumentException>(() => bench.RecordAsync(account, [Phone], requested));
        await Assert.ThrowsAsync<ArgumentException>(() => bench.RecordAsync(account, [Phone], Message.StopCode(DeliveryBench.Code)));
        Assert.Empty(await bench.NoticesAsync());
    }

    private static string[] Sorted(params string[] values) => [.. values.Order(StringComparer.Ordinal)];

    private static string[] Recipients(NoticeBench bench) => [.. bench.Stub.Requests.Select(RecipientOf).Order(StringComparer.Ordinal)];

    private static string Digest(string body) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
}
