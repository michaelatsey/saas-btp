using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The daily spending ceiling per route (ADR-ARCH-055 decision 5, ADR-ARCH-057 decision 7): at most the
/// route's ceiling of code requests a day (UTC), SMS for a phone number and e-mail for an address, kept
/// in schema <c>identity</c> (contract.md §2, "Daily ceiling counts").
/// </summary>
/// <remarks>
/// <para>
/// A code request endpoint calls <see cref="CountAsync"/> on its unit-of-work transaction, last: its
/// row is class (h) of ADR-ARCH-057 decision 5, the day-wide counts, after every other lock of the unit
/// of work, and nothing is awaited after it. It is called after Turnstile has accepted the token
/// (ADR-ARCH-055 decision 1), and for a code proving a contact the account already holds, without one
/// (ADR-ARCH-057 decision 7). Only code requests call it: a notice or a stop code is never counted and
/// never refused by it (ADR-ARCH-055 decision 6).
/// </para>
/// <para>
/// It takes no contact, so its answer is the same for every contact, held or not (BP002-R2). The
/// endpoint answers <see cref="CeilingCount.Reached"/> 429 with <c>Retry-After</c>, nothing sent
/// (#270). A unit of work that rolls back takes its count with it.
/// </para>
/// </remarks>
internal interface IDailyCeilingStore
{
    /// <summary>Counts one code request on <paramref name="route"/>'s ceiling for the current day (UTC).</summary>
    /// <param name="route">The contact's kind: <see cref="ContactKind.Phone"/> counts on SMS, <see cref="ContactKind.Email"/> on e-mail.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>
    /// <see cref="CeilingCount.Counted"/>; or <see cref="CeilingCount.Reached"/>, nothing counted, with the
    /// next midnight UTC, when the count resets.
    /// </returns>
    Task<CeilingCount> CountAsync(ContactKind route, CancellationToken cancellationToken = default);
}

/// <summary>What a code request comes to under its route's daily ceiling.</summary>
internal abstract record CeilingCount
{
    private CeilingCount()
    {
    }

    /// <summary>The request is counted.</summary>
    internal sealed record Counted : CeilingCount
    {
        /// <summary>The one instance.</summary>
        public static readonly Counted Instance = new();

        private Counted()
        {
        }
    }

    /// <summary>The route's ceiling is reached for the day: nothing is counted.</summary>
    /// <param name="RetryAt">The next midnight UTC, when the count resets.</param>
    internal sealed record Reached(DateTimeOffset RetryAt) : CeilingCount;
}
