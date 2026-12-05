using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Adapters.Limits;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Limits;

/// <summary>
/// The per-IP limit on code requests (ADR-ARCH-055 decisions 4 and 8, ADR-ARCH-057 decision 7; #269
/// Done when item 1): 100 code requests within any hour from one client address, the 101st refused with
/// the moment its oldest counted request leaves the hour, nothing counted beyond the limit; on a test
/// clock. The HTTP 429 that answers a refusal is #270's.
/// </summary>
public sealed class ClientAddressLimitTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    private static readonly IPAddress Client = IPAddress.Parse("203.0.113.7");

    [Fact]
    public void ADR_ARCH_055_Decision8_The101stCodeRequestInAnHourFromOneAddressIsRefusedUntilTheFirstLeavesTheHour()
    {
        var clock = new FakeTimeProvider(At);
        var limit = new ClientAddressLimit(clock);

        for (var request = 1; request <= IClientAddressLimit.Limit; request++)
        {
            Assert.Same(AddressPermit.Granted.Instance, limit.TryAcquire(Client));
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(new AddressPermit.Refused(At + IClientAddressLimit.Window), limit.TryAcquire(Client));
    }

    /// <summary>
    /// A permit comes back exactly one hour after its own request, never before: no window segment
    /// frees a burst early.
    /// </summary>
    [Fact]
    public void APermitComesBackExactlyOneHourAfterItsRequestAndNotATickBefore()
    {
        var clock = new FakeTimeProvider(At.AddSeconds(59));
        var limit = new ClientAddressLimit(clock);
        for (var request = 1; request <= IClientAddressLimit.Limit; request++)
            Assert.Same(AddressPermit.Granted.Instance, limit.TryAcquire(Client));

        clock.SetUtcNow(At.AddSeconds(59) + IClientAddressLimit.Window - TimeSpan.FromTicks(1));
        Assert.Equal(new AddressPermit.Refused(At.AddSeconds(59) + IClientAddressLimit.Window), limit.TryAcquire(Client));

        clock.SetUtcNow(At.AddSeconds(59) + IClientAddressLimit.Window);
        Assert.Same(AddressPermit.Granted.Instance, limit.TryAcquire(Client));
    }

    /// <summary>Requests spread over the hour free one permit each, each one hour after its own time.</summary>
    [Fact]
    public void EachPermitIsFreedOneHourAfterItsOwnRequest()
    {
        var clock = new FakeTimeProvider(At);
        var limit = new ClientAddressLimit(clock);
        for (var request = 0; request < IClientAddressLimit.Limit; request++)
        {
            clock.SetUtcNow(At + TimeSpan.FromSeconds(30 * request));
            Assert.Same(AddressPermit.Granted.Instance, limit.TryAcquire(Client));
        }

        clock.SetUtcNow(At + IClientAddressLimit.Window);
        Assert.Same(AddressPermit.Granted.Instance, limit.TryAcquire(Client));
        Assert.Equal(new AddressPermit.Refused(At.AddSeconds(30) + IClientAddressLimit.Window), limit.TryAcquire(Client));

        clock.SetUtcNow(At.AddSeconds(30) + IClientAddressLimit.Window);
        Assert.Same(AddressPermit.Granted.Instance, limit.TryAcquire(Client));
    }

    /// <summary>A refused request is not counted: it does not push back the moment a permit frees.</summary>
    [Fact]
    public void ARefusalCountsNothing()
    {
        var clock = new FakeTimeProvider(At);
        var limit = new ClientAddressLimit(clock);
        for (var request = 1; request <= IClientAddressLimit.Limit; request++)
            limit.TryAcquire(Client);

        for (var refusal = 1; refusal <= 50; refusal++)
        {
            clock.Advance(TimeSpan.FromSeconds(10));
            Assert.IsType<AddressPermit.Refused>(limit.TryAcquire(Client));
        }

        clock.SetUtcNow(At + IClientAddressLimit.Window);
        for (var request = 1; request <= IClientAddressLimit.Limit; request++)
            Assert.Same(AddressPermit.Granted.Instance, limit.TryAcquire(Client));
        Assert.IsType<AddressPermit.Refused>(limit.TryAcquire(Client));
    }

    /// <summary>
    /// Times recorded out of order, a wall clock set back (or two requests whose clock reads cross
    /// before their lock), still expire each one hour after itself: an expired time behind a younger one
    /// is not kept, and the refusal names the oldest counted time (#269 diff review, F1).
    /// </summary>
    [Fact]
    public void TimesRecordedOutOfOrderEachExpireOneHourAfterThemselves()
    {
        var clock = new SettableClock(At.AddSeconds(10));
        var limit = new ClientAddressLimit(clock);
        Assert.Same(AddressPermit.Granted.Instance, limit.TryAcquire(Client));
        clock.Now = At;
        for (var request = 2; request <= IClientAddressLimit.Limit; request++)
            Assert.Same(AddressPermit.Granted.Instance, limit.TryAcquire(Client));
        Assert.Equal(new AddressPermit.Refused(At + IClientAddressLimit.Window), limit.TryAcquire(Client));

        clock.Now = At + IClientAddressLimit.Window + TimeSpan.FromSeconds(5);
        for (var request = 2; request <= IClientAddressLimit.Limit; request++)
            Assert.Same(AddressPermit.Granted.Instance, limit.TryAcquire(Client));

        Assert.Equal(new AddressPermit.Refused(At.AddSeconds(10) + IClientAddressLimit.Window), limit.TryAcquire(Client));
    }

    /// <summary>A clock a test sets to any time, earlier ones included, as a wall clock can be set back.</summary>
    private sealed class SettableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void AnotherAddressIsCountedApart()
    {
        var limit = new ClientAddressLimit(new FakeTimeProvider(At));
        for (var request = 1; request <= IClientAddressLimit.Limit; request++)
            limit.TryAcquire(Client);

        Assert.IsType<AddressPermit.Refused>(limit.TryAcquire(Client));
        Assert.Same(AddressPermit.Granted.Instance, limit.TryAcquire(IPAddress.Parse("203.0.113.8")));
        Assert.Same(AddressPermit.Granted.Instance, limit.TryAcquire(IPAddress.Parse("2001:db8::7")));
    }

    /// <summary>An IPv4 address and its IPv4-mapped IPv6 form are one client.</summary>
    [Fact]
    public void AnIPv4MappedAddressCountsAsItsIPv4Address()
    {
        var limit = new ClientAddressLimit(new FakeTimeProvider(At));
        for (var request = 1; request <= IClientAddressLimit.Limit / 2; request++)
            limit.TryAcquire(Client);
        for (var request = 1; request <= IClientAddressLimit.Limit / 2; request++)
            limit.TryAcquire(Client.MapToIPv6());

        Assert.IsType<AddressPermit.Refused>(limit.TryAcquire(Client));
        Assert.IsType<AddressPermit.Refused>(limit.TryAcquire(Client.MapToIPv6()));
    }

    /// <summary>Requests with no address share one count (fail closed), apart from every address.</summary>
    [Fact]
    public void RequestsWithNoAddressShareOneCount()
    {
        var limit = new ClientAddressLimit(new FakeTimeProvider(At));
        for (var request = 1; request <= IClientAddressLimit.Limit; request++)
            Assert.Same(AddressPermit.Granted.Instance, limit.TryAcquire(null));

        Assert.IsType<AddressPermit.Refused>(limit.TryAcquire(null));
        Assert.Same(AddressPermit.Granted.Instance, limit.TryAcquire(Client));
    }

    /// <summary>An address with no request within the hour is no longer kept once a sweep has run.</summary>
    [Fact]
    public void AnIdleAddressIsDroppedByTheSweep()
    {
        var clock = new FakeTimeProvider(At);
        var limit = new ClientAddressLimit(clock);
        limit.TryAcquire(Client);
        limit.TryAcquire(IPAddress.Parse("203.0.113.8"));
        Assert.Equal(2, limit.TrackedAddresses);

        clock.Advance(TimeSpan.FromMinutes(30));
        limit.TryAcquire(IPAddress.Parse("203.0.113.9"));
        Assert.Equal(3, limit.TrackedAddresses);

        clock.Advance(TimeSpan.FromMinutes(31));
        limit.TryAcquire(IPAddress.Parse("203.0.113.10"));
        Assert.Equal(2, limit.TrackedAddresses);
    }

    /// <summary>
    /// A sweep that drops an address while a request for it holds the address's former record does not
    /// lose that request's permit: the request is counted in the record the limit keeps, so the hour
    /// still admits only 100 (F7 of the plan review).
    /// </summary>
    [Fact]
    public void ARequestRacingTheSweepOfItsAddressIsStillCounted()
    {
        var clock = new FakeTimeProvider(At);
        var limit = new ClientAddressLimit(clock);
        limit.TryAcquire(Client);
        clock.Advance(IClientAddressLimit.Window + TimeSpan.FromSeconds(1));

        var swept = false;
        limit.AfterLookup = () =>
        {
            if (swept)
                return;
            swept = true;
            limit.Sweep(clock.GetUtcNow());
        };
        Assert.Same(AddressPermit.Granted.Instance, limit.TryAcquire(Client));
        Assert.True(swept);
        limit.AfterLookup = null;

        for (var request = 2; request <= IClientAddressLimit.Limit; request++)
            Assert.Same(AddressPermit.Granted.Instance, limit.TryAcquire(Client));
        Assert.IsType<AddressPermit.Refused>(limit.TryAcquire(Client));
    }

    /// <summary>Requests from many threads at once are counted exactly: 100 granted, the rest refused.</summary>
    [Fact]
    public async Task ConcurrentRequestsFromOneAddressAreCountedExactly()
    {
        var limit = new ClientAddressLimit(new FakeTimeProvider(At));

        var permits = await Task.WhenAll(Enumerable.Range(0, 400).Select(_ => Task.Run(() => limit.TryAcquire(Client), TestContext.Current.CancellationToken)));

        Assert.Equal(IClientAddressLimit.Limit, permits.Count(permit => permit is AddressPermit.Granted));
    }

    /// <summary>The module registers the limit once, a singleton on the injected clock, with no database.</summary>
    [Fact]
    public async Task TheModuleRegistersOneLimitOnTheInjectedClockWithoutADatabase()
    {
        var clock = new FakeTimeProvider(At);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(clock);
        services.AddIdentityModule(ModuleServices.Configuration(connectionString: null));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        Assert.Single(services, service => service.ServiceType == typeof(IClientAddressLimit));
        var limit = provider.GetRequiredService<IClientAddressLimit>();
        Assert.Same(limit, provider.GetRequiredService<IClientAddressLimit>());
        for (var request = 1; request <= IClientAddressLimit.Limit; request++)
            limit.TryAcquire(Client);
        Assert.Equal(new AddressPermit.Refused(At + IClientAddressLimit.Window), limit.TryAcquire(Client));
    }
}
