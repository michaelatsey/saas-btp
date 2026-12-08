namespace SaasBtp.Identity.Features.SignIn.RequestCode;

/// <summary>
/// The <c>Retry-After</c> of a refused code request (#395; ADR-ARCH-057 decision 6): the latest end among
/// the limits that refuse it, and only those, so that a request at that time is not refused again by
/// another of them; a limit that granted the request is never given.
/// </summary>
internal static class RetryAfter
{
    /// <summary>The latest of <paramref name="ends"/>, nulls ignored.</summary>
    /// <param name="ends">The ends of the limits that refuse, null for one that does not.</param>
    /// <returns>The latest end.</returns>
    /// <exception cref="ArgumentException">No end is given.</exception>
    public static DateTimeOffset Latest(params DateTimeOffset?[] ends)
    {
        ArgumentNullException.ThrowIfNull(ends);
        DateTimeOffset? latest = null;
        foreach (var end in ends)
        {
            if (end is { } value && (latest is null || value > latest))
                latest = value;
        }

        return latest ?? throw new ArgumentException("A refusal needs at least one end.", nameof(ends));
    }

    /// <summary>The whole seconds from <paramref name="now"/> to <paramref name="end"/>, rounded up, at least 1 (RFC 9110 delta-seconds).</summary>
    public static long Seconds(DateTimeOffset now, DateTimeOffset end)
    {
        var ticks = (end - now).Ticks;
        var seconds = ticks <= 0 ? 0 : ((ticks - 1) / TimeSpan.TicksPerSecond) + 1;
        return Math.Max(1, seconds);
    }
}
