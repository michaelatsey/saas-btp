using System.Collections.Concurrent;
using System.Net;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Limits;

/// <summary>
/// The limit on code tries per client address (ADR-ARCH-076), in the identity host's memory: for each client
/// address, the exact instants of the wrong codes counted within the last hour and the reservations of the requests
/// in progress, at most <see cref="ICodeTryLimit.Limit"/> of the two together, on the injected clock.
/// </summary>
/// <remarks>
/// <para>
/// It follows <see cref="ClientAddressLimit"/>'s design, which ADR-ARCH-055 decision 4 owns and this limit does
/// not change, so the two share no code. A place is taken when the wrong codes of its address less than an hour old
/// and its requests in progress are fewer than <see cref="ICodeTryLimit.Limit"/>; otherwise the request is refused,
/// nothing taken, and told to retry when the oldest of those wrong codes is an hour old, or in an hour when none is
/// counted. No window is cut in segments. Only a counted wrong code leaves with time: a reservation stands until it
/// is counted (<see cref="Count"/>) or freed (<see cref="Free"/>), however long its request takes, so that a late
/// wrong code never comes on top of a full hour. The wrong code's instant is its own, read under its address's lock
/// and kept in ascending order.
/// </para>
/// <para>
/// An IPv4-mapped IPv6 address counts as its IPv4 address; requests with no address count together under the
/// unspecified IPv6 address <c>::</c>, which no peer has (fail closed). A sweep, run at most once a minute from
/// <see cref="TryReserve"/>, drops the addresses with no wrong code left in the hour and no request in progress; an
/// address is marked removed under its own lock before it leaves the dictionary, and a request that finds the
/// address it looked up removed looks it up again.
/// </para>
/// </remarks>
internal sealed class CodeTryLimit(TimeProvider clock) : ICodeTryLimit
{
    /// <summary>How often, at most, a reservation runs the sweep.</summary>
    internal static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(1);

    /// <summary>The one key of every request with no address.</summary>
    private static readonly IPAddress NoAddress = IPAddress.IPv6Any;

    private readonly ConcurrentDictionary<IPAddress, Places> _addresses = new();

    private long _nextSweep;

    /// <summary>How many addresses are kept.</summary>
    internal int TrackedAddresses => _addresses.Count;

    /// <inheritdoc />
    public CodeTryReservation TryReserve(IPAddress? client)
    {
        SweepIfDue(clock.GetUtcNow());

        var key = KeyOf(client);
        while (true)
        {
            var places = _addresses.GetOrAdd(key, static _ => new Places());
            lock (places)
            {
                if (!places.Removed)
                    return places.TryReserve(key, clock.GetUtcNow());
            }
        }
    }

    /// <inheritdoc />
    public void Count(CodeTryReservation.Reserved reservation)
    {
        ArgumentNullException.ThrowIfNull(reservation);

        // An address with a request in progress is never swept, so the reservation's is here.
        if (!_addresses.TryGetValue(reservation.Key, out var places))
            throw new InvalidOperationException("A wrong code was counted in a place that is not reserved.");
        lock (places)
            places.Count(reservation, clock.GetUtcNow());
    }

    /// <inheritdoc />
    public void Free(CodeTryReservation.Reserved reservation)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        if (!_addresses.TryGetValue(reservation.Key, out var places))
            return;

        lock (places)
            places.Free(reservation);
    }

    /// <summary>
    /// Drops every address with no wrong code left within the hour at <paramref name="now"/> and no request in progress.
    /// </summary>
    internal void Sweep(DateTimeOffset now)
    {
        foreach (var (key, places) in _addresses)
        {
            lock (places)
            {
                if (!places.IsIdle(now))
                    continue;
                places.Removed = true;
                _addresses.TryRemove(new KeyValuePair<IPAddress, Places>(key, places));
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

    /// <summary>One address's places: its wrong codes within the hour and its requests in progress; guarded by its own lock.</summary>
    private sealed class Places
    {
        /// <summary>The instants of the wrong codes counted within the hour, in ascending order.</summary>
        private readonly List<DateTimeOffset> _wrong = [];

        /// <summary>The reservations of the requests in progress, each itself and not another of the same address.</summary>
        private readonly HashSet<CodeTryReservation.Reserved> _inProgress = new(ReferenceEqualityComparer.Instance);

        /// <summary>Whether the sweep has dropped it: a request then looks its address up again.</summary>
        public bool Removed { get; set; }

        public CodeTryReservation TryReserve(IPAddress key, DateTimeOffset now)
        {
            Expire(now);
            if (_wrong.Count + _inProgress.Count >= ICodeTryLimit.Limit)
                return new CodeTryReservation.Refused((_wrong.Count > 0 ? _wrong[0] : now) + ICodeTryLimit.Window);

            var reserved = new CodeTryReservation.Reserved(key);
            _inProgress.Add(reserved);
            return reserved;
        }

        public void Count(CodeTryReservation.Reserved reservation, DateTimeOffset at)
        {
            if (!_inProgress.Remove(reservation))
                throw new InvalidOperationException("A wrong code was counted in a place that is not reserved.");
            var index = _wrong.BinarySearch(at);
            _wrong.Insert(index < 0 ? ~index : index, at);
        }

        public void Free(CodeTryReservation.Reserved reservation) => _inProgress.Remove(reservation);

        public bool IsIdle(DateTimeOffset now)
        {
            Expire(now);
            return _wrong.Count == 0 && _inProgress.Count == 0;
        }

        /// <summary>Forgets the wrong codes an hour old or more: from then on they count for nothing.</summary>
        private void Expire(DateTimeOffset now)
        {
            var expired = 0;
            while (expired < _wrong.Count && _wrong[expired] + ICodeTryLimit.Window <= now)
                expired++;
            _wrong.RemoveRange(0, expired);
        }
    }
}
