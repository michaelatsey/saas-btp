using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Adapters.IntegrationTests.Delivery;
using SaasBtp.Identity.Adapters.Notices;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Testing;
using static SaasBtp.Identity.Adapters.IntegrationTests.Notices.NoticeBench;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Notices;

/// <summary>
/// The daily volume alert of ADR-ARCH-055 decision 6, as ADR-ARCH-066 sets it (#275): the SMS sends of
/// notices a provider accepts are counted per UTC day; above 200, the operator is alerted once for the day,
/// by e-mail under its idempotency key, and sending goes on.
/// </summary>
[Collection(NoticesTables.Name)]
public sealed class NoticeVolumeAlertTests(IdentityDatabase database)
{
    private const string Alerts = nameof(NoticeAlerts);

    private readonly Contact Phone = NewPhone();

    private readonly Contact OtherPhone = NewPhone();

    private readonly Contact Address = NewAddress();

    [Fact]
    public async Task ADR_ARCH_066_AboveTheDaysThresholdTheOperatorIsAlertedOnceAndSendingGoesOn()
    {
        await using var bench = await StartAsync(database);
        await bench.InsertDayCountAsync(Today, 199);
        var account = await bench.SeedAccountAsync(Phone, Address);

        await using (var recorded = await bench.RecordAsync(account, [Phone, Address], Message.FactorRegistered(At.AddMinutes(-1))))
            await recorded.SendAsync();
        var at200 = Assert.Single(await bench.DayCountsAsync());
        Assert.Equal((200, (DateTimeOffset?)null), (at200.SmsCount, at200.ReachedAt));
        await RunJobAsync(bench.Module, Alerts);
        Assert.Empty(bench.OperatorAlerts);

        bench.Clock.Advance(TimeSpan.FromMinutes(1));
        await using (var recorded = await bench.RecordAsync(account, [Phone], Message.FactorReplaced(At)))
            await recorded.SendAsync();
        var above = Assert.Single(await bench.DayCountsAsync());
        Assert.Equal((201, (DateTimeOffset?)At.AddMinutes(1)), (above.SmsCount, above.ReachedAt));

        await RunJobAsync(bench.Module, Alerts);
        await RunJobAsync(bench.Module, Alerts);
        var alert = Assert.Single(bench.OperatorAlerts);
        Assert.Equal($"notice-volume-alert/2026-12-05/{Digest(alert.Body)}", alert.Header("Idempotency-Key"));
        var email = bench.Stub.Emails.Single(sent => sent.To.SequenceEqual([DeliveryBench.Messages.OperatorEmail]));
        Assert.Equal("Avis : plus de 200 SMS le 2026-12-05", email.Subject);
        Assert.Equal(
            "Les avis ont dépassé 200 SMS acceptés le 2026-12-05 (UTC). Leur envoi continue : aucun avis n'est "
            + "arrêté ni retardé par ce seuil.",
            email.Text);
        Assert.Equal(At.AddMinutes(1), Assert.Single(await bench.DayCountsAsync()).AlertedAt);

        bench.Clock.Advance(TimeSpan.FromMinutes(1));
        await using (var recorded = await bench.RecordAsync(account, [Phone], Message.FactorRemoved(At)))
            await recorded.SendAsync();
        await RunJobAsync(bench.Module, Alerts);
        Assert.Equal(202, Assert.Single(await bench.DayCountsAsync()).SmsCount);
        Assert.Single(bench.OperatorAlerts);
        Assert.Equal(4, bench.NoticeRequests.Count);
    }

    /// <summary>
    /// Two SMS sends of one scheduler pass, accepted on both sides of midnight UTC, each count on the day
    /// it was accepted, and the threshold is marked on the day that went above it only.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_066_EachAcceptanceCountsOnItsOwnUtcDay_WithinOnePass()
    {
        var evening = new DateTimeOffset(2026, 12, 5, 23, 58, 0, TimeSpan.Zero);
        await using var bench = await StartAsync(database, at: evening);
        await bench.InsertDayCountAsync(Today, 200);
        var account = await bench.SeedAccountAsync(Phone);
        await using (await bench.RecordAsync(account, [Phone], Message.FactorRegistered(evening)))
        {
        }

        bench.Clock.Advance(TimeSpan.FromSeconds(1));
        await using (await bench.RecordAsync(account, [OtherPhone], Message.FactorRegistered(evening)))
        {
        }

        bench.Clock.Advance(TimeSpan.FromMinutes(1));
        bench.Answer((n, _) =>
        {
            if (n == 2)
                bench.Clock.Advance(TimeSpan.FromMinutes(2));
            return null;
        });
        await RunJobAsync(bench.Module, nameof(NoticeRetries));

        Assert.Equal(2, bench.NoticeRequests.Count);
        var days = await bench.DayCountsAsync();
        Assert.Equal([(Today, 201), (Today.AddDays(1), 1)], days.Select(row => (row.Day, row.SmsCount)));
        Assert.NotNull(days[0].ReachedAt);
        Assert.Null(days[1].ReachedAt);
        var sends = await bench.SendsAsync();
        Assert.Equal(
            [Today, Today.AddDays(1)],
            sends.Select(send => DateOnly.FromDateTime(send.AcceptedAt.UtcDateTime)));
    }

