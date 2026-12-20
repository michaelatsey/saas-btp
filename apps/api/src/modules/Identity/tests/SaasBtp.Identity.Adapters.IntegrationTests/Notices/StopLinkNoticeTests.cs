using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MicroKit.Result;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SaasBtp.Identity.Adapters.Delivery;
using SaasBtp.Identity.Adapters.IntegrationTests.Delivery;
using SaasBtp.Identity.Adapters.Notices;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Testing;
using static SaasBtp.Identity.Adapters.IntegrationTests.Notices.NoticeBench;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Notices;

/// <summary>
/// The notice of a requested recovery with its stop link (#281, ADR-ARCH-077): each send draws a secret of its own,
/// keeps its SHA-256 only and puts the link in the message alone; it is retried until its recovery ends, and no log
/// holds a secret (ADR-ARCH-057 decision 10). Against the migrated database, the providers on a stub.
/// </summary>
[Collection(NoticesTables.Name)]
public sealed partial class StopLinkNoticeTests(IdentityDatabase database)
{
    private static readonly DateTimeOffset Requested = At.AddMinutes(-1);

    private readonly Contact Phone = NewPhone();

    private readonly Contact Address = NewAddress();

    private readonly RecoveryId Recovery = new(Guid.CreateVersion7());

    private NoticeContent Notice => NoticeContent.RecoveryRequestedWithStopLink(
        Requested, Requested.AddDays(7), Removals.Of([Phone], factorRemoved: false), null);

    /// <summary>
    /// Sent after the commit to each contact with a link of its own, whose secret's hash is the only trace; the text is
    /// section 7's. The unit of work that records the notice draws nothing.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_077_EachContactIsSentALinkOfItsOwnWhoseHashAloneIsKept()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone, Address);

        await using (var recorded = await bench.RecordAsync(account, [Phone, Address], Notice, Recovery))
        {
            Assert.Empty(await HashesAsync());
            await recorded.SendAsync();
        }

