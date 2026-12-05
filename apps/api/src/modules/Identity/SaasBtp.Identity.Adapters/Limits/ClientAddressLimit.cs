using System.Collections.Concurrent;
using System.Net;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Limits;

/// <summary>
/// The per-IP limit on code requests (ADR-ARCH-055 decision 4), in the identity host's memory: for each
/// client address, the exact times of the requests it was granted within the last hour, at most
/// <see cref="IClientAddressLimit.Limit"/> of them, on the injected clock.
/// </summary>
/// <remarks>
/// <para>
/// A request is granted when fewer than <see cref="IClientAddressLimit.Limit"/> granted requests of its
/// address are less than an hour old, and its time is then recorded; otherwise it is refused, nothing
/// recorded, and told to retry when the oldest of them is an hour old, the exact moment a permit frees.
/// No window is cut in segments: a permit never comes back before its own hour has passed.
/// </para>
/// <para>
/// A request's time is read under its address's lock, and the times are kept in ascending order
/// whatever order they come in: a wall clock set back still has each time expire one hour after
/// itself, never kept behind a younger one, and a refusal names the oldest time counted (F1 of #269's
/// diff review).
/// </para>
/// <para>
/// An IPv4-mapped IPv6 address counts as its IPv4 address; requests with no address count together under
/// the unspecified IPv6 address <c>::</c>, which no peer has (fail closed). An IPv6 client that rotates
/// its address within its /64 is counted per address: Turnstile and the daily ceiling bound what it can
/// spend (ADR-ARCH-055 decisions 1 and 5).
/// </para>
/// <para>
/// Each address's times are guarded by a lock of their own. A sweep, run at most once a minute from
/// <see cref="TryAcquire"/>, drops the addresses with no time left in the hour, so that memory holds only
/// the addresses of the last hour. An address is marked removed under its own lock before it leaves the
/// dictionary, and a request that finds the address it looked up removed looks it up again: a request
/// racing the sweep of its address is counted in the record that stays (F7 of #269's plan review).
/// </para>
/// </remarks>
internal sealed class ClientAddressLimit(TimeProvider clock) : IClientAddressLimit
{
    /// <summary>How often, at most, a request runs the sweep.</summary>
    internal static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(1);

    /// <summary>The one key of every request with no address.</summary>
    private static readonly IPAddress NoAddress = IPAddress.IPv6Any;

    private readonly ConcurrentDictionary<IPAddress, Permits> _addresses = new();

    private long _nextSweep;

    /// <summary>A test's action between an address's lookup and its lock, to race a sweep; null otherwise.</summary>
    internal Action? AfterLookup { get; set; }

    /// <summary>How many addresses are kept.</summary>
    internal int TrackedAddresses => _addresses.Count;

    /// <inheritdoc />
    public AddressPermit TryAcquire(IPAddress? client)
    {
        SweepIfDue(clock.GetUtcNow());

        var key = KeyOf(client);
        while (true)
        {
            var permits = _addresses.GetOrAdd(key, static _ => new Permits());
            AfterLookup?.Invoke();
            lock (permits)
            {
                if (!permits.Removed)
                    return permits.TryAcquire(clock.GetUtcNow());
            }
        }
    }

    /// <summary>Drops every address with no granted request left within the hour at <paramref name="now"/>.</summary>
    internal void Sweep(DateTimeOffset now)
    {
        foreach (var (key, permits) in _addresses)
        {
            lock (permits)
            {
                if (!permits.IsIdle(now))
                    continue;
                permits.Removed = true;
                _addresses.TryRemove(new KeyValuePair<IPAddress, Permits>(key, permits));
            }
        }
    }

    private static IPAddress KeyOf(IPAddress? client) => client switch
    {
        null => NoAddress,
        { IsIPv4MappedToIPv6: true } => client.MapToIPv4(),
        _ => client,
    };

    /// <summary>Runs the sweep when a minute has passed since the last one; one caller at a time wins the run.</summary>
    private void SweepIfDue(DateTimeOffset now)
    {
        var due = Interlocked.Read(ref _nextSweep);
        if (now.UtcTicks < due)
            return;
        if (Interlocked.CompareExchange(ref _nextSweep, now.UtcTicks + SweepInterval.Ticks, due) != due)
            return;
        Sweep(now);
    }

    /// <summary>One address's granted request times within the hour, in ascending order; guarded by its own lock.</summary>
    private sealed class Permits
    {
        private readonly List<DateTimeOffset> _granted = new(IClientAddressLimit.Limit);

        /// <summary>Whether the sweep has dropped it: a request then looks its address up again.</summary>
        public bool Removed { get; set; }

        public AddressPermit TryAcquire(DateTimeOffset now)
        {
            Expire(now);
            if (_granted.Count >= IClientAddressLimit.Limit)
                return new AddressPermit.Refused(_granted[0] + IClientAddressLimit.Window);

            var at = _granted.BinarySearch(now);
            _granted.Insert(at < 0 ? ~at : at, now);
            return AddressPermit.Granted.Instance;
        }

        public bool IsIdle(DateTimeOffset now)
        {
            Expire(now);
            return _granted.Count == 0;
        }

        /// <summary>Forgets the times an hour old or more: from then on they count for nothing.</summary>
        private void Expire(DateTimeOffset now)
        {
            var expired = 0;
            while (expired < _granted.Count && _granted[expired] + IClientAddressLimit.Window <= now)
                expired++;
            _granted.RemoveRange(0, expired);
        }
    }
}