    [Fact]
    public async Task ADR_ARCH_066_AFailedVolumeAlertIsSentAgainUnderTheSameKey()
    {
        await using var bench = await StartAsync(database);
        await bench.InsertDayCountAsync(Today, 201, reachedAt: At);
        bench.FailEverySend();

        await RunJobAsync(bench.Module, Alerts);
        bench.Answer((_, _) => null);
        await RunJobAsync(bench.Module, Alerts);

        var alerts = bench.OperatorAlerts;
        Assert.Equal(2, alerts.Count);
        Assert.Equal((alerts[0].Header("Idempotency-Key"), alerts[0].Body), (alerts[1].Header("Idempotency-Key"), alerts[1].Body));
        Assert.Equal(At, Assert.Single(await bench.DayCountsAsync()).AlertedAt);
    }

    /// <summary>
    /// The alert names the threshold its day's row recorded when the count went above it, so that a later
    /// change of the constant changes neither the text nor the key of an alert already due.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_066_TheVolumeAlertNamesTheThresholdItsDayRecorded()
    {
        await using var bench = await StartAsync(database);
        await bench.InsertDayCountAsync(Today, 151, reachedAt: At, threshold: 150);

        await RunJobAsync(bench.Module, Alerts);

        var email = bench.Stub.Emails.Single();
        Assert.Equal("Avis : plus de 150 SMS le 2026-12-05", email.Subject);
        Assert.StartsWith("Les avis ont dépassé 150 SMS acceptés le 2026-12-05 (UTC).", email.Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// A failing alert holds back no other: with more alerts due than one run claims, all failing, the next
    /// run sends the alert never tried first, before those that failed (the maintainer's arbitration of
    /// #275's diff review, X2).
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_066_FailingAlertsHoldBackNoOther()
    {
        await using var bench = await StartAsync(database);
        var ids = new List<Guid>();
        for (var i = 0; i < 51; i++)
            ids.Add(await bench.InsertGivenUpAsync(Guid.CreateVersion7(At.AddSeconds(-60 + i)), At));
        bench.FailEverySend();

        await RunJobAsync(bench.Module, Alerts);
        Assert.Equal(50, bench.OperatorAlerts.Count);
        Assert.DoesNotContain(bench.OperatorAlerts, alert => alert.Body.Contains(ids[50].ToString("D"), StringComparison.Ordinal));

        await RunJobAsync(bench.Module, Alerts);
        Assert.Contains(ids[50].ToString("D"), bench.OperatorAlerts[50].Body, StringComparison.Ordinal);
    }

    /// <summary>With Resend unset (outside Production), nothing is sent: each run warns, naming the setting, and the alert stays due.</summary>
    [Fact]
    public async Task WithResendUnsetEachRunWarnsAndTheAlertStaysDue()
    {
        await using var bench = await StartAsync(database, edit: settings =>
        {
            settings["Delivery:Resend:ApiKey"] = null;
            settings["Delivery:Resend:From"] = null;
        });
        await bench.InsertDayCountAsync(Today, 201, reachedAt: At);

        await RunJobAsync(bench.Module, Alerts);
        await RunJobAsync(bench.Module, Alerts);

        Assert.Empty(bench.Stub.Requests);
        Assert.Null(Assert.Single(await bench.DayCountsAsync()).AlertedAt);
        Assert.Equal(2, Warnings(bench).Count(entry => entry.Message.Contains("Delivery:Resend", StringComparison.Ordinal)));
    }

    /// <summary>With the operator's address unset (outside Production), nothing is sent: each run warns, naming the setting.</summary>
    [Fact]
    public async Task WithTheOperatorAddressUnsetEachRunWarnsAndTheAlertStaysDue()
    {
        await using var bench = await StartAsync(database, edit: settings =>
        {
            foreach (var key in DeliveryBench.Groups["Messages"])
                settings[key] = null;
        });
        await bench.InsertDayCountAsync(Today, 201, reachedAt: At);

        await RunJobAsync(bench.Module, Alerts);
        await RunJobAsync(bench.Module, Alerts);

        Assert.Empty(bench.Stub.Requests);
        Assert.Null(Assert.Single(await bench.DayCountsAsync()).AlertedAt);
        Assert.Equal(2, Warnings(bench).Count(entry => entry.Message.Contains("Messages:OperatorEmail", StringComparison.Ordinal)));
    }

    private static IEnumerable<LogEntry> Warnings(NoticeBench bench) => bench.Logs.Entries.Where(entry => entry.Level == LogLevel.Warning);

    private static string Digest(string body) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
}
