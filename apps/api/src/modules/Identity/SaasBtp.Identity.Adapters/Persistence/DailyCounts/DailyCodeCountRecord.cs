using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Adapters.Persistence.DailyCounts;

/// <summary>
/// One route's code requests counted on one UTC day, in <c>identity.daily_code_counts</c>, with the
/// thresholds of the operator's alerts (contract.md §2, ADR-ARCH-055 decision 5, ADR-ARCH-062). Mapped so
/// that the mapping test compares it with the script; written by <see cref="DailyCeilingStore"/>'s and
/// the scheduler's SQL only.
/// </summary>
internal sealed class DailyCodeCountRecord
{
    /// <summary>The route: <see cref="ContactKind.Phone"/> stored <c>sms</c>, <see cref="ContactKind.Email"/> stored <c>email</c>.</summary>
    public ContactKind Route { get; set; }

    /// <summary>The UTC day counted.</summary>
    public DateOnly Day { get; set; }

    /// <summary>The code requests counted that day.</summary>
    public int CodeCount { get; set; }

    /// <summary>When the count first reached half the ceiling.</summary>
    public DateTimeOffset? HalfReachedAt { get; set; }

    /// <summary>When the count first reached the ceiling, or a request was refused at it.</summary>
    public DateTimeOffset? FullReachedAt { get; set; }

    /// <summary>When the 50 % alert was sent.</summary>
    public DateTimeOffset? HalfAlertedAt { get; set; }

    /// <summary>When the 100 % alert was sent.</summary>
    public DateTimeOffset? FullAlertedAt { get; set; }

    /// <summary>Until when a run of the alert job holds the 50 % alert to send it.</summary>
    public DateTimeOffset? HalfClaimedUntil { get; set; }

    /// <summary>Until when a run of the alert job holds the 100 % alert to send it.</summary>
    public DateTimeOffset? FullClaimedUntil { get; set; }
}
