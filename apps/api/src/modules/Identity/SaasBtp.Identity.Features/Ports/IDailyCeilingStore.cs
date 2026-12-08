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
/// (#395). A unit of work that rolls back takes its count with it.
/// </para>
/// <para>
/// The sign-in code request (#395) holds the row before it records its code, then counts it:
/// <see cref="HoldAsync"/>, which locks the day's row and reads the instant once it is held, the code's
/// sending time; then, on rows it already holds, the challenge's write; then, last,
/// <see cref="CountHeldAsync"/>, or <see cref="MarkHeldAsync"/> when the ceiling refuses. A request its
/// contact's limits refuse calls <see cref="ReachedUntilAsync"/>. On every path the (h) statement, when
/// there is one, is the last statement of the transaction, nothing is awaited after it but the commit, and
/// between the (h) lock and it the unit of work awaits only statements on rows it already holds, so that no
/// unit of work waits on it in the opposite order (ADR-ARCH-057 decision 5).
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
    /// <exception cref="InvalidOperationException">
    /// The clock stepped back to an earlier day once the day's row was held: no row of the earlier day is
    /// locked and nothing is written, and the caller's unit of work rolls back (#392). An endpoint answers
    /// it as any other failure, 500 with no body.
    /// </exception>
    Task<CeilingCount> CountAsync(ContactKind route, CancellationToken cancellationToken = default);

    /// <summary>
    /// Holds <paramref name="route"/>'s row of the current day (UTC) until the caller's transaction ends,
    /// as <see cref="CountAsync"/> does, and reads it, counting and marking nothing.
    /// </summary>
    /// <param name="route">The contact's kind.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The held count, its <see cref="HeldCount.At"/> the instant read once the row was held.</returns>
    /// <exception cref="InvalidOperationException">As for <see cref="CountAsync"/>: the clock stepped back across midnight once the row was held.</exception>
    Task<HeldCount> HoldAsync(ContactKind route, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the request on the row <paramref name="held"/> holds, in <see cref="CountAsync"/>'s one
    /// statement, its thresholds timed at <see cref="HeldCount.At"/>: the last statement before the commit.
    /// </summary>
    /// <param name="held">What <see cref="HoldAsync"/> returned in this transaction.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>As <see cref="CountAsync"/>.</returns>
    Task<CeilingCount> CountHeldAsync(HeldCount held, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks, at <see cref="HeldCount.At"/>, each threshold the held count reaches for the first time,
    /// counting nothing; no statement when none is new. A refusal at the ceiling is thus marked on the
    /// row of the day it refuses (ADR-ARCH-062 decision 2).
    /// </summary>
    /// <param name="held">What <see cref="HoldAsync"/> returned in this transaction.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>A task that completes once marked.</returns>
    Task MarkHeldAsync(HeldCount held, CancellationToken cancellationToken = default);

    /// <summary>
    /// <see cref="HoldAsync"/> then <see cref="MarkHeldAsync"/>: whether the ceiling would refuse a request
    /// now, counting nothing.
    /// </summary>
    /// <param name="route">The contact's kind.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The midnight UTC that ends the held day when the count is at or above the ceiling; otherwise null.</returns>
    /// <exception cref="InvalidOperationException">As for <see cref="HoldAsync"/>.</exception>
    Task<DateTimeOffset?> ReachedUntilAsync(ContactKind route, CancellationToken cancellationToken = default);
}

/// <summary>A route's daily count, held by the caller's transaction and not changed yet.</summary>
/// <param name="Route">The contact's kind.</param>
/// <param name="Day">The held day (UTC), the day of <paramref name="At"/>.</param>
/// <param name="At">The instant read once the row was held, truncated to whole microseconds.</param>
/// <param name="Count">The requests counted on that day.</param>
/// <param name="Ceiling">The route's ceiling in force.</param>
/// <param name="HalfMarked">Whether half the ceiling was marked reached.</param>
/// <param name="FullMarked">Whether the ceiling was marked reached.</param>
internal sealed record HeldCount(
    ContactKind Route, DateOnly Day, DateTimeOffset At, int Count, int Ceiling, bool HalfMarked, bool FullMarked)
{
    /// <summary>Whether the ceiling refuses one more request.</summary>
    public bool Reached => Count >= Ceiling;

    /// <summary>The midnight UTC that ends <see cref="Day"/>, when the count resets.</summary>
    public DateTimeOffset ResetsAt => new(Day.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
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
