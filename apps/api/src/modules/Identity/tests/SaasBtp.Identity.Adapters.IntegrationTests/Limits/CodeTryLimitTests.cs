using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Adapters.Limits;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Limits;

/// <summary>
/// The limit on code tries per client address (ADR-ARCH-076 decisions 2 and 4; #439): 100 places from one client
/// address, the wrong codes counted within the hour and the requests in progress, the 101st refused with the moment
/// its oldest wrong code leaves the hour; a reservation freed gives its place back; on a test clock.
/// </summary>
public sealed class CodeTryLimitTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

    private static readonly IPAddress Client = IPAddress.Parse("203.0.113.7");

    [Fact]
    public void The101stTryInAnHourFromOneAddressIsRefusedUntilTheFirstWrongCodeLeavesTheHour()
    {
        var clock = new FakeTimeProvider(At);
        var limit = new CodeTryLimit(clock);

        for (var place = 1; place <= ICodeTryLimit.Limit; place++)
        {
            var reserved = Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
            Assert.Equal(Client, reserved.Key);
            limit.Count(reserved);
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(new CodeTryReservation.Refused(At + ICodeTryLimit.Window), limit.TryReserve(Client));
        clock.SetUtcNow(At + ICodeTryLimit.Window - TimeSpan.FromTicks(1));
        Assert.Equal(new CodeTryReservation.Refused(At + ICodeTryLimit.Window), limit.TryReserve(Client));
        clock.SetUtcNow(At + ICodeTryLimit.Window);
        Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
        Assert.IsType<CodeTryReservation.Refused>(limit.TryReserve(Client));
    }

    /// <summary>
    /// With no wrong code counted, requests in progress taking every place, a try is refused with an hour from now, and
    /// admitted as soon as one of them gives its place back (decision 3).
    /// </summary>
    [Fact]
    public void RequestsInProgressTakingEveryPlaceRefuseForAnHourFromNowAtMost()
    {
        var clock = new FakeTimeProvider(At);
        var limit = new CodeTryLimit(clock);
        var first = Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
        for (var place = 2; place <= ICodeTryLimit.Limit; place++)
            Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
        clock.Advance(TimeSpan.FromMinutes(90));

        Assert.Equal(new CodeTryReservation.Refused(clock.GetUtcNow() + ICodeTryLimit.Window), limit.TryReserve(Client));
        limit.Free(first);
        Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
    }

    /// <summary>A reservation freed, for a request that counted no wrong code, gives its place back at once.</summary>
    [Fact]
    public void AFreedReservationGivesItsPlaceBack()
    {
        var clock = new FakeTimeProvider(At);
        var limit = new CodeTryLimit(clock);
        var first = Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
        for (var place = 2; place <= ICodeTryLimit.Limit; place++)
            Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
        Assert.IsType<CodeTryReservation.Refused>(limit.TryReserve(Client));

        limit.Free(first);

        Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
        Assert.IsType<CodeTryReservation.Refused>(limit.TryReserve(Client));
    }

    /// <summary>
    /// A wrong code counted a minute after its reservation counts for the hour after the wrong code, not after the
    /// reservation: its place comes back exactly an hour after the count, and the refusal names that moment.
    /// </summary>
    [Fact]
    public void ACountedWrongCodeCountsForTheHourAfterItNotAfterItsReservation()
    {
        var clock = new FakeTimeProvider(At);
        var limit = new CodeTryLimit(clock);
        var first = Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
        clock.Advance(TimeSpan.FromMinutes(1));
        limit.Count(first);
        for (var place = 2; place <= ICodeTryLimit.Limit; place++)
            Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));

        var counted = At + TimeSpan.FromMinutes(1);
        clock.SetUtcNow(At + ICodeTryLimit.Window);
        Assert.Equal(new CodeTryReservation.Refused(counted + ICodeTryLimit.Window), limit.TryReserve(Client));
        clock.SetUtcNow(counted + ICodeTryLimit.Window - TimeSpan.FromTicks(1));
        Assert.Equal(new CodeTryReservation.Refused(counted + ICodeTryLimit.Window), limit.TryReserve(Client));
        clock.SetUtcNow(counted + ICodeTryLimit.Window);
        Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
    }

    /// <summary>The sweep keeps the address of a request in progress, whatever its age, so its wrong code still counts.</summary>
    [Fact]
    public void TheSweepKeepsTheAddressOfARequestInProgressAndItsWrongCodeCounts()
    {
        var clock = new FakeTimeProvider(At);
        var limit = new CodeTryLimit(clock);
        var reserved = Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
        limit.Sweep(At + ICodeTryLimit.Window);
        Assert.Equal(1, limit.TrackedAddresses);

        limit.Count(reserved);
        for (var place = 2; place <= ICodeTryLimit.Limit; place++)
            Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));

        Assert.Equal(new CodeTryReservation.Refused(At + ICodeTryLimit.Window), limit.TryReserve(Client));
    }

    /// <summary>Freeing one of several reservations taken at one instant frees one place only.</summary>
    [Fact]
    public void FreeingOneOfReservationsAtTheSameInstantFreesOnePlace()
    {
        var limit = new CodeTryLimit(new FakeTimeProvider(At));
        var one = Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
        for (var place = 2; place <= ICodeTryLimit.Limit; place++)
            limit.TryReserve(Client);

        limit.Free(one);

        Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
        Assert.IsType<CodeTryReservation.Refused>(limit.TryReserve(Client));
    }

    /// <summary>A place is counted once, and freeing one counted or freed already frees nothing else.</summary>
    [Fact]
    public void APlaceCountedOrFreedIsNoLongerReserved()
    {
        var clock = new FakeTimeProvider(At);
        var limit = new CodeTryLimit(clock);
        var old = Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
        var freed = Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
        limit.Count(old);
        limit.Free(freed);
        for (var place = 2; place <= ICodeTryLimit.Limit; place++)
            Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));

        limit.Free(old);
        limit.Free(freed);
        Assert.Throws<InvalidOperationException>(() => limit.Count(old));
        Assert.Throws<InvalidOperationException>(() => limit.Count(freed));

        Assert.IsType<CodeTryReservation.Refused>(limit.TryReserve(Client));
    }

    [Fact]
    public void AnotherAddressIsCountedApart()
    {
        var limit = new CodeTryLimit(new FakeTimeProvider(At));
        for (var place = 1; place <= ICodeTryLimit.Limit; place++)
            limit.TryReserve(Client);

        Assert.IsType<CodeTryReservation.Refused>(limit.TryReserve(Client));
        Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(IPAddress.Parse("203.0.113.8")));
        Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(IPAddress.Parse("2001:db8::7")));
    }

    /// <summary>An IPv4 address and its IPv4-mapped IPv6 form are one client, keyed as the IPv4 address.</summary>
    [Fact]
    public void AnIPv4MappedAddressCountsAsItsIPv4Address()
    {
        var limit = new CodeTryLimit(new FakeTimeProvider(At));
        for (var place = 1; place <= ICodeTryLimit.Limit / 2; place++)
            limit.TryReserve(Client);
        for (var place = 1; place <= ICodeTryLimit.Limit / 2; place++)
            Assert.Equal(Client, Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client.MapToIPv6())).Key);

        Assert.IsType<CodeTryReservation.Refused>(limit.TryReserve(Client));
        Assert.IsType<CodeTryReservation.Refused>(limit.TryReserve(Client.MapToIPv6()));
    }

    /// <summary>Requests with no address share one count (fail closed), apart from every address.</summary>
    [Fact]
    public void RequestsWithNoAddressShareOneCount()
    {
        var limit = new CodeTryLimit(new FakeTimeProvider(At));
        for (var place = 1; place <= ICodeTryLimit.Limit; place++)
            Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(null));

        Assert.IsType<CodeTryReservation.Refused>(limit.TryReserve(null));
        Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
    }

    /// <summary>An address with no wrong code within the hour and no request in progress is no longer kept once a sweep has run.</summary>
    [Fact]
    public void AnIdleAddressIsDroppedByTheSweep()
    {
        var clock = new FakeTimeProvider(At);
        var limit = new CodeTryLimit(clock);
        limit.Count(Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client)));
        limit.Free(Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(IPAddress.Parse("203.0.113.8"))));
        Assert.Equal(2, limit.TrackedAddresses);

        clock.Advance(CodeTryLimit.SweepInterval);
        limit.Count(Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(IPAddress.Parse("203.0.113.9"))));
        Assert.Equal(2, limit.TrackedAddresses);

        clock.Advance(ICodeTryLimit.Window);
        limit.TryReserve(IPAddress.Parse("203.0.113.10"));
        Assert.Equal(1, limit.TrackedAddresses);
    }

    /// <summary>Reservations from many threads at once never take more than the limit's places.</summary>
    [Fact]
    public async Task ConcurrentReservationsFromOneAddressNeverPassTheLimit()
    {
        var limit = new CodeTryLimit(new FakeTimeProvider(At));

        var reservations = await Task.WhenAll(Enumerable.Range(0, 400).Select(_ => Task.Run(() => limit.TryReserve(Client), TestContext.Current.CancellationToken)));

        Assert.Equal(ICodeTryLimit.Limit, reservations.Count(reservation => reservation is CodeTryReservation.Reserved));
    }

    /// <summary>
    /// With 99 wrong codes counted, many reservations at once from the address grant the last place once, and another
    /// address is not affected; freed, the place is granted once more; counted, it stays taken (decision 4).
    /// </summary>
    [Fact]
    public async Task With99CountedConcurrentReservationsGrantTheLastPlaceOnce()
    {
        var clock = new FakeTimeProvider(At);
        var limit = new CodeTryLimit(clock);
        for (var wrong = 1; wrong < ICodeTryLimit.Limit; wrong++)
            limit.Count(Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client)));

        async Task<CodeTryReservation.Reserved> LastAsync() =>
            Assert.Single((await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => Task.Run(() => limit.TryReserve(Client), TestContext.Current.CancellationToken))))
                .OfType<CodeTryReservation.Reserved>());

        var last = await LastAsync();
        Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(IPAddress.Parse("203.0.113.8")));
        limit.Free(last);
        limit.Count(await LastAsync());
        Assert.Equal(new CodeTryReservation.Refused(At + ICodeTryLimit.Window), limit.TryReserve(Client));
    }

    /// <summary>
    /// A request still in progress an hour after its reservation keeps its place, whatever the sweep: the others
    /// count 99 wrong codes, not 100, so that its own, counted at last, is the hundredth of the hour and not the 101st
    /// (decisions 2 and 4).
    /// </summary>
    [Fact]
    public void ARequestInProgressPastTheHourKeepsItsPlaceSoThatNo101stWrongCodeIsCounted()
    {
        var clock = new FakeTimeProvider(At);
        var limit = new CodeTryLimit(clock);
        var slow = Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
        clock.Advance(ICodeTryLimit.Window + CodeTryLimit.SweepInterval);

        var counted = 0;
        while (limit.TryReserve(Client) is CodeTryReservation.Reserved reserved)
        {
            limit.Count(reserved);
            counted++;
        }

        Assert.Equal(ICodeTryLimit.Limit - 1, counted);
        clock.Advance(TimeSpan.FromMinutes(1));
        limit.Count(slow);
        Assert.IsType<CodeTryReservation.Refused>(limit.TryReserve(Client));

        // The 99 leave the hour first; the slow one's place, an hour after its wrong code.
        clock.Advance(ICodeTryLimit.Window - TimeSpan.FromMinutes(1));
        for (var place = 1; place < ICodeTryLimit.Limit; place++)
            Assert.IsType<CodeTryReservation.Reserved>(limit.TryReserve(Client));
        Assert.IsType<CodeTryReservation.Refused>(limit.TryReserve(Client));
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

        Assert.Single(services, service => service.ServiceType == typeof(ICodeTryLimit));
        var limit = provider.GetRequiredService<ICodeTryLimit>();
        Assert.Same(limit, provider.GetRequiredService<ICodeTryLimit>());
        for (var place = 1; place <= ICodeTryLimit.Limit; place++)
            limit.TryReserve(Client);
        Assert.Equal(new CodeTryReservation.Refused(At + ICodeTryLimit.Window), limit.TryReserve(Client));
    }
}