        var sms = Assert.Single(bench.Stub.Sms).Body!;
        var email = Assert.Single(bench.Stub.Emails).Text!;
        Assert.Equal(Renderer.Sms(Notice.ToMessage(LinkIn(sms))).Text, sms);
        Assert.Equal(Renderer.Email(Notice.ToMessage(LinkIn(email))).Body, email);
        Assert.NotEqual(SecretIn(sms), SecretIn(email));
        Assert.Equal(Hashes(SecretIn(sms), SecretIn(email)), await HashesAsync());
        Assert.All(await bench.NoticesAsync(), row => Assert.Equal(("recovery_requested_stop_link", "recovery", (DateTimeOffset?)At), (row.Kind, row.RetryRule, row.SentAt)));
        Assert.Equal(1, Assert.Single(await bench.DayCountsAsync()).SmsCount);
    }

    /// <summary>
    /// Still retried after 24 hours, never given up nor alerted; a new secret at each send, every earlier hash kept;
    /// no longer claimed, and no secret drawn, once its recovery has ended. The assisted recovery's notice is (#286).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADR_ARCH_055_Decision6_TheStopLinkNoticeIsRetriedWithANewSecretUntilItsRecoveryEnds(bool assisted)
    {
        var notice = assisted ? NoticeContent.AssistedRecoveryRequested(Requested, Requested.AddDays(7)) : Notice;
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone);
        bench.FailEverySend();

        await Assert.ThrowsAsync<ArgumentException>(() => bench.RecordAsync(account, [Phone], notice, null));
        await using (var recorded = await bench.RecordAsync(account, [Phone], notice, Recovery))
            await recorded.SendAsync();
        var first = SecretIn(Assert.Single(bench.Stub.Sms).Body!);
        Assert.Equal(Hashes(first), await HashesAsync());

        bench.Clock.Advance(TimeSpan.FromHours(25));
        await RunJobAsync(bench.Module, nameof(NoticeRetries));
        await RunJobAsync(bench.Module, nameof(NoticeAlerts));

        Assert.Equal(2, bench.Stub.Sms.Count);
        var second = SecretIn(bench.Stub.Sms[1].Body!);
        Assert.NotEqual(first, second);
        Assert.Equal(Hashes(first, second), await HashesAsync());
        var row = Assert.Single(await bench.NoticesAsync());
        Assert.Equal((assisted ? "assisted_recovery_requested" : "recovery_requested_stop_link", "recovery"), (row.Kind, row.RetryRule));
        Assert.Equal((2, (DateTimeOffset?)null, (DateTimeOffset?)null, (DateTimeOffset?)null), (row.Attempts, row.SentAt, row.GaveUpAt, row.AlertedAt));
        Assert.Empty(bench.OperatorAlerts);

        await bench.EndRecoveryAsync(Recovery);
        bench.Clock.Advance(TimeSpan.FromHours(2));
        await RunJobAsync(bench.Module, nameof(NoticeRetries));

        Assert.Equal(2, bench.Stub.Sms.Count);
        Assert.Equal(Hashes(first, second), await HashesAsync());
    }

    /// <summary>
    /// ADR-ARCH-057 decision 10: a send refused by its provider, then one whose delivery throws an exception that holds
    /// the link, then one accepted. No captured log, at any level, holds a secret the delivery was given; the store
    /// holds their SHA-256 only, and the notice's content no link.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_057_Decision10_NoLogAndNoRowHoldsASecret_WhateverTheSendDoes()
    {
        var sent = new ConcurrentQueue<string>();
        await using var bench = await StartAsync(database, configure: services =>
        {
            services.RemoveAll<IMessageDelivery>();
            services.AddTransient<IMessageDelivery>(provider =>
                new ThrowingSecondSend(ActivatorUtilities.CreateInstance<MessageDelivery>(provider), sent));
        });
        bench.Answer((n, _) => n == 1 ? new StubAnswer(500) : null);
        var account = await bench.SeedAccountAsync(Phone);

        await using (var recorded = await bench.RecordAsync(account, [Phone], Notice, Recovery))
            await recorded.SendAsync();
        for (var retry = 0; retry < 2; retry++)
        {
            bench.Clock.Advance(TimeSpan.FromHours(1));
            await RunJobAsync(bench.Module, nameof(NoticeRetries));
        }

        Assert.NotNull(Assert.Single(await bench.NoticesAsync()).SentAt);
        string[] secrets = [.. sent.Select(SecretIn)];
        Assert.Equal(3, secrets.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal([secrets[0], secrets[2]], bench.Stub.Sms.Select(message => SecretIn(message.Body!)));

        // Both failures are logged, so the absence below is of logs that were written.
        Assert.Single(bench.Logs.Entries, entry => entry.EventId == 21 && entry.Category == typeof(NoticeRetries).FullName);
        Assert.Single(bench.Logs.Entries, entry => entry.EventId == 22 && entry.Category == typeof(NoticeRetries).FullName);
        Assert.All(secrets, secret => Assert.DoesNotContain(bench.Logs.Entries, entry => entry.AllText.Contains(secret, StringComparison.Ordinal)));

        Assert.Equal(Hashes(secrets), await HashesAsync());
        string[] rows =
        [
            .. await database.ReadAsSuperuserAsync("select n::text from identity.notices n"),
            .. await database.ReadAsSuperuserAsync("select s::text from identity.notice_stop_secrets s"),
        ];
        Assert.DoesNotContain(rows, row => row.Contains("/stop", StringComparison.Ordinal) || secrets.Any(secret => row.Contains(secret, StringComparison.Ordinal)));
    }

    /// <summary>
    /// A host without the <c>Messages</c> settings, and so with no origin to make the link from (an origin with no room for
    /// the secret is refused at start, ADR-ARCH-080): the send fails before any provider, is counted and retried, and its
    /// log holds no secret.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_077_ALinkThatCannotBeBuiltIsAFailedSendLoggedWithoutItsSecret()
    {
        await using var bench = await StartAsync(
            database,
            edit: settings =>
            {
                foreach (var setting in settings.Keys.Where(key => key.StartsWith("Messages:", StringComparison.Ordinal)).ToList())
                    settings.Remove(setting);
            });
        var account = await bench.SeedAccountAsync(Phone);

        await using (var recorded = await bench.RecordAsync(account, [Phone], Notice, Recovery))
            await recorded.SendAsync();

        Assert.Empty(bench.Stub.Requests);
        var row = Assert.Single(await bench.NoticesAsync());
        Assert.Equal((1, (DateTimeOffset?)null, (DateTimeOffset?)null), (row.Attempts, row.SentAt, row.ClaimedUntil));
        Assert.Single(bench.Logs.Entries, entry => entry.EventId == 24 && entry.Category == typeof(NoticeRetries).FullName);

        // The secret reached nothing the test could read it from: every text of its shape in the logs is hashed instead.
        var kept = Assert.Single(await HashesAsync());
        var candidates = bench.Logs.Entries.SelectMany(entry => Windows(entry.AllText));
        Assert.DoesNotContain(candidates, candidate => Hash(candidate) == kept);
    }

    /// <summary>A recovery is given for the stop-link notice, as for every notice of a requested recovery.</summary>
    [Fact]
    public async Task ADR_ARCH_077_TheStopLinkNoticeIsRecordedOnlyWithItsRecovery()
    {
        await using var bench = await StartAsync(database);
        var account = await bench.SeedAccountAsync(Phone);

        await Assert.ThrowsAsync<ArgumentException>(() => bench.RecordAsync(account, [Phone], Notice, null));
        Assert.Empty(await bench.NoticesAsync());
    }

    [GeneratedRegex("https://[^ ]+/stop#([A-Za-z0-9_-]{22})(?![A-Za-z0-9_-])")]
    private static partial Regex Link();

    [GeneratedRegex("[A-Za-z0-9_-]{22,}")]
    private static partial Regex Run();

    private static StopLink LinkIn(string text) => StopLink.Create(Assert.Single(Link().Matches(text)).Value, DeliveryBench.Messages).Value;

    private static string SecretIn(string text) => Assert.Single(Link().Matches(text)).Groups[1].Value;

    private static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(secret)));

    private static string[] Hashes(params string[] secrets) => [.. secrets.Select(Hash).Order(StringComparer.Ordinal)];

    /// <summary>Every 22-character text of the secret's alphabet in <paramref name="text"/>.</summary>
    private static IEnumerable<string> Windows(string text) =>
        Run().Matches(text).SelectMany(run => Enumerable.Range(0, run.Length - 21).Select(start => run.Value.Substring(start, 22)));

    /// <summary>Every hash kept, whole rows of the table, in ascending order.</summary>
    private async Task<string[]> HashesAsync() =>
        [.. (await database.ReadAsSuperuserAsync("select encode(secret_sha256, 'hex') from identity.notice_stop_secrets")).Order(StringComparer.Ordinal)];

    /// <summary>Keeps the text of each message it is given, then sends it; the second throws, its exception holding the text.</summary>
    private sealed class ThrowingSecondSend(IMessageDelivery inner, ConcurrentQueue<string> sent) : IMessageDelivery
    {
        public Task<Result<SentMessage>> SendAsync(Contact to, Message message, CancellationToken cancellationToken)
        {
            var text = Renderer.Sms(message).Text;
            sent.Enqueue(text);
            return sent.Count == 2 ? throw new InvalidOperationException(text) : inner.SendAsync(to, message, cancellationToken);
        }
    }
}
