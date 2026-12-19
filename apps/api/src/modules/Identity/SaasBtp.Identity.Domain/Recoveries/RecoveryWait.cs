namespace SaasBtp.Identity.Domain.Recoveries;

/// <summary>
/// The wait a stop or a cancellation puts before the next self-service request made through the same contact
/// (ADR-ARCH-056 decision 1): one hour after the first, doubling with each one, never more than 24 hours, and none again
/// 30 days after the last.
/// </summary>
/// <param name="Stops">The requests stopped or cancelled in a row, this one included.</param>
/// <param name="Until">Until when the next request is refused.</param>
public sealed record RecoveryWait(int Stops, DateTimeOffset Until)
{
    /// <summary>The wait after the first stop or cancellation.</summary>
    public static readonly TimeSpan First = TimeSpan.FromHours(1);

    /// <summary>The longest wait.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromHours(24);

    /// <summary>How long after the last stop or cancellation the wait is none again.</summary>
    public static readonly TimeSpan Reset = TimeSpan.FromDays(30);

    /// <summary>The wait after a request ended at <paramref name="endedAt"/>.</summary>
    /// <param name="stops">The requests stopped or cancelled in a row before it.</param>
    /// <param name="lastEndedAt">When the last of them ended, or null when there is none.</param>
    /// <param name="endedAt">When this one was stopped or cancelled.</param>
    public static RecoveryWait After(int stops, DateTimeOffset? lastEndedAt, DateTimeOffset endedAt)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(stops);

        var counted = lastEndedAt is { } last && endedAt < last + Reset ? stops + 1 : 1;
        var wait = First;
        for (var doubled = 1; doubled < counted && wait < Longest; doubled++)
            wait *= 2;

        return new RecoveryWait(counted, endedAt + (wait < Longest ? wait : Longest));
    }
}
