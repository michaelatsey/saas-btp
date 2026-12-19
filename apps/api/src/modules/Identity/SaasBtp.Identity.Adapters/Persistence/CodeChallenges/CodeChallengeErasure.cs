using Microsoft.EntityFrameworkCore;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;

namespace SaasBtp.Identity.Adapters.Persistence.CodeChallenges;

/// <summary>
/// Erases the code challenges that are no longer needed (ADR-ARCH-079 decision 1; sql.md, "Audit / lifecycle").
/// </summary>
/// <remarks>
/// Lock order: class (b) of ADR-ARCH-057 decision 5, the only class it takes. It skips a challenge another unit of work
/// holds, so it never waits on a code request, a verification or a use, and leaves that challenge to a later run. A unit
/// of work that waits on a challenge being erased finds none, and creates it
/// (<see cref="CodeChallengeRepository.HoldAsync"/>).
/// </remarks>
internal sealed class CodeChallengeErasure(IdentityStoreDbContext context, TimeProvider clock)
{
    /// <summary>How many challenges one call erases at most.</summary>
    internal const int BatchSize = 1000;

    /// <summary>How long after its sending the last code sent is still answered as expired, and not counted as wrong.</summary>
    internal static readonly TimeSpan LateCodeWindow = TimeSpan.FromHours(24);

    /// <summary>
    /// Erases one batch of the challenges that count no consecutive failure, run no lock and were sent no code in
    /// <see cref="LateCodeWindow"/>, in ascending byte-wise order of the normalized value. By then every interval and
    /// rolling hour of ADR-ARCH-046 is over, the replaced codes' included. A failure count is never erased: erasing it
    /// would let failures spaced out never reach the lock (ADR-ARCH-046 decision 5).
    /// </summary>
    /// <returns>How many challenges it erased.</returns>
    public Task<int> EraseAsync(CancellationToken cancellationToken)
    {
        var now = DailyCeilingStore.Now(clock);
        var sentBy = now - LateCodeWindow;
        return context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            delete from identity.code_challenges
            where id in (
              select id from identity.code_challenges
              where consecutive_failures = 0
                and (locked_until is null or locked_until <= {now})
                and (live_sent_at is null or live_sent_at <= {sentBy})
              order by normalized_value collate "C"
              limit {BatchSize}
              for update skip locked)
            """,
            cancellationToken);
    }
}
