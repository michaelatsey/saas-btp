using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Adapters.OperatorConsole;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// The console's session ticket store (ADR-ARCH-074 decision 2, #285): bounded, though only a verified operator
/// sign-in stores a ticket in it, so that a full store refuses one more ticket and ends none it holds, stores at
/// once never exceed the bound, and a sign-in never renews the session its request presents.
/// </summary>
public sealed class ConsoleTicketStoreTests
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    [Fact]
    public async Task AFullStoreRefusesOneMoreTicketAndKeepsEveryTicketItHolds()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2050, 6, 1, 8, 0, 0, TimeSpan.Zero));
        var store = new ConsoleTicketStore(clock, capacity: 3);
        var held = new List<string>();
        for (var index = 0; index < 3; index++)
            held.Add(await store.StoreAsync(Ticket(clock)));

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.StoreAsync(Ticket(clock)));
        Assert.Equal(3, store.Count);
        foreach (var key in held)
            Assert.NotNull(await store.RetrieveAsync(key));
    }

    [Fact]
    public async Task AFullStoreRemovesItsExpiredTicketsBeforeRefusingAndSweepsAtMostOnceAMinute()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2050, 6, 1, 8, 0, 0, TimeSpan.Zero));
        var store = new ConsoleTicketStore(clock, capacity: 3);
        var brief = TimeSpan.FromSeconds(30);
        await store.StoreAsync(Ticket(clock, brief));
        await store.StoreAsync(Ticket(clock, brief));
        clock.Advance(brief);

        // Within the minute of the first sweep, the expired tickets stay until the store is full.
        await store.StoreAsync(Ticket(clock, brief));
        Assert.Equal(3, store.Count);
        var kept = await store.StoreAsync(Ticket(clock, brief));
        Assert.Equal(2, store.Count);
        Assert.NotNull(await store.RetrieveAsync(kept));

        // A minute after that sweep, a store sweeps whatever expired.
        clock.Advance(TimeSpan.FromMinutes(1));
        await store.StoreAsync(Ticket(clock));
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public async Task ARetrieveForASignInEndsTheSessionItsKeyNamesAndAnswersNone()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2050, 6, 1, 8, 0, 0, TimeSpan.Zero));
        ITicketStore store = new ConsoleTicketStore(clock);
        var key = await store.StoreAsync(Ticket(clock), TestContext.Current.CancellationToken);
        var other = await store.StoreAsync(Ticket(clock), TestContext.Current.CancellationToken);
        var request = new DefaultHttpContext();
        Assert.NotNull(await store.RetrieveAsync(key, request, TestContext.Current.CancellationToken));

        // Marked for a sign-in, the request's retrieve finds nothing, so the handler stores a new ticket under a
        // new key; and the ticket its key named is gone, for that request and every later one.
        ConsoleTicketStore.MarkSignIn(request);
        Assert.Null(await store.RetrieveAsync(key, request, TestContext.Current.CancellationToken));
        Assert.Null(await store.RetrieveAsync(key, new DefaultHttpContext(), TestContext.Current.CancellationToken));
        Assert.NotNull(await store.RetrieveAsync(other, new DefaultHttpContext(), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    public void StoresAtOnceNeverHoldMoreTicketsThanTheCapacity(int capacity)
    {
        const int Threads = 32;
        var clock = new FakeTimeProvider(new DateTimeOffset(2050, 6, 1, 8, 0, 0, TimeSpan.Zero));
        for (var round = 0; round < 200; round++)
        {
            var store = new ConsoleTicketStore(clock, capacity);
            var stored = 0;
            var refused = 0;
            using var start = new Barrier(Threads);
            var threads = Enumerable.Range(0, Threads).Select(_ => new Thread(() =>
            {
                start.SignalAndWait();
                try
                {
                    store.StoreAsync(Ticket(clock)).GetAwaiter().GetResult();
                    Interlocked.Increment(ref stored);
                }
                catch (InvalidOperationException)
                {
                    Interlocked.Increment(ref refused);
                }
            })).ToList();
            threads.ForEach(thread => thread.Start());
            threads.ForEach(thread => thread.Join());

            Assert.Equal(capacity, stored);
            Assert.Equal(Threads - capacity, refused);
            Assert.Equal(capacity, store.Count);
        }
    }

    private static AuthenticationTicket Ticket(TimeProvider clock, TimeSpan? lifetime = null) => new(
        new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "operator")], "Console")),
        new AuthenticationProperties { ExpiresUtc = clock.GetUtcNow() + (lifetime ?? Lifetime) },
        "Console");
}
